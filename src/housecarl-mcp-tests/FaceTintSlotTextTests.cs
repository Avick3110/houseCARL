using System.ComponentModel;
using System.Reflection;
using System.Text.RegularExpressions;
using HousecarlCore;
using HousecarlGenerator;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>A head's slot-6 string does not decide the face tint; the game loads the .dds at the face's key (#1556).
/// The nif_set and copy descriptions and docs/facegen.md say so, and no clause of theirs ties the face to slot 6.</summary>
[Trait("tier", "unit")]
public sealed class FaceTintSlotTextTests
{
    static string ParamDescription(MethodInfo m, string param)
        => m.GetParameters().Single(p => p.Name == param).GetCustomAttribute<DescriptionAttribute>()!.Description;

    static string NifSetPath => ParamDescription(typeof(NifTools).GetMethod(nameof(NifTools.NifSet))!, "path");

    static string CopyText => typeof(CopyTools).GetMethod(nameof(CopyTools.Copy))!.GetCustomAttribute<DescriptionAttribute>()!.Description;

    static string FaceGenDoc
        => string.Join(' ', File.ReadAllText(Path.Combine(HarnessPaths.RepoRoot, "docs", "facegen.md"))
                                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Every clause that names slot 6 beside a dark-face word, or says slot 6 needs or must be rewritten.</summary>
    static IEnumerable<string> RenderClaimsOnSlot6(string text)
        => Regex.Split(text, @"[.;:!?](?:\s|$)")
                .Where(c => Regex.IsMatch(c, @"slot[ -]6\s+(needs|must|is required)", RegexOptions.IgnoreCase)
                         || (Regex.IsMatch(c, @"slot[ -]6", RegexOptions.IgnoreCase)
                             && Regex.IsMatch(c, @"\b(grey|gray|dark|black|purple|until|stays?)\b", RegexOptions.IgnoreCase)));

    [Fact]
    public void NifSetSaysSlot6IsNotTheFaceFix()
    {
        var text = NifSetPath;
        Assert.Contains("slot 6 is tidiness, not a face fix", text);
        Assert.Contains("both the head .nif and the .dds", text);
        Assert.Empty(RenderClaimsOnSlot6(text));
    }

    [Fact]
    public void CopySaysTheFaceTintComesFromTheKeyedPath()
    {
        var text = CopyText;
        Assert.Contains("whatever the head's slot 6 names", text);
        Assert.Empty(RenderClaimsOnSlot6(text));
    }

    [Fact]
    public void FaceGenDocSaysTheKeyedTintDecidesTheFace()
    {
        var text = FaceGenDoc;
        Assert.Contains("loads that `.dds`, whatever slot 6 names", text);
        Assert.Contains("not from the `.nif`'s slot 6", text);
        Assert.Empty(RenderClaimsOnSlot6(text));
    }
}

/// <summary>The facegen check judges the canonical pair only: a head whose slot 6 names another key is no finding.</summary>
[Trait("tier", "integration")]
public sealed class FaceTintSlotCheckTests
{
    [Fact]
    public void ACleanPairWhoseHeadSlot6NamesAnotherKeyIsNotReported()
    {
        using var w = new FaceGenWorld();
        var clean = w.Npcs["HcFgClean"];
        var mesh = Path.Combine(w.Root, "instance", "mods", FaceGenWorld.BaseMod, FaceGenFixturePath.For(clean, FaceGenSlot.Mesh));
        var otherTint = FaceGenFixturePath.For(w.Npcs["HcFgStale"], FaceGenSlot.Tint);
        File.WriteAllBytes(mesh, NifSetMeshes.Textured(new[]
        {
            @"textures\actors\character\male\malehead.dds", @"textures\actors\character\male\malehead_msn.dds",
            "", "", "", "", otherTint, "", "",
        }));

        var text = CheckTools.CheckTool(w.Svc, findings: new[] { "facegen" }, max_chars: 60000);
        Assert.Contains("'HcFgStale'", text, StringComparison.Ordinal);   // the sweep ran and listed rows
        Assert.DoesNotContain("'HcFgClean'", text, StringComparison.Ordinal);
        w.AssertNoHandlesLeft();
    }
}
