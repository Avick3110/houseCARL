using System.Text;
using System.Text.Unicode;

namespace HousecarlCore;

// The active load order, read from an MO2 portable instance's profile files on disk, never from the USVFS; the priority model and the three profile files are in docs/architecture/mo2-instance.md.

/// <summary>The resolved active order plus any non-fatal problems — surfaced, not swallowed; <see cref="OrderedPaths"/> is in resolver winner order, highest priority last.</summary>
public sealed record Mo2OrderResult(
    IReadOnlyList<string> OrderedPaths, IReadOnlyList<string> Warnings, int ActiveCount, Mo2Composition Composition)
{
    public int ResolvedCount => OrderedPaths.Count;

    /// <summary>Enabled mod folders that exist but would not open, in priority order; their plugins were not read.</summary>
    public IReadOnlyList<string> UnreadableMods { get; init; } = [];

    /// <summary><see cref="UnreadableMods"/> as one quoted, comma-joined phrase.</summary>
    public string UnreadableModsNamed => Mo2LoadOrder.Named(UnreadableMods);

    /// <summary>The line every answer off this order leads with while some enabled mod folder would not open, else null.</summary>
    public string? UnreadableNote => UnreadableMods.Count == 0 ? null :
        $"[!] {UnreadableMods.Count} enabled mod folder(s) could not be opened, so their plugins and files were not read: " +
        $"{UnreadableModsNamed}. {ResolvedCount:N0} of {ActiveCount:N0} active plugins resolved; this answer is read without " +
        "the rest. Make those folders readable and run this again.";
}

/// <summary>The MO2 profile's enabled/disabled composition, parsed from the three profile text files only, so it is cheap to re-read on demand; names are verbatim from the files.</summary>
public sealed record Mo2Composition(
    IReadOnlyList<string> EnabledMods,
    IReadOnlyList<string> DisabledMods,
    IReadOnlyList<string> OrderedPluginNames,
    IReadOnlySet<string> ActivePluginNames,
    IReadOnlyList<string> InactivePluginNames,
    IReadOnlyList<string> ImplicitPluginNames)
{
    /// <summary>modlist.txt's mods in one priority-ordered list with each one's tick; <see cref="Mo2ModList.Unread"/> when the file was absent.</summary>
    public Mo2ModList ModList { get; init; } = Mo2ModList.Unread;
}

/// <summary>Where a mod folder stands in modlist.txt: not read, not listed, listed unticked, or listed ticked.</summary>
public enum ModFolderState { Unknown, Unlisted, Disabled, Enabled }

/// <summary>Where a written plugin file stands with MO2: in the active order, or why not.</summary>
public enum PluginStanding { Active, FolderUnlisted, FolderDisabled, Unticked, Shadowed }

/// <summary>Whether a step is owed to make a write win: no, yes, or cannot tell.</summary>
public enum StepNeed { No, Yes, Maybe }

/// <summary>modlist.txt as one list, top = highest priority, disabled mods kept in their slots so a slot can be compared with an enabled one.</summary>
public sealed record Mo2ModList(IReadOnlyList<(string Name, bool Enabled)> Mods, bool Read)
{
    /// <summary>No modlist.txt was read, so no folder's standing is known.</summary>
    public static readonly Mo2ModList Unread = new([], false);

    /// <summary>The standing of the mod folder named <paramref name="folder"/>, by its own name.</summary>
    public ModListStanding StandingOf(string folder)
    {
        if (!Read) return new(ModFolderState.Unknown, -1, this);
        for (int i = 0; i < Mods.Count; i++)
            if (Mods[i].Name.Equals(folder, StringComparison.OrdinalIgnoreCase))
                return new(Mods[i].Enabled ? ModFolderState.Enabled : ModFolderState.Disabled, i, this);
        return new(ModFolderState.Unlisted, -1, this);
    }

    /// <summary>The slot of <paramref name="mod"/>, 0 = highest priority, or -1 when not listed.</summary>
    internal int SlotOf(string mod)
    {
        for (int i = 0; i < Mods.Count; i++)
            if (Mods[i].Name.Equals(mod, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }
}

/// <summary>One mod folder's standing in modlist.txt, and what it owes to beat a rival; the steps are in docs/architecture/mo2-instance.md.</summary>
public sealed record ModListStanding(ModFolderState State, int Slot, Mo2ModList List)
{
    /// <summary>A standing nothing was read for.</summary>
    public static readonly ModListStanding Unknown = new(ModFolderState.Unknown, -1, Mo2ModList.Unread);

    /// <summary>A folder MO2 has not seen: it registers at the highest priority, disabled.</summary>
    public static readonly ModListStanding Fresh = new(ModFolderState.Unlisted, -1, Mo2ModList.Unread);

    /// <summary>Whether enabling a folder in <paramref name="state"/> is owed.</summary>
    public static StepNeed EnableFor(ModFolderState state) => state switch
    {
        ModFolderState.Enabled => StepNeed.No,
        ModFolderState.Unknown => StepNeed.Maybe,
        _ => StepNeed.Yes,
    };

    /// <summary>Whether sorting this folder above the enabled mod <paramref name="rival"/> is owed; an unlisted folder registers above every mod.</summary>
    public StepNeed SortAbove(string rival)
    {
        if (State == ModFolderState.Unlisted) return StepNeed.No;
        if (State == ModFolderState.Unknown) return StepNeed.Maybe;
        int theirs = List.SlotOf(rival);
        return theirs < 0 ? StepNeed.Maybe : Slot < theirs ? StepNeed.No : StepNeed.Yes;
    }
}

/// <summary>An MO2 profile text file is locked by another process right now — the sharing or lock violation only, which is a transient to retry; it derives from <see cref="IOException"/> so mid-write catches keep seeing it.</summary>
public sealed class ProfileUnreadableException : IOException
{
    /// <summary>The profile file that could not be read.</summary>
    public string ProfilePath { get; }

    public ProfileUnreadableException(string profilePath, Exception inner)
        : base($"the MO2 profile file '{System.IO.Path.GetFileName(profilePath)}' is held open by another process " +
               "right now, so the load order could not be read (MO2 holds these while it re-sorts). Nothing was " +
               "changed; run this again in a moment.", inner)
        => ProfilePath = profilePath;
}

/// <summary>The mods folder exists but would not list, so any answer off the order would miss every mod; carries the order read, for status.</summary>
public sealed class ModsFolderUnreadableException(string modsDir, string reason, Mo2OrderResult order) : Exception(
    $"houseCARL could not open the mods folder '{modsDir}' ({reason}), so no mod's plugins or files were read: only " +
    $"{order.ResolvedCount:N0} of {order.ActiveCount:N0} active plugins resolved, from the folders outside it. " +
    "Make the folder readable (a junction whose target is gone, or a folder that denies listing?) and run this again.")
{
    /// <summary>The order as far as it resolved without the mods folder.</summary>
    public Mo2OrderResult Order { get; } = order;
}

/// <summary>One on-disk sighting of a plugin filename: its real path, a label for where it was found, and whether that source is enabled in the profile.</summary>
public sealed record PluginFileHit(string Path, string Where, bool Enabled);

public static class Mo2LoadOrder
{
    /// <summary>Test seam: raised with the profile folder on every <see cref="ReadComposition"/>, never for <see cref="Build"/>'s own parse; null in the product.</summary>
    internal static event Action<string>? CompositionRead;

    /// <summary>Read the active order from <paramref name="profileDir"/>'s three profile files, resolving each active plugin to its winning real path; the returned paths are in load order, winner last.</summary>
    public static Mo2OrderResult Build(string profileDir, string modsDir, string dataDir, string overwriteDir = "")
    {
        var warnings = new List<string>();

        // The enabled/disabled COMPOSITION (text files only — cheap), returned with the order; the diagnostic shows this read.
        var comp = ParseComposition(profileDir, warnings);

        // filename → WINNING real path: overwrite first, then highest-priority enabled mod (first-seen wins), data folder as base.
        var modsFailure = ModsFolderFailure(modsDir);
        var unreadableMods = new List<string>();
        var winningPath = BuildFilenameMap(modsFailure is null ? comp.EnabledMods : [], modsDir, dataDir, overwriteDir, unreadableMods);
        var inactive = new HashSet<string>(comp.InactivePluginNames, StringComparer.OrdinalIgnoreCase);
        int unreadableAt = warnings.Count;                          // the unopened-folders line goes ahead of the plugins it explains

        // The can't-resolve warning names only the places actually searched: a blank overwrite dir is no overwrite layer, either mode.
        var searchedPlaces = string.IsNullOrWhiteSpace(overwriteDir)
            ? "no enabled mod or the game Data folder"
            : "no enabled mod, the overwrite folder, or the game Data folder";
        // A plugin lost to a folder that would not open is not a stale profile, so it is not blamed on one.
        const string resort = "trigger an MO2 refresh / re-sort so it re-writes the profile files.";
        var cause = unreadableMods.Count > 0
            ? "it may be in one of the mod folders that could not be opened (above); otherwise the loadorder.txt is stale — " + resort
            : "stale loadorder.txt? " + resort;

        // loadorder.txt order → drop unchecked plugins; resolve the rest to their winning path (winner last).
        var orderedPaths = new List<string>(comp.OrderedPluginNames.Count);
        int active = 0;
        foreach (var name in comp.OrderedPluginNames)
        {
            if (inactive.Contains(name)) continue;                  // present-but-unchecked in MO2 → not loaded
            active++;
            if (winningPath.TryGetValue(name, out var path))
                orderedPaths.Add(path);
            else if (modsFailure is null)                           // an unlistable mods folder is said once, by the refusal
                warnings.Add($"load order lists '{name}' but {searchedPlaces} provides it ({cause})");
        }

        var result = new Mo2OrderResult(orderedPaths, warnings, active, comp) { UnreadableMods = unreadableMods };
        if (unreadableMods.Count > 0)
            warnings.Insert(unreadableAt, $"{unreadableMods.Count} enabled mod folder(s) under '{modsDir}' could not be opened, " +
                                          $"so their plugins were not read: {result.UnreadableModsNamed}.");
        // Every winner off this order would miss every mod, so no caller gets it as an order.
        if (modsFailure is not null) throw new ModsFolderUnreadableException(modsDir, modsFailure, result);
        return result;
    }

    /// <summary>Why <paramref name="modsDir"/> exists but will not open, or null when it opens or is absent; one entry is read, not the folder.</summary>
    public static string? ModsFolderFailure(string modsDir)
    {
        if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir)) return null;
        try
        {
            using var e = Directory.EnumerateFileSystemEntries(modsDir, "*", Strict).GetEnumerator();
            e.MoveNext();
            return null;
        }
        // The refusal names the folder itself, so the reason drops the quoted path the message repeats.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return System.Text.RegularExpressions.Regex.Replace(ex.Message, @"\s*'[^']*'", "").TrimEnd('.', ' '); }
    }

    /// <summary>Names quoted and comma-joined, for a sentence.</summary>
    public static string Named(IEnumerable<string> names) => string.Join(", ", names.Select(m => $"'{m}'"));

    /// <summary>Whether <paramref name="dir"/> exists but will not open; a missing folder is not unopened.</summary>
    public static bool WillNotOpen(string dir) => ListPlugins(dir) is null;

    /// <summary>The mod folders, enabled or not, that exist but will not open: where a file no other folder holds may be. One open per mod folder, so it is asked only once nothing else was found.</summary>
    public static IReadOnlyList<string> UnopenedModFolders(Mo2Composition comp, string modsDir) =>
        UnopenedModFolders(comp.EnabledMods.Concat(comp.DisabledMods), modsDir);

    /// <summary>As the composition overload, over the mod folders named.</summary>
    public static IReadOnlyList<string> UnopenedModFolders(IEnumerable<string> mods, string modsDir) =>
        string.IsNullOrWhiteSpace(modsDir) ? [] : mods.Where(m => WillNotOpen(LooseListings.OnDisk(modsDir, m))).ToList();

    /// <summary>An enumeration that throws on a folder that will not open, rather than reading it as empty; hidden and system files are skipped, as before.</summary>
    static readonly EnumerationOptions Strict = new() { RecurseSubdirectories = false, IgnoreInaccessible = false };

    /// <summary>Parse the profile's enabled/disabled composition from the three profile text files; <see cref="Build"/> adds the physical-path resolution on top.</summary>
    public static Mo2Composition ReadComposition(string profileDir, List<string>? warnings = null)
    {
        CompositionRead?.Invoke(profileDir);
        return ParseComposition(profileDir, warnings);
    }

    /// <summary>The parse behind <see cref="ReadComposition"/>, which <see cref="Build"/> calls directly.</summary>
    static Mo2Composition ParseComposition(string profileDir, List<string>? warnings)
    {
        var mods = new List<(string Name, bool Enabled)>();
        bool modlistRead = ParseModlist(Path.Combine(profileDir, "modlist.txt"), mods, warnings);
        var enabled = mods.Where(m => m.Enabled).Select(m => m.Name).ToList();
        var disabled = mods.Where(m => !m.Enabled).Select(m => m.Name).ToList();

        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inactive = new List<string>();
        ParsePlugins(Path.Combine(profileDir, "plugins.txt"), active, inactive);
        var inactiveSet = new HashSet<string>(inactive, StringComparer.OrdinalIgnoreCase);

        var ordered = ReadLoadOrderNames(Path.Combine(profileDir, "loadorder.txt"), warnings);
        var implicitNames = new List<string>();
        foreach (var name in ordered)
            if (!active.Contains(name) && !inactiveSet.Contains(name))
                implicitNames.Add(name);                            // in the order, never in plugins.txt → force-loaded master/CC

        return new Mo2Composition(enabled, disabled, ordered, active, inactive, implicitNames)
            { ModList = modlistRead ? new Mo2ModList(mods, true) : Mo2ModList.Unread };
    }

    /// <summary>modlist.txt to mod folder names with their tick, in file order (top = highest priority); a <c>…_separator</c> entry is skipped. False when the file is absent.</summary>
    static bool ParseModlist(string modlistPath, List<(string Name, bool Enabled)> mods, List<string>? warnings)
    {
        if (!File.Exists(modlistPath))
        {
            warnings?.Add($"modlist.txt not found at '{modlistPath}' — duplicate-name plugins cannot be priority-resolved.");
            return false;
        }
        foreach (var raw in ReadProfileLines(modlistPath))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0 || line[0] == '#') continue;
            char marker = line[0];
            if (marker != '+' && marker != '-') continue;           // only +/- lines are mods
            var name = line[1..].Trim();
            if (name.Length == 0 || name.EndsWith("_separator", StringComparison.OrdinalIgnoreCase)) continue;
            mods.Add((name, marker == '+'));
        }
        return true;
    }

    /// <summary>Build filename to winning real path: overwrite, then enabled mods highest-priority first with the first sighting winning, then the game Data folder.</summary>
    static Dictionary<string, string> BuildFilenameMap(IReadOnlyList<string> enabledModsByPriority, string modsDir,
                                                       string dataDir, string overwriteDir, List<string> unreadableMods)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (fn, full) in EnumeratePlugins(overwriteDir))  // MO2's overwrite layer — beats every mod
            map[fn] = full;                                         // (map is empty here; plain set keeps the rule obvious)

        foreach (var mod in enabledModsByPriority)                  // highest priority first
        {
            if (ListPlugins(LooseListings.OnDisk(modsDir, mod)) is not { } plugins) { unreadableMods.Add(mod); continue; }
            foreach (var (fn, full) in plugins)
                if (!map.ContainsKey(fn)) map[fn] = full;           // first (highest-priority) wins
        }

        foreach (var (fn, full) in EnumeratePlugins(dataDir))       // base game / vanilla masters — lowest priority
            if (!map.ContainsKey(fn)) map[fn] = full;

        return map;
    }

    /// <summary>Top-level *.esp/.esm/.esl in the overwrite or game Data folder, as (filename, full path); empty on a missing folder or one that will not open.</summary>
    static IEnumerable<(string fn, string full)> EnumeratePlugins(string dir) => ListPlugins(dir) ?? [];

    /// <summary>As <see cref="EnumeratePlugins"/>, but null for a folder that exists and will not open; a missing one is empty.</summary>
    static List<(string fn, string full)>? ListPlugins(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return [];
        try { return Directory.EnumerateFiles(dir, "*.es*", Strict).Where(PluginFile.IsPlugin).Select(f => (Path.GetFileName(f), f)).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>plugins.txt to the active set (the <c>*</c> stripped) and the inactive list; the implicit masters are not listed there at all and are classified in <see cref="ReadComposition"/>.</summary>
    internal static void ParsePlugins(string pluginsPath, HashSet<string> active, List<string> inactive, Encoding? ansi = null)
    {
        if (!File.Exists(pluginsPath)) return;
        foreach (var raw in ReadPluginsLines(pluginsPath, ansi ?? SystemAnsi))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '*') active.Add(line[1..].Trim());       // checked/active
            else inactive.Add(line);                                // listed without `*` → unchecked
        }
    }

    /// <summary>loadorder.txt to plugin filenames in load order, top to bottom being lowest to highest priority; a <c>#</c> header is skipped.</summary>
    static List<string> ReadLoadOrderNames(string loadOrderPath, List<string>? warnings)
    {
        var names = new List<string>();
        if (!File.Exists(loadOrderPath))
        {
            warnings?.Add($"loadorder.txt not found at '{loadOrderPath}' — cannot determine the active load order.");
            return names;
        }
        foreach (var raw in ReadProfileLines(loadOrderPath))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            names.Add(line);
        }
        return names;
    }

    /// <summary>modlist.txt's and loadorder.txt's lines, as UTF-8.</summary>
    static string[] ReadProfileLines(string path) => ReadProfile(path, File.ReadAllLines);

    /// <summary>The system ANSI code page, which MO2 writes plugins.txt in (<c>QStringEncoder(System)</c>); UTF-8 where the system page is UTF-8 (65001), which the provider leaves to the built-in UTF-8.</summary>
    static readonly Encoding SystemAnsi = CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.UTF8;

    /// <summary>The BOMs plugins.txt is checked for, UTF-32 LE ahead of UTF-16 LE, whose BOM it starts with.</summary>
    static readonly Encoding[] Boms = [Encoding.UTF32, new UTF32Encoding(bigEndian: true, byteOrderMark: true), Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF8];

    /// <summary>plugins.txt's lines past any BOM: a UTF-16/32 BOM names the encoding; otherwise valid UTF-8 stays UTF-8, so a file that read before still does, and anything else is decoded in <paramref name="ansi"/>, the system ANSI code page unless a test names one.</summary>
    static List<string> ReadPluginsLines(string path, Encoding ansi)
    {
        var bytes = ReadProfile(path, File.ReadAllBytes);
        var bom = Boms.FirstOrDefault(e => bytes.AsSpan().StartsWith(e.Preamble));
        var start = bom?.Preamble.Length ?? 0;
        var encoding = bom is { CodePage: not 65001 } ? bom : Utf8.IsValid(bytes.AsSpan(start)) ? Encoding.UTF8 : ansi;
        using var reader = new StreamReader(new MemoryStream(bytes, start, bytes.Length - start), encoding, detectEncodingFromByteOrderMarks: false);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line) lines.Add(line);
        return lines;
    }

    /// <summary>Read one profile file, naming a LOCKED file as the transient it is; only the Win32 sharing and lock violations become <see cref="ProfileUnreadableException"/>, and every other fault keeps its own error.</summary>
    static T ReadProfile<T>(string path, Func<string, T> read)
    {
        try { return read(path); }
        catch (IOException ex) when (ex is not (FileNotFoundException or DirectoryNotFoundException)
                                     && (ex.HResult & 0xFFFF) is 32 or 33)   // ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION
        {
            throw new ProfileUnreadableException(path, ex);
        }
    }

    /// <summary>Locate every on-disk copy of a plugin filename across the WHOLE install — overwrite, every mod folder enabled, disabled or unlisted, and game Data — returning ALL hits rather than the first; <paramref name="filename"/> is reduced to a bare name.</summary>
    public static IReadOnlyList<PluginFileHit> LocatePlugin(
        string profileDir, string modsDir, string dataDir, string overwriteDir, string filename)
        => LocatePlugin(ReadComposition(profileDir), modsDir, dataDir, overwriteDir, filename);

    /// <summary>As the profileDir overload, but reusing a <see cref="Mo2Composition"/> the caller already parsed, so a scan pays the modlist parse once.</summary>
    public static IReadOnlyList<PluginFileHit> LocatePlugin(
        Mo2Composition comp, string modsDir, string dataDir, string overwriteDir, string filename)
        => Hits(comp, modsDir, dataDir, overwriteDir, filename, enabledOnly: false).ToList();

    /// <summary>The copy the game loads: the first hit from an enabled layer, walking only enabled layers; null when none holds it.</summary>
    public static PluginFileHit? ServingCopy(Mo2Composition comp, string modsDir, string dataDir, string overwriteDir, string filename)
        => Hits(comp, modsDir, dataDir, overwriteDir, filename, enabledOnly: true).FirstOrDefault();

    static IEnumerable<PluginFileHit> Hits(Mo2Composition comp, string modsDir, string dataDir, string overwriteDir, string? filename, bool enabledOnly)
    {
        var fn = Path.GetFileName(filename?.Trim() ?? "");
        if (fn.Length == 0) yield break;

        foreach (var (dir, where, enabled) in CandidateFolders(comp, modsDir, dataDir, overwriteDir, enabledOnly))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            PluginFileHit? hit = null;
            try { var p = LooseListings.OnDisk(dir, fn); if (File.Exists(p)) hit = new PluginFileHit(p, where, enabled); }
            catch { /* an inaccessible candidate folder is simply not a hit — never a false 'found' */ }
            if (hit is not null) yield return hit;
        }
    }

    /// <summary>THE layer sequence a filename is searched across, in precedence order; written once because <see cref="LocatePlugin"/> and <see cref="AllPluginFileNames"/> must draw on the same set of places. The label identifies the layer and its state, never a remedy.</summary>
    static IEnumerable<(string dir, string where, bool enabled)> CandidateFolders(
        Mo2Composition comp, string modsDir, string dataDir, string overwriteDir, bool enabledOnly = false)
    {
        yield return (overwriteDir, "overwrite", true);
        foreach (var mod in comp.EnabledMods) yield return (LooseListings.OnDisk(modsDir, mod), $"mod '{mod}' (enabled)", true);
        foreach (var mod in enabledOnly ? [] : comp.DisabledMods) yield return (Path.Combine(modsDir, mod), $"mod '{mod}' (DISABLED)", false);
        foreach (var dir in enabledOnly ? [] : UnlistedModFolders(comp, modsDir))
            yield return (dir, $"mod '{Path.GetFileName(dir)}' (UNLISTED)", false);
        yield return (dataDir, "game Data", true);
    }

    /// <summary>Every plugin filename the install provides, walking <see cref="CandidateFolders"/> — the did-you-mean pool and the declared-master split's is-it-installed discriminant. It lists each folder, so it is read once per call and then asked many times.</summary>
    public static IReadOnlyCollection<string> AllPluginFileNames(
        Mo2Composition comp, string modsDir, string dataDir, string overwriteDir, List<string>? unopened = null)
        // An unopened folder is named, so its absence is not read as "not installed".
        => AllPluginFiles(comp, modsDir, dataDir, overwriteDir, unopened ?? []).Select(h => Path.GetFileName(h.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every plugin file the install holds, one hit per copy, walking <see cref="CandidateFolders"/> in precedence order, so a name's first enabled hit is the copy the game loads; a folder that will not open is added to <paramref name="unopened"/>.</summary>
    public static IEnumerable<PluginFileHit> AllPluginFiles(
        Mo2Composition comp, string modsDir, string dataDir, string overwriteDir, List<string> unopened)
    {
        foreach (var (dir, where, enabled) in CandidateFolders(comp, modsDir, dataDir, overwriteDir))
        {
            if (ListPlugins(dir) is not { } plugins) { unopened.Add(Path.GetFileName(dir)); continue; }
            foreach (var (_, full) in plugins)
                yield return new PluginFileHit(full, where, enabled);
        }
    }

    /// <summary>Mod folders that exist under <paramref name="modsDir"/> but that modlist.txt mentions in NEITHER list; one directory listing, and a missing or inaccessible ModsDir yields nothing.</summary>
    static IEnumerable<string> UnlistedModFolders(Mo2Composition comp, string modsDir)
    {
        if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir)) yield break;
        var listed = new HashSet<string>(comp.EnabledMods, StringComparer.OrdinalIgnoreCase);
        listed.UnionWith(comp.DisabledMods);
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(modsDir); }
        catch { yield break; }
        foreach (var dir in dirs)
            if (!listed.Contains(Path.GetFileName(dir)))
                yield return dir;
    }

    /// <summary>Split declared masters the active order does not satisfy into the two cases whose REMEDIES differ — <c>NotInstalled</c> (install it) and <c>InstalledButInactive</c> (enable it) — the ONE home for the split, discriminated by presence in <paramref name="installedPluginFiles"/>, which is what <see cref="AllPluginFileNames"/> returns.</summary>
    public static (IReadOnlyList<string> NotInstalled, IReadOnlyList<string> InstalledButInactive) SplitUnsatisfiedMasters(
        IReadOnlyCollection<string> installedPluginFiles, IEnumerable<string> unsatisfied)
    {
        var installed = new HashSet<string>(installedPluginFiles, StringComparer.OrdinalIgnoreCase);
        var notInstalled = new List<string>();
        var inactive = new List<string>();
        foreach (var m in unsatisfied)
        {
            // A name is reduced to its FILENAME before it is looked up; a blank one is installed nowhere.
            if (installed.Contains(Path.GetFileName(m?.Trim() ?? ""))) inactive.Add(m);
            else notInstalled.Add(m);
        }
        return (notInstalled, inactive);
    }
}
