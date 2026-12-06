using System.Text;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Strings;

namespace HousecarlCore;

// LoadOrderResolver — a held structural index over the active order plus on-demand targeted parse: no record bodies and
// no plugin file handles at rest, the order injected. Contracts in docs/architecture/load-order-resolver.md.

public sealed record ConflictNode(string Plugin, IMajorRecordGetter Record);

public sealed record ConflictTree(FormKey FormKey, string RecordType, IReadOnlyList<ConflictNode> Nodes, int WinnerAt)
{
    public ConflictNode Winner => Nodes[WinnerAt];
    public bool IsConflict => Nodes.Count > 1;
}

public readonly record struct WinnerInfo(FormKey FormKey, string WinnerPlugin, int OverrideDepth);

public readonly record struct RecordStatus(
    FormKey FormKey, string RecordType, bool PluginWins, int OverrideDepth, IReadOnlyList<string> TouchingPlugins);

/// <summary>A plugin could not be opened during a scan, although it opened when the index was built; thrown from the record stream so a scan reports it rather than skipping it.</summary>
public class PluginUnreadableException : Exception
{
    public string PluginName { get; }
    public PluginUnreadableException(string pluginName, Exception inner)
        : this(pluginName, inner,
               $"could not read '{pluginName}': it opened when the load order was indexed but not now — another " +
               "program is probably holding it open. Close that program and run this again. " +
               $"({inner.GetType().Name}: {inner.Message})") { }

    protected PluginUnreadableException(string pluginName, Exception inner, string message)
        : base(message, inner) => PluginName = pluginName;
}

/// <summary>A plugin OPENED but its records could not be walked to the end — a different fault from <see cref="PluginUnreadableException"/>, worded as one, reported the same way.</summary>
public sealed class PluginUnscannableException : PluginUnreadableException
{
    public PluginUnscannableException(string pluginName, Exception inner)
        : base(pluginName, inner,
               $"could not finish reading '{pluginName}': it opened, but its records could not be walked to the end " +
               "— the file has probably changed since the load order was indexed. Run this again, and check the " +
               $"plugin in xEdit if it repeats. ({inner.GetType().Name}: {inner.Message})") { }
}

/// <summary>A BASELINE master (Skyrim.esm / Update.esm) is active but cannot be opened; thrown from the master-set builders, the point every write lane funnels through.</summary>
public sealed class UnopenableBaselineMasterException : Exception
{
    public string PluginName { get; }
    public UnopenableBaselineMasterException(string pluginName)
        : base($"'{pluginName}' is a BASELINE master (Skyrim.esm / Update.esm) and is ACTIVE in your load order, but " +
               "houseCARL cannot open it — see load_order_status for the reason. Nothing can be written while that is " +
               "true, for either reason alone: a new patch must list the baselines in its header (emitting one without " +
               "them produces a plugin the game treats as malformed), and no write can resolve references against a " +
               "master it cannot read. Repair or replace that plugin in MO2 and retry. Nothing was written.")
        => PluginName = pluginName;
}

/// <remarks>The master-set builders enforce a WRITE policy in this read-side class on purpose; contract in docs/architecture/load-order-resolver.md.</remarks>
public sealed class LoadOrderResolver : IDisposable
{
    readonly string[] _paths;                          // every active plugin's path, priority order (masters → … → winner)
    readonly string[] _names;                          // index → plugin filename (e.g. "Skyrim.esm"); == Path.GetFileName(path)
    readonly Dictionary<string, int> _nameToIdx;       // plugin filename → index (last copy of a duplicate name wins = priority)
    FileStamp[] _stamps;                               // last-write AND length at the last index build, per path (freshness baseline)
    readonly string? _dataDir;                         // real game-Data folder (Skyrim.esm's dir) — localized-strings fallback source (OpenOverlay)
    readonly System.Runtime.CompilerServices.StrongBox<ReverseReferenceIndex?> _reverse = new(null);   // lazy, held BESIDE the snapshot so a snapshot swap does not drop it; a frozen copy shares the slot
    readonly object _reverseGate = new();              // one build at a time; a second caller waits rather than walking the order twice

    /// <summary>The real game-Data folder this order resolved, for callers OUTSIDE the session that open a plugin through <see cref="OpenOverlay"/> and need the same strings resolution.</summary>
    internal string? DataDir => _dataDir;

    /// <summary>Optional: why a plugin filename this index does NOT contain isn't in the active order, or null. Injected, because the resolver knows nothing of MO2;
    /// contract in docs/architecture/load-order-resolver.md.</summary>
    readonly Func<string, string?>? _explainAbsence;

    /// <summary>One index build's ENTIRE output, swapped in as a SINGLE reference write so no reader sees a torn view; contract in docs/architecture/load-order-resolver.md.</summary>
    internal sealed class IndexSnapshot   // internal (not private) so IndexView's ctor can take it; never leaves the assembly
    {
        public readonly Dictionary<FormKey, (ushort winner, ushort count, byte type)> Index;   // ALL keys — winner, depth, and the winner's class code
        public readonly Dictionary<FormKey, int[]> Overriders;                // MULTI keys only — ordered touching overlay indices
        public readonly IndexTypes Types;                                     // the class codes this build interned
        public readonly Dictionary<FormKey, byte[]> MixedTypes;               // MIXED keys only — each provider's own class code, aligned with Overriders
        public readonly Dictionary<FormKey, int> Displaced;                   // keys a partial form tops — the winner's position in Overriders
        public readonly HashSet<FormKey> AllPartial;                          // keys every copy of which is a partial form — the newest wins
        public readonly List<string> LoadFailures;                            // per-plugin index-build failures (open OR parse), always surfaced
        public readonly HashSet<int> Excluded;                                // overlay indices excluded this build — never re-touched by any path
        /// <summary>The SUBSET of <see cref="Excluded"/> whose file could not be OPENED at all; its own set, not derived from the reason string — prose can be reworded, membership is a fact.</summary>
        public readonly HashSet<int> Unopenable;
        public readonly Dictionary<string, string> ExcludedPlugins;           // excluded plugin name → reason
        /// <summary>Per key an excluded plugin defines or overrides, the load positions of the excluded plugins touching it, read off record headers; empty when nothing was excluded for a parse failure.</summary>
        public readonly Dictionary<FormKey, int[]> ExcludedTouches;
        public readonly int MaxDepth;
        public readonly string Epoch;                                         // this build's fingerprint — immutable with the snapshot

        public readonly OrderStamp Stamp;
        public readonly ContainmentIndex Containment;                         // child → parent, off the same one-pass walk

        /// <summary>Per plugin index: the file stamp this build read the plugin at; a call refuses when the file no longer carries it.</summary>
        public readonly FileStamp[] BuiltStamps;

        /// <summary>Per plugin index: is it a LIGHT plugin? Read off the header while the build had the overlay open, and the .esl extension counts too.</summary>
        public readonly bool[] Light;

        /// <summary>Per plugin index: is it in the MASTER BLOCK (a header Master flag, or a .esm/.esl filename)? A separate fact from <see cref="Light"/> — an esp-fe is light but regular in the order.</summary>
        public readonly bool[] MasterBlock;

        /// <summary>The FIRST active plugin whose kind could not be read, as a POSITION not a flag: a runtime FormID at or after it cannot be answered, one before it can. -1 when all are known.</summary>
        public readonly int FirstUnknownKind;

        public readonly string? FirstUnknownKindName;

        public readonly Lazy<RuntimeSlots> Slots;

        public IndexSnapshot(Dictionary<FormKey, (ushort winner, ushort count, byte type)> index, Dictionary<FormKey, int[]> overriders,
                             IndexTypes types, Dictionary<FormKey, byte[]> mixedTypes, Dictionary<FormKey, int> displaced, HashSet<FormKey> allPartial, List<string> loadFailures, HashSet<int> excluded, HashSet<int> unopenable,
                             Dictionary<string, string> excludedPlugins, Dictionary<FormKey, int[]> excludedTouches, int maxDepth, string epoch,
                             bool[] light, int firstUnknownKind, string? firstUnknownKindName,
                             ContainmentIndex containment, bool[] masterBlock, FileStamp[] builtStamps)
        {
            Index = index; Overriders = overriders; Types = types; MixedTypes = mixedTypes; Displaced = displaced; AllPartial = allPartial; LoadFailures = loadFailures; Excluded = excluded; Unopenable = unopenable;
            ExcludedPlugins = excludedPlugins; ExcludedTouches = excludedTouches; MaxDepth = maxDepth; Epoch = epoch; Light = light; Containment = containment;
            MasterBlock = masterBlock; BuiltStamps = builtStamps;
            FirstUnknownKind = firstUnknownKind; FirstUnknownKindName = firstUnknownKindName;
            Slots = new Lazy<RuntimeSlots>(() => RuntimeSlots.Build(light));
            Stamp = OrderStamp.For(epoch, excludedPlugins.Keys);
        }

        /// <summary>The seek type plugin <paramref name="idx"/>'s copy of <paramref name="fk"/> is walked by; null with <paramref name="known"/> true when this build saw no copy there.</summary>
        public Type? CopyType(FormKey fk, int idx, out bool known)
        {
            known = Index.TryGetValue(fk, out var e);
            if (!known) return null;
            int at = e.count == 1 ? (e.winner == idx ? 0 : -1) : Array.IndexOf(Overriders[fk], idx);
            if (at < 0) return null;
            return Types.Seek(e.type == IndexTypes.Mixed ? MixedTypes[fk][at] : e.type);
        }

        /// <summary>The record class of the winning copy, or null for a key this build did not see.</summary>
        public Type? WinnerClass(FormKey fk)
            => Index.TryGetValue(fk, out var e) ? Types.Class(e.type == IndexTypes.Mixed ? MixedTypes[fk][WinnerAt(fk, e)] : e.type) : null;

        /// <summary>The winner's position among the key's providers in load order; a partial form above it does not move it.</summary>
        public int WinnerAt(FormKey fk, (ushort winner, ushort count, byte type) e)
            => Displaced.TryGetValue(fk, out int at) ? at : e.count - 1;
    }

    /// <summary>The runtime address tables for ONE build: which plugin loads at each load index and at each light index. The engine numbers the two kinds separately.</summary>
    internal sealed class RuntimeSlots
    {
        public readonly int[] FullToPlugin;
        public readonly int[] LightToPlugin;
        public readonly int[] SlotOfPlugin;
        public readonly int FullCount;
        public readonly int LightCount;

        RuntimeSlots(int[] fullToPlugin, int[] lightToPlugin, int[] slotOfPlugin, int fullCount, int lightCount)
        { FullToPlugin = fullToPlugin; LightToPlugin = lightToPlugin; SlotOfPlugin = slotOfPlugin; FullCount = fullCount; LightCount = lightCount; }

        /// <summary>0xFE is the light block and 0xFF the runtime-dynamic block, so a full plugin loads at 0x00–0xFD.</summary>
        public const int MaxFullSlots = 0xFE;
        public const int MaxLightSlots = 0x1000;

        public static RuntimeSlots Build(bool[] light)
        {
            var full = new int[MaxFullSlots];
            var lite = new int[MaxLightSlots];
            Array.Fill(full, -1);
            Array.Fill(lite, -1);
            var slotOf = new int[light.Length];
            int nFull = 0, nLight = 0;
            for (int i = 0; i < light.Length; i++)
            {
                if (light[i]) { slotOf[i] = nLight < MaxLightSlots ? nLight : -1; if (nLight < MaxLightSlots) lite[nLight] = i; nLight++; }
                else { slotOf[i] = nFull < MaxFullSlots ? nFull : -1; if (nFull < MaxFullSlots) full[nFull] = i; nFull++; }
            }
            return new RuntimeSlots(full, lite, slotOf, nFull, nLight);
        }
    }

    volatile IndexSnapshot _snap;

    /// <summary>Per-plugin index-build failures, each excluded plugin named with its reason — the display form of <see cref="ExcludedPlugins"/>.</summary>
    public IReadOnlyList<string> LoadFailures => _snap.LoadFailures;

    public bool IsUnopenable(string pluginName)
        => _nameToIdx.TryGetValue(pluginName, out int i) && _snap.Unopenable.Contains(i);

    /// <summary>Plugins EXCLUDED from this build (name → why): unopenable, or one Mutagen could not read through. load_order_status reports them, so the exclusion is visible.</summary>
    public IReadOnlyDictionary<string, string> ExcludedPlugins => _snap.ExcludedPlugins;

    public int PluginCount => _paths.Length;
    public int RecordCount => _snap.Index.Count;            // distinct FormKeys across the order
    public int ConflictCount => _snap.Overriders.Count;     // FormKeys overridden by >1 plugin
    public int MaxDepth => _snap.MaxDepth;

    public string Epoch => _snap.Epoch;

    public OrderStamp Stamp => _snap.Stamp;

    public IReadOnlyList<string> PluginNames => _names;

    // ---- Per-call overlay session: open on demand, dispose at call end, zero handles at rest ----

    /// <summary>Open a per-call overlay session: one call opens every plugin it needs THROUGH it, each at most once, and disposes them all at return;
    /// contract in docs/architecture/load-order-resolver.md.</summary>
    public OverlaySession OpenSession() => new(this);

    /// <summary>What this resolver's reads cost, for the cost tests; the service hands in its own so a rebuild keeps counting.</summary>
    public CostCounters Counters { get; }

    public sealed class OverlaySession : IDisposable
    {
        readonly LoadOrderResolver _r;
        readonly Dictionary<int, OpenPlugin> _open = new();
        readonly IndexSnapshot _s;                                    // the build this session's own opens are checked against
        internal OverlaySession(LoadOrderResolver r) { _r = r; _s = r._snap; }

        /// <summary>One opened plugin: its overlay and the link cache built over it, if any, released together.</summary>
        sealed class OpenPlugin(ISkyrimModGetter overlay)
        {
            public ISkyrimModGetter Overlay { get; } = overlay;
            public ILinkCache? Cache;
            public IndexSnapshot? Checked;                            // the build its file was last checked against
        }

        /// <summary>The counters of the resolver this session reads through.</summary>
        public CostCounters Counters => _r.Counters;

        internal ISkyrimModGetter Overlay(int idx) => Opened(idx, _s).Overlay;

        /// <summary>The plugin's overlay, opened once; before the open its file must still carry the stamp build <paramref name="s"/> read.</summary>
        internal ISkyrimModGetter Overlay(int idx, IndexSnapshot s) => Opened(idx, s).Overlay;

        OpenPlugin Opened(int idx, IndexSnapshot s)
        {
            if (!_open.TryGetValue(idx, out var op))
            {
                _r.CheckUnchanged(idx, s);
                System.Threading.Interlocked.Increment(ref _r.Counters.SessionOverlayOpens);
                _open[idx] = op = new OpenPlugin(OpenOverlay(_r._paths[idx], _r._dataDir)) { Checked = s };
            }
            else if (op.Checked != s) { _r.CheckUnchanged(idx, s); op.Checked = s; }   // a reader on another build checks its own stamp
            return op;
        }

        /// <summary>Open EVERY plugin (priority order) as the FULL known-master set the multi-master write path hands the serializer; a write into an active patch uses <see cref="AllMastersExcept"/>.</summary>
        public IReadOnlyList<ISkyrimModGetter> AllMasters()
        {
            // Excluded plugins that OPEN are retained on purpose; the unopenable ones cannot be, and are skipped and named.
            // Contract in docs/architecture/load-order-resolver.md.
            var arr = new List<ISkyrimModGetter>(_r._paths.Length);
            for (int i = 0; i < _r._paths.Length; i++)
            {
                if (SkipUnopenable(i)) continue;
                arr.Add(Overlay(i));
            }
            return arr;
        }

        /// <summary>Like <see cref="AllMasters"/>, but never OPENS an overlay on <paramref name="excludeFileName"/> — the file about to be serialized, which a mapped handle would lock;
        /// contract in docs/architecture/load-order-resolver.md.</summary>
        public IReadOnlyList<ISkyrimModGetter> AllMastersExcept(string excludeFileName)
        {
            var list = new List<ISkyrimModGetter>(_r._paths.Length);
            for (int i = 0; i < _r._paths.Length; i++)
            {
                if (string.Equals(_r._names[i], excludeFileName, StringComparison.OrdinalIgnoreCase)) continue;  // never map the file we're about to overwrite
                if (SkipUnopenable(i)) continue;                                                                 // and never try to map one that cannot be opened
                list.Add(Overlay(i));
            }
            return list;
        }

        /// <summary>The named plugins' overlays in priority order, shared with this session's later master sets; one absent or unopenable is left out.</summary>
        public IReadOnlyList<ISkyrimModGetter> MastersNamed(IEnumerable<string> names) =>
            names.Select(n => _r._nameToIdx.TryGetValue(n, out var i) ? i : -1)
                 .Where(i => i >= 0 && !_r._snap.Unopenable.Contains(i)).Distinct().OrderBy(i => i).Select(Overlay).ToList();

        /// <summary>Is this index the could-not-be-OPENED exclusion class, which no master set can contain? Records the name, because a sorted multi-master header then refuses naming it.</summary>
        bool SkipUnopenable(int i)
        {
            if (!_r._snap.Unopenable.Contains(i)) return false;
            var name = _r._names[i];
            // A BASELINE master must never be skipped: that would silently emit a plugin missing a mandatory master, so this refuses.
            // Contract in docs/architecture/load-order-resolver.md.
            if (Array.Exists(WriteEngine.BaselineMasters, bm => string.Equals(bm.FileName.String, name, StringComparison.OrdinalIgnoreCase)))
                throw new UnopenableBaselineMasterException(name);
            _skippedUnopenable.Add(name);
            return true;
        }

        readonly SortedSet<string> _skippedUnopenable = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The plugins this session's master-set builds skipped as unopenable; a SET with an OrdinalIgnoreCase comparer, so a serialize failure can be attributed to one of them.</summary>
        public IReadOnlySet<string> SkippedUnopenable => _skippedUnopenable;

        /// <summary>Dispose and forget any overlay this session holds on <paramref name="fileName"/> — the second half of the active-patch write fix. A no-op when none is open.</summary>
        public void ReleaseOverlay(string fileName)
        {
            var hits = _open.Keys.Where(i => string.Equals(_r._names[i], fileName, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var i in hits) { (_open[i].Overlay as IDisposable)?.Dispose(); _open.Remove(i); }
        }

        /// <summary>An immutable link cache over ONE named plugin in this session, for the write path's nested-parent reconstruction. Built once per (session, plugin), dropped with its overlay, never held past the session; null if not in the order.</summary>
        public ILinkCache? LinkCacheFor(string pluginName)
        {
            if (!_r._nameToIdx.TryGetValue(pluginName, out int idx)) return null;
            var op = Opened(idx, _s);
            if (op.Cache is not null) return op.Cache;
            System.Threading.Interlocked.Increment(ref _r.Counters.LinkCacheBuilds);
            return op.Cache = op.Overlay.ToImmutableLinkCache();
        }

        public void Dispose()
        {
            foreach (var op in _open.Values) (op.Overlay as IDisposable)?.Dispose();
            _open.Clear();
        }
    }

    LoadOrderResolver(string[] paths, string[] names, Dictionary<string, int> nameToIdx, FileStamp[] stamps,
                      Func<string, string?>? explainAbsence, CostCounters counters)
    {
        _paths = paths; _names = names; _nameToIdx = nameToIdx; _stamps = stamps;
        _explainAbsence = explainAbsence;
        Counters = counters;
        _dataDir = ComputeDataDir(nameToIdx, paths);
        _snap = BuildIndex();
        // Settle the heap on the process's first build only; a rebuild does not repay it. Measured in #728, landed in #802.
        if (System.Threading.Interlocked.Exchange(ref _heapSettled, 1) == 0)
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    static int _heapSettled;   // process-wide on purpose: the heap is one per process, so the settle is a one-time GC, not a count

    /// <summary>The trailing clause for a refusal naming a plugin this order does not contain: the injected explanation when there is one, else the did-you-mean. One home.</summary>
    internal string AbsenceClause(string pluginName) => AbsenceClause(pluginName, out _);

    /// <summary>The same clause, also handing back the CAUSE it found (null when it fell through to the did-you-mean); one explainer invocation serves both.</summary>
    internal string AbsenceClause(string pluginName, out string? cause)
    {
        cause = ExplainAbsence(pluginName);
        return cause is { } why ? " " + why : NameSuggestion(pluginName);
    }

    /// <summary>ONLY the injected explanation, or null — the half a caller needs when the presence of a real CAUSE changes more than one sentence.</summary>
    internal string? ExplainAbsence(string pluginName)
    {
        try { return _explainAbsence?.Invoke(pluginName); }
        catch { return null; }   /* an explainer that throws (an unreadable profile mid-call) must never turn a clean
                                    refusal into a crash — fall through to the suggester. */
    }

    internal string NameSuggestion(string pluginName) => PluginNameSuggest.DidYouMean(pluginName, _names);

    /// <summary>The real game-Data directory, derived as the folder of the resolved <c>Skyrim.esm</c> — the localized-strings fallback target in <see cref="OpenOverlay"/>.</summary>
    internal static string? ComputeDataDir(Dictionary<string, int> nameToIdx, string[] paths)
        => nameToIdx.TryGetValue("Skyrim.esm", out var i) ? Path.GetDirectoryName(paths[i]) : null;

    /// <summary>Open one plugin as a lazy binary overlay through <see cref="SharedRead"/>, wiring localized-string resolution; contract in docs/architecture/load-order-resolver.md.
    /// Public because the off-order and donor read lanes reuse it as a pure (path, dataDir) factory that touches no resolver index.</summary>
    public static ISkyrimModGetter OpenOverlay(string path, string? dataDir)
        => SharedRead.Overlay(path, dataDir);

    /// <summary>Take the plugin paths already in priority order and build the index without holding any plugin open; the order is INJECTED, and open failures land in <see cref="LoadFailures"/>.</summary>
    public static LoadOrderResolver Build(IReadOnlyList<string> orderedPluginPaths,
                                          Func<string, string?>? explainAbsence = null,
                                          CostCounters? counters = null)
    {
        if (orderedPluginPaths.Count > ushort.MaxValue)
            throw new ArgumentException(
                $"the load order holds {orderedPluginPaths.Count:N0} plugins, past the {ushort.MaxValue:N0} the order index can number; " +
                "check the plugin list handed to houseCARL.");
        var paths = new string[orderedPluginPaths.Count];
        var names = new string[orderedPluginPaths.Count];
        var stamps = new FileStamp[orderedPluginPaths.Count];
        var nameToIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < orderedPluginPaths.Count; i++)
        {
            var p = orderedPluginPaths[i];
            paths[i] = p;
            // A plugin's ModKey filename IS its file name, so the name needs no open; the last copy of a duplicate wins.
            var name = Path.GetFileName(p);
            names[i] = name;
            nameToIdx[name] = i;
            stamps[i] = FileStamp.Of(p);
        }

        // These names are the canonical spelling of every plugin in the order — every FormID token prints through them.
        FormIdToken.Publish(names);

        return new LoadOrderResolver(paths, names, nameToIdx, stamps, explainAbsence, counters ?? new CostCounters());
    }

    /// <summary>Enumerate every plugin once (low→high), ONE AT A TIME, building the winner/count index for all keys and the ordered overrider list for multi-override keys only, and
    /// returning the build as one immutable <see cref="IndexSnapshot"/>; the exclusion contracts are in docs/architecture/load-order-resolver.md.</summary>
    IndexSnapshot BuildIndex()
    {
        var index = new Dictionary<FormKey, (ushort winner, ushort count, byte type)>();
        var overriders = new Dictionary<FormKey, List<int>>();        // multi keys only
        var types = new IndexTypes();
        var mixed = new Dictionary<FormKey, List<byte>>();            // keys whose providers differ in class
        var failures = new List<string>();
        var excluded = new HashSet<int>();
        var unopenable = new HashSet<int>();                          // the could-not-be-OPENED subset
        var excludedPlugins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var excludedTouches = new Dictionary<FormKey, List<int>>();      // keys an excluded plugin touches, off its record headers
        var light = new bool[_paths.Length];
        var masterBlock = new bool[_paths.Length];
        var containment = new ContainmentIndex();                     // child → parent, off the same walk
        int firstUnknownKind = -1;
        string? firstUnknownKindName = null;
        int maxDepth = 0;
        var partialWinner = new HashSet<FormKey>();                   // keys whose winner so far is a partial form (no full copy yet)
        var displaced = new Dictionary<FormKey, int>();               // keys a partial form tops — the winner's position among the providers

        for (int i = 0; i < _paths.Length; i++)
        {
            ISkyrimModGetter ov;
            try { ov = OpenOverlay(_paths[i], _dataDir); }
            catch (Exception ex)
            {
                Exclude(i, $"could not be opened — {Concise(ex)}; the records it overrides cannot be listed, so reads of them are not marked and writes to them are not refused",
                        failures, excluded, excludedPlugins);
                unopenable.Add(i);   // cannot serve as a master overlay either; the write path must skip it
                // The header is unreadable, so only the extension can settle whether this one loads into the light block.
                light[i] = ModKey.FromFileName(_names[i]).Type == ModType.Light;
                // Same fallback for the block: with no header, only the filename settles it.
                masterBlock[i] = ModKey.FromFileName(_names[i]).Type is ModType.Master or ModType.Light;
                if (!light[i] && firstUnknownKind < 0) { firstUnknownKind = i; firstUnknownKindName = _names[i]; }
                continue;
            }

            // Both ways: the engine force-treats the .esl extension as light, and an esp-fe carries the bit without it.
            light[i] = ov.IsSmallMaster || ov.ModKey.Type == ModType.Light;
            // The master BLOCK is a different question from the light FormID space; see IndexSnapshot.MasterBlock.
            masterBlock[i] = ov.ModHeader.Flags.HasFlag(SkyrimModHeader.HeaderFlag.Master)
                          || ov.ModKey.Type is ModType.Master or ModType.Light;

            // Buffer the WHOLE plugin's keys first (plugin-atomic); the CONTEXT walk carries each record's containing parent.
            var keys = new List<(FormKey Key, Type Class, bool Partial)>();
            var edges = new List<(FormKey Child, FormKey Parent)>();
            try
            {
                foreach (var ctx in ov.EnumerateMajorRecordContexts())
                {
                    keys.Add((ctx.Record.FormKey, ctx.Record.GetType(), PartialInEffect(ctx, ov.ModKey)));
                    ContainmentIndex.Stage(ctx, edges);
                }
            }
            catch (Exception ex)
            {
                // The headers still name every key it touches, so lanes can mark what they would otherwise answer without it.
                string touched;
                try
                {
                    foreach (var fk in RecordHeaderKeys.Read(_paths[i]).Distinct())
                    {
                        if (!excludedTouches.TryGetValue(fk, out var by)) excludedTouches[fk] = by = new List<int>();
                        by.Add(i);
                    }
                    touched = "a record it overrides after that record's winner is read without its version, marked on summary, fields, tree, delta, dense and to_file reads, " +
                              "default-lane apply and forward on either lane refuse to write it, and CopyFrom refuses it as a source";
                }
                catch (Exception walk)
                {
                    touched = $"the records it overrides could not be listed either ({Concise(walk)}), so reads of them are not marked and writes to them are not refused";
                }
                // Mutagen's message may be about a group, not a record (#1520), so the sentence quotes it and claims no fault in the file.
                Exclude(i, $"Mutagen could not read it through, so the whole plugin is excluded from this " +
                           $"session (its records are not resolvable; {touched}) — Mutagen read " +
                           $"{keys.Count} record(s) before it stopped: {Concise(ex)}. That alone does not show the plugin " +
                           "is broken: if xEdit's Check for Errors finds nothing in it, report it to houseCARL with the " +
                           "plugin; otherwise fix or remove the plugin upstream to restore access to it.",
                        failures, excluded, excludedPlugins);
                continue;
            }
            finally { (ov as IDisposable)?.Dispose(); }                    // one plugin open at a time — never the whole floor

            containment.Merge(edges);                                      // later plugin wins, like the winner index
            foreach (var (fk, cls, partial) in keys)                       // merge the COMPLETE plugin into the index
            {
                var t = types.Intern(cls);
                if (!index.TryGetValue(fk, out var e))
                {
                    index[fk] = ((ushort)i, 1, t);                         // first sighting — singleton so far, no list
                    if (partial) partialWinner.Add(fk);
                }
                else
                {
                    int newCount = e.count + 1;
                    // Higher overlay = new winner, unless its copy is a partial form over a full one.
                    bool wins = !partial || partialWinner.Contains(fk);
                    if (!partial && partialWinner.Count != 0) partialWinner.Remove(fk);
                    if (!wins) displaced.TryAdd(fk, e.count - 1);           // the winner stays where it was, the last copy before this one
                    else if (displaced.Count != 0) displaced.Remove(fk);
                    index[fk] = (wins ? (ushort)i : e.winner, (ushort)newCount, MergeType(fk, e.type, e.count, t));
                    if (newCount == 2) overriders[fk] = new List<int> { e.winner, i };  // 2nd sighting promotes to multi
                    else overriders[fk].Add(i);                            // 3rd+ extends the list
                    if (newCount > maxDepth) maxDepth = newCount;
                }
            }
        }

        // The winner index is readonly from here on and was built at about half fill, so its spare buckets are trimmed. #728.
        index.TrimExcess();
        return new IndexSnapshot(
            index,
            overriders.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()),  // trim List overhead → int[]
            types, mixed.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()), displaced, partialWinner,
            failures, excluded, unopenable, excludedPlugins,
            excludedTouches.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()), maxDepth, ComputeEpoch(_names, _paths, _stamps, excludedPlugins),
            light, firstUnknownKind, firstUnknownKindName, containment, masterBlock, (FileStamp[])_stamps.Clone());

        // The code a key carries once one more provider joins: the one class while every provider shares it, else Mixed.
        byte MergeType(FormKey fk, byte held, int count, byte next)
        {
            if (held == IndexTypes.Mixed) { mixed[fk].Add(next); return held; }
            if (held == next) return next;
            // Every provider so far shares the held class, so it stands for each of them.
            var per = new List<byte>(count + 1);
            for (int k = 0; k < count; k++) per.Add(held);
            per.Add(next);
            mixed[fk] = per;
            return IndexTypes.Mixed;
        }
    }

    /// <summary>The record header's Partial Form flag (bit 14).</summary>
    internal const int PartialFormFlag = 0x4000;

    /// <summary>Is this copy a partial form the engine loads none of the data from: a flagged CELL, WRLD or DIAL override, as xEdit reads it (a temporary exterior cell, one a worldspace holds without the Persistent flag, is never partial), except that the Persistent flag read is this copy's own, where xEdit reads the master's. Reads the header and the containing record, no subrecord.</summary>
    internal static bool PartialInEffect(IModContext ctx, ModKey plugin)
    {
        if (ctx.Record is not IMajorRecordGetter rec || (rec.MajorRecordFlagsRaw & PartialFormFlag) == 0 || rec.FormKey.ModKey == plugin) return false;
        return rec switch
        {
            ICellGetter => (rec.MajorRecordFlagsRaw & (int)Cell.MajorFlag.Persistent) != 0 || !InWorldspace(ctx),
            IWorldspaceGetter or IDialogTopicGetter => true,
            _ => false,
        };

        static bool InWorldspace(IModContext ctx)
        {
            for (var up = ctx.Parent; up is not null; up = up.Parent)
                if (up.Record is IMajorRecordGetter ancestor) return ancestor is IWorldspaceGetter;
            return false;
        }
    }

    /// <summary>The epoch fingerprint: a deterministic identity for ONE build, over every plugin's filename, RESOLVED PATH and freshness stamp in priority order plus which plugins it
    /// EXCLUDED; the contract and its known approximations are in docs/architecture/load-order-resolver.md.</summary>
    static string ComputeEpoch(string[] names, string[] paths, FileStamp[] stamps, Dictionary<string, string> excludedPlugins)
    {
        var sb = new StringBuilder(names.Length * 96);
        for (int i = 0; i < names.Length; i++)
            sb.Append(names[i]).Append('|').Append(paths[i]).Append('|').Append(stamps[i].Mtime.Ticks)
              .Append('|').Append(stamps[i].Size).Append('\n');
        // Sorted, names only: the exclusion REASON embeds exception text that varies between identical world-states.
        foreach (var name in excludedPlugins.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            sb.Append("excluded|").Append(name).Append('\n');
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return EpochFormat + "-" + Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    /// <summary>The epoch string's FORMAT tag, bumped when <see cref="ComputeEpoch"/>'s input changes shape: an epoch with another tag cannot be compared at all.</summary>
    internal const string EpochFormat = "e2";

    /// <summary>Whether an epoch string was written in the format THIS build computes — i.e. whether comparing it against a current epoch means anything.</summary>
    public static bool IsCurrentEpochFormat(string epoch) =>
        epoch.StartsWith(EpochFormat + "-", StringComparison.Ordinal);

    /// <summary>Record one plugin's exclusion: into the failure list, the fast-skip index set, and the name→reason map.</summary>
    void Exclude(int i, string reason, List<string> failures, HashSet<int> excluded, Dictionary<string, string> excludedPlugins)
    {
        failures.Add($"{_names[i]}: {reason}");
        excluded.Add(i);
        excludedPlugins[_names[i]] = reason;
    }

    /// <summary>One-line essence of an exception for a user-facing reason: the message lines up to the stack trace, newlines flattened, bounded, keeping the WHICH-record context.</summary>
    static string Concise(Exception ex)
    {
        // A rerun does not rebuild the index, so the door's "rerun the call" does not hold here; see write-path.md.
        if (ex is FileHeldOpenException held)
            return $"another program held '{held.FilePath}' open while houseCARL indexed the load order; the load order is " +
                   "indexed again only when a plugin file, the plugin set or order, a watched folder, or the instance or " +
                   "profile changes, or houseCARL restarts";
        var s = ex.ToString();
        // The en-US stack-frame prefix; on a localized runtime the whole ToString() is flattened and capped instead.
        int at = s.IndexOf("\n   at ", StringComparison.Ordinal);
        var head = (at >= 0 ? s.Substring(0, at) : s).Replace("\r", "").Replace("\n", " | ").Trim();
        return head.Length > 300 ? head.Substring(0, 300) + "…" : head;
    }

    // ---- Snapshot-scoped reads: one build per logical operation --------------------

    /// <summary>Capture the CURRENT build as a pinned read view for one logical operation; it carries that call's absence cache, so it must not outlive the call.</summary>
    public IndexView Capture() => Capture(new AbsenceCache());

    /// <summary>The same view sharing <paramref name="absences"/> across a call's per-row captures, or with no cache when null, which allocates nothing.</summary>
    public IndexView Capture(AbsenceCache? absences)
    {
        var s = _snap;
        return new(this, s, absences, MidCallChange.Relied(_names, _paths, s.BuiltStamps, _nameToIdx));   // what the call answers from
    }

    // ---- runtime FormIDs: the eight-hex form the game, the console and the logs print --------------------

    public FormKey ParseFormId(string? raw) => Capture(null).ParseFormId(raw);

    /// <summary>Turn a runtime FormID into the FormKey it names in THIS build, or throw one plain sentence: 0xFE is the light block, 0xFF a dynamic form, anything else a load index.</summary>
    FormKey RuntimeToFormKey(IndexSnapshot s, uint value)
    {
        if (RuntimeFormId.IsDynamic(value))
            throw new FormatException(
                $"{RuntimeFormId.Format(value)} is a dynamic form — the game creates FF...... FormIDs while playing and " +
                "they exist only in a save game, so no plugin defines one.");

        var slots = s.Slots.Value;
        if (RuntimeFormId.IsLight(value))
        {
            int slot = (int)RuntimeFormId.LightIndex(value);
            int p = slot < slots.LightToPlugin.Length ? slots.LightToPlugin[slot] : -1;
            if (p < 0)
                throw new FormatException(
                    $"{RuntimeFormId.Format(value)} names light index 0x{slot:X3}, which no active plugin occupies " +
                    $"(the load order has {slots.LightCount} light plugin(s)) — the plugin may be inactive; read an " +
                    "inactive plugin with 'XXXXXX:Plugin.esp'.");
            EnsureKindKnownUpTo(s, p, value);
            return FormKey.Factory($"{FormIdRange.LocalObjectId(value):X6}:{_names[p]}");
        }

        int idx = (int)RuntimeFormId.LoadIndex(value);
        int fp = idx < slots.FullToPlugin.Length ? slots.FullToPlugin[idx] : -1;
        if (fp < 0)
            throw new FormatException(
                $"{RuntimeFormId.Format(value)} names load index 0x{idx:X2}, which no active plugin occupies " +
                $"(the load order has {slots.FullCount} full plugin(s); light plugins are addressed as FExxxYYY) — " +
                "the plugin may be inactive; read an inactive plugin with 'XXXXXX:Plugin.esp'.");
        EnsureKindKnownUpTo(s, fp, value);
        return FormKey.Factory($"{FormIdRange.LocalObjectId(value):X6}:{_names[fp]}");
    }

    /// <summary>Refuse when a plugin whose kind could not be read sits at or before the slot just resolved; a slot before it answers normally.</summary>
    static void EnsureKindKnownUpTo(IndexSnapshot s, int pluginIndex, uint value)
    {
        if (s.FirstUnknownKind < 0 || pluginIndex < s.FirstUnknownKind) return;
        throw new FormatException(
            $"{RuntimeFormId.Format(value)} cannot be resolved this session: '{s.FirstUnknownKindName}' could not be " +
            "opened, so whether the game loads it as a light plugin — and therefore where everything from it onward " +
            "sits — is unknown; address the record as 'XXXXXX:Plugin.esp' instead.");
    }

    /// <summary>The runtime FormID the game, the console and the logs print for this record; both halves are null when the order gives it no address, and the note half says why.</summary>
    RuntimeAddress RuntimeAddressFor(IndexSnapshot s, FormKey fk)
    {
        if (fk.IsNull) return default;
        var name = fk.ModKey.FileName.ToString();
        if (!_nameToIdx.TryGetValue(name, out int p)) return default;
        if (s.FirstUnknownKind >= 0 && p >= s.FirstUnknownKind) return default;
        int slot = s.Slots.Value.SlotOfPlugin[p];
        if (slot < 0) return default;
        return RuntimeFormId.TryCompose(s.Light[p], slot, fk.ID, out uint value)
            ? new RuntimeAddress(RuntimeFormId.Format(value), null)
            : new RuntimeAddress(null, RuntimeFormId.OutOfWindowNote(name, fk.ID));
    }

    /// <summary>One call's absence clauses per plugin name, case-sensitive so each spelling is echoed as given; the map is made on first use.</summary>
    public sealed class AbsenceCache
    {
        Dictionary<string, (string Clause, string? Cause)>? _map;

        /// <summary>The cached clause, or the explainer's; lock order: this lock is never held while the explainer takes the service gate.</summary>
        internal string Get(LoadOrderResolver r, string pluginName, out string? cause)
        {
            lock (this)
                if (_map is not null && _map.TryGetValue(pluginName, out var hit)) { cause = hit.Cause; return hit.Clause; }
            var clause = r.AbsenceClause(pluginName, out var why);
            lock (this)
            {
                _map ??= new Dictionary<string, (string, string?)>(StringComparer.Ordinal);
                if (!_map.TryAdd(pluginName, (clause, why))) (clause, why) = _map[pluginName];   // a racing compute keeps the first
            }
            cause = why;
            return clause;
        }

        /// <summary>The clause through <paramref name="cache"/>, or straight from the resolver when there is none.</summary>
        internal static string Clause(AbsenceCache? cache, LoadOrderResolver r, string pluginName) =>
            cache is null ? r.AbsenceClause(pluginName) : cache.Get(r, pluginName, out _);
    }

    /// <summary>A read view pinned to ONE captured build (see <see cref="Capture"/>): every member answers from the SAME build, while bodies are still fetched from disk.</summary>
    public readonly struct IndexView
    {
        readonly LoadOrderResolver _r;
        readonly IndexSnapshot _s;
        readonly AbsenceCache? _absences;   // null on a single-shot view, which explains each absence afresh
        readonly MidCallChange.Build? _relied;   // the plugins this call answered from, re-statted before it answers
        internal IndexView(LoadOrderResolver r, IndexSnapshot s, AbsenceCache? absences, MidCallChange.Build? relied)
        { _r = r; _s = s; _absences = absences; _relied = relied; }   // only Capture() constructs

        int Rely(int idx) { if (_relied is { } b) b.Answered[idx] = true; return idx; }

        public int PluginCount => _r._paths.Length;

        /// <summary>The counters of the resolver this view reads through.</summary>
        public CostCounters Counters => _r.Counters;

        /// <summary>Every plugin this build indexed, in load order, MINUS the ones it excluded — the scope a whole-order walk can name plugin by plugin.</summary>
        public IReadOnlyList<string> ScannablePluginNames
        {
            get
            {
                var names = new List<string>(_r._names.Length);
                for (int i = 0; i < _r._names.Length; i++) if (!_s.Excluded.Contains(i)) names.Add(_r._names[i]);
                return names;
            }
        }

        public int RecordCount => _s.Index.Count;               // distinct FormKeys across the order
        public int ConflictCount => _s.Overriders.Count;        // FormKeys overridden by >1 plugin
        public int MaxDepth => _s.MaxDepth;
        public IReadOnlyList<string> LoadFailures => _s.LoadFailures;
        public IReadOnlyDictionary<string, string> ExcludedPlugins => _s.ExcludedPlugins;

        /// <summary>The excluded plugins that define or override <paramref name="fk"/> and load after its indexed winner (or it has none), in load order; empty for every key on an order with no parse-excluded plugin.</summary>
        public IReadOnlyList<string> ExcludedTouchers(FormKey fk)
        {
            if (!_s.ExcludedTouches.TryGetValue(fk, out var by)) return Array.Empty<string>();
            int winner = _s.Index.TryGetValue(fk, out var e) ? RelyWinner(fk, e) : -1;   // one loading before the winner is overridden by it
            var touchers = new List<string>();
            foreach (int i in by) if (i > winner) touchers.Add(_r._names[Rely(i)]);
            return touchers;
        }

        /// <summary>The write refusal for a target an excluded plugin also touches, or null; one sentence every authoring lane asks.</summary>
        public string? ExcludedTouchRefusal(FormKey fk) =>
            ExcludedTouchers(fk) is { Count: > 0 } by ? OrderDegraded.TouchRefusal(FormIdToken.Of(fk), by, _s.Index.ContainsKey(fk)) : null;

        public bool IsUnopenable(string pluginName)
            => _r._nameToIdx.TryGetValue(pluginName, out int i) && _s.Unopenable.Contains(i);

        public string Epoch => _s.Epoch;

        public OrderStamp Stamp => _s.Stamp;

        /// <summary>The one FormID door: an eight-hex token with no colon is a RUNTIME FormID resolved against this build's tables, anything else the <c>XXXXXX:Plugin.esp</c> form, a HYBRID refused.</summary>
        public FormKey ParseFormId(string? raw)
            => RuntimeFormId.HybridNote(raw) is { } hybrid ? throw new FormatException(hybrid)
             : RuntimeFormId.TryParse(raw, out uint v) ? _r.RuntimeToFormKey(_s, v)
             : FormKey.Factory((raw ?? "").Trim());

        public RuntimeAddress RuntimeAddressOf(FormKey fk) => _r.RuntimeAddressFor(_s, fk);

        /// <summary>The record a runtime FormID names in this build, or the sentence saying why none does — the door's
        /// refusal where the address names no slot, and a plain "no plugin defines it" where it names one that is
        /// empty. For the runtime-layer resolver, which never throws on a line's token.</summary>
        public (FormKey? Record, string? Why) FromRuntimeFormId(uint value)
        {
            FormKey fk;
            try { fk = _r.RuntimeToFormKey(_s, value); }
            catch (FormatException ex) { return (null, ex.Message); }
            return ResolveWinner(fk) is null
                ? (null, $"names {RuntimeFormId.Format(value)}, which no plugin in the active order defines, so it names nothing")
                : (fk, null);
        }

        /// <summary>The runtime FormID a plugin's records are numbered from: its load index, or the light block plus its
        /// light index. Null when the plugin is not in the active order, occupies no slot, or sits at or after a plugin
        /// whose kind could not be read, where the base would be composed from a guessed light flag.</summary>
        public uint? RuntimeBaseOf(string pluginName)
        {
            if (!_r._nameToIdx.TryGetValue(pluginName, out int p)) return null;
            if (_s.FirstUnknownKind >= 0 && p >= _s.FirstUnknownKind) return null;
            int slot = _s.Slots.Value.SlotOfPlugin[p];
            // The base is the record's own id 0, composed the one way; object id 0 is inside the ESL window, so this never refuses.
            if (slot < 0 || !RuntimeFormId.TryCompose(_s.Light[p], slot, 0, out uint b)) return null;
            return b;
        }

        /// <summary>Whether a plugin filename is in the indexed load order — a state the service must name DISTINCTLY from "in the order but defines no such record".</summary>
        public bool ContainsPlugin(string pluginName) => _r._nameToIdx.ContainsKey(pluginName);

        /// <summary>This plugin's position in the priority order — higher loads later and therefore WINS — or -1 when it is not in the order.</summary>
        public int OrderIndexOf(string pluginName) => _r._nameToIdx.TryGetValue(pluginName, out int i) ? i : -1;

        /// <summary>The plugin AT an order index, the inverse of <see cref="OrderIndexOf"/>; null outside the order, and deliberately not <see cref="ScannablePluginNames"/>, whose indices differ.</summary>
        public string? PluginNameAt(int orderIndex)
            => orderIndex >= 0 && orderIndex < _r._names.Length ? _r._names[orderIndex] : null;

        /// <summary>The trailing clause for a refusal naming a plugin <see cref="ContainsPlugin"/> just returned false for; always safe to append, and "" when there is nothing to add.</summary>
        public string AbsenceClause(string pluginName) => AbsenceClause(pluginName, out _);

        /// <summary>The same clause and the cause it found (null when it fell back to the did-you-mean), read once per plugin per pin.</summary>
        public string AbsenceClause(string pluginName, out string? cause)
        {
            if (_absences is null) return _r.AbsenceClause(pluginName, out cause);
            return _absences.Get(_r, pluginName, out cause);
        }

        /// <summary>Is this plugin LIGHT — ESL-flagged in its header, or a <c>.esl</c> — in THIS build? A refusal about ESL compaction asks the index rather than inferring it from a FormID.</summary>
        public bool IsLightFlagged(string pluginName)
            => _r._nameToIdx.TryGetValue(pluginName, out int i) && _s.Light[Rely(i)];

        /// <summary>Is this plugin in the MASTER BLOCK (a header Master flag, or a .esm/.esl filename)? See <see cref="IndexSnapshot.MasterBlock"/> for why it is not the light flag.</summary>
        public bool IsMasterBlock(string pluginName)
            => _r._nameToIdx.TryGetValue(pluginName, out int i) && _s.MasterBlock[Rely(i)];

        /// <summary>The on-disk PATH of the active plugin named <paramref name="pluginName"/>, or null — the minimal name→path exposure the dialogue validator's SEQ lint needs.</summary>
        public string? PluginPath(string pluginName)
            => _r._nameToIdx.TryGetValue(pluginName, out int idx) ? _r._paths[idx] : null;

        /// <summary>The real game-Data folder this order resolved; a caller outside this assembly that opens a plugin file itself must pass it to <see cref="LoadOrderResolver.OpenOverlay"/>.</summary>
        public string? DataDir => _r.DataDir;

        public WinnerInfo? ResolveWinner(FormKey fk)
            => _s.Index.TryGetValue(fk, out var e) ? new WinnerInfo(fk, _r._names[RelyWinner(fk, e)], e.count) : null;

        /// <summary>Rely on the winner and, where a partial form tops the key, on each plugin above it, or on every provider
        /// of a key whose every copy is partial: their flags decided the answer.</summary>
        int RelyWinner(FormKey fk, (ushort winner, ushort count, byte type) e)
        {
            if (_relied is not null && _s.Displaced.TryGetValue(fk, out int at))
                foreach (int i in _s.Overriders[fk].AsSpan(at + 1)) Rely(i);
            else if (_relied is not null && e.count > 1 && _s.AllPartial.Contains(fk))
                foreach (int i in _s.Overriders[fk]) Rely(i);
            return Rely(e.winner);
        }

        /// <summary>False when the winner plugin carries this FormKey more than once, so its merged copies cannot stand for the one a body read returns.</summary>
        public bool WinnerHoldsOnce(FormKey fk)
            => !_s.Index.TryGetValue(fk, out var e) || e.count < 2
               || Array.IndexOf(_s.Overriders[fk], (int)e.winner) == Array.LastIndexOf(_s.Overriders[fk], (int)e.winner);

        /// <summary>The winner's position in <see cref="TouchingPlugins"/>, or -1 for a key this build did not see.</summary>
        public int WinnerAt(FormKey fk) => _s.Index.TryGetValue(fk, out var e) ? _s.WinnerAt(fk, e) : -1;

        /// <summary>O(1): the record that CONTAINS this one in THIS build — a DIAL over its INFO, a CELL over its placed references and navmeshes, a WRLD over its cells.</summary>
        public FormKey? ParentOf(FormKey fk) => _s.Containment.ParentOf(fk);

        public int ContainedRecordCount => _s.Containment.Count;

        public IEnumerable<FormKey> RecordKeys() => _s.Index.Keys;

        /// <summary>Build the reverse-reference index if nothing has needed it yet and refresh the partitions whose plugin bytes changed — see <see cref="LoadOrderResolver.EnsureReverseIndex"/>.</summary>
        public ReverseReferenceIndex.Refreshed EnsureReverseIndex() => _r.EnsureReverseIndex(_s);

        public ReverseReferenceIndex? ReverseIndex => _r.ReverseIndex;

        public IEnumerable<FormKey> ConflictKeys() => _s.Overriders.Keys;

        /// <summary>Whether the named plugin holds a version of the record in this build, without allocating.</summary>
        public bool Touches(FormKey fk, string pluginName)
        {
            if (!_r._nameToIdx.TryGetValue(pluginName, out int i) || !_s.Index.TryGetValue(fk, out var e)) return false;
            Rely(i);
            return e.count == 1 ? e.winner == i : Array.IndexOf(_s.Overriders[fk], i) >= 0;
        }

        public IReadOnlyList<string>? TouchingPlugins(FormKey fk)
        {
            if (!_s.Index.TryGetValue(fk, out var e)) return null;
            if (e.count == 1) return new[] { _r._names[Rely(e.winner)] };    // singleton: sole overrider = winner
            var over = _s.Overriders[fk];
            var names = new string[over.Length];
            for (int k = 0; k < over.Length; k++) names[k] = _r._names[Rely(over[k])];
            return names;
        }

        // The resolver's own streams and fetches, each judged against THIS view's build.
        public IEnumerable<(FormKey fk, int depth, IMajorRecordGetter body)> WinnerRecordsOfType(
            IReadOnlyList<Type> getterTypes, ICollection<PluginUnreadableException>? unreadable = null)
            => _r.WinnerRecordsOfType(getterTypes, _s, unreadable);

        /// <summary>Every instance of every record of the given type(s), plugin by plugin in load order, with the plugin's load position and name, each plugin read in one pass over all the types; a plugin that cannot be read is collected and skipped.</summary>
        public IEnumerable<(FormKey fk, IMajorRecordGetter body, int position, string plugin)> RecordVersionsOfType(
            IReadOnlyList<Type> getterTypes, ICollection<PluginUnreadableException> unreadable)
        {
            var (r, names) = (_r, _r._names);
            var props = getterTypes.Select(MutagenGroups.PropsOf).ToList();
            var groups = props.Any(p => p is null) ? null : props.SelectMany(p => p!).Distinct().OrderBy(p => p.MetadataToken).ToList();
            return _r.InOrder(_s, unreadable, winnersOnly: false, (ov, i) => r.OnePass(ov, i, getterTypes, groups))
                .Select(x => (x.fk, x.body, x.plugin, names[x.plugin]));
        }

        /// <summary>Each of <paramref name="keys"/> the plugin at load position <paramref name="position"/> holds, by its
        /// place among that file's records, read off the record headers alone (<see cref="RecordHeaderKeys.Places"/>).</summary>
        public IReadOnlyDictionary<FormKey, int> FilePlaces(int position, IReadOnlySet<FormKey> keys)
        {
            _r.CheckUnchanged(position, _s);
            return RecordHeaderKeys.Places(_r._paths[position], keys);
        }

        public IEnumerable<(FormKey fk, int depth, IMajorRecordGetter body, string source)> RecordsIn(
            IReadOnlyList<string> plugins, IReadOnlyList<Type>? getterTypes)
            => _r.RecordsIn(plugins, getterTypes, _s, _absences);

        /// <summary>One record's body from a named plugin, with the excluded-plugin check judged against THIS view's build, so a winner and its body are never vetted by two builds.
        /// The single-key seek: internal to the read door (BodyGather), which every lane reads through.</summary>
        internal IMajorRecordGetter? GetRecord(OverlaySession session, string pluginName, FormKey fk)
            => _r.GetRecord(session, pluginName, fk, _s);

        internal void CollectRecords(OverlaySession session, string pluginName, IReadOnlyCollection<FormKey> wanted,
                                   IDictionary<FormKey, IMajorRecordGetter> sink)
            => _r.CollectRecords(session, pluginName, wanted, sink, _s);

        /// <summary>The record class of the winning copy, read off this build with no body fetched; null for a key it did not see.</summary>
        public Type? WinnerClassOf(FormKey fk)
        {
            if (_s.Index.TryGetValue(fk, out var e)) RelyWinner(fk, e);
            return _s.WinnerClass(fk);
        }

        /// <summary>The read door's sort key for one copy: the plugin's load position and the seek type its copy is walked by; a plugin outside the order sorts last.</summary>
        public (int Idx, Type? Seek) GroupOf(string pluginName, FormKey fk)
            => _r._nameToIdx.TryGetValue(pluginName, out int i) ? (i, _s.CopyType(fk, i, out _)) : (int.MaxValue, null);

        /// <summary>The master filenames a plugin DECLARES in its header, in declared order; throws on a name not in the order or excluded this build.</summary>
        public IReadOnlyList<string> DeclaredMasters(string pluginName) => _r.DeclaredMasters(pluginName, _s, _absences);

        internal ConflictTree? ResolveTree(OverlaySession session, FormKey fk) => _r.ResolveTree(session, fk, _s);

        /// <summary>True when this build says <paramref name="pluginName"/> holds no copy of <paramref name="fk"/>, so a seek answers absent with no read.</summary>
        internal bool LacksCopy(string pluginName, FormKey fk)
            => _r._nameToIdx.TryGetValue(pluginName, out int i) && _s.CopyType(fk, i, out bool known) is null && known;
    }

    // ---- Queries: single-shot conveniences, each delegating to a fresh Capture() — one call, one build ----

    public WinnerInfo? ResolveWinner(FormKey fk) => Capture(null).ResolveWinner(fk);

    public IEnumerable<FormKey> ConflictKeys() => Capture(null).ConflictKeys();

    public IReadOnlyList<string>? TouchingPlugins(FormKey fk) => Capture(null).TouchingPlugins(fk);

    /// <summary>The full conflict tree: every touching plugin's body, in priority order with the winner at <see cref="ConflictTree.WinnerAt"/> (a partial form above it does not win), fetched on demand into <paramref name="session"/>. null if the FormKey isn't in the order.</summary>
    internal ConflictTree? ResolveTree(OverlaySession session, FormKey fk) => ResolveTree(session, fk, _snap);

    /// <summary>The snapshot-pinned body of <see cref="ResolveTree(OverlaySession, FormKey)"/>, so a caller that already pinned a build reads the tree off the build its epoch stamp names.</summary>
    internal ConflictTree? ResolveTree(OverlaySession session, FormKey fk, IndexSnapshot s)
    {
        if (!s.Index.TryGetValue(fk, out var e)) return null;
        var overlayIdxs = e.count == 1 ? new int[] { e.winner } : s.Overriders[fk];
        var nodes = new ConflictNode[overlayIdxs.Length];
        string? recType = null;
        for (int n = 0; n < overlayIdxs.Length; n++)
        {
            int oi = overlayIdxs[n];
            var rec = FetchBody(session, oi, fk, s);
            recType ??= RecordNaming.StripOverlay(rec.GetType().Name);
            nodes[n] = new ConflictNode(_names[oi], rec);
        }
        return new ConflictTree(fk, recType ?? "?", nodes, s.WinnerAt(fk, e));
    }

    /// <summary>Every record in one plugin with its whole-order conflict status (no bodies fetched); opens the plugin for the enumeration and disposes it when the enumeration ends.</summary>
    public IEnumerable<RecordStatus> PluginRecordStatus(string pluginName)
    {
        var s = _snap;                                                 // ONE build, captured for the whole enumeration
        if (!_nameToIdx.TryGetValue(pluginName, out int idx))
            throw new ArgumentException($"plugin not in the load order: {pluginName}.{AbsenceClause(pluginName)}");
        if (s.Excluded.Contains(idx))
            throw new ArgumentException($"plugin '{pluginName}' was excluded from this session: {s.ExcludedPlugins[pluginName]}");
        CheckUnchanged(idx, s);
        var ov = OpenOverlay(_paths[idx], _dataDir);
        try
        {
            foreach (var rec in Walk(ov, idx, null))
            {
                var fk = rec.FormKey;
                if (!s.Index.TryGetValue(fk, out var e))               // the FILE outran the snapshot (edited after the build) — name it, never skip
                    throw new InvalidOperationException(
                        $"index staleness: '{pluginName}' yields {FormIdToken.Of(fk)} which the current index build does not contain — the plugin changed since the index was built; re-run (the next call's freshness check rebuilds).");
                var touching = e.count == 1 ? new[] { _names[e.winner] } : Array.ConvertAll(s.Overriders[fk], i => _names[i]);
                yield return new RecordStatus(fk, RecordNaming.StripOverlay(rec.GetType().Name),
                                              PluginWins: e.winner == idx, OverrideDepth: e.count, TouchingPlugins: touching);
            }
        }
        finally { (ov as IDisposable)?.Dispose(); }
    }

    /// <summary>Fetch one record's body from a NAMED plugin in the order; null if the plugin isn't in the order or doesn't define this FormKey. Read it before the session disposes.</summary>
    internal IMajorRecordGetter? GetRecord(OverlaySession session, string pluginName, FormKey fk)
        => GetRecord(session, pluginName, fk, _snap);                      // single-shot: this call = its own build (the IndexView overload pins a whole operation)

    IMajorRecordGetter? GetRecord(OverlaySession session, string pluginName, FormKey fk, IndexSnapshot s)
    {
        if (!_nameToIdx.TryGetValue(pluginName, out int idx)) return null;
        if (s.Excluded.Contains(idx)) return null;                         // excluded plugin — never re-enumerate it (would re-throw); the service reports the reason via ExcludedPlugins
        return SeekBody(session, idx, fk, s);
    }

    /// <summary>Find one record in one plugin, walking only the groups of the seek type this build recorded for that copy. The flat walk is left for a key the build did not see,
    /// or a typed walk that missed because the plugin changed under the call; a copy the build says this plugin lacks is absent with no read.</summary>
    IMajorRecordGetter? SeekBody(OverlaySession session, int idx, FormKey fk, IndexSnapshot s)
    {
        var type = s.CopyType(fk, idx, out bool known);
        if (known && type is null) return null;
        var ov = session.Overlay(idx, s);
        System.Threading.Interlocked.Increment(ref Counters.BodySeeks);
        if (type is not null)
            foreach (var rec in Walk(ov, idx, type))
                if (rec.FormKey == fk) { System.Threading.Interlocked.Increment(ref Counters.TypedSeeks); return rec; }
        foreach (var rec in Walk(ov, idx, null))
            if (rec.FormKey == fk) return rec;
        return null;
    }

    /// <summary>One walk of plugin <paramref name="idx"/>: the groups of <paramref name="t"/> it has, or every record when null, counted in <see cref="CostCounters.GroupReads"/>.</summary>
    IEnumerable<IMajorRecordGetter> Walk(ISkyrimModGetter ov, int idx, Type? t, bool throwIfUnknown = false)
    {
        if (t is not null && MutagenGroups.PropsOf(t) is { } props) return Groups();
        Counters.CountGroupRead(_names[idx], "*flat");
        return t is null ? ov.EnumerateMajorRecords() : ov.EnumerateMajorRecords(t, throwIfUnknown);

        IEnumerable<IMajorRecordGetter> Groups()
        {
            foreach (var prop in props)
            {
                if (MutagenGroups.Present(prop, ov) is not { } group) continue;
                Counters.CountGroupRead(_names[idx], prop.Name);
                foreach (var rec in group.EnumerateMajorRecords(t, throwIfUnknown)) yield return rec;
            }
        }
    }

    /// <summary>The master filenames a plugin declares in its header: opens the overlay, reads <c>ModHeader.MasterReferences</c>, disposes. Throws on a name not in the order or excluded this
    /// build, and <see cref="PluginUnreadableException"/> on a plugin that opened at index time but cannot be opened now.</summary>
    public IReadOnlyList<string> DeclaredMasters(string pluginName) => DeclaredMasters(pluginName, _snap, null);

    IReadOnlyList<string> DeclaredMasters(string pluginName, IndexSnapshot s, AbsenceCache? absences)
    {
        if (!_nameToIdx.TryGetValue(pluginName, out int idx))
            throw new ArgumentException($"plugin not in the load order: {pluginName}.{AbsenceCache.Clause(absences, this, pluginName)}");
        if (s.Excluded.Contains(idx))
            throw new ArgumentException($"plugin '{pluginName}' was excluded from this session: {s.ExcludedPlugins[pluginName]}");
        ISkyrimModGetter ov;
        CheckUnchanged(idx, s);
        // Named as unopenable, exactly as RecordsIn names it: one held-open file must reach both callers as one fault.
        try { ov = OpenOverlay(_paths[idx], _dataDir); }
        catch (Exception ex) { throw new PluginUnreadableException(_names[idx], ex); }
        try { return ov.ModHeader.MasterReferences.Select(m => m.Master.FileName.ToString()).ToList(); }
        finally { (ov as IDisposable)?.Dispose(); }
    }

    /// <summary>The bodies ONE plugin holds for a KNOWN set of FormKeys into <paramref name="sink"/>: one typed walk per seek type the wanted copies carry in this build, however many
    /// are wanted (#251). A key this plugin does not hold is simply absent; only the OPEN faults as <see cref="PluginUnreadableException"/>, and a walk fault is left as it came.</summary>
    internal void CollectRecords(OverlaySession session, string pluginName, IReadOnlyCollection<FormKey> wanted,
                               IDictionary<FormKey, IMajorRecordGetter> sink)
        => CollectRecords(session, pluginName, wanted, sink, _snap);

    void CollectRecords(OverlaySession session, string pluginName, IReadOnlyCollection<FormKey> wanted,
                        IDictionary<FormKey, IMajorRecordGetter> sink, IndexSnapshot s)
    {
        if (wanted.Count == 0) return;
        if (!_nameToIdx.TryGetValue(pluginName, out int idx)) return;
        if (s.Excluded.Contains(idx)) return;                              // excluded plugin — never re-enumerate it (would re-throw)
        var byType = new Dictionary<Type, HashSet<FormKey>>();
        var flat = new HashSet<FormKey>();                                 // keys the build did not see, and typed misses
        foreach (var fk in wanted)
        {
            if (sink.ContainsKey(fk)) continue;                            // already in hand from an earlier call
            if (s.CopyType(fk, idx, out bool known) is { } t)
            {
                if (!byType.TryGetValue(t, out var set)) byType[t] = set = new HashSet<FormKey>();
                set.Add(fk);
            }
            else if (!known) flat.Add(fk);
        }
        if (byType.Count == 0 && flat.Count == 0) return;
        ISkyrimModGetter ov;
        // Only the OPEN is named as unopenable; a fault from the walk below is a different problem.
        try { ov = session.Overlay(idx, s); }
        catch (Exception ex) when (ex is not LoadOrderChangedMidCallException) { throw new PluginUnreadableException(_names[idx], ex); }
        System.Threading.Interlocked.Increment(ref Counters.CollectPasses);         // past here the plugin is actually walked
        if (byType.Count > 1)
            foreach (var shared in MutagenGroups.SharedGroups(byType.Keys))
                CollectShared(ov, idx, shared, byType, sink, flat);
        foreach (var t in byType.Keys.Where(t => MutagenGroups.PropsOf(t) is not null).ToList())
            CollectShared(ov, idx, [t], byType, sink, flat);                   // a type alone in its groups reads them the same way, counted by one rule
        foreach (var (t, keys) in byType)                                  // no group map (the base interface): Mutagen's own walk
        {
            int left = keys.Count;
            foreach (var rec in Walk(ov, idx, t))
                if (keys.Contains(rec.FormKey) && sink.TryAdd(rec.FormKey, rec) && --left == 0) break;
            if (left > 0) foreach (var fk in keys) if (!sink.ContainsKey(fk)) flat.Add(fk);
        }
        if (flat.Count == 0) { System.Threading.Interlocked.Increment(ref Counters.TypedCollectPasses); return; }
        int missing = flat.Count;
        foreach (var rec in Walk(ov, idx, null))
            if (flat.Contains(rec.FormKey) && sink.TryAdd(rec.FormKey, rec) && --missing == 0) return;
    }

    /// <summary>Seek types that share groups (cells, worldspaces, the references in them) read each shared group once, with
    /// one typed walk per type over that one copy, instead of one copy per type. Their misses join <paramref name="flat"/>.</summary>
    void CollectShared(ISkyrimModGetter ov, int idx, List<Type> types, Dictionary<Type, HashSet<FormKey>> byType,
                       IDictionary<FormKey, IMajorRecordGetter> sink, HashSet<FormKey> flat)
    {
        var left = types.ToDictionary(t => t, t => byType[t].Count);
        var props = types.ToDictionary(t => t, t => MutagenGroups.PropsOf(t)!);
        foreach (var prop in types.SelectMany(t => props[t]).Distinct().OrderBy(p => p.MetadataToken))
        {
            if (!types.Any(t => left[t] > 0 && props[t].Contains(prop))) continue;      // every type it holds is found
            if (MutagenGroups.Present(prop, ov) is not { } group) continue;
            Counters.CountGroupRead(_names[idx], prop.Name);
            foreach (var t in types)
            {
                if (left[t] == 0 || !props[t].Contains(prop)) continue;
                var keys = byType[t];
                foreach (var rec in group.EnumerateMajorRecords(t, throwIfUnknown: false))
                    if (keys.Contains(rec.FormKey) && sink.TryAdd(rec.FormKey, rec) && --left[t] == 0) break;
            }
        }
        foreach (var t in types)
        {
            foreach (var fk in byType[t]) if (!sink.ContainsKey(fk)) flat.Add(fk);
            byType.Remove(t);
        }
    }

    /// <summary>Fetch one record body from one overlay by re-enumerating it into the session; throws if the overlay cannot yield a FormKey the index says it contains.</summary>
    IMajorRecordGetter FetchBody(OverlaySession session, int overlayIdx, FormKey fk, IndexSnapshot s)
    {
        if (SeekBody(session, overlayIdx, fk, s) is { } rec) return rec;
        throw new InvalidOperationException(
            $"body-fetch inconsistency: {_names[overlayIdx]} is indexed as containing {FormIdToken.Of(fk)} but did not yield it on re-enumeration.");
    }

    // ---- Cross-query scan primitives: one enumeration pass each, the body yielded IN HAND, one plugin handle at a time, nothing held past the yield ----

    /// <summary>Stream every record of the given type(s) whose instance in this overlay IS the load-order winner — the winner body in hand per distinct typed FormKey, types unioned. Pass
    /// <paramref name="unreadable"/> to collect a plugin that opened at index time but not now, or whose records stop partway, and carry on; with no collector the stream THROWS.</summary>
    public IEnumerable<(FormKey fk, int depth, IMajorRecordGetter body)> WinnerRecordsOfType(
        IReadOnlyList<Type> getterTypes, ICollection<PluginUnreadableException>? unreadable = null)
        => WinnerRecordsOfType(getterTypes, _snap, unreadable);            // ONE build for the whole scan (captured here, at the call)

    IEnumerable<(FormKey fk, int depth, IMajorRecordGetter body)> WinnerRecordsOfType(
        IReadOnlyList<Type> getterTypes, IndexSnapshot s, ICollection<PluginUnreadableException>? unreadable)
        => RecordsOfType(getterTypes, s, unreadable, winnersOnly: true).Select(x => (x.fk, x.depth, x.body));

    /// <summary>Every record of the given type(s) plugin by plugin in load order: only the winning instance, or with <paramref name="winnersOnly"/> false every instance, each with the index of the plugin it was read from.</summary>
    IEnumerable<(FormKey fk, int depth, IMajorRecordGetter body, int plugin)> RecordsOfType(
        IReadOnlyList<Type> getterTypes, IndexSnapshot s, ICollection<PluginUnreadableException>? unreadable, bool winnersOnly)
        // RecordArms is the shared arm re-check: a typed enumeration seeks the GRUP, which for an abstract group holds every arm.
        => InOrder(s, unreadable, winnersOnly, (ov, i) => RecordArms.OfTypes(getterTypes, t => Walk(ov, i, t, throwIfUnknown: true)));

    /// <summary>Every record of any of <paramref name="types"/> in plugin <paramref name="idx"/>, each once: each of <paramref name="groups"/> the plugin has is read once, or the whole plugin once when null.</summary>
    IEnumerable<IMajorRecordGetter> OnePass(ISkyrimModGetter ov, int idx, IReadOnlyList<Type> types, IReadOnlyList<System.Reflection.PropertyInfo>? groups)
    {
        var keep = new Dictionary<Type, bool>();
        return (groups is null ? Walk(ov, idx, null) : Groups()).Where(rec =>
        {
            var runtime = rec.GetType();
            if (!keep.TryGetValue(runtime, out var k)) keep[runtime] = k = types.Any(t => t.IsInstanceOfType(rec));
            return k;
        });

        IEnumerable<IMajorRecordGetter> Groups()
        {
            foreach (var prop in groups!)
            {
                if (MutagenGroups.Present(prop, ov) is not { } group) continue;
                Counters.CountGroupRead(_names[idx], prop.Name);
                foreach (var rec in group.EnumerateMajorRecords()) yield return rec;
            }
        }
    }

    /// <summary>The records <paramref name="walk"/> yields from each plugin in load order that the index holds, as <see cref="RecordsOfType"/> describes.</summary>
    IEnumerable<(FormKey fk, int depth, IMajorRecordGetter body, int plugin)> InOrder(IndexSnapshot s,
        ICollection<PluginUnreadableException>? unreadable, bool winnersOnly, Func<ISkyrimModGetter, int, IEnumerable<IMajorRecordGetter>> walk)
    {
        for (int i = 0; i < _paths.Length; i++)
        {
            if (s.Excluded.Contains(i)) continue;                          // excluded at build (unparseable/unopenable) — wins nothing; never re-touch (would re-throw)
            ISkyrimModGetter ov;
            CheckUnchanged(i, s);
            try { ov = OpenOverlay(_paths[i], _dataDir); }
            catch (Exception ex)
            {
                // It opened when the index was built, so it became unreadable after that: collected and skipped, or thrown.
                var fault = new PluginUnreadableException(_names[i], ex);
                if (unreadable is null) throw fault;
                unreadable.Add(fault);
                continue;
            }
            try
            {
                using var recs = walk(ov, i).GetEnumerator();
                while (true)
                {
                    IMajorRecordGetter rec;
                    // A parse fault partway through the plugin is collected like the open fault above, and the rest of the
                    // order still walks; a cancellation, running out of memory or a bug goes on up.
                    try { if (!recs.MoveNext()) break; rec = recs.Current; }
                    catch (Exception ex) when (RecordParseFault.Is(ex))
                    {
                        var fault = new PluginUnscannableException(_names[i], ex);
                        if (unreadable is null) throw fault;
                        unreadable.Add(fault);
                        break;
                    }
                    if (s.Index.TryGetValue(rec.FormKey, out var e) && (!winnersOnly || e.winner == i))   // this overlay's instance wins
                        yield return (rec.FormKey, e.count, rec, i);
                }
            }
            finally { (ov as IDisposable)?.Dispose(); }
        }
    }

    /// <summary>Stream each record in the given plugins once, with its highest-loading scoped copy's body; contract in docs/architecture/load-order-resolver.md.</summary>
    public IEnumerable<(FormKey fk, int depth, IMajorRecordGetter body, string source)> RecordsIn(
        IReadOnlyList<string> plugins, IReadOnlyList<Type>? getterTypes)
        => RecordsIn(plugins, getterTypes, _snap, null);                   // ONE build for the whole scan (captured here, at the call)

    IEnumerable<(FormKey fk, int depth, IMajorRecordGetter body, string source)> RecordsIn(
        IReadOnlyList<string> plugins, IReadOnlyList<Type>? getterTypes, IndexSnapshot s, AbsenceCache? absences)
    {
        var scope = ScopeIndices(plugins, s, absences);
        var inScope = new bool[_paths.Length];
        foreach (int i in scope) inScope[i] = true;
        foreach (int i in scope)
        {
            ISkyrimModGetter ov;
            CheckUnchanged(i, s);
            // A plugin that opened at build time but not now became unreadable after it; surfaced with the name.
            try { ov = OpenOverlay(_paths[i], _dataDir); }
            catch (Exception ex) { throw new PluginUnreadableException(_names[i], ex); }
            try
            {
                IEnumerable<IMajorRecordGetter> recs = getterTypes is null
                    ? Walk(ov, i, null)
                    : RecordArms.OfTypes(getterTypes, t => Walk(ov, i, t, throwIfUnknown: true));   // the shared arm re-check
                foreach (var rec in recs)
                    if (s.Index.TryGetValue(rec.FormKey, out var e)
                        && (e.count == 1 || !HigherScopedCopy(s.Overriders[rec.FormKey], i, inScope)))
                        yield return (rec.FormKey, e.count, rec, _names[i]);   // _names[i] = this scoped plugin's filename (the source body)
            }
            finally { (ov as IDisposable)?.Dispose(); }
        }
    }

    /// <summary>Whether a scoped plugin loading after overlay <paramref name="i"/> also touches the key (ascending <paramref name="touching"/>).</summary>
    static bool HigherScopedCopy(int[] touching, int i, bool[] inScope)
    {
        for (int k = touching.Length - 1; k >= 0 && touching[k] > i; k--)
            if (inScope[touching[k]]) return true;
        return false;
    }

    /// <summary>Resolve a scope (plugin filenames) to overlay indices in load order, each once; contract in docs/architecture/load-order-resolver.md.</summary>
    IReadOnlyList<int> ScopeIndices(IReadOnlyList<string>? scopePlugins, IndexSnapshot s, AbsenceCache? absences)
    {
        if (scopePlugins is null || scopePlugins.Count == 0)
            return Enumerable.Range(0, _paths.Length).Where(i => !s.Excluded.Contains(i)).ToArray();  // whole order, minus excluded
        var idxs = new List<int>(scopePlugins.Count);
        foreach (var name in scopePlugins)
        {
            if (!_nameToIdx.TryGetValue(name, out int i))
                throw new ArgumentException($"plugin not in the load order: {name}.{AbsenceCache.Clause(absences, this, name)}");
            if (s.Excluded.Contains(i))                                    // explicitly scoped to an excluded plugin → fail loud with the reason, don't silently scan nothing
                throw new ArgumentException($"plugin '{name}' was excluded from this session: {s.ExcludedPlugins[name]}");
            idxs.Add(i);
        }
        return idxs.Distinct().Order().ToArray();
    }

    // ---- Freshness -----------------------------------------------------

    /// <summary>Before a call opens plugin <paramref name="idx"/>, its file must still carry the stamp build <paramref name="s"/> read it at;
    /// else the whole call refuses, naming the plugin. One stat per open, never per record.</summary>
    internal void CheckUnchanged(int idx, IndexSnapshot s)
        => MidCallChange.Check(MidCallChange.Relied(_names, _paths, s.BuiltStamps, _nameToIdx) ?? new(_names, _paths, s.BuiltStamps, _nameToIdx), idx);

    /// <summary>Re-stat the plugin files and rebuild the index if any last-write OR length differs from the baseline, then return true. A changed plugin SET is a new order; the caller re-Builds.</summary>
    public bool RefreshIfStale()
    {
        bool stale = false;
        for (int i = 0; i < _paths.Length; i++)
            if (FileStamp.Of(_paths[i]) != _stamps[i]) { stale = true; break; }
        if (!stale) return false;

        for (int i = 0; i < _paths.Length; i++) _stamps[i] = FileStamp.Of(_paths[i]);
        _snap = BuildIndex();                                              // ONE reference write — in-flight readers keep their captured build
        return true;
    }

    // ---- The reverse-reference index: lazy, per-plugin, beside the snapshot ----------------

    /// <summary>Build the reverse-reference index on first need and refresh its per-plugin partitions. Held on the RESOLVER, so a snapshot swap keeps every partition whose (path, mtime) is unchanged.</summary>
    internal ReverseReferenceIndex.Refreshed EnsureReverseIndex(IndexSnapshot s)
    {
        lock (_reverseGate)
        {
            _reverse.Value ??= new ReverseReferenceIndex();
            return _reverse.Value.Refresh(_names, _paths, s.BuiltStamps, i => CheckUnchanged(i, s), i => { CheckUnchanged(i, s); return OpenOverlay(_paths[i], _dataDir); }, s.Excluded);
        }
    }

    internal ReverseReferenceIndex? ReverseIndex { get { lock (_reverseGate) return _reverse.Value; } }

    /// <summary>Take over the reverse index of the resolver this one replaces; partitions are keyed on (path, mtime), so the next refresh builds only the plugins this order added.</summary>
    public void AdoptReverseIndexFrom(LoadOrderResolver previous)
    {
        var carried = previous.ReverseIndex;
        if (carried is null) return;
        lock (_reverseGate) _reverse.Value ??= carried;
    }

    /// <summary>A copy fixed to the current build: every view it captures answers off that build, whatever this one refreshes to later.</summary>
    public LoadOrderResolver Frozen() => (LoadOrderResolver)MemberwiseClone();

    public void Dispose() { }
}
