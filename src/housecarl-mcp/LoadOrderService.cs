using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace HousecarlMcp;

/// <summary>Owns the load-order resolver's lifecycle and is the one place the tools reach the core engines; contract in docs/architecture/load-order-service.md.</summary>
public sealed partial class LoadOrderService : IDisposable, IAssetHost, ICheckHost, IReadHost, IOutputHost, IWriteHost
{
    string? _instanceDir;                          // INSTANCE-mode source of truth; null in explicit/unconfigured mode
    string _dataDir;                               // DERIVED (instance mode) or configured (explicit); mutable for a live profile switch
    string _modsDir;
    string _profileDir;
    string _profileName;                           // the active profile (instance mode: from selected_profile)
    string _overwriteDir;                          // MO2's overwrite layer (instance mode: derived; explicit mode: configured, "" for none)
    bool _configured;                              // false ⇒ tools return the trained prompt instead of resolving
    InstanceText? _text;                           // the order build's game language and string-table winners; bound to each call that reads this order
    readonly UserConfigStore _store;               // the sole owner of houseCARL.user.json (MO2 instance dir + tool paths)
    readonly InPlaceConsent _inPlaceConsent;       // the in-place consent over _store; writes and assets take it through the door
    InPlaceConsent ILoadOrderHost.InPlaceConsent => _inPlaceConsent;
    readonly int _maxPlugins;
    readonly object _gate = new();
    readonly OutputLocations _outputLocations;     // the output area; built in the constructor over this head
    readonly AssetLayers _assetLayers;             // the assets area; built in the constructor over this head and the output area
    readonly RecordReads _reads;                   // the reads area; built in the constructor over this head
    readonly RecordChecks _checks;                 // the checks area; built in the constructor over this head
    readonly RecordWrites _writes;                 // the writes area; built in the constructor over this head and the output area
    // Serializes every plugin write's resolve, stage and commit; contract in docs/architecture/load-order-service.md.
    readonly object _writeGate = new();
    object ILoadOrderHost.WriteGate => _writeGate;
    LoadOrderResolver? _resolver;
    readonly Lazy<CorpusRulebook> _rulebook = new(() => CorpusRulebook.Load(), LazyThreadSafetyMode.PublicationOnly);   // one instance; a failed load is not kept
    readonly Lazy<TypeLookup> _typeLookup = new(() => new TypeLookup());   // one per service; construction reads nothing
    Mo2OrderResult? _order;                                      // the last order read published: its warnings and unopened mod folders
    // The VFS-aware asset resolver, built lazily on an asset query and dropped when the active profile changes.
    AssetResolver? _assetResolver;
    IReadOnlyList<string> _assetWarnings = Array.Empty<string>();   // discovery warnings from the asset build (e.g. a Skyrim.ini we couldn't find → base BSAs unscanned)
    IReadOnlyList<ActiveArchive> _activeArchives = Array.Empty<ActiveArchive>();   // active BSAs behind the current asset build (archive → owning plugin); swapped with _assetResolver
    IReadOnlyList<string> _enabledModsAtBuild = Array.Empty<string>();             // enabled mods behind the current asset build; the loader scan walks these mods' Root folders, from the same capture as the view rather than a second profile read
    FileStamp[] _assetBuildStamps = Array.Empty<FileStamp>();                       // the profile baseline the current asset build was taken from
    // Freshness baselines are last-seen FileStamps compared by value; contract in docs/architecture/load-order-resolver.md.
    FileStamp[] _profileStamps = new FileStamp[ProfileFileNames.Length];   // per ProfileFileNames, recorded at each order build
    FileStamp _iniStamp;                                                   // ModOrganizer.ini (instance-mode profile-switch baseline)
    IReadOnlyList<string> _resolvedPaths = Array.Empty<string>();   // ordered paths the current snapshot was built from (the cheap "did the order actually change?" check)
    // The profile read the current order was built from, which the asset build takes rather than reading the profile again; null until an order is read.
    (Mo2Composition Composition, ArchiveDiscoveryResult Discovery)? _profileRead;
    // Set when a refresh found the profile changed but could not re-read it; the two lanes' split is in
    // docs/architecture/load-order-service.md.
    ProfileUnreadableException? _profileHeld;
    bool _reResolvePending;                                    // a write's serving-copy check put its re-read off to the next call

    static readonly string[] ProfileFileNames = { "loadorder.txt", "modlist.txt", "plugins.txt" };

    LoadOrderService(string? instanceDir, string dataDir, string modsDir, string profileDir, string overwriteDir, bool configured, int maxPlugins, UserConfigStore store)
    {
        _instanceDir = instanceDir;
        _dataDir = dataDir;
        _modsDir = modsDir;
        _profileDir = profileDir;
        _overwriteDir = overwriteDir;
        _profileName = profileDir.Length > 0 ? Path.GetFileName(profileDir.TrimEnd('\\', '/')) : "";
        _configured = configured;
        _maxPlugins = maxPlugins;
        _store = store;
        _inPlaceConsent = new InPlaceConsent(_store);
        // Absolute first, so a bare-filename store is not resolved against the working directory at each spill. A
        // full file path always has a parent folder; only a bare root has none, and that is its own folder.
        var storePath = Path.GetFullPath(store.FilePath);
        ResultsDir = Path.Combine(Path.GetDirectoryName(storePath) ?? storePath, "results");
        _outputLocations = new OutputLocations(this);   // built first: AssetLayers and RecordWrites take it
        _assetLayers = new AssetLayers(this, _outputLocations);
        _reads = new RecordReads(this);
        _checks = new RecordChecks(this);
        _writes = new RecordWrites(this, _outputLocations);
    }

    /// <summary>INSTANCE mode (product default): derive the roots and active profile from ONE MO2 instance folder; a null or blank path is UNCONFIGURED.</summary>
    public static LoadOrderService WithInstance(string? instanceDir, int maxPlugins, UserConfigStore store)
        => new(string.IsNullOrWhiteSpace(instanceDir) ? null : instanceDir.Trim(),
               dataDir: "", modsDir: "", profileDir: "", overwriteDir: "",
               configured: !string.IsNullOrWhiteSpace(instanceDir), maxPlugins, store);

    /// <summary>EXPLICIT mode (dev override): the three roots are configured directly; no ModOrganizer.ini is read. An
    /// overwrite folder is optional and read as MO2's overwrite layer; blank or null is no overwrite layer at all.</summary>
    public static LoadOrderService WithExplicitPaths(string dataDir, string modsDir, string profileDir, int maxPlugins, UserConfigStore store,
                                                     string? overwriteDir = null)
        => new(null, dataDir, modsDir, profileDir, NormalizedRoot(overwriteDir), configured: true, maxPlugins, store);

    /// <summary>Full and without a trailing separator, as instance mode's roots are (<c>Mo2Instance.Resolve</c>), so one folder is one string everywhere it is compared or printed; blank stays blank.</summary>
    static string NormalizedRoot(string? dir)
    {
        var trimmed = (dir ?? "").Trim();
        return trimmed.Length == 0 ? "" : Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
    }

    /// <summary>Test seam: drive the service-layer query logic on a prebuilt resolver with no MO2 profile on disk. Never used by the product.</summary>
    internal static LoadOrderService ForGuard(LoadOrderResolver resolver, UserConfigStore store)
    {
        var svc = new LoadOrderService(null, dataDir: "", modsDir: "", profileDir: "", overwriteDir: "",
                                       configured: true, maxPlugins: 0, store);
        svc._resolver = resolver;
        svc.Counters = resolver.Counters;   // one object, so the service reads what its resolver counts
        return svc;
    }

    public void Dispose()
    {
        lock (_gate) { _resolver?.Dispose(); _resolver = null; _assetResolver?.Dispose(); _assetResolver = null; }
    }

    /// <summary>The order's game language and string-table winners, from the profile read the build just made; a language houseCARL cannot read throws here, before anything is published.</summary>
    InstanceText ReadInstanceText(Mo2Roots r, Mo2OrderResult order, out ArchiveDiscoveryResult discovery)
    {
        var ini = GameIni.For(r.ProfileDir);
        discovery = ArchiveDiscovery.Discover(order.Composition, ini, r.ModsDir, r.DataDir, r.OverwriteDir);
        return GameLanguage.Read(ini, order.Composition, discovery, r.ModsDir, r.DataDir, r.OverwriteDir, order.OrderedPaths);
    }

    /// <summary>The corpus rulebook (corpus.json), loaded from the absolute CorpusPath on first use; the write pre-flight and the read scan's quantifier check share it.</summary>
    CorpusRulebook Rulebook => _rulebook.Value;
    CorpusRulebook ILoadOrderHost.Rulebook => Rulebook;

    /// <summary>The type lookup, one per service; its map is built from the corpus on the first resolution that needs it.</summary>
    internal TypeLookup Types => _typeLookup.Value;
    TypeLookup ILoadOrderHost.Types => Types;

    /// <summary>One captured index build, for a <see cref="FormIdDoor"/> resolving a runtime FormID.</summary>
    internal LoadOrderResolver.IndexView CaptureView() => CapturePin().View;

    /// <summary>A pinned (resolver, view) pair, carried on the outcome so the render-time fills a response makes
    /// read the build the outcome's epoch names. Pure data, no handles.</summary>
    internal sealed record ViewPin(LoadOrderResolver Resolver, LoadOrderResolver.IndexView View)
    {
        SharedEditorIds? _sharedNames;

        /// <summary>This call's shared-EditorID lookup, made on first use and dropped with the pin.</summary>
        internal SharedEditorIds SharedNames => _sharedNames ??= SharedEditorIds.Walk(View);

        /// <summary>Hand the pin a lookup its call's own scan already built, so the first row does not walk again.</summary>
        internal void Seed(SharedEditorIds names) => _sharedNames ??= names;

        // Equal by the build it pins, never by the lookup cached on it.
        public bool Equals(ViewPin? other) => other is not null && Resolver == other.Resolver
            && EqualityComparer<LoadOrderResolver.IndexView>.Default.Equals(View, other.View);
        public override int GetHashCode() => HashCode.Combine(Resolver, View);
    }

    /// <summary>One captured build plus the resolver it came from, for a lane that opens an overlay session against it; inside a call, the call's pin.</summary>
    internal ViewPin CapturePin()
    {
        var r = Resolver;                                        // inside a call this pins it
        return CallContext.Open?.Pin ?? new ViewPin(r, r.Capture());
    }

    /// <summary>A pinned index and <paramref name="second"/>'s capture in one <c>_gate</c> hold; <paramref name="afterPin"/> runs between them.</summary>
    (ViewPin Pin, T Second) CapturePinAnd<T>(Func<T> second, Action? afterPin)
    {
        lock (_gate)
        {
            var pin = CapturePin();
            afterPin?.Invoke();
            return (pin, second());
        }
    }

    (ViewPin Pin, AssetCapture Assets) ILoadOrderHost.CapturePinAndAssets(Action? afterPin)
        => CapturePinAnd(() => AssetCaptureLocked(AssetsNoProfileRefreshLocked().Capture()), afterPin);

    (ViewPin Pin, Mo2Roots Roots) ILoadOrderHost.CapturePinAndRoots(Action? afterPin)
        => CapturePinAnd(() => ((ILoadOrderHost)this).CaptureRoots(), afterPin);

    (ViewPin Pin, Mo2Roots Roots, AssetResolver Assets) ICheckHost.CapturePinRootsAndAssets(Action? afterPin)
    {
        var (pin, (roots, assets)) = CapturePinAnd(() => (((ILoadOrderHost)this).CaptureRoots(), AssetsNoProfileRefreshLocked()), afterPin);
        return (pin, roots, assets);
    }

    /// <summary>A FormID door for a tool body with no captured view of its own — see <see cref="FormIdDoor"/>.</summary>
    internal FormIdDoor OpenFormIdDoor() => FormIdDoor.For(this);
    FormIdDoor ICheckHost.OpenFormIdDoor() => OpenFormIdDoor();

    /// <summary>The same door for a WRITE verb's tokens, which refuses a runtime FormID.</summary>
    internal FormIdDoor OpenWriteFormIdDoor() => FormIdDoor.ForWrite(this);
    FormIdDoor IWriteHost.OpenWriteFormIdDoor() => OpenWriteFormIdDoor();

    /// <summary>The resolver, built on first access and refreshed at any read with no pin to serve (outside a call, a call's first record read, a write's first read in the gate, which takes the write's view); then the pin's frozen copy. Throws if the roots yield no plugins.</summary>
    LoadOrderResolver Resolver
    {
        get
        {
            lock (_gate)
            {
                if (!_configured) throw NotConfigured();          // fresh install / empty config → every tool prompts for the MO2 path
                // A call reads one pinned build: checked once at its first record read, re-taken once inside the write gate.
                if (HeldPinLocked() is { } pinned) return pinned.Pin!.Resolver;   // its language was bound when it was pinned
                var call = CallContext.Open;
                // A mods folder that stops opening after the build refuses as it does at the first build; the build is kept for its return.
                if (_resolver is not null && Mo2LoadOrder.ModsFolderFailure(_modsDir) is not null)
                    Mo2LoadOrder.Build(_profileDir, _modsDir, _dataDir, _overwriteDir);
                if (_resolver is null)
                {
                    EnsurePathsDerived();                         // instance mode: derive ProfileDir/ModsDir/DataDir + active profile from ModOrganizer.ini
                    var profileStamps = StatProfileFiles(_profileDir);   // stat BEFORE the read: a profile write during the build is caught next call, not missed
                    var order = Mo2LoadOrder.Build(_profileDir, _modsDir, _dataDir, _overwriteDir);
                    _order = order;
                    var paths = order.OrderedPaths;
                    if (_maxPlugins > 0 && paths.Count > _maxPlugins) paths = paths.Take(_maxPlugins).ToList();
                    if (paths.Count == 0)
                        throw new InvalidOperationException(
                            $"No active plugins resolved from the MO2 profile. ProfileDir='{_profileDir}', " +
                            $"ModsDir='{_modsDir}', DataDir='{_dataDir}'. {order.Warnings.Count} warning(s). Check " +
                            "HouseCarl config and that MO2 has written loadorder.txt/modlist.txt (a refresh/re-sort in MO2).");
                    var text = ReadInstanceText(RootsLocked(), order, out var discovery);
                    GameLanguage.Bind(text);
                    _resolver = LoadOrderResolver.Build(paths, ExplainPluginAbsence, Counters);
                    _text = text;
                    _resolvedPaths = paths;
                    // An asset build kept across a hold drops here and the hold clears; any other drops on a stamp change in
                    // PublishProfileReadLocked. Contract in docs/architecture/load-order-service.md.
                    if (_profileHeld is not null) { InvalidateAssetResolver(); _profileHeld = null; }
                    PublishProfileReadLocked(order, discovery, profileStamps);
                    _reResolvePending = false;                    // a full profile read: no put-off re-read is left
                }
                else if (TryEnterRefreshLocked(call))
                {
                    // Lazy freshness each call, deferred while a write is in flight;
                    // contract in docs/architecture/load-order-service.md.
                    try
                    {
                        RefreshOnProfileChange();     // lazy profile-membership refresh on this call (cheap check first)
                        // A profile it could not re-read is refused here rather than answered off a superseded index.
                        if (_profileHeld is { } held) throw new ProfileUnreadableException(held.ProfilePath, held);
                        _resolver.RefreshIfStale();   // plugin-CONTENT freshness: cheap stat sweep; rebuilds if a plugin's bytes changed
                        if (UnopenedFoldersMovedLocked()) ReResolve(RootsLocked());
                    }
                    finally { Monitor.Exit(_writeGate); }
                }
                GameLanguage.Bind(_text);
                if (call is null) return _resolver;
                PinCallLocked(call);
                return call.Pin!.Resolver;
            }
        }
    }

    /// <summary>Whether a mod folder the order could not open now opens, or a folder it read stopped opening (it holds a
    /// plugin the index could not reopen); either way the order is read again. Caller holds <see cref="_gate"/>.</summary>
    bool UnopenedFoldersMovedLocked()
    {
        if (_order is not { } o || string.IsNullOrWhiteSpace(_modsDir)) return false;
        if (o.UnreadableMods.Any(m => !Mo2LoadOrder.WillNotOpen(LooseListings.OnDisk(_modsDir, m)))) return true;
        var excluded = _resolver!.Capture().ExcludedPlugins;
        if (excluded.Count == 0) return false;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_modsDir)) + Path.DirectorySeparatorChar;
        foreach (var path in _resolvedPaths)
        {
            var full = Path.GetFullPath(path);
            if (!excluded.ContainsKey(Path.GetFileName(path)) || !full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            var mod = full[root.Length..].Split(Path.DirectorySeparatorChar)[0];
            if (!o.UnreadableMods.Contains(mod, StringComparer.OrdinalIgnoreCase) && Mo2LoadOrder.WillNotOpen(root + mod)) return true;
        }
        return false;
    }

    /// <summary>Hold the current build as the call's pin, keeping the one it holds when the build has not moved; a call
    /// that already holds files refuses if the profile moved since. Inside the write gate this takes the write's view, and
    /// files the pin moved past are let go. Caller holds <see cref="_gate"/>.</summary>
    void PinCallLocked(CallContext call)
    {
        var build = BuildLocked(_resolver);
        if (call.Pin is null) SameBuildOrRefuseLocked(call);
        if (call.Pin is not { } pin || call.Build != build || pin.View.Epoch != _resolver!.Epoch)
        {
            var frozen = _resolver!.Frozen();
            call.HoldPin(new ViewPin(frozen, frozen.Capture()), build);
        }
        if (!Monitor.IsEntered(_writeGate)) return;
        if (call.Files is { } f && !ReferenceEquals(f.Source, _assetResolver)) call.DropFiles();
        call.TakeWriteView();
    }

    /// <summary>The build as it stands, against <paramref name="order"/>. Caller holds <see cref="_gate"/>.</summary>
    CallContext.CallBuild BuildLocked(LoadOrderResolver? order) => new(RootsLocked(), order, _profileRead?.Composition, _profileName, _order?.UnreadableNote);

    /// <summary>True on the write's own thread once it took its view inside the gate: nothing refreshes until the call ends. Caller holds <see cref="_gate"/>.</summary>
    bool WriteViewHeldLocked(CallContext? call) => call is { WriteViewTaken: true } && Monitor.IsEntered(_writeGate);

    /// <summary>Enter the write gate for a read-path refresh, never waiting: false while another thread writes, or on a write's own thread once its view is taken. The caller exits it.</summary>
    bool TryEnterRefreshLocked(CallContext? call) => !WriteViewHeldLocked(call) && Monitor.TryEnter(_writeGate);

    /// <summary>Whether <paramref name="call"/>'s held views are served: always outside the write gate, and inside it once the write took its view.</summary>
    bool ServesHeldLocked(CallContext call) => call.WriteViewTaken || !Monitor.IsEntered(_writeGate);

    /// <summary>Refuse the call when the roots or the order moved since its first view. Caller holds <see cref="_gate"/>.</summary>
    void SameBuildOrRefuseLocked(CallContext call)
    {
        if (call.Build is { } b && (b.Roots != RootsLocked() || b.Order is { } o && !ReferenceEquals(o, _resolver))) throw call.Refuse();
    }

    LoadOrderResolver ILoadOrderHost.Resolver => Resolver;

    // ---- VFS asset resolution (housecarl_asset_status) --------------------------------------------------

    /// <summary>The VFS-aware asset resolver, built on first asset query and refreshed at any read with no files to serve (outside a call, a call's first file read, a write's first in-gate read when it is a file read), never once a write took its view; then the call's frozen copy — the asset twin of <see cref="Resolver"/>, which it never forces. Takes <see cref="_gate"/>.</summary>
    AssetResolver Assets
    {
        get
        {
            lock (_gate)
            {
                if (!_configured) throw NotConfigured();           // fresh install → the tool returns the prompt for the MO2 path instead
                EnsurePathsDerived();                              // derive the roots on first use (instance mode)
                if (HeldFilesLocked() is { } held) return held.Resolver;
                // Profile freshness, shared with the record path and deferred behind an in-flight write the same way.
                if (TryEnterRefreshLocked(CallContext.Open))
                {
                    try { RefreshOnProfileChange(); }
                    finally { Monitor.Exit(_writeGate); }
                }
                return AssetsNoProfileRefreshLocked();
            }
        }
    }

    AssetResolver ILoadOrderHost.Assets => Assets;

    /// <summary>The asset resolver for the profile already resolved, with no profile re-read; caller holds <see cref="_gate"/>.</summary>
    AssetResolver AssetsNoProfileRefreshLocked()
    {
        if (HeldFilesLocked() is { } held) return held.Resolver;
        // A call's first file read: refused if the profile moved since its record pin, else checked once and held.
        // A file read off an unopenable mods folder would miss every mod's files; the order read refuses it with its counts.
        if (Mo2LoadOrder.ModsFolderFailure(_modsDir) is not null) Mo2LoadOrder.Build(_profileDir, _modsDir, _dataDir, _overwriteDir);
        var call = CallContext.Open;
        if (call is { Files: null }) SameBuildOrRefuseLocked(call);
        // The call's loose listings: the freshness check lists into them, so what it read is what the call reads.
        var listings = new LooseListings();
        if (_assetResolver is null)
        {
            _assetResolver = BuildAssetResolverLocked();
        }
        else
        {
            // BSA-byte / warmed-loose-subtree content freshness, run during another call's write too: that write reads its own frozen copy.
            Interlocked.Increment(ref Counters.FileFreshnessChecks);
            _assetResolver.RefreshIfStale(listings);
        }
        if (call is null) return _assetResolver;
        call.HoldFiles(FileViewLocked(listings), BuildLocked(_resolver));
        if (Monitor.IsEntered(_writeGate)) call.TakeWriteView();
        return call.Files!.Resolver;
    }

    /// <summary>The asset build as it stands, frozen, with what was read beside it. Caller holds <see cref="_gate"/>.</summary>
    CallContext.FileView FileViewLocked(LooseListings listings) => new(_assetResolver!.Frozen(listings), _assetResolver, _assetWarnings, _activeArchives, _enabledModsAtBuild, _profileName);

    /// <summary>The call's held file view, or null outside a call, before its first file read, or inside the write gate
    /// before the write took its view there, where a read is checked as it is outside a call. Caller holds <see cref="_gate"/>.</summary>
    CallContext.FileView? HeldFilesLocked() => HeldBuildLocked()?.Files;

    AssetCapture ILoadOrderHost.CaptureAssets()
    {
        lock (_gate) { return AssetCaptureLocked(Assets.Capture()); }
    }

    (AssetCapture Assets, LoadOrderResolver.IndexView Index) IAssetHost.CaptureAssetsAndIndex()
    {
        lock (_gate)
        {
            var view = Assets.Capture();
            var index = Resolver.Capture();   // before the warnings: a first index build can clear the held-profile note they carry
            return (AssetCaptureLocked(view), index);
        }
    }

    /// <summary>The rest of an asset capture around a view just taken; caller holds <see cref="_gate"/>.</summary>
    AssetCapture AssetCaptureLocked(AssetResolver.AssetView view)
    {
        var call = CallContext.Open is { Files: not null } c ? c : null;
        var f = call?.Files;
        return new(view, AssetWarningsLocked(f?.Warnings ?? _assetWarnings), f?.ProfileName ?? _profileName, call?.Roots ?? RootsLocked(),
                   f?.Archives ?? _activeArchives, f?.EnabledMods ?? _enabledModsAtBuild);
    }

    // Rows the areas take from one another, relayed here: the assets replay for reads.
    AssetLayers.SkyPatcherReplay? IReadHost.OpenSkyPatcherReplay(AssetCapture captured, LoadOrderResolver.IndexView view,
                                                                 LoadOrderResolver.OverlaySession session, out string? draftRefusal,
                                                                 SkyPatcherDraft.Plan? draft, SkyPatcherOverlay.WarningSink? warnings)
        => _assetLayers.OpenSkyPatcherReplay(captured, view, session, out draftRefusal, draft, warnings);

    // The face links for the checks area's facegen sweep.
    Func<FormKey, FaceLink?> ICheckHost.FaceLinks(AssetCapture captured, LoadOrderResolver.IndexView view, LoadOrderResolver.OverlaySession session)
        => _assetLayers.FaceLinks(captured, view, session);

    // The assets area's tool-facing surface; the bodies are in AssetLayers.cs and SkyPatcherReplay.cs.
    public AssetStatusData AssetStatus(IReadOnlyList<string> relPaths, IReadOnlyList<string>? under = null, int limit = 0, int offset = 0,
                                       IReadOnlyList<FaceGenSeed>? seeds = null, bool wholeSelection = false,
                                       string? provider = null, bool links = false, FaceSources? faceSources = null,
                                       FileExclusion? exclude = null, TextureAsk? texture = null)
        => _assetLayers.AssetStatus(relPaths, under, limit, offset, seeds, wholeSelection, provider, links, faceSources, exclude, texture);
    internal ScriptSelectionData SelectScripts(IReadOnlyList<string> relPaths, IReadOnlyList<string>? under, string? provider,
                                               FileExclusion? exclude = null)
        => _assetLayers.SelectScripts(relPaths, under, provider, exclude);
    public AssetWalkData AssetWalk(IReadOnlyList<string> seedPaths, IReadOnlyList<FormKey> seedRecords,
                                   IReadOnlyList<string>? fromSource, string? sourceProvider,
                                   IReadOnlyDictionary<string, string?>? keyedSeeds = null,
                                   WalkGrammar.Values? values = null, IReadOnlyList<(string Raw, string Error)>? badSeeds = null)
        => _assetLayers.AssetWalk(seedPaths, seedRecords, fromSource, sourceProvider, keyedSeeds, values, badSeeds);
    public SkseInventoryData SkseInventory(string? peekFilter = null) => _assetLayers.SkseInventory(peekFilter);
    public SkseConfigAuditData SkseConfigAudit() => _assetLayers.SkseConfigAudit();
    public NativePairingAuditData NativePairingAudit() => _assetLayers.NativePairingAudit();
    public SkyPatcherLayerData SkyPatcherLayer() => _assetLayers.SkyPatcherLayer();
    public T SkyPatcherLayer<T>(Func<SkyPatcherLayerData, T> use, CancellationToken ct = default, SkyPatcherLineSelect? select = null,
                                bool skyPatcher = true, bool spid = false, string? filter = null, bool kid = false, bool bos = false, bool flm = false)
        => _assetLayers.SkyPatcherLayer(use, ct: ct, select: select, skyPatcher: skyPatcher, spid: spid, filter: filter, kid: kid, bos: bos, flm: flm);
    public NifInspectBatchData NifInspect(IReadOnlyList<string> relPaths, string? sourceProvider, bool links = false) => _assetLayers.NifInspect(relPaths, sourceProvider, links);
    internal MeshSelectionData SelectMeshes(IReadOnlyList<(string Path, bool OnDisk)> entries, IReadOnlyList<string>? under, string? provider,
                                            IReadOnlyList<FaceGenSeed>? seeds, FaceSources? faceSources, bool needView,
                                            FileExclusion? exclude = null)
        => _assetLayers.SelectMeshes(entries, under, provider, seeds, faceSources, needView, exclude);
    internal AssetLayers.HeadDraws NewHeadDraws() => _assetLayers.NewHeadDraws();
    public (IReadOnlyDictionary<FormKey, NpcFaceAnswer>? Faces, string? Error) NpcFaces(IReadOnlyCollection<FormKey> keys, FaceSources? sources = null) => _assetLayers.NpcFaces(keys, sources);
    public FaceSources? IntoFaceSources(string? into) => _assetLayers.IntoFaceSources(into);
    public FaceSources? ProviderFaceSources(string? provider) => _assetLayers.ProviderFaceSources(provider);
    public NifSetResult NifSet(string relPath, IReadOnlyList<NifSetOp> ops, string? sourceProvider, string? patchName, string? into, bool inPlace, bool acknowledge)
        => _assetLayers.NifSet(relPath, ops, sourceProvider, patchName, into, inPlace, acknowledge);
    public PlaceOutcome PlaceAssets(IReadOnlyList<PlaceRequest> requests, string? patchName, string? into) => _assetLayers.PlaceAssets(requests, patchName, into);

    internal AssetLayers AssetArea => _assetLayers;   // the assets area instance, for tests that set its seams

    // The output area's tool-facing surface; the bodies are in OutputLocations.cs.
    internal OutputLocations.RiderFolder ResolvePatchModFolder(string? patchName, string? into, string defaultStem, OutputLocations.RiderNaming? naming)
        => _outputLocations.ResolvePatchModFolder(patchName, into, defaultStem, naming);
    internal string? RemoveOrNameRiderResidue(OutputLocations.RiderFolder folder) => OutputLocations.RemoveOrNameRiderResidue(folder);
    internal OutputLocations.RiderFolder ResolveCompiledScriptFolder(string? patchName, string? into) => _outputLocations.ResolveCompiledScriptFolder(patchName, into);
    internal OutputLocations.RiderFolder ResolveExplicitScriptFolder(string outputDir, out string? deployWarning)
        => _outputLocations.ResolveExplicitScriptFolder(outputDir, out deployWarning);
    internal OutputLocations.RiderFolder ResolveDecompiledSourceFolder(string? patchName, string? into) => _outputLocations.ResolveDecompiledSourceFolder(patchName, into);
    public SeqOutcome WriteSeq(string plugin, string? patchName, string? into, string? outputDir = null) => _outputLocations.WriteSeq(plugin, patchName, into, outputDir);

    internal OutputLocations OutputArea => _outputLocations;   // the output area instance, for tests and probes

    /// <summary>The auto-spill results directory: <c>results</c> beside houseCARL.user.json.</summary>
    internal string ResultsDir { get; }

    /// <summary>The records render bounds in force on this service; production keeps the default, a test lowers its own world's.</summary>
    internal RenderBounds Bounds { get; set; } = RenderBounds.Default;

    /// <summary>What this service's reads cost, carried by every resolver it builds, or its prebuilt resolver's own; only the cost tests read it.</summary>
    internal CostCounters Counters { get; private set; } = new();

    // The reads area's tool-facing surface; the bodies are in RecordReads.cs, RecordPoles.cs, RecordWalk.cs, RecordQuery.cs and TreeFold.cs.
    internal ReadOutcome ResolveReadOn(CrossQueryOutcome q, FormKey fk, string? plugin, IReadOnlyList<string>? fields,
                                       bool conflictTree, int depth = 1, bool resolveNames = false,
                                       RecordReads.LinkMemo? linkMemo = null,
                                       string? containerHint = ReadEngine.DepthExpandHint,
                                       IReadOnlyList<(int Depth, string[]? Tail)>? depths = null,
                                       LoadOrderResolver.OverlaySession? session = null,
                                       IMajorRecordGetter? prefetched = null,
                                       IReadOnlyCollection<string>? countFields = null,
                                       Func<IMajorRecordGetter, FormKey, IMajorRecordGetter?>? heldParent = null,
                                       int? lineBudget = null)
        => _reads.ResolveReadOn(q, fk, plugin, fields, conflictTree, depth, resolveNames, linkMemo, containerHint, depths, session, prefetched, countFields, heldParent, lineBudget);
    internal RecordSummary ResolveSummaryOn(CrossQueryOutcome q, FormKey fk) => _reads.ResolveSummaryOn(q, fk);
    internal (PlannedFields? Plan, string? Refusal) PlanFields(IReadOnlyList<string> paths, IReadOnlyList<string>? typeTokens) => _reads.PlanFields(paths, typeTokens);
    internal IReadOnlyList<RecordSummary>? FillSummaries(CrossQueryOutcome q, CancellationToken ct) => _reads.FillSummaries(q, ct);
    public IReadOnlyList<ReadOutcome> ResolveBatch(IReadOnlyList<string> formids, IReadOnlyList<string>? fields, bool conflictTree, int depth = 1,
                                                   bool resolveNames = false, string? plugin = null,
                                                   string? containerHint = ReadEngine.DepthExpandHint,
                                                   IReadOnlyList<(int Depth, string[]? Tail)>? depths = null,
                                                   CancellationToken ct = default,
                                                   IReadOnlyCollection<string>? countFields = null)
        => _reads.ResolveBatch(formids, fields, conflictTree, depth, resolveNames, plugin, containerHint, depths, ct, countFields);
    public IReadOnlyList<ReadOutcome> ResolveBatch(IReadOnlyList<string> formids, IReadOnlyList<string>? fields, bool conflictTree, int depth,
                                                   bool resolveNames, string? plugin, ArtifactDemand? artifactDemand,
                                                   out string? artifactRefusal, out OrderStamp? refusalEpoch,
                                                   string? containerHint = ReadEngine.DepthExpandHint,
                                                   IReadOnlyList<(int Depth, string[]? Tail)>? depths = null,
                                                   CancellationToken ct = default,
                                                   IReadOnlyCollection<string>? countFields = null,
                                                   bool summary = false,
                                                   int? lineBudget = null)
        => _reads.ResolveBatch(formids, fields, conflictTree, depth, resolveNames, plugin, artifactDemand, out artifactRefusal, out refusalEpoch,
                               containerHint, depths, ct, countFields, summary, lineBudget);
    internal IReadOnlyList<ReadOutcome> ResolveBatchFromPole(
        IReadOnlyList<string> formids, string plugin, string? mod,
        IReadOnlyList<string>? fields, int depth, bool resolveNames,
        ArtifactDemand? artifactDemand,
        out RecordReads.PoleInfo? pole, out string? refusal, out OrderStamp? refusalEpoch,
        string? containerHint = ReadEngine.DepthExpandHint,
        IReadOnlyList<(int Depth, string[]? Tail)>? depths = null,
        CancellationToken ct = default,
        IReadOnlyCollection<string>? countFields = null,
        bool summary = false,
        int? lineBudget = null)
        => _reads.ResolveBatchFromPole(formids, plugin, mod, fields, depth, resolveNames, artifactDemand, out pole, out refusal, out refusalEpoch,
                                       containerHint, depths, ct, countFields, summary, lineBudget);
    internal RecordReads.PoleInfo? ProbeSourceArm(string plugin, string? mod, out string? error) => _reads.ProbeSourceArm(plugin, mod, out error);
    internal IReadOnlyList<RecordReads.DeltaRow> DeltaBatch(
        IReadOnlyList<string> formids, RecordReads.PoleSpec subject, RecordReads.PoleSpec reference, IReadOnlyList<string>? fields,
        ArtifactDemand? demand,
        out string? subjectArm, out string? referenceArm, out bool epochCoversAll,
        out string? refusal, out OrderStamp? epoch, ComparisonMeter meter, SkyPatcherOverlay.WarningSink? overlayWarnings = null)
        => _reads.DeltaBatch(formids, subject, reference, fields, demand, out subjectArm, out referenceArm, out epochCoversAll,
                             out refusal, out epoch, meter, overlayWarnings);
    public IReadOnlyList<ReadOutcome> OverlayPostBatch(
        IReadOnlyList<string> formids, IReadOnlyList<string>? fields, int depth, bool resolveNames,
        ArtifactDemand? demand, out string? refusal, out OrderStamp? refusalEpoch, out OrderStamp? epoch,
        string? containerHint = ReadEngine.DepthExpandHint,
        IReadOnlyList<(int Depth, string[]? Tail)>? depths = null,
        CancellationToken ct = default,
        SkyPatcherDraft.Plan? draft = null,
        SkyPatcherOverlay.WarningSink? overlayWarnings = null,
        bool summary = false,
        int? lineBudget = null)
        => _reads.OverlayPostBatch(formids, fields, depth, resolveNames, demand, out refusal, out refusalEpoch, out epoch,
                                   containerHint, depths, ct, draft, overlayWarnings, summary, lineBudget);
    internal IReadOnlyList<RecordReads.TreeRow> TreeBatch(
        IReadOnlyList<string> formids, RecordReads.PoleSpec reference, IReadOnlyList<string>? fields,
        ArtifactDemand? demand,
        out string? referenceArm, out bool epochCoversAll, out string? refusal, out OrderStamp? epoch,
        ComparisonMeter meter, SkyPatcherOverlay.WarningSink? overlayWarnings = null)
        => _reads.TreeBatch(formids, reference, fields, demand, out referenceArm, out epochCoversAll, out refusal, out epoch, meter, overlayWarnings);
    internal IReadOnlyList<RecordReads.WalkSeedResult> WalkForwardBatch(
        IReadOnlyList<string> seeds, IReadOnlyList<string>? seedPaths, IReadOnlyList<string>? follow,
        int depth, int maxNodes, IReadOnlyList<(string Match, bool Refuse)> exclusions,
        ArtifactDemand? demand, out string? refusal, out OrderStamp? epoch, CancellationToken ct = default,
        bool wantCycles = false, IReadOnlySet<string>? through = null, IDictionary<FormKey, string>? leftOut = null)
        => _reads.WalkForwardBatch(seeds, seedPaths, follow, depth, maxNodes, exclusions, demand, out refusal, out epoch, ct, wantCycles, through, leftOut);
    internal IReadOnlyList<RecordReads.InfoOrderRow> InfoOrderBatch(IReadOnlyList<string> formids, ArtifactDemand? demand,
                                                                   out string? refusal, out OrderStamp? epoch,
                                                                   RecordReads.PoleInfo? foldArm = null, RecordReads.FoldFacts? foldFacts = null,
                                                                   CancellationToken ct = default)
        => _reads.InfoOrderBatch(formids, demand, out refusal, out epoch, foldArm, foldFacts, ct);
    public CrossQueryOutcome CrossQuery(IReadOnlyList<string>? typeSet, IReadOnlyList<FormKey>? references, string? editoridContains,
                                        bool conflictsOnly, IReadOnlyList<string>? plugins, IReadOnlyList<string>? where, int limit,
                                        bool definedIn = false, string? groupBy = null, int offset = 0, string? whereSource = null,
                                        IReadOnlyList<ArtifactDemand>? artifactDemands = null,
                                        IReadOnlyList<FormKey>? formidSet = null,
                                        LoadOrderResolver.IndexView? pinnedView = null,
                                        IReadOnlyList<FormKey>? referencesNone = null,
                                        CancellationToken ct = default)
        => _reads.CrossQuery(typeSet, references, editoridContains, conflictsOnly, plugins, where, limit, definedIn, groupBy, offset, whereSource,
                             artifactDemands, formidSet, pinnedView, referencesNone, ct);
    internal CrossQueryOutcome OffOrderQuery(RecordReads.PoleInfo pole, IReadOnlyList<string>? typeSet,
        IReadOnlyList<FormKey>? references, string? editoridContains, IReadOnlyList<string>? scopePlugins,
        bool definedIn, IReadOnlyList<string>? where, int limit, string? groupBy, int offset,
        IReadOnlyList<FormKey>? formidSet, IReadOnlyList<ArtifactDemand>? artifactDemands,
        LoadOrderResolver.IndexView? pinnedView = null,
        IReadOnlyList<FormKey>? referencesNone = null,
        CancellationToken ct = default)
        => _reads.OffOrderQuery(pole, typeSet, references, editoridContains, scopePlugins, definedIn, where, limit, groupBy, offset,
                                formidSet, artifactDemands, pinnedView, referencesNone, ct);
    public EffectChainResult ResolveEffectChain(FormKey mgef, IReadOnlyList<string>? typesNarrow, int limit)
        => _reads.ResolveEffectChains(new[] { mgef }, typesNarrow, limit)[0];
    public IReadOnlyList<EffectChainResult> ResolveEffectChains(IReadOnlyList<FormKey> mgefs, IReadOnlyList<string>? typesNarrow, int limit,
                                                                CancellationToken ct = default)
        => _reads.ResolveEffectChains(mgefs, typesNarrow, limit, ct);

    internal RecordReads ReadArea => _reads;   // the reads area instance, for tests that set its seams

    // The checks area's tool-facing surface; the bodies are in RecordChecks.cs.
    public DialogueValidationReport ValidateDialogue(FormKey fk) => _checks.ValidateDialogue(fk);
    internal DialogueCheckResult CheckDialogue(IReadOnlyList<string>? seeds, int limit, bool countsOnly = false, RecordReads.PoleInfo? foldArm = null)
        => _checks.CheckDialogue(seeds, limit, countsOnly, foldArm);
    public ErrorCheckResult CheckErrors(IReadOnlyList<string>? plugins, int limit,
                                        IReadOnlyList<string>? formids = null, string? editoridContains = null,
                                        IReadOnlyList<string>? types = null, IReadOnlyList<string>? findings = null,
                                        bool countsOnly = false, IReadOnlyList<string>? exclude = null,
                                        SweepOffOrderMemo? offOrderMemo = null)
        => _checks.CheckErrors(plugins, limit, formids, editoridContains, types, findings, countsOnly, exclude, offOrderMemo);
    public ScriptCheckResult ValidateScripts(IReadOnlyList<string>? plugins, int limit,
                                             IReadOnlyList<string>? formids = null, string? editoridContains = null,
                                             IReadOnlyList<string>? types = null, string? propertyContains = null,
                                             IReadOnlyList<string>? findings = null, bool countsOnly = false,
                                             IReadOnlyList<string>? exclude = null, SweepOffOrderMemo? offOrderMemo = null)
        => _checks.ValidateScripts(plugins, limit, formids, editoridContains, types, propertyContains, findings, countsOnly, exclude, offOrderMemo);
    public FaceGenCheckResult CheckFaceGen(IReadOnlyList<string>? plugins, int limit,
                                           IReadOnlyList<string>? formids = null, string? editoridContains = null,
                                           IReadOnlyList<string>? types = null, IReadOnlyList<string>? findings = null,
                                           bool countsOnly = false, IReadOnlyList<string>? exclude = null,
                                           SweepOffOrderMemo? offOrderMemo = null)
        => _checks.CheckFaceGen(plugins, limit, formids, editoridContains, types, findings, countsOnly, exclude, offOrderMemo);
    internal string? SweepScopeError(IReadOnlyList<string>? formids, string? editoridContains, IReadOnlyList<string>? types)
        => _checks.SweepScopeError(formids, editoridContains, types);

    internal RecordChecks CheckArea => _checks;   // the checks area instance, for tests that set its seams

    // The writes area's tool-facing surface; the bodies are in RecordWrites.cs, RecordCopy.cs, RecordCreates.cs, RecordReshape.cs, RecordLightFlag.cs and WriteMappers.cs.
    public WritePatchBuilder.PatchOutcome ApplyEdits(IReadOnlyList<BulkOp> ops, string? patchName, string? into,
        bool fullReadback = false, string? target = null, bool inPlace = false, bool acknowledge = false,
        bool dryRun = false, IReadOnlyList<string?>? fromRecords = null, IReadOnlyList<string?>? opOrigins = null)
        => _writes.ApplyEdits(ops, patchName, into, fullReadback, target, inPlace, acknowledge, dryRun, fromRecords, opOrigins);
    public WritePatchBuilder.RemovalOutcome RemoveRecords(IReadOnlyList<string> formids, string? patch,
        string? target = null, bool inPlace = false, bool acknowledge = false)
        => _writes.RemoveRecords(formids, patch, target, inPlace, acknowledge);
    public WritePatchBuilder.ForwardOutcome ForwardRecords(IReadOnlyList<string> formids, string fromPlugin, string? patchName, string? into,
        bool fullReadback = false, string? target = null, bool inPlace = false, bool acknowledge = false,
        bool dryRun = false)
        => _writes.ForwardRecords(formids, fromPlugin, patchName, into, fullReadback, target, inPlace, acknowledge, dryRun);
    public WritePatchBuilder.CreateOutcome CreateRecordsBatch(IReadOnlyList<CreateOp> records, string? patchName, string? into, bool fullReadback = false,
        string? target = null, bool inPlace = false, bool acknowledge = false, bool replace = false)
        => _writes.CreateRecordsBatch(records, patchName, into, fullReadback, target, inPlace, acknowledge, replace);
    public WritePatchBuilder.CreatePluginOutcome CreatePlugin(string pluginName, bool esl = false, string? author = null, string? description = null)
        => _writes.CreatePlugin(pluginName, esl, author, description);
    public LightFlag.SetOutcome SetLightFlag(string source, bool light) => _writes.SetLightFlag(source, light);
    internal ClosureCopyOutcome CopyClosure(
        FormKey sourceKey, IReadOnlyList<string> sourcePoles,
        IReadOnlyList<string> seedPaths, IReadOnlyList<WalkExclusion> exclusions,
        FormKey? targetKey, string? newEditorid,
        string? patchName, string? into)
        => _writes.CopyClosure(sourceKey, sourcePoles, seedPaths, exclusions, targetKey, newEditorid, patchName, into);

    internal RecordWrites WriteArea => _writes;   // the writes area instance, for tests that reach its seams
    internal bool GateHeldByThisThread => Monitor.IsEntered(_gate);   // for a test seam that must know whether it runs inside the hold

    internal int AbsenceExplanations;   // how many answers the explainer has worked out (each reads a profile, the call's kept one or fresh), for the cost tests
    internal int ServingCopyReResolves;   // how many times a moved serving copy re-resolved the order, for the tests

    /// <summary>MO2's mods root as this service currently has it, or null when it has none yet; taken under the gate.</summary>
    internal string? ModsRootOrNull
    {
        get
        {
            lock (_gate)
            {
                // Instance mode derives the roots lazily, and an instance that will not resolve is not this caller's
                // problem; a refused explicit root is the one thing not swallowed, so the call says so rather than degrade.
                try { EnsurePathsDerived(); } catch (Exception ex) when (ex is not ExplicitRootRefusedException) { }
                var modsDir = CallBuildLocked().Roots.ModsDir;
                return string.IsNullOrWhiteSpace(modsDir) ? null : modsDir;
            }
        }
    }

    /// <summary>The build a head read answers from: the call's inside a call, else the service's with no profile read,
    /// so the caller reads the composition fresh. Caller holds <see cref="_gate"/>.</summary>
    CallContext.CallBuild CallBuildLocked() => HeldBuildLocked()?.Build ?? new(RootsLocked(), _resolver, null, _profileName);

    /// <summary>The injected answer to "why is this plugin filename not in the active order?": the roots and the profile
    /// are the call's (read fresh outside a call or when it kept none) and cached per captured view, and the count of those
    /// answers is <see cref="AbsenceExplanations"/>, which <c>AbsentMasterLinkTests</c> and <c>ComparisonBatchReadTests</c>
    /// hold the pinned view's per-plugin cache to. Returns null when nothing can be said, and the refusal falls back to a did-you-mean.</summary>
    string? ExplainPluginAbsence(string name)
    {
        // Take the roots together under the gate so the four cannot be read across a mid-switch reassignment.
        CallContext.CallBuild build;
        lock (_gate) build = CallBuildLocked();
        var roots = build.Roots;
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(roots.ProfileDir)) return null;
        var fn = Path.GetFileName(name.Trim());
        if (fn.Length == 0) return null;
        Interlocked.Increment(ref AbsenceExplanations);
        Mo2Composition comp;
        try { comp = build.Composition ?? Mo2LoadOrder.ReadComposition(roots.ProfileDir); }
        catch { return null; }                       // unreadable profile → say nothing rather than guess

        bool ticked = comp.ActivePluginNames.Contains(fn);
        bool unticked = comp.InactivePluginNames.Any(x => x.Equals(fn, StringComparison.OrdinalIgnoreCase));

        // The headline case: MO2's left pane says yes, its right pane says no.
        if (unticked)
            return $"'{fn}' IS installed, but it is UNTICKED in plugins.txt (MO2's right pane), so the game does not " +
                   "load it and houseCARL does not read it. Tick it in MO2 and re-sort — or, to read the file as-is " +
                   "without loading it, use " + ToolNames.Records + $" with source=\"{fn}\" and something to select — " +
                   "types=[…] to scan the file, or formids=[…] for named records (source= names the version to read, " +
                   "it is not a selection). It resolves a plugin wherever it lives, in the order or on disk, and the " +
                   "response states which arm answered.";

        // Ticked but absent from the index: the file itself couldn't be resolved. Locate it to say which.
        PluginFileHit[] hits;
        try { hits = Mo2LoadOrder.LocatePlugin(comp, roots.ModsDir, roots.DataDir, roots.OverwriteDir, fn).ToArray(); }
        catch { hits = Array.Empty<PluginFileHit>(); }

        if (ticked)
            // Ticked and provided by an enabled layer yet not indexed — nothing honest left to say, so say nothing.
            return hits.Any(h => h.Enabled) ? null
                : Volatile.Read(ref _order) is { UnreadableMods.Count: > 0 } unread
                ? $"'{fn}' is ticked in plugins.txt, but no enabled mod houseCARL could open, the overwrite folder, or the " +
                  $"game Data folder provides the file; {unread.UnreadableMods.Count} enabled mod folder(s) could not be opened " +
                  $"({unread.UnreadableModsNamed}), and it may be in one of them. Make them readable and run this again."
                : $"'{fn}' is ticked in plugins.txt, but no enabled mod, the overwrite folder, or the game Data folder " +
                  "provides the file — the profile is stale (trigger an MO2 refresh / re-sort so it rewrites the profile files).";

        if (hits.Length == 0) return null;           // nothing on disk by that name → a typo; let the suggester answer

        // On disk but the profile never mentions it: the remedy turns on which layer holds it, read from the mod list.
        var pick = hits.FirstOrDefault(h => !h.Enabled) ?? hits[0];
        var folder = Path.GetFileName(Path.GetDirectoryName(pick.Path) ?? "") ?? "";
        var remedy =
            pick.Enabled                                                              ? "Refresh MO2 so it registers the plugin, then tick it and sort"
            : comp.DisabledMods.Any(m => m.Equals(folder, StringComparison.OrdinalIgnoreCase))
                                                                                      ? "Switch that mod on in MO2, then tick the plugin and sort"
                                                                                      : "MO2 has not registered that folder yet — refresh MO2, then tick the plugin and sort";
        return $"'{fn}' is on disk in {pick.Where}, but MO2's load order does not list it, so it is not active. " +
               $"{remedy} — or read the file as-is with {ToolNames.Records} source=\"{fn}\" types=[…] " +
               "(source= names the version to read; the read still needs a selection).";
    }

    /// <summary>Build the asset resolver from the current roots: the active BSAs and the enabled-mod priority list, off the
    /// profile read the order was built from, else one static profile read. Caller holds <see cref="_gate"/>.</summary>
    AssetResolver BuildAssetResolverLocked()
    {
        var (comp, discovery) = _profileRead ?? ReadProfileLocked();
        // Explicit mode has no ModOrganizer.ini, so MO2's default skip lists apply.
        var (skip, skipWarnings) = _instanceDir is null
            ? (Mo2SkipRules.Default, Array.Empty<string>())
            : Mo2Instance.ReadSkipRules(_instanceDir);
        _assetWarnings = discovery.Warnings.Concat(skipWarnings).ToList();
        _activeArchives = discovery.Archives;   // kept alongside the resolver: archive filename → owning plugin (native-pairing provenance)
        _enabledModsAtBuild = comp.EnabledMods; // same build: the mod set behind this resolver (native-pairing loader scan)
        _assetBuildStamps = _profileStamps;     // the baseline of the read taken; unset (no match) when there was none
        return AssetResolver.Build(_overwriteDir, _modsDir, _dataDir, comp.EnabledMods, discovery.Archives, skip);
    }

    /// <summary>A profile read with no order behind it, for a call whose first read is a file read. Caller holds <see cref="_gate"/>.</summary>
    (Mo2Composition, ArchiveDiscoveryResult) ReadProfileLocked()
    {
        var comp = Mo2LoadOrder.ReadComposition(_profileDir);                       // EnabledMods (priority) — cheap text parse
        return (comp, ArchiveDiscovery.Discover(comp, GameIni.For(_profileDir), _modsDir, _dataDir, _overwriteDir));
    }

    /// <summary>Every asset lane's warnings: the build's own, plus the kept-build sentence when a profile change could not be re-read. Caller holds <see cref="_gate"/>.</summary>
    IReadOnlyList<string> AssetWarningsLocked(IReadOnlyList<string> build)
    {
        if (_profileHeld is null) return build;
        var said = new List<string>(build.Count + 1) { ProfileHeldNote(_profileHeld) };
        said.AddRange(build);
        return said;
    }

    /// <summary>The sentence an answer served off a kept build carries.</summary>
    static string ProfileHeldNote(ProfileUnreadableException held) =>
        $"the load order changed on disk and could not be re-read — '{Path.GetFileName(held.ProfilePath)}' is held " +
        "open by another process (MO2 holds these while it re-sorts), so this answer is off the build from BEFORE " +
        "that change. houseCARL re-reads on the next call; run this again once the file is free.";

    /// <summary>Drop the asset resolver so the next asset query rebuilds it — the active mod/archive SET changed. Caller holds <see cref="_gate"/>.</summary>
    void InvalidateAssetResolver() { _assetResolver?.Dispose(); _assetResolver = null; }

    /// <summary>Publish a profile read as the order's baseline; an asset build taken from any other read drops. Caller holds <see cref="_gate"/>.</summary>
    void PublishProfileReadLocked(Mo2OrderResult order, ArchiveDiscoveryResult discovery, FileStamp[] stamps)
    {
        if (!_assetBuildStamps.AsSpan().SequenceEqual(stamps)) InvalidateAssetResolver();
        _profileRead = (order.Composition, discovery);
        _profileStamps = stamps;
    }

    /// <summary>The Papyrus source folders this modlist ships, in MO2's own VFS precedence off <see cref="AssetResolver.LooseRoots"/>; best-effort, and a read that threw sets <c>Failed</c>.</summary>
    public (IReadOnlyList<PapyrusSourceRoot> Roots, string? GameDataSources, string? Warning, bool Failed) PapyrusSourceImportDirs()
    {
        IReadOnlyList<(string Name, string Dir)> roots;
        string dataDir;
        try { lock (_gate) { roots = Assets.LooseRoots; dataDir = CallBuildLocked().Roots.DataDir; } }
        catch (Exception ex)
        {
            // Says what failed and what it costs, and nothing about vanilla — this method cannot check the vanilla sources.
            return (Array.Empty<PapyrusSourceRoot>(), null,
                    "modlist scan: could not read the MO2 modlist to discover Papyrus source folders " +
                    $"({ex.Message}) — none of your installed mods' source folders are on the import path for this compile.",
                    true);
        }
        // The game's own Data root is split out here, where the data dir is known: a compiler-relative check would miss a Stock Game setup.
        try
        {
            var (mods, gameData) = PapyrusSourceRoots.SplitGameData(PapyrusSourceRoots.Discover(roots), dataDir);
            return (mods, gameData, null, false);
        }
        catch (Exception ex)
        {
            return (Array.Empty<PapyrusSourceRoot>(), null,
                    $"modlist scan: scanning the modlist for Papyrus source folders failed ({ex.Message}) — " +
                    "pass the dependency source folders via import_dirs=/import_set= for this compile.",
                    true);
        }
    }

    // ---- decompiler class hierarchy (lazy, cached for process lifetime) ----------------------------------------

    Dictionary<string, string>? _classParents;
    string? _classParentsNote;
    bool _classParentsToppedUp;
    string? _classParentsTopUpMissing;
    int _classParentsGen;                                        // bumped by every invalidate; a scan publishes only if it still matches
    readonly object _classParentsLock = new();

    /// <summary>Test seam: invoked in <see cref="ClassParentsForDecompile"/> after the gate is released and before the cache lock is taken; null in the product.</summary>
    internal Action? BeforeClassParentsPublishForGuard;

    /// <summary>Drop the cached hierarchy whenever <see cref="_modsDir"/> can have changed, since a stale tree's edges could suppress a cast the new order does not justify. Rebuilds lazily.</summary>
    void InvalidateClassParents()
    {
        lock (_classParentsLock)
        {
            _classParents = null; _classParentsNote = null;
            _classParentsToppedUp = false; _classParentsTopUpMissing = null;
            _classParentsGen++;
        }
    }

    /// <summary>The decompiler's child-to-parent class map: the cached vanilla baseline beside the exe, plus loose .psc headers across the MO2 mods tree. The top-up is RETRIED every call until it runs, so a baseline-only map is never cached as complete, and both degraded modes come back named with their cause. A published map is never mutated. Lock order is _gate then _classParentsLock.</summary>
    public ClassParents ClassParentsForDecompile()
    {
        bool configured;
        string? deriveError = null;
        string modsDir;
        int gen;
        lock (_gate)
        {
            configured = _configured;
            // Not fatal here, but the reason is carried out: it is why the top-up below cannot run. A refused explicit
            // root is fatal, so the decompile note cannot blame an MO2 instance explicit-paths mode does not have.
            if (configured)
                try { EnsurePathsDerived(); }
                catch (Exception ex) when (ex is not ExplicitRootRefusedException) { deriveError = ex.Message; }
            modsDir = _modsDir;
            lock (_classParentsLock) gen = _classParentsGen;     // taken with modsDir: every write of _modsDir invalidates under the gate
        }
        BeforeClassParentsPublishForGuard?.Invoke();             // test seam; null in the product
        lock (_classParentsLock)
        {
            if (_classParents is null)
            {
                var (edges, note) = HousecarlCore.PapyrusClassParents.LoadBaseline(
                    Path.Combine(AppContext.BaseDirectory, "vanilla-class-parents.json"));
                _classParents = edges;
                _classParentsNote = note;
            }
            if (!_classParentsToppedUp)
            {
                string? missing =
                    // An invalidate since the snapshot: configured, deriveError and modsDir may all be stale, so nothing is scanned or published.
                    gen != _classParentsGen ? "the MO2 instance changed during this call; decompile again to read the new mods folder"
                    : !configured ? "no MO2 instance is configured"
                    : deriveError is not null ? $"the MO2 instance does not resolve ({deriveError})"
                    : string.IsNullOrEmpty(modsDir) ? "the instance has no mods folder"
                    : !Directory.Exists(modsDir) ? $"the mods folder '{modsDir}' does not exist"
                    : null;
                if (missing is null)
                {
                    // Publish-once: the walk fills a COPY, so a concurrent reader never sees a map being written.
                    var topped = new Dictionary<string, string>(_classParents, StringComparer.OrdinalIgnoreCase);
                    var scan = HousecarlCore.PapyrusClassParents.AddFromPscHeaders(topped, new[] { modsDir });
                    if (scan.RootsUnreadable > 0)
                        // Nothing was read from the tree: the copy is dropped and the walk is retried next call.
                        missing = $"the mods folder '{modsDir}' could not be listed";
                    else
                    {
                        _classParents = topped;
                        _classParentsToppedUp = true;
                        if (scan.FilesFailed > 0)
                            missing = $"{scan.FilesFailed} of {scan.FilesSeen} .psc file(s) under '{modsDir}' could not be read";
                    }
                }
                _classParentsTopUpMissing = missing;
            }
            return new ClassParents(_classParents, _classParentsNote, _classParentsTopUpMissing);
        }
    }

    /// <summary>Diagnostic snapshot for housecarl_load_order_status: the profile read the call's order was built from (read fresh only when none was kept) plus the resolver's count, warnings and staleness flag. Forces the lazy build.</summary>
    public LoadOrderStatusData StatusData()
    {
        // The view and the per-build fields beside it are snapshotted under ONE gate hold, so no status line mixes two builds.
        LoadOrderResolver.IndexView? view = null; IReadOnlyList<string> warnings; bool profileChanged; CallContext.CallBuild build; string? instanceDir;
        ModsFolderUnreadableException? unread = null;
        lock (_gate)
        {
            // Status answers off the order as far as it read, so the modder sees why every other call refuses.
            try { view = Resolver.Capture(); }                     // force build/refresh; one build for count + exclusions
            catch (ModsFolderUnreadableException ex) { unread = ex; }
            warnings = unread?.Order.Warnings ?? _order?.Warnings ?? [];
            profileChanged = unread is null && ProfileFilesChanged();
            build = CallBuildLocked();                             // the call's roots and profile name, captured under the same gate — never re-derived at render
            instanceDir = _instanceDir;                            // the configured MO2 instance folder; null ⇒ explicit-paths / unconfigured mode
        }
        var r = build.Roots;
        var comp = unread?.Order.Composition ?? build.Composition ?? Mo2LoadOrder.ReadComposition(r.ProfileDir);   // the profile read the call's order was built from, else fresh
        return new LoadOrderStatusData(
            comp, warnings, view?.PluginCount ?? unread!.Order.ResolvedCount, _maxPlugins, profileChanged, r.ProfileDir, r.ModsDir, r.DataDir, r.OverwriteDir,
            build.ProfileName, instanceDir, view?.ExcludedPlugins ?? new Dictionary<string, string>(), view?.Epoch, view?.ContainedRecordCount ?? 0,
            unread?.Message);
    }

    /// <summary>Whole-order stats (forces the lazy build). A test seam: the probes warm the lazy index through it. No shipped caller.</summary>
    public (int plugins, int records, int conflicts, int maxDepth, IReadOnlyList<string> loadFailures, string epoch) Stats()
    {
        var view = Resolver.Capture();          // one build for every counter in the line
        return (view.PluginCount, view.RecordCount, view.ConflictCount, view.MaxDepth, view.LoadFailures, view.Epoch);
    }

    /// <summary>One plugin's facts for housecarl_load_order_status' filter= (#376, #1001, #1096), over the composition and roots the verdict captured together: null when the name is not a plugin at all, else every same-named copy on disk with its served standing, and the header read off the served copy.</summary>
    internal PluginFacts? PluginFactsFor(string pluginName, LoadOrderStatusData d)
    {
        var comp = d.Composition;
        // A plugin by the same test the ACTIVE line uses: a mod folder and a typo both have no header to read.
        if (OutputLocations.JudgeTick(comp, pluginName) == OutputLocations.TickStanding.Unregistered) return null;

        var hits = Mo2LoadOrder.LocatePlugin(comp, d.ModsDir, d.DataDir, d.OverwriteDir, pluginName);
        var copies = hits.Select(h => new PluginCopy(h.Path, h.Where, OutputLocations.JudgeServed(comp, hits, h.Path).Served, SizeOf(h.Path))).ToList();
        // No copy serves the name: a lone copy still has a header to read, and several leave none established.
        var from = copies.FirstOrDefault(c => c.Served == OutputLocations.ServedStanding.Serves) ?? (copies.Count == 1 ? copies[0] : null);
        string? indexed;
        lock (_gate) indexed = (HeldPinLocked()?.Pin!.View ?? _resolver?.Capture())?.PluginPath(pluginName);
        var roots = new Mo2Roots(ProfileDir: d.ProfileDir, DataDir: d.DataDir, ModsDir: d.ModsDir, OverwriteDir: d.OverwriteDir);   // the roots the locate searched
        var moved = indexed is null || roots.ProfileDir.Length == 0 ? null : ServingCopyMoved(pluginName, indexed, comp, roots, hits);
        return new PluginFacts(copies, from, from is null ? null : PluginFile.ReadHeader(from.Path), moved)
            { Unopened = copies.Count == 0 ? Mo2LoadOrder.UnopenedModFolders(comp, d.ModsDir) : [] };

        static long? SizeOf(string path) { try { return new FileInfo(path).Length; } catch { return null; } }
    }

    ServingCopyMove? ILoadOrderHost.ServingCopyMoved(IEnumerable<(string Plugin, string? IndexedPath)> plugins, bool live)
    {
        CallContext.CallBuild build;
        lock (_gate) build = live ? new(RootsLocked(), _resolver, null, _profileName) : CallBuildLocked();   // live: the live roots, the profile read fresh
        var roots = build.Roots;
        if (roots.ProfileDir.Length == 0) return null;          // an order handed in, not read from a profile: no MO2 copy to compare
        var comp = build.Composition ?? Mo2LoadOrder.ReadComposition(roots.ProfileDir);   // the call's profile read, else parsed once for every plugin checked
        return plugins.Where(p => p.IndexedPath is not null)
                      .Select(p => ServingCopyMoved(p.Plugin, p.IndexedPath!, comp, roots, null)).FirstOrDefault(m => m is not null);
    }

    /// <summary>The live serving-copy check (#1196): null when the first enabled copy, judged by JudgeServed, is
    /// <paramref name="indexedPath"/>, else the order is re-resolved through the profile-change path, deferred while
    /// another thread writes, put off to the next call on a write's own thread once it took its view, and skipped when the
    /// index already holds the live copy. <paramref name="hits"/> is a full locate the caller already ran.</summary>
    ServingCopyMove? ServingCopyMoved(string plugin, string indexedPath, Mo2Composition comp, Mo2Roots roots, IReadOnlyList<PluginFileHit>? hits)
    {
        IReadOnlyList<PluginFileHit> located = hits
            ?? (Mo2LoadOrder.ServingCopy(comp, roots.ModsDir, roots.DataDir, roots.OverwriteDir, plugin) is { } s ? [s] : []);
        bool Serves(string? path) => path is not null && OutputLocations.JudgeServed(comp, located, path).Served == OutputLocations.ServedStanding.Serves;
        if (Serves(indexedPath)) return null;
        var live = located.FirstOrDefault(h => h.Enabled);
        string? current;
        lock (_gate) current = _resolver?.Capture().PluginPath(plugin);
        string? why = null;                                       // the index already holds the live copy: only this call's view is old
        if (current is null ? live is not null : !Serves(current))
            lock (_gate)
            {
                why = "another write is running; run this again once it finishes";
                if (WriteViewHeldLocked(CallContext.Open))
                {
                    _reResolvePending = true;                             // the next call's profile check re-reads the order
                    why = "it is re-read at the start of the next call; run this again";
                }
                else if (Monitor.TryEnter(_writeGate))
                    try
                    {
                        var before = _resolvedPaths;
                        why = ReResolve(RootsLocked()) ? null : _profileHeld is not null
                            ? "MO2 is holding its profile files; run this again once MO2 has saved them"
                            : "the profile's load order read back empty; run this again once MO2 has rewritten loadorder.txt";
                        if (!ReferenceEquals(before, _resolvedPaths)) Interlocked.Increment(ref ServingCopyReResolves);   // a rebuild was published
                    }
                    finally { Monitor.Exit(_writeGate); }
            }
        hits ??= Mo2LoadOrder.LocatePlugin(comp, roots.ModsDir, roots.DataDir, roots.OverwriteDir, plugin);   // the refuse path only: label the index's copy
        var had = hits.FirstOrDefault(h => PluginPaths.SamePluginFile(h.Path, indexedPath))?.Where ?? ServingCopyMove.FolderOf(indexedPath);
        return new ServingCopyMove(Path.GetFileName(indexedPath), live?.Where, had, why);
    }

    /// <summary>Read MO2's OWN local Nexus update cache — every managed mod's meta.ini Nexus fields — with NO network; only Nexus-linked mods become entries, and a missing mods folder is named.</summary>
    public UpdateCacheData UpdateCache()
    {
        string modsDir, profileDir; string? instanceDir;
        lock (_gate)
        {
            if (!_configured) throw NotConfigured();               // fresh install → the tool surfaces the prompt for the MO2 path
            EnsurePathsDerived();                                  // instance mode: derive _modsDir/_profileDir from the ini (throws if unusable)
            modsDir = _modsDir; profileDir = _profileDir; instanceDir = _instanceDir;
        }

        if (string.IsNullOrEmpty(modsDir) || !Directory.Exists(modsDir))
            return new UpdateCacheData(modsDir, instanceDir, Array.Empty<ModUpdateEntry>(), new[] { $"the mods folder is missing: '{modsDir}'" }, 0);

        // Enabled/disabled from the active profile, outside the gate; explicit-paths mode may have no profile.
        var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(profileDir) && Directory.Exists(profileDir))
        {
            var comp = Mo2LoadOrder.ReadComposition(profileDir);
            foreach (var e in comp.EnabledMods) enabled.Add(e);
            foreach (var d in comp.DisabledMods) disabled.Add(d);
        }

        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(modsDir); }
        catch (Exception ex)
        { return new UpdateCacheData(modsDir, instanceDir, Array.Empty<ModUpdateEntry>(), new[] { $"cannot list the mods folder '{modsDir}': {ex.Message}" }, 0); }

        var entries = new List<ModUpdateEntry>();
        int untracked = 0;
        foreach (var dir in dirs)
        {
            var folder = Path.GetFileName(dir);
            var metaPath = LooseListings.OnDisk(dir, "meta.ini");
            if (!File.Exists(metaPath)) { untracked++; continue; }     // separators / hand-installed mods carry no meta.ini
            var meta = Mo2ModMeta.Read(metaPath);
            if (meta is null || meta.ModId == 0) { untracked++; continue; }   // not a Nexus-linked mod → not update-checkable
            bool? state = enabled.Contains(folder) ? true : disabled.Contains(folder) ? false : (bool?)null;
            entries.Add(new ModUpdateEntry(
                folder, state, meta.ModId, meta.Version, meta.NewestVersion, meta.IgnoredVersion, meta.LastNexusUpdate,
                meta.InstalledFileIds));
        }
        entries.Sort((a, b) => string.Compare(a.Folder, b.Folder, StringComparison.OrdinalIgnoreCase));
        return new UpdateCacheData(modsDir, instanceDir, entries, Array.Empty<string>(), untracked);
    }

    /// <summary>Inspect a named profile's composition without switching to it, off the cheap text-only <see cref="Mo2LoadOrder.ReadComposition"/>. Instance mode only; an unmatched name is reported with the available ones.</summary>
    public NamedProfileResult NamedProfileComposition(string? requested)
    {
        string? instanceDir; string profilesRoot;
        lock (_gate)
        {
            if (!_configured) throw NotConfigured();              // fresh install → the tool returns the prompt for the MO2 path
            EnsurePathsDerived();                                 // instance mode: derive the active ProfileDir (cheap ini read; throws if the instance is unusable)
            instanceDir = _instanceDir;
            profilesRoot = instanceDir is null ? "" : (Path.GetDirectoryName(_profileDir.TrimEnd('\\', '/')) ?? "");
        }

        var name = string.IsNullOrWhiteSpace(requested) ? null : requested.Trim();
        if (instanceDir is null)                                  // explicit-paths mode — no profiles root; the tool renders the instance-mode-only message
            return new NamedProfileResult(InstanceMode: false, AvailableProfiles: Array.Empty<string>(), RequestedName: name, ResolvedProfileDir: null, Composition: null, Warnings: Array.Empty<string>());

        var available = ListProfiles(profilesRoot);              // directory listing outside the gate — no lock held over I/O
        if (name is null)                                        // no name → the discovery list only
            return new NamedProfileResult(true, available, null, null, null, Array.Empty<string>());

        var match = available.FirstOrDefault(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
        if (match is null)                                       // named profile not found → report it with the available names, never an empty composition
            return new NamedProfileResult(true, available, name, null, null, Array.Empty<string>());

        var dir = Path.Combine(profilesRoot, match);
        var warnings = new List<string>();                       // read notes (e.g. a missing modlist.txt), so a 0-mod profile is not mistaken for empty
        var comp = Mo2LoadOrder.ReadComposition(dir, warnings);  // cheap text parse of THAT profile's loadorder/modlist/plugins — no index build, no switch
        return new NamedProfileResult(true, available, match, dir, comp, warnings);
    }

    /// <summary>The usable profile names under <paramref name="profilesRoot"/>: one subfolder each, skipping folders with no loadorder.txt, sorted case-insensitively. Never throws.</summary>
    static IReadOnlyList<string> ListProfiles(string profilesRoot)
    {
        if (profilesRoot.Length == 0) return Array.Empty<string>();
        try
        {
            return Directory.EnumerateDirectories(profilesRoot)
                .Where(d => File.Exists(Path.Combine(d, "loadorder.txt")))   // an opened MO2 profile has loadorder.txt — skip stray/never-opened folders
                .Select(d => Path.GetFileName(d.TrimEnd('\\', '/')))
                .Where(n => !string.IsNullOrEmpty(n))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch { return Array.Empty<string>(); }                  // root vanished / access denied — empty, not a thrown status read
    }

    /// <summary>True if any of the three MO2 profile files' stamps differs from the last build's baseline, compared by value. Caller holds <see cref="_gate"/>.</summary>
    bool ProfileFilesChanged()
    {
        if (_profileDir.Length == 0) return false;                 // test seam / not yet derived — nothing to compare against
        for (int i = 0; i < ProfileFileNames.Length; i++)
            if (FileStamp.Of(Path.Combine(_profileDir, ProfileFileNames[i])) != _profileStamps[i]) return true;
        return false;
    }

    /// <summary>The three profile files' stamps in <see cref="ProfileFileNames"/> order — a build's baseline, statted before the read it baselines. Caller holds <see cref="_gate"/>.</summary>
    FileStamp[] StatProfileFiles(string profileDir)
    {
        var s = new FileStamp[ProfileFileNames.Length];
        for (int i = 0; i < ProfileFileNames.Length; i++) s[i] = FileStamp.Of(Path.Combine(profileDir, ProfileFileNames[i]));
        return s;
    }

    /// <summary>Lazy freshness, run on each tool call once the snapshot exists: a profile switch in instance mode, else the active profile's own files. Caller holds <see cref="_gate"/>.</summary>
    void RefreshOnProfileChange()
    {
        Interlocked.Increment(ref Counters.ProfileFreshnessChecks);
        if (RederiveIfIniChanged()) return;                     // instance mode: a profile switch was published, or held for the next call
        if (!_reResolvePending && !ProfileFilesChanged()) { _profileHeld = null; return; }   // matches its baseline again → nothing pending, nothing to say
        ReResolve(new(ProfileDir: _profileDir, DataDir: _dataDir, ModsDir: _modsDir, OverwriteDir: _overwriteDir));
    }

    /// <summary>Instance mode only: when ModOrganizer.ini moved the roots, re-resolve under the new ones and publish them only with that order; true iff it saw a switch. Caller holds the gate.</summary>
    bool RederiveIfIniChanged()
    {
        if (_instanceDir is null) return false;                  // explicit/override mode — no ini to watch
        var ini = Mo2Instance.IniPath(_instanceDir);
        if (!File.Exists(ini)) return false;                     // missing/mid-replace → keep last good, retry next call
        var iniStamp = FileStamp.Of(ini);                         // stat BEFORE the read: an ini write during/after TryResolve is caught next call
        if (iniStamp == _iniStamp) return false;                  // compared by value — a restored-backup ini carries an older mtime and is a change too
        if (!Mo2Instance.TryResolve(_instanceDir, out var p) || p is null) return false;   // mid-write/invalid → keep last good, retry next call
        bool switched = !PathEq(p.ProfileDir, _profileDir) || !PathEq(p.ModsDir, _modsDir) || !PathEq(p.DataDir, _dataDir)
                        || !PathEq(p.OverwriteDir, _overwriteDir);
        if (!switched) { _iniStamp = iniStamp; return false; }   // ini touched but nothing we resolve from changed
        // A new profile's order that is held or empty keeps the old roots, resolver and ini stamp, so the next call retries.
        if (!ReResolve(new(ProfileDir: p.ProfileDir, DataDir: p.DataDir, ModsDir: p.ModsDir, OverwriteDir: p.OverwriteDir))) return true;
        _iniStamp = iniStamp;                                     // advance only once the new roots are published
        _profileDir = p.ProfileDir; _modsDir = p.ModsDir; _dataDir = p.DataDir; _profileName = p.ProfileName; _overwriteDir = p.OverwriteDir;
        System.Threading.Interlocked.Increment(ref _gameRootsGen);   // the game roots moved → the runtime memo re-probes
        InvalidateClassParents();                                // the mods tree may have moved — drop the cached hierarchy with it
        return true;
    }

    /// <summary>The cheap re-read under <paramref name="roots"/>: re-list the winning paths, deep-re-index only when the set or order changed; false when the read was held or empty and nothing moved. Caller holds the gate.</summary>
    bool ReResolve(Mo2Roots roots)
    {
        var profileStamps = StatProfileFiles(roots.ProfileDir);  // stat BEFORE the read: a write during the re-read is caught next call, not missed
        Mo2OrderResult order;
        // A refresh landing in MO2's profile-rewrite window keeps the built snapshot and does not advance the baseline;
        // contract in docs/architecture/load-order-service.md.
        try { order = Mo2LoadOrder.Build(roots.ProfileDir, roots.ModsDir, roots.DataDir, roots.OverwriteDir); }
        catch (ProfileUnreadableException ex) { _profileHeld = ex; return false; }
        _profileHeld = null;                                     // the re-read got through — nothing is pending any more
        _reResolvePending = false;
        var paths = order.OrderedPaths;
        if (_maxPlugins > 0 && paths.Count > _maxPlugins) paths = paths.Take(_maxPlugins).ToList();

        if (paths.Count > 0 && !paths.SequenceEqual(_resolvedPaths, StringComparer.OrdinalIgnoreCase))
        {
            // The set or order genuinely changed: read the language and build FIRST so the old snapshot survives a throw, then dispose and swap.
            var text = ReadInstanceText(roots, order, out var discovery);
            InvalidateAssetResolver();   // the active mod/archive set changed → the asset resolver rebuilds lazily
            GameLanguage.Bind(text);
            if (_resolver is not null)
            {
                // The rebuild carries the explainer too, or a profile change would drop every refusal to the flat not-found.
                var rebuilt = LoadOrderResolver.Build(paths, ExplainPluginAbsence, Counters);
                // The reverse-reference index is derived from plugin bytes, not from this snapshot, so it carries over.
                rebuilt.AdoptReverseIndexFrom(_resolver);
                _resolver.Dispose();
                _resolver = rebuilt;
            }
            _text = text;
            _resolvedPaths = paths;
            _order = order;
            PublishProfileReadLocked(order, discovery, profileStamps);
            return true;
        }
        if (paths.Count > 0)
        {
            // The profile was touched but the resolved order is identical, so no deep re-index; the language is re-read
            // (a refusal throws before anything moves), the asset resolver drops and the baseline advances.
            var text = ReadInstanceText(roots, order, out var discovery);
            InvalidateAssetResolver();
            GameLanguage.Bind(_text = text);
            _order = order;
            PublishProfileReadLocked(order, discovery, profileStamps);
            return true;
        }
        // paths.Count == 0 is almost certainly a transient mid-write read: keep the last good snapshot and do not advance.
        return false;
    }

    /// <summary>Instance mode: on the first build, derive the roots and active profile from ModOrganizer.ini, throwing a message naming what is missing. Explicit mode: check the configured overwrite root. Caller holds the gate.</summary>
    void EnsurePathsDerived()
    {
        if (_instanceDir is null) { CheckExplicitOverwriteRoot(); return; }   // explicit mode — roots configured directly
        if (_profileDir.Length > 0) return;                      // already derived (a prior build / SetInstance); RederiveIfIniChanged owns later updates
        var iniStamp = FileStamp.Of(Mo2Instance.IniPath(_instanceDir)); // stat BEFORE the read: an ini write during/after Resolve is caught next call
        var p = Mo2Instance.Resolve(_instanceDir);               // throws, naming the missing piece, if this is not a usable instance
        _profileDir = p.ProfileDir; _modsDir = p.ModsDir; _dataDir = p.DataDir; _profileName = p.ProfileName; _overwriteDir = p.OverwriteDir;
        _iniStamp = iniStamp;
        InvalidateClassParents();                                // _modsDir just gained a value — a cache built before derivation is baseline-only
    }

    /// <summary>Explicit mode: a configured overwrite root that is not a folder refuses every call that reads the load order, in this sentence everywhere but
    /// <c>nif_set</c> (docs/architecture/load-order-service.md, <i>Configuration modes</i>). Instance mode reads
    /// a missing overwrite folder as empty because MO2 recreates it at every start; houseCARL never creates this one, so
    /// a typo would otherwise read as no overwrite layer at all. Caller holds the gate.</summary>
    void CheckExplicitOverwriteRoot()
    {
        if (_overwriteDir.Length == 0 || Directory.Exists(_overwriteDir)) return;
        throw new ExplicitRootRefusedException(
            $"HouseCarl:OverwriteDir is '{_overwriteDir}', which is not a folder houseCARL can see. Create one there if " +
            "the name is free — houseCARL never creates it — point the setting at a folder that exists, or leave it " +
            "unset to run with no overwrite layer.");
    }

    Mo2Roots ILoadOrderHost.CaptureRoots()
    {
        lock (_gate)
        {
            EnsurePathsDerived();
            var call = HeldBuildLocked();
            if (call?.Pin is null) GameLanguage.Bind(_text);
            return call?.Roots ?? RootsLocked();
        }
    }

    /// <summary>The call's context once it holds a pin, or null outside a call, before its first record read, or inside
    /// the write gate before the write took its view there, where a read is taken as it is outside a call. Caller holds <see cref="_gate"/>.</summary>
    CallContext? HeldPinLocked() => HeldBuildLocked() is { Pin: not null } call ? call : null;

    /// <summary>The call's context once it holds either view, else null as <see cref="HeldPinLocked"/>. Caller holds <see cref="_gate"/>.</summary>
    CallContext? HeldBuildLocked() =>
        CallContext.Open is { Build: not null } call && ServesHeldLocked(call) ? call : null;

    /// <summary>One <c>_gate</c> hold: the configured check, the roots and the built plugin names; throws the unconfigured prompt when there is no instance.</summary>
    internal OutputRoots ConfiguredRoots()
    {
        lock (_gate)
        {
            if (!_configured) throw NotConfigured();
            EnsurePathsDerived();
            if (HeldPinLocked() is { } call) return new OutputRoots(call.Roots, call.Pin!.Resolver.PluginNames);
            // A write rooted in an unopenable mods folder would miss every mod; the order read refuses it with its counts.
            if (Mo2LoadOrder.ModsFolderFailure(_modsDir) is not null) Mo2LoadOrder.Build(_profileDir, _modsDir, _dataDir, _overwriteDir);
            GameLanguage.Bind(_text);
            return new OutputRoots(HeldBuildLocked()?.Roots ?? RootsLocked(), _resolver?.PluginNames);
        }
    }

    OutputRoots ILoadOrderHost.ConfiguredRoots() => ConfiguredRoots();

    /// <summary>The four roots as they stand; caller holds <see cref="_gate"/>.</summary>
    Mo2Roots RootsLocked() => new(ProfileDir: _profileDir, DataDir: _dataDir, ModsDir: _modsDir, OverwriteDir: _overwriteDir);

    static bool PathEq(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether houseCARL has an MO2 location to resolve against.</summary>
    public bool IsConfigured { get { lock (_gate) { return _configured; } } }

    /// <summary>The active profile name; "" when unconfigured. For the status surface.</summary>
    public string ProfileName { get { lock (_gate) { return _profileName; } } }

    /// <summary>The game install directory the load order points at — DataDir's parent — or null; null-safe by contract, so the compile lane's hint falls through to the prompt.</summary>
    public string? GameDirOrNull()
    {
        lock (_gate)
        {
            if (!_configured) return null;
            try { EnsurePathsDerived(); }
            // unusable instance → no hint; the caller's own config check names the real problem. A refused explicit root
            // is not swallowed, so the compiler is not prompted against an install other than the configured one.
            catch (Exception ex) when (ex is not ExplicitRootRefusedException) { return null; }
            return _dataDir.Length > 0 ? Path.GetDirectoryName(_dataDir.TrimEnd('\\', '/')) : null;
        }
    }

    // The runtime memo: a cheap mtime re-validate per call, invalidated by _gameRootsGen; lock order is _runtimeGate then _gate.
    readonly object _runtimeGate = new();
    int _gameRootsGen;
    int _runtimeGen = -1;   // generation the memo was cached at; -1 = never probed
    string? _runtimeExe, _runtimeVersion;
    DateTime _runtimeExeMtime;

    /// <summary>The INSTALLED game runtime version — the SkyrimSE.exe file version the load order runs — or null; candidates are <see cref="CompilerGameDirHints"/>, load-order dir first. Memoized.</summary>
    public string? InstalledGameRuntime()
    {
        lock (_runtimeGate)
        {
            int gen = System.Threading.Volatile.Read(ref _gameRootsGen);
            if (_runtimeGen == gen)                     // cached at the CURRENT roots generation (else: re-probe — the instance moved)
            {
                if (_runtimeExe is null) return null;   // generation-stable miss
                try
                {
                    if (File.Exists(_runtimeExe) && File.GetLastWriteTimeUtc(_runtimeExe) == _runtimeExeMtime)
                        return _runtimeVersion;         // unchanged exe → cached answer
                }
                catch { return _runtimeVersion; }       // stat hiccup → the cached answer beats a re-probe mid-hiccup
            }
            _runtimeGen = gen; _runtimeExe = null; _runtimeVersion = null;
            foreach (var dir in CompilerGameDirHints())
            {
                try
                {
                    var exe = Path.Combine(dir, "SkyrimSE.exe");
                    if (!File.Exists(exe)) continue;
                    var fv = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
                    // FileVersion can carry vendor noise; the numeric parts are the truth. Prefer them when present.
                    string? v = fv.FileMajorPart > 0 || fv.FileMinorPart > 0 || fv.FileBuildPart > 0 || fv.FilePrivatePart > 0
                        ? $"{fv.FileMajorPart}.{fv.FileMinorPart}.{fv.FileBuildPart}.{fv.FilePrivatePart}"
                        : string.IsNullOrWhiteSpace(fv.FileVersion) ? null : fv.FileVersion!.Trim();
                    if (v is null) continue;
                    _runtimeExe = exe; _runtimeExeMtime = File.GetLastWriteTimeUtc(exe); _runtimeVersion = v;
                    return v;
                }
                catch { /* unreadable exe → try the next candidate (best-effort) */ }
            }
            return null;
        }
    }

    string? IAssetHost.InstalledGameRuntime() => InstalledGameRuntime();

    SourceChain? IAssetHost.BuildWalkSources(LoadOrderResolver.IndexView view, LoadOrderResolver.OverlaySession session, Mo2Roots roots,
                                            IReadOnlyList<string> poles, List<IDisposable> overlays, out string? error, string param)
        => _writes.BuildSourceChain(view, session, roots, poles, param, overlays, out error);

    /// <summary>The game dirs to search for the Creation Kit's compiler, in priority order: the load order's own, then the located real Skyrim SE install. De-duplicated, best-effort.</summary>
    public IReadOnlyList<string> CompilerGameDirHints()
    {
        var hints = new List<string>();
        if (GameDirOrNull() is { } loadOrderGameDir) hints.Add(loadOrderGameDir);
        try
        {
            // The bundled GameFinder locator (Steam/GOG/Xbox) via Mutagen: the real Skyrim SE install, wherever MO2 points.
            if (new Mutagen.Bethesda.Installs.GameLocator().TryGetGameDirectory(
                    Mutagen.Bethesda.GameRelease.SkyrimSE, out var dir) && !string.IsNullOrWhiteSpace(dir.Path))
                hints.Add(NormalizeGameDir(dir.Path));
        }
        catch { /* locator / registry hiccup → just the load-order hint; the prompt still names it */ }
        return hints.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The locator returns the game-install ROOT; step up one level if a future build hands back Data itself.</summary>
    static string NormalizeGameDir(string p)
    {
        var t = p.TrimEnd('\\', '/');
        return Path.GetFileName(t).Equals("Data", StringComparison.OrdinalIgnoreCase) ? (Path.GetDirectoryName(t) ?? t) : t;
    }

    /// <summary>Point houseCARL at an MO2 instance folder: validate it, re-point the live service, and persist the choice. Nothing changes or persists on failure.</summary>
    public (Mo2InstancePaths paths, bool persisted, string? persistError, string? persistNote) SetInstance(string instanceDir)
    {
        // The ini baseline is statted BEFORE Resolve reads the instance, the same discipline as every other baseline here.
        var iniStamp = FileStamp.Of(Mo2Instance.IniPath(instanceDir.Trim()));
        var paths = Mo2Instance.Resolve(instanceDir);            // throws if not a usable MO2 instance — the tool renders the reason
        lock (_writeGate)                                        // an instance switch waits for any in-flight write, so one can never tear across instances
        lock (_gate)
        {
            _instanceDir = paths.InstanceDir;
            _dataDir = paths.DataDir; _modsDir = paths.ModsDir; _profileDir = paths.ProfileDir; _profileName = paths.ProfileName;
            _overwriteDir = paths.OverwriteDir;
            _iniStamp = iniStamp;
            _configured = true;
            _resolver?.Dispose(); _resolver = null;              // force a rebuild against the new instance on the next query
            _assetResolver?.Dispose(); _assetResolver = null;    // the asset resolver rebuilds against the new instance too
            _resolvedPaths = Array.Empty<string>();
            _profileStamps = new FileStamp[ProfileFileNames.Length];   // unset — the next build records fresh baselines against the new profile
            _order = null;
            _profileRead = null;                                 // the next order build reads the new profile
            InvalidateClassParents();                            // every sibling cache drops on a switch — the hierarchy too
            System.Threading.Interlocked.Increment(ref _gameRootsGen);   // a new instance may be a different game install — the runtime memo must re-probe rather than adjudicate against the old exe
        }
        var (persisted, persistError, persistNote) = PersistInstanceDir(paths.InstanceDir);
        return (paths, persisted, persistError, persistNote);
    }

    /// <summary>Persist the chosen instance dir through the shared <see cref="UserConfigStore"/> (read-modify-write); a write failure is reported rather than swallowed.</summary>
    (bool ok, string? error, string? note) PersistInstanceDir(string instanceDir)
        => _store.Update(c => c.Mo2InstanceDir = instanceDir);

    /// <summary>The prompt shown while unconfigured; one string because <see cref="ConfigPromptOrNull"/> and the <see cref="Resolver"/> getter's backstop must say the same thing.</summary>
    internal const string NotConfiguredText =
        "houseCARL has no Mod Organizer 2 instance configured yet. Ask the user which MO2 instance folder to use — the " +
        "folder that contains ModOrganizer.ini (for a Wabbajack / portable list, that's the list's install folder). You " +
        "may help locate it, but do NOT silently pick one when more than one MO2 install exists: list the candidates you " +
        "found and let the user choose. State which folder you're using, then call " + ToolNames.SetMo2Instance + " with that path.";

    /// <summary>Tools call this FIRST: the unconfigured prompt, which the tool returns as its refusal, else null — the MCP framework rewrites a thrown exception to a generic message.</summary>
    public string? ConfigPromptOrNull() { lock (_gate) { return _configured ? null : NotConfiguredText; } }

    static InvalidOperationException NotConfigured() => new(NotConfiguredText);

}

/// <summary>A root explicit-paths mode was configured with that houseCARL cannot use: a configuration refusal the Guard
/// renders as one sentence, not an internal failure.</summary>
public sealed class ExplicitRootRefusedException(string sentence) : InvalidOperationException(sentence);
