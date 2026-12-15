using System.Text;
using System.Text.Json;
using HousecarlCore;

namespace HousecarlMcp.Results;

/// <summary>What a cut says (D4): how many rows the answer holds of how many, the <c>max_chars</c> it was given and the
/// smallest one the whole answer fits in, why (a coded sentence), the file holding every row (null when none was
/// written, which the reason says), the calls to make next, and the tool's own sentences about the cut.</summary>
internal sealed record Cut(int Shown, int Total, int MaxChars, int FitsAt, Note Reason, string? File,
                           IReadOnlyList<NextCall> Next, IReadOnlyList<Note> Notes) : IResultPart;

/// <summary>What answering cost: the rows read and the time taken.</summary>
internal sealed record Accounting(int Rows, long Ms) : IResultPart;

/// <summary>Which page of a longer list the rows are: the page's offset and limit and the list's total. A page is not a
/// cut: it writes no file, and the next page is a <c>next</c> call.</summary>
internal sealed record Page(int Offset, int Limit, int Total) : IResultPart;

/// <summary>An answer's row list: its member name, the rows, the column a file of them re-enters by, the query echo the
/// file's manifest carries, and what the tool says when the list is cut.</summary>
internal sealed record RowList<TRow>(string Key, IReadOnlyList<TRow> Items, string Identity,
                                     IReadOnlyList<KeyValuePair<string, string>> Query,
                                     IReadOnlyList<Note>? CutNotes = null, IReadOnlyList<NextCall>? CutNext = null)
    where TRow : IResultPart;

/// <summary>One typed answer before it is written: the envelope, the tool's own members, its next calls, its rows (if
/// any), its page (if paged), and its accounting. <see cref="ToolAnswer.Typed"/> carries one to <see cref="Guard"/>.</summary>
internal interface ITypedDocument
{
    bool Ok { get; }
    string Render(IReadOnlyList<Note> lead);
}

/// <summary>The one writer (D1, D4): the envelope, the head members, then each row serialized from its type, measured
/// and kept or not against <c>max_chars</c>, one row per line, then <c>cut</c> and <c>accounting</c>, which are known
/// only after the rows. A cut writes every row to a results file unless that file would pass the row ceiling.
/// Contract in docs/architecture/typed-result.md.</summary>
internal sealed record TypedDocument<THead, TRow>(
    string Tool, Envelope Envelope, THead Head, IReadOnlyList<NextCall> Next, RowList<TRow>? Rows,
    int MaxChars, string ResultsDir, Accounting? Accounting = null, Page? Page = null,
    IReadOnlyDictionary<string, object?>? PageArgs = null)
    : ITypedDocument where THead : IResultPart where TRow : IResultPart
{
    /// <summary>The most rows a cut writes to a file; past it the cut says so and writes none (RenderBudget's row ceiling).</summary>
    internal int FileRowCeiling { get; init; } = RenderBudget.DefaultMaxRenderRows;

    public bool Ok => Envelope.Ok;

    public string Render(IReadOnlyList<Note> lead)
    {
        int cap = Wire.Cap(MaxChars);
        var sb = new StringBuilder();
        Envelope.WriteOpen(sb, lead);
        var next = Next.ToList();
        if (Page is { } page)
        {
            Envelope.Member(sb, "page", page);
            int shown = Rows?.Items.Count ?? 0;
            if (page.Offset + shown < page.Total && PageArgs is not null)
            {
                var args = new Dictionary<string, object?>(PageArgs) { ["offset"] = page.Offset + shown, ["limit"] = page.Limit };
                next.Add(new NextCall(Sentences.NextPage.Code, Tool, args,
                    Sentences.NextPage.Fill(("from", page.Offset + 1), ("to", page.Offset + shown), ("total", page.Total))));
            }
        }
        Envelope.Member(sb, "next", next);
        WriteHead(sb);
        if (Rows is null)
        {
            if (Accounting is { } a) Envelope.Member(sb, "accounting", a);
            return sb.Append('}').ToString();
        }

        Envelope.Raw(sb, Rows.Key, "[");
        var rows = Rows.Items.Select(r => ResultJson.Of(r)).ToList();
        int full = sb.Length + rows.Sum(r => r.Length) + 2 * rows.Count - (rows.Count > 0 ? 1 : 0) + Tail(null).Length;
        if (full <= cap) return Close(sb, rows, rows.Count, null);

        // Cut: every row to a file first, so the cut can name it; then as many rows as fit beside the cut that says so.
        var (file, fileError, tooCostly) = WriteFile(rows);
        // Below only when no row fits beside the shortest cut the keep loop could write (shown = 0).
        int fixedPart = sb.Length + Tail(MakeCut(0, full, cap, file, fileError, tooCostly, belowFixed: false)).Length;
        bool below = fixedPart > cap;
        // The cut's length moves only with the digits of shown, so the longest it can be (shown = every row) bounds it.
        int tail = Tail(MakeCut(rows.Count, full, cap, file, fileError, tooCostly, false)).Length;
        int k = 0, used = sb.Length;
        while (!below && k < rows.Count)
        {
            int withNext = used + (k == 0 ? 1 : 2) + rows[k].Length;
            if (withNext + tail > cap) break;
            used = withNext;
            k++;
        }
        return Close(sb, rows, k, MakeCut(k, full, cap, file, fileError, tooCostly, below));
    }

    /// <summary>The tool's own members, each written from its type.</summary>
    void WriteHead(StringBuilder sb)
    {
        using var doc = JsonDocument.Parse(ResultJson.Of(Head));
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            if (Envelope.Keys.Contains(p.Name))
                throw new InvalidOperationException($"{typeof(THead).Name}.{p.Name} reuses an envelope member name");
            Envelope.Raw(sb, p.Name, p.Value.GetRawText());
        }
    }

    string Close(StringBuilder sb, IReadOnlyList<string> rows, int k, Cut? cut)
    {
        for (int i = 0; i < k; i++) sb.Append(i == 0 ? "\n" : ",\n").Append(rows[i]);
        return sb.Append(Tail(cut)).ToString();
    }

    /// <summary>What follows the rows: the array's close, the cut when there is one, the accounting, the root's close.</summary>
    string Tail(Cut? cut)
    {
        var t = new StringBuilder("]");
        if (cut is not null) Envelope.Member(t, "cut", cut);
        if (Accounting is { } a) Envelope.Member(t, "accounting", a);
        return t.Append('}').ToString();
    }

    Cut MakeCut(int shown, int fitsAt, int cap, string? file, string? fileError, bool tooCostly, bool belowFixed)
    {
        int total = Rows!.Items.Count;
        var reason = tooCostly
            ? Sentences.RowsCutFileTooCostly.Note(("max_chars", cap), ("shown", shown), ("total", total), ("ceiling", FileRowCeiling))
            : fileError is not null
                ? Sentences.RowsCutFileFailed.Note(("max_chars", cap), ("shown", shown), ("total", total), ("error", fileError))
                : belowFixed
                    ? Sentences.RowsCutBelowFixedPart.Note(("max_chars", cap), ("total", total))
                    : Sentences.RowsCutToFile.Note(("max_chars", cap), ("shown", shown), ("total", total));
        return new Cut(shown, total, cap, fitsAt, reason, file, Rows.CutNext ?? [], Rows.CutNotes ?? []);
    }

    /// <summary>Every row to a fresh results file (a result artifact, so its identity column re-enters other tools), or
    /// why not: past <see cref="FileRowCeiling"/> no file is written.</summary>
    (string? File, string? Error, bool TooCostly) WriteFile(IReadOnlyList<string> rows)
    {
        if (rows.Count > FileRowCeiling) return (null, null, true);
        var epoch = Envelope.Stamp?.Epoch ?? "none";
        using var target = ResultsStore.Reserve(ResultsDir, Tool, epoch);
        using var writer = new ResultArtifact.Writer();
        foreach (var row in rows) writer.WriteRow((w, _) => w.WriteRawValue(row, skipInputValidation: true));
        var schema = typeof(TRow).GetProperties().Select(ResultJson.Name).ToList();
        var (manifest, error) = writer.Save(target, Tool, Rows!.Query, Rows.Identity, schema, "as_listed", rows.Count, epoch,
                                            excludedPlugins: Envelope.Stamp?.ExcludedPlugins);
        return manifest is null ? (null, error, false) : (target.Path, null, false);
    }
}
