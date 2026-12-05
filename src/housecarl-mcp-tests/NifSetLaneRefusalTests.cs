using HousecarlMcp;
using Xunit;
using S = HousecarlMcpTests.NifSourceSoleWorld;

namespace HousecarlMcpTests;

/// <summary>nif_set's refusal of in_place= beside into= (#1500): it states each lane as the tool does, names which to
/// drop, and writes nothing.</summary>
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
}
