using System.ComponentModel;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace HousecarlMcp;

/// <summary>Read-only asset resolution: which mod or BSA provides a Data-relative path, and which copy wins in
/// game. Precedence, archive discovery and the zero-handles rule are in docs/architecture/assets.md.</summary>
[McpServerToolType]
public static class AssetTools
{
    [McpServerTool(Name = ToolNames.AssetStatus, ReadOnly = true, Title = "Asset status — which mod/BSA wins, where a file lives, what a mod loses"),
     Description(
         "Which mod wins a file, where a file lives, and what one mod provides, wins and loses, through MO2's " +
         "virtual file system, for any tree (meshes, textures, scripts, sound, interface, SKSE/Plugins, " +
         "CalienteTools/BodySlide): the winner, every source that provides " +
         "it (loose mods, overwrite, the game Data folder, active BSAs), whether more than one source contends, and whether " +
         "it is absent. Precedence: loose beats BSA; among loose files the higher-priority mod (then overwrite) wins; " +
         "among BSAs the later-loaded plugin's archive wins. The file-layer counterpart to a record's load-order " +
         "winner; answers 'why isn't my override applying'. Use this instead of searching mods/ on disk, which misses " +
         "BSAs and MO2's priority; for SKSE plugins, which load only loose at the top level, use housecarl_skse. " +
         "Select with paths=, under= (a folder, or a glob: 'meshes/**/*fur*.nif'; '**/*goldbrand*' finds a " +
         "name in every folder), formids= (NPC FaceGen pairs) and provider= (alone, every file one mod or archive " +
         "ships; with under=, only its files beneath those; beside paths= or formids= with no under=, only those rows; with under= too, both), each row marked " +
         "wins, shadowed by the winner, holding it hidden by MO2, or not provided. An archive that cannot be read, or a " +
         "missing Skyrim.ini base-archive list, is reported, so an 'absent' answer is never silently trusted. A call " +
         "that would resolve more than 1,200,000 paths is refused before it resolves any; with limit=, the bound " +
         "counts only the window, except under to_file=, counts_only= and a walk, which resolve the whole selection. A loose " +
         "file MO2 hides (the instance's skip lists, by default a mod's .mohidden name or .git folder; never in the game's Data folder), or x " +
         "when a mod holds only x.mohidden, provides nothing: the row says hidden by MO2 with the rule and the " +
         "holder, absent unless another layer's copy wins. A loose root meta.ini, readme.txt or fomod folder is " +
         "hidden too; below the root, or in an archive, it is a normal file. " +
         "Read-only.")]
    public static string AssetStatus(
        LoadOrderService svc,
        [Description("Data-relative asset path(s), e.g. 'textures/armor/iron/cuirass_1.dds'. Results come back in " +
                     "the order given. Forward or back slashes; a drive-rooted or '..'-escaping path is an error on " +
                     "its own row, not a failed call. Optional when under= or formids= is given. Takes " +
                     "[\"@<absolute path>\"] in place of the list: a plain file, one path per line, or a to_file= " +
                     "artifact from this tool (identity column 'path'). A path list is not epoch-checked, so a saved " +
                     "sweep re-enters after the order changes.")]
            ListArg? paths = null,
        [Description("Optional. Data-relative directory or glob selector(s): every file the load order provides " +
                     "beneath it, loose and BSA, is resolved, leaving out a loose file MO2 hides (a root meta.ini, " +
                     "readme.txt or fomod folder in any root, Data included, or a skip-list match in a mod or " +
                     "overwrite), e.g. " +
                     "'meshes/actors/character/facegendata/facegeom/Skyrim.esm' for one master's facegen set. '*' " +
                     "matches within one path segment, '?' one character, '**' across separators: " +
                     "'textures/actors/character/**/*.dds'. A glob needs no folder in front: '**/*goldbrand*' finds " +
                     "every file whose name holds 'goldbrand', in any folder, while '*goldbrand*' reads the Data root " +
                     "only. Matches come after the paths and formids= rows, sorted, duplicates dropped. A " +
                     "selector that matches nothing says so. With provider=, only that provider's files are walked." + ListText.Paths)]
            ListArg? under = null,
        [Description("Optional. NPC FormIDs ('XXXXXX:Plugin.esp', the defining master's filename). Each contributes " +
                     "both halves of its FaceGen pair, " +
                     "'Meshes\\actors\\character\\facegendata\\facegeom\\<master>\\00<6hex>.nif' and " +
                     "'Textures\\...\\facetint\\<master>\\00<6hex>.dds' (Mutagen's spelling), as two rows, each naming the other half's " +
                     "winner beside its own and flagging when both win from different mods, the usual dark-face cause " +
                     "(housecarl_check findings=[\"facegen\"] separates a real split from one product spread over " +
                     "two folders). That is judged on the winning MO2 layer, so two archives of one mod are not " +
                     "flagged, nor are two files both in the game's Data folder or both in overwrite. The pair is " +
                     "the one every FaceGen tool names: the NPC record is read, a Traits-templated NPC gives its " +
                     "template root's pair (a leveled template each member's, marked one of N), an NPC a SkyPatcher " +
                     "visual-style line draws from another NPC gives that NPC's pair, and an NPC with no " +
                     "pair (a race without FaceGenHead, ACBS flag 0x100, the Traits flag with no Template, a FormID " +
                     "no plugin defines) is an error row with the reason, one per reason: a leveled template's " +
                     "pairless member or broken chain entry is its own row, beside the other members' pairs. The folder is the defining master, never " +
                     "the conflict winner. One half winning nowhere is also a dark face: the row shows it ABSENT, but " +
                     "the json's pair.differs and the to_file= pair_differs flag only two present halves with " +
                     "different owners, so a filter on that field misses it. A malformed FormID is one error row, " +
                     "not a failed call. Takes [\"@<absolute path>\"]: a " +
                     "plain list file, or a housecarl_records artifact whose 'formid' column becomes the list " +
                     "(epoch-checked against the current build); records types=[\"NPC_\"] to_file= then " +
                     "formids=[\"@<that file>\"] sweeps the whole order.")]
            ListArg? formids = null,
        [Description("Optional. One provider, as a row's providers line spells it: an enabled mod folder (its loose " +
                     "files and the active archives it ships), 'overwrite', 'Data' (the game's Data folder: its loose " +
                     "files and the base-game archives), or one archive's filename " +
                     "('Foo - Textures.bsa'). Alone, selects every file it provides; with under= every file it provides " +
                     "beneath those selectors; with paths= or formids= those rows too, and with no under= only those rows. Marks every row with the provider's standing: wins, shadowed by " +
                     "the winning copy, holds it hidden by MO2 (so provides nothing), or does not provide this path. Under counts_only=true the census adds its " +
                     "provides / wins / shadowed counts. The standing matches by name, so an archive's copy is shadowed " +
                     "by its own mod's loose copy; the census tables count by MO2 layer, the mod an archive belongs to. A name " +
                     "that is not in the active order is refused.")]
            string? provider = null,
        [Description(FileExclusion.Text + " With a walk, it narrows the selection the walk seeds from.")]
            ListArg? exclude = null,
        [Description("Optional. On every .nif row that resolves, list the files the winning copy names, each with the " +
                     "Data path it maps to and that path's winner or ABSENT ('not read' instead of ABSENT for a " +
                     "texture-set slot the shape's shader never loads), each file once at its first site (one line per kind " +
                     "and stored string, or on a FaceGen head's slot 6 per its face tint, matched ignoring case): texture-set slots, effect-shader textures, and the root node's " +
                     "'HDT Skinned Mesh Physics Object' (the HDT-SMP physics XML, Data-relative) and 'BODYTRI' " +
                     "(meshes-relative) string extra data. With provider=, the links are still the winning copy's, " +
                     "and the heading names it. A string that names no Data path says why. " + AssetWire.FaceTintLinkWords + " " + ToolNames.NifInspect +
                     " sections=paths lists every site. A " +
                     "to_file= or spilled file carries the same links on each row; refused with counts_only=, and " +
                     "with a walk (walk=true or a walk object), which already follows these files as nodes.")]
            bool links = false,
        [Description("Optional. Walk from the selected paths and records= to every file they reach, returning one node " +
                     "per file: the paths a record lists, its implicit files (a seed NPC's FaceGen head and tint, or its " +
                     "Traits template root's or the NPC's a SkyPatcher visual-style line draws it from, each member of a leveled template marked one of N; .pex scripts, fragment " +
                     ".pex files, a start-game-enabled quest's Seq\\<plugin>.seq; a dialogue line's voice .fuz, or the " +
                     ".xwm/.wav and .lip it ships as, for a line that is a seed, a seeded topic's line, or one a form link reaches; no line is found off the NPC that speaks it), then the links each file names (a mesh's textures, where a FaceGen head's " +
                     "FaceTint slot 6 is the tint at the head's own key, its node noting a head no NPC in the order draws, or why that was not read; SMP XML and " +
                     "BODYTRI, a script's parent .pex), recursively. Each node is marked from-source (source_provider= " +
                     "ships it), elsewhere (another provider wins it, named), present, or absent; keyed nodes sit at a " +
                     "FormID-named path, so they serve only a copy that keeps the FormKey; a copy that changes it leaves them at the old id. A formids= " +
                     "seed, or a root, with no FaceGen pair is a note with the reason, not a node. With " +
                     "source_provider= shipping any node, the node list is followed by those nodes as a housecarl_place assets= " +
                     "array (counts_only=: their count only; none ships: no such line, and the count reads from_source=0). " +
                     "From a record the walk follows the links in its part fields, into any plugin: an NPC's head parts, hair " +
                     "colour, face texture, skin (WornArmor), outfits and far-away model; a head part's extra parts, texture set and " +
                     "colour; an armour's addons, template and world model; an addon's skin texture, swap list, models and art " +
                     "object; an outfit's, form list's or leveled list's items; a weapon's 1st-person model and template; a placed " +
                     "reference's base; a dialogue line's shared response data; any model's alternate textures. It enters a " +
                     "record's child records too (a cell's placed references, a topic's lines), read across every plugin that " +
                     "touches it. Every other form link (a race, a quest alias, a script property, a sound, a keyword) is not " +
                     "walked, and one note counts them per record type. A reached record no from_source= plugin holds is read off " +
                     "the load order, and its rows say so in pulled_by. A quest's dialogue and voice are two calls: " +
                     ToolNames.Records + " types=[\"DialogTopic\", \"Scene\"] references=[<the quest>], then this walk with " +
                     "those records and the quest as records=. An override subset that keeps the winner's outfits drops them with " +
                     "walk={\"exclusions\": [{\"match\": \"Outfit\", \"severity\": \"stop\"}]}. An NPC the walk reaches " +
                     "past a seed (a placed NPC's base; under walk.follow, a quest alias's actor, a race's chargen preset, a script property, a template) is a " +
                     "boundary, not entered (no files, no links), and counted in a note: seed it with records= to walk it, or name Npc " +
                     "in walk.through beside every other record type to keep, since through's record types enter only those types " +
                     "(entered so, it gets no FaceGen). A loop of records the " +
                     "walk enters is counted in a note (recorded, not an error), a lower bound: one per link the search finds closing " +
                     "a loop, none for a loop met again through a record already searched, and none for a loop through a record " +
                     "not entered (past walk.depth or walk.max_nodes, a reached NPC, or past a link the walk does not follow); the format=json walk answer " +
                     "(not counts_only=) lists the loops that fit max_chars and counts the rest, and a to_file= or spilled file " +
                     "lists every loop found, the search stopping at 200 loops and saying so. The " +
                     "walk always runs whole (through's edge kinds choose only the rows shown, below): limit= and offset= window only the nodes " +
                     "listed (the header, standing counts and place set still cover every row shown, not just the window, the notes the whole walk, and a paged " +
                     "answer ends with the [accounting] line); to_file= writes every node to the file and lists " +
                     "none (the header, notes, counts, place set and the file it wrote still print); counts_only= returns counts per edge and per standing, no nodes. Not with links=.\n\n" +
                     "walk=true walks at the defaults; walk={follow, depth, max_nodes, through, exclusions} takes the records " +
                     "walk's values under the same names and refusals, except that through also takes edge kinds, and " +
                     "a through entry that is neither is refused naming both, and an exclusions entry that is an edge kind is refused " +
                     "pointing at through: follow replaces the part fields with the field paths it names, as one string or a " +
                     "list (e.g. [\"HeadParts\", \"WornArmor\"]; a list also takes [\"@<absolute path>\"], a file of one path per line), " +
                     "read on every record from the seed on, with no child records, a path no entered record reads (a field it lacks at any " +
                     "segment, or one holding no links) said in a note (field names are case-sensitive); \"*\" follows every form link and the child records; depth (default 16, a safety cap) is the hops from a " +
                     "seed record whose records are entered; max_nodes (default 2000) counts every record entered, seeds " +
                     "included, one budget shared by every seed, with no upper bound (the file bound is asset_status's own); " +
                     "through takes record types and edge kinds: its record types enter only records of those types and count " +
                     "the rest per type; its edge kinds (listed, script, seq, inferred, fragment, facegen, voice, lip, texture, " +
                     "smp, bodytri, parent) show only the seed rows and the rows reached by those edges, on any walk, and count the " +
                     "rest per edge, while the walk itself still runs whole (a texture row names its mesh in pulled_by; add listed " +
                     "to see the meshes too), and the header count, standing counts and place set follow the rows shown; exclusions " +
                     "([{match, severity}]) keeps a 'stop' type as a boundary, not entered (no files, no links), and fails " +
                     "the call on a 'refuse' type. Seeds are never judged. A cap note names the value to raise. " +
                     "seed_paths and direction are the records walk's and are refused here, as is a follow path with '*parent' " +
                     "at any segment, or \"*\" beside other paths.")]
            JsonElement? walk = null,
        [Description("Optional, with walk= (true or a walk object). Record FormIDs ('XXXXXX:Plugin.esp') the walk starts from." + ListText.FormIds)]
            ListArg? records = null,
        [Description("Optional, with walk= (true or a walk object). The ordered source list each record is read from, first hit wins: " +
                     "'winner' (default) or a plugin filename, active or a file in a disabled mod folder. A records= " +
                     "seed and a formids= seed's NPC, its template and race are read through it; a walk with " +
                     "neither seed, or a call with no walk, reads nothing through it and says so in a note." + ListText.Plugins)]
            ListArg? from_source = null,
        [Description("Optional, with walk= (true or a walk object). The provider the walk reads files from first: a mod folder, enabled or " +
                     "not (the donor), 'overwrite', 'Data' or an active archive's filename. Each node it ships is from-source, " +
                     "except a loose file MO2 hides, which is absent and says so; " +
                     "one it does not is elsewhere or absent. Omitted, or '" + AssetSourceChoice.WinnerToken + "', names no " +
                     "source: each node is present or absent. With project={form:\"texture\"}, the copies the form reads: '" +
                     AssetSourceChoice.WinnerToken + "' (the default) the winning copy, an active provider's name its copy, '" +
                     AssetSourceChoice.AllToken + "' every provider's. Without a walk or that form it is not used, and a note says so.")]
            string? source_provider = null,
        [Description("Optional. Max paths to resolve and render. 0 = no limit. to_file= ignores it and covers the " +
                     "whole selection. Under counts_only=true it caps each census table's rows instead; the census " +
                     "still covers the whole selection. On a walk, max nodes to render; the walk still runs whole.")]
            int limit = 0,
        [Description("Optional. Where the rendered window starts in the selection (on a walk, in the walk's " +
                     "nodes), for paging. 0 = the beginning.")]
            int offset = 0,
        [Description("Optional. Write the complete result to this absolute .jsonl path (line 1 = manifest) and " +
                     "render only the manifest inline, as housecarl_records and housecarl_check do. One row per " +
                     "resolved path: the winner, loose or BSA (and which archive), the whole provider chain, and on " +
                     "a formids= row the formid, the slot, the paired path, its winner, whether the two differ, and " +
                     "face_note (the template root, or the root a SkyPatcher line leads to, whose pair the row is; then each " +
                     "SkyPatcher face line that reaches the NPC without drawing it from another NPC, and why, on the " +
                     "NPC's own pair too; null for the NPC's own pair with no such line). The file covers the " +
                     "whole selection: limit= does not narrow it and row_count equals total. Re-enter it via " +
                     "paths=[\"@<path>\"], or subtract it with exclude=[\"@<path>\"]; its identity column is 'path', so it " +
                     "is not a formids= list. Under a walk, one row per node in walk order, the same rows a spilled walk " +
                     "writes: the files the walk reaches, which exclude= takes as the reached set. In row_schema a key without '?' is on every row, and 'key?' is on only some rows." + ToFileText.Replaces)]
            string? to_file = null,
        [Description("Optional. Return a census instead of path rows: which MO2 layers win how many paths, which " +
                     "layers provide a copy that another layer wins over, how the winners split between loose and " +
                     "BSA, and how many are absent. It covers the whole selection; limit= caps its tables' rows. " +
                     "On a walk, the walk's header, notes and counts per edge and per standing instead.")]
            bool counts_only = false,
        [Description("Optional. 'text' (default) | 'json' (the same data, machine-readable, accounting in-band). Under project= the default is 'json', and the texture form answers in JSON only.")]
            string? format = null,
        [Description("Optional. Character ceiling on the whole response; the path whose block would cross it is not written. What it holds back is not lost: the resolved result (under limit=, the window; on a walk, every node, whatever the window) is written whole to a file in the server's results directory, and the response names it. counts_only= spills nothing: a cut census says how many table rows it held back (layer rows; on a walk, edge and standing rows); raise max_chars or page the table with limit=. On a path-only sweep the first spill also builds the record index, which takes time on a large order. The alarms and the accounting line are always inside the ceiling; a cap too small for them says so and names the cap that clears it. 0 = the server default (~40k).")]
            int max_chars = 0,
        [Description("Retired: renamed paths=, the one name for a list of file paths on every file tool. A call passing this is refused.")]
            JsonElement? asset_paths = null,
        [Description("Optional. The shape of the answer; omitted, the rows above. {form: \"texture\", vram, pixels, mips, images, crop, scale}: the DDS header " +
                     "facts of each selected .dds file, one row per copy read, in JSON only (format=\"text\" is refused; a " +
                     "selected path that is not .dds has no row and is counted in non_dds_paths). source_provider= picks the copies. " +
                     "Each row: path, provider, provider_kind, provider_mod, wins, provider_count, generated (the tool whose output folder ships " +
                     "the copy, told by a plugin or marker file at that folder's root; \"DynDOLOD or xLODGen\" only where Occlusion.esp, " +
                     "which both write, is the folder's sole marker; null otherwise, and in overwrite or Data), size_bytes (an archived copy's unpacked length), header_kind, " +
                     "format, legacy_format, width_px, height_px, depth_px, array_size, mips, mip_chain (full, vanilla_complete, truncated), " +
                     "cubemap, srgb, alpha_storage (what the format can hold: none, one_bit, full), validity (zero_bytes, not_dds, " +
                     "data_short, bc_not_multiple_of_4, side_over_16384, nif_scan_unsupported, unknown_format), caveats, and error on a " +
                     "copy that is not there or would not read. Under '" + AssetSourceChoice.AllToken + "' each row also has identical_to: " +
                     "the other providers of the path whose bytes equal this copy's, among the copies that read (empty when " +
                     "it equals none of them; null on an error row, whose copy is left out of the others' lists). Selection, " +
                     "limit=, offset= (both count paths) and to_file= work as above, except that a to_file= file holds one row per copy: " +
                     "its total counts the selected .dds paths and every one's copies are written, so under '" +
                     AssetSourceChoice.AllToken + "' row_count can exceed total; walk=, links= and counts_only= are refused. " +
                     "Reads headers and bytes; pixels only when the pixels member is true, and writes PNGs only into the " +
                     "images member's folder (below).")]
            AssetProject? project = null) => Guard.Tool(ToolNames.AssetStatus, call =>
    {
        // format first, so the unconfigured-MO2 prompt answers a json caller as a document.
        bool json = Wire.WantsJson(format, out var ferr);
        if (ferr is not null) return ToolAnswer.Refusal(ferr);
        // The texture form answers in JSON, so an unset format is JSON, its refusals included.
        TextureAsk? texture = null;
        if (project is not null)
        {
            json |= string.IsNullOrWhiteSpace(format);
            var form = project.form?.Trim();
            if (string.IsNullOrEmpty(form))
                return ToolAnswer.Refusal(json, "error: project.form is required; the one form is \"texture\".");
            if (!form.Equals("texture", StringComparison.OrdinalIgnoreCase))
                return ToolAnswer.Refusal(json, $"error: project.form='{project.form}' is not a form; the one form is \"texture\".");
            if (!json)
                return ToolAnswer.Refusal(false, "error: the texture form answers in JSON only; leave format unset or pass format=\"json\".");
            if (ImagesError(project) is { } imagesErr) return ToolAnswer.Refusal(json, imagesErr);
            var (mips, mipsErr) = ParseMips(project);
            if (mipsErr is not null) return ToolAnswer.Refusal(json, mipsErr);
            texture = TextureAsk.Parse(source_provider, project.vram, project.pixels) with
            {
                Mips = mips,
                Images = project.images?.Trim(),
                Crop = project.crop is { } c ? new TextureCrop(c.u ?? 0.5, c.v ?? 0.5, c.size, c.mip ?? 0) : null,
                NativeScale = project.scale is not null,
            };
        }
        // A JSON null is no value, as unset is.
        if (asset_paths is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
            return ToolAnswer.Refusal(json, "error: asset_paths= is now paths= — pass the same list as paths=.");
        if (svc.ConfigPromptOrNull() is { } prompt)
            return ToolAnswer.Refusal(json, prompt);
        // The read/write surface's one refusal shape: ToolAnswer.Refusal strips the prefix on the json document.
        ToolAnswer Refuse(string message) => ToolAnswer.Refusal(json, Wire.RefusalPrefix + message);

        // Every list through the one door, each taking what its own entries are made of.
        var pathsIn = paths.Read("paths", ListKind.Path);
        var underIn = under.Read("under", ListKind.Path);
        var idsIn = formids.Read("formids", ListKind.FormId);
        var recordsIn = records.Read("records", ListKind.FormId);
        var sourcesIn = from_source.Read("from_source", ListKind.Plugin);
        foreach (var listErr in new[] { pathsIn.Error, underIn.Error, idsIn.Error, recordsIn.Error, sourcesIn.Error })
            if (listErr is not null) return ToolAnswer.Refusal(json, listErr);
        var underTokens = underIn.Tokens;
        if (WalkGrammar.ReadAssetWalk(svc.Types, walk, out var walkValues) is { } walkErr) return ToolAnswer.Refusal(json, walkErr);
        bool walking = walkValues is not null;
        if (texture is not null && (walking ? "walk=" : links ? "links=" : counts_only ? "counts_only=" : null) is { } notTexture)
            return Refuse($"the texture form takes no {notTexture}; select textures by paths, under, formids or provider.");

        if (recordsIn.Tokens is { Length: > 0 } && !walking)
            return Refuse("records= seeds the walk — pass walk=true, or a walk object, with it.");
        if (!walking && pathsIn.Tokens is not { Length: > 0 } && underTokens is not { Length: > 0 }
            && idsIn.Tokens is not { Length: > 0 } && string.IsNullOrWhiteSpace(provider))
            return Refuse("paths, under, formids and provider are all empty. Pass Data-relative asset path(s) in " +
                          "paths (e.g. 'textures/armor/iron/cuirass_1.dds'), a Data-relative directory or glob " +
                          "in under (e.g. 'meshes/actors/character/facegendata/facegeom/Skyrim.esm'), NPC " +
                          "FormID(s) in formids (e.g. '01A51A:Dawnguard.esm') for their FaceGen pairs, or a mod or " +
                          "archive name in provider for every file it ships.");
        // The one set of transport checks, both lanes. The window's own refusal, from the window: this tool and housecarl_skse answer the same input class.
        var window = new RowWindow(offset, limit);
        if (window.Error is { } bad) return ToolAnswer.Refusal(json, bad);
        int cap = Wire.Cap(max_chars);

        var toFile = to_file?.Trim();
        bool wantFile = toFile is { Length: > 0 };
        if (wantFile)
        {
            // The same validator the records surface runs: absolute, .jsonl, and outside the pruned results directory.
            if (Artifacts.ValidateToFile(toFile!, svc.ResultsDir) is { } verr) return ToolAnswer.Refusal(json, verr);
            // The same pair the records lanes refuse, in the same words: one returns the census, the other writes the rows.
            if (counts_only) return ToolAnswer.Refusal(json, Artifacts.CountsOnlyWithToFile);
            if (offset > 0)
                return ToolAnswer.Refusal(json, "error: to_file= captures the COMPLETE result (the artifact is never a " +
                                         "window), so offset= has nothing to page — drop offset=.");
        }
        if (counts_only && links)
            return ToolAnswer.Refusal(json, "error: links= lists each mesh's files on its row, and counts_only= returns a census " +
                                     "with no rows — drop one of them.");
        // A census covers the whole selection, so there is no selection window for offset= to move.
        if (counts_only && offset > 0)
            return ToolAnswer.Refusal(json, "error: " + ReadSentences.NoOffsetOnCountTable("counts_only="));
        if (walking && links) return ToolAnswer.Refusal(json, ReadSentences.WalkWithLinks);
        // After the cheap refusals: an '@file' with an epoch captures the view to compare it.
        var (exclusion, exErr) = FileExclusion.Read(exclude, svc);
        if (exErr is not null) return ToolAnswer.Refusal(json, exErr);
        // to_file= covers the whole walk, so limit= is ignored under it, as on the row lane.
        if (walking) return Walk(svc, walkValues!, pathsIn, underTokens, idsIn, provider, recordsIn, sourcesIn.Tokens, source_provider,
                              wantFile ? RowWindow.All : window, wantFile ? toFile : null, counts_only, json, cap, exclusion);

        // The walk's own inputs, given without it, change nothing here: said, not dropped.
        var callNotes = new List<string>();
        if (sourcesIn.Tokens is { Length: > 0 }) callNotes.Add(ReadSentences.WalkOnlyInput("from_source="));
        if (!string.IsNullOrWhiteSpace(source_provider) && texture is null) callNotes.Add(ReadSentences.WalkOnlyInput("source_provider="));

        var (pathTokens, _, pathEcho, _) = pathsIn;
        var (idTokens, idDemand, idEcho, _) = idsIn;

        // The FormID door parses the plugin-qualified form without touching the index; AssetStatus then reads each NPC, its templates and races.
        var door = FormIdDoor.For(svc);
        // Every token that is not a FormID answers as ONE error row, whatever the door threw: a runtime FormID on an order that cannot build would otherwise escape to Guard.
        var seeds = (idTokens ?? Array.Empty<string>()).Select(raw => FaceGenSeed.Parse(door, raw, "Expected 'XXXXXX:Plugin.esp'.")).ToList();

        // A FORMIDS artifact is epoch-checked against the build answering now. A PATHS artifact is not, deliberately: a
        // path is a string answered live off the VFS, and gating it would refuse the sweep-fix-re-ask loop this exists
        // for. The stamp is captured only where something needs it, and it is allowed to FAIL — every row is read off
        // the VFS, so an order whose plugins do not resolve must not stop the call.
        OrderStamp? order = null;
        string? noEpochBecause = null;
        if (wantFile || idDemand is not null) (order, noEpochBecause) = TryStamp(svc);
        if (idDemand is { } demand)
        {
            if (noEpochBecause is not null)
                return ToolAnswer.Refusal(json, $"error: formids= artifact '{demand.Path}' was captured at epoch={demand.Epoch}, " +
                                         $"and this call could not build a load order to check it against — {noEpochBecause} " +
                                         "Fix the order and retry; there is deliberately no unchecked re-entry. A list " +
                                         "of PATHS re-enters through paths= without a build, because a path " +
                                         "answers off the VFS alone.");
            if (demand.Epoch != order!.Epoch)
                return ToolAnswer.Refusal(json, "error: " + RecordReads.ArtifactEpochMismatch(demand, order.Epoch));
        }

        // counts_only= resolves the WHOLE selection, as to_file= does: a census of a window would answer about a window while the rows that need paging had no knob.
        var data = svc.AssetStatus(pathTokens ?? Array.Empty<string>(), underTokens, counts_only ? 0 : limit, offset, seeds,
                                   wholeSelection: wantFile || counts_only, provider: provider, links: links, exclude: exclusion,
                                   texture: texture);
        // The declared-cost refusal (the selection was counted and is past the bound) or an unknown provider: nothing was resolved.
        if (data.Refusal is { } refused) return ToolAnswer.Refusal(json, refused);
        if (callNotes.Count > 0) data = data with { Notes = callNotes };

        if (counts_only)
            return ToolAnswer.Served(json ? JsonWire.RenderAssetCensus(data, cap, limit) : AssetCensus.Render(data, cap, limit));

        KeyValuePair<string, string>[] Echo()
        {
            var e = new List<KeyValuePair<string, string>>
            {
                new("paths", pathEcho ?? $"{pathTokens?.Length ?? 0} inline path(s)"),
                new("under", underIn.EchoSource ?? (underTokens is { Length: > 0 } ? string.Join(",", underTokens) : "<none>")),
                new("formids", idEcho ?? $"{seeds.Count} inline formid(s)"),
                new("provider", data.Provider ?? "<none>"),
                new("read_incomplete", data.ReadIncomplete ? "true" : "false"),
                new("discovery_warnings", data.Warnings.Count.ToString()),
            };
            // Only when given, so a file of a call without it is main's.
            if (exclusion is not null) e.Insert(4, new("exclude", exclusion.Echo));
            if (texture is not null)
            {
                e.Add(new("project", string.Join(", ", new[] { "texture", texture.Vram ? "vram" : null, texture.Pixels ? "pixels" : null,
                                                                texture.Images is null ? null : "images" }.OfType<string>())));
                e.Add(new("copies", texture.Token));
                e.AddRange(TextureFields.MipsEcho(texture));
                if (texture.Images is not null) e.AddRange(TextureJson.ImageEcho(texture));
            }
            // WHICH rows the file holds, in the records lane's spelling — a re-read months later has no conversation to recover it from. Never on the to_file= arm, which is never a window.
            if (!wantFile && data.Selected != data.Results.Count)
                e.Add(new("window", data.Results.Count == 0
                    ? $"window: no rows — offset={data.Offset} is past the end of the {data.Selected}-path selection"
                    : $"window: rows {data.Offset + 1}–{data.Offset + data.Results.Count} of {data.Selected} (limit={data.Limit}, offset={data.Offset})"));
            return e.ToArray();
        }

        if (!wantFile)
        {
            string Inline(SpillState? sp, out bool cut) => json
                ? JsonWire.RenderAssetStatus(data, cap, sp, out cut)
                : AssetWire.Render(data, cap, sp, out cut);

            var rendered = Inline(null, out var truncated);
            if (!truncated) return ToolAnswer.Served(rendered);
            // SPEC §2.1.1: an over-ceiling read result is written whole to the results directory and the response names the
            // file. The stamp is taken only here, so an ordinary sweep still builds no record index.
            if (order is null && noEpochBecause is null) (order, noEpochBecause) = TryStamp(svc);
            using var reservation = ResultsStore.Reserve(svc.ResultsDir, ToolNames.AssetStatus, order?.Epoch ?? "none");
            var (auto, autoErr) = AssetArtifact.Write(data, reservation, "ceiling", order, Echo(), noEpochBecause);
            return ToolAnswer.Served(Inline(autoErr is null ? SpillState.Spilled(auto!, manifestOnly: false) : SpillState.WriteFailed(autoErr), out _));
        }

        var (spill, artErr) = AssetArtifact.Write(data, ArtifactTarget.Named(toFile!), "to_file", order, Echo(), noEpochBecause);
        if (artErr is not null) return ToolAnswer.Refusal(json, "error: " + artErr);
        var manifestOnly = AssetArtifact.RenderManifestOnly(data, spill!, json, cap);
        // The text lane's ceiling arm; the json document caps itself as it writes.
        return ToolAnswer.Served(json ? manifestOnly : RenderCap.Settle(manifestOnly, cap));
    });

    /// <summary>PROJECT on asset_status: one form, with its sub-parameters inside it.</summary>
    public sealed class AssetProject
    {
        [Description("The form: 'texture', the one form. Required whenever project is given.")]
        public string? form { get; set; }

        [Description("texture form: add vram_bytes, the whole mip chain's bytes in video memory (× 6 for a cubemap, an " +
                     "archived copy's from its header, never its stored size), installed and not resident; a format with " +
                     "no GPU equivalent is marked vram_inferred in caveats. Default false.")]
        public bool vram { get; set; }

        [Description("texture form: decode each copy read and add its pixel facts, one entry per slice (cube face or array " +
                     "item) per asked mip (mip 0 unless mips says otherwise), in decode order: slice, mip, width_px, height_px, then r_min, r_max, r_mean, g_min, g_max, " +
                     "g_mean, b_min, b_max, b_mean, a_min, a_max, a_mean, and alpha_zero_share and alpha_full_share (the share of " +
                     "the image's texels whose alpha is 0, and whose alpha is full: 255, or 1.0 decoded as float). Under " +
                     "pixels_0_255 for a format decoded to bytes, pixels_float for one decoded to floats (R16G16B16A16 and " +
                     "BC6H); a channel the format " +
                     "lacks is reported as the decoder fills it (0, alpha full). Exact counts only: no threshold, class or " +
                     "verdict. A copy whose pixels are not read has pixel_error instead (not a DDS, a format with no decode checked " +
                     "against texconv, a volume, fewer bytes than its chain, a side over 16,384, more mips than reach 1x1, a " +
                     "block-compressed side not a multiple of 4, or a float value that is not finite). Refused when the window " +
                     "(after limit and offset) holds more than " + TextureAsk.PixelCopiesText + " copies the call would read, every " +
                     "provider's under '" + AssetSourceChoice.AllToken + "', none for a path with no such copy (to_file=: the " +
                     "whole selection). Default false.")]
        public bool pixels { get; set; }

        [Description("texture form, with pixels: the mip levels whose pixel facts are given, for every slice: a list of " +
                     "levels such as [0, 1], or \"all\" for every level. Default [0], the full-size image. A level past a " +
                     "copy's chain is left out of that copy's entries (its mips gives the chain's length).")]
        public JsonElement? mips { get; set; }

        [Description("texture form, with pixels: an absolute folder to draw each path's copies into as PNGs, winner first. " +
                     "'<name>__<8 hex>__overview_<n>.png' (name: the path's file name, lower-cased, no extension): every copy's top level " +
                     "(slice 0) side by side, each copy's long side at one shared size (a smaller copy not enlarged) that fits " + TextureImages.FitText + " px on the PNG's long side, " +
                     "each label saying that copy's exact scale; a copy is " +
                     "shrunk to no less than " + TextureImages.MinSideText + " px on its long side, so past what fits the panels go on into " +
                     "numbered PNGs. '__detail_<n>.png': the same UV region of every copy at native texels (crop below; the " +
                     "centre by default, " + TextureImages.DetailTexelsText + " texels across the copy with the longest side), split the same way, never scaled. Alpha is " +
                     "its own panel where the format stores it. A copy whose pixels are not read gets an empty panel saying why. " +
                     "Labels are the row's own fields as 'key: value', also in the PNG's UTF-8 text (iTXt), with each panel's " +
                     "place. A path's first row has images, unless the path has no copy to read (that row is its error): one entry per PNG with kind, part, parts, file, written, error, " +
                     "replaced, replaced_same_bytes and replaced_note. Refused, before any copy is decoded, past " +
                     TextureImageCaps.PngsText + " PNGs or " + TextureImageCaps.BytesText + " bytes of pixels (width x height x 4 of each PNG) per call.")]
        public string? images { get; set; }

        [Description("texture form, with images: the detail's region, {u, v, size, mip}: u and v its centre in UV, 0-1 " +
                     "(default 0.5); size its side as a share of each copy's crop mip, over 0 up to 1 (default: " +
                     TextureImages.DetailTexelsText + " texels across the copy with the longest side at its crop mip); mip the level cut (default 0; a copy " +
                     "with fewer mips gives its last). Refused when a copy's region would not fit a " + TextureImages.FitText + " px PNG.")]
        public TextureCropArg? crop { get; set; }

        [Description("texture form, with images: \"native\" draws the overview at every copy's full size, for a person to " +
                     "look at: its overview PNGs may pass " + TextureImages.FitText + " px, and go on into numbered PNGs. Default " +
                     "(unset, echoed as \"fitted\"): the overview as images describes it.")]
        public string? scale { get; set; }
    }

    /// <summary>The detail region as the caller gives it.</summary>
    public sealed class TextureCropArg
    {
        public double? u { get; set; }
        public double? v { get; set; }
        public double? size { get; set; }
        public int? mip { get; set; }
    }

    /// <summary>The mip levels project.mips asks for, ascending (mip 0 unset), or why it is refused.</summary>
    static (TextureMips Mips, string? Error) ParseMips(AssetProject p)
    {
        if (p.mips is not { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } m) return (TextureMips.Top, null);
        if (!p.pixels) return (TextureMips.Top, "error: project.mips needs project.pixels=true; it picks the mip levels whose pixel facts are given.");
        if (m.ValueKind == JsonValueKind.String && m.GetString()!.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
            return (new TextureMips(null), null);
        if (m.ValueKind == JsonValueKind.Array && m.GetArrayLength() > 0
            && m.EnumerateArray().All(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var level) && level >= 0))
            return (new TextureMips(m.EnumerateArray().Select(e => e.GetInt32()).Distinct().Order().ToList()), null);
        return (TextureMips.Top, $"error: project.mips={m.GetRawText()} is not a list of mip levels (0 or more, e.g. [0, 1]) or \"all\".");
    }

    /// <summary>Why the texture form's image members do not go together, or null.</summary>
    static string? ImagesError(AssetProject p)
    {
        bool images = p.images is not null;
        if (images && !p.pixels) return "error: project.images needs project.pixels=true; the images are drawn from the decoded pixels.";
        if (p.crop is not null && !images) return "error: project.crop needs project.images; it moves the detail image's region.";
        if (p.scale is not null && !images) return "error: project.scale needs project.images; it sizes the overview image.";
        if (images && !Path.IsPathFullyQualified(p.images!.Trim()))
            return $"error: project.images='{p.images}' is not an absolute folder path; pass one, e.g. 'D:/texture-images'.";
        if (p.scale is not null && !p.scale.Trim().Equals("native", StringComparison.OrdinalIgnoreCase))
            return $"error: project.scale='{p.scale}' is not a scale; the one scale is \"native\".";
        if (p.crop is { } c && (c.u is < 0 or > 1 || c.v is < 0 or > 1 || c.size is <= 0 or > 1 || c.mip is < 0))
            return "error: project.crop takes u and v from 0 to 1, size over 0 up to 1, and mip 0 or more.";
        return null;
    }

    /// <summary>The order's stamp for an artifact, or why it could not be read. What READING the order can throw, and
    /// nothing else: a held profile file, a denied read, an order with no active plugins; anything else is a bug.</summary>
    internal static (OrderStamp? Order, string? NoEpochBecause) TryStamp(LoadOrderService svc)
    {
        try { return (svc.CaptureView().Stamp, null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { return (null, Guard.Flatten(ex.Message)); }
    }

    /// <summary>The walk=true lane: the selection's paths and the records= keys seed <see cref="LoadOrderService.AssetWalk"/>.
    /// The tool's transport checks have run: <paramref name="window"/> is legal, <paramref name="toFile"/> validated.</summary>
    static ToolAnswer Walk(LoadOrderService svc, WalkGrammar.Values values, ListRead pathsIn, string[]? under, ListRead idsIn, string? provider,
                       ListRead recordsIn, string[]? from_source, string? source_provider,
                       RowWindow window, string? toFile, bool countsOnly, bool json, int cap, FileExclusion? exclude)
    {
        // Each FormID artifact, formids= and records= alike, is epoch-checked the same way the row lane checks one.
        var demands = new[] { idsIn.Demand, recordsIn.Demand }.OfType<HousecarlCore.ArtifactDemand>().ToList();
        if (demands.Count > 0 && svc.CaptureView().Stamp.Epoch is var epoch)
            foreach (var demand in demands)
                if (demand.Epoch != epoch)
                    return ToolAnswer.Refusal(json, "error: " + RecordReads.ArtifactEpochMismatch(demand, epoch));
        var pathTokens = pathsIn.Tokens;
        var formids = idsIn.Tokens;
        var door = FormIdDoor.For(svc);
        // A seed token that is not a FormID is its own error node, edge 'seed'; the other seeds walk.
        var badSeeds = new List<(string Raw, string Error)>();
        const string Spelling = " Expected 'XXXXXX:Plugin.esp'.";
        var keys = new List<Mutagen.Bethesda.Plugins.FormKey>();
        foreach (var raw in recordsIn.Tokens ?? Array.Empty<string>())
        {
            var seed = WalkGrammar.ParseSeed(raw, door.Parse);
            if (seed.Key is { } k) keys.Add(k); else badSeeds.Add((raw, Guard.Flatten(seed.Error!) + Spelling));
        }
        var seeds = new List<FaceGenSeed>();
        foreach (var raw in formids ?? Array.Empty<string>())
        {
            var seed = WalkGrammar.ParseSeed(raw, door.Parse);
            if (seed.Key is { } k) seeds.Add(new FaceGenSeed(raw, k, null)); else badSeeds.Add((raw, Guard.Flatten(seed.Error!) + Spelling));
        }
        var paths = new List<string>();
        var keyed = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        List<string>? selectorNotes = null;
        if (pathTokens is { Length: > 0 } || under is { Length: > 0 } || seeds.Count > 0 || !string.IsNullOrWhiteSpace(provider) || exclude is not null)
        {
            // formids= seeds read their face through from_source=, as records= seeds do.
            var sel = svc.AssetStatus(pathTokens ?? Array.Empty<string>(), under, 0, 0, seeds, wholeSelection: true, provider: provider,
                                      faceSources: from_source is { Length: > 0 } ? new FaceSources(from_source, "from_source", AssetLayers.RecordSourcesUnset) : null,
                                      exclude: exclude);
            if (sel.Refusal is { } refused) return ToolAnswer.Refusal(json, refused);
            selectorNotes = sel.SelectorNotes?.ToList() ?? new List<string>();
            foreach (var r in sel.Results)
            {
                // A formids= NPC with no FaceGen pair is a note with its reason, not a seed path.
                if (r.FormId is not null && r.Error is not null) { selectorNotes.Add($"formids '{r.FormId}': {r.Error}"); continue; }
                // A bad explicit path stays a seed, so the walk answers it as its own error node.
                paths.Add(r.RelPath);
                // A formids= row's path is named by the root NPC's id, so it is keyed.
                if (r.Slot is not null) keyed[r.RelPath] = r.FaceNote;
            }
        }
        var w = svc.AssetWalk(paths, keys, from_source, source_provider, keyed, values, badSeeds);
        if (w.Refusal is { } wr) return ToolAnswer.Refusal(json, wr);
        // from_source= is read only by a record seed that parses; with none it is said, not dropped.
        if (from_source is { Length: > 0 } && keys.Count == 0 && seeds.Count == 0)
            w = w with { Notes = w.Notes.Prepend(ReadSentences.FromSourceWithoutRecordSeed).ToList() };
        // Walk values move only the walk from records= seeds; with none they are said unused. The defaults are walk=true's.
        // through's edge kinds choose the rows of a path-only walk too, so they are not counted here.
        if (keys.Count == 0 && (values.Depth != WalkGrammar.AssetDefaultDepth || values.MaxNodes != WalkGrammar.DefaultMaxNodes
                                || values.Through is not null || values.Exclusions.Count > 0 || values.Follow is not null))
            w = w with { Notes = w.Notes.Prepend(ReadSentences.WalkValuesWithoutRecordSeed).ToList() };
        // counts_only= refuses offset= and to_file= at the front door, so the window is limit= alone, capping the tables.
        if (countsOnly) return ToolAnswer.Served(AssetWalkWire.RenderCounts(w, selectorNotes, cap, json, window.Limit));

        // The seeds given, so a file re-read later says what was walked: paths= and formids= by their list's source, else counted; under= as its tokens; provider= trimmed; records= by its list's source, else its tokens.
        var seedEcho = new List<KeyValuePair<string, string>>();
        if (pathTokens is { Length: > 0 }) seedEcho.Add(new("paths", pathsIn.EchoSource ?? $"{pathTokens.Length} inline path(s)"));
        if (under is { Length: > 0 }) seedEcho.Add(new("under", string.Join(",", under)));
        if (formids is { Length: > 0 }) seedEcho.Add(new("formids", idsIn.EchoSource ?? $"{formids.Length} inline formid(s)"));
        if (!string.IsNullOrWhiteSpace(provider)) seedEcho.Add(new("provider", provider.Trim()));
        if (exclude is not null) seedEcho.Add(new("exclude", exclude.Echo));
        if (recordsIn.Tokens is { Length: > 0 } recs) seedEcho.Add(new("records", recordsIn.EchoSource ?? string.Join(",", recs)));

        if (toFile is not null)
        {
            var (fOrder, fNoEpoch) = TryStamp(svc);
            var (file, fileErr) = AssetWalkWire.Write(w, ArtifactTarget.Named(toFile), "to_file", fOrder, fNoEpoch, seedEcho);
            if (fileErr is not null) return ToolAnswer.Refusal(json, "error: " + fileErr);
            return ToolAnswer.Served(AssetWalkWire.Render(w, selectorNotes, cap, json, SpillState.Spilled(file!, manifestOnly: true), window, out _));
        }
        var rendered = AssetWalkWire.Render(w, selectorNotes, cap, json, null, window, out var cut);
        if (!cut) return ToolAnswer.Served(rendered);
        // SPEC §2.1.1, as the row lane does: the whole walk to the results directory, the response naming it.
        var (order, noEpochBecause) = TryStamp(svc);
        using var reservation = ResultsStore.Reserve(svc.ResultsDir, ToolNames.AssetStatus, order?.Epoch ?? "none");
        var (spill, spillErr) = AssetWalkWire.Write(w, reservation, "ceiling", order, noEpochBecause, seedEcho);
        return ToolAnswer.Served(AssetWalkWire.Render(w, selectorNotes, cap, json,
                                    spillErr is null ? SpillState.Spilled(spill!, manifestOnly: false) : SpillState.WriteFailed(spillErr), window, out _));
    }
}

/// <summary>Renders <see cref="AssetStatusData"/>: the build-level alarms first, then one block per queried path —
/// winner and every provider in precedence order. Contention is worded neutrally; the list is bounded by max_chars.</summary>
static class AssetWire
{
    /// <summary>The one header line both renders open with: the profile, and how many paths the SELECTION named.</summary>
    internal static string Header(AssetStatusData d) =>
        new StringBuilder("asset status — profile '")
            .Append(d.ProfileName.Length > 0 ? d.ProfileName : "(unconfigured)")
            .Append("'  (").Append(d.Selected).Append(" path").Append(d.Selected == 1 ? "" : "s")
            .Append(" selected").Append(d.Provider is { } p ? ", provider \"" + p + "\"" : "").Append(')').ToString();

    public static string Render(AssetStatusData d, int cap) => Render(d, cap, null, out _);

    /// <summary><paramref name="spill"/> is this call's artifact disposition, charged before the first path; <paramref name="truncated"/> is what the caller auto-spills on.</summary>
    public static string Render(AssetStatusData d, int cap, SpillState? spill, out bool truncated)
    {
        var header = Header(d);

        var spillText = Wire.SpillText(spill);
        var body = BatchRender.Render(
            header, d.Results, "path(s)", cap,
            // Alarms come before the per-path list so a long batch cannot truncate them away.
            (sb, room) =>
            {
                BatchRender.AppendReadFailures(sb, d.BsaFailures, "an asset", room);
                BatchRender.AppendRootFailures(sb, d.RootFailures, "an asset", room);
                BatchRender.AppendDiscoveryWarnings(sb, d.Warnings, room);
                AppendSelectorNotes(sb, d.SelectorNotes, room);
                AppendNotes(sb, d.Notes, room);
            },
            (sb, r) => AppendPath(sb, r, d),
            out int rendered,
            // The accounting block is priced INSIDE max_chars, the way the check sweep's footer is, so max_chars means the same on this tool as on every other.
            reserve: AccountingReserve(d) + spillText.Length);

        var counts = Tally(d, rendered);
        truncated = counts.Truncated > 0;
        return RenderCap.Settle(body + TransportAccounting.Compose(counts, RowNoun, everySentence: false) + spillText, cap);
    }

    /// <summary>What this family's accounting counts.</summary>
    const string RowNoun = "path(s)";

    /// <summary>What each under= selector had to say for itself, above the per-path list so a truncated sweep
    /// cannot cut it away. Capped like its sibling alarm blocks, because the input can be thousands of selectors.</summary>
    internal static void AppendSelectorNotes(StringBuilder sb, IReadOnlyList<string>? notes, RenderCap cap)
    {
        if (notes is not { Count: > 0 }) return;
        // The heading carries the count and is written whatever the budget: a selector that matched nothing must not vanish into a render that then reads as complete.
        sb.Append("\n[!] under (").Append(notes.Count).Append("):\n");
        BatchRender.AppendLines(sb, notes, "selector(s)", cap);
    }

    /// <summary>The call's own notes, beside the selector notes and not under their heading; nothing when there are none.</summary>
    internal static void AppendNotes(StringBuilder sb, IReadOnlyList<string>? notes, RenderCap cap)
    {
        if (notes is not { Count: > 0 }) return;
        sb.Append("\n[!] notes (").Append(notes.Count).Append("):\n");
        BatchRender.AppendLines(sb, notes, "note(s)", cap);
    }

    /// <summary>What this response actually did, in the shared TRANSPORT vocabulary: the selection total, the window rendered, and the four distinct omissions.</summary>
    internal static TransportCounts Tally(AssetStatusData d, int rendered) =>
        TransportAccounting.Tally(d.Selected, d.Results.Count, rendered, new RowWindow(d.Offset, d.Limit), d.NoteCount);

    /// <summary>The widest counts this response could state — what the json lane's tail reserve measures.</summary>
    internal static TransportCounts Widest(AssetStatusData d) =>
        TransportAccounting.Widest(d.Selected, d.Results.Count, new RowWindow(d.Offset, d.Limit), d.NoteCount);

    /// <summary>The chars held back from max_chars so the accounting block is always affordable.</summary>
    internal static int AccountingReserve(AssetStatusData d) =>
        TransportAccounting.Reserve(d.Selected, d.Results.Count, new RowWindow(d.Offset, d.Limit), d.NoteCount, RowNoun);

    static void AppendPath(StringBuilder sb, AssetPathResult r, AssetStatusData d)
    {
        sb.Append('\n').Append(r.RelPath);
        // Only on a row the formids= SELECT derived, so a plain path block is byte-for-byte the block it always was.
        if (r.FormId is not null)
        {
            sb.Append("   (").Append(r.FormId);
            if (r.Slot is { } s) sb.Append(", facegen ").Append(FaceGenPath.Token(s));
            sb.Append(')');
        }
        sb.Append('\n');
        if (r.FaceNote is { } face) sb.Append("  face: ").Append(face).Append('\n');

        if (r.Error is not null)                                // a rejected path: drive-rooted, or escaping with '..'
        {
            sb.Append("  error: ").Append(r.Error).Append('\n');
            return;
        }

        var hit = r.Hit!;
        if (!hit.Exists)
        {
            sb.Append("  ABSENT — ").Append(AbsentWords.Why(hit.Hidden)).Append('\n');
            // Each suggestion was verified by re-resolving its Data form (root added or data\ dropped). Backticks, not single quotes — an asset path can carry the author's own apostrophes.
            if (r.PrefixSuggestions is { Count: > 0 } sug)
                sb.Append("  did you mean ").Append(string.Join(" or ", sug.Select(s => "`" + s + "`")))
                  .Append(sug.All(s => AssetPathHint.AddsRootOnly(r.RelPath, s))
                      ? "?  (a path read off a record is relative to its root folder, not to Data)\n"
                      : "?  (" + AssetPathHint.DataPrefixSentence + ")\n");
            // Both incomplete-scan conditions hedge an ABSENT at the point of use, not only in the top-of-output note: the asset could exist where we did not look.
            if (d.BsaFailures.Count > 0)
                sb.Append("  [!] but an archive failed to read this build (see the read-failure note above), so " +
                          "\"absent\" may be incomplete — the asset could live in the unreadable archive.\n");
            if (d.Warnings.Count > 0)
                sb.Append("  [!] some archives were not scanned this build (see the discovery note above), so " +
                          "\"absent\" may be incomplete — base-game assets live in BSAs that weren't enumerated.\n");
            if (d.RootFailures.Count > 0)
                sb.Append("  [!] but a loose root failed to read this build (see the root note above), so " +
                          "\"absent\" may be incomplete — the asset could live in the root that was not read.\n");
            AppendStanding(sb, d, r);
            AppendPair(sb, r);
            return;
        }
        AppendLinks(sb, r, d.Provider is null ? null : hit.Winner);

        // The provider token is spelled by the one formatter the asset surface uses, so the name printed here is
        // the name a source selector accepts. The owning mod rides the WINS: line only on a formids= row.
        sb.Append("  WINS: ").Append(Provider(hit.Winner!))
          .Append(r.FormId is not null ? Mod(hit.Winner!) : "").Append('\n');
        sb.Append("  providers (").Append(hit.Providers.Count).Append("): ");
        for (int i = 0; i < hit.Providers.Count; i++)
        {
            if (i > 0) sb.Append(" > ");
            sb.Append(Provider(hit.Providers[i]));
        }
        sb.Append('\n');
        if (hit.Ambiguous)
            sb.Append("  note: more than one source provides this — the winner above is the precedence call (loose " +
                      "beats BSA; among BSAs the latest-loaded plugin wins). Verify only if that's unexpected.\n");
        // A loose copy MO2 hides provides nothing, so the winner above stands; said, so the hidden copy is not a surprise.
        if (hit.Hidden is { } hidden)
            sb.Append("  note: another loose copy is ").Append(hidden.Sentence()).Append(", so it provides nothing.\n");
        AppendStanding(sb, d, r);
        AppendPair(sb, r);
    }

    /// <summary>The files a mesh names, on a links= call only: where in the mesh, the string as stored, and the Data path
    /// with its winner. On a provider= call the heading names the copy read, the winner's, whatever provider= names.</summary>
    static void AppendLinks(StringBuilder sb, AssetPathResult r, AssetProvider? copy)
    {
        if (r.LinksError is { } err) { AppendLinksNotRead(sb, err); return; }
        if (r.Links is not { } links) return;
        sb.Append("  links (").Append(links.Count).Append(')');
        if (copy is not null) sb.Append(", of the winning copy ").Append(Provider(copy));
        sb.Append(":\n");
        foreach (var l in links) AppendLink(sb, l, slotName: false);
    }

    /// <summary>Why a mesh's links could not be read, as both surfaces that list them print it.</summary>
    internal static void AppendLinksNotRead(StringBuilder sb, string err) => sb.Append("  links: not read — ").Append(err).Append('\n');

    /// <summary>One file a mesh names, as both asset_status links= and nif_inspect's paths section print it: the kind,
    /// where in the mesh (with the slot table's label when asked), the string as stored, then the Data path with its
    /// winner, ABSENT with the reason a hidden copy gives, or why the string names no Data path. A slot the shape's
    /// shader never loads is "not read", never ABSENT. A FaceGen head's slot 6 says its string is not loaded and names
    /// the keyed tint the face loads with its standing, or that no NPC in the order draws the head.</summary>
    internal static void AppendLink(StringBuilder sb, ResolvedNifLink l, bool slotName)
    {
        sb.Append("    ").Append(l.Link.Kind.Token()).Append(" — ").Append(l.Link.Where);
        if (slotName && l.Link.Slot is { } slot) sb.Append(" (").Append(slot.Label).Append(')');
        sb.Append(": `").Append(l.Link.Raw).Append("`\n");
        if (l.Link.Face is { } face) { AppendFaceTint(sb, l, face); return; }
        if (l.Link.Error is { } le) { sb.Append("      data path: none — ").Append(le).Append('\n'); return; }
        sb.Append("      data path: ").Append(l.Link.DataPath).Append("  ");
        if (l.Hit is not { Exists: true, Winner: not null } && l.Link.Slot is { Read: SlotRead.NotRead })
            sb.Append("not read — this shape's shader never loads the slot, and nothing provides it")
              .Append(l.Hit?.Hidden is { } nh ? ": " + nh.Sentence() : "");
        else AppendHitStanding(sb, l.Hit);
        sb.Append('\n');
    }

    /// <summary>A link's standing: its winner, or ABSENT with the reason a hidden copy gives.</summary>
    static void AppendHitStanding(StringBuilder sb, AssetHit? hit)
    {
        if (hit is { Exists: true, Winner: { } w }) sb.Append("WINS: ").Append(Provider(w));
        else sb.Append(hit?.Hidden is { } h ? "ABSENT — " + h.Sentence() : "ABSENT");
    }

    /// <summary>A FaceGen head's slot 6: the string's Data path (or why it names none), not loaded, then the keyed tint the
    /// engine replaces it with at head attach, with its standing, or that no NPC in this order draws the head.</summary>
    static void AppendFaceTint(StringBuilder sb, ResolvedNifLink l, FaceGenHeadKey face)
    {
        sb.Append("      data path: ").Append(l.Link.Error is { } le ? "none — " + le : l.Link.DataPath).Append("  ").Append(FaceTintNotLoaded).Append('\n');
        sb.Append("      face tint: ").Append(face.Tint).Append("  ");
        if (l.Head is { Drawn: false }) sb.Append(NoNpcDraws);
        else
        {
            AppendHitStanding(sb, l.Hit);
            if (l.Head is { Error: { } err }) sb.Append(" (").Append(DrawnUnread).Append(err).Append(')');
        }
        sb.Append('\n');
    }

    /// <summary>A head no NPC in the order draws, in place of its tint's standing.</summary>
    internal const string NoNpcDraws = "no NPC in this order draws this head";

    /// <summary>The lead of the reason whether an NPC draws a head was not read.</summary>
    internal const string DrawnUnread = "whether an NPC in this order draws this head was not read — ";

    /// <summary>A walk's note on the keyed tint it reached from a head: no NPC draws the head, or why that was not read.</summary>
    internal static string? HeadNote(HeadDraw head)
        => head is { Drawn: false } ? NoNpcDraws : head.Error is { } err ? DrawnUnread + err : null;

    /// <summary>The links= and paths descriptions' sentence on a FaceGen head's slot 6.</summary>
    internal const string FaceTintLinkWords =
        "On a FaceGen head (facegeom\\<plugin>\\<00 FormID>.nif), a FaceTint shape's slot 6 is 'not loaded': the game replaces " +
        "it with the tint at the head's own key, printed as 'face tint:' with that file's winner or ABSENT, or 'no NPC in " +
        "this order draws this head' when the FormID's winner is no NPC, or an NPC that takes its traits from a template " +
        "(drawn with the template root's head); where that could not be read (a plugin excluded as unreadable may hold the " +
        "NPC, or the order's records did not read), the standing is followed by '(whether an NPC in this order draws this " +
        "head was not read — <why>)'. A walk follows the face tint, not the string, and notes on the tint's node a head no " +
        "NPC draws, or why that was not read.";

    /// <summary>Why a head's slot-6 string has no standing: the engine draws the face with the tint at the head's key.</summary>
    internal const string FaceTintNotLoaded = "not loaded — the game draws a FaceGen head with the tint at the head's own key (face tint, below)";

    /// <summary>The named provider's standing on this path, on a provider= call only.</summary>
    static void AppendStanding(StringBuilder sb, AssetStatusData d, AssetPathResult r)
    {
        if (r.Standing is not { } st) return;
        var hit = r.Hit!;
        sb.Append("  provider \"").Append(d.Provider).Append("\": ").Append(st switch
        {
            ProviderStanding.Wins => "wins",
            ProviderStanding.Shadowed => "shadowed by " + Provider(hit.Winner!) + Mod(hit.Winner!),
            ProviderStanding.Hidden => "holds it, " + hit.Hidden!.Unnamed() + ", so provides nothing",
            _ => "does not provide this path",
        }).Append('\n');
    }

    /// <summary>The OTHER half of the FaceGen pair, beside this one: its path and its own winner, written on a present and an ABSENT row alike. Nothing on a row no FormID derived.</summary>
    static void AppendPair(StringBuilder sb, AssetPathResult r)
    {
        if (r.PairPath is null) return;
        sb.Append("  pair");
        if (r.Slot is { } s) sb.Append(" (").Append(FaceGenPath.Token(FaceGenPath.Other(s))).Append(')');
        sb.Append(": ").Append(r.PairPath).Append('\n');
        sb.Append("    ").Append(r.PairHit is { Exists: true, Winner: { } w }
                                    ? "WINS: " + Provider(w) + Mod(w)
                                    : "ABSENT — " + AbsentWords.Why(r.PairHit?.Hidden)).Append('\n');
        if (r.PairDiffers)
            sb.Append("    [!] the two halves win from DIFFERENT mods — the head geometry and the face tint come from " +
                      "different products, which is the dark-face split.\n");
    }

    /// <summary>The mod folder behind a BSA provider, whose token is the archive's filename. Nothing for a loose provider, whose token IS the mod.</summary>
    static string Mod(HousecarlCore.AssetProvider p)
        => p.OwningMod is { Length: > 0 } m && !string.Equals(m, p.Source, StringComparison.OrdinalIgnoreCase)
            ? $"  [mod: {m}]" : "";

    static string Kind(HousecarlCore.AssetKind k) => k == HousecarlCore.AssetKind.Bsa ? "BSA" : "loose";

    /// <summary>One provider, spelled by the shared formatter: the name inside double quotes with the kind outside them, so the printed token is the token a selector accepts.</summary>
    internal static string Provider(HousecarlCore.AssetProvider p)
        => HousecarlCore.AssetSourceSelection.Describe(p.Source, Kind(p.Kind));
}

/// <summary><c>asset_status</c>'s <c>counts_only=</c> census (SPEC §2.1): what the file layer looks like in
/// AGGREGATE over the paths this call resolved. It covers the WHOLE selection and <c>limit=</c> is spent on the
/// tables' rows instead, which is the thing here that actually needs paging. The two tables, winning and shadowed
/// layers, are the surface's <see cref="HistogramAxis"/>, so only the counters above them are this lane's own.</summary>
static class AssetCensus
{
    /// <summary>The census over one resolution. <see cref="ByLayer"/> is the winning MO2 LAYERS, count descending
    /// then name ascending — the same value the artifact's <c>winner_mod</c> column carries; <see cref="ByShadowed"/>
    /// the layers that provide a copy another layer wins over, in the same order; <see cref="Named"/> the provider= counts.</summary>
    internal readonly record struct Counts(int Selected, int Present, int Absent, int Errors,
                                           int Loose, int Bsa, IReadOnlyList<SweepCount> ByLayer,
                                           IReadOnlyList<SweepCount> ByShadowed, ProviderCounts? Named);

    /// <summary>One named provider over the selection: the paths it ships a copy of, and how many of those it wins and loses.</summary>
    internal readonly record struct ProviderCounts(string Name, int Wins, int Shadowed)
    {
        public int Provides => Wins + Shadowed;
    }

    /// <summary>What the axes are titled, and the notes that keep them honest. A note rides its axis, so it is written whatever the budget says.</summary>
    const string AxisTitle = "winning layers";
    const string AxisNote = "a winning LAYER is a mod folder, the game's own Data folder, or overwrite — the last "
                          + "two are layers rather than mods, so they cannot be sorted or disabled.";
    const string ShadowedTitle = "shadowed layers";
    const string ShadowedNote = "a shadowed layer ships a copy another layer wins over; what a layer provides is its "
                              + "winning count plus its shadowed count.";

    internal static Counts Tally(AssetStatusData d)
    {
        int present = 0, absent = 0, errors = 0, loose = 0, bsa = 0, wins = 0, shadowed = 0;
        var byLayer = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var byShadowed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var losers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in d.Results)
        {
            if (r.Error is not null) { errors++; continue; }
            if (r.Hit is not { Exists: true, Winner: { } win } hit) { absent++; continue; }
            present++;
            if (win.Kind == HousecarlCore.AssetKind.Bsa) bsa++; else loose++;
            var owner = AssetPathResult.Owner(win);
            byLayer[owner] = byLayer.GetValueOrDefault(owner) + 1;
            // Each losing layer once per path, the winner's own layer never: a mod's loose copy and its own archive's are one layer's two copies.
            losers.Clear();
            losers.Add(owner);
            foreach (var p in hit.Providers)
                if (AssetPathResult.Owner(p) is var o && losers.Add(o))
                    byShadowed[o] = byShadowed.GetValueOrDefault(o) + 1;
            switch (r.Standing)
            {
                case ProviderStanding.Wins: wins++; break;
                case ProviderStanding.Shadowed: shadowed++; break;
            }
        }
        // The census always covers the whole selection, so its counters are the selection's — never a window's.
        return new Counts(d.Selected, present, absent, errors, loose, bsa,
                          SweepFindings.Histogram(byLayer), SweepFindings.Histogram(byShadowed),
                          d.Provider is { } name ? new ProviderCounts(name, wins, shadowed) : null);
    }

    /// <summary>The axes this census renders, in one place so the two transports cannot title or note them differently.</summary>
    internal static HistogramAxis[] Axes(Counts c) =>
    [
        new(SweepSubject.AssetWinnerRows, c.ByLayer, AxisTitle, Note: AxisNote),
        new(SweepSubject.AssetShadowedRows, c.ByShadowed, ShadowedTitle, Note: ShadowedNote),
    ];

    /// <summary>The rows one call may render, from its <c>limit=</c>: 0 is no limit.</summary>
    internal static int RowLimit(int limit) => limit > 0 ? limit : int.MaxValue;

    /// <summary>The counter lines — the census's whole answer, written whatever the budget says.</summary>
    static string Counters(Counts c) =>
        $"\ncensus: counted={c.Selected} present={c.Present} absent={c.Absent} errors={c.Errors}\n"
        + $"winners: loose={c.Loose} BSA={c.Bsa}\n"
        + (c.Named is { } n ? $"provider \"{n.Name}\": provides={n.Provides} wins={n.Wins} shadowed={n.Shadowed}\n" : "");

    /// <summary>The text census: the alarms an ABSENT count depends on, the counters, then the two layer axes. The counters are exact whatever the axes' cut.</summary>
    public static string Render(AssetStatusData d, int cap, int limit)
    {
        var c = Tally(d);
        var sb = new StringBuilder(AssetWire.Header(d)).Append('\n');
        // What this response writes whatever the budget says, held back BEFORE the alarms: uncharged, they take
        // the room the census's own answer needs and the response lands over the cap on a cut that would have fitted.
        var room = RenderCap.For(cap, Counters(c).Length + Axes(c).Sum(a => a.TextFixed));
        // The alarms first, for the reason the path render puts them first: an ABSENT count is authoritative only where no archive read failed.
        BatchRender.AppendReadFailures(sb, d.BsaFailures, "an asset", room);
        BatchRender.AppendRootFailures(sb, d.RootFailures, "an asset", room);
        BatchRender.AppendDiscoveryWarnings(sb, d.Warnings, room);
        AssetWire.AppendSelectorNotes(sb, d.SelectorNotes, room);
        AssetWire.AppendNotes(sb, d.Notes, room);

        sb.Append(Counters(c));

        // The one bounded emission path: the budget is the whole cap, because Outstanding reads the live builder.
        var body = new BoundedBody(acct: null, budget: cap, () => sb.Length);
        CheckTextRender.AppendHistogramAxes(sb, body, RowLimit(limit), Axes(c));
        return RenderCap.Settle(sb.ToString().TrimEnd('\n'), cap);
    }
}
