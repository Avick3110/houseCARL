using HousecarlGenerator;
using HousecarlMcp;

namespace HousecarlMcpTests;

/// <summary>A synthetic MO2 instance for the texture form's images (#1526): paths shipped by 1, 4 and 40 providers,
/// two copies of one picture at two resolutions (one with a full mip chain, one with a single mip), a non-power-of-two
/// copy beside a larger one, a refused copy beside one that reads, a Cyrillic provider name, and a 16,384 px and a 12,288 px
/// copy for the byte cap. Every texture is loose but one, archived.</summary>
public sealed class TextureImageWorld : IDisposable
{
    public string Root { get; }
    public LoadOrderService Svc { get; }

    /// <summary>A 64×64 R8G8B8A8 picture in Img00 alone.</summary>
    public const string One = @"textures\img\one.dds";
    /// <summary>A 1024×1024 BC1 texture in Img00-Img03.</summary>
    public const string Four = @"textures\img\four.dds";
    /// <summary>A 1024×1024 BC1 texture in Img00-Img39.</summary>
    public const string Forty = @"textures\img\forty.dds";
    /// <summary>The same picture: ImgBig's 64×64 with its seven mips (wins), ImgSmall's 32×32 with one.</summary>
    public const string Uv = @"textures\img\uv.dds";
    /// <summary>ImgBig's 2048×2048 BC1 (wins) and ImgSmall's 1000×600 R8G8B8A8.</summary>
    public const string Odd = @"textures\img\npot.dds";
    /// <summary>ImgBig's 6×4 BC1, refused (wins), and ImgSmall's 4×4 R8G8B8A8.</summary>
    public const string Refused = @"textures\img\refused.dds";
    /// <summary>A 4×4 R8G8B8A8 texture in a mod with a Cyrillic name.</summary>
    public const string Cyrillic = @"textures\img\cyrillic.dds";
    /// <summary>A 16,384×16,384 BC1 texture in ImgBig.</summary>
    public const string Huge = @"textures\img\huge.dds";

    /// <summary>A 4×4 R8G8B8A8 picture in ImgArc's Img.bsa alone.</summary>
    public const string Archived = @"textures\img\archived.dds";
    /// <summary>A 1,568×64 R8G8B8A8 texture in ImgBig: whole, a detail exactly as wide as a PNG holds.</summary>
    public const string Wide = @"textures\img\wide.dds";
    /// <summary>A 64×1,380 R8G8B8A8 texture in ImgBig: whole, a detail exactly as tall as a PNG holds with a winner's
    /// 188 px label band.</summary>
    public const string Tall = @"textures\img\tall.dds";
    /// <summary>A 12,288×12,288 BC1 texture in ImgBig: at native size under the byte cap once, over it twice.</summary>
    public const string Big = @"textures\img\big.dds";

    /// <summary>A 1×1 R16G16B16A16_FLOAT texel (0.25, 0.5, 2, 1) in ImgBig.</summary>
    public const string Float = @"textures\img\float.dds";
    /// <summary>A 1×1 float texel whose red is an infinity, in ImgBig: decoded, then refused.</summary>
    public const string Infinite = @"textures\img\infinite.dds";
    /// <summary>A 2×2 float texture with 2 mips, mip 0 finite and mip 1 an infinity, in ImgBig.</summary>
    public const string InfiniteMip1 = @"textures\img\infinitemip1.dds";
    /// <summary>A 4×4 R8G8B8A8 cubemap in ImgBig, each face one colour: face f's red is 40 × (f + 1).</summary>
    public const string Cube = @"textures\img\cube.dds";
    /// <summary>A 4×4 B8G8R8X8 texture, which stores no alpha, in ImgBig.</summary>
    public const string NoAlpha = @"textures\img\noalpha.dds";

    public const string CyrillicMod = "Текстуры Мод";

    /// <summary>One texel of the picture at (x, y) of a w×h level: red and green its place in UV, blue 0, alpha graded.</summary>
    public static (byte R, byte G, byte B, byte A) Texel(int x, int y, int w, int h) =>
        ((byte)(x * 256 / w), (byte)(y * 256 / h), 0, (byte)((x + y) % 256));

    static byte[] Picture(int w, int h, int mips)
    {
        var bytes = new List<byte>(TextureHeaderTests.Dds(w, h, mips, dxgi: 28));
        for (int m = 0; m < mips; m++)
        {
            int mw = Math.Max(1, w >> m), mh = Math.Max(1, h >> m);
            for (int y = 0; y < mh; y++)
                for (int x = 0; x < mw; x++)
                {
                    var (r, g, b, a) = Texel(x, y, mw, mh);
                    bytes.AddRange([r, g, b, a]);
                }
        }
        return [.. bytes];
    }

    static byte[] Bc1(int w, int h) => [.. TextureHeaderTests.Dds(w, h, dxgi: 71), .. new byte[Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 8]];

    public TextureImageWorld()
    {
        Root = Path.Combine(Path.GetTempPath(), "hc-texture-images-" + Guid.NewGuid().ToString("N"));
        var instance = Path.Combine(Root, "instance");
        var profile = Path.Combine(instance, "profiles", "Default");
        var mods = Path.Combine(instance, "mods");
        var data = Path.Combine(Root, "game", "Data");
        foreach (var d in new[] { profile, data }) Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(instance, "ModOrganizer.ini"),
            "[General]\r\ngameName=Skyrim Special Edition\r\nselected_profile=@ByteArray(Default)\r\ngamePath=@ByteArray("
            + Path.Combine(Root, "game").Replace(@"\", @"\\") + ")\r\n");

        var bc1 = Bc1(1024, 1024);
        Put(mods, "Img00", One, Picture(64, 64, 1));
        for (int i = 0; i < 40; i++)
        {
            Put(mods, $"Img{i:00}", Forty, bc1);
            if (i < 4) Put(mods, $"Img{i:00}", Four, bc1);
        }
        Put(mods, "ImgBig", Uv, Picture(64, 64, 7));
        Put(mods, "ImgSmall", Uv, Picture(32, 32, 1));
        Put(mods, "ImgBig", Odd, Bc1(2048, 2048));
        Put(mods, "ImgSmall", Odd, Picture(1000, 600, 1));
        Put(mods, "ImgBig", Wide, Picture(1568, 64, 1));
        Put(mods, "ImgBig", Tall, Picture(64, 1380, 1));
        Put(mods, "ImgBig", Refused, Bc1(6, 4));
        Put(mods, "ImgSmall", Refused, Picture(4, 4, 1));
        Put(mods, CyrillicMod, Cyrillic, Picture(4, 4, 1));
        Put(mods, "ImgBig", Float, [.. TextureHeaderTests.Dds(1, 1, dxgi: 10), .. TexturePixelTests.Halves(0.25f, 0.5f, 2f, 1f)]);
        Put(mods, "ImgBig", Infinite, [.. TextureHeaderTests.Dds(1, 1, dxgi: 10), .. TexturePixelTests.Halves(float.PositiveInfinity, 0f, 0f, 1f)]);
        Put(mods, "ImgBig", InfiniteMip1, TexturePixelWorld.InfiniteBelowTop);
        Put(mods, "ImgBig", Cube, [.. TextureHeaderTests.Dds(4, 4, dxgi: 28, cube: true),
                                   .. Enumerable.Range(0, 6).SelectMany(f => Enumerable.Repeat(new byte[] { (byte)(40 * (f + 1)), 0, 0, 255 }, 16).SelectMany(t => t))]);
        Put(mods, "ImgBig", NoAlpha, [.. TextureHeaderTests.Dds(4, 4, dxgi: 88), .. Enumerable.Repeat((byte)100, 64)]);
        // The byte cap refuses these before they are read past their headers, so their texels are left as the file system zeroes them.
        foreach (var (rel, side) in new[] { (Huge, 16384), (Big, 12288) })
        {
            using var fs = new FileStream(Path.Combine(mods, "ImgBig", rel), FileMode.Create);
            fs.Write(TextureHeaderTests.Dds(side, side, dxgi: 71));
            fs.SetLength(148 + (long)side * side / 2);
        }

        Directory.CreateDirectory(Path.Combine(mods, "ImgArc"));
        File.WriteAllBytes(Path.Combine(mods, "ImgArc", "Img.bsa"),
            BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames, [(@"textures\img", [("archived.dds", Picture(4, 4, 1))])]));
        FaceNpcPlugin.Write(data, "Img.esp");
        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "# header\r\nImg.esp\r\n");
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*Img.esp\r\n");
        // Listed first = higher priority.
        var order = new[] { "ImgBig", "ImgSmall", CyrillicMod, "ImgArc" }.Concat(Enumerable.Range(0, 40).Select(i => $"Img{i:00}"));
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# header\r\n" + string.Concat(order.Select(m => $"+{m}\r\n")));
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
