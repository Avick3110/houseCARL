using System.Text;
using HousecarlCore;

namespace HousecarlMcp.Results;

/// <summary>An error's body: a stable code, the sentence naming the case, and the one offending input (capped), or the
/// parameter's name for a whole-call refusal, or null when no input caused it.</summary>
internal sealed record ErrorBody(string Code, string Text, string? Input) : IResultPart;

/// <summary>The codes an error rides under (D5). A script branches on these; the text is the model's explanation.</summary>
internal static class ErrorCodes
{
    // ---- argument binding, before any tool code (ToolCallShim) ----
    internal const string MissingParameter = "missing_parameter";
    internal const string UnknownParameter = "unknown_parameter";
    internal const string ParameterType = "parameter_type";
    internal const string InPlaceNotAFile = "in_place_not_a_file";
    internal const string ArgumentBinding = "argument_binding_failed";
    internal const string ToolRetired = "tool_retired";

    // ---- the Guard's own ----
    internal const string ProfileUnreadable = "profile_unreadable";
    internal const string FileHeldOpen = "file_held_open";
    internal const string GameLanguageRefused = "game_language_refused";
    internal const string ExplicitRootRefused = "explicit_root_refused";
    internal const string ModsFolderUnreadable = "mods_folder_unreadable";
    internal const string OrderChanged = "order_changed_mid_call";
    internal const string InternalFailure = "internal_failure";

    // ---- every tool ----
    internal const string Mo2NotConfigured = "mo2_not_configured";

    /// <summary>A refusal from a tool not yet moved to the typed result: its text is said whole, and its tool's slice codes it.</summary>
    internal const string Refused = "refused";

    // ---- housecarl_remove ----
    internal const string FormatTextRefused = "format_text_refused";
    internal const string FormatUnknown = "format_unknown";
    internal const string LaneConflict = "lane_conflict";
    internal const string LaneMissing = "lane_missing";
    internal const string AcknowledgeWithoutInPlace = "acknowledge_without_in_place";
    internal const string FormidsUnreadable = "formids_unreadable";
    internal const string FormidsEmpty = "formids_empty";
    internal const string FormidsArtifactRefused = "formids_artifact_refused";
    internal const string FormidMalformed = "formid_malformed";
    internal const string FormidRuntimeRefused = "formid_runtime_refused";
    internal const string RecordNotCarried = WritePatchBuilder.NotCarriedCode;
    internal const string PatchUnresolved = "patch_unresolved";
    internal const string InPlaceTargetInactive = "in_place_target_inactive";
    internal const string RemoveFailed = "remove_failed";
}

/// <summary>The one error document (D5): <c>{"ok":false,"error":{code,text,input},"epoch"}</c>, with the order's notes
/// after it when the call read an order that carries one. Never capped and never carries rows: a client cuts a long
/// error in its middle, which would break the JSON.</summary>
internal static class ErrorAnswer
{
    /// <summary>How long <see cref="ErrorBody.Input"/> may be; an input past it is cut and marked.</summary>
    internal const int InputCap = 200;

    internal static string Render(string code, string text, string? input, OrderStamp? stamp, IReadOnlyList<Note>? lead = null)
    {
        var body = new ErrorBody(code, Bare(text), Capped(input));
        var sb = new StringBuilder("{");
        Envelope.Member(sb, "ok", false, first: true);
        Envelope.Member(sb, "error", body);
        Envelope.WriteStamp(sb, stamp);
        var notes = Envelope.NotesOf(lead ?? [], stamp, []);
        if (notes.Count > 0) Envelope.Member(sb, "notes", notes);
        return sb.Append('}').ToString();
    }

    /// <summary><paramref name="input"/> past <see cref="InputCap"/>: its first whole characters, never half a surrogate pair, then "…".</summary>
    static string? Capped(string? input)
    {
        if (input is not { Length: > InputCap }) return input;
        int n = char.IsHighSurrogate(input[InputCap - 1]) ? InputCap - 1 : InputCap;
        return input[..n] + "…";
    }

    /// <summary>The sentence without the text lane's <c>error: </c> lead.</summary>
    internal static string Bare(string text) =>
        text.StartsWith(Wire.RefusalPrefix, StringComparison.Ordinal) ? text[Wire.RefusalPrefix.Length..] : text;
}
