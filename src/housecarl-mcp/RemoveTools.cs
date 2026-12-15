using System.ComponentModel;
using System.Diagnostics;
using HousecarlCore;
using HousecarlMcp.Results;
using ModelContextProtocol.Server;

namespace HousecarlMcp;

/// <summary>housecarl_remove — the whole-record removal surface, over <see cref="LoadOrderService.RemoveRecords"/>.
/// <c>formids=</c> is set-valued because the engine re-serializes every target in one all-or-nothing pass, and the
/// lane is <c>into=</c> rather than <c>patch=</c> because a removal edits an artifact instead of creating one. It answers
/// one typed result in JSON; contract in docs/architecture/typed-result.md.</summary>
[McpServerToolType]
public static class RemoveTools
{
    /// <summary>The answer's keys, as the description lists them; <c>RemoveAnswerTests</c> holds this list to the result types.</summary>
    internal const string AnswerKeys =
        "Answers JSON: ok, epoch, excluded_plugins (only when the build lost plugins), notes [{code, text}], next " +
        "[{code, tool, args, text}], outcome ('removed' or 'needs_acknowledge'), lane ('into' or 'in_place'), plugin, " +
        "output_path, then on 'removed': mod, bytes, remaining_records (0: the file now holds none), masters, " +
        "total_removed, removed [{formid, editorid, type, signature}], cut {shown, total, max_chars, fits_at, reason, " +
        "file, next, notes} (only when max_chars held fewer rows than were removed; file holds every row, null past the row ceiling or on a failed write), " +
        "accounting {rows, ms}. A refusal is ok:false with error {code, text, input}.";

    [McpServerTool(Name = ToolNames.Remove, Title = "Remove whole records"),
     Description(
         "Remove whole records from a plugin: a literal drop, not a deleted-flag stub; the counterpart to " +
         ToolNames.Apply + ", which adds overrides. A record a master or another mod defines cannot be removed; " +
         "only this file's override of it is dropped, and the record falls back to the next plugin's version only " +
         "when this file was its winner. A master " +
         "the file no longer references drops from its header.\n\n" +
         "What to drop: formids=. Where from: an existing houseCARL patch (into=) or a plugin's own file (in_place= " +
         "with acknowledge=); name exactly one, since a removal edits a file that exists. How it reads back: " +
         "max_chars=.\n\n" +
         "All or nothing: if any record is rejected, the whole call is refused with a reason and nothing " +
         "is written.\n\n" +
         AnswerKeys + "\n\n" +
         "To remove a list entry (a keyword, an item, a leveled-list line) rather than a whole record, use " +
         ToolNames.Apply + " with op='Remove'. Read first with " + ToolNames.Records + ".")]
    public static string Remove(
        LoadOrderService svc,
        [Description("The records to drop, each 'XXXXXX:Plugin.esp'. Only a record the lane's file itself defines or overrides can be named, in any group (cells, placed references, dialogue, navmesh). Removing a record also drops every record nested under it (a cell's placed references, a topic's lines), and the reply lists only the records you named. A record in a parent's single-child slot (a cell's Landscape, a worldspace's TopCell) is refused unless the records under it are named too. Also takes [\"@<absolute path>\"], a plain list file with one FormID per line, not a result artifact.")]
            ListArg? formids = null,
        [Description("Filename of the houseCARL patch to remove the records from, e.g. 'MyMerge.esp'; it must be a patch houseCARL created, and carry them. " + LaneSentences.IntoFound)]
            string? into = null,
        [Description("Opt-in: the filename of an active plugin to drop the records straight out of" + LaneSentences.InPlaceAnyPlugin + LaneSentences.InPlaceRewrite + "Every record you drop is checked gone on the re-opened file.")]
            string? in_place = null,
        [Description(LaneSentences.Acknowledge)]
            bool acknowledge = false,
        [Description("This tool answers JSON only: omit format=, or pass 'json'; 'text' is refused. Every answer and error carries an 'epoch' member: the epoch of the index build it was answered from, null when the call consulted none.")]
            string? format = null,
        [Description("Character limit on the reply. Rows past it are left out of the reply, and every row is written to a results file the reply's cut names, unless the rows are past the row ceiling or the file cannot be written (cut.file is then null and cut.reason says which); the write is unaffected. 0 = the server default (~40k)")]
            int max_chars = 0) => Guard.Tool(ToolNames.Remove, call =>
    {
        // format first, ahead of the unconfigured-MO2 prompt; contract in docs/architecture/write-path.md.
        // The shared format= parser decides the spelling: null and 'json' answer, 'text' is refused, anything else is unknown.
        bool asksJson = Wire.WantsJson(format, out var ferr);
        if (ferr is not null)
            return ToolAnswer.Error(ErrorCodes.FormatUnknown, Sentences.FormatUnknown.Fill(("format", format), ("tool", ToolNames.Remove)), "format");
        if (!asksJson && !string.IsNullOrWhiteSpace(format))
            return ToolAnswer.Error(ErrorCodes.FormatTextRefused, Sentences.FormatTextRefused.Fill(("tool", ToolNames.Remove)), "format");
        if (svc.ConfigPromptOrNull() is { } prompt)
            return ToolAnswer.Error(ErrorCodes.Mo2NotConfigured, prompt);

        // ---- LANE: exactly one destination, named when dropped; contract in docs/architecture/write-path.md ----
        bool hasInto = !string.IsNullOrWhiteSpace(into);
        bool hasInPlace = !string.IsNullOrWhiteSpace(in_place);
        if (hasInto && hasInPlace)
            return ToolAnswer.Error(ErrorCodes.LaneConflict, $"into='{into}' and in_place='{in_place}' are different lanes — into= drops the records from a houseCARL patch, in_place= rewrites an existing plugin's own file. Name one.", "into");
        if (!hasInto && !hasInPlace)
            return ToolAnswer.Error(ErrorCodes.LaneMissing, "no lane named. Removal never creates a new artifact — it edits one that exists: pass into=<a houseCARL patch's filename> to drop the records from that patch, or in_place=<plugin filename> to drop them straight out of an existing plugin (opt-in, rewrites your original).", "into");
        if (acknowledge && !hasInPlace)
            return ToolAnswer.Error(ErrorCodes.AcknowledgeWithoutInPlace, "acknowledge= confirms the in-place trade-off and is meaningless without in_place=<plugin filename>. Drop it, or name the file to rewrite.", "acknowledge");

        // ---- formids= (set-valued; the @file spelling shared with every other list input) ---------------
        var (tokens, demand, _, xerr) = formids.Read("formids", ListKind.FormId);
        if (xerr is not null) return ToolAnswer.Error(ErrorCodes.FormidsUnreadable, xerr, "formids");
        if (tokens is not { Length: > 0 })
            return ToolAnswer.Error(ErrorCodes.FormidsEmpty, "formids= is empty — pass the FormID(s) to drop, e.g. formids=[\"0012AB:CoolMod.esp\"] (one is a set of one), or [\"@<absolute path>\"] to read the list from a file.", "formids");
        if (demand is not null)
            // An artifact's identity column is only valid at the epoch it was captured at, and the write lanes
            // capture inside the engine, so nothing here can re-check it: refuse rather than honour it unverified.
            return ToolAnswer.Error(ErrorCodes.FormidsArtifactRefused, $"formids= names a result ARTIFACT ('{demand.Path}'), whose identity column is only valid at the epoch it was captured at ({demand.Epoch}) — the write lanes don't re-check that yet, and an unchecked artifact must not drive a removal. Pass the FormIDs inline, or a plain list file (one FormID per line).", demand.Path);
        var targets = tokens!.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList();
        if (targets.Count == 0)
            return ToolAnswer.Error(ErrorCodes.FormidsEmpty, "formids= expanded to an empty list — nothing to remove.", "formids");

        var clock = Stopwatch.StartNew();
        var outcome = svc.RemoveRecords(targets, hasInto ? into : null, in_place, hasInPlace, acknowledge);
        // The lane the CALL named; contract in docs/architecture/write-path.md.
        var lane = hasInPlace ? "in_place" : "into";
        if (outcome.NeedsAcknowledge)
            return ToolAnswer.Typed(Consent(outcome, lane, formids!.Entries, in_place!, max_chars));
        if (!outcome.Success)
            return ToolAnswer.Error(outcome.Code ?? ErrorCodes.RemoveFailed, outcome.Error ?? "", outcome.Input, outcome.Stamp);
        return ToolAnswer.Typed(Removed(outcome, lane, max_chars, svc.ResultsDir, clock.ElapsedMilliseconds));
    });

    /// <summary>The first-touch consent answer: served, not an error, its prompt a note and its next call the same
    /// call with acknowledge=true.</summary>
    static ITypedDocument Consent(WritePatchBuilder.RemovalOutcome o, string lane, IReadOnlyList<string> formids, string inPlace, int maxChars)
    {
        var plugin = PluginName.Of(o.OutputPath);
        var args = new Dictionary<string, object?> { ["formids"] = formids, ["in_place"] = inPlace, ["acknowledge"] = true };
        if (maxChars != 0) args["max_chars"] = maxChars;
        var next = new NextCall(Sentences.AcknowledgeInPlace.Code, ToolNames.Remove, args,
                                Sentences.AcknowledgeInPlace.Fill(("plugin", plugin.Name)));
        return new TypedDocument<ConsentHead, RemovedRow>(ToolNames.Remove,
            new Envelope(true, o.Stamp, [Sentences.InPlaceConsent.Note(("text", o.Error))]),
            new ConsentHead("needs_acknowledge", lane, plugin, o.OutputPath), [next], null, MaxChars: 0, ResultsDir: "");   // no rows: nothing to cut or file
    }

    /// <summary>The removal answer: what was dropped, the file's masters and how many records remain, the sentences a
    /// modder needs about the file, the next step among them.</summary>
    static ITypedDocument Removed(WritePatchBuilder.RemovalOutcome o, string lane, int maxChars, string resultsDir, long ms)
    {
        var plugin = PluginName.Of(o.OutputPath);
        var notes = new List<Note>();
        if (o.InPlace)
            notes.AddRange([Sentences.InPlaceRewritten.Note(), Sentences.RoundTripChecked.Note(), Sentences.ModAlreadyActive.Note()]);
        if (o.Note is { } note) notes.Add(Sentences.WriteNote.Note(("text", note)));
        if (o.RemainingRecords == 0) notes.Add(o.InPlace ? Sentences.PluginNowEmpty.Note() : Sentences.PatchNowEmpty.Note());
        else if (o.InPlace) notes.Add(Sentences.RemoveMoreInPlace.Note(("plugin", plugin.Name)));   // a note: the call needs formids= the answer cannot know
        else notes.Add(Sentences.ResortIfWinnerChanged.Note());

        var rows = o.Removed.Select(r => new RemovedRow(FormIdValue.Of(r.Target), EditorIdValue.Of(r.EditorId), new RecordTypeName(r.RecordType))).ToList();
        var head = new RemovedHead("removed", lane, plugin, o.OutputPath, ModName.Holding(o.OutputPath), o.Bytes,
                                   o.RemainingRecords, o.Masters.Select(PluginName.Of).ToList(), o.Removed.Count);
        var list = new RowList<RemovedRow>("removed", rows, "formid",
            [new("lane", lane), new("plugin", plugin.Name)], [Sentences.RemovedAllOrNothing.Note()]);
        return new TypedDocument<RemovedHead, RemovedRow>(ToolNames.Remove, new Envelope(true, o.Stamp, notes), head, [],
            list, maxChars, resultsDir, new Accounting(o.Removed.Count, ms));
    }
}

/// <summary>A removal's own members.</summary>
internal sealed record RemovedHead(string Outcome, string Lane, PluginName Plugin, string OutputPath, ModName Mod, long Bytes,
                                   int RemainingRecords, IReadOnlyList<PluginName> Masters, int TotalRemoved) : IResultPart;

/// <summary>One removed record: its FormID, EditorID (null when it has none), catalog type and signature.</summary>
internal sealed record RemovedRow(FormIdValue Formid, EditorIdValue Editorid, RecordTypeName Type) : IResultPart
{
    public string? Signature => Type.Signature;
}

/// <summary>The consent answer's own members: the file the acknowledged call would rewrite.</summary>
internal sealed record ConsentHead(string Outcome, string Lane, PluginName Plugin, string OutputPath) : IResultPart;
