using System.ComponentModel;
using System.Reflection;
using HousecarlCore;
using HousecarlMcp;
using Xunit;
using U = HousecarlMcpTests.NifUnboundArchiveWorld;
using W = HousecarlMcpTests.NifSourceLaneWorld;

namespace HousecarlMcpTests;

/// <summary>A ticked mod whose only copy of <see cref="Rel"/> is inside the archive its active plugin binds, so the path
/// resolves to that archive.</summary>
public sealed class NifBoundArchiveWorld : IDisposable
{
    public const string Mod = "Bound Archive";
    public const string Rel = @"meshes\hcprobe\bound.nif";

    public string Root { get; }
    public LoadOrderService Svc { get; }

    public NifBoundArchiveWorld()
    {
        Root = Path.Combine(Path.GetTempPath(), "hc-nif-bound-" + Guid.NewGuid().ToString("N"));
        var inst = Path.Combine(Root, "inst");
        var (mods, prof) = NifSourceLaneInstance.Make(inst);
        var dir = Path.Combine(mods, Mod);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Bound.esp"), "x");
        File.WriteAllBytes(Path.Combine(dir, "Bound.bsa"), NifSourceLaneInstance.Archive(Rel, NifInspectFixtures.BuildSyntheticSe()));
        NifSourceLaneInstance.Profile(prof, new[] { "Bound.esp" }, new[] { "*Bound.esp" }, new[] { "+" + Mod });
        Svc = LoadOrderService.WithInstance(inst, 0, new UserConfigStore(Path.Combine(Root, "u.json")));
    }

    public void Dispose()
    {
        Svc.Dispose();
        try { Directory.Delete(Root, true); } catch { /* temp cleanup best-effort */ }
    }
}

/// <summary>#1549: nif_set's in_place refusals state the chosen copy's own facts (outside the active order; inside an
/// archive), never that it is the copy the game loads or the one the path resolves to.</summary>
[Trait("tier", "integration")]
public sealed class NifInPlaceChosenCopyTests : IClassFixture<NifSourceLaneWorld>, IClassFixture<NifBoundArchiveWorld>
{
    readonly NifSourceLaneWorld _w;
    readonly NifBoundArchiveWorld _bound;
    public NifInPlaceChosenCopyTests(NifSourceLaneWorld w, NifBoundArchiveWorld bound) => (_w, _bound) = (w, bound);

    static NifSetOp[] Flags() => new[] { new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: 0x800000E) };

    // Its own instance: if the refusal regressed, the write would overwrite the unticked mod's file under the other tests.
    [Fact]
    public void InPlaceOnAnUntickedModsLooseCopySaysThatCopyIsOutsideTheActiveOrder()
    {
        using var own = new W();
        var file = Path.Combine(own.Root, "inst", "mods", W.PrefixMod, W.FaceRel);
        var before = File.ReadAllBytes(file);

        var r = own.Svc.NifSet(W.FaceRel, Flags(), W.PrefixMod, null, null, inPlace: true, acknowledge: true);

        Assert.Contains("in-place overwrites only a copy in the active order (the winner, or an in-order copy "
                        + "source_provider= names), and the copy named is outside it: read from '" + W.PrefixMod
                        + "', a mod folder that is NOT enabled in MO2", r.Error);
        Assert.DoesNotContain("the copy the game loads", r.Error);
        Assert.False(r.InPlace);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public void InPlaceOnATickedModsUnboundArchiveGivesTheEngineDoesNotLoadReason()
    {
        using var own = new U();

        var r = own.Svc.NifSet(U.Rel, Flags(), U.Mod, null, null, inPlace: true, acknowledge: true);

        Assert.Contains("and the copy named is outside it: read from '", r.Error);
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
    public void SourceProviderTextSaysInPlaceRefusesOnlyACopyFromOutsideTheActiveOrder()
    {
        var text = typeof(NifTools).GetMethod(nameof(NifTools.NifSet))!.GetParameters()
            .Single(p => p.Name == "source_provider").GetCustomAttribute<DescriptionAttribute>()!.Description;

        Assert.Contains("a copy the game is not loading is stated on the default lane, and in_place refuses one from "
                        + "outside the active order (an unticked mod, an archive no plugin loads), unless the value is "
                        + "already there (see op=).", text);
    }
}
