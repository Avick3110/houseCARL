using HousecarlCore;
using NiflySharp.Blocks;
using Xunit;
using static HousecarlMcpTests.NifSetMeshes;

namespace HousecarlMcpTests;

/// <summary>#1451: an op asked for the value its target already reads is answered as already there, and nothing is
/// saved; a value that differs, however slightly as a string, still writes as before.</summary>
[Trait("tier", "unit")]
public sealed class NifSetAlreadyThereTests
{
    const string HeadDiffuse = @"textures\actors\character\female\femalehead.dds";

    static byte[] Mesh(string fixture) => fixture switch
    {
        "guard" => Guard(),
        "textured" => Textured(),
        _ => Shader(),
    };

    static NifSetOp OwnValue(string kind) => kind switch
    {
        "rename_shape" => new NifSetOp(NifSetOpKind.RenameShape, "GuardShape", NewName: "GuardShape"),
        "rename_node" => new NifSetOp(NifSetOpKind.RenameNode, "GuardChildA", NewName: "GuardChildA"),
        "set_flags" => new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: 0x400000E),
        "set_scale" => new NifSetOp(NifSetOpKind.SetScale, "GuardShape", Scale: 1.25f),
        "set_partition" => new NifSetOp(NifSetOpKind.SetPartition, "GuardShape", BodyPartId: 31, PartitionIndex: 1),
        "set_alpha" => new NifSetOp(NifSetOpKind.SetAlpha, "GuardShape", AlphaFlags: 0x12ED, AlphaThreshold: 128),
        "set_path" => new NifSetOp(NifSetOpKind.SetPath, "FemaleHead", TextureSlot: 0, Path: HeadDiffuse),
        "glossiness" => new NifSetOp(NifSetOpKind.SetShaderValue, "LitShape", ShaderValue: "glossiness", ShaderNumbers: new[] { 30f }),
        _ => new NifSetOp(NifSetOpKind.SetShaderValue, "LitShape", ShaderValue: "specular_color", ShaderNumbers: new[] { 1f, 0.5f, 0.25f }),
    };

    [Theory]
    [InlineData("guard", "rename_shape", "RenameShape on 'GuardShape' already reads GuardShape")]
    [InlineData("guard", "rename_node", "RenameNode on 'GuardChildA' already reads GuardChildA")]
    [InlineData("guard", "set_flags", "SetFlags on 'GuardShape' already reads 0x400000E")]
    [InlineData("guard", "set_scale", "SetScale on 'GuardShape' already reads 1.25")]
    [InlineData("guard", "set_partition", "SetPartition on 'GuardShape' already reads [1]=31")]
    [InlineData("guard", "set_alpha", "SetAlpha on 'GuardShape' already reads 0x12ED/thr128")]
    [InlineData("textured", "set_path", "SetPath on 'FemaleHead' already reads tex[0]=" + HeadDiffuse)]
    [InlineData("shader", "glossiness", "SetShaderValue on 'LitShape' already reads glossiness=30")]
    [InlineData("shader", "specular_color", "SetShaderValue on 'LitShape' already reads specular_color=rgb(1,0.5,0.25)")]
    public void EachOpToItsOwnValueIsAlreadyThereAndWritesNothing(string fixture, string kind, string said)
    {
        var o = NifService.Set(Mesh(fixture), new[] { OwnValue(kind) });
        Assert.True(o.Unchanged, o.Error);
        Assert.Null(o.WrittenBytes);
        Assert.Null(o.Report);
        Assert.Equal(said + " — nothing to change. Nothing was written.", o.Error);
    }

    [Fact]
    public void AScaleGivenBackAsPrintedIsAlreadyThere()
    {
        var nif = Load(Guard());
        nif.Blocks.OfType<BSTriShape>().Single(s => s.Name?.String == "GuardShape").Scale = 0.95687103f;
        var o = NifService.Set(Save(nif), new[] { new NifSetOp(NifSetOpKind.SetScale, "GuardShape", Scale: 0.956871f) });
        Assert.True(o.Unchanged, o.Error);
    }

    [Fact]
    public void AColourGivenBackAsPrintedIsAlreadyThere()
    {
        var nif = Load(Shader());
        nif.Blocks.OfType<BSLightingShaderProperty>().Single().SpecularColor = new NiflySharp.Structs.Color3(0.8745194f, 0.941185f, 0.95687103f);
        var o = NifService.Set(Save(nif), new[] { new NifSetOp(NifSetOpKind.SetShaderValue, "LitShape", ShaderValue: "specular_color",
                                                                  ShaderNumbers: new[] { 0.8745194f, 0.941185f, 0.956871f }) });
        Assert.True(o.Unchanged, o.Error);
    }

    [Fact]
    public void OneOfTwoAlphaValuesDifferingWrites()
    {
        var o = NifService.Set(Guard(), new[] { new NifSetOp(NifSetOpKind.SetAlpha, "GuardShape", AlphaFlags: 0x12ED, AlphaThreshold: 129) });
        Assert.Null(o.Error);
        Assert.Equal((byte)129, ShapeOf(o.WrittenBytes, "GuardShape")!.Alpha!.Threshold);
    }

    [Fact]
    public void APathDifferingOnlyInCaseWrites()
    {
        var o = NifService.Set(Textured(), new[] { new NifSetOp(NifSetOpKind.SetPath, "FemaleHead", TextureSlot: 0, Path: HeadDiffuse.ToUpperInvariant()) });
        Assert.Null(o.Error);
        Assert.Equal(HeadDiffuse.ToUpperInvariant(), ShapeOf(o.WrittenBytes, "FemaleHead")!.Textures.Single(t => t.Slot == 0).Path);
    }

    [Fact]
    public void TwoOpsOneAlreadyThereWritesBoth()
    {
        var o = NifService.Set(Guard(), new[] { OwnValue("set_flags"), new NifSetOp(NifSetOpKind.SetScale, "GuardShape", Scale: 2f) });
        Assert.Null(o.Error);
        Assert.Equal(2, o.Report!.Ops.Count);
        Assert.Equal(2f, ShapeOf(o.WrittenBytes, "GuardShape")!.Scale);
    }

    [Fact]
    public void TwoOpsBothAlreadyThereNameBothAndWriteNothing()
    {
        var o = NifService.Set(Guard(), new[] { OwnValue("set_flags"), OwnValue("set_scale") });
        Assert.True(o.Unchanged, o.Error);
        Assert.Equal("SetFlags on 'GuardShape' already reads 0x400000E; SetScale on 'GuardShape' already reads 1.25"
                     + " — nothing to change. Nothing was written.", o.Error);
    }

    [Fact]
    public void ARenameDifferingOnlyInCaseWrites()
    {
        var o = NifService.Set(Guard(), new[] { new NifSetOp(NifSetOpKind.RenameShape, "GuardShape", NewName: "guardshape") });
        Assert.Null(o.Error);
        Assert.NotNull(ShapeOf(o.WrittenBytes, "guardshape"));
    }

    [Fact]
    public void AScaleJustOutsideTheToleranceWrites()
    {
        var o = NifService.Set(Guard(), new[] { new NifSetOp(NifSetOpKind.SetScale, "GuardShape", Scale: 1.2501f) });
        Assert.Null(o.Error);
        Assert.Equal(1.2501f, ShapeOf(o.WrittenBytes, "GuardShape")!.Scale);
    }

    // Pins unchanged behaviour: set_partition with no index on a two-partition shape is refused even when partition 0
    // already reads as asked.
    [Fact]
    public void APartitionWithNoIndexOnTwoPartitionsIsRefusedEvenWhenTheFirstAlreadyReads()
    {
        var o = NifService.Set(Guard(), new[] { new NifSetOp(NifSetOpKind.SetPartition, "GuardShape", BodyPartId: 30) });
        Assert.False(o.Unchanged);
        Assert.Equal("shape 'GuardShape' has 2 partitions — pass partition_index to say which. Nothing was written.", o.Error);
    }

    // Pins unchanged behaviour: an op's own refusal still answers ahead of "already there".
    [Fact]
    public void ARefusalAfterAnOpAlreadyThereStillAnswers()
    {
        var o = NifService.Set(Guard(), new[] { OwnValue("set_flags"), new NifSetOp(NifSetOpKind.SetFlags, "Nope", Flags: 1) });
        Assert.False(o.Unchanged);
        Assert.StartsWith("no shape or node named 'Nope'", o.Error);
    }

    // Pins unchanged behaviour: the header-string form keeps its own sentence.
    [Fact]
    public void TheHeaderStringFormKeepsItsOwnSentence()
    {
        var o = NifService.Set(Guard(), new[] { new NifSetOp(NifSetOpKind.SetPath, GuardTriPath, Path: GuardTriPath) });
        Assert.False(o.Unchanged);
        Assert.Equal($"the header string '{GuardTriPath}' already reads that way — nothing to change. Nothing was written.", o.Error);
    }
}
