using System.ComponentModel;
using System.Reflection;
using HousecarlMcp;
using NiflySharp;
using NiflySharp.Blocks;
using Xunit;
using static HousecarlMcpTests.NifSetMeshes;

namespace HousecarlMcpTests;

/// <summary>#1435: an op on a block other shapes link changes them too, as NifSkope does, and the answer names each;
/// nif_inspect shows the shared blocks first. The written bytes are what they were.</summary>
[Trait("tier", "unit")]
public sealed class NifSetSharedBlockTests
{
    static readonly byte[] Mesh = SharedBlocks();

    /// <summary>Hair's sharers of the shader, texture set and alpha block, in shape order.</summary>
    static readonly string[] HairSharers = { "Hairline", "", "Dup", "Dup", "Sparks" };

    static NifOpResult Op(params NifSetOp[] ops)
    {
        var o = NifService.Set(Mesh, ops);
        Assert.True(o.Error is null, o.Error);
        return o.Report!.Ops.Single();
    }

    static NifSharedBlock SharedOnly(NifOpResult r) => Assert.Single(r.Shared);

    [Fact]
    public void TheFixtureCarriesAParticleSystemAndALinkPastTheLastBlock()
    {
        var nif = Load(Mesh);
        Assert.Contains(nif.GetShapes(), s => s is NiParticleSystem && s.Name?.String == "Sparks");
        var dangling = nif.GetShapes().Single(s => s.Name?.String == "Dangling");
        Assert.True(dangling.AlphaPropertyRef.Index >= nif.Blocks.Count, $"index {dangling.AlphaPropertyRef.Index} of {nif.Blocks.Count}");
    }

    [Fact]
    public void SetAlphaOnASharedBlockNamesEveryOtherShape()
    {
        var b = SharedOnly(Op(new NifSetOp(NifSetOpKind.SetAlpha, "Hair", AlphaThreshold: 200)));
        Assert.Equal(nameof(NiAlphaProperty), b.BlockType);
        Assert.Equal(HairSharers, b.Shapes);
    }

    [Fact]
    public void SetPathWithASlotOnASharedTextureSetNamesEveryOtherShapeButALinkOfAnotherType()
    {
        var b = SharedOnly(Op(new NifSetOp(NifSetOpKind.SetPath, "Hair", TextureSlot: 0, Path: @"textures\hair\new.dds")));
        Assert.Equal(nameof(BSShaderTextureSet), b.BlockType);
        Assert.Equal(HairSharers, b.Shapes);   // WrongType's alpha link lands on this texture set: not a read of it
    }

    [Fact]
    public void SetShaderValueOnASharedShaderNamesEveryOtherShape()
    {
        var b = SharedOnly(Op(new NifSetOp(NifSetOpKind.SetShaderValue, "Hairline", ShaderValue: "glossiness", ShaderNumbers: new[] { 33f })));
        Assert.Equal(nameof(BSLightingShaderProperty), b.BlockType);
        Assert.Equal(new[] { "Hair", "", "Dup", "Dup", "Sparks" }, b.Shapes);
    }

    [Fact]
    public void SetPartitionOnASharedSkinInstanceNamesTheOtherShape()
    {
        var b = SharedOnly(Op(new NifSetOp(NifSetOpKind.SetPartition, "Hair", BodyPartId: 30)));
        Assert.Equal(nameof(BSDismemberSkinInstance), b.BlockType);
        Assert.Equal(new[] { "Hairline" }, b.Shapes);
    }

    [Fact]
    public void AValueAlreadyEqualWritesNothingAndNamesNoSharer()
    {
        // #1451: nothing changed, so no shape changed with it.
        var o = NifService.Set(Mesh, new[] { new NifSetOp(NifSetOpKind.SetAlpha, "Hair", AlphaThreshold: 128) });
        Assert.True(o.Unchanged, o.Error);
        Assert.Null(o.WrittenBytes);
        Assert.DoesNotContain("Hairline", o.Error);
    }

    [Theory]
    [InlineData("alpha")]
    [InlineData("path")]
    [InlineData("partition")]
    public void AnEditToABlockNoOtherShapeLinksNamesNone(string kind)
    {
        var op = kind switch
        {
            "alpha" => new NifSetOp(NifSetOpKind.SetAlpha, "Solo", AlphaThreshold: 9),
            "path" => new NifSetOp(NifSetOpKind.SetPath, "Solo", TextureSlot: 0, Path: @"textures\solo2.dds"),
            _ => new NifSetOp(NifSetOpKind.SetPartition, "Solo", BodyPartId: 30),
        };
        Assert.Empty(Op(op).Shared);
    }

    [Fact]
    public void AHeaderStringSwapInASharedShaderNamesNoShape()
        => Assert.Empty(Op(new NifSetOp(NifSetOpKind.SetPath, SharedMaterial, Path: @"materials\shared\hair2.bgsm")).Shared);

    [Fact]
    public void ARenameNamesNoShape()
        => Assert.Empty(Op(new NifSetOp(NifSetOpKind.RenameShape, "Hair", NewName: "Hair2")).Shared);

    [Fact]
    public void ASharedEditWritesTheSameBytesAndBlockAsTheSameEditMadeDirectly()
    {
        var o = NifService.Set(Mesh, new[] { new NifSetOp(NifSetOpKind.SetAlpha, "Hair", AlphaThreshold: 200) });
        var nif = Load(Mesh);
        var ap = nif.GetBlock<NiAlphaProperty>(nif.GetShapes().Single(s => s.Name?.String == "Hair").AlphaPropertyRef)!;
        ap.Threshold = 200;
        Assert.Equal(Save(nif), o.WrittenBytes);
        Assert.Single(o.Report!.ChangedBlocks);
    }

    [Fact]
    public void EverySharerReadsTheNewValueAfterTheWrite()
    {
        var o = NifService.Set(Mesh, new[] { new NifSetOp(NifSetOpKind.SetAlpha, "Hair", AlphaThreshold: 200) });
        foreach (var name in new[] { "Hair", "Hairline", "Sparks" })
            Assert.Equal((byte)200, ShapeOf(o.WrittenBytes, name)!.Alpha!.Threshold);
    }

    // ---- nif_inspect ----


    [Fact]
    public void InspectGivesEachShapeItsSharedBlocksAndTheirOtherShapes()
    {
        var hair = ShapeOf(Mesh, "Hair")!;
        Assert.Equal(new[] { nameof(NiAlphaProperty), nameof(BSLightingShaderProperty), nameof(BSShaderTextureSet), nameof(BSDismemberSkinInstance) }.Order(),
                     hair.Shared.Select(b => b.BlockType).Order());
        Assert.Equal(new[] { "Hairline" }, hair.Shared.Single(b => b.BlockType == nameof(BSDismemberSkinInstance)).Shapes);
        Assert.Equal(HairSharers, hair.Shared.Single(b => b.BlockType == nameof(NiAlphaProperty)).Shapes);
        var sparks = ShapeOf(Mesh, "Sparks")!;
        Assert.Equal(new[] { "Hair", "Hairline", "", "Dup", "Dup" }, sparks.Shared.Single(b => b.BlockType == nameof(NiAlphaProperty)).Shapes);
        Assert.Empty(ShapeOf(Mesh, "Solo")!.Shared);
        Assert.Empty(ShapeOf(Mesh, "WrongType")!.Shared);
        Assert.Empty(ShapeOf(Mesh, "Dangling")!.Shared);
    }

    [Fact]
    public void OnlyTheBlocksAnOpEditsAreListedAsShared()
    {
        var mesh = SharedEffect();
        var nif = Load(mesh);
        foreach (var t in new[] { typeof(BSEffectShaderPropertyFloatController), typeof(NiFloatInterpolator), typeof(NiFloatData),
                                  typeof(NiTriShapeData), typeof(NiStringExtraData), typeof(NiSkinData), typeof(NiSkinPartition) })
            Assert.Single(nif.Blocks, b => b?.GetType() == t);   // one block of each, linked by both Foam shapes
        Assert.Equal(new[] { nameof(NiAlphaProperty), nameof(BSEffectShaderProperty), nameof(BSDismemberSkinInstance) }.Order(),
                     ShapeOf(mesh, "Foam")!.Shared.Select(b => b.BlockType).Order());
        Assert.All(ShapeOf(mesh, "Foam")!.Shared, b => Assert.Equal(new[] { "Foam2" }, b.Shapes));
    }

    [Fact]
    public void ATextureSetReachedThroughTwoShadersIsStillNamed()
    {
        var b = Assert.Single(ShapeOf(SharedEffect(), "Earring")!.Shared);
        Assert.Equal(nameof(BSShaderTextureSet), b.BlockType);
        Assert.Equal(new[] { "Earring2" }, b.Shapes);
    }

    [Fact]
    public void ASkinsPointersBackToTheSceneGraphAreNotReads()
    {
        var skin = Load(Mesh).Blocks.OfType<BSDismemberSkinInstance>().Single(s => s.Bones?.Count > 0);
        Assert.NotEmpty(skin.Pointers!);
        Assert.Equal(new[] { "Hairline" }, ShapeOf(Mesh, "Hair")!.Shared.Single(b => b.BlockType == nameof(BSDismemberSkinInstance)).Shapes);
        Assert.DoesNotContain(ShapeOf(Mesh, "Hair")!.Shared, b => b.BlockType == nameof(NiNode));
        Assert.Empty(ShapeOf(Mesh, "Solo")!.Shared);
    }

    [Fact]
    public void InspectReadsAMeshWhoseShapeLinkIsBelowMinusOne()
    {
        var neg = NegativeLink();
        Assert.Equal(-2, Load(neg).GetShapes().Single().AlphaPropertyRef.Index);
        var o = NifService.Inspect(neg);
        Assert.True(o.Error is null, o.Error);
        Assert.Empty(o.Inspect!.Shapes.Single().Shared);
    }

    static string InspectText(byte[] bytes, params string[] sections)
        => NifInspectFixtures.Render(NifInspectFixtures.FakeData(NifService.Inspect(bytes).Inspect!, null), sections.Length > 0 ? sections : new[] { "shapes" });

    /// <summary>The line of <paramref name="text"/> that starts with <paramref name="start"/>.</summary>
    static string LineStarting(string text, string start)
        => Assert.Single(text.Split('\n'), l => l.StartsWith(start, StringComparison.Ordinal));

    [Fact]
    public void TheAlphaAndShaderSectionsNameTheOtherShapesOnASharedBlock()
    {
        var alpha = InspectText(Mesh, "alpha");
        Assert.EndsWith("  (shared with 'Hairline', (unnamed), 'Dup' (2 shapes), 'Sparks')", LineStarting(alpha, "  'Hair': "));
        Assert.DoesNotContain("shared", LineStarting(alpha, "  'Solo': "));
        var shader = InspectText(Mesh, "shader");
        Assert.EndsWith("  (shared with 'Hair', (unnamed), 'Dup' (2 shapes), 'Sparks')", LineStarting(shader, "  'Hairline': BSLightingShaderProperty"));
        Assert.DoesNotContain("shared", LineStarting(shader, "  'Solo': "));
        Assert.DoesNotContain("shared", InspectText(Mesh, "partitions", "bones"));   // pins unchanged sections
    }

    [Fact]
    public void TheAlphaAndShaderSectionsSayNothingOfSharingOnAMeshThatSharesNothing()
    {
        Assert.DoesNotContain("shared", InspectText(Guard(), "alpha", "shader", "partitions"));
        Assert.DoesNotContain("shared", InspectText(Textured(), "alpha", "shader", "partitions"));
    }

    [Fact]
    public void TheShapesSectionPrintsEachSharedBlockUnderItsShape()
    {
        var text = InspectText(Mesh);
        int hair = text.IndexOf("  'Hair'  flags", StringComparison.Ordinal);
        Assert.True(hair >= 0, text);
        var line = text[hair..].Split('\n')[1];
        Assert.StartsWith("    shared: ", line);
        Assert.Contains("NiAlphaProperty with 'Hairline', (unnamed), 'Dup' (2 shapes), 'Sparks'", line);
        Assert.Contains("BSDismemberSkinInstance with 'Hairline'", line);
        Assert.Contains("a 'shared:' block is one block several shapes link", text);
    }

    [Fact]
    public void TheShapesSectionSaysNothingOfSharingOnAMeshThatSharesNothing()
    {
        var text = InspectText(Textured());
        Assert.DoesNotContain("shared", text);
    }

    // ---- the nif_set answer ----

    [Fact]
    public void TheAnswerNamesEachOtherShapeAndWhatItNowReads()
    {
        using var w = new NifSetInstance(Mesh);
        var text = NifSetWire.Render(w.Svc.NifSet(NifSetInstance.MeshRel, new[] { new NifSetOp(NifSetOpKind.SetAlpha, "Hair", AlphaThreshold: 200) },
                                                  null, "Shared", null, inPlace: false, acknowledge: false));
        Assert.Contains("also changed: 'Hairline', (unnamed), 'Dup' (2 shapes), 'Sparks' (they share this NiAlphaProperty, so each now reads 0x12ED/thr200)", text);
        Assert.Contains("only the op's block(s) changed by the edit, and other shapes link that block, so they changed with it", text);
    }

    [Fact]
    public void AnUnsharedEditsAnswerIsAsBefore()
    {
        using var w = new NifSetInstance(Mesh);
        var text = NifSetWire.Render(w.Svc.NifSet(NifSetInstance.MeshRel, new[] { new NifSetOp(NifSetOpKind.SetAlpha, "Solo", AlphaThreshold: 9) },
                                                  null, "Solo", null, inPlace: false, acknowledge: false));
        Assert.Contains("applied + VERIFIED (two gates: only the op's block(s) changed by the edit; reload re-reads the value; census intact):", text);
        Assert.DoesNotContain("also changed", text);
    }

    [Fact]
    public void TheDescriptionAndConsentSayASharedBlockChangesEveryShape()
    {
        var m = typeof(NifTools).GetMethod(nameof(NifTools.NifSet))!;
        var tool = m.GetCustomAttribute<DescriptionAttribute>()!.Description;
        Assert.DoesNotContain("only the block and value the op targets changed", tool);
        Assert.Contains("the edit changed only the op's blocks/header (sharers: see op=)", tool);
        var op = m.GetParameters().Single(p => p.Name == "op").GetCustomAttribute<DescriptionAttribute>()!.Description;
        Assert.Contains("each of them changes too", op);

        using var w = new NifSetInstance(Mesh);
        var prompt = w.Svc.NifSet(NifSetInstance.MeshRel, new[] { new NifSetOp(NifSetOpKind.SetAlpha, "Hair", AlphaThreshold: 200) },
                                  null, null, null, inPlace: true, acknowledge: false).AckPrompt!;
        Assert.DoesNotContain("only the value you edited changed", prompt);
        Assert.Contains("the edit changed only the block(s) it targets, plus the header for a path-string swap or a rename; every shape that shares an edited block changes with it, named above;", prompt);
    }
}
