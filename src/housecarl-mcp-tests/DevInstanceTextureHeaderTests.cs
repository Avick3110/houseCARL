using Mutagen.Bethesda;
using Mutagen.Bethesda.Archives;
using Xunit;
using Xunit.Abstractions;

namespace HousecarlMcpTests;

/// <summary>Header VRAM against the dev instance's real files, read only (#1503): a loose texture's figure is its file
/// less its header, and a compressed archive entry's comes from its header, not its stored size.</summary>
[Trait("tier", "local")]
public sealed class DevInstanceTextureHeaderTests(ITestOutputHelper output)
{
    /// <summary>Every loose texture in the enabled mods whose format has a DXGI equivalent (not VramInferred), any format
    /// and either header (34,431 files): none holds less than its chain, none holds a chain's worth of bytes past it (an
    /// under-count, such as a cube read as one face), and over them all the chain is the data to within trailing bytes a
    /// few files carry (50, at most a third of their chain).</summary>
    [DevInstanceFact]
    public void EveryLooseTexturesVramIsItsFileLessItsHeader()
    {
        var paths = Mo2Instance.Resolve(DevInstanceFactAttribute.Instance!);
        var mods = Mo2LoadOrder.ReadComposition(paths.ProfileDir).EnabledMods;
        var head = new byte[TextureHeader.HeadLength];
        long counted = 0, vram = 0, data = 0;
        var formats = new SortedDictionary<string, int>();
        var longer = new List<string>();
        var short_ = new List<string>();
        var under = new List<string>();
        foreach (var mod in mods)
        {
            var root = Path.Combine(paths.ModsDir, mod, "textures");
            if (!Directory.Exists(root)) continue;
            foreach (var file in Directory.EnumerateFiles(root, "*.dds", SearchOption.AllDirectories))
            {
                using var fs = File.OpenRead(file);
                int n = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
                var t = TextureHeader.Read(head.AsSpan(0, n), fs.Length);
                if (t.VramBytes is not { } v || t.VramInferred) continue;
                counted++; vram += v; data += t.Bytes - t.HeaderBytes;
                formats[t.Format!] = formats.GetValueOrDefault(t.Format!) + 1;
                if (t.Validity.Contains(TextureValidity.DataShort)) short_.Add(file);
                else if (t.Bytes - t.HeaderBytes - v >= v) under.Add($"{file} ({t.Bytes - t.HeaderBytes} data bytes, VRAM {v})");
                else if (t.Bytes - t.HeaderBytes != v) longer.Add($"{file} (+{t.Bytes - t.HeaderBytes - v} B)");
            }
        }
        output.WriteLine($"{counted:N0} textures ({string.Join(", ", formats.Select(f => $"{f.Key} {f.Value:N0}"))})");
        output.WriteLine($"VRAM {vram:N0} B, data {data:N0} B, ratio {(double)vram / data:F5}; {longer.Count} carry bytes past their chain:");
        foreach (var l in longer) output.WriteLine("  " + l);
        Assert.True(counted > 20000, $"only {counted} textures counted");
        Assert.Empty(short_);
        Assert.Empty(under);
        Assert.Equal(1.000, (double)vram / data, 3);
    }

    /// <summary>Every texture in a compressed vanilla archive: the figure is the decompressed entry less its header, and
    /// the archive stores fewer bytes than its textures take.</summary>
    [DevInstanceFact]
    public void ACompressedArchiveEntrysVramIsItsHeadersNotItsStoredSize()
    {
        var paths = Mo2Instance.Resolve(DevInstanceFactAttribute.Instance!);
        var bsa = Path.Combine(paths.DataDir, "Skyrim - Textures0.bsa");
        var reader = new ArchiveReader();
        long vram = 0, entries = 0;
        foreach (var f in Archive.CreateReader(GameRelease.SkyrimSE, bsa).Files.Where(f => f.Path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)))
        {
            var bytes = reader.ReadEntry(bsa, f.Path)!;
            var t = TextureHeader.Read(bytes);
            Assert.Empty(t.Validity);
            if (!t.VramInferred) Assert.True(bytes.Length - t.HeaderBytes == t.VramBytes, $"{f.Path}: {bytes.Length - t.HeaderBytes} data bytes, VRAM {t.VramBytes}");
            vram += t.VramBytes!.Value; entries++;
        }
        var stored = new FileInfo(bsa).Length;
        output.WriteLine($"{entries:N0} textures, VRAM {vram:N0} B, archive {stored:N0} B on disk");
        Assert.True(entries > 1000);
        Assert.True(stored < vram, $"the archive stores {stored} bytes for {vram} bytes of textures");
    }
}
