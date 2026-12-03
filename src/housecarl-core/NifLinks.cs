using NiflySharp;
using NiflySharp.Blocks;

namespace HousecarlCore;

/// <summary>What a file a NIF names is: a texture, an HDT-SMP physics XML, or a BODYTRI morph file. The kind decides
/// how the string becomes a Data path.</summary>
public enum NifLinkKind { Texture, Smp, BodyTri }

/// <summary>One file a mesh names: where in the mesh (<paramref name="Where"/>), the string as stored, its kind, and
/// the Data path it names, or why it names none. On a texture-set slot of a Skyrim-layout shader, <paramref name="Slot"/>
/// is what the slot table says the slot is (<see cref="NifService.SlotUse"/>), else null.</summary>
public sealed record NifLink(string Where, string Raw, NifLinkKind Kind, string? DataPath, string? Error, TextureSlotUse? Slot = null);

/// <summary>The file-to-file references of one mesh: every texture-set slot, every effect-shader texture, and the root
/// node's <c>HDT Skinned Mesh Physics Object</c> and <c>BODYTRI</c> string extra data. Each string goes through the one
/// link-to-Data-path door (docs/architecture/assets.md, From a link to a Data path).</summary>
public static class NifLinks
{
    /// <summary>The kind as every surface spells it: texture, smp, bodytri.</summary>
    public static string Token(this NifLinkKind kind) => kind.Edge().Token();

    /// <summary>The string extra data FSMP reads off the root node for a mesh's physics XML.</summary>
    public const string SmpKey = "HDT Skinned Mesh Physics Object";

    /// <summary>The string extra data that names a body's morph file, relative to meshes\.</summary>
    public const string BodyTriKey = "BODYTRI";

    /// <summary>Every site at which the mesh names a file, in block order, one per site; or why the mesh will not read.
    /// A null, empty or whitespace-only string names no file.</summary>
    public static (IReadOnlyList<NifLink>? Links, string? Error) Read(byte[] bytes)
    {
        var (nif, err) = NifService.Load(bytes);
        return nif is null ? (null, err) : Read(nif);
    }

    /// <summary>The links of a mesh already parsed, so an inspect that also wants them parses once.</summary>
    internal static (IReadOnlyList<NifLink>? Links, string? Error) Read(NifFile nif)
    {
        try { return (Collect(nif), null); }
        catch (Exception ex) { return (null, $"the mesh parsed but reading its links failed — {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>Each file once, at its first site: the list a file edge wants, where a second site adds no file. The kept
    /// site carries the most-read slot use among the file's sites, so a slot no shader loads never hides one that does.</summary>
    public static IReadOnlyList<NifLink> FirstSites(IReadOnlyList<NifLink> links)
    {
        var first = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<NifLink>();
        foreach (var l in links)
        {
            var key = l.Kind + "|" + l.Raw;
            if (!first.TryGetValue(key, out int i)) { first[key] = kept.Count; kept.Add(l); }
            else if (Rank(l.Slot) > Rank(kept[i].Slot)) kept[i] = kept[i] with { Slot = l.Slot };
        }
        return kept;
    }

    /// <summary>How strongly a site is read: not read, unsettled, then read or not a modelled slot.</summary>
    static int Rank(TextureSlotUse? use) => use?.Read switch { SlotRead.NotRead => 0, SlotRead.Unsettled => 1, _ => 2 };

    static List<NifLink> Collect(NifFile nif)
    {
        var links = new List<NifLink>();
        void Add(string where, string? raw, NifLinkKind kind, TextureSlotUse? slot = null)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            try { links.Add(new NifLink(where, raw, kind, DataPathOf(raw, kind), null, slot)); }
            catch (ArgumentException ex) { links.Add(new NifLink(where, raw, kind, null, ex.Message, slot)); }
        }

        // FSMP reads only the root node's own extra data (hdtDefaultBBP.cpp scanBBP), so only the roots are read.
        foreach (var root in nif.GetRootNodes())
        {
            if (root.ExtraDataList is null) continue;
            foreach (var r in root.ExtraDataList.References)
                if (nif.GetBlock(r) is NiStringExtraData sd && sd.Name?.String is { } key)
                {
                    if (string.Equals(key, SmpKey, StringComparison.OrdinalIgnoreCase)) Add($"root extra data '{SmpKey}'", sd.StringData?.String, NifLinkKind.Smp);
                    else if (string.Equals(key, BodyTriKey, StringComparison.OrdinalIgnoreCase)) Add($"root extra data '{BodyTriKey}'", sd.StringData?.String, NifLinkKind.BodyTri);
                }
        }

        foreach (var shape in nif.GetShapes())
        {
            var name = shape.Name?.String ?? "";
            var shader = nif.GetShader(shape);
            if (shader?.TextureSetRef is not null && nif.GetBlock(shader.TextureSetRef) is BSShaderTextureSet ts)
                for (int i = 0; i < ts.Textures.Count; i++)
                    if (!string.IsNullOrWhiteSpace(ts.Textures[i]?.Content))
                        Add($"shape '{name}' texture slot {i}", ts.Textures[i].Content, NifLinkKind.Texture, NifService.SlotUse(i, shader));
            if (shader is BSEffectShaderProperty fx)
            {
                Add($"shape '{name}' effect source texture", fx.SourceTexture?.Content, NifLinkKind.Texture);
                Add($"shape '{name}' effect greyscale texture", fx.GreyscaleTexture?.Content, NifLinkKind.Texture);
                Add($"shape '{name}' effect env map texture", fx.EnvMapTexture?.Content, NifLinkKind.Texture);
                Add($"shape '{name}' effect normal texture", fx.NormalTexture?.Content, NifLinkKind.Texture);
                Add($"shape '{name}' effect env mask texture", fx.EnvMaskTexture?.Content, NifLinkKind.Texture);
            }
        }
        return links;
    }

    /// <summary>The Data path a link names: a texture through the typed door, an SMP XML as Data-relative (FSMP reads it
    /// from Data), a BODYTRI as meshes-relative. Throws <see cref="ArgumentException"/> naming the string.</summary>
    public static string DataPathOf(string raw, NifLinkKind kind) => kind switch
    {
        NifLinkKind.Texture => AssetDataPath.For(raw, AssetLinkKind.Texture),
        NifLinkKind.BodyTri => AssetDataPath.For(raw, AssetLinkKind.Model),
        _ => AssetResolver.ValidateRelPath(raw),
    };
}
