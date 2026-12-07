using System.ComponentModel;
using System.Text;
using System.Text.Json;
using HousecarlCore;
using ModelContextProtocol.Server;

namespace HousecarlMcp;

/// <summary>Reads the data values inside one or many Skyrim meshes (.nif) — header and version, the block census,
/// each shape, the node tree and the header string table, resolved through MO2's VFS to the winning copy with one
/// load-order resolution for the whole batch; contract in docs/architecture/nif.md.</summary>
[McpServerToolType]
public static class NifTools
{
    static readonly string[] KnownSections = { "shapes", "partitions", "alpha", "paths", "shader", "strings", "nodes", "bones" };

    /// <summary>The "(known: …)" hint the unrecognized-section warning and the all-unrecognized error share.</summary>
    internal static readonly string KnownSectionsHint =
        "known: " + string.Join(", ", KnownSections) + ", all — no 'textures' section; " +
        "embedded texture-set slot paths are under 'shapes' (detail) and 'paths' (with effect-shader textures and the " +
        "root node's own HDT-SMP and BODYTRI strings); a child node's extra data and a behaviour graph are under 'strings'";

    [McpServerTool(Name = ToolNames.NifInspect, ReadOnly = true, Title = "Inspect the data values inside one or many Skyrim meshes (.nif)"),
     Description(
         "Read the data values inside Skyrim meshes (.nif), beneath NifSkope: one mesh, a list, or every mesh a mod " +
         "ships, loose or in its archives, in one call. Select as " + ToolNames.AssetStatus + " does: paths= (Data " +
         "paths, or a .nif on disk by full path, read as that file), under= (folder or glob), provider= (which files) " +
         "and formids= (an NPC's FaceGen head mesh). Each Data path is read from the copy the game uses through MO2's " +
         "virtual file system, or the copy source_provider= names: provider=X picks the meshes, provider=X " +
         "source_provider=X reads that mod's own copies.\n\n" +
         "The default summary per mesh: the header version and whether it is a Skyrim SE stream, the block census, any " +
         "unknown blocks (named, never dropped), and the shape names. sections= adds detail. Data values only: " +
         "geometry and visual content are not read.\n\n" +
         "Use it for 'what shapes / bones / textures / partitions / alpha does this mesh have', 'does it glow / use " +
         "soft lighting / subsurface skin / env-mapping', a facegen mesh's baked shape names and tint path, a " +
         "skeleton's bone names, or a dark-face mesh's flags, alpha and partitions. " + ToolNames.AssetStatus +
         " says which mod's copy wins; sections=paths names the winner of each file the mesh names.\n\n" +
         "Select — paths= | under= | provider= | formids=; one is required, and they compose.\n" +
         "Source — source_provider= (empty = the VFS winner).\n" +
         "Project — sections= (empty = the summary).\n" +
         "Transport — limit=, offset=, counts_only=, format=, max_chars=, to_file=. One block per mesh, then the " +
         "[accounting] line (a census or to_file= manifest has none); an answer past max_chars is written whole to a results file it names.\n\n" +
         "A per-path failure (absent, a source_provider= name nothing provides, a mesh the library refuses, a " +
         "malformed FormID) is that path's row and the rest still read; an unreadable archive is named once. " +
         "Read-only; " + ToolNames.NifSet + " is the write counterpart.")]
    public static string NifInspect(
        LoadOrderService svc,
        [Description("The meshes to read, in the order given: Data paths, e.g. " +
                     "'meshes\\actors\\character\\facegendata\\facegeom\\Skyrim.esm\\00000007.nif' or " +
                     "'meshes\\armor\\iron\\cuirass_1.nif', forward or back slashes, each read from its winning copy, " +
                     "loose or in an archive; or the full path to a .nif file on disk ('C:\\work\\out\\head.nif'), read " +
                     "as the file it resolves to, with no winner and no providers; one inside the mods tree also names " +
                     "its Data path. A Data path with a '..' segment, or a drive-relative " +
                     "path, is an error on that path, never normalized. Optional when under=, provider= or formids= is given." + ListText.Paths)]
            ListArg? paths = null,
        [Description("Optional. Data-relative folder or glob selector(s), as " + ToolNames.AssetStatus + " under=: every " +
                     ".nif the load order provides beneath it, loose and in archives, e.g. 'meshes/armor/iron' or " +
                     "'meshes/**/*cloak*.nif'. Matches come after paths= and formids=, sorted, duplicates dropped; a " +
                     "matched file that is not a .nif is left out and counted in a note. With provider=, only that " +
                     "provider's files." + ListText.Paths)]
            ListArg? under = null,
        [Description("Optional. WHICH meshes: one provider, as " + ToolNames.AssetStatus + " provider= spells it (an " +
                     "enabled mod folder, 'overwrite', 'Data', or one active archive's filename). Alone, every .nif it " +
                     "ships; with under=, only those beneath the selectors; beside paths= or formids= alone, it selects nothing. A name not in the active load order is " +
                     "refused. Each mesh is still read from its winning copy, and a note counts the ones another " +
                     "provider wins: that is source_provider=.")]
            string? provider = null,
        [Description(FileExclusion.Text)]
            ListArg? exclude = null,
        [Description("Optional. NPC FormID(s) whose FaceGen head mesh to read: " +
                     "'Meshes\\actors\\character\\facegendata\\facegeom\\<defining master>\\00<6 hex>.nif' (Mutagen's spelling) is " +
                     "derived and read like any other path. 'XXXXXX:Plugin.esp', or the runtime form the game or " +
                     "console prints ('FE012800', '0501A51A'). The mesh is the one every FaceGen tool names: a " +
                     "Traits-templated NPC reads its template root's head, an NPC a SkyPatcher visual-style line " +
                     "draws from another NPC reads that NPC's (the line on its face line), and an NPC with no FaceGen pair is an " +
                     "error row per reason (a leveled template's pairless member or broken chain entry beside the " +
                     "other members' heads); a malformed FormID is one error row. The folder is the plugin that defines that NPC, never " +
                     "the conflict winner. Only the head mesh is read: the face tint is a texture, counted in a note " +
                     "(" + ToolNames.AssetStatus + " formids= reads both). Derived paths come after paths=, in the order given." + ListText.FormIds)]
            ListArg? formids = null,
        [Description("Optional. Detail sections beyond the summary: any of 'shapes', 'partitions', 'alpha', " +
                     "'paths', 'shader', 'strings', 'nodes', 'bones', or 'all'; comma-, space- or JSON-array-separated " +
                     "(e.g. [\"shapes\",\"shader\"]). Per shape unless noted: 'shapes' the shape name, the NiAVObject " +
                     "flags (hex, decoded by deviation from the type's documented default plus the 0x80000 bit) and " +
                     "scale, with that shape's partitions, alpha, texture-set paths and bone count inline, and a " +
                     "'shared:' line naming each alpha, shader, texture-set or BSDismember skin-instance block other shapes link " +
                     "too (a " + ToolNames.NifSet + " edit to it changes them all); 'partitions' " +
                     "the BSDismember partitions (decoded to SBP_* names); 'alpha' the alpha property (blend / test / " +
                     "threshold), with '(shared with ...)' naming the other shapes on a shared block; 'paths' one line per site, in the line " + ToolNames.AssetStatus +
                     " links=true prints (which lists each file once, at its first site): each texture-set slot " +
                     "holding a non-blank string (with the slot's label on a Skyrim-layout shader: its name where the " +
                     "shader reads it, 'unsettled' where no source settles whether it does, 'not read' where it never " +
                     "loads it), each effect-shader " +
                     "texture, and the root node's own HDT-SMP physics XML and BODYTRI strings (not a child node's, " +
                     "a behaviour graph or a sky-shader texture; the first two are in 'strings'), under each " +
                     "the Data path it names with the load order's winner, ABSENT (with the reason when MO2 hides the " +
                     "copy), or, at a 'not read' slot nothing provides, 'not read' rather than ABSENT, or, when it names " +
                     "none, why. " + AssetWire.FaceTintLinkWords + " The links are read from the copy read, and each standing is the " +
                     "load order's; " +
                     "'shader' the shader property (block type, '(shared with ...)' as for alpha, the shader type such as SkinTint / FaceTint / " +
                     "HairTint / EnvironmentMap / Parallax, the SLSF1+SLSF2 flags by name, and on a Skyrim-layout " +
                     "shader the lighting values: emissive colour and multiple, glossiness, specular strength and " +
                     "colour, alpha; anything not reported is named with its reason, either the library does not " +
                     "read it for that block type or the mesh has another game's layout); 'bones' the bone names; " +
                     "'nodes' the node tree per mesh, with the same flag decode; 'strings' the header string table " +
                     "per mesh. There is no 'textures' section: texture-set paths are under 'shapes' and 'paths'. " +
                     "Applies to every mesh in the call; unrecognized tokens are reported. Empty = the summary.")]
            string sections = "",
        [Description("Optional. WHOSE copy of each Data path is read, instead of the VFS winner: " +
                     ProviderNameSentence + ", so a donor mod can be read without enabling it; the response then " +
                     "says the game is not loading that copy. A name that provides no copy of a mesh is that path's " +
                     "own miss, listing the providers that do; the rest still read. Applies to every Data path; a " +
                     "file on disk is read as itself. With formids=, a mod folder's own plugins are read after the active order, so a donor's NPC " +
                     "names its head. Empty = the winner.")]
            string source_provider = "",
        [Description("Optional. Max meshes this call reads and renders, from offset=, in selection order. 0 = no limit. " +
                     "to_file= and counts_only= ignore it and cover the whole selection.")]
            int limit = 0,
        [Description("Optional. Where in the selection this call starts reading, for paging. 0 = the beginning.")]
            int offset = 0,
        [Description("Optional. Return totals instead of one block per mesh: how many read and how many did not (absent " +
                     "among them), read loose, from an archive or as a file on disk, Skyrim SE streams or not, and " +
                     "meshes with unknown blocks, over the whole selection, with no [accounting] line. Every mesh is still read.")]
            bool counts_only = false,
        [Description("Optional. 'text' (default) | 'json' (one row per mesh, machine-readable: the summary as fields and " +
                     "the requested sections as their text, accounting in-band; a census or to_file= manifest carries none).")]
            string? format = null,
        [Description("Optional. Character ceiling on the whole response: the mesh whose block would cross it is not " +
                     "written, and the read result (the window under limit=) is written whole to a file in the " +
                     "server's results directory, which the response names. A mesh is shown whole or not at all; in " +
                     "text, one too wide for the response even alone is replaced by a notice naming the max_chars " +
                     "that shows it (format=json names no number: its rows stop before it). 0 = the server default (~40k).")]
            int max_chars = 0,
        [Description("Optional. Write the complete result to this absolute .jsonl path (line 1 = manifest, then one row " +
                     "per mesh, the format=json rows) and render only the manifest inline. It covers the whole " +
                     "selection: limit= does not narrow it. Re-enter it via paths=[\"@<path>\"]; its identity column is 'path'. In row_schema a key without '?' is on every row, and 'key?' is on only some rows." + ToFileText.Replaces)]
            string? to_file = null,
        [Description("Retired: renamed paths=, the one name for a list of file paths on every file tool. A call passing this is refused.")]
            JsonElement? mesh_paths = null,
        [Description("Retired: renamed formids=, as " + ToolNames.AssetStatus + " spells it. A call passing this is refused.")]
            JsonElement? npc = null) => Guard.Tool(ToolNames.NifInspect, call =>
    {
        bool json = Wire.WantsJson(format, out var ferr);
        if (ferr is not null) return ToolAnswer.Refusal(ferr);
        // A JSON null is no value, as unset is.
        if (mesh_paths is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
            return ToolAnswer.Refusal(json, "error: mesh_paths= is now paths= — pass the same list as paths=.");
        if (npc is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
            return ToolAnswer.Refusal(json, "error: npc= is now formids= — pass the same FormIDs as formids=.");
        // Every list through the one door; a formids= artifact is epoch-checked before any NPC is read.
        var pathsIn = paths.Read("paths", ListKind.Path);
        var underIn = under.Read("under", ListKind.Path);
        var idsIn = formids.Read("formids", ListKind.FormId);
        if ((pathsIn.Error ?? underIn.Error ?? idsIn.Error) is { } listErr) return ToolAnswer.Refusal(json, listErr);
        var window = new RowWindow(offset, limit);
        if (window.Error is { } badWindow) return ToolAnswer.Refusal(json, badWindow);

        var toFile = to_file?.Trim();
        bool wantFile = toFile is { Length: > 0 };
        if (wantFile)
        {
            if (Artifacts.ValidateToFile(toFile!, svc.ResultsDir) is { } verr) return ToolAnswer.Refusal(json, verr);
            if (counts_only) return ToolAnswer.Refusal(json, Artifacts.CountsOnlyWithToFile);
            if (offset > 0)
                return ToolAnswer.Refusal(json, "error: to_file= captures the COMPLETE result (the artifact is never a " +
                                         "window), so offset= has nothing to page — drop offset=.");
        }
        // A census covers the whole selection, so there is no selection window for offset= to move.
        if (counts_only && offset > 0) return ToolAnswer.Refusal(json, "error: " + ReadSentences.NoOffsetOnCountTable("counts_only=", hasTable: false));

        // Each paths= entry is a file on disk (a full path) or a Data path; a blank one answers as its own row.
        var entries = new List<(string Path, bool OnDisk)>();
        foreach (var raw in pathsIn.Tokens ?? Array.Empty<string>())
        {
            var p = (raw ?? "").Trim().Trim('"');
            entries.Add((p, p.Length > 0 && Path.IsPathFullyQualified(p)));
        }
        var ids = (idsIn.Tokens ?? Array.Empty<string>()).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList();
        var underTokens = underIn.Tokens ?? Array.Empty<string>();
        bool anyPath = entries.Any(e => e.Path.Length > 0);
        if (!anyPath && ids.Count == 0 && underTokens.Length == 0 && string.IsNullOrWhiteSpace(provider))
        {
            if (entries.Count > 0)
                return ToolAnswer.Refusal(json, "error: paths contains only empty/blank entries. Pass Data-relative mesh paths (e.g. 'meshes\\armor\\iron\\cuirass_1.nif') or the full path to a .nif on disk.");
            if (idsIn.Tokens is { Length: > 0 })
                return ToolAnswer.Refusal(json, "error: formids contains only empty/blank entries. Pass NPC FormIDs (e.g. '01A51A:Dawnguard.esm').");
            return ToolAnswer.Refusal(json, "error: nothing to inspect. Pass paths= (Data-relative mesh paths, e.g. 'meshes\\armor\\iron\\cuirass_1.nif', or a .nif on disk by full path), under= (a folder or glob), provider= (a mod or archive) or formids= (NPC FormIDs, whose FaceGen head mesh is derived).");
        }

        var (want, unknownTokens) = ParseSections(sections);
        // Sections requested but none resolved: fail rather than render the summary as if that were the answer.
        if (SectionsError(want, unknownTokens) is { } sectionsErr) return ToolAnswer.Refusal(json, sectionsErr);

        // The load order is read for any Data path or selector, and for the paths section's links; files on disk alone need none.
        bool needView = entries.Any(e => !e.OnDisk) || ids.Count > 0 || underTokens.Length > 0
                        || !string.IsNullOrWhiteSpace(provider) || want.Contains("paths") || FileExclusion.Given(exclude);
        if (needView && svc.ConfigPromptOrNull() is { } prompt) return ToolAnswer.Refusal(json, prompt);
        if (idsIn.Demand is { } demand && svc.CaptureView().Stamp.Epoch is var epoch && demand.Epoch != epoch)
            return ToolAnswer.Refusal(json, "error: " + RecordReads.ArtifactEpochMismatch(demand, epoch));
        var (exclusion, exErr) = FileExclusion.Read(exclude, svc);
        if (exErr is not null) return ToolAnswer.Refusal(json, exErr);

        // A token that is not a FormID is that token's own error row, whatever the door threw.
        var door = ids.Count > 0 ? FormIdDoor.For(svc) : null;
        var seeds = ids.Select(raw => FaceGenSeed.Parse(door!, raw, "Expected 'XXXXXX:Plugin.esp' or a runtime FormID.")).ToList();

        return NifBatch.Run(svc, new NifBatch.Call(entries, underTokens, provider, seeds, source_provider, want, unknownTokens,
                                                   needView, pathsIn, underIn, idsIn, wantFile ? RowWindow.All : window, counts_only, json,
                                                   Wire.Cap(max_chars), wantFile ? toFile : null, exclusion));
    });

    /// <summary>Parse <c>sections=</c> into the recognized set plus the unrecognized tokens, which are surfaced rather
    /// than ignored; the JSON-array-as-string form an MCP client sends parses too, and is pinned by NifSectionsParseTests.</summary>
    internal static (HashSet<string> Want, IReadOnlyList<string> Unknown) ParseSections(string sections)
    {
        var want = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknown = new List<string>();
        foreach (var raw in (sections ?? "").Split(new[] { ',', ' ', ';', '\t', '[', ']', '"', '\'' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Equals("all", StringComparison.OrdinalIgnoreCase)) { foreach (var s in KnownSections) want.Add(s); }
            else if (Array.Exists(KnownSections, s => s.Equals(raw, StringComparison.OrdinalIgnoreCase))) want.Add(raw.ToLowerInvariant());
            else unknown.Add(raw);
        }
        return (want, unknown);
    }

    /// <summary>The error for a call that requested sections where none resolved; null when the request is fine.</summary>
    internal static string? SectionsError(HashSet<string> want, IReadOnlyList<string> unknown)
        => want.Count == 0 && unknown.Count > 0
            ? $"error: no recognized section(s) in sections — unrecognized: {string.Join(", ", unknown)}  " +
              $"({KnownSectionsHint}). Pass one or more known sections, or omit sections= for the summary only."
            : null;

    [McpServerTool(Name = ToolNames.NifSet, Title = "Write a whitelisted data value into a Skyrim mesh (.nif)"),
     Description(
         "Write one whitelisted data value into a Skyrim SE mesh (.nif), beneath NifSkope, and verify it before " +
         "anything lands. The write counterpart to " + ToolNames.NifInspect + ", which reads the values this edits. " +
         "To make a different existing copy win instead of editing " +
         "one, use " + ToolNames.Place + ".\n\n" +
         "It edits source_provider='s copy, else into='s own, else " +
         "the VFS winner, then checks that the edit changed only the op's blocks/header (sharers: see op=), that a reload reads the new " +
         "value, and that the census and SE stream are intact. The save can change other blocks too: the answer names " +
         "each; an empty, unreadable or dangling root list is refused. A failed check writes nothing and says why. A " +
         "passed check proves the value landed, not that the face or armour renders right: geometry, .dds pixels " +
         "and the render stay unseen, so report the render unverified until checked in game.\n\n" +
         "By default the verified mesh is written at the same path into a new houseCARL MO2 mod folder, originals " +
         "untouched; a BSA-packed source becomes a loose override. A new folder registers at MO2's highest " +
         "priority, so enabling it makes the edit win; an into= folder's response says, from its standing in MO2's list (unlisted ones register highest), whether it must still be enabled or sorted above a loose winner. Neither folder beats a winner in MO2's overwrite folder, which no mod " +
         "out-ranks. in_place=true instead overwrites the chosen loose copy (the winner, or the copy " +
         "source_provider= names) where it sits, with no backup; an edited shadowed copy still loses. Data " +
         "values only: never geometry, vertices or .dds pixels.\n\n" +
         "Select — paths= (the one mesh) x target= (what inside it the op edits).\n" +
         "Source — source_provider= (empty = winner, or into='s own copy).\n" +
         "Act — op= names the write; its operands are new_name=, flags=, scale=, body_part_id= [+ partition_index=], " +
         "alpha_flags= / alpha_threshold=, path= [+ texture_slot=] (set_path with no slot is the header-string " +
         "form), and shader_value= + value=.\n" +
         "Lane — patch= | into= on the default lane, or in_place= + acknowledge=.")]
    public static string NifSet(
        LoadOrderService svc,
        // Built from OpList so a shipped op cannot go missing from the tool schema a caller reads.
        [Description("The write op, one of: " + OpList + ". rename_shape / rename_node: retitle a baked shape or " +
                     "node (the facegen head-part EditorID case). set_flags: NiAVObject flags on a shape or node " +
                     "(e.g. the 0x80000 head/hair bit). set_scale. set_partition: a BSDismember body-part id " +
                     "(body_part_id [+ partition_index]). set_alpha: the alpha_flags word and/or alpha_threshold " +
                     "(the hair 0x12ED / hairline 0x12EE class). set_path: swap an asset reference, two forms: with " +
                     "texture_slot it swaps that BSShaderTextureSet slot on the named shape (the FaceTint slot 6, or " +
                     "skin slots 0/1); with no texture_slot it swaps the header string target= names (the .bgsm " +
                     "material, .tri / BODYTRI and physics-xml references sections=strings lists). " +
                     "set_shader_value: a shader lighting value (shader_value + value), the plastic-looking armour or " +
                     "over-bright glow fix; not the NiAlphaProperty, which is set_alpha. set_alpha, set_partition, " +
                     "set_shader_value and set_path with a slot edit a block the shape links, and other shapes can link " +
                     "the same block: each of them changes too, as in NifSkope, and the answer names each (" +
                     ToolNames.NifInspect + " sections=shapes lists a shape's shared blocks). An op that does not apply to " +
                     "what target= names, such as set_partition on a shape with no BSDismember skin instance, is " +
                     "refused with nothing written. A value the target already reads is refused as already there, with " +
                     "nothing written; the refusal names the copy read, except set_path's header-string form, which " +
                     "names none.")]
            string op,
        [Description("What the op edits, as " + ToolNames.NifInspect + " shows it. For most ops the name of a " +
                     "shape or node; for a rename the old name; for set_path without texture_slot the header string " +
                     "to replace, exactly as sections=strings prints it (case-sensitive). A target the mesh does not " +
                     "carry is refused with nothing written. A shape or node name more than one block answers to is " +
                     "refused as ambiguous rather than written to the first match; several blocks referencing the " +
                     "same header string all move together. A path the mesh already holds merges the two strings: " +
                     "every reference to target moves onto it and target leaves the table, so sections=strings then " +
                     "lists one entry fewer, renumbered. Two kinds of header string cannot be swapped: a shape's " +
                     "or node's name (use rename_shape or rename_node, which refuse a name already in use), and the " +
                     "key an extra-data block is looked up by (swapping it would hide the block; pass the block's " +
                     "value instead).")]
            string target,
        [Description("The one mesh to edit, as a one-entry list of its Data path, e.g. " +
                     "[\"meshes\\actors\\character\\facegendata\\facegeom\\Skyrim.esm\\00000007.nif\"]. Forward or back " +
                     "slashes. A second entry is refused: one mesh per call. The mesh must be a Skyrim SE stream (user " +
                     "12 / stream 100); another game's mesh (LE, FO4, Starfield) is refused." + ListText.Paths)]
            ListArg? paths = null,
        [Description("rename_shape / rename_node: the new name.")] string new_name = "",
        [Description("set_flags: the NiAVObject flags value — hex ('0x800000E') or decimal.")] string flags = "",
        [Description("set_scale: the scale, e.g. '1.0'.")] string scale = "",
        [Description("set_partition: the BSDismember body-part id, e.g. '32' (SBP_32_BODY).")] string body_part_id = "",
        [Description("set_partition: which partition to change when a shape has more than one (0-based). Omit if it has exactly one.")] string partition_index = "",
        [Description("set_alpha: the 16-bit alpha flags word — hex ('0x12ED') or decimal. Optional if only changing the threshold.")] string alpha_flags = "",
        [Description("set_alpha: the alpha test threshold, 0-255. Optional if only changing the flags word.")] string alpha_threshold = "",
        [Description("set_path: the BSShaderTextureSet slot index (0 diffuse, 1 normal, 6 tint/skin/detail, ...), " +
                     "the binary index " + ToolNames.NifInspect + " prints. NifSkope numbers the same slot one " +
                     "higher (binary 6 is its slot 7). The '(Name)' a read prints beside a slot is derived from the " +
                     "shader type and SLSF flags, not the index (slot 2 may be glow, skin subsurface or soft " +
                     "lighting), so pass the number, never the name. On a head shape slot 6 is the per-NPC FaceTint " +
                     ".dds and slots 0/1 are the base skin diffuse and normal. Omit to swap the header string " +
                     "target= names instead.")] string texture_slot = "",
        [Description("set_path: the new path: a Data-relative texture (e.g. " +
                     "'textures\\...\\facetint\\Mod.esp\\00000ABC.dds') with texture_slot, or the replacement header " +
                     "string (a .bgsm material, a .tri, a physics xml) without it. A head's slot 6 is tidiness, not a face " +
                     "fix: the game builds the tint path from the face's key (the defining master's folder and the " +
                     "local id; a Traits-templated NPC's template root, or the NPC a SkyPatcher visual-style line " +
                     "draws it from) and loads that .dds, not this " +
                     "string, so after a renumber or a copy onto another FormKey rename or place both the head .nif and " +
                     "the .dds at the new key; rewriting " +
                     "slot 6 only keeps the mesh consistent for NifSkope and Outfit Studio. Slots 0/1: a head mesh " +
                     "hardcoding the vanilla skin under a per-race body framework is the face-versus-body mismatch, " +
                     "not the dark-face bug; NPC Facegen Patcher rewrites a whole mod's meshes faster. Causes and " +
                     "repairs by class: " + ReadSentences.FaceGenDocUrl + ".")] string path = "",
        [Description("set_shader_value: which lighting value — 'glossiness', 'specular_strength', 'specular_color', 'emissive_color', 'emissive_multiple', or 'alpha'.")] string shader_value = "",
        [Description("set_shader_value: the new value: one number for a scalar ('30'), or three comma-separated components for a colour ('1,0.5,0.25'). Colours and alpha are conventionally 0-1, not 0-255; a value outside that is written as asked, with a warning.")] string value = "",
        [Description("Optional. Edit a specific provider's copy instead of the VFS winner: " +
                     ProviderNameSentence + "; a copy the game is not loading is stated on the default lane, and " +
                     "in_place refuses one the active order as read does not hold (an unticked mod, an archive no " +
                     "plugin loads, an enabled mod's folder that would not list), unless the value is already there (see op=). Empty = the winner, or the " +
                     "into= folder's own copy when it holds this mesh; '" + AssetSourceChoice.WinnerToken + "' starts " +
                     "again from the winner.")]
            string source_provider = "",
        [Description("Optional. Base name for the new mod folder the edited mesh is written into (default 'houseCARL_NifEdit'); auto-suffixed if taken. Refused with into=; ignored with in_place=true.")]
            string patch = "",
        [Description("Optional. Write into an existing houseCARL-owned mod folder instead of a fresh one. When it already holds this mesh, its copy is the one edited; another copy source_provider= names replaces it instead, and the answer says so unless the bytes were the same. Not with in_place.")]
            string into = "",
        [Description("Optional, default false. Overwrite the chosen loose copy (the winner, or the copy source_provider= names) where it sits instead of writing a new folder, with no backup; editing a shadowed copy leaves the game loading the winner. Needs acknowledge=true on the first in-place edit of a mesh. Omit to write a new override and leave the original untouched.")]
            bool in_place = false,
        [Description("Optional, default false. Confirms the one-time in-place trade-off for this file: needed only on the first in-place edit of a given mesh, and not again once one has landed; a call that is refused records nothing, so it may be needed again. It waives the consent to overwrite the original only, never the mesh verification.")]
            bool acknowledge = false,
        [Description("Retired: renamed paths=, the one name for a list of file paths on every file tool. A call passing this is refused.")]
            JsonElement? mesh_path = null) => Guard.Tool(ToolNames.NifSet, call =>
    {
        if (svc.ConfigPromptOrNull() is { } prompt) return ToolAnswer.Refusal(prompt);
        // With in_place= the service refuses into= first and names patch= in what to drop with it.
        if (!in_place && LaneSentences.PatchIntoFolderRefusal(patch, into, "edited mesh") is { } patchInto)
            return ToolAnswer.Refusal("error: " + patchInto);
        if (mesh_path is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
            return ToolAnswer.Refusal("error: mesh_path= is now paths= — pass paths=[\"<the mesh path>\"].");
        var pathsIn = paths.Read("paths", ListKind.Path);
        if (pathsIn.Error is { } listErr) return ToolAnswer.Refusal(listErr);
        var meshes = (pathsIn.Tokens ?? Array.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        if (meshes.Count == 0) return ToolAnswer.Refusal("error: paths is empty. Pass the Data-relative path of the one mesh to edit, e.g. paths=[\"meshes\\armor\\iron\\cuirass_1.nif\"].");
        if (meshes.Count > 1)
            return ToolAnswer.Refusal($"error: paths names {meshes.Count} meshes, and {ToolNames.NifSet} edits one per call — pass one, e.g. paths=[\"{meshes[0]}\"], and call again for each of the others.");
        var meshPath = meshes[0];
        if (string.IsNullOrWhiteSpace(op)) return ToolAnswer.Refusal("error: op is empty. Pass one of: " + OpList + ".");
        if (string.IsNullOrWhiteSpace(target)) return ToolAnswer.Refusal("error: target is empty. Pass the shape/node NAME the op edits (from " + ToolNames.NifInspect + ").");

        var (built, buildErr) = BuildOp(op.Trim(), target.Trim(), new_name, flags, scale, body_part_id, partition_index, alpha_flags, alpha_threshold, texture_slot, path, shader_value, value);
        if (buildErr is not null) return ToolAnswer.Refusal("error: " + buildErr);

        var data = svc.NifSet(meshPath, new[] { built! },
            string.IsNullOrWhiteSpace(source_provider) ? null : source_provider,
            string.IsNullOrWhiteSpace(patch) ? null : patch,
            string.IsNullOrWhiteSpace(into) ? null : into,
            in_place, acknowledge);
        return ToolAnswer.Outcome(data.State != NifSetState.Refused, NifSetWire.Render(data));
    });

    /// <summary>Turn the flat tool params into one <see cref="NifSetOp"/>, or a named error before the value reaches the
    /// service; numeric params are strings so an omitted one is distinguishable from a real 0.</summary>
    static (NifSetOp? Op, string? Error) BuildOp(string op, string target,
        string newName, string flags, string scale, string bodyPartId, string partitionIndex, string alphaFlags, string alphaThreshold, string textureSlot, string path,
        string shaderValue, string value)
    {
        switch (op.ToLowerInvariant())
        {
            case "rename_shape": return (new NifSetOp(NifSetOpKind.RenameShape, target, NewName: newName), null);
            case "rename_node": return (new NifSetOp(NifSetOpKind.RenameNode, target, NewName: newName), null);
            case "set_flags":
                if (!TryParseUInt(flags, out var fv)) return (null, $"set_flags needs a flags value (hex '0x800000E' or decimal); got '{flags}'.");
                return (new NifSetOp(NifSetOpKind.SetFlags, target, Flags: fv), null);
            case "set_scale":
                if (!float.TryParse(scale, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sc))
                    return (null, $"set_scale needs a numeric scale; got '{scale}'.");
                return (new NifSetOp(NifSetOpKind.SetScale, target, Scale: sc), null);
            case "set_partition":
                if (!int.TryParse(bodyPartId, out var bp)) return (null, $"set_partition needs a numeric body_part_id; got '{bodyPartId}'.");
                int? pidx = null;
                if (!string.IsNullOrWhiteSpace(partitionIndex)) { if (!int.TryParse(partitionIndex, out var pi)) return (null, $"partition_index must be a number; got '{partitionIndex}'."); pidx = pi; }
                return (new NifSetOp(NifSetOpKind.SetPartition, target, BodyPartId: bp, PartitionIndex: pidx), null);
            case "set_alpha":
                ushort? af = null; byte? at = null;
                if (!string.IsNullOrWhiteSpace(alphaFlags)) { if (!TryParseUInt(alphaFlags, out var afu) || afu > ushort.MaxValue) return (null, $"alpha_flags must be a 16-bit value (hex '0x12ED' or decimal); got '{alphaFlags}'."); af = (ushort)afu; }
                if (!string.IsNullOrWhiteSpace(alphaThreshold)) { if (!byte.TryParse(alphaThreshold, out var atb)) return (null, $"alpha_threshold must be 0-255; got '{alphaThreshold}'."); at = atb; }
                if (af is null && at is null) return (null, "set_alpha needs alpha_flags and/or alpha_threshold.");
                return (new NifSetOp(NifSetOpKind.SetAlpha, target, AlphaFlags: af, AlphaThreshold: at), null);
            case "set_path":
                if (string.IsNullOrWhiteSpace(path)) return (null, "set_path needs a path.");
                // No texture_slot = the header-string form: target IS the string to replace.
                if (string.IsNullOrWhiteSpace(textureSlot))
                    return (new NifSetOp(NifSetOpKind.SetPath, target, Path: path), null);
                if (!int.TryParse(textureSlot, out var slot))
                    return (null, $"set_path's texture_slot must be a number; got '{textureSlot}'. Omit it entirely to swap a header string instead (target = the string as {ToolNames.NifInspect} sections=strings prints it).");
                return (new NifSetOp(NifSetOpKind.SetPath, target, TextureSlot: slot, Path: path), null);
            case "set_shader_value":
            {
                if (string.IsNullOrWhiteSpace(shaderValue)) return (null, $"set_shader_value needs a shader_value ({NifService.ShaderValueList}).");
                if (NifService.ShaderValueProperty(shaderValue) is null)
                    return (null, $"unknown shader_value '{shaderValue}'. Use one of: {NifService.ShaderValueList}.");
                if (string.IsNullOrWhiteSpace(value)) return (null, "set_shader_value needs a value — one number for a scalar, or 'r,g,b' for a colour.");
                // Parsed to a bare list here; the arity is checked in core against the library's own property type.
                var parts = value.Split(new[] { ',', ' ', ';', '[', ']' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var nums = new List<float>(parts.Length);
                foreach (var p in parts)
                {
                    if (!float.TryParse(p, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f))
                        return (null, $"set_shader_value: '{p}' in value is not a number. Pass one number for a scalar, or 'r,g,b' for a colour.");
                    nums.Add(f);
                }
                if (nums.Count == 0) return (null, "set_shader_value needs a value — one number for a scalar, or 'r,g,b' for a colour.");
                return (new NifSetOp(NifSetOpKind.SetShaderValue, target, ShaderValue: shaderValue.Trim(), ShaderNumbers: nums), null);
            }
            default:
                return (null, $"unknown op '{op}'. Use one of: {OpList}.");
        }
    }

    /// <summary>The op names in one place, so no refusal message can carry a stale list.</summary>
    internal const string OpList = "rename_shape, rename_node, set_flags, set_scale, set_partition, set_alpha, set_path, set_shader_value";

    /// <summary>How a provider is named, shared by the inspect and set source_provider= descriptions.</summary>
    internal const string ProviderNameSentence =
        "the mod folder name, 'overwrite', 'Data', or a BSA filename, exactly as the providers chain shows it inside " +
        "the double quotes (the kind after them, 'loose' / 'BSA', is not part of the name), or '" +
        AssetSourceChoice.WinnerToken + "' for the winner spelled out. Naming a mod reaches its loose files and its " +
        "own root archives whether or not MO2 is loading it, except a loose file MO2 hides, which is never read";

    /// <summary>Parse a uint from hex ('0x...') or decimal.</summary>
    static bool TryParseUInt(string s, out uint value)
    {
        s = (s ?? "").Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(s.AsSpan(2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out value);
        return uint.TryParse(s, out value);
    }
}

/// <summary>Renders <see cref="NifInspectBatchData"/>: the build-level alarms first and once, then one block per
/// mesh in input order. A per-path failure is that path's own error line and does not cost the rest of the batch,
/// and the output is bounded by max_chars with an explicit cut notice.</summary>
static class NifWire
{
    public static string Render(NifInspectBatchData d, HashSet<string> want, IReadOnlyList<string> unknownSections, int cap)
        => Render(d, want, unknownSections, cap, out _);

    /// <summary>The batch render, with <paramref name="shown"/> the meshes that reached the page, <paramref name="reserve"/>
    /// the room the caller writes after it, and <paramref name="headerTail"/> appended inside the header's parentheses.</summary>
    public static string Render(NifInspectBatchData d, HashSet<string> want, IReadOnlyList<string> unknownSections, int cap,
                                out int shown, int reserve = 0, string headerTail = "")
    {
        var header = Header(d.ProfileName, d.Results.Count, headerTail);

        bool readIncomplete = d.BsaFailures.Count > 0, rootIncomplete = d.RootFailures.Count > 0,
             discoveryIncomplete = d.Warnings.Count > 0;
        return RenderCap.Settle(BatchRender.Render(
            header, d.Results, "mesh(es)", cap,
            // The alarms come first and once, at batch level, so a long batch cannot truncate them away.
            (sb, room) =>
            {
                BatchRender.AppendReadFailures(sb, d.BsaFailures, "a mesh", room);
                BatchRender.AppendRootFailures(sb, d.RootFailures, "a mesh", room);
                BatchRender.AppendDiscoveryWarnings(sb, d.Warnings, room);
                // Written whatever the budget: a caller whose sections= was not honoured must be told.
                if (unknownSections.Count > 0)
                    sb.Append("\n[!] unrecognized section(s) ignored: ").Append(string.Join(", ", unknownSections))
                      .Append("  (").Append(NifTools.KnownSectionsHint).Append(")\n");
            },
            // The mesh is the unit: written whole, then laid or taken back out whole by the batch.
            (sb, r) => AppendMesh(sb, r, want, readIncomplete, rootIncomplete, discoveryIncomplete),
            out shown, reserve), cap);
    }

    /// <summary>The requested detail sections of one read mesh as the text answer prints them; null when none was
    /// requested or the mesh did not read.</summary>
    internal static string? SectionsText(NifInspectData d, HashSet<string> want)
    {
        if (want.Count == 0 || d.Inspect is null) return null;
        var sb = new StringBuilder();
        AppendSections(sb, d, want);
        return sb.ToString();
    }

    /// <summary>The one header line every nif_inspect answer opens with: the profile and the mesh count, then <paramref name="tail"/> inside the parentheses.</summary>
    internal static string Header(string profile, int count, string tail) =>
        $"nif inspect — profile '{(profile.Length > 0 ? profile : "(unconfigured)")}'  ({count} mesh{(count == 1 ? "" : "es")}{tail})";

    /// <summary>Where a mesh's bytes came from, as its "read from" line names it.</summary>
    static string ReadFrom(NifInspectData d) => d.OnDisk ? "the file on disk" : d.Inspected!.Text;

    /// <summary>One mesh's block: the path line, then its named error with the provider chain, or the resolution,
    /// summary and requested sections. An ABSENT is hedged at the point of use on each batch-level scan caveat — the
    /// unreadable archive, the loose root that would not read, the archives never scanned — because the top-of-output
    /// alarm scrolls away in a long batch.</summary>
    static void AppendMesh(StringBuilder sb, NifInspectData d, HashSet<string> want, bool readIncomplete,
                           bool rootIncomplete, bool discoveryIncomplete)
    {
        sb.Append('\n').Append(d.RelPath.Length > 0 ? d.RelPath : "(empty path)").Append('\n');
        if (d.FaceNote is { } face) sb.Append("  face: ").Append(face).Append('\n');

        // Error path: absent, bad path, unreadable, or parse-refused. Still show the provider chain where there is one.
        if (d.Inspect is null)
        {
            sb.Append("  ").Append(d.Error ?? "unknown error").Append('\n');
            if (d.DiskNote is { } diskNote) sb.Append("  note: ").Append(diskNote).Append('\n');
            if (d.Absent)
            {
                if (readIncomplete)
                    sb.Append("  [!] but an archive failed to read this build (see the read-failure note above), so " +
                              "\"ABSENT\" may be incomplete — the mesh could live in the unreadable archive.\n");
                if (rootIncomplete)
                    sb.Append("  [!] but a loose mod folder failed to read this build (see the read-failure note above), so " +
                              "\"ABSENT\" may be incomplete — the mesh could live in the folder that would not read.\n");
                if (discoveryIncomplete)
                    sb.Append("  [!] some archives were not scanned this build (see the discovery note above), so " +
                              "\"ABSENT\" may be incomplete — base-game meshes live in BSAs that weren't enumerated.\n");
            }
            if (d.Providers.Count > 0) AppendProviders(sb, d.Providers);
            return;
        }

        var nif = d.Inspect;
        sb.Append("  read from: ").Append(ReadFrom(d)).Append('\n');
        if (d.OnDisk) { if (d.DiskNote is { } disk) sb.Append("  note: ").Append(disk).Append('\n'); }
        else
        {
            if (d.Inspected!.Provenance is { } prov) sb.Append("  [!] ").Append(prov).Append(".\n");
            AppendProviders(sb, d.Providers);
        }
        // The note holds only when the winner is the copy read.
        if (d.Ambiguous && d.ReadIsWinner)
            sb.Append("  note: more than one source provides this mesh — the winner above was read (loose beats BSA). " +
                      "Pass source_provider= to inspect another provider's copy.\n");

        sb.Append("  version: ").Append(nif.VersionString.Length > 0 ? nif.VersionString : "(unknown)")
          .Append("  user ").Append(nif.UserVersion).Append(" stream ").Append(nif.StreamVersion)
          .Append(nif.IsSkyrimSE ? "  [Skyrim SE]" : "  [NOT an SE stream — LE / FO4 / other]").Append('\n');

        sb.Append("  blocks: ").Append(nif.BlockCount).Append(" — ")
          .Append(string.Join(", ", nif.BlockTypes.Select(t => t.Type + " x" + t.Count))).Append('\n');

        if (!nif.HasUnknownBlocks)
            sb.Append("  unknown blocks: none\n");
        else if (nif.UnknownBlockTypes.Count == 0)
            // The library flagged unknown blocks but none resolved to a nameable NiUnknown — say so rather than render
            // a bare "0 type(s)".
            sb.Append("  unknown blocks: present (types not named — preserved intact, reported not modeled)\n");
        else
            sb.Append("  unknown blocks: ").Append(nif.UnknownBlockTypes.Count).Append(" type(s) — ")
              .Append(string.Join(", ", nif.UnknownBlockTypes))
              .Append("  (preserved intact, reported not modeled — likely another game's format)\n");

        sb.Append("  shapes (").Append(nif.Shapes.Count).Append("): ")
          .Append(string.Join(", ", nif.Shapes.Select(s => "'" + s.Name + "'"))).Append('\n');
        sb.Append("  nodes: ").Append(nif.Nodes.Count).Append("  (pass sections=nodes for the tree)\n");
        AppendSections(sb, d, want);
    }

    /// <summary>The requested detail sections of a read mesh, each whole.</summary>
    static void AppendSections(StringBuilder sb, NifInspectData d, HashSet<string> want)
    {
        var nif = d.Inspect!;
        if (want.Contains("shapes")) RenderShapesDetail(sb, nif);
        if (want.Contains("partitions")) RenderPerShape(sb, nif, "partitions", s => s.Partitions.Count > 0,
            s => string.Join(", ", s.Partitions.Select(p => $"{p.BodyPartId} ({p.BodyPartName}, flags {p.PartFlags})")));
        if (want.Contains("alpha")) RenderPerShape(sb, nif, "alpha", s => s.Alpha is not null, s => AlphaLine(s.Alpha!) + SharedNote(s, "NiAlphaProperty"));
        if (want.Contains("paths")) RenderPaths(sb, d);
        if (want.Contains("shader")) RenderShader(sb, nif);
        if (want.Contains("bones")) RenderPerShape(sb, nif, "bones", s => s.Bones.Count > 0, s => string.Join(", ", s.Bones));
        if (want.Contains("nodes")) RenderNodes(sb, nif);
        if (want.Contains("strings")) RenderStrings(sb, nif);
    }

    static void AppendProviders(StringBuilder sb, IReadOnlyList<NifProvider> providers)
    {
        // Nothing ACTIVE provides the path — routine once source_provider= can reach a copy the game is not loading. Say that
        // rather than print a chain header with nothing after it.
        if (providers.Count == 0) { sb.Append("  providers: none — nothing in the active load order supplies this path\n"); return; }
        sb.Append("  providers (").Append(providers.Count).Append("): ");
        for (int i = 0; i < providers.Count; i++)
        {
            if (i > 0) sb.Append(" > ");
            sb.Append(providers[i].Text);
        }
        sb.Append('\n');
    }

    static void RenderShapesDetail(StringBuilder sb, NifInspect nif)
    {
        sb.Append("\n--- shapes (").Append(nif.Shapes.Count).Append(") ---\n").Append(SlotNamingCaveat(nif));
        if (nif.Shapes.Any(s => s.Shared.Count > 0))
            sb.Append("  a 'shared:' block is one block several shapes link: ").Append(ToolNames.NifSet)
              .Append(" on it changes each of them, and its answer names them\n");
        foreach (var s in nif.Shapes)
        {
            sb.Append("  '").Append(s.Name).Append("'  flags ").Append(DescribeFlags(s.Flags, s.FlagsDefault, s.FlagsDefaultType, s.BlockType))
              .Append("  scale ").Append(Fmt(s.Scale)).Append('\n');
            if (s.Shared.Count > 0)
                sb.Append("    shared: ").Append(string.Join("; ", s.Shared.Select(b => b.BlockType + " with " + b.ShapesText()))).Append('\n');
            if (s.Partitions.Count > 0)
                sb.Append("    partitions: ").Append(string.Join(", ", s.Partitions.Select(p => $"{p.BodyPartId} ({p.BodyPartName}, flags {p.PartFlags})"))).Append('\n');
            if (s.Alpha is not null)
                sb.Append("    alpha: ").Append(AlphaLine(s.Alpha)).Append('\n');
            foreach (var t in s.Textures) AppendTexture(sb, t);
            // The count, not the names: the names are half a skinned mesh's shapes text, and sections=bones lists them.
            if (s.Bones.Count > 0)
                sb.Append("    bones: ").Append(s.Bones.Count).Append('\n');
        }
    }

    /// <summary>"  (shared with ...)" naming the other shapes that link this shape's <paramref name="blockType"/> block, or "".</summary>
    static string SharedNote(NifShape s, string blockType)
        => s.Shared.FirstOrDefault(b => b.BlockType == blockType) is { } b ? "  (shared with " + b.ShapesText() + ")" : "";

    static void RenderPerShape(StringBuilder sb, NifInspect nif, string title, Func<NifShape, bool> has, Func<NifShape, string> line)
    {
        sb.Append("\n--- ").Append(title).Append(" ---\n");
        foreach (var s in nif.Shapes.Where(has))
            sb.Append("  '").Append(s.Name).Append("': ").Append(line(s)).Append('\n');
        if (!nif.Shapes.Any(has)) sb.Append("  (none)\n");
    }

    /// <summary>The paths section: each site NifLinks reads in the copy read, in the line asset_status links= prints, with the slot table's label.</summary>
    static void RenderPaths(StringBuilder sb, NifInspectData d)
    {
        sb.Append("\n--- paths (each site: texture-set slots, effect-shader textures, the root node's own HDT-SMP and BODYTRI strings; a child node's extra data is under 'strings') ---\n")
          .Append(SlotNamingCaveat(d.Inspect!))
          .Append("  links read from ").Append(ReadFrom(d)).Append("; each Data path's standing is the load order's\n");
        if (d.LinksError is { } err) { AssetWire.AppendLinksNotRead(sb, err); return; }
        var links = d.Links ?? Array.Empty<ResolvedNifLink>();
        foreach (var link in links) AssetWire.AppendLink(sb, link, slotName: true);
        if (links.Count == 0) sb.Append("  (the mesh names no file)\n");
    }

    /// <summary>One texture slot line; the index is always printed and the slot table's label (a name, unsettled or not
    /// read) rides alongside rather than replacing it, because the index is what nif_set's texture_slot= takes.</summary>
    static void AppendTexture(StringBuilder sb, NifTexture t)
    {
        sb.Append("    tex[").Append(t.Slot).Append(']');
        if (t.Use is { } use) sb.Append(" (").Append(use.Label).Append(')');
        sb.Append(": ").Append(t.Path).Append('\n');
    }

    /// <summary>The shader section: per shape, the block type and shader type, the decoded flag words, and the lighting
    /// values — multi-line per shape, because a visual diagnosis reads it top to bottom.</summary>
    static void RenderShader(StringBuilder sb, NifInspect nif)
    {
        sb.Append("\n--- shader (per shape; slot names above come from these type+flags) ---\n");
        foreach (var s in nif.Shapes.Where(s => s.Shader is not null))
        {
            var sh = s.Shader!;
            sb.Append("  '").Append(s.Name).Append("': ").Append(sh.BlockType);
            // A block that does not serialize a shader type says so, rather than reporting a default-valued one.
            sb.Append(sh.ShaderType is null ? "  (no shader type on this block)" : "  type " + sh.ShaderType);
            sb.Append("  [").Append(sh.GameType).Append(" layout]").Append(SharedNote(s, sh.BlockType)).Append('\n');
            // The decline is stated, not just performed: on any other layout every slot prints bare.
            // which means something entirely different.
            if (!IsSkyrimLayout(sh))
                sb.Append("    slot names: NOT DERIVED for this block — the slot semantics houseCARL models are a "
                          + "Skyrim convention, and this reads as the ").Append(sh.GameType)
                  .Append(" layout, so its slots print bare (unnamed here means unmodelled, not undetermined)\n");
            AppendFlagWord(sb, sh.Flags1);
            AppendFlagWord(sb, sh.Flags2);
            if (sh.Flags1 is null && sh.Flags2 is null)
                sb.Append("    flags: none decoded — this library models no named flag word for the ")
                  .Append(sh.GameType).Append(" layout (the raw block is intact; nothing is being hidden)\n");
            AppendShaderValues(sb, sh);
        }
        if (nif.Shapes.All(s => s.Shader is null)) sb.Append("  (no shape carries a shader property)\n");
    }

    /// <summary>One decoded flag word; an unnamed bit is stated as its <c>bitN</c> token, as records does, never dropped.</summary>
    static void AppendFlagWord(StringBuilder sb, NifShaderFlagWord? w)
    {
        if (w is null) return;
        sb.Append("    ").Append(w.Label).Append(" 0x").Append(w.Raw.ToString("X8")).Append(": ")
          .Append(w.Raw != 0 ? string.Join(", ", w.Tokens()) : "(no named bit set)");
        sb.Append('\n');
    }

    /// <summary>The shader's lighting values — only the ones this NiflySharp version genuinely reads off the block; the
    /// rest are named as unread on their own line, and every value has both a read form and an unread form.</summary>
    static void AppendShaderValues(StringBuilder sb, NifShader sh)
    {
        var have = new List<string>(5);
        if (sh.EmissiveColor is { } ec) have.Add("emissive " + ColorText(ec) + (sh.EmissiveMultiple is { } m ? " x" + Fmt(m) : ""));
        else if (sh.EmissiveMultiple is { } m2) have.Add("emissive multiple x" + Fmt(m2));   // read, but no colour to hang it off
        if (sh.Glossiness is { } g) have.Add("glossiness " + Fmt(g));
        if (sh.SpecularStrength is { } ss) have.Add("specular " + Fmt(ss) + (sh.SpecularColor is { } sc ? " " + ColorText(sc) : ""));
        else if (sh.SpecularColor is { } sc2) have.Add("specular " + ColorText(sc2));
        if (sh.Alpha is { } a) have.Add("alpha " + Fmt(a));
        if (have.Count > 0) sb.Append("    ").Append(string.Join("  ", have)).Append('\n');

        var missing = new List<string>(5);
        if (sh.EmissiveColor is null) missing.Add("emissive colour");
        if (sh.EmissiveMultiple is null) missing.Add("emissive multiple");
        if (sh.Glossiness is null) missing.Add("glossiness");
        if (sh.SpecularStrength is null) missing.Add("specular strength");
        if (sh.SpecularColor is null) missing.Add("specular colour");
        if (sh.Alpha is null) missing.Add("alpha");
        if (missing.Count == 0) return;
        // Two reasons produce an unreported value, and on a non-Skyrim layout it is scope, not the library.
        if (!IsSkyrimLayout(sh))
        {
            // No constant is quoted: a stub's value is a fact about a block type, not about a layout.
            sb.Append("    lighting values: NOT INTERPRETED for this block — houseCARL models the Skyrim shader "
                      + "layout, and this reads as the ").Append(sh.GameType).Append(" layout. Some of these "
                      + "accessors read a field this layout's stream never carried, so they would answer a constant "
                      + "rather than this mesh's value (glossiness is the live case, on a block that carries it). "
                      + "Rather than interpret some and guess at the rest, all are declined: ")
              .Append(string.Join(", ", missing)).Append(". NifSkope reads this mesh's own layout.\n");
            return;
        }
        // "where this block carries them" is load-bearing: a BSEffectShaderProperty has no glossiness field at all.
        sb.Append("    NOT READ by this NiflySharp version — its accessor returns a constant for these, so ")
          .Append("houseCARL reports nothing rather than a wrong number: ")
          .Append(string.Join(", ", missing))
          .Append(". Where this block carries them, NifSkope shows the real values.\n");
    }

    static string ColorText(NifColor c) => $"rgb({Fmt(c.R)},{Fmt(c.G)},{Fmt(c.B)})";

    /// <summary>Whether this shader was read as the Skyrim layout — the only one whose slot semantics are modelled.</summary>
    static bool IsSkyrimLayout(NifShader sh) => sh.GameType == "SK";

    /// <summary>The one-line caveat for a section showing slot paths on a mesh whose shaders are not interpreted, or
    /// null; the header's [NOT an SE stream] marker does not disambiguate it, since an LE mesh still parses as SK.</summary>
    static string? SlotNamingCaveat(NifInspect nif)
    {
        var layouts = nif.Shapes.Select(s => s.Shader).OfType<NifShader>().Where(sh => !IsSkyrimLayout(sh))
                         .Select(sh => sh.GameType).Distinct().OrderBy(g => g, StringComparer.Ordinal).ToList();
        if (layouts.Count == 0) return null;
        return "  [!] slot names are NOT DERIVED for shader(s) read as the " + string.Join(" / ", layouts)
             + " layout — houseCARL models Skyrim's slot semantics only, so those slots print bare. Unnamed there "
             + "means UNMODELLED, not undetermined; pass sections=shader for each shape's layout.\n";
    }

    static void RenderNodes(StringBuilder sb, NifInspect nif)
    {
        sb.Append("\n--- node tree (").Append(nif.Nodes.Count).Append(") ---\n");
        foreach (var n in nif.Nodes)
            sb.Append("  ").Append(new string(' ', n.Depth * 2)).Append(n.Name.Length > 0 ? n.Name : "(unnamed)")
              .Append("  ").Append(DescribeFlags(n.Flags, n.FlagsDefault, n.FlagsDefaultType, n.BlockType)).Append('\n');
    }

    static void RenderStrings(StringBuilder sb, NifInspect nif)
    {
        sb.Append("\n--- header string table (").Append(nif.HeaderStrings.Count).Append(") ---\n");
        for (int i = 0; i < nif.HeaderStrings.Count; i++)
            sb.Append("  [").Append(i).Append("] ").Append(nif.HeaderStrings[i]).Append('\n');
        if (nif.HeaderStrings.Count == 0) sb.Append("  (none)\n");
    }

    static string AlphaLine(NifAlpha a)
        => $"flags 0x{a.Flags:X4}  blend={a.Blend} ({a.SourceBlendMode} -> {a.DestinationBlendMode})  test={a.Test} ({a.TestFunction})  threshold {a.Threshold}";

    /// <summary>Render NiAVObject flags: raw hex plus a decode by deviation from the type's nif.xml SSE default, always
    /// stating the one bit nif.xml documents (0x80000); with no documented default, the set-bit positions instead.</summary>
    static string DescribeFlags(uint flags, uint? def, string? defType, string blockType)
    {
        var sb = new StringBuilder("0x").Append(flags.ToString("X"));
        sb.Append("  [0x80000 ").Append((flags & 0x80000) != 0 ? "set" : "clear");
        if (def is { } d)
        {
            if (flags == d) sb.Append("; = ").Append(defType).Append(" default");
            else
            {
                uint extra = flags & ~d, missing = d & ~flags;
                sb.Append("; vs ").Append(defType).Append(" default 0x").Append(d.ToString("X")).Append(':');
                if (extra != 0) sb.Append(" +0x").Append(extra.ToString("X"));
                if (missing != 0) sb.Append(" -0x").Append(missing.ToString("X"));
            }
        }
        else
            sb.Append("; no documented default for ").Append(blockType).Append("; bits ").Append(BitList(flags));
        return sb.Append(']').ToString();
    }

    /// <summary>The set bit positions of a 32-bit flags word, comma-joined (e.g. "1,2,3,26"), or "none".</summary>
    static string BitList(uint f)
    {
        var bits = new List<int>();
        for (int i = 0; i < 32; i++) if ((f & (1u << i)) != 0) bits.Add(i);
        return bits.Count == 0 ? "none" : string.Join(",", bits);
    }

    static string Fmt(float f) => f.ToString("0.#######", System.Globalization.CultureInfo.InvariantCulture);

}

/// <summary>Renders <see cref="NifSetResult"/>: the resolution, then exactly one of a named refusal with nothing
/// written, the in-place consent prompt (the verified report the write would land, then the prompt verbatim), or the
/// verified-write success with the same report and where the file landed. A default-lane success never claims the edit is already winning on disk.</summary>
static class NifSetWire
{
    public static string Render(NifSetResult d)
    {
        var sb = new StringBuilder();
        sb.Append("nif set — ").Append(d.RelPath.Length > 0 ? d.RelPath : "(mesh)")
          .Append("  (profile '").Append(d.ProfileName.Length > 0 ? d.ProfileName : "(unconfigured)").Append("')\n");

        // refusal — nothing written, unless a write landed and failed its size check.
        if (d.State == NifSetState.Refused)
        {
            sb.Append('\n').Append(d.Error ?? "unknown error").Append('\n');
            // This render takes no max_chars, so the roots are cut against the server default.
            sb.Append(BatchRender.RootFailureLines(d.RootFailures, Wire.DefaultMaxChars));
            if (d.Providers.Count > 0) AppendProviders(sb, d.Providers);
            return sb.ToString().TrimEnd('\n');
        }

        // The verified report: the in-place consent prompt and the write render it alike, so the prompt names what the write will.
        // The prompt has written nothing, so its report is worded as what the acknowledged call would write.
        bool ask = d.State == NifSetState.Consent;
        if (ask) sb.Append("  ").Append(NothingWrittenYet).Append('\n');
        if (d.Edited is not null)
            sb.Append("  edited copy: ").Append(d.Edited.Text)
              .Append(d.FolderCopy == NifFolderCopy.Edited ? " — the into= folder's own copy, so this edit builds on it" : "").Append('\n');
        // The folder's own copy was not named as a source, so the off-order provenance line would misstate why it was read.
        if (d.FolderCopy != NifFolderCopy.Edited && d.Edited?.Provenance is { } prov) sb.Append("  [!] ").Append(prov).Append(".\n");
        AppendProviders(sb, d.Providers);
        // The note holds only when the winner is the copy edited.
        if (d.Ambiguous && d.EditedIsWinner)
            sb.Append("  note: more than one source provides this mesh — the winner above ")
              .Append(ask ? "is the copy the acknowledged call edits" : "was edited")
              .Append(" (loose beats BSA). Pass source_provider= to edit another copy.\n");

        var report = d.Report!;   // Consent and Written carry a report
        sb.Append(ask ? "\n  built + VERIFIED in memory" : "\n  applied + VERIFIED")
          .Append(" (two gates: only the op's block(s)").Append(report.HeaderChanged ? " and the header" : "").Append(ask ? " change with the edit" : " changed by the edit")
          .Append(report.Ops.Any(o => o.Shared.Count > 0) ? (ask ? ", and other shapes link that block, so they change with it" : ", and other shapes link that block, so they changed with it") : "")
          .Append("; reload re-reads the value; census intact):\n");
        foreach (var o in report.Ops)
        {
            sb.Append("    ").Append(o.Op).Append(" on '").Append(o.Target).Append("': ").Append(o.Before).Append("  ->  ").Append(o.After).Append('\n');
            foreach (var b in o.Shared)
                sb.Append(ask ? "      also changes: " : "      also changed: ").Append(b.ShapesText()).Append(" (they share this ").Append(b.BlockType)
                  .Append(ask ? ", so each will read " : ", so each now reads ").Append(o.After).Append(")\n");
        }
        sb.Append("  verification: ")
          .Append(report.HeaderChanged ? "string table rebuilt, new string read back" : "no header change")
          .Append(report.ChangedBlocks.Count > 0 ? $" + block(s) [{string.Join(", ", report.ChangedBlocks)}]" : " + 0 blocks")
          .Append("; net size vs source ").Append(report.SizeDelta >= 0 ? "+" : "").Append(report.SizeDelta)
          .Append(" byte(s) (the whole file: the edit, the save's own changes and its rebuilt header)\n");
        if (report.SaveChanges.Count > 0)
        {
            sb.Append(ask
                ? "  " + SaveChangesHeading + " (NiflySharp's save does this with or without the edit; the acknowledged call writes it as listed):\n"
                : "  the save also changed (NiflySharp's save does this with or without the edit; written as listed):\n");
            foreach (var c in report.SaveChanges) sb.Append("    ").Append(c).Append('\n');
        }

        // lane outcome; the consent prompt (in place only) has written nothing, so it has none.
        if (d.InPlace && d.State == NifSetState.Written)
        {
            sb.Append("\n  IN-PLACE: overwrote ").Append(d.InPlacePath).Append(" (your original — no houseCARL backup).");
            sb.Append(d.EditedIsWinner
                ? " The edit is live where the file already wins the VFS.\n"
                : " NOTE: you edited a copy that another provider currently SHADOWS (you passed source_provider=), so this is not the winning copy in game until that changes.\n");
        }
        else if (!d.InPlace)
        {
            // An into= call did not create this folder, so it must not be announced as a new one.
            sb.Append(d.FreshFolder ? "\n  wrote the verified mesh into a new mod folder: " : "\n  wrote the verified mesh into the mod folder: ")
              .Append(d.OutputModFolder).Append('\n');
            if (d.FolderCopy == NifFolderCopy.Replaced) sb.Append("  replaced: ").Append(WriteSentences.Twins.FileReplacedOwnFolder).Append('\n');
            var folderName = Path.GetFileName(d.OutputModFolder) is { Length: > 0 } f ? f : "the new folder";
            // The folder's modlist.txt standing decides what is still owed; docs/architecture/assets.md has the table.
            var enableNeed = ModListStanding.EnableFor(d.FolderState);
            string enable = WriteSentences.EnableFolder(enableNeed, "this folder");
            const string notWonYet = " 'Wrote it' is not 'it wins' until you do.\n";
            // A successful write can land with NO current winner, and there is nothing to sort above then.
            if (d.CurrentWinner is null)
                sb.Append(enableNeed == StepNeed.No
                    ? $"  WINS: nothing else provides this path, and '{folderName}' is enabled, so the edited copy wins once MO2 picks up the new file ({WriteSentences.MoRefresh}) — nothing to enable or sort.\n"
                    : $"  TO MAKE IT WIN: nothing else provides this path — once '{folderName}' is enabled in MO2, the edited copy wins.{notWonYet}");
            else if (d.WinnerIsDestination)
                // The folder the mesh just landed in is the winner: an into= re-edit, already enabled and already on top.
                sb.Append("  ALREADY WINS: '")
                  .Append(Path.GetFileName(d.OutputModFolder) is { Length: > 0 } own ? own : "the patch folder")
                  .Append("' already provided this mesh and is enabled, so the edited copy keeps winning — nothing to enable or sort.\n");
            else if (d.WinnerLosesOnEnable)
                // A BSA or the game's Data folder is the bottom of the root list: any enabled mod's loose copy beats it.
                sb.Append(enableNeed == StepNeed.No
                    ? $"  WINS: '{folderName}' is enabled, and a loose file in an enabled mod beats {d.CurrentWinner} at any priority, so the edited copy wins once MO2 picks up the new file ({WriteSentences.MoRefresh}) — nothing to enable or sort.\n"
                    : $"  TO MAKE IT WIN: {enable} — a loose file in an enabled mod beats {d.CurrentWinner} at any priority, so no sorting is needed.{notWonYet}");
            else if (d.WinnerIsOverwrite)
                // MO2's overwrite folder is the top loose root: no mod folder out-ranks it and no left-pane sort reaches it.
                sb.Append("  TO MAKE IT WIN: ").Append(enableNeed == StepNeed.No ? "move or delete the copy in " : enable + ", then move or delete the copy in ")
                  .Append(d.CurrentWinner)
                  .Append(" — MO2's overwrite folder sits ABOVE every mod in the VFS, so neither enabling nor sorting takes this path off it.").Append(notWonYet);
            else if (d.FolderState == ModFolderState.Unlisted)
                // A folder MO2 has not seen registers at the highest priority, so ticking it is the whole job.
                sb.Append("  TO MAKE IT WIN: enable this folder in MO2 — MO2 registers a folder it has not seen at the highest priority, so it out-ranks ")
                  .Append(d.CurrentWinner)
                  .Append(" with no sorting (loose beats BSA; among loose, the later mod wins). 'Wrote it' is not 'it wins' until you do.\n");
            else
                sb.Append(LooseWinnerStep(enableNeed, d.SortNeed, enable, folderName, d.CurrentWinner));
        }

        if (d.Warnings.Count > 0)
        {
            sb.Append("\n  notes:\n");
            foreach (var w in d.Warnings) sb.Append("    - ").Append(w).Append('\n');
        }
        // in-place first-touch consent: the report above, then the confirmation verbatim, not an error.
        if (d.State == NifSetState.Consent) sb.Append('\n').Append(d.AckPrompt).Append('\n');
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>The consent prompt's heading of the report's save-changes block, which its handshake points at.</summary>
    internal const string SaveChangesHeading = "the save also changes";

    /// <summary>The consent prompt's first report line.</summary>
    internal const string NothingWrittenYet = "NOTHING WRITTEN YET: below is what the acknowledged call would write, built and verified in memory; the confirmation follows it.";

    /// <summary>The next step for an existing folder against a loose winner in another mod, from what enabling and sorting are still owed.</summary>
    static string LooseWinnerStep(StepNeed enableNeed, StepNeed sortNeed, string enable, string folderName, string winner)
    {
        const string tail = " (loose beats BSA; among loose, the later mod wins). 'Wrote it' is not 'it wins' until you do.\n";
        string sort = sortNeed == StepNeed.Maybe ? $"sort it ABOVE {winner} if it sits below it" : $"sort it ABOVE {winner}";
        if (enableNeed == StepNeed.No)
            return sortNeed switch
            {
                StepNeed.No => $"  WINS: '{folderName}' is enabled and already sits ABOVE {winner}, so the edited copy wins once MO2 picks up the new file ({WriteSentences.MoRefresh}) — nothing to enable or sort.\n",
                _ => $"  TO MAKE IT WIN: this folder is enabled already; in MO2's left pane, {sort}{tail}",
            };
        if (sortNeed == StepNeed.No)
            return $"  TO MAKE IT WIN: {enable} — it already sits ABOVE {winner} in the left pane, so no sorting is needed{tail}";
        return enableNeed == StepNeed.Maybe
            ? $"  TO MAKE IT WIN: {enable}, and {sort} — houseCARL could not read this profile's modlist.txt, so it cannot tell which{tail}"
            : $"  TO MAKE IT WIN: {enable} and {sort}{tail}";
    }

    static void AppendProviders(StringBuilder sb, IReadOnlyList<NifProvider> providers)
    {
        // Same sentence as the inspect chain's: an empty chain is a fact, not a reason to print a bare header.
        if (providers.Count == 0) { sb.Append("  providers: none — nothing in the active load order supplies this path\n"); return; }
        sb.Append("  providers (").Append(providers.Count).Append("): ");
        for (int i = 0; i < providers.Count; i++)
        {
            if (i > 0) sb.Append(" > ");
            sb.Append(providers[i].Text);
        }
        sb.Append('\n');
    }
}
