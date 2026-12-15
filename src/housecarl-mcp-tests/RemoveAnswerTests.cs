using System.Reflection;
using System.Text.Json;
using HousecarlMcp;
using HousecarlMcp.Results;
using Xunit;
using static HousecarlMcpTests.WriteSurfaceReads;

namespace HousecarlMcpTests;

/// <summary>housecarl_remove's one typed answer: every fact a member, every sentence a coded note, errors the D5
/// document, the consent prompt a served answer whose next call is the acknowledged one.</summary>
[Trait("tier", "integration")]
public sealed class RemoveAnswerTests : IClassFixture<WriteSurfaceWorld>
{
    readonly WriteSurfaceWorld _w;
    public RemoveAnswerTests(WriteSurfaceWorld w) => _w = w;

    (string File, List<string> Ids) Keywords(string stem, int n)
    {
        var recs = string.Join(",", Enumerable.Range(0, n).Select(i => $$"""{"record_type":"Keyword","editorid":"{{stem}}{{i:D2}}"}"""));
        var made = CreateTools.Create(_w.Svc, patch: stem, records: Json("[" + recs + "]"));
        var path = _w.ArtifactPathFrom(made);
        Assert.NotNull(path);
        return (Path.GetFileName(path!), FormIdsFrom(made));
    }

    // probe: an into= removal answers every fact as a member: the file, its folder, its size, what remains, its masters, the rows
    [Fact]
    public void AnIntoRemovalAnswersEveryFactAsAMember()
    {
        var (file, ids) = Keywords("RaInto", 2);
        var raw = RemoveTools.Remove(_w.Svc, formids: new[] { ids[0] }, into: file);
        var r = TypedResult.Served(raw);

        Assert.Equal("removed", r.GetProperty("outcome").GetString());
        Assert.Equal("into", r.GetProperty("lane").GetString());
        Assert.Equal(file, r.GetProperty("plugin").GetString());
        Assert.EndsWith(file, r.GetProperty("output_path").GetString());
        Assert.Equal(Path.GetFileName(Path.GetDirectoryName(r.GetProperty("output_path").GetString())), r.GetProperty("mod").GetString());
        Assert.True(r.GetProperty("bytes").GetInt64() > 0);
        Assert.Equal(1, r.GetProperty("remaining_records").GetInt32());
        Assert.Equal(JsonValueKind.Array, r.GetProperty("masters").ValueKind);
        Assert.Equal(1, r.GetProperty("total_removed").GetInt32());
        var row = Assert.Single(TypedResult.Rows(r, "removed"));
        Assert.Equal((ids[0], "RaInto00", "Keyword", "KYWD"),
                     (row.GetProperty("formid").GetString(), row.GetProperty("editorid").GetString(),
                      row.GetProperty("type").GetString(), row.GetProperty("signature").GetString()));
        Assert.Equal(new[] { "write_note", "resort_if_winner_changed" }, TypedResult.NoteCodes(r));
        Assert.Empty(TypedResult.Next(r));
        Assert.Equal(1, r.GetProperty("accounting").GetProperty("rows").GetInt32());
        Assert.False(r.TryGetProperty("cut", out _));
        Assert.Equal(JsonValueKind.String, r.GetProperty("epoch").ValueKind);
    }

    // probe: the answer is compact JSON with one row per line, envelope first, cut and accounting last
    [Fact]
    public void TheAnswerIsCompactWithOneRowPerLineAndTheEnvelopeFirst()
    {
        var (file, ids) = Keywords("RaShape", 3);
        var raw = RemoveTools.Remove(_w.Svc, formids: ids.ToArray(), into: file);
        var names = TypedResult.Root(raw).EnumerateObject().Select(p => p.Name).ToList();

        Assert.Equal(new[] { "ok", "epoch", "notes", "next" }, names.Take(4));
        Assert.Equal("accounting", names[^1]);
        Assert.Equal(3, raw.Split('\n').Length - 1);
        Assert.DoesNotContain("\n ", raw);
    }

    // probe: removing the last record says the patch is now empty, under its code
    [Fact]
    public void RemovingTheLastRecordSaysThePatchIsEmpty()
    {
        var (file, ids) = Keywords("RaEmpty", 1);
        var r = TypedResult.Served(RemoveTools.Remove(_w.Svc, formids: ids.ToArray(), into: file));
        Assert.Equal(0, r.GetProperty("remaining_records").GetInt32());
        Assert.Equal(new[] { "write_note", "patch_now_empty" }, TypedResult.NoteCodes(r));
    }

    // probe: format=text is refused in one line saying the tool answers JSON; another value is refused as unknown; json changes nothing
    [Fact]
    public void FormatTextIsRefusedAndJsonChangesNothing()
    {
        var text = TypedResult.Error(RemoveTools.Remove(_w.Svc, formids: new[] { _w.SubjectFid }, format: "text"));
        Assert.Equal((ErrorCodes.FormatTextRefused, "format"), (text.Code, text.Input));
        Assert.DoesNotContain('\n', text.Text);
        Assert.Equal(ErrorCodes.FormatUnknown, TypedResult.Error(RemoveTools.Remove(_w.Svc, formids: new[] { _w.SubjectFid }, format: "xml")).Code);
        Assert.Equal(RemoveTools.Remove(_w.Svc, formids: new[] { _w.SubjectFid }),
                     RemoveTools.Remove(_w.Svc, formids: new[] { _w.SubjectFid }, format: "JSON"));
    }

    // probe: an unknown format= is echoed as the caller spelled it, even when it looks like one of the sentence's holes
    [Fact]
    public void AnUnknownFormatIsEchoedAsSpelled()
    {
        var e = TypedResult.Error(RemoveTools.Remove(_w.Svc, formids: new[] { _w.SubjectFid }, format: "{tool}"));
        Assert.Equal(ErrorCodes.FormatUnknown, e.Code);
        Assert.Contains("format='{tool}'", e.Text);
    }

    // probe: format=json on a served removal answers the same document as no format=, on two twin patches
    [Fact]
    public void FormatJsonOnAServedRemovalChangesNothing()
    {
        var (a, idsA) = Keywords("RaFmtA", 2);
        var (b, idsB) = Keywords("RaFmtB", 2);
        var plain = RemoveTools.Remove(_w.Svc, formids: new[] { idsA[0] }, into: a);
        var json = RemoveTools.Remove(_w.Svc, formids: new[] { idsB[0] }, into: b, format: "json");
        static string Twin(string raw, string stem) =>
            System.Text.RegularExpressions.Regex.Replace(raw.Replace(stem, "RaFmtX"), @"""(ms|epoch)"":(\d+|""[^""]*"")", "\"$1\":0");
        Assert.Equal(Twin(plain, "RaFmtA"), Twin(json, "RaFmtB"));
    }

    // probe: the unconfigured-MO2 prompt is the coded error
    [Fact]
    public void TheUnconfiguredPromptIsCoded()
    {
        using var bare = LoadOrderService.WithInstance(null, 0, new UserConfigStore(Path.Combine(_w.Root, "ra-unconfigured.user.json")));
        Assert.Equal(ErrorCodes.Mo2NotConfigured, TypedResult.Error(RemoveTools.Remove(bare, formids: new[] { _w.SubjectFid }, into: "X.esp")).Code);
    }

    // probe: acknowledge= without in_place= is refused under its code, naming the parameter
    [Fact]
    public void AcknowledgeWithoutInPlaceIsCoded()
    {
        var e = TypedResult.Error(RemoveTools.Remove(_w.Svc, formids: new[] { _w.SubjectFid }, into: "X.esp", acknowledge: true));
        Assert.Equal((ErrorCodes.AcknowledgeWithoutInPlace, "acknowledge"), (e.Code, e.Input));
    }

    // probe: a runtime FormID refused at the write door rides under its own code, the plugin form in its text
    [Fact]
    public void ARuntimeFormIdIsCodedApartFromAMalformedOne()
    {
        var runtime = "00" + _w.SubjectFid[..6];   // the master loads first
        var e = TypedResult.Error(RemoveTools.Remove(_w.Svc, formids: new[] { runtime }, into: "X.esp"));
        Assert.Equal((ErrorCodes.FormidRuntimeRefused, runtime), (e.Code, e.Input));
        Assert.Contains(_w.SubjectFid, e.Text);
    }

    // probe: a runtime FormID pasted with its plugin rides under the same code, the six-digit plugin form in its text
    [Fact]
    public void AHybridFormIdIsCodedAsARuntimeOne()
    {
        var hybrid = "00" + _w.SubjectFid;   // eight runtime digits plus the plugin suffix
        var e = TypedResult.Error(RemoveTools.Remove(_w.Svc, formids: new[] { hybrid }, into: "X.esp"));
        Assert.Equal((ErrorCodes.FormidRuntimeRefused, hybrid), (e.Code, e.Input));
        Assert.Contains($"Write '{_w.SubjectFid}'", e.Text);
    }

    // probe: a result artifact (the file a cut writes) does not drive a removal: refused under its code, naming the file
    [Fact]
    public void AResultArtifactIsRefusedNamingTheFile()
    {
        var (file, ids) = Keywords("RaArt", 3);
        var cut = TypedResult.Served(RemoveTools.Remove(_w.Svc, formids: ids.ToArray(), into: file, max_chars: 100)).GetProperty("cut");
        var artifact = cut.GetProperty("file").GetString()!;
        var e = TypedResult.Error(RemoveTools.Remove(_w.Svc, formids: new[] { "@" + artifact }, into: file));
        Assert.Equal((ErrorCodes.FormidsArtifactRefused, artifact), (e.Code, e.Input));
    }

    // probe: the description lists every member the answer's types write
    [Fact]
    public void TheDescriptionNamesEveryAnswerKey()
    {
        var keys = new[] { typeof(RemovedHead), typeof(RemovedRow), typeof(ConsentHead), typeof(Cut), typeof(Accounting),
                           typeof(Note), typeof(NextCall), typeof(ErrorBody) }
            .SelectMany(t => t.GetProperties()).Select(ResultJson.Name)
            .Concat(new[] { "ok", "epoch", "excluded_plugins", "notes", "next", "removed", "cut", "accounting", "error" })
            .Distinct().ToList();
        var missing = keys.Where(k => !System.Text.RegularExpressions.Regex.IsMatch(RemoveTools.AnswerKeys, $@"\b{k}\b")).ToList();
        Assert.Empty(missing);
        var tool = typeof(RemoveTools).GetMethod(nameof(RemoveTools.Remove))!.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!;
        Assert.Contains(RemoveTools.AnswerKeys, tool.Description);
    }
}

/// <summary>The in-place lane: the consent answer and an acknowledged removal, each on its own world, since consent is
/// recorded per plugin and an acknowledged removal rewrites the replacer.</summary>
[Trait("tier", "integration")]
public sealed class RemoveInPlaceAnswerTests : IDisposable
{
    readonly WriteSurfaceWorld _w = new();
    public void Dispose() => _w.Dispose();

    // probe: the consent prompt is served (not an error), a coded note, and its next call is the same call acknowledged
    [Fact]
    public void TheConsentAnswerIsServedAndItsNextIsTheAcknowledgedCall()
    {
        var (raw, refused) = TypedAnswerTests.Answer(() => RemoveTools.Remove(_w.Svc, formids: new[] { _w.SubjectFid }, in_place: _w.ReplacerName));
        Assert.False(refused, raw);
        var r = TypedResult.Served(raw);
        Assert.Equal(("needs_acknowledge", "in_place", _w.ReplacerName),
                     (r.GetProperty("outcome").GetString(), r.GetProperty("lane").GetString(), r.GetProperty("plugin").GetString()));
        Assert.Equal(Path.GetFullPath(_w.ReplacerPath), Path.GetFullPath(r.GetProperty("output_path").GetString()!));
        Assert.Equal(new[] { "in_place_consent" }, TypedResult.NoteCodes(r));
        var next = Assert.Single(TypedResult.Next(r));
        Assert.Equal(("acknowledge_in_place", ToolNames.Remove), (next.GetProperty("code").GetString(), next.GetProperty("tool").GetString()));
        var args = next.GetProperty("args");
        Assert.Equal(new[] { _w.SubjectFid }, args.GetProperty("formids").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(_w.ReplacerName, args.GetProperty("in_place").GetString());
        Assert.True(args.GetProperty("acknowledge").GetBoolean());
        Assert.False(args.TryGetProperty("max_chars", out _));   // the call set none
    }

    // probe: the consent's next call carries the max_chars= the call set, so following it keeps the asked cap
    [Fact]
    public void TheConsentsNextCarriesMaxChars()
    {
        var r = TypedResult.Served(RemoveTools.Remove(_w.Svc, formids: new[] { _w.SubjectFid }, in_place: _w.ReplacerName, max_chars: 5000));
        Assert.Equal(5000, Assert.Single(TypedResult.Next(r)).GetProperty("args").GetProperty("max_chars").GetInt32());
    }

    // probe: the consent's next call repeats formids= as the caller spelled it: an @file list stays the @file
    [Fact]
    public void TheConsentsNextRepeatsAnAtFileListAsSpelled()
    {
        var list = Path.Combine(_w.Root, "consent-formids.txt");
        File.WriteAllText(list, _w.SubjectFid + "\n");
        var r = TypedResult.Served(RemoveTools.Remove(_w.Svc, formids: new[] { "@" + list }, in_place: _w.ReplacerName));
        var args = Assert.Single(TypedResult.Next(r)).GetProperty("args");
        Assert.Equal(new[] { "@" + list }, args.GetProperty("formids").EnumerateArray().Select(e => e.GetString()));
    }

    // probe: an acknowledged in-place removal says the original was rewritten, the round trip held, the folder is active, and how to remove more
    [Fact]
    public void AnInPlaceRemovalSaysTheFileWasRewrittenAndHowToRemoveMore()
    {
        var r = TypedResult.Served(RemoveTools.Remove(_w.Svc, formids: new[] { _w.SubjectFid }, in_place: _w.ReplacerName, acknowledge: true));
        Assert.Equal(("removed", "in_place"), (r.GetProperty("outcome").GetString(), r.GetProperty("lane").GetString()));
        Assert.Equal(new[] { "in_place_rewritten", "round_trip_checked", "mod_already_active", "remove_more_in_place" },
                     TypedResult.NoteCodes(r));
        Assert.Equal(Path.GetFullPath(_w.ReplacerPath), Path.GetFullPath(r.GetProperty("output_path").GetString()!));
        Assert.Equal("W2Repl", r.GetProperty("mod").GetString());
        Assert.True(r.GetProperty("remaining_records").GetInt32() > 0);   // the replacer carries other records
        Assert.Equal(new[] { _w.MasterName }, r.GetProperty("masters").EnumerateArray().Select(m => m.GetString()));   // they still need the master
        Assert.Empty(TypedResult.Next(r));   // removing more needs formids= this answer cannot know: a note, not a call
        Assert.Contains(_w.ReplacerName, TypedResult.Note(r, "remove_more_in_place"));
        Assert.DoesNotContain("plugin_now_empty", TypedResult.NoteCodes(r));
    }
}
