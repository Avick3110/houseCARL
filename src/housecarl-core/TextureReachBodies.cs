using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace HousecarlCore;

// TextureReachBodies — what texture reach reads off NPCs, races, armour and head parts beyond the meshes they name:
// each NPC's face (its baked FaceGen mesh, or the head texture set a runtime-built head takes), each armour addon's
// skin facts, the skin armors and their wearers. The engine rules are research texture-skin-face's rule table;
// contract in docs/architecture/textures.md, Reach.

/// <summary>One face an NPC draws: a face root's baked FaceGen mesh (<see cref="FaceGen"/>), or, for a head the engine
/// builds at runtime (no FaceGen, or its file absent), the root's head texture set and its face head part's mesh;
/// <see cref="Unsettled"/> when the head is only assumed runtime-built (the root has no FaceGen pair).</summary>
public sealed record ReachFace(FormKey Npc, string? FaceGen, FormKey? HeadTexture, string? FaceMesh, bool Unsettled = false);

/// <summary>An armour addon's skin facts: the races it serves, its biped slots, and per sex its world mesh and skin
/// texture set.</summary>
public sealed record ReachAddon(FormKey Key, IReadOnlyList<FormKey> Races, uint Slots, string? MaleMesh, string? FemaleMesh,
                                FormKey? MaleSkin, FormKey? FemaleSkin)
{
    /// <summary>The sexes (female true) whose world mesh is <paramref name="mesh"/>.</summary>
    public IEnumerable<bool> Sexes(string mesh)
    {
        if (string.Equals(MaleMesh, mesh, StringComparison.OrdinalIgnoreCase)) yield return false;
        if (string.Equals(FemaleMesh, mesh, StringComparison.OrdinalIgnoreCase)) yield return true;
    }

    public FormKey? Skin(bool female) => female ? FemaleSkin : MaleSkin;
}

/// <summary>A wearer: a race and the skin armor it draws (an NPC's own, else the race's).</summary>
public sealed record ReachWearer(FormKey Race, FormKey SkinArmor);

/// <summary>The faces, armour addons, skin armors (each with its addons in order) and wearers reach applies.</summary>
public sealed class ReachBodies
{
    public static readonly ReachBodies None = new(Array.Empty<ReachFace>(), new Dictionary<FormKey, ReachAddon>(),
                                                  new Dictionary<FormKey, IReadOnlyList<FormKey>>(), Array.Empty<ReachWearer>());

    public IReadOnlyList<ReachFace> Faces { get; }
    public IReadOnlyDictionary<FormKey, ReachAddon> Addons { get; }
    public IReadOnlyDictionary<FormKey, IReadOnlyList<FormKey>> SkinArmors { get; }
    public IReadOnlyList<ReachWearer> Wearers { get; }

    /// <summary>Every addon a skin armor lists: its own skin set or the mesh's paths, never a wearer's.</summary>
    public IReadOnlySet<FormKey> SkinAddons { get; }

    readonly ILookup<FormKey, ReachWearer> _byRace;

    public ReachBodies(IReadOnlyList<ReachFace> faces, IReadOnlyDictionary<FormKey, ReachAddon> addons,
                       IReadOnlyDictionary<FormKey, IReadOnlyList<FormKey>> skinArmors, IReadOnlyList<ReachWearer> wearers)
    {
        Faces = faces;
        Addons = addons;
        SkinArmors = skinArmors;
        Wearers = wearers.Distinct().ToList();
        SkinAddons = skinArmors.Values.SelectMany(a => a).ToHashSet();
        _byRace = Wearers.ToLookup(w => w.Race);
    }

    /// <summary>The texture-set records the faces and addons name, for the caller to read.</summary>
    public IEnumerable<FormKey> TextureSets
        => Faces.Select(f => f.HeadTexture).Concat(Addons.Values.SelectMany(a => new[] { a.MaleSkin, a.FemaleSkin })).OfType<FormKey>();

    /// <summary>The wearers of races the addon serves.</summary>
    public IEnumerable<ReachWearer> WearersOf(ReachAddon addon) => addon.Races.Distinct().SelectMany(r => _byRace[r]);

    /// <summary>The skin set a wearer's skin armor gives a worn addon's sex: the first of its addons sharing a biped slot
    /// with the worn one and serving the wearer's race (SKEE's pick, research q1 §d), that addon's set; null when it has
    /// none or no addon matches.</summary>
    public FormKey? SkinSetFor(ReachWearer w, ReachAddon worn, bool female)
    {
        foreach (var k in SkinArmors.GetValueOrDefault(w.SkinArmor) ?? Array.Empty<FormKey>())
            if (Addons.GetValueOrDefault(k) is { } a && (a.Slots & worn.Slots) != 0 && a.Races.Contains(w.Race))
                return a.Skin(female);
        return null;
    }
}

/// <summary>Collects the facts off each winning body handed in (NPCs, races, armour, armour addons, head parts), then
/// resolves them into <see cref="ReachBodies"/>. Holds no body: a body read off a plugin's overlay outlives no walk.</summary>
public sealed class ReachBodyFacts
{
    readonly Dictionary<FormKey, (FormKey? Race, FormKey? Skin, FormKey? HeadTexture, FormKey[] HeadParts, bool Female)> _npcs = new();
    readonly Dictionary<FormKey, (FormKey? Skin, FormKey[] Male, FormKey[] Female)> _races = new();
    readonly Dictionary<FormKey, IReadOnlyList<FormKey>> _armors = new();
    readonly Dictionary<FormKey, ReachAddon> _addons = new();
    readonly Dictionary<FormKey, (bool Face, string? Mesh)> _heads = new();

    /// <summary>The NPCs handed in, for the caller to read their faces.</summary>
    public IReadOnlyCollection<FormKey> Npcs => _npcs.Keys;

    /// <summary>Keep one body's facts; a later body of the same key (a replayed copy) replaces the earlier.</summary>
    public void Add(IMajorRecordGetter body)
    {
        switch (body)
        {
            case INpcGetter n:
                _npcs[n.FormKey] = (Link(n.Race), Link(n.WornArmor), Link(n.HeadTexture),
                                    n.HeadParts.Select(l => l.FormKey).Where(k => !k.IsNull).ToArray(),
                                    n.Configuration.Flags.HasFlag(NpcConfiguration.Flag.Female));
                break;
            case IRaceGetter r:
                _races[r.FormKey] = (Link(r.Skin), DefaultParts(r.HeadData?.Male), DefaultParts(r.HeadData?.Female));
                break;
            case IArmorGetter a: _armors[a.FormKey] = a.Armature.Select(l => l.FormKey).Where(k => !k.IsNull).ToList(); break;
            case IArmorAddonGetter aa:
                var races = new List<FormKey>();
                if (Link(aa.Race) is { } race) races.Add(race);
                races.AddRange(aa.AdditionalRaces.Select(l => l.FormKey).Where(k => !k.IsNull));
                _addons[aa.FormKey] = new ReachAddon(aa.FormKey, races, (uint)(aa.BodyTemplate?.FirstPersonFlags ?? 0),
                                                     MeshOf(aa.WorldModel?.Male), MeshOf(aa.WorldModel?.Female),
                                                     Link(aa.SkinTexture?.Male), Link(aa.SkinTexture?.Female));
                break;
            case IHeadPartGetter h: _heads[h.FormKey] = (h.Type == HeadPart.TypeEnum.Face, MeshOf(h.Model)); break;
        }
    }

    /// <summary>The bodies' facts as reach applies them. <paramref name="rootsOf"/> gives an NPC's face roots (the
    /// FaceGen door, <see cref="NpcFace.Of"/>); <paramref name="provided"/> says whether anything provides a FaceGen mesh;
    /// <paramref name="preprocessedHeads"/> false (Skyrim.ini <c>bUseFaceGenPreprocessedHeads=0</c>) builds every head at runtime.</summary>
    public ReachBodies Resolve(Func<FormKey, IEnumerable<FaceRoot>> rootsOf, Func<string, bool> provided, bool preprocessedHeads = true)
    {
        var faces = new List<ReachFace>();
        foreach (var npc in _npcs.Keys)
            foreach (var root in rootsOf(npc))
            {
                if (preprocessedHeads && root.Mesh is { } m && provided(m)) { faces.Add(new ReachFace(npc, TextureReach.PathKey(m), null, null)); continue; }
                // No bake to draw: the engine builds the root's head at runtime, its face shape taking the root's head texture set.
                // Settled for the INI off or a pair whose file nothing provides; a root with no pair is assumed (textures.md, Heads).
                if (_npcs.TryGetValue(root.Root, out var rn) && rn.HeadTexture is { } ftst && FaceMesh(rn) is { } head)
                    faces.Add(new ReachFace(npc, null, ftst, head, preprocessedHeads && root.Gap != FaceGap.None));
            }

        var wearers = _races.Where(r => r.Value.Skin is not null).Select(r => new ReachWearer(r.Key, r.Value.Skin!.Value))
                            .Concat(_npcs.Values.Where(n => n.Race is not null && n.Skin is not null)
                                                .Select(n => new ReachWearer(n.Race!.Value, n.Skin!.Value)))
                            .ToList();
        var skins = wearers.Select(w => w.SkinArmor).Distinct()
                           .ToDictionary(k => k, k => _armors.GetValueOrDefault(k) ?? (IReadOnlyList<FormKey>)Array.Empty<FormKey>());
        return new ReachBodies(faces, _addons, skins, wearers);
    }

    /// <summary>The mesh of an NPC's Face head part: its own, else its race's default for its sex.</summary>
    string? FaceMesh((FormKey? Race, FormKey? Skin, FormKey? HeadTexture, FormKey[] HeadParts, bool Female) npc)
    {
        var race = npc.Race is { } rk && _races.TryGetValue(rk, out var r) ? (npc.Female ? r.Female : r.Male) : Array.Empty<FormKey>();
        foreach (var k in npc.HeadParts.Concat(race))
            if (_heads.TryGetValue(k, out var h) && h.Face && h.Mesh is not null) return h.Mesh;
        return null;
    }

    static FormKey[] DefaultParts(IHeadDataGetter? head)
        => head?.HeadParts.Select(p => Link(p.Head)).OfType<FormKey>().ToArray() ?? Array.Empty<FormKey>();

    static FormKey? Link(IFormLinkGetter<IMajorRecordGetter>? link)
        => link?.FormKeyNullable is { IsNull: false } k ? k : null;

    static string? MeshOf(ISimpleModelGetter? model) => TextureReachHarvest.Path(model?.File);
}
