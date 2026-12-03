using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;

namespace HousecarlMcp;

// TextureReachRun — one call's texture reach over a live instance: the records (winners, SkyPatcher replayed), the
// meshes they name, the texture-set records their alternates name, and the archive-binding check, read per call and
// handed to TextureReach.Build. Not wired to any tool yet: the texture form and the textures check take it in later
// steps. Contract in docs/architecture/textures.md, Reach.

internal static class TextureReachRun
{
    /// <summary>How reach reads. <see cref="Light"/>: records of the types that can list a path, winners only, pruned
    /// walk; meshes by <see cref="NifShapeTextures.Light"/> where it lays out; else the whole parse and the whole walk.
    /// <see cref="Mods"/> scopes reach to those mod folders' own plugins' records and the meshes they win.
    /// <see cref="Phase"/> runs each phase by name, for a caller that times them.</summary>
    internal sealed record Options(bool Light, IReadOnlyList<string>? Mods = null,
                                   Action<string, Action<Dictionary<string, object>>>? Phase = null);

    /// <summary>Reach for the instance as it stands now, every read in one pinned build.</summary>
    internal static TextureReach Build(LoadOrderService svc, Options o)
    {
        ILoadOrderHost host = svc;
        var phase = o.Phase ?? ((_, body) => body(new Dictionary<string, object>()));
        var (pin, captured) = host.CapturePinAndAssets(null);
        var view = pin.View;
        var assets = captured.View;

        var plugins = o.Mods is null ? null : ModPlugins(assets, pin.Resolver.PluginNames, o.Mods);
        var records = new Dictionary<FormKey, ReachRecord>();
        HashSet<FormKey>? scoped = null;                                   // the named mods' own records, reaching or not
        var textureSets = new Dictionary<FormKey, ReachRecord>();
        using (var session = pin.Resolver.OpenSession())
        {
            phase("harvest", f =>
            {
                var unreadable = new List<PluginUnreadableException>();
                var types = o.Light ? TextureReachHarvest.RecordTypes : new[] { typeof(IMajorRecordGetter) };
                int read = 0;
                if (plugins is null)
                    foreach (var (fk, body, _, plugin) in view.RecordVersionsOfType(types, unreadable))
                    {
                        if (view.ResolveWinner(fk) is not { } w || !string.Equals(w.WinnerPlugin, plugin, StringComparison.OrdinalIgnoreCase)) continue;
                        read++;
                        Keep(body);
                    }
                else
                {
                    // RecordsIn reads every plugin when handed none, so a folder with no plugin reads no record.
                    scoped = plugins.Count == 0 ? new() : view.RecordsIn(plugins, types).Select(r => r.fk).ToHashSet();
                    OrderedGather.ForEachGroup(view, session, scoped, (bodies, asked) =>
                    {
                        foreach (var fk in asked) if (bodies.GetValueOrDefault(fk) is { } b) { read++; Keep(b); }
                    });
                }
                f["records_read"] = read;
                f["records_reaching"] = records.Count;
                f["unreadable_plugins"] = unreadable.Count;
            });

            phase("skypatcher", f =>
            {
                var replay = svc.AssetArea.OpenSkyPatcherReplay(captured, view, session, out _)!;
                var targets = SkyPatcherTargets(replay, view, scoped);
                int replayed = 0;
                OrderedGather.ForEachGroup(view, session, targets, (bodies, asked) =>
                {
                    foreach (var fk in asked)
                    {
                        var r = replay.Replay(fk, bodies.GetValueOrDefault(fk));
                        if (r.Error is not null || r.IsUnpatchable || r.Copy is null) continue;
                        replayed++;
                        records.Remove(fk);
                        Keep(r.Copy);
                    }
                });
                f["targets"] = targets.Count;
                f["replayed"] = replayed;
            });

            phase("texture sets", f =>
            {
                var missing = records.Values.SelectMany(r => r.Models).SelectMany(m => m.Alternates).Select(a => a.TextureSet)
                                     .Where(k => !k.IsNull && !records.ContainsKey(k)).ToHashSet();
                int fetched = 0;
                OrderedGather.ForEachGroup(view, session, missing, (bodies, asked) =>
                {
                    foreach (var fk in asked)
                        if (bodies.GetValueOrDefault(fk) is { } b && TextureReachHarvest.Of(b, o.Light, out _) is { } rr) { textureSets[fk] = rr; fetched++; }
                });
                f["fetched"] = fetched;
            });
        }
        foreach (var r in records.Values) if (r.TextureSetSlots.Count > 0) textureSets[r.Key] = r;

        var uncertain = BindingUncertain(captured, assets);
        IReadOnlyList<string>? unnamed = null;
        if (o.Mods is not null)
            unnamed = o.Mods.SelectMany(m => assets.EnumerateUnder("meshes", p => p.EndsWith(".nif", StringComparison.OrdinalIgnoreCase), 0, out _, m))
                            .Where(p => assets.ResolveForPlacement(p).Sources is { Count: > 0 } s && o.Mods.Contains(Owner(s[0]), StringComparer.OrdinalIgnoreCase))
                            .Select(p => TextureReach.PathKey(p)).Distinct().ToList();

        TextureReach reach = null!;
        phase("meshes + index", f =>
        {
            int light = 0;
            reach = TextureReach.Build(records.Values, textureSets, mesh =>
            {
                var m = ReadMesh(assets, mesh, o.Light, out bool wasLight);
                if (wasLight) light++;
                return m;
            }, uncertain, o.Mods is not null, unnamed);
            f["meshes"] = reach.Meshes.Count;
            f["meshes_light"] = light;
            f["meshes_unread"] = reach.Meshes.Count(m => m.Value is not null);
            f["meshes_whole"] = reach.Meshes.Count - light - reach.Meshes.Count(m => m.Value is not null);
            f["uses"] = reach.Uses.Count;
        });
        return reach;

        void Keep(IMajorRecordGetter body)
        {
            if (TextureReachHarvest.Of(body, o.Light, out _) is { } r) records[r.Key] = r;
        }
    }

    /// <summary>The header of every copy of every texture in the build, keyed path|provider|archive, each as one line of
    /// its facts (or the read's error): <paramref name="light"/> reads a copy's head and length
    /// (<see cref="AssetResolver.AssetView.ReadHead"/>), else its whole bytes. For measuring and for holding the two equal.</summary>
    internal static Dictionary<string, string> ReadHeaders(AssetResolver.AssetView assets, bool light)
    {
        var heads = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in assets.EnumerateUnder("textures"))
        {
            if (!path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var s in assets.ResolveForPlacement(path).Sources)
            {
                string fact;
                if (light)
                {
                    var (head, length, error) = assets.ReadHead(s, TextureHeader.HeadLength);
                    fact = head is null ? "error: " + error : HeaderKey(TextureHeader.Read(head, length));
                }
                else
                {
                    var (bytes, error) = assets.ReadSource(s);
                    fact = bytes is null ? "error: " + error : HeaderKey(TextureHeader.Read(bytes));
                }
                heads[$"{TextureReach.PathKey(path)}|{s.ProviderName}|{s.ArchivePath}"] = fact;
            }
        }
        return heads;
    }

    /// <summary>A header's facts as one line.</summary>
    internal static string HeaderKey(TextureHeader h) => (h with { Validity = Array.Empty<TextureValidity>() }) + string.Join(",", h.Validity);

    /// <summary>One mesh's shapes off its winning copy: the light read where it lays out, else the whole parse.</summary>
    internal static MeshShapes ReadMesh(AssetResolver.AssetView assets, string mesh, bool light, out bool wasLight)
    {
        wasLight = false;
        var place = assets.ResolveForPlacement(mesh);
        if (place.Sources.Count == 0) return new MeshShapes(null, "nothing provides the mesh");
        var source = place.Sources[0];
        if (light)
        {
            var (stream, _, error) = assets.OpenSource(source);
            if (stream is null) return new MeshShapes(null, error);
            using (stream)
            {
                try
                {
                    if (NifShapeTextures.Light(stream) is { } shapes) { wasLight = true; return new MeshShapes(shapes, null); }
                }
                catch (Exception) { /* not as it lays out: read it whole below */ }
            }
        }
        var (bytes, err) = assets.ReadSource(source);
        if (bytes is null) return new MeshShapes(null, err);
        var (whole, parseErr) = NifShapeTextures.Heavy(bytes);
        return new MeshShapes(whole, parseErr);
    }

    /// <summary>The plugins in the order that sit at the root of the named mod folders.</summary>
    internal static IReadOnlyList<string> ModPlugins(AssetResolver.AssetView assets, IReadOnlyList<string> order, IReadOnlyList<string> mods)
    {
        var inOrder = new HashSet<string>(order, StringComparer.OrdinalIgnoreCase);
        return mods.SelectMany(m => assets.LooseRootFiles(m) ?? Array.Empty<string>())
                   .Select(Path.GetFileName).OfType<string>().Where(inOrder.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The mod a copy belongs to: a loose copy's root, a packed copy's mod folder.</summary>
    static string Owner(PlacementSource s) => s.Kind == AssetKind.Loose ? s.ProviderName : s.OwningMod ?? s.ProviderName;

    /// <summary>The records SkyPatcher's enabled lines name, explicitly or by a filter on a whole type; within
    /// <paramref name="scope"/> when given.</summary>
    static HashSet<FormKey> SkyPatcherTargets(AssetLayers.SkyPatcherReplay replay, LoadOrderResolver.IndexView view,
                                              IReadOnlySet<FormKey>? scope)
    {
        var targets = new HashSet<FormKey>();
        var broadTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int broad = 0;
        foreach (var folder in replay.Scan.Folders)
        {
            if (folder.Catalog is null || !folder.PatchingEnabled) continue;
            var eids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int before = broad;
            foreach (var ol in SkyPatcherDiscovery.OrderedLines(folder))
                SkyPatcherConflicts.CollectExplicitPrimaryTargets(ol.Parsed, replay.Catalog, folder.Catalog, targets, eids, ref broad);
            var types = replay.FieldMap.ForSubfolder(folder.Subfolder).Select(m => m.RecordType).ToList();
            if (broad > before) broadTypes.UnionWith(types);
            foreach (var eid in eids)
                if (RuntimeTargets.Resolve(eid, types.Select(t => (string?)t), replay.Forms) is { } k) targets.Add(k);
        }
        if (broadTypes.Count > 0)
            foreach (var fk in scope ?? (IEnumerable<FormKey>)view.RecordKeys())
                if (view.WinnerClassOf(fk) is { } c && broadTypes.Contains(RecordNaming.StripOverlay(c.Name))) targets.Add(fk);
        if (scope is not null) targets.IntersectWith(scope);
        return targets;
    }

    /// <summary>Whether a Data path's answer changes under the wider archive binding: an archive only that rule loads
    /// holds the path, and nothing provides it now or its winner is an archive at that archive's rank or below.</summary>
    static Func<string, bool> BindingUncertain(AssetCapture captured, AssetResolver.AssetView assets)
    {
        var warnings = new List<string>();
        var comp = Mo2LoadOrder.ReadComposition(captured.Roots.ProfileDir, warnings);
        var wider = ArchiveDiscovery.WiderBound(comp, GameIni.For(captured.Roots.ProfileDir), captured.Archives,
                                                captured.Roots.ModsDir, captured.Roots.DataDir, captured.Roots.OverwriteDir);
        var widerRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in wider)
        {
            IEnumerable<string> names;
            try { names = Mutagen.Bethesda.Archives.Archive.CreateReader(Mutagen.Bethesda.GameRelease.SkyrimSE, a.Path).Files.Select(f => f.Path).ToList(); }
            catch (Exception) { continue; }
            foreach (var n in names)
            {
                var k = TextureReach.PathKey(n);
                widerRank[k] = Math.Max(widerRank.GetValueOrDefault(k, int.MinValue), a.PluginRank);
            }
        }
        if (widerRank.Count == 0) return _ => false;
        var activeRank = captured.Archives.GroupBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Max(a => a.PluginRank), StringComparer.OrdinalIgnoreCase);
        return path =>
        {
            if (!widerRank.TryGetValue(TextureReach.PathKey(path), out var rank)) return false;
            var sources = assets.ResolveForPlacement(path).Sources;
            if (sources.Count == 0) return true;
            var win = sources[0];
            return win.Kind == AssetKind.Bsa && win.ArchivePath is { } ap && activeRank.GetValueOrDefault(ap, int.MinValue) <= rank;
        };
    }
}
