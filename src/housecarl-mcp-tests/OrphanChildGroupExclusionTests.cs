using System.Text;
using System.Text.Json;
using HousecarlCore;
using HousecarlMcp;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>#1520: a child group whose parent WRLD or CELL record the plugin does not carry. Mutagen 0.54.4 throws
/// reading it, so the plugin is excluded whole; the sentence quotes Mutagen and does not say the file holds a bad record.</summary>
[Trait("tier", "integration")]
public sealed class OrphanChildGroupExclusionTests : IDisposable
{
    const string CleanName = "HcOrphanClean.esp";
    const uint Tamriel = 0x3C, PersistentCell = 0xD74, ExteriorCell = 0x9732;

    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-orphan-group-" + Guid.NewGuid().ToString("N"));

    public OrphanChildGroupExclusionTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* temp cleanup best-effort */ } }

    static byte[] Cat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    static byte[] Sub(string type, byte[] data) =>
        Cat(Encoding.ASCII.GetBytes(type), BitConverter.GetBytes((ushort)data.Length), data);

    static byte[] Rec(string type, uint fid, byte[] data, uint flags = 0) =>
        Cat(Encoding.ASCII.GetBytes(type), BitConverter.GetBytes((uint)data.Length), BitConverter.GetBytes(flags),
            BitConverter.GetBytes(fid), new byte[4], BitConverter.GetBytes((ushort)44), new byte[2], data);

    static byte[] Grp(uint label, int type, byte[] content) =>
        Cat(Encoding.ASCII.GetBytes("GRUP"), BitConverter.GetBytes((uint)(24 + content.Length)), BitConverter.GetBytes(label),
            BitConverter.GetBytes(type), new byte[8], content);

    static byte[] Header() => Rec("TES4", 0, Cat(
        Sub("HEDR", Cat(BitConverter.GetBytes(1.71f), BitConverter.GetBytes(3u), BitConverter.GetBytes(0x800u))),
        Sub("CNAM", Encoding.ASCII.GetBytes("hc\0")), Sub("MAST", Encoding.ASCII.GetBytes("Skyrim.esm\0")), Sub("DATA", new byte[8])));

    static byte[] Wrld() => Rec("WRLD", Tamriel, Cat(Sub("EDID", Encoding.ASCII.GetBytes("Tamriel\0")), Sub("DATA", new byte[1])));
    static byte[] Refr(uint fid) => Rec("REFR", fid, Cat(Sub("NAME", BitConverter.GetBytes(7u)), Sub("DATA", new byte[24])));
    static byte[] CellChildren(uint cell, int type, byte[] refs) => Grp(cell, 6, Grp(cell, type, refs));

    static byte[] PersistentCellWithRef() => Cat(Rec("CELL", PersistentCell, Sub("DATA", new byte[] { 2, 0 }), 0x400), CellChildren(PersistentCell, 8, Refr(0x01000800)));

    /// <summary>The World Children group for Tamriel with no WRLD record before it (the diagnosis's S9).</summary>
    static byte[] OrphanWorldChildren() => Grp(Tamriel, 1, PersistentCellWithRef());

    /// <summary>A WRLD and its children, one exterior sub-block holding a Cell Children group with no CELL record (S3).</summary>
    static byte[] OrphanExteriorCellChildren() => Cat(Wrld(), Grp(Tamriel, 1, Cat(PersistentCellWithRef(),
        Grp(0, 4, Grp(0, 5, CellChildren(ExteriorCell, 9, Refr(0x01000801)))))));

    string WritePlugin(string name, byte[] wrldTopGroupBody)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, Cat(Header(), Grp(BitConverter.ToUInt32(Encoding.ASCII.GetBytes("WRLD")), 0, wrldTopGroupBody)));
        return path;
    }

    (string Path, FormKey Keyword) WriteClean()
    {
        var path = Path.Combine(_dir, CleanName);
        var mod = new SkyrimMod(ModKey.FromNameAndExtension(CleanName), SkyrimRelease.SkyrimSE);
        var kw = mod.Keywords.AddNew(); kw.EditorID = "HcOrphanKeyword";
        mod.BeginWrite.ToPath(path).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        return (path, kw.FormKey);
    }

    static FormKey Key(uint id, string plugin) => new(ModKey.FromNameAndExtension(plugin), id);

    void AssertExcludedWholeWithoutBlamingARecord(string name, byte[] body, string mutagenSays, int readBefore, FormKey orphanRef)
    {
        var path = WritePlugin(name, body);
        var (cleanPath, keyword) = WriteClean();

        using var resolver = LoadOrderResolver.Build(new[] { cleanPath, path });

        var reason = Assert.Contains(name, resolver.ExcludedPlugins);
        Assert.False(resolver.IsUnopenable(name));
        Assert.DoesNotContain("contains a record Mutagen cannot parse", reason);
        Assert.StartsWith("Mutagen could not read it through, so the whole plugin is excluded from this session", reason);
        Assert.Contains($"Mutagen read {readBefore} record(s) before it stopped: ", reason);
        Assert.Contains(mutagenSays, reason);
        Assert.EndsWith(". If xEdit's Check for Errors finds nothing in it, report it to houseCARL with the plugin; " +
                        "otherwise fix or remove the plugin upstream to restore access to it.", reason);
        Assert.Equal(CleanName, resolver.ResolveWinner(keyword)?.WinnerPlugin);

        // Unchanged: the record headers still mark what it touches, the orphaned reference included.
        var view = resolver.Capture();
        Assert.Equal(new[] { name }, view.ExcludedTouchers(Key(PersistentCell, "Skyrim.esm")));
        Assert.Equal(new[] { name }, view.ExcludedTouchers(orphanRef));
        Assert.Null(resolver.ResolveWinner(orphanRef));
    }

    [Fact]
    public void AnOrphanWorldChildrenGroupExcludesThePluginWholeAndQuotesMutagen() =>
        AssertExcludedWholeWithoutBlamingARecord("HcOrphanWorld.esp", OrphanWorldChildren(),
            "00003C:Skyrim.esm<Worldspace>: Specified argument was out of the range of valid values. System.ArgumentOutOfRangeException",
            0, Key(0x800, "HcOrphanWorld.esp"));

    [Fact]
    public void AnOrphanExteriorCellChildrenGroupExcludesThePluginWholeAndQuotesMutagen() =>
        AssertExcludedWholeWithoutBlamingARecord("HcOrphanCell.esp", OrphanExteriorCellChildren(),
            "Unexpected GRUP", 3, Key(0x801, "HcOrphanCell.esp"));

    /// <summary>The known limit (S1): an orphan persistent Cell Children group under a WRLD the plugin carries raises
    /// nothing, and its reference is not indexed.</summary>
    [Fact]
    public void AnOrphanPersistentCellChildrenGroupUnderItsOwnWorldIsReadButItsReferenceIsNotIndexed()
    {
        const string name = "HcOrphanPersistent.esp";
        var path = WritePlugin(name, Cat(Wrld(), Grp(Tamriel, 1, CellChildren(PersistentCell, 8, Refr(0x01000800)))));

        using var resolver = LoadOrderResolver.Build(new[] { path });

        Assert.DoesNotContain(name, resolver.ExcludedPlugins.Keys);
        Assert.Equal(name, resolver.ResolveWinner(Key(Tamriel, "Skyrim.esm"))?.WinnerPlugin);
        Assert.Null(resolver.ResolveWinner(Key(0x800, name)));
    }

    /// <summary>Unchanged: in-place apply on an active plugin excluded for an orphan group is refused as an excluded target, and the file is untouched.</summary>
    [Fact]
    public void InPlaceOnAnOrphanWorldChildrenGroupIsStillRefused()
    {
        const string name = "HcOrphanInPlace.esp";
        var game = Path.Combine(_dir, "game", "Data");
        var inst = Path.Combine(_dir, "inst");
        var modDir = Path.Combine(inst, "mods", "OrphanMod");
        var prof = Path.Combine(inst, "profiles", "Default");
        foreach (var d in new[] { game, modDir, prof }) Directory.CreateDirectory(d);
        new SkyrimMod(new ModKey("Skyrim", ModType.Master), SkyrimRelease.SkyrimSE).BeginWrite
            .ToPath(Path.Combine(game, "Skyrim.esm")).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        var path = Path.Combine(modDir, name);
        File.Move(WritePlugin(name, OrphanWorldChildren()), path);
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"),
            "[General]\r\ngameName=Skyrim Special Edition\r\nselected_profile=@ByteArray(Default)\r\ngamePath=@ByteArray("
            + Path.Combine(_dir, "game").Replace(@"\", @"\\") + ")\r\n");
        File.WriteAllText(Path.Combine(prof, "loadorder.txt"), "# header\r\nSkyrim.esm\r\n" + name + "\r\n");
        File.WriteAllText(Path.Combine(prof, "plugins.txt"), "*" + name + "\r\n");
        File.WriteAllText(Path.Combine(prof, "modlist.txt"), "# header\r\n+OrphanMod\r\n");
        var before = File.ReadAllBytes(path);

        string refusal;
        using (var svc = LoadOrderService.WithInstance(inst, 0, new UserConfigStore(Path.Combine(_dir, "user.json"))))
            refusal = ApplyTools.Apply(svc, in_place: name, acknowledge: true, ops: JsonDocument.Parse(
                "[{\"formid\":\"" + FormIdToken.Of(Key(0x800, name)) + "\",\"field_path\":\"EditorID\",\"op\":\"Set\",\"value\":\"HcOrphanRenamed\"}]").RootElement);

        Assert.Contains($"cannot edit '{name}' in place: it was EXCLUDED from this session (Mutagen could not read it through", refusal);
        Assert.Contains("The file is UNTOUCHED.", refusal);
        Assert.Equal(before, File.ReadAllBytes(path));
    }
}
