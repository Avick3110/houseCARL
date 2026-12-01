using System.ComponentModel;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using HousecarlCore;

namespace HousecarlMcp;

/// <summary>The plugin-level write tools — create a header-only plugin, set a houseCARL patch's light flag — each taking
/// a whole plugin FILE as its subject, riding its own core builder rather than the record-edit path; create_plugin writes
/// a NEW plugin, and the flag rewrites the houseCARL patch it names.
/// <para>The RENDER helpers every write tool calls are the other half of this class, in WriteTextRender.cs.</para></summary>
[McpServerToolType]
public static partial class WriteTools
{
    [McpServerTool(Name = ToolNames.CreatePlugin, Title = "Create an empty header-only (trigger) plugin"),
     Description(
         "Create an empty, header-only plugin (no records, no masters) in a new mod folder, so that a plugin of that name " +
         "exists: a trigger an SKSE config binds to by basename (e.g. 'Foo.esp' so 'Foo.json' loads), a dummy plugin " +
         "another mod lists as a master, a same-named plugin to load a <name>.bsa, or a placeholder ESL reserving a FormID " +
         "range. It authors no record, so it adds nothing to any conflict tree; to author records use " + ToolNames.Create +
         ". Returns the plugin path and mod folder; enable it in MO2. Its load-order position still decides a same-named " +
         ".bsa's precedence and a reserved range.")]
    public static string CreatePlugin(
        LoadOrderService svc,
        [Description("The plugin name, used exactly, with or without .esp/.esm/.esl (e.g. 'Authoria - CraftingCategories'); the file written is always '<name>.esp'. Never auto-suffixed: a name already used by a plugin (.esp, .esm or .esl) anywhere on your install, active or not, or by a houseCARL mod folder, is refused.")]
            string patch,
        [Description("When true, flag the plugin light (ESL), so it takes no full load-order slot. Default false.")]
            bool esl = false,
        [Description("Optional. Author text for the TES4 header (CNAM).")]
            string? author = null,
        [Description("Optional. Description text for the TES4 header (SNAM).")]
            string? description = null) => Guard.Tool(ToolNames.CreatePlugin, call =>
    {
        if (svc.ConfigPromptOrNull() is { } prompt) return ToolAnswer.Refusal(prompt);
        if (string.IsNullOrWhiteSpace(patch))
            return ToolAnswer.Refusal("error: patch is empty. Name the plugin to create (a header-only plugin has no record to derive a name from).");
        var outcome = svc.CreatePlugin(patch, esl, author, description);
        return ToolAnswer.Outcome(outcome.Success, RenderCreatePlugin(outcome));
    });

    [McpServerTool(Name = ToolNames.EslFlag, Title = "Flag a houseCARL patch light (ESL), or clear the flag"),
     Description(
         "Set the light (ESL) flag on one houseCARL patch when you have finished building it, so it takes no full " +
         "load-order slot; moves no FormID, so FaceGen, voice, .seq files and plugins that reference it keep working. " +
         "Refused, with nothing written, when a record the patch defines sits outside the light window (0x800–0xFFF, or " +
         "0x001–0xFFF for a 1.71 header with a master) or the patch adds a new worldspace; a new interior cell is flagged " +
         "with a note naming SSE Engine Fixes 7.0.13. Only houseCARL's own patches (the ones into= reaches): for any other " +
         "plugin, tick ESL in xEdit's file header. esl=false clears the flag, rebuilding the patch as a full plugin with " +
         "every FormID kept, which is how a light patch keeps growing past 0xFFF.")]
    public static string EslFlag(
        LoadOrderService svc,
        [Description("The houseCARL patch, named the way into= names it (e.g. 'MyPatch.esp', or its mod folder).")]
            string source,
        [Description("Default true: set the light flag. false: clear it, so the patch becomes a full plugin with every FormID as it is.")]
            bool esl = true) => Guard.Tool(ToolNames.EslFlag, call =>
    {
        if (svc.ConfigPromptOrNull() is { } prompt) return ToolAnswer.Refusal(prompt);
        if (string.IsNullOrWhiteSpace(source))
            return ToolAnswer.Refusal("error: source is empty. Name the houseCARL patch to flag (e.g. 'MyPatch.esp').");
        var outcome = svc.SetLightFlag(source, esl);
        return ToolAnswer.Outcome(outcome.Success, RenderEslFlag(outcome));
    });
}

// ---- the retired 1.x wire DTOs: parked in WireNamesScan.NonInputWireTypes, reachable from no tool's input schema ----

/// <summary>One edit operation off the wire, mirroring <see cref="WritePatchBuilder.PatchEdit"/>; RecordType is derived
/// from the resolved winner's runtime type rather than supplied.</summary>
public sealed record BulkOp
{
    [JsonPropertyName("formid"), Description("The record's FormID 'XXXXXX:Plugin.esp'.")]
    public string? Formid { get; init; }

    [JsonPropertyName("field_path"), Description("Dotted field path, e.g. 'BasicStats.Damage' or 'Entries'. Step into a list/dict element mid-path with brackets, e.g. 'Effects[0].Data.Magnitude'; at the LEAF use verb + key, not brackets.")]
    public string? FieldPath { get; init; }

    [JsonPropertyName("verb"), Description(WriteVerbs.AllRecital + " (deep-copy the field at field_path from from_plugin's version — see from_plugin). SetAtIndex OVERWRITES the element at key=; InsertAtIndex inserts a new one AT key= and shifts the rest right (key = the list's length appends).")]
    public string Verb { get; init; } = "Set";

    [JsonPropertyName("value"), Description("The value (coerced to the field's type). Omit for Remove / ReplaceAll / Merge / compose.")]
    public string? Value { get; init; }

    [JsonPropertyName("key"), Description("Dict key or list index at the leaf.")]
    public string? Key { get; init; }

    [JsonPropertyName("values"), Description("The whole new list for a list ReplaceAll.")]
    public string[]? Values { get; init; }

    [JsonPropertyName("entries"), Description("Key→value pairs for a dict Merge or dict ReplaceAll.")]
    public Dictionary<string, string>? Entries { get; init; }

    [JsonPropertyName("compose"), Description("Build a modeled struct: an arm for a polymorphic Set, or the element for a struct-element Add / InsertAtIndex / SetAtIndex (e.g. a leveled-list entry; for a polymorphic list like VMAD Scripts[i].Properties, the element's CONCRETE arm type, e.g. 'ScriptObjectProperty').")]
    public StructInput? Compose { get; init; }

    [JsonPropertyName("composes"), Description("Build MANY modeled list elements in ONE op — the batch sibling of compose (each entry the same {type, fields?, ctor_args?, sets?} shape). With verb=Add, APPENDS each element in order (e.g. 10 leveled-list entries, a whole block of condition rows in one op instead of ten Adds). With verb=ReplaceAll, CLEARS the list then appends each — the way to replace a whole modeled list (conditions, effects, entries); pass composes=[] with ReplaceAll to CLEAR the list to empty (the modeled twin of values=[]). LIST elements only; pass only one of compose, composes, value, values and entries. All-or-nothing: a bad element refuses the whole call with per-element (composes[i]) reasons.")]
    public StructInput[]? Composes { get; init; }

    [JsonPropertyName("from_plugin"), Description("For verb=\"CopyFrom\" ONLY: the plugin whose version of THIS record to deep-copy the field at field_path from — an ACTIVE plugin, OR a plugin FILE on disk that isn't in the load order (e.g. a disabled OLD patch you want to re-assert a field from). CopyFrom takes no value/values/entries/compose/composes — the source IS from_plugin's version of the field. Honors forward-then-edit precedence: into= a patch that already carries the record copies onto the patch's own version. Copies a WHOLE field's value (scalar, formlink, modeled list, sub-struct); it can't copy owned child records (forward the whole record with " + ToolNames.Forward + " instead).")]
    public string? FromPlugin { get; init; }
}

/// <summary>One brand-new record to create off the wire — the retired 1.x batch element: the declared record_type, its
/// editorid, optional field operations, and the optional nested parent and collection.</summary>
public sealed record CreateOp
{
    [JsonPropertyName("record_type"), Description("The kind of record to create: a catalog name ('Keyword', 'Spell', 'DialogTopic', 'DialogResponses', 'PlacedObject') or a 4-char signature.")]
    public string? RecordType { get; init; }

    [JsonPropertyName("editorid"), Description("REQUIRED. The EditorID the new record is referenced by. A nested child's parent= can name this editorid (a same-call sibling parent).")]
    public string? Editorid { get; init; }

    [JsonPropertyName("operations"), Description("Optional. The new record's fields, same shape as " + ToolNames.Apply + " ops but with NO formid (and no from_plugin — there is no other version to copy from yet): {field_path, verb?, value?, key?, values?, entries?, compose?, composes?}.")]
    public BulkOp[]? Operations { get; init; }

    [JsonPropertyName("parent"), Description("Optional. For a NESTED record: the parent it nests under — an EXISTING parent's FormID 'XXXXXX:Plugin.esp', OR the editorid of a record declared EARLIER in this same records array (a same-call sibling). Omit for a flat top-level record.")]
    public string? Parent { get; init; }

    [JsonPropertyName("collection"), Description("Optional. Which of the parent's child slots to add into, BY NAME — a child list (e.g. a cell's 'Persistent') or a single-child slot (a cell's 'Landscape', a worldspace's 'TopCell') — needed only when more than one fits. Omit when unique or when parent is omitted.")]
    public string? Collection { get; init; }

    [JsonPropertyName("grid"), Description("Optional. For an EXTERIOR cell only (record_type 'Cell' with parent= a Worldspace): the cell's grid as \"X,Y\" (e.g. \"5,-12\"). houseCARL files it into the worldspace's block tree by block=floor(grid/32), subblock=floor(grid/8). A 'Cell' with NO parent and NO grid is an INTERIOR cell (self-files by FormID). Ignored for non-Cell types.")]
    public string? Grid { get; init; }
}

/// <summary>A modeled struct built from parts (wire shape of <see cref="StructSpec"/>): the concrete type, flat
/// coercible sub-fields, positional ctor args, and nested edits applied to the built struct.</summary>
public sealed record StructInput
{
    [SchemaRequired, JsonPropertyName("type"), Description("The concrete catalog type to build (arm type for a polymorphic Set; the collection's element type for an Add, e.g. 'LeveledItemEntry'; or a polymorphic element's concrete ARM, e.g. 'ScriptObjectProperty' into VMAD Properties).")]
    public string? Type { get; init; }

    [JsonPropertyName("fields"), Description("Flat coercible sub-fields set directly on the struct: name → value.")]
    public Dictionary<string, string>? Fields { get; init; }

    [JsonPropertyName("ctor_args"), Description("Positional constructor args, for struct types that require them.")]
    public string[]? CtorArgs { get; init; }

    [JsonPropertyName("sets"), Description("Nested edits applied to the built struct (paths rooted at it), each {path, verb?, value?, key?, compose?} — e.g. {path:'Data.Reference', value:'<FormID>'}.")]
    public NestedSet[]? Sets { get; init; }
}

/// <summary>One nested edit inside a <see cref="StructInput"/> (a path+verb+value rooted at the struct being built).</summary>
public sealed record NestedSet
{
    [SchemaRequired, JsonPropertyName("path"), Description("Dotted path within the struct, e.g. 'Data.Level'.")]
    public string? Path { get; init; }

    [SchemaValues(SchemaVocabulary.ComposeVerbs), JsonPropertyName("verb"), Description(WriteVerbs.InComposeRecital + ". The nested write runs through the same verb engine an op does, so the verb is chosen by the nested target's own cardinality. The three verbs the op surface has and this one does not each read an input slot a nested set has no member for — ReplaceAll's values=, Merge's entries=, CopyFrom's source record — and each is refused here by name rather than consuming nothing: set a collection's elements or a dict's entries one at a time, and copy a field from another record with " + ToolNames.Apply + "'s CopyFrom op.")]
    // Nullable so the generator types it ["string","null"]; the gate reads an absent or null verb as Set.
    public string? Verb { get; init; } = "Set";

    [JsonPropertyName("value"), Description("The value (coerced).")]
    public string? Value { get; init; }

    [JsonPropertyName("key"), Description("Dict key or list index, if the nested target is a collection.")]
    public string? Key { get; init; }

    [JsonPropertyName("compose"), Description("Build a modeled sub-struct for THIS nested target (recursive): the concrete ARM of a polymorphic sub-field (e.g. a Condition's Data → 'GetActorValueConditionData'), or the element for a struct-element Add / InsertAtIndex / SetAtIndex nested inside the struct. Omit for a coercible scalar (use value=).")]
    public StructInput? Compose { get; init; }
}
