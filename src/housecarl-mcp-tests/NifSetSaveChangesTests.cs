using System.ComponentModel;
using System.Reflection;
using HousecarlCore;
using HousecarlMcp;
using NiflySharp.Blocks;
using Xunit;
using static HousecarlMcpTests.NifSetMeshes;

namespace HousecarlMcpTests;

/// <summary>#1434: NiflySharp's save changes some meshes beyond the edit (a skinned shape's partition rewritten to the
/// shape's vertex layout, empty child slots dropped, the footer written as one root, block 0). nif_set writes such a
/// change and names it, and refuses a save that would change the root list; the edit's own check is unchanged.</summary>
[Trait("tier", "unit")]
public sealed class NifSetSaveChangesTests
{
    static NifSetOutcome FlagMouth(byte[] mesh)
        => NifService.Set(mesh, new[] { new NifSetOp(NifSetOpKind.SetFlags, "Mouth", Flags: 0x100E) });

    static NifSetOutcome FlagGuard(byte[] mesh)
        => NifService.Set(mesh, new[] { new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: 0x100E) });

    [Fact]
    public void EyeDataTheSaveDropsIsWrittenAndNamed()
    {
        var o = FlagMouth(SkinnedEyes(shapeHasEye: false, partitionHasEye: true));
        Assert.Null(o.Error);
        var line = Assert.Single(o.Report!.SaveChanges);
        Assert.Contains("NiSkinPartition (of 'Eyes')", line);
        Assert.Contains("VertexSize 44 -> 40", line);
        Assert.Contains("VertexDesc.VertexAttributes -Eye_Data", line);
        Assert.Contains("VertexData 3 -> 3 items, 3 differ", line);
        Assert.Equal(40u, Load(o.WrittenBytes!).Blocks.OfType<NiSkinPartition>().Single().VertexSize);
    }

    [Fact]
    public void EyeDataTheSaveAddsIsWrittenAndNamed()
    {
        var o = FlagMouth(SkinnedEyes(shapeHasEye: true, partitionHasEye: false));
        Assert.Null(o.Error);
        var line = Assert.Single(o.Report!.SaveChanges);
        Assert.Contains("NiSkinPartition (of 'Eyes')", line);
        Assert.Contains("VertexSize 40 -> 44", line);
        Assert.Contains("VertexDesc.VertexAttributes +Eye_Data", line);
    }

    [Fact]
    public void AnEmptyChildSlotTheSaveDropsIsNamedWithTheNodeAndItsCount()
    {
        var o = NifService.Set(EmptyChildSlot(), new[] { new NifSetOp(NifSetOpKind.SetFlags, "Kept", Flags: 0x100E) });
        Assert.Null(o.Error);
        Assert.Equal("block 0 NiNode 'SlotRoot': NumChildren 2 -> 1; Children [1, -1] -> [1]", Assert.Single(o.Report!.SaveChanges));
    }

    // A shape's VertexDesc has a private setter (on BSTriShape, which a BSDynamicTriShape inherits); the save rewrites
    // its offsets to the layout the library computes.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AVertexLayoutTheSaveRewritesIsNamedByField(bool dynamic)
    {
        var mesh = StaleVertexLayout(dynamic);
        var o = FlagMouth(mesh);
        Assert.Null(o.Error);
        int strands = BlockIndex(mesh, b => b is BSTriShape);
        var line = Assert.Single(o.Report!.SaveChanges);
        Assert.StartsWith($"block {strands} {(dynamic ? "BSDynamicTriShape" : "BSTriShape")} 'Strands': ", line);
        Assert.Contains(dynamic ? "VertexDesc.UV1Offset 1 -> 0" : "VertexDesc.UV1Offset 5 -> 4", line);
        Assert.DoesNotContain("bytes differ", line);
    }

    // The before side is the file's own bytes, not the library's writer over the loaded file, which writes the
    // array size back as 2 and would put the change on both sides.
    [Fact]
    public void AValueTheLibraryRewritesOnSaveIsNamed()
    {
        var mesh = BlendInterpolator();
        var o = NifService.Set(mesh, new[] { new NifSetOp(NifSetOpKind.SetFlags, "Flame", Flags: 0x100E) });
        Assert.Null(o.Error);
        int blend = BlockIndex(mesh, b => b is NiBlendFloatInterpolator);
        Assert.StartsWith($"block {blend} NiBlendFloatInterpolator (of 'Flame'): ", Assert.Single(o.Report!.SaveChanges));
    }

    // The model reads the array size as 2 on both sides, so only the block's bytes say it changed.
    [Fact]
    public void ABlockWhoseBytesDifferInNoValueTheModelShowsGetsItsSizeLine()
    {
        var mesh = BlendInterpolator();
        var o = NifService.Set(mesh, new[] { new NifSetOp(NifSetOpKind.SetFlags, "Flame", Flags: 0x100E) });
        int blend = BlockIndex(mesh, b => b is NiBlendFloatInterpolator);
        Assert.Equal($"block {blend} NiBlendFloatInterpolator (of 'Flame'): bytes differ in a value the library's model does not show (10 -> 10 bytes)",
                     Assert.Single(o.Report!.SaveChanges));
    }

    [Fact]
    public void ARootListOtherThanBlockZeroIsRefused()
    {
        int child = BlockIndex(Guard(), b => b is NiNode n && n.Name?.String == "GuardChildA");
        var o = FlagGuard(WithRoots(Guard(), child));
        Assert.Null(o.WrittenBytes);
        Assert.Equal($"this mesh's footer lists its scene root(s) as block {child} NiNode 'GuardChildA'; NiflySharp, the library houseCARL "
                   + "saves meshes with, does not read that list and writes every mesh with one root, block 0 NiNode 'GuardRoot', so any "
                   + $"save would drop block {child} NiNode 'GuardChildA' from it and add block 0 NiNode 'GuardRoot'. Refusing, nothing "
                   + "written. Edit this mesh in a NIF editor that keeps its root list.", o.Error);
    }

    [Fact]
    public void SeveralRootsAreRefusedAndNamed()
    {
        int child = BlockIndex(Guard(), b => b is NiNode n && n.Name?.String == "GuardChildA");
        var o = FlagGuard(WithRoots(Guard(), 0, child));
        Assert.Null(o.WrittenBytes);
        Assert.StartsWith($"this mesh's footer lists its scene root(s) as blocks 0 NiNode 'GuardRoot', {child} NiNode 'GuardChildA'; ", o.Error);
        Assert.EndsWith($"so any save would drop block {child} NiNode 'GuardChildA' from it. Refusing, nothing written. Edit this mesh in a "
                      + "NIF editor that keeps its root list.", o.Error);
    }

    [Fact]
    public void ARootListNamingNoBlockIsRefusedWithThatList()
    {
        var o = FlagGuard(WithRoots(Guard(), -1));
        Assert.Null(o.WrittenBytes);
        Assert.Equal($"this mesh's footer root list is [-1], which names a block the mesh does not have (it has {Load(Guard()).Blocks.Count}); "
                   + "NiflySharp, the library houseCARL saves meshes with, does not read that list and writes every mesh with one root, "
                   + "block 0 NiNode 'GuardRoot', so any save would change it. Refusing, nothing written. Edit this mesh in a NIF editor "
                   + "that keeps its root list.", o.Error);
    }

    // Shaped like sos_skeleton.nif: its extra roots are blocks nothing references, which the save also drops; the
    // answer names the roots, not only the census.
    [Fact]
    public void ARootTheSaveDropsIsRefusedAsARootChange()
    {
        int orphan = BlockIndex(Unreferenced(), b => b is NiNode n && n.Name?.String == "Orphan");
        var o = FlagGuard(WithRoots(Unreferenced(), 0, orphan));
        Assert.Null(o.WrittenBytes);
        Assert.StartsWith($"this mesh's footer lists its scene root(s) as blocks 0 NiNode 'LooseRoot', {orphan} NiNode 'Orphan'; ", o.Error);
    }

    [Fact]
    public void BytesAfterTheFooterAreNamed()
    {
        var o = FlagGuard(Guard().Append((byte)0).ToArray());
        Assert.Null(o.Error);
        Assert.Equal("the 1 byte(s) the file holds outside its blocks and root list are not written", Assert.Single(o.Report!.SaveChanges));
    }

    [Fact]
    public void BytesBetweenTheBlocksAndTheRootListAreNamed()
    {
        var guard = Guard();
        var mesh = guard[..^8].Concat(new byte[4]).Concat(guard[^8..]).ToArray();
        var o = FlagGuard(mesh);
        Assert.Null(o.Error);
        Assert.Equal("the 4 byte(s) the file holds outside its blocks and root list are not written", Assert.Single(o.Report!.SaveChanges));
    }

    // A block nothing references is dropped by the save; gate 2's census refuses that, as before #1434.
    [Fact]
    public void ABlockTheSaveDropsIsStillRefusedByTheCensus()
    {
        var o = FlagGuard(Unreferenced());
        Assert.Null(o.WrittenBytes);
        Assert.StartsWith("the written mesh's block census changed vs the original", o.Error);
    }

    [Fact]
    public void AMeshTheSaveLeavesAloneNamesNothing()
    {
        var o = FlagGuard(Guard());
        Assert.Null(o.Error);
        Assert.Empty(o.Report!.SaveChanges);
    }

    // ---- the answer and the texts ----

    [Fact]
    public void TheAnswerListsWhatTheSaveAlsoChanged()
    {
        using var w = new NifSetInstance(SkinnedEyes(shapeHasEye: false, partitionHasEye: true));
        var text = NifSetWire.Render(w.Svc.NifSet(NifSetInstance.MeshRel, new[] { new NifSetOp(NifSetOpKind.SetFlags, "Mouth", Flags: 0x100E) },
                                                  null, "Eyes", null, inPlace: false, acknowledge: false));
        Assert.Contains("applied + VERIFIED (two gates: only the op's block(s) changed by the edit; reload re-reads the value; census intact):", text);
        Assert.Contains("  the save also changed (NiflySharp's save does this with or without the edit; written as listed):\n    block ", text);
        Assert.Contains("NiSkinPartition (of 'Eyes'): ", text);
        Assert.DoesNotContain("canonical re-serialization", text);
    }

    [Fact]
    public void AnAnswerWithNothingElseChangedHasNoSaveLine()
    {
        using var w = new NifSetInstance(Guard());
        var text = NifSetWire.Render(w.Svc.NifSet(NifSetInstance.MeshRel, new[] { new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: 0x100E) },
                                                  null, "Guard", null, inPlace: false, acknowledge: false));
        Assert.Contains("applied + VERIFIED", text);
        Assert.DoesNotContain("the save also changed", text);
        // With no save line the net size still counts the rebuilt header, so it says what it counts.
        Assert.Contains(" byte(s) (the whole file: the edit, the save's own changes and its rebuilt header)\n", text);
    }

    [Fact]
    public void TheDescriptionAndConsentSayTheSaveCanChangeOtherBlocks()
    {
        var tool = typeof(NifTools).GetMethod(nameof(NifTools.NifSet))!.GetCustomAttribute<DescriptionAttribute>()!.Description;
        Assert.Contains("The save can change other blocks too: the answer names each, and a mesh whose root list it would change is refused.", tool);

        using var w = new NifSetInstance(Guard());
        var prompt = w.Svc.NifSet(NifSetInstance.MeshRel, new[] { new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: 0x100E) },
                                  null, null, null, inPlace: true, acknowledge: false).AckPrompt!;
        Assert.Contains("The save itself can change other blocks too (a skinned shape's partition layout, empty child slots): the answer names each one", prompt);
        Assert.DoesNotContain("only the value you edited changed", prompt);
    }

    // ---- the field compare, on stand-in types shaped like the library's ----

    enum Kind { Plain = 0, Skin = 5, Hair = 6 }
    enum Bits { None = 0, A = 1, B = 2, C = 4 }
    struct Inner { public int X; }
    sealed class Block
    {
        public Inner In;
        public float Scale { get; set; }
        public Kind Type { get; set; }
        public Bits Flags { get; set; }
        public NiflySharp.NiStringRef Name { get; set; } = new("");
        public NiflySharp.NiBlockRef<NiNode> Link { get; set; } = new(-1);
        public List<int> Items { get; set; } = new();
        public int Derived => Items.Count;
    }

    [Fact]
    public void EachStoredValueThatDiffersIsNamedWithItsBeforeAndAfter()
    {
        var a = new Block { In = new Inner { X = 1 }, Scale = 1f, Type = Kind.Skin, Flags = Bits.A | Bits.B, Name = new("a"), Link = new(1), Items = new() { 1, 2 } };
        var b = new Block { In = new Inner { X = 2 }, Scale = 1.5f, Type = Kind.Hair, Flags = Bits.B | Bits.C, Name = new("b"), Link = new(2), Items = new() { 1 } };
        Assert.Equal(new[] { "In.X 1 -> 2", "Scale 1 -> 1.5", "Type Skin -> Hair", "Flags +C -A", "Name 'a' -> 'b'", "Link ref 1 -> ref 2", "Items 2 -> 1 items, 1 differ" },
                     NifSaveChanges.FieldChanges(a, b));
    }

    sealed class Throws
    {
        public int Broken { get => throw new InvalidOperationException(); private set { } }
        public int V { get; private set; }
        public Throws(int v) => V = v;
    }

    // A value that throws when read is left out; the block's other values are still named.
    [Fact]
    public void AValueThatThrowsWhenReadLeavesTheOtherLines()
        => Assert.Equal(new[] { "V 1 -> 2" }, NifSaveChanges.FieldChanges(new Throws(1), new Throws(2)));

    sealed class Loop { public Loop? Next { get; set; } public int V { get; set; } }

    // A model type that holds itself is followed to a fixed depth, not until the stack runs out.
    [Fact]
    public void AValueThatHoldsItselfIsComparedToAFixedDepth()
    {
        var a = new Loop { V = 1 }; a.Next = a;
        var b = new Loop { V = 2 }; b.Next = b;
        var lines = NifSaveChanges.FieldChanges(a, b);
        Assert.Equal("V 1 -> 2", lines[^1]);
        Assert.True(lines.Count < 10, string.Join("\n", lines));
    }
}
