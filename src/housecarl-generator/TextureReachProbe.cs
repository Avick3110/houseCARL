using System.Diagnostics;
using System.Text.Json;
using HousecarlMcp;

namespace HousecarlGenerator;

/// <summary>
/// MEASURE (texture sight plan, step 5; #1505): texture reach with the lighter reads on a live instance, read only.
/// (i) the whole order: every texture copy's header, then reach (harvest, SkyPatcher, texture sets, meshes + index);
/// (ii) a named selection (the named mod's textures) looked up in that whole-order reach; (iii) the same selection with
/// reach scoped to its own mod, for each named mod. Each phase with its time and peak working set.
/// Mode "equal" instead builds reach and reads every header both ways, heavy and light, and writes every difference.
/// Run (release build): dotnet run --project src/housecarl-generator -c Release --no-build -- texture-reach
///   &lt;instance&gt; &lt;outDir&gt; &lt;corpus.json&gt; measure|equal &lt;mod&gt;...
/// </summary>
internal static class TextureReachProbe
{
    public static int Run(string[] args)
    {
        if (args.Length < 4) { Console.WriteLine("usage: texture-reach <instance> <outDir> <corpus.json> measure|equal <mod>..."); return 2; }
        var inst = args[0];
        var outDir = Path.GetFullPath(args[1]);
        CorpusRulebook.CorpusPath = Path.GetFullPath(args[2]);
        var mode = args[3];
        var mods = args[4..];
        Directory.CreateDirectory(outDir);
        var modsDir = Path.Combine(inst, "mods");
        if (Directory.EnumerateDirectories(modsDir).Select(Path.GetFileName).Any(n => n!.StartsWith("rd2_", StringComparison.OrdinalIgnoreCase)
                                                                                  || n!.StartsWith("houseCARL - rd2_", StringComparison.OrdinalIgnoreCase)))
        { Console.WriteLine("an arm.py stage is open on the instance (an rd2_* mod folder); run again when it is gone."); return 3; }
        Console.WriteLine($"texture-reach {mode}  instance={inst}  cores={Environment.ProcessorCount}  {DateTime.Now:yyyy-MM-dd HH:mm}");
        try { return mode == "equal" ? Equal(inst, outDir) : Measure(inst, outDir, mods); }
        catch (Exception ex) { Console.WriteLine("THREW: " + ex); return 1; }
    }

    static LoadOrderService Service(string inst, string outDir) => LoadOrderService.WithInstance(inst, 0, new UserConfigStore(Path.Combine(outDir, "user.json")));

    static int Measure(string inst, string outDir, string[] mods)
    {
        var total = Stopwatch.StartNew();
        {
            using var svc = Service(inst, outDir);
            ILoadOrderHost host = svc;
            TextureCostProbe.Time("i. setup: index + asset build", f =>
            {
                var (pin, cap) = host.CapturePinAndAssets(null);
                f["records_in_index"] = pin.View.RecordCount;
                f["active_archives"] = cap.Archives.Count;
            });
            TextureCostProbe.Time("i. header of every texture copy (light)", f =>
            {
                var heads = TextureReachRun.ReadHeaders(host.CaptureAssets().View, light: true);
                f["copies"] = heads.Count;
                f["errors"] = heads.Values.Count(v => v.StartsWith("error", StringComparison.Ordinal));
            });
            TextureReach reach = null!;
            reach = TextureReachRun.Build(svc, new TextureReachRun.Options(true, null, (n, body) => TextureCostProbe.Time("i. reach: " + n, body)));
            Summary(reach, "whole");
            foreach (var mod in mods)
            {
                var textures = ModTextures(host, mod);
                TextureCostProbe.Time($"ii. named selection in the whole-order reach: {mod}", f => Lookup(reach, textures, f));
            }
        }
        foreach (var mod in mods)
        {
            using var svc = Service(inst, outDir);
            ILoadOrderHost host = svc;
            TextureCostProbe.Time($"iii. setup: index + asset build ({mod})", _ => host.CapturePinAndAssets(null));
            var textures = ModTextures(host, mod);
            var scoped = TextureReachRun.Build(svc, new TextureReachRun.Options(true, new[] { mod }, (n, body) => TextureCostProbe.Time($"iii. scoped reach ({mod}): " + n, body)));
            TextureCostProbe.Time($"iii. named selection in the scoped reach: {mod}", f => Lookup(scoped, textures, f));
        }
        Console.WriteLine();
        Console.WriteLine($"total {total.Elapsed.TotalSeconds:N1} s; process peak working set: {TextureCostProbe.Gb(Process.GetCurrentProcess().PeakWorkingSet64)}");
        File.WriteAllText(Path.Combine(outDir, "texture-reach.json"), JsonSerializer.Serialize(TextureCostProbe.Phases, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    static void Summary(TextureReach reach, string label)
    {
        Console.WriteLine($"    [{label}] uses={reach.Uses.Count} textures={reach.Uses.Select(u => u.Texture).Distinct().Count()} meshes={reach.Meshes.Count} "
                          + $"uncertain={reach.Uses.Count(u => u.BsaBindingUncertain)} unread_slot={reach.Uses.Count(u => u.Use?.Read == SlotRead.NotRead)} "
                          + $"unsettled_slot={reach.Uses.Count(u => u.Use?.Read == SlotRead.Unsettled)}");
    }

    /// <summary>The texture paths a mod folder provides (its loose files and the archives it owns).</summary>
    static List<string> ModTextures(ILoadOrderHost host, string mod)
        => host.CaptureAssets().View.EnumerateUnder("textures", p => p.EndsWith(".dds", StringComparison.OrdinalIgnoreCase), 0, out _, mod).ToList();

    static void Lookup(TextureReach reach, List<string> textures, Dictionary<string, object> f)
    {
        int reached = 0, uses = 0, records = 0;
        foreach (var t in textures)
        {
            var u = reach.Of(t);
            if (u.Count > 0) reached++;
            uses += u.Count;
            records += u.Sum(x => x.Records.Count);
        }
        f["selection_paths"] = textures.Count;
        f["paths_reached"] = reached;
        f["uses"] = uses;
        f["record_links"] = records;
        f["outside_not_checked"] = reach.Scoped;
    }

    static int Equal(string inst, string outDir)
    {
        using var svc = Service(inst, outDir);
        ILoadOrderHost host = svc;
        var diffs = new List<string>();
        TextureReach heavy = null!, light = null!;
        TextureCostProbe.Time("heavy reach", _ => heavy = TextureReachRun.Build(svc, new TextureReachRun.Options(false)));
        TextureCostProbe.Time("light reach", _ => light = TextureReachRun.Build(svc, new TextureReachRun.Options(true)));
        Summary(heavy, "heavy"); Summary(light, "light");
        Compare("use", heavy.Uses.Select(u => u.Key()), light.Uses.Select(u => u.Key()), diffs);
        Compare("mesh", heavy.Meshes.Select(m => $"{m.Key}|{m.Value}"), light.Meshes.Select(m => $"{m.Key}|{m.Value}"), diffs);
        Dictionary<string, string> hh = null!, lh = null!;
        TextureCostProbe.Time("heavy headers", _ => hh = TextureReachRun.ReadHeaders(host.CaptureAssets().View, false));
        TextureCostProbe.Time("light headers", _ => lh = TextureReachRun.ReadHeaders(host.CaptureAssets().View, true));
        Compare("header", hh.Select(kv => kv.Key + "=" + kv.Value), lh.Select(kv => kv.Key + "=" + kv.Value), diffs);
        File.WriteAllLines(Path.Combine(outDir, "reach-differences.txt"), diffs);
        Console.WriteLine($"differences: {diffs.Count} (uses {heavy.Uses.Count} / {light.Uses.Count}, headers {hh.Count} / {lh.Count}) -> {Path.Combine(outDir, "reach-differences.txt")}");
        return 0;
    }

    static void Compare(string what, IEnumerable<string> heavy, IEnumerable<string> light, List<string> diffs)
    {
        var h = heavy.ToHashSet(StringComparer.Ordinal);
        var l = light.ToHashSet(StringComparer.Ordinal);
        foreach (var x in h.Where(x => !l.Contains(x)).OrderBy(x => x, StringComparer.Ordinal)) diffs.Add($"{what} heavy only: {x}");
        foreach (var x in l.Where(x => !h.Contains(x)).OrderBy(x => x, StringComparer.Ordinal)) diffs.Add($"{what} light only: {x}");
    }
}
