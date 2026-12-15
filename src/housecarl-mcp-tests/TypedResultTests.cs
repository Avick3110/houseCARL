using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using HousecarlCore;
using HousecarlMcp;
using HousecarlMcp.Results;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>The catalogue (D2): each code's text keeps its claim phrases; codes are unique and snake_case.</summary>
public sealed class SentenceCatalogueTests
{
    static IEnumerable<(string Field, Sentence S)> Entries() =>
        typeof(Sentences).GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(Sentence)).Select(f => (f.Name, (Sentence)f.GetValue(null)!));

    public static IEnumerable<object[]> Codes() => Entries().Select(e => new object[] { e.S.Code });

    // probe: {code}: the text, holes filled, still states every claim phrase its entry declares, or says why it declares none
    [Theory]
    [MemberData(nameof(Codes))]
    public void EachSentenceStatesItsClaims(string code)
    {
        var s = Entries().Single(e => e.S.Code == code).S;
        var text = s.Fill(s.Holes().Select(h => (h, (object?)"X")).ToArray());
        if (s.NoClaims is { } why) { Assert.Empty(s.Claims); Assert.False(string.IsNullOrWhiteSpace(why)); return; }
        Assert.NotEmpty(s.Claims);
        foreach (var claim in s.Claims) Assert.Contains(claim, text);
    }

    // probe: codes are unique and snake_case, across the catalogue and the error codes
    [Fact]
    public void CodesAreUniqueAndSnakeCase()
    {
        var errors = typeof(ErrorCodes).GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!);
        var all = Entries().Select(e => e.S.Code).Concat(errors).ToList();
        Assert.Empty(all.GroupBy(c => c).Where(g => g.Count() > 1 && !IsShared(g.Key)).Select(g => g.Key));
        Assert.All(all, c => Assert.Matches("^[a-z][a-z0-9_]*[a-z0-9]$", c));
    }

    /// <summary>A code both a catalogue entry and an error code: the error's text IS the catalogue's.</summary>
    static bool IsShared(string code) => code is ErrorCodes.FormatTextRefused or ErrorCodes.FormatUnknown;

    // probe: a hole left unfilled, or a value for no hole, throws rather than writing a half sentence
    [Fact]
    public void AHoleLeftOrInventedThrows()
    {
        Assert.Throws<ArgumentException>(() => Sentences.AcknowledgeInPlace.Fill());
        Assert.Throws<ArgumentException>(() => Sentences.ModAlreadyActive.Fill(("plugin", "X.esp")));
    }
}

/// <summary>D3: a result member under an identity name (or a role prefix of one) has the identity's type, never a raw string.</summary>
public sealed class IdentityRuleTests
{
    /// <summary>Every member of <paramref name="t"/> and the result types it reaches, whose name is an identity's but whose type is not that identity's.</summary>
    internal static List<string> Violations(Type t, HashSet<Type>? seen = null)
    {
        seen ??= new();
        var bad = new List<string>();
        if (!seen.Add(t)) return bad;
        foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var name = ResultJson.Name(p);
            var inner = Element(p.PropertyType);
            if (IdentityKeys.Required(name) is { } need && inner != need) bad.Add($"{t.Name}.{p.Name} ({name}) is {inner.Name}, not {need.Name}");
            if (typeof(IResultPart).IsAssignableFrom(inner)) bad.AddRange(Violations(inner, seen));
        }
        return bad;
    }

    /// <summary>A member's element type: through a nullable and a list.</summary>
    static Type Element(Type t)
    {
        if (Nullable.GetUnderlyingType(t) is { } u) return u;
        if (t != typeof(string) && t.GetInterfaces().Append(t).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>)) is { } e)
            return Element(e.GetGenericArguments()[0]);
        return t;
    }

    sealed record BadRow(string Formid, string? OutputPath) : IResultPart;

    // probe: a result type holding a raw string under an identity name fails the rule
    [Fact]
    public void ARawStringUnderAnIdentityNameFails() =>
        Assert.Equal(new[] { "BadRow.Formid (formid) is String, not FormIdValue" }, Violations(typeof(BadRow)));

    // probe: every result type in the server keeps the rule
    [Fact]
    public void EveryResultTypeKeepsTheRule()
    {
        var types = ToolSurface.Assembly.GetTypes().Where(t => typeof(IResultPart).IsAssignableFrom(t) && !t.IsInterface).ToList();
        Assert.Contains(typeof(RemovedRow), types);
        Assert.Empty(types.SelectMany(t => Violations(t)));
    }

    // probe: each identity type is written as its string, an EditorID that is absent as null
    [Fact]
    public void EachIdentityIsWrittenAsItsString()
    {
        Assert.Equal("\"013255:Skyrim.esm\"", ResultJson.Of(new FormIdValue("013255:Skyrim.esm")));
        Assert.Equal("null", ResultJson.Of(EditorIdValue.Of("")));
        Assert.Equal("\"meshes/a/b.nif\"", ResultJson.Of(DataPath.Of(@"meshes\a\b.nif")));
        Assert.Equal("ARMO", new RecordTypeName("Armor").Signature);
        Assert.Null(new RecordTypeName("NoSuchRecordType").Signature);
    }
}

/// <summary>The one writer (D1, D4) on built documents: page, cut, file, the envelope, the encoder.</summary>
public sealed class ResultWriterTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-writer-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    sealed record Head(string Label) : IResultPart;
    sealed record Row(FormIdValue Formid, int N) : IResultPart;
    sealed record NextHead(IReadOnlyList<NextCall> Next) : IResultPart;

    static readonly OrderStamp Stamp = new("e2-0011223344556677", Array.Empty<string>());

    TypedDocument<Head, Row> Doc(int rows, int cap, Page? page = null, IReadOnlyList<Note>? notes = null, OrderStamp? stamp = null) =>
        new("housecarl_probe", new Envelope(true, stamp ?? Stamp, notes ?? []), new Head("h"), [],
            new RowList<Row>("rows", Enumerable.Range(0, rows).Select(i => new Row(new FormIdValue($"{i:X6}:A.esp"), i)).ToList(), "formid",
                             [new("probe", "1")]), cap, _dir, new Accounting(rows, 0), page,
            page is null ? null : new Dictionary<string, object?> { ["formids"] = new[] { "x" } });

    // probe: a page short of the total gives the next page as a next call and writes no file
    [Fact]
    public void APageGivesTheNextPageAsANextCall()
    {
        var r = TypedResult.Root(Doc(3, 0, new Page(10, 3, 20)).Render([]));
        Assert.Equal(new[] { "ok", "epoch", "notes", "page", "next" }, r.EnumerateObject().Select(p => p.Name).Take(5));
        Assert.Equal(20, r.GetProperty("page").GetProperty("total").GetInt32());
        var next = Assert.Single(TypedResult.Next(r));
        Assert.Equal(("next_page", 13, 3), (next.GetProperty("code").GetString(),
            next.GetProperty("args").GetProperty("offset").GetInt32(), next.GetProperty("args").GetProperty("limit").GetInt32()));
        Assert.False(r.TryGetProperty("cut", out _));
        Assert.False(Directory.Exists(_dir));
    }

    // probe: the last page gives no next call
    [Fact]
    public void TheLastPageGivesNoNextCall() =>
        Assert.Empty(TypedResult.Next(TypedResult.Root(Doc(3, 0, new Page(17, 3, 20)).Render([]))));

    // probe: a cut writes every row to a result artifact the cut names, and keeps only whole rows inline
    [Fact]
    public void ACutWritesEveryRowToTheFileItNames()
    {
        var whole = Doc(50, 0).Render([]);
        var raw = Doc(50, whole.Length / 2).Render([]);
        var cut = TypedResult.Root(raw).GetProperty("cut");
        Assert.True(raw.Length <= whole.Length / 2);
        Assert.Equal(whole.Length, cut.GetProperty("fits_at").GetInt32());
        Assert.Equal("rows_cut_to_file", cut.GetProperty("reason").GetProperty("code").GetString());
        var lines = File.ReadAllLines(cut.GetProperty("file").GetString()!);
        Assert.Equal("formid", TypedResult.Root(lines[0]).GetProperty("identity").GetString());
        Assert.Equal(Enumerable.Range(0, 50).Select(i => $"{i:X6}:A.esp"),
                     lines.Skip(1).Select(l => TypedResult.Root(l).GetProperty("formid").GetString()));   // every row, in the answer's order
    }

    // probe: at every cap, "below this answer without its rows" is said only when a cut keeping no row would not fit
    // either, and every other cut fits its cap, up to the first cap that keeps a row
    [Fact]
    public void TheBelowReasonIsSaidOnlyWhenNoCutFits()
    {
        int whole = Doc(40, 0).Render([]).Length;
        for (int cap = 1; cap < whole; cap++)
        {
            var raw = Doc(40, cap).Render([]);
            var reason = TypedResult.Root(raw).GetProperty("cut").GetProperty("reason");
            if (reason.GetProperty("code").GetString() != "rows_cut_below_fixed_part") { Assert.True(raw.Length <= cap, $"max_chars={cap}: {raw.Length}"); if (TypedResult.Root(raw).GetProperty("cut").GetProperty("shown").GetInt32() > 0) break; continue; }
            // the same answer with the to-file reason, shown 0, in place of the below one
            int toFile = raw.Length - ResultJson.Of(Sentences.RowsCutBelowFixedPart.Note(("max_chars", cap), ("total", 40))).Length
                                    + ResultJson.Of(Sentences.RowsCutToFile.Note(("max_chars", cap), ("shown", 0), ("total", 40))).Length;
            Assert.True(toFile > cap, $"max_chars={cap} said below, but a cut keeping no row is {toFile}");
        }
    }

    // probe: past the file row ceiling no file is written and the cut says so
    [Fact]
    public void PastTheRowCeilingNoFileIsWrittenAndTheCutSaysSo()
    {
        var cut = TypedResult.Root((Doc(5, 100) with { FileRowCeiling = 4 }).Render([])).GetProperty("cut");
        Assert.Equal(JsonValueKind.Null, cut.GetProperty("file").ValueKind);
        Assert.Equal("rows_cut_file_too_costly", cut.GetProperty("reason").GetProperty("code").GetString());
        Assert.False(Directory.Exists(_dir));
    }

    // probe: a file that cannot be written is named in the cut's reason, never a silent null
    [Fact]
    public void AFileThatCannotBeWrittenIsNamed()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dir)!);
        File.WriteAllText(_dir, "a file where the results folder should be");
        try
        {
            var cut = TypedResult.Root(Doc(5, 100).Render([])).GetProperty("cut");
            Assert.Equal(JsonValueKind.Null, cut.GetProperty("file").ValueKind);
            Assert.Equal("rows_cut_file_failed", cut.GetProperty("reason").GetProperty("code").GetString());
        }
        finally { File.Delete(_dir); }
    }

    // probe: the lead notes come first, then the degraded-order note with the excluded plugins beside the epoch, then the tool's
    [Fact]
    public void TheLeadAndTheDegradedOrderComeFirstInNotes()
    {
        var degraded = new OrderStamp("e2-00", new[] { "Lost.esp" });
        var r = TypedResult.Root(Doc(1, 0, notes: [new Note("tool_note", "t")], stamp: degraded).Render([new Note("order_note", "o")]));
        Assert.Equal(new[] { "order_note", "order_degraded", "tool_note" }, TypedResult.NoteCodes(r));
        Assert.Equal(new[] { "Lost.esp" }, r.GetProperty("excluded_plugins").EnumerateArray().Select(e => e.GetString()));
    }

    // probe: a head member that reuses an envelope name is a bug, refused rather than written twice
    [Fact]
    public void AHeadMemberReusingAnEnvelopeNameThrows() =>
        Assert.Throws<InvalidOperationException>(() =>
            new TypedDocument<NextHead, Row>("housecarl_probe", new Envelope(true, null, []), new NextHead([]), [], null, 0, _dir).Render([]));

    // probe: an apostrophe, < and > are written as themselves; a double quote is still escaped
    [Fact]
    public void TheEncoderWritesApostrophesAndAnglesAsThemselves()
    {
        var raw = Doc(0, 0, notes: [new Note("n", "it's <a> \"b\"")]).Render([]);
        Assert.Contains("it's <a> \\\"b\\\"", raw);
    }
}

/// <summary>D5 on the transports: each error kind that came back as plain text under format=json is the coded error
/// document, and on a moved tool always.</summary>
public sealed class ErrorEnvelopeTests
{
    // probe: the Guard's named refusal on the moved tool is the coded error
    [Fact]
    public void TheGuardsNamedRefusalOnTheMovedToolIsCoded()
    {
        static ToolAnswer Refuse(ToolCall _) => throw new GameLanguageRefusedException("the language is refused.");
        var (text, refused) = TypedAnswerTests.Answer(() => Guard.Tool(ToolNames.Remove, Refuse));
        Assert.True(refused, text);
        var e = TypedResult.Error(text);
        Assert.Equal((ErrorCodes.GameLanguageRefused, "the language is refused.", (string?)null), e);
    }

    // probe: the Guard's internal failure on the moved tool is the coded error
    [Fact]
    public void TheGuardsInternalFailureOnTheMovedToolIsCoded()
    {
        static ToolAnswer Boom(ToolCall _) => throw new InvalidOperationException("boom");
        var e = TypedResult.Error(TypedAnswerTests.Answer(() => Guard.Tool(ToolNames.Remove, Boom)).Text);
        Assert.Equal(ErrorCodes.InternalFailure, e.Code);
        Assert.StartsWith($"{ToolNames.Remove} failed unexpectedly — InvalidOperationException: boom.", e.Text);
    }

    // probe: each of the Guard's named refusals on the moved tool rides under its own code
    [Theory]
    [InlineData(ErrorCodes.ProfileUnreadable)]
    [InlineData(ErrorCodes.FileHeldOpen)]
    [InlineData(ErrorCodes.ExplicitRootRefused)]
    public void EachNamedGuardRefusalHasItsOwnCode(string code)
    {
        Exception ex = code switch
        {
            ErrorCodes.ProfileUnreadable => new ProfileUnreadableException("plugins.txt", new IOException("held")),
            ErrorCodes.FileHeldOpen => new FileHeldOpenException("A.esp", new IOException("held")),
            _ => new ExplicitRootRefusedException("the root is not a folder."),
        };
        ToolAnswer Refuse(ToolCall _) => throw ex;
        Assert.Equal(code, TypedResult.Error(TypedAnswerTests.Answer(() => Guard.Tool(ToolNames.Remove, Refuse)).Text).Code);
    }

    // probe: a file the call relied on changed on disk mid-call: the moved tool's refusal is order_changed_mid_call
    [Fact]
    public void AMidCallChangeOnTheMovedToolIsCoded()
    {
        var file = Path.Combine(Path.GetTempPath(), "hc-midcall-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(file, "before");
        try
        {
            ToolAnswer Change(ToolCall _)
            {
                MidCallChange.Open(file, () => 0);
                File.WriteAllText(file, "changed during the call");
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5));
                try { MidCallChange.Open(file, () => 0); } catch (LoadOrderChangedMidCallException) { }
                return ToolAnswer.Served("{}");
            }
            var (text, refused) = TypedAnswerTests.Answer(() => Guard.Tool(ToolNames.Remove, Change));
            Assert.True(refused, text);
            Assert.Equal(ErrorCodes.OrderChanged, TypedResult.Error(text).Code);
        }
        finally { File.Delete(file); }
    }

    // probe: an input past 200 characters is its first 200 and then "…"; one of 200 is itself
    [Fact]
    public void AnInputPastTheCapIsCutAndMarked()
    {
        string Input(string input) => TypedResult.Error(ErrorAnswer.Render(ErrorCodes.FormidMalformed, "bad.", input, null)).Input!;
        Assert.Equal(new string('a', 200) + "…", Input(new string('a', 250)));
        Assert.Equal(new string('a', 200), Input(new string('a', 200)));
        Assert.Equal(new string('a', 199) + "…", Input(new string('a', 199) + "\U0001F600" + "tail"));   // a pair across the cap goes whole
    }

    sealed record ProbeHead(string Label) : IResultPart;

    /// <summary>The moved tool's answer through Guard, on a call whose order carries a note.</summary>
    static JsonElement WithOrderNote(ToolAnswer answer)
    {
        ToolAnswer Body(ToolCall call)
        {
            call.Context.HoldPin(null!, new CallContext.CallBuild(default, null, null, "Default", "the order note."));
            return answer;
        }
        return TypedResult.Root(TypedAnswerTests.Answer(() => Guard.Tool(ToolNames.Remove, Body)).Text);
    }

    // probe: the order's note is the first note of the moved tool's typed answer and of its error, never a member ahead of ok
    [Fact]
    public void TheOrderNoteIsTheFirstNoteNeverAMember()
    {
        var typed = WithOrderNote(ToolAnswer.Typed(new TypedDocument<ProbeHead, ProbeHead>(ToolNames.Remove,
            new Envelope(true, null, [new Note("tool_note", "t")]), new ProbeHead("h"), [], null, 0, "")));
        var error = WithOrderNote(ToolAnswer.Error(ErrorCodes.FormidsEmpty, "formids= is empty.", "formids"));
        foreach (var r in new[] { typed, error })
        {
            Assert.Equal("ok", r.EnumerateObject().First().Name);
            Assert.False(r.TryGetProperty("order_note", out _));
            Assert.Equal("order_note", TypedResult.NoteCodes(r)[0]);
        }
    }

    // probe: the Guard's refusal on an unmoved tool is the coded error when the call asked for json, and text when not
    [Fact]
    public void TheGuardsRefusalFollowsTheCallsFormatOnAnUnmovedTool()
    {
        static ToolAnswer Refuse(ToolCall _) => throw new GameLanguageRefusedException("the language is refused.");
        string AskedJson() => Task.Run(() => { CallVerdict.Begin(json: true); return Guard.Tool("housecarl_probe", Refuse); }).Result;
        Assert.Equal(ErrorCodes.GameLanguageRefused, TypedResult.Error(AskedJson()).Code);
        Assert.Equal("error: the language is refused.", TypedAnswerTests.Answer(() => Guard.Tool("housecarl_probe", Refuse)).Text);
    }
}

/// <summary>D5 through the real server: argument binding and the config prompt under format=json.</summary>
[Collection("server")]
[Trait("tier", "stdio")]
public sealed class ErrorEnvelopeWireTests(ServerFixture s)
{
    // probe: an argument-binding refusal on an unmoved tool under format=json is the coded error naming the parameter
    [Fact]
    public void ABindingRefusalUnderFormatJsonIsCoded()
    {
        var r = s.Call(ToolNames.Apply, """{"format":"json","nosuch":1}""");
        Assert.True(r.IsError, r.Describe());
        Assert.Equal((ErrorCodes.UnknownParameter, "nosuch"), (TypedResult.Error(r.Text).Code, TypedResult.Error(r.Text).Input));
        Assert.StartsWith("error: ", s.Call(ToolNames.Apply, """{"nosuch":1}""").Text);
    }

    // probe: the config prompt on a tool whose prompt was text-only is the coded error under format=json
    [Fact]
    public void TheConfigPromptUnderFormatJsonIsCoded()
    {
        var r = s.Call(ToolNames.Records, """{"format":"json"}""");
        Assert.True(r.IsError, r.Describe());
        var e = TypedResult.Error(r.Text);
        Assert.Equal(ErrorCodes.Mo2NotConfigured, e.Code);
        Assert.Contains(ServerFixture.ConfigPrompt, e.Text);
    }

    // probe: the moved tool's config prompt reaches the client as isError and the coded error
    [Fact]
    public void TheMovedToolsConfigPromptIsCodedOnTheWire()
    {
        var r = s.Call(ToolNames.Remove, "{}");
        Assert.True(r.IsError, r.Describe());
        Assert.Equal(ErrorCodes.Mo2NotConfigured, TypedResult.Error(r.Text).Code);
    }
}
