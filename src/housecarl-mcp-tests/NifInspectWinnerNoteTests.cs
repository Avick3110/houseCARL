using HousecarlCore;
using HousecarlMcp;
using Xunit;
using W = HousecarlMcpTests.NifSourceLaneWorld;

namespace HousecarlMcpTests;

/// <summary>#1498: nif_inspect's "the winner above was read" note prints only when the copy read is the winner, not
/// for a loser or an off-order copy source_provider= names.</summary>
[Trait("tier", "integration")]
public sealed class NifInspectWinnerNoteTests : IClassFixture<NifSourceLaneWorld>
{
    const string Note = "the winner above was read";

    readonly NifSourceLaneWorld _w;
    public NifInspectWinnerNoteTests(NifSourceLaneWorld w) => _w = w;

    string Inspect(string source = "") => NifTools.NifInspect(_w.Svc, new[] { W.FaceRel }, source_provider: source);

    [Fact]
    public void AnInOrderLoserCarriesNoWinnerNote()
    {
        var text = Inspect(W.BsaOnlyMod);

        Assert.Contains("read from:", text);
        Assert.Contains("more than one", Inspect());   // the mesh has two providers
        Assert.DoesNotContain(Note, text);
    }

    [Fact]
    public void AnUntickedModsCopyCarriesNoWinnerNote()
    {
        var text = Inspect(W.PrefixMod);

        Assert.Contains("NOT enabled in MO2", text);
        Assert.DoesNotContain(Note, text);
    }

    // Unchanged: the winner, however it is asked for, still carries the note.
    [Theory]
    [InlineData("")]
    [InlineData(AssetSourceChoice.WinnerToken)]
    [InlineData(W.LooseMod)]
    public void TheWinnerStillCarriesTheNote(string source)
        => Assert.Contains(Note, Inspect(source));
}
