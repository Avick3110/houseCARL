using HousecarlCore;
using HousecarlMcp;
using Xunit;
using Xunit.Abstractions;

namespace HousecarlMcpTests;

/// <summary>Texture reach on the dev instance, read only (#1505): the implicit plugins and their archives are in the
/// index reach reads, and each lighter read gives the same answer as its heavy twin, row for row.</summary>
[Trait("tier", "local")]
public sealed class DevInstanceTextureReachTests(ITestOutputHelper output) : IDisposable
{
    readonly string _config = Path.Combine(Path.GetTempPath(), "hc-devreach-" + Guid.NewGuid().ToString("N") + ".json");

    public void Dispose() { try { File.Delete(_config); } catch { /* temp */ } }

    LoadOrderService Service() => LoadOrderService.WithInstance(DevInstanceFactAttribute.Instance!, 0, new UserConfigStore(_config));

    /// <summary>Every Creation Club plugin Skyrim.ccc names that a layer ships, _ResourcePack.esl and the five masters are
    /// in the plugin order, and each one's X.bsa and X - Textures.bsa that sit beside it are active archives.</summary>
    [DevInstanceFact]
    public void TheImplicitPluginsAndTheirArchivesAreInTheIndex()
    {
        using var svc = Service();
        var (pin, captured) = ((ILoadOrderHost)svc).CapturePinAndAssets(null);
        var game = Path.GetDirectoryName(Path.GetFullPath(captured.Roots.DataDir))!;
        var ccc = File.ReadAllLines(Path.Combine(game, "Skyrim.ccc")).Select(l => l.Trim()).Where(l => l.Length > 0);
        var wanted = ccc.Concat(new[] { "_ResourcePack.esl", "Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm" });
        var layers = captured.EnabledMods.Select(m => Path.Combine(captured.Roots.ModsDir, m)).Append(captured.Roots.DataDir).ToList();
        var order = new HashSet<string>(pin.Resolver.PluginNames, StringComparer.OrdinalIgnoreCase);
        var archives = new HashSet<string>(captured.Archives.Select(a => Path.GetFileName(a.Path)), StringComparer.OrdinalIgnoreCase);
        int plugins = 0, bound = 0;
        foreach (var name in wanted)
        {
            var layer = layers.FirstOrDefault(l => File.Exists(Path.Combine(l, name)));
            if (layer is null) continue;
            plugins++;
            Assert.True(order.Contains(name), $"{name} ships in '{layer}' but is not in the plugin order");
            var stem = Path.GetFileNameWithoutExtension(name);
            foreach (var bsa in new[] { stem + ".bsa", stem + " - Textures.bsa" }.Where(b => layers.Any(l => File.Exists(Path.Combine(l, b)))))
            {
                bound++;
                Assert.True(archives.Contains(bsa), $"{bsa} sits beside {name} but is not an active archive");
            }
        }
        output.WriteLine($"{plugins} implicit plugins shipped and in the order; {bound} of their archives active");
        Assert.True(plugins >= 6, "the dev instance ships the masters and _ResourcePack.esl at least");
    }

    /// <summary>The lighter reads against the heavy ones over the whole order, both winners only: reach row for row
    /// (records of the types that can list a path, pruned walk, light mesh read, against records of every type, the
    /// whole walk and the whole parse), and every texture copy's header off its head against off its whole bytes.</summary>
    [DevInstanceFact]
    public void EachLighterReadGivesTheHeavyReadsAnswer()
    {
        using var svc = Service();
        var heavy = TextureReachRun.Build(svc, new TextureReachRun.Options(false));
        var light = TextureReachRun.Build(svc, new TextureReachRun.Options(true));
        Assert.Equal(heavy.Meshes.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => $"{m.Key}|{m.Value}"),
                     light.Meshes.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => $"{m.Key}|{m.Value}"));
        Assert.Equal(heavy.Uses.Select(u => u.Key()), light.Uses.Select(u => u.Key()));
        Assert.Contains(light.Uses, u => u.Via == ReachVia.HeadPartTextureSet);   // vanilla's eye head parts carry a texture set
        var view = ((ILoadOrderHost)svc).CaptureAssets().View;
        var hh = TextureReachRun.ReadHeaders(view, light: false);
        var lh = TextureReachRun.ReadHeaders(view, light: true);
        Assert.Equal(hh.OrderBy(kv => kv.Key, StringComparer.Ordinal), lh.OrderBy(kv => kv.Key, StringComparer.Ordinal));
        output.WriteLine($"{light.Uses.Count} uses, {light.Meshes.Count} meshes, {lh.Count} texture copies: equal");
    }
}
