using Mutagen.Bethesda.Plugins;
using HousecarlCore;
using HousecarlGenerator;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>An edit against a localized plugin, with no in_place=, writes a new patch and leaves the plugin as it was.</summary>
[Trait("tier", "integration")]
public sealed class LocalizedTargetNewPatchTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "hc-localized-target-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    [Fact]
    public void TheDefaultEditLaneWritesANewPluginAgainstALocalizedTarget()
    {
        var spec = new LocalizedStringsFixture.Spec("LocSrc", new ModKey("HcCsLoc", ModType.Plugin), "LOC NAME", "LOC DESC");
        var fx = LocalizedStringsFixture.Build(_root, new[] { spec });
        using var svc = LoadOrderService.WithInstance(fx.Instance, 0, new UserConfigStore(Path.Combine(_root, "houseCARL.user.json")));
        svc.Stats();
        var src = Path.Combine(fx.Mods, spec.ModFolder, spec.Key.FileName.String);
        var before = File.ReadAllBytes(src);

        var r = svc.ApplyEdits(new[] { new BulkOp { Formid = $"000A01:{spec.Key.FileName}", FieldPath = "BasicStats.Damage",
                                                    Verb = "Set", Value = "42" } }, "LocRemedyPatch", null);

        Assert.True(r.Success, r.Error);
        Assert.False(r.InPlace);
        Assert.True(File.Exists(r.OutputPath));
        Assert.True(File.ReadAllBytes(src).AsSpan().SequenceEqual(before));
    }
}
