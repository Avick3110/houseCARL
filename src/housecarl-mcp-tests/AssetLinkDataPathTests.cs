using HousecarlCore;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>A path as a file names it, through the one door to the Data path the game opens: an ABSENT
/// <c>data\textures\…</c> or <c>data\meshes\…</c> path gets the verified hint naming its Data form, and nif_inspect's
/// paths section shows each slot's Data path and winner, the same answer a direct asset_status call gives.</summary>
[Trait("tier", "integration")]
public sealed class AssetLinkDataPathTests : IDisposable
{
    const string Tint = @"textures\actors\character\facegendata\facetint\guard.esp\00000001.dds";
    const string Head = @"textures\Actors\Character\Female\FemaleHead.dds";
    const string Msn = @"textures\actors\character\female\femalehead_msn.dds";
    const string Mesh = @"meshes\actors\guard\head.nif";
    const string Deep = @"meshes\actors\guard\deep.nif";
    const string DeepTex = @"textures\mymod\data\foo.dds";
    const string Foo = @"textures\foo.dds";

    // A folder named data below the first segment, kept, and one that would map onto an unrelated file if stripped.
    static readonly string[] DeepSlots = { DeepTex, @"mymod\data\textures\foo.dds", @"\" + Foo };

    // The three forms one FaceGen NIF carries, an absent slot the face shader reads (3, its detail map) and one no Data
    // path can be made of.
    static readonly string[] Slots =
    {
        @"Actors\Character\Female\FemaleHead.dds", Msn, "", @"textures\nowhere\ghost.dds", "", "",
        @"data\" + Tint, "", @"..\escape.dds",
    };

    // Spelt out rather than read off AssetPathHint, so the test compiles against a build without the door.
    const string DataPrefixSentence = @"A path a file names can start with data\, which is not part of a Data-relative path.";

    readonly PlaceInstance _p = new();
    readonly LoadOrderService _svc;

    public AssetLinkDataPathTests()
    {
        var mod = _p.Mod("GuardFace");
        foreach (var rel in new[] { Tint, Head, Msn, DeepTex, Foo, @"textures\actors\x\data\foo.dds" })
            PlaceInstance.Loose(mod, rel, "x"u8.ToArray());
        PlaceInstance.Loose(mod, Mesh, NifSetMeshes.Textured(Slots));
        PlaceInstance.Loose(mod, Deep, NifSetMeshes.Textured(DeepSlots));
        PlaceInstance.Loose(mod, @"meshes\armor\data\x.nif", NifSetMeshes.Textured());
        PlaceInstance.Loose(_p.Mod("LowerFace"), Head, "y"u8.ToArray());
        _p.Profile(Array.Empty<string>(), Array.Empty<string>(), new[] { "+GuardFace", "+LowerFace" });
        _svc = _p.Open();
    }

    public void Dispose() => _p.Dispose();

    [Fact]
    public void ADataPrefixedTexturePathSuggestsItsDataForm()
    {
        var s = _svc.AssetStatus(new[] { @"data\" + Tint }).Results[0];

        Assert.False(s.Hit!.Exists);
        Assert.Equal(new[] { Tint }, s.PrefixSuggestions);
    }

    [Fact]
    public void ADataPrefixedPathWhoseDataFormAlsoMissesSuggestsNothing()
    {
        var s = _svc.AssetStatus(new[] { @"data\textures\nowhere\ghost.dds" }).Results[0];

        Assert.False(s.Hit!.Exists);
        Assert.Empty(s.PrefixSuggestions ?? Array.Empty<string>());
    }

    [Fact]
    public void TheRenderedHintSaysDataIsDroppedNotThatARootIsMissing()
    {
        var rendered = AssetWire.Render(_svc.AssetStatus(new[] { @"data\" + Tint }), 20000);

        Assert.Contains("did you mean `" + Tint + "`", rendered, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(DataPrefixSentence, rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("relative to its root folder", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void PlaceNamesTheDataFormAndWhyOnADataPrefixedPath()
    {
        var o = _svc.PlaceAssets(new[] { new PlaceRequest(@"data\" + Tint, null) }, null, null).Results[0];

        Assert.False(o.Placed);
        Assert.Contains("Did you mean `" + Tint + "`? " + DataPrefixSentence, o.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ADataPrefixedMeshPathGetsTheMeshHint()
    {
        var r = _svc.NifInspect(new[] { @"data\" + Mesh }, null).Results[0];

        Assert.True(r.Absent);
        Assert.Contains("Did you mean `" + Mesh + "`? " + DataPrefixSentence, r.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ADataPrefixedMeshPathThatMissesNamesItsDataForm()
    {
        var r = _svc.NifInspect(new[] { @"data\meshes\nowhere\ghost.nif" }, null).Results[0];

        Assert.DoesNotContain("Did you mean", r.Error, StringComparison.Ordinal);
        Assert.Contains(@"`meshes\nowhere\ghost.nif`", r.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Model.File", r.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void EachSlotResolvesAsADirectAssetStatusCallOnItsDataPath()
    {
        var text = PathsSection();

        foreach (var (raw, data, exists) in new[]
        {
            (Slots[0], Head, true), (Msn, Msn, true), (Slots[6], Tint, true),
            (Slots[3], @"textures\nowhere\ghost.dds", false),
        })
        {
            var direct = _svc.AssetStatus(new[] { data }).Results[0].Hit!;
            Assert.Equal(exists, direct.Exists);
            var answer = direct.Exists ? $"WINS: \"{direct.Winner!.Source}\" (loose)" : "ABSENT";
            Assert.Contains(Site(raw) + data + "  " + answer + "\n", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ASlotTwoModsProvideNamesTheWinnerNotTheLowerMod()
    {
        Assert.Equal(2, _svc.AssetStatus(new[] { Head }).Results[0].Hit!.Providers.Count);
        Assert.Contains("data path: " + Head + "  WINS: \"GuardFace\" (loose)", PathsSection(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ASlotNoDataPathCanBeMadeOfIsItsOwnError()
    {
        var text = PathsSection();

        Assert.Contains(Site(Slots[8]) + "none — '" + Slots[8] + "' names no texture Data path: it has a '..' segment, "
            + @"or one of only dots or spaces. Give the path from textures\ on, as it sits under Data.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void SlotsAreNotResolvedUnlessThePathsSectionIsAsked()
    {
        var text = NifTools.NifInspect(_svc, paths: new[] { Mesh }, sections: "shapes");

        Assert.DoesNotContain("data path:", text, StringComparison.Ordinal);
        Assert.Null(_svc.NifInspect(new[] { Mesh }, null).Results[0].Links);
        Assert.Contains("data path: ", NifTools.NifInspect(_svc, paths: new[] { Mesh }, sections: "paths"), StringComparison.Ordinal);
    }

    [Fact]
    public void AFolderNamedDataBelowTheFirstSegmentStaysInTheSlotsDataPath()
    {
        var text = PathsSection(Deep);
        var winner = _svc.AssetStatus(new[] { DeepTex }).Results[0].Hit!.Winner!.Source;

        Assert.Contains(Site(DeepTex) + DeepTex + $"  WINS: \"{winner}\" (loose)\n", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Site(DeepSlots[1]) + @"textures\mymod\data\textures\foo.dds  ABSENT", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ASlotWithALeadingSeparatorResolvesAsAssetStatusDoesAndPrintsAsSpelt()
    {
        var text = PathsSection(Deep);
        var direct = _svc.AssetStatus(new[] { DeepSlots[2] }).Results[0].Hit!;

        Assert.True(direct.Exists);
        Assert.Contains(Site(DeepSlots[2]) + Foo + $"  WINS: \"{direct.Winner!.Source}\" (loose)", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ARootlessPathWithAFolderNamedDataGetsItsVerifiedRootForm()
    {
        Assert.Equal(new[] { @"textures\actors\x\data\foo.dds" }, _svc.AssetStatus(new[] { "actors/x/data/foo.dds" }).Results[0].PrefixSuggestions);
        Assert.Contains(@"Did you mean `meshes\armor\data\x.nif`?", _svc.NifInspect(new[] { @"armor\data\x.nif" }, null).Results[0].Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ALeadingOrDriveRootedDataFolderIsStillDropped()
    {
        // Pins unchanged behaviour.
        Assert.Equal(Foo, AssetDataPath.For(@"C:\Games\Skyrim\Data\textures\foo.dds", AssetLinkKind.Texture), ignoreCase: true);
        Assert.Equal(Foo, AssetDataPath.For(@"data\textures\foo.dds", AssetLinkKind.Texture), ignoreCase: true);
        Assert.Null(AssetDataPath.TryFor(@"data\SKSE\Plugins\CharGen\x.dds", AssetLinkKind.Texture));
    }

    /// <summary>The end of a link's site line and the start of its Data path line, as both link surfaces print them.</summary>
    static string Site(string raw) => ": `" + raw + "`\n      data path: ";

    string PathsSection(string mesh = Mesh) => NifWire.Render(_svc.NifInspect(new[] { mesh }, null, links: true),
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "paths" }, Array.Empty<string>(), 80_000);
}
