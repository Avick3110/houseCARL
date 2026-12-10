using System.Linq;
using HousecarlCore;
using Xunit;
using static HousecarlMcpTests.NifInspectFixtures;

namespace HousecarlMcpTests;

/// <summary>NifService.Inspect reads a shape's shader: block, layout, type, both flag words by the library's own bit
/// names, every lighting value, and texture slot names derived from type and flags. Where it cannot read a value (a
/// block the library only stubs, or a non-Skyrim layout) it reports nothing rather than a constant.</summary>
[Trait("tier", "unit")]
public sealed class NifShaderDecodeTests
{
    static readonly NifInspectOutcome Sk = NifService.Inspect(NifInspectFixtures.BuildSyntheticSe());
    static readonly NifInspectOutcome Fo4 = NifService.Inspect(NifInspectFixtures.BuildSyntheticSe(streamVersion: 130));
    static readonly NifInspectOutcome Effect = NifService.Inspect(NifInspectFixtures.BuildSyntheticEffectShader());

    static NifShape SkShape => Sk.Inspect!.Shapes.Single(s => s.Name == "GuardShape");
    static NifShader SkShader => SkShape.Shader ?? throw new Xunit.Sdk.XunitException("no shader on the SK shape");
    static NifShape Fo4Shape => Fo4.Inspect!.Shapes.Single(s => s.Name == "GuardShape");
    static NifShader Fo4Shader => Fo4Shape.Shader ?? throw new Xunit.Sdk.XunitException("no shader on the FO4 shape");
    static NifShader EffectShader => Effect.Inspect!.Shapes.Single(s => s.Name == "EffectShape").Shader
        ?? throw new Xunit.Sdk.XunitException("no shader on the effect shape");

    static string? Slot(NifShape s, int n) => s.Textures.FirstOrDefault(t => t.Slot == n)?.Use?.Name;

    // probe: "shader block + game layout + TYPE enum read"
    [Fact]
    public void TheShaderBlockLayoutAndTypeRead()
    {
        Assert.Equal("BSLightingShaderProperty", SkShader.BlockType);
        Assert.Equal("SK", SkShader.GameType);
        Assert.Equal("SkinTint", SkShader.ShaderType);
    }

    // probe: "SLSF1 decodes to its named bits, in bit order"
    [Fact]
    public void Slsf1DecodesToItsNamedBitsInBitOrder()
    {
        var w = SkShader.Flags1!;
        Assert.Equal(("SLSF1", 0x1003u, 0u), (w.Label, w.Raw, w.UnknownBits));
        Assert.Equal(new[] { "Specular", "Skinned", "Model_Space_Normals" }, w.Names);
    }

    // probe: "SLSF2 decodes to its named bits"
    [Fact]
    public void Slsf2DecodesToItsNamedBits()
    {
        var w = SkShader.Flags2!;
        Assert.Equal(("SLSF2", 0x2000011u, 0u), (w.Label, w.Raw, w.UnknownBits));
        Assert.Equal(new[] { "ZBuffer_Write", "Double_Sided", "Soft_Lighting" }, w.Names);
    }

    // probe: "emissive colour round-trips exactly"
    [Fact]
    public void TheEmissiveColourRoundTripsExactly()
    {
        var e = SkShader.EmissiveColor;
        Assert.NotNull(e);
        Assert.Equal((0.25f, 0.5f, 0.75f), (e!.R, e.G, e.B));
    }

    // probe: "every lighting value round-trips its authored value, none of them the old stub constant"
    [Fact]
    public void EveryLightingValueRoundTripsItsAuthoredValue()
    {
        Assert.Equal(30f, SkShader.Glossiness);
        Assert.Equal(1.5f, SkShader.SpecularStrength);
        Assert.Equal(2.5f, SkShader.EmissiveMultiple);
        Assert.Equal(0.5f, SkShader.Alpha);
        var c = SkShader.SpecularColor;
        Assert.NotNull(c);
        Assert.Equal((1f, 0.5f, 0.25f), (c!.R, c.G, c.B));
    }

    // probe: "texture slots carry their SEMANTIC names, derived from shader type + flags"
    [Theory]
    [InlineData(0, "Diffuse")]
    [InlineData(1, "Normal")]
    [InlineData(2, "SoftLighting")]
    [InlineData(7, "Specular")]
    public void TextureSlotsCarryTheirSemanticNamesFromShaderTypeAndFlags(int slot, string name)
        => Assert.Equal(name, Slot(SkShape, slot));

    // probe: "an UNDETERMINED slot stays unnamed rather than getting a confident wrong label"; pins unchanged behaviour
    [Fact]
    public void AnUndeterminedSlotStaysUnnamed()
    {
        var use = SkShape.Textures.Single(t => t.Slot == 4).Use;
        Assert.NotNull(use);
        Assert.Equal(SlotRead.NotRead, use!.Read);
        Assert.Null(use.Name);
    }

    /// <summary>The shapes-section line nif_inspect prints for <paramref name="slot"/> of a one-shape mesh with that shader
    /// type and flags.</summary>
    static string SlotLine(string type, string flags, int slot)
    {
        var text = Render(FakeData(NifService.Inspect(NifInspectFixtures.BuildSlotShape(type, flags)).Inspect, null), new[] { "shapes" });
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith($"tex[{slot}]", StringComparison.Ordinal));
        return line ?? throw new Xunit.Sdk.XunitException($"no tex[{slot}] line in:\n{text}");
    }

    static string Expected(int slot, string label) => $@"tex[{slot}] ({label}): textures\slot\s{slot}.dds";

    /// <summary>The slot table's meaning where the shipped names were wrong, unnamed or guessed (#1502): each row
    /// printed something else before the table.</summary>
    [Theory]
    [InlineData("FaceTint", "", 3, "Detail")]                                   // the face detail map
    [InlineData("Default", "SLSF2.Rim_Lighting", 2, "RimLighting")]             // rim light alone reads slot 2
    [InlineData("SkinTint", "", 6, "not read")]                                 // skin tint holds a colour, no texture
    [InlineData("HairTint", "", 6, "not read")]                                 // hair tint holds a colour, no texture
    [InlineData("SkinTint", "", 2, "not read")]                                 // no subsurface on skin tint
    [InlineData("MultiLayerParallax", "", 4, "Environment")]                    // MLP holds env without an env flag
    [InlineData("MultiLayerParallax", "", 5, "EnvironmentMask")]
    [InlineData("GlowShader", "", 2, "GlowMap")]                                // the material follows the type
    [InlineData("Default", "SLSF2.Glow_Map", 2, "unsettled")]                   // flag without type
    [InlineData("Default", "SLSF1.Parallax", 3, "unsettled")]
    [InlineData("Default", "SLSF1.Parallax_Occlusion", 3, "unsettled")]
    [InlineData("Default", "SLSF1.Facegen_Detail_Map", 3, "unsettled")]
    [InlineData("Default", "SLSF1.Environment_Mapping", 4, "unsettled")]
    [InlineData("Default", "SLSF1.Environment_Mapping", 5, "unsettled")]
    [InlineData("Default", "SLSF1.Eye_Environment_Mapping", 4, "unsettled")]
    [InlineData("Default", "SLSF1.Eye_Environment_Mapping", 5, "unsettled")]
    [InlineData("Default", "SLSF2.Multi_Layer_Parallax", 4, "unsettled")]
    [InlineData("Default", "SLSF2.Multi_Layer_Parallax", 5, "unsettled")]
    [InlineData("Default", "SLSF2.Multi_Layer_Parallax", 6, "unsettled")]
    [InlineData("Default", "SLSF1.Model_Space_Normals", 7, "unsettled")]        // MSN without Specular: sources differ
    [InlineData("Snow", "", 4, "unsettled")]                                    // snow declares 4/5, holds no texture
    [InlineData("SparkleSnow", "", 5, "unsettled")]
    [InlineData("TreeAnim", "", 8, "not read")]                                 // the ninth slot, whatever the type
    [InlineData("TreeAnim", "SLSF2.Soft_Lighting", 2, "unsettled")]             // no lighting material for the type
    [InlineData("LODLandscape", "SLSF2.Back_Lighting", 7, "unsettled")]         // landscape layers come from records
    [InlineData("Default", "SLSF2.Unused01", 2, "Emissive")]                    // True PBR
    [InlineData("Default", "SLSF2.Unused01", 3, "Displacement")]
    [InlineData("Default", "SLSF2.Unused01", 4, "not read")]
    [InlineData("Default", "SLSF2.Unused01", 5, "RMAOS")]
    [InlineData("Default", "SLSF2.Unused01", 6, "Features1")]
    [InlineData("Default", "SLSF2.Unused01|SLSF2.Back_Lighting", 7, "Features0")]
    [InlineData("EnvironmentMap", "SLSF2.Unused01", 4, "unsettled")]            // PBR flag off the Default type
    [InlineData("Default", "", 4, "not read")]                                  // Default holds no env
    [InlineData("Default", "", 8, "not read")]                                  // the ninth slot is never read
    public void ASlotPrintsTheSlotTablesMeaning(string type, string flags, int slot, string label)
        => Assert.Equal(Expected(slot, label), SlotLine(type, flags, slot));

    const string FaceGen = "SLSF1.Facegen_Detail_Map";

    /// <summary>A FaceTint shape's slot 2 by flag, from the stock shader package (#1514): FaceGen without Soft or Rim
    /// samples no slot 2, and no stock FaceGen shader carries Rim, so slots 2 to 7 are unsettled there on any type.</summary>
    [Theory]
    [InlineData("FaceTint", FaceGen, 2, "not read")]                                          // was SubsurfaceTint
    [InlineData("FaceTint", "", 2, "not read")]                                               // was SubsurfaceTint
    [InlineData("FaceTint", FaceGen + "|SLSF2.Rim_Lighting", 2, "unsettled")]                 // was SubsurfaceTint
    [InlineData("FaceTint", FaceGen + "|SLSF2.Rim_Lighting", 3, "unsettled")]                 // was Detail
    [InlineData("FaceTint", FaceGen + "|SLSF2.Rim_Lighting", 6, "unsettled")]                 // was TintMask
    [InlineData("FaceTint", FaceGen + "|SLSF2.Soft_Lighting|SLSF2.Rim_Lighting", 2, "unsettled")] // was SoftLighting
    [InlineData("Default", FaceGen + "|SLSF2.Rim_Lighting", 2, "unsettled")]                  // the flag picks the technique, not the type
    [InlineData("FaceTint", "SLSF2.Rim_Lighting", 2, "RimLighting")]                          // no FaceGen flag: technique 0 has Rim shaders
    public void AFaceTintSlotFollowsTheStockShaders(string type, string flags, int slot, string label)
        => Assert.Equal(Expected(slot, label), SlotLine(type, flags, slot));

    /// <summary>Names the table keeps as they shipped; these pin unchanged behaviour and pass without the table too.</summary>
    [Theory]
    [InlineData("Default", "", 0, "Diffuse")]
    [InlineData("Default", "", 1, "Normal")]
    [InlineData("Parallax", "", 3, "Height")]
    [InlineData("FaceTint", "", 6, "TintMask")]
    [InlineData("FaceTint", "SLSF2.Soft_Lighting", 2, "SoftLighting")]
    [InlineData("FaceTint", FaceGen + "|SLSF2.Soft_Lighting", 2, "SoftLighting")]  // a vanilla adult head's flags
    [InlineData("FaceTint", FaceGen, 6, "TintMask")]
    [InlineData("FaceTint", FaceGen + "|SLSF2.Rim_Lighting", 0, "Diffuse")]        // slots 0-1 before the FaceGen+Rim case
    [InlineData("FaceTint", FaceGen + "|SLSF2.Rim_Lighting", 1, "Normal")]
    [InlineData("Default", "SLSF2.Unused01|" + FaceGen + "|SLSF2.Rim_Lighting", 2, "Emissive")] // True PBR before it
    [InlineData("GlowShader", "SLSF2.Glow_Map", 2, "GlowMap")]
    [InlineData("EyeEnvmap", "", 4, "Environment")]
    [InlineData("EnvironmentMap", "SLSF1.Environment_Mapping", 5, "EnvironmentMask")]
    [InlineData("MultiLayerParallax", "", 6, "InnerLayer")]
    [InlineData("Default", "SLSF2.Back_Lighting|SLSF1.Model_Space_Normals|SLSF1.Specular", 7, "BacklightMask")]
    [InlineData("Default", "SLSF1.Specular|SLSF1.Model_Space_Normals", 7, "Specular")]
    public void ASlotKeepsTheNameItShippedWith(string type, string flags, int slot, string label)
        => Assert.Equal(Expected(slot, label), SlotLine(type, flags, slot));

    /// <summary>Each type a rule lists, each held alone, and the orders the table relies on: slot 2's GlowShader rule
    /// before its flag rules, and the universal slots 0-1 before the types with no slot material.</summary>
    [Theory]
    [InlineData("ParallaxOcc", "", 3, "Height")]
    [InlineData("EnvironmentMap", "", 4, "Environment")]
    [InlineData("EyeEnvmap", "", 5, "EnvironmentMask")]
    [InlineData("LODObjects", "SLSF2.Soft_Lighting", 2, "unsettled")]
    [InlineData("LODObjectsHD", "SLSF2.Soft_Lighting", 2, "unsettled")]
    [InlineData("Cloud", "SLSF2.Soft_Lighting", 2, "unsettled")]
    [InlineData("MultitextureLandscape", "SLSF2.Back_Lighting", 7, "unsettled")]
    [InlineData("LODLandscapeNoise", "SLSF2.Back_Lighting", 7, "unsettled")]
    [InlineData("MultitextureLandscapeLODBlend", "SLSF2.Back_Lighting", 7, "unsettled")]
    [InlineData("GlowShader", "SLSF2.Soft_Lighting", 2, "GlowMap")]           // the type rule before the flag rules
    [InlineData("TreeAnim", "", 0, "Diffuse")]                                // slots 0-1 read on every type
    [InlineData("LODLandscape", "", 1, "Normal")]
    public void ARuleHoldsEachTypeItListsAndItsPlaceInOrder(string type, string flags, int slot, string label)
        => Assert.Equal(Expected(slot, label), SlotLine(type, flags, slot));

    /// <summary>nif_set's texture_slot description names slot 2's meanings as the table has them, with no subsurface (#1514).</summary>
    [Fact]
    public void TheTextureSlotDescriptionNamesSlot2AsTheTableDoes()
    {
        var text = typeof(HousecarlMcp.NifTools).GetMethod(nameof(HousecarlMcp.NifTools.NifSet))!.GetParameters()
            .Single(p => p.Name == "texture_slot").GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
            .Cast<System.ComponentModel.DescriptionAttribute>().Single().Description;
        Assert.Contains("slot 2 may be glow, soft lighting or rim lighting", text);
        Assert.DoesNotContain("subsurface", text, StringComparison.OrdinalIgnoreCase);
    }

    // probe: "the FO4-layout mesh parses clean" + "the fixture really is read as the FO4 layout"
    [Fact]
    public void TheStream130MeshParsesCleanAsTheFo4Layout()
    {
        Assert.Null(Fo4.Error);
        Assert.Equal("FO4", Fo4Shader.GameType);
    }

    // probe: "NOT-SKYRIM — every slot is UNNAMED on a non-SK layout, including the ones nifly's helpers answer 'true' for"
    [Fact]
    public void EverySlotIsUnnamedOnANonSkyrimLayout()
    {
        Assert.NotEmpty(Fo4Shape.Textures);
        Assert.All(Fo4Shape.Textures, t => Assert.Null(t.Use));
    }

    // probe: "NOT-SKYRIM — every lighting value is DECLINED on a non-SK layout" (glossiness would read the constant 80)
    [Fact]
    public void EveryLightingValueIsDeclinedOnANonSkyrimLayout()
    {
        Assert.Null(Fo4Shader.Glossiness);
        Assert.Null(Fo4Shader.SpecularStrength);
        Assert.Null(Fo4Shader.SpecularColor);
        Assert.Null(Fo4Shader.EmissiveColor);
        Assert.Null(Fo4Shader.EmissiveMultiple);
        Assert.Null(Fo4Shader.Alpha);
    }

    // probe: "the effect-shader mesh parses clean" + "the fixture really is an SK-layout effect shader, and it reports NO shader type"
    [Fact]
    public void TheEffectShaderMeshIsSkLayoutWithNoShaderType()
    {
        Assert.Null(Effect.Error);
        Assert.Equal(("BSEffectShaderProperty", "SK"), (EffectShader.BlockType, EffectShader.GameType));
        Assert.Null(EffectShader.ShaderType);
    }

    // probe: "every lighting value this block only STUBS is reported as unread"
    [Fact]
    public void EveryLightingValueABlockOnlyStubsIsReportedUnread()
    {
        Assert.Null(EffectShader.EmissiveColor);
        Assert.Null(EffectShader.EmissiveMultiple);
        Assert.Null(EffectShader.Glossiness);
        Assert.Null(EffectShader.SpecularStrength);
        Assert.Null(EffectShader.SpecularColor);
        Assert.Null(EffectShader.Alpha);
    }

    // probe: "an unnamed bit is surfaced as a residual mask, and a combo member peels before its constituent bits"
    [Fact]
    public void AnUnnamedBitIsAResidualMaskAndAComboPeelsBeforeItsParts()
    {
        var w = NifService.DecodeFlagWord("TEST", (NifInspectFixtures.GappedFlags)0x1D);
        Assert.Equal((0x1Du, 0x10u), (w.Raw, w.UnknownBits));
        Assert.Equal(new[] { "Beta", "Combo" }, w.Names);
    }
}
