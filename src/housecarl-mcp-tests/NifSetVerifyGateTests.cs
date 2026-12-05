using Xunit;
using static HousecarlMcpTests.NifSetMeshes;

namespace HousecarlMcpTests;

/// <summary>The two write-verification gates fed a bad write directly, so each is proven to catch one rather than merely
/// pass: gate 1 (block content) a collateral change, gate 2 (read-back) a no-op. Migrated from the nif-set-guard probe.</summary>
[Trait("tier", "unit")]
public sealed class NifSetVerifyGateTests
{
    readonly byte[] _guard = Guard();

    // probe: "gate 1 REFUSES a collateral (non-expected-block) change"
    [Fact]
    public void BlockContentGateRefusesACollateralChange()
    {
        var (edited, shapeIdx, _) = TwoBlockEdit(_guard);
        Assert.Contains("should not have touched",
            NifService.VerifyBlockContent(_guard, edited, new HashSet<int> { shapeIdx }, expectHeader: false));
    }

    // probe: "gate 1 PASSES when both changed blocks are expected"
    [Fact]
    public void BlockContentGatePassesWhenBothChangedBlocksAreExpected()
    {
        var (edited, shapeIdx, childIdx) = TwoBlockEdit(_guard);
        Assert.Null(NifService.VerifyBlockContent(_guard, edited, new HashSet<int> { shapeIdx, childIdx }, expectHeader: false));
    }

    // #1471: gate 1 compares string VALUES apart from the blinded bytes, so a rename of an undeclared node, whose
    // blinded bytes do not change whatever the new name, is still caught.
    [Fact]
    public void BlockContentGateRefusesACollateralStringValueChange()
    {
        var nif = Load(_guard);
        nif.Blocks.OfType<NiflySharp.Blocks.NiNode>().First(n => n.Name?.String == "GuardChildA").Name = new NiflySharp.NiStringRef("GuardChildZ");
        var edited = Save(nif);
        int shapeIdx = BlockIndex(edited, b => b is NiflySharp.Blocks.BSTriShape s && s.Name?.String == "GuardShape");
        Assert.Contains("should not have touched",
            NifService.VerifyBlockContent(_guard, edited, new HashSet<int> { shapeIdx }, expectHeader: true));
    }

    // Pins unchanged behaviour: gate 1's footer compare, on a write whose only change is the root list.
    [Fact]
    public void BlockContentGateRefusesAChangedRootList()
    {
        int child = BlockIndex(_guard, b => b is NiflySharp.Blocks.NiNode n && n.Name?.String == "GuardChildA");
        Assert.Contains("changed the file footer",
            NifService.VerifyBlockContent(_guard, WithRoots(_guard, 0, child), new HashSet<int>(), expectHeader: false));
    }

    // Pins unchanged behaviour: gate 2's census check, on a write that adds a block.
    [Fact]
    public void ReadBackGateRefusesAChangedCensus()
    {
        var pre = NifService.Inspect(_guard).Inspect!;
        var nif = Load(_guard);
        nif.AddBlock(new NiflySharp.Blocks.NiNode { Name = new NiflySharp.NiStringRef("Added"), Flags_ui = 0xE, Scale = 1f });
        var edited = Save(nif, new NiflySharp.NifFileSaveOptions { SortBlocks = false, RemoveUnreferencedBlocks = false });
        Assert.Contains("block census changed", NifService.VerifyReadBack(edited, pre, [], out _));
    }

    // probe: "gate 2 REFUSES a no-op write (read-back != requested)"
    [Fact]
    public void ReadBackGateRefusesANoOpWrite()
    {
        var pre = NifService.Inspect(_guard).Inspect!;
        var err = NifService.VerifyReadBack(_guard, pre, new[] { new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: 0xABCDE) }, out _);
        Assert.Contains("did NOT take effect", err);
    }

    // probe: "gate 2 PASSES when read-back matches the request"
    [Fact]
    public void ReadBackGatePassesWhenTheValueIsPresent()
    {
        var pre = NifService.Inspect(_guard).Inspect!;
        Assert.Null(NifService.VerifyReadBack(_guard, pre, new[] { new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: 0x400000E) }, out _));
    }
}
