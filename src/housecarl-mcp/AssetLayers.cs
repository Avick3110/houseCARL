using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace HousecarlMcp;

/// <summary>Every head member the assets area takes.</summary>
internal interface IAssetHost : ILoadOrderHost
{
    /// <summary>An asset capture and an index capture in one <c>_gate</c> hold, so neither is from a later build than the other.</summary>
    (AssetCapture Assets, LoadOrderResolver.IndexView Index) CaptureAssetsAndIndex();

    /// <summary>The installed game runtime version, or null.</summary>
    string? InstalledGameRuntime();

    /// <summary>The active profile name the service holds; "" until the roots derive.</summary>
    string ProfileName { get; }

    /// <summary>A walk's ordered record source universe (the from_source= pole list), off-order overlays appended to <paramref name="overlays"/> open.</summary>
    SourceChain? BuildWalkSources(LoadOrderResolver.IndexView view, LoadOrderResolver.OverlaySession session, Mo2Roots roots,
                                  IReadOnlyList<string> poles, List<IDisposable> overlays, out string? error, string param = "from_source");
}

/// <summary>The assets area: asset status, the SKSE layer, NIF, the SkyPatcher layer scan and replay, place.</summary>
internal sealed partial class AssetLayers
{
    /// <summary>Every head member this area takes, and nothing else.</summary>
    readonly IAssetHost _host;

    /// <summary>The output area, for the patch folders NIF edits and placed assets land in.</summary>
    readonly OutputLocations _output;

    internal AssetLayers(IAssetHost host, OutputLocations output)
    {
        _host = host;
        _output = output;
    }

    /// <summary>The <c>asset_status</c> path bound; production keeps the default, a test lowers its own world's.</summary>
    internal int MaxAssetPaths { get; set; } = RenderBudget.DefaultMaxAssetPaths;

    /// <summary>Resolve a batch of Data-relative asset paths through the MO2 VFS (housecarl_asset_status): which
    /// source provides each, and which copy wins. ONE <see cref="AssetResolver.Capture"/> for the batch, so every
    /// path and the build-level caveats describe a single build; a bad path is a per-path error, never a batch
    /// failure. <paramref name="under"/> is the directory/glob SELECT (<see cref="AssetGlob"/>),
    /// <paramref name="seeds"/> the FaceGen one, <paramref name="wholeSelection"/> <see cref="AssetArtifact"/>'s never-a-window <c>to_file=</c> disposition,
    /// and <paramref name="provider"/> the one provider whose files <paramref name="under"/> walks (all of them when no under=, paths= or formids= is given) and every row is read against.</summary>
    public AssetStatusData AssetStatus(
        IReadOnlyList<string> relPaths,
        IReadOnlyList<string>? under,
        int limit,
        int offset,
        IReadOnlyList<FaceGenSeed>? seeds,
        bool wholeSelection,
        string? provider = null,
        bool links = false,
        FaceSources? faceSources = null,
        FileExclusion? exclude = null,
        TextureAsk? texture = null)
    {
        var capture = CaptureForSelection(seeds, faceSources);
        var captured = capture.Captured;
        var view = captured.View; var warnings = captured.Warnings; var profileName = captured.ProfileName;
        // A copy pole naming no provider would read every row as not provided, so it is refused by name, as provider= is.
        if (texture is { Copies: TextureCopies.Named, Named: { } copyOf }
            && FileSelection.UnknownProvider(capture, copyOf, "source_provider",
                   $"error: source_provider='{copyOf}' is not a provider in the active order; name an " +
                   "enabled mod folder, 'overwrite', 'Data' or an active archive's filename, or pass '" +
                   AssetSourceChoice.WinnerToken + "' or '" + AssetSourceChoice.AllToken + "'.") is { } unknownCopy)
            return new AssetStatusData(Array.Empty<AssetPathResult>(), view.BsaFailures, view.RootFailures,
                                       view.ReadIncomplete, warnings, profileName, Refusal: unknownCopy);
        // The bound is on what this call RESOLVES: a window's walk runs to the end, while a whole-selection resolve stops the enumeration the moment it would cross it.
        bool wholeIsResolved = wholeSelection || limit <= 0;
        var chosen = FileSelection.Select(capture, relPaths, under, provider, wholeIsResolved ? MaxAssetPaths : null, exclude: exclude);
        if (chosen.Refusal is { } unknown)
            return new AssetStatusData(Array.Empty<AssetPathResult>(), view.BsaFailures, view.RootFailures,
                                       view.ReadIncomplete, warnings, profileName, Refusal: unknown);
        provider = chosen.Provider;
        var notes = chosen.Notes;
        var selected = chosen.Entries;
        if (chosen.StoppedAt is { } stoppedAt)
            return new AssetStatusData(Array.Empty<AssetPathResult>(), view.BsaFailures, view.RootFailures,
                                       view.ReadIncomplete,
                                       warnings, profileName, notes, selected.Count, Math.Max(offset, 0),
                                       Math.Max(limit, 0),
                                       RenderBudget.RefuseAssetPaths(new AssetPathBound(MaxAssetPaths), stoppedAt,
                                                                     wholeSelection, atLeast: true)!);

        // The texture form reads .dds files only; the rest are counted, not windowed, so a page holds textures alone.
        int notDds = 0;
        if (texture is not null)
        {
            var kept = selected.Where(s => s.Error is not null || TextureCopyReader.IsTexture(s.Path ?? "")).ToList();
            notDds = selected.Count - kept.Count;
            selected = kept;
        }
        var total = selected.Count;
        var start = wholeSelection ? 0 : Math.Min(Math.Max(offset, 0), total);
        var window = wholeSelection
            ? selected
            : selected.Skip(start).Take(limit > 0 ? limit : int.MaxValue).ToList();

        // The declared cost, stated before a path is resolved: past the bound the call says what it would have spent.
        int toResolve = window.Count(s => s.Error is null)
                      + (window.Count > 0 && window[^1].PairPath is { } lastPair
                         && (window.Count < 2 || !string.Equals(lastPair, window[^2].Path, StringComparison.OrdinalIgnoreCase))
                         ? 1 : 0);
        // A refusal of the counted window: nothing resolved, the window's numbers kept so the advice can repeat them.
        AssetStatusData Refused(string why) =>
            new(Array.Empty<AssetPathResult>(), view.BsaFailures, view.RootFailures, view.ReadIncomplete,
                warnings, profileName, notes, total, Math.Max(offset, 0), Math.Max(limit, 0), why);
        if (RenderBudget.RefuseAssetPaths(new AssetPathBound(MaxAssetPaths), toResolve, wholeSelection) is { } tooBig)
            return Refused(tooBig);
        // A path the resolver will not take (.., drive-rooted) has no copy; its row says why below.
        int Copies(string p, TextureAsk ask)
        {
            try { return TextureCopyReader.Chosen(view.ResolveForPlacement(p), ask).Count; }
            catch (ArgumentException) { return 0; }
        }
        // Pixel work is bounded by the copies it would decode, counted before any is read: the ones the form reads.
        if (texture is { Pixels: true })
        {
            int copies = window.Where(s => s.Error is null).Sum(s => Copies((s.Path ?? "").Trim(), texture));
            if (copies > TextureAsk.PixelCopies) return Refused(TextureAsk.PixelRefusal(copies, wholeSelection));
        }
        // The images are laid out from the copies' headers and held to the caps before any copy is decoded.
        var reader = texture is null ? null : new TextureCopyReader(view, texture);
        var plans = new Dictionary<int, TextureImages>();
        if (texture is { Images: not null })
        {
            for (int i = 0; i < window.Count; i++)
            {
                if (window[i].Error is not null) continue;
                var p = (window[i].Path ?? "").Trim();
                var (plan, cropRefusal) = TextureImages.Plan(p, reader!.Heads(p), texture);
                if (cropRefusal is not null) return Refused(cropRefusal);
                if (plan is not null) plans[i] = plan;
            }
            if (TextureImageCaps.Refusal(plans.Values.Sum(p => p.Pngs), plans.Values.Sum(p => p.RawBytes), wholeSelection) is { } capped)
                return Refused(capped);
        }

        // A TWO-ENTRY lookaside, not a call-scoped memo: a pair's halves are adjacent, so one row of history gives the identical dedup at O(1) retention.
        string? seenA = null, seenB = null;
        AssetHit? seenAHit = null, seenBHit = null;
        AssetHit Resolve(string p)
        {
            if (seenA is not null && string.Equals(p, seenA, StringComparison.OrdinalIgnoreCase)) return seenAHit!;
            if (seenB is not null && string.Equals(p, seenB, StringComparison.OrdinalIgnoreCase)) return seenBHit!;
            return view.Resolve(p);
        }

        var results = new List<AssetPathResult>(window.Count);
        using var heads = links ? NewHeadDraws() : null;
        heads?.Expect(window.Select(s => s.Path));
        foreach (var sel in window)
        {
            var p = (sel.Path ?? "").Trim();
            if (sel.Error is not null) { results.Add(new AssetPathResult(p, null, sel.Error, null, sel.FormId)); continue; }
            try
            {
                var hit = Resolve(p);
                // Only on ABSENT, and only VERIFIED prefixes: a path taken off a record is stored relative to its root folder.
                var suggest = hit.Exists ? Array.Empty<string>()
                                         : AssetPathHint.VerifiedPrefixes(view, p, AssetPathHint.AssetRoots);
                var pair = sel.PairPath is null ? null : Resolve(sel.PairPath);
                var row = new AssetPathResult(p, hit, null, suggest, sel.FormId, sel.Slot, sel.PairPath, pair)
                          { Standing = ProviderStandings.Of(hit, provider), FaceNote = sel.FaceNote };
                if (links && hit.Exists && p.EndsWith(".nif", StringComparison.OrdinalIgnoreCase))
                {
                    var (read, readErr) = ResolveLinks(view, MeshLinks(view, view.ResolveForPlacement(p).Sources[0], p), heads!);
                    row = row with { Links = read, LinksError = readErr };
                }
                results.Add(row);
                seenA = p; seenAHit = hit;
                seenB = sel.PairPath; seenBHit = pair;
            }
            catch (ArgumentException ex) { results.Add(new AssetPathResult(p, null, ex.Message, null, sel.FormId)); }   // bad path → per-path note, never a batch failure
        }
        // The texture form's copies, one path at a time off the same view, so a row never holds a copy's bytes.
        TextureAnswer? textures = null;
        if (texture is not null)
        {
            textures = new TextureAnswer(texture,
                results.Select((r, i) => r.Error is { } e ? [TextureCopyReader.Failed(r.RelPath, 0, e)]
                                                          : reader!.Read(r.RelPath, plans.GetValueOrDefault(i))).ToList(),
                notDds);
        }
        // Root failures are read AFTER the reads that fill them; warnings and profile name are the capture's, pinned with the view.
        return new AssetStatusData(results, view.BsaFailures, view.RootFailures, view.ReadIncomplete,
                                   warnings, profileName,
                                   notes, total, Math.Max(offset, 0),    // the offset ASKED for, so a past-the-end page can say so
                                   Math.Max(limit, 0),                   // the limit ASKED for, so the next-page advice repeats it
                                   Provider: provider, Texture: textures);
    }

    /// <summary>The Data path each site loads resolved against the load order, whatever copy the links were read from, and
    /// on a FaceGen head's slot 6 whether an NPC draws the head: the one resolve asset_status links= and nif_inspect's
    /// paths section share.</summary>
    static (IReadOnlyList<ResolvedNifLink>? Links, string? Error) ResolveLinks(AssetResolver.AssetView view, (IReadOnlyList<NifLink>? Links, string? Error) read, HeadDraws heads)
        => read.Links is not { } links ? (null, read.Error)
         : (links.Select(l => new ResolvedNifLink(l, l.Loads is { } d ? view.Resolve(d) : null, l.Face is { } f ? heads.Of(f) : null)).ToList(), null);

    /// <summary>A call's reader of whether an NPC draws a FaceGen head (<see cref="FaceGenCheck.NpcAt"/>), off the call's
    /// index taken at the first head asked about, so a call that meets no head reads no record.</summary>
    internal HeadDraws NewHeadDraws() => new(() => { var r = _host.Resolver; return (r, r.Capture()); });

    /// <summary>See <see cref="NewHeadDraws"/>. Holds the overlay session its NPC reads open until disposed.</summary>
    internal sealed class HeadDraws(Func<(LoadOrderResolver Resolver, LoadOrderResolver.IndexView View)> capture) : IDisposable
    {
        readonly Lazy<(LoadOrderResolver? Resolver, LoadOrderResolver.IndexView View, string? Error)> _index = new(() =>
        {
            try { var (r, v) = capture(); return (r, v, null); }
            catch (Exception ex) { return (null, default, ex.Message); }
        });
        LoadOrderResolver.OverlaySession? _session;
        readonly List<FaceGenHeadKey> _expected = new();
        readonly Dictionary<string, Func<FormKey, IMajorRecordGetter?>> _read = new(StringComparer.OrdinalIgnoreCase);

        static string Key(FaceGenHeadKey h) => h.Plugin + "|" + h.Local.ToString("X6");

        /// <summary>The meshes this call will read: the first head asked about reads the NPCs of every one at a key at once.</summary>
        internal void Expect(IEnumerable<string?> meshPaths)
        {
            foreach (var p in meshPaths)
                if (NifLinks.HeadAt(p) is { } h) _expected.Add(h);
        }

        internal HeadDraw Of(FaceGenHeadKey head)
        {
            if (_index.Value is not { Resolver: { } r, View: var v }) return new(null, _index.Value.Error);
            // A plugin excluded as unreadable that touches the key may hold the NPC, so no answer is given for it.
            if (v.ContainsPlugin(head.Plugin)
                && v.ExcludedTouchers(new FormKey(ModKey.FromFileName(head.Plugin), head.Local)) is { Count: > 0 } by)
                return new(null, by.Count == 1 ? $"{by[0]} defines or overrides this FormID and was excluded as unreadable"
                                               : $"{string.Join(", ", by)} define or override this FormID and were excluded as unreadable");
            // The head's own plugin, excluded and not named above (one that would not open lists no keys), may hold the NPC too.
            if (v.ExcludedPlugins.ContainsKey(head.Plugin))
                return new(null, $"{head.Plugin} was excluded as unreadable, so whether it defines this FormID was not read");
            try
            {
                if (!_read.TryGetValue(Key(head), out var winners)) winners = Gather(r, v, head);
                return new(FaceGenCheck.NpcAt(v, head.Plugin, head.Local, winners), null);
            }
            catch (Exception ex) { return new(null, $"its record was not read: {ex.Message}"); }
        }

        /// <summary>One read of the winning NPC bodies of <paramref name="head"/> and every expected head not yet read, so
        /// each plugin's NPCs are walked once however many heads the call meets.</summary>
        Func<FormKey, IMajorRecordGetter?> Gather(LoadOrderResolver r, LoadOrderResolver.IndexView v, FaceGenHeadKey head)
        {
            var heads = _expected.Where(h => !_read.ContainsKey(Key(h))).Append(head).ToList();
            var wanted = new HashSet<FormKey>();
            // NpcAt asks for a body only at a key the index says could be an NPC, so this collects exactly the keys it will ask.
            foreach (var h in heads) FaceGenCheck.NpcAt(v, h.Plugin, h.Local, k => { wanted.Add(k); return null; });
            var winners = BodyGather.Winners(v, _session ??= r.OpenSession(), wanted);
            foreach (var h in heads) _read[Key(h)] = winners;
            _expected.Clear();
            return winners;
        }

        public void Dispose() => _session?.Dispose();
    }

    /// <summary>The one capture a <see cref="FileSelection"/> reads: the call's asset view, <paramref name="seeds"/> as
    /// given and, when they name an NPC, the face door's answers over the pin taken with it, or why the load order could
    /// not be read.</summary>
    internal SelectionCapture CaptureForSelection(
        IReadOnlyList<FaceGenSeed>? seeds, FaceSources? faceSources)
    {
        // formids= reads each NPC's record, so it takes the index with the assets; a call with none reads no record.
        var npcKeys = (seeds ?? Array.Empty<FaceGenSeed>()).Where(s => s.Error is null && s.Key is not null).Select(s => s.Key!.Value).ToList();
        if (npcKeys.Count == 0) return new SelectionCapture(_host.CaptureAssets(), seeds, null, null);   // the view is pinned and handle-free, so the body runs outside the gate
        try
        {
            var (pin, assets) = _host.CapturePinAndAssets(null);
            return new SelectionCapture(assets, seeds, Faces(pin, assets, npcKeys, faceSources), null);
        }
        catch (Exception ex)
        {
            // Every formids= row says why it has no pair; the asset rows still answer off the VFS.
            return new SelectionCapture(_host.CaptureAssets(), seeds, null, $"the load order could not be read: {ex.Message}");
        }
    }

    /// <summary>The face door's answer for each NPC key: the records, their templates and races read through
    /// <paramref name="pin"/> a round per hop, so a whole-order list costs a few batched reads. With
    /// <paramref name="sources"/>, the lane's own record sources are read in their order, first hit (place's and
    /// nif_inspect's winners first, the walk's from_source= as given; docs/architecture/assets.md, One FaceGen answer
    /// per NPC); without, the winners alone. The SkyPatcher layer of <paramref name="captured"/> is the face links.</summary>
    Dictionary<FormKey, NpcFaceAnswer> Faces(LoadOrderService.ViewPin pin, AssetCapture captured, IEnumerable<FormKey> keys, FaceSources? sources)
    {
        var roots = captured.Roots;
        using var session = pin.Resolver.OpenSession();
        var link = FaceLinks(captured, pin.View, session);
        var overlays = new List<IDisposable>();
        try
        {
            Func<IReadOnlyCollection<FormKey>, Func<FormKey, IMajorRecordGetter?>> winners = k => BodyGather.Winners(pin.View, session, k);
            var want = keys.Distinct().ToList();
            var faces = new Dictionary<FormKey, NpcFaceAnswer>();
            var round = winners;
            SourceChain? chain = null;
            string? chainErr = null;
            var unopened = new HashSet<FormKey>();
            SourceChain? Chain() => chain ?? (chainErr is not null ? null
                : chain = _host.BuildWalkSources(pin.View, session, roots, sources!.Poles, overlays, out chainErr, sources.Param));
            if (sources is { Poles.Count: > 0 } && !SourcePoles.IsWinner(sources.Poles[0]))
            {
                if (Chain() is not { } first)
                {
                    foreach (var k in want) faces[k] = NpcFaceAnswer.Fail(k, $"its record sources were not opened: {chainErr}");
                    return faces;
                }
                round = MemberReads.Through(first, winners);
            }
            else if (sources is { Poles.Count: > 0 })
                // Winner first: the sources are opened only for keys the winners miss, so an in-order NPC never opens them.
                round = ks =>
                {
                    var won = winners(ks);
                    var missed = ks.Where(k => { try { return won(k) is null; } catch (Exception) { return false; } }).ToHashSet();
                    if (missed.Count == 0) return won;
                    if (Chain() is not { } c)
                    {
                        unopened.UnionWith(missed);
                        return k => missed.Contains(k) ? throw new InvalidOperationException($"its record sources were not opened: {chainErr}") : won(k);
                    }
                    var off = MemberReads.Through(c, winners)(missed);
                    return k => missed.Contains(k) ? off(k) : won(k);
                };
            var reads = new RoundReads(round);
            reads.Read(want);
            reads.FaceInputs(want.Select(k => reads.Peek(k).Body).OfType<INpcGetter>(), link);
            var door = new NpcFace(reads.Get, sources is null ? NpcFace.Unset : UnsetFor(sources.Poles, sources.Unset), link);
            foreach (var k in want)
            {
                if (unopened.Contains(k)) { faces[k] = NpcFaceAnswer.Fail(k, $"its record sources were not opened: {chainErr}"); continue; }
                // A key whose plugin the index could not read is not one nothing defines: said with the plugin's reason.
                if (reads.Peek(k).Body is null && pin.View.ExcludedPlugins.TryGetValue(k.ModKey.FileName, out var unread))
                { faces[k] = NpcFaceAnswer.Fail(k, $"its plugin {k.ModKey.FileName} was not read: {unread}"); continue; }
                try { faces[k] = door.Of(k, reads.Get(k)); }
                catch (Exception ex) { faces[k] = NpcFaceAnswer.Fail(k, $"its record was not read: {ex.Message}"); }
            }
            return faces;
        }
        finally { foreach (var o in overlays) { try { o.Dispose(); } catch { /* releasing the off-order overlays */ } } }
    }

    /// <summary>The face door's answer for each NPC key over the current view (formids=, place formid=), read through
    /// <paramref name="sources"/> too when the lane has any, or why the load order could not be read.</summary>
    public (IReadOnlyDictionary<FormKey, NpcFaceAnswer>? Faces, string? Error) NpcFaces(IReadOnlyCollection<FormKey> keys, FaceSources? sources = null)
    {
        try { var (pin, captured) = _host.CapturePinAndAssets(null); return (Faces(pin, captured, keys, sources), null); }
        catch (Exception ex) { return (null, $"the load order could not be read: {ex.Message}"); }
    }

    /// <summary>place's off-order face source: the plugins of the <paramref name="into"/> patch, where a clone copy wrote
    /// waits until it is enabled; null with no into= or a folder that does not resolve, which the placement refuses itself.</summary>
    public FaceSources? IntoFaceSources(string? into)
    {
        if (string.IsNullOrWhiteSpace(into)) return null;
        try { return PluginSources(OutputLocations.ResolveOwnedPatchFolder(_host.ConfiguredRoots().Roots, into, needEsp: false), "into", "the into= patch"); }
        catch (Exception) { return null; }
    }

    /// <summary>nif_inspect's off-order face source: the plugins a <paramref name="provider"/> mod folder ships, enabled or
    /// not; null for any other provider, whose plugins are the order's.</summary>
    public FaceSources? ProviderFaceSources(string? provider)
    {
        if (string.IsNullOrWhiteSpace(provider)) return null;
        try { return PluginSources(LooseListings.OnDisk(_host.ConfiguredRoots().Roots.ModsDir, provider.Trim()), "source_provider", $"source_provider '{provider.Trim()}'"); }
        catch (Exception) { return null; }
    }

    /// <summary>The plugin files at a folder's root after the winners, or null when it holds none.</summary>
    static FaceSources? PluginSources(string folder, string param, string named)
    {
        if (!Directory.Exists(folder)) return null;
        var plugins = Directory.EnumerateFiles(folder)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".esp" or ".esm" or ".esl")
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        return plugins.Count == 0 ? null
             : new FaceSources(plugins.Prepend(SourcePoles.Winner).ToList(), param, $"no plugin in this order or {named} defines it");
    }

    // ---- SKSE-plugin-layer visibility: the DLLs, configs, winning provider and each DLL's declared manifest ----

    /// <summary>Inventory the SKSE-plugin layer as the active order resolves it: every .dll and every config at any
    /// depth under Data\SKSE\Plugins, with the mod that wins each and every DLL's declared manifest. Every file is
    /// accounted for and the subfolder group is derived, never a hardcoded framework list; what stops a DLL loading
    /// is the static-load rule in docs/architecture/skse-layer.md.</summary>
    /// <param name="peekFilter">When non-null, a matching DLL entry is also string-scanned; per-DLL, because the scan reads the whole image.</param>
    public SkseInventoryData SkseInventory(string? peekFilter)
    {
        var captured = _host.CaptureAssets();   // build/refresh the asset resolver under the gate, ONCE
        var view = captured.View; var warnings = captured.Warnings; var profileName = captured.ProfileName; var profileDir = captured.Roots.ProfileDir;
        // The plugin names a peek's cross-check adjudicates against, skipped entirely without peek=. The set is what
        // the game loads: plugins.txt entries plus the force-loaded base and CC masters, which never appear there.
        IReadOnlySet<string>? activePlugins = null;
        if (peekFilter is { Length: > 0 })
        {
            var compWarnings = new List<string>();
            activePlugins = PeekPluginSet(Mo2LoadOrder.ReadComposition(profileDir, compWarnings));
            if (compWarnings.Count > 0) warnings = [.. warnings, .. compWarnings];
        }
        // Outside the gate: the view is pinned and handle-free, so this cannot race a refresh into wrongness.
        const string pre = "SKSE\\Plugins\\";
        var dlls = new List<SkseFileEntry>();
        var configs = new List<SkseFileEntry>();
        var modVersions = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);   // mod root → its meta.ini version, read once per mod
        int otherFiles = 0;
        foreach (var rel in view.EnumerateUnder("SKSE\\Plugins").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var ext = Path.GetExtension(rel).ToLowerInvariant();
            bool isDll = ext is ".dll";
            bool isConfig = ext is ".ini" or ".toml" or ".json" or ".yaml" or ".yml";
            if (!isDll && !isConfig) { otherFiles++; continue; }  // content/other (.hkx/.txt/.pdb/…) — counted, not listed

            string group = SkseGroupOf(rel, pre);                 // "" = top-level; else the immediate subfolder (the derived group key)
            var place = view.ResolveForPlacement(rel);
            var providers = place.Sources
                .Select(s => new SkseProvider(s.ProviderName, KindLabel(s.Kind)))   // shared kind→label helper (explicit switch, never a defaulted "loose")
                .ToList();
            var winner = place.Sources.Count > 0 ? place.Sources[0] : null;

            if (isDll)
            {
                SksePluginReader.SksePluginInfo? info = null;
                string? modVersion = null;
                string? note = null;
                if (winner is { Kind: AssetKind.Loose, LooseFilePath: { } path })
                {
                    info = SksePluginReader.Read(path);           // the winning loose copy
                    // What MO2 recorded for the mod that ships it, read once per mod, and only for a DLL that IS an SKSE plugin.
                    if (info.Kind is SksePluginReader.SksePluginKind.Modern or SksePluginReader.SksePluginKind.LegacyQuery
                        && Mo2ModMeta.ModRootForLooseFile(path, rel) is { } modRoot)
                    {
                        if (!modVersions.TryGetValue(modRoot, out modVersion))
                            modVersions[modRoot] = modVersion = Mo2ModMeta.Read(LooseListings.OnDisk(modRoot, "meta.ini"))?.Version;
                    }
                }
                else if (winner is null) note = "no active mod provides this DLL";
                else note = "provided ONLY inside a BSA — the SKSE loader scans loose Data\\SKSE\\Plugins only, so this DLL will not load";
                if (group.Length > 0 && note is null)
                    note = $"in subfolder '{group}' — NOT on SKSE's loader path (scans SKSE\\Plugins\\*.dll top-level only); a bundled/parent-loaded DLL, not a plugin SKSE loads";
                var entry = new SkseFileEntry(rel, Path.GetFileName(rel), group, providers, info, note, ModVersion: modVersion);
                // String peek only for a loose winner — the copy SKSE would load (docs/architecture/skse-layer.md).
                if (peekFilter is { Length: > 0 } && entry.MatchesDll(peekFilter)
                    && winner is { Kind: AssetKind.Loose, LooseFilePath: { } peekPath })
                    entry = entry with { Peek = SksePeek.Scan(peekPath) };
                dlls.Add(entry);
            }
            else
                configs.Add(new SkseFileEntry(rel, Path.GetFileName(rel), group, providers, null, null));
        }
        return new SkseInventoryData(dlls, configs, otherFiles, _host.InstalledGameRuntime(), view.BsaFailures, view.RootFailures,
            view.ReadIncomplete, warnings, profileName, activePlugins, peekFilter is { Length: > 0 });
    }

    /// <summary>Why a loose, loader-scoped SKSE plugin DLL statically cannot load, or null; the rule and its blocker chain are in docs/architecture/skse-layer.md.</summary>
    internal static string? LooseDllBlocker(SksePluginReader.SksePluginInfo info, Func<string, bool> resolvable)
    {
        if (info.Kind == SksePluginReader.SksePluginKind.Unreadable) return $"not a readable SKSE plugin ({info.Note})";
        if (info.Is64Bit == false) return "a 32-bit image — cannot load in Skyrim SE/AE";
        return SksePluginReader.DebugCrtBlocker(info, resolvable);
    }

    /// <summary>The plugin names a peek adjudicates an embedded reference against — active plus the force-loaded
    /// implicit masters. Returns null, never a partial set, when the answer is unknowable.</summary>
    internal static IReadOnlySet<string>? PeekPluginSet(Mo2Composition comp)
    {
        if (comp.OrderedPluginNames.Count == 0) return null;   // no loadorder.txt ⇒ the implicit masters are unknowable, not absent
        var set = new HashSet<string>(comp.ActivePluginNames, StringComparer.OrdinalIgnoreCase);
        set.UnionWith(comp.ImplicitPluginNames);
        return set.Count > 0 ? set : null;
    }

    /// <summary>The immediate subfolder under SKSE\Plugins a file sits in ("" = top level) — the DERIVED grouping key, since a hardcoded framework list would miscategorize anything not on it.</summary>
    static string SkseGroupOf(string rel, string pre)
    {
        if (!rel.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) return "";
        int slash = rel.IndexOf('\\', pre.Length);
        return slash < 0 ? "" : rel.Substring(pre.Length, slash - pre.Length);
    }

    // ---- SKSE config audit: the form references SKSE-plugin configs declare, against the real records ----

    /// <summary>Per-file byte cap for the config scan: a larger config is a named skip, so 16 MB trips only on content mislabeled as a config.</summary>
    const long SkseConfigSizeCap = 16L * 1024 * 1024;

    /// <summary>Audit the SKSE-plugin config layer: read each config's winning copy, extract the form references and
    /// plugin gates it declares, and resolve each into a verdict. Framework-agnostic but for SkyPatcher's INIs, which
    /// the layer tool reads and this audit leaves out; two captures pin the scan.</summary>
    public SkseConfigAuditData SkseConfigAudit()
    {
        // One gate hold for both captures, so a rebuild cannot pair a config read from one build against an index from the next.
        var (captured, index) = _host.CaptureAssetsAndIndex();   // the index is a pure snapshot: ContainsPlugin / ResolveWinner read only this build
        var view = captured.View; var warnings = captured.Warnings; var profileName = captured.ProfileName;

        const string pre = "SKSE\\Plugins\\";
        var files = new List<SkseConfigFileAudit>();
        foreach (var rel in view.EnumerateUnder("SKSE\\Plugins").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var ext = Path.GetExtension(rel).ToLowerInvariant();
            if (ext is not (".ini" or ".toml" or ".json" or ".yaml" or ".yml")) continue;   // configs only (DLLs/content are SkseInventory's)
            if (SkyPatcherDiscovery.IsSkyPatcherIni(rel)) continue;   // SkyPatcher's INIs are the layer tool's to read

            string group = SkseGroupOf(rel, pre);
            var place = view.ResolveForPlacement(rel);
            var winner = place.Sources.Count > 0 ? place.Sources[0] : null;
            var providers = place.Sources.Select(s => new SkseProvider(s.ProviderName, KindLabel(s.Kind))).ToList();

            string? readError = null;
            string text = "";
            ReadOnlyMemory<byte> utf8 = default;
            if (winner is null)
                readError = "no active mod provides this config";   // shouldn't happen for an enumerated file — named, not assumed
            else if (winner.Kind == AssetKind.Loose && winner.LooseFilePath is { } lp && File.Exists(lp) && new FileInfo(lp).Length > SkseConfigSizeCap)
                readError = OverCapNote(new FileInfo(lp).Length);
            else
            {
                var (bytes, err) = view.ReadSource(winner);
                if (err is not null) readError = err;
                else if (bytes!.Length > SkseConfigSizeCap) readError = OverCapNote(bytes.Length);
                else { text = DecodeConfigText(bytes); utf8 = Utf8Body(bytes); }
            }

            // Path-segment gates come from the relPath, so they surface even when the file could not be read.
            var extracted = SkseConfigReferenceExtractor.Extract(rel, readError is null ? text : "", readError is null ? utf8 : default, out var multiLine);
            var audited = new List<SkseAuditedRef>(extracted.Count);
            foreach (var r in extracted) audited.Add(Adjudicate(r, index));

            files.Add(new SkseConfigFileAudit(rel, Path.GetFileName(rel), group,
                winner?.ProviderName, providers.Count, providers, audited, readError, multiLine,
                ArchiveOnly: winner is { Kind: AssetKind.Bsa }));   // a loose copy always outranks an archive's
        }
        return new SkseConfigAuditData(files, files.Count, view.BsaFailures, view.RootFailures, view.ReadIncomplete, warnings, profileName);
    }

    /// <summary>Resolve one extracted reference into a verdict: a path-segment gate is plugin-presence only, a form token also checks the record exists. Never speculates about runtime behavior.</summary>
    internal static SkseAuditedRef Adjudicate(SkseConfigRef r, LoadOrderResolver.IndexView index)   // internal: a test drives it over a synthetic order
    {
        if (r.Unparseable is not null)
            return new SkseAuditedRef(r, SkseRefVerdict.Unparseable, r.Unparseable);

        if (!index.ContainsPlugin(r.Plugin))
            return new SkseAuditedRef(r, SkseRefVerdict.PluginMissing, $"'{r.Plugin}' is not in the active load order");

        if (r.Shape == SkseRefShape.PathSegmentGate)
            return new SkseAuditedRef(r, SkseRefVerdict.Ok, null);   // gate satisfied — the plugin is present

        if (!ModKey.TryFromNameAndExtension(r.Plugin, out var mk))
            return new SkseAuditedRef(r, SkseRefVerdict.Unparseable, $"'{r.Plugin}' is not a valid plugin name");
        var fk = new FormKey(mk, r.LocalId!.Value);
        if (index.ResolveWinner(fk) is not null)
            return new SkseAuditedRef(r, SkseRefVerdict.Ok, FormIdToken.Of(fk));
        return EngineImplicit.TryDescribe(fk, out _, out var engineEid)   // hardcoded by the engine, so the index may not hold it
            ? new SkseAuditedRef(r, SkseRefVerdict.Ok, $"{FormIdToken.Of(fk)} ({engineEid}, engine-implicit)")
            : new SkseAuditedRef(r, SkseRefVerdict.Dangling, $"{FormIdToken.Of(fk)} resolves to no record in '{r.Plugin}'");
    }

    /// <summary>A config's UTF-8 bytes past a UTF-8 BOM, or empty under a UTF-16/32 BOM, where the JSON walk reads the decoded text instead.</summary>
    static ReadOnlyMemory<byte> Utf8Body(byte[] b) =>
        b is [0xEF, 0xBB, 0xBF, ..] ? b.AsMemory(3) : b is [0xFE, 0xFF, ..] or [0xFF, 0xFE, ..] or [0, 0, 0xFE, 0xFF, ..] ? default : b;

    /// <summary>Decode a config's bytes, honoring a BOM when present and defaulting to UTF-8, which the config formats are in practice.</summary>
    static string DecodeConfigText(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes);
        using var sr = new StreamReader(ms, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return sr.ReadToEnd();
    }

    /// <summary>The over-cap skip note; the size carries one decimal, so a 16.4 MB file does not read "16 MB (> 16 MB cap)".</summary>
    static string OverCapNote(long len) =>
        $"config is {len / (1024.0 * 1024):0.0} MB (> {SkseConfigSizeCap / (1024 * 1024)} MB cap) — not scanned";

    // ---- Native-function pairing audit: the native Papyrus functions the order declares, against the DLLs ----

    /// <summary>Audit the declaration-to-implementation pairing of every native Papyrus class in the order: one pass
    /// over the winning .pex files for native-flagged declarations, one over SKSE\Plugins for each mod's DLL
    /// candidates, then an evidence ladder per third-party class — same-mod DLL, chain DLL, or UNPAIRED, which is a
    /// verify flag and never "broken". A class whose chain includes an official archive is ENGINE; a third-party class
    /// whose winning provider also provides an ENGINE class is SKSE CORE. An unreadable .pex is a named entry.</summary>
    public NativePairingAuditData NativePairingAudit()
    {
        // Archives and enabled mods are the same build as the view, so the loader scan below walks the mod set the view describes, never a second unpinned profile read.
        var captured = _host.CaptureAssets();
        var view = captured.View; var warnings = captured.Warnings; var profileName = captured.ProfileName;
        var archives = captured.Archives; var enabledMods = captured.EnabledMods;

        // ---- the official-archive set: the ENGINE anchor. Keyed by filename, because a BSA provider's name IS the archive filename. ----
        var officialArchives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var baseMasters = Mutagen.Bethesda.Plugins.Implicits.Get(Mutagen.Bethesda.GameRelease.SkyrimSE).BaseMasters;
        foreach (var a in archives)
            if (IsOfficialArchive(a, baseMasters))
                officialArchives.Add(Path.GetFileName(a.Path));

        // Pairing identity needs the MOD that ships an archive, not the archive filename, or a mod whose scripts ride its own BSA reads as UNPAIRED.
        var archiveShipper = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in archives)
            if (PluginPaths.LayerOfInstallPath(a.Path, captured.Roots) is { } shipper)
                archiveShipper[Path.GetFileName(a.Path)] = shipper;

        // ---- DLL candidates: one SKSE\Plugins pass. A mod "ships" a DLL when it appears anywhere in that file's
        //      chain; a winner that PE-reads as NotSkse is a bundled dependency, not a candidate. ----
        const string skseRootPre = "SKSE\\Plugins\\";
        var modDlls = new Dictionary<string, List<NativePairedDll>>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in view.EnumerateUnder("SKSE\\Plugins").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (!Path.GetExtension(rel).Equals(".dll", StringComparison.OrdinalIgnoreCase)) continue;
            string group = SkseGroupOf(rel, skseRootPre);
            var place = view.ResolveForPlacement(rel);
            var winner = place.Sources.Count > 0 ? place.Sources[0] : null;

            SksePluginReader.SksePluginInfo? info = null;
            string? blocker = null;
            if (winner is null) blocker = "no active mod provides it";
            else if (winner.Kind != AssetKind.Loose)
            {
                blocker = "provided only inside a BSA — the SKSE loader scans loose DLLs only, so it will not load";
                try
                {
                    // PE-screen the packed copy too: a packed NotSkse dependency must not count as a candidate.
                    if (view.ReadEntry(winner.ArchivePath!, winner.EntryPath) is { } bytes)
                        info = SksePluginReader.ReadBytes(Path.GetFileName(rel), bytes);
                }
                catch { /* unreadable archive rides the view's BsaFailures caveat; the candidate keeps its blocker */ }
                if (info?.Kind == SksePluginReader.SksePluginKind.NotSkse) continue;
            }
            else
            {
                info = SksePluginReader.Read(winner.LooseFilePath!);
                if (info.Kind == SksePluginReader.SksePluginKind.NotSkse) continue;   // bundled dependency — not a candidate
                blocker = LooseDllBlocker(info, SksePluginReader.IsSystemDllResolvable);
            }
            if (blocker is null && group.Length > 0)
                blocker = $"in subfolder '{group}' — not on SKSE's loader path (scans SKSE\\Plugins\\*.dll top-level only)";

            var dll = new NativePairedDll(rel, Path.GetFileName(rel), group, winner?.ProviderName, info, blocker);
            foreach (var src in place.Sources)
            {
                var mod = PairingIdentity(src, archiveShipper);
                if (!modDlls.TryGetValue(mod, out var list)) modDlls[mod] = list = new();
                if (!list.Any(d => d.RelPath.Equals(rel, StringComparison.OrdinalIgnoreCase))) list.Add(dll);
            }
        }

        // ---- the .pex sweep: each winner parsed off its loose file or through the view's archive reader. ----
        var pexPaths = view.EnumerateUnder("Scripts")
            .Where(p => Path.GetExtension(p).Equals(".pex", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();

        var natives = new System.Collections.Concurrent.ConcurrentBag<(string Rel, IReadOnlyList<HousecarlCore.NativeClassDecl> Decls)>();
        var unreadable = new System.Collections.Concurrent.ConcurrentBag<NativeUnreadablePex>();

        void ParsePex(string rel, string? provider, Func<Mutagen.Bethesda.Pex.PexFile> load)
        {
            try
            {
                var decls = HousecarlCore.NativePairing.ExtractNativeClasses(load());
                if (decls.Count > 0) natives.Add((rel, decls));
            }
            catch (Exception ex)
            {
                unreadable.Add(new NativeUnreadablePex(rel, provider, $"Mutagen cannot read it ({ex.GetType().Name}: {ex.Message}) — the known unreadable-pex class"));
            }
        }

        System.Threading.Tasks.Parallel.ForEach(pexPaths, rel =>
        {
            var place = view.ResolveForPlacement(rel);
            var winner = place.Sources.Count > 0 ? place.Sources[0] : null;
            if (winner is null) { unreadable.Add(new NativeUnreadablePex(rel, null, "enumerated but no active source provides it")); return; }
            if (winner.LooseFilePath is { } lp)
            {
                ParsePex(rel, winner.ProviderName, () => Mutagen.Bethesda.Pex.PexFile.CreateFromFile(lp, Mutagen.Bethesda.GameCategory.Skyrim));
                return;
            }
            var archive = Path.GetFileName(winner.ArchivePath!);
            byte[]? bytes;
            try { bytes = view.ReadEntry(winner.ArchivePath!, winner.EntryPath); }
            catch (Exception ex)
            {
                unreadable.Add(new NativeUnreadablePex(rel, winner.ProviderName, $"archive '{archive}' could not be read ({ex.GetType().Name}: {ex.Message})"));
                return;
            }
            if (bytes is null)
                unreadable.Add(new NativeUnreadablePex(rel, winner.ProviderName, $"vanished from '{archive}' between listing and read"));
            else
                ParsePex(rel, winner.ProviderName, () =>
                {
                    using var ms = new MemoryStream(bytes);
                    return Mutagen.Bethesda.Pex.PexFile.CreateFromStream(ms, Mutagen.Bethesda.GameCategory.Skyrim);
                });
        });

        // ---- classify and pair. Provenance keys on the enum-typed PlacementSource, never the render label. ----
        var native = natives.OrderBy(s => s.Rel, StringComparer.OrdinalIgnoreCase)
            .Select(s => (s.Rel, s.Decls, Sources: view.ResolveForPlacement(s.Rel).Sources))
            .ToList();

        // Pass 1: the SKSE-CORE rescue pool — every non-official pairing identity shipping a copy of an ENGINE class.
        // The rescue's residual edges are in docs/architecture/skse-layer.md.
        var engineProviders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in native)
            if (HasOfficialSource(s.Sources, officialArchives))
                foreach (var src in s.Sources)
                    if (!(src.Kind == AssetKind.Bsa && officialArchives.Contains(src.ProviderName)))
                        engineProviders.Add(PairingIdentity(src, archiveShipper));
        // "overwrite" is excluded from the rescue: a recompiled vanilla .pex there is routine, and letting it rescue
        // every orphan declaration copy would silence the flag this tool exists for. "Data" stays.
        engineProviders.Remove("overwrite");

        // Pass 2: build the entries (Classify carries the decision order: engine → ladder → rescue).
        var classes = new List<NativeClassEntry>();
        foreach (var s in native)
        {
            bool engine = HasOfficialSource(s.Sources, officialArchives);
            var identities = s.Sources.Select(src => PairingIdentity(src, archiveShipper)).ToList();
            var display = s.Sources.Select(src => new SkseProvider(src.ProviderName, KindLabel(src.Kind))).ToList();
            foreach (var d in s.Decls)
            {
                var (prov, rung, pairedMod, pairedDlls) = Classify(engine, identities, modDlls, engineProviders);
                classes.Add(new NativeClassEntry(s.Rel, d.ClassName, d.NativeFunctions, display,
                    prov, rung, pairedMod, pairedDlls));
            }
        }

        // Is an skse64 loader visible at all — the game root, or a mod's Root\ folder? Tri-state: a check that threw yields null, never a false absent.
        bool? loaderSeen;
        try
        {
            static bool LoaderIn(string dir) => Directory.Exists(dir)
                && (File.Exists(LooseListings.OnDisk(dir, "skse64_loader.exe"))
                    || Directory.EnumerateFiles(dir, "skse64_*.dll").Any());
            var gameDir = captured.Roots.DataDir.Length > 0 ? Path.GetDirectoryName(captured.Roots.DataDir.TrimEnd('\\', '/')) : null;
            loaderSeen = (gameDir is { Length: > 0 } && LoaderIn(gameDir))
                || (captured.Roots.ModsDir.Length > 0 && enabledMods.Any(m => LoaderIn(LooseListings.OnDisk(captured.Roots.ModsDir, m, "Root"))));
        }
        catch { loaderSeen = null; }

        return new NativePairingAuditData(classes, pexPaths.Count,
            unreadable.OrderBy(u => u.RelPath, StringComparer.OrdinalIgnoreCase).ToList(),
            loaderSeen, _host.InstalledGameRuntime(),
            view.BsaFailures, view.RootFailures, view.ReadIncomplete, warnings, profileName);
    }

    /// <summary>An archive is OFFICIAL — its scripts' natives are the engine's own — when it loads from the game INI's base block or is owned by a base master (Mutagen's implicit list, never a name list).</summary>
    internal static bool IsOfficialArchive(ActiveArchive a, IReadOnlyList<ModKey> baseMasters) =>
        a.OwningPlugin.Equals(ArchiveDiscovery.IniArchiveOwner, StringComparison.OrdinalIgnoreCase)   // ignore-case like every other archive compare — this must not hinge on the marker's casing
        || (ModKey.TryFromNameAndExtension(a.OwningPlugin, out var mk) && baseMasters.Contains(mk));

    /// <summary>True when any source in a file's chain is an official archive — the ENGINE provenance test, keyed on the <see cref="AssetKind"/> enum, never the render label.</summary>
    internal static bool HasOfficialSource(IReadOnlyList<PlacementSource> sources, HashSet<string> officialArchives) =>
        sources.Any(s => s.Kind == AssetKind.Bsa && officialArchives.Contains(s.ProviderName));

    /// <summary>One source's PAIRING IDENTITY — the mod it means: a BSA translates to the mod shipping the archive.</summary>
    internal static string PairingIdentity(PlacementSource src, IReadOnlyDictionary<string, string> archiveShipper) =>
        src.Kind == AssetKind.Bsa && archiveShipper.TryGetValue(src.ProviderName, out var mod) ? mod : src.ProviderName;

    /// <summary>The pairing-evidence ladder for one third-party class, over the chain's identities winner first: the
    /// winning identity ships a candidate DLL, one deeper does, or nobody does (UNPAIRED). The descent past a dead
    /// candidate rides the static-load rule in docs/architecture/skse-layer.md. Structural, never semantic.</summary>
    internal static (NativePairingRung Rung, string? PairedMod, IReadOnlyList<NativePairedDll> Dlls) Ladder(
        IReadOnlyList<string> identities, IReadOnlyDictionary<string, List<NativePairedDll>> modDlls)
    {
        int firstAny = -1;
        for (int i = 0; i < identities.Count; i++)
        {
            if (!modDlls.TryGetValue(identities[i], out var dlls) || dlls.Count == 0) continue;
            if (dlls.Any(d => d.LoadBlocker is null))
                return (i == 0 ? NativePairingRung.SameMod : NativePairingRung.ChainMod, identities[i], dlls);
            if (firstAny < 0) firstAny = i;
        }
        if (firstAny >= 0)
            return (firstAny == 0 ? NativePairingRung.SameMod : NativePairingRung.ChainMod, identities[firstAny], modDlls[identities[firstAny]]);
        return (NativePairingRung.Unpaired, null, Array.Empty<NativePairedDll>());
    }

    /// <summary>The full per-class decision, in order: ENGINE, then the ladder, then the SKSE-CORE rescue for an
    /// UNPAIRED class whose winning identity also ships an ENGINE-class copy. Pairing evidence beats the rescue.</summary>
    internal static (NativeProvenance Provenance, NativePairingRung? Rung, string? PairedMod, IReadOnlyList<NativePairedDll> Dlls) Classify(
        bool engine, IReadOnlyList<string> identities,
        IReadOnlyDictionary<string, List<NativePairedDll>> modDlls, HashSet<string> engineProviders)
    {
        if (engine) return (NativeProvenance.Engine, null, null, Array.Empty<NativePairedDll>());
        var (rung, pairedMod, dlls) = Ladder(identities, modDlls);
        if (rung == NativePairingRung.Unpaired && identities.Count > 0 && engineProviders.Contains(identities[0]))
            return (NativeProvenance.SkseCore, null, null, Array.Empty<NativePairedDll>());
        return (NativeProvenance.ThirdParty, rung, pairedMod, dlls);
    }

    // ---- SkyPatcher distributor: the whole-layer scan. Read-only. The per-record replay is in SkyPatcherReplay.cs. ----

    /// <summary>Test seam: invoked in <see cref="SkyPatcherLayer"/> after the pin and before the asset capture; null in the product.</summary>
    internal Action? AfterSkyPatcherPinForGuard;

    /// <summary>Scan the whole SkyPatcher layer: every loose INI as the DLL reads it, the same-field SET collisions,
    /// and the three ITM classes including the no-op writes the per-record replay finds. Report-only.</summary>
    public SkyPatcherLayerData SkyPatcherLayer() => SkyPatcherLayer(d => d, lint: false);

    /// <summary>The layer scan handed to <paramref name="use"/> while its replay is open, so <see cref="SkyPatcherLayerData.Lint"/> resolves a line only when <paramref name="use"/> asks; the lookup is valid only inside it.</summary>
    /// <param name="skyPatcher">Read SkyPatcher's lines; false leaves its reports empty and its scan unselected.</param>
    /// <param name="spid">Read SPID's layer in the same replay context.</param>
    /// <param name="kid">Read KID's layer in the same replay context, after SPID's.</param>
    /// <param name="bos">Read BOS's layer in the same replay context, after KID's.</param>
    /// <param name="flm">Read FLM's layer in the same replay context, after BOS's.</param>
    /// <param name="filter">The call's filter=: SPID's, KID's, BOS's and FLM's lines resolve when one of the format's files matches it, or under a selector.</param>
    public T SkyPatcherLayer<T>(Func<SkyPatcherLayerData, T> use, bool lint = true, CancellationToken ct = default, SkyPatcherLineSelect? select = null,
                                bool skyPatcher = true, bool spid = false, string? filter = null, bool kid = false, bool bos = false, bool flm = false)
    {
        // No epoch is stamped: the INI layer is outside the index fingerprint, so a bare index epoch would overclaim.
        // One hold, one profile refresh: a warm asset build pairs with the pinned index; a cold one reads the profile itself.
        var (pin, captured) = _host.CapturePinAndAssets(AfterSkyPatcherPinForGuard);   // the seam is null in the product

        var view = pin.View;
        using var session = pin.Resolver.OpenSession();
        var replay = OpenSkyPatcherReplay(captured, view, session, out _)!;   // no draft, so never refused
        var assets = replay.Assets;
        var catalog = replay.Catalog;
        var fieldMap = replay.FieldMap;
        var scan = replay.Scan;
        // The selectors need only the build, so a refusal answers before the conflict and no-op scans run.
        Func<FormKey, bool>? wanted = null;
        string? selectNote = null;
        string[]? named = null;
        if (select is not null)
        {
            (wanted, selectNote, var refusal, named) = LineSelection(select, view);
            if (refusal is not null)
                return use(new SkyPatcherLayerData(scan, [], [], [], [], [], assets.RootFailures, scan.ReadIncomplete || assets.ReadIncomplete,
                    replay.AssetWarnings, replay.ProfileName) { SelectRefusal = refusal });
        }
        // SPID's lines are read after SkyPatcher's scans, so every SkyPatcher answer is built as it was before SPID was read.
        DistributorLayerData? Spid() => spid ? SpidLayer(replay, view, filter, wanted, named, select?.FormIds is not null, ct) : null;
        DistributorLayerData? Kid() => kid ? KidLayer(replay, view, filter, wanted, named, select?.FormIds is not null, ct) : null;
        DistributorLayerData? Bos() => bos ? BosLayer(replay, view, filter, wanted, named, select?.FormIds is not null, ct) : null;
        DistributorLayerData? Flm() => flm ? FlmLayer(replay, view, filter, wanted, named, select?.FormIds is not null, ct) : null;
        if (!skyPatcher)
            return use(new SkyPatcherLayerData(scan with { Folders = [], Notes = [] }, [], [], [], [], [], assets.RootFailures,
                scan.ReadIncomplete || assets.ReadIncomplete, replay.AssetWarnings, replay.ProfileName)
                { SkyPatcherRead = false, SelectNote = selectNote, Spid = Spid(), Kid = Kid(), Bos = Bos(), Flm = Flm() });
        var conflicts = new List<SkyPatcherConflicts.SkyPatcherConflict>();
        var itms = new List<SkyPatcherConflicts.SkyPatcherItm>();
        var duplicates = new List<SkyPatcherConflicts.SkyPatcherDuplicate>();
        foreach (var folder in scan.Folders)
        {
            var report = SkyPatcherConflicts.Detect(folder, catalog, fieldMap, replay.Forms);
            conflicts.AddRange(report.Conflicts);
            itms.AddRange(report.Itms);
            duplicates.AddRange(report.Duplicates);
        }

        // One line's lint, resolved when the render admits the line, not per record.
        bool incompleteStated = false;
        IReadOnlyList<string> LintOf(SkyPatcherDiscovery.FolderScan folder, SkyPatcherDiscovery.IniFile file, int i)
        {
            var (l, incomplete) = replay.LineLint(folder, new SkyPatcherOverlay.OrderedLine(file.RelPath, i + 1, file.Lines[i]));
            // A miss read off a table a plugin is missing from is not proof the name does not exist; said once, under the first such line.
            if (!incomplete || incompleteStated) return l;
            incompleteStated = true;
            return l.Append("a name above was looked up in an EditorID table missing a plugin, so it and any later miss may exist — "
                            + string.Join(" ", replay.Unreadable.Select(u => u.Message).Distinct())).ToList();
        }

        // ---- the TRUE-ITM scan: replay every explicitly-targeted record through the same per-record core the post-state
        //      read uses, and flag SET ops whose before == after. Broad (type-wide) lines see only the explicit targets ----
        var noOps = new List<SkyPatcherNoOpWrite>();
        var noOpNotes = new List<string>();
        {
            var targets = new HashSet<FormKey>();
            int broadLines = 0, unresolvedTargets = 0, failedReplays = 0;
            foreach (var folder in scan.Folders)
            {
                if (folder.Catalog is null || !folder.PatchingEnabled) continue;
                var eids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var ol in SkyPatcherDiscovery.OrderedLines(folder))
                    SkyPatcherConflicts.CollectExplicitPrimaryTargets(ol.Parsed, catalog, folder.Catalog, targets, eids, ref broadLines);
                var folderTypes = fieldMap.ForSubfolder(folder.Subfolder).Select(m => (string?)m.RecordType).ToList();
                foreach (var eid in eids)
                {
                    ct.ThrowIfCancellationRequested();
                    var rfk = RuntimeTargets.Resolve(eid, folderTypes, replay.Forms);
                    if (rfk is not null) targets.Add(rfk.Value); else unresolvedTargets++;
                }
            }
            int handedOver = 0;
            OrderedGather.ForEachGroup(view, session, targets, (bodies, asked) =>
            {
                handedOver += asked.Count;
                foreach (var fk in asked)
                {
                    ct.ThrowIfCancellationRequested();
                    // Only set-class ops are compared and no lookup among every type feeds one, so the scan skips those walks.
                    var r = replay.Replay(fk, bodies.GetValueOrDefault(fk), everyTypeLookups: false);
                    // An unpatchable type has nothing to replay, so it counts with the failures as it always has.
                    if (r.Error is not null || r.IsUnpatchable) { failedReplays++; continue; }
                    foreach (var fo in r.Folders)
                    {
                        if (fo.Result is not { } res) continue;
                        var map = fieldMap.For(fo.Subfolder, r.TypeName!);
                        foreach (var a in res.Applied)
                            if (SkyPatcherConflicts.IsNoOpWrite(a, map))
                                noOps.Add(new SkyPatcherNoOpWrite(fo.Subfolder, FormIdToken.Of(fk), r.EditorId,
                                    a.FieldPath, a.File, a.LineNumber, a.Op, a.RawValue, a.Before!));
                    }
                }
            }, ct: ct);
            failedReplays += targets.Count - handedOver;   // not in the order: the door skips them
            // Stable output: targets is a hash set, so without this a re-run cannot be diffed against the previous one.
            noOps.Sort((x, y) =>
            {
                int c = string.Compare(x.File, y.File, StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
                c = x.Line.CompareTo(y.Line);
                if (c != 0) return c;
                c = string.Compare(x.FormKey, y.FormKey, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : string.Compare(x.FieldPath, y.FieldPath, StringComparison.Ordinal);
            });
            if (broadLines > 0) noOpNotes.Add($"no-op scan: {broadLines} broad (type-wide) line(s) were evaluated only against the explicitly-targeted records, not every record of their type.");
            if (unresolvedTargets > 0) noOpNotes.Add($"no-op scan: {unresolvedTargets} explicit EditorID target(s) did not resolve; {ToolNames.Layer} filter='<INI>' lists each under its line with why (a ~name~ target is counted here but named nowhere).");
            if (failedReplays > 0) noOpNotes.Add($"no-op scan: {failedReplays} targeted record(s) could not be replayed (not in the order / unpatchable type / copy failure / an EditorID lookup that could not be completed).");
        }
        // Emitted AFTER the replays: a plugin can first turn out unreadable in a sweep the replay itself runs.
        var unreadableNotes = UnreadableNotes(replay);

        var data = new SkyPatcherLayerData(scan, conflicts, itms, duplicates, noOps, noOpNotes, assets.RootFailures,
            scan.ReadIncomplete || assets.ReadIncomplete, replay.AssetWarnings, replay.ProfileName, lint ? LintOf : null)
            { UnreadableNotes = unreadableNotes, Spid = Spid(), Kid = Kid(), Bos = Bos(), Flm = Flm() };
        if (wanted is null) return use(data);
        return use(data with { SelectNote = selectNote, Select = (folder, file, i) => replay.LineForms(folder, file.Lines[i]).Where(f => wanted(f.Form)).ToList() });
    }

    /// <summary>One note per plugin an EditorID sweep of the call's replay context could not open.</summary>
    static List<string> UnreadableNotes(SkyPatcherReplay replay) => replay.Unreadable.Select(u => u.Message).Distinct()
        .Select(msg => $"EditorID lookup: {msg} Lines naming a record it defines could not be resolved.").ToList();

    /// <summary>The records selectors resolved against the pinned build into a form predicate, with the note they owe,
    /// or the refusal they earn, and the named plugins the order carries (null without plugins=).</summary>
    static (Func<FormKey, bool>? Wanted, string? Note, string? Refusal, string[]? Named) LineSelection(SkyPatcherLineSelect sel, LoadOrderResolver.IndexView view)
    {
        foreach (var d in sel.Demands)
            if (d.Epoch != view.Stamp.Epoch) return (null, null, "error: " + RecordReads.ArtifactEpochMismatch(d, view.Stamp.Epoch), null);
        HashSet<FormKey>? ids = null;
        if (sel.FormIds is { } raw)
        {
            var door = FormIdDoor.On(view);
            ids = new HashSet<FormKey>();
            foreach (var t in raw)
            {
                try { ids.Add(door.Parse(t)); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return (null, null, $"error: formids= entry '{t}' is not a FormID ('XXXXXX:Plugin.esp' or the runtime form): {ex.Message}", null);
                }
            }
        }
        string[]? named = null;
        HashSet<ModKey>? definers = null;
        string? note = null;
        if (sel.Plugins is { } names)
        {
            var split = ScopeSplit.Of(view, names);
            if (split.BlankRefusal is { } blank) return (null, null, "error: " + blank, null);
            if (split.Present.Count == 0) return (null, null, "error: " + split.NothingToScanRefusal(view), null);
            // The layer's note list writes its own "[!] ".
            if (split.Missing.Count > 0) note = split.MissingNote(view);
            named = split.Present.ToArray();
            // As records' defined_in: the defining plugin is the FormKey's own ModKey.
            if (sel.DefinedIn) definers = named.Select(n => ModKey.FromFileName(n)).ToHashSet();
        }
        // The records meaning: a plugin touches a form it defines or overrides; defined_in keeps the defining plugin only, and only a form it holds.
        bool Wanted(FormKey fk) => (ids is null || ids.Contains(fk))
            && (named is null || (definers is not null ? definers.Contains(fk.ModKey) && view.Touches(fk, fk.ModKey.FileName) : named.Any(p => view.Touches(fk, p))));
        return (Wanted, note, null, named);
    }

    /// <summary>A form-scope string to getter Types, or null when it names neither a type nor a link-interface group; see <see cref="TypeLookup.ResolveScope"/>.</summary>
    internal IReadOnlyList<Type>? ResolveFormScope(string type) => _host.Types.ResolveScope(type);

    // ---- NIF layer: read the data values inside one or many meshes (housecarl_nif_inspect) ----

    /// <summary>Inspect the data values inside Data-path meshes: capture the resolver once under the gate, then per path
    /// and outside it resolve through the VFS to the winning copy (or <paramref name="sourceProvider"/>'s), read the
    /// bytes in process — a loose file, or one BSA entry, no disk extraction — and hand them to
    /// <see cref="NifService.Inspect"/>. A per-path failure never aborts the batch; the build-level caveats ride it.
    /// The tool's selection lane is <see cref="SelectMeshes"/> with <see cref="InspectMesh"/>.</summary>
    /// <param name="links">Read the files the copy names too, through <see cref="NifLinks"/>, which only the paths section reads.</param>
    public NifInspectBatchData NifInspect(IReadOnlyList<string> relPaths, string? sourceProvider, bool links = false)
    {
        var captured = _host.CaptureAssets();
        using var heads = links ? NewHeadDraws() : null;
        heads?.Expect(relPaths);
        var results = relPaths.Select(p => InspectMesh(captured.View, captured.ModsRootOrNull, new MeshRow(p ?? "", false), sourceProvider, heads)).ToList();
        return new NifInspectBatchData(results, captured.View.BsaFailures, captured.View.RootFailures, captured.Warnings, captured.ProfileName);
    }

    /// <summary>One path's inspect against the already-captured view. Every failure is a named per-path outcome, never a throw.
    /// <paramref name="heads"/>, when given, reads the copy's links too, the paths section's.</summary>
    static NifInspectData NifInspectOne(AssetResolver.AssetView view, string rel, string? sourceProvider, HeadDraws? heads)
    {
        if (rel.Length == 0)
            return NifInspectData.Fail("", "empty mesh path. Pass a Data-relative path, e.g. 'meshes\\actors\\character\\facegendata\\facegeom\\Skyrim.esm\\00000007.nif'.");

        PlacementResolution place;
        try { place = view.ResolveForPlacement(rel); }
        catch (ArgumentException ex) { return NifInspectData.Fail(rel, $"invalid path — {ex.Message}"); }

        var providers = place.Sources.Select(s => new NifProvider(s.ProviderName, KindLabel(s.Kind))).ToList();

        // Pick the copy to read: the VFS winner, or the provider source_provider= names — answered FIRST, ahead of the ABSENT return.
        PlacementSource chosen;
        if (!string.IsNullOrWhiteSpace(sourceProvider))
        {
            var pick = NifPick(view, place, rel, sourceProvider!.Trim());
            if (pick.Error is not null)
                return new NifInspectData(rel, null, providers, place.Ambiguous, pick.Absent, null, pick.Error);
            chosen = pick.Source!;
        }
        else
        {
            if (place.Sources.Count == 0)
            {
                // A model path off a record is stored relative to meshes\, so a flat ABSENT is a dead end. The hint is re-resolved, never guessed.
                var hint = place.Hidden is null ? AssetPathHint.MeshHint(view, rel) : null;
                return new NifInspectData(rel, null, providers, place.Ambiguous, Absent: true, null,
                    "ABSENT — " + AbsentWords.Why(place.Hidden, "this mesh path") + "." + (hint is null ? "" : " " + hint));
            }
            chosen = place.Sources[0];
        }

        var (bytes, readErr) = view.ReadSource(chosen);
        if (bytes is null)
            return new NifInspectData(rel, NifProviderFor(chosen), providers, place.Ambiguous,
                false, null, readErr ?? "could not read the resolved mesh bytes.");

        // One parse gives the model and, when the paths section wants them, the links of the copy read, every site.
        var outcome = NifService.Inspect(bytes, heads is not null, rel);
        var data = new NifInspectData(rel, NifProviderFor(chosen), providers, place.Ambiguous, false, outcome.Inspect, outcome.Error)
            { ReadIsWinner = IsWinner(place, chosen) };
        if (heads is null || outcome.Inspect is null) return data;
        var (read, linksErr) = ResolveLinks(view, (outcome.Links, outcome.LinksError), heads);
        return data with { Links = read, LinksError = linksErr };
    }

    /// <summary>Whether the chosen copy is the VFS winner; a named loser or an off-order copy is not.</summary>
    static bool IsWinner(PlacementResolution place, PlacementSource chosen)
        => place.Sources.Count > 0 && ReferenceEquals(chosen, place.Sources[0]);

    /// <summary>The provider record for a CHOSEN source, carrying the off-order provenance only the copy actually read can have.</summary>
    static NifProvider NifProviderFor(PlacementSource s)
        => new(s.ProviderName, KindLabel(s.Kind), s.OffOrder, s.OwnerEnabled, s.Kind) { OwningMod = s.OwningMod };

    /// <summary>Answer <c>source_provider=</c> for the NIF surface through the ONE source policy every asset caller
    /// rides, or hand back the refusal sentence. Shared by nif_inspect and nif_set, which have drifted once before.</summary>
    static (PlacementSource? Source, string? Error, bool Absent) NifPick(AssetResolver.AssetView view, PlacementResolution place, string rel, string sourceProvider)
    {
        // Parse, not Named: the refusal's tail teaches the '*winner' pole, so this surface has to take it.
        var choice = AssetSourceChoice.Parse(sourceProvider);
        var pick = AssetSourceSelection.Select(place, choice, n => view.TryResolveOffOrderProvider(n, rel));
        if (pick.Verdict == AssetSourceVerdict.Selected) return (pick.Source, null, false);
        // The winner pole over an empty universe is the ABSENT case, not a named miss, and Absent travels with it.
        if (choice.Pole != AssetSourcePole.Named)
            return (null, "ABSENT — " + AbsentWords.Why(place.Hidden, $"'{rel}'") + ", so there is no winner to read."
                        + (place.Hidden is null && AssetPathHint.MeshHint(view, rel) is { } wh ? " " + wh : ""), true);
        // A named miss is NOT an absence — it says which mod and carries its own inline caveat instead.
        return (null, WriteSentences.PlaceSourceNamedAbsent(
            sourceProvider, rel, pick.ProviderNames,
            pick.OffOrderReason, pick.OffOrderUnreadableName, pick.OffOrderUnreadableCause,
            AssetPathHint.MeshHint(view, rel), place.ReadIncomplete, pick.OffOrderHidden), false);
    }

    /// <summary>Render an <see cref="AssetKind"/> as the tool-facing label. An explicit switch, so a new kind renders its real name instead of being mislabelled.</summary>
    static string KindLabel(AssetKind k) => k switch { AssetKind.Bsa => "BSA", AssetKind.Loose => "loose", var other => other.ToString() };

    // ---- NIF layer: whitelisted writes into a mesh (housecarl_nif_set) ----

    /// <summary>Apply the whitelisted write ops to a mesh: resolve to the winning copy (or
    /// <paramref name="sourceProvider"/>'s), read the bytes in process, hand them to <see cref="NifService.Set"/>,
    /// which verifies or refuses loudly, then place the verified bytes. Two lanes, mirroring the record writes: a
    /// loose override in a houseCARL folder, or IN-PLACE behind the same consent handshake with no backup. Serialized
    /// on the write gate, and "wrote it" is never "it wins" (docs/architecture/assets.md).</summary>
    public NifSetResult NifSet(string relPath, IReadOnlyList<NifSetOp> ops, string? sourceProvider, string? patchName, string? into, bool inPlace, bool acknowledge)
    {
        var rel = (relPath ?? "").Trim();
        // Every answer names the mesh the call named, so no refusal arm has to remember it.
        return NifSetAt(rel, ops, sourceProvider, patchName, into, inPlace, acknowledge) with { RelPath = rel };
    }

    /// <summary>nif_set on the trimmed path: the argument refusals, then the capture and <see cref="NifSetOn"/>.</summary>
    NifSetResult NifSetAt(string rel, IReadOnlyList<NifSetOp> ops, string? sourceProvider, string? patchName, string? into, bool inPlace, bool acknowledge)
    {
        var argError = rel.Length == 0 ? "no mesh path given. Pass a Data-relative path, e.g. 'meshes\\armor\\iron\\cuirass_1.nif'."
            : ops is null || ops.Count == 0 ? "no write op given — pass at least one op (e.g. set_flags, rename_shape)."
            : inPlace && !string.IsNullOrWhiteSpace(into)
                ? "in_place and into are different lanes — in_place overwrites the chosen loose copy (the winner, or the copy "
                  + "source_provider= names) where it sits; into= writes into an existing houseCARL folder. Drop into= to edit "
                  + (string.IsNullOrWhiteSpace(patchName)
                      ? "in place, or drop in_place to write into that folder."
                      : "in place, or drop in_place and patch= (a new folder's name, which into= cannot sit beside) to write into that folder.")
            : null;
        if (argError is not null) return NifSetResult.Fail(argError, profileName: HeldProfile());

        // Lock order is the write gate, then the capture's hold; contract in docs/architecture/load-order-service.md.
        lock (_host.WriteGate)
        {
            AssetCapture captured;
            try { captured = _host.CaptureAssets(); }
            catch (Exception ex) { return NifSetResult.Fail($"could not resolve the asset layer (the MO2 instance may not be readable): {ex.Message}", profileName: HeldProfile()); }

            // Every answer built off the view carries the roots it could not read, so no refusal arm has to remember them.
            return NifSetOn(captured.View, captured.Warnings, captured.ProfileName, rel, ops, sourceProvider, patchName, into, inPlace, acknowledge)
                   with { RootFailures = captured.View.RootFailures };
        }
    }

    /// <summary>The profile the instance holds, for a refusal raised without an asset build: the roots are derived
    /// first (no build), so a first call names it too; "" when they will not derive.</summary>
    string HeldProfile()
    {
        try { _host.CaptureRoots(); } catch (Exception) { /* underivable roots: the held name stays "" */ }
        return _host.ProfileName;
    }

    /// <summary>nif_set once the asset view is captured: resolve, pick, apply, verify and write. Caller holds the write gate.</summary>
    NifSetResult NifSetOn(AssetResolver.AssetView view, IReadOnlyList<string> warnings, string profileName, string rel,
                          IReadOnlyList<NifSetOp> ops, string? sourceProvider, string? patchName, string? into,
                          bool inPlace, bool acknowledge)
    {
        PlacementResolution place;
        try { place = view.ResolveForPlacement(rel); }
        catch (ArgumentException ex) { return NifSetResult.Fail($"invalid path — {ex.Message}", profileName: profileName); }

        var providers = place.Sources.Select(s => new NifProvider(s.ProviderName, KindLabel(s.Kind))).ToList();
        // An ABSENT over a build that did not fully read may merely be unscanned; nif_inspect hedges its own per mesh.
        string HedgedAbsent(string absent)
            => place.ReadIncomplete ? absent + " " + WriteSentences.PlaceSourceScanIncomplete : absent;

        // An into= folder resolves before the pick: its refusal comes first, and its own copy is what the edit builds on. Resolving it cuts nothing.
        OutputLocations.RiderFolder? intoFolder = null;
        if (!string.IsNullOrWhiteSpace(into))
        {
            try { intoFolder = _output.ResolvePatchModFolder(patchName, into, NifEditStem, NifEditNaming); }
            catch (InvalidOperationException ex) { return NifSetResult.Fail(ex.Message, providers, profileName); }
        }

        var intoName = intoFolder is { } f ? OutputLocations.FolderNameOf(f.ModFolder) : null;
        // Whether a copy is the into= folder's own, however it was picked.
        bool IsIntoCopy(PlacementSource s) => intoName is not null && AssetSourceSelection.NameMatches(s, intoName);
        // The start-again sentence, only where '*winner' reads another copy and, for an error from the ops, that copy takes them.
        string StartAgain(string error, bool fromOps = false)
            => place.Sources.Count > 0 && !IsIntoCopy(place.Sources[0])
               && (!fromOps || view.ReadSource(place.Sources[0]) is ({ } wb, _) && NifService.Set(wb, ops).Error is null)
                ? error + " " + WriteSentences.NifIntoFolderCopyRead : error;

        // Pick the copy to read/edit: source_provider='s, else the into= folder's own copy, else the VFS winner, answered ahead of the ABSENT return.
        var own = string.IsNullOrWhiteSpace(sourceProvider) && intoName is not null ? IntoFolderCopy(view, place, rel, intoName) : default;
        if (own.Error is not null) return NifSetResult.Fail(StartAgain(own.Error), providers, profileName);
        PlacementSource chosen;
        if (!string.IsNullOrWhiteSpace(sourceProvider))
        {
            var pick = NifPick(view, place, rel, sourceProvider!.Trim());
            if (pick.Error is not null)
                return NifSetResult.Fail(pick.Absent ? HedgedAbsent(pick.Error) : pick.Error, providers, profileName);
            chosen = pick.Source!;
        }
        else if (own.Source is not null) chosen = own.Source;
        else
        {
            if (place.Sources.Count == 0)
            {
                var hint = place.Hidden is null ? AssetPathHint.MeshHint(view, rel) : null;   // same verified re-resolve as nif_inspect's ABSENT
                return NifSetResult.Fail(HedgedAbsent(
                    $"ABSENT — {AbsentWords.Why(place.Hidden, $"'{rel}'")}, so there is no copy to edit." + (hint is null ? "" : " " + hint)),
                    providers, profileName);
            }
            chosen = place.Sources[0];
        }

        // A refusal over the folder's own copy says an into= edit builds on it, and how to start again from the winner.
        string Refusal(string error, bool fromOps = false) => IsIntoCopy(chosen) ? StartAgain(error, fromOps) : error;

        var (bytes, readErr) = view.ReadSource(chosen);
        if (bytes is null)
        {
            var why = readErr ?? "could not read the resolved mesh bytes";
            return NifSetResult.Fail(Refusal(why.TrimEnd('.') + ". Nothing was written."), providers, profileName);
        }

        // ---- apply and verify (pure; nothing is written unless this returns verified bytes) ----
        var outcome = NifService.Set(bytes, ops);
        var chosenProv = NifProviderFor(chosen);
        // Whether the edited copy is the VFS winner or a source_provider=-named loser. Drives the "is it live" wording.
        bool editedIsWinner = IsWinner(place, chosen);
        // Already there: answered before either lane, so no folder is cut, no file overwritten, no consent asked or spent.
        if (outcome.Unchanged)
            return NifSetResult.Fail(outcome.Error + $" Compared against the copy read: {chosenProv.Text}."
                + (editedIsWinner ? "" : $" That copy is not the one the game loads; to make it win, use {ToolNames.Place}."), providers, profileName);
        if (outcome.Error is not null) return NifSetResult.Fail(Refusal(outcome.Error, fromOps: true), providers, profileName);
        var editedBytes = outcome.WrittenBytes!;
        var report = outcome.Report!;

        // ---- IN-PLACE lane ----
        if (inPlace)
        {
            // The lane overwrites the chosen loose copy in the active order (winner or named loser); both refusals state that copy's own facts.
            if (chosenProv.Provenance is { } offOrder)
                return NifSetResult.Fail(
                    "in-place overwrites only a copy in the active order as this build read it (the winner, or an in-order "
                    + $"copy source_provider= names), and the copy named is not in it: {offOrder}. Drop in_place to write the edited mesh into a "
                    + "new houseCARL folder instead (the default lane).", providers, profileName);
            if (chosen.Kind != AssetKind.Loose || string.IsNullOrEmpty(chosen.LooseFilePath))
                return NifSetResult.Fail(
                    "in-place needs a LOOSE copy to overwrite, but "
                    + (editedIsWinner ? $"'{rel}' resolves to " : "the copy source_provider= names is ")
                    + $"{chosen.ProviderName} ({KindLabel(chosen.Kind)}). " +
                    "Drop in_place to write a loose winning override into a new houseCARL folder instead (the default lane).", providers, profileName);
            var targetPath = chosen.LooseFilePath!;
            var meshName = Path.GetFileName(targetPath);

            // The acknowledgement is recorded only once the overwrite has landed and verified, so neither the pre-flight nor a failed write spends the caller's one-time confirmation.
            bool already = _host.InPlaceConsent.IsAcknowledged(targetPath);
            if (!already && !acknowledge)
                return NifSetResult.NeedsAck(NifInPlaceHandshakeText(meshName, targetPath), chosenProv, providers, place.Ambiguous, editedIsWinner,
                    report, MergeWarnings(report.Warnings, warnings, null), profileName);
            bool owesConsent = !already && acknowledge;

            if (InPlaceConsent.ParentUnwritable(targetPath, out var why)) return NifSetResult.Fail(why, providers, profileName);
            try { AtomicFile.WriteAllBytes(targetPath, editedBytes); }
            catch (TargetHeldOpenException ex) { return NifSetResult.Fail(ex.Message, providers, profileName); }
            catch (Exception ex) { return NifSetResult.Fail($"could not overwrite '{targetPath}' in place: {ex.Message}. Nothing was written.", providers, profileName); }
            long sz; try { sz = new FileInfo(targetPath).Length; } catch { sz = -1; }
            if (sz != editedBytes.Length)
                return NifSetResult.Fail($"wrote '{meshName}' but its on-disk size ({sz}) does not match the {editedBytes.Length} verified byte(s) — verify before relying on it.", providers, profileName);

            var ackNote = _host.InPlaceConsent.Persist(owesConsent, targetPath, "edit", subject: "file");
            return NifSetResult.OkInPlace(rel, chosenProv, providers, place.Ambiguous, editedIsWinner, report, targetPath,
                MergeWarnings(report.Warnings, warnings, ackNote), profileName);
        }

        // ---- DEFAULT (new-folder) lane ----
        OutputLocations.RiderFolder rf;
        if (intoFolder is { } resolved) rf = resolved;
        else
        {
            try { rf = _output.ResolvePatchModFolder(patchName, into, NifEditStem, NifEditNaming); }
            catch (InvalidOperationException ex) { return NifSetResult.Fail(ex.Message, providers, profileName); }
        }

        var dest = LooseListings.OnDisk(rf.OutputDir, rel);
        PriorFile prior;
        try { Directory.CreateDirectory(Path.GetDirectoryName(dest)!); prior = AtomicFile.WriteAllBytes(dest, editedBytes); }
        catch (Exception ex)
        {
            var residue = OutputLocations.RemoveOrNameRiderResidue(rf);
            return NifSetResult.Fail((ex is TargetHeldOpenException ? ex.Message : $"could not write '{rel}' into the patch folder: {ex.Message}")
                + (residue is null ? "" : $" The freshly created mod folder was left at '{residue}'."), providers, profileName);
        }
        long size; try { size = new FileInfo(dest).Length; } catch { size = -1; }
        if (size != editedBytes.Length)
        {
            OutputLocations.RemoveOrNameRiderResidue(rf);
            return NifSetResult.Fail($"wrote '{rel}' but its on-disk size ({size}) does not match the {editedBytes.Length} verified byte(s) — verify before relying on it.", providers, profileName);
        }

        string? winner = providers.Count > 0 ? providers[0].Text : null;
        // MO2's overwrite folder is the TOP loose root, so no mod folder out-ranks it and no left-pane sort reaches it.
        var winSrc = place.Sources.Count > 0 ? place.Sources[0] : null;
        bool winnerIsOverwrite = winSrc is { Kind: AssetKind.Loose }
            && string.Equals(winSrc.ProviderName, AssetResolver.OverwriteLayerName, StringComparison.OrdinalIgnoreCase);
        // The folder just written into is already the winner — an into= re-edit. Sorting it above itself is not an instruction.
        bool winnerIsDestination = winSrc is not null
            && string.Equals(winSrc.ProviderName, OutputLocations.FolderNameOf(rf.ModFolder), StringComparison.OrdinalIgnoreCase);
        // A BSA or the game's Data folder loses to any enabled mod's loose copy, at any priority.
        bool winnerLosesOnEnable = winSrc is not null && !winnerIsDestination
            && (winSrc.Kind == AssetKind.Bsa
                || string.Equals(winSrc.ProviderName, AssetResolver.DataLayerName, StringComparison.OrdinalIgnoreCase));
        // What became of a copy the folder already held, from the pick and from what the write found there.
        var folderCopy = IsIntoCopy(chosen) ? NifFolderCopy.Edited
                       : prior == PriorFile.Replaced ? NifFolderCopy.Replaced
                       : NifFolderCopy.None;
        return NifSetResult.OkNewFolder(rel, chosenProv, providers, place.Ambiguous, editedIsWinner, report, rf.ModFolder, rf.CreatedFresh, winner, MergeWarnings(report.Warnings, warnings, null), profileName)
            with { WinnerIsOverwrite = winnerIsOverwrite, WinnerIsDestination = winnerIsDestination,
                   WinnerLosesOnEnable = winnerLosesOnEnable, FolderState = rf.Standing.State,
                   SortNeed = rf.Standing.SortAbove(winSrc?.ProviderName), FolderCopy = folderCopy };
    }

    const string NifEditStem = "houseCARL_NifEdit";
    static readonly OutputLocations.RiderNaming NifEditNaming = new("patch", Noun: "edited mesh");

    /// <summary>The into= folder's own copy of <paramref name="rel"/> through the one source policy, the order first and
    /// then the folder on disk; neither field set when it holds none or MO2 hides it, and a refusal when it would not read.</summary>
    static (PlacementSource? Source, string? Error) IntoFolderCopy(AssetResolver.AssetView view, PlacementResolution place, string rel, string folder)
    {
        var pick = AssetSourceSelection.Select(place, AssetSourceChoice.Named(folder), n => view.TryResolveOffOrderProvider(n, rel));
        if (pick.Verdict == AssetSourceVerdict.Selected) return (pick.Source, null);
        if (pick.OffOrderReason != OffOrderReason.FolderUnreadable) return (null, null);
        return (null, $"could not read '{folder}', the into= folder, for its copy of '{rel}' ('{pick.OffOrderUnreadableName}': "
                    + $"{pick.OffOrderUnreadableCause}). Nothing was written.");
    }

    /// <summary>Merge the write report's notes with the asset-layer warnings and an optional extra, so a disclosure cannot vanish by riding the other lane's list.</summary>
    static IReadOnlyList<string> MergeWarnings(IReadOnlyList<string> reportWarnings, IReadOnlyList<string> assetWarnings, string? extra)
    {
        var list = new List<string>(reportWarnings.Count + assetWarnings.Count + 1);
        list.AddRange(reportWarnings);
        list.AddRange(assetWarnings);
        if (extra is not null) list.Add(extra);
        return list;
    }

    /// <summary>The mesh-specific in-place consent prompt: it shares its lead with the plugin handshake and diverges after it, because a mesh write is a whole-file re-serialization.</summary>
    string NifInPlaceHandshakeText(string meshName, string path) =>
        InPlaceConsent.HandshakeLead(meshName, path, "mesh", "overwrites") +
        "  • The written mesh is a WHOLE-FILE re-serialization through NiflySharp's writer, in the file's own block order (the way NifSkope / BodySlide rewrite a mesh on save), NOT a byte-surgical patch — then VERIFIED (the edit changed only the block(s) it targets, plus the header for a path-string swap or a rename; every shape that shares an edited block changes with it, named above; it reloads as a valid SE mesh).\n" +
        "  • The save itself can change other blocks too (a skinned shape's partition layout, empty child slots): each one this save makes is listed above under '" + NifSetWire.SaveChangesHeading + "' (no such line: it changes none), and is written as listed, with no backup. Nothing is written yet; the acknowledged call reads the mesh again and writes what it measures then.\n" +
        "  • It still refuses if the mesh can't be parsed or isn't a Skyrim SE stream.\n" +
        "  • The default lane (a NEW mod folder, originals untouched) stays the recommended way — this is the explicit opt-in.\n" +
        "Re-call the SAME edit with acknowledge=true to proceed.";

    // ---- place assets so the correct copies win the VFS (housecarl_place) ----

    /// <summary>Place one or more assets into a houseCARL-owned MO2 mod folder so the correct copy can win the VFS:
    /// resolve each request's providers (auto-resolving only a sole provider), read the bytes in process, and write
    /// them crash-atomically. Originals untouched; "wrote it" is not "it wins" (docs/architecture/assets.md).</summary>
    public PlaceOutcome PlaceAssets(IReadOnlyList<PlaceRequest> requests, string? patchName, string? into)
    {
        if (requests is null || requests.Count == 0) return PlaceOutcome.Fail("no assets to place.");

        lock (_host.WriteGate)                                             // one placement batch at a time: resolve, stage, commit
        {
            // Precondition: the write gate is held for the WHOLE method, which straddles two gate holds. Do not call PlaceOne or capture assets outside that hold.
            OutputLocations.RiderFolder rf;
            try { rf = _output.ResolvePatchModFolder(patchName, into, "houseCARL_Assets", new OutputLocations.RiderNaming("patch", Noun: "placed files")); }   // neutral default stem; a caller with a better name passes patch
            catch (InvalidOperationException ex) { return PlaceOutcome.Fail(ex.Message); }

            // One asset build for the whole batch, captured rather than live, so no two placements describe two builds.
            AssetCapture captured;
            try { captured = _host.CaptureAssets(); }
            catch (Exception ex)
            {
                var residue = OutputLocations.RemoveOrNameRiderResidue(rf);              // nothing placed yet → a fresh folder is an orphan
                return PlaceOutcome.Fail($"could not resolve the asset layer (the MO2 instance may not be readable): {ex.Message}"
                    + (residue is null ? "" : $" The freshly created mod folder was left at '{residue}'."));
            }

            var view = captured.View;
            var results = new List<PlaceResult>(requests.Count);
            int placed = 0;
            // Paths this call has already written, so a later row naming one says whose file it replaced.
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var req in requests)
            {
                var r = PlaceOne(req, view, captured.ModsRootOrNull, rf.OutputDir, rf.Standing);
                if (r.Placed && !written.Add(r.AssetPath) && r.Prior == PriorFile.Replaced)
                    r = r with { ReplacedEarlierRow = true };
                results.Add(r);
                if (r.Placed) placed++;
            }

            // Nothing placed into a fresh folder means an orphan to remove; a reused into= folder is never touched.
            string? leftover = placed == 0 ? OutputLocations.RemoveOrNameRiderResidue(rf) : null;
            // Taken AFTER the rows, because the view names a root only once a lookup has asked about it.
            return new PlaceOutcome(results, placed > 0 ? rf.ModFolder : null, captured.Warnings, leftover, null)
                { FreshFolder = rf.CreatedFresh, RootFailures = view.RootFailures };
        }
    }

    /// <summary>The refusal for a <c>source=</c> that reaches into MO2's mods tree, or null. An archive-plus-entry pair
    /// is judged on the archive's path and keeps its entry in the remedy, as a both-slots member keeps the archive.</summary>
    static string? RawModsSourceRefusal(string source, bool bothSlots, string? modsRoot)
    {
        var v = source.Trim().Trim('"');
        int pipe = v.IndexOf('|');
        if (ModsPathAddress.Split(pipe >= 0 ? v.Substring(0, pipe) : v, modsRoot) is not { } hit) return null;
        var remedy = bothSlots
            ? $"Address that archive instead with source_provider='{Path.GetFileName(hit.RelPath ?? v)}' and no source= — a BSA filename is a provider name, and each FaceGen slot then derives its own entry from that archive."
            : ModsPathAddress.Address(hit.ModFolder, hit.RelPath is null || pipe < 0 ? hit.RelPath : hit.RelPath + v.Substring(pipe),
                                      "source", "source_provider");
        return ModsPathAddress.Refusal("", v, remedy);
    }

    /// <summary>Place one asset: validate the destination rel-path, get the source bytes, and write them atomically
    /// under <paramref name="outDir"/>. Reports the CURRENT winner, because the placed file does not win until enabled.
    /// <paramref name="modsRoot"/> is from the same capture as <paramref name="view"/>.</summary>
    PlaceResult PlaceOne(PlaceRequest req, AssetResolver.AssetView view, string? modsRoot, string outDir, ModListStanding standing)
    {
        string rel;
        try { rel = AssetResolver.ValidateRelPath(req.AssetPath); }
        catch (ArgumentException ex) { return PlaceResult.Fail(req.AssetPath, ex.Message); }

        var res = view.ResolveForPlacement(rel);                         // rel already validated — won't throw
        var winnerSrc = res.Sources.Count > 0 ? res.Sources[0] : null;
        var winner = winnerSrc is null ? null : DescribeSource(winnerSrc);
        bool winnerIsOverwrite = winnerSrc is { Kind: AssetKind.Loose }
            && string.Equals(winnerSrc.ProviderName, AssetResolver.OverwriteLayerName, StringComparison.OrdinalIgnoreCase);
        // The destination folder is ALREADY the winner — a re-place. Sorting it above itself is not an instruction.
        bool winnerIsDestination = winnerSrc is not null
            && string.Equals(winnerSrc.ProviderName, OutputLocations.FolderNameOf(outDir),
                             StringComparison.OrdinalIgnoreCase);
        // The other end of the root list: a placed loose copy beats a BSA or Data on enable, at any mod priority.
        bool winnerLosesOnEnable = winnerSrc is not null && !winnerIsDestination
            && (winnerSrc.Kind == AssetKind.Bsa
                || string.Equals(winnerSrc.ProviderName, AssetResolver.DataLayerName, StringComparison.OrdinalIgnoreCase));

        // ---- source bytes: three shapes reach here — an on-disk file named exactly, a Data-relative path resolved
        //      through the VFS under a pole, and no source at all, which is that same lane aimed at the destination ----
        byte[] bytes; string sourceDesc;
        // The mod folder an off-order read was served from, typed rather than baked into sourceDesc.
        string? offOrderProvider = null;
        bool offOrderOwnerEnabled = false;                 // WHICH off-order reason — an unticked mod, or a ticked mod's copy the build did not read
        var offOrderKind = AssetKind.Loose;
        // One normalization point for source=, ahead of the classification and every consumer, or a quoted Data-relative source classifies one way and is read another.
        var explicitSrc = NormalizeSourceArg(req.Source);
        var providerSel = req.SourceProvider?.Trim();
        if (!string.IsNullOrEmpty(explicitSrc) && !IsVfsSource(explicitSrc!))
        {
            // A raw path into the mods tree reads past the VFS, judged on the ARCHIVE's own path for a pair source.
            if (RawModsSourceRefusal(explicitSrc!, req.BothSlots, modsRoot) is { } rawErr)
                return PlaceResult.Fail(rel, rawErr, winner);
            // An on-disk source already IS one exact copy, so a pole cannot apply to it — said, never dropped.
            if (!string.IsNullOrEmpty(providerSel))
                return PlaceResult.Fail(rel, WriteSentences.PlaceSourceProviderNeedsRelPath, winner);
            var (b, desc, err) = ReadExplicitSource(view, explicitSrc!, rel);
            if (err is not null) return PlaceResult.Fail(rel, err, winner);
            bytes = b!; sourceDesc = desc!;
        }
        else
        {
            // The SOURCE path: the Data-relative one the caller named, else the destination (the original lane).
            bool sourceNamed = !string.IsNullOrEmpty(explicitSrc);
            string srcRel = rel;
            if (sourceNamed)
            {
                try { srcRel = AssetResolver.ValidateRelPath(explicitSrc!); }
                catch (ArgumentException ex) { return PlaceResult.Fail(rel, $"source '{explicitSrc}': {ex.Message}", winner); }
            }
            var srcRes = sourceNamed ? view.ResolveForPlacement(srcRel) : res;
            // The off-order lane goes through the one source policy rather than being spelled here.
            var choice = AssetSourceChoice.Parse(providerSel);
            var pick = AssetSourceSelection.Select(srcRes, choice,
                                                   n => view.TryResolveOffOrderProvider(n, srcRel));

            // Both named-provider misses render as one refusal. Gated on the POLE, not on a passed string: '*winner' parses to the winner pole.
            if (choice.Pole == AssetSourcePole.Named
                && pick.Verdict is AssetSourceVerdict.NamedAbsent or AssetSourceVerdict.NoProvider)
                return PlaceResult.Fail(rel, WriteSentences.PlaceSourceNamedAbsent(
                    providerSel!, srcRel, pick.ProviderNames,
                    pick.OffOrderReason, pick.OffOrderUnreadableName, pick.OffOrderUnreadableCause,
                    // The root-prefix hint, verified before it is offered, like every other site that shows it.
                    AssetPathHint.AssetRootHint(view, srcRel),
                    // srcRes, not res: the caveat has to describe the scan that answered for the SOURCE path.
                    srcRes.ReadIncomplete, pick.OffOrderHidden), winner);
            if (pick.Verdict == AssetSourceVerdict.Ambiguous)
                return PlaceResult.Fail(rel, WriteSentences.PlaceSourceAmbiguous(srcRel, pick.ProviderNames), winner);
            // A path a root holds hidden: said, and no mod name is taught, because naming one does not reach a hidden file.
            if (pick.Verdict == AssetSourceVerdict.NoProvider && srcRes.Hidden is { } hidden)
                return PlaceResult.Fail(rel,
                    $"nothing in the active load order provides '{srcRel}': it is {hidden.Sentence()}, so there is no copy to "
                    + (sourceNamed ? "read" : "auto-place") + ", and naming its mod with source_provider= does not reach it either."
                    + (srcRes.ReadIncomplete ? " " + WriteSentences.PlaceSourceScanIncomplete : ""),
                    winner);
            if (pick.Verdict == AssetSourceVerdict.NoProvider && sourceNamed)
                return PlaceResult.Fail(rel,
                    $"nothing in the active load order provides the source '{srcRel}'."
                    + (AssetPathHint.AssetRootHint(view, srcRel) is { } srcHint ? " " + srcHint : "")
                    + (srcRes.ReadIncomplete ? " " + WriteSentences.PlaceSourceScanIncomplete : "")
                    // The other dead end: a Data-relative source= with no source_provider=, given the same route out.
                    + " " + WriteSentences.PlaceSourceNameReachesUnticked,
                    winner);
            if (pick.Verdict == AssetSourceVerdict.NoProvider)
            {
                // A path off a record is relative to its root folder, so passing it verbatim is the normal way here. Not offered on the explicit-source= arm.
                var hint = AssetPathHint.AssetRootHint(view, rel);
                // Order is load-bearing: the hint names a destination, not a source, so it must not trail an imperative about sources.
                return PlaceResult.Fail(rel,
                    $"nothing in the active load order provides '{rel}', so there is no copy to auto-place."
                    + (hint is null ? "" : " " + hint)
                    + " Pass source= the copy to place — a Data-relative path (resolved through the VFS, with"
                    + " source_provider= to name which mod's copy), a full loose path, '<archive.bsa>|<entry>', or a '.bsa' path."
                    // The commonest way here is that the only copy lives in a mod MO2 does not load, and naming a mod reaches it.
                    + " " + WriteSentences.PlaceSourceNameReachesUnticked
                    + (res.ReadIncomplete ? " " + WriteSentences.PlaceSourceScanIncomplete : ""),
                    winner);
            }
            var (b, desc, err) = ReadResolvedSource(view, pick.Source!);
            if (err is not null) return PlaceResult.Fail(rel, err, winner);
            bytes = b!;
            if (pick.Source!.OffOrder)
            {
                offOrderProvider = pick.Source.ProviderName; offOrderOwnerEnabled = pick.Source.OwnerEnabled;
                offOrderKind = pick.Source.Kind;
            }
            // A source read from a different path than the destination is a RENAME and the render has to say so; keyed on the paths differing, not on a source being named.
            sourceDesc = sourceNamed && !SameAssetPath(srcRel, rel) ? $"{srcRel} — {desc}" : desc!;
        }

        // ---- crash-atomic place under the owned folder (sources untouched; same-volume staging done in the core) ----
        var dest = LooseListings.OnDisk(outDir, rel);
        PriorFile prior;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            prior = AtomicFile.WriteAllBytes(dest, bytes);
        }
        catch (Exception ex)
            { return PlaceResult.Fail(rel, ex is TargetHeldOpenException ? ex.Message : $"could not write '{rel}' into the patch folder: {ex.Message}", winner); }

        // ---- integrity: truncation / short-write detection, not a content hash — the swap is atomic ----
        long size; try { size = new FileInfo(dest).Length; } catch { size = -1; }
        if (size != bytes.Length)
            return PlaceResult.Fail(rel,
                $"wrote '{rel}' but its on-disk size ({size}) does not match the {bytes.Length} source byte(s) — verify before relying on it.", winner);
        return new PlaceResult(rel, true, bytes.Length, sourceDesc, winner, null)
            { SourceOffOrderProvider = offOrderProvider, SourceOffOrderOwnerEnabled = offOrderOwnerEnabled, SourceOffOrderKind = offOrderKind,
              WinnerIsOverwrite = winnerIsOverwrite, WinnerIsDestination = winnerIsDestination,
              WinnerLosesOnEnable = winnerLosesOnEnable,
              FolderState = standing.State, SortNeed = standing.SortAbove(winnerSrc?.ProviderName), Prior = prior };
    }

    /// <summary>Read an ON-DISK source= the caller named exactly: an archive-plus-entry pair, a '.bsa' path (the entry
    /// is the destination rel-path), or a fully-qualified loose path. A Data-relative source never reaches here.</summary>
    static (byte[]? bytes, string? desc, string? error) ReadExplicitSource(AssetResolver.AssetView view, string source, string destRel)
    {
        // The whole-string trim happened in NormalizeSourceArg; the per-part trims stay, because each side of a pair can carry its own quotes.
        int bar = source.IndexOf('|');
        if (bar >= 0)
            return ReadBsaEntry(view, source[..bar].Trim().Trim('"'), source[(bar + 1)..].Trim().Trim('"'));
        if (source.EndsWith(".bsa", StringComparison.OrdinalIgnoreCase))
            return ReadBsaEntry(view, source, destRel);                        // .bsa with no explicit entry → entry := the destination path
        string path;
        try { path = Path.GetFullPath(source); }
        catch (Exception ex) { return (null, null, $"source '{source}' is not a usable path: {ex.Message}"); }
        if (!File.Exists(path)) return (null, null, $"source file not found: '{path}'.");
        try { return (File.ReadAllBytes(path), $"loose file {path}", null); }
        catch (Exception ex) { return (null, null, $"could not read source file '{path}': {ex.Message}"); }
    }

    /// <summary>Read the bytes of an AUTO-resolved provider: loose off disk, or a BSA's single entry natively.</summary>
    static (byte[]? bytes, string? desc, string? error) ReadResolvedSource(AssetResolver.AssetView view, PlacementSource s)
    {
        if (s.Kind == AssetKind.Loose)
        {
            var p = s.LooseFilePath!;
            if (!File.Exists(p)) return (null, null, $"the resolved loose source '{p}' is no longer on disk.");
            try { return (File.ReadAllBytes(p), $"loose file {p} (from {s.ProviderName})", null); }
            catch (Exception ex) { return (null, null, $"could not read resolved source '{p}': {ex.Message}"); }
        }
        return ReadBsaEntry(view, s.ArchivePath!, s.EntryPath);
    }

    /// <summary>Read one entry out of a BSA through the view's reader, with named errors for a missing archive, a missing entry, or an unreadable archive.</summary>
    static (byte[]? bytes, string? desc, string? error) ReadBsaEntry(AssetResolver.AssetView view, string archive, string entry)
    {
        string ap;
        try { ap = Path.GetFullPath(archive.Trim('"')); }
        catch (Exception ex) { return (null, null, $"source archive '{archive}' is not a usable path: {ex.Message}"); }
        if (!File.Exists(ap)) return (null, null, $"source archive not found: '{ap}'.");
        try
        {
            var b = view.ReadEntry(ap, entry);
            if (b is null) return (null, null, $"entry '{entry}' not found inside archive '{Path.GetFileName(ap)}'.");
            return (b, $"{Path.GetFileName(ap)}|{entry}", null);
        }
        catch (Exception ex) { return (null, null, $"could not read archive '{Path.GetFileName(ap)}': {ex.Message}"); }
    }

    /// <summary>A human label for the current winner (the sort target). "ModX (loose)" / "Y.bsa (BSA)".</summary>
    static string DescribeSource(PlacementSource s) => $"{s.ProviderName} ({(s.Kind == AssetKind.Bsa ? "BSA" : "loose")})";

    /// <summary>Do two Data-relative paths name the SAME asset, by the key the VFS resolves on? Both are already validated, so the remaining axis is CASE.</summary>
    static bool SameAssetPath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The ONE normalization of a caller's source= — trim, then strip surrounding quotes — applied ahead of the routing decision and every consumer.</summary>
    static string? NormalizeSourceArg(string? source)
    {
        var s = source?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        s = s.Trim('"').Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    /// <summary>Whether a <c>source=</c> is one a provider pole can apply to: nothing named, or a Data-relative path.
    /// False for an on-disk file, so a CALL-LEVEL pole must not be attached to such a member at all.</summary>
    internal static bool SourceTakesAProvider(string? source)
    {
        var s = NormalizeSourceArg(source);
        return string.IsNullOrEmpty(s) || IsVfsSource(s!);
    }

    /// <summary>Does this source= name a copy through the VFS rather than one exact file on disk? Fully qualified, not
    /// merely rooted, and the qualified test runs BEFORE the extension test, since a mod may ship a .bsa as an asset.</summary>
    static bool IsVfsSource(string source)
    {
        if (source.IndexOf('|') >= 0) return false;                      // '<archive.bsa>|<entry>' — an entry, not a path
        if (!Path.IsPathFullyQualified(source)) return true;             // Data-relative ⇒ the VFS answers, whatever it ends in
        return false;                                                    // a volume or UNC path ⇒ one exact file (or archive) on disk
    }

}
