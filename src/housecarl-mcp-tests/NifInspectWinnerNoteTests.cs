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

    // Unchanged: a mesh one source provides carries no note, though the copy read is the winner.
    [Fact]
    public void ASoleProvidersWinnerCarriesNoNote()
    {
        var root = Path.Combine(Path.GetTempPath(), "hc-nif-sole-winner-" + Guid.NewGuid().ToString("N"));
        try
        {
            var inst = Path.Combine(root, "inst");
            var (mods, prof) = NifSourceLaneInstance.Make(inst);
            NifSourceLaneInstance.Loose(Path.Combine(mods, "Only Mod"), W.FaceRel, NifInspectFixtures.BuildSyntheticSe());
            NifSourceLaneInstance.Profile(prof, Array.Empty<string>(), Array.Empty<string>(), new[] { "+Only Mod" });
            using var svc = LoadOrderService.WithInstance(inst, 0, new UserConfigStore(Path.Combine(root, "u.json")));

            var text = NifTools.NifInspect(svc, new[] { W.FaceRel });

            Assert.Contains("Only Mod", text);
            Assert.DoesNotContain(Note, text);
        }
        finally { try { Directory.Delete(root, true); } catch { /* temp cleanup best-effort */ } }
    }
}
