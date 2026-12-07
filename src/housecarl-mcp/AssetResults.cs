using Mutagen.Bethesda.Plugins;

namespace HousecarlMcp;

// The result records the asset lanes return: asset_status, skse, SkyPatcher, NIF and place.

/// <summary>One queried asset path's resolution behind housecarl_asset_status: the resolver's <see cref="AssetHit"/> or a per-path <see cref="Error"/> that never fails the batch, the re-resolution-verified <see cref="PrefixSuggestions"/> an ABSENT answer carries, and the FaceGen members a <c>formids=</c> SELECT row adds for the other half of the pair.</summary>
public sealed record AssetPathResult(string RelPath, AssetHit? Hit, string? Error,
                                     IReadOnlyList<string>? PrefixSuggestions = null,
                                     string? FormId = null, FaceGenSlot? Slot = null,
                                     string? PairPath = null, AssetHit? PairHit = null)
{
    /// <summary>Both halves resolved and they come from DIFFERENT MODS — the dark-face split. Compared by the OWNING MOD, never the provider name, since one product ships heads and tints in two differently-named archives.</summary>
    public bool PairDiffers =>
        Hit is { Exists: true, Winner: { } a } && PairHit is { Exists: true, Winner: { } b }
        && !string.Equals(Owner(a), Owner(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Who ships this copy: the mod folder behind a BSA, else the provider's own name — the same fallback <see cref="FaceGenCheck"/>'s pair classifier uses, empty string included.</summary>
    internal static string Owner(AssetProvider p) => p.OwningMod is { Length: > 0 } m ? m : p.Source;

    /// <summary>On a formids= row whose pair is a template root's, the face door's line naming it; null otherwise.</summary>
    public string? FaceNote { get; init; }

    /// <summary>The named provider's standing on this path; null when the call named no provider or the row did not resolve.</summary>
    public ProviderStanding? Standing { get; init; }

    /// <summary>The files this mesh names, each with its winner, on a links= call; null on any other row.</summary>
    public IReadOnlyList<ResolvedNifLink>? Links { get; init; }

    /// <summary>Why a links= call could not read this mesh's links; null when it did or was not asked.</summary>
    public string? LinksError { get; init; }
}

/// <summary>One file a mesh names, with the load order's answer for the Data path the site loads (<see cref="NifLink.Loads"/>);
/// <see cref="Hit"/> is null when it names none. On a FaceGen head's slot 6, <see cref="Head"/> says whether an NPC draws the head.</summary>
public sealed record ResolvedNifLink(NifLink Link, AssetHit? Hit, HeadDraw? Head = null);

/// <summary>Whether an NPC in this order draws a FaceGen head, or, when the order's records could not be read, null and why.</summary>
public readonly record struct HeadDraw(bool? Drawn, string? Error);

/// <summary>One entry of <c>asset_status</c>'s <c>formids=</c> SELECT: the caller's raw token, the FormKey it parsed to, or the sentence to report instead. A malformed token is ONE error row, never a failed call.</summary>
public sealed record FaceGenSeed(string Token, FormKey? Key, string? Error)
{
    /// <summary>One <c>formids=</c> token through the door: the seed, or, whatever the door threw, one error seed that
    /// answers as its own row, ending with <paramref name="expected"/>.</summary>
    internal static FaceGenSeed Parse(FormIdDoor door, string raw, string expected)
    {
        try { return new FaceGenSeed(raw, door.Parse(raw), null); }
        catch (Exception ex) { return new FaceGenSeed(raw, null, $"not a FormID: {Guard.Flatten(ex.Message)} {expected}"); }
    }
}

/// <summary>The data behind housecarl_asset_status: one <see cref="AssetPathResult"/> per queried path, the build-level caveats that make an Exists=false answer provisional, what each <c>under=</c> selector had to say, the paging window (a negative <see cref="Total"/> means nothing paged), <see cref="Refusal"/>, the declared-cost or unknown-provider refusal under which nothing was resolved and no other member carries an answer, the <see cref="Provider"/> every row is read against, and on a texture-form call <see cref="Texture"/>, the copies each path's rows are written from.</summary>
public sealed record AssetStatusData(
    IReadOnlyList<AssetPathResult> Results,
    IReadOnlyList<string> BsaFailures,
    /// <summary>The loose roots this build could not walk or list, each named with the reason; empty when every root read.</summary>
    IReadOnlyList<string> RootFailures,
    bool ReadIncomplete,
    IReadOnlyList<string> Warnings,
    string ProfileName,
    IReadOnlyList<string>? SelectorNotes = null,
    int Total = -1,
    int Offset = 0,
    int Limit = 0,
    string? Refusal = null,
    string? Provider = null,
    IReadOnlyList<string>? Notes = null,
    TextureAnswer? Texture = null)
{
    /// <summary>The call's own notes (an input given that this lane does not use), counted in the accounting's notes=.</summary>
    public int NoteCount => (SelectorNotes?.Count ?? 0) + (Notes?.Count ?? 0);

    /// <summary>How many paths the selection named — <see cref="Results"/>'s own count when nothing paged.</summary>
    public int Selected => Total < 0 ? Results.Count : Total;

}

/// <summary>A named provider's standing on one path: its copy wins, another layer's copy wins over it, it holds a copy
/// MO2 hides, or it ships no copy.</summary>
public enum ProviderStanding { Wins, Shadowed, Hidden, NotProvided }

internal static class ProviderStandings
{
    /// <summary>Where <paramref name="provider"/> stands on one resolved path; null when no provider was named.</summary>
    internal static ProviderStanding? Of(AssetHit hit, string? provider)
    {
        if (provider is null) return null;
        foreach (var p in hit.Providers)
            if (AssetSourceSelection.NameMatches(p, provider))
                return AssetSourceSelection.NameMatches(hit.Winner!, provider) ? ProviderStanding.Wins : ProviderStanding.Shadowed;
        return hit.Hidden?.HeldBy(provider) == true
            ? ProviderStanding.Hidden : ProviderStanding.NotProvided;
    }

    /// <summary>The machine token both the json row and the artifact column carry.</summary>
    internal static string Token(this ProviderStanding s) => s switch
    {
        ProviderStanding.Wins => "wins",
        ProviderStanding.Shadowed => "shadowed",
        ProviderStanding.Hidden => "hidden",
        _ => "not_provided",
    };
}

/// <summary>Why a path has no copy to read: MO2 hides the copies a root holds, or none is there at all. The one place
/// every absent render takes its reason from, so no render probes the name.</summary>
internal static class AbsentWords
{
    /// <summary>"hidden by MO2 (…) in 'Mod'" when a root holds the path hidden, else "no active mod or BSA provides <paramref name="what"/>".</summary>
    internal static string Why(HiddenCopies? hidden, string what = "this path") =>
        hidden is { } h ? h.Sentence() : $"no active mod or BSA provides {what}";

    /// <summary>How many holders a json object names; 'holders_total' counts them all.</summary>
    internal const int HoldersShown = 10;

    /// <summary>The hidden copies as one json object, the shape every surface writes.</summary>
    internal static Dictionary<string, object> Doc(HiddenCopies h) => new()
    {
        ["rule"] = h.Rule.Kind switch
        {
            HiddenKind.RootName => "root_name",
            HiddenKind.SkipDirectory => "skip_directory",
            HiddenKind.SkipSuffix => "skip_suffix",
        },
        ["match"] = h.Rule.Token,
        ["hidden_path"] = h.HiddenPath,
        ["holders"] = h.Holders.Take(HoldersShown).ToList(),
        ["holders_total"] = h.Holders.Count,
        ["note"] = h.Sentence(),
    };

    /// <summary>The hidden copies as a json member, written only when there are some, so a row with none is the row it always was.</summary>
    internal static void Write(System.Text.Json.Utf8JsonWriter w, HiddenCopies? hidden, string name = "hidden")
    {
        if (hidden is null) return;
        w.WritePropertyName(name);
        System.Text.Json.JsonSerializer.Serialize(w, Doc(hidden));
    }
}

/// <summary>One provider of an SKSE-layer file: the mod, "overwrite", "Data" or BSA filename, and whether it is a "loose" file or a "BSA" entry.</summary>
public sealed record SkseProvider(string Name, string Kind);

/// <summary>One file under Data\SKSE\Plugins in the active order (housecarl_skse findings='inventory'): its render-grouping subfolder, the FULL winner-first provider chain, the static <see cref="Plugin"/> manifest for a loose-winning DLL, and a <see cref="Note"/> when there is none.</summary>
public sealed record SkseFileEntry(
    string RelPath,
    string FileName,
    string Group,
    IReadOnlyList<SkseProvider> Providers,
    SksePluginReader.SksePluginInfo? Plugin,
    string? Note,
    SksePeekResult? Peek = null,
    string? ModVersion = null)
{
    /// <summary>The version the winning mod's MO2 meta.ini records — what the modder installed — or null when the provider has no meta.ini.</summary>
    public string? ModVersion { get; init; } = ModVersion;

    /// <summary>The string peek of this DLL's image (<c>peek=true</c>), or null when not requested or not a loose DLL; computed only for entries the peek filter matched, since the scan reads the whole image.</summary>
    public SksePeekResult? Peek { get; init; } = Peek;

    /// <summary>Whether this DLL entry matches a user <c>filter=</c> — the one predicate shared by the renderer's filtered view and the service's peek gate, over filename, winning provider, subfolder and declared name and author.</summary>
    public bool MatchesDll(string filter)
    {
        bool In(string? s) => s is not null && s.Contains(filter, StringComparison.OrdinalIgnoreCase);
        return In(FileName) || In(WinningProvider) || In(Group)
            || (Plugin?.Version is { } v && (In(v.Name) || In(v.Author)));
    }

    /// <summary>The VFS winner (first provider), or null if nothing active provides the file.</summary>
    public SkseProvider? Winner => Providers.Count > 0 ? Providers[0] : null;
    /// <summary>The winning provider's name (mod / overwrite / Data / BSA), or null.</summary>
    public string? WinningProvider => Winner?.Name;
    /// <summary>The winner's kind ("loose" | "BSA"), or "none" when unprovided.</summary>
    public string ProviderKind => Winner?.Kind ?? "none";
    /// <summary>How many mods ship this exact file — &gt; 1 is contention worth surfacing.</summary>
    public int ProviderCount => Providers.Count;
}

/// <summary>The data behind housecarl_skse findings='inventory': the active order's SKSE-plugin layer as <see cref="Dlls"/> and <see cref="Configs"/>, the uncategorized <see cref="OtherFileCount"/>, and the build-level caveats.</summary>
public sealed record SkseInventoryData(
    IReadOnlyList<SkseFileEntry> Dlls,
    IReadOnlyList<SkseFileEntry> Configs,
    int OtherFileCount,
    string? InstalledRuntime,
    IReadOnlyList<string> BsaFailures,
    /// <summary>The loose roots this build could not walk or list, each named with the reason; empty when every root read.</summary>
    IReadOnlyList<string> RootFailures,
    bool ReadIncomplete,
    IReadOnlyList<string> Warnings,
    string ProfileName,
    IReadOnlySet<string>? ActivePlugins = null,
    bool PeekRequested = false)
{
    /// <summary>The plugin filenames the game actually loads, resolved ONLY for a peek; null means NOT RESOLVED, so a renderer must not call any embedded name absent from the load order. Never handed over empty.</summary>
    public IReadOnlySet<string>? ActivePlugins { get; init; } = ActivePlugins;

    /// <summary>Whether the caller asked for a peek — distinct from any entry HAVING one, which the renderer must say rather than silently drop.</summary>
    public bool PeekRequested { get; init; } = PeekRequested;
}

/// <summary>The load-order verdict for one reference an SKSE config declares (housecarl_skse findings='config').</summary>
public enum SkseRefVerdict
{
    /// <summary>Plugin in the active order, and (for a form token) the FormID resolves to a record in it.</summary>
    Ok,
    /// <summary>The named plugin is not in the active load order, so the whole entry — or, for a path-segment gate, the whole file — is inert.</summary>
    PluginMissing,
    /// <summary>Plugin present, but no record with that (masked) FormID exists in it — a dead reference.</summary>
    Dangling,
    /// <summary>The token matched the reference SHAPE but could not be normalized — flagged loud, never guessed.</summary>
    Unparseable,
}

/// <summary>One reference a config declares, paired with its load-order <see cref="Verdict"/> and a <see cref="Detail"/> line: the resolved FormKey for OK, the reason otherwise.</summary>
public sealed record SkseAuditedRef(HousecarlCore.SkseConfigRef Ref, SkseRefVerdict Verdict, string? Detail);

/// <summary>One config file's audit: its VFS provenance as the full winner-first chain, of which only the WINNER is read, every reference it declares with a verdict, a named <see cref="ReadError"/> when the winning copy could not be read, and <see cref="ArchiveOnly"/> when the winner is a BSA, so no loose copy exists.</summary>
public sealed record SkseConfigFileAudit(
    string RelPath,
    string FileName,
    string Group,
    string? WinningProvider,
    int ProviderCount,
    IReadOnlyList<SkseProvider> Providers,
    IReadOnlyList<SkseAuditedRef> Refs,
    string? ReadError,
    bool MultiLine = true,
    bool ArchiveOnly = false);

/// <summary>The data behind housecarl_skse findings='config': every SKSE-plugin config with each reference it declares resolved to a verdict, plus the build-level caveats.</summary>
public sealed record SkseConfigAuditData(
    IReadOnlyList<SkseConfigFileAudit> Files,
    int ConfigCount,
    IReadOnlyList<string> BsaFailures,
    /// <summary>The loose roots this build could not walk or list, each named with the reason; empty when every root read.</summary>
    IReadOnlyList<string> RootFailures,
    bool ReadIncomplete,
    IReadOnlyList<string> Warnings,
    string ProfileName);

/// <summary>Who implements a native class's declarations (housecarl_skse findings='pairing').</summary>
public enum NativeProvenance
{
    /// <summary>The class's provider chain includes an OFFICIAL archive — implemented by the game executable. Baseline, accounting only.</summary>
    Engine,
    /// <summary>An skse64-scripts-payload class, implemented by the game-root loader rather than anything under SKSE\Plugins; detected structurally as an unpaired class whose winning provider also provides an ENGINE class. Baseline.</summary>
    SkseCore,
    /// <summary>Anything else — the pairing ladder runs.</summary>
    ThirdParty,
}

/// <summary>The pairing-evidence rung a THIRD-PARTY class landed on, by evidence strength.</summary>
public enum NativePairingRung
{
    /// <summary>The winning .pex's own provider mod ships ≥1 candidate DLL — the strong co-shipment signal.</summary>
    SameMod,
    /// <summary>A mod elsewhere in the .pex's conflict chain ships the DLL — the bundling case, where a patch mod wins the script file and the framework beneath ships the implementation.</summary>
    ChainMod,
    /// <summary>No mod shipping this class's file ships any candidate DLL. A VERIFY flag, never "broken", since registration is runtime behavior.</summary>
    Unpaired,
}

/// <summary>One candidate DLL a paired mod ships: its VFS identity, the loose winning copy's manifest, and <see cref="LoadBlocker"/>; static-load rule in docs/architecture/skse-layer.md.</summary>
public sealed record NativePairedDll(
    string RelPath,
    string FileName,
    string Group,
    string? WinningProvider,
    SksePluginReader.SksePluginInfo? Info,
    string? LoadBlocker);

/// <summary>One script class declaring native functions, with its VFS provenance, its <see cref="Provenance"/> class, and — for a third party — the pairing <see cref="Rung"/>, paired mod and candidate DLLs, which are null for baseline classes. Deadness has exactly one owner, the renderer's Judge/BestFate, deliberately not a record property.</summary>
public sealed record NativeClassEntry(
    string RelPath,
    string ClassName,
    IReadOnlyList<string> NativeFunctions,
    IReadOnlyList<SkseProvider> Providers,
    NativeProvenance Provenance,
    NativePairingRung? Rung,
    string? PairedMod,
    IReadOnlyList<NativePairedDll> PairedDlls)
{
    /// <summary>How many native functions the class declares — always <see cref="NativeFunctions"/>' count.</summary>
    public int NativeCount => NativeFunctions.Count;
    /// <summary>The VFS winner's provider name (first in <see cref="Providers"/>), or null if nothing provides it.</summary>
    public string? WinningProvider => Providers.Count > 0 ? Providers[0].Name : null;
    /// <summary>The winner's kind ("loose" | "BSA"), or "none" when unprovided.</summary>
    public string ProviderKind => Providers.Count > 0 ? Providers[0].Kind : "none";
    /// <summary>How many sources ship this exact file — &gt; 1 is contention worth surfacing.</summary>
    public int ProviderCount => Providers.Count;
}

/// <summary>A .pex whose winning copy could not be parsed — a NAMED note, never a silent skip.</summary>
public sealed record NativeUnreadablePex(string RelPath, string? WinningProvider, string Reason);

/// <summary>The data behind housecarl_skse findings='pairing': every native-declaring class classified and, for third parties, paired, the scan accounting and unreadable notes, plus two tri-states — <see cref="SkseLoaderSeen"/> and <see cref="InstalledRuntime"/> — whose null means "could not check", never a definite absence.</summary>
public sealed record NativePairingAuditData(
    IReadOnlyList<NativeClassEntry> Classes,
    int PexScanned,
    IReadOnlyList<NativeUnreadablePex> Unreadable,
    bool? SkseLoaderSeen,
    string? InstalledRuntime,
    IReadOnlyList<string> BsaFailures,
    /// <summary>The loose roots this build could not walk or list, each named with the reason; empty when every root read.</summary>
    IReadOnlyList<string> RootFailures,
    bool ReadIncomplete,
    IReadOnlyList<string> Warnings,
    string ProfileName);

/// <summary>The data behind the whole-layer SkyPatcher scan: the ordered discovery scan, the per-folder INI-vs-INI collisions, the three ITM classes, and the build-level caveats.</summary>
public sealed record SkyPatcherLayerData(
    HousecarlCore.SkyPatcherDiscovery.LayerScan Scan,
    IReadOnlyList<HousecarlCore.SkyPatcherConflicts.SkyPatcherConflict> Conflicts,
    IReadOnlyList<HousecarlCore.SkyPatcherConflicts.SkyPatcherItm> Itms,
    IReadOnlyList<HousecarlCore.SkyPatcherConflicts.SkyPatcherDuplicate> Duplicates,
    IReadOnlyList<SkyPatcherNoOpWrite> NoOps,
    IReadOnlyList<string> NoOpNotes,
    /// <summary>The loose roots this build could not walk or list, each named with the reason; empty when every root read.</summary>
    IReadOnlyList<string> RootFailures,
    bool ReadIncomplete,
    IReadOnlyList<string> AssetWarnings,
    string ProfileName,
    /// <summary>One line's lint by folder, file and line index, valid only inside the call that handed this data over; null when not asked for.</summary>
    Func<HousecarlCore.SkyPatcherDiscovery.FolderScan, HousecarlCore.SkyPatcherDiscovery.IniFile, int, IReadOnlyList<string>>? Lint = null)
{
    /// <summary>The forms a line names that the call's records selectors select, by folder, file and line index, valid like <see cref="Lint"/>; null when no selector was given.</summary>
    public Func<HousecarlCore.SkyPatcherDiscovery.FolderScan, HousecarlCore.SkyPatcherDiscovery.IniFile, int, IReadOnlyList<HousecarlCore.SkyPatcherOverlay.LineForm>>? Select { get; init; }

    /// <summary>The refusal the selectors earned (a bad FormID, a stale artifact, no named plugin loaded), or null.</summary>
    public string? SelectRefusal { get; init; }

    /// <summary>What the answer leaves out of the selectors (named plugins the order does not carry), or null.</summary>
    public string? SelectNote { get; init; }

    /// <summary>The plugins an EditorID sweep could not open, one note each; kept on a zero answer, unlike <see cref="NoOpNotes"/>.</summary>
    public IReadOnlyList<string> UnreadableNotes { get; init; } = [];

    /// <summary>Whether the call reads SkyPatcher's lines; false for a call naming other formats only, whose SkyPatcher lists are empty.</summary>
    public bool SkyPatcherRead { get; init; } = true;

    /// <summary>SPID's layer, read in the same replay context; null when the call does not read SPID.</summary>
    public DistributorLayerData? Spid { get; init; }

    /// <summary>KID's layer, read in the same replay context after SPID's; null when the call does not read KID.</summary>
    public DistributorLayerData? Kid { get; init; }

    /// <summary>BOS's layer, read in the same replay context after KID's; null when the call does not read BOS.</summary>
    public DistributorLayerData? Bos { get; init; }

    /// <summary>FLM's layer, read in the same replay context after BOS's; null when the call does not read FLM.</summary>
    public DistributorLayerData? Flm { get; init; }
}

/// <summary>One distributor format's layer (SPID's, KID's, BOS's, FLM's): the files it reads in its order, each line split, and, when
/// the call resolves them, each line's read, the format's own line rows and the lines the records selectors keep.
/// Valid only in its call.</summary>
public sealed record DistributorLayerData(HousecarlCore.DistributorFormat Format, IReadOnlyList<DistributorFileData> Files, string ProfileName)
{
    /// <summary>Each file's line reads, index for index with its lines; null when the call does not resolve them.</summary>
    public IReadOnlyList<IReadOnlyList<HousecarlCore.DistributorLines.IRead?>>? Reads { get; init; }

    /// <summary>The format's own row under a line, by (file index, line index): SPID's first-wins place; empty for a format with none.</summary>
    public IReadOnlyDictionary<(int File, int Line), string> LineRows { get; init; } = new Dictionary<(int, int), string>();

    /// <summary>The lines the records selectors keep, by (file index, line index); null when no selector was given.</summary>
    public IReadOnlyDictionary<(int File, int Line), DistributorSelected>? Selected { get; init; }

    /// <summary>The plugins an EditorID sweep could not open during this call, one note each.</summary>
    public IReadOnlyList<string> UnreadableNotes { get; init; } = [];
}

/// <summary>One distributor file: the file as discovery found it, its lines as its format splits them, and why it could not be read.</summary>
public sealed record DistributorFileData(HousecarlCore.DistributorDiscovery.ConfigFile File, IReadOnlyList<HousecarlCore.DistributorLines.ILine> Lines, string? ReadError)
{
    /// <summary>Whether filter= keeps this file: its name or providing mod contains <paramref name="filter"/> (trimmed,
    /// non-blank), in any case.</summary>
    public bool Matches(string filter)
        => File.RelPath.Contains(filter, StringComparison.OrdinalIgnoreCase)
           || (File.WinningProvider?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false);
}

/// <summary>What the selectors keep of one distributor line: the forms, and the plugins it names as a term.</summary>
public sealed record DistributorSelected(IReadOnlyList<HousecarlCore.DistributorLines.Named> Forms, IReadOnlyList<string> PluginTerms);

/// <summary>The records selectors carried onto SkyPatcher lines: a line is selected by a form it names. Both given, a form must pass both, as on records.</summary>
public sealed record SkyPatcherLineSelect(
    IReadOnlyList<string>? FormIds, IReadOnlyList<string>? Plugins, bool DefinedIn,
    IReadOnlyList<HousecarlCore.ArtifactDemand> Demands);

/// <summary>One no-op write, the true-ITM class: a SET-class op that applied in the full replay but wrote the value <see cref="Already"/> there.</summary>
public sealed record SkyPatcherNoOpWrite(
    string Subfolder, string FormKey, string? EditorId, string FieldPath,
    string File, int Line, string Op, string Value, string Already);

/// <summary>One SkyPatcher type folder's replay outcome for the record. <see cref="Result"/> is null when the active order ships no interpretable INIs for the folder, and <see cref="Enabled"/> false means SkyPatcher.ini toggles the whole folder off, so its zero counts are zero BY that fact.</summary>
public sealed record SkyPatcherFolderOutcome(
    string Subfolder,
    int IniCount,
    int LineCount,
    HousecarlCore.SkyPatcherOverlay.SkyPatcherOverlayResult? Result,
    bool Enabled);

/// <summary>One provider of a mesh path: the mod, "overwrite", "Data" or BSA filename, and whether it is a "loose" file or a "BSA" entry.</summary>
public sealed record NifProvider(string Name, string Kind, bool OffOrder = false, bool OwnerEnabled = false, AssetKind SourceKind = AssetKind.Loose)
{
    /// <summary>The provenance line when these bytes came out of a copy the game is NOT loading, null for an in-order provider; a response that did not say so would read as what the game shows.</summary>
    public string? Provenance => OffOrder ? WriteSentences.SourceOffOrder(Name, OwnerEnabled, SourceKind) : null;

    /// <summary>The spelling every listing prints, through the one formatter the asset surface uses; the printed token is the token <c>source_provider=</c> accepts, so a caller can copy it back verbatim (#340).</summary>
    public string Text => HousecarlCore.AssetSourceSelection.Describe(Name, Kind);

    /// <summary>The MO2 layer an archive provider ships from, so a provider= name matches its archives' copies; null for a loose one.</summary>
    public string? OwningMod { get; init; }
}

/// <summary>The per-path data behind housecarl_nif_inspect: one mesh path's VFS resolution — the <see cref="Inspected"/> provider whose bytes were parsed, the full winner-to-loser chain, contention and <see cref="Absent"/> flags — joined to exactly one of <see cref="Inspect"/> and a named <see cref="Error"/>. The batch-level caveats live on <see cref="NifInspectBatchData"/>.</summary>
public sealed record NifInspectData(
    string RelPath,
    NifProvider? Inspected,
    IReadOnlyList<NifProvider> Providers,
    bool Ambiguous,
    bool Absent,
    HousecarlCore.NifInspect? Inspect,
    string? Error)
{
    public static NifInspectData Fail(string relPath, string error)
        => new(relPath, null, Array.Empty<NifProvider>(), false, false, null, error);

    /// <summary>Every site at which the copy read names a file, each resolved against the load order; null unless the paths section was asked.</summary>
    public IReadOnlyList<ResolvedNifLink>? Links { get; init; }

    /// <summary>Why the paths section could not read this mesh's links; null when it did or was not asked.</summary>
    public string? LinksError { get; init; }

    /// <summary>On a formids= mesh that is a template root's, the face door's line naming it; null otherwise.</summary>
    public string? FaceNote { get; init; }

    /// <summary>Whether the copy read is the VFS winner, not a loser or off-order copy source_provider= named.</summary>
    public bool ReadIsWinner { get; init; }

    /// <summary>A paths= entry that is a file on disk, read as that file: no winner and no providers.</summary>
    public bool OnDisk { get; init; }

    /// <summary>On a file on disk inside the mods tree, the line naming its Data path and mod folder; null otherwise.</summary>
    public string? DiskNote { get; init; }
}


/// <summary>The batch behind housecarl_nif_inspect: per-path <see cref="Results"/> in INPUT ORDER, plus the build-level caveats one asset capture pins for the whole batch, which is what makes an ABSENT result provisional.</summary>
public sealed record NifInspectBatchData(
    IReadOnlyList<NifInspectData> Results,
    IReadOnlyList<string> BsaFailures,
    /// <summary>The loose roots this build could not walk or list, each named with the reason; empty when every root read.</summary>
    IReadOnlyList<string> RootFailures,
    IReadOnlyList<string> Warnings,
    string ProfileName);

/// <summary>A nif_set result's kind: the in-place consent prompt, a refusal (nothing written, unless a write landed and failed its size check), or a verified write.</summary>
public enum NifSetState { Consent, Refused, Written }

/// <summary>What a default-lane nif_set did to the destination folder's own copy: none was there (or it held the same
/// bytes), it was the copy edited, or another copy was edited and written over it.</summary>
public enum NifFolderCopy { None, Edited, Replaced }

/// <summary>The data behind housecarl_nif_set: the VFS resolution joined to the verified write outcome, in one of three states (<see cref="State"/>): written, with its <see cref="Report"/>; a named <see cref="Error"/> (nothing written, unless a write landed and failed its size check); or <see cref="NeedsAcknowledge"/>, the in-place first-touch consent prompt, which carries the report the write would land.</summary>
public sealed record NifSetResult(
    string RelPath,
    NifProvider? Edited,
    IReadOnlyList<NifProvider> Providers,
    bool Ambiguous,
    HousecarlCore.NifSetReport? Report,
    string? Error,
    bool NeedsAcknowledge,
    string? AckPrompt,
    bool InPlace,
    bool EditedIsWinner,
    string? OutputModFolder,
    string? InPlacePath,
    string? CurrentWinner,
    IReadOnlyList<string> Warnings,
    string ProfileName)
{
    public static NifSetResult Fail(string error, IReadOnlyList<NifProvider>? providers = null, string profileName = "")
        => new("", null, providers ?? Array.Empty<NifProvider>(), false, null, error, false, null, false, false, null, null, null, Array.Empty<string>(), profileName);

    /// <summary>The consent prompt, carrying the verified report the write would land, so the prompt shows what the save will change.</summary>
    public static NifSetResult NeedsAck(string prompt, NifProvider edited, IReadOnlyList<NifProvider> providers, bool ambiguous, bool editedIsWinner,
        HousecarlCore.NifSetReport report, IReadOnlyList<string> warnings, string profileName)
        => OkInPlace("", edited, providers, ambiguous, editedIsWinner, report, null, warnings, profileName) with { NeedsAcknowledge = true, AckPrompt = prompt };

    /// <summary>Which of the three this result is; the tool's verdict and its render both branch on it.</summary>
    public NifSetState State => NeedsAcknowledge ? NifSetState.Consent
        : Report is null || Error is not null ? NifSetState.Refused
        : NifSetState.Written;

    /// <summary>True when the edited mesh landed in a mod folder this call CREATED, which MO2 registers at the highest priority, so it out-ranks the current winner on enable.</summary>
    public bool FreshFolder { get; init; }

    /// <summary>The destination folder's standing in modlist.txt as the write resolved it; Disabled reads as "enable, then sort".</summary>
    public ModFolderState FolderState { get; init; } = ModFolderState.Disabled;

    /// <summary>Whether the destination folder has to be sorted above a loose winner in another mod, read from both slots in modlist.txt.</summary>
    public StepNeed SortNeed { get; init; } = StepNeed.Yes;

    /// <summary>Whether <see cref="CurrentWinner"/> is MO2's overwrite folder — the TOP loose root, so neither enabling nor sorting takes the mesh off it and the only remedy is to move that copy.</summary>
    public bool WinnerIsOverwrite { get; init; }

    /// <summary>Whether <see cref="CurrentWinner"/> IS the folder the edited mesh was written into; the edit already wins, and sorting that folder above itself is not an instruction.</summary>
    public bool WinnerIsDestination { get; init; }

    /// <summary>Whether <see cref="CurrentWinner"/> is a BSA or the game's Data folder, either of which loses to an enabled mod's loose copy at any priority, so no sort is owed.</summary>
    public bool WinnerLosesOnEnable { get; init; }

    /// <summary>The loose roots the call's asset build could not walk or list, each named with the reason, so a refusal's
    /// "may merely be unscanned" hedge has a folder to point at; empty when every root read.</summary>
    public IReadOnlyList<string> RootFailures { get; init; } = Array.Empty<string>();

    /// <summary>On the default lane, what became of a copy the destination folder already held at this path.</summary>
    public NifFolderCopy FolderCopy { get; init; }

    public static NifSetResult OkNewFolder(string rel, NifProvider edited, IReadOnlyList<NifProvider> providers, bool ambiguous, bool editedIsWinner,
        HousecarlCore.NifSetReport report, string modFolder, bool freshFolder, string? winner, IReadOnlyList<string> warnings, string profileName)
        => new(rel, edited, providers, ambiguous, report, null, false, null, false, editedIsWinner, modFolder, null, winner, warnings, profileName)
            { FreshFolder = freshFolder };

    public static NifSetResult OkInPlace(string rel, NifProvider edited, IReadOnlyList<NifProvider> providers, bool ambiguous, bool editedIsWinner,
        HousecarlCore.NifSetReport report, string? inPlacePath, IReadOnlyList<string> warnings, string profileName)
        => new(rel, edited, providers, ambiguous, report, null, false, null, true, editedIsWinner, null, inPlacePath, null, warnings, profileName);
}

/// <summary>One asset to PLACE (housecarl_place): the resolved Data-relative <see cref="AssetPath"/> destination, the <see cref="Source"/> copy to place as a VFS path, a loose file path or a BSA entry, and the <see cref="SourceProvider"/> pole for a VFS source, either a provider name or the sigiled winner token. A Source naming a DIFFERENT path is a RENAME.</summary>
public sealed record PlaceRequest(string AssetPath, string? Source, string? SourceProvider = null)
{
    /// <summary>This request is one half of a FaceGen pair expanded from a formid with no kind, so a refusal about the shared source must not recommend a form the pair cannot take.</summary>
    public bool BothSlots { get; init; }
}

/// <summary>One placed asset's outcome; <see cref="Placed"/> false means <see cref="Error"/> names why, per asset. <see cref="CurrentWinner"/> is the source that currently wins the VFS for this path, or null if nothing provided it before.</summary>
public sealed record PlaceResult(string AssetPath, bool Placed, long Bytes, string? SourceDesc, string? CurrentWinner, string? Error)
{
    /// <summary>The mod folder these bytes were read out of when it is NOT one the active profile includes; non-null is a fact the response must state.</summary>
    public string? SourceOffOrderProvider { get; init; }

    /// <summary>Whether that off-order mod is one MO2 TICKS — true means the bytes came out of a root archive no active plugin binds, or a loose file its folder did not list this build, not out of an unticked mod.</summary>
    public bool SourceOffOrderOwnerEnabled { get; init; }
    public AssetKind SourceOffOrderKind { get; init; }

    /// <summary>Whether <see cref="CurrentWinner"/> is MO2's overwrite folder — the TOP loose root, so the only remedy is to move or delete that copy, which the render has to say instead.</summary>
    public bool WinnerIsOverwrite { get; init; }

    /// <summary>Whether <see cref="CurrentWinner"/> IS the folder these bytes were placed into; the placement already wins, and sorting a folder above itself is an instruction nobody can follow.</summary>
    public bool WinnerIsDestination { get; init; }

    /// <summary>Whether <see cref="CurrentWinner"/> is a BSA or the game's Data folder, the bottom of the root list, so the placed loose copy beats either on enable at any priority and no sort is owed.</summary>
    public bool WinnerLosesOnEnable { get; init; }

    /// <summary>The destination folder's standing in modlist.txt as the write resolved it; Disabled reads as "enable, then sort".</summary>
    public ModFolderState FolderState { get; init; } = ModFolderState.Disabled;

    /// <summary>Whether the destination folder has to be sorted above <see cref="CurrentWinner"/>, a loose winner in another mod, read from both slots in modlist.txt.</summary>
    public StepNeed SortNeed { get; init; } = StepNeed.Yes;

    /// <summary>What the write found at the destination file, from the swap itself, not from who wins the order.</summary>
    public PriorFile Prior { get; init; }

    /// <summary>Whether the file this row replaced was placed by an earlier row of the same call.</summary>
    public bool ReplacedEarlierRow { get; init; }

    public static PlaceResult Fail(string assetPath, string error, string? currentWinner = null)
        => new(assetPath, false, 0, null, currentWinner, error);
}

/// <summary>The outcome of housecarl_place: a non-null <see cref="Error"/> means the whole call was rejected before any placement, else per-asset <see cref="Results"/>, the <see cref="ModFolder"/> they landed in, the discovery <see cref="Warnings"/>, a <see cref="LeftoverFolder"/> kept because it holds a partial result, and which lane ran.</summary>
public sealed record PlaceOutcome(
    IReadOnlyList<PlaceResult> Results, string? ModFolder, IReadOnlyList<string> Warnings, string? LeftoverFolder, string? Error)
{
    /// <summary>True when the files landed in a mod folder this call CREATED, which MO2 registers at the highest priority; an into= folder owes what its modlist.txt standing says.</summary>
    public bool FreshFolder { get; init; }

    /// <summary>The loose roots the batch's asset build could not walk or list, each named with the reason, so a row's
    /// "may merely be unscanned" hedge has a folder to point at; empty when every root read.</summary>
    public IReadOnlyList<string> RootFailures { get; init; } = Array.Empty<string>();

    /// <summary>Whether the CALL was served at all, not whether every destination placed: a served call with failed rows is a success carrying per-row errors.</summary>
    public bool Success => Error is null;

    public static PlaceOutcome Fail(string error)
        => new(Array.Empty<PlaceResult>(), null, Array.Empty<string>(), null, error);
}
