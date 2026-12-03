using Mutagen.Bethesda.Plugins;

namespace HousecarlCore;

// TextureReach — which shapes and slots reach each texture, built per call from the records, meshes and rules the
// caller read, and nothing held between calls. Contract in docs/architecture/textures.md, Reach.

/// <summary>How a texture reaches its use: a mesh's own texture set or effect shader, a record's alternate texture
/// swapping a shape's set, a texture-set record's own field, a path a record lists outright, a head part's texture set
/// in its mesh's shapes, an NPC's baked FaceGen mesh, an NPC's head texture set on a head built at runtime, or an
/// armour addon's skin texture set on its skin shapes.</summary>
public enum ReachVia { Mesh, AlternateTexture, TextureSet, Record, HeadPartTextureSet, FaceGen, HeadTexture, SkinTexture }

/// <summary>One use of a texture: how it is reached; the mesh, shape (with its place among the mesh's shapes) and slot
/// or effect site where it sits, and what the slot table says that slot is on that shape (null off a Skyrim lighting
/// shader, and for a use with no shape); the texture-set record a swap or field comes from; the records that reach the
/// use; <see cref="BsaBindingUncertain"/> when the answer for its mesh or texture changes between houseCARL's archive
/// binding and the wider <c>X*.bsa</c> rule; <see cref="EngineRuleUnsettled"/> when the rule that puts it there is
/// assumed, not settled (Reach, textures.md); <see cref="RuntimeHead"/> when only a head the engine builds at
/// runtime draws it (a head part's or NPC's head texture set: a baked FaceGen head draws its bake).
/// <see cref="Assumed"/> holds each record whose own reach of the use rests only on an assumed rule, so a use shared by
/// a settled and an assumed record marks only the assumed one; <see cref="On"/> is the shape the use sits on.</summary>
public sealed record TextureUse(string Texture, ReachVia Via, string? Mesh, int? ShapeIndex, string? Shape, int? Slot, string? Site,
                                TextureSlotUse? Use, FormKey? TextureSet, IReadOnlyList<FormKey> Records,
                                bool BsaBindingUncertain, bool EngineRuleUnsettled)
{
    public bool RuntimeHead => Via is ReachVia.HeadPartTextureSet or ReachVia.HeadTexture;

    /// <summary>The records among <see cref="Records"/> whose own reach of this use is assumed, not settled.</summary>
    public IReadOnlyList<FormKey> Assumed { get; init; } = Array.Empty<FormKey>();

    /// <summary>The shape the use sits on, as its mesh read gave it; null for a use with no shape.</summary>
    public ShapeTextures? On { get; init; }

    /// <summary>Every fact as one line, so two builds compare row for row.</summary>
    public string Key() => $"{Texture}|{Via}|{Mesh}|{ShapeIndex}|{Shape}|{Slot}|{Site}|{Use?.Read}:{Use?.Name}|{TextureSet}|"
                           + string.Join(",", Records) + $"|{BsaBindingUncertain}|{EngineRuleUnsettled}|" + string.Join(",", Assumed)
                           + $"|{On?.AlphaTest}";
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

    TextureReach(List<TextureUse> uses, IReadOnlyDictionary<string, string?> meshes)
    {
        Uses = uses;
        Meshes = meshes;
        _byTexture = uses.GroupBy(u => u.Texture, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Texture to shapes: every use of one texture (a Data path, any case or slash), empty when nothing reaches it.</summary>
    public IReadOnlyList<TextureUse> Of(string texture)
        => _byTexture.TryGetValue(AssetResolver.Normalize(texture), out var l) ? l : Array.Empty<TextureUse>();

    /// <summary>Shapes to textures: every reached shape of every mesh with the textures it uses, in mesh and shape order.</summary>
    public IEnumerable<IGrouping<(string? Mesh, int? ShapeIndex), TextureUse>> ByShape()
        => Uses.Where(u => u.Mesh is not null).GroupBy(u => (u.Mesh, u.ShapeIndex)).OrderBy(g => g.Key.Mesh, StringComparer.Ordinal).ThenBy(g => g.Key.ShapeIndex);

    /// <summary>Build reach from the records the caller read (winning bodies, rules already replayed), the texture-set
    /// records alternates, head parts, NPCs and armour addons name, each mesh's shapes (<paramref name="readMesh"/> is
    /// called once per mesh), and the faces, skin facts and wearers off NPCs, races and armour (<paramref name="bodies"/>).
    /// <paramref name="bindingUncertain"/> says whether a Data path's answer changes under the wider archive binding.</summary>
    public static TextureReach Build(IEnumerable<ReachRecord> records, IReadOnlyDictionary<FormKey, ReachRecord> textureSets,
                                     Func<string, MeshShapes> readMesh, Func<string, bool> bindingUncertain, ReachBodies? bodies = null)
    {
        bodies ??= ReachBodies.None;
        var rows = new Dictionary<(string, ReachVia, string?, int?, string?, int?, string?, FormKey?), Row>();
        var meshes = new Dictionary<string, MeshShapes>(StringComparer.OrdinalIgnoreCase);
        var uncertain = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool Uncertain(string path) => uncertain.TryGetValue(path, out var u) ? u : uncertain[path] = bindingUncertain(path);

        void Add(string texture, ReachVia via, string? mesh, ShapeTextures? shape, int? slot, string? site, FormKey? txst,
                 IEnumerable<FormKey> by, bool unsettled = false)
        {
            var key = (texture, via, mesh, shape?.Index, shape?.Shape, slot, site, txst);
            if (!rows.TryGetValue(key, out var row))
                rows[key] = row = new Row(new TextureUse(texture, via, mesh, shape?.Index, shape?.Shape, slot, site,
                                                         slot is { } s && shape is not null ? shape.Use(s) : null, txst, Array.Empty<FormKey>(),
                                                         Uncertain(texture) || (mesh is not null && Uncertain(mesh)), false) { On = shape });
            row.Unsettled |= unsettled;       // a row any rule leaves assumed stays marked, whatever order the records come in
            // Each record keeps its own mark: settled once any settled rule reaches the row for it.
            foreach (var r in by)
            {
                row.Records.Add(r);
                if (!unsettled) row.SettledBy.Add(r);
            }
        }

        void Own(string mesh, ShapeTextures shape, ReachVia via, params FormKey[] by)
        {
            foreach (var (slot, raw) in shape.Slots)
                if (TextureKey(raw) is { } t) Add(t, via, mesh, shape, slot, null, null, by);
        }

        void Effects(string mesh, ShapeTextures shape, ReachVia via, params FormKey[] by)
        {
            foreach (var (site, raw) in shape.Effect)
                if (TextureKey(raw) is { } t) Add(t, via, mesh, shape, null, site, null, by);
        }

        // A texture-set record's fields in their slots on one shape. A slot the set leaves empty where the shape has a path
        // is assumed: a head set keeps the shape's path there (the bake does, q3), that row marked unsettled; a skin set
        // clears it (<paramref name="clears"/>), as every plugin that applies skin sets does (knowledge note
        // texture-sets-on-shapes), so the set's own rows on that shape are marked unsettled.
        void Apply(ReachRecord set, ReachVia via, string mesh, ShapeTextures shape, IEnumerable<FormKey> by, bool unsettled, bool clears = false)
        {
            var filled = set.TextureSetSlots.Select(s => s.Slot).ToHashSet();
            var empty = shape.Slots.Where(s => !filled.Contains(s.Slot)).Select(s => (s.Slot, Texture: TextureKey(s.Path))).Where(s => s.Texture is not null).ToList();
            foreach (var (slot, t) in set.TextureSetSlots) Add(t, via, mesh, shape, slot, null, set.Key, by, unsettled || (clears && empty.Count > 0));
            if (!clears)
                foreach (var (slot, t) in empty) Add(t!, via, mesh, shape, slot, null, set.Key, by, true);
        }

        MeshShapes Mesh(string path)
        {
            if (!meshes.TryGetValue(path, out var m)) meshes[path] = m = readMesh(path);
            return m;
        }

        foreach (var rec in records)
        {
            foreach (var t in rec.Textures) Add(t, ReachVia.Record, null, null, null, null, null, new[] { rec.Key });
            foreach (var (slot, t) in rec.TextureSetSlots) Add(t, ReachVia.TextureSet, null, null, slot, null, rec.Key, new[] { rec.Key });
            var headSet = rec.HeadPartTextureSet is { } hk ? textureSets.GetValueOrDefault(hk) : null;
            var addon = bodies.Addons.GetValueOrDefault(rec.Key);
            foreach (var model in rec.Models)
            {
                if (Mesh(model.Mesh).Shapes is not { } shapes) continue;
                foreach (var shape in shapes)
                {
                    var alt = model.Alternates.FirstOrDefault(a => string.Equals(a.Shape, shape.Shape, StringComparison.OrdinalIgnoreCase));
                    var set = alt is null ? null : textureSets.GetValueOrDefault(alt.TextureSet);
                    if (set is not null)
                        foreach (var (slot, t) in set.TextureSetSlots) Add(t, ReachVia.AlternateTexture, model.Mesh, shape, slot, null, alt!.TextureSet, new[] { rec.Key });
                    else if (headSet is not null)
                        // A head part's set on its mesh: settled for a one-shape mesh, the only kind vanilla has (q3).
                        Apply(headSet, ReachVia.HeadPartTextureSet, model.Mesh, shape, new[] { rec.Key }, shapes.Count > 1);
                    else if (addon is not null && shape.IsSkin && addon.Sexes(model.Mesh).Any())
                        Skin(rec.Key, addon, model.Mesh, shape);
                    else Own(model.Mesh, shape, ReachVia.Mesh, rec.Key);
                    Effects(model.Mesh, shape, ReachVia.Mesh, rec.Key);
                }
            }
        }

        // Faces by what they draw, so each bake, and each runtime head's mesh and set, is walked once with all its NPCs.
        foreach (var g in bodies.Faces.GroupBy(f => (f.FaceGen, f.FaceMesh, f.HeadTexture)))
        {
            var npcs = g.Select(f => f.Npc).ToArray();
            if (g.Key.FaceGen is { } bake)
            {
                // The baked head: every shape as the bake wrote it, the face shape's slot 6 its facetint.
                if (Mesh(bake).Shapes is not { } shapes) continue;
                foreach (var shape in shapes)
                {
                    Own(bake, shape, ReachVia.FaceGen, npcs);
                    Effects(bake, shape, ReachVia.FaceGen, npcs);
                }
            }
            else if (g.Key.FaceMesh is { } head && g.Key.HeadTexture is { } ftst && textureSets.GetValueOrDefault(ftst) is { } set
                     && Mesh(head).Shapes is { } shapes)
                foreach (var shape in shapes.Where(s => s.IsFace))
                    // Settled and assumed NPCs apart, so each NPC carries its own root's mark.
                    foreach (var byMark in g.GroupBy(f => f.Unsettled))
                        Apply(set, ReachVia.HeadTexture, head, shape, byMark.Select(f => f.Npc).ToArray(), byMark.Key);
        }

        // A row's mark is known only once every record has reached it, so it is set here, not when the row is made.
        var uses = rows.Values.Select(r => r.Use with { Records = r.Records.ToList(), EngineRuleUnsettled = r.Unsettled,
                                                         Assumed = r.Records.Where(k => !r.SettledBy.Contains(k)).ToList() })
                       .OrderBy(u => u.Texture, StringComparer.Ordinal).ThenBy(u => u.Mesh, StringComparer.Ordinal)
                       .ThenBy(u => u.ShapeIndex).ThenBy(u => u.Slot).ThenBy(u => u.Site, StringComparer.Ordinal).ThenBy(u => u.Via)
                       .ThenBy(u => u.TextureSet?.ToString(), StringComparer.Ordinal).ToList();
        return new TextureReach(uses, meshes.ToDictionary(kv => kv.Key, kv => kv.Value.Error, StringComparer.OrdinalIgnoreCase));

        // An armour addon's skin shape: its own skin set for that sex; with none, a worn addon takes each wearer's skin
        // armor's set (null: the mesh's own paths), a skin armor's own addon keeps the mesh's paths. A worn addon's own
        // set beating a wearer's different one is assumed, so those rows are marked unsettled.
        void Skin(FormKey by, ReachAddon addon, string mesh, ShapeTextures shape)
        {
            var wearers = bodies.SkinAddons.Contains(addon.Key) ? new List<ReachWearer>() : bodies.WearersOf(addon).ToList();
            foreach (var female in addon.Sexes(mesh))
            {
                // The wearers by the set their skin gives this sex, so each set is applied once with all its skin armors.
                var bySet = wearers.GroupBy(w => bodies.SkinSetFor(w, addon, female)).ToList();
                if (addon.Skin(female) is { } own)
                {
                    if (textureSets.GetValueOrDefault(own) is { } set)
                        Apply(set, ReachVia.SkinTexture, mesh, shape, new[] { by }, bySet.Any(g => g.Key is { } s && s != own), clears: true);
                    else Own(mesh, shape, ReachVia.Mesh, by);
                    continue;
                }
                bool meshStands = wearers.Count == 0;
                foreach (var g in bySet)
                    if (g.Key is { } k && textureSets.GetValueOrDefault(k) is { } set)
                        Apply(set, ReachVia.SkinTexture, mesh, shape, g.Select(w => w.SkinArmor).Prepend(by), unsettled: false, clears: true);
                    else meshStands = true;
                if (meshStands) Own(mesh, shape, ReachVia.Mesh, by);
            }
        }
    }

    sealed class Row(TextureUse use)
    {
        public readonly TextureUse Use = use;
        public readonly SortedSet<FormKey> Records = new(FormKeyOrder.Instance);
        public readonly HashSet<FormKey> SettledBy = new();
        public bool Unsettled;
    }

    HashSet<(string?, int?, ReachVia, FormKey?, int)>? _filled;

    /// <summary>Whether the shape <paramref name="u"/> sits on has a texture in <paramref name="slot"/> from the same
    /// source (its mesh's own set, or the same texture-set record), as reach put it there.</summary>
    public bool Fills(TextureUse u, int slot)
    {
        _filled ??= Uses.Where(x => x.Slot is not null && x.Mesh is not null)
                        .Select(x => (x.Mesh, x.ShapeIndex, x.Via, x.TextureSet, x.Slot!.Value)).ToHashSet();
        return _filled.Contains((u.Mesh, u.ShapeIndex, u.Via, u.TextureSet, slot));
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
