using System.ComponentModel;
using System.Reflection;
using HousecarlCore;
using HousecarlMcp;
using NiflySharp.Blocks;
using Xunit;
using static HousecarlMcpTests.NifSetMeshes;

namespace HousecarlMcpTests;

/// <summary>#1434: NiflySharp's save changes some meshes beyond the edit (a skinned shape's partition rewritten to the
/// shape's vertex layout, empty child slots dropped). nif_set writes such a change and names it, and refuses a save that
/// would change the footer's root list (#1553: the library now writes it back as read); the edit's own check is unchanged.</summary>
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

    // ---- the footer's root list (#1553): the library reads it and writes it back, and the save keeps every block ----

    const string Refused = ". Refusing, nothing written. Edit this mesh in a NIF editor that keeps its root list.";
    const string Library = "NiflySharp, the library houseCARL saves meshes with,";

    static int GuardChild => BlockIndex(Guard(), b => b is NiNode n && n.Name?.String == "GuardChildA");

    /// <summary>Written, with the file's own root list and every block it held.</summary>
    static void WrittenAsRead(NifSetOutcome o, byte[] mesh)
    {
        Assert.Null(o.Error);
        Assert.Equal(RootsOf(mesh), RootsOf(o.WrittenBytes!));
        Assert.Equal(Load(mesh).Blocks.Count, Load(o.WrittenBytes!).Blocks.Count);
    }

    // Shaped like cart01.nif ([1]) and a three-root list: the unedited save is the file, byte for byte.
    [Fact]
    public void AnUneditedSaveWritesTheRootListBackByteForByte()
    {
        foreach (var mesh in new[] { ExtraDataFirst(), WithRoots(Guard(), 0, GuardChild, 0) })
            Assert.Equal(mesh, NifSaveChanges.SaveUnedited(mesh).Saved);
    }

    [Fact]
    public void ARootListOtherThanBlockZeroIsWrittenBack()
    {
        var mesh = ExtraDataFirst();
        var o = FlagGuard(mesh);
        WrittenAsRead(o, mesh);
        Assert.Equal(new[] { 1 }, RootsOf(o.WrittenBytes!));
        Assert.Empty(o.Report!.SaveChanges);
    }

    [Fact]
    public void SeveralRootsAreWrittenBack()
    {
        var mesh = WithRoots(Guard(), 0, GuardChild);
        var o = FlagGuard(mesh);
        WrittenAsRead(o, mesh);
        Assert.Equal(new[] { 0, GuardChild }, RootsOf(o.WrittenBytes!));
    }

    // The edit's own check slices the save by where its blocks end, not by a root count it guesses.
    [Fact]
    public void ARootListOfAnyLengthIsWrittenBack()
    {
        var mesh = WithRoots(Guard(), Enumerable.Repeat(0, 65).ToArray());
        WrittenAsRead(FlagGuard(mesh), mesh);
    }

    // Shaped like sos_skeleton.nif: its extra roots are blocks nothing references, which the library's default save deletes.
    [Fact]
    public void ARootNothingReferencesIsWrittenWithItsBlock()
    {
        int orphan = BlockIndex(Unreferenced(), b => b is NiNode n && n.Name?.String == "Orphan");
        var mesh = WithRoots(Unreferenced(), 0, orphan);
        var o = FlagGuard(mesh);
        WrittenAsRead(o, mesh);
        Assert.Equal(new[] { 0, orphan }, RootsOf(o.WrittenBytes!));
    }

    // Shaped like dlc2vvardenfellplume.nif: the library's default save deletes the scene root and makes its child the root.
    [Fact]
    public void ASceneRootAfterItsChildNodeIsKept()
    {
        var mesh = RootAfterItsChild();
        var o = FlagGuard(mesh);
        WrittenAsRead(o, mesh);
        Assert.Equal(new[] { 1 }, RootsOf(o.WrittenBytes!));
        Assert.Equal("Plume", Assert.IsType<BSFadeNode>(Load(o.WrittenBytes!).Blocks[1]).Name?.String);
    }

    // Aaron, Q1 (2026-12-05): keep. A block nothing references and no root names is written as the file holds it.
    [Fact]
    public void ABlockNothingReferencesIsWritten()
    {
        var mesh = Unreferenced();
        var o = FlagGuard(mesh);
        WrittenAsRead(o, mesh);
        Assert.Contains(Load(o.WrittenBytes!).Blocks, b => b is NiNode n && n.Name?.String == "Orphan");
        Assert.Empty(o.Report!.SaveChanges);
    }

    [Fact]
    public void ARootListNamingNoBlockIsRefusedWithThatList()
    {
        var o = FlagGuard(WithRoots(Guard(), -1));
        Assert.Null(o.WrittenBytes);
        Assert.Equal($"this mesh's footer root list is [-1], which names a block the mesh does not have (it has {Load(Guard()).Blocks.Count}); "
                   + "houseCARL cannot check a save against a root it cannot find" + Refused, o.Error);
    }

    // Pins unchanged behaviour: the last id past the blocks is refused too.
    [Fact]
    public void ARootOneBeyondTheLastBlockIsRefused()
    {
        int count = Load(Guard()).Blocks.Count;
        var o = FlagGuard(WithRoots(Guard(), count));
        Assert.Null(o.WrittenBytes);
        Assert.Equal($"this mesh's footer root list is [{count}], which names a block the mesh does not have (it has {count}); "
                   + "houseCARL cannot check a save against a root it cannot find" + Refused, o.Error);
    }

    [Fact]
    public void AnEmptyRootListIsRefusedAsARootChange()
    {
        var o = FlagGuard(WithRoots(Guard()));
        Assert.Null(o.WrittenBytes);
        Assert.Equal($"this mesh's footer lists no scene root; {Library} writes that list as block 0 NiNode 'GuardRoot', so any save would "
                   + "add block 0 NiNode 'GuardRoot'" + Refused, o.Error);
    }

    [Theory]
    [InlineData(-1, "this mesh's footer gives -1 roots")]
    [InlineData(1048577, "this mesh's footer gives 1048577 roots")]
    [InlineData(3, "this mesh's footer gives 3 root(s) but the file ends before them")]
    public void ARootListTheLibraryCannotReadIsRefusedNamingIt(int count, string what)
    {
        var o = FlagGuard(WithFooter(Guard(), [.. BitConverter.GetBytes(count), .. BitConverter.GetBytes(0)]));
        Assert.Null(o.WrittenBytes);
        Assert.Equal($"{what}; {Library} could not read that list and writes block 0 NiNode 'GuardRoot' in its place, so any save would "
                   + "change it" + Refused, o.Error);
    }

    [Fact]
    public void AMeshEndingAtItsBlocksIsRefused()
    {
        var o = FlagGuard(WithFooter(Guard(), []));
        Assert.Null(o.WrittenBytes);
        Assert.StartsWith("this mesh ends before its footer's root list; ", o.Error);
    }

    // The library reads the root list where its read of the blocks stopped; a last block it reads short leaves that
    // short of where the header's block sizes end the blocks.
    [Fact]
    public void ABlockTheLibraryReadsShortIsRefusedAtTheRootList()
    {
        var guard = Guard();
        var nif = Load(guard);
        int last = nif.Blocks.Count - 1;
        var sizes = Enumerable.Range(0, nif.Blocks.Count).SelectMany(i => BitConverter.GetBytes(nif.Header.GetBlockSize(i))).ToArray();
        int table = guard.AsSpan().IndexOf(sizes);
        Assert.True(table > 0);
        var mesh = guard[..^8].Concat(new byte[4]).Concat(guard[^8..]).ToArray();
        BitConverter.GetBytes(nif.Header.GetBlockSize(last) + 4).CopyTo(mesh, table + 4 * last);
        var o = FlagGuard(mesh);
        Assert.Null(o.WrittenBytes);
        Assert.Equal($"this mesh's footer root list, where its blocks end, is [0], which NiflySharp read as []; {Library} could not read that "
                   + "list and writes block 0 NiNode 'GuardRoot' in its place, so any save would change it" + Refused, o.Error);
    }

    [Fact]
    public void BytesAfterTheFooterAreNamed()
    {
        var o = FlagGuard(Guard().Append((byte)0).ToArray());
        Assert.Null(o.Error);
        Assert.Equal("the 1 byte(s) the file holds outside its blocks and root list are not written", Assert.Single(o.Report!.SaveChanges));
    }

    // Pins unchanged behaviour: the bytes past a list of several roots are counted past every root, shaped like
    // norextwallbg1way01water.nif (roots [0, 11, 20]) with a byte after its list.
    [Fact]
    public void BytesAfterASeveralRootListAreNamed()
    {
        var mesh = WithRoots(Guard(), 0, GuardChild).Append((byte)0).ToArray();
        var o = FlagGuard(mesh);
        Assert.Null(o.Error);
        Assert.Equal(new[] { 0, GuardChild }, RootsOf(o.WrittenBytes!));
        Assert.Equal("the 1 byte(s) the file holds outside its blocks and root list are not written", Assert.Single(o.Report!.SaveChanges));
    }

    // The library reads the root list where the blocks end, so bytes there are read as the list: four zero bytes are an
    // empty one, refused, and the real list after them is named as the bytes it is.
    [Fact]
    public void BytesBeforeTheRootListReadAsAnEmptyListAreRefused()
    {
        var guard = Guard();
        var o = FlagGuard(guard[..^8].Concat(new byte[4]).Concat(guard[^8..]).ToArray());
        Assert.Null(o.WrittenBytes);
        Assert.Equal($"this mesh's footer lists no scene root, then holds 8 more byte(s); {Library} writes that list as block 0 NiNode "
                   + "'GuardRoot', so any save would add block 0 NiNode 'GuardRoot'" + Refused, o.Error);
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
        Assert.Contains("The save can change other blocks too: the answer names each; an empty, unreadable or dangling root list is refused.", tool);

        using var w = new NifSetInstance(Guard());
        var prompt = w.Svc.NifSet(NifSetInstance.MeshRel, new[] { new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: 0x100E) },
                                  null, null, null, inPlace: true, acknowledge: false).AckPrompt!;
        Assert.Contains("The save itself can change other blocks too (a skinned shape's partition layout, empty child slots): each one this save makes is listed above under 'the save also changes'", prompt);
        Assert.Contains(" Nothing is written yet; the acknowledged call reads the mesh again and writes what it measures then.\n", prompt);
        Assert.DoesNotContain("the answer names each one", prompt);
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
