using System.ComponentModel;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;
using Mutagen.Bethesda.Plugins;

namespace HousecarlMcp;

/// <summary>housecarl_records — the read surface: SELECT, SOURCE, PROJECT and TRANSPORT compose in one call over nine form-scoped project forms; contracts in docs/architecture/records-tool-front.md.</summary>
[McpServerToolType]
public static partial class RecordsTools
{
    /// <summary>The rows a lane renders when the caller names no limit=, spelled once so the row lanes and the
    /// count TABLE read an unset limit the same way (#810).</summary>
    internal const int DefaultLimit = 500;

    /// <summary>The field lines one record's deep read may generate when the call writes a to_file= artifact: the
    /// file is not bounded by max_chars, so a sweep reads its records whole up to this; every inline read keeps the
    /// engine's own budget.</summary>
    internal const int ToFileLineBudget = 30_000;

    /// <summary>A caller's limit= turned into a count TABLE's row cap, reading an unset limit exactly as every ROW
    /// lane on this tool reads it — <c>limit &lt;= 0</c> is the 500 default, which is what the parameter description
    /// promises the table too. The asset tool's <c>RowLimit</c> maps the same input to "uncapped" because its own
    /// limit= parameter defaults to 0; this one defaults to 500, so one rule per TOOL is the rule, not one
    /// expression across both (#810, Aaron 2026-09-22).</summary>
    internal static int TableRowLimit(int limit) => limit <= 0 ? DefaultLimit : limit;

    internal static Action? BeforeCutWindowWholeRead;

    /// <summary>The plugins= SELECT scope: which records are considered, as against source=, which decides whose version is read.</summary>
    public sealed class RecordsScope
    {
        [Description("Plugin filenames to scope the scan to, e.g. [\"Requiem.esp\"]; a record several touch is by default shown and matched from the highest-loading one." + ListText.Plugins)]
        public string[]? names { get; set; }

        [Description("When true, keep only records defined in the named plugins, dropping records they only override.")]
        public bool defined_in { get; set; }
    }

    /// <summary>PROJECT — the shape of the answer: one form, with its sub-parameters inside it, so there is no flat spelling for an illegal pairing.</summary>
    public sealed class RecordsProject
    {
        [Description("The form: 'summary' (type, editorid, name, winner and override depth; the default) | 'fields' (named field values; takes fields= and depth=) | 'rows' (a list field folded to one line per element; takes fields= naming the list, or one element as 'Conditions[0]', and depth=, default 4. Each line is the element's own summary plus every sub-field the read found; absent optionals are omitted, and a declared but null link is kept. One call audits a whole condition stack (fields=[\"Conditions\"]). A named field that is not a list is refused) | 'everything' (the full record body; takes depth=) | 'aggregate' (a counted table; takes group_by=) | 'delta' (subject vs reference, differences only: source= is the subject, versus= the reference; takes fields= to narrow. Each line shows the subject's value with the reference's beside it, labelled by plugin; versus=\"previous_provider\" shows what a plugin changed against what sat beneath it) | 'tree' (the conflict view: every provider of each record in priority order, the winner marked (a partial-form override, flag 0x4000 on a CELL, WRLD or DIAL, does not win), each showing only the fields that differ from versus=, default the winner; takes fields=. On a type that owns child records (a cell's placed references, a topic's INFO lines, a worldspace's cells) it also states, per such field, which providers declare children there, or how many do for a singular field such as Cell.Landscape, and says so when none do) | 'info_order' (DIAL topics only: the merged INFO sequence across every touching plugin, with moved lines marked; the 'why does the wrong line play' diagnostic. The game plays the first passing line from the top, and a plugin that re-lists a line without carrying its PNAM appends it to the bottom, so a reorder changes which line answers while no field differs, which a diff cannot show. Select a quest's topics with types=[\"DIAL\"] where=[\"Quest = <quest formid>\"]. source= can fold in one off-order plugin; see source=) | 'chain' (a walk's own paths, endpoints and cycles rather than the records it reached; needs walk=, and carries the NPC template inheritance report and the reverse MGEF carrier rows. A cycle is a record the walk reached again from itself, found over the nodes it entered and reported once per closing link, so the count is a lower bound on distinct loops; the search stops at 200 loops per seed and says so. No cycles over a walk that finished means none; over one cut at walk.depth or walk.max_nodes it means none in what was read). delta and tree compare by content: a list reorder is flagged, and a truncated deep read is reported, never called identical.")]
        public string? form { get; set; }

        [Description("Dotted field paths: read on the fields form, folded on the rows form, narrowed to on delta and tree. E.g. [\"BasicStats.Damage\", \"Keywords\", \"Effects\"]. Index a list or dict element with brackets ('Effects[0].Data.Magnitude'). A path may lead with '*parent', the record that contains this one, as in where=; it chains. On the rows form these name the list(s) to fold, one line per element. On the fields form a step may be quantified: 'Effects[*count]' is one number per record, 'Effects[*]' one row per element in the rows form's row shape, and 'Effects[*].Data.Magnitude' that leaf per element; under format='dense' the extra rows repeat the record's identity columns." + ListText.Names)]
        public string[]? fields { get; set; }

        [Description("fields/rows/everything forms: expansion depth for list, dict and substruct contents (default 1; 4 on the rows form, where a shallower read renders each element as a bare type). fields=[\"Effects\"], depth=4 reaches every effect's Magnitude, Area and Duration.")]
        public int? depth { get; set; }

        [Description("aggregate form only: the count key — 'winner' (by winning plugin), 'type' (by record type; needs types= or plugins=), or 'defined_in' (by defining plugin).")]
        public string? group_by { get; set; }

        [Description("fields/rows/everything forms: annotate every FormLink value with its target's identity (-> editorid \"Name\"). Display only; the token still round-trips to a write.")]
        public bool resolve_names { get; set; }
    }

    /// <summary>The traversal construct: follow record-to-record form links from this call's own SELECT and select what the walk reaches; expanding fields WITHIN a record is project.depth.</summary>
    public sealed class RecordsWalk
    {
        [Description("Link fields that start the walk from each seed, e.g. [\"HeadParts\", \"WornArmor\"]; '*parent' climbs to the record that contains the seed (a REFR to its CELL). Forward only. Omit for every link on the seed." + ListText.Names)]
        public string[]? seed_paths { get; set; }

        [Description("The link path followed at every later hop, or a list of paths, whose links are followed together. \"*\" (default) follows every link; a named path follows one chain, e.g. \"Template\" or \"*parent\"; a list follows each named path's links, e.g. [\"HeadParts\", \"WornArmor\"], and \"*\" in a list beside other paths is refused. A reverse walk takes \"*\" (every link) or \"Effects[].BaseEffect\" (the MGEF carrier walk, one hop, with each carrier's magnitude, area and duration; types= narrows the carriers); under project.form='chain' only the carrier walk renders, so name it." + ListText.Names)]
        public WalkFollow? follow { get; set; }

        [Description("'forward' (default): what the seeds point at. 'reverse': what points at them, at any depth, with no bounding scope; the every-link reverse walk reads the reverse-reference index, built once on first use at the cost of one whole-order link walk, reported in the response. Which NPCs carry an item: formids=[the item], walk={\"direction\": \"reverse\", \"through\": [\"LeveledItem\", \"Outfit\"], \"exclusions\": [{\"match\": \"Npc\", \"severity\": \"stop\"}], \"max_nodes\": 50000}.")]
        public string? direction { get; set; }

        [Description("Maximum hops from a seed (default 16). Nodes at the cap are recorded, not entered, and the response says the cap cut the walk.")]
        public int? depth { get; set; }

        [Description("The node budget (default 2000). Per seed on a forward walk and the carrier walk, at most 250000; one uncapped budget shared by every seed and hop on the every-link reverse walk. A breach keeps what was reached and says so.")]
        public int? max_nodes { get; set; }

        /// <summary>The fixed hard upper bound on the PER-SEED reading of <see cref="max_nodes"/>, and not on the transitive reverse walk's one shared budget; contract in docs/architecture/records-tool-front.md.</summary>
        internal const int Ceiling = 250_000;

        [Description("Record types to stop at (kept, not expanded) or refuse (the call fails), each {match, severity}. Both directions; not on the carrier walk.")]
        public RecordsWalkExclusion[]? exclusions { get; set; }

        [Description("Record types the walk expands through, e.g. [\"LeveledItem\", \"Outfit\"]. Seeds and stop boundaries stay in the reached set; any type not listed is left out and counted. Unset walks every type. Not on the carrier walk. A walk follows record links, not NPC template inheritance: with Npc as a stop boundary, an NPC that takes its inventory from a template is not reached." + ListText.Names)]
        public string[]? through { get; set; }
    }

    /// <summary>How many INIs get their own pointer line before the rest are summed into one.</summary>
    const int NotePointerFiles = 5;

    /// <summary>One line per INI holding notes on lines that reach no record read, and where they are listed.</summary>
    static List<string> SkyPatcherNotePointers(IReadOnlyList<string> files)
    {
        var lines = files.Take(NotePointerFiles)
            .Select(f => $"note(s) on lines that do not reach these records — {ToolNames.Layer} filter={f} lists them")
            .ToList();
        if (files.Count > NotePointerFiles)
            lines.Add($"note(s) in {files.Count - NotePointerFiles} other INI(s) — {ToolNames.Layer} filter=<INI filename> lists each one's");
        return lines;
    }

    public sealed class RecordsWalkExclusion
    {
        [SchemaRequired, Description("The record type, by name or signature (e.g. 'Npc' or 'NPC_').")]
        public string? match { get; set; }

        [SchemaRequired, Description("'stop' (keep a reached node as a boundary, do not expand it) or 'refuse' (fail the whole call).")]
        public string? severity { get; set; }
    }

    [McpServerTool(Name = ToolNames.Records, ReadOnly = true, Title = "Read records"),
     Description(
         "Read Bethesda records from the load order. One read surface: which records (SELECT) x whose version " +
         "(SOURCE) x what shape of answer (PROJECT) compose in one call.\n\n" +
         "A FormID is 'XXXXXX:Plugin.esp': 6 hex digits, a colon, the defining master's filename. The runtime " +
         "form the game, the console, Papyrus, SKSE and crash logs print is accepted too: eight hex " +
         "digits and no plugin name, 'FExxxYYY' for a light plugin or 'XX######' for a full one, with or without " +
         "a leading 0x, resolved against the current load order; the response names the plugin it resolved to " +
         "and prints each record's runtime FormID beside its own. It is taken wherever a parameter holds only " +
         "FormIDs (formids=, references=, walk seeds, a where= 'formid in [...]' list), and by a where= '=', '!=', 'in' " +
         "or 'not in' operand on a link field or condition target (as that form) or raw bytes (as hex text); " +
         "an unresolved one is refused there, on an Object leaf (condition Parameter1/2) and a step below either. " +
         "Every " +
         "list-valued parameter is set-valued (one item is a set of one), and formids=/references= accept one " +
         "\"@<absolute path>\" element to read the list from a file, including a spilled result artifact from an " +
         "earlier call, epoch-checked.\n\n" +
         "Each axis's grammar is on its own parameters:\n" +
         "SELECT: formids= | types= | plugins= | conflicts_only= | where= | references= | walk=.\n" +
         "SOURCE: source= is the subject, versus= the reference; where_source= and fields_source= split " +
         "matching from display.\n" +
         "PROJECT: project=, one form plus its own sub-parameters.\n" +
         "TRANSPORT: format= | limit= | offset= | max_chars= | counts_only= | to_file=.\n\n" +
         "formids= intersects the scan terms, or alone is the scan universe, so a where= over it needs no " +
         "types=/plugins=. walk= is a SELECT term too: any reading form can consume what it reaches. " +
         "where=[\"spid reaches <line>\"] or [\"kid reaches <line>\"] selects the records a SPID or KID line reaches, " +
         "counted by bucket, and bounds the scan itself.\n\n" +
         "This tool never writes; author through " + ToolNames.Apply + " / " + ToolNames.Create + " / " +
         ToolNames.Remove + " / " + ToolNames.Forward + ".")]
    public static string Records(
        LoadOrderService svc,
        [Description("SELECT: records by FormID ('XXXXXX:Plugin.esp' or the runtime form), or [\"@<absolute path>\"] to read the list from a file or spilled artifact. Results return in input order; a bad or absent FormID is a per-item error, never a failed batch.")]
            ListArg? formids = null,
        [Description("SELECT: record types, as signatures ('WEAP') or catalog names ('Weapon'); the scan takes their union. types alone enumerates every record of those types in whatever source= names." + ListText.Names)]
            ListArg? types = null,
        [Description("SELECT: the plugin scope, which records are considered (records these plugins touch). source= decides whose version is read. Over an out-of-load-order source= file the scope keeps the file's records that the named ACTIVE plugins also touch, and the file's own filename keeps every record the file holds, even when the order carries another copy of that name.")]
            RecordsScope? plugins = null,
        [Description("SELECT: keep only records touched by more than one plugin (the contested set).")]
            bool conflicts_only = false,
        [Description("SELECT: body predicates, ANDed. Comparisons: 'BasicStats.Damage >= 50', 'editorid contains Iron', 'editorid startswith REQ_'. Negation: a leading 'not' complements a string operator ('Name not contains Dagger', 'editorid not startswith REQ_'); the other operators have their own complement ('!=' for '=', 'missing' for 'exists', 'has_none' for 'has', 'not in' for 'in'). On a field path a negated term matches only records the path reads a value on, so 'Name contains X', 'Name not contains X' and 'Name missing' partition the scope; 'editorid' is the exception: it always gives a verdict, so a record with no EditorID lands on the negated side, where '!=' and 'not in' also put it, so the editorid trio overlaps by those records. Flag tests: 'BodyTemplate.FirstPersonFlags has Body' (every operand bit set), 'has_any' (at least one), 'has_none' (none). Use has, not '=': '= 4194304' matches only flags that are exactly that bit. Quantified steps over a list: 'Conditions[*any].Data.Function = IsGuard', 'Effects[*none].BaseEffect->editorid startswith REQ_' (absence, proved), 'Effects[*count] > 2'; [*any]/[*all]/[*none] fold to a boolean, [*count] to the number of elements, and [*all] is true on an empty list. A quantified step costs per element, and with '->' one winner fetch per element, which is heavy over a dense cell's references. Containment: '*parent' is the record that contains this one, which references= cannot see: '*parent.EditorID = GreetingsTopic' is an INFO's owning DIAL, '*parent.*parent.EditorID = Tamriel' a placed reference's worldspace; it leads a path and chains. Presence: 'VirtualMachineAdapter exists' (and 'missing'). Membership: 'formid not in @<file>' (how a spilled artifact re-enters) or 'Race in [XXXXXX:A.esm, YYYYYY:B.esm]'; list entries split on commas and newlines with brackets and quotes stripped, so test a value containing a comma or bracket with '='. One '->' link step: 'Perks->editorid startswith REQ_NULL_'. Provenance: 'winner = X.esp' (records X wins) resolves winners over the scanned scope, the cost of any winner scan. A link compares to a FormID: 'WorkbenchKeyword = 088108:Skyrim.esm'. On an integer field '=', '!=', 'in' and 'not in' read 0x hex as the field's bits ('MajorRecordFlagsRaw = 0x80000400' is the -2147482624 the read prints); a value no field in scope can hold is refused. Step into a list element with brackets ('Effects[0].Data.Magnitude'), not a dotted hop. A predicate on one arm of a union field is an arm test: an NPC's Configuration.Level is a fixed level or a PC-level multiplier, and 'Configuration.Level.LevelMult >= 0' returns exactly the NPCs on a multiplier. Reach: 'spid reaches <a _DISTR.ini line>' or 'kid reaches <a _KID.ini line>' (the rest of the term is the line, taken whole) judges every NPC but the player and deleted ones, or every live record of the KID line's type, as load-order winners whatever where_source= says, by that format's own filters, traits and chance, after its other lines in its own order, so a keyword they give counts; an NPC is read through its template chain for what it inherits. It bounds the scan itself, and so any field term beside it; a types= naming none of its line's type is refused. The rows are the records the files say the line reaches; those the files cannot decide (a chain ending at a leveled actor, a PC-level-mult level straddling the range, effects disagreeing on the costliest) and those only the running game decides (a SPID chance or location; KID's chance and locations are read off the files) are counted apart with their reasons in the reach: note, within the call's other terms, never an exact set. Counts are records, not placed actors; outfits, leveled lists, BOS and FLM are not followed. Without a reach term, any other term needs types=, plugins= or formids= to bound it. A wrong path is reported, never a silent '0 matches'." + ListText.Names)]
            ListArg? where = null,
        [Description("Which body where= matches on: 'scoped' (default, the body the scan streams) or 'winner' (the live load-order winner whatever the scan scope; the post-patch audit). It sets matching and each row's EditorID, the judged body's, except form='everything'/'rows' under a source= plugin or overlay, which name the source's copy; fields_source= sets the field values shown. A where= reach term judges load-order winners either way.")]
            string? where_source = null,
        [Description("SELECT: records that reference these FormIDs (one step back; OR over the list, each match names the target(s) it hit). Needs no bounding scope: unbounded, it reads the reverse-reference index, built on first use by one whole-order link walk, and the response reports that cost and the index's freshness; with types= or plugins= it is cheaper. A '!' before an entry negates it: references=[\"!XXXXXX:A.esm\"] keeps records that do not reference that target, plain and negated entries combine by AND, and references=[\"!@C:/work/targets.jsonl\"] negates every target the file names. A negated entry alone with no types=/plugins= is the orphan sweep: every record nothing in the order references, minus any that link the named target; bound the call for the narrower question." + ListText.FormIds)]
            ListArg? references = null,
        [Description("SOURCE: whose version is read; the subject of the call. Omit or \"winner\" for the load-order winner (the default). A plugin filename (e.g. \"OldPatch.esp\") reads that plugin's version whether it is active or on disk unticked, and the response states which; use {\"file\": \"X.esp\", \"mod\": \"<mod folder>\"} when two mods ship the same filename. SkyPatcher INIs can change records at runtime, which no other pole shows: {\"overlay\": \"skypatcher\", \"state\": \"pre\"|\"post\"} reads before or after that INI layer replays; add \"ini\": \"<absolute path to a draft .ini>\" (with \"subfolder\": the SkyPatcher type folder it would go in, or omit it when the draft's parent directory already is that folder) to read the post state with a draft not yet placed. Content from outside the load order (an off-order file, the SkyPatcher layer) is outside the epoch fingerprint, and the response says so. On project.form='info_order' the one value taken is an off-order plugin (any file not in the active order, including a plugin unticked inside an enabled mod), folded into the merge where MO2 would load it: the end of the order for a regular plugin, after the last master for an ESM-flagged one or a .esm/.esl, or the plugin's own slot when the order already carries that filename (a shadowed copy named by {\"file\", \"mod\"}). The response names the placement, the neighbour it landed beside and the flag behind it.")]
            JsonElement? source = null,
        [Description("SOURCE (delta and tree): the reference pole compared against. Same values as source=, plus \"previous_provider\" (delta only): the plugin just below the subject (whatever source= names) in the record's stack, measured from the subject, not the winner; with it, plugins above the subject are reported as plain fact, and a subject that defines the record, or does not touch it, is refused, never an empty diff. Required on delta; defaults to \"winner\" on tree; refused on other forms. On delta a selected record the reference has no version of is an errors row: a named plugin or file says it \"does not define or override\" the record, while \"winner\" and \"previous_provider\" word it as no active plugin having it. errors also counts the rows either side could not read, or could not resolve because this session excluded the plugin, so over a whole plugin's selection it holds the records only the subject holds plus any read failure. Over two copies of one filename, with plugins= naming that filename, the call with source= and versus= swapped gives the records only the other copy holds. plugins= is read against source=, so a swap can change the selection: over an active source= plugins=[A] selects the records A touches, over an out-of-load-order source= the file's records that active A also touches.")]
            JsonElement? versus = null,
        [Description("Which version's field values display on a plugins=-scoped scan. Default: the scoped plugin's own values, its era rather than what the game uses after later overrides; \"winner\" shows the live winner's, so pass it for a deliverable claiming live stats. Display only; where_source= sets matching, and each row keeps the EditorID of the copy where= judged. Neither shows NPC template inheritance: an NPC whose Configuration.TemplateFlags include Stats takes its level, and the rest of that category, from its Template record, so the level on its own row is not the game's; walk={\"follow\": \"Template\"} with project.form='chain' reports per category which rows inherit and from which record.")]
            string? fields_source = null,
        [Description("PROJECT: the shape of the answer, one form plus that form's own sub-parameters. Omit for summary rows. aggregate counts every match whatever limit= says, so its total and distinct-group count are exact and safe to size a job with; limit= caps the table's rows (default 500) and the response says how many it held back.")]
            RecordsProject? project = null,
        [Description("SELECT: follow record links from this call's SELECT (the seeds) and select what the walk reaches. project.form='chain' renders the paths, endpoints and cycles (for NPC template chains, the per-category inheritance report); any other form reads the reached set. The walk expands on the winner's links; source= picks whose version the form reads.")]
            RecordsWalk? walk = null,
        [Description("TRANSPORT: 'text' (default) | 'json' (machine-readable, same accounting in-band) | 'dense' (positional columns 1:1 with the requested fields, for bulk enumeration and joins). On 'json' a record's fields are an ordered list of {path, value}, or {path, note} saying why no value was read, in the answer's own order, and a path repeats under a quantified step ('Effects[*].Data.Magnitude'). Every response carries the epoch stamp, the index build it was answered from: epoch=<hex> on 'text' and 'dense', an 'epoch' member on 'json'.")]
            string? format = null,
        [Description("TRANSPORT: max rows to render (default 500). The true total is always reported; page a scan with offset=. A delta or tree row reads every provider of its record, so on a scan limit= and offset= bound that reading too; a census or to_file= on those forms covers the whole selection, so narrow the scan terms instead. chain, info_order and any walk consume every scan match, and limit= windows only the rendered rows, so on a big order the scan terms (types=/plugins=/where=) are the cost bound. A comparison that would pass ten minutes refuses, before reading when even the cheapest rate would, else mid-run naming the rate it measured. A render too big to finish refuses up front, naming shapes that fit; a scan's accounting reports render_ms. Per row, form='everything' costs far more than named fields. On a formids= read every id is read before limit= and offset= apply, so pass fewer ids rather than paging; the accounting counts bodies read, which a source= pole holding no version of an id, or a malformed id, leaves short of the list.")]
            int limit = DefaultLimit,
        [Description("TRANSPORT: skip the first N matches (offset=0/500/1000…). Windows tile only within one epoch: if two pages' epochs differ the load order changed, so re-run from offset=0 rather than stitching. Each window re-scans the selection from the start, so a deep window costs more; narrowing the scan terms beats paging far.")]
            int offset = 0,
        [Description("TRANSPORT: character ceiling on every text render this tool makes, census included (0 = the server default, ~40k). The block that would cross it is not written; an answer that fits comes back complete. A max_chars too small for the header, notices and spilled: block says so and names the number that clears it. An over-ceiling result spills in full to a server-side JSONL artifact (line 1 = manifest with the query echo, row schema and epoch), and the response names the file; one record wider than the ceiling is cut with a notice naming what was held back, so raise max_chars to see it whole.")]
            int max_chars = 0,
        [Description("TRANSPORT: return the accounting block and counts only, no rows: a census of the whole selection.")]
            bool counts_only = false,
        [Description("TRANSPORT: write the complete result to this absolute .jsonl path (line 1 = manifest) and render only the manifest inline. Re-enter it via formids=[\"@<path>\"] or where=[\"formid in @<path>\"], epoch-checked. It reads every selected row's body, so it is held to the same bound as a render (see limit=). Read back the manifest, not the chat summary: it carries the query echo, identity, row_schema, sort, row_count, total, type_counts where the rows carried types, epoch, created, and notes when the result owes a clause. A deep read (depth 2 or more, or a [*] fold) reads each record up to 30,000 field lines into the file, against 2,000 inline; the delta and tree forms compare at 2,000 either way. A record still cut is counted in records_cut and listed in cut_records, the first ten are named in notes, and its row says so: a batch or scan row carries a '…' entry, a delta or tree row carries complete:false, a dense row carries neither. The file holds the complete result only when row_count equals total and records_cut is absent, and windows joined across differing epochs are not one result. In row_schema a key without '?' is on every row, and 'key?' is on only some rows." + ToFileText.Replaces)]
            string? to_file = null,
        CancellationToken ct = default) => Guard.Tool(ToolNames.Records, call =>
    {
        // Every top-level list through the one door; the body below sees only what the door read.
        var formidsIn = formids.Read("formids", ListKind.FormId);
        var typesIn = types.Read("types", ListKind.Name);
        var whereIn = where.Read("where", ListKind.Name);
        var referencesIn = references.Read("references", ListKind.FormId, negation: '!');
        return Body(formidsIn.Tokens, typesIn.Tokens, whereIn.Tokens, referencesIn.Tokens);

        ToolAnswer Body(string[]? formids, string[]? types, string[]? where, string[]? references)
    {
        if (svc.ConfigPromptOrNull() is { } prompt) return ToolAnswer.Refusal(prompt);

        // ---- TRANSPORT: format --------------------------------------------------------------------------
        var fmt = Wire.CrossQueryFormat(format, out var ferr);
        if (ferr is not null) return ToolAnswer.Refusal(ferr);
        bool json = fmt is Wire.QueryFormat.Json;
        // The comparison meter's budget runs from here, so the scan and the index build count as time spent.
        var meterClock = ComparisonMeter.Clock;
        long callStart = meterClock();
        bool dense = fmt is Wire.QueryFormat.Dense;

        // The spec objects' own lists through the same door, each read back in place.
        var pluginsIn = ListDoor.ReadItems(plugins?.names, "plugins.names", ListKind.Plugin, "plugins={{\"names\": [{0}]}}");
        var fieldsIn = ListDoor.ReadItems(project?.fields, "project.fields", ListKind.Name, "project={{\"fields\": [{0}]}}");
        var seedPathsIn = ListDoor.ReadItems(walk?.seed_paths, "walk.seed_paths", ListKind.Name, "walk={{\"seed_paths\": [{0}]}}");
        var throughIn = ListDoor.ReadItems(walk?.through, "walk.through", ListKind.Name, "walk={{\"through\": [{0}]}}");
        foreach (var listErr in new[] { formidsIn.Error, typesIn.Error, whereIn.Error, referencesIn.Error,
                                        pluginsIn.Error, fieldsIn.Error, seedPathsIn.Error, throughIn.Error })
            if (listErr is not null) return ToolAnswer.Refusal(json, listErr);
        if (plugins is not null) plugins.names = pluginsIn.Tokens;
        if (project is not null) project.fields = fieldsIn.Tokens;
        if (walk is not null) { walk.seed_paths = seedPathsIn.Tokens; walk.through = throughIn.Tokens; }
        string? pluginsEcho = pluginsIn.EchoSource;

        // ONE FormID door for the whole call; contract in docs/architecture/records-tool-front.md.
        var door = svc.OpenFormIdDoor();

        // ---- PROJECT: form + form-scoping ---------------------------------------------------------------
        var form = project?.form?.Trim().ToLowerInvariant() ?? "summary";
        if (form == "identity") form = "summary";   // a spelling of summary, kept for callers that still send it
        switch (form)
        {
            case "summary" or "fields" or "rows" or "everything" or "aggregate" or "delta" or "tree" or "info_order" or "chain": break;
            default:
                return ToolAnswer.Refusal(json, $"error: project.form='{project?.form}' is not a form — use summary | fields | rows | everything | aggregate | delta | tree | chain | info_order.");
        }
        bool comparisonForm = form is "delta" or "tree";
        bool bodyFields = form is "fields" or "rows";   // the two forms that read the caller's own field paths
        // Every reading form reads a body per row, so this is the set a derived selection's render bound is measured over.
        bool bodyForm = bodyFields || form is "summary" or "everything" or "aggregate";
        // The reverse carrier walk's follow, one constant read by the validation, the lane and every remedy sentence.
        const string CarrierFollow = "Effects[].BaseEffect";
        if (form == "chain" && walk is null)
            return ToolAnswer.Refusal(json, $"error: the 'chain' form renders a walk's paths — pass walk= (e.g. walk={{\"follow\": \"Template\"}} over NPC seeds; reverse MGEF carriers: walk={{\"direction\": \"reverse\", \"follow\": \"{CarrierFollow}\"}} with MGEF formids=).");
        // Form-scoping: a sub-parameter outside its form is refused by name; docs/architecture/records-tool-front.md.
        // chain + fields answers after walk= is validated (below), so its route never names a walk that is refused.
        if (project?.fields is { Length: > 0 } && !bodyFields && !comparisonForm && form != "chain")
            return ToolAnswer.Refusal(json, $"error: project.fields belongs to the 'fields'/'rows'/'delta'/'tree' forms (got form='{form}'). Set project.form, or drop fields.");
        if (form == "fields" && project?.fields is not { Length: > 0 })
            return ToolAnswer.Refusal(json, "error: the 'fields' form names its field paths — pass project.fields=[\"<path>\", …] (or use form='everything' for the full body).");
        if (form == "rows" && project?.fields is not { Length: > 0 })
            return ToolAnswer.Refusal(json, "error: the 'rows' form folds a LIST field to one line per element and names that field — pass project.fields=[\"Conditions\"] (or any list path).");
        // Every entry has to be a path, since the fold reads the roots to decide what a line belongs to.
        if (form == "rows" && project?.fields is { } rowFields && Array.FindIndex(rowFields, p => string.IsNullOrWhiteSpace(p)) is var badAt && badAt >= 0)
            return ToolAnswer.Refusal(json, $"error: project.fields[{badAt}] is empty — the 'rows' form folds the list each entry names, so every entry must be a field path (e.g. [\"Conditions\"]).");
        // The quantified step's PROJECT half, parsed before any read so a bad token refuses the call, not each record.
        FoldPlan? foldPlan = null;
        if (project?.fields is { Length: > 0 } pf && form != "chain")
        {
            var (plan, foldErr) = FieldFolds.Parse(pf);
            if (foldErr is not null) return ToolAnswer.Refusal(json, "error: " + foldErr);
            foldPlan = plan;
            // The quantifier belongs to the form that reads a path as a projection; elsewhere it is refused by name.
            if (foldPlan is not null && form != "fields")
                return ToolAnswer.Refusal(json, form == "rows"
                    ? $"error: project.fields path '{foldPlan.First.Requested}' quantifies a step, and the 'rows' form already folds the list it names to one line per element — drop the token, or use form='fields' to mix quantified and ordinary paths."
                    : $"error: project.fields path '{foldPlan.First.Requested}' quantifies a step, and the '{form}' form lines its two sides up path for path — drop the token, or read the elements with form='fields'.");
        }
        if (project?.depth is { } dv)
        {
            // Any explicit depth is form-scoped whatever its value, and 0 or negative is refused, not coerced to 1.
            if (form is not ("fields" or "rows" or "everything"))
                return ToolAnswer.Refusal(json, comparisonForm
                    ? $"error: project.depth belongs to the 'fields'/'rows'/'everything' forms — the '{form}' comparison always deep-reads BOTH sides at the diff engine's fixed depth so line sets correspond (narrow with {LeverNames.Records.Fields} instead)."
                    : $"error: project.depth expands field contents and belongs to the 'fields'/'rows'/'everything' forms (got form='{form}').");
            if (dv < 1)
                return ToolAnswer.Refusal(json, $"error: project.depth={dv} — depth must be >= 1 (1 shows a container as a collapsed summary; higher opens it).");
            // depth=1 collapses the list to a count, so the rows form would answer with no rows at all.
            if (dv == 1 && form == "rows")
                return ToolAnswer.Refusal(json, dense
                    ? $"error: project.depth=1 collapses a list to a count, and the 'rows' form renders its elements — under format='dense', drop project.depth and use form='fields' with '{ListPath(project!.fields![0])}[*]' for one dense row per element."
                    : "error: project.depth=1 collapses a list to a count, and the 'rows' form renders its elements — pass depth >= 2 (2 shows each element's type, the default 4 reaches its sub-fields), or use form='fields' for the collapsed line.");
            // The same reading at the same knob: a [*] path renders elements, which depth 1 collapses away.
            if (dv == 1 && foldPlan?.Folds.FirstOrDefault(f => f is { Fold: PathFold.Set }) is { } setAt)
                return ToolAnswer.Refusal(json, dense
                    ? $"error: project.depth=1 collapses a list to a count, and '{setAt.Requested}' renders its elements — under format='dense', drop project.depth (the quantifier sets its own depth), or use '{setAt.Root}[*count]' for the number of them."
                    : $"error: project.depth=1 collapses a list to a count, and '{setAt.Requested}' renders its elements — pass depth >= 2 (2 shows each element's type, the default 4 reaches its sub-fields), or use '{setAt.Root}[*count]' for the number of them.");
        }
        if (project?.group_by is not null && form != "aggregate")
            return ToolAnswer.Refusal(json, $"error: project.group_by belongs to the 'aggregate' form only (got form='{form}'). Set project.form='aggregate', or drop group_by.");
        if (form == "aggregate")
        {
            // Validated here, before any read runs — validating inside the render pays for the batch first.
            var gbv = project?.group_by?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(gbv))
                return ToolAnswer.Refusal(json, "error: the 'aggregate' form names its count key — pass project.group_by='winner' | 'type' | 'defined_in'.");
            if (gbv is not ("winner" or "type" or "defined_in"))
                return ToolAnswer.Refusal(json, $"error: project.group_by='{project!.group_by}' is not a count key — use 'winner', 'type', or 'defined_in'.");
            // The group_by=type pre-check lives with the source probe below, not here: it is an in-order-lane rule,
            // and the lane is not known until the pole is probed.
        }
        if (project is { resolve_names: true } && form is not ("fields" or "rows" or "everything"))
            return ToolAnswer.Refusal(json, $"error: project.resolve_names annotates field values and belongs to the 'fields'/'rows'/'everything' forms (got form='{form}').");
        // The rows form's default depth is its own: at depth 1 every element renders as a bare arm type.
        bool foldsElements = foldPlan?.RendersElements ?? false;
        int depth = project?.depth is { } d && d > 0 ? d : (form == "rows" || foldsElements ? RowProjection.DefaultDepth : 1);
        // A [*] sub-path is the token's own depth requirement; CallerDepth is what an unquantified column beside a
        // quantified one renders at, so a sibling does not expand deeper for the token's sake.
        if (foldPlan is not null)
        {
            depth = Math.Max(depth, foldPlan.Depth);
            foldPlan = foldPlan with { Depth = depth, CallerDepth = project?.depth is { } cd && cd > 0 ? cd : 1 };
        }
        IReadOnlyList<string>? projFields = bodyFields || comparisonForm ? project?.fields : null;
        // The read runs the LIST path a quantifier binds to and the fold puts the caller's spelling back; each path
        // is read once, at the depth that path's column needs.
        string[]? foldReadPaths = null; (int Depth, string[]? Tail)[]? readDepths = null;
        if (foldPlan is not null) (foldReadPaths, readDepths) = foldPlan.Read();
        // Paths whose every column is a [*count] carry no list line, so they take the child union's index-only tier.
        var countFields = foldPlan?.CountOnlyPaths;
        IReadOnlyList<string>? readPaths = foldPlan is null ? projFields : foldReadPaths;
        // The projection's plan, made once before any read through the walk where= plans with: a path no type in scope
        // carries refuses here, and one a type lacks reads as a short token, said once; docs/architecture/read-engine.md.
        PlannedFields? fieldPlan = null;
        if (readPaths is { Count: > 0 } && form != "chain")
        {
            // A walk's types= narrows what it reaches, not what the rows are, so its rows plan untyped.
            var (plan, planErr) = svc.PlanFields(readPaths, walk is null ? types : null);
            if (planErr is not null) return ToolAnswer.Refusal(json, "error: " + planErr);
            readPaths = fieldPlan = plan;
            if (foldPlan is null) projFields = plan;
        }
        bool resolveNames = project?.resolve_names ?? false;
        // The lever vocabulary is a function of (tool, FORM); docs/architecture/records-tool-front.md.
        var formLevers = form == "everything" ? LeverNames.Records.WithoutFieldSelector() : LeverNames.Records;
        // A collapsed container names the depth knob, and under dense the format hop beside it, since dense refuses depth>1.
        var containerHint = dense ? LeverNames.Records.DenseContainerHint : LeverNames.Records.ContainerHint;
        // The rows form IS the fields form plus this fold, applied wherever a lane produces bodies, so the render,
        // the artifact and the json document see the same folded rows; a quantified path rides the same seam.
        IReadOnlyList<ReadOutcome> FoldRows(IReadOnlyList<ReadOutcome> read)
            => form == "rows" ? RowProjection.Apply(read, projFields!, depth)
             : foldPlan is not null ? foldPlan.Apply(read)
             : read;

        // ---- SOURCE: the pole grammar (source = the subject; versus = the comparison reference) ----
        // The info_order fold takes ONE file: a list of one is unwrapped, and two or more are refused, since only
        // MO2 decides the order between them.
        var sourceEl = source;
        if (form == "info_order" && sourceEl is { ValueKind: JsonValueKind.Array } srcArr)
        {
            if (srcArr.GetArrayLength() == 1) sourceEl = srcArr[0].Clone();
            else
                return ToolAnswer.Refusal(json, srcArr.GetArrayLength() == 0
                    ? "error: source= is an empty list — name the ONE off-order file to fold into the merge (e.g. source=\"MyPatch.esp\"), or drop source= for the live order."
                    : $"error: the info_order form folds ONE off-order file into the merge, where MO2 would load that file, and source= names {srcArr.GetArrayLength()} — two files have no order between them until MO2 sorts them, so there is no one merge to project. Fold one file per call.");
        }
        // ParsePole has no transport in scope, so its refusals take their shape here.
        if (ParsePole(sourceEl, "source", subjectRole: true, out var srcSpec) is { } sperr) return ToolAnswer.Refusal(json, sperr);
        srcSpec ??= RecordReads.PoleSpec.Winner;
        if (ParsePole(versus, "versus", subjectRole: false, out var versusSpec) is { } vperr) return ToolAnswer.Refusal(json, vperr);

        // versus= belongs to the comparison forms, and the delta form requires it — a delta has two poles.
        if (versusSpec is not null && !comparisonForm)
            return ToolAnswer.Refusal(json, $"error: versus= is the comparison REFERENCE pole and belongs to the 'delta'/'tree' forms (got form='{form}') — set project.form='delta' (subject vs reference) or 'tree' (every provider vs reference), or drop versus=.");
        if (form == "delta" && versusSpec is null)
            return ToolAnswer.Refusal(json, "error: the 'delta' form compares the subject (source=, default the winner) against a REFERENCE — pass versus= (\"winner\" | a plugin filename | \"previous_provider\" | {\"overlay\": …}).");
        if (form == "tree")
        {
            versusSpec ??= RecordReads.PoleSpec.Winner;
            if (versusSpec.Kind == RecordReads.PoleKind.PreviousProvider)
                return ToolAnswer.Refusal(json, "error: versus='previous_provider' is subject-relative and pairs with the 'delta' form (one subject, one reference below it) — a tree diffs EVERY provider against ONE reference pole. Use form='delta', or a named/winner versus= on the tree.");
        }
        // ---- walk= (the traversal construct) ----
        string[]? followPaths = null;
        if (walk is not null && WalkGrammar.ReadFollow(walk.follow, out followPaths) is { } followErr)
            return ToolAnswer.Refusal(json, followErr);
        // One path, as the walks that take one read it (null for a list or unset), and the follow as the answer says it.
        string? follow1 = followPaths is { Length: 1 } ? followPaths[0] : null;
        string? followShown = followPaths is null ? null : string.Join(", ", followPaths);
        string walkDirection = "forward";
        int walkDepth = WalkGrammar.RecordsDefaultDepth, walkMaxNodes = WalkGrammar.DefaultMaxNodes;
        bool walkDepthAsked = false;
        var walkExclusions = new List<(string Match, bool Refuse)>();
        HashSet<string>? walkThrough = null;
        if (walk is not null)
        {
            var dir = walk.direction?.Trim().ToLowerInvariant();
            if (dir is not (null or "" or "forward" or "reverse"))
                return ToolAnswer.Refusal(json, $"error: walk.direction='{walk.direction}' — use 'forward' (what the seeds point at) or 'reverse' (what points at them, at any depth; walk.follow picks which reverse edges: \"*\" for every link, \"{CarrierFollow}\" for the typed MGEF carriers).");
            if (!string.IsNullOrEmpty(dir)) walkDirection = dir!;
            // The forward and carrier walks read max_nodes per seed; docs/architecture/records-tool-front.md.
            bool perSeedBudget = walkDirection == "forward"
                              || string.Equals(follow1, CarrierFollow, StringComparison.OrdinalIgnoreCase);
            if (WalkGrammar.Parse(svc.Types, walk.depth, walk.max_nodes, walk.through, walk.exclusions, WalkGrammar.RecordsDefaultDepth,
                                  perSeedBudget ? WalkGrammar.Budget.PerSeed : WalkGrammar.Budget.Shared, out var wv) is { } wvErr)
                return ToolAnswer.Refusal(json, wvErr);
            (walkDepth, walkMaxNodes, walkThrough, walkExclusions) = wv;
            walkDepthAsked = walk.depth is not null;
            if (walkDirection == "reverse")
            {
                // seed_paths is forward-only; follow stays legal and picks which reverse walk runs.
                if (walk.seed_paths is { Length: > 0 })
                    return ToolAnswer.Refusal(json, "error: walk.seed_paths shapes a FORWARD expansion — a reverse walk scans TOWARD the seeds. Drop it (walk.follow stays: it names the edges this walk crosses).");
                if ((walk.exclusions is { Length: > 0 } || walkThrough is not null)
                    && string.Equals(follow1, CarrierFollow, StringComparison.OrdinalIgnoreCase))
                    return ToolAnswer.Refusal(json, $"error: walk.exclusions/through shape a walk that expands, and the typed MGEF carrier walk (walk.follow=\"{CarrierFollow}\") stops at hop 1 — narrow its carrier types with types= instead.");
                var revFollow = followShown;
                if (!string.IsNullOrEmpty(revFollow) && revFollow != "*"
                    && !string.Equals(revFollow, CarrierFollow, StringComparison.OrdinalIgnoreCase))
                    return ToolAnswer.Refusal(json, $"error: walk.follow='{followShown}' on a reverse walk — the reverse edges come from the reverse-reference index, which holds every link and no per-path breakdown, so the two follows it can serve are \"*\" (every link, the transitive walk) and \"{CarrierFollow}\" (the typed MGEF carriers). To narrow the transitive walk's reach by path, walk with to_file= and re-enter the artifact on a where= over the field.");
            }
            if (references is { Length: > 0 })
                return ToolAnswer.Refusal(json, "error: walk= and references= are the same construct (references= IS the reverse walk at depth 1) — use one spelling per call.");
            if (comparisonForm || form is "info_order")
                return ToolAnswer.Refusal(json, $"error: walk= derives a selection (the reached set), and the '{form}' form does not consume one — use form='chain' for the walk's own paths, or summary/fields/rows/everything/aggregate over the reached set. To compare reached records, walk with to_file= and re-enter the artifact via formids=[\"@<file>\"] with form='{form}'.");
        }

        // The single-pole lanes below drive off these fields; richer specs dispatch before reaching them.
        string? srcName = srcSpec.Kind == RecordReads.PoleKind.Named ? srcSpec.Plugin : null;
        string? srcMod = srcSpec.Kind == RecordReads.PoleKind.Named ? srcSpec.Mod : null;
        bool srcOverlay = srcSpec.Kind == RecordReads.PoleKind.Overlay;

        // ---- fields_source (display pole) ----
        // 'scoped'/'scanned' are no-op defaults accepted everywhere; 'winner' or an unknown value meets the lane
        // refusals first, so the unknown value's own sentence (after the lane decision) answers only a scan lane.
        bool winnerFields = false, otherFields = false;
        if (!string.IsNullOrWhiteSpace(fields_source))
        {
            var fs = fields_source.Trim().ToLowerInvariant();
            if (fs == "winner") winnerFields = true;
            else if (fs is not ("scoped" or "scanned")) otherFields = true;
            if ((winnerFields || otherFields) && comparisonForm)
                return ToolAnswer.Refusal(json, $"error: fields_source='{fields_source}' retargets what a matched row DISPLAYS, and the '{form}' form's display IS its two poles (source=/versus=) — name the version you want as a pole instead.");
            if ((winnerFields || otherFields) && form is "chain" or "info_order")
                return ToolAnswer.Refusal(json, $"error: fields_source='{fields_source}' retargets FIELD display, and the '{form}' form renders no field values — drop it.");
            if ((winnerFields || otherFields) && walk is not null)
                return ToolAnswer.Refusal(json, $"error: fields_source='{fields_source}' — a walk's reading forms display the source= pole's version of the reached set: name the version via source= instead.");
        }

        // ---- lane decision ------------------------------------------------------------------------------
        bool hasFormids = formids is { Length: > 0 };
        // The scan terms this call passed, as a sentence spells them; any one makes the call a scan.
        string[] scanTerms = new[] { (types is { Length: > 0 }, "types="), (plugins?.names is { Length: > 0 }, "plugins="),
                                     (where is { Length: > 0 }, "where="), (references is { Length: > 0 }, "references="),
                                     (conflicts_only, "conflicts_only=true") }.Where(t => t.Item1).Select(t => t.Item2).ToArray();
        bool hasScan = scanTerms.Length > 0;
        if (!hasFormids && !hasScan)
            return ToolAnswer.Refusal(json, "error: select something — formids= (a record list), or a scan scope: types=, plugins=, conflicts_only=true, where=, references=.");
        // formids= composes with the scan terms: the identity set intersects the scan, or is the universe when it
        // is the only bound; the reverse MGEF walk keeps its own lane, where formids are seeds.
        bool reverseWalk = walk is not null && walkDirection == "reverse";
        // walk.follow tells the two reverse walks apart and the FORM only picks the view; under 'chain' the follow
        // is said outright. Contract in docs/architecture/records-tool-front.md.
        bool followAsked = followPaths is not null;
        bool reverseCarrier = reverseWalk
            && string.Equals(follow1, CarrierFollow, StringComparison.OrdinalIgnoreCase);
        if (reverseWalk && form == "chain" && !followAsked)
            return ToolAnswer.Refusal(json, $"error: no default follow implies a walk, so a reverse 'chain' call names the edges it crosses — walk.follow=\"{CarrierFollow}\" is the typed MGEF carrier walk, which chain renders, and walk.follow=\"*\" is every link, which chain cannot render because the transitive walk expands one shared frontier and has no per-seed path to draw (read that one with summary/fields/rows/everything/aggregate).");
        if (reverseWalk && form == "chain" && !reverseCarrier)
            return ToolAnswer.Refusal(json, $"error: the 'chain' form renders a walk's own per-seed paths, and the transitive reverse walk (follow=\"*\") expands ONE shared frontier rather than a path per seed, so it has none to draw — read it with a reading form (summary/fields/rows/everything/aggregate) over the reached set, or ask for the typed MGEF carrier chain with walk.follow=\"{CarrierFollow}\".");
        if (reverseWalk && (plugins?.names is { Length: > 0 } || conflicts_only || where is { Length: > 0 }))
            return ToolAnswer.Refusal(json, "error: a reverse walk takes formids= (its seeds) and nothing else as a scope — the bounded reverse over other scan terms is the references= spelling.");
        if (reverseWalk && !reverseCarrier && types is { Length: > 0 })
            return ToolAnswer.Refusal(json, $"error: types= narrows the CARRIER types of the typed MGEF walk (walk.follow=\"{CarrierFollow}\") — to limit which types this walk expands through, use walk.through (with a stop exclusion for where it ends).");
        if (reverseWalk && !hasFormids)
            return ToolAnswer.Refusal(json, reverseCarrier
                ? "error: the reverse walk needs its seeds — pass formids= (the MGEF(s) whose carriers to trace)."
                : "error: the reverse walk needs its seeds — pass formids= (the record(s) whose referrers to trace).");
        // Below the reverse-walk refusals, so this sentence only ever answers a forward walk.
        if (walk is not null && where is { Length: > 0 })
            return ToolAnswer.Refusal(json, "error: where= does not compose with walk= — to pick the seeds by where=, scan with where= and to_file= and walk formids=[\"@<file>\"]; to narrow the reached set, use walk.through or walk.exclusions, or walk with to_file= and re-enter it as formids=[\"@<file>\"] with where=.");
        if (form == "chain" && project?.fields is { Length: > 0 })
            return ToolAnswer.Refusal(json, "error: the 'chain' form draws a walk's paths and reads no fields — form='fields' with the same walk= reads those fields over the reached set.");
        // The lane, decided once and read by the dispatch below and by every remedy sentence that depends on it.
        bool scanLane = hasScan && !reverseWalk;
        // Whether dense can carry this answer is decided here, once, for every lane; each lane then renders it.
        if (dense && DenseRefusal(form, project, foldPlan, walk is not null) is { } denseNo)
            return ToolAnswer.Refusal(json, denseNo);
        // info_order takes exactly ONE thing on source=, an OFF-ORDER file; the merge IS the answer, so no other
        // pole has anything to pick.
        if (form == "info_order" && srcSpec.Kind is RecordReads.PoleKind.Overlay or RecordReads.PoleKind.PreviousProvider)
            return ToolAnswer.Refusal(json, "error: the info_order form merges EVERY plugin touching each topic — that merge is the answer, so a runtime-overlay or previous_provider pole has no seat here (each line already names the plugin that placed it). The one source= this form takes is an OFF-ORDER plugin filename, folded into the merge where MO2 would load it.");
        // fields_source= is the scan lane's display pole; the list lane's read IS its display, so it refuses by name.
        if ((winnerFields || otherFields) && formids is { Length: > 0 } && !hasScan)
            return ToolAnswer.Refusal(json, "error: fields_source= is the scan lane's display pole — on a formids= read the version you want IS the source: name it via source= (source=\"winner\" is the default).");
        if (otherFields)
            return ToolAnswer.Refusal(json, $"error: fields_source='{fields_source}' is not a value it takes — 'winner' (the live winner's values), or omit it for the matched body; for one plugin's version pass source=\"{(HousecarlCore.SweepExclusion.IsPluginName(fields_source.Trim()) ? fields_source.Trim() : "<plugin>")}\"{(plugins?.names is { Length: > 0 } ? " (plugins= still selects)" : "")}.");

        if (offset < 0) return ToolAnswer.Refusal(json, $"error: offset={offset} — offset must be >= 0.");
        if (offset > 0 && form == "aggregate")
            return ToolAnswer.Refusal(json, "error: " + ReadSentences.NoOffsetOnCountTable("the aggregate form"));
        // The census covers the whole selection and renders no rows at all on this tool, so there is neither a
        // window for offset= to move nor a table for limit= to cap — the sentence drops its limit= clause here.
        if (offset > 0 && counts_only)
            return ToolAnswer.Refusal(json, "error: " + ReadSentences.NoOffsetOnCountTable("counts_only=", hasTable: false));
        var toFile = to_file?.Trim();
        bool wantFile = !string.IsNullOrEmpty(toFile);
        // The per-record line budget of the reads a to_file= call writes; null leaves the read's own (inline) default.
        int? lineBudget = wantFile ? ToFileLineBudget : null;
        if (wantFile)
        {
            if (Artifacts.ValidateToFile(toFile!, svc.ResultsDir) is { } verr) return ToolAnswer.Refusal(json, verr);
            if (offset > 0) return ToolAnswer.Refusal(json, "error: to_file= captures the COMPLETE result (the artifact is never a window), so offset= has nothing to page — drop offset=.");
            if (form == "aggregate") return ToolAnswer.Refusal(json, "error: to_file= writes row artifacts, and the aggregate form is a count table with no record rows — drop one of the two.");
            if (counts_only) return ToolAnswer.Refusal(json, Artifacts.CountsOnlyWithToFile);
        }
        if (where_source is not null && where is not { Length: > 0 })
            return ToolAnswer.Refusal(json, "error: where_source= retargets the where= predicates and needs where= — add predicates, or drop where_source=.");

        // ---- info_order: the off-order fold ------------------------------------------------------------
        // The fold's file is resolved through the same one-pole probe every other source= goes through, and an
        // ACTIVE plugin is refused; contract in docs/architecture/records-tool-front.md.
        RecordReads.PoleInfo? ioFold = null;
        if (form == "info_order" && srcSpec.Kind == RecordReads.PoleKind.Named)
        {
            var probe = svc.ProbeSourceArm(srcSpec.Plugin!, srcSpec.Mod, out var foldProbeErr);
            if (foldProbeErr is not null) return ToolAnswer.Refusal(json, "error: " + foldProbeErr);
            if (probe!.InOrder)
                return ToolAnswer.Refusal(json, $"error: source='{probe.Plugin}' is ACTIVE in the load order, and the info_order form already merges every active plugin that touches each topic — its lines are in the answer, labelled with its name. Drop source= for the live order; source= here folds an OFF-ORDER file (one not enabled in MO2) into that merge.", probe.Stamp);
            ioFold = probe;
            // The fold is not a "whose version" pole, so the lanes below must not read it as one.
            srcName = null; srcMod = null;
        }
        // The probe knows the name, the row label and where the copy is; the batch that opens the file adds the
        // placement. Filled here so a statement written before the merge names the same file the rows will.
        RecordReads.FoldFacts? ioFoldFacts = null;
        if (ioFold is not null) { ioFoldFacts = new RecordReads.FoldFacts(); ioFoldFacts.FromArm(ioFold); }
        // The probe decided OFF-ORDER against its own build and the merge reads another, so the two are
        // epoch-compared like every two-capture lane here; docs/architecture/records-tool-front.md.
        string? FoldSeam(OrderStamp? mergeEpoch)
            => ioFold?.Epoch is { } probeEpoch && mergeEpoch is not null && mergeEpoch.Epoch != probeEpoch
                ? $"error: the load order changed between resolving '{ioFoldFacts!.Label}' as off-order (epoch={probeEpoch}) and reading the merge (epoch={mergeEpoch.Epoch}) — that copy may now be IN the order, and the fold would describe a different world. Retry the call."
                : null;
        // The fold's statement rides the artifact echo too, where a `source` would mean the rows were read from
        // that plugin — which a projection is not.
        void FoldEcho(List<KeyValuePair<string, string>> e)
        {
            var f = ioFoldFacts!;
            e.Add(new("folded", f.Label));
            e.Add(new("projection", $"{f.Where}; {f.Placement} — the rows below are a PROJECTION of the order with that file enabled, not the live order."));
        }

        // ---- the response envelope (form + resolved source arm) -----------------------------------------
        // Text renders get it as a header line; json renders carry the same pairs as top-level fields.
        var envelope = new List<EnvelopePair> { new("form", form) };
        string headerLine = $"records  form={form}";
        void Arm(string statement)
        {
            // One source statement per response, first call wins; docs/architecture/records-tool-front.md.
            if (envelope.Any(kv => kv.Key == "source")) return;
            envelope.Add(new("source", statement));
            headerLine += $"  source={statement}";
        }
        // A consumed scan's owed notes, then the field plan's, appended after the header's own lines when the header is written.
        CrossQueryOutcome? owed = null;
        void OweNotes(CrossQueryOutcome scan) => owed = scan;
        IReadOnlyList<string> Owed(SpillState? sp) =>
            (owed?.OwedNotes(sp?.Spill is not null) ?? Array.Empty<string>()).Concat(fieldPlan?.Notes() ?? Array.Empty<string>()).ToList();
        string Head(SpillState? sp) => headerLine + string.Concat(Owed(sp).Select(x => "\n" + x));
        List<EnvelopePair> Env(SpillState? sp) => Owed(sp) is { Count: > 0 } n
            ? envelope.Concat(n.Select(x => new EnvelopePair("notes", x))).ToList() : envelope;
        // The scan renders read their rows lazily and state the scan's owed notes, so the plan's ride the scan there.
        CrossQueryOutcome WithPlanNotes(CrossQueryOutcome scan)
        {
            if (fieldPlan is null) return scan;
            if (scan.Prefilled is { } rowsTyped) fieldPlan.Expect(rowsTyped.Select(m => m.Type));
            return scan with { FieldNotes = fieldPlan.Notes() };
        }
        // A census is a text render too, so it is held to the same ceiling and says so when max_chars is smaller
        // than the statements it carries whatever the budget.
        string Census(string body) => RenderCap.Settle(body, Wire.Cap(max_chars));
        // The SkyPatcher warnings that bear on the records read, each with its own file and line, then one pointer per INI for the notes that do not.
        var overlayWarnings = new HousecarlCore.SkyPatcherOverlay.WarningSink();
        void StateOverlayWarnings()
        {
            var shown = overlayWarnings.Kept.ToList();
            int over = overlayWarnings.Overflow;
            var pointers = SkyPatcherNotePointers(overlayWarnings.NoteFiles);
            if (shown.Count == 0 && pointers.Count == 0) return;
            var overflow = over > 0 ? new[] { $"{over} further warning(s) not listed" } : Array.Empty<string>();
            envelope.Add(new("skypatcher_warnings", string.Join(" | ", shown.Concat(overflow).Concat(pointers))));
            foreach (var w in shown) headerLine += "\n[!] skypatcher: " + w;
            if (over > 0) headerLine += $"\n[!] skypatcher: {over} further warning(s) not listed.";
            foreach (var p in pointers) headerLine += "\n[!] skypatcher: " + p;
        }
        // What every post-state overlay read states: the layer is outside the epoch, and its warnings that bear on the rows.
        void OverlayPostNotes()
        {
            envelope.Add(new("epoch_covers_source", false));
            headerLine += "\n(the SkyPatcher INI layer's files are OUTSIDE the epoch fingerprint — an INI edit changes answers " +
                          "without changing the epoch; a record whose type SkyPatcher cannot patch reads as its plain winner)";
            StateOverlayWarnings();
        }
        // The seam between a deriving step's capture and the read's; docs/architecture/records-tool-front.md.
        string? expectEpoch = null;
        string? SeamTear(OrderStamp? epoch) =>
            expectEpoch is not null && epoch is not null && epoch.Epoch != expectEpoch
                ? $"the load order changed between deriving the selection (epoch={expectEpoch}) and reading it (epoch={epoch.Epoch}) — the two halves would mix builds. Retry the call."
                : null;

        // limit=/offset= window the list lane's RENDER only, and the window note rides the header and envelope;
        // docs/architecture/records-tool-front.md.
        int lim = limit <= 0 ? DefaultLimit : limit;
        // Set when a comparison form's KEYS were windowed before the rows were read (see ComparisonWindow); the
        // note rides along so the counts and any spilled artifact can say what they cover.
        bool cmpPrewindowed = false;
        string? cmpWindowNote = null;
        int cmpSelected = 0;
        // A total given means the rows are already the window, read alone out of a list of that many.
        IReadOnlyList<T> Windowed<T>(IReadOnlyList<T> rows, int total = -1)
        {
            if (cmpPrewindowed) return rows;
            // Under to_file= the rows are the file and the render is manifest-only, so no window applies.
            if (wantFile) return rows;
            int n = total < 0 ? rows.Count : total;
            if (offset == 0 && n <= lim) return rows;
            var w = total < 0 ? rows.Skip(offset).Take(lim).ToList() : rows;
            var note = w.Count == 0
                ? $"window: no rows — offset={offset} is past the end of the {n}-row list"
                : $"window: rows {offset + 1}–{offset + w.Count} of {n} (limit={lim}, offset={offset})";
            envelope.Add(new("window", note));
            headerLine += "\n" + note;
            return w;
        }

        // The comparison forms' window, applied to the KEYS before any body is read; a census and a to_file=
        // artifact cover the complete selection. Contract in docs/architecture/records-tool-front.md.
        List<string> ComparisonWindow(IReadOnlyList<FormKey> keys, int total)
        {
            if (wantFile || counts_only) return keys.Select(k => k.ToString()).ToList();
            // The query already skipped offset=, so the keys ARRIVE at the window's start and the limit is the
            // whole window.
            cmpPrewindowed = true;                                     // these keys ARE the rendered rows now
            cmpSelected = total;
            var w = keys.Take(lim).Select(k => k.ToString()).ToList();
            if (offset == 0 && w.Count == total) return w;             // the window is the whole selection: no note
            cmpWindowNote = w.Count == 0
                ? $"window: no rows — offset={offset} is past the end of the {total} selected; nothing was read"
                : $"window: rows {offset + 1}–{offset + w.Count} of {total} (limit={lim}, offset={offset}) — only these rows were read";
            envelope.Add(new("window", cmpWindowNote));
            headerLine += "\n" + cmpWindowNote;
            return w;
        }

        /// <summary>Which lever the comparison bound's refusal names, for the lane the call is actually on; the scan lever reads the same whether or not a limit= was passed, since the move is a limit= at or below the bound either way.</summary>
        string ComparisonLever() =>
            wantFile || counts_only ? RenderBudget.ComparisonWholeSelectionLever
            : RenderBudget.ComparisonScanLever;

        // The comparison floor, before any read: past the budget even at the cheapest measured row, it refuses.
        bool cmpNarrowed = projFields is { Count: > 0 };
        string? ComparisonCost(int rows, string lever) =>
            RenderBudget.RefuseComparison(svc.Bounds, rows, cmpNarrowed, form, RenderBudget.ComparisonLever(lever, cmpNarrowed));

        // The meter the batch checks after every chunk; a census or artifact names its figure as a narrower selection.
        ComparisonMeter Meter(string lever) =>
            new(form, RenderBudget.ComparisonLever(lever, cmpNarrowed), lever == RenderBudget.ComparisonWholeSelectionLever,
                meterClock, callStart);

        // A walk hands its reached set to the list lane as formids=, already bounded by walk.max_nodes, so the list
        // lane's own render bound is over a list the CALLER passed.
        bool walkDerived = false;
        // What the door read off formids=, or a walk's derived set once it has replaced the list: that set names no file.
        ListRead Fids() => walkDerived ? new(formids, null, null, null) : formidsIn;

        return scanLane
            ? ScanLane()          // including formids plus scan: the identity set rides the scan as an intersection
            : ListLane();

        // ================================================================================================
        //  LIST lane — formids= drives; SOURCE picks the read lane.
        // ================================================================================================
        ToolAnswer ListLane()
        {
            var (toks, demand, echoSrc, _) = Fids();
            var ids = toks!;

            List<KeyValuePair<string, string>> Echo()
            {
                var e = new List<KeyValuePair<string, string>> { new("formids", echoSrc ?? $"{ids.Length} inline formid(s)") };
                e.Add(new("form", form));
                if (srcName is not null) e.Add(new("source", srcName + (srcMod is not null ? $" (mod '{srcMod}')" : "")));
                if (projFields is { Count: > 0 }) e.Add(new("fields", string.Join(", ", projFields)));
                if (depth > 1) e.Add(new("depth", depth.ToString()));
                return e;
            }

            // ---- walk=: the traversal construct derives the selection, or under form='chain' is the render. ----
            if (walk is not null) return WalkLane(ids, demand, echoSrc);

            // ---- delta / tree: the comparison forms ride their own engine batches. ----
            if (form is "delta" or "tree") return ListCompare(ids, demand, echoSrc);

            // ---- info_order: the merged effective INFO sequence. ----
            if (form == "info_order")
            {
                var ioRows = svc.InfoOrderBatch(ids, demand, out var ioRefusal, out var ioEpoch, ioFold, ioFoldFacts, ct);
                if (ioRefusal is not null)
                    return ToolAnswer.Refusal(json, Wire.RefusalPrefix + ioRefusal, ioEpoch, epochLine: true);
                if (FoldSeam(ioEpoch) is { } ioTear) return ToolAnswer.Refusal(json, ioTear, ioEpoch);
                var e = new List<KeyValuePair<string, string>>
                {
                    new("formids", echoSrc ?? $"{ids.Length} inline formid(s)"),
                    new("form", form),
                };
                if (ioFoldFacts is not null) FoldEcho(e);
                return InfoOrderResponse(ioRows, ioEpoch, e);
            }

            // ---- the render's own bound on this lane, over all five reading forms, checked before any body is
            // read; counts_only pays it too, because this lane reads the list whatever it renders. ----
            if (bodyForm && !walkDerived
                && RenderBudget.Refuse(svc.Bounds, ids.Length, form == "everything",
                                       counts_only ? RenderBudget.ListCensusRemedy : RenderBudget.ListRemedy,
                                       counts_only) is { } listTooBig)
                return ToolAnswer.Refusal(json, listTooBig);

            // ---- summary / fields / everything / aggregate: batch bodies off the source pole. Summary reads one
            //      cheap leaf, fields the named paths, everything a null that dumps the modeled fields. ----
            IReadOnlyList<string>? readFields = form switch
            {
                "fields" or "rows" => readPaths,
                "summary" or "aggregate" => RecordReads.HeaderRead,   // cheapest leaf — headers carry the summary facts
                _ => null,                                          // everything — the full dump
            };
            // The per-path depths belong to the paths they were computed for; every other form reads at one depth.
            var readFieldDepths = ReferenceEquals(readFields, readPaths) ? readDepths : null;
            var readFieldCounts = ReferenceEquals(readFields, readPaths) ? countFields : null;
            IReadOnlyList<ReadOutcome> outcomes;
            RecordReads.PoleInfo? pole = null;
            bool windowRead = false;
            IReadOnlyList<ReadOutcome> ReadWinners(string[] which, out string? refusal, out OrderStamp? refusalEpoch)
                => svc.ResolveBatch(which, readFields, false, depth, resolveNames, null, demand, out refusal, out refusalEpoch, containerHint, readFieldDepths, ct, countFields: readFieldCounts, summary: form == "summary", lineBudget: lineBudget);
            // Clocked like the scan's body lane, over the BODIES READ; docs/architecture/records-tool-front.md.
            var listClock = System.Diagnostics.Stopwatch.StartNew();
            if (srcSpec.ReplaysOverlay)
            {
                // The overlay post source: every winner replayed through the SkyPatcher INI layer, read at the
                // caller's own depth.
                outcomes = svc.OverlayPostBatch(ids, readFields, depth, resolveNames, demand, out var ovRefusal, out var ovEpoch, out _,
                                                containerHint, readFieldDepths, ct,
                                                draft: srcSpec.Draft, overlayWarnings: overlayWarnings, summary: form == "summary", lineBudget: lineBudget);
                if (ovRefusal is not null)
                    return ToolAnswer.Refusal(json, Wire.RefusalPrefix + ovRefusal, ovEpoch, epochLine: true);
                Arm(srcSpec.OverlayStatement!);
                OverlayPostNotes();
            }
            else if (srcName is null)
            {
                if (srcOverlay) Arm(srcSpec.OverlayStatement!);
                // A walk's reached set is read only over the window it shows; a census, an aggregate, a file or an
                // offset past the end reads it whole.
                windowRead = walkDerived && !wantFile && !counts_only && form != "aggregate" && offset < ids.Length
                             && !(offset == 0 && ids.Length <= lim);
                outcomes = ReadWinners(windowRead ? ids.Skip(offset).Take(lim).ToArray() : ids, out var refusal, out var refusalEpoch);
                if (refusal is not null)
                    return ToolAnswer.Refusal(json, Wire.RefusalPrefix + refusal, refusalEpoch, epochLine: true);
                if (!srcOverlay) Arm("winner");
            }
            else
            {
                outcomes = svc.ResolveBatchFromPole(ids, srcName, srcMod, readFields, depth, resolveNames, demand,
                                                    out pole, out var refusal, out var refusalEpoch,
                                                    containerHint, readFieldDepths, ct, countFields: readFieldCounts, summary: form == "summary", lineBudget: lineBudget);
                if (refusal is not null)
                    return ToolAnswer.Refusal(json, Wire.RefusalPrefix + refusal, refusalEpoch, epochLine: true);
                Arm($"{pole!.Plugin} — {pole.Where}");
                if (!pole.EpochCoversPole)
                {
                    envelope.Add(new("epoch_covers_source", false));
                    headerLine += "\n(the off-order file's content is OUTSIDE the epoch fingerprint — an edit to it changes answers without changing the epoch)";
                }
            }
            listClock.Stop();
            // One cost for every form this lane renders, counted over the bodies actually READ.
            var listCost = (outcomes.Count(o => o.Record is not null && !o.FromEngine), listClock.ElapsedMilliseconds);
            // dense folds a quantified path as it writes each row, as on the scan, so it renders the unfolded read.
            var unfolded = outcomes;
            outcomes = FoldRows(outcomes);
            var epoch2 = outcomes.FirstOrDefault(o => o.Stamp is not null)?.Stamp;
            if (SeamTear(epoch2) is { } seamTear)
                return ToolAnswer.Refusal(json, Wire.RefusalPrefix + seamTear, epoch2);

            if (form == "aggregate")
                return RenderListAggregate(outcomes, project!.group_by!, json, epoch2, Head(null), Env(null), listCost,
                                           max_chars, svc.Types.DisplayNames(types), TableRowLimit(limit));

            if (counts_only && dense)
                return ToolAnswer.Served(JsonWire.RenderBatchDense(outcomes, form == "fields" ? readPaths : null, foldPlan, max_chars, null, out _, Env(null), listCost, countsOnly: true));
            if (counts_only)
            {
                int ok = outcomes.Count(o => o.Error is null), err = outcomes.Count - outcomes.Count(o => o.Error is null);
                return ToolAnswer.Served(json
                    ? JsonWire.RenderCounts(Env(null), outcomes.Count, ok, err, epoch2, max_chars)
                    : Census($"{Head(null)}\ncount={outcomes.Count} ok={ok} errors={err}" + Wire.EpochLine(epoch2)));
            }

            var winOutcomes = Windowed(dense ? unfolded : outcomes, windowRead ? ids.Length : -1);   // render window; census/aggregate/artifacts stay complete
            SpillState? spill2 = null;
            if (wantFile)
            {
                var (s, aerr) = Artifacts.WriteBatch(outcomes, ArtifactTarget.Named(toFile!), "to_file", Echo(), formLevers, summary: form == "summary", scan: owed);
                if (aerr is not null) return ToolAnswer.Refusal(json, Wire.RefusalPrefix + aerr, epoch2);
                spill2 = SpillState.Spilled(s!, manifestOnly: true);
            }
            string Render2(SpillState? sp, out bool trunc) => dense
                ? JsonWire.RenderBatchDense(winOutcomes, form == "fields" ? readPaths : null, foldPlan, max_chars, sp, out trunc, Env(sp), listCost)
                : form == "summary"
                ? RenderRecordsSummary(winOutcomes, json, Head(sp), Env(sp), max_chars, sp, listCost, out trunc)
                : json ? JsonWire.RenderBatch(winOutcomes, max_chars, sp, out trunc, Env(sp), formLevers, listCost)
                       : Wire.RenderBatch(winOutcomes, max_chars, sp, out trunc, formLevers, listCost, Head(sp));
            var rendered2 = Render2(spill2, out var truncated2);
            if (spill2 is null && truncated2)
            {
                if (windowRead)
                {
                    // A cut window spills the whole list, so it is read whole here and the receipt counts both reads' bodies.
                    BeforeCutWindowWholeRead?.Invoke();                           // test seam; null in the product
                    listClock.Start();
                    var all = ReadWinners(ids, out var allRefusal, out var allEpoch);
                    listClock.Stop();
                    var allStamp = allEpoch ?? all.FirstOrDefault(o => o.Stamp is not null)?.Stamp;
                    if ((allRefusal ?? SeamTear(allStamp)) is { } allTear)
                        return ToolAnswer.Refusal(json, Wire.RefusalPrefix + allTear, allStamp, epochLine: true);
                    listCost = (listCost.Item1 + all.Count(o => o.Record is not null && !o.FromEngine), listClock.ElapsedMilliseconds);
                    outcomes = FoldRows(all);
                }
                using var reservation = ResultsStore.Reserve(svc.ResultsDir, ToolNames.Records, epoch2?.Epoch ?? "none");
                var (s, aerr) = Artifacts.WriteBatch(outcomes, reservation, "ceiling", Echo(), formLevers, summary: form == "summary", scan: owed);
                rendered2 = Render2(aerr is null ? SpillState.Spilled(s!, manifestOnly: false) : SpillState.WriteFailed(aerr), out _);
            }
            return ToolAnswer.Served(rendered2);
        }

        // ================================================================================================
        //  WALK lane — forward walks expand the winner link graph; reverse splits on walk.follow, not on the form,
        //  and each walk hands its reached set to the same two views.
        // ================================================================================================
        ToolAnswer WalkLane(string[] ids, HousecarlCore.ArtifactDemand? demand, string? echoSrc)
        {
            List<KeyValuePair<string, string>> Echo()
            {
                var e = new List<KeyValuePair<string, string>>
                {
                    new("formids", echoSrc ?? $"{ids.Length} inline seed(s)"),
                    new("form", form),
                    new("walk", $"{walkDirection}{(followShown is { } f ? $" follow={f}" : "")} depth={walkDepth}"),
                };
                if (walk.seed_paths is { Length: > 0 }) e.Add(new("seed_paths", string.Join(", ", walk.seed_paths)));
                return e;
            }
            // The nodes walk.through kept out, counted per type so nothing is dropped silently; null when it is unset.
            void SayLeftOut(IEnumerable<string> leftOutTypes)
            {
                if (walkThrough is null) return;
                var line = WalkGrammar.LeftOutLine(leftOutTypes);
                envelope.Add(new("walk_left_out", line));
                headerLine += "\n" + line;
            }

            if (reverseWalk && !reverseCarrier)
            {
                // The transitive reverse walk: every link, at every hop, off the reverse-reference index; the
                // per-hop census is the only thing this lane renders of its own.
                var rev = ReverseWalkBatch.Run(svc, ids, walkDepth, walkMaxNodes, demand, ct, walkExclusions, walkThrough);
                if (rev.Refusal is not null)
                    return ToolAnswer.Refusal(json, Wire.RefusalPrefix + rev.Refusal, rev.Stamp, epochLine: true);
                if (SeamTear(rev.Stamp) is { } rTear)
                    return ToolAnswer.Refusal(json, Wire.RefusalPrefix + rTear, rev.Stamp);
                // Every hop is named with its count, empty ones included, and a hop the budget ended says 'cut'.
                var hopLine = string.Join(", ", rev.Hops.Select(h => $"hop {h.Depth}: {h.Reached.Count}{(h.Cut ? " (cut by walk.max_nodes)" : "")}"));
                if (rev.Seeds == 0)
                    hopLine = "no seed is a FormID, so nothing was walked";
                else if (!rev.Capped && rev.Hops.Count < walkDepth)
                    hopLine += $" (nothing left to expand, so hops {rev.Hops.Count + 1}–{walkDepth} were not walked)";
                // The other way a walk ends: walk.depth reached with the last hop still finding records, so what it
                // reached was recorded and not expanded.
                else if (!rev.Capped && rev.Hops.Count > 0 && rev.Hops[^1].Reached.Count > 0)
                    hopLine += $" (walk.depth={walkDepth} was reached with hop {walkDepth} still finding records, so they were recorded and not expanded — raise walk.depth to walk further)";
                int recordsRev = rev.Selection.Count - rev.BadSeeds;
                int reachedRev = recordsRev - rev.Seeds;
                envelope.Add(new("walk", $"reverse (every link) depth={walkDepth} — {hopLine}; selection = the {recordsRev} record(s) the walk reached (seeds included)"));
                if (rev.IndexNote is not null) envelope.Add(new("reverse_index", rev.IndexNote));
                headerLine += $"\nwalk=reverse (every link) depth={walkDepth}: {hopLine} — selection = {recordsRev} record(s) ({reachedRev} referrer(s), seeds included)";
                if (rev.IndexNote is not null) headerLine += "\n" + rev.IndexNote;
                if (rev.Dropped.Total > 0)
                {
                    // Each cause is named with its own count: an unreadable winner is a coverage gap, a dropped
                    // link a verdict.
                    var causes = new List<string>(4);
                    if (rev.Dropped.NoLink > 0) causes.Add($"{rev.Dropped.NoLink} whose winner does not carry the link");
                    // The plugin is named when the gather knows it, so the coverage gap says which file to close.
                    if (rev.Dropped.Unreadable > 0)
                        causes.Add($"{rev.Dropped.Unreadable} whose winning plugin could not be read — a coverage gap, not a verdict"
                                   + (rev.UnreadableWinners is { Count: > 0 } up ? $" ({string.Join(", ", up)})" : ""));
                    if (rev.Dropped.NoLiveBody > 0) causes.Add($"{rev.Dropped.NoLiveBody} whose winner is deleted or carries no links");
                    if (rev.Dropped.NoWinner > 0) causes.Add($"{rev.Dropped.NoWinner} with no resolvable winner");
                    headerLine += $"\n{rev.Dropped.Total} index candidate(s) were dropped — the index names a plugin copy that carries the link, and this walk judges the load-order winner (the same second step references= takes): {string.Join("; ", causes)}. None of them was reached or expanded.";
                }
                // Records this walk's body check could only read leniently, naming WHICH records it counts, because
                // the index's own line above says the same words about a different universe.
                if (rev.LenientRecords is { Count: > 0 } lenientRev)
                    headerLine += $"\nof the candidates this walk judged, {lenientRev.Count} winner record(s) were read leniently — part of their "
                                + "content is encoded in a way Mutagen refuses, so the walk judged them on what houseCARL could still decode: "
                                + string.Join("; ", lenientRev.Take(3))
                                + (lenientRev.Count > 3 ? $"; and {lenientRev.Count - 3} more" : "")
                                + $". Read one with {ToolNames.Records} formids=[the FormID] to see the marked row.";
                if (rev.Boundaries > 0)
                {
                    var boundaryLine = $"{rev.Boundaries} reached record(s) matched a stop exclusion and were kept as boundaries, not expanded";
                    envelope.Add(new("walk_boundaries", boundaryLine));
                    headerLine += "\n" + boundaryLine;
                }
                SayLeftOut(rev.LeftOut ?? Array.Empty<string>());
                if (rev.Capped)
                    headerLine += $"\n[!] the walk.max_nodes budget ({walkMaxNodes}, one budget shared across every seed and hop on this lane) was reached — what is listed IS reached and proved, and the hop it cut is marked; raise walk.max_nodes to walk further.";
                // The reached set's render bound, with its own remedy because chain and the scan terms are both
                // refused on this walk; counts_only pays it too, since the list lane reads before it counts.
                if (bodyForm
                    && RenderBudget.Refuse(svc.Bounds, recordsRev, form == "everything",
                                           counts_only ? RenderBudget.ReverseTransitiveCensusRemedy : RenderBudget.ReverseTransitiveRemedy,
                                           counts_only) is { } revTooBig)
                    return ToolAnswer.Refusal(json, revTooBig, rev.Stamp);
                expectEpoch = rev.Epoch;
                formids = rev.Selection.ToArray();
                walk = null;
                walkDerived = true;
                return ListLane();
            }

            if (reverseCarrier)
            {
                // The typed MGEF lane: a non-MGEF seed fails loud per item rather than reading as '0 carriers'.
                var parsed = ids.Select(raw => WalkGrammar.ParseSeed(raw, door.Parse)).ToList();
                // Every seed off one capture and one carrier pass; the per-seed carrier bound is the walk's reach budget.
                var chains = svc.ResolveEffectChains(parsed.Where(p => p.Key is not null).Select(p => p.Key!.Value).ToList(), types, walkMaxNodes, ct);
                int next = 0;
                var results = parsed.Select(p => p.Key is { } fk
                    ? (Seed: FormIdToken.Of(fk), Result: chains[next++])
                    : (Seed: p.Raw?.Trim() ?? "", Result: EffectChainResult.Fail(p.Error!))).ToList();
                // An @artifact seed list's epoch demand must match the one build the batch read.
                var epochR = results.Select(r => r.Result.Stamp).FirstOrDefault(e => e is not null);
                if (demand is not null && (epochR is null || demand.Epoch != epochR.Epoch))
                {
                    var dref = epochR is null
                        ? $"artifact '{demand.Path}' carries epoch={demand.Epoch}, but no seed consulted a build to verify it against (every seed failed pre-capture) — fix the seeds and retry."
                        : RecordReads.ArtifactEpochMismatch(demand, epochR.Epoch);
                    return ToolAnswer.Refusal(json, Wire.RefusalPrefix + dref, epochR, epochLine: true);
                }
                Arm("winner (carriers are the load-order-effective versions)");
                // The census separates written rows from the true total and names capped seeds, so a walk.max_nodes
                // cut is always declared.
                int carrierRows = results.Sum(r => r.Result.Error is null ? r.Result.Rows.Count : 0);
                int carrierTotal = results.Sum(r => r.Result.Error is null ? r.Result.Total : 0);
                int cappedSeeds = results.Count(r => r.Result.Error is null && r.Result.Capped);
                int seedErrs2 = results.Count(r => r.Result.Error is not null);
                // A carrier is not a magic effect, so hop 2 and beyond reach nothing; said only when a depth was
                // asked for, and the census counts what hop 1 REACHED, not what got printed.
                var carrierHops = $"hop 1: {carrierTotal}";
                if (walkDepthAsked && walkDepth > 1)
                    carrierHops += string.Concat(Enumerable.Range(2, walkDepth - 1).Select(d => $", hop {d}: 0"))
                                 + $" — walk.follow=\"{CarrierFollow}\" crosses the effect link at every hop and a carrier is not a magic effect, so nothing is reached past hop 1; the transitive reverse over every link is the same call with follow=\"*\".";
                envelope.Add(new("walk", $"reverse follow={CarrierFollow} depth={walkDepth} — the typed MGEF carrier walk; {carrierHops}"));
                headerLine += "\nwalk=reverse (per seed: every SPEL/ENCH/ALCH/SCRL/INGR applying it, with the MATCHING entry's magnitude/area/duration — reported AS AUTHORED; conditions are not evaluated, so a row means 'defines it at this strength', not 'it will fire')";
                if (walkDepthAsked && walkDepth > 1) headerLine += $"\n{carrierHops}";
                // A reading form consumes this walk's reached set as it does a forward walk's.
                if (form != "chain")
                {
                    var carrierSel = new List<string>(ids.Length + carrierRows);
                    var carrierSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int carrierBad = 0;
                    for (int i = 0; i < results.Count; i++)
                    {
                        var r = results[i];
                        // A seed that is not a FormID rides into the list lane as its raw token, which reads as its own error row.
                        if (parsed[i].Key is null) { if (carrierSeen.Add(r.Seed)) { carrierSel.Add(r.Seed); carrierBad++; } continue; }
                        if (r.Result.Error is not null) continue;
                        if (carrierSeen.Add(r.Seed)) carrierSel.Add(r.Seed);
                        foreach (var row in r.Result.Rows)
                        {
                            var key = FormIdToken.Of(row.Carrier);
                            if (carrierSeen.Add(key)) carrierSel.Add(key);
                        }
                    }
                    int carrierReached = carrierSel.Count - carrierBad;
                    int chainErrs = results.Count(r => r.Result.Error is not null) - parsed.Count(p => p.Key is null);
                    if (carrierSel.Count == 0)
                        return ToolAnswer.Refusal(json, $"error: the reverse carrier walk reached nothing readable ({seedErrs2} seed error(s) — run form='chain' to see each seed's outcome).", epochR, epochLine: true);
                    // A seed that failed contributed no carriers, and the reading form says so.
                    envelope.Add(new("selection", $"the {carrierReached} record(s) the carrier walk reached (seeds included)"
                                                  + (chainErrs > 0 ? $"; {chainErrs} seed error(s), listed via form='chain'" : "")));
                    headerLine += $"\nwalk: selection = {carrierReached} reached record(s) (seeds included)";
                    if (chainErrs > 0)
                        headerLine += $"\n[!] {chainErrs} seed(s) failed and contributed no carriers — run form='chain' to see each seed's outcome.";
                    if (cappedSeeds > 0)
                        headerLine += $"\n[!] {cappedSeeds} seed(s) hit the walk.max_nodes carrier bound ({walkMaxNodes}, per seed on this lane) — the selection is a prefix of the {carrierTotal} carrier(s) reached; raise walk.max_nodes.";
                    // The reached set's render bound, without walk.depth among its levers because this walk reaches
                    // nothing past hop 1; counts_only pays it too, since the census reads bodies.
                    if (bodyForm
                        && RenderBudget.Refuse(svc.Bounds, carrierReached, form == "everything",
                                               counts_only ? RenderBudget.ReverseCarrierCensusRemedy : RenderBudget.ReverseCarrierRemedy,
                                               counts_only) is { } carrierTooBig)
                        return ToolAnswer.Refusal(json, carrierTooBig, epochR);
                    expectEpoch = epochR?.Epoch;
                    formids = carrierSel.ToArray();
                    walk = null;
                    walkDerived = true;
                    return ListLane();
                }
                var revCounts = new[] { KvI("seeds", results.Count), KvI("carrier_rows", carrierRows), KvI("carrier_total", carrierTotal), KvI("capped_seeds", cappedSeeds), KvI("errors", seedErrs2) };
                if (cappedSeeds > 0)
                    headerLine += $"\n[!] {cappedSeeds} seed(s) hit the walk.max_nodes carrier bound ({walkMaxNodes}, per seed on this lane) — their rows are a prefix of carrier_total; raise walk.max_nodes.";
                if (counts_only)
                    return ToolAnswer.Served(json
                        ? JsonWire.RenderNamedCounts(Env(null), revCounts, epochR, max_chars)
                        : Census($"{Head(null)}\nseeds={results.Count} carrier_rows={carrierRows} carrier_total={carrierTotal} capped_seeds={cappedSeeds} errors={seedErrs2}" + Wire.EpochLine(epochR)));
                var winResults = Windowed(results);
                SpillState? revSpill = null;
                if (wantFile)
                {
                    var (sp, aerr) = Artifacts.WriteEffectChains(results, epochR?.Epoch, ArtifactTarget.Named(toFile!), "to_file", Echo());
                    if (aerr is not null) return ToolAnswer.Refusal(json, Wire.RefusalPrefix + aerr, epochR);
                    revSpill = SpillState.Spilled(sp!, manifestOnly: true);
                }
                string RenderRev(SpillState? sp, out bool trunc) => json
                    ? JsonWire.RenderEffectChains(winResults, max_chars, Env(sp), revCounts, epochR, sp, out trunc)
                    : RenderRecordsEffectChains(winResults, results.Count, carrierRows, carrierTotal, seedErrs2, Head(sp), epochR, max_chars, sp, out trunc);
                var revRendered = RenderRev(revSpill, out var revTrunc);
                if (revSpill is null && revTrunc)
                {
                    using var reservation = ResultsStore.Reserve(svc.ResultsDir, ToolNames.Records, epochR?.Epoch ?? "none");
                    var (sp, aerr) = Artifacts.WriteEffectChains(results, epochR?.Epoch, reservation, "ceiling", Echo());
                    revRendered = RenderRev(aerr is null ? SpillState.Spilled(sp!, manifestOnly: false) : SpillState.WriteFailed(aerr), out _);
                }
                return ToolAnswer.Served(revRendered);
            }

            // Forward: one engine batch, one captured build; chain renders it and every other form consumes the
            // reached set, seeds included, through the normal lanes.
            var fwdLeftOut = new Dictionary<FormKey, string>();
            var rows = svc.WalkForwardBatch(ids, walk!.seed_paths, followPaths, walkDepth, walkMaxNodes,
                                            walkExclusions, demand, out var wRefusal, out var wEpoch, ct,
                                            wantCycles: form == "chain", through: walkThrough, leftOut: fwdLeftOut);
            if (wRefusal is not null)
                return ToolAnswer.Refusal(json, Wire.RefusalPrefix + wRefusal, wEpoch, epochLine: true);
            if (SeamTear(wEpoch) is { } wTear)
                return ToolAnswer.Refusal(json, Wire.RefusalPrefix + wTear, wEpoch);
            SayLeftOut(fwdLeftOut.Values);

            if (form == "chain")
            {
                Arm("winner (the walk expands the winner link graph)");
                int reached = rows.Where(r => r.Error is null).Sum(r => r.Nodes.Count(n => !n.Status.StartsWith("no links")));
                int errs = rows.Count(r => r.Error is not null);
                // A cycle is a record the walk reached again from itself, a fact about the walked graph, so
                // counts_only states it too.
                int cycles = rows.Sum(r => r.Cycles.Count);
                // "none means none" holds only over a walk that FINISHED, so the cut is said beside the count on
                // every path that prints one.
                int cutSeeds = rows.Count(r => r.TruncationNote is not null);
                int cappedCycles = rows.Count(r => r.CyclesCapped);
                if (cutSeeds > 0)
                    headerLine += $"\n[!] {cutSeeds} seed(s) stopped at walk.depth ({walkDepth}) or walk.max_nodes ({walkMaxNodes}) — a loop closing past the cut is not visible, so this cycle count is not proof of none; raise the cap to finish the walk.";
                if (cappedCycles > 0)
                    headerLine += $"\n[!] {cappedCycles} seed(s) reached the {RecordReads.WalkCycleCap}-cycle search cap — more loops are there than are counted.";
                envelope.Add(new("walk", $"forward{(followShown is { } f2 ? $" follow={f2}" : " (closure)")} depth={walkDepth}"));
                if (counts_only)
                    return ToolAnswer.Served(json
                        ? JsonWire.RenderNamedCounts(Env(null), new[] { KvI("seeds", rows.Count), KvI("reached", reached), KvI("errors", errs), KvI("cycles", cycles), KvI("truncated_seeds", cutSeeds) }, wEpoch, max_chars)
                        : Census($"{Head(null)}\nseeds={rows.Count} reached={reached} errors={errs} cycles={cycles}" + Wire.EpochLine(wEpoch)));
                // Said only where the seeds ARE listed; a counts_only response's own cycles= is the whole answer.
                if (cycles > 0)
                    headerLine += $"\n{cycles} cycle(s) — a record the walk reached again from itself, one per closing link, listed under its seed. A count is a lower bound on the number of distinct loops; none means none.";
                var winRows = Windowed(rows);
                SpillState? spill = null;
                if (wantFile)
                {
                    var (s, aerr) = Artifacts.WriteChain(rows, wEpoch?.Epoch, ArtifactTarget.Named(toFile!), "to_file", Echo(), owed);
                    if (aerr is not null) return ToolAnswer.Refusal(json, Wire.RefusalPrefix + aerr, wEpoch);
                    spill = SpillState.Spilled(s!, manifestOnly: true);
                }
                var chainCounts = new[] { KvI("seeds", rows.Count), KvI("reached", reached), KvI("errors", errs), KvI("cycles", cycles) };
                string Render(SpillState? sp, out bool trunc) => json
                    ? JsonWire.RenderChain(winRows, max_chars, wEpoch, Env(sp), chainCounts, sp, out trunc)
                    : RenderRecordsChain(winRows, rows.Count, reached, errs, Head(sp), wEpoch, max_chars, sp, out trunc);
                var rendered = Render(spill, out var truncated);
                if (spill is null && truncated)
                {
                    using var reservation = ResultsStore.Reserve(svc.ResultsDir, ToolNames.Records, wEpoch?.Epoch ?? "none");
                    var (s, aerr) = Artifacts.WriteChain(rows, wEpoch?.Epoch, reservation, "ceiling", Echo(), owed);
                    rendered = Render(aerr is null ? SpillState.Spilled(s!, manifestOnly: false) : SpillState.WriteFailed(aerr), out _);
                }
                return ToolAnswer.Served(rendered);
            }

            // Selection consumption: seeds plus reached, in walk order, deduplicated, then read under source= and
            // seam-checked against the walk's build.
            var combined = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int badTokens = 0;
            foreach (var r in rows)
            {
                // A seed that is not a FormID rides into the list lane as its raw token, which reads as its own error row.
                if (r.Error is not null) { if (r.Malformed && seen.Add(r.Seed)) { combined.Add(r.Seed); badTokens++; } continue; }
                if (seen.Add(r.Seed)) combined.Add(r.Seed);
                foreach (var n in r.Nodes)
                    if (n.Type is not null && seen.Add(n.Key)) combined.Add(n.Key);
            }
            int seedErrs = rows.Count(r => r.Error is not null);
            // The records reached, and the seed errors only form='chain' lists; a bad token is a row of this answer.
            int fwdReached = combined.Count - badTokens;
            int fwdChainErrs = seedErrs - rows.Count(r => r.Malformed);
            if (combined.Count == 0)
                return ToolAnswer.Refusal(json, $"error: the walk reached nothing readable ({seedErrs} seed error(s) — run form='chain' to see each seed's outcome).", wEpoch, epochLine: true);

            // ---- the reached set's own render bound, measured on the REACHED count rather than the seed scan's,
            // with its own remedy since the scan window is not what moves a walk. form='chain' returned above and
            // pays no SECOND body read; counts_only pays this, because the list lane reads before it counts. ----
            if (bodyForm
                && RenderBudget.Refuse(svc.Bounds, fwdReached, form == "everything",
                                       counts_only ? RenderBudget.WalkCensusRemedy : RenderBudget.WalkRemedy,
                                       counts_only) is { } walkTooBig)
                return ToolAnswer.Refusal(json, walkTooBig, wEpoch);

            envelope.Add(new("walk", $"forward{(followShown is { } f3 ? $" follow={f3}" : " (closure)")} depth={walkDepth} — selection = the {fwdReached} record(s) the walk reached (seeds included{(fwdChainErrs > 0 ? $"; {fwdChainErrs} seed error(s), listed via form='chain'" : "")})"));
            headerLine += $"\nwalk: selection = {fwdReached} reached record(s) (seeds included)";
            expectEpoch = wEpoch?.Epoch;
            formids = combined.ToArray();
            walk = null;
            walkDerived = true;
            return ListLane();
        }

        // ================================================================================================
        //  COMPARISON forms on the list lane — delta (subject vs reference) and tree (every provider vs
        //  reference), riding their engine batches on one captured build per call.
        // ================================================================================================
        ToolAnswer ListCompare(string[] ids, HousecarlCore.ArtifactDemand? demand, string? echoSrc)
        {
            List<KeyValuePair<string, string>> Echo()
            {
                var e = new List<KeyValuePair<string, string>>
                {
                    new("formids", echoSrc ?? $"{ids.Length} inline formid(s)"),
                    new("form", form),
                    new("source", srcSpec.Label),
                };
                if (versusSpec is not null) e.Add(new("versus", versusSpec.Label));
                if (projFields is { Count: > 0 }) e.Add(new("fields", string.Join(", ", projFields)));
                return e;
            }

            // The same bound as the scan lane's, on the list's own length, since limit= windows only the render here;
            // a walk arrives as a list it derived, so its lever is the walk's. Charged AFTER each form's shape checks.
            string ListLever() => walkDerived ? RenderBudget.ComparisonWalkLever : RenderBudget.ComparisonListLever;
            string? ListCost() => ComparisonCost(ids.Length, ListLever());

            if (form == "delta")
            {
                if (ListCost() is { } deltaTooBig) return ToolAnswer.Refusal(json, deltaTooBig);
                var rows = svc.DeltaBatch(ids, srcSpec, versusSpec!, projFields, demand,
                                          out var sArm, out var rArm, out var covers, out var refusal, out var epoch,
                                          Meter(ListLever()), overlayWarnings);
                if (refusal is not null)
                    return ToolAnswer.Refusal(json, Wire.RefusalPrefix + refusal, epoch, epochLine: true);
                return DeltaResponse(rows, sArm, rArm, covers, epoch, Echo());
            }
            else   // tree
            {
                if (srcSpec.Kind != RecordReads.PoleKind.Winner)
                    return ToolAnswer.Refusal(json, "error: the tree form has no subject — every provider of each record is on the bench, and the pole each is diffed against is versus=. Drop source= (or use form='delta' for a subject-vs-reference comparison).");
                if (ListCost() is { } treeTooBig) return ToolAnswer.Refusal(json, treeTooBig);
                var rows = svc.TreeBatch(ids, versusSpec!, projFields, demand,
                                         out var rArm, out var covers, out var refusal, out var epoch,
                                         Meter(ListLever()), overlayWarnings);
                if (refusal is not null)
                    return ToolAnswer.Refusal(json, Wire.RefusalPrefix + refusal, epoch, epochLine: true);
                return TreeResponse(rows, rArm, covers, epoch, Echo());
            }
        }

        /// <summary>The `records_cut` count, carried only when a row is cut, so a whole answer's counts read as before.</summary>
        KeyValuePair<string, int>[] CutCount(int n) =>
            n > 0 ? new[] { KvI("records_cut", n) } : Array.Empty<KeyValuePair<string, int>>();

        /// <summary>The same count on a text census line.</summary>
        static string CutCensus(int n) => n > 0 ? $" records_cut={n}" : "";

        /// <summary>The counts a windowed comparison carries, with `selected` beside them so `count` is never read as the whole selection.</summary>
        KeyValuePair<string, int>[] CmpCounts(params KeyValuePair<string, int>[] counts) =>
            cmpWindowNote is null ? counts : counts.Concat(new[] { KvI("selected", cmpSelected) }).ToArray();

        // The shared delta response pipeline — envelope, counts_only, window, spill, both renders — used by the
        // list and scan lanes alike.
        ToolAnswer DeltaResponse(IReadOnlyList<RecordReads.DeltaRow> rows, string? sArm, string? rArm, bool covers,
                             OrderStamp? epoch, List<KeyValuePair<string, string>> echo)
        {
            Arm(sArm ?? srcSpec.Label);
            envelope.Add(new("versus", rArm ?? versusSpec!.Label));
            headerLine += $"  versus={rArm ?? versusSpec!.Label}";
            CoverageNote(covers);
            StateOverlayWarnings();
            // A no-verdict is a THIRD state, neither a value difference nor identity, so it gets its own count.
            int differing = rows.Count(x => x.Error is null && x.Diff!.Deltas.Count > x.Diff.NoVerdictCount);
            int identical = rows.Count(x => x.Error is null && x.Diff!.Deltas.Count == 0 && x.Diff.Complete);
            int noVerdict = rows.Count(x => x.Error is null && x.Diff!.NoVerdictCount > 0);
            int noField = rows.Count(x => x.Error is null && x.Diff!.NoFieldCount > 0 && x.Diff.NoFieldCount == x.Diff.NoVerdictCount);
            int errs = rows.Count(x => x.Error is not null);
            // A planned path its type lacks and no line left on either side; also in no_verdict when other paths could not be read on both. Named only when there are any.
            int notCompared = rows.Count(x => x.Error is null && x.Diff!.NothingCompared);
            var notComparedCount = notCompared > 0 ? new[] { KvI("not_compared", notCompared) } : Array.Empty<KeyValuePair<string, int>>();
            // A row a deep read cut at its line budget, which no count above holds when it found no delta.
            var cuts = new RecordCuts();
            foreach (var x in rows) if (x.CutAt is { } at) cuts.AddCompared(x.Formid, x.Subject?.EditorId, at);
            int cut = cuts.Count;
            var deltaCounts = CmpCounts(new[] { KvI("count", rows.Count), KvI("differing", differing), KvI("identical", identical), KvI("no_verdict", noVerdict), KvI("errors", errs) }
                                        .Concat(notComparedCount).Concat(CutCount(cut)).ToArray());
            if (counts_only)
                return ToolAnswer.Served(json
                    ? JsonWire.RenderNamedCounts(Env(null), deltaCounts, epoch, max_chars)
                    : Census($"{Head(null)}\ncount={rows.Count} differing={differing} identical={identical} no_verdict={noVerdict} errors={errs}" + (notCompared > 0 ? $" not_compared={notCompared}" : "") + CutCensus(cut) + Wire.EpochLine(epoch)));
            var winRows = Windowed(rows);
            SpillState? spill = null;
            if (wantFile)
            {
                var (s, aerr) = Artifacts.WriteDelta(rows, epoch?.Epoch, ArtifactTarget.Named(toFile!), "to_file", echo, owed);
                if (aerr is not null) return ToolAnswer.Refusal(json, Wire.RefusalPrefix + aerr, epoch);
                spill = SpillState.Spilled(s!, manifestOnly: true);
            }
            string Render(SpillState? sp, out bool trunc) => json
                ? JsonWire.RenderDelta(winRows, max_chars, epoch, Env(sp), deltaCounts, sp, out trunc, cuts)
                : RenderRecordsDelta(winRows, rows.Count, differing, identical, noVerdict, errs, Head(sp), epoch, max_chars, sp, out trunc, noField: noField, notCompared: notCompared, cuts: cuts);
            var rendered = Render(spill, out var truncated);
            if (spill is null && truncated)
            {
                using var reservation = ResultsStore.Reserve(svc.ResultsDir, ToolNames.Records, epoch?.Epoch ?? "none");
                var (s, aerr) = Artifacts.WriteDelta(rows, epoch?.Epoch, reservation, "ceiling", echo, owed);
                rendered = Render(aerr is null ? SpillState.Spilled(s!, manifestOnly: false) : SpillState.WriteFailed(aerr), out _);
            }
            return ToolAnswer.Served(rendered);
        }

        // The shared tree response pipeline. The tree form has no subject: every provider is on the bench.
        ToolAnswer TreeResponse(IReadOnlyList<RecordReads.TreeRow> rows, string? rArm, bool covers,
                            OrderStamp? epoch, List<KeyValuePair<string, string>> echo)
        {
            // The tree's reference rides the `versus` envelope key, as delta's does, so `source` keeps the
            // SELECTION statement that makes epoch_covers_source intelligible.
            var refStatement = versusSpec!.Kind == RecordReads.PoleKind.Winner ? "winner" : rArm ?? versusSpec.Label;
            envelope.Add(new("versus", refStatement));
            headerLine += $"  versus={refStatement}";
            Arm(rows.All(x => x.WinnerAt < 0 || x.WinnerAt == x.Touchers.Count - 1)
                ? "every provider of each record (the touching stack, winner last)"
                : "every provider of each record (the touching stack in load order; a partial form above the winner does not win)");
            CoverageNote(covers);
            StateOverlayWarnings();
            int contested = rows.Count(x => x.Error is null && x.Touchers.Count > 1);
            int errs = rows.Count(x => x.Error is not null);
            var cuts = new RecordCuts();
            foreach (var x in rows) if (x.CutAt is { } at) cuts.AddCompared(x.Formid, x.EditorId, at);
            int cut = cuts.Count;
            if (counts_only)
                return ToolAnswer.Served(json
                    ? JsonWire.RenderNamedCounts(Env(null), new[] { KvI("count", rows.Count), KvI("contested", contested), KvI("errors", errs) }.Concat(CutCount(cut)).ToArray(), epoch, max_chars)
                    : Census($"{Head(null)}\ncount={rows.Count} contested={contested} errors={errs}" + CutCensus(cut) + Wire.EpochLine(epoch)));
            var winRows = Windowed(rows);
            SpillState? spill = null;
            if (wantFile)
            {
                var (s, aerr) = Artifacts.WriteTree(rows, epoch?.Epoch, ArtifactTarget.Named(toFile!), "to_file", echo, owed);
                if (aerr is not null) return ToolAnswer.Refusal(json, Wire.RefusalPrefix + aerr, epoch);
                spill = SpillState.Spilled(s!, manifestOnly: true);
            }
            var treeCounts = CmpCounts(new[] { KvI("count", rows.Count), KvI("contested", contested), KvI("errors", errs) }.Concat(CutCount(cut)).ToArray());
            string Render(SpillState? sp, out bool trunc) => json
                ? JsonWire.RenderTree(winRows, max_chars, epoch, Env(sp), treeCounts, sp, out trunc, LeverNames.Records, cuts)
                : RenderRecordsTree(winRows, rows.Count, contested, errs, projFields is { Count: > 0 }, Head(sp), epoch, max_chars, sp, out trunc, cuts: cuts);
            var rendered = Render(spill, out var truncated);
            if (spill is null && truncated)
            {
                using var reservation = ResultsStore.Reserve(svc.ResultsDir, ToolNames.Records, epoch?.Epoch ?? "none");
                var (s, aerr) = Artifacts.WriteTree(rows, epoch?.Epoch, reservation, "ceiling", echo, owed);
                rendered = Render(aerr is null ? SpillState.Spilled(s!, manifestOnly: false) : SpillState.WriteFailed(aerr), out _);
            }
            return ToolAnswer.Served(rendered);
        }

        // The shared info_order response pipeline — envelope, counts_only, window, spill, both renders — used by
        // the list and scan lanes alike.
        ToolAnswer InfoOrderResponse(IReadOnlyList<RecordReads.InfoOrderRow> rows, OrderStamp? epoch,
                                 List<KeyValuePair<string, string>> echo)
        {
            if (ioFold is null)
                Arm("the merge of every touching plugin (the effective order the game walks)");
            else
            {
                // A projection, said as one, every statement naming the LABEL the rows carry rather than the bare
                // filename, which for a shadowed copy IS in the order.
                var f = ioFoldFacts!;
                Arm($"the merge of every touching plugin PLUS '{f.Label}' — {f.Where} — {f.Placement}");
                envelope.Add(new("folded", f.Label));
                envelope.Add(new("projection",
                    $"the folded file is the copy at {f.Where}; it is {f.Placement}. "
                    + (f.ShadowsActiveName
                        ? $"The FILENAME '{f.Plugin}' IS in the load order — served from another mod folder — so the folded copy's lines are labelled '{f.Label}' to tell the two apart. "
                        : "")
                    + "This is the order as it WOULD be with that copy enabled. Enable it and re-read for the live order."));
                headerLine += $"\n[projection] the folded file is '{f.Label}' — {f.Where} — and is {f.Placement}. "
                            + (f.ShadowsActiveName
                                ? $"The FILENAME '{f.Plugin}' IS in the order, served from another mod folder; the folded copy's lines carry the label above. "
                                : "")
                            + "Every line it places is marked below. Enable it and re-read for the live order.";
                CoverageNote(false);
            }
            int contested = rows.Count(x => x.Error is null && x.Order is { Contested: true });
            int errs = rows.Count(x => x.Error is not null);
            if (counts_only)
                return ToolAnswer.Served(json
                    ? JsonWire.RenderNamedCounts(Env(null), new[] { KvI("count", rows.Count), KvI("contested", contested), KvI("errors", errs) }, epoch, max_chars)
                    : Census($"{Head(null)}\ncount={rows.Count} contested={contested} errors={errs}" + Wire.EpochLine(epoch)));
            var winRows = Windowed(rows);
            SpillState? spill = null;
            if (wantFile)
            {
                var (s, aerr) = Artifacts.WriteInfoOrder(rows, epoch?.Epoch, ArtifactTarget.Named(toFile!), "to_file", echo, owed);
                if (aerr is not null) return ToolAnswer.Refusal(json, Wire.RefusalPrefix + aerr, epoch);
                spill = SpillState.Spilled(s!, manifestOnly: true);
            }
            var ioCounts = new[] { KvI("count", rows.Count), KvI("contested", contested), KvI("errors", errs) };
            string Render(SpillState? sp, out bool trunc) => json
                ? JsonWire.RenderInfoOrder(winRows, max_chars, epoch, Env(sp), ioCounts, sp, out trunc)
                : RenderRecordsInfoOrder(winRows, rows.Count, contested, errs, Head(sp), epoch, max_chars, sp, out trunc);
            var rendered = Render(spill, out var truncated);
            if (spill is null && truncated)
            {
                using var reservation = ResultsStore.Reserve(svc.ResultsDir, ToolNames.Records, epoch?.Epoch ?? "none");
                var (s, aerr) = Artifacts.WriteInfoOrder(rows, epoch?.Epoch, reservation, "ceiling", echo, owed);
                rendered = Render(aerr is null ? SpillState.Spilled(s!, manifestOnly: false) : SpillState.WriteFailed(aerr), out _);
            }
            return ToolAnswer.Served(rendered);
        }

        // A pole reading content outside the epoch fingerprint is declared in both the envelope and the header,
        // from one helper so no form forgets.
        void CoverageNote(bool covers)
        {
            if (covers) return;
            envelope.Add(new("epoch_covers_source", false));
            headerLine += "\n(a pole reads content OUTSIDE the epoch fingerprint — an off-order file or the INI layer; an edit there changes answers without changing the epoch)";
        }

        // ================================================================================================
        //  SCAN lane — types/plugins/where/references/conflicts_only drive; SOURCE picks the universe.
        // ================================================================================================
        ToolAnswer ScanLane()
        {
            bool hasBodyFilter = where is { Length: > 0 } || references is { Length: > 0 };
            bool hasTypes = types is { Length: > 0 };
            bool hasScope = plugins?.names is { Length: > 0 };
            // An unbounded references= is answered off the reverse-reference index, which knows links, not values.
            bool onlyReverseFilter = where is not { Length: > 0 };
            // Ahead of the overlay refusals, whose route's plain scan this would refuse. A reach term bounds the scan itself.
            if (hasBodyFilter && !hasTypes && !hasScope && !hasFormids && !onlyReverseFilter && !HousecarlCore.ReachTerm.AnyIn(where))
                return ToolAnswer.Refusal(json, "error: where= is a body scan and must be combined with types=, plugins=, or a formids= set to bound the work " +
                       "(conflicts_only= alone is not enough — an unbounded body scan over the whole order is refused). " +
                       "Only references= is unbounded, off the reverse-reference index.");
            var overlayRoute = new ScanCall(form, scanTerms, hasFormids, srcSpec.Kind == RecordReads.PoleKind.Named, where_source is not null);
            // A named source= meets this after its probe, so an off-order file's own refusals come first.
            if (versusSpec?.Kind == RecordReads.PoleKind.Overlay && srcName is null)
                return ToolAnswer.Refusal(json, OverlayComparisonRefusal(versusSpec, overlayRoute));
            if (srcOverlay && comparisonForm)
                return ToolAnswer.Refusal(json, OverlayComparisonRefusal(srcSpec, overlayRoute));
            // Ahead of the to_file= route, which names a formids= re-run that fields_source= refuses.
            if (srcSpec.ReplaysOverlay && winnerFields)
                return ToolAnswer.Refusal(json, "error: fields_source='winner' and an overlay source= on a scan are TWO display poles on one call — the post-SkyPatcher version is what this composition reads. Drop fields_source= (or drop source= and keep fields_source='winner').");
            if (srcSpec.ReplaysOverlay && wantFile)
                return ToolAnswer.Refusal(json, OverlayScanRefusal("to_file= holds every match", overlayRoute));
            if (srcSpec.ReplaysOverlay && walk is not null)
                return ToolAnswer.Refusal(json, OverlayScanRefusal("a walk reads every record it reaches", overlayRoute));
            // What the pole did not decide on this call, carried on the scan's own note.
            string? poleNote = null;
            bool scopePlusPole = false;
            // The count forms count the scan's own matches and read no pole body.
            bool census = walk is null && !comparisonForm && (form == "aggregate" || counts_only);
            // The derived-selection forms consume EVERY match; known up front, used by the scan cap below.
            bool derivedSelection = comparisonForm || form == "info_order" || walk is not null;
            // The scan states the source itself except for forms whose own pipeline states one; the tree has no
            // subject, so the scan's selection statement stays and discloses the selection universe.
            bool pipelineArms = form == "delta" || form == "info_order" || walk is not null;
            if (plugins is { defined_in: true } && !hasScope)
                return ToolAnswer.Refusal(json, "error: plugins.defined_in=true keeps records DEFINED in the scoped plugins, so plugins.names must name that scope.");

            // The identity set intersects the scan, expanded inside the scan's own capture and parsed once; alone
            // it is the scan universe, the set being the bound.
            HousecarlCore.ArtifactDemand? fidDemand = null; string? fidEcho = null;
            IReadOnlyList<FormKey>? formidSet = null;
            if (hasFormids)
            {
                var (ftoks, fdemand, fecho, _) = Fids();
                fidDemand = fdemand; fidEcho = fecho;
                var fkList = new List<FormKey>();
                foreach (var t in ftoks!)
                {
                    if (string.IsNullOrWhiteSpace(t)) continue;
                    try { fkList.Add(door.Parse(t)); }
                    catch (Exception ex) { return ToolAnswer.Refusal(json, $"error: bad formids entry '{t}': {ex.Message}. Expected 'XXXXXX:Plugin.esp'."); }
                }
                if (fkList.Count == 0) return ToolAnswer.Refusal(json, "error: formids= expanded to an empty list — nothing to intersect the scan with.");
                formidSet = fkList;
            }

            // ---- Off-order source universe: the file's own records. ----
            OrderStamp? probeEpoch = null;
            if (srcName is not null)
            {
                // One cheap containment probe decides the case; the scan below re-captures and is epoch-compared
                // against it, while the off-order lane reads the file and consults no further build.
                var probe = svc.ProbeSourceArm(srcName, srcMod, out var probeErr);
                if (probeErr is not null) return ToolAnswer.Refusal(json, "error: " + probeErr);
                srcName = probe!.Plugin;   // a path pole resolves back to its plugin name; every consumer below uses the resolved name
                probeEpoch = probe.Stamp;
                if (!probe.InOrder)
                    return OffOrderScan(probe, overlayRoute);
                if (versusSpec?.Kind == RecordReads.PoleKind.Overlay)
                    return ToolAnswer.Refusal(json, OverlayComparisonRefusal(versusSpec, overlayRoute));
                if (hasScope)
                {
                    if (winnerFields)
                        return ToolAnswer.Refusal(json, "error: fields_source='winner' and a named source= under a plugins= scope are TWO display poles on one call — the pole's version is what this composition reads. Drop fields_source= (or drop source= and keep fields_source='winner').", probeEpoch);
                    scopePlusPole = true;
                    // The scope statement is only truthful for forms that READ the pole's bodies; a scoped tree
                    // reads every provider, so it states the selection without the pole clause.
                    if (form == "tree") Arm($"{probe.Plugin} — scope-selected ({pluginsEcho ?? string.Join(", ", plugins!.names!)}); the tree reads every provider");
                    else if (census)
                    {
                        // A census counts the scope's matches, which the pole does not change.
                        Arm($"{probe.Plugin} — active in the load order (the plugins= scope selects)");
                        poleNote = "source= does not change these counts";
                    }
                    else if (!pipelineArms) Arm($"{probe.Plugin} — active in the load order (the plugins= scope selects; this pole's version is read)");
                }
                else if (!pipelineArms)
                    // The pole's records are the scan universe: stream the plugin and say so.
                    Arm($"{probe.Plugin} — active in the load order");
            }
            else if (srcSpec.ReplaysOverlay && census)
            {
                Arm("winner");
                poleNote = "the overlay is not replayed for a count: these counts are of the plugin records, before the SkyPatcher layer";
            }
            else if (srcSpec.ReplaysOverlay)
            {
                // The limit= window's rows are replayed in the body lane below; the scan itself reads the plugin records.
                Arm(srcSpec.OverlayStatement!);
                // The selection filters that read record content match the plugin records, not the replayed ones.
                var judged = new[] { where is { Length: > 0 } ? "where=" : null, references is { Length: > 0 } ? "references=" : null }.OfType<string>().ToList();
                if (judged.Count > 0)
                    poleNote = $"{string.Join(" and ", judged)} judged each record before the SkyPatcher layer replays; the rows show it after";
            }
            else if (srcOverlay && !pipelineArms) Arm(srcSpec.OverlayStatement!);
            else if (!pipelineArms) Arm("winner");   // delta/info_order/walk pipelines state their own source

            // references= @file expansion and FormKey parse.
            HousecarlCore.ArtifactDemand? refDemand = null; string? refEcho = null;
            var refs = references;
            if (refs is { Length: > 0 })
            {
                var (toks, demand, echoSrc, _) = referencesIn;
                refs = toks!; refDemand = demand; refEcho = echoSrc;
            }
            IReadOnlyList<FormKey>? refFks = null, refNoneFks = null;
            if (refs is { Length: > 0 })
            {
                var (pos, neg, rerr) = SplitReferenceTargets(refs, door);
                if (rerr is not null) return ToolAnswer.Refusal(json, rerr);
                if (pos!.Count > 0) refFks = pos.Distinct().ToList();
                if (neg!.Count > 0) refNoneFks = neg.Distinct().ToList();
            }

            var scanPlugins = scopePlusPole ? plugins!.names : (srcName is not null ? new[] { srcName } : plugins?.names);
            // A negated-only unbounded references= is the whole orphan set, and the derived forms consume EVERY
            // match uncapped, so it is refused with the bound named. Read off scanPlugins, so an in-order source=
            // plugin counts as the scope it is.
            if (refNoneFks is not null && refFks is null && !hasTypes && scanPlugins is not { Length: > 0 } && !hasFormids && derivedSelection)
                return ToolAnswer.Refusal(json, $"error: a negated references= with no types=/plugins=/formids= bound is the orphan sweep — every record nothing in the order references — and the '{form}' form compares or merges EVERY match, uncapped. Add types= or plugins= to bound it, or run the sweep as a plain scan with to_file= and re-enter the artifact via formids=[\"@<file>\"].");

            bool definedIn = plugins?.defined_in ?? false;
            // group_by=type names each match's record type, which only a body-bearing scope can supply, pre-checked
            // here in this tool's own levers. IN-ORDER lane only: the off-order scan returned above, where the
            // file's own records ARE the universe. An unbounded references= is body-bearing too, and so is a reach term.
            if (form == "aggregate" && walk is null
                && string.Equals(project!.group_by?.Trim(), "type", StringComparison.OrdinalIgnoreCase)
                && !hasTypes && scanPlugins is not { Length: > 0 } && formidSet is null
                && refFks is null && refNoneFks is null && !HousecarlCore.ReachTerm.AnyIn(where))
                return ToolAnswer.Refusal(json, "error: project.group_by='type' counts each match's record TYPE, which only a " +
                    "body-bearing scope can name — add types=, plugins=, formids=, references=, or an in-order source= plugin. " +
                    "(where= reads bodies too but takes one of those as its own bound; references= brings its own universe " +
                    "off the reverse-reference index; 'winner' and 'defined_in' group without reading a body.)", probeEpoch);
            // Under walk= the scan only SELECTS the seeds; every reading form, the aggregate included, applies to
            // the reached set after the walk lane re-enters.
            var groupBy = form == "aggregate" && walk is null ? project!.group_by!.Trim().ToLowerInvariant() : null;
            // The derived-selection forms consume EVERY match, so the scan itself is uncapped for them and the
            // scan terms are the bound, as the tool description declares.
            int effLimit = wantFile || derivedSelection ? int.MaxValue : counts_only ? 0 : (limit <= 0 ? DefaultLimit : limit);

            var demandsList = new List<HousecarlCore.ArtifactDemand>();
            if (refDemand is not null) demandsList.Add(refDemand);
            if (fidDemand is not null) demandsList.Add(fidDemand);
            var outcome = svc.CrossQuery(types, refFks, null, conflicts_only, scanPlugins, where,
                                         effLimit, definedIn, groupBy, offset, where_source,
                                         demandsList.Count > 0 ? demandsList : null, formidSet, door.CapturedView,
                                         refNoneFks, ct);
            // The probe-to-scan seam is epoch-compared, so the source statement describes the build the rows came from.
            if (probeEpoch is not null && outcome.Error is null && outcome.Epoch is not null && outcome.Epoch != probeEpoch.Epoch)
            {
                var tear = $"the load order changed between resolving the source arm (epoch={probeEpoch.Epoch}) and the scan " +
                           $"(epoch={outcome.Epoch}) — the arm statement would describe a different world. Retry the call.";
                // Rendered in the caller's format, like every other refusal on these paths.
                return ToolAnswer.Refusal(fmt is not Wire.QueryFormat.Text, Wire.RefusalPrefix + tear, outcome.Stamp);
            }
            if (poleNote is not null && outcome.Error is null)
                outcome = outcome with { ScanNote = outcome.ScanNote is null ? poleNote : poleNote + " " + outcome.ScanNote };

            List<KeyValuePair<string, string>> Echo()
            {
                var e = new List<KeyValuePair<string, string>>();
                void Add(string k, string? v) { if (!string.IsNullOrEmpty(v)) e.Add(new(k, v!)); }
                Add("form", form);
                Add("formids", fidEcho ?? (formidSet is not null ? $"{formidSet.Count} inline formid(s)" : null));
                Add("types", types is { Length: > 0 } ? string.Join(", ", types) : null);
                Add("references", refEcho ?? (refs is { Length: > 0 } ? string.Join(", ", refs) : null));
                if (conflicts_only) Add("conflicts_only", "true");
                Add("plugins", scanPlugins is { Length: > 0 } ? (ReferenceEquals(scanPlugins, plugins?.names) ? pluginsEcho : null) ?? string.Join(", ", scanPlugins) : null);
                if (definedIn) Add("defined_in", "true");
                Add("where", where is { Length: > 0 } ? string.Join(" AND ", where) : null);
                Add("where_source", where_source);
                Add("group_by", groupBy);
                Add("fields", projFields is { Count: > 0 } ? string.Join(", ", projFields) : null);
                if (depth > 1) Add("depth", depth.ToString());
                if (winnerFields) Add("fields_source", "winner");
                Add("source", srcName ?? (srcSpec.Kind != RecordReads.PoleKind.Winner ? srcSpec.Label : null));
                if (versusSpec is not null) Add("versus", versusSpec.Label);
                Add("window", cmpWindowNote);   // a ceiling spill of a windowed comparison holds the window, and says so
                return e;
            }

            // What the scan owes belongs to the response whatever consumes the scan: the two CrossQuery renderers
            // read it off the outcome, and every form below carries it from here. bodyLaneForm is read by both this
            // gate and the lane below, so the two cannot drift.
            bool bodyLaneForm = form == "everything" || form == "rows"
                             || (form == "fields" && foldPlan is not null && !dense)
                             || (form is "fields" or "summary" && (scopePlusPole || srcSpec.ReplaysOverlay));
            if (outcome.Error is null && outcome.Groups is null
                && (walk is not null || comparisonForm || form == "info_order" || (bodyLaneForm && !counts_only)))
            {
                OweNotes(outcome);
            }

            // ---- walk= on a scan: the scan's matches are the seeds and the walk lane takes it from there,
            //      rendering the chain or reading the reached set, seam-checked throughout. ----
            if (walk is not null && outcome.Error is null && outcome.Groups is null)
            {
                var seedKeys = outcome.Keys.Select(k => k.ToString()).ToArray();
                envelope.Add(new("total", outcome.Total));
                headerLine += $"\n{outcome.Total} match(es) selected by the scan as walk seeds";
                expectEpoch = outcome.Epoch;
                return WalkLane(seedKeys, null, null);
            }

            // ---- the render's own bound, checked before any body is read and BELOW the walk lane, which measures
            // its own reached count instead; the named-fields and 'everything' lanes are measured separately. ----
            if ((bodyFields || form == "everything" || (bodyLaneForm && form == "summary")) && !counts_only
                && outcome.Error is null && outcome.Groups is null
                && RenderBudget.Refuse(svc.Bounds, outcome.Keys.Count, form == "everything") is { } tooBig)
                return ToolAnswer.Refusal(json, tooBig, outcome.Stamp);

            // ---- delta / tree on a scan: the scan selects the records, the engine batches compare them, and the
            //      two captures' seam is epoch-compared.
            if (comparisonForm && outcome.Error is null && outcome.Groups is null)
            {
                envelope.Add(new("total", outcome.Total));
                headerLine += $"\n{outcome.Total} match(es) selected by the scan";
                var cmpKeys = ComparisonWindow(outcome.Keys, outcome.Total);
                if (ComparisonCost(cmpKeys.Count, ComparisonLever()) is { } cmpTooBig)
                    return ToolAnswer.Refusal(json, cmpTooBig, outcome.Stamp);
                if (form == "delta")
                {
                    var rows = svc.DeltaBatch(cmpKeys, srcSpec, versusSpec!, projFields, null,
                                              out var sArm, out var rArm, out var covers, out var refusal, out var depoch,
                                              meter: Meter(ComparisonLever()));
                    if (refusal is not null)
                        return ToolAnswer.Refusal(json, Wire.RefusalPrefix + refusal, depoch, epochLine: true);
                    if (outcome.Epoch is not null && depoch is not null && depoch.Epoch != outcome.Epoch)
                    {
                        var tear = $"the load order changed between the scan (epoch={outcome.Epoch}) and the comparison " +
                                   $"(epoch={depoch.Epoch}) — the two halves would mix builds. Retry the call.";
                        return ToolAnswer.Refusal(json, Wire.RefusalPrefix + tear, depoch);
                    }
                    return DeltaResponse(rows, sArm, rArm, covers, depoch, Echo());
                }
                else
                {
                    var rows = svc.TreeBatch(cmpKeys, versusSpec!, projFields, null,
                                             out var rArm, out var covers, out var refusal, out var tepoch,
                                             meter: Meter(ComparisonLever()));
                    if (refusal is not null)
                        return ToolAnswer.Refusal(json, Wire.RefusalPrefix + refusal, tepoch, epochLine: true);
                    if (outcome.Epoch is not null && tepoch is not null && tepoch.Epoch != outcome.Epoch)
                    {
                        var tear = $"the load order changed between the scan (epoch={outcome.Epoch}) and the comparison " +
                                   $"(epoch={tepoch.Epoch}) — the two halves would mix builds. Retry the call.";
                        return ToolAnswer.Refusal(json, Wire.RefusalPrefix + tear, tepoch);
                    }
                    return TreeResponse(rows, rArm, covers, tepoch, Echo());
                }
            }

            // ---- info_order on a scan: the scan selects the topics and the merge engine renders, with the seam
            //      epoch-compared like every two-capture form. ----
            if (form == "info_order" && outcome.Error is null && outcome.Groups is null)
            {
                var ioKeys = outcome.Keys.Select(k => k.ToString()).ToList();
                envelope.Add(new("total", outcome.Total));
                headerLine += $"\n{outcome.Total} match(es) selected by the scan";
                // The scan selects out of the ACTIVE order's index, which the folded file is not in, so a topic only
                // that file defines is reached by naming it in formids= — said here rather than left to be found.
                if (ioFoldFacts is not null)
                {
                    envelope.Add(new("fold_selection", $"the scan selected these topics from the ACTIVE order; a topic only '{ioFoldFacts.Label}' defines is not among them — name it in formids= to read its merge."));
                    headerLine += $"\n(the scan selects from the ACTIVE order; a topic only '{ioFoldFacts.Label}' defines is reached by naming it in formids=)";
                }
                var ioRows = svc.InfoOrderBatch(ioKeys, null, out var ioRefusal, out var ioEpoch, ioFold, ioFoldFacts, ct);
                if (ioRefusal is not null)
                    return ToolAnswer.Refusal(json, Wire.RefusalPrefix + ioRefusal, ioEpoch, epochLine: true);
                if (FoldSeam(ioEpoch) is { } ioScanTear) return ToolAnswer.Refusal(json, ioScanTear, ioEpoch);
                if (outcome.Epoch is not null && ioEpoch is not null && ioEpoch.Epoch != outcome.Epoch)
                {
                    var tear = $"the load order changed between the scan (epoch={outcome.Epoch}) and the merge " +
                               $"(epoch={ioEpoch?.Epoch}) — the two halves would mix builds. Retry the call.";
                    return ToolAnswer.Refusal(json, Wire.RefusalPrefix + tear, ioEpoch);
                }
                // The scan's echo labels a named pole as a read source, which a fold is not, so the fold's
                // statement replaces it in the artifact manifest.
                var ioEcho = Echo();
                if (ioFoldFacts is not null)
                {
                    ioEcho.RemoveAll(kv => kv.Key == "source");
                    FoldEcho(ioEcho);
                }
                return InfoOrderResponse(ioRows, ioEpoch, ioEcho);
            }

            // ---- form=everything on a scan: selection here, bodies via the batch lane, window-bounded, while
            // counts_only skips the body lane for the scan render's census below. The rows form always takes this
            // lane, its fold being over a body read, as does a quantified fields path except under dense. ----
            if (bodyLaneForm && !counts_only && outcome.Error is null && outcome.Groups is null)
            {
                var keys = outcome.Keys.Select(k => k.ToString()).ToList();
                IReadOnlyList<ReadOutcome> bodies;
                // Clocked like the scan render, since the bound is one number over both lanes.
                var bodyClock = System.Diagnostics.Stopwatch.StartNew();
                bool summaryRows = form == "summary";
                var bodyRead = summaryRows ? RecordReads.HeaderRead : bodyFields ? readPaths : null;
                if (keys.Count == 0)
                    bodies = Array.Empty<ReadOutcome>();   // an empty window reads nothing, so it opens no replay
                else if (srcSpec.ReplaysOverlay)
                {
                    // Only the window is replayed, through one replay context for the call.
                    bodies = svc.OverlayPostBatch(keys, bodyRead, depth, resolveNames, null, out var oref, out var orefEpoch, out _,
                                                  containerHint, readDepths, ct,
                                                  draft: srcSpec.Draft, overlayWarnings: overlayWarnings, summary: summaryRows, lineBudget: lineBudget);
                    if (oref is not null)
                        return ToolAnswer.Refusal(json, Wire.RefusalPrefix + oref, orefEpoch, epochLine: true);
                    OverlayPostNotes();
                }
                else if (srcName is not null)
                {
                    bodies = svc.ResolveBatchFromPole(keys, srcName, srcMod, bodyRead, depth, resolveNames, null,
                                                      out _, out var bref, out var brefEpoch, containerHint, readDepths,
                                                      ct, countFields, summary: summaryRows, lineBudget: lineBudget);
                    // A refusal is judged on the named cause, never on row count: a zero-match scan is honest.
                    if (bref is not null)
                        return ToolAnswer.Refusal(json, Wire.RefusalPrefix + bref, brefEpoch, epochLine: true);
                }
                else
                {
                    // The scan's per-match source decides whose body `everything` dumps, the rule the fields form
                    // renders by: keys group by matched source and each group reads off its own plugin, with
                    // fields_source="winner" retargeting display to the winner.
                    var srcs = outcome.Sources;
                    if (winnerFields || srcs is null || srcs.Take(keys.Count).All(s => s is null))
                        bodies = svc.ResolveBatch(keys, bodyRead, false, depth, resolveNames, null, null, out _, out _, containerHint, readDepths, ct, countFields, lineBudget: lineBudget);
                    else
                    {
                        var byIndex = new ReadOutcome[keys.Count];
                        var bySource = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
                        var winnerIdx = new List<int>();
                        for (int i = 0; i < keys.Count; i++)
                        {
                            var s = i < srcs.Count ? srcs[i] : null;
                            if (s is null) { winnerIdx.Add(i); continue; }
                            if (!bySource.TryGetValue(s, out var l)) bySource[s] = l = new List<int>();
                            l.Add(i);
                        }
                        if (winnerIdx.Count > 0)
                        {
                            var res = svc.ResolveBatch(winnerIdx.Select(i => keys[i]).ToList(), bodyRead, false, depth, resolveNames, null, null, out _, out _, containerHint, readDepths, ct, countFields, lineBudget: lineBudget);
                            for (int i = 0; i < winnerIdx.Count; i++) byIndex[winnerIdx[i]] = res[i];
                        }
                        foreach (var kv in bySource)
                        {
                            var res = svc.ResolveBatch(kv.Value.Select(i => keys[i]).ToList(), bodyRead, false, depth, resolveNames, kv.Key, null, out _, out _, containerHint, readDepths, ct, countFields, lineBudget: lineBudget);
                            for (int i = 0; i < kv.Value.Count; i++) byIndex[kv.Value[i]] = res[i];
                        }
                        bodies = byIndex;
                    }
                    bodies = bodies.Select((o, i) => outcome.Named(i, o)).ToList();   // each row named by the copy where= judged
                }
                bodyClock.Stop();
                var unfoldedBodies = bodies;   // dense folds as it writes each row
                bodies = FoldRows(bodies);
                // Rows the pole does not touch come back as per-item refusals naming the touchers, counted explicitly.
                if (scopePlusPole)
                {
                    int notTouched = bodies.Count(o => o.Error is not null && (o.Error.Contains("does not touch") || o.Error.Contains("does not define or override")));
                    if (notTouched > 0)
                    {
                        envelope.Add(new("not_touched", notTouched));
                        headerLine += $"\nnot_touched={notTouched} — scoped match(es) the source pole has no version of (each row names its actual touchers)";
                    }
                }
                // The selection and every body read must agree on one build, since grouped reads capture per batch;
                // an empty selection has no body epochs and renders as an honest 0-row batch.
                var bodyEpochs = bodies.Where(o => o.Stamp is not null).Select(o => o.Stamp!).Distinct().ToList();
                if (outcome.Epoch is not null && bodyEpochs.Any(e => e.Epoch != outcome.Epoch))
                {
                    var tear = $"the load order changed between the scan (epoch={outcome.Epoch}) and the body read " +
                               $"(epoch={string.Join(", ", bodyEpochs.Where(e => e.Epoch != outcome.Epoch).Select(e => e.Epoch))}) — the two halves would mix builds. Retry the call.";
                    return ToolAnswer.Refusal(json, Wire.RefusalPrefix + tear, outcome.Stamp);
                }
                var bodyEpoch = bodyEpochs.FirstOrDefault() ?? outcome.Stamp;
                envelope.Add(new("total", outcome.Total));
                headerLine += $"\n{outcome.Total} match(es); bodies for the {keys.Count}-row window below";
                // Selected by a scan, not a formids list, so the batch notice's selection clause names limit=.
                var evLevers = formLevers.OnScanSelection();
                // Selected by the scan, so they carry its multi-target references= un-merge too, one row per key in
                // key order, which is what makes the list parallel to the bodies.
                var evMatches = outcome.MatchedTargets;
                string RenderEv(SpillState? sp, out bool trunc) => dense
                    ? JsonWire.RenderBatchDense(unfoldedBodies, readPaths, foldPlan, max_chars, sp, out trunc, Env(sp), (bodies.Count, bodyClock.ElapsedMilliseconds), evMatches)
                    : summaryRows
                    ? RenderRecordsSummary(bodies, json, Head(sp), Env(sp), max_chars, sp, (bodies.Count, bodyClock.ElapsedMilliseconds), out trunc, evLevers, evMatches)
                    : json
                    ? JsonWire.RenderBatch(bodies, max_chars, sp, out trunc, Env(sp), evLevers, (bodies.Count, bodyClock.ElapsedMilliseconds), evMatches)
                    : Wire.RenderBatch(bodies, max_chars, sp, out trunc, evLevers, (bodies.Count, bodyClock.ElapsedMilliseconds), Head(sp), evMatches);
                SpillState? evSpill = null;
                if (wantFile)
                {
                    var (s, aerr) = Artifacts.WriteBatch(bodies, ArtifactTarget.Named(toFile!), "to_file", Echo(), evLevers, matches: evMatches, summary: summaryRows, scan: outcome);
                    if (aerr is not null) return ToolAnswer.Refusal(json, Wire.RefusalPrefix + aerr, bodyEpoch);
                    evSpill = SpillState.Spilled(s!, manifestOnly: true);
                }
                var evRendered = RenderEv(evSpill, out var evTrunc);
                if (evSpill is null && evTrunc)
                {
                    using var reservation = ResultsStore.Reserve(svc.ResultsDir, ToolNames.Records, bodyEpoch?.Epoch ?? "none");
                    var (s, aerr) = Artifacts.WriteBatch(bodies, reservation, "ceiling", Echo(), evLevers, matches: evMatches, summary: summaryRows, scan: outcome);
                    evRendered = RenderEv(aerr is null ? SpillState.Spilled(s!, manifestOnly: false) : SpillState.WriteFailed(aerr), out _);
                }
                return ToolAnswer.Served(evRendered);
            }

            // ---- summary / fields / aggregate: the scan renders, envelope-stamped. ----
            // Summary rows the scan left unfilled are filled once here, for the render and the spill alike.
            if (outcome.Prefilled is null && outcome.Error is null && outcome.Groups is null
                && !(projFields is { Count: > 0 } && readPaths is { Count: > 0 })
                && svc.FillSummaries(outcome, ct) is { } fill)
                outcome = outcome with { Prefilled = fill };
            outcome = WithPlanNotes(outcome);
            SpillState? spill = null;
            if (wantFile && outcome.Error is null)
            {
                var (s, aerr) = Artifacts.WriteCrossQuery(svc, outcome, readPaths, resolveNames, winnerFields, depth, ArtifactTarget.Named(toFile!), "to_file", Echo(), LeverNames.Records, fold: foldPlan, ct: ct, lineBudget: lineBudget);
                if (aerr is not null)
                    return ToolAnswer.Refusal(fmt is not Wire.QueryFormat.Text, Wire.RefusalPrefix + aerr, outcome.Stamp);
                spill = SpillState.Spilled(s!, manifestOnly: true);
            }
            // "drop project=" is only actionable on detail rows; a summary-form scan has no project= to drop.
            var qLevers = projFields is { Count: > 0 } ? LeverNames.Records : LeverNames.Records.WithNothingToDrop();
            string Render(SpillState? sp, out bool trunc) => fmt switch
            {
                Wire.QueryFormat.Dense => JsonWire.RenderCrossQueryDense(svc, outcome, readPaths, max_chars, resolveNames, winnerFields, sp, out trunc, envelope, qLevers, foldPlan, ct),
                Wire.QueryFormat.Json => JsonWire.RenderCrossQuery(svc, outcome, projFields, max_chars, resolveNames, winnerFields, depth, sp, out trunc, envelope, qLevers, ct, TableRowLimit(limit)),
                _ => Wire.RenderCrossQuery(svc, outcome, projFields, max_chars, resolveNames, winnerFields, depth, sp, out trunc, qLevers, ct, headerLine, TableRowLimit(limit)),
            };
            var rendered = Render(spill, out var truncated);
            if (spill is null && truncated && outcome.Error is null)
            {
                // Disposing the reservation deletes the file it owns unless the write landed, so a cancel inside
                // the write leaves nothing.
                using var reservation = ResultsStore.Reserve(svc.ResultsDir, ToolNames.Records, outcome.Epoch ?? "none");
                var (s, aerr) = Artifacts.WriteCrossQuery(svc, outcome, readPaths, resolveNames, winnerFields, depth, reservation, "ceiling", Echo(), LeverNames.Records, fold: foldPlan, ct: ct);
                rendered = Render(aerr is null ? SpillState.Spilled(s!, manifestOnly: false) : SpillState.WriteFailed(aerr), out _);
            }
            return ToolAnswer.Outcome(outcome.Error is null, rendered);
        }

        // ================================================================================================
        //  OFF-ORDER scan: the file's own records are the universe.
        // ================================================================================================
        ToolAnswer OffOrderScan(RecordReads.PoleInfo pole, ScanCall overlayRoute)
        {
            // The file is the SELECTION statement, stated for every form except delta, whose pipeline names the
            // same file as its subject.
            if (form != "delta") Arm($"{pole.Plugin} — {pole.Where}");
            envelope.Add(new("epoch_covers_source", false));
            headerLine += "\n(the off-order file's content is OUTSIDE the epoch fingerprint — an edit to it changes answers without changing the epoch)";
            if (conflicts_only)
                return ToolAnswer.Refusal(json, "error: conflicts_only= has no meaning on an out-of-load-order file — it is not in the conflict frame. Drop it, or read the winner (source=\"winner\").", pole.Stamp);
            if (form == "info_order")
                return ToolAnswer.Refusal(json, "error: the info_order form merges the ACTIVE order's touching plugins — an out-of-load-order file is not in that frame. Read the winner's merge (drop source=), or enumerate the file's DIAL records with form='summary'.", pole.Stamp);
            if (walk is not null)
                return ToolAnswer.Refusal(json, "error: the walk expands the ACTIVE order's winner link graph — an out-of-load-order file's records are not in that graph. Enumerate the file with form='summary', then walk specific records via formids= (dropping source=).", pole.Stamp);
            if (where_source is not null)
            {
                // Full-vocabulary validation, mirroring the in-order engine, so an unknown spelling refuses by name.
                var ws = where_source.Trim().ToLowerInvariant();
                if (ws == "winner")
                    return ToolAnswer.Refusal(json, "error: where_source=winner matches on the live load-order winner — but this scan streams an out-of-load-order FILE's bodies, many of which have no winner. Match the winner by scanning the winner (drop source=), or drop where_source=.", pole.Stamp);
                if (ws is not ("scoped" or "scanned"))
                    return ToolAnswer.Refusal(json, $"error: where_source='{where_source}' is not a known source — over an out-of-load-order file the match reads the FILE's own bodies ('scoped', the default); drop where_source=, or use 'winner' on an in-order scan.", pole.Stamp);
            }
            // After the file's own refusals, so the route's plain scan on this source= is one that runs.
            if (versusSpec?.Kind == RecordReads.PoleKind.Overlay)
                return ToolAnswer.Refusal(json, OverlayComparisonRefusal(versusSpec, overlayRoute), pole.Stamp);

            // The off-order lane runs the in-order filter grammar over the file's own records, with provenance
            // terms still bound to the active view the response declares.
            HousecarlCore.ArtifactDemand? refDemand = null; string? refEcho = null;
            var refs = references;
            if (refs is { Length: > 0 })
            {
                var (toks, demand, echoSrc2, _) = referencesIn;
                refs = toks!; refDemand = demand; refEcho = echoSrc2;
            }
            IReadOnlyList<FormKey>? refFks = null, refNoneFks = null;
            if (refs is { Length: > 0 })
            {
                var (pos, neg, rerr) = SplitReferenceTargets(refs, door);
                if (rerr is not null) return ToolAnswer.Refusal(json, rerr);
                if (pos!.Count > 0) refFks = pos.Distinct().ToList();
                if (neg!.Count > 0) refNoneFks = neg.Distinct().ToList();
            }
            HousecarlCore.ArtifactDemand? fidDemand = null; string? fidEcho = null;
            IReadOnlyList<FormKey>? formidSet = null;
            if (formids is { Length: > 0 })
            {
                var (ftoks, fdemand, fecho, _) = Fids();
                fidDemand = fdemand; fidEcho = fecho;
                var fkList = new List<FormKey>();
                foreach (var t in ftoks!)
                {
                    if (string.IsNullOrWhiteSpace(t)) continue;
                    try { fkList.Add(door.Parse(t)); }
                    catch (Exception ex) { return ToolAnswer.Refusal(json, $"error: bad formids entry '{t}': {ex.Message}. Expected 'XXXXXX:Plugin.esp'."); }
                }
                if (fkList.Count == 0) return ToolAnswer.Refusal(json, "error: formids= expanded to an empty list — nothing to intersect the scan with.");
                formidSet = fkList;
            }
            var offGroupBy = form == "aggregate" ? project!.group_by!.Trim().ToLowerInvariant() : null;
            bool offDerived = comparisonForm;
            int offLimit = wantFile || offDerived ? int.MaxValue : counts_only ? 0 : (limit <= 0 ? DefaultLimit : limit);
            var offDemands = new List<HousecarlCore.ArtifactDemand>();
            if (refDemand is not null) offDemands.Add(refDemand);
            if (fidDemand is not null) offDemands.Add(fidDemand);

            var outcome = svc.OffOrderQuery(pole, types, refFks, null, plugins?.names,
                                            plugins?.defined_in ?? false, where, offLimit, offGroupBy, offset,
                                            formidSet, offDemands.Count > 0 ? offDemands : null, door.CapturedView,
                                            refNoneFks, ct);

            List<KeyValuePair<string, string>> Echo()
            {
                var e = new List<KeyValuePair<string, string>>();
                void Add(string k, string? v) { if (!string.IsNullOrEmpty(v)) e.Add(new(k, v!)); }
                Add("form", form);
                Add("source", $"{pole.Plugin} (out-of-load-order)");
                Add("formids", fidEcho ?? (formidSet is not null ? $"{formidSet.Count} inline formid(s)" : null));
                Add("types", types is { Length: > 0 } ? string.Join(", ", types) : null);
                Add("references", refEcho ?? (refs is { Length: > 0 } ? string.Join(", ", refs) : null));
                Add("plugins", plugins?.names is { Length: > 0 } ? pluginsEcho ?? string.Join(", ", plugins.names) : null);
                if (plugins?.defined_in ?? false) Add("defined_in", "true");
                Add("where", where is { Length: > 0 } ? string.Join(" AND ", where) : null);
                Add("where_source", where_source);
                Add("group_by", offGroupBy);
                if (versusSpec is not null) Add("versus", versusSpec.Label);
                Add("window", cmpWindowNote);   // a ceiling spill of a windowed comparison holds the window, and says so
                return e;
            }

            // The file scan's owed notes ride every form that consumes it, as on the in-order lane; offBodyLane is
            // read by both this gate and the lane below, so the two cannot drift.
            bool offBodyLane = form is ("fields" or "rows" or "everything") && !counts_only;
            if (outcome.Error is null && outcome.Groups is null && (comparisonForm || offBodyLane))
                OweNotes(outcome);

            // Comparisons over the file's matches: the file IS the subject pole (its version of each match).
            if (comparisonForm && outcome.Error is null && outcome.Groups is null)
            {
                envelope.Add(new("total", outcome.Total));
                headerLine += $"\n{outcome.Total} match(es) selected from the file";
                var cmpKeys = ComparisonWindow(outcome.Keys, outcome.Total);
                if (ComparisonCost(cmpKeys.Count, ComparisonLever()) is { } offCmpTooBig)
                    return ToolAnswer.Refusal(json, offCmpTooBig, outcome.Stamp);
                if (form == "delta")
                {
                    var rows = svc.DeltaBatch(cmpKeys, srcSpec, versusSpec!, projFields, null,
                                              out var sArm, out var rArm, out var covers, out var refusal, out var depoch,
                                              meter: Meter(ComparisonLever()));
                    if (refusal is not null)
                        return ToolAnswer.Refusal(json, Wire.RefusalPrefix + refusal, depoch, epochLine: true);
                    // The file selection's build and the comparison's must agree, as on the in-order seam.
                    if (outcome.Epoch is not null && depoch is not null && depoch.Epoch != outcome.Epoch)
                    {
                        var tear = $"the load order changed between the file scan (epoch={outcome.Epoch}) and the comparison " +
                                   $"(epoch={depoch.Epoch}) — the two halves would mix builds. Retry the call.";
                        return ToolAnswer.Refusal(json, Wire.RefusalPrefix + tear, depoch);
                    }
                    return DeltaResponse(rows, sArm, rArm, covers, depoch, Echo());
                }
                else
                {
                    var rows = svc.TreeBatch(cmpKeys, versusSpec!, projFields, null,
                                             out var rArm, out var covers, out var refusal, out var tepoch,
                                             meter: Meter(ComparisonLever()));
                    if (refusal is not null)
                        return ToolAnswer.Refusal(json, Wire.RefusalPrefix + refusal, tepoch, epochLine: true);
                    if (outcome.Epoch is not null && tepoch is not null && tepoch.Epoch != outcome.Epoch)
                    {
                        var tear = $"the load order changed between the file scan (epoch={outcome.Epoch}) and the comparison " +
                                   $"(epoch={tepoch.Epoch}) — the two halves would mix builds. Retry the call.";
                        return ToolAnswer.Refusal(json, Wire.RefusalPrefix + tear, tepoch);
                    }
                    return TreeResponse(rows, rArm, covers, tepoch, Echo());
                }
            }

            // fields/everything over the file's matches: bodies via the one-pole batch (it reads the FILE).
            if (offBodyLane && outcome.Error is null && outcome.Groups is null)
            {
                var keys = outcome.Keys.Select(k => k.ToString()).ToList();
                // The render bound is on the row cost, not on where the row came from, so it refuses on the same
                // numbers before reading a body.
                if (RenderBudget.Refuse(svc.Bounds, keys.Count, form == "everything") is { } offTooBig)
                    return ToolAnswer.Refusal(json, offTooBig, outcome.Stamp);
                // And clocked the same way, so the bound's estimate is checkable on this lane too.
                var offClock = System.Diagnostics.Stopwatch.StartNew();
                var bodies = svc.ResolveBatchFromPole(keys, pole.Plugin, srcMod, bodyFields ? readPaths : null,
                                                      depth, resolveNames, null, out _, out var bref, out var brefEpoch,
                                                      containerHint, readDepths, ct, countFields: countFields, lineBudget: lineBudget);
                offClock.Stop();
                var unfoldedOff = bodies;   // dense folds as it writes each row
                bodies = FoldRows(bodies);
                if (bref is not null)
                    return ToolAnswer.Refusal(json, Wire.RefusalPrefix + bref, brefEpoch, epochLine: true);
                // The selection's build and the body reads' must agree, as on the in-order body seam: the bodies
                // re-open the file, but the selection was made on the view.
                var offBodyEpochs = bodies.Where(o => o.Epoch is not null).Select(o => o.Epoch!).Distinct().ToList();
                if (outcome.Epoch is not null && offBodyEpochs.Any(e => e != outcome.Epoch))
                {
                    var tear = $"the load order changed between the file scan (epoch={outcome.Epoch}) and the body read " +
                               $"(epoch={string.Join(", ", offBodyEpochs.Where(e => e != outcome.Epoch))}) — the two halves would mix builds. Retry the call.";
                    return ToolAnswer.Refusal(json, Wire.RefusalPrefix + tear, outcome.Stamp);
                }
                envelope.Add(new("total", outcome.Total));
                headerLine += $"\n{outcome.Total} match(es); bodies for the {keys.Count}-row window below";
                // Selected by the off-order file scan, so the remedy vocabulary matches the body lane above.
                var offLevers = formLevers.OnScanSelection();
                // Same rule as the in-order body lane: the file scan's rows carry its references= un-merge too.
                var offMatches = outcome.MatchedTargets;
                string RenderOff(SpillState? sp, out bool trunc) => dense
                    ? JsonWire.RenderBatchDense(unfoldedOff, readPaths, foldPlan, max_chars, sp, out trunc, Env(sp), (bodies.Count, offClock.ElapsedMilliseconds), offMatches)
                    : json
                    ? JsonWire.RenderBatch(bodies, max_chars, sp, out trunc, Env(sp), offLevers, (bodies.Count, offClock.ElapsedMilliseconds), offMatches)
                    : Wire.RenderBatch(bodies, max_chars, sp, out trunc, offLevers, (bodies.Count, offClock.ElapsedMilliseconds), Head(sp), offMatches);
                SpillState? offSpill = null;
                var offEpoch = bodies.FirstOrDefault(o => o.Stamp is not null)?.Stamp ?? outcome.Stamp;
                if (wantFile)
                {
                    var (sp, aerr) = Artifacts.WriteBatch(bodies, ArtifactTarget.Named(toFile!), "to_file", Echo(), offLevers, matches: offMatches, scan: outcome);
                    if (aerr is not null) return ToolAnswer.Refusal(json, Wire.RefusalPrefix + aerr, offEpoch);
                    offSpill = SpillState.Spilled(sp!, manifestOnly: true);
                }
                var offRendered = RenderOff(offSpill, out var offTrunc);
                if (offSpill is null && offTrunc)
                {
                    using var reservation = ResultsStore.Reserve(svc.ResultsDir, ToolNames.Records, offEpoch?.Epoch ?? "none");
                    var (sp, aerr) = Artifacts.WriteBatch(bodies, reservation, "ceiling", Echo(), offLevers, matches: offMatches, scan: outcome);
                    offRendered = RenderOff(aerr is null ? SpillState.Spilled(sp!, manifestOnly: false) : SpillState.WriteFailed(aerr), out _);
                }
                return ToolAnswer.Served(offRendered);
            }

            // summary / aggregate: the shared scan renders, prefilled rows carrying the file's identities and
            // winner context where a record also lives in the order.
            SpillState? spill = null;
            if (wantFile && outcome.Error is null)
            {
                var (sp, aerr) = Artifacts.WriteCrossQuery(svc, outcome, null, false, false, 1, ArtifactTarget.Named(toFile!), "to_file", Echo(), LeverNames.Records);
                if (aerr is not null)
                    return ToolAnswer.Refusal(fmt is not Wire.QueryFormat.Text, Wire.RefusalPrefix + aerr, outcome.Stamp);
                spill = SpillState.Spilled(sp!, manifestOnly: true);
            }
            // The off-order scan passes no field paths, so it never has a project= to drop.
            var offQLevers = LeverNames.Records.WithNothingToDrop();
            string Render(SpillState? sp, out bool trunc) => fmt switch
            {
                Wire.QueryFormat.Dense => JsonWire.RenderCrossQueryDense(svc, outcome, readPaths, max_chars, false, false, sp, out trunc, envelope, offQLevers, foldPlan, ct),
                Wire.QueryFormat.Json => JsonWire.RenderCrossQuery(svc, outcome, null, max_chars, false, false, 1, sp, out trunc, envelope, offQLevers, rowLimit: TableRowLimit(limit)),
                _ => Wire.RenderCrossQuery(svc, outcome, null, max_chars, false, false, 1, sp, out trunc, offQLevers, header: headerLine, rowLimit: TableRowLimit(limit)),
            };
            var rendered = Render(spill, out var truncated);
            if (spill is null && truncated && outcome.Error is null)
            {
                using var reservation = ResultsStore.Reserve(svc.ResultsDir, ToolNames.Records, outcome.Epoch ?? "none");
                var (sp, aerr) = Artifacts.WriteCrossQuery(svc, outcome, null, false, false, 1, reservation, "ceiling", Echo(), LeverNames.Records);
                rendered = Render(aerr is null ? SpillState.Spilled(sp!, manifestOnly: false) : SpillState.WriteFailed(aerr), out _);
            }
            return ToolAnswer.Outcome(outcome.Error is null, rendered);
        }
        }
    }, ct);

    /// <summary>What the overlay refusals on a scan read off the call to name its list-lane route.</summary>
    readonly record struct ScanCall(string Form, string[] Terms, bool HasFormids, bool NamedSource, bool WhereSource);

    /// <summary>The one refusal left for an overlay pole on a scan: what replays only the limit= window cannot serve,
    /// and the list-lane route that serves the same call.</summary>
    static string OverlayScanRefusal(string what, ScanCall call)
    {
        // formids= beside the terms intersects them, so the plain scan carries it; where_source= rides with where=.
        string[] named = [.. (call.HasFormids ? new[] { "formids=" } : []), .. call.Terms, .. (call.WhereSource ? new[] { "where_source=" } : [])];
        var terms = named.Length == 1 ? named[0] : string.Join(", ", named[..^1]) + " and " + named[^1];
        var tree = call.Form == "tree" ? ", with the overlay on versus= and no source= (a tree has no subject)" : "";
        // A named source= stays on the plain scan: an off-order file is that scan's universe.
        var route = $"run a plain scan of {terms}{(call.NamedSource ? " on the same source=" : "")} with to_file=, " +
                    $"then re-run this call with formids=[\"@<file>\"] in place of {terms}{tree}";
        return $"error: an overlay pole on a scan replays the SkyPatcher layer over the limit= window of a reading form, and {what}. " +
               $"The list lane serves it: {route}; or read the whole layer via {ToolNames.Layer}.";
    }

    /// <summary>A comparison form over a scan takes no overlay pole; the pre state's sentence says what it is instead.</summary>
    static string OverlayComparisonRefusal(RecordReads.PoleSpec overlay, ScanCall call) => overlay.ReplaysOverlay
        ? OverlayScanRefusal($"a '{call.Form}' over a scan compares every match", call)
        : $"error: a '{call.Form}' over a scan takes no overlay pole, and overlay state \"pre\" is the plain load-order winner — pass \"winner\" for the same pole, or name the records via formids= to compare the overlay's states.";

    /// <summary>Null when format='dense' can carry this call's answer on any lane, else the refusal naming what to use instead.</summary>
    static string? DenseRefusal(string form, RecordsProject? project, FoldPlan? fold, bool walk)
    {
        const string Head = "error: format='dense' renders positional columnar cells 1:1 with requested field paths, and ";
        if (walk)
            return Head + "a walk's outputs (chains; reached-set reads) have no fixed column set — use format='text' or 'json'.";
        // dense lays ONE row per element, and two different lists share no element to lay a row on.
        if (fold?.SetRoots is { Count: > 1 } roots)
            return $"error: format='dense' lays one row per element, and '{roots[0]}' and '{roots[1]}' are different lists — one row cannot be an element of both. Quantify one of them and read the other as an ordinary path, or make one call per list.";
        return form switch
        {
            "everything" => Head + "the 'everything' form has no fixed column set — use format='text' or 'json', or name the paths via form='fields'.",
            "rows" => Head + $"the 'rows' form folds a list's elements into one variable-length line each — use form='fields' with '{ListPath(project!.fields![0])}[*]' for one dense row per element, or format='text' or 'json'.",
            "aggregate" => "error: format='dense' is the per-row columnar transport, and the 'aggregate' form is a count table — its json render IS the compact form; use format='json'.",
            "delta" or "tree" => Head + $"the '{form}' form's rows are variable-length delta lists with no fixed column set — use format='text' or 'json'.",
            "info_order" => Head + "the 'info_order' form is an ordered sequence render with no fixed column set — use format='text' or 'json'.",
            _ when project?.depth is { } d && d > 1 && fold?.Folds.FirstOrDefault(f => f is { Fold: PathFold.Set }) is { } setAt =>
                $"error: format='dense' renders positional columnar cells 1:1 with the requested {LeverNames.Records.Fields} paths, and project.depth={d} emits extra sub-paths that have no column — '{setAt.Requested}' already reads one dense row per element, so drop project.depth, or use format='text' or 'json' for depth expansion.",
            _ when project?.depth is { } d && d > 1 =>
                $"error: format='dense' renders positional columnar cells 1:1 with the requested {LeverNames.Records.Fields} paths, and project.depth={d} emits extra sub-paths that have no column — quantify a list path ('Effects[*].Data.Magnitude') for one dense row per element, drop project.depth for the dense summary cells, or use format='text' or 'json'.",
            _ => null,
        };
    }

    /// <summary>The list a rows-form path names, with any trailing index or quantifier dropped: <c>Effects[0]</c> is <c>Effects</c>.</summary>
    static string ListPath(string path)
    {
        var p = path.Trim();
        while (p.EndsWith(']') && p.LastIndexOf('[') is var at && at > 0) p = p[..at].TrimEnd();
        return p;
    }

    /// <summary>Recognize the one off-order-lane where-clause: <c>editorid contains &lt;text&gt;</c>.</summary>
    static bool TryEditorIdContains(string clause, out string? text)
    {
        text = null;
        var c = clause.Trim();
        const string prefix = "editorid contains ";
        if (!c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var t = c.Substring(prefix.Length).Trim();
        if (t.Length == 0) return false;
        text = t;
        return true;
    }

    static KeyValuePair<string, int> KvI(string k, int v) => new(k, v);

    /// <summary>Parse a pole expression from its wire spelling, returning the named refusal or null; <paramref name="subjectRole"/> marks source=, which previous_provider is measured FROM and so cannot be.</summary>
    static string? ParsePole(JsonElement? el, string param, bool subjectRole, out RecordReads.PoleSpec? spec)
    {
        spec = null;
        if (el is not { } e || e.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (e.ValueKind == JsonValueKind.String)
        {
            var s = e.GetString()!.Trim();
            if (s.Length == 0 || s.Equals("winner", StringComparison.OrdinalIgnoreCase))
            { spec = RecordReads.PoleSpec.Winner; return null; }
            if (s.Equals("previous_provider", StringComparison.OrdinalIgnoreCase))
            {
                if (subjectRole)
                    return "error: source= is the SUBJECT of the call, and 'previous_provider' is measured FROM the subject " +
                           "(it is the plugin immediately below whatever source= names, §4.3) — so it cannot BE the subject. " +
                           "Name the subject via source= and pass versus=\"previous_provider\".";
                spec = new RecordReads.PoleSpec(RecordReads.PoleKind.PreviousProvider);
                return null;
            }
            spec = new RecordReads.PoleSpec(RecordReads.PoleKind.Named, s);
            return null;
        }
        if (e.ValueKind == JsonValueKind.Object)
        {
            if (e.TryGetProperty("overlay", out var ov))
            {
                var kind = ov.ValueKind == JsonValueKind.String ? ov.GetString()!.Trim() : null;
                if (!string.Equals(kind, "skypatcher", StringComparison.OrdinalIgnoreCase))
                    return $"error: {param}= names overlay '{kind ?? "<non-string>"}', and the one runtime overlay on this surface is " +
                           "{\"overlay\": \"skypatcher\", \"state\": \"pre\"|\"post\"} (post = after the INI layer replays; the default).";
                string? st = e.TryGetProperty("state", out var stEl) && stEl.ValueKind == JsonValueKind.String ? stEl.GetString()!.Trim() : "post";
                if (!st!.Equals("pre", StringComparison.OrdinalIgnoreCase) && !st.Equals("post", StringComparison.OrdinalIgnoreCase))
                    return $"error: {param}= overlay state '{st}' — use \"pre\" (the winner before the INI layer) or \"post\" (after it; the default).";
                // The draft INI, a file not yet placed in a mod, is a value on this pole rather than a mode of its own.
                if (e.TryGetProperty("ini", out var iniEl) && iniEl.ValueKind != JsonValueKind.String)
                    return $"error: {param}= overlay \"ini\" is the absolute path to a draft .ini file, as a string.";
                if (e.TryGetProperty("subfolder", out var subEl) && subEl.ValueKind != JsonValueKind.String)
                    return $"error: {param}= overlay \"subfolder\" is the SkyPatcher type folder the draft would be placed in, as a string.";
                string? draftIni = iniEl.ValueKind == JsonValueKind.String ? iniEl.GetString() : null;
                string? draftSub = subEl.ValueKind == JsonValueKind.String ? subEl.GetString() : null;
                SkyPatcherDraft.Plan? plan = null;
                if (draftIni is null && draftSub is not null)
                    return $"error: {param}= overlay names \"subfolder\" with no \"ini\" — the subfolder says where a DRAFT would be placed, so pass the draft's path as \"ini\" too, or drop \"subfolder\".";
                if (draftIni is not null)
                {
                    if (st.Equals("pre", StringComparison.OrdinalIgnoreCase))
                        return $"error: {param}= overlay state \"pre\" IS the plain load-order winner, the body the INI layer starts from, so a draft INI cannot change it — read the draft with state \"post\".";
                    if (SkyPatcherDraft.Prepare(draftIni, draftSub, SkyPatcherCatalog.Load(), out plan) is { } derr)
                        return $"error: {param}= {derr}";
                }
                spec = new RecordReads.PoleSpec(RecordReads.PoleKind.Overlay, OverlayState: st.ToLowerInvariant(), Draft: plan);
                return null;
            }
            // The draft keys ride the overlay pole and have no meaning on a {"file"} pole.
            if (e.TryGetProperty("ini", out _) || e.TryGetProperty("subfolder", out _))
                return $"error: {param}= names \"ini\"/\"subfolder\" without \"overlay\" — a draft INI is a value on the SkyPatcher overlay pole, " +
                       "so pass {\"overlay\": \"skypatcher\", \"state\": \"post\", \"ini\": \"<absolute path>\", \"subfolder\": \"<type folder>\"}.";
            if (!e.TryGetProperty("file", out var fEl) || fEl.ValueKind != JsonValueKind.String)
                return $"error: a structured {param}= names the plugin as {{\"file\": \"X.esp\"[, \"mod\": \"<mod folder>\"]}} or the runtime view as {{\"overlay\": \"skypatcher\", \"state\": \"pre\"|\"post\"[, \"ini\": \"<draft path>\", \"subfolder\": \"<type folder>\"]}}.";
            string? mod = e.TryGetProperty("mod", out var mEl) && mEl.ValueKind == JsonValueKind.String ? mEl.GetString()!.Trim() : null;
            spec = new RecordReads.PoleSpec(RecordReads.PoleKind.Named, fEl.GetString()!.Trim(), mod);
            return null;
        }
        return $"error: {param}= is a string (\"winner\" | a plugin filename{(subjectRole ? "" : " | \"previous_provider\"")}) or an object ({{\"file\", \"mod\"}} | {{\"overlay\", \"state\"}}).";
    }


    /// <summary>Split references= into the targets a match must link to and the ones it must NOT, a leading '!' negating an entry; the two compose by AND, and a FormID never begins with '!'.</summary>
    static (List<FormKey>? Positive, List<FormKey>? Negative, string? Error)
        SplitReferenceTargets(string[] refs, FormIdDoor door)
    {
        var pos = new List<FormKey>();
        var neg = new List<FormKey>();
        foreach (var r in refs)
        {
            if (string.IsNullOrWhiteSpace(r)) continue;
            var tok = r.Trim();
            bool negated = tok[0] == '!';
            if (negated) tok = tok[1..].Trim();
            if (tok.Length == 0)
                return (null, null, "error: a references= entry is just '!' and names no target — write '!XXXXXX:Plugin.esp' to exclude the records that reference it.");
            try { (negated ? neg : pos).Add(door.Parse(tok)); }
            catch (Exception ex) { return (null, null, $"error: bad references FormID '{r}': {ex.Message}. Expected 'XXXXXX:Plugin.esp', or '!XXXXXX:Plugin.esp' to exclude."); }
        }
        return (pos, neg, null);
    }
}
