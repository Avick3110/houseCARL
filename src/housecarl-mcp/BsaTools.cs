using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Server;

namespace HousecarlMcp;

/// <summary>List, extract and repack Bethesda .bsa archives via <see cref="HousecarlCore.BsaArchive"/>. Repack
/// drives BSArch, whose path comes from <see cref="ToolPathResolver"/>; repack writes into a houseCARL mod folder,
/// extract into a new one or out_path=, not over a file it finds there (docs/architecture/assets.md).</summary>
[McpServerToolType]
public static class BsaTools
{
    [McpServerTool(Name = ToolNames.BsaList, ReadOnly = true, Title = "List a .bsa archive's contents"),
     Description(
         "List the files inside a Bethesda .bsa archive. Returns the archive format + the contained file paths. " +
         "Read-only — extracts nothing. Reads the archive directly (via Mutagen) — no external tool needed. To read a " +
         "file's CONTENTS, use " + ToolNames.BsaExtract + " then read the file.")]
    public static string BsaList(
        [Description("Full path to the .bsa archive to list.")]
            string archive,
        [Description(UnderText + ListText.Paths)]
            ListArg? under = null,
        [Description("Optional. Return only the file count, of the under= matches when given.")]
            bool counts_only = false,
        [Description("Optional. Max characters before the file list is cut with an explicit notice. 0 = the server default (~40k).")]
            int max_chars = 0) => Guard.Tool(ToolNames.BsaList, call =>
    {
        if (string.IsNullOrWhiteSpace(archive)) return ToolAnswer.Refusal("error: no archive given. Pass the full path to the .bsa.");
        try { archive = Path.GetFullPath(archive.Trim().Trim('"')); }
        catch (Exception ex) { return ToolAnswer.Refusal($"error: '{archive}' is not a usable path ({ex.Message})."); }
        if (!File.Exists(archive)) return ToolAnswer.Refusal($"error: no such file: '{archive}'.");
        if (Keep(under, out var selectors, out var notes) is { } bad) return ToolAnswer.Refusal(bad);

        var r = HousecarlCore.BsaArchive.List(archive);
        if (!r.Ran) return ToolAnswer.Refusal("error: " + r.RunError);
        if (!r.Success) return ToolAnswer.Refusal("error: " + r.Raw);   // header-vs-reader file-count mismatch (possible corruption)

        var files = r.Files;
        if (selectors is not null) { (files, var dead) = Tally(selectors, r.Files, archive); notes.AddRange(dead); }
        int cap = Wire.Cap(max_chars);
        var sb = new StringBuilder();
        sb.Append(Path.GetFileName(archive)).Append("  [").Append(r.Format ?? "unknown format").Append("]  ")
          .Append(r.DeclaredCount).Append(" file(s)");
        if (selectors is not null) sb.Append(", ").Append(files.Count).Append(" matching under=");
        AssetWire.AppendSelectorNotes(sb, notes, RenderCap.For(cap, 0));
        if (counts_only) return ToolAnswer.Served(sb.ToString().TrimEnd('\n'));
        if (sb[^1] != '\n') sb.Append('\n');
        int shown = 0;
        foreach (var f in files)
        {
            if (sb.Length >= cap) { sb.Append("  ... [").Append(files.Count - shown).Append(" more omitted at max_chars=").Append(cap).Append("]\n"); break; }
            sb.Append("  ").Append(f).Append('\n'); shown++;
        }
        return ToolAnswer.Served(sb.ToString().TrimEnd('\n'));
    });

    const string UnderText =
        "Optional. Archive path(s) or glob(s) to keep, as asset_status under=: forward or back slashes, any case; " +
        "'*' within one segment, '?' one character, '**' across separators; a plain path keeps that file or " +
        "everything beneath that folder.";

    const string SelectorFix = "pass an archive-relative path or glob such as 'scripts/**/*.pex'";

    /// <summary>The usable under= selectors (null when none were given) and a note per blank or bad one, or the refusal when none is usable.</summary>
    static string? Keep(ListArg? underArg, out List<(string Sel, Func<string, bool> Test)>? tests, out List<string> notes)
    {
        tests = null;
        notes = new();
        var (under, _, _, listErr) = underArg.Read("under", ListKind.Path);
        if (listErr is not null) return listErr;
        if (under is not { Length: > 0 }) return null;
        var usable = new List<(string Sel, Func<string, bool> Test)>();
        foreach (var raw in under)
        {
            var sel = (raw ?? "").Trim();
            if (sel.Length == 0) { notes.Add($"under: an empty selector was skipped; {SelectorFix}."); continue; }
            try { usable.Add((sel, HousecarlCore.AssetGlob.Matcher(sel))); }
            catch (ArgumentException ex) { notes.Add($"under '{sel}': {ex.Message}; {SelectorFix}."); }
        }
        if (usable.Count == 0) return "error: under= holds no usable selector: " + string.Join(" ", notes.Distinct());
        tests = usable;
        return null;
    }

    /// <summary>One pass over the listing: the paths any selector keeps, and a note per selector that kept none.</summary>
    static (IReadOnlyList<string> Kept, List<string> Dead) Tally(List<(string Sel, Func<string, bool> Test)> tests, IReadOnlyList<string> files, string archive)
    {
        var hits = new int[tests.Count];
        var kept = new List<string>();
        foreach (var f in files)
        {
            bool any = false;
            for (int i = 0; i < tests.Count; i++)
                if (tests[i].Test(f)) { hits[i]++; any = true; }
            if (any) kept.Add(f);
        }
        var dead = tests.Where((_, i) => hits[i] == 0)
                        .Select(t => $"under '{t.Sel}' matched no file in '{Path.GetFileName(archive)}' — check the spelling.")
                        .ToList();
        return (kept, dead);
    }

    [McpServerTool(Name = ToolNames.BsaExtract, Title = "Extract a .bsa archive to a folder"),
     Description(
         "Extract a Bethesda .bsa archive's contents, or with under= only the matching files, to a folder so you can read the files. Reads the archive " +
         "directly, compressed archives included; no external tool needed. Without out_path= it unpacks into a new mod " +
         "folder under your mods directory, which needs houseCARL pointed at your MO2 instance. A file already in the " +
         "folder when the call starts is not replaced: a byte-identical one is skipped, and if any file the call would " +
         "write is already there with different contents, or cannot be read, nothing is extracted and each such file is named. The " +
         "archive is never modified.")]
    public static string BsaExtract(
        LoadOrderService svc,
        [Description("Full path to the .bsa archive to extract.")]
            string archive,
        [Description("Optional. Absolute path to the folder to unpack into. Omit for a new houseCARL mod folder under your mods directory; its path is reported.")]
            string? out_path = null,
        [Description("Optional. Extract only the files matching these, as " + ToolNames.BsaList + " under=; matching none is refused." + ListText.Paths)]
            ListArg? under = null) => Guard.Tool(ToolNames.BsaExtract, call =>
    {
        if (string.IsNullOrWhiteSpace(archive)) return ToolAnswer.Refusal("error: no archive given. Pass the full path to the .bsa.");
        try { archive = Path.GetFullPath(archive.Trim().Trim('"')); }
        catch (Exception ex) { return ToolAnswer.Refusal($"error: '{archive}' is not a usable path ({ex.Message})."); }
        if (!File.Exists(archive)) return ToolAnswer.Refusal($"error: no such file: '{archive}'.");
        if (Keep(under, out var selectors, out var notes) is { } bad) return ToolAnswer.Refusal(bad);
        // Matched before any folder is cut, so an empty match refuses with nothing written.
        var matched = new StringBuilder();
        Func<string, bool>? keep = null;
        if (selectors is not null)
        {
            var listed = HousecarlCore.BsaArchive.List(archive);
            if (!listed.Ran) return ToolAnswer.Refusal("error: " + listed.RunError);
            if (!listed.Success) return ToolAnswer.Refusal("error: " + listed.Raw);
            var (kept, dead) = Tally(selectors, listed.Files, archive);
            if (kept.Count == 0)
            {
                var refusal = new StringBuilder($"error: under= matched none of the {listed.Files.Count} file(s) in '{Path.GetFileName(archive)}', so nothing was extracted; check the pattern with {ToolNames.BsaList} under=.");
                AssetWire.AppendSelectorNotes(refusal, notes, RenderCap.For(Wire.DefaultMaxChars, 0));
                return ToolAnswer.Refusal(refusal.ToString());
            }
            notes.AddRange(dead);
            matched.Append(kept.Count).Append(" of ").Append(listed.Files.Count).Append(" file(s) matched under=.");
            AssetWire.AppendSelectorNotes(matched, notes, RenderCap.For(Wire.DefaultMaxChars, 0));
            if (matched[^1] != '\n') matched.Append('\n');
            keep = kept.ToHashSet(StringComparer.Ordinal).Contains;
        }

        string target;
        bool managed = string.IsNullOrWhiteSpace(out_path);
        if (managed)
        {
            if (svc.ConfigPromptOrNull() is { } cfg) return ToolAnswer.Refusal(cfg);   // need ModsDir for the default managed folder
            // Extract names the folder it left behind on failure rather than deleting it, unlike repack below.
            try { target = svc.ResolvePatchModFolder(Path.GetFileNameWithoutExtension(archive) + " (extracted)", into: null, "houseCARL_Extract", naming: null).OutputDir; }
            catch (InvalidOperationException ex) { return ToolAnswer.Refusal("error: " + ex.Message); }
        }
        else
        {
            var given = out_path!.Trim().Trim('"');
            if (PathArguments.NotAbsolute(given, "out_path", "the folder to unpack into", "C:\\work\\extracted") is { } notAbsolute)
                return ToolAnswer.Refusal("error: " + notAbsolute);
            // An absolute path can still be unusable (an embedded NUL, or past the OS length limit); named here rather than thrown at the guard.
            try { target = Path.GetFullPath(given); }
            catch (Exception ex) { return ToolAnswer.Refusal($"error: out_path '{given}' is not a usable path ({ex.Message})."); }
        }

        string residue = managed ? $"\nThe freshly created mod folder was left at '{target}' — delete it or retry into it." : "";
        var r = HousecarlCore.BsaArchive.Unpack(archive, target, keep);
        if (!r.Ran) return ToolAnswer.Refusal("error: " + r.RunError + residue);   // archive couldn't be opened/read
        if (r.Differing is { Count: > 0 } differing)
        {
            var refusal = new StringBuilder("error: ").Append(r.Raw).Append(residue);
            refusal.Append("\n[!] already there (").Append(differing.Count).Append("):");
            // bsa_extract takes no max_chars, so the cut names the count and no parameter to raise.
            static string Cut(int n) => "\n  … [" + n + " more file(s) not shown]";
            var room = RenderCap.For(Wire.DefaultMaxChars, Cut(differing.Count).Length);
            int shown = 0;
            while (shown < differing.Count
                   && room.TryAppend(refusal, "\n  - " + differing[shown].Path + (differing[shown].Unreadable ? " (could not be read)" : "")))
                shown++;
            if (shown < differing.Count) refusal.Append(Cut(differing.Count - shown));
            return ToolAnswer.Refusal(refusal.ToString());
        }
        if (!r.Success)                                          // path-traversal refusal or a mid-extract error
            return ToolAnswer.Refusal("extract FAILED: " + r.Raw + residue);

        var sb = new StringBuilder();
        sb.Append("extracted ").Append(Path.GetFileName(archive)).Append(" → ").Append(target).Append('\n');
        sb.Append(matched).Append(r.Raw).Append('\n');   // e.g. "extracted 5826 file(s)."
        sb.Append(managed
            ? "(a new houseCARL mod folder — read the files you need from it; enable it in MO2 only if you want the loose files in your load order.)"
            : "(read the files you need from that folder.)");
        return ToolAnswer.Served(sb.ToString());
    });

    /// <summary>How the repack lane names its mod folder, for the into= not-found refusal. That name is load-bearing
    /// — the game auto-loads an archive only as &lt;activePluginBasename&gt;.bsa — so a taken stem the caller passed
    /// refuses here rather than being suffixed; a defaulted stem is still suffixed.</summary>
    internal static readonly OutputLocations.RiderNaming RepackNaming = new(
        "patch",
        new OutputLocations.StemRefusal(
            "the .bsa (the game auto-loads an archive only under its plugin's exact basename)",
            "Remove it in MO2, pass patch= a different name, or pass into= to place the archive in an existing houseCARL patch folder."),
        Noun: ".bsa");

    [McpServerTool(Name = ToolNames.BsaRepack, Title = "Pack a folder into a .bsa archive"),
     Description(
         "Pack a folder of loose files into a Bethesda .bsa archive with BSArch, written into a new houseCARL mod " +
         "folder under your mods directory, or with into= an existing houseCARL patch; the response says whether that " +
         "folder still has to be enabled in MO2. The " +
         "source folder is untouched. The .bsa takes its mod folder's name without the 'houseCARL - ' prefix.")]
    public static string BsaRepack(
        LoadOrderService svc,
        ToolPathResolver bridge,
        [Description("Full path to the source folder of loose files to pack (its tree becomes the archive's contents).")]
            string source_folder,
        [Description("Optional. Name for the new mod folder and the .bsa inside it: patch='MyArchive' writes " +
            "'houseCARL - MyArchive\\MyArchive.bsa'. The game loads an archive only under its plugin's exact basename. " +
            "Default: the source folder's name, which gets a _001-style suffix if that name is already taken (a " +
            "'houseCARL - <name>' mod folder exists, or <name>.esp is active); a taken name you pass is refused, not " +
            "suffixed.")]
            string? patch = null,
        [Description("Optional. Archive format: 'sse' (default, Skyrim SE), 'tes5' (Skyrim LE), 'fo4', 'fo4dds', 'sf1', 'sf1dds', 'tes4', 'fo3', 'fnv', 'tes3'.")]
            string? format = null,
        [Description("Optional, default false. Compress the archive. Compression breaks any sounds or voices in it, so leave it false if the folder contains audio.")]
            bool compress = false,
        [Description("Optional. An existing houseCARL patch to place the .bsa into instead of a new folder; the archive takes that folder's name without the 'houseCARL - ' prefix. Pass the patch's plugin filename (found even if you renamed its MO2 folder), or the mod-folder name when two patches share a filename.")]
            string? into = null) => Guard.Tool(ToolNames.BsaRepack, call =>
    {
        if (string.IsNullOrWhiteSpace(source_folder)) return ToolAnswer.Refusal("error: no source_folder given.");
        source_folder = Path.GetFullPath(source_folder.Trim().Trim('"'));
        if (!Directory.Exists(source_folder)) return ToolAnswer.Refusal($"error: no such folder: '{source_folder}'.");
        if (svc.ConfigPromptOrNull() is { } cfg) return ToolAnswer.Refusal(cfg);
        if (bridge.RequireOrPrompt(ToolDependency.Bsarch, out var bsarch) is { } prompt) return ToolAnswer.Refusal(prompt);

        // patch= names the mod FOLDER and the .bsa inside takes that folder's name. A caller who spells the archive
        // itself means that name, so the extension is stripped rather than doubled on the file.
        OutputLocations.RiderFolder rf;
        var stem = patch?.Trim().Trim('"');
        if (stem is not null && stem.EndsWith(".bsa", StringComparison.OrdinalIgnoreCase)) stem = stem[..^4];
        // The resolver refuses patch= beside into= before any folder is cut.
        try { rf = svc.ResolvePatchModFolder(stem, into, new DirectoryInfo(source_folder).Name, RepackNaming); }
        catch (InvalidOperationException ex) { return ToolAnswer.Refusal("error: " + ex.Message); }
        var folder = rf.OutputDir;
        var name = rf.Stem + ".bsa";

        // On any post-allocation failure: an empty fresh folder is deleted, a partial .bsa is kept and named, and a reused into= folder is left alone.
        ToolAnswer Refuse(string msg)
        {
            var left = svc.RemoveOrNameRiderResidue(rf);
            return ToolAnswer.Refusal(left is null ? msg
                : msg + $"\nThe freshly created mod folder at '{left}' still holds a partial archive — delete it or retry with into=.");
        }

        var archive = Path.Combine(folder, name);
        // An archive already at that path is REFUSED, never replaced: on the into= lane every repack resolves to the
        // same filename, and a silent overwrite loses the first archive's contents.
        if (File.Exists(archive))
            return Refuse($"error: '{name}' already exists in that mod folder ('{archive}') — houseCARL won't replace an "
                        + "archive it did not just write. Delete it, or repack into a different folder.");
        // An unknown format token refuses: a typo like 'fo4dd' must not silently pack -sse.
        var fmtFlag = HousecarlCore.BsaArchive.TryFormatFlag(format);
        if (fmtFlag is null)
            return Refuse($"error: unknown format '{format}'. Legal tokens: {HousecarlCore.BsaArchive.FormatTokens}.");
        var r = HousecarlCore.BsaArchive.Pack(bsarch!, source_folder, archive, fmtFlag, compress);
        if (!r.Ran) return Refuse("error: " + r.RunError);
        if (r.CountError is { } mismatch) return Refuse("error: " + mismatch);
        if (!r.Success)
            return Refuse($"repack FAILED: no .bsa written at '{archive}'. Raw BSArch output:\n" + r.Raw + RootSkipNote(r.RootSkipped));

        return ToolAnswer.Served(PackReport(r, name, archive, fmtFlag, compress, rf.CreatedFresh, rf.Standing.State));
    });

    /// <summary>The plugin basenames that load an archive of this stem, as ArchiveDiscovery binds them.</summary>
    static string LoadingPluginNames(string stem)
    {
        const string textures = " - Textures";
        return stem.EndsWith(textures, StringComparison.OrdinalIgnoreCase) && stem.Length > textures.Length
            ? $"'{stem[..^textures.Length]}' or '{stem}' (.esp, .esm or .esl)"
            : $"'{stem}' (.esp, .esm or .esl)";
    }

    /// <summary>The success message for a repack: how many files the archive holds, where it landed, and any root-level files BSArch dropped. <paramref name="state"/> is the folder's modlist.txt standing, read only for an into= folder; both are required so a call site cannot drop them.</summary>
    internal static string PackReport(HousecarlCore.BsaPackResult r, string name, string archive, string fmtFlag, bool compress,
                                      bool freshFolder, HousecarlCore.ModFolderState state)
    {
        var sb = new StringBuilder();
        sb.Append("packed ");
        if (r.Packed is { } packed) sb.Append(packed).Append(" file(s) into ");
        sb.Append(name)
          .Append(" (").Append(fmtFlag.TrimStart('-')).Append(compress ? ", compressed" : ", uncompressed").Append(") → ").Append(archive).Append('\n');
        sb.Append(!freshFolder
            ? "(an existing houseCARL mod folder — " + (HousecarlCore.ModListStanding.EnableFor(state) == HousecarlCore.StepNeed.No
                ? $"it is enabled in MO2 already, so once MO2 picks up the new file ({WriteSentences.MoRefresh}) the game "
                  + $"loads the archive if an active plugin is named {LoadingPluginNames(name[..^4])}"
                : WriteSentences.EnableToUse(state, "the archive")) + ".)"
            : "(a new houseCARL mod folder — enable it in MO2 to use the archive.)");
        // A null count means the format carries no .bsa header, or the header of one that should have been read failed.
        if (r.Packed is null)
            sb.Append(fmtFlag is "-fo4" or "-fo4dds" or "-sf1" or "-sf1dds" or "-tes3"
                ? "\nhouseCARL reads file counts from .bsa headers only, so this archive's contents were not counted or checked against the source."
                : $"\nWARNING: '{name}' was written but houseCARL could not read its .bsa header, so its contents were not counted or checked against the source — list it before relying on it.");
        else if (r.Expected is null)
            sb.Append("\nThe source folder could not be fully scanned, so this archive's contents were not checked against it — list it before relying on it.");
        sb.Append(RootSkipNote(r.RootSkipped));
        if (compress) sb.Append("\nNOTE: compressed — any sounds/voices in it will not work in-game (BSArch limitation).");
        return sb.ToString();
    }

    /// <summary>The sentence naming the source-root files BSArch dropped, or empty when there were none.</summary>
    static string RootSkipNote(IReadOnlyList<string> rootSkipped) =>
        rootSkipped.Count == 0 ? ""
            : $"\n{rootSkipped.Count} file(s) at the source folder's root were NOT archived — BSArch packs only files " +
              "under a subfolder, so move them into one and repack if they belong in the archive.";
}
