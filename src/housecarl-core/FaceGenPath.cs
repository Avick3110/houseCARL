namespace HousecarlCore;

/// <summary>Which FaceGen file: the head mesh (.nif under facegeom) or the face tint (.dds under facetint).</summary>
public enum FaceGenSlot { Mesh, Tint }

/// <summary>The words for a FaceGen slot; the path itself is spelled where it is read (docs/facegen.md).</summary>
public static class FaceGenPath
{
    public static FaceGenSlot Other(FaceGenSlot slot) => slot == FaceGenSlot.Mesh ? FaceGenSlot.Tint : FaceGenSlot.Mesh;

    public static string Token(FaceGenSlot slot) => slot == FaceGenSlot.Mesh ? "mesh" : "tint";
}
