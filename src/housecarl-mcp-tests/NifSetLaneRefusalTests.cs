using HousecarlMcp;
using Xunit;
using S = HousecarlMcpTests.NifSourceSoleWorld;

namespace HousecarlMcpTests;

/// <summary>nif_set's refusal of in_place= beside into= (#1500): it states each lane as the tool does, names which to
/// drop, and writes nothing. And every refusal's header names the mesh and the profile (#1544).</summary>
[Trait("tier", "integration")]
public sealed class NifSetLaneRefusalTests
{
    static string[] Folders(string mods) => Directory.EnumerateDirectories(mods).Select(Path.GetFileName).Order().ToArray()!;

    [Fact]
    public void InPlaceBesideIntoStatesBothLanesAndWhichToDrop()
    {
        using var own = new NifSourceSoleWorld();
        var mods = Path.Combine(own.Root, "inst", "mods");
        var before = Folders(mods);

        var r = NifTools.NifSet(own.Svc, paths: new[] { S.SoleRel }, op: "set_flags", target: "GuardShape",
                                flags: "0x800000E", into: "houseCARL_NifEdit", in_place: true, acknowledge: true);

        Assert.Contains("in_place overwrites the chosen loose copy (the winner, or the copy source_provider= names) where it sits", r);
        Assert.Contains("into= writes into an existing houseCARL folder", r);
        Assert.Contains("Drop into= to edit in place, or drop in_place to write into that folder.", r);
        Assert.DoesNotContain("NEW houseCARL folder", r);
        Assert.Equal(before, Folders(mods));
    }

    // #1544: a refusal raised before the instance is read, on a fresh service, names the mesh and the profile.
    [Fact]
    public void ARefusalBeforeTheBuildNamesTheMeshAndTheProfile()
    {
        using var own = new NifSourceSoleWorld();

        var r = NifTools.NifSet(own.Svc, paths: new[] { S.SoleRel }, op: "set_flags", target: "GuardShape",
                                flags: "0x800000E", into: "houseCARL_NifEdit", in_place: true);

        Assert.StartsWith($"nif set — {S.SoleRel}  (profile 'Default')", r);
    }

    // #1544: the service's other refusals before the build carry the profile too.
    [Fact]
    public void AnEmptyPathOrNoOpRefusalCarriesTheProfile()
    {
        using var own = new NifSourceSoleWorld();

        var noPath = own.Svc.NifSet("", new[] { new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: 0x800000E) },
                                    null, null, null, inPlace: false, acknowledge: false);
        var noOp = own.Svc.NifSet(S.SoleRel, Array.Empty<NifSetOp>(), null, null, null, inPlace: false, acknowledge: false);

        Assert.Equal("Default", noPath.ProfileName);
        Assert.Equal("Default", noOp.ProfileName);
        Assert.Equal(S.SoleRel, noOp.RelPath);
    }

    // #1544: a path the build rejects names itself and the profile.
    [Fact]
    public void AnInvalidPathRefusalNamesThePathAndTheProfile()
    {
        using var own = new NifSourceSoleWorld();

        var r = NifTools.NifSet(own.Svc, paths: new[] { "meshes/../x.nif" }, op: "set_flags", target: "GuardShape", flags: "0x800000E");

        Assert.Contains("invalid path", r);
        Assert.StartsWith("nif set — meshes/../x.nif  (profile 'Default')", r);
    }

    // #1544: a refusal after the build names the mesh too.
    [Fact]
    public void ARefusalAfterTheBuildNamesTheMesh()
    {
        using var own = new NifSourceLaneWorld();

        var r = NifTools.NifSet(own.Svc, paths: new[] { NifSourceLaneWorld.FaceRel }, op: "set_flags", target: "GuardShape",
                                flags: "0x800000E", source_provider: "NoSuchMod");

        Assert.Contains("'NoSuchMod' does not supply", r);
        Assert.StartsWith($"nif set — {NifSourceLaneWorld.FaceRel}  (profile 'Default')", r);
    }

    // #1544: the in-place consent prompt's header names the mesh and the profile too.
    [Fact]
    public void TheConsentPromptNamesTheMesh()
    {
        using var own = new NifSourceLaneWorld();

        var r = own.Svc.NifSet(NifSourceLaneWorld.FaceRel, new[] { new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: 0x800000E) },
                               null, null, null, inPlace: true, acknowledge: false);

        Assert.Equal(NifSetState.Consent, r.State);
        Assert.Equal(NifSourceLaneWorld.FaceRel, r.RelPath);
        Assert.Equal("Default", r.ProfileName);
    }
}
