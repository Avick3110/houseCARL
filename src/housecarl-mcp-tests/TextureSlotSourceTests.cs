using System.Text.RegularExpressions;
using HousecarlCore;
using HousecarlGenerator;
using NiflySharp.Enums;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>The texture slot table (texture-slots.json) drives both nif_inspect's slot labels and the texture-reference
/// skill's printed table; the committed skill text matches a fresh print (#1502).</summary>
[Trait("tier", "unit")]
public sealed class TextureSlotSourceTests
{
    const string Remedy = "regenerate and commit the result: dotnet run --project src/housecarl-generator -c Release -- skill-text";

    static readonly string Shipped = File.ReadAllText(Path.Combine(HarnessPaths.RepoRoot, "src", "housecarl-core", "texture-slots.json"));

    static string SkillFile(string rel) => Path.Combine(HarnessPaths.RepoRoot, ".claude", "skills", rel);

    static TextureSlotTable With(string from, string to)
    {
        Assert.Contains(from, Shipped);
        return TextureSlotTable.From(Shipped.Replace(from, to));
    }

    [Fact]
    public void TheCommittedSkillRegionsMatchAFreshPrint()
    {
        var regions = TextureSlotSkillText.Regions();
        var texts = TextureSlotSkillText.Files.ToDictionary(rel => rel, rel => File.ReadAllText(SkillFile(rel)));
        foreach (var (rel, text) in texts)
            Assert.True(RuntimeFormatSkillText.Rewrite(text, regions, rel) == text, $"{rel}: a generated region differs from a fresh print. {Remedy}");
        Assert.Empty(RuntimeFormatSkillText.Unplaced(regions, texts.Values));
        Assert.All(regions, r => Assert.DoesNotContain("housecarl", r.Value, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>One edit to a rule changes both the label a shape gets and the skill's printed row.</summary>
    [Fact]
    public void ARenamedRuleChangesTheSlotLabelAndTheSkillText()
    {
        var t = With("\"name\": \"Detail\"", "\"name\": \"FaceDetail\"");
        Assert.Equal("FaceDetail", t.Use(3, BSLightingShaderType.FaceTint, 0, 0).Name);
        Assert.Contains("**FaceDetail** when type `FaceTint`", TextureSlotSkillText.Regions(t)["texture.slots"]);
        Assert.Equal("Detail", TextureSlotTable.Shipped.Use(3, BSLightingShaderType.FaceTint, 0, 0).Name);
    }

    /// <summary>The skill's slot-2 row names no subsurface map, and its before-the-rows list names the FaceGen+Rim case by
    /// its flags (#1514).</summary>
    [Fact]
    public void TheSkillPrintsTheFaceGenRimCaseByItsFlags()
    {
        var slots = TextureSlotSkillText.Regions()["texture.slots"];
        Assert.DoesNotContain("SubsurfaceTint", slots);
        Assert.Contains("- **flag `SLSF1.Facegen_Detail_Map` and `SLSF2.Rim_Lighting`**: unsettled, because the stock shader package", slots);
        Assert.Contains("- **type `TreeAnim` or `LODObjects` or `LODObjectsHD` or `Cloud`**: unsettled", slots);
    }

    [Fact]
    public void AFlagOrTypeNiflySharpDoesNotNameIsRefusedByName()
    {
        var flag = Assert.Throws<InvalidOperationException>(() => With("\"SLSF2.Rim_Lighting\"", "\"SLSF2.Rim_Light\""));
        Assert.Contains("'SLSF2.Rim_Light' is not a flag NiflySharp names", flag.Message);
        var type = Assert.Throws<InvalidOperationException>(() => With("\"types\": [\"GlowShader\"]", "\"types\": [\"Glow\"]"));
        Assert.Contains("'Glow' is not a shader type NiflySharp names", type.Message);
    }

    /// <summary>The evidence rule: every rule that names or unsettles a slot carries its source, and every source key it
    /// cites (a part's leading NK, CL, SP, ...) is one the table's sources define.</summary>
    [Fact]
    public void EveryRuleNamesItsSource()
    {
        var t = TextureSlotTable.Shipped;
        var rules = t.Slots.SelectMany(s => s.Reads.Concat(s.Unsettled)).Concat(t.UnsettledShapes).ToList();
        Assert.All(rules, r => Assert.NotEmpty(CitedKeys(r.Source)));
        Assert.All(rules.Select(r => r.Source).Concat(t.Slots.Select(s => s.Source)).Append(t.PbrSource).Append(t.TxstSource).Append(t.NifScanSource)
            .SelectMany(CitedKeys), key => Assert.True(t.Sources.ContainsKey(key), $"'{key}' is cited but not in sources"));
        Assert.All(t.Slots.SelectMany(s => s.Unsettled).Concat(t.UnsettledShapes), r => Assert.False(string.IsNullOrWhiteSpace(r.Why)));
        Assert.All(t.Slots.Where(s => s.Universal is not null || s.Reads.Count == 0), s => Assert.False(string.IsNullOrWhiteSpace(s.Source)));
        Assert.False(string.IsNullOrWhiteSpace(t.NifScanSource));
    }

    static IEnumerable<string> CitedKeys(string? source)
        => Regex.Matches(source ?? "", "(?:^|; )([A-Z]{2,4})(?=[ :])").Select(m => m.Groups[1].Value);
}

