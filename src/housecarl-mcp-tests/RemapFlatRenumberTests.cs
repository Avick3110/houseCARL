using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace HousecarlMcpTests;

/// <summary><c>RemapEngine.RenumberRecordsInto</c>, the renumbering copy under copy's closure, end to end over files on
/// disk: HcRemapDonor.esp (a weapon at 0xAAA and a FormList at 0xCCC naming it) copied under new keys. Plus the loud
/// refusal of a nested-only record. Each test gets its own temp folder.</summary>
[Trait("tier", "integration")]
public sealed class RemapFlatRenumberTests : IDisposable
{
    static readonly ModKey DonorKey = new("HcRemapDonor", ModType.Plugin);
    static readonly FormKey WaOld = new(DonorKey, 0xAAA);
    static readonly FormKey FlOld = new(DonorKey, 0xCCC);

    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-remap-flat-" + Guid.NewGuid().ToString("N"));
    readonly string _donorPath;

    public RemapFlatRenumberTests()
    {
        Directory.CreateDirectory(_dir);
        _donorPath = Path.Combine(_dir, DonorKey.FileName.String);

        var d = new SkyrimMod(DonorKey, SkyrimRelease.SkyrimSE);
        d.Weapons.Add(new Weapon(WaOld, SkyrimRelease.SkyrimSE) { EditorID = "HcWeapA", BasicStats = new WeaponBasicStats { Damage = 10 } });
        var fl = new FormList(FlOld, SkyrimRelease.SkyrimSE) { EditorID = "HcList" };
        fl.Items.Add(new FormLink<ISkyrimMajorRecordGetter>(WaOld));
        d.FormLists.Add(fl);
        d.ModHeader.Stats.NextFormID = 0xCCD;
        d.BeginWrite.ToPath(_donorPath).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).NoNextFormIDProcessing().Write();
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* temp cleanup best-effort */ } }

    // HAPPY: the copy re-reads with the weapon and list at their new keys and the INTERNAL ref repointed
    [Fact]
    public void TheRenumberedPluginHoldsTheNewKeysAndTheRepointedInternalRef()
    {
        var dict = new Dictionary<FormKey, FormKey> { [WaOld] = new(DonorKey, 0x800), [FlOld] = new(DonorKey, 0x801) };
        var pPrimePath = Path.Combine(_dir, "pprime", DonorKey.FileName.String);
        Directory.CreateDirectory(Path.GetDirectoryName(pPrimePath)!);
        using (var donorOv = SkyrimMod.CreateFromBinaryOverlay(_donorPath, SkyrimRelease.SkyrimSE))
        {
            var pPrime = new SkyrimMod(DonorKey, SkyrimRelease.SkyrimSE);
            var ren = RemapEngine.RenumberRecordsInto(pPrime, donorOv.EnumerateMajorRecords().Where(r => r.FormKey.ModKey == DonorKey), dict, _ => false);
            Assert.True(ren.Success, ren.Error);
            pPrime.ModHeader.Stats.NextFormID = 0x802;
            WriteEngine.WriteInPlace(pPrime, Array.Empty<ISkyrimModGetter>(), pPrimePath, dataDir: null, isFaction: null);
        }

        using var pp = SkyrimMod.CreateFromBinaryOverlay(pPrimePath, SkyrimRelease.SkyrimSE);
        Assert.Equal(new[] { dict[WaOld] }, pp.Weapons.Select(w => w.FormKey).ToArray());
        Assert.Equal(new[] { dict[FlOld] }, pp.FormLists.Select(l => l.FormKey).ToArray());
        Assert.Equal(dict[WaOld], pp.FormLists.First().Items.First().FormKey);
    }

    // NESTED: RenumberRecordsInto refuses LOUD on a nested-only record (a Cell has no flat group)
    [Fact]
    public void ANestedOnlyRecordIsRefused()
    {
        var cellKey = new FormKey(DonorKey, 0xD00);
        var cell = new Cell(cellKey, SkyrimRelease.SkyrimSE) { EditorID = "HcCell" };
        var ren = RemapEngine.RenumberRecordsInto(new SkyrimMod(DonorKey, SkyrimRelease.SkyrimSE),
            new IMajorRecordGetter[] { cell }, new Dictionary<FormKey, FormKey> { [cellKey] = new FormKey(DonorKey, 0x800) }, _ => false);
        Assert.False(ren.Success);
        Assert.Contains("NESTED", ren.Error, StringComparison.OrdinalIgnoreCase);
    }

    // ABSTRACT: a GlobalFloat renumbers and is placed through the abstract-group arm, at the new key only
    [Fact]
    public void AGlobalRenumbersIntoTheAbstractGroup()
    {
        var gOld = new FormKey(DonorKey, 0xBBB);
        var gNew = new FormKey(DonorKey, 0x800);
        var target = new SkyrimMod(DonorKey, SkyrimRelease.SkyrimSE);
        var ren = RemapEngine.RenumberRecordsInto(target,
            new IMajorRecordGetter[] { new GlobalFloat(gOld, SkyrimRelease.SkyrimSE) { EditorID = "HcGlobalF", Data = 2.5f } },
            new Dictionary<FormKey, FormKey> { [gOld] = gNew }, _ => false);
        Assert.True(ren.Success, ren.Error);
        Assert.Equal(1, ren.RecordsRenumbered);
        Assert.True(target.Globals.ContainsKey(gNew));
        Assert.False(target.Globals.ContainsKey(gOld));
        Assert.IsType<GlobalFloat>(target.Globals.First());
    }
}
