using System.ComponentModel;
using System.Reflection;
using HousecarlCore;
using HousecarlMcp;
using Xunit;
using U = HousecarlMcpTests.NifUnboundArchiveWorld;
using W = HousecarlMcpTests.NifSourceLaneWorld;

namespace HousecarlMcpTests;

/// <summary>#1549: nif_set's in_place refusals state the chosen copy's own facts (not in the active order as read; inside an
/// archive), never that it is the copy the game loads or the one the path resolves to.</summary>
[Trait("tier", "integration")]
public sealed class NifInPlaceChosenCopyTests : IClassFixture<NifSourceLaneWorld>, IClassFixture<NifUnboundArchiveWorld>, IClassFixture<NifBoundArchiveWorld>
{
    readonly NifSourceLaneWorld _w;
    readonly NifUnboundArchiveWorld _unbound;
    readonly NifBoundArchiveWorld _bound;
    public NifInPlaceChosenCopyTests(NifSourceLaneWorld w, NifUnboundArchiveWorld unbound, NifBoundArchiveWorld bound)
        => (_w, _unbound, _bound) = (w, unbound, bound);

    static NifSetOp[] Flags() => new[] { new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: 0x800000E) };

    // Its own instance: if the refusal regressed, the write would overwrite the unticked mod's file under the other tests.
    [Fact]
    public void InPlaceOnAnUntickedModsLooseCopySaysThatCopyIsOutsideTheActiveOrder()
    {
        using var own = new W();
        var file = Path.Combine(own.Root, "inst", "mods", W.PrefixMod, W.FaceRel);
        var before = File.ReadAllBytes(file);

        var r = own.Svc.NifSet(W.FaceRel, Flags(), W.PrefixMod, null, null, inPlace: true, acknowledge: true);

        Assert.Contains("in-place overwrites only a copy in the active order as this build read it (the winner, or an "
                        + "in-order copy source_provider= names), and the copy named is not in it: read from '" + W.PrefixMod
                        + "', a mod folder that is NOT enabled in MO2", r.Error);
        Assert.DoesNotContain("the copy the game loads", r.Error);
        Assert.False(r.InPlace);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public void InPlaceOnATickedModsUnboundArchiveGivesTheEngineDoesNotLoadReason()
    {
        var r = _unbound.Svc.NifSet(U.Rel, Flags(), U.Mod, null, null, inPlace: true, acknowledge: true);

        Assert.Contains("and the copy named is not in it: read from '", r.Error);
        Assert.Contains("out of a root archive the engine does NOT load (no active plugin binds it)", r.Error);
        Assert.False(r.InPlace);
    }

    [Fact]
    public void InPlaceOnANamedInOrderArchiveLoserNamesTheArchiveNotThePathsResolution()
    {
        var r = _w.Svc.NifSet(W.FaceRel, Flags(), W.BsaOnlyMod, null, null, inPlace: true, acknowledge: false);

        Assert.Contains("in-place needs a LOOSE copy to overwrite, but the copy source_provider= names is Test.bsa (BSA).", r.Error);
        Assert.DoesNotContain("resolves to", r.Error);
        Assert.False(r.InPlace);
    }

    // Unchanged: with no source_provider= the copy is the winner, so the path does resolve to the archive.
    [Fact]
    public void InPlaceOnAnArchiveWonPathSaysThePathResolvesToTheArchive()
    {
        var r = _bound.Svc.NifSet(NifBoundArchiveWorld.Rel, Flags(), null, null, null, inPlace: true, acknowledge: false);

        Assert.Contains("in-place needs a LOOSE copy to overwrite, but '" + NifBoundArchiveWorld.Rel + "' resolves to Bound.bsa (BSA).", r.Error);
        Assert.False(r.InPlace);
    }

    [Fact]
    public void SourceProviderTextSaysInPlaceRefusesOnlyACopyTheActiveOrderDoesNotHold()
    {
        var text = typeof(NifTools).GetMethod(nameof(NifTools.NifSet))!.GetParameters()
            .Single(p => p.Name == "source_provider").GetCustomAttribute<DescriptionAttribute>()!.Description;

        Assert.Contains("a copy the game is not loading is stated on the default lane, and in_place refuses one "
                        + "the active order as read does not hold (an unticked mod, an archive no plugin loads, an "
                        + "enabled mod's folder that would not list), unless the value is "
                        + "already there (see op=).", text);
    }
}
