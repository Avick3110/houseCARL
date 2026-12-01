using HousecarlCore;
using Mutagen.Bethesda.Plugins;

namespace HousecarlGenerator;

/// <summary>The FaceGen path for an NPC FormKey, spelled the way docs/facegen.md gives it, for building face fixtures in tests and probes;
/// spelled apart from the product's own check, so a test sees the two drift.</summary>
internal static class FaceGenFixturePath
{
    /// <summary>The Data-relative folder each slot's files live under, trailing separator included.</summary>
    public static string Root(FaceGenSlot slot) => slot == FaceGenSlot.Mesh
        ? @"meshes\actors\character\facegendata\facegeom\"
        : @"textures\actors\character\facegendata\facetint\";

    static string Extension(FaceGenSlot slot) => slot == FaceGenSlot.Mesh ? ".nif" : ".dds";

    /// <summary>The Data-relative FaceGen path for one NPC FormKey + slot. Backslash-separated.</summary>
    public static string For(FormKey fk, FaceGenSlot slot)
    {
        var master = fk.ModKey.FileName.ToString();          // the DEFINING plugin in the FormKey — never the winner
        var name = "00" + fk.ID.ToString("X6");              // index byte masked to 00, then the 6-hex local id
        return Root(slot) + master + "\\" + name + Extension(slot);
    }

    /// <summary>Both FaceGen paths for one NPC, mesh first — the dark-face pair placed together.</summary>
    public static IReadOnlyList<(FaceGenSlot Slot, string RelPath)> Both(FormKey fk)
        => new[] { (FaceGenSlot.Mesh, For(fk, FaceGenSlot.Mesh)), (FaceGenSlot.Tint, For(fk, FaceGenSlot.Tint)) };
}
