using System.Text.Json;
using HousecarlCore;
using HousecarlMcp;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;
using HousecarlGenerator;

namespace HousecarlMcpTests;

/// <summary>NPCs a SkyPatcher face line reaches (#1564): every NPC's own pair is baked, so a lane that read the target's
/// own key would find a file. HcFaceSpBase.esp defines the NPCs; HcFaceSpOver.esp overrides the target with another
/// face, so its own pair is a stale bake, and ships the INIs; HcFaceSpShadow.esp's folder wins shadow.ini.</summary>
public sealed class NpcFaceSkyPatcherWorld : IDisposable
{
    internal readonly FaceGenPoleWorld W = new("HcFaceSp");
    public const string BaseMod = "SpBase", OverMod = "SpOver", ShadowMod = "SpShadow";
    public LoadOrderService Svc { get; }
    public Npc Target, Donor, TemplatedTarget, Root, ViaTemplate, TemplatedDonor, Root2, Unresolved, NoDonor, Loop1, Loop2,
               Shadowed, Random, Donor3, BareTarget, BareTarget2, BareDonor, PairlessDonor, PairlessTarget, UnresolvedFirst;

    public NpcFaceSkyPatcherWorld()
    {
        var mod = new SkyrimMod(ModKey.FromFileName("HcFaceSpBase.esp"), SkyrimRelease.SkyrimSE);
        Npc N(string edid) { var n = mod.Npcs.AddNew(edid); n.Race.SetTo(W.Race); return n; }
        Target = N("HcSpTarget");
        FaceGenPoleWorld.Face(Target, 10);
        Donor = N("HcSpDonor");
        Root = N("HcSpRoot");
        TemplatedTarget = N("HcSpTemplatedTarget");
        TemplatedTarget.Template.SetTo(Root);
        TemplatedTarget.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits;
        Root2 = N("HcSpRoot2");
        TemplatedDonor = N("HcSpTemplatedDonor");
        TemplatedDonor.Template.SetTo(Root2);
        TemplatedDonor.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits;
        ViaTemplate = N("HcSpViaTemplate");
        // The NPCs of a race a finder line reaches through a narrower with no static evaluation; a later line names the second.
        var race2 = mod.Races.AddNew("HcSpRace2");
        race2.Flags = Race.Flag.Playable | Race.Flag.FaceGenHead;
        Unresolved = N("HcSpUnresolved");
        Unresolved.Race.SetTo(race2);
        UnresolvedFirst = N("HcSpUnresolvedFirst");
        UnresolvedFirst.Race.SetTo(race2);
        NoDonor = N("HcSpNoDonor");
        Loop1 = N("HcSpLoop1");
        Loop2 = N("HcSpLoop2");
        Shadowed = N("HcSpShadowed");
        Random = N("HcSpRandom");
        Donor3 = N("HcSpDonor3");
        BareTarget = N("HcSpBareTarget");
        BareTarget2 = N("HcSpBareTarget2");
        BareDonor = N("HcSpBareDonor");
        PairlessDonor = N("HcSpPairlessDonor");
        PairlessDonor.Configuration.Flags |= NpcConfiguration.Flag.UseTemplate;
        PairlessTarget = N("HcSpPairlessTarget");
        var styles = mod.FormLists.AddNew("HcSpStyles");
        foreach (var d in new[] { Donor, Donor3 }) styles.Items.Add(new FormLink<ISkyrimMajorRecordGetter>(d.FormKey));
        W.Write(mod, BaseMod, true, W.RaceMod);
        foreach (var n in mod.Npcs.Where(n => n.FormKey != BareDonor.FormKey)) W.Bake(BaseMod, n.FormKey);

        var over = new SkyrimMod(ModKey.FromFileName("HcFaceSpOver.esp"), SkyrimRelease.SkyrimSE);
        FaceGenPoleWorld.Face(over.Npcs.GetOrAddAsOverride(Target), 200);
        W.Write(over, OverMod, true, W.RaceMod, mod);
        SkyPatcherSwitchesFile.Write(W.ModDir(OverMod));
        string A(INpcGetter n) => $"HcFaceSpBase.esp|{n.FormKey.ID:X}";
        Ini(OverMod, "face.ini",
            $"filterByNpcs={A(Target)}:copyVisualStyle={A(Donor)}",
            $"filterByNpcs={A(TemplatedTarget)}:copyVisualStyle={A(Donor)}",
            $"filterByNpcs={A(ViaTemplate)}:copyVisualStyle={A(TemplatedDonor)}",
            $"filterByRaces=HcFaceSpBase.esp|{race2.FormKey.ID:X}:restrictToSkill=OneHanded~1~100:copyVisualStyle={A(Donor)}",
            $"filterByNpcs={A(NoDonor)}:copyVisualStyle=HcFaceSpBase.esp|ABCDE",
            $"filterByNpcs={A(Loop1)}:copyVisualStyle={A(Loop2)}",
            $"filterByNpcs={A(Loop2)}:copyVisualStyle={A(Loop1)}",
            $"filterByNpcs={A(Random)}:setRandomVisualStyle=HcFaceSpBase.esp|{styles.FormKey.ID:X}",
            $"filterByNpcs={A(BareTarget)},{A(BareTarget2)}:copyVisualStyle={A(BareDonor)}",
            $"filterByNpcs={A(PairlessTarget)}:copyVisualStyle={A(PairlessDonor)}",
            $"filterByNpcs={A(UnresolvedFirst)}:copyVisualStyle={A(Donor3)}");
        Ini(OverMod, "shadow.ini", $"filterByNpcs={A(Shadowed)}:copyVisualStyle={A(Donor)}");

        var shadow = new SkyrimMod(ModKey.FromFileName("HcFaceSpShadow.esp"), SkyrimRelease.SkyrimSE);
        W.Write(shadow, ShadowMod, true, W.RaceMod);
        Ini(ShadowMod, "shadow.ini", "; the winning copy names no face line");
        Svc = W.Open();
    }

    void Ini(string modFolder, string name, params string[] lines)
    {
        var dir = Path.Combine(W.ModDir(modFolder), "SKSE", "Plugins", "SkyPatcher", "npc");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, name), string.Join("\r\n", lines) + "\r\n");
    }

    public void Dispose() => W.Dispose();
}

/// <summary>A SkyPatcher copyVisualStyle line sets the target's face root to the donor (docs/facegen.md, One answer per
/// NPC): every lane answers the donor's pair and names the line, and the check leaves the target out and judges the donor.</summary>
public sealed class NpcFaceSkyPatcherTests : IClassFixture<NpcFaceSkyPatcherWorld>
{
    readonly NpcFaceSkyPatcherWorld _w;
    public NpcFaceSkyPatcherTests(NpcFaceSkyPatcherWorld w) => _w = w;

    static string Mesh(FormKey fk) => FaceGenFixturePath.For(fk, FaceGenSlot.Mesh);
    static string Id(FormKey fk) => FormIdToken.Of(fk);
    static string Drawn(FormKey donor) => $"the face of {Id(donor)}, through SkyPatcher line ";

    List<JsonElement> FormidsRows(FormKey npc)
        => JsonDocument.Parse(AssetTools.AssetStatus(_w.Svc, formids: new[] { Id(npc) }, format: "json"))
                       .RootElement.GetProperty("results").EnumerateArray().ToList();

    string Check(params FormKey[] npcs) => CheckTools.CheckTool(_w.Svc, formids: npcs.Select(Id).ToArray(), findings: new[] { "facegen" });

    static bool Is(JsonElement row, FormKey fk) => string.Equals(row.GetProperty("path").GetString(), Mesh(fk), StringComparison.OrdinalIgnoreCase);

    static string? Note(JsonElement row) => row.TryGetProperty("face_note", out var n) ? n.GetString() : null;

    /// <summary>The door answers the donor's pair for a target, for a Traits-templated target (the line wins over the
    /// template), and the donor's template root's pair for a donor with its own Traits template.</summary>
    [Theory]
    [InlineData("Target", "Donor", "face.ini:1 (copyVisualStyle=")]
    [InlineData("TemplatedTarget", "Donor", "face.ini:2 (copyVisualStyle=")]
    [InlineData("ViaTemplate", "Root2", "face.ini:3 (copyVisualStyle=")]
    public void ALineDrawsTheFaceFromItsDonor(string target, string root, string line)
    {
        var npc = Npc(target).FormKey;
        var face = Npc(root).FormKey;
        var rows = FormidsRows(npc);
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => Is(r, face));
        Assert.Contains(rows, r => IsTint(r, face));
        Assert.All(rows, r => Assert.StartsWith(Drawn(face), Note(r)));
        Assert.All(rows, r => Assert.Contains(line, Note(r)));
        Assert.DoesNotContain(rows, r => Is(r, npc));
    }

    static bool IsTint(JsonElement row, FormKey fk)
        => string.Equals(row.GetProperty("path").GetString(), FaceGenFixturePath.For(fk, FaceGenSlot.Tint), StringComparison.OrdinalIgnoreCase);

    /// <summary>A plugins= scope that selects only the target still judges its donor, which no scoped plugin touches.</summary>
    [Fact]
    public void APluginsScopeJudgesTheDonorOutsideIt()
    {
        var text = CheckTools.CheckTool(_w.Svc, plugins: new[] { "HcFaceSpOver.esp" }, findings: new[] { "facegen" });
        Assert.Contains("scanned 2 NPCs · 1 excluded (0 Template+Traits, 1 drawn from another NPC by a SkyPatcher line, ", text);
    }

    /// <summary>An unresolved face line before a line that applies does not stop the later line drawing the face.</summary>
    [Fact]
    public void AnUnresolvedLineBeforeAnApplyingOneIsPassed()
    {
        var rows = FormidsRows(_w.UnresolvedFirst.FormKey);
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => Is(r, _w.Donor3.FormKey));
        Assert.All(rows, r => Assert.StartsWith(Drawn(_w.Donor3.FormKey), Note(r)));
    }

    /// <summary>A whole-order sweep excludes every NPC a line draws from another NPC and reads none of their own pairs
    /// as a finding, inert or otherwise.</summary>
    [Fact]
    public void AWholeOrderSweepDoesNotCallTheTargetsOwnPairInert()
    {
        var json = CheckTools.CheckTool(_w.Svc, findings: new[] { "facegen" }, format: "json");
        Assert.Matches(@"""whole_order"":\s*true", json);
        Assert.Matches(@"""npcs_excluded_skypatcher_face"":\s*8[,\s]", json);
        Assert.DoesNotContain("\"inert\"", json);
        Assert.DoesNotContain(Id(_w.Target.FormKey), json);
    }

    Npc Npc(string name) => (Npc)typeof(NpcFaceSkyPatcherWorld).GetField(name)!.GetValue(_w)!;

    /// <summary>nif_inspect formids= reads the donor's head with the line on its face line, never the target's own.</summary>
    [Fact]
    public void NifInspectReadsTheDonorsHead()
    {
        var nif = NifTools.NifInspect(_w.Svc, null, formids: new[] { Id(_w.Target.FormKey) });
        Assert.Contains(Mesh(_w.Donor.FormKey), nif, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("face: " + Drawn(_w.Donor.FormKey), nif);
        Assert.DoesNotContain(Mesh(_w.Target.FormKey), nif, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>place formid= places the donor's pair and says which line draws it.</summary>
    [Fact]
    public void PlacePutsTheDonorsPair()
    {
        var placed = PlaceTools.Place(_w.Svc, new[] { new PlaceTarget { Formid = Id(_w.Target.FormKey), SourceProvider = NpcFaceSkyPatcherWorld.BaseMod } }, patch: "HcSpPlace");
        Assert.Contains("placed 2 of 2", placed);
        Assert.Contains(Mesh(_w.Donor.FormKey), placed, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("face: " + Drawn(_w.Donor.FormKey), placed);
        Assert.DoesNotContain(Mesh(_w.Target.FormKey), placed, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A walk from the target names the donor's FaceGen node with the line.</summary>
    [Fact]
    public void TheWalkNamesTheDonorsFaceGenNode()
    {
        var nodes = _w.Svc.AssetWalk(Array.Empty<string>(), new[] { _w.Target.FormKey }, null, null).Nodes.Where(n => n.Edge == "facegen").ToList();
        Assert.Equal(2, nodes.Count);
        Assert.Contains(nodes, n => string.Equals(n.Path, Mesh(_w.Donor.FormKey), StringComparison.OrdinalIgnoreCase));
        Assert.All(nodes, n => Assert.StartsWith(Drawn(_w.Donor.FormKey), n.Note));
    }

    /// <summary>The check leaves the target out under its own reason and judges the clean donor, so the target's stale
    /// own-key pair is no finding; in json the count has its own key.</summary>
    [Fact]
    public void TheCheckLeavesTheTargetOutAndJudgesTheDonor()
    {
        var text = Check(_w.Target.FormKey);
        Assert.Contains("scanned 2 NPCs · 1 excluded (0 Template+Traits, 1 drawn from another NPC by a SkyPatcher line, ", text);
        Assert.Contains("0 finding(s)", text);
        var json = CheckTools.CheckTool(_w.Svc, formids: new[] { Id(_w.Target.FormKey) }, findings: new[] { "facegen" }, format: "json");
        Assert.Matches(@"""npcs_excluded_skypatcher_face"":\s*1[,\s]", json);
    }

    /// <summary>Two targets of one donor with no bake: the donor is judged once, at its own key.</summary>
    [Fact]
    public void ADonorOfTwoTargetsIsJudgedOnce()
    {
        var text = Check(_w.BareTarget.FormKey, _w.BareTarget2.FormKey);
        Assert.Contains("scanned 3 NPCs · 2 excluded (0 Template+Traits, 2 drawn from another NPC by a SkyPatcher line, ", text);
        Assert.Contains("by class: bake_absent=1", text);
        Assert.Contains($"[BAKE_ABSENT] {_w.BareDonor.FormKey}", text);
    }

    /// <summary>A line that does not hop leaves the NPC its own pair and says why: a donor that names nothing, a filter
    /// with no static evaluation, a donor whose face leads back.</summary>
    [Theory]
    [InlineData("NoDonor", "its donor 'HcFaceSpBase.esp|ABCDE' names no NPC in the active order")]
    [InlineData("Unresolved", "whether it applies to this NPC is UNRESOLVED")]
    [InlineData("Loop1", "whose face leads back to")]
    public void ALineThatDoesNotHopIsOwnPairAndANote(string which, string why)
    {
        var npc = Npc(which).FormKey;
        var rows = FormidsRows(npc);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.True(Is(r, npc) || r.GetProperty("path").GetString()!.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(rows, r => Is(r, npc));
        Assert.All(rows, r => Assert.Contains(why, Note(r)));
        Assert.Contains("0 drawn from another NPC by a SkyPatcher line", Check(npc));
    }

    /// <summary>A donor Mutagen names no pair for is the target's reason, naming the donor and the line.</summary>
    [Fact]
    public void ADonorWithNoPairIsTheTargetsReason()
    {
        var error = Assert.Single(FormidsRows(_w.PairlessTarget.FormKey)).GetProperty("error").GetString();
        Assert.Contains($"{Id(_w.PairlessDonor.FormKey)}, through SkyPatcher line ", error);
        Assert.Contains(NpcFace.UseTemplateFlag, error);
    }

    /// <summary>A line in an INI another mod's copy shadows is not read: the NPC is its own pair with no note.</summary>
    [Fact]
    public void AShadowedLineIsNotRead()
    {
        var rows = FormidsRows(_w.Shadowed.FormKey);
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => Is(r, _w.Shadowed.FormKey));
        Assert.All(rows, r => Assert.Null(Note(r)));
    }

    /// <summary>A random visual style's form list gives every NPC in it as a root, one of N.</summary>
    [Fact]
    public void ARandomStyleNamesEveryListNpcOneOfN()
    {
        var rows = FormidsRows(_w.Random.FormKey);
        Assert.Equal(4, rows.Count);
        foreach (var d in new[] { _w.Donor.FormKey, _w.Donor3.FormKey })
        {
            Assert.Contains(rows, r => Is(r, d));
            Assert.Equal(2, rows.Count(r => Note(r) is { } n && n.StartsWith(Drawn(d)) && n.EndsWith(", one of 2")));
        }
    }
}

/// <summary>The shape ARR holds: every face line names its NPCs by a direct list, so no NPC outside a list is replayed.
/// po3 Tweaks is installed, so an NPC EditorID resolves. A gated INI (its gate plugin absent) holds a filterless line
/// the game never reads.</summary>
public sealed class NpcFaceSkyPatcherNamedWorld : IDisposable
{
    internal readonly FaceGenPoleWorld W = new("HcFaceSpN");
    public const string OffMod = "SpNamedOff";
    public LoadOrderService Svc { get; }
    public Npc Target, DonorA, DonorB, Two, NotNpc, AddRandom, ByEid, Off;

    public NpcFaceSkyPatcherNamedWorld()
    {
        var mod = new SkyrimMod(ModKey.FromFileName("HcFaceSpNamed.esp"), SkyrimRelease.SkyrimSE);
        Npc N(string edid) { var n = mod.Npcs.AddNew(edid); n.Race.SetTo(W.Race); return n; }
        (Target, DonorA, DonorB, Two, NotNpc, AddRandom, ByEid) = (N("HcSpNTarget"), N("HcSpNDonorA"), N("HcSpNDonorB"),
            N("HcSpNTwo"), N("HcSpNNotNpc"), N("HcSpNAddRandom"), N("HcSpNByEid"));
        var styles = mod.FormLists.AddNew("HcSpNStyles");
        foreach (var d in new[] { DonorA, DonorB }) styles.Items.Add(new FormLink<ISkyrimMajorRecordGetter>(d.FormKey));
        W.Write(mod, "SpNamed", true, W.RaceMod);
        foreach (var n in mod.Npcs) W.Bake("SpNamed", n.FormKey);
        var modDir = W.ModDir("SpNamed");
        SkyPatcherSwitchesFile.Write(modDir);
        SkyPatcherSwitchesFile.WriteTweaks(modDir);
        string A(ISkyrimMajorRecordGetter r) => $"HcFaceSpNamed.esp|{r.FormKey.ID:X}";
        var dir = Path.Combine(modDir, "SKSE", "Plugins", "SkyPatcher", "npc");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "face.ini"), string.Join("\r\n",
            $"filterByNpcs={A(Target)}:copyVisualStyle={A(DonorA)}",
            $"filterByNpcs={A(Two)}:copyVisualStyle={A(DonorA)}",
            $"filterByNpcs={A(Two)}:copyVisualStyle={A(DonorB)}",
            $"filterByNpcs={A(NotNpc)}:copyVisualStyle={A(styles)}",
            $"filterByNpcs={A(AddRandom)}:addRandomVisualStyle={A(styles)}",
            $"filterByNpcs={A(ByEid)}:copyVisualStyle=HcSpNDonorA") + "\r\n");
        File.WriteAllText(Path.Combine(dir, "HcFaceSpAbsent.esp.ini"), $"copyVisualStyle={A(DonorA)}\r\n");

        // An NPC only an inactive plugin defines, read through its mod folder as a source_provider.
        var off = new SkyrimMod(ModKey.FromFileName("HcFaceSpNamedOff.esp"), SkyrimRelease.SkyrimSE);
        Off = off.Npcs.AddNew("HcSpNOff");
        Off.Race.SetTo(W.Race);
        W.Write(off, OffMod, false, W.RaceMod);
        Svc = W.Open();
    }

    public void Dispose() => W.Dispose();
}

/// <summary>Face lines that name their NPCs by a direct list (docs/facegen.md, One answer per NPC).</summary>
public sealed class NpcFaceSkyPatcherNamedTests : IClassFixture<NpcFaceSkyPatcherNamedWorld>
{
    readonly NpcFaceSkyPatcherNamedWorld _w;
    public NpcFaceSkyPatcherNamedTests(NpcFaceSkyPatcherNamedWorld w) => _w = w;

    static string Id(FormKey fk) => FormIdToken.Of(fk);
    static bool Is(JsonElement row, FormKey fk)
        => string.Equals(row.GetProperty("path").GetString(), FaceGenFixturePath.For(fk, FaceGenSlot.Mesh), StringComparison.OrdinalIgnoreCase);
    static string? Note(JsonElement row) => row.TryGetProperty("face_note", out var n) ? n.GetString() : null;

    List<JsonElement> Rows(FormKey npc)
        => JsonDocument.Parse(AssetTools.AssetStatus(_w.Svc, formids: new[] { Id(npc) }, format: "json"))
                       .RootElement.GetProperty("results").EnumerateArray().ToList();

    void DrawnFrom(FormKey npc, FormKey donor)
    {
        var rows = Rows(npc);
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => Is(r, donor));
        Assert.All(rows, r => Assert.StartsWith($"the face of {Id(donor)}, through SkyPatcher line ", Note(r)));
    }

    /// <summary>A target its line names by FormID draws from the donor.</summary>
    [Fact]
    public void ANamedTargetDrawsFromItsDonor() => DrawnFrom(_w.Target.FormKey, _w.DonorA.FormKey);

    /// <summary>Of two lines that both apply, the later in apply order draws the face.</summary>
    [Fact]
    public void TheLaterOfTwoApplyingLinesWins() => DrawnFrom(_w.Two.FormKey, _w.DonorB.FormKey);

    /// <summary>A donor token naming a record in the order that is not an NPC gives no hop and says so.</summary>
    [Fact]
    public void ADonorThatIsNotAnNpcLeavesTheOwnPair()
    {
        var rows = Rows(_w.NotNpc.FormKey);
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => Is(r, _w.NotNpc.FormKey));
        Assert.All(rows, r => Assert.Contains("names no NPC in the active order", Note(r)));
    }

    /// <summary>An addRandomVisualStyle line, like setRandomVisualStyle, names every NPC of its list, one of N.</summary>
    [Fact]
    public void AnAddRandomStyleNamesEveryListNpcOneOfN()
    {
        var rows = Rows(_w.AddRandom.FormKey);
        Assert.Equal(4, rows.Count);
        foreach (var d in new[] { _w.DonorA.FormKey, _w.DonorB.FormKey })
        {
            Assert.Contains(rows, r => Is(r, d));
            Assert.Equal(2, rows.Count(r => Note(r) is { } n && n.StartsWith($"the face of {Id(d)}, ") && n.EndsWith(", one of 2")));
        }
    }

    /// <summary>A donor named by EditorID, as ARR's Auri and Remiel lines name theirs, resolves to that NPC.</summary>
    [Fact]
    public void AnEditorIdDonorResolves() => DrawnFrom(_w.ByEid.FormKey, _w.DonorA.FormKey);

    /// <summary>A gated INI is not read: its filterless line does not put a replay on an NPC no line names, here one
    /// outside the active order, which would carry the replay's failure as a note.</summary>
    [Fact]
    public void AGatedIniIsNotRead()
    {
        var (faces, error) = _w.Svc.NpcFaces(new[] { _w.Off.FormKey }, _w.Svc.ProviderFaceSources(NpcFaceSkyPatcherNamedWorld.OffMod));
        Assert.Null(error);
        var face = faces![_w.Off.FormKey];
        Assert.Null(face.Reason);
        Assert.Empty(face.Notes ?? Array.Empty<string>());
    }
}

/// <summary>A face line carrying a key the SkyPatcher reference does not know: the overlay skips it as unresolved on
/// every record, so the NPC it names and an NPC it does not name both keep their own pair, with the note.</summary>
public sealed class NpcFaceSkyPatcherUnknownKeyTests : IDisposable
{
    readonly FaceGenPoleWorld _w = new("HcFaceSpKey");
    readonly Npc _target, _other, _donor;
    readonly LoadOrderService _svc;

    public NpcFaceSkyPatcherUnknownKeyTests()
    {
        var mod = new SkyrimMod(ModKey.FromFileName("HcFaceSpKey.esp"), SkyrimRelease.SkyrimSE);
        Npc N(string edid) { var n = mod.Npcs.AddNew(edid); n.Race.SetTo(_w.Race); return n; }
        (_target, _other, _donor) = (N("HcSpKeyTarget"), N("HcSpKeyOther"), N("HcSpKeyDonor"));
        _w.Write(mod, "SpKey", true, _w.RaceMod);
        foreach (var n in mod.Npcs) _w.Bake("SpKey", n.FormKey);
        SkyPatcherSwitchesFile.Write(_w.ModDir("SpKey"));
        var dir = Path.Combine(_w.ModDir("SpKey"), "SKSE", "Plugins", "SkyPatcher", "npc");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "key.ini"),
            $"filterByNpcs=HcFaceSpKey.esp|{_target.FormKey.ID:X}:hcNoSuchKey=1:copyVisualStyle=HcFaceSpKey.esp|{_donor.FormKey.ID:X}\r\n");
        _svc = _w.Open();
    }

    public void Dispose() => _w.Dispose();

    [Fact]
    public void AnUnknownKeyLineIsUnresolvedOnEveryNpc()
    {
        foreach (var npc in new[] { _target.FormKey, _other.FormKey })
        {
            var rows = JsonDocument.Parse(AssetTools.AssetStatus(_svc, formids: new[] { FormIdToken.Of(npc) }, format: "json"))
                                   .RootElement.GetProperty("results").EnumerateArray().ToList();
            Assert.Contains(rows, r => string.Equals(r.GetProperty("path").GetString(), FaceGenFixturePath.For(npc, FaceGenSlot.Mesh), StringComparison.OrdinalIgnoreCase));
            Assert.All(rows, r => Assert.Contains("whether it applies to this NPC is UNRESOLVED", r.GetProperty("face_note").GetString()));
        }
    }
}
