using HousecarlCore;
using HousecarlMcp;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using NiflySharp;
using NiflySharp.Blocks;
using HousecarlGenerator;

namespace HousecarlMcpTests;

/// <summary>The synthetic instance the asset walk tests drive (#1270, #1081): one active plugin of NPCs, head parts,
/// quests and races, a DISABLED donor mod that ships the hair mesh, its SMP XML and one texture, and an enabled base
/// mod that ships a second texture and the FaceGen of the NPCs whose face is drawn.
/// <list type="bullet">
/// <item><c>HcWalkHair</c> (HDPT, model <see cref="HairNif"/>) on <c>HcWalkHero</c>, a FaceGenHead-race NPC with an
///   own script; <see cref="HairNif"/> names <see cref="HairXml"/> on its root, <see cref="DonorTex"/> (donor),
///   <see cref="BaseTex"/> (base mod) and <see cref="MissingTex"/> (nowhere).</item>
/// <item><c>HcWalkBeast</c>, whose race has no FaceGenHead: no FaceGen node.</item>
/// <item><c>HcWalkTemplated</c> (Traits) → <c>HcWalkMid</c> (Traits) → <c>HcWalkHero</c>; <c>HcWalkLeveled</c>
///   (Traits) → a leveled list of <c>HcWalkHero</c> and <c>HcWalkBeast2</c>.</item>
/// <item><c>HcWalkSge</c>, a start-game-enabled quest whose <c>Seq\HcWalk.seq</c> is absent; <c>HcWalkPlain</c>, not.</item>
/// <item><c>HcWalkActorQuest</c>, whose alias's unique actor is <c>HcWalkHero</c>; <c>HcWalkNpcLoop</c>, a list naming
///   <c>HcWalkLoopNpc</c>, whose script property names the list back.</item>
/// <item><c>Cape</c>, an enabled mod with <see cref="CapeNif"/> naming <see cref="CapeXml"/>, which it also ships.</item>
/// </list></summary>
public sealed class AssetWalkWorld : IDisposable
{
    public string Root { get; }
    public LoadOrderService Svc { get; }
    public string ModsDir { get; }

    public const string Plugin = "HcWalk.esp";
    public const string DonorMod = "HcWalkDonor";
    public const string BaseMod = "HcWalkBase";
    public const string HairNif = @"meshes\hcwalk\hair.nif";
    public const string HairXml = @"SKSE\Plugins\hdtSkinnedMeshConfigs\hcwalk\hair.xml";
    public const string DonorTex = @"textures\hcwalk\hair.dds";
    public const string BaseTex = @"textures\hcwalk\hair_n.dds";
    public const string MissingTex = @"textures\hcwalk\hair_s.dds";
    public const string CapeNif = @"meshes\hcwalk\cape.nif";
    public const string CapeXml = @"SKSE\Plugins\hdtSkinnedMeshConfigs\hcwalk\cape.xml";
    public const string OwnScript = "HcWalkOwnScript";
    public static readonly byte[] DonorBytes = { 7 };
    public const string FxNif = @"meshes\hcwalk\fx.nif";
    public const string FxTri = @"actors\character\hcwalk\body.tri";
    public const string FaceTex = @"textures\hcwalk\face_d.dds";
    public const string FaceXml = @"SKSE\Plugins\hdtSkinnedMeshConfigs\hcwalk\face.xml";
    public const string AliasScript = "HcWalkAliasScript";
    public const string LoopNpcScript = "HcWalkLoopNpcScript";
    public const string OtherPlugin = "HcWalkOther.esp";
    public const string OffPlugin = "HcWalkOffSpeaker.esp";
    public const string OverridePlugin = "HcWalkOverride.esp";
    public const string OverrideMod = "HcWalkOverrideMod";
    public const string OvHairNif = @"meshes\hcwalk\ovhair.nif";
    public const string OvHairTex = @"textures\hcwalk\ovhair.dds";

    /// <summary>A mesh whose texture slot and SMP string name the same string that is no Data path (bug 7).</summary>
    public const string DupNif = @"meshes\hcwalkdup\dup.nif";
    public const string DupBad = @"..\..\outside\dup.dds";

    /// <summary>A script whose bytes are no .pex, so its parent class cannot be read (bug 7).</summary>
    public const string BadPex = @"scripts\hcwalkbadpex.pex";

    /// <summary>A script the Cape mod ships whose parent class, <see cref="ParentPex"/>, ships nowhere.</summary>
    public const string ChildPex = @"scripts\hcwalkchild.pex";
    public const string ParentPex = @"scripts\hcwalkparent.pex";

    /// <summary>Sixty textures only the donor ships: a place set whose array alone passes a small max_chars.</summary>
    public static readonly string[] ManyTex = Enumerable.Range(0, 60).Select(i => $@"textures\hcwalk\many\t{i:D2}.dds").ToArray();

    /// <summary>A key in the walk plugin that no record holds.</summary>
    public static readonly FormKey Missing = new(ModKey.FromFileName(Plugin), 0xABCDE);

    public Dictionary<string, FormKey> Keys { get; } = new(StringComparer.Ordinal);
    public string Id(string editorId) => FormIdToken.Of(Keys[editorId]);

    /// <summary>A fixture line's voice file, as VoicePath names it (Mutagen cuts the quest's EditorID to 10 characters).</summary>
    public string Voice(string line, VoiceFile kind) => VoicePath.For(Keys[line], "HcWalkVoice", "HcWalkVoiceQuest", "HcWalkTopic", 1, kind);

    public AssetWalkWorld()
    {
        Root = Path.Combine(Path.GetTempPath(), "hc-asset-walk-" + Guid.NewGuid().ToString("N"));
        var instance = Path.Combine(Root, "instance");
        var profile = Path.Combine(instance, "profiles", "Default");
        ModsDir = Path.Combine(instance, "mods");
        var pluginMod = Path.Combine(ModsDir, "HcWalkPlugin");
        var donor = Path.Combine(ModsDir, DonorMod);
        var baseMod = Path.Combine(ModsDir, BaseMod);
        var cape = Path.Combine(ModsDir, "Cape");
        var overrideMod = Path.Combine(ModsDir, OverrideMod);
        foreach (var d in new[] { profile, pluginMod, donor, baseMod, cape, overrideMod, Path.Combine(Root, "game", "Data") }) Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(instance, "ModOrganizer.ini"),
            "[General]\r\ngameName=Skyrim Special Edition\r\nselected_profile=@ByteArray(Default)\r\ngamePath=@ByteArray("
            + Path.Combine(Root, "game").Replace(@"\", @"\\") + ")\r\n");

        var mod = new SkyrimMod(ModKey.FromFileName(Plugin), SkyrimRelease.SkyrimSE);
        var race = mod.Races.AddNew("HcWalkRace");
        race.Flags = Race.Flag.Playable | Race.Flag.FaceGenHead;
        var beastRace = mod.Races.AddNew("HcWalkBeastRace");
        beastRace.Flags = Race.Flag.Walks;
        var hair = mod.HeadParts.AddNew("HcWalkHair");
        hair.Model = new Model { File = HairNif };

        Npc Add(string edid, IRaceGetter r)
        {
            var n = mod.Npcs.AddNew(edid);
            n.Race.SetTo(r);
            Keys[edid] = n.FormKey;
            return n;
        }
        var hero = Add("HcWalkHero", race);
        hero.HeadParts.Add(hair);
        hero.VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = { new ScriptEntry { Name = OwnScript } } };
        Add("HcWalkBeast", beastRace);
        var beast2 = Add("HcWalkBeast2", race);
        var mid = Add("HcWalkMid", race);
        mid.Template.SetTo(hero);
        mid.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits;
        var templated = Add("HcWalkTemplated", race);
        templated.Template.SetTo(mid);
        templated.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits;
        var lvl = mod.LeveledNpcs.AddNew("HcWalkLvl");
        lvl.Entries = new();
        foreach (var m in new[] { hero, beast2 })
            lvl.Entries.Add(new LeveledNpcEntry { Data = new LeveledNpcEntryData { Level = 1, Count = 1, Reference = m.ToLink<INpcSpawnGetter>() } });
        var leveled = Add("HcWalkLeveled", race);
        leveled.Template.SetTo(lvl);
        leveled.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits;
        LeveledNpc Lvl(string edid, params FormKey[] members)
        {
            var l = mod.LeveledNpcs.AddNew(edid);
            l.Entries = new();
            foreach (var m in members)
                l.Entries.Add(new LeveledNpcEntry { Data = new LeveledNpcEntryData { Level = 1, Count = 1, Reference = new FormLink<INpcSpawnGetter>(m) } });
            return l;
        }
        Npc Templated(string edid, FormKey template)
        {
            var n = Add(edid, race);
            n.Template.SetTo(template);
            n.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits;
            return n;
        }
        // A leveled template nesting another; one with an entry that resolves to nothing; a template that resolves to nothing.
        var inner = Lvl("HcWalkLvlInner", beast2.FormKey);
        Templated("HcWalkNested", Lvl("HcWalkLvlOuter", hero.FormKey, inner.FormKey).FormKey);
        Templated("HcWalkPartial", Lvl("HcWalkLvlBad", hero.FormKey, beast2.FormKey, Missing).FormKey);
        Templated("HcWalkDangling", Missing);
        Add("HcWalkTraitsAlone", race).Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits;
        var noRace = mod.Npcs.AddNew("HcWalkNoRace");
        noRace.Race.SetTo(Missing);
        Keys["HcWalkNoRace"] = noRace.FormKey;

        // Dialogue: a voiced speaker named by one line's Speaker and another line's GetIsID, a line with no speaker,
        // and a line whose speaker has no voice type.
        var voice = mod.VoiceTypes.AddNew("HcWalkVoice");
        var speaker = Add("HcWalkSpeaker", race);
        speaker.Voice.SetTo(voice);
        var mute = Add("HcWalkMute", race);
        // An NPC whose race link names the voice type.
        mod.Npcs.AddNew("HcWalkWrongRace").Race.SetTo(voice.FormKey);
        Keys["HcWalkWrongRace"] = mod.Npcs.Single(n => n.EditorID == "HcWalkWrongRace").FormKey;
        var vq = mod.Quests.AddNew("HcWalkVoiceQuest");
        var topic = mod.DialogTopics.AddNew("HcWalkTopic");
        topic.Quest.SetTo(vq);
        Keys["HcWalkTopic"] = topic.FormKey;
        DialogResponses Line(string key, bool spoken = true)
        {
            var info = new DialogResponses(mod.GetNextFormKey(), SkyrimRelease.SkyrimSE);
            if (spoken) info.Responses.Add(new DialogResponse { ResponseNumber = 1, Text = key });
            topic.Responses.Add(info);
            Keys[key] = info.FormKey;
            return info;
        }
        Line("HcWalkLineSpeaker").Speaker.SetTo(speaker);
        var isId = new GetIsIDConditionData { RunOnType = Condition.RunOnType.Subject };
        isId.Object = new FormLinkOrIndex<IReferenceableObjectGetter>(isId, speaker.FormKey);
        Line("HcWalkLineCond").Conditions.Add(new ConditionFloat { CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1f, Data = isId });
        Line("HcWalkLineNoSpeaker");
        Line("HcWalkLineMute").Speaker.SetTo(mute);
        // Lines with no responses of their own: two drawing on the speaker line's shared response data, one with a
        // Speaker and one without, and one with no shared response data either.
        var shared = Line("HcWalkLineShared", spoken: false);
        shared.Speaker.SetTo(speaker);
        shared.ResponseData.SetTo(Keys["HcWalkLineSpeaker"]);
        Line("HcWalkLineSharedNoSpeaker", spoken: false).ResponseData.SetTo(Keys["HcWalkLineSpeaker"]);
        Line("HcWalkLineBare", spoken: false);
        var sge = mod.Quests.AddNew("HcWalkSge");
        sge.Flags = Quest.Flag.StartGameEnabled;
        Keys["HcWalkSge"] = sge.FormKey;
        var plain = mod.Quests.AddNew("HcWalkPlain");
        Keys["HcWalkPlain"] = plain.FormKey;
        var aliased = mod.Quests.AddNew("HcWalkAliased");
        var adapter = new QuestAdapter();
        var alias = new QuestFragmentAlias { Property = new ScriptObjectProperty { Alias = 0 } };
        alias.Scripts.Add(new ScriptEntry { Name = AliasScript });
        adapter.Aliases.Add(alias);
        aliased.VirtualMachineAdapter = adapter;
        Keys["HcWalkAliased"] = aliased.FormKey;
        // Two lists naming each other, a loop of two, and a list naming 201 lists that each name themselves.
        var loopA = mod.FormLists.AddNew("HcWalkLoopA");
        var loopB = mod.FormLists.AddNew("HcWalkLoopB");
        loopA.Items.Add(new FormLink<ISkyrimMajorRecordGetter>(loopB.FormKey));
        loopB.Items.Add(new FormLink<ISkyrimMajorRecordGetter>(loopA.FormKey));
        Keys["HcWalkLoopA"] = loopA.FormKey;
        Keys["HcWalkLoopB"] = loopB.FormKey;
        var selves = mod.FormLists.AddNew("HcWalkSelves");
        for (int i = 0; i < 201; i++)
        {
            var self = mod.FormLists.AddNew($"HcWalkSelf{i:D3}");
            self.Items.Add(new FormLink<ISkyrimMajorRecordGetter>(self.FormKey));
            selves.Items.Add(new FormLink<ISkyrimMajorRecordGetter>(self.FormKey));
        }
        Keys["HcWalkSelves"] = selves.FormKey;
        // A list naming two records with scripts of their own, entered at depth 1 in list order.
        var pair = mod.FormLists.AddNew("HcWalkPair");
        foreach (var to in new[] { hero.FormKey, aliased.FormKey }) pair.Items.Add(new FormLink<ISkyrimMajorRecordGetter>(to));
        Keys["HcWalkPair"] = pair.FormKey;
        // A quest whose alias names the hero as its unique actor, so the hero is reached past the seed (#1371).
        var actorQuest = mod.Quests.AddNew("HcWalkActorQuest");
        actorQuest.Aliases.Add(new QuestAlias { Name = "HcWalkActor", UniqueActor = hero.ToNullableLink() });
        Keys["HcWalkActorQuest"] = actorQuest.FormKey;
        // A list naming an NPC whose script property names the list back: a loop through a reached NPC.
        var npcLoop = mod.FormLists.AddNew("HcWalkNpcLoop");
        var loopNpc = Add("HcWalkLoopNpc", race);
        loopNpc.VirtualMachineAdapter = new VirtualMachineAdapter
        {
            Scripts = { new ScriptEntry { Name = LoopNpcScript, Properties = { new ScriptObjectProperty { Name = "List", Object = npcLoop.ToLink<ISkyrimMajorRecordGetter>() } } } },
        };
        npcLoop.Items.Add(new FormLink<ISkyrimMajorRecordGetter>(loopNpc.FormKey));
        Keys["HcWalkNpcLoop"] = npcLoop.FormKey;

        var other = new SkyrimMod(ModKey.FromFileName(OtherPlugin), SkyrimRelease.SkyrimSE);
        var otherVoice = other.VoiceTypes.AddNew("HcWalkOtherVoice");
        other.BeginWrite.ToPath(Path.Combine(pluginMod, OtherPlugin)).WithLoadOrder(Array.Empty<ISkyrimModGetter>())
             .NoCheckIfLowerRangeDisallowed().Write();
        mod.BeginWrite.ToPath(Path.Combine(pluginMod, Plugin)).WithLoadOrder(Array.Empty<ISkyrimModGetter>())
           .NoCheckIfLowerRangeDisallowed().Write();

        // A disabled override donor: HcWalkBeast2 given a head part the override plugin defines, and a link into a third plugin.
        var ov = new SkyrimMod(ModKey.FromFileName(OverridePlugin), SkyrimRelease.SkyrimSE);
        var ovHair = ov.HeadParts.AddNew("HcWalkOvHair");
        ovHair.Model = new Model { File = OvHairNif };
        var ovNpc = beast2.DeepCopy();
        ovNpc.HeadParts.Add(ovHair);
        // A head part the override does not hold: the walk reads it off the load order and says so.
        ovNpc.HeadParts.Add(hair);
        ovNpc.Voice.SetTo(otherVoice);
        ov.Npcs.Add(ovNpc);
        ov.BeginWrite.ToPath(Path.Combine(overrideMod, OverridePlugin)).WithLoadOrder(new ISkyrimModGetter[] { other, mod, ov })
          .NoCheckIfLowerRangeDisallowed().Write();
        Write(overrideMod, OvHairNif, Mesh(new[] { OvHairTex }, null));

        // A disabled donor defining a voiced NPC and a line it speaks: no active index holds that line.
        var off = new SkyrimMod(ModKey.FromFileName(OffPlugin), SkyrimRelease.SkyrimSE);
        var offNpc = off.Npcs.AddNew("HcWalkOffNpc");
        offNpc.Race.SetTo(race);
        offNpc.Voice.SetTo(off.VoiceTypes.AddNew("HcWalkOffVoice"));
        Keys["HcWalkOffNpc"] = offNpc.FormKey;
        var offTopic = off.DialogTopics.AddNew("HcWalkOffTopic");
        offTopic.Quest.SetTo(off.Quests.AddNew("HcWalkOffQuest"));
        var offLine = new DialogResponses(off.GetNextFormKey(), SkyrimRelease.SkyrimSE);
        offLine.Responses.Add(new DialogResponse { ResponseNumber = 1, Text = "HcWalkOffLine" });
        offLine.Speaker.SetTo(offNpc);
        offTopic.Responses.Add(offLine);
        Keys["HcWalkOffLine"] = offLine.FormKey;
        off.BeginWrite.ToPath(Path.Combine(overrideMod, OffPlugin)).WithLoadOrder(new ISkyrimModGetter[] { mod, off })
           .NoCheckIfLowerRangeDisallowed().Write();

        Write(donor, HairNif, Mesh(new[] { DonorTex, BaseTex, MissingTex }, HairXml));
        Write(donor, HairXml, new byte[] { 1 });
        // The donor's texture is also shipped, older, by an enabled mod: the donor's copy must still answer it.
        Write(donor, DonorTex, DonorBytes);
        Write(baseMod, DonorTex, new byte[] { 2 });
        Write(baseMod, BaseTex, new byte[] { 1 });
        Write(cape, FxNif, FxMesh(@"textures\hcwalk\fx.dds", FxTri));
        foreach (var p in ManyTex) Write(donor, p, new byte[] { 1 });
        // The speaker line ships only in the donor, as .xwm + .lip; the GetIsID line's .fuz is active, its .xwm the donor's.
        Write(donor, Voice("HcWalkLineSpeaker", VoiceFile.Fuz)[..^4] + ".xwm", new byte[] { 1 });
        Write(donor, Voice("HcWalkLineSpeaker", VoiceFile.Lip), new byte[] { 1 });
        Write(baseMod, Voice("HcWalkLineCond", VoiceFile.Fuz), new byte[] { 1 });
        Write(donor, Voice("HcWalkLineCond", VoiceFile.Fuz)[..^4] + ".xwm", new byte[] { 1 });
        foreach (var npc in new[] { "HcWalkHero", "HcWalkBeast2", "HcWalkTraitsAlone" })
            foreach (var slot in new[] { FaceGenSlot.Mesh, FaceGenSlot.Tint })
                Write(baseMod, FaceGenFixturePath.For(Keys[npc], slot), new byte[] { 1 });
        // The hero's head mesh is a real one: its slot and its root SMP string walk on, both absent.
        Write(baseMod, FaceGenFixturePath.For(Keys["HcWalkHero"], FaceGenSlot.Mesh), Mesh(new[] { FaceTex }, FaceXml));
        Write(cape, CapeNif, Mesh(new[] { @"data\textures\hcwalk\cape.dds" }, CapeXml));
        Write(cape, CapeXml, new byte[] { 1 });
        Write(cape, @"textures\hcwalk\cape.dds", new byte[] { 1 });
        Write(cape, DupNif, Mesh(new[] { DupBad }, DupBad));
        Write(cape, BadPex, new byte[] { 1, 2, 3 });
        Directory.CreateDirectory(Path.Combine(cape, "scripts"));
        PexWriter.WritePex(Path.Combine(cape, ChildPex), "HcWalkChild", "HcWalkParent");

        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "# header\r\n" + OtherPlugin + "\r\n" + Plugin + "\r\n");
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*" + OtherPlugin + "\r\n*" + Plugin + "\r\n");
        // The donors are listed but switched off: their files are reachable only by naming them.
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# header\r\n+Cape\r\n+HcWalkPlugin\r\n+" + BaseMod + "\r\n-" + DonorMod
                                                                + "\r\n-" + OverrideMod + "\r\n");
        File.WriteAllText(Path.Combine(profile, "Skyrim.ini"), "[Archive]\r\nsResourceArchiveList=Skyrim - Meshes0.bsa\r\n");

        Svc = LoadOrderService.WithInstance(instance, 0, new UserConfigStore(Path.Combine(Root, "houseCARL.user.json")));
    }

    /// <summary>A one-shape SE mesh whose texture set holds <paramref name="slots"/> and whose root carries the SMP
    /// pointer <paramref name="smp"/>.</summary>
    public static byte[] Mesh(IReadOnlyList<string> slots, string? smp)
    {
        var f = new NifFile();
        f.Create(new NiVersion { FileVersion = NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 }, withRootNode: true);
        var root = f.GetRootNodes().First();
        root.Name = new NiStringRef("WalkRoot"); root.Flags_ui = 0xE;
        var texSet = new BSShaderTextureSet { Textures = slots.Select(s => new NiString4(s, false)).ToList() };
        texSet.NumTextures = (uint)texSet.Textures.Count;
        var shader = new BSLightingShaderProperty { Type = NiflySharp.Helpers.ShaderHelper.ShaderGameType.SK };
        shader.TextureSetRef = new NiBlockRef<BSShaderTextureSet>(f.AddBlock(texSet));
        var shape = new BSTriShape { Name = new NiStringRef("WalkShape"), Flags_ui = 0xE, Scale = 1f };
        shape.ShaderPropertyRef = new NiBlockRef<BSShaderProperty>(f.AddBlock(shader));
        root.Children.AddBlockRef(f.AddBlock(shape));
        if (smp is not null)
        {
            var sd = new NiStringExtraData { Name = new NiStringRef(NifLinks.SmpKey), StringData = new NiStringRef(smp) };
            root.ExtraDataList ??= new NiBlockRefArray<NiExtraData>();
            root.ExtraDataList.AddBlockRef(f.AddBlock(sd));
            root.NumExtraDataList = (uint)root.ExtraDataList.Count;
        }
        using var ms = new MemoryStream();
        if (f.Save(ms) != 0) throw new InvalidOperationException("authoring the walk mesh failed to save");
        return ms.ToArray();
    }

    /// <summary>A one-shape SE mesh drawn by an effect shader with <paramref name="source"/>, whose root carries the
    /// BODYTRI string <paramref name="bodyTri"/>.</summary>
    public static byte[] FxMesh(string source, string bodyTri)
    {
        var f = new NifFile();
        f.Create(new NiVersion { FileVersion = NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 }, withRootNode: true);
        var root = f.GetRootNodes().First();
        root.Name = new NiStringRef("FxRoot"); root.Flags_ui = 0xE;
        var shape = new BSTriShape { Name = new NiStringRef("FxShape"), Flags_ui = 0xE, Scale = 1f };
        root.Children.AddBlockRef(f.AddBlock(shape));
        var shader = new BSEffectShaderProperty { Type = NiflySharp.Helpers.ShaderHelper.ShaderGameType.SK, SourceTexture = new NiString4(source, false) };
        shape.ShaderPropertyRef = new NiBlockRef<BSShaderProperty>(f.AddBlock(shader));
        var sd = new NiStringExtraData { Name = new NiStringRef(NifLinks.BodyTriKey), StringData = new NiStringRef(bodyTri) };
        root.ExtraDataList ??= new NiBlockRefArray<NiExtraData>();
        root.ExtraDataList.AddBlockRef(f.AddBlock(sd));
        root.NumExtraDataList = (uint)root.ExtraDataList.Count;
        using var ms = new MemoryStream();
        if (f.Save(ms) != 0) throw new InvalidOperationException("authoring the effect mesh failed to save");
        return ms.ToArray();
    }

    static void Write(string modDir, string rel, byte[] bytes)
    {
        var p = Path.Combine(modDir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, bytes);
    }

    public void Dispose()
    {
        Svc.Dispose();
        try { Directory.Delete(Root, true); } catch { /* temp cleanup best-effort */ }
    }
}
