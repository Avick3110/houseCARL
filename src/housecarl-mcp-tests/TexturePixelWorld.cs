using HousecarlGenerator;
using HousecarlMcp;

namespace HousecarlMcpTests;

/// <summary>A synthetic MO2 instance for the texture form's pixel facts (#1525): a path three providers ship (two loose,
/// one archived, the archived copy the winner's bytes), a float texture, copies whose pixels are refused, a folder of
/// 61 paths, 31 of them shipped twice, for the copy bound, and a 2D, cube and array texture with mip chains (#1531).</summary>
public sealed class TexturePixelWorld : IDisposable
{
    public string Root { get; }
    public LoadOrderService Svc { get; }

    /// <summary>A 2×2 R8G8B8A8 texture: PxHigh (wins) and PxArc.bsa the same bytes, PxLow other bytes.</summary>
    public const string Bytes = @"textures\px\bytes.dds";
    /// <summary>A 1×1 R16G16B16A16_FLOAT texture, in PxHigh.</summary>
    public const string Float = @"textures\px\float.dds";
    /// <summary>A zero-byte file under a .dds name, in PxHigh.</summary>
    public const string Empty = @"textures\px\empty.dds";
    /// <summary>A 1×1 float texture whose red is an infinity, in PxHigh.</summary>
    public const string Infinite = @"textures\px\infinite.dds";
    /// <summary>A 2×2 float texture with 2 mips, mip 0 finite and mip 1 an infinity, in PxHigh.</summary>
    public const string InfiniteMip1 = @"textures\px\infinitemip1.dds";
    /// <summary>A 6×4 BC1 texture, in PxHigh and PxLow, the same bytes.</summary>
    public const string BcOdd = @"textures\px\bcodd.dds";
    /// <summary>61 paths: a00-a30 shipped by PxHigh and PxLow, b00-b29 by PxHigh alone.</summary>
    public const string Many = @"textures\many";

    /// <summary>R8G8B8A8 with a mip chain: PxHigh (wins) 4×4 with 3 mips, PxLow 2×2 with 1. Each image's channels are
    /// <see cref="Level"/> of its slice and mip.</summary>
    public const string Chain = @"textures\mip\chain.dds";
    /// <summary>A 2×2 R8G8B8A8 cube with 2 mips, in PxHigh.</summary>
    public const string Cube = @"textures\mip\cube.dds";
    /// <summary>A 2×2 R8G8B8A8 array of 3 items with 2 mips, in PxHigh.</summary>
    public const string Items = @"textures\mip\items.dds";

    /// <summary>The red, green and blue of every texel of a mip-world image: 40 a slice plus its mip.</summary>
    public static int Level(int slice, int mip) => 40 * slice + mip;

    public const string Archive = "PxArc.bsa";

    /// <summary>The winner's texels: alpha 0, 128, 255, 255.</summary>
    public static readonly byte[] WinnerTexels = [0, 10, 20, 0, 255, 30, 40, 128, 1, 50, 60, 255, 2, 70, 80, 255];

    static byte[] Rgba(int w, int h, byte[] texels) => [.. TextureHeaderTests.Dds(w, h, dxgi: 28), .. texels];

    /// <summary>A square R8G8B8A8 file with <paramref name="mips"/> levels per slice, every texel <see cref="Level"/>.</summary>
    static byte[] Leveled(int side, int mips, bool cube = false, uint items = 1)
    {
        var file = new List<byte>(TextureHeaderTests.Dds(side, side, mips, dxgi: 28, cube: cube, arraySize: items));
        for (int s = 0; s < (cube ? 6 : 1) * items; s++)
            for (int m = 0; m < mips; m++)
            {
                byte v = (byte)Level(s, m);
                for (int t = 0; t < Math.Max(1, side >> m) * Math.Max(1, side >> m); t++) file.AddRange([v, v, v, 255]);
            }
        return [.. file];
    }

    static byte[] Half(params float[] v) => [.. TextureHeaderTests.Dds(1, 1, dxgi: 10), .. TexturePixelTests.Halves(v)];

    /// <summary>A 2×2 R16G16B16A16_FLOAT file with 2 mips: mip 0's four texels finite, mip 1's red an infinity.</summary>
    internal static readonly byte[] InfiniteBelowTop =
        [.. TextureHeaderTests.Dds(2, 2, 2, dxgi: 10),
         .. TexturePixelTests.Halves([.. Enumerable.Repeat(new[] { 0.25f, 0.5f, 2f, 1f }, 4).SelectMany(t => t), float.PositiveInfinity, 0f, 0f, 1f])];

    public TexturePixelWorld()
    {
        Root = Path.Combine(Path.GetTempPath(), "hc-texture-pixels-" + Guid.NewGuid().ToString("N"));
        var instance = Path.Combine(Root, "instance");
        var profile = Path.Combine(instance, "profiles", "Default");
        var mods = Path.Combine(instance, "mods");
        var data = Path.Combine(Root, "game", "Data");
        foreach (var d in new[] { profile, data }) Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(instance, "ModOrganizer.ini"),
            "[General]\r\ngameName=Skyrim Special Edition\r\nselected_profile=@ByteArray(Default)\r\ngamePath=@ByteArray("
            + Path.Combine(Root, "game").Replace(@"\", @"\\") + ")\r\n");

        var winner = Rgba(2, 2, WinnerTexels);
        Put(mods, "PxHigh", Bytes, winner);
        Put(mods, "PxLow", Bytes, Rgba(2, 2, [.. Enumerable.Repeat((byte)9, 16)]));
        Put(mods, "PxHigh", Float, Half(0.25f, 0.5f, 2f, 1f));
        Put(mods, "PxHigh", Empty, []);
        Put(mods, "PxHigh", Infinite, Half(float.PositiveInfinity, 0f, 0f, 1f));
        Put(mods, "PxHigh", InfiniteMip1, InfiniteBelowTop);
        byte[] bcOdd = [.. TextureHeaderTests.Dds(6, 4, dxgi: 71), .. new byte[16]];
        Put(mods, "PxHigh", BcOdd, bcOdd);
        Put(mods, "PxLow", BcOdd, bcOdd);
        Put(mods, "PxHigh", Chain, Leveled(4, 3));
        Put(mods, "PxLow", Chain, Leveled(2, 1));
        Put(mods, "PxHigh", Cube, Leveled(2, 2, cube: true));
        Put(mods, "PxHigh", Items, Leveled(2, 2, items: 3));
        for (int i = 0; i < 31; i++)
        {
            Put(mods, "PxHigh", $@"{Many}\a{i:00}.dds", Rgba(1, 1, [1, 2, 3, 255]));
            Put(mods, "PxLow", $@"{Many}\a{i:00}.dds", Rgba(1, 1, [4, 5, 6, 255]));
        }
        for (int i = 0; i < 30; i++) Put(mods, "PxHigh", $@"{Many}\b{i:00}.dds", Rgba(1, 1, [7, 8, 9, 255]));

        Directory.CreateDirectory(Path.Combine(mods, "PxArcMod"));
        File.WriteAllBytes(Path.Combine(mods, "PxArcMod", Archive),
            BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames, [(@"textures\px", [("bytes.dds", winner)])]));
        FaceNpcPlugin.Write(data, "PxArc.esp");
        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "# header\r\nPxArc.esp\r\n");
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*PxArc.esp\r\n");
        // Listed first = higher priority.
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# header\r\n+PxHigh\r\n+PxLow\r\n+PxArcMod\r\n");
        File.WriteAllText(Path.Combine(profile, "Skyrim.ini"), "[Archive]\r\nsResourceArchiveList=\r\n");
        Svc = LoadOrderService.WithInstance(instance, 0, new UserConfigStore(Path.Combine(Root, "houseCARL.user.json")));
    }

    static void Put(string root, string mod, string rel, byte[] bytes)
    {
        var p = Path.Combine(root, mod, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, bytes);
    }

    public void Dispose()
    {
        Svc.Dispose();
        try { Directory.Delete(Root, true); } catch { /* temp cleanup best-effort */ }
    }
}
