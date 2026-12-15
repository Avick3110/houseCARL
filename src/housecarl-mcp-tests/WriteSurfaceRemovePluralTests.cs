using HousecarlMcp;
using Xunit;
using static HousecarlMcpTests.WriteSurfaceReads;

namespace HousecarlMcpTests;

/// <summary>housecarl_remove is plural: many records drop in one re-serialize, all-or-nothing. Migrated from
/// write-surface-guard's remove arm.</summary>
[Trait("tier", "integration")]
public sealed class WriteSurfaceRemovePluralTests : IClassFixture<WriteSurfaceWorld>
{
    readonly WriteSurfaceWorld _w;
    public WriteSurfaceRemovePluralTests(WriteSurfaceWorld w) => _w = w;

    /// <summary>Three keywords authored into one fresh patch; returns its path and the allocated FormIDs.</summary>
    (string path, List<string> ids) ThreeInOnePatch(string stem)
    {
        var made = CreateTools.Create(_w.Svc, patch: stem, records: Json($$"""
            [{"record_type":"Keyword","editorid":"{{stem}}A"},
             {"record_type":"Keyword","editorid":"{{stem}}B"},
             {"record_type":"Keyword","editorid":"{{stem}}C"}]
            """));
        var path = _w.ArtifactPathFrom(made);
        Assert.NotNull(path);
        return (path!, FormIdsFrom(made));
    }

    // probe: remove arm fixture: three records authored, their allocated FormIDs reported back
    [Fact]
    public void CreateReportsTheAllocatedFormIds()
    {
        var (path, ids) = ThreeInOnePatch("W2RmF");
        Assert.Equal(3, ids.Count);
        Assert.Equal(3, EditorIdsIn(path).Count(e => e.StartsWith("W2RmF", StringComparison.Ordinal)));
    }

    // probe: MANY records drop in ONE re-serialize (the recovered engine capability): 2 gone, the third stands
    [Fact]
    public void ManyRecordsDropInOneCall()
    {
        var (path, ids) = ThreeInOnePatch("W2RmM");
        var r = TypedResult.Served(RemoveTools.Remove(_w.Svc, formids: new[] { ids[0], ids[1] }, into: Path.GetFileName(path)));
        Assert.Equal(("removed", 2), (r.GetProperty("outcome").GetString(), r.GetProperty("total_removed").GetInt32()));
        var left = EditorIdsIn(path);
        Assert.DoesNotContain("W2RmMA", left);
        Assert.DoesNotContain("W2RmMB", left);
        Assert.Contains("W2RmMC", left);
    }

    // probe: all-or-nothing: one not-carried target refuses the whole call and NOTHING is removed
    [Fact]
    public void OneNotCarriedTargetRemovesNothing()
    {
        var (path, ids) = ThreeInOnePatch("W2RmN");
        var (code, text, input) = TypedResult.Error(RemoveTools.Remove(_w.Svc, formids: new[] { ids[2], _w.SubjectFid }, into: Path.GetFileName(path)));
        Assert.Equal(HousecarlMcp.Results.ErrorCodes.RecordNotCarried, code);
        Assert.Equal(_w.SubjectFid, input);
        Assert.Contains("not carried by patch", text);
        Assert.Contains("W2RmNC", EditorIdsIn(path));
    }

    // probe: formids=[] is refused by name (a set of one is the minimum, not zero)
    [Fact]
    public void EmptyFormidsIsRefused()
    {
        var (path, _) = ThreeInOnePatch("W2RmE");
        var (code, _, input) = TypedResult.Error(RemoveTools.Remove(_w.Svc, formids: Array.Empty<string>(), into: Path.GetFileName(path)));
        Assert.Equal(HousecarlMcp.Results.ErrorCodes.FormidsEmpty, code);
        Assert.Equal("formids", input);
    }
}
