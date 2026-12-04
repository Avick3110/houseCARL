using System.Diagnostics;
using System.Text.Json;
using HousecarlMcp;
using Xunit;
using Xunit.Abstractions;

namespace HousecarlMcpTests;

/// <summary>The texture form's heaviest pixel calls over the dev instance, read only (#1525, #1526, R11): one window of
/// <see cref="TextureAsk.PixelCopies"/> copies, the instance's largest by decoded texels (8K BC7 first, archived and loose
/// alike, found by a header read of every copy), with pixels; then with images, fitted over the window and at native
/// size over as much of it as the caps hold, written outside the instance. Peak working set under 16 GB and time under
/// 10 minutes, both printed.</summary>
[Trait("tier", "local")]
public sealed class DevInstanceTexturePixelBudgetTests(ITestOutputHelper output)
{
    const long PeakBound = 16L << 30;
    static readonly TimeSpan TimeBound = TimeSpan.FromMinutes(10);

    sealed record Copy(string Path, string Kind, string Format, int Width, int Height, long Texels);

    [DevInstanceFact]
    public void AWindowOfTheLargestCopiesWithPixelsFitsTheBudget() => Run((svc, scratch, chosen, window) =>
    {
        var file = Path.Combine(scratch, "pixels.jsonl");
        var (answer, _) = Measured("pixel call", () => AssetTools.AssetStatus(svc, chosen.ToArray(), source_provider: "*all", to_file: file,
                                                         project: new AssetTools.AssetProject { form = "texture", pixels = true }));
        Assert.False(JsonDocument.Parse(answer).RootElement.TryGetProperty("error", out var refused), refused.ToString());
        int rows = 0, read = 0, pixelErrors = 0;
        foreach (var line in File.ReadLines(file).Skip(1).Where(l => l.Length > 0))
        {
            var r = JsonDocument.Parse(line).RootElement;
            rows++;
            if (r.TryGetProperty("pixels_0_255", out _) || r.TryGetProperty("pixels_float", out _)) read++;
            if (r.TryGetProperty("pixel_error", out _)) pixelErrors++;
        }
        output.WriteLine($"{rows} rows, {read} with pixel facts, {pixelErrors} pixel_error");
        Assert.Equal(window, rows);
        Assert.Equal(rows, read + pixelErrors);
    });

    /// <summary>The same window with images: fitted over every path, then at native size over the window's paths, largest
    /// first, while the PNG and byte caps hold. Each PNG is written to a folder in the temp directory, never the instance.</summary>
    [DevInstanceFact]
    public void TheWindowsImagesAtTheCapsFitTheBudget() => Run((svc, scratch, chosen, window) =>
    {
        var images = Path.Combine(Path.GetTempPath(), "hc-texture-image-budget-" + Guid.NewGuid().ToString("N"));
        try
        {
            // The native call's paths: the exact plan of each, laid out from the headers as the call lays it out.
            var native = new TextureAsk(TextureCopies.All, null, false, true, images, null, NativeScale: true);
            var view = ((ILoadOrderHost)svc).Assets.Capture();
            var heads = new TextureCopyReader(view, native);
            var atCaps = new List<string>();
            long bytes = 0;
            int pngs = 0;
            foreach (var path in chosen)
            {
                var plan = TextureImages.Plan(path, heads.Heads(path), native).Images!;
                if (bytes + plan.RawBytes > TextureImageCaps.Bytes || pngs + plan.Pngs > TextureImageCaps.Pngs) continue;
                atCaps.Add(path);
                bytes += plan.RawBytes;
                pngs += plan.Pngs;
            }
            output.WriteLine($"native call: {atCaps.Count} of the window's {chosen.Count} paths, {pngs} PNGs, {bytes:N0} bytes of pixels " +
                             $"(caps {TextureImageCaps.Pngs} PNGs, {TextureImageCaps.Bytes:N0} bytes)");

            foreach (var (name, paths, scale) in new[] { ("fitted images call", chosen, (string?)null), ("native images call", atCaps, "native") })
            {
                var file = Path.Combine(scratch, name.Replace(' ', '-') + ".jsonl");
                var (answer, _) = Measured(name, () => AssetTools.AssetStatus(svc, paths.ToArray(), source_provider: "*all", to_file: file,
                    project: new AssetTools.AssetProject { form = "texture", pixels = true, images = images, scale = scale }));
                Assert.False(JsonDocument.Parse(answer).RootElement.TryGetProperty("error", out var refused), refused.ToString());
                var firstRows = File.ReadLines(file).Skip(1).Where(l => l.Length > 0)
                                    .Select(l => JsonDocument.Parse(l).RootElement)
                                    .Where(r => r.TryGetProperty("images", out _)).ToList();
                var written = firstRows.SelectMany(r => r.GetProperty("images").EnumerateArray()).ToList();
                output.WriteLine($"{name}: {paths.Count} paths, {written.Count} PNGs, {written.Count(i => i.GetProperty("written").GetBoolean())} written, " +
                                 $"{new DirectoryInfo(images).EnumerateFiles("*.png").Sum(f => f.Length):N0} bytes on disk in the folder");
                Assert.Equal(paths.Count, firstRows.Count);
                Assert.All(written, i => Assert.True(i.GetProperty("written").GetBoolean(), i.ToString()));
            }
        }
        finally
        {
            try { Directory.Delete(images, true); } catch (IOException) { }
        }
    });

    /// <summary>Run <paramref name="call"/>, printing its time and peak working set and holding both to the budget.</summary>
    (string Answer, TimeSpan Time) Measured(string name, Func<string> call)
    {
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
        var answer = call();
        clock.Stop();
        stop.Cancel();
        sampler.Wait();
        // The sampler can miss a spike between samples; the process's own peak, earlier work included, cannot.
        long processPeak = Process.GetCurrentProcess().PeakWorkingSet64;
        output.WriteLine($"{name}: time {clock.Elapsed.TotalSeconds:F1} s (bound {TimeBound.TotalSeconds} s); peak working set " +
                         $"{peak / (double)(1L << 30):F2} GiB (bound {PeakBound >> 30} GiB; process peak, earlier work included, " +
                         $"{processPeak / (double)(1L << 30):F2} GiB)");
        Assert.True(clock.Elapsed < TimeBound, $"took {clock.Elapsed}");
        Assert.True(Math.Max(peak, processPeak) < PeakBound, $"peak working set {peak} B, process peak {processPeak} B");
        return (answer, clock.Elapsed);
    }

    /// <summary>Pick the window: a header read of every copy ranks paths by their largest copy's decoded texels (BC7 first
    /// among equals), each path taken whole while its copies fit; then run <paramref name="body"/> over it.</summary>
    void Run(Action<LoadOrderService, string, List<string>, int> body)
    {
        var instance = DevInstanceFactAttribute.Instance!;
        var scratch = Path.Combine(Path.GetPathRoot(Path.GetFullPath(instance))!, "housecarl-test-scratch", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            using var svc = LoadOrderService.WithInstance(instance, 0, new UserConfigStore(Path.Combine(scratch, "houseCARL.user.json")));

            // Every copy's header, to rank copies by the texels a decode produces.
            var headers = Path.Combine(scratch, "headers.jsonl");
            var scan = JsonDocument.Parse(AssetTools.AssetStatus(svc, under: new[] { "textures/**" }, source_provider: "*all", to_file: headers,
                                                                 project: new AssetTools.AssetProject { form = "texture" })).RootElement;
            Assert.False(scan.TryGetProperty("error", out var scanErr), scanErr.ToString());
            var byPath = new Dictionary<string, List<Copy>>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in File.ReadLines(headers).Skip(1).Where(l => l.Length > 0))
            {
                var r = JsonDocument.Parse(line).RootElement;
                var path = r.GetProperty("path").GetString()!;
                if (!byPath.TryGetValue(path, out var list)) byPath[path] = list = [];
                if (r.TryGetProperty("error", out _) || r.GetProperty("format").GetString() is not { } format) { list.Add(new Copy(path, "", "", 0, 0, 0)); continue; }
                int width = r.GetProperty("width_px").GetInt32(), height = r.GetProperty("height_px").GetInt32(), mips = r.GetProperty("mips").GetInt32();
                int slices = (r.GetProperty("cubemap").GetBoolean() ? 6 : 1) * r.GetProperty("array_size").GetInt32();
                long texels = 0;
                for (int m = 0; m < mips; m++) texels += (long)Math.Max(1, width >> m) * Math.Max(1, height >> m);
                bool decodes = TextureDecode.DecodeVerified.Contains(format) && r.GetProperty("validity").GetArrayLength() == 0;
                list.Add(new Copy(path, r.GetProperty("provider_kind").GetString()!, format,
                                  width, height, decodes ? texels * slices : 0));
            }

            // Paths by their largest copy (BC7 first among equals), each taken whole while its copies fit the window.
            var chosen = new List<string>();
            int window = 0;
            foreach (var (path, copies) in byPath.OrderByDescending(p => p.Value.Max(c => c.Texels))
                                                 .ThenByDescending(p => p.Value.Any(c => c.Format.StartsWith("BC7", StringComparison.Ordinal)))
                                                 .ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                                                 .Select(p => (p.Key, p.Value)))
            {
                if (window == TextureAsk.PixelCopies) break;
                if (window + copies.Count > TextureAsk.PixelCopies) continue;
                chosen.Add(path);
                window += copies.Count;
            }
            var picked = chosen.SelectMany(p => byPath[p]).ToList();
            output.WriteLine($"window: {chosen.Count} paths, {window} copies ({picked.Count(c => c.Kind == "BSA")} archived); " +
                             $"{picked.Sum(c => c.Texels):N0} decoded texels; formats {string.Join(", ", picked.GroupBy(c => c.Format).Select(g => $"{g.Key} x{g.Count()}"))}; " +
                             $"sizes {string.Join(", ", picked.GroupBy(c => $"{c.Width}x{c.Height}").OrderByDescending(g => g.First().Width).Select(g => $"{g.Key} x{g.Count()}"))}");
            Assert.Equal(TextureAsk.PixelCopies, window);
            Assert.Contains(picked, c => c.Kind == "BSA");
            Assert.Contains(picked, c => c.Kind == "loose");
            body(svc, scratch, chosen, window);
        }
        finally
        {
            try { Directory.Delete(scratch, true); } catch (IOException) { }
            try { Directory.Delete(Path.GetDirectoryName(scratch)!); } catch (IOException) { }
        }
    }
}
