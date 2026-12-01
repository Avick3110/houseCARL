using Mutagen.Bethesda.Plugins;
using HousecarlCore;
using HousecarlGenerator;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>An edit against a localized plugin, with no in_place=, writes a new patch and leaves the plugin as it was.</summary>
[Trait("tier", "integration")]
public sealed class LocalizedTargetNewPatchTests
{
    static LocalizedStringsFixture.Spec GameData => new("LocSrc", new ModKey("HcCsLoc", ModType.Plugin), "LOC NAME", "LOC DESC");

    [Fact]
    public void TheDefaultEditLaneWritesANewPluginAgainstALocalizedTarget()
    {
        var ls = GameData;
        using var w = new LocalizedTargetWorld(ls);
        var src = w.PluginPath(ls);
        var before = File.ReadAllBytes(src);

        var r = w.Svc.ApplyEdits(new[] { new BulkOp { Formid = $"000A01:{ls.Key.FileName}", FieldPath = "BasicStats.Damage",
                                                      Verb = "Set", Value = "42" } }, "LocRemedyPatch", null);

        Assert.True(r.Success, r.Error);
        Assert.False(r.InPlace);
        Assert.True(File.Exists(r.OutputPath));
        Assert.True(File.ReadAllBytes(src).AsSpan().SequenceEqual(before));
    }
}

/// <summary>A service over a <see cref="LocalizedStringsFixture"/> instance in its own temp folder, one per test.</summary>
public sealed class LocalizedTargetWorld : IDisposable
{
    readonly string _root;
    internal LocalizedStringsFixture.Built Fx { get; }
    public LoadOrderService Svc { get; }

    internal LocalizedTargetWorld(params LocalizedStringsFixture.Spec[] specs)
    {
        _root = Path.Combine(Path.GetTempPath(), "hc-localized-target-" + Guid.NewGuid().ToString("N"));
        Fx = LocalizedStringsFixture.Build(_root, specs);
        Svc = LoadOrderService.WithInstance(Fx.Instance, 0, new UserConfigStore(Path.Combine(_root, "houseCARL.user.json")));
        Svc.Stats();
    }

    internal string PluginPath(LocalizedStringsFixture.Spec s) => Path.Combine(Fx.Mods, s.ModFolder, s.Key.FileName.String);

    public void Dispose()
    {
        Svc.Dispose();
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }
}
