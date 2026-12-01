using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using HousecarlCore;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>
/// No write lane holds a plugin open once it returns: after apply, in-place apply, remove and forward, the output
/// and every plugin the call read open exclusively. Stryker
/// row T35 (dev/plans/STRYKER_WRITE_PATH_2026-09-23.md).
/// </summary>
[Trait("tier", "integration")]
public sealed class WritePatchHandleTests : IDisposable
{
    const string TargetName = "HcWpHoldTarget.esp";

    readonly WritePathRig _rig = new();
    readonly SkyrimMod _master;
    readonly string _masterPath, _targetPath;
    readonly FormKey _sword, _ownSword;

    public WritePatchHandleTests()
    {
        _master = new SkyrimMod(ModKey.FromFileName("HcWpHoldMaster.esm"), SkyrimRelease.SkyrimSE);
        var w = _master.Weapons.AddNew();
        w.EditorID = "HcWpHoldSword";
        w.BasicStats = new WeaponBasicStats { Damage = 10, Weight = 1 };
        _sword = w.FormKey;
        _masterPath = _rig.Write(_master);

        var target = new SkyrimMod(ModKey.FromFileName(TargetName), SkyrimRelease.SkyrimSE);
        var own = target.Weapons.AddNew();
        own.EditorID = "HcWpHoldOwnSword";
        own.BasicStats = new WeaponBasicStats { Damage = 3, Weight = 1 };
        _ownSword = own.FormKey;
        _targetPath = _rig.Write(target, "target", _master);
    }

    LoadOrderResolver Order() => _rig.Order(_masterPath, _targetPath);

    static void NoneHeld(params string[] paths)
    {
        foreach (var p in paths) WritePathRig.AssertNotHeld(p);
    }

    [Fact]
    public void ApplyReleasesItsOutput()
    {
        var path = _rig.Out("HcWpHoldApply.esp");
        var o = WritePatchBuilder.Apply(Order(), TestCorpus.Rulebook, new[] { WritePathRig.Set(_sword, "BasicStats.Damage", "42") }, path, extend: false);
        Assert.True(o.Success, o.Error);
        NoneHeld(path, _masterPath);
    }

    [Fact]
    public void InPlaceApplyReleasesItsTarget()
    {
        var o = WritePatchBuilder.ApplyInPlace(Order(), TestCorpus.Rulebook,
            new[] { WritePathRig.Set(_ownSword, "BasicStats.Damage", "42") }, _targetPath, TargetName);
        Assert.True(o.Success, o.Error);
        NoneHeld(_targetPath, _masterPath);
    }

    [Fact]
    public void RemoveReleasesItsOutput()
    {
        var order = Order();
        var path = _rig.Out("HcWpHoldRemove.esp");
        var created = WritePatchBuilder.CreateRecords(order, TestCorpus.Rulebook, new[]
        {
            new WritePatchBuilder.CreateSpec { RecordType = "Keyword", EditorId = "HcWpHoldGone", Edits = Array.Empty<WriteRequest>() },
            new WritePatchBuilder.CreateSpec { RecordType = "Keyword", EditorId = "HcWpHoldKept", Edits = Array.Empty<WriteRequest>() },
        }, path, extend: false);
        Assert.True(created.Success, created.Error);

        var o = WritePatchBuilder.RemoveRecords(order, new[] { created.Created[0].FormKey }, path);
        Assert.True(o.Success, o.Error);
        NoneHeld(path, _masterPath);
    }

    [Fact]
    public void ForwardReleasesItsOutput()
    {
        var path = _rig.Out("HcWpHoldForward.esp");
        var o = WritePatchBuilder.ForwardRecords(Order(),
            new[] { new WritePatchBuilder.ForwardSpec { Target = _sword, FromPlugin = "HcWpHoldMaster.esm" } }, path, extend: false, sourceParam: "source");
        Assert.True(o.Success, o.Error);
        NoneHeld(path, _masterPath);
    }

    public void Dispose() => _rig.Dispose();
}
