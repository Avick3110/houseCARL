using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>A scan row's EditorID is the copy where= judged, whichever pole displays its fields: the master scopes the
/// renamed armor under its old name, the winning override renames it, and a projected <c>EditorID</c> field reads
/// the display pole like every field (#1470).</summary>
[Collection("records")]
[Trait("tier", "integration")]
public sealed class RecordsScanIdentityTests : RecordsTestBase
{
    public RecordsScanIdentityTests(RecordsFixture f) : base(f) { }

    const string Old = RecordsWorld.RenamedArmorOldEid, New = RecordsWorld.RenamedArmorNewEid;

    /// <summary>The master-scoped scan for the renamed armor by its master name.</summary>
    string Scoped(string? fieldsSource = "winner", string? whereSource = null, string? format = null,
                  RecordsTools.RecordsProject? project = null, string where = $"editorid = {Old}") =>
        RecordsTools.Records(Svc, plugins: Scope(W.MasterName), types: new[] { "ARMO" }, where: new[] { where },
                             where_source: whereSource, fields_source: fieldsSource, format: format,
                             project: project ?? Fields("EditorID"));

    [Fact]
    public void Text_TheRowIsNamedByTheScopedCopy_TheFieldsAreTheWinners()
    {
        var r = Scoped();
        Served(r, $"editorid={Old}", $"fields (from {W.OverrideName})", $"EditorID = {New}");
        Assert.DoesNotContain($"editorid={New}", r);
    }

    [Fact]
    public void Json_TheMatchEditorIdIsTheScopedCopys()
    {
        var m = Je(Scoped(format: "json")).GetProperty("matches")[0];
        Assert.Equal(Old, m.GetProperty("editorid").GetString());
        Assert.Contains(New, m.ToString());   // the projected field, off the winner
    }

    [Fact]
    public void Dense_TheEditorIdColumnIsTheScopedCopys()
    {
        var row = Je(Scoped(format: "dense")).GetProperty("rows")[0];
        Assert.Equal(Old, row[2].GetString());
        Assert.Equal(New, row[3].GetString());
    }

    [Fact]
    public void BodyLane_EverythingIsNamedByTheScopedCopy_TheDumpIsTheWinners()
    {
        var r = Scoped(project: new RecordsTools.RecordsProject { form = "everything" });
        Served(r, $"editorid={Old}", $"EditorID = {New}");
        Assert.DoesNotContain($"editorid={New}", r);
    }

    [Theory]
    [InlineData("rows", "Keywords")]
    [InlineData("fields", "Keywords[*]")]
    public void BodyLane_RowsAndAQuantifiedFieldAreNamedByTheScopedCopy(string form, string field)
    {
        var r = Scoped(project: new RecordsTools.RecordsProject { form = form, fields = new[] { field } });
        Served(r, "bodies for the 1-row window", $"editorid={Old}", $"fields (from {W.OverrideName})");
        Assert.DoesNotContain($"editorid={New}", r);
    }

    [Fact]
    public void ReverseSplit_MatchedOnTheWinner_TheRowIsNamedByTheWinner_TheFieldsAreTheScopedCopys()
    {
        var r = Scoped(fieldsSource: null, whereSource: "winner", where: $"editorid = {New}");
        Served(r, $"editorid={New}", $"fields (from {W.MasterName})", $"EditorID = {Old}");
        Assert.DoesNotContain($"editorid={Old}", r);
    }

    [Fact]
    public void BothPolesTheWinner_TheRowAndTheFieldsAreTheWinners()
    {
        var r = Scoped(whereSource: "winner", where: $"editorid = {New}");
        Served(r, $"editorid={New}", $"EditorID = {New}");
        Assert.DoesNotContain(Old, r);
    }

    [Fact]
    public void NoSplit_TheScopedRowIsUnchanged()
    {
        var r = Scoped(fieldsSource: null);
        Served(r, $"editorid={Old}", $"EditorID = {Old}");
        Assert.DoesNotContain(New, r);
    }

    [Fact]
    public void SummaryRows_StillTheMatchedCopysName() =>
        Assert.Contains(Old, Scoped(project: Form("summary")));
}
