using HousecarlCore;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace HousecarlMcp;

// The SkyPatcher lines that set an NPC's face from another NPC: the runtime link the face door walks beside the Traits template.
internal sealed partial class AssetLayers
{
    /// <summary>The ops that write an NPC's face root at runtime; no other SkyPatcher NPC op does (docs/facegen.md).</summary>
    static readonly string[] FaceOps = { "copyVisualStyle", "setRandomVisualStyle", "addRandomVisualStyle" };

    /// <summary>One call's face links over the SkyPatcher layer of <paramref name="captured"/>, the layer read on the
    /// first ask: the line that sets an NPC's face, or null for an NPC no such line reaches.</summary>
    internal Func<FormKey, FaceLink?> FaceLinks(AssetCapture captured, LoadOrderResolver.IndexView view, LoadOrderResolver.OverlaySession session)
    {
        FaceLinkIndex? index = null;
        return fk => (index ??= new FaceLinkIndex(OpenSkyPatcherReplay(captured, view, session, out _)!, view)).Of(fk);
    }

    /// <summary>The face lines of the NPC folders, the NPCs each can reach, and each NPC's answer once per call.</summary>
    sealed class FaceLinkIndex
    {
        readonly SkyPatcherReplay _replay;
        readonly LoadOrderResolver.IndexView _view;
        // Each face line by file and line: its apply order, its face op's value, and the line in words.
        readonly Dictionary<(string File, int Line), (int Order, string Op, SkyPatcherValue? Value, string Text)> _lines = new();
        readonly HashSet<FormKey> _named = new();
        bool _everyNpc;
        readonly Dictionary<FormKey, FaceLink?> _memo = new();

        public FaceLinkIndex(SkyPatcherReplay replay, LoadOrderResolver.IndexView view)
        {
            _replay = replay; _view = view;
            foreach (var map in replay.FieldMap.ForRecordType(nameof(Npc)))
            {
                var folder = replay.Scan.Folders.FirstOrDefault(f => f.Catalog is not null && f.Subfolder.Equals(map.Subfolder, StringComparison.OrdinalIgnoreCase));
                if (folder is null) continue;
                // The game-visible lines only: a shadowed or gated INI and a folder switched off are not read.
                var ordered = SkyPatcherDiscovery.OrderedLines(folder);
                for (int i = 0; i < ordered.Count; i++)
                {
                    var line = ordered[i];
                    if (line.Parsed.Kind != SkyPatcherLineKind.Patch) continue;
                    var classified = SkyPatcherClassifiedLine.Of(line.Parsed, replay.Catalog, folder.Catalog!);
                    var face = classified.Ops.LastOrDefault(o => FaceOps.Contains(o.cls.Operation!.Name, StringComparer.OrdinalIgnoreCase));
                    if (face.seg is null) continue;
                    _lines[(line.File, line.LineNumber)] = (i, face.cls.Operation!.Name, face.seg.Values.FirstOrDefault(),
                                                            $"{line.File}:{line.LineNumber} ({face.seg.Key}={face.seg.RawValue})");
                    // A line with a direct list and no finder reaches only the NPCs that list names; one with a key the
                    // reference does not know is unresolved on every NPC, as the overlay skips it on every record.
                    var shape = classified.Shape;
                    if (classified.UnknownKey || shape.Direct.Count == 0 || shape.HasFinderReach) { _everyNpc = true; continue; }
                    foreach (var (seg, _) in shape.Direct)
                        foreach (var v in seg.Values)
                            if (RuntimeTargets.Resolve(v, nameof(Npc), replay.Forms) is { } k) _named.Add(k);
                }
            }
        }

        public FaceLink? Of(FormKey npc)
        {
            if (_lines.Count == 0 || (!_everyNpc && !_named.Contains(npc))) return null;
            if (!_memo.TryGetValue(npc, out var link)) _memo[npc] = link = Read(npc);
            return link;
        }

        /// <summary>The last face line that applies to the NPC in apply order, or the last one whose filter is unresolved after it.</summary>
        FaceLink? Read(FormKey npc)
        {
            var replay = _replay.Replay(npc);
            if (replay.Error is { } error)
                return new FaceLink(Array.Empty<FormKey>(), "",
                                    $"the SkyPatcher replay of {FormIdToken.Of(npc)} failed, so whether a line draws its face from another NPC is not read: {error}");
            var results = replay.Folders.Select(f => f.Result).OfType<SkyPatcherOverlay.SkyPatcherOverlayResult>().ToList();
            var hop = results.SelectMany(r => r.Directives).Select(d => (d.File, Line: d.LineNumber))
                             .Where(_lines.ContainsKey).Select(k => (Key: k, _lines[k].Order)).DefaultIfEmpty().MaxBy(x => x.Order);
            var open = results.SelectMany(r => r.UnresolvedLines ?? Array.Empty<(string File, int Line)>())
                              .Where(_lines.ContainsKey).Select(k => (Key: k, _lines[k].Order)).DefaultIfEmpty().MaxBy(x => x.Order);
            if (open.Key.File is not null && (hop.Key.File is null || open.Order > hop.Order))
                return new FaceLink(Array.Empty<FormKey>(), _lines[open.Key].Text,
                                    "whether it applies to this NPC is UNRESOLVED (a records read with the SkyPatcher overlay says why), so the face is read without it");
            if (hop.Key.File is null) return null;
            var (_, op, value, text) = _lines[hop.Key];
            var token = value?.SubArgs.FirstOrDefault() ?? "";
            if (op.Equals("copyVisualStyle", StringComparison.OrdinalIgnoreCase))
                return RuntimeTargets.Resolve(token, nameof(Npc), _replay.Forms) is { } donor && IsNpc(donor)
                    ? new FaceLink(new[] { donor }, text)
                    : new FaceLink(Array.Empty<FormKey>(), text, $"its donor '{token}' names no NPC in the active order, so SkyPatcher applies nothing");
            // A random visual style picks one NPC of its form list per save: every one of them is a root, one of N.
            var members = RuntimeTargets.Resolve(token, nameof(FormList), _replay.Forms) is { } list && _replay.ListItemsOf(list) is { } items
                ? items.Where(IsNpc).Distinct().ToList() : new List<FormKey>();
            return members.Count > 0
                ? new FaceLink(members, text)
                : new FaceLink(Array.Empty<FormKey>(), text, $"its form list '{token}' names no NPC in the active order, so SkyPatcher applies nothing");
        }

        bool IsNpc(FormKey fk) => _view.ResolveWinner(fk) is not null && _view.WinnerClassOf(fk) is { } cls && typeof(INpcGetter).IsAssignableFrom(cls);
    }
}
