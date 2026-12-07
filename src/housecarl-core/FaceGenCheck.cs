using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace HousecarlCore;

/// <summary>The FACEGEN sweep: for every NPC in scope, which mod wins the head .nif, which wins the face .dds, and
/// which plugin wins the NPC_ record behind them, joined into one row per NPC. What a dark face is, the classes, the
/// union population, the exclusions and the stale-bake pole are all in docs/facegen.md.</summary>
public static class FaceGenCheck
{
    /// <summary>The face fields the bake is built from — the comparison surface for a stale bake (docs/facegen.md).</summary>
    public static readonly IReadOnlyList<string> FaceFields = new[]
    {
        "HeadParts", "FaceMorph", "FaceParts", "TintLayers", "HairColor", "HeadTexture", "TextureLighting",
    };

    /// <summary>The one field whose disagreement is not a stale bake: hair colour is applied at runtime.</summary>
    public const string HairColorPath = "HairColor";

    /// <summary>The marker <see cref="FieldsDiff"/> puts on a list whose items are the SAME in a different order — not a stale bake.</summary>
    public const string OrderOnlyDelta = "ORDER DIFFERS from";

    /// <summary>The two Data-relative folder trees a facegen bake lives under, for the file half of the union.</summary>
    public const string GeomRoot = @"meshes\actors\character\facegendata\facegeom";
    public const string TintRoot = @"textures\actors\character\facegendata\facetint";

    static readonly Type[] NpcTypes = { typeof(INpcGetter) };

    /// <summary>Sweep <paramref name="scope"/> (plugin filenames; null or empty = every NPC in the active order).
    /// <paramref name="pluginsInMod"/> maps a provider to the plugin filenames it ships — a fact about the MO2
    /// composition, which lives above core; null means the provider's folder could not be listed, which is counted
    /// apart from a provider that ships none. <paramref name="limit"/> caps COLLECTED findings, never the totals.</summary>
    public static FaceGenCheckResult Run(LoadOrderResolver resolver, LoadOrderResolver.IndexView view,
                                         AssetResolver.AssetView assets,
                                         Func<string, IReadOnlyList<string>?> pluginsInMod,
                                         IReadOnlyList<string>? scope, int limit,
                                         IReadOnlyList<(string Name, string Path)>? offOrder = null,
                                         SweepScope? recordScope = null,
                                         FaceGenFindingClass classes = FaceGenFindingClass.All,
                                         bool countsOnly = false,
                                         SweepExclusion.Resolved? exclude = null,
                                         Func<LoadOrderResolver.OverlaySession, Func<FormKey, FaceLink?>>? links = null)
    {
        var findings = new List<FaceGenFinding>();
        var withheld = new List<FaceGenFinding>();
        var byClass = new Dictionary<string, int>(StringComparer.Ordinal);
        var byMod = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int totalFound = 0, npcsScanned = 0, templated = 0, noPole = 0, noPoleUnreadable = 0, noFaceGenRace = 0, raceUnresolved = 0;
        int excludedFromScope = 0, charGenPreset = 0, player = 0, useTemplateFlag = 0, traitsNoTemplate = 0, skyPatcherFace = 0;
        bool listFamilySplit = classes != FaceGenFindingClass.All && classes.HasFlag(FaceGenFindingClass.FamilySplit);
        bool listNeverBaked = classes != FaceGenFindingClass.All && classes.HasFlag(FaceGenFindingClass.NeverBaked);

        // The scope's plugin targets. An off-order file is swept as its own overlay, as the errors family does it.
        var targets = new List<string>();
        if (scope is { Count: > 0 })
        {
            foreach (var p in scope)
            {
                var name = (p ?? "").Trim();
                if (name.Length == 0) continue;
                if (!view.ContainsPlugin(name)) continue;              // the caller split off-order already
                if (!targets.Contains(name, StringComparer.OrdinalIgnoreCase)) targets.Add(name);
            }
        }
        // The exclusion axis, applied to the SWEEP on every lane; a name the caller TYPED that is in no lane's scope
        // is a typo and refuses, exactly as the errors family refuses it.
        var dropped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (exclude is { } ex)
        {
            var inScope = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (scope is { Count: > 0 })
            {
                foreach (var t in targets) inScope.Add(t);
                if (offOrder is { Count: > 0 }) foreach (var o in offOrder) inScope.Add(o.Name);
            }
            else
                foreach (var n in resolver.PluginNames)
                    if (!view.ExcludedPlugins.ContainsKey(n)) inScope.Add(n);

            // Only the names the CALLER TYPED are held against the scope; a group member that is not here is ordinary.
            foreach (var name in ex.TypedNames)
                if (!inScope.Contains(name))
                    return FaceGenCheckResult.Fail(
                        $"exclude= names '{name}', which is not in the scope this facegen sweep would cover.{view.AbsenceClause(name)} "
                        + "Nothing was swept — an exclusion that matches nothing would return the findings you asked to leave out.")
                           with { Epoch = view.Epoch };

            foreach (var n in ex.Names) dropped.Add(n);
            int scopeBefore = inScope.Count;
            targets.RemoveAll(dropped.Contains);
            if (offOrder is { Count: > 0 }) offOrder = offOrder.Where(o => !dropped.Contains(o.Name)).ToList();
            inScope.RemoveWhere(dropped.Contains);
            excludedFromScope = scopeBefore - inScope.Count;
            if (inScope.Count == 0)
                return FaceGenCheckResult.Fail(
                    $"exclude= removed every plugin this facegen sweep would have covered ({scopeBefore} in scope, all excluded) — "
                    + "there is nothing left to check. Narrow exclude=, or widen plugins=.") with { Epoch = view.Epoch };
        }

        // The NPCs this sweep judges, keyed so the file half below can ask whether a file belongs to an NPC at all.
        var judged = new HashSet<FormKey>();
        var offOrderScanned = new List<string>();
        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? scanError = null;
        // The record half's rows with their selection order; a stale-bake row waits in poleWait for its pole plugin's one read.
        var rows = new List<(int Order, FaceGenFinding Row)>();
        var poleWait = new List<(int Order, FaceGenFinding Row, FormKey Fk, string Pole, string WinnerPlugin, RecordFields Winner, string? OffOrder)>();

        using var session = resolver.OpenSession();
        // The face door over the winners, so the check's gate and pair are every lane's (docs/facegen.md).
        var reads = new RoundReads(keys => BodyGather.Winners(view, session, keys));
        // The host's SkyPatcher face links, built over this sweep's own session.
        var faces = new NpcFace(reads.Get, link: links?.Invoke(session));
        // The face roots of the NPCs a SkyPatcher line draws from another NPC, judged at their own keys after the selection.
        var donors = new List<FormKey>();

        // One plugin's bodies for many NPCs; an open fault surfaces raw, as the one-record read this replaced surfaced it.
        void Collect(string plugin, IReadOnlyCollection<FormKey> keys, Dictionary<FormKey, IMajorRecordGetter> sink)
        {
            try { view.CollectRecords(session, plugin, keys, sink); }
            catch (PluginUnreadableException e) when (e.InnerException is { } inner)
            { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(inner).Throw(); }
        }

        void Judge(FormKey fk, IMajorRecordGetter body, string winnerPlugin, bool offOrderFile, int order, bool donor = false)
        {
            if (!donor && recordScope is not null && !recordScope.Matches(fk, body)) return;
            if (!judged.Add(fk)) return;
            npcsScanned++;
            if (body is not INpcGetter npc) return;
            // A SkyPatcher line that draws the face from another NPC sets it after any template does: the face is that
            // NPC's bake, so this NPC is excluded and the face root is judged at its own key.
            if (faces.LinkOf(fk) is not null && faces.Of(fk, npc) is { Redirected: true } drawn)
            {
                skyPatcherFace++;
                donors.AddRange(drawn.Roots.Select(r => r.Root));
                return;
            }
            // A face drawn from a template root is that root's bake, not this NPC's: excluded, as is an NPC Mutagen
            // names no pair for, counted by the reason.
            // The flag alone says the face is a template root's, so the chain is not walked for an answer thrown away.
            if (NpcFace.DrawsFromTemplate(npc)) { templated++; return; }
            // With no Traits template the NPC is its own one root.
            var own = faces.Of(fk, npc).Roots.Single();
            switch (own.Gap)
            {
                case FaceGap.None: Classify(fk, body, winnerPlugin, offOrderFile, order, own.Mesh!, own.Tint!); return;
                case FaceGap.NoFaceGenHead: noFaceGenRace++; return;
                case FaceGap.TraitsNoTemplate: traitsNoTemplate++; return;
                case FaceGap.UseTemplate: useTemplateFlag++; return;
                default: raceUnresolved++; return;
            }
        }

        // exclude= narrows the SELECTION, not the judgement, so an NPC is out only when EVERY plugin touching it is
        // excluded. The winner is tested first, which is free.
        bool ExcludedOut(FormKey fk, string winner)
        {
            if (dropped.Count == 0 || !dropped.Contains(winner)) return false;
            var touching = view.TouchingPlugins(fk);
            return touching is null || touching.All(dropped.Contains);
        }

        try
        {
            int next = 0;                                                    // the selection order of the next NPC judged
            if (targets.Count > 0)
            {
                // A plugin scope selects the NPCs those plugins touch, then judges each at its LOAD-ORDER WINNER.
                var want = new List<(FormKey Fk, string Winner, int Order)>();
                var seen = new HashSet<FormKey>();
                foreach (var (fk, _, _, _) in view.RecordsIn(targets, NpcTypes))
                    if (seen.Add(fk) && view.ResolveWinner(fk) is { } w) want.Add((fk, w.WinnerPlugin, want.Count));
                foreach (var g in want.GroupBy(x => x.Winner, StringComparer.OrdinalIgnoreCase))
                {
                    var bodies = new Dictionary<FormKey, IMajorRecordGetter>();
                    Collect(g.Key, g.Select(x => x.Fk).ToHashSet(), bodies);
                    foreach (var x in g)
                        if (bodies.TryGetValue(x.Fk, out var body)) Judge(x.Fk, body, x.Winner, offOrderFile: false, x.Order);
                }
                next = want.Count;
            }
            else if (scope is not { Count: > 0 })
            {
                foreach (var (fk, _, body) in view.WinnerRecordsOfType(NpcTypes))
                {
                    var winner = view.ResolveWinner(fk)?.WinnerPlugin ?? fk.ModKey.FileName.String;
                    if (ExcludedOut(fk, winner)) continue;
                    Judge(fk, body, winner, offOrderFile: false, next++);
                }
            }

            if (offOrder is { Count: > 0 })
                foreach (var (name, path) in offOrder)
                {
                    offOrderScanned.Add(name);
                    ISkyrimModGetter? ov = null;
                    try
                    {
                        ov = MidCallChange.Open(path, () => SharedRead.Overlay(path));
                        foreach (var body in SweepScope.RecordsFrom(ov, new SweepScope(null, null, NpcTypes, "NPC_")))
                            Judge(body.FormKey, body, name, offOrderFile: true, next++);
                    }
                    catch (Exception e) { scanError ??= $"{name}: {e.GetType().Name}: {e.Message}"; }
                    finally { (ov as IDisposable)?.Dispose(); }
                }

            // Each face root a SkyPatcher line draws from, judged once at its load-order winner, whatever the scope.
            foreach (var d in donors)
                if (view.ResolveWinner(d) is { } dw && reads.Get(d) is { } db)
                    Judge(d, db, dw.WinnerPlugin, offOrderFile: false, next++, donor: true);

            // The stale-bake poles, one read per pole plugin; only the verdicts outlive its group.
            foreach (var g in poleWait.GroupBy(p => p.Pole, StringComparer.OrdinalIgnoreCase))
            {
                var owners = new Dictionary<FormKey, IMajorRecordGetter>();
                try { Collect(g.Key, g.Select(p => p.Fk).ToHashSet(), owners); }
                catch (Exception e) when (g.All(p => p.OffOrder is not null))
                {
                    // Off-order NPCs only: this pole's stale verdicts are dropped and the sweep is flagged partial.
                    scanError ??= $"{g.First().OffOrder}: {e.GetType().Name}: {e.Message}";
                    continue;
                }
                foreach (var p in g)
                {
                    if (!owners.TryGetValue(p.Fk, out var owner)) { noPole++; continue; }
                    if (StaleWhy(owner, p.Winner, p.WinnerPlugin, p.Pole) is { } why) Keep(p.Order, p.Row with { Detail = why });
                }
            }
            foreach (var (_, row) in rows.OrderBy(r => r.Order)) Add(row);
        }
        catch (Exception e)
        {
            return FaceGenCheckResult.Fail(
                $"the facegen sweep could not finish — {e.GetType().Name}: {e.Message}. Narrow it with plugins= and "
                + "retry; a partial sweep is not returned, because a short list would read as a clean order.")
                   with { Epoch = view.Epoch };
        }

        // ---- the FILE half of the union: every facegen file whose key belongs to no NPC this sweep judged ----
        int filesSeen = 0;
        // Only meaningful over the WHOLE order — under any narrowing a file for an out-of-scope NPC is not inert, and
        // reporting it would be a claim about records this call never read (docs/facegen.md).
        bool wholeOrder = scope is not { Count: > 0 } && (offOrder is null || offOrder.Count == 0)
                       && recordScope is null && dropped.Count == 0;
        if (wholeOrder)
        {
            // One canonical set per TREE, so a 00-prefixed .dds cannot vouch for a foreign-index .nif beside it.
            var seenGeom = new Dictionary<string, HashSet<uint>>(StringComparer.OrdinalIgnoreCase);
            var seenTint = new Dictionary<string, HashSet<uint>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, HashSet<uint>> SeenIn(bool mesh) => mesh ? seenGeom : seenTint;
            var files = new List<(string Folder, string Name, bool Mesh)>();
            foreach (var (root, mesh) in new[] { (GeomRoot, true), (TintRoot, false) })
                foreach (var rel in assets.EnumerateUnder(root))
                {
                    var tail = rel.Length > root.Length + 1 ? rel[(root.Length + 1)..] : "";
                    int cut = tail.IndexOf('\\');
                    if (cut <= 0) continue;                               // a loose file directly under the root: no master folder
                    files.Add((tail[..cut], tail[(cut + 1)..], mesh));
                }
            filesSeen = files.Count;

            // Pass 1: which local ids each folder has a CANONICAL (00-prefixed) file for. A non-canonical file is a
            // foreign index only against one of these, so both passes are needed.
            foreach (var (folder, name, mesh) in files)
                if (ParseKeyFile(name) is { } p && p.Index == 0)
                {
                    var seen = SeenIn(mesh);
                    if (!seen.TryGetValue(folder, out var set)) seen[folder] = set = new HashSet<uint>();
                    set.Add(p.Local);
                }

            foreach (var (folder, name, mesh) in files)
            {
                var parsed = ParseKeyFile(name);
                if (parsed is null)
                {
                    Emit(FaceGenFindingClass.Inert, null, folder, null, null, null,
                         $"{folder}\\{name} — the filename is not the eight-hex form a bake is keyed by");
                    continue;
                }
                var (index, local) = parsed.Value;
                if (!view.ContainsPlugin(folder))
                {
                    Emit(FaceGenFindingClass.Inert, null, folder, null, null, null,
                         $"{folder}\\{name} — '{folder}' is not a plugin in this load order, so the engine never reads this path");
                    continue;
                }
                var fk = new FormKey(ModKey.FromFileName(folder), local);
                if (index != 0)
                {
                    // A same-local-id file carrying somebody else's index byte, INFERRED from the file itself: the
                    // canonical path is the 00-prefixed one, and this sits under a name the engine does not look up.
                    if (!SeenIn(mesh).TryGetValue(folder, out var set) || !set.Contains(local))
                        Emit(FaceGenFindingClass.ForeignIndex, fk, folder, null, null, null,
                             $"{folder}\\{name} — index byte {index:X2}, not the canonical 00; no 00{local:X6}"
                             + $"{Path.GetExtension(name)} exists beside it");
                    continue;
                }
                if (judged.Contains(fk)) continue;                         // answered by the record half above
                if (view.ResolveWinner(fk) is not { } w)
                {
                    Emit(FaceGenFindingClass.Inert, fk, folder, null, null, null,
                         $@"{folder}\{name} — no plugin in this order defines this FormID, so no NPC reads this bake");
                    continue;
                }
                // Resolves to something that is not an NPC: the index knows the record's class, so no body is read.
                if (view.WinnerClassOf(fk) is { } cls && !typeof(INpcGetter).IsAssignableFrom(cls))
                    Emit(FaceGenFindingClass.Inert, fk, folder, w.WinnerPlugin, null, null,
                         $@"{folder}\{name} — this FormID is a {TypeNameOf(cls)}, not an NPC, so no actor reads this bake");
            }
        }

        var histClass = SweepFindings.Histogram(byClass);
        var histMod = SweepFindings.Histogram(byMod);
        var filterNote = SweepFindings.FilterNote(
            wholeOrder ? null : SweepFindings.ScopedCountsClaim,
            recordScope?.Label,
            scope is { Count: > 0 } ? $"plugins=[{string.Join(", ", targets.Concat(offOrderScanned))}]" : null,
            Describe(classes),
            // Stated whenever the caller PASSED an exclusion, zero included: one that leaves no trace reads as ignored.
            exclude is not null ? $"exclude= left out {excludedFromScope} plugin(s)" : null);

        return new FaceGenCheckResult(findings, npcsScanned, templated, filesSeen, totalFound, noPole,
                                      histClass, histMod, countsOnly, view.ExcludedPlugins, null,
                                      offOrderScanned, filterNote, classes, view.Epoch, limit, scanError,
                                      assets.ReadIncomplete, wholeOrder, noFaceGenRace, raceUnresolved, withheld,
                                      assets.RootFailures, NoComparisonPoleUnreadable: noPoleUnreadable,
                                      ArchiveFailures: assets.BsaFailures,
                                      NeverBakedCharGenPreset: charGenPreset, NeverBakedPlayer: player,
                                      NpcsUseTemplateFlag: useTemplateFlag, NpcsTraitsNoTemplate: traitsNoTemplate,
                                      NpcsSkyPatcherFace: skyPatcherFace);

        // ---- the per-NPC join ---------------------------------------------------------------------
        void Classify(FormKey fk, IMajorRecordGetter body, string winnerPlugin, bool offOrderFile, int order, string meshPath, string tintPath)
        {
            var mesh = Half(meshPath, out var meshHidden);
            var tint = Half(tintPath, out var tintHidden);
            string master = fk.ModKey.FileName.String;

            FaceGenFindingClass cls;
            string? detail = null;
            if (mesh is { } mw && tint is { } tw)
            {
                if (string.Equals(mw.Layer, tw.Layer, StringComparison.OrdinalIgnoreCase))
                {
                    // A clean pair: both halves come out of ONE MO2 layer — the layer, not the provider name, is what
                    // makes a pair clean. The remaining question is whether the winning record still agrees with the
                    // plugin whose mod baked these files.
                    var (pole, unreadable) = PoleFor(fk, winnerPlugin, mw.Layer);
                    if (pole is null) { if (unreadable) noPoleUnreadable++; else noPole++; return; }
                    if (string.Equals(pole, winnerPlugin, StringComparison.OrdinalIgnoreCase)) return;
                    if (!classes.HasFlag(FaceGenFindingClass.StaleBake)) return;  // not asked for: no pole read
                    poleWait.Add((order, RowOf(FaceGenFindingClass.StaleBake, null), fk, pole, winnerPlugin,
                                  ReadEngine.ReadFields(body, FaceFields, depth: 4), offOrderFile ? winnerPlugin : null));
                    return;
                }
                else cls = OneProduct(mw.Layer, tw.Layer) ? FaceGenFindingClass.FamilySplit
                                                         : FaceGenFindingClass.SplitBake;
            }
            else if (mesh is not null) { cls = FaceGenFindingClass.TintAbsent; detail = tintHidden?.Sentence(); }
            else if (tint is not null) { cls = FaceGenFindingClass.MeshAbsent; detail = meshHidden?.Sentence(); }
            else if (NeverBakedKind(fk, body) is { } kind)
            {
                // No bake is expected for this NPC: its own class, withheld by default like family_split.
                cls = FaceGenFindingClass.NeverBaked;
                detail = kind;
                if (classes.HasFlag(cls))
                {
                    if (kind == KindPlayer) player++;
                    else charGenPreset++;
                }
            }
            else
            {
                cls = FaceGenFindingClass.BakeAbsent;
                // A bake MO2 hides is the answer before any guess about the record.
                detail = meshHidden?.Sentence() ?? tintHidden?.Sentence();
                if (detail is null && body is INpcGetter n && NoHeadOrFaceData(n)) detail = NoHeadHint;
            }

            if (!classes.HasFlag(cls)) return;                              // Add would drop it
            Keep(order, RowOf(cls, detail));

            FaceGenFinding RowOf(FaceGenFindingClass c, string? why)
                => new(fk.ToString(), body.EditorID, master, winnerPlugin + (offOrderFile ? " (off-order)" : ""),
                       WinnerText(mesh), WinnerText(tint), Token(c), Fix(c), why, (mesh ?? tint)?.Layer);
        }

        // counts_only lists no rows, so their order does not matter and a row is counted at once.
        void Keep(int order, FaceGenFinding row)
        {
            if (countsOnly) Add(row);
            else rows.Add((order, row));
        }

        // One half of the pair: the winning provider plus the MO2 LAYER it lives in. A BSA carries its layer down
        // from the source the resolver picked, so a layer can never belong to an archive that shares the filename.
        FaceGenHalf? Half(string relPath, out HiddenCopies? hidden)
        {
            var hit = assets.Resolve(relPath);
            hidden = hit.Hidden;
            if (hit is not { Exists: true, Winner: { } w }) return null;
            return new FaceGenHalf(w.Source, w.Kind, w.OwningMod is { Length: > 0 } mod ? mod : w.Source);
        }

        // Two layers of ONE product, as far as their NAMES can say — a heuristic the response names as one.
        static bool OneProduct(string a, string b)
        {
            var x = Normalize(a);
            var y = Normalize(b);
            if (x.Length == 0 || y.Length == 0) return false;
            if (x == y) return true;                                       // the same mod, loose over its own BSA
            var (shorter, longer) = x.Length <= y.Length ? (x, y) : (y, x);
            // A boundary prefix only: "kids in nirn" covers "kids in nirn - update", "bijin" does not cover "bijin warmaidens".
            return shorter.Length >= 6 && longer.StartsWith(shorter, StringComparison.Ordinal)
                && longer.Length > shorter.Length && !char.IsLetterOrDigit(longer[shorter.Length]);
        }

        static string Normalize(string s)
        {
            var t = s.Trim();
            foreach (var suffix in new[] { ".bsa", ".ba2" })
                if (t.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) t = t[..^suffix.Length];
            return t.ToLowerInvariant();
        }

        // The record axis, run only on a clean pair: the FACEGEN OWNER's plugin whose copy the winner is compared with
        // (docs/facegen.md), or the winner itself when the bake's own layer ships it: they agree by construction.
        (string? Pole, bool Unreadable) PoleFor(FormKey fk, string winnerPlugin, string layer)
        {
            var shipped = pluginsInMod(layer);
            if (shipped is null) return (null, true);                       // the folder would not list: untested, not "ships none"
            if (shipped.Count == 0) return (null, false);
            // The pole both ships in the bake's own layer AND touches this record. Asking the touching list first is
            // what keeps a whole-order sweep affordable.
            var touching = view.TouchingPlugins(fk);
            if (touching is null) return (null, false);
            string? pole = null;
            foreach (var name in touching)                                  // priority order, so the last match wins
            {
                if (!shipped.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                if (string.Equals(name, winnerPlugin, StringComparison.OrdinalIgnoreCase)) return (name, false);
                pole = name;
            }
            return (pole, false);
        }

        // The stale verdict for one NPC against its pole's copy, or null when the face fields agree.
        static string? StaleWhy(IMajorRecordGetter ownerBody, RecordFields winner, string winnerPlugin, string pole)
        {
            var theirs = ReadEngine.ReadFields(ownerBody, FaceFields, depth: 4);
            var diff = FieldsDiff.Compare(theirs, winner, referenceLabel: "winner");
            // Two deltas are not a stale bake — HairColor and an order-only list difference (docs/facegen.md).
            var real = diff.Deltas
                           .Where(d => !d.StartsWith(HairColorPath, StringComparison.Ordinal)
                                    && !d.Contains(OrderOnlyDelta, StringComparison.Ordinal))
                           .ToList();
            if (real.Count == 0) return null;
            return $"winner {winnerPlugin} disagrees with the bake's own plugin {pole} on "
                 + string.Join(", ", real.Take(3)) + (real.Count > 3 ? $" (+{real.Count - 3} more)" : "");
        }

        static string? WinnerText(FaceGenHalf? h)
            => h is null ? null
             : h.Provider + (h.Kind == AssetKind.Loose ? " (loose)" : " (BSA)")
             + (string.Equals(h.Provider, h.Layer, StringComparison.OrdinalIgnoreCase) ? "" : " in " + h.Layer);

        void Emit(FaceGenFindingClass cls, FormKey? fk, string master, string? winner, string? mesh, string? tint,
                  string detail)
        {
            if (!reported.Add(cls + "|" + (fk?.ToString() ?? detail))) return;
            Add(new FaceGenFinding(fk?.ToString(), null, master, winner, mesh, tint, Token(cls), Fix(cls), detail, null));
        }

        void Add(FaceGenFinding f)
        {
            var cls = ClassOf(f.Class);
            if (!classes.HasFlag(cls)) return;
            totalFound++;
            byClass[f.Class] = byClass.GetValueOrDefault(f.Class) + 1;
            if (f.OwningMod is { Length: > 0 } m) byMod[m] = byMod.GetValueOrDefault(m) + 1;
            // The withheld classes are COUNTED in the header and LISTED only when the caller named them; held aside rather
            // than dropped, so a to_file= artifact still carries every class (docs/facegen.md).
            if ((cls == FaceGenFindingClass.FamilySplit && !listFamilySplit)
                || (cls == FaceGenFindingClass.NeverBaked && !listNeverBaked))
            {
                if (!countsOnly && withheld.Count < limit) withheld.Add(f);
                return;
            }
            if (countsOnly || findings.Count >= limit) return;
            findings.Add(f);
        }
    }

    /// <summary>The Player's base record, whose face is built at runtime.</summary>
    public static readonly FormKey PlayerFormKey = new(new ModKey("Skyrim", ModType.Master), 0x7);

    const string KindPlayer = "the Player, whose face is built at runtime";
    const string KindPreset = "a CharGen face preset (IsCharGenFacePreset) with no bake";
    const string NoHeadHint = "no head parts and no face data; usually a voice or dummy actor, check whether it is placed";

    /// <summary>Which kind of NPC with no bake on disk is one that never gets one, or null for a real missing bake.</summary>
    static string? NeverBakedKind(FormKey fk, IMajorRecordGetter body)
    {
        if (fk == PlayerFormKey) return KindPlayer;
        if (body is not INpcGetter n) return null;
        return n.Configuration.Flags.HasFlag(NpcConfiguration.Flag.IsCharGenFacePreset) ? KindPreset : null;
    }

    /// <summary>No head parts and none of FaceMorph, FaceParts, TintLayers: the shape of a voice or dummy actor, though the CK bakes most such NPCs.</summary>
    static bool NoHeadOrFaceData(INpcGetter n)
        => n.HeadParts.Count == 0 && n.FaceMorph is null && n.FaceParts is null && n.TintLayers.Count == 0;

    /// <summary>A record's catalog type name, read the same way <see cref="ReadEngine"/> reads it so the two cannot spell one type differently.</summary>
    static string TypeNameOf(Type recordClass)
        => RecordNaming.StripGetterInterface(WriteEngine.PrimaryGetter(recordClass)?.Name ?? "record");

    /// <summary>Whether an NPC in this order draws the bake keyed <paramref name="plugin"/>\<paramref name="local"/>: the
    /// folder is a plugin in the order, the FormID's winner is an NPC (or of a class the index did not see), and that NPC
    /// takes no traits from a template, whose root's bake it is drawn with. <paramref name="winner"/> reads the winning
    /// body, asked only once the index says the key could be an NPC.</summary>
    public static bool NpcAt(LoadOrderResolver.IndexView view, string plugin, uint local, Func<FormKey, IMajorRecordGetter?> winner)
    {
        if (!view.ContainsPlugin(plugin)) return false;
        var fk = new FormKey(ModKey.FromFileName(plugin), local);
        if (view.ResolveWinner(fk) is null) return false;
        if (view.WinnerClassOf(fk) is { } cls && !typeof(INpcGetter).IsAssignableFrom(cls)) return false;
        return winner(fk) is not INpcGetter npc || !NpcFace.DrawsFromTemplate(npc);
    }

    /// <summary>Parse a facegen filename into its index byte and 6-hex local id, or null when it is not the eight-hex form.</summary>
    public static (byte Index, uint Local)? ParseKeyFile(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (stem.Length != 8) return null;
        foreach (var c in stem) if (!Uri.IsHexDigit(c)) return null;
        return ((byte)Convert.ToInt32(stem[..2], 16), Convert.ToUInt32(stem[2..], 16));
    }

    /// <summary>The class's token as a caller spells it in <c>findings=</c>.</summary>
    public static string Token(FaceGenFindingClass c) => c switch
    {
        FaceGenFindingClass.TintAbsent => "tint_absent",
        FaceGenFindingClass.MeshAbsent => "mesh_absent",
        FaceGenFindingClass.BakeAbsent => "bake_absent",
        FaceGenFindingClass.SplitBake => "split_bake",
        FaceGenFindingClass.StaleBake => "stale_bake",
        FaceGenFindingClass.FamilySplit => "family_split",
        FaceGenFindingClass.ForeignIndex => "foreign_index",
        FaceGenFindingClass.Inert => "inert",
        FaceGenFindingClass.NeverBaked => "never_baked",
        _ => c.ToString().ToLowerInvariant(),
    };

    /// <summary>The class one token names, or null.</summary>
    public static FaceGenFindingClass? ClassFor(string token)
    {
        foreach (var c in Registered) if (Token(c) == token) return c;
        return null;
    }

    static FaceGenFindingClass ClassOf(string token) => ClassFor(token) ?? FaceGenFindingClass.None;

    /// <summary>Every class this family reports, in the order a response renders them.</summary>
    public static readonly IReadOnlyList<FaceGenFindingClass> Registered = new[]
    {
        FaceGenFindingClass.TintAbsent, FaceGenFindingClass.MeshAbsent, FaceGenFindingClass.BakeAbsent,
        FaceGenFindingClass.SplitBake, FaceGenFindingClass.StaleBake, FaceGenFindingClass.FamilySplit,
        FaceGenFindingClass.ForeignIndex, FaceGenFindingClass.Inert, FaceGenFindingClass.NeverBaked,
    };

    /// <summary>One fix sentence per class — what to DO about a row, in the row itself.</summary>
    public static string Fix(FaceGenFindingClass c) => c switch
    {
        FaceGenFindingClass.TintAbsent => "Place the pair from the mesh's source; if the tint exists nowhere, re-bake in the Creation Kit (Ctrl+F4).",
        FaceGenFindingClass.MeshAbsent => "Place the pair from the tint's source.",
        FaceGenFindingClass.BakeAbsent => "This NPC needs a bake and has neither half anywhere — re-bake in the Creation Kit (Ctrl+F4).",
        FaceGenFindingClass.SplitBake => "Re-place BOTH halves from one source.",
        FaceGenFindingClass.StaleBake => "Forward the appearance from the facegen owner's plugin, or re-bake.",
        FaceGenFindingClass.FamilySplit => "Usually benign — one product's two halves. Verify only if this NPC renders wrong.",
        FaceGenFindingClass.ForeignIndex => "The bake is keyed to another load order's index byte — rename it to the canonical 00-prefixed name, or re-bake.",
        FaceGenFindingClass.Inert => "Not a face bug — no actor reads this path.",
        FaceGenFindingClass.NeverBaked => "No bake expected; if this NPC is placed and shows a dark face, bake it in the Creation Kit (Ctrl+F4).",
        _ => "",
    };

    /// <summary>The applied class filter spelled for the render, or null when every class is included.</summary>
    public static string? Describe(FaceGenFindingClass c)
        => c == FaceGenFindingClass.All ? null
         : "findings=[" + string.Join(", ", Registered.Where(r => c.HasFlag(r)).Select(Token)) + "]";

    /// <summary>The whole class vocabulary, for a refusal.</summary>
    public static string Vocabulary => string.Join(", ", Registered.Select(c => "'" + Token(c) + "'"));
}

/// <summary>One half of an NPC's bake as the VFS resolves it: the winning provider, whether it is loose or archived,
/// and the MO2 layer it lives in — the layer being what decides whether two halves are one bake.</summary>
public sealed record FaceGenHalf(string Provider, AssetKind Kind, string Layer);

/// <summary>The facegen family's finding classes; <see cref="FamilySplit"/> and <see cref="NeverBaked"/> are listed only under their own tokens (docs/facegen.md).</summary>
[Flags]
public enum FaceGenFindingClass
{
    None = 0,
    /// <summary>The mesh wins; the tint has no provider anywhere.</summary>
    TintAbsent = 1,
    /// <summary>The tint wins; the mesh has no provider anywhere.</summary>
    MeshAbsent = 2,
    /// <summary>The NPC needs a bake and NEITHER half exists anywhere in the order.</summary>
    BakeAbsent = 4,
    /// <summary>Both halves win, from different products — the head from one mod, the tint from another.</summary>
    SplitBake = 8,
    /// <summary>A clean same-source pair whose WINNING record disagrees with the facegen owner's plugin on the face fields.</summary>
    StaleBake = 16,
    /// <summary>Both halves win, from different mods of ONE product or a repack of its own archive. Benign by default.</summary>
    FamilySplit = 32,
    /// <summary>A same-local-id file carrying a different index byte in the same folder — a bake keyed to another order.</summary>
    ForeignIndex = 64,
    /// <summary>The key resolves to a placed reference, to no record, to a plugin not in this order, or the filename is malformed.</summary>
    Inert = 128,
    /// <summary>No half on disk, for the Player or a CharGen preset, which the CK never bakes. Listed only under its own token.</summary>
    NeverBaked = 256,
    All = TintAbsent | MeshAbsent | BakeAbsent | SplitBake | StaleBake | FamilySplit | ForeignIndex | Inert | NeverBaked,
}

/// <summary>One row: one NPC (or one orphaned file), the three winners that decide its face, and the class the join puts it in.</summary>
public sealed record FaceGenFinding(string? FormId, string? EditorId, string DefiningMaster, string? RecordWinner,
                                    string? MeshWinner, string? TintWinner, string Class, string Fix,
                                    string? Detail, string? OwningMod);

/// <summary>The result of <see cref="FaceGenCheck.Run"/>. <paramref name="NoComparisonPole"/> is how many clean
/// pairs the stale-bake test could not run on because the owner's mod ships no plugin; reported rather than folded
/// into "clean".</summary>
public sealed record FaceGenCheckResult(
    IReadOnlyList<FaceGenFinding> Findings,
    int NpcsScanned,
    int NpcsTemplated,
    int FilesSeen,
    int TotalFound,
    int NoComparisonPole,
    IReadOnlyList<SweepCount>? ByClass,
    IReadOnlyList<SweepCount>? ByOwningMod,
    bool CountsOnly,
    IReadOnlyDictionary<string, string> ExcludedPlugins,
    string? Error,
    IReadOnlyList<string>? OffOrderScanned = null,
    string? FilterNote = null,
    FaceGenFindingClass Classes = FaceGenFindingClass.All,
    string? Epoch = null,
    int Limit = 0,
    string? ScanError = null,
    bool ReadIncomplete = false,
    bool WholeOrder = false,
    int NpcsNoFaceGenRace = 0,
    int NpcsRaceUnresolved = 0,
    IReadOnlyList<FaceGenFinding>? Withheld = null,   // the family_split and never_baked rows held out of the listing
    IReadOnlyList<string>? RootFailures = null,   // the loose roots this build could not walk or list, each named with the reason; null or empty when every root read
    int NoComparisonPoleUnreadable = 0,            // clean pairs untested because the owner's folder could not be listed, kept apart from NoComparisonPole
    IReadOnlyList<string>? AssetWarnings = null,  // the asset build's own warnings (an archive list not found, a kept profile), set by the host on a sweep that ran; null or empty when it had none
    IReadOnlyList<string>? ArchiveFailures = null, // the archives this build could not open, each named with the reason, set on a sweep that ran; null or empty when every archive read
    int NeverBakedCharGenPreset = 0,   // the 'never_baked' rows by kind
    int NeverBakedPlayer = 0,
    int NpcsUseTemplateFlag = 0,       // excluded: ACBS 0x100, for which Mutagen names no face
    int NpcsTraitsNoTemplate = 0,      // excluded: the Traits flag with no Template, for which Mutagen names no face
    int NpcsSkyPatcherFace = 0)        // excluded: drawn from another NPC by a SkyPatcher line, whose face root is judged instead
{
    public bool Success => Error is null;

    /// <summary>Whether this sweep LISTS its benign 'family_split' rows rather than counting and withholding them.
    /// One spelling, read by every sentence that turns on it, so the transports cannot disagree.</summary>
    public bool FamilySplitListed
        => Classes != FaceGenFindingClass.All && Classes.HasFlag(FaceGenFindingClass.FamilySplit);

    /// <summary>Whether this sweep LISTS its 'never_baked' rows rather than counting and withholding them.</summary>
    public bool NeverBakedListed
        => Classes != FaceGenFindingClass.All && Classes.HasFlag(FaceGenFindingClass.NeverBaked);

    /// <summary>How many findings were ELIGIBLE for the listing, so a withheld row cannot make a complete listing claim the budget ran out.</summary>
    public int ListableFound
        => TotalFound
           - (FamilySplitListed ? 0 : CountOf(FaceGenFindingClass.FamilySplit))
           - (NeverBakedListed ? 0 : CountOf(FaceGenFindingClass.NeverBaked));

    /// <summary>How many findings of one class this sweep FOUND (never the capped listing's count).</summary>
    public int CountOf(FaceGenFindingClass c)
        => ByClass?.FirstOrDefault(r => r.Key == FaceGenCheck.Token(c))?.Count
        ?? Findings.Count(f => f.Class == FaceGenCheck.Token(c));

    public static FaceGenCheckResult Fail(string error) =>
        new(Array.Empty<FaceGenFinding>(), 0, 0, 0, 0, 0, null, null, false,
            new Dictionary<string, string>(), error);
}
