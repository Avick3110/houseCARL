using HousecarlMcp;
using Xunit;
using static HousecarlMcpTests.NifSetMeshes;

namespace HousecarlMcpTests;

/// <summary>set_path with no texture_slot (#413): an asset-reference header string (a .tri, material or physics-xml
/// path) swaps in the string table, and the cases this form must not touch refuse by name. Migrated from the
/// nif-set-guard probe's header-string arm.</summary>
[Trait("tier", "unit")]
public sealed class NifSetHeaderStringTests
{
    const string Swapped = @"meshes\actors\character\character assets\guardswapped.tri";
    readonly byte[] _guard = Guard();

    NifSetOutcome SetPath(string target, string path) =>
        NifService.Set(_guard, new[] { new NifSetOp(NifSetOpKind.SetPath, target, Path: path) });

    // probe: "a header string swaps and verifies" / "the new string is in the table and the old one is gone"
    [Fact]
    public void AHeaderStringSwapsAndTheOldOneIsGone()
    {
        var o = SetPath(GuardTriPath, Swapped);
        Assert.Null(o.Error);
        var strings = NifService.Inspect(o.WrittenBytes!).Inspect!.HeaderStrings;
        Assert.Contains(Swapped, strings);
        Assert.DoesNotContain(GuardTriPath, strings);
    }

    // probe: "every OTHER header string is untouched (a swap, not an insert)"
    [Fact]
    public void EveryOtherHeaderStringIsUntouched()
    {
        var before = NifService.Inspect(_guard).Inspect!.HeaderStrings;
        var after = NifService.Inspect(SetPath(GuardTriPath, Swapped).WrittenBytes!).Inspect!.HeaderStrings;
        Assert.Equal(before.Count, after.Count);
        Assert.All(before.Where(x => x != GuardTriPath), s => Assert.Contains(s, after));
    }

    // probe: "a LENGTH-CHANGING header-string swap does not false-abort gate 1"
    [Fact]
    public void ALongerHeaderStringSwapDoesNotFalseAbort()
    {
        Assert.Null(SetPath(GuardTriPath, Swapped + "_and_then_some_more").Error);
    }

    // probe: "a shape NAME is refused and sent to rename_shape"
    [Fact]
    public void AShapeNameIsSentToRenameShape()
    {
        var o = SetPath("GuardShape", "Renamed");
        Assert.Contains("rename_shape", o.Error);
        Assert.Null(o.WrittenBytes);
    }

    // probe: "a string no block carries is refused by name"
    [Fact]
    public void AStringNoBlockCarriesIsRefused()
    {
        var o = SetPath(@"meshes\nothing\here.tri", Swapped);
        Assert.Contains("no header string", o.Error);
        Assert.Null(o.WrittenBytes);
    }

    // probe: "matching is case-SENSITIVE — a wrong-case target refuses"
    [Fact]
    public void AWrongCaseTargetRefuses()
    {
        var o = SetPath(GuardTriPath.ToUpperInvariant(), Swapped);
        Assert.NotNull(o.Error);
        Assert.Null(o.WrittenBytes);
    }

    // probe: "swapping a string for itself is refused rather than written as a no-op"
    [Fact]
    public void SwappingAStringForItselfRefuses()
    {
        var o = SetPath(GuardTriPath, GuardTriPath);
        Assert.Contains("already reads", o.Error);
        Assert.Null(o.WrittenBytes);
    }

    // probe: "an extra-data KEY is refused, pointing at the block's VALUE"
    [Fact]
    public void AnExtraDataKeyIsRefused()
    {
        var o = SetPath("BODYTRI", "NOTBODYTRI");
        Assert.Contains("KEY", o.Error);
        Assert.Null(o.WrittenBytes);
    }

    // #1471: a replacement already in the table is a merge, not a refusal, even one that reads like an extra-data key.
    [Fact]
    public void AReplacementAlreadyInTheTableWrites()
    {
        var before = NifService.Inspect(_guard).Inspect!.HeaderStrings;
        var o = SetPath(GuardTriPath, "BODYTRI");
        Assert.Null(o.Error);
        var after = NifService.Inspect(o.WrittenBytes!).Inspect!.HeaderStrings;
        Assert.Contains("BODYTRI", after);
        Assert.DoesNotContain(GuardTriPath, after);
        Assert.Equal(before.Count - 1, after.Count);
    }

    NifSetOutcome MergeStaleTri(byte[] mesh) =>
        NifService.Set(mesh, new[] { new NifSetOp(NifSetOpKind.SetPath, StaleTriPath, Path: RightTriPath) });

    // #1471: pointing the stale BODYTRI at the right one, already later in the table, writes; the reloaded table has the
    // right string, not the stale one, and the census is unchanged.
    [Fact]
    public void ASwapOntoAStringAlreadyInTheTableWritesAndVerifies()
    {
        var mesh = TwoTri();
        var pre = NifService.Inspect(mesh).Inspect!;
        Assert.True(pre.HeaderStrings.ToList().IndexOf(StaleTriPath) < pre.HeaderStrings.ToList().IndexOf(RightTriPath),
            "the fixture must hold the stale string before the right one, or the merge renumbers nothing");
        var o = MergeStaleTri(mesh);
        Assert.Null(o.Error);
        var post = NifService.Inspect(o.WrittenBytes!).Inspect!;
        Assert.Contains(RightTriPath, post.HeaderStrings);
        Assert.DoesNotContain(StaleTriPath, post.HeaderStrings);
        Assert.Equal(pre.BlockTypes.Select(t => (t.Type, t.Count)), post.BlockTypes.Select(t => (t.Type, t.Count)));
    }

    // #1471: the merge shifts every later index, but every other block keeps its string values and its fields.
    [Fact]
    public void ASwapOntoAStringAlreadyInTheTableKeepsEveryOtherBlock()
    {
        var mesh = TwoTri();
        int owner = BlockIndex(mesh, b => b is NiflySharp.Blocks.NiStringExtraData sd && sd.StringData?.String == StaleTriPath);
        var o = MergeStaleTri(mesh);
        var before = StringValues(mesh);
        var after = StringValues(o.WrittenBytes!);
        Assert.Equal(before.Count, after.Count);
        for (int i = 0; i < before.Count; i++)
            if (i == owner) Assert.Equal(new[] { "BODYTRI", RightTriPath }, after[i]);
            else Assert.Equal(before[i], after[i]);
        var shape = ShapeOf(o.WrittenBytes, "TwoTriShape")!;
        Assert.Equal(0x400000Eu, shape.Flags);
        Assert.Equal(1.5f, shape.Scale);
        Assert.Contains(NifService.Inspect(o.WrittenBytes!).Inspect!.Nodes, n => n.Name == "TwoTriTail");
    }

    // #1471: the write report names the block whose ref moved, not "+ 0 blocks".
    [Fact]
    public void ASwapReportsTheBlockHoldingTheMovedRef()
    {
        var mesh = TwoTri();
        int owner = BlockIndex(mesh, b => b is NiflySharp.Blocks.NiStringExtraData sd && sd.StringData?.String == StaleTriPath);
        var r = MergeStaleTri(mesh).Report!;
        Assert.True(r.HeaderChanged);
        Assert.Equal(new[] { owner }, r.ChangedBlocks);
    }

    // #1482: when two blocks hold the stale value, the swap declares both, so both may change and the write verifies.
    [Fact]
    public void ASwapDeclaresEveryBlockHoldingTheMovedRef()
    {
        var mesh = TwoTri(staleCopies: 2);
        var owners = StringValues(mesh).Select((v, i) => (v, i)).Where(x => x.v.Contains(StaleTriPath)).Select(x => x.i).ToArray();
        Assert.Equal(2, owners.Length);
        var o = MergeStaleTri(mesh);
        Assert.Null(o.Error);
        Assert.Equal(owners, o.Report!.ChangedBlocks);
    }

    // #1482, pins as-built behaviour: a path equal to a node's NAME is a merge like any other and writes; only a TARGET
    // equal to a NAME is refused (AShapeNameIsSentToRenameShape).
    [Fact]
    public void ASwapOntoANodeNameWrites()
    {
        var mesh = TwoTri();
        int owner = BlockIndex(mesh, b => b is NiflySharp.Blocks.NiStringExtraData sd && sd.StringData?.String == StaleTriPath);
        var o = NifService.Set(mesh, new[] { new NifSetOp(NifSetOpKind.SetPath, StaleTriPath, Path: "TwoTriTail") });
        Assert.Null(o.Error);
        Assert.Equal(new[] { "BODYTRI", "TwoTriTail" }, StringValues(o.WrittenBytes!)[owner]);
        Assert.Contains(NifService.Inspect(o.WrittenBytes!).Inspect!.Nodes, n => n.Name == "TwoTriTail");
    }

    static string Rendered(NifSetOutcome o) => NifSetWire.Render(new NifSetResult("m.nif", null, Array.Empty<NifProvider>(),
        false, o.Report, o.Error, false, null, false, false, "out", null, null, Array.Empty<string>(), "p"));

    // #1482: the success line says the table was rebuilt and the new string read back, not that the table was verified.
    [Fact]
    public void ASwapReportSaysTheTableWasRebuiltAndReadBack()
    {
        var text = Rendered(MergeStaleTri(TwoTri()));
        Assert.Contains("verification: string table rebuilt, new string read back + ", text);
        Assert.DoesNotContain("header string table", text);
    }

    // A swap rewrites its owner blocks and the header; the gates clause names both.
    [Fact]
    public void ASwapReportSaysItsBlocksAndTheHeaderChanged()
        => Assert.Contains("two gates: only the op's block(s) and the header changed by the edit; ", Rendered(MergeStaleTri(TwoTri())));

    // #1482: the success line lists the block whose ref moved.
    [Fact]
    public void ASwapReportLineListsTheOwnerBlock()
    {
        var mesh = TwoTri();
        int owner = BlockIndex(mesh, b => b is NiflySharp.Blocks.NiStringExtraData sd && sd.StringData?.String == StaleTriPath);
        Assert.Contains($" + block(s) [{owner}]; ", Rendered(MergeStaleTri(mesh)));
    }
}
