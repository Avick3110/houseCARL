using System.Diagnostics;
using System.Text.Json;
using HousecarlMcp;
using Xunit;
using Xunit.Abstractions;

namespace HousecarlMcpTests;

/// <summary>The texture form's pixel half on the dev instance, read only (#1507): the measured budget of one full window
/// of the copy bound on the largest texture mod with images, and slot use for one mod.</summary>
[Trait("tier", "local")]
public sealed class DevInstanceTexturePixelTests(ITestOutputHelper output)
{
    const long PeakBound = 16L << 30;
    static readonly TimeSpan TimeBound = TimeSpan.FromMinutes(10);

    /// <summary>The largest texture mod by texture bytes (plan step 1 (f)).</summary>
    const string Largest = "Skyland AIO";

    static string Scratch(string instance) => Path.Combine(Path.GetPathRoot(Path.GetFullPath(instance))!, "housecarl-test-scratch", Guid.NewGuid().ToString("N"));

    [DevInstanceFact]
    public void AFullWindowOfTheLargestTextureModsBiggestPathsWithImagesFitsTheBudget()
    {
        var instance = DevInstanceFactAttribute.Instance!;
        var scratch = Scratch(instance);
        Directory.CreateDirectory(scratch);
        try
        {
            using var svc = LoadOrderService.WithInstance(instance, 0, new UserConfigStore(Path.Combine(scratch, "houseCARL.user.json")));
            // The heaviest window: the mod's biggest loose textures, one copy each.
            var root = Path.Combine(instance, "mods", Largest);
            var paths = Directory.EnumerateFiles(Path.Combine(root, "textures"), "*.dds", SearchOption.AllDirectories)
                                 .OrderByDescending(f => new FileInfo(f).Length).Take(TextureBounds.PixelCopies)
                                 .Select(f => Path.GetRelativePath(root, f)).ToArray();
            Assert.Equal(TextureBounds.PixelCopies, paths.Length);
            var images = Path.Combine(scratch, "images");

            long peak = 0;
            using var stop = new CancellationTokenSource();
            var sampler = Task.Run(async () =>
            {
                var self = Process.GetCurrentProcess();
                while (!stop.IsCancellationRequested)
                {
                    self.Refresh();
                    peak = Math.Max(peak, self.WorkingSet64);
                    try { await Task.Delay(250, stop.Token); } catch (TaskCanceledException) { }
                }
            });
            var clock = Stopwatch.StartNew();
            var answer = AssetTools.AssetStatus(svc, paths, source_provider: Largest, max_chars: 1_000_000,
                                                project: new AssetTools.AssetProject { form = "texture", pixels = true, images = images });
            clock.Stop();
            stop.Cancel();
            sampler.Wait();

            var doc = JsonDocument.Parse(answer).RootElement;
            Assert.False(doc.TryGetProperty("error", out var refused), refused.ToString());
            var rows = doc.GetProperty("rows").EnumerateArray().ToList();
            int read = rows.Count(r => r.GetProperty("alpha_by_mip").ValueKind == JsonValueKind.Array);
            long pngBytes = Directory.GetFiles(images, "*.png").Sum(f => new FileInfo(f).Length);
            long processPeak = Process.GetCurrentProcess().PeakWorkingSet64;
            output.WriteLine($"time {clock.Elapsed.TotalSeconds:F1} s (bound {TimeBound.TotalSeconds} s); peak working set {peak / (double)(1L << 30):F2} GiB " +
                             $"(bound {PeakBound >> 30} GiB; process peak {processPeak / (double)(1L << 30):F2} GiB)");
            output.WriteLine($"{rows.Count} rows, {read} decoded, {Directory.GetFiles(images, "*.png").Length} PNGs ({pngBytes:N0} B); " +
                             $"largest path {paths[0]}; findings {rows.Sum(r => r.GetProperty("findings").ValueKind == JsonValueKind.Array ? r.GetProperty("findings").GetArrayLength() : 0)}");
            Assert.Equal(TextureBounds.PixelCopies, rows.Count);
            Assert.Equal(TextureBounds.PixelCopies, read);
            Assert.Equal(2 * TextureBounds.PixelCopies, Directory.GetFiles(images, "*.png").Length);
            Assert.True(clock.Elapsed < TimeBound, $"took {clock.Elapsed}");
            Assert.True(Math.Max(peak, processPeak) < PeakBound, $"peak working set {peak} B, process peak {processPeak} B");
        }
        finally
        {
            try { Directory.Delete(scratch, true); } catch (IOException) { }
            try { Directory.Delete(Path.GetDirectoryName(scratch)!); } catch (IOException) { }
        }
    }

    /// <summary>R18 on a real mod: every texture Chainmail Armor ships is used in a slot the load order's meshes give it
    /// (step 5 measured 13 of 13 reached).</summary>
    [DevInstanceFact]
    public void EveryTextureOfAnArmourModHasItsSlotUse()
    {
        var instance = DevInstanceFactAttribute.Instance!;
        var scratch = Scratch(instance);
        Directory.CreateDirectory(scratch);
        try
        {
            using var svc = LoadOrderService.WithInstance(instance, 0, new UserConfigStore(Path.Combine(scratch, "houseCARL.user.json")));
            var answer = AssetTools.AssetStatus(svc, provider: "Chainmail Armor", under: new[] { "textures/**" }, source_provider: "Chainmail Armor",
                                                max_chars: 1_000_000, project: new AssetTools.AssetProject { form = "texture", vram = true });
            var doc = JsonDocument.Parse(answer).RootElement;
            Assert.False(doc.TryGetProperty("error", out var refused), refused.ToString());
            var rows = doc.GetProperty("rows").EnumerateArray().ToList();
            foreach (var r in rows)
                output.WriteLine($"{r.GetProperty("path").GetString()}  class {r.GetProperty("class")}: " +
                                 string.Join("; ", r.GetProperty("slot_use").EnumerateArray().Select(u =>
                                     $"slot {u.GetProperty("slot")} {u.GetProperty("use").GetString()} ({u.GetProperty("read")}) x{u.GetProperty("uses")} " +
                                     $"meshes {u.GetProperty("meshes")} records {u.GetProperty("records")}+{u.GetProperty("records_assumed")} assumed")));
            Assert.Equal(13, rows.Count);
            Assert.All(rows, r => Assert.NotEmpty(r.GetProperty("slot_use").EnumerateArray()));
            Assert.All(rows, r => Assert.Equal("reach", r.GetProperty("class_source").GetString()));
            Assert.Contains(rows, r => r.GetProperty("class").GetString() == "Normal");
            Assert.Contains(rows, r => r.GetProperty("class").GetString() == "Diffuse");
        }
        finally
        {
            try { Directory.Delete(scratch, true); } catch (IOException) { }
            try { Directory.Delete(Path.GetDirectoryName(scratch)!); } catch (IOException) { }
        }
    }
}
