using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BCnEncoder.Decoder;
using BCnEncoder.Shared.ImageFiles;
using HousecarlMcp;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using SkiaSharp;

namespace HousecarlGenerator;

/// <summary>
/// MEASURE (texture sight plan, step 1; #1501): what whole-order texture and mesh reads cost on a live instance, each
/// phase with its time and peak working set. Read-only; prints the numbers and writes a JSON summary and the PNGs of (f)
/// into the output folder. Not a test: the numbers set the plan's bounds B, C and Cb.
/// Run (release build): dotnet run --project src/housecarl-generator -c Release --no-build -- texture-cost &lt;instance&gt; &lt;outDir&gt; &lt;corpus.json&gt;
/// </summary>
internal static class TextureCostProbe
{
    const int HeaderBytes = 148;          // DDS magic + header + DX10 header
    const int OverviewLongSide = 1568;    // the long side Claude scales an image to
    const int DetailSide = 512;           // the probe's detail crop, native pixels
    const int PngPaths = 50;

    sealed record Copy(int Path, PlacementSource Source);
    internal sealed record Phase(string Name, double Seconds, long PeakBytes, Dictionary<string, object> Facts);

    internal static readonly List<Phase> Phases = new();

    public static int Run(string[] args)
    {
        if (args.Length < 3) { Console.WriteLine("usage: texture-cost <instance> <outDir> <corpus.json>"); return 2; }
        var inst = args[0];
        var outDir = Path.GetFullPath(args[1]);
        // The BOS read looks EditorIDs up by type, which needs the corpus.
        CorpusRulebook.CorpusPath = Path.GetFullPath(args[2]);
        Directory.CreateDirectory(outDir);
        var mods = Path.Combine(inst, "mods");
        if (Directory.Exists(mods)
            && Directory.EnumerateDirectories(mods).Select(Path.GetFileName).Any(n => n!.StartsWith("rd2_", StringComparison.OrdinalIgnoreCase)
                                                                                || n!.StartsWith("houseCARL - rd2_", StringComparison.OrdinalIgnoreCase)))
        { Console.WriteLine("an arm.py stage is open on the instance (an rd2_* mod folder); run again when it is gone."); return 3; }
        try { Measure(inst, outDir); }
        catch (Exception ex) { Console.WriteLine("THREW: " + ex); return 1; }
        return 0;
    }

    static void Measure(string inst, string outDir)
    {
        Console.WriteLine($"texture-cost  instance={inst}  cores={Environment.ProcessorCount}  server GC={System.Runtime.GCSettings.IsServerGC}  {DateTime.Now:yyyy-MM-dd HH:mm}");
        using var svc = LoadOrderService.WithInstance(inst, 0, new UserConfigStore(Path.Combine(outDir, "user.json")));
        ILoadOrderHost host = svc;

        LoadOrderService.ViewPin pin = null!;
        AssetCapture captured = default;
        Time("setup: index + asset build", f =>
        {
            (pin, captured) = host.CapturePinAndAssets(null);
            f["records_in_index"] = pin.View.RecordCount;
            f["active_archives"] = captured.Archives.Count;
            f["enabled_mods"] = captured.EnabledMods.Count;
        });
        var view = pin.View;
        var assets = captured.View;

        // ---- the texture universe: every path under textures\, every provider of each ----
        List<PlacementResolution> tex = null!;
        Time("a0: enumerate + resolve every texture path", f =>
        {
            tex = assets.EnumerateUnder("textures").Where(p => p.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).Select(assets.ResolveForPlacement).ToList();
            f["paths"] = tex.Count;
            f["copies"] = tex.Sum(t => t.Sources.Count);
            f["copies_loose"] = tex.Sum(t => t.Sources.Count(s => s.Kind == AssetKind.Loose));
            f["copies_bsa"] = tex.Sum(t => t.Sources.Count(s => s.Kind == AssetKind.Bsa));
            f["contested_paths"] = tex.Count(t => t.Sources.Count > 1);
        });

        // ---- (a) the header of every copy: 148 bytes loose, the whole entry through ReadSource packed ----
        var sizes = new Dictionary<Copy, long>();
        var modBytes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        Time("a: header of every texture copy", f =>
        {
            var formats = new Dictionary<string, int>();
            int bad = 0, unread = 0; long looseBytes = 0, bsaBytes = 0;
            var swLoose = new Stopwatch(); var swBsa = new Stopwatch();
            var buf = new byte[HeaderBytes];
            for (int i = 0; i < tex.Count; i++)
                foreach (var s in tex[i].Sources)
                {
                    long len; string? fmt;
                    if (s.Kind == AssetKind.Loose)
                    {
                        swLoose.Start();
                        try
                        {
                            using var fs = new FileStream(s.LooseFilePath!, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.None);
                            len = fs.Length;
                            int n = fs.ReadAtLeast(buf, HeaderBytes, throwOnEndOfStream: false);
                            fmt = Format(buf.AsSpan(0, n));
                        }
                        catch { unread++; swLoose.Stop(); continue; }
                        swLoose.Stop();
                        looseBytes += len;
                    }
                    else
                    {
                        swBsa.Start();
                        var (bytes, _) = assets.ReadSource(s);
                        swBsa.Stop();
                        if (bytes is null) { unread++; continue; }
                        len = bytes.Length;
                        fmt = Format(bytes);
                        bsaBytes += len;
                    }
                    if (fmt is null) bad++; else formats[fmt] = formats.GetValueOrDefault(fmt) + 1;
                    sizes[new Copy(i, s)] = len;
                    var owner = OwnerOf(s);
                    modBytes[owner] = modBytes.GetValueOrDefault(owner) + len;
                }
            f["loose_seconds"] = Math.Round(swLoose.Elapsed.TotalSeconds, 1);
            f["bsa_seconds"] = Math.Round(swBsa.Elapsed.TotalSeconds, 1);
            f["loose_bytes"] = looseBytes;
            f["bsa_entry_bytes_decompressed"] = bsaBytes;
            f["not_a_dds"] = bad;
            f["unreadable"] = unread;
            f["formats"] = formats.OrderByDescending(kv => kv.Value).ToDictionary(kv => kv.Key, kv => (object)kv.Value);
        });

        // ---- (b) parse every winning mesh ----
        var meshTex = new Dictionary<string, List<(string Shape, int Slot, string Texture)>>(StringComparer.OrdinalIgnoreCase);
        Time("b: parse every winning mesh", f =>
        {
            var meshes = assets.EnumerateUnder("meshes").Where(p => p.EndsWith(".nif", StringComparison.OrdinalIgnoreCase))
                               .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            int failed = 0, unread = 0, shapes = 0, slots = 0; long bytesRead = 0;
            var swRead = new Stopwatch(); var swParse = new Stopwatch();
            foreach (var m in meshes)
            {
                swRead.Start();
                var place = assets.ResolveForPlacement(m);
                var (bytes, _) = place.Sources.Count == 0 ? (null, null) : assets.ReadSource(place.Sources[0]);
                swRead.Stop();
                if (bytes is null) { unread++; continue; }
                bytesRead += bytes.Length;
                swParse.Start();
                var o = NifService.Inspect(bytes);
                swParse.Stop();
                if (o.Inspect is null) { failed++; continue; }
                var list = new List<(string, int, string)>();
                foreach (var sh in o.Inspect.Shapes)
                {
                    shapes++;
                    foreach (var t in sh.Textures)
                        if (t.Path.Length > 0) { list.Add((sh.Name, t.Slot, TexKey(t.Path))); slots++; }
                }
                meshTex[m] = list;
            }
            f["winning_meshes"] = meshes.Count;
            f["read_seconds"] = Math.Round(swRead.Elapsed.TotalSeconds, 1);
            f["parse_seconds"] = Math.Round(swParse.Elapsed.TotalSeconds, 1);
            f["bytes_read"] = bytesRead;
            f["parse_failed"] = failed;
            f["unreadable"] = unread;
            f["shapes"] = shapes;
            f["texture_slots_filled"] = slots;
        });

        // ---- (c) the asset-link harvest over every winning record, then SkyPatcher's replayed copies, then BOS ----
        var meshRecords = new Dictionary<string, List<FormKey>>(StringComparer.OrdinalIgnoreCase);
        var texRecords = new Dictionary<string, List<FormKey>>(StringComparer.OrdinalIgnoreCase);
        var harvested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Keep(FormKey fk, IReadOnlyList<string> paths)
        {
            foreach (var p in paths)
            {
                var k = AssetKey(p);
                harvested.Add(k);
                var into = k.EndsWith(".nif", StringComparison.OrdinalIgnoreCase) ? meshRecords
                         : k.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) ? texRecords : null;
                if (into is null) continue;
                if (!into.TryGetValue(k, out var l)) into[k] = l = new();
                l.Add(fk);
            }
        }
        using (var session = pin.Resolver.OpenSession())
        {
            AssetLayers.SkyPatcherReplay replay = null!;
            var spTargets = new HashSet<FormKey>();
            var broadTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Time("c0: open the SkyPatcher replay (layer scan)", f =>
            {
                replay = svc.AssetArea.OpenSkyPatcherReplay(captured, view, session, out _)!;
                int broad = 0, unresolved = 0;
                foreach (var folder in replay.Scan.Folders)
                {
                    if (folder.Catalog is null || !folder.PatchingEnabled) continue;
                    var eids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int before = broad;
                    foreach (var ol in SkyPatcherDiscovery.OrderedLines(folder))
                        SkyPatcherConflicts.CollectExplicitPrimaryTargets(ol.Parsed, replay.Catalog, folder.Catalog, spTargets, eids, ref broad);
                    var types = replay.FieldMap.ForSubfolder(folder.Subfolder).Select(m => m.RecordType).ToList();
                    if (broad > before) broadTypes.UnionWith(types);
                    foreach (var eid in eids)
                        if (RuntimeTargets.Resolve(eid, types.Select(t => (string?)t), replay.Forms) is { } k) spTargets.Add(k); else unresolved++;
                }
                f["folders"] = replay.Scan.Folders.Count;
                f["explicit_targets"] = spTargets.Count;
                f["broad_lines"] = broad;
                f["broad_types"] = string.Join(",", broadTypes);
                f["unresolved_editorids"] = unresolved;
            });

            Time("c1: harvest every winning record", f =>
            {
                var unreadable = new List<PluginUnreadableException>();
                long records = 0, withPaths = 0, paths = 0;
                foreach (var (fk, body, _, plugin) in view.RecordVersionsOfType(new[] { typeof(IMajorRecordGetter) }, unreadable))
                {
                    if (view.ResolveWinner(fk) is not { } w || !string.Equals(w.WinnerPlugin, plugin, StringComparison.OrdinalIgnoreCase)) continue;
                    records++;
                    if (broadTypes.Count > 0 && broadTypes.Contains(RecordNaming.StripOverlay(body.GetType().Name))) spTargets.Add(fk);
                    var found = AssetLinkHarvest.HarvestAssetPaths(new[] { body }, out _);
                    if (found.Count == 0) continue;
                    withPaths++; paths += found.Count;
                    Keep(fk, found);
                }
                f["winning_records"] = records;
                f["records_with_paths"] = withPaths;
                f["paths_listed"] = paths;
                f["distinct_paths"] = harvested.Count;
                f["distinct_meshes_reached"] = meshRecords.Count;
                f["distinct_textures_listed"] = texRecords.Count;
                f["unreadable_plugins"] = unreadable.Count;
            });

            Time("c2: replay SkyPatcher's targets and harvest the copies", f =>
            {
                int replayed = 0, failed = 0, fresh = 0;
                OrderedGather.ForEachGroup(view, session, spTargets, (bodies, asked) =>
                {
                    foreach (var fk in asked)
                    {
                        var r = replay.Replay(fk, bodies.GetValueOrDefault(fk));
                        if (r.Error is not null || r.IsUnpatchable || r.Copy is null) { failed++; continue; }
                        replayed++;
                        var found = AssetLinkHarvest.HarvestAssetPaths(new[] { r.Copy }, out _);
                        fresh += found.Count(p => !harvested.Contains(AssetKey(p)));
                        Keep(fk, found);
                    }
                });
                f["targets"] = spTargets.Count;
                f["replayed"] = replayed;
                f["not_replayed"] = failed;
                f["paths_not_in_c1"] = fresh;
            });
        }

        Time("c3: read the BOS layer and harvest its forms", f =>
        {
            var forms = svc.SkyPatcherLayer(d => d.Bos?.Reads?.SelectMany(r => r)
                                                  .OfType<BosLines.LineRead>().SelectMany(r => r.Forms).Select(n => n.Form).ToHashSet()
                                                  ?? new HashSet<FormKey>(), skyPatcher: false, bos: true, filter: "_SWAP");
            int fresh = 0;
            using var session = pin.Resolver.OpenSession();
            OrderedGather.ForEachGroup(view, session, forms, (bodies, asked) =>
            {
                foreach (var fk in asked)
                    if (bodies.GetValueOrDefault(fk) is { } b)
                    {
                        var found = AssetLinkHarvest.HarvestAssetPaths(new[] { b }, out _);
                        fresh += found.Count(p => !harvested.Contains(AssetKey(p)));
                    }
            });
            f["bos_forms"] = forms.Count;
            f["paths_not_in_c1"] = fresh;
        });

        // ---- (d) a full hash of every provider of every contested texture path ----
        Time("d: full hash of every contested path's providers", f =>
        {
            long bytes = 0; int copies = 0, identicalPaths = 0, unread = 0;
            foreach (var t in tex.Where(t => t.Sources.Count > 1))
            {
                var hashes = new List<string>();
                foreach (var s in t.Sources)
                {
                    byte[]? h = null;
                    if (s.Kind == AssetKind.Loose)
                    {
                        try { using var fs = File.OpenRead(s.LooseFilePath!); bytes += fs.Length; h = SHA1.HashData(fs); } catch { }
                    }
                    else if (assets.ReadSource(s).Bytes is { } b) { bytes += b.Length; h = SHA1.HashData(b); }
                    if (h is null) { unread++; continue; }
                    copies++;
                    hashes.Add(Convert.ToHexString(h));
                }
                if (hashes.Count > 1 && hashes.Distinct().Count() == 1) identicalPaths++;
            }
            f["copies_hashed"] = copies;
            f["bytes_hashed"] = bytes;
            f["paths_all_identical"] = identicalPaths;
            f["unreadable"] = unread;
        });

        // ---- (e) the texture → shape reverse index from (b) + (c), and one lookup ----
        Time("e: build the texture -> shape reverse index, one lookup", f =>
        {
            var sw = Stopwatch.StartNew();
            var index = new Dictionary<string, List<(string Mesh, string Shape, int Slot)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (mesh, list) in meshTex)
                foreach (var (shape, slot, t) in list)
                {
                    if (!index.TryGetValue(t, out var l)) index[t] = l = new();
                    l.Add((mesh, shape, slot));
                }
            var build = sw.Elapsed.TotalMilliseconds;
            // The texture the most shapes use: the heaviest single lookup.
            var probe = index.MaxBy(kv => kv.Value.Count).Key;
            sw.Restart();
            var shapes = index.TryGetValue(probe, out var hits) ? hits : new();
            var reached = shapes.Select(h => h.Mesh).Distinct(StringComparer.OrdinalIgnoreCase)
                                .Sum(m => meshRecords.TryGetValue(m, out var rs) ? rs.Count : 0)
                          + (texRecords.TryGetValue(probe, out var direct) ? direct.Count : 0);
            var lookup = sw.Elapsed.TotalMilliseconds;
            f["build_ms"] = Math.Round(build, 1);
            f["textures_indexed"] = index.Count;
            f["lookup_texture"] = probe;
            f["lookup_shapes"] = shapes.Count;
            f["lookup_records_reaching"] = reached;
            f["lookup_ms"] = Math.Round(lookup, 3);
        });
        meshTex.Clear(); meshRecords.Clear(); texRecords.Clear(); harvested.Clear();

        // ---- (f) decode every mip of every texture in the largest texture mod; PNGs of its 50 largest paths ----
        var biggest = modBytes.Where(kv => !AssetResolver.IsReservedLayerName(kv.Key)).MaxBy(kv => kv.Value);
        var modCopies = sizes.Where(kv => string.Equals(OwnerOf(kv.Key.Source), biggest.Key, StringComparison.OrdinalIgnoreCase))
                             .OrderByDescending(kv => kv.Value).ToList();
        sizes.Clear();
        var pngDir = Path.Combine(outDir, "png");
        Directory.CreateDirectory(pngDir);
        Time("f: decode every mip of the largest texture mod; 50 paths' PNGs", f =>
        {
            var decoder = new BcDecoder();
            var pngFor = modCopies.Take(PngPaths).Select(kv => kv.Key).ToHashSet();
            int decoded = 0, refused = 0; long fileBytes = 0, pixels = 0;
            double worstCopy = 0; string worstPath = "";
            var perCopy = new List<double>();
            var swRead = new Stopwatch(); var swDecode = new Stopwatch(); var swPng = new Stopwatch();
            var refusedFormats = new Dictionary<string, int>();
            long pngRaw = 0, pngOut = 0; int pngs = 0; double worstPng = 0; string worstPngName = "";
            var nativeTimes = new List<(double Sec, long Raw)>();
            foreach (var (c, len) in modCopies)
            {
                var one = Stopwatch.StartNew();
                swRead.Start();
                var (bytes, _) = assets.ReadSource(c.Source);
                swRead.Stop();
                if (bytes is null) { refused++; continue; }
                fileBytes += bytes.Length;
                CommunityToolkit.HighPerformance.Memory2D<BCnEncoder.Shared.ColorRgba32>[] mips;
                swDecode.Start();
                try { mips = decoder.DecodeAllMipMaps2D(DdsFile.Load(new MemoryStream(bytes, false))); }
                catch (Exception ex)
                {
                    swDecode.Stop();
                    var k = (Format(bytes) ?? "?") + ": " + ex.GetType().Name;
                    refusedFormats[k] = refusedFormats.GetValueOrDefault(k) + 1;
                    refused++;
                    continue;
                }
                swDecode.Stop();
                decoded++;
                foreach (var m in mips) pixels += (long)m.Width * m.Height;
                // Per copy: its read and decode, the PNGs timed apart.
                var copySec = one.Elapsed.TotalSeconds;
                perCopy.Add(copySec);
                if (copySec > worstCopy) { worstCopy = copySec; worstPath = $"{tex[c.Path].RelPath} ({len:N0} B)"; }
                if (pngFor.Contains(c))
                {
                    var stem = Path.GetFileNameWithoutExtension(tex[c.Path].RelPath) + "__"
                               + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(tex[c.Path].RelPath.ToLowerInvariant())))[..8].ToLowerInvariant();
                    var top = mips[0];
                    var over = mips.FirstOrDefault(m => Math.Max(m.Width, m.Height) <= OverviewLongSide);
                    if (over.Width == 0) over = mips[^1];
                    foreach (var (kind, w, h, px) in new[]
                    {
                        ("overview", over.Width, over.Height, Rgba(over)),
                        ("detail", Math.Min(DetailSide, top.Width), Math.Min(DetailSide, top.Height), Crop(top, DetailSide)),
                        ("native", top.Width, top.Height, Rgba(top)),
                    })
                    {
                        var ps = Stopwatch.StartNew();
                        swPng.Start();
                        var outBytes = Png(px, w, h);
                        File.WriteAllBytes(Path.Combine(pngDir, $"{stem}__{kind}.png"), outBytes);
                        swPng.Stop();
                        var sec = ps.Elapsed.TotalSeconds;
                        pngs++; pngRaw += (long)w * h * 4; pngOut += outBytes.Length;
                        if (kind == "native") nativeTimes.Add((sec, (long)w * h * 4));
                        if (sec > worstPng) { worstPng = sec; worstPngName = $"{stem}__{kind} {w}x{h}"; }
                    }
                }
            }
            perCopy.Sort();
            f["decoder_parallel"] = decoder.Options.IsParallel;
            f["mod"] = biggest.Key;
            f["mod_texture_bytes"] = biggest.Value;
            f["copies"] = modCopies.Count;
            f["decoded"] = decoded;
            f["refused"] = refused;
            f["refused_by_format"] = refusedFormats.ToDictionary(kv => kv.Key, kv => (object)kv.Value);
            f["file_bytes"] = fileBytes;
            f["pixels_all_mips"] = pixels;
            f["read_seconds"] = Math.Round(swRead.Elapsed.TotalSeconds, 1);
            f["decode_seconds"] = Math.Round(swDecode.Elapsed.TotalSeconds, 1);
            f["decode_mpx_per_s"] = Math.Round(pixels / 1e6 / Math.Max(swDecode.Elapsed.TotalSeconds, 1e-9), 1);
            f["png_seconds"] = Math.Round(swPng.Elapsed.TotalSeconds, 1);
            f["per_copy_median_s"] = perCopy.Count == 0 ? 0 : Math.Round(perCopy[perCopy.Count / 2], 3);
            f["per_copy_p95_s"] = perCopy.Count == 0 ? 0 : Math.Round(perCopy[(int)(perCopy.Count * 0.95)], 3);
            f["per_copy_worst_s"] = Math.Round(worstCopy, 3);
            f["per_copy_worst"] = worstPath;
            f["pngs"] = pngs;
            f["png_raw_bytes"] = pngRaw;
            f["png_file_bytes"] = pngOut;
            f["png_raw_mb_per_s"] = Math.Round(pngRaw / 1e6 / Math.Max(swPng.Elapsed.TotalSeconds, 1e-9), 1);
            f["png_native_raw_mb_per_s"] = Math.Round(nativeTimes.Sum(n => n.Raw) / 1e6 / Math.Max(nativeTimes.Sum(n => n.Sec), 1e-9), 1);
            f["png_worst_s"] = Math.Round(worstPng, 3);
            f["png_worst"] = worstPngName;
        });

        Console.WriteLine();
        Console.WriteLine($"process peak working set: {Gb(Process.GetCurrentProcess().PeakWorkingSet64)}");
        File.WriteAllText(Path.Combine(outDir, "texture-cost.json"), JsonSerializer.Serialize(Phases, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("summary: " + Path.Combine(outDir, "texture-cost.json"));
    }

    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Run one phase, timing it and sampling the process working set every 25 ms after a full collection; data earlier phases still hold counts in the peak.</summary>
    internal static void Time(string name, Action<Dictionary<string, object>> body)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var facts = new Dictionary<string, object>();
        var proc = Process.GetCurrentProcess();
        long peak = 0;
        using var stop = new CancellationTokenSource();
        var sampler = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                proc.Refresh();
                peak = Math.Max(peak, proc.WorkingSet64);
                Thread.Sleep(25);
            }
        });
        var sw = Stopwatch.StartNew();
        body(facts);
        sw.Stop();
        stop.Cancel();
        sampler.Wait();
        proc.Refresh();
        peak = Math.Max(peak, proc.WorkingSet64);
        var p = new Phase(name, Math.Round(sw.Elapsed.TotalSeconds, 1), peak, facts);
        Phases.Add(p);
        Console.WriteLine();
        Console.WriteLine($"=== {name}: {p.Seconds:N1} s, peak working set {Gb(peak)}");
        foreach (var (k, v) in facts)
            Console.WriteLine($"    {k} = {(v is Dictionary<string, object> d ? string.Join(", ", d.Select(kv => $"{kv.Key} {kv.Value}")) : v)}");
    }

    internal static string Gb(long b) => $"{b / (1024.0 * 1024 * 1024):N2} GB";

    /// <summary>The mod a copy belongs to: a loose copy's root, a packed copy's mod folder (its archive name when it has none).</summary>
    static string OwnerOf(PlacementSource s) => s.Kind == AssetKind.Loose ? s.ProviderName : s.OwningMod ?? s.ProviderName;

    /// <summary>A NIF texture slot's path as a Data-relative key.</summary>
    static string TexKey(string p)
    {
        var k = p.Replace('/', '\\').TrimStart('\\').ToLowerInvariant();
        if (k.StartsWith("data\\", StringComparison.Ordinal)) k = k[5..];
        return k.StartsWith("textures\\", StringComparison.Ordinal) ? k : "textures\\" + k;
    }

    /// <summary>A record's listed path as a Data-relative key.</summary>
    static string AssetKey(string p) => AssetResolver.Normalize(p).ToLowerInvariant();

    /// <summary>The format name off a DDS header, or null when the bytes are no DDS.</summary>
    static string? Format(ReadOnlySpan<byte> b)
    {
        if (b.Length < 128 || b[0] != 'D' || b[1] != 'D' || b[2] != 'S' || b[3] != ' ') return null;
        int pfFlags = BitConverter.ToInt32(b[80..]), bits = BitConverter.ToInt32(b[88..]);
        var four = Encoding.ASCII.GetString(b.Slice(84, 4));
        string fmt;
        if ((pfFlags & 0x4) != 0)
            fmt = four == "DX10" ? (b.Length >= 132 ? "DX10:" + BitConverter.ToInt32(b[128..]) : "DX10:?") : four.TrimEnd('\0');
        else fmt = $"RGB{bits}" + ((pfFlags & 0x1) != 0 ? "A" : "");
        return fmt;
    }

    static byte[] Rgba(CommunityToolkit.HighPerformance.Memory2D<BCnEncoder.Shared.ColorRgba32> m)
    {
        var px = new BCnEncoder.Shared.ColorRgba32[m.Width * m.Height];
        m.Span.CopyTo(px);
        return MemoryMarshal.AsBytes(px.AsSpan()).ToArray();
    }

    static byte[] Crop(CommunityToolkit.HighPerformance.Memory2D<BCnEncoder.Shared.ColorRgba32> m, int side)
    {
        int w = Math.Min(side, m.Width), h = Math.Min(side, m.Height);
        var slice = m.Slice((m.Height - h) / 2, (m.Width - w) / 2, h, w);
        var px = new BCnEncoder.Shared.ColorRgba32[w * h];
        slice.Span.CopyTo(px);
        return MemoryMarshal.AsBytes(px.AsSpan()).ToArray();
    }

    static byte[] Png(byte[] rgba, int w, int h)
    {
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var handle = GCHandle.Alloc(rgba, GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, handle.AddrOfPinnedObject(), w * 4);
            using var data = pixmap.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }
        finally { handle.Free(); }
    }
}
