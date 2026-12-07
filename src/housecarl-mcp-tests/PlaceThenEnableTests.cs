using System.Reflection;
using System.Text.Json;
using HousecarlMcp;
using Xunit;
using Xunit.Abstractions;

namespace HousecarlMcpTests;

/// <summary>Place into a new mod, enable it the way MO2 does, then ask asset_status (#1565). The asset build must
/// follow the profile read the record index is built from, whichever call came first.</summary>
[Trait("tier", "integration")]
public sealed class PlaceThenEnableTests(ITestOutputHelper log)
{
    const string DonorRel = @"textures\donor\tint.dds";
    const string Folder = "houseCARL - Tint Test";

    static PlaceInstance World()
    {
        var w = new PlaceInstance();
        PlaceInstance.Loose(w.Mod("Scorch"), PlaceInstance.FacegenTintRel, new byte[] { 1, 2, 3 });
        PlaceInstance.Loose(w.Mod("Donor"), DonorRel, new byte[] { 9, 9, 9, 9 });
        w.ProfileWithDummy("Scorch", "+Donor", "+Scorch");
        return w;
    }

    /// <summary>Rewrites modlist.txt as MO2 does when a mod is switched on, with a later mtime so the change is seen.</summary>
    static void Enable(PlaceInstance w, params string[] lines)
    {
        File.WriteAllText(Path.Combine(w.Prof, "modlist.txt"), "# header\r\n" + string.Join("\r\n", lines) + "\r\n");
        w.TouchModlist();
    }

    static void EnableTheTestMod(PlaceInstance w) => Enable(w, "+" + Folder, "+Donor", "+Scorch");

    /// <summary>The three answers ARR got wrong: status says enabled, provider= accepts the mod, and it wins the path.</summary>
    static void AssertSeen(string firstStatus, string loadOrderStatus, string providerStatus)
    {
        Assert.Contains("ENABLED", loadOrderStatus);
        Assert.DoesNotContain("not in the active load order", providerStatus);
        Assert.Contains($"WINS: \"{Folder}\"", firstStatus);
    }

    string Status(LoadOrderService svc, string? provider = null, bool formid = true)
    {
        var t = formid
            ? AssetTools.AssetStatus(svc, formids: new[] { PlaceInstance.FacegenFormId }, provider: provider)
            : AssetTools.AssetStatus(svc, paths: new[] { PlaceInstance.FacegenTintRel }, provider: provider);
        log.WriteLine("---- asset_status " + (provider ?? "") + "\n" + t);
        return t;
    }

    string Lo(LoadOrderService svc, PlaceInstance w)
    {
        var t = StatusTools.LoadOrderStatus(svc, new ToolPathResolver(new UserConfigStore(Path.Combine(w.Root, "user-lo.json"))), filter: Folder);
        log.WriteLine("---- load_order_status\n" + t);
        return t;
    }

    /// <summary>Places the donor's bytes over the tint path into the test mod, and asserts they landed there.</summary>
    void Place(LoadOrderService svc, PlaceInstance w)
    {
        var assets = JsonSerializer.Serialize(new[] { new { path = PlaceInstance.FacegenTintRel.Replace('\\', '/'), source = DonorRel.Replace('\\', '/'), source_provider = "Donor" } });
        using var doc = JsonDocument.Parse(assets);
        var t = PlaceTools.Place(svc, doc.RootElement, patch: "Tint Test", into: null);
        log.WriteLine("---- place\n" + t);
        Assert.Equal(Path.Combine(w.Mods, Folder, PlaceInstance.FacegenTintRel), w.PlacedFileFrom(t, PlaceInstance.FacegenTintRel));
        Assert.Equal(new byte[] { 9, 9, 9, 9 }, File.ReadAllBytes(Path.Combine(w.Mods, Folder, PlaceInstance.FacegenTintRel)));
    }

    static object? AssetBuild(LoadOrderService svc)
        => typeof(LoadOrderService).GetField("_assetResolver", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(svc);

    /// <summary>The ARR sequence on a fresh server: the place is the first call, so the file view is built before any
    /// record index; the enable lands before the first record read. `formidFirst: false` is a control that passes on
    /// main too: a paths= call after the enable re-reads the profile through ReResolve, which drops the asset build there.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlaceAsTheFirstCallThenEnabled(bool formidFirst)
    {
        using var w = World();
        var svc = w.Open();
        Place(svc, w);
        EnableTheTestMod(w);
        var s1 = formidFirst ? Status(svc) : Status(svc, formid: false);
        var lo = Lo(svc, w);
        var s2 = Status(svc, provider: Folder, formid: false);
        AssertSeen(s1, lo, s2);
    }

    /// <summary>The same with a records-only read as the first index build, then a paths-only asset call.</summary>
    [Fact]
    public void PlaceThenEnableThenARecordReadThenPaths()
    {
        using var w = World();
        var svc = w.Open();
        Place(svc, w);
        EnableTheTestMod(w);
        svc.CaptureView();
        var s2 = Status(svc, provider: Folder, formid: false);
        Assert.Contains($"WINS: \"{Folder}\"", s2);
        Assert.Contains($"provider \"{Folder}\": wins", s2);
    }

    /// <summary>Unchanged: with no enable between, the index build reads the profile the file view was taken from, and
    /// the enable after it is the ordinary profile change.</summary>
    [Fact]
    public void PlaceThenARecordReadThenEnableThenPaths()
    {
        using var w = World();
        var svc = w.Open();
        Place(svc, w);
        svc.CaptureView();
        EnableTheTestMod(w);
        var s2 = Status(svc, provider: Folder, formid: false);
        Assert.DoesNotContain("not in the active load order", s2);
    }

    /// <summary>Unchanged: a file read, then a cold record read of the same profile, keeps the one asset build.</summary>
    [Fact]
    public void AColdRecordBuildOfTheSameProfileKeepsTheAssetBuild()
    {
        using var w = World();
        var svc = w.Open();
        Status(svc, formid: false);
        var before = AssetBuild(svc);
        Assert.NotNull(before);
        svc.CaptureView();
        Assert.Same(before, AssetBuild(svc));
    }

    /// <summary>A write to either other profile file between a file read and the cold record read drops the asset
    /// build, as a modlist.txt write does.</summary>
    [Theory]
    [InlineData("loadorder.txt")]
    [InlineData("plugins.txt")]
    public void AProfileFileWriteBeforeTheColdRecordBuildDropsTheAssetBuild(string file)
    {
        using var w = World();
        var svc = w.Open();
        Status(svc, formid: false);
        Assert.NotNull(AssetBuild(svc));
        File.SetLastWriteTimeUtc(Path.Combine(w.Prof, file), DateTime.UtcNow.AddHours(1));
        svc.CaptureView();
        Assert.Null(AssetBuild(svc));
    }

    /// <summary>Unchanged: with a record read before the place, the enable is an ordinary profile change.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void PlacedThenEnabledIsSeen(bool warmAssetsFirst, bool registerDisabledFirst)
    {
        using var w = World();
        var svc = w.Open();
        Lo(svc, w);
        if (warmAssetsFirst) Status(svc);
        Place(svc, w);
        if (registerDisabledFirst) { Enable(w, "-" + Folder, "+Donor", "+Scorch"); Status(svc); }
        EnableTheTestMod(w);
        var s1 = Status(svc);
        var lo = Lo(svc, w);
        var s2 = Status(svc, provider: Folder, formid: false);
        AssertSeen(s1, lo, s2);
    }
}
