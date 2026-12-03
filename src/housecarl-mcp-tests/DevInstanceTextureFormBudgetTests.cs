using System.Diagnostics;
using System.Text.Json;
using HousecarlMcp;
using Xunit;
using Xunit.Abstractions;

namespace HousecarlMcpTests;

/// <summary>The texture form's heaviest header-level call over the dev instance, read only (#1506): every copy of every
/// texture, with VRAM and byte identity, to a file. Peak working set under 16 GB and time under 10 minutes, both printed.</summary>
[Trait("tier", "local")]
public sealed class DevInstanceTextureFormBudgetTests(ITestOutputHelper output)
{
    const long PeakBound = 16L << 30;
    static readonly TimeSpan TimeBound = TimeSpan.FromMinutes(10);

    [DevInstanceFact]
    public void EveryCopyOfEveryTextureWithVramAndIdentityFitsTheBudget()
    {
        var instance = DevInstanceFactAttribute.Instance!;
        var scratch = Path.Combine(Path.GetPathRoot(Path.GetFullPath(instance))!, "housecarl-test-scratch", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            using var svc = LoadOrderService.WithInstance(instance, 0, new UserConfigStore(Path.Combine(scratch, "houseCARL.user.json")));
            var file = Path.Combine(scratch, "textures.jsonl");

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
            var answer = AssetTools.AssetStatus(svc, under: new[] { "textures/**" }, source_provider: "*all", to_file: file,
                                                project: new AssetTools.AssetProject { form = "texture", vram = true });
            clock.Stop();
            stop.Cancel();
            sampler.Wait();

            var doc = JsonDocument.Parse(answer).RootElement;
            Assert.False(doc.TryGetProperty("error", out var refused), refused.ToString());
            int copies = 0, errors = 0, paths = 0, allSame = 0, winnerUnique = 0;
            long vram = 0;
            string? path = null;
            var group = new List<JsonElement>();
            void Close()
            {
                if (group.Count > 1)
                {
                    if (group.All(r => r.GetProperty("identical_to").GetArrayLength() == group.Count - 1)) allSame++;
                    if (group[0].GetProperty("identical_to").GetArrayLength() == 0) winnerUnique++;
                }
                group.Clear();
            }
            foreach (var line in File.ReadLines(file).Skip(1).Where(l => l.Length > 0))
            {
                var row = JsonDocument.Parse(line).RootElement;
                copies++;
                if (row.TryGetProperty("error", out _)) { errors++; continue; }
                vram += row.GetProperty("vram_bytes").ValueKind == JsonValueKind.Number ? row.GetProperty("vram_bytes").GetInt64() : 0;
                var p = row.GetProperty("path").GetString();
                if (!string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) { Close(); paths++; path = p; }
                group.Add(row);
            }
            Close();
            output.WriteLine($"time {clock.Elapsed.TotalSeconds:F1} s (bound {TimeBound.TotalSeconds} s); peak working set {peak / (double)(1L << 30):F2} GiB " +
                             $"(bound {PeakBound >> 30} GiB; process peak {Process.GetCurrentProcess().PeakWorkingSet64 / (double)(1L << 30):F2} GiB)");
            output.WriteLine($"{paths:N0} paths, {copies:N0} copies, {errors:N0} error rows; VRAM of every copy {vram:N0} B; " +
                             $"contested paths all identical {allSame:N0}, winner differs from every other copy {winnerUnique:N0}");
            Assert.True(copies > 70000, $"only {copies} copies read");
            Assert.True(clock.Elapsed < TimeBound, $"took {clock.Elapsed}");
            Assert.True(peak < PeakBound, $"peak working set {peak} B");
        }
        finally
        {
            try { Directory.Delete(scratch, true); } catch (IOException) { }
            try { Directory.Delete(Path.GetDirectoryName(scratch)!); } catch (IOException) { }
        }
    }
}
