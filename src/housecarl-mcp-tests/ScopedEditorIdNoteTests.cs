using System.Text.Json;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>A plugins=-scoped zero on an EditorID where= says which copy's names were tested: the master scopes the
/// renamed armor under its old name, so asking for the winner's name finds nothing there (#1470).</summary>
[Collection("records")]
[Trait("tier", "integration")]
public sealed class ScopedEditorIdNoteTests : RecordsTestBase
{
    public ScopedEditorIdNoteTests(RecordsFixture f) : base(f) { }

    const string Note = RecordReads.ScopedEditorIdNote;

    string Scoped(string[] where, string? whereSource = null, string? format = null, bool definedIn = false, bool noTypes = false) =>
        RecordsTools.Records(Svc, plugins: new RecordsTools.RecordsScope { names = new[] { W.MasterName }, defined_in = definedIn },
                             types: noTypes ? null : new[] { "ARMO" }, where: where, where_source: whereSource, format: format);

    /// <summary>Every string value in a json or dense answer, so the note is matched unescaped.</summary>
    static IEnumerable<string> Strings(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => new[] { e.GetString()! },
        JsonValueKind.Array => e.EnumerateArray().SelectMany(Strings),
        JsonValueKind.Object => e.EnumerateObject().SelectMany(p => Strings(p.Value)),
        _ => Array.Empty<string>(),
    };

    [Theory]
    [InlineData("editorid = HcRecArmoWinnerName")]
    [InlineData("editorid startswith HcRecArmoWinner")]
    [InlineData("editorid contains WinnerNa")]
    [InlineData("editorid startswith HcRecArmo", "editorid contains Winner")]
    public void AScopedZeroOnTheWinnersNameCarriesTheNote(params string[] where)
    {
        var r = Scoped(where);
        Served(r, "0 match", Note);
        Assert.DoesNotContain("near miss", r);
        Assert.DoesNotContain(Fid(W.RenamedArmor), r);
    }

    [Fact]
    public void TheNoteNamesNoPluginNoFormIdAndNoNearMiss()
    {
        Assert.DoesNotContain(W.MasterName, Note);
        Assert.DoesNotContain(W.OverrideName, Note);
        Assert.DoesNotContain("near miss", Note);
        Assert.DoesNotContain(":", Note[5..]);   // past "note:", no FormID token
    }

    [Fact]
    public void ADefinedInScopeCarriesTheNote() =>
        Served(Scoped(new[] { $"editorid = {RecordsWorld.RenamedArmorNewEid}" }, definedIn: true), Note);

    [Fact]
    public void AScopeWithNoTypesCarriesTheNote() =>
        Served(Scoped(new[] { $"editorid = {RecordsWorld.RenamedArmorNewEid}" }, noTypes: true), Note);

    [Theory]
    [InlineData("json")]
    [InlineData("dense")]
    public void TheNoteRidesTheJsonAndDenseNotes(string format) =>
        Assert.Contains(Strings(Je(Scoped(new[] { $"editorid = {RecordsWorld.RenamedArmorNewEid}" }, format: format))),
                        s => s.Contains(Note, StringComparison.Ordinal));

    [Fact]
    public void AFieldOnlyScopedZeroGetsNoNote()
    {
        var r = Scoped(new[] { "Value > 900000" });
        Served(r, "0 match");
        Assert.DoesNotContain(Note, r);
    }

    [Fact]
    public void AScopedZeroUnderWhereSourceWinnerGetsNoNote()
    {
        var r = Scoped(new[] { $"editorid = {RecordsWorld.RenamedArmorOldEid}" }, whereSource: "winner");
        Served(r, "0 match");
        Assert.DoesNotContain(Note, r);
    }

    [Fact]
    public void AScopedScanThatMatchesGetsNoNote()
    {
        var r = Scoped(new[] { $"editorid = {RecordsWorld.RenamedArmorOldEid}" });
        Served(r, Fid(W.RenamedArmor));
        Assert.DoesNotContain(Note, r);
    }

    [Fact]
    public void AWinnerLaneZeroGetsNoNote() =>
        Assert.DoesNotContain(Note, RecordsTools.Records(Svc, types: new[] { "ARMO" }, where: new[] { "editorid = HcRecNoSuchArmorAnywhere" }));

    /// <summary>The note is a fixed sentence: the zero reads no group of the plugin that wins the renamed armor.</summary>
    [Fact]
    public void TheNoteReadsNoWinnerGroup()
    {
        int Reads() => Svc.Counters.GroupReads.Where(kv => kv.Key.Plugin == W.OverrideName).Sum(kv => kv.Value);
        int before = Reads();
        Served(Scoped(new[] { $"editorid = {RecordsWorld.RenamedArmorNewEid}" }), Note);
        Assert.Equal(before, Reads());
    }
}
