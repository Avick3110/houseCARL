using HousecarlCore;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>In-place writes beside reads of their target: a read held through houseCARL's door does not block the
/// commit, and a handle another program holds refuses it with the sentence that names the file.</summary>
[Trait("tier", "integration")]
public sealed class InPlaceHeldReadTests : IDisposable
{
    readonly DryRunGuardWorld _w = new();

    public void Dispose() => _w.Dispose();

    static ushort Damage(ISkyrimModGetter mod) => mod.Weapons.Single().BasicStats!.Damage;

    // IN-PLACE ROW: an in-place write into an active plugin lands while a read holds the plugin open, and the read
    // keeps reading the bytes it opened.
    [Fact]
    public void AnInPlaceWriteLandsWhileAReadHoldsItsTarget()
    {
        var held = LoadOrderResolver.OpenOverlay(_w.UserPath, null);
        try
        {
            Assert.Equal((ushort)20, Damage(held));
            var o = _w.Svc.ApplyEdits(new[] { DryRunGuardWorld.DamageOp(_w.Fid, 61) }, null, null,
                target: DryRunGuardWorld.UserFile, inPlace: true, acknowledge: true);
            Assert.True(o.Success, o.Error);
            Assert.Equal((ushort)20, Damage(held));
        }
        finally { ((IDisposable)held).Dispose(); }
        using var after = SkyrimMod.CreateFromBinaryOverlay(_w.UserPath, SkyrimRelease.SkyrimSE);
        Assert.Equal((ushort)61, Damage(after));
    }

    // SENTENCE, in-place removal lane: a target another program holds is refused with the sentence naming it, and
    // the file is untouched.
    [Fact]
    public void AnInPlaceRemovalOfATargetAnotherProgramHoldsNamesTheFile()
    {
        var before = File.ReadAllBytes(_w.UserPath);
        WritePatchBuilder.RemovalOutcome o;
        using (new FileStream(_w.UserPath, FileMode.Open, FileAccess.Read, FileShare.Read))   // another program's handle
            o = _w.Svc.RemoveRecords(new[] { _w.Fid }, null, target: DryRunGuardWorld.UserFile, inPlace: true, acknowledge: true);

        Assert.False(o.Success);
        Assert.Equal($"'{_w.UserPath}' is open in another program (xEdit, the game or a virus scan, for example), so "
                   + "houseCARL could not replace it; the existing file is untouched. Close the program holding it and rerun the call.",
                     o.Error);
        Assert.Equal(before, File.ReadAllBytes(_w.UserPath));
    }
}
