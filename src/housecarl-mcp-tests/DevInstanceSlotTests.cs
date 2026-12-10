using HousecarlCore;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>nif_inspect's slot names on vanilla meshes of the dev instance, read only from the vanilla archive's copy
/// (#1502): the table's names on a FaceGen head, a Hair Tint hair and a Multi-Layer Parallax actor.</summary>
[Trait("tier", "integration")]
public sealed class DevInstanceSlotTests : IDisposable
{
    const string Vanilla = "Skyrim - Meshes0.bsa";
    readonly string _config = Path.Combine(Path.GetTempPath(), "hc-devslot-" + Guid.NewGuid().ToString("N") + ".json");

    public void Dispose() { try { File.Delete(_config); } catch { /* temp */ } }

    string Shapes(string mesh)
    {
        var svc = LoadOrderService.WithInstance(DevInstanceFactAttribute.Instance!, 0, new UserConfigStore(_config));
        return NifTools.NifInspect(svc, paths: new[] { mesh }, source_provider: Vanilla, sections: "shapes,shader", max_chars: 200_000);
    }

    [DevInstanceFact]
    public void TheVanillaHeadsSlot3IsItsDetailMap()
    {
        var text = Shapes(@"meshes\actors\character\facegendata\facegeom\skyrim.esm\00013255.nif");
        Assert.Contains(@"tex[3] (Detail): Actors\Character\Male\MaleHeadDetail_Rough01.dds", text, StringComparison.Ordinal);
        Assert.Contains("'MaleHeadNord': BSLightingShaderProperty  type FaceTint", text, StringComparison.Ordinal);
        Assert.Contains("tex[2] (SoftLighting): ", text, StringComparison.Ordinal);
    }

    /// <summary>A vanilla child head carries Facegen_Detail_Map without Soft or Rim lighting, and no stock FaceGen shader
    /// of that kind samples slot 2, so its _sk path is never drawn (#1514).</summary>
    [DevInstanceFact]
    public void AVanillaChildHeadsSlot2IsNotRead()
    {
        var text = Shapes(@"meshes\actors\character\facegendata\facegeom\dawnguard.esm\00003ff7.nif");
        Assert.Contains("'MaleHeadChild': BSLightingShaderProperty  type FaceTint", text, StringComparison.Ordinal);
        Assert.Contains(@"tex[2] (not read): Actors\Character\MaleChild\HeadHuman_sk.dds", text, StringComparison.Ordinal);
    }

    /// <summary>Vanilla hair carries only slots 0 and 1, so this pins the names it has and that no slot is a tint
    /// mask; the Hair Tint slot-6 case itself is held by NifShaderDecodeTests.</summary>
    [DevInstanceFact]
    public void AVanillaHairTintHairNamesOnlyDiffuseAndNormal()
    {
        var text = Shapes(@"meshes\actors\character\character assets\hair\maleorchair01.nif");
        Assert.Contains("'MaleOrcHair01': BSLightingShaderProperty  type HairTint", text, StringComparison.Ordinal);
        Assert.Contains(@"tex[0] (Diffuse): textures\actors\character\hair\HairLong.dds", text, StringComparison.Ordinal);
        Assert.Contains(@"tex[1] (Normal): textures\actors\character\hair\HairLong_n.dds", text, StringComparison.Ordinal);
        Assert.DoesNotContain("TintMask", text, StringComparison.Ordinal);
    }

    [DevInstanceFact]
    public void AVanillaMultiLayerParallaxShapeNamesItsEnvAndRimSlots()
    {
        var text = Shapes(@"meshes\actors\atronachfrost\character assets\atronachfrost.nif");
        Assert.Contains("'FrostAtronach03': BSLightingShaderProperty  type MultiLayerParallax", text, StringComparison.Ordinal);
        Assert.Contains(@"tex[2] (RimLighting): textures\dungeons\caves\IceCaveSubsurfacetint02.dds", text, StringComparison.Ordinal);
        Assert.Contains(@"tex[4] (Environment): textures\cubemaps\ShinyDull_e.dds", text, StringComparison.Ordinal);
        Assert.Contains(@"tex[6] (InnerLayer): textures\actors\frostatronach\FrostAtronachInner.dds", text, StringComparison.Ordinal);
        Assert.Contains(@"tex[7] (BacklightMask): textures\dungeons\caves\IceCaveSubsurfacetint02.dds", text, StringComparison.Ordinal);
    }
}
