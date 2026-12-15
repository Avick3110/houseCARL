using System.Text;

namespace HousecarlMcp.Results;

/// <summary>A sentence in an answer: a stable <see cref="Code"/> a script branches on and a test pins, and its text.</summary>
internal sealed record Note(string Code, string Text) : IResultPart;

/// <summary>A call the caller can make next, as data: the tool, its arguments, and the sentence saying why.</summary>
internal sealed record NextCall(string Code, string Tool, IReadOnlyDictionary<string, object?> Args, string Text) : IResultPart;

/// <summary>One catalogue entry: a code, its text with <c>{name}</c> holes, and the claim phrases the text must keep.
/// <see cref="NoClaims"/> says why an entry pins none (its text is built elsewhere and passed through whole).</summary>
internal sealed record Sentence(string Code, string Template, string[] Claims, string? NoClaims = null)
{
    /// <summary>The template's holes, read once.</summary>
    readonly IReadOnlySet<string> _holes = HolesOf(Template);

    /// <summary>The text with every hole filled; a hole left unfilled, or a value for no hole, is a bug and throws.</summary>
    public string Fill(params (string Name, object? Value)[] values)
    {
        if (!_holes.SetEquals(values.Select(v => v.Name)))
            throw new ArgumentException($"sentence '{Code}' has holes [{string.Join(", ", _holes)}], given [{string.Join(", ", values.Select(v => v.Name))}]");
        // One pass over the template, so a value holding "{hole}" is written as itself, never filled again.
        var sb = new StringBuilder();
        int at = 0;
        for (int i = Template.IndexOf('{'); i >= 0; i = Template.IndexOf('{', i + 1))
        {
            int j = Template.IndexOf('}', i);
            if (j < 0 || !_holes.Contains(Template[(i + 1)..j])) continue;
            sb.Append(Template, at, i - at).Append(values.First(v => v.Name == Template[(i + 1)..j]).Value?.ToString() ?? "");
            at = j + 1;
        }
        return sb.Append(Template, at, Template.Length - at).ToString();
    }

    /// <summary>The note this sentence says, with its holes filled.</summary>
    public Note Note(params (string Name, object? Value)[] values) => new(Code, Fill(values));

    /// <summary>The names of the template's holes.</summary>
    public IEnumerable<string> Holes() => _holes;

    static IReadOnlySet<string> HolesOf(string template)
    {
        var holes = new HashSet<string>(StringComparer.Ordinal);
        for (int i = template.IndexOf('{'); i >= 0; i = template.IndexOf('{', i + 1))
        {
            int j = template.IndexOf('}', i);
            if (j > i + 1 && template[(i + 1)..j].All(c => char.IsAsciiLetterLower(c) || c == '_')) holes.Add(template[(i + 1)..j]);
        }
        return holes;
    }
}

/// <summary>The one catalogue of coded sentences: an entry per code, its text and its claim phrases. Entries move in
/// from WriteSentences, ReadSentences, CheckSentences and LaneSentences as their tools move; contract in
/// docs/architecture/typed-result.md.</summary>
internal static class Sentences
{
    // ---- the writer's own (D4) ----------------------------------------------------------------------
    internal static readonly Sentence RowsCutToFile = new("rows_cut_to_file",
        "max_chars={max_chars} held {shown} of the {total} rows; every row is in the file cut.file names",
        ["every row is in the file"]);

    internal static readonly Sentence RowsCutBelowFixedPart = new("rows_cut_below_fixed_part",
        "max_chars={max_chars} is below this answer without its rows, so it holds none of the {total} rows; every row is in the file cut.file names",
        ["holds none of the", "every row is in the file"]);

    internal static readonly Sentence RowsCutFileTooCostly = new("rows_cut_file_too_costly",
        "max_chars={max_chars} held {shown} of the {total} rows, and no file was written: {total} rows is past the {ceiling}-row ceiling a file is written under",
        ["no file was written", "ceiling"]);

    internal static readonly Sentence RowsCutFileFailed = new("rows_cut_file_failed",
        "max_chars={max_chars} held {shown} of the {total} rows, and the file holding all of them could not be written: {error}",
        ["could not be written"]);

    internal static readonly Sentence NextPage = new("next_page",
        "this page holds rows {from} to {to} of {total}; this call gives the next page",
        ["next page"]);

    // ---- the build the answer was read off ----------------------------------------------------------
    internal static readonly Sentence OrderNote = new("order_note", "{text}", [],
        NoClaims: "the order's own note, read off the profile and passed through whole");

    internal static readonly Sentence OrderDegraded = new("order_degraded", "{text}", [],
        NoClaims: "OrderDegraded.Sentence, built in housecarl-core beside the excluded roster it names; the roster is excluded_plugins");

    // ---- housecarl_remove ---------------------------------------------------------------------------
    internal static readonly Sentence InPlaceRewritten = new("in_place_rewritten", WriteSentences.InPlaceRewritten,
        ["your ORIGINAL file was rewritten", "no houseCARL backup or undo"]);

    internal static readonly Sentence RoundTripChecked = new("round_trip_checked", WriteSentences.RoundTripChecked.TrimEnd('\n'),
        ["kept every subrecord at its length", "values not compared"]);

    internal static readonly Sentence ModAlreadyActive = new("mod_already_active",
        "the mod folder is " + WriteSentences.ModFolderAlreadyActive,
        ["already active", "re-sort only if a winner changed"]);

    internal static readonly Sentence PluginNowEmpty = new("plugin_now_empty",
        "this plugin now carries no records — it's an inert shell; disable or delete the mod in MO2 if you don't need it",
        ["carries no records", "inert"]);

    internal static readonly Sentence PatchNowEmpty = new("patch_now_empty",
        "this patch now carries no records — it's inert; disable or delete the mod folder in MO2 if you don't need it",
        ["carries no records", "inert"]);

    internal static readonly Sentence ResortIfWinnerChanged = new("resort_if_winner_changed",
        "re-sort in MO2 if dropping this override changes a conflict winner",
        ["re-sort in MO2", "changes a conflict winner"]);

    internal static readonly Sentence WriteNote = new("write_note", "{text}", [],
        NoClaims: "the write lanes' joined outcome note (ESL offer, consent, audit marker, stale .seq), built in RecordWrites for every write tool; it is coded when apply, create and forward move");

    internal static readonly Sentence RemovedAllOrNothing = new("removed_all_or_nothing",
        "every one WAS removed — " + WriteTools.RemovedRowsRemedy,
        ["every one WAS removed", "Do NOT re-issue"]);

    internal static readonly Sentence InPlaceConsent = new("in_place_consent", "{text}", [],
        NoClaims: "the shared in-place handshake (RecordWrites.InPlaceHandshakeText), said whole; its one fact is output_path and its next step is next");

    internal static readonly Sentence AcknowledgeInPlace = new("acknowledge_in_place",
        "repeat this call with acknowledge=true to rewrite {plugin} in place",
        ["acknowledge=true", "in place"]);

    internal static readonly Sentence RemoveMoreInPlace = new("remove_more_in_place",
        WriteTools.InPlaceAgainHint("to remove more records from this plugin in place", "{plugin}"),
        ["in_place=", "no further confirmation"]);

    // ---- errors whose text is the catalogue's (the other error codes are ErrorCodes') ---------------
    internal static readonly Sentence FormatTextRefused = new("format_text_refused",
        "{tool} answers in JSON only; drop format=, or pass format=\"json\"",
        ["answers in JSON only"]);

    internal static readonly Sentence FormatUnknown = new("format_unknown",
        "format='{format}' is not recognized; {tool} answers in JSON only, so drop format=",
        ["is not recognized", "answers in JSON only"]);
}

/// <summary>What every part of a typed result is, so a test can walk every result type for the D3 rule.</summary>
internal interface IResultPart;
