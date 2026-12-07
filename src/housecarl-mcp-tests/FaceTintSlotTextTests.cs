using System.ComponentModel;
using System.Reflection;
using HousecarlCore;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>A head's slot-6 string does not decide the face tint; the game loads the .dds at the NPC's own key (#1556).
/// The nif_set and copy descriptions and docs/facegen.md say so, and the facegen family has no slot-6 class.</summary>
[Trait("tier", "unit")]
public sealed class FaceTintSlotTextTests
{
    static string ParamDescription(MethodInfo m, string param)
        => m.GetParameters().Single(p => p.Name == param).GetCustomAttribute<DescriptionAttribute>()!.Description;

    static string NifSetPath => ParamDescription(typeof(NifTools).GetMethod(nameof(NifTools.NifSet))!, "path");

    static string CopyText => typeof(CopyTools).GetMethod(nameof(CopyTools.Copy))!.GetCustomAttribute<DescriptionAttribute>()!.Description;

    static string FaceGenDoc => File.ReadAllText(Path.Combine(HarnessPaths.RepoRoot, "docs", "facegen.md"));

    [Fact]
    public void NifSetSaysSlot6IsNotTheFaceFix()
    {
        var text = NifSetPath;
        Assert.Contains("slot 6 is tidiness, not a face fix", text);
        Assert.Contains("builds the tint path from the face's key", text);
        Assert.DoesNotContain("renders grey even after the files are renamed", text);
    }

    [Fact]
    public void CopySaysTheFaceTintComesFromTheNpcsOwnPath()
    {
        var text = CopyText;
        Assert.Contains("loads it from the keyed facetint path of the NPC the face is drawn from", text);
        Assert.DoesNotContain("6 for a head mesh's tint", text);
    }

    [Fact]
    public void FaceGenDocSaysTheKeyedTintDecidesTheFace()
    {
        var text = string.Join(' ', FaceGenDoc.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("loads that `.dds`, whatever slot 6 names", text);
        Assert.Contains("the game loads the tint from the keyed path of the NPC the face is drawn from, not from the `.nif`'s slot 6", text);
        Assert.DoesNotContain("slot 6 needs rewriting", text);
        Assert.DoesNotContain("a rename alone leaves that path pointing at the old FormID", text);
    }

    [Fact]
    public void TheFaceGenFamilyHasNoSlot6Class()
    {
        Assert.Null(FaceGenCheck.ClassFor("tint_path_mismatch"));
        Assert.Equal(
            new[] { "tint_absent", "mesh_absent", "bake_absent", "split_bake", "stale_bake", "family_split",
                    "foreign_index", "inert", "never_baked" },
            FaceGenCheck.Registered.Select(FaceGenCheck.Token));
    }
}
