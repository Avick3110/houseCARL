using Mutagen.Bethesda.Plugins;

namespace HousecarlCore;

// TextureReach — which shapes and slots reach each texture, built per call from the records, meshes and rules the
// caller read, and nothing held between calls. Contract in docs/architecture/textures.md, Reach.

/// <summary>How a texture reaches its use: a mesh's own texture set or effect shader, a record's alternate texture
/// swapping a shape's set, a texture-set record's own field, or a path a record lists outright.</summary>
public enum ReachVia { Mesh, AlternateTexture, TextureSet, Record }

/// <summary>One use of a texture: how it is reached; the mesh, shape (with its place among the mesh's shapes) and slot
/// or effect site where it sits, and what the slot table says that slot is on that shape (null off a Skyrim lighting
/// shader, and for a use with no shape); the texture-set record a swap or field comes from; the records that reach the
/// use; <see cref="BsaBindingUncertain"/> when the answer for its mesh or texture changes between houseCARL's archive
/// binding and the wider <c>X*.bsa</c> rule; <see cref="OutsideScopeNotChecked"/> when reach was scoped to named mods,
/// so records and meshes outside them were not read.</summary>
public sealed record TextureUse(string Texture, ReachVia Via, string? Mesh, int? ShapeIndex, string? Shape, int? Slot, string? Site,
                                TextureSlotUse? Use, FormKey? TextureSet, IReadOnlyList<FormKey> Records,
                                bool BsaBindingUncertain, bool OutsideScopeNotChecked)
{
    /// <summary>Every fact as one line, so two builds compare row for row.</summary>
    public string Key() => $"{Texture}|{Via}|{Mesh}|{ShapeIndex}|{Shape}|{Slot}|{Site}|{Use?.Read}:{Use?.Name}|{TextureSet}|"
                           + string.Join(",", Records) + $"|{BsaBindingUncertain}|{OutsideScopeNotChecked}";
}

/// <summary>A mesh's shapes as one read gave them, or why it gave none (no provider, unreadable, will not parse).</summary>
public sealed record MeshShapes(IReadOnlyList<ShapeTextures>? Shapes, string? Error);

public sealed class TextureReach
{
    readonly Dictionary<string, List<TextureUse>> _byTexture;

    /// <summary>Every use, ordered by texture, mesh, shape, slot and site.</summary>
    public IReadOnlyList<TextureUse> Uses { get; }

    /// <summary>The meshes reach read, and the error of each that gave no shapes.</summary>
    public IReadOnlyDictionary<string, string?> Meshes { get; }

    /// <summary>True when reach read only named mods' records and meshes.</summary>
    public bool Scoped { get; }

    TextureReach(List<TextureUse> uses, IReadOnlyDictionary<string, string?> meshes, bool scoped)
    {
        Uses = uses;
        Meshes = meshes;
        Scoped = scoped;
        _byTexture = uses.GroupBy(u => u.Texture, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Texture to shapes: every use of one texture (a Data path, any case or slash), empty when nothing reaches it.</summary>
    public IReadOnlyList<TextureUse> Of(string texture)
        => _byTexture.TryGetValue(AssetResolver.Normalize(texture), out var l) ? l : Array.Empty<TextureUse>();

    /// <summary>Shapes to textures: every reached shape of every mesh with the textures it uses, in mesh and shape order.</summary>
    public IEnumerable<IGrouping<(string? Mesh, int? ShapeIndex), TextureUse>> ByShape()
        => Uses.Where(u => u.Mesh is not null).GroupBy(u => (u.Mesh, u.ShapeIndex)).OrderBy(g => g.Key.Mesh, StringComparer.Ordinal).ThenBy(g => g.Key.ShapeIndex);

    /// <summary>Build reach from the records the caller read (winning bodies, rules already replayed), the texture-set
    /// records alternates name, each mesh's shapes (<paramref name="readMesh"/> is called once per mesh), and meshes in
    /// scope that no record named. <paramref name="bindingUncertain"/> says whether a Data path's answer changes under
    /// the wider archive binding.</summary>
    public static TextureReach Build(IEnumerable<ReachRecord> records, IReadOnlyDictionary<FormKey, ReachRecord> textureSets,
                                     Func<string, MeshShapes> readMesh, Func<string, bool> bindingUncertain, bool scoped,
                                     IEnumerable<string>? unnamedMeshes = null)
    {
        var rows = new Dictionary<(string, ReachVia, string?, int?, string?, int?, string?, FormKey?), (TextureUse Use, SortedSet<FormKey> Records)>();
        var meshes = new Dictionary<string, MeshShapes>(StringComparer.OrdinalIgnoreCase);
        var uncertain = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool Uncertain(string path) => uncertain.TryGetValue(path, out var u) ? u : uncertain[path] = bindingUncertain(path);

        void Add(string texture, ReachVia via, string? mesh, ShapeTextures? shape, int? slot, string? site, FormKey? txst, FormKey? record)
        {
            var key = (texture, via, mesh, shape?.Index, shape?.Shape, slot, site, txst);
            if (!rows.TryGetValue(key, out var row))
            {
                var use = new TextureUse(texture, via, mesh, shape?.Index, shape?.Shape, slot, site,
                                         slot is { } s && shape is not null ? shape.Use(s) : null, txst, Array.Empty<FormKey>(),
                                         Uncertain(texture) || (mesh is not null && Uncertain(mesh)), scoped);
                rows[key] = row = (use, new SortedSet<FormKey>(FormKeyOrder.Instance));
            }
            if (record is { } r) row.Records.Add(r);
        }

        MeshShapes Mesh(string path)
        {
            if (!meshes.TryGetValue(path, out var m)) meshes[path] = m = readMesh(path);
            return m;
        }

        foreach (var rec in records)
        {
            foreach (var t in rec.Textures) Add(t, ReachVia.Record, null, null, null, null, null, rec.Key);
            foreach (var (slot, t) in rec.TextureSetSlots) Add(t, ReachVia.TextureSet, null, null, slot, null, rec.Key, rec.Key);
            foreach (var model in rec.Models)
            {
                if (Mesh(model.Mesh).Shapes is not { } shapes) continue;
                foreach (var shape in shapes)
                {
                    var alt = model.Alternates.FirstOrDefault(a => string.Equals(a.Shape, shape.Shape, StringComparison.OrdinalIgnoreCase));
                    if (alt is not null && textureSets.TryGetValue(alt.TextureSet, out var set))
                        foreach (var (slot, t) in set.TextureSetSlots) Add(t, ReachVia.AlternateTexture, model.Mesh, shape, slot, null, alt.TextureSet, rec.Key);
                    else
                        foreach (var (slot, raw) in shape.Slots)
                            if (TextureKey(raw) is { } t) Add(t, ReachVia.Mesh, model.Mesh, shape, slot, null, null, rec.Key);
                    foreach (var (site, raw) in shape.Effect)
                        if (TextureKey(raw) is { } t) Add(t, ReachVia.Mesh, model.Mesh, shape, null, site, null, rec.Key);
                }
            }
        }

        foreach (var mesh in unnamedMeshes ?? Array.Empty<string>())
        {
            if (meshes.ContainsKey(mesh) || Mesh(mesh).Shapes is not { } shapes) continue;
            foreach (var shape in shapes)
            {
                foreach (var (slot, raw) in shape.Slots)
                    if (TextureKey(raw) is { } t) Add(t, ReachVia.Mesh, mesh, shape, slot, null, null, null);
                foreach (var (site, raw) in shape.Effect)
                    if (TextureKey(raw) is { } t) Add(t, ReachVia.Mesh, mesh, shape, null, site, null, null);
            }
        }

        var uses = rows.Values.Select(r => r.Use with { Records = r.Records.ToList() })
                       .OrderBy(u => u.Texture, StringComparer.Ordinal).ThenBy(u => u.Mesh, StringComparer.Ordinal)
                       .ThenBy(u => u.ShapeIndex).ThenBy(u => u.Slot).ThenBy(u => u.Site, StringComparer.Ordinal).ThenBy(u => u.Via)
                       .ThenBy(u => u.TextureSet?.ToString(), StringComparer.Ordinal).ToList();
        return new TextureReach(uses, meshes.ToDictionary(kv => kv.Key, kv => kv.Value.Error, StringComparer.OrdinalIgnoreCase), scoped);
    }

    /// <summary>A Data path as reach keys it: backslashes, no leading slash, lower case.</summary>
    public static string PathKey(string path) => AssetResolver.Normalize(path).ToLowerInvariant();

    /// <summary>A mesh's texture string as a lower-case Data path, through the one texture-link door; null for a string
    /// that names no path.</summary>
    public static string? TextureKey(string raw)
    {
        try { return AssetDataPath.For(raw, AssetLinkKind.Texture).ToLowerInvariant(); }
        catch (ArgumentException) { return null; }
    }

    sealed class FormKeyOrder : IComparer<FormKey>
    {
        public static readonly FormKeyOrder Instance = new();
        public int Compare(FormKey a, FormKey b)
        {
            int c = string.Compare(a.ModKey.FileName.String, b.ModKey.FileName.String, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : a.ID.CompareTo(b.ID);
        }
    }
}
