using System.Text;
using System.Text.Json;
using HousecarlCore;
using HousecarlMcp;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>A FaceGen head's FaceTint slot 6 is replaced by the tint at the head's own key, so the links reader names that
/// tint as the file the site loads (#1569): nif_inspect's paths, asset_status links= (text, json, file) and the walk read
/// it; a head no NPC in the order draws says so instead of a standing; a mesh not at a key reads as before.</summary>
[Trait("tier", "integration")]
public sealed class FaceTintSlotSixTests : IDisposable
{
    const string Mod = "Faces";
    const string Geom = @"meshes\actors\character\facegendata\facegeom\Faces.esp\";
    const string TintRoot = @"textures\actors\character\facegendata\facetint\";

    // Drawn (NPC 000801), its slot 6 naming another key nothing ships; its own keyed tint ships.
    const string Drawn = Geom + "00000801.nif";
    const string DrawnTint = TintRoot + @"Faces.esp\00000801.dds";
    const string OtherKey = TintRoot + @"Other.esp\00000801.dds";

    // No NPC at 000999: slot 6 names a tint that ships, its keyed tint does not.
    const string Undrawn = Geom + "00000999.nif";
    const string UndrawnTint = TintRoot + @"Faces.esp\00000999.dds";
    const string Shipped = TintRoot + @"Skyrim.esm\0001C193.dds";

    // Drawn (NPC 000802), keyed tint absent.
    const string Bare = Geom + "00000802.nif";
    const string BareTint = TintRoot + @"Faces.esp\00000802.dds";

    // The drawn head's bytes, off any key: a foreign index byte, and a mesh outside facegeom.
    const string Foreign = Geom + "FF000801.nif";
    const string Plain = @"meshes\actors\guard\head.nif";

    // A head whose slot 0 stores the same string as its slot 6.
    const string Twin = Geom + "00000803.nif";

    // Drawn (NPC 000804), its slot 6 a drive-rooted CharGen string with no data folder, which names no Data path.
    const string CharGen = Geom + "00000804.nif";
    const string CharGenString = @"C:\SKSE\Plugins\CharGen\Imperial.dds";
    const string CharGenTint = TintRoot + @"Faces.esp\00000804.dds";

    // Heads no NPC reads: under a folder no plugin is named, and at the race's key.
    const string NotAPlugin = @"meshes\actors\character\facegendata\facegeom\NotAPlugin\00000801.nif";
    static readonly string AtRace = Geom + $"{FaceNpcPlugin.RaceId:X8}.nif";

    // Kin.esp: a template root (000801) and an NPC that takes its traits from it (000802), each with a head and its tint.
    const string Kin = "Kin.esp";
    const string KinGeom = @"meshes\actors\character\facegendata\facegeom\Kin.esp\";
    const string KinRoot = KinGeom + "00000801.nif";
    const string KinRootTint = TintRoot + @"Kin.esp\00000801.dds";
    const string KinTemplated = KinGeom + "00000802.nif";
    const string KinTemplatedTint = TintRoot + @"Kin.esp\00000802.dds";

    // Bad.esp: an NPC at 000801 in a plugin excluded as unreadable, with a head whose keyed tint ships.
    const string Bad = "Bad.esp";
    const string BadHead = @"meshes\actors\character\facegendata\facegeom\Bad.esp\00000801.nif";
    const string BadTint = TintRoot + @"Bad.esp\00000801.dds";

    // Junk.esp: not a plugin at all, so the order cannot open it or list what it holds; a head under it whose tint ships.
    const string Junk = "Junk.esp";
    const string JunkHead = @"meshes\actors\character\facegendata\facegeom\Junk.esp\00000801.nif";
    const string JunkTint = TintRoot + @"Junk.esp\00000801.dds";

    readonly PlaceInstance _p = new();
    readonly LoadOrderService _svc;

    static string[] Slots(string slot6) => new[] { @"textures\actors\character\female\femalehead.dds", "", "", "", "", "", slot6, "", "" };

    public FaceTintSlotSixTests()
    {
        var mod = _p.Mod(Mod);
        FaceNpcPlugin.Write(mod, "Faces.esp", 0x801, 0x802, 0x803, 0x804);
        foreach (var rel in new[] { DrawnTint, Shipped, @"textures\actors\character\female\femalehead.dds" })
            PlaceInstance.Loose(mod, rel, "x"u8.ToArray());
        var drawn = NifSetMeshes.Textured(Slots(@"data\" + OtherKey));
        foreach (var rel in new[] { Drawn, Foreign, Plain, NotAPlugin, AtRace }) PlaceInstance.Loose(mod, rel, drawn);
        PlaceInstance.Loose(mod, Undrawn, NifSetMeshes.Textured(Slots(Shipped)));
        PlaceInstance.Loose(mod, Bare, NifSetMeshes.Textured(Slots(Shipped)));
        var twin = Slots(Shipped);
        twin[0] = Shipped;
        PlaceInstance.Loose(mod, Twin, NifSetMeshes.Textured(twin));
        PlaceInstance.Loose(mod, CharGen, NifSetMeshes.Textured(Slots(CharGenString)));
        WriteKin(mod);
        foreach (var rel in new[] { KinRootTint, KinTemplatedTint }) PlaceInstance.Loose(mod, rel, "x"u8.ToArray());
        foreach (var rel in new[] { KinRoot, KinTemplated }) PlaceInstance.Loose(mod, rel, drawn);
        WriteBad(mod);
        PlaceInstance.Loose(mod, BadTint, "x"u8.ToArray());
        PlaceInstance.Loose(mod, BadHead, drawn);
        PlaceInstance.Loose(mod, Junk, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        PlaceInstance.Loose(mod, JunkTint, "x"u8.ToArray());
        PlaceInstance.Loose(mod, JunkHead, drawn);
        _p.Profile(new[] { "Faces.esp", Kin, Bad, Junk }, new[] { "*Faces.esp", "*" + Kin, "*" + Bad, "*" + Junk }, new[] { "+" + Mod });
        _svc = _p.Open();
    }

    /// <summary>Kin.esp: a plain NPC at 000801 and, at 000802, an NPC with the Traits template flag set to it.</summary>
    static void WriteKin(string dir)
    {
        var key = ModKey.FromFileName(Kin);
        var mod = new SkyrimMod(key, SkyrimRelease.SkyrimSE);
        var race = new Race(new FormKey(key, FaceNpcPlugin.RaceId), SkyrimRelease.SkyrimSE) { EditorID = "HcKinRace", Flags = Race.Flag.FaceGenHead };
        mod.Races.Add(race);
        var root = new Npc(new FormKey(key, 0x801), SkyrimRelease.SkyrimSE) { EditorID = "HcKinRoot" };
        var templated = new Npc(new FormKey(key, 0x802), SkyrimRelease.SkyrimSE) { EditorID = "HcKinTemplated" };
        foreach (var npc in new[] { root, templated }) { npc.Race.SetTo(race); mod.Npcs.Add(npc); }
        templated.Template.SetTo(root);
        templated.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits;
        mod.BeginWrite.ToPath(Path.Combine(dir, Kin)).WithNoLoadOrder().Write();
    }

    /// <summary>Bad.esp: an NPC at 000801 and a package whose overstated PKCU stops Mutagen mid-plugin, so the order
    /// excludes it while its record headers still name the NPC's key.</summary>
    static void WriteBad(string dir)
    {
        var key = ModKey.FromFileName(Bad);
        var mod = new SkyrimMod(key, SkyrimRelease.SkyrimSE);
        mod.Npcs.Add(new Npc(new FormKey(key, 0x801), SkyrimRelease.SkyrimSE) { EditorID = "HcBadNpc" });
        mod.Packages.AddNew().EditorID = "HcBadPackage";
        var path = Path.Combine(dir, Bad);
        mod.BeginWrite.ToPath(path).WithNoLoadOrder().Write();
        ExcludedPluginTouchTests.OverstatePkcuLength(path);
    }

    public void Dispose() => _p.Dispose();

    static string Win => $"WINS: \"{Mod}\" (loose)";

    static string NotLoaded(string dataPath) => "data path: " + dataPath + "  " + AssetWire.FaceTintNotLoaded + "\n";

    string Paths(string mesh) => NifTools.NifInspect(_svc, new[] { mesh }, sections: "paths");

    // ---- the door ----

    [Fact]
    public void TheLinksReaderGivesAHeadsSlotSixItsKeyedTint()
    {
        var bytes = File.ReadAllBytes(Path.Combine(_p.Mods, Mod, Drawn));

        var head = NifLinks.Read(bytes, Drawn.Replace('\\', '/')).Links!;
        var site = head.Single(l => l.Where.EndsWith("texture slot 6"));
        Assert.Equal(new FaceGenHeadKey("Faces.esp", 0x801, DrawnTint), site.Face);
        Assert.Equal(DrawnTint, site.Loads);
        Assert.Equal(OtherKey, site.DataPath);
        Assert.All(head.Where(l => l != site), l => Assert.Null(l.Face));
        // The key is matched ignoring case, the .NIF extension included.
        Assert.Equal(0x801u, NifLinks.Read(bytes, Drawn.ToUpperInvariant()).Links!.Single(l => l.Where.EndsWith("texture slot 6")).Face?.Local);

        foreach (var off in new string?[] { null, Plain, Foreign, Geom + "head.nif", Geom + @"sub\00000801.nif", Geom + "00000801.bak" })
            Assert.All(NifLinks.Read(bytes, off).Links!, l => Assert.Null(l.Face));
    }

    [Fact]
    public void OnlyAFaceTintShapesSlotSixCarriesTheKey()
    {
        var faceTint = NifLinks.Read(NifInspectFixtures.BuildSlotShape("FaceTint", ""), Drawn).Links!;
        Assert.Equal(new[] { "SlotShape' texture slot 6" }, faceTint.Where(l => l.Face is not null).Select(l => l.Where[(l.Where.IndexOf('\'') + 1)..]));

        Assert.All(NifLinks.Read(NifInspectFixtures.BuildSlotShape("Default", ""), Drawn).Links!, l => Assert.Null(l.Face));
    }

    [Fact]
    public void AHeadsSlotSixIsItsOwnFileWhereAnotherSlotStoresTheSameString()
    {
        var links = NifLinks.FirstSites(NifLinks.Read(File.ReadAllBytes(Path.Combine(_p.Mods, Mod, Twin)), Twin).Links!);

        Assert.Contains(links, l => l.Where.EndsWith("texture slot 0") && l.Face is null && l.Loads == Shipped);
        Assert.Contains(links, l => l.Where.EndsWith("texture slot 6") && l.Loads == TintRoot + @"Faces.esp\00000803.dds");
    }

    // ---- nif_inspect paths ----

    [Fact]
    public void PathsNamesTheKeyedTintAHeadLoadsWhereItsStringIsAbsent()
    {
        var text = Paths(Drawn);

        Assert.Contains(NotLoaded(OtherKey) + "      face tint: " + DrawnTint + "  " + Win + "\n", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ABSENT", text, StringComparison.Ordinal);
        // The service's own paths read, which the tool's batch does not go through, asks the drawn answer too.
        var site = _svc.NifInspect(new[] { Drawn }, null, links: true).Results[0].Links!.Single(l => l.Link.Face is not null);
        Assert.Equal(new HeadDraw(true, null), site.Head);
    }

    [Fact]
    public void PathsSaysNoNpcDrawsAHeadAtAKeyNoNpcHolds()
    {
        var text = Paths(Undrawn);

        Assert.Contains(NotLoaded(Shipped) + "      face tint: " + UndrawnTint + "  no NPC in this order draws this head\n", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Win, text.Split("texture slot 6")[1], StringComparison.Ordinal);
    }

    /// <summary>The inert rule's other two cases: a folder that is no plugin in the order, and a key whose record is no NPC
    /// (the race FaceNpcPlugin defines).</summary>
    [Fact]
    public void PathsSaysNoNpcDrawsAHeadUnderNoPluginOrAtANonNpcKey()
    {
        foreach (var head in new[] { NotAPlugin, AtRace })
            Assert.Contains("  no NPC in this order draws this head\n", Paths(head), StringComparison.Ordinal);
    }

    /// <summary>The engine draws a Traits-templated NPC with its template root's head, so no NPC draws the head at the
    /// templated NPC's key, and the root's head is drawn.</summary>
    [Fact]
    public void PathsSaysNoNpcDrawsAHeadAtATemplatedNpcsKey()
    {
        var text = AssetTools.AssetStatus(_svc, new[] { KinTemplated, KinRoot }, links: true);

        Assert.Contains("      face tint: " + KinTemplatedTint + "  no NPC in this order draws this head\n", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("      face tint: " + KinRootTint + "  " + Win + "\n", text, StringComparison.OrdinalIgnoreCase);
        var rows = JsonDocument.Parse(AssetTools.AssetStatus(_svc, new[] { KinTemplated, KinRoot }, links: true, format: "json")).RootElement
            .GetProperty("results").EnumerateArray()
            .Select(r => r.GetProperty("links").EnumerateArray().Single(l => l.TryGetProperty("face_tint", out _)).GetProperty("face_tint").GetProperty("drawn").GetBoolean());
        Assert.Equal(new[] { false, true }, rows);
    }

    /// <summary>A plugin excluded as unreadable may hold the NPC at the key, so the head keeps its tint's standing and
    /// says the drawn answer was not read, naming the plugin.</summary>
    [Fact]
    public void AHeadWhoseNpcsPluginWasExcludedKeepsItsStandingAndNamesThePlugin()
    {
        var text = Paths(BadHead);

        Assert.Contains("      face tint: " + BadTint + "  " + Win + " (whether an NPC in this order draws this head was not read — "
                        + Bad + " defines or overrides this FormID and was excluded as unreadable)\n", text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A head's own plugin that could not be opened lists nothing it holds, so the head keeps its tint's standing
    /// and says the drawn answer was not read, naming the plugin.</summary>
    [Fact]
    public void AHeadWhosePluginCouldNotBeOpenedKeepsItsStandingAndNamesThePlugin()
    {
        var text = Paths(JunkHead);

        Assert.Contains("      face tint: " + JunkTint + "  " + Win + " (whether an NPC in this order draws this head was not read — "
                        + Junk + " was excluded as unreadable, so whether it defines this FormID was not read)\n", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PathsSaysAHeadsSlotSixNamingNoDataPathIsNotLoaded()
    {
        var text = Paths(CharGen);
        var site = text[text.IndexOf("texture slot 6", StringComparison.Ordinal)..];

        Assert.StartsWith("texture slot 6 (TintMask): `" + CharGenString + "`\n      data path: none — ", site, StringComparison.Ordinal);
        Assert.Contains("  " + AssetWire.FaceTintNotLoaded + "\n      face tint: " + CharGenTint + "  ABSENT\n", site, StringComparison.OrdinalIgnoreCase);
        var json = JsonDocument.Parse(AssetTools.AssetStatus(_svc, new[] { CharGen }, links: true, format: "json")).RootElement;
        var link = json.GetProperty("results")[0].GetProperty("links").EnumerateArray().Single(l => l.GetProperty("where").GetString()!.EndsWith("texture slot 6"));
        Assert.False(link.GetProperty("loaded").GetBoolean());
        Assert.True(link.TryGetProperty("error", out _));
    }

    [Fact]
    public void PathsSaysAbsentForADrawnHeadsMissingKeyedTint()
        => Assert.Contains("      face tint: " + BareTint + "  ABSENT\n", Paths(Bare), StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void PathsReadsTheKeyedTintByFormidsUnderAndOnDiskInAModFolder()
    {
        var line = "      face tint: " + DrawnTint + "  " + Win + "\n";
        Assert.Contains(line, NifTools.NifInspect(_svc, null, formids: new[] { "000801:Faces.esp" }, sections: "paths"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(line, NifTools.NifInspect(_svc, null, under: new[] { Geom.TrimEnd('\\') }, sections: "paths"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(line, NifTools.NifInspect(_svc, new[] { Path.Combine(_p.Mods, Mod, Drawn) }, sections: "paths"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AMeshOffAKeyPrintsItsSlotSixAsBefore()
    {
        foreach (var mesh in new[] { Plain, Foreign })
        {
            var text = Paths(mesh);
            Assert.Contains("data path: " + OtherKey + "  ABSENT\n", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("face tint:", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheShapesSectionKeepsTheSlotLabelAndTheStoredString()
        => Assert.Contains(@"tex[6] (TintMask): data\" + OtherKey, NifTools.NifInspect(_svc, new[] { Drawn }, sections: "shapes"), StringComparison.OrdinalIgnoreCase);

    // ---- asset_status links= ----

    [Fact]
    public void LinksPrintsTheSameLines()
    {
        var text = AssetTools.AssetStatus(_svc, new[] { Drawn, Undrawn }, links: true);

        Assert.Contains(NotLoaded(OtherKey) + "      face tint: " + DrawnTint + "  " + Win + "\n", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("      face tint: " + UndrawnTint + "  no NPC in this order draws this head\n", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LinksJsonAndItsFileCarryTheKeyedTintAndItsStanding()
    {
        var inline = JsonDocument.Parse(AssetTools.AssetStatus(_svc, new[] { Drawn, Undrawn }, links: true, format: "json")).RootElement;
        var rows = inline.GetProperty("results").EnumerateArray().ToList();
        AssertFaceTints(rows[0], rows[1]);

        var file = Path.Combine(_p.Root, "links-" + Guid.NewGuid().ToString("N") + ".jsonl");
        AssetTools.AssetStatus(_svc, new[] { Drawn, Undrawn }, links: true, to_file: file);
        var lines = File.ReadAllLines(file).Skip(1).Select(l => JsonDocument.Parse(l).RootElement).ToList();
        AssertFaceTints(lines[0], lines[1]);
    }

    static void AssertFaceTints(JsonElement drawnRow, JsonElement undrawnRow)
    {
        static JsonElement Site(JsonElement row) => row.GetProperty("links").EnumerateArray().Single(l => l.GetProperty("where").GetString()!.EndsWith("texture slot 6"));

        var d = Site(drawnRow);
        Assert.Equal(OtherKey, d.GetProperty("data_path").GetString(), ignoreCase: true);
        Assert.False(d.GetProperty("loaded").GetBoolean());
        Assert.False(d.TryGetProperty("exists", out _));
        var dt = d.GetProperty("face_tint");
        Assert.Equal(DrawnTint, dt.GetProperty("data_path").GetString(), ignoreCase: true);
        Assert.True(dt.GetProperty("drawn").GetBoolean());
        Assert.True(dt.GetProperty("exists").GetBoolean());
        Assert.Contains(Mod, dt.GetProperty("winner").ToString());

        var u = Site(undrawnRow).GetProperty("face_tint");
        Assert.Equal(UndrawnTint, u.GetProperty("data_path").GetString(), ignoreCase: true);
        Assert.False(u.GetProperty("drawn").GetBoolean());
        Assert.False(u.GetProperty("exists").GetBoolean());
    }

    // ---- the walk ----

    [Fact]
    public void AWalkFromAHeadReachesItsKeyedTintNotTheString()
    {
        var nodes = _svc.AssetWalk(new[] { Undrawn }, Array.Empty<FormKey>(), null, null).Nodes.Select(n => n.Path).ToList();

        Assert.Contains(UndrawnTint, nodes, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(Shipped, nodes, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A walk from a head no NPC draws notes it on the keyed tint's node, in text and json; a walk from a drawn
    /// head gives its tint no note.</summary>
    [Fact]
    public void AWalkFromAHeadNoNpcDrawsNotesItOnTheTintsNode()
    {
        var nodes = _svc.AssetWalk(new[] { Undrawn, Drawn }, Array.Empty<FormKey>(), null, null).Nodes;
        Assert.Equal(AssetWire.NoNpcDraws, nodes.Single(n => string.Equals(n.Path, UndrawnTint, StringComparison.OrdinalIgnoreCase)).Note);
        Assert.Null(nodes.Single(n => string.Equals(n.Path, DrawnTint, StringComparison.OrdinalIgnoreCase)).Note);

        var text = AssetTools.AssetStatus(_svc, new[] { Undrawn }, walk: Walks.On);
        var tintBlock = text[text.IndexOf("\n" + UndrawnTint + "\n", StringComparison.OrdinalIgnoreCase)..];
        Assert.Contains("  note: " + AssetWire.NoNpcDraws, tintBlock, StringComparison.Ordinal);
        var json = JsonDocument.Parse(AssetTools.AssetStatus(_svc, new[] { Undrawn }, walk: Walks.On, format: "json")).RootElement;
        Assert.Contains(AssetWire.NoNpcDraws, json.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AWalkFromAnNpcListsItsKeyedTintOnce()
    {
        var nodes = _svc.AssetWalk(Array.Empty<string>(), new[] { FormKey.Factory("000801:Faces.esp") }, null, null).Nodes;

        // The walk admits a path once, so "once" is: the tint's row is the face door's keyed one, and the head's slot 6,
        // which loads that same tint, adds no row of its own for the string.
        Assert.True(nodes.Single(n => string.Equals(n.Path, DrawnTint, StringComparison.OrdinalIgnoreCase)).Keyed);
        Assert.DoesNotContain(nodes, n => string.Equals(n.Path, OtherKey, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(nodes, n => string.Equals(n.Path, Drawn, StringComparison.OrdinalIgnoreCase));
    }

    // ---- one read of a plugin's NPCs per call ----

    /// <summary>Faces.esp holds four NPCs with heads; every head reader asks about them all with one walk of its NPCs,
    /// a head met twice included.</summary>
    [Fact]
    public void ACallOverManyHeadsUnderOnePluginWalksItsNpcsOnce()
    {
        int NpcWalks(Action call)
        {
            var before = _svc.Counters.GroupReads.GetValueOrDefault(("Faces.esp", "Npcs"));
            call();
            return _svc.Counters.GroupReads.GetValueOrDefault(("Faces.esp", "Npcs")) - before;
        }
        var heads = new[] { Drawn, Bare, Twin, CharGen, Drawn };

        Assert.Equal(1, NpcWalks(() => NifTools.NifInspect(_svc, null, under: new[] { Geom.TrimEnd('\\') }, sections: "paths")));
        Assert.Equal(1, NpcWalks(() => NifTools.NifInspect(_svc, null, under: new[] { Geom.TrimEnd('\\') }, sections: "paths", counts_only: true)));
        Assert.Equal(1, NpcWalks(() => AssetTools.AssetStatus(_svc, heads, links: true)));
        Assert.Equal(1, NpcWalks(() => _svc.NifInspect(heads, null, links: true)));
        Assert.Equal(1, NpcWalks(() => _svc.AssetWalk(heads, Array.Empty<FormKey>(), null, null)));
    }

    // ---- an order whose records could not be read ----

    [Fact]
    public void AHeadWhoseOrderCouldNotBeReadKeepsItsStandingAndSaysWhy()
    {
        var head = new AssetLayers.HeadDraws(() => throw new InvalidOperationException("no plugins")).Of(new FaceGenHeadKey("Faces.esp", 0x801, DrawnTint));
        Assert.Equal(new HeadDraw(null, "no plugins"), head);

        var link = NifLinks.Read(File.ReadAllBytes(Path.Combine(_p.Mods, Mod, Drawn)), Drawn).Links!.Single(l => l.Face is not null);
        var sb = new StringBuilder();
        AssetWire.AppendLink(sb, new ResolvedNifLink(link, _svc.AssetStatus(new[] { DrawnTint }).Results[0].Hit, head), slotName: false);
        Assert.Contains("face tint: " + DrawnTint + "  " + Win + " (whether an NPC in this order draws this head was not read — no plugins)\n", sb.ToString(), StringComparison.OrdinalIgnoreCase);

        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            JsonWire.WriteNifLinks(w, new AssetPathResult(Drawn, null, null) { Links = new[] { new ResolvedNifLink(link, null, head) } });
            w.WriteEndObject();
        }
        var tint = JsonDocument.Parse(ms.ToArray()).RootElement.GetProperty("links")[0].GetProperty("face_tint");
        Assert.Equal(JsonValueKind.Null, tint.GetProperty("drawn").ValueKind);
        Assert.Equal("no plugins", tint.GetProperty("drawn_error").GetString());
    }

    /// <summary>The drawn answer is read only at a head site, so links= and paths answer a mesh off any key on an order
    /// whose records cannot be read (no plugin is active).</summary>
    [Fact]
    public void ACallThatMeetsNoHeadReadsNoRecord()
    {
        using var p = new PlaceInstance();
        var mod = p.Mod(Mod);
        PlaceInstance.Loose(mod, Plain, NifSetMeshes.Textured(Slots(Shipped)));
        PlaceInstance.Loose(mod, Shipped, "x"u8.ToArray());
        p.Profile(Array.Empty<string>(), Array.Empty<string>(), new[] { "+" + Mod });
        using var svc = p.Open();

        var line = "data path: " + Shipped + "  " + Win + "\n";
        Assert.Contains(line, AssetTools.AssetStatus(svc, new[] { Plain }, links: true), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(line, NifTools.NifInspect(svc, new[] { Plain }, sections: "paths"), StringComparison.OrdinalIgnoreCase);
    }
}
