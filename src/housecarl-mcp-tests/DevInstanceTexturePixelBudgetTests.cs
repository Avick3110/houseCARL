using System.Diagnostics;
using System.Text.Json;
using HousecarlMcp;
using Xunit;
using Xunit.Abstractions;

namespace HousecarlMcpTests;

/// <summary>The texture form's heaviest pixel call over the dev instance, read only (#1525, R11): one window of
/// <see cref="TextureAsk.PixelCopies"/> copies, the instance's largest by decoded texels (8K BC7 first, archived and loose
/// alike, found by a header read of every copy), with pixels. Peak working set under 16 GB and time under 10 minutes,
/// both printed.</summary>
[Trait("tier", "local")]
public sealed class DevInstanceTexturePixelBudgetTests(ITestOutputHelper output)
{
    const long PeakBound = 16L << 30;
    static readonly TimeSpan TimeBound = TimeSpan.FromMinutes(10);

    sealed record Copy(string Path, string Provider, string Kind, string Format, int Width, int Height, long Texels);

    [DevInstanceFact]
    public void AWindowOfTheLargestCopiesWithPixelsFitsTheBudget()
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
                if (r.TryGetProperty("error", out _) || r.GetProperty("format").GetString() is not { } format) { list.Add(new Copy(path, "", "", "", 0, 0, 0)); continue; }
                int width = r.GetProperty("width_px").GetInt32(), height = r.GetProperty("height_px").GetInt32(), mips = r.GetProperty("mips").GetInt32();
                int slices = (r.GetProperty("cubemap").GetBoolean() ? 6 : 1) * r.GetProperty("array_size").GetInt32();
                long texels = 0;
                for (int m = 0; m < mips; m++) texels += (long)Math.Max(1, width >> m) * Math.Max(1, height >> m);
                bool decodes = TextureDecode.DecodeVerified.Contains(format) && r.GetProperty("validity").GetArrayLength() == 0;
                list.Add(new Copy(path, r.GetProperty("provider").GetString()!, r.GetProperty("provider_kind").GetString()!, format,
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
            var file = Path.Combine(scratch, "pixels.jsonl");
            var clock = Stopwatch.StartNew();
            var answer = AssetTools.AssetStatus(svc, chosen.ToArray(), source_provider: "*all", to_file: file,
                                                project: new AssetTools.AssetProject { form = "texture", pixels = true });
            clock.Stop();
            stop.Cancel();
            sampler.Wait();

            Assert.False(JsonDocument.Parse(answer).RootElement.TryGetProperty("error", out var refused), refused.ToString());
            int rows = 0, read = 0, pixelErrors = 0;
            foreach (var line in File.ReadLines(file).Skip(1).Where(l => l.Length > 0))
            {
                var r = JsonDocument.Parse(line).RootElement;
                rows++;
                if (r.TryGetProperty("pixels_0_255", out _) || r.TryGetProperty("pixels_float", out _)) read++;
                if (r.TryGetProperty("pixel_error", out _)) pixelErrors++;
            }
            // The sampler can miss a spike between samples; the process's own peak, header scan included, cannot.
            long processPeak = Process.GetCurrentProcess().PeakWorkingSet64;
            output.WriteLine($"pixel call: time {clock.Elapsed.TotalSeconds:F1} s (bound {TimeBound.TotalSeconds} s); peak working set " +
                             $"{peak / (double)(1L << 30):F2} GiB (bound {PeakBound >> 30} GiB; process peak, header scan included, " +
                             $"{processPeak / (double)(1L << 30):F2} GiB); {rows} rows, {read} with pixel facts, {pixelErrors} pixel_error");
            Assert.Equal(window, rows);
            Assert.Equal(rows, read + pixelErrors);
            Assert.True(clock.Elapsed < TimeBound, $"took {clock.Elapsed}");
            Assert.True(Math.Max(peak, processPeak) < PeakBound, $"peak working set {peak} B, process peak {processPeak} B");
        }
        finally
        {
            try { Directory.Delete(scratch, true); } catch (IOException) { }
            try { Directory.Delete(Path.GetDirectoryName(scratch)!); } catch (IOException) { }
        }
    }
}
