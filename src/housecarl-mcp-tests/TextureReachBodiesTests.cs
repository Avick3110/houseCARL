using HousecarlCore;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Skyrim.Assets;
using Mutagen.Bethesda.Plugins.Assets;
using Noggog;
using NiflySharp.Enums;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>Texture reach's record-linked sets (#1505, research texture-skin-face): FaceGen, runtime-built heads,
/// armour skin sets and their wearers, and the assumed rules marked unsettled.</summary>
public sealed partial class TextureReachTests
{
    const uint SkinFlag = (uint)SkyrimShaderPropertyFlags1.FaceGen_RGB_Tint;

    static ReachRecord Set(uint id, params (int Slot, string Path)[] slots)
        => new(Key(id), Array.Empty<ReachModel>(), Array.Empty<string>(), slots);

    static TextureReach Reach(IEnumerable<IMajorRecordGetter> bodies, IEnumerable<ReachRecord> sets, Func<string, byte[]?> mesh,
                              Func<string, bool>? provided = null, bool preprocessed = true)
    {
        var all = bodies.ToList();
        var facts = new ReachBodyFacts();
        foreach (var b in all) facts.Add(b);
        var byKey = all.ToDictionary(b => b.FormKey);
        var door = new NpcFace(k => byKey.GetValueOrDefault(k));
        var resolved = facts.Resolve(k => door.Of(k, byKey[k]).Roots, provided ?? (_ => true), preprocessed);
        var records = all.Select(b => TextureReachHarvest.Of(b, prune: true, out _)).OfType<ReachRecord>().ToList();
        return TextureReach.Build(records, sets.ToDictionary(s => s.Key),
                                  m => mesh(m) is { } b ? Read(b) : new MeshShapes(null, "nothing provides the mesh"), _ => false, resolved);
    }

    // ---- armour skin sets ----

    static ReachRecord SkinA => Set(0xA01, (0, @"textures\skina\d.dds"), (1, @"textures\skina\n.dds"));
    static ReachRecord SkinB => Set(0xA02, (0, @"textures\skinb\d.dds"), (1, @"textures\skinb\n.dds"));
    static ReachRecord SkinF => Set(0xA03, (0, @"textures\skinf\d.dds"));                         // slot 1 left empty
    static ReachRecord SkinHands => Set(0xA04, (0, @"textures\hands\d.dds"), (1, @"textures\hands\n.dds"));
    static ReachRecord WornSet => Set(0xA05, (0, @"textures\worn\d.dds"), (1, @"textures\worn\n.dds"));

    /// <summary>A body mesh: a skin shape (Skin Tint + FaceGen_RGB_Tint), a Skin Tint shape without the flag (3BA's
    /// genitals), and a Default shape carrying the flag.</summary>
    static byte[] BodyMesh(string stem) => Mesh(100, new Lit("Body", BSLightingShaderType.SkinTint, SkinFlag, 0, Slots(stem + "body", 2)),
                                                    new Lit("Genitals", BSLightingShaderType.SkinTint, 0, 0, Slots(stem + "gen", 2)),
                                                    new Lit("Metal", BSLightingShaderType.Default, SkinFlag, 0, Slots(stem + "metal", 2)));

    static ArmorAddon Addon(uint id, FormKey? race, BipedObjectFlag slots, string? male, string? female, FormKey? nam0, FormKey? nam1, params FormKey[] more)
    {
        var a = new ArmorAddon(Key(id), SkyrimRelease.SkyrimSE)
        {
            BodyTemplate = new BodyTemplate { FirstPersonFlags = slots },
            WorldModel = new GenderedItem<Model?>(male is null ? null : new Model { File = new AssetLink<SkyrimModelAssetType>(male) },
                                                  female is null ? null : new Model { File = new AssetLink<SkyrimModelAssetType>(female) }),
            SkinTexture = new GenderedItem<IFormLinkNullableGetter<ITextureSetGetter>>(
                (nam0 ?? FormKey.Null).ToNullableLink<ITextureSetGetter>(), (nam1 ?? FormKey.Null).ToNullableLink<ITextureSetGetter>()),
        };
        if (race is { } r) a.Race.SetTo(r);
        foreach (var m in more) a.AdditionalRaces.Add(m);
        return a;
    }

    static Armor Armour(uint id, params FormKey[] addons)
    {
        var a = new Armor(Key(id), SkyrimRelease.SkyrimSE);
        foreach (var k in addons) a.Armature.Add(k);
        return a;
    }

    /// <summary>Race R1 wears skin armor S1 (a hands addon, an addon for race R2, then the body addon NA1 serving R1
    /// through its additional races); NPC N1 of R1 wears its own skin S2. Worn W (null sets) and W2 (its own male set)
    /// serve R1; W3 serves R3, which no one wears. Race R4's skin S4 gives SkinA, and W6, serving R4, has SkinA too.</summary>
    static TextureReach SkinWorld()
    {
        FormKey r1 = Key(0xB01), r2 = Key(0xB02), r3 = Key(0xB03), r4 = Key(0xB04), def = Key(0xB09);
        var race1 = new Race(r1, SkyrimRelease.SkyrimSE);
        race1.Skin.SetTo(Key(0xC01));
        var race4 = new Race(r4, SkyrimRelease.SkyrimSE);
        race4.Skin.SetTo(Key(0xC04));
        var npc = new Npc(Key(0xD01), SkyrimRelease.SkyrimSE);
        npc.Race.SetTo(r1);
        npc.WornArmor.SetTo(Key(0xC02));
        var bodies = new IMajorRecordGetter[]
        {
            race1, new Race(r2, SkyrimRelease.SkyrimSE), new Race(r3, SkyrimRelease.SkyrimSE), race4, npc,
            Armour(0xC04, Key(0xE05)),
            Addon(0xE05, r4, BipedObjectFlag.Body, @"reach\naked4.nif", null, SkinA.Key, null),
            Addon(0xF06, r4, BipedObjectFlag.Body, @"reach\worn4.nif", null, SkinA.Key, null),             // its own set, the same as its wearer's
            Armour(0xC01, Key(0xE04), Key(0xE02), Key(0xE01)),
            Armour(0xC02, Key(0xE03)),
            Addon(0xE04, r1, BipedObjectFlag.Hands, @"reach\hands.nif", null, SkinHands.Key, null),
            Addon(0xE02, r2, BipedObjectFlag.Body, @"reach\other.nif", null, SkinB.Key, null),
            Addon(0xE01, def, BipedObjectFlag.Body, @"reach\nakedm.nif", @"reach\nakedf.nif", SkinA.Key, SkinF.Key, r1),
            Addon(0xE03, r1, BipedObjectFlag.Body, @"reach\npcskin.nif", null, SkinB.Key, null),
            Armour(0xC10, Key(0xF01), Key(0xF02)),
            Addon(0xF01, r1, BipedObjectFlag.Body, @"reach\wornm.nif", @"reach\wornf.nif", null, null),
            Addon(0xF02, r1, BipedObjectFlag.Body, @"reach\worn2.nif", null, WornSet.Key, null),
            Addon(0xF03, r3, BipedObjectFlag.Body, @"reach\worn3.nif", null, null, null),
            Addon(0xF04, r3, BipedObjectFlag.Body, @"reach\worn2.nif", null, WornSet.Key, null),        // W2's mesh and set, no wearer
            Addon(0xF05, r3, BipedObjectFlag.Body, @"reach\miss.nif", null, Key(0xA99), null),          // a set nothing defines
        };
        return Reach(bodies, new[] { SkinA, SkinB, SkinF, SkinHands, WornSet },
                     m => m.StartsWith(@"meshes\reach\") ? BodyMesh(Path.GetFileNameWithoutExtension(m)) : null);
    }

    static TextureUse? Row(TextureReach reach, string texture, string mesh, string shape)
        => reach.Of(texture).SingleOrDefault(u => u.Mesh == $@"meshes\reach\{mesh}.nif" && u.Shape == shape);

    [Fact]
    public void AnAddonsSkinSetFillsOnlyItsSkinTintShapesWithTheFlag()
    {
        var reach = SkinWorld();
        var d = Row(reach, @"textures\skina\d.dds", "nakedm", "Body")!;
        Assert.Equal((ReachVia.SkinTexture, (int?)0, (FormKey?)SkinA.Key, false, false), (d.Via, d.Slot, d.TextureSet, d.EngineRuleUnsettled, d.RuntimeHead));
        Assert.Equal(new[] { Key(0xE01) }, d.Records);
        Assert.Empty(reach.Of(@"textures\nakedmbody\s0.dds"));                                   // the set stands in for the skin shape's own paths
        Assert.Null(Row(reach, @"textures\skina\d.dds", "nakedm", "Genitals"));                   // Skin Tint without the flag keeps its own
        Assert.Equal(ReachVia.Mesh, Row(reach, @"textures\nakedmgen\s0.dds", "nakedm", "Genitals")!.Via);
        Assert.Null(Row(reach, @"textures\skina\d.dds", "nakedm", "Metal"));                      // the flag without Skin Tint keeps its own
        Assert.Equal(ReachVia.Mesh, Row(reach, @"textures\nakedmmetal\s0.dds", "nakedm", "Metal")!.Via);
    }

    [Fact]
    public void TheFemaleSetFillsTheFemaleMesh()
    {
        var reach = SkinWorld();
        Assert.Equal(new[] { Key(0xE01) }, Row(reach, @"textures\skinf\d.dds", "nakedf", "Body")!.Records);
        Assert.Null(Row(reach, @"textures\skina\d.dds", "nakedf", "Body"));
    }

    [Fact]
    public void AWornAddonWithNoSetTakesEachWearersSkinArmorsSet()
    {
        var reach = SkinWorld();
        // The race's skin S1: its first addon sharing a slot and serving R1 is NA1 (the hands addon shares no slot, the
        // other serves R2); the NPC's own skin S2 gives NB's set.
        Assert.Equal(new[] { Key(0xC01), Key(0xF01) }, Row(reach, @"textures\skina\d.dds", "wornm", "Body")!.Records);
        Assert.Equal(new[] { Key(0xC02), Key(0xF01) }, Row(reach, @"textures\skinb\d.dds", "wornm", "Body")!.Records);
        Assert.Null(Row(reach, @"textures\hands\d.dds", "wornm", "Body"));
        Assert.All(reach.Of(@"textures\skina\d.dds").Concat(reach.Of(@"textures\skinb\d.dds")), u => Assert.False(u.EngineRuleUnsettled));
        Assert.Empty(reach.Of(@"textures\wornmbody\s0.dds"));                                     // every wearer has a set: the mesh's own is not drawn
    }

    [Fact]
    public void AWearerWhoseSkinGivesNoSetLeavesTheMeshsOwnPaths()
    {
        var reach = SkinWorld();
        // The female mesh: NA1's female set for the race's skin, the NPC's skin addon has none.
        Assert.NotNull(Row(reach, @"textures\skinf\d.dds", "wornf", "Body"));
        Assert.Equal(new[] { Key(0xF01) }, Row(reach, @"textures\wornfbody\s0.dds", "wornf", "Body")!.Records);
        // No one wears R3's addon: its own paths stand.
        Assert.Equal(ReachVia.Mesh, Row(reach, @"textures\worn3body\s0.dds", "worn3", "Body")!.Via);
        // A set nothing defines leaves the mesh's own paths, as a missing alternate's does.
        Assert.Equal(ReachVia.Mesh, Row(reach, @"textures\missbody\s0.dds", "miss", "Body")!.Via);
    }

    [Fact]
    public void AWornAddonsOwnSetBeatsTheWearersAssumedSoMarked()
    {
        var reach = SkinWorld();
        var own = Row(reach, @"textures\worn\d.dds", "worn2", "Body")!;
        // W2 has wearers whose skin gives another set; W4, on the same mesh with the same set, has none: the row stays marked.
        Assert.Equal((ReachVia.SkinTexture, true), (own.Via, own.EngineRuleUnsettled));
        Assert.Equal(new[] { Key(0xF02), Key(0xF04) }, own.Records);
        Assert.Null(Row(reach, @"textures\skina\d.dds", "worn2", "Body"));
        Assert.False(Row(reach, @"textures\skina\d.dds", "nakedm", "Body")!.EngineRuleUnsettled);   // a skin armor's own addon: settled
    }

    [Fact]
    public void AWornAddonsOwnSetTheSameAsEveryWearersIsSettled()
    {
        var same = Row(SkinWorld(), @"textures\skina\d.dds", "worn4", "Body")!;
        Assert.Equal(new[] { Key(0xF06) }, same.Records);
        Assert.Equal((ReachVia.SkinTexture, false), (same.Via, same.EngineRuleUnsettled));
    }

    [Fact]
    public void AnEmptyFieldOfASkinSetClearsTheMeshsPathAssumedSoMarked()
    {
        var reach = SkinWorld();
        Assert.Null(Row(reach, @"textures\nakedfbody\s1.dds", "nakedf", "Body"));                // the field the set leaves empty clears it
        Assert.Null(Row(reach, @"textures\nakedfbody\s0.dds", "nakedf", "Body"));                // a filled field replaces it
        Assert.True(Row(reach, @"textures\skinf\d.dds", "nakedf", "Body")!.EngineRuleUnsettled);  // the set's rows on that shape carry the mark
        Assert.False(Row(reach, @"textures\skina\d.dds", "nakedm", "Body")!.EngineRuleUnsettled); // a set filling every used slot does not
    }

    // ---- faces ----

    static ReachRecord FtA => Set(0xA11, (0, @"textures\fta\d.dds"), (1, @"textures\fta\n.dds"), (3, @"textures\fta\detail.dds"));

    /// <summary>A head part mesh: a Face Tint shape and a Default neck.</summary>
    static byte[] FaceMesh(string stem) => Mesh(100, new Lit("Head", BSLightingShaderType.FaceTint, 0, 0, Slots(stem, 4)),
                                                    new Lit("Neck", BSLightingShaderType.Default, 0, 0, Slots(stem + "neck", 2)));

    /// <summary>A FaceGen bake: the face shape with its facetint in slot 6, and the eyes.</summary>
    static readonly byte[] Bake = Mesh(100, new Lit("FaceHead", BSLightingShaderType.FaceTint, 0, 0,
                                                    new string?[] { @"textures\bake\d.dds", @"textures\bake\n.dds", null, null, null, null, @"textures\tint\p1.dds" }),
                                            new Lit("Eyes", BSLightingShaderType.EyeEnvmap, 0, 0, Slots("bakeeyes", 2)));

    /// <summary>Race RF has FaceGen heads and a default face head part; RN has neither flag. P1 (RF, head texture set
    /// FtA) is baked; P2 draws P1's face through its Traits template; P3 (RF, its own face head part) has no FaceGen file;
    /// P4 is of RN, which bakes none. <paramref name="baked"/> says which NPC ids' FaceGen files exist.</summary>
    static TextureReach FaceWorld(params uint[] baked) => FaceWorld(true, baked);

    static TextureReach FaceWorld(bool preprocessed, params uint[] baked) => FaceWorld(preprocessed, Array.Empty<IMajorRecordGetter>(), baked);

    /// <summary>An NPC of race <paramref name="race"/> with head texture set FtA, its Traits from <paramref name="template"/> when given.</summary>
    static Npc FaceNpc(uint id, uint race, FormKey? template = null, params FormKey[] parts)
    {
        var n = new Npc(Key(id), SkyrimRelease.SkyrimSE);
        n.Race.SetTo(Key(race));
        n.HeadTexture.SetTo(FtA.Key);
        foreach (var p in parts) n.HeadParts.Add(p);
        if (template is { } t) { n.Template.SetTo(t); n.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits; }
        return n;
    }

    /// <summary>The face world with <paramref name="more"/> bodies added.</summary>
    static TextureReach FaceWorld(bool preprocessed, IEnumerable<IMajorRecordGetter> more, params uint[] baked)
    {
        var faceDef = new HeadPart(Key(0x301), SkyrimRelease.SkyrimSE) { Type = HeadPart.TypeEnum.Face, Model = new Model { File = new AssetLink<SkyrimModelAssetType>(@"reach\face.nif") } };
        var faceOwn = new HeadPart(Key(0x302), SkyrimRelease.SkyrimSE) { Type = HeadPart.TypeEnum.Face, Model = new Model { File = new AssetLink<SkyrimModelAssetType>(@"reach\faceown.nif") } };
        var eyes = new HeadPart(Key(0x303), SkyrimRelease.SkyrimSE) { Type = HeadPart.TypeEnum.Eyes, Model = new Model { File = new AssetLink<SkyrimModelAssetType>(@"reach\eyes.nif") } };
        var faceFem = new HeadPart(Key(0x304), SkyrimRelease.SkyrimSE) { Type = HeadPart.TypeEnum.Face, Model = new Model { File = new AssetLink<SkyrimModelAssetType>(@"reach\facef.nif") } };
        HeadData Head(HeadPart face)
        {
            var head = new HeadData();
            head.HeadParts.Add(new HeadPartReference { Number = 0, Head = eyes.FormKey.ToNullableLink<IHeadPartGetter>() });
            head.HeadParts.Add(new HeadPartReference { Number = 0, Head = face.FormKey.ToNullableLink<IHeadPartGetter>() });
            return head;
        }
        Race R(uint id, bool faceGen)
            => new(Key(id), SkyrimRelease.SkyrimSE) { Flags = faceGen ? Race.Flag.FaceGenHead : 0, HeadData = new GenderedItem<HeadData?>(Head(faceDef), Head(faceFem)) };
        Race rf = R(0x201, true), rn = R(0x202, false);
        var bodies = new IMajorRecordGetter[]
        {
            faceDef, faceOwn, eyes, faceFem, rf, rn,
            FaceNpc(0x101, 0x201), FaceNpc(0x102, 0x201, Key(0x101)), FaceNpc(0x103, 0x201, null, faceOwn.FormKey), FaceNpc(0x104, 0x202),
        };
        bodies.OfType<Npc>().Single(n => n.FormKey == Key(0x102)).HeadTexture.Clear();   // P2's own field is not its face: its template root's is
        return Reach(bodies.Concat(more), new[] { FtA }, m =>
            m.Contains("facegeom") ? Bake : m.StartsWith(@"meshes\reach\face") ? FaceMesh(Path.GetFileNameWithoutExtension(m)) : null,
            provided: m => baked.Any(id => m.Contains(id.ToString("X8"), StringComparison.OrdinalIgnoreCase)), preprocessed);
    }

    [Fact]
    public void AnNpcsFaceGenMeshIsReachedByItAndTheNpcsTemplatedOnIt()
    {
        var reach = FaceWorld(0x101);
        var tint = reach.Of(@"textures\tint\p1.dds").Single();
        Assert.Equal((ReachVia.FaceGen, "FaceHead", (int?)6, "TintMask"), (tint.Via, tint.Shape, tint.Slot, tint.Use?.Name));
        Assert.Equal(new[] { Key(0x101), Key(0x102) }, tint.Records);
        Assert.Contains(@"facegeom\hcreach.esp\00000101.nif", tint.Mesh);
        Assert.Equal(new[] { Key(0x101), Key(0x102) }, reach.Of(@"textures\bakeeyes\s0.dds").Single().Records);
        Assert.All(reach.Uses.Where(u => u.Via == ReachVia.FaceGen), u => Assert.False(u.RuntimeHead));
    }

    [Fact]
    public void ABakedNpcsHeadTextureSetReachesNoShape()
    {
        var reach = FaceWorld(0x101, 0x103);
        Assert.DoesNotContain(reach.Uses, u => u.Via == ReachVia.HeadTexture && u.Records.Any(r => r == Key(0x101) || r == Key(0x102) || r == Key(0x103)));
    }

    [Fact]
    public void AnAbsentFaceGenFileLeavesARuntimeHeadTakingTheHeadTextureSetOnItsFaceShape()
    {
        var reach = FaceWorld(0x101);
        var d = Row(reach, @"textures\fta\d.dds", "faceown", "Head")!;   // P3 lists its own face head part
        Assert.Equal((ReachVia.HeadTexture, (int?)0, (FormKey?)FtA.Key, false, true), (d.Via, d.Slot, d.TextureSet, d.EngineRuleUnsettled, d.RuntimeHead));
        Assert.Equal(new[] { Key(0x103) }, d.Records);
        Assert.Null(Row(reach, @"textures\fta\d.dds", "faceown", "Neck"));                        // only the Face Tint shape
        Assert.Equal(3, Row(reach, @"textures\fta\detail.dds", "faceown", "Head")!.Slot);
        // A field the set leaves empty keeps the shape's path; the head part's own row for its mesh is apart.
        var kept = reach.Of(@"textures\faceown\s2.dds").Single(u => u.Via == ReachVia.HeadTexture);
        Assert.Equal(("Head", (FormKey?)FtA.Key, true, true), (kept.Shape, kept.TextureSet, kept.EngineRuleUnsettled, kept.RuntimeHead));
    }

    [Fact]
    public void WithPreprocessedHeadsOffEveryHeadIsBuiltAtRuntime()
    {
        var reach = FaceWorld(false, 0x101, 0x103);   // bUseFaceGenPreprocessedHeads=0: the bakes exist but are not drawn
        Assert.DoesNotContain(reach.Uses, u => u.Via == ReachVia.FaceGen);
        Assert.Equal(new[] { Key(0x101), Key(0x102), Key(0x104) }, Row(reach, @"textures\fta\d.dds", "face", "Head")!.Records);
        Assert.Equal(new[] { Key(0x103) }, Row(reach, @"textures\fta\d.dds", "faceown", "Head")!.Records);
        Assert.False(Row(reach, @"textures\fta\d.dds", "face", "Head")!.EngineRuleUnsettled);   // P4 has no pair, but every head is runtime-built
    }

    [Fact]
    public void ARaceThatBakesNoFaceGenLeavesAnAssumedRuntimeHeadOnItsDefaultFace()
    {
        var reach = FaceWorld(0x101);
        var d = Row(reach, @"textures\fta\d.dds", "face", "Head")!;   // P4: the race's default face head part
        Assert.Equal(new[] { Key(0x104) }, d.Records);
        Assert.Equal((true, true), (d.EngineRuleUnsettled, d.RuntimeHead));
    }

    [Fact]
    public void AnNpcWithTheUseTemplateFlagLeavesAnAssumedRuntimeHead()
    {
        var p5 = FaceNpc(0x105, 0x201, null, Key(0x302));   // RF bakes FaceGen, but ACBS 0x100 leaves P5 no pair
        p5.Configuration.Flags |= NpcConfiguration.Flag.UseTemplate;
        var reach = FaceWorld(true, new[] { p5 }, 0x101, 0x103, 0x105);
        var d = Row(reach, @"textures\fta\d.dds", "faceown", "Head")!;
        Assert.Equal(new[] { Key(0x105) }, d.Records);
        Assert.True(d.EngineRuleUnsettled);
        Assert.DoesNotContain(reach.Uses, u => u.Via == ReachVia.FaceGen && u.Records.Contains(Key(0x105)));
    }

    /// <summary>Plan step 5's carried line (#1507): P3 (settled, its FaceGen file absent) and P5 (assumed, no pair) share
    /// one row; the row is marked, and only P5 is assumed.</summary>
    [Fact]
    public void ARowSharedByASettledAndAnAssumedNpcMarksOnlyTheAssumedOne()
    {
        var p5 = FaceNpc(0x105, 0x201, null, Key(0x302));
        p5.Configuration.Flags |= NpcConfiguration.Flag.UseTemplate;
        var reach = FaceWorld(true, new[] { p5 }, 0x101);
        var d = Row(reach, @"textures\fta\d.dds", "faceown", "Head")!;
        Assert.Equal(new[] { Key(0x103), Key(0x105) }, d.Records);
        Assert.True(d.EngineRuleUnsettled);
        Assert.Equal(new[] { Key(0x105) }, d.Assumed);
    }

    [Fact]
    public void ATemplatedNpcOfARuntimeHeadTakesItsRootsHeadTextureSet()
    {
        var reach = FaceWorld();   // no FaceGen file at all: P1 and P2 are runtime heads too
        Assert.Equal(new[] { Key(0x101), Key(0x102), Key(0x104) }, Row(reach, @"textures\fta\d.dds", "face", "Head")!.Records);
    }

    [Fact]
    public void AFemaleRuntimeHeadTakesHerRacesFemaleDefaultFace()
    {
        var p6 = FaceNpc(0x106, 0x201);
        p6.Configuration.Flags |= NpcConfiguration.Flag.Female;
        var reach = FaceWorld(true, new[] { p6 }, 0x101);
        Assert.Equal(new[] { Key(0x106) }, Row(reach, @"textures\fta\d.dds", "facef", "Head")!.Records);
        Assert.DoesNotContain(Key(0x106), Row(reach, @"textures\fta\d.dds", "face", "Head")!.Records);
    }

    [Fact]
    public void AnNpcTemplatedOnALeveledListDrawsTheFaceOfEveryRoot()
    {
        var list = new LeveledNpc(Key(0x401), SkyrimRelease.SkyrimSE) { Entries = new() };
        foreach (var root in new[] { 0x101u, 0x103u })
            list.Entries.Add(new LeveledNpcEntry { Data = new LeveledNpcEntryData { Level = 1, Count = 1, Reference = Key(root).ToLink<INpcSpawnGetter>() } });
        var p7 = FaceNpc(0x107, 0x201, list.FormKey);
        var reach = FaceWorld(true, new IMajorRecordGetter[] { list, p7 }, 0x101);
        Assert.Contains(Key(0x107), reach.Of(@"textures\tint\p1.dds").Single().Records);                        // P1's bake
        Assert.Equal(new[] { Key(0x103), Key(0x107) }, Row(reach, @"textures\fta\d.dds", "faceown", "Head")!.Records);   // P3's runtime head
    }

    // ---- faces over a synthetic instance ----

    /// <summary>HcTf.esp: race RF bakes FaceGen, RN does not, both with the same default Face part; N (RF) has its bake
    /// file; M (RN) has none and a SkyPatcher line gives it RF. Both take head texture set FT. The profile's Skyrim.ini
    /// sets bUseFaceGenPreprocessedHeads to <paramref name="preprocessed"/>.</summary>
    static (TextureReach Reach, FormKey N, FormKey M) FacesOverInstance(string preprocessed)
    {
        var root = Path.Combine(Path.GetTempPath(), "hc-reach-face-" + Guid.NewGuid().ToString("N"));
        try
        {
            var instance = SyntheticInstance.Create(root);
            var mod = new SkyrimMod(ModKey.FromFileName("HcTf.esp"), SkyrimRelease.SkyrimSE);
            var ft = mod.TextureSets.AddNew("HcTfFt");
            ft.Diffuse = new AssetLink<SkyrimTextureAssetType>(@"tf\d.dds");
            var face = mod.HeadParts.AddNew("HcTfFace");
            face.Type = HeadPart.TypeEnum.Face;
            face.Model = new Model { File = new AssetLink<SkyrimModelAssetType>(@"reach\face.nif") };
            Race R(string eid, Race.Flag flags)
            {
                var r = mod.Races.AddNew(eid);
                r.Flags = flags;
                var head = new HeadData();
                head.HeadParts.Add(new HeadPartReference { Number = 0, Head = face.FormKey.ToNullableLink<IHeadPartGetter>() });
                r.HeadData = new GenderedItem<HeadData?>(head, null);
                return r;
            }
            Npc P(string eid, Race race)
            {
                var n = mod.Npcs.AddNew(eid);
                n.Race.SetTo(race);
                n.HeadTexture.SetTo(ft);
                return n;
            }
            var rf = R("HcTfRf", Race.Flag.FaceGenHead);
            var (npcN, npcM) = (P("HcTfN", rf), P("HcTfM", R("HcTfRn", 0)));
            SyntheticInstance.WriteMod(instance, "HcTf", mod);
            var dir = Path.Combine(instance, "mods", "HcTf");
            Directory.CreateDirectory(Path.Combine(dir, "meshes", "reach"));
            File.WriteAllBytes(Path.Combine(dir, "meshes", "reach", "face.nif"), FaceMesh("face"));
            var geom = Path.Combine(dir, "meshes", "actors", "character", "facegendata", "facegeom", "HcTf.esp");
            Directory.CreateDirectory(geom);
            File.WriteAllBytes(Path.Combine(geom, $"{npcN.FormKey.ID:X8}.nif"), Bake);
            SkyPatcherSwitchesFile.Write(dir);
            var ini = Path.Combine(dir, "SKSE", "Plugins", "SkyPatcher", "npc");
            Directory.CreateDirectory(ini);
            File.WriteAllText(Path.Combine(ini, "faces.ini"), $"filterByNpcs=HcTf.esp|{npcM.FormKey.ID:X}:race=HcTf.esp|{rf.FormKey.ID:X}\r\n");
            SyntheticInstance.WriteProfile(instance, new[] { "# header", "+HcTf" }, new[] { "# header", "HcTf.esp" }, new[] { "*HcTf.esp" });
            File.WriteAllText(Path.Combine(instance, "profiles", "Default", "Skyrim.ini"), $"[General]\r\nbUseFaceGenPreprocessedHeads={preprocessed}\r\n");
            using var svc = HousecarlMcp.LoadOrderService.WithInstance(instance, 0, new UserConfigStore(Path.Combine(root, "user.json")));
            return (HousecarlMcp.TextureReachRun.Build(svc, new HousecarlMcp.TextureReachRun.Options(true)), npcN.FormKey, npcM.FormKey);
        }
        finally { try { Directory.Delete(root, true); } catch { /* temp */ } }
    }

    [Fact]
    public void TheProfilesIniTurningPreprocessedHeadsOffBuildsABakedHeadAtRuntime()
    {
        var (on, n, _) = FacesOverInstance("1");
        Assert.Contains(on.Uses, u => u.Via == ReachVia.FaceGen && u.Records.Contains(n));
        var (off, n2, _) = FacesOverInstance("0");
        Assert.DoesNotContain(off.Uses, u => u.Via == ReachVia.FaceGen);
        Assert.Contains(n2, off.Of(@"textures\tf\d.dds").Single(u => u.Via == ReachVia.HeadTexture).Records);
    }

    [Fact]
    public void ASkyPatcherRaceLineDecidesTheFaceDoorsGate()
    {
        var (reach, _, m) = FacesOverInstance("1");
        // M's winner race bakes no FaceGen; its replayed race does, so its absent file leaves a settled runtime head.
        var d = reach.Of(@"textures\tf\d.dds").Single(u => u.Via == ReachVia.HeadTexture);
        Assert.False(d.EngineRuleUnsettled);
        Assert.Equal(new[] { m }, d.Records);
    }

    // ---- head part sets: several shapes, an empty field ----

    [Fact]
    public void AHeadPartsSetOnAMeshOfSeveralShapesIsUnsettledAndAnEmptyFieldKeepsTheMeshsPath()
    {
        const string nif = @"meshes\reach\scar.nif";
        var txst = Set(0x902, (0, @"textures\scar\d.dds"));
        var hdpt = new HeadPart(Key(0x80A), SkyrimRelease.SkyrimSE)
        {
            Model = new Model { File = new AssetLink<SkyrimModelAssetType>(@"reach\scar.nif") },
            TextureSet = txst.Key.ToNullableLink<ITextureSetGetter>(),
        };
        var one = Mesh(100, new Lit("Scar", BSLightingShaderType.SkinTint, 0, 0, Slots("scar", 2)));
        var two = Mesh(100, new Lit("Scar", BSLightingShaderType.SkinTint, 0, 0, Slots("scar", 2)),
                            new Lit("Scar2", BSLightingShaderType.SkinTint, 0, 0, Slots("scar2", 2)));
        TextureReach R(byte[] mesh) => Reach(new[] { TextureReachHarvest.Of(hdpt, true, out _)! }, new Dictionary<string, byte[]> { [nif] = mesh },
                                              new Dictionary<FormKey, ReachRecord> { [txst.Key] = txst });
        Assert.False(R(one).Of(@"textures\scar\d.dds").Single().EngineRuleUnsettled);
        Assert.All(R(two).Of(@"textures\scar\d.dds"), u => Assert.True(u.EngineRuleUnsettled));
        var kept = R(one).Of(@"textures\scar\s1.dds").Single();
        Assert.Equal((ReachVia.HeadPartTextureSet, (FormKey?)txst.Key, true, true), (kept.Via, kept.TextureSet, kept.EngineRuleUnsettled, kept.RuntimeHead));
    }
}
