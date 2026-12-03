using System.Buffers.Binary;
using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace HousecarlMcpTests;

/// <summary>R26 (#1504): houseCARL's decode of one dev-instance file per format the instance holds (G1's census), every
/// slice and mip, against texconv's decode of the same file, within a per-format tolerance; the header facts against
/// texdiag's. Reads the instance only; texconv writes into a test-owned temp folder, never beside itself.</summary>
[Trait("tier", "local")]
public sealed class DevInstanceTextureDecodeTests(ITestOutputHelper output)
{
    /// <summary>How far a decoded channel may sit from texconv's: 8-bit steps, half-float ULPs, or float equality.</summary>
    enum Unit { Byte, HalfUlp, Exact }

    /// <summary>What the test holds per format: the unit and largest difference allowed; whether it is red only
    /// (texconv copies red into green and blue when it widens one to RGBA, DirectXTex's convert default; the GPU samples
    /// 0 there, as houseCARL decodes, so green and blue are held to 0 and texconv's to our red); and the DXGI name texdiag
    /// gives a legacy format Microsoft maps to none (DirectXTex expands or renames it).</summary>
    sealed record Expect(Unit Unit, int Max, bool RedOnly = false, string? TexdiagName = null);

    // R26 tolerances: 0 for uncompressed and BC7; 2/255 for BC1-BC5 (texconv interpolates endpoints in float, BCnEncoder
    // in integers); 1 half-float ULP for BC6H.
    static readonly Dictionary<string, Expect> Formats = new()
    {
        ["BC1_UNORM"] = new(Unit.Byte, 2), ["BC2_UNORM"] = new(Unit.Byte, 2), ["BC3_UNORM"] = new(Unit.Byte, 2),
        ["BC3_UNORM_SRGB"] = new(Unit.Byte, 2), ["BC4_UNORM"] = new(Unit.Byte, 2, RedOnly: true), ["BC5_UNORM"] = new(Unit.Byte, 2),
        ["BC6H_UF16"] = new(Unit.HalfUlp, 1), ["BC6H_SF16"] = new(Unit.HalfUlp, 1),
        ["BC7_UNORM"] = new(Unit.Byte, 0), ["BC7_UNORM_SRGB"] = new(Unit.Byte, 0),
        ["R16G16B16A16_FLOAT"] = new(Unit.Exact, 0), ["R16G16B16A16_UNORM"] = new(Unit.Exact, 0),
        ["R8G8B8A8_UNORM"] = new(Unit.Byte, 0), ["B8G8R8A8_UNORM"] = new(Unit.Byte, 0), ["B8G8R8X8_UNORM"] = new(Unit.Byte, 0),
        ["R8G8B8"] = new(Unit.Byte, 0, TexdiagName: "R8G8B8A8_UNORM"), ["B5G6R5_UNORM"] = new(Unit.Byte, 0),
        ["X1R5G5B5"] = new(Unit.Byte, 0, TexdiagName: "B5G5R5A1_UNORM"), ["A8L8"] = new(Unit.Byte, 0, TexdiagName: "R8G8_UNORM"),
        ["R8_UNORM"] = new(Unit.Byte, 0, RedOnly: true),
    };

    /// <summary>One file per (format, header kind, cube) the G1 census lists on the dev instance's enabled mods and
    /// vanilla archives: a mod folder ("" for the game's Data), the archive holding it or null for a loose file, its path.
    /// Picked loose first, with a mip chain, small, non-square where one exists.</summary>
    static readonly (string Mod, string? Archive, string Path)[] Samples =
    [
        ("DynDOLOD Resources", null, @"Textures\lod\icwalllod02.dds"),                                              // BC1 legacy
        ("Oddments and Miscellanea", null, @"textures\aaaamv\furniture\cubeb_e.dds"),                               // BC1 legacy cube
        ("Divine Wardrobe Integration", "Divine Wardrobe - Integration.bsa", @"textures\dw\rugged rogue outfits\rugged_rogue_male_boots_m.dds"), // BC1 DX10
        ("DynDOLOD Resources", null, @"Textures\eressea\lod\architecture\citebosmer\housetronc01lod.dds"),           // BC2 legacy
        ("Fire And Blood Legendary Dragon Combats", null, @"textures\effects\BDRMForestfxraindrops.dds"),           // BC3 legacy
        ("Water in Wells", null, @"textures\water in wells\cubemapriften.dds"),                                     // BC3 legacy cube
        ("Skyland Complex Material", null, @"textures\architecture\farmhouse\farmhouse_metal_m.dds"),               // BC3 DX10
        ("Better Butterflies - 1K", null, @"textures\TheMilkDrinker\TMDGlassJar\Cork_em.dds"),                      // BC3 sRGB cube
        ("Vanaheimr Mines and Caves", null, @"textures\smim\dungeons\mines\smim_mines_rope_p.dds"),                 // BC4 legacy
        ("Tomato's Windhelm - 2K", null, @"textures\architecture\windhelm\whbigblocks02_p.dds"),                     // BC4 DX10
        ("Diverse Dog", null, @"textures\actors\character\barbie\dogmeat_eyes_n.dds"),                              // BC5 legacy
        ("Gryphonknight Regalia Armor", null, @"textures\cubemaps\metalness_e.dds"),                                // BC6H signed cube
        ("Water for ENB", null, @"textures\water\wenb_tint02.dds"),                                                 // BC6H unsigned
        ("Statics of Skyrim", null, @"textures\oaristys\the witcher\furniture\carpet01_a_n.dds"),                   // BC7
        ("Better Butterflies - 1K", null, @"textures\TheMilkDrinker\TMDGlassJar\Glass_CubeMap.dds"),                // BC7 cube
        ("DynDOLOD Output", null, @"textures\dlc02\lod\woodedgetrim01lod.dds"),                                     // BC7 sRGB
        ("Traverse the Ulvenwald Trees and Forests of Skyrim", null, @"textures\Ash Tree\MEAT APRON.dds"),          // BC7 sRGB cube
        ("NAT Weaters", null, @"Textures\sky\nat\BigAshesSparks.dds"),                                              // A16B16G16R16F
        ("NAT Weaters", null, @"Textures\sky\nat\mist1.dds"),                                                       // A16B16G16R16
        ("ClefJ's Dragon Bridge", null, @"textures\Actors\Character\DragonBridgeBlacksmith\body\malehands_1_msn.dds"), // X1R5G5B5
        ("Tel Mithryn Overaul", "Tel Mithryn Overhaul - Textures.bsa", @"textures\tmo\paper_n.dds"),                // R5G6B5
        ("ClefJ's Dragon Bridge", null, @"textures\Actors\Character\DragonBridgeBlacksmith\body\malehands_1_s.dds"),   // A8L8
        ("Cloaks of Skyrim", null, @"Textures\Clothes\cloaksofskyrim\sagecloakblack.dds"),                          // R8G8B8
        ("", "Skyrim - Textures5.bsa", @"textures\terrain\dlc01falmervalley\dlc01falmervalley.4.-12.-13.dds"),      // X8R8G8B8
        ("The Taste of Death - Quest Addon", null, @"Textures\effects\fxmagicdisolvealpha04.dds"),                  // A8R8G8B8, 256x257
        ("JS Unique Utopia Daggers", null, @"textures\johnskyrim\uniques\_cubes\js_metal01_c.dds"),                 // A8R8G8B8 cube
        ("Skyland AIO", null, @"Textures\puddle\decalpuddles_n.dds"),                                               // A8B8G8R8
        ("Skyland Bits and Bobs", null, @"textures\cubemap\shinyglass_e2.dds"),                                     // A8B8G8R8 cube
        ("SC Horses", null, @"textures\SC\4_Ports\11_horses\horse_sk.dds"),                                         // L8
    ];

    [DevInstanceTexconvFact]
    public void EveryFormatTheDevInstanceHoldsDecodesAsTexconvDoes()
    {
        var texconv = DevInstanceTexconvFactAttribute.Texconv!;
        var texdiag = DevInstanceTexconvFactAttribute.Texdiag(texconv);
        var paths = Mo2Instance.Resolve(DevInstanceFactAttribute.Instance!);
        var reader = new ArchiveReader();
        var scratch = Path.Combine(Path.GetTempPath(), "housecarl-decode-" + Guid.NewGuid().ToString("N"));
        var passed = new HashSet<string>();
        var failed = new List<string>();
        try
        {
            for (int n = 0; n < Samples.Length; n++)
            {
                var (mod, archive, path) = Samples[n];
                var root = mod == "" ? paths.DataDir : Path.Combine(paths.ModsDir, mod);
                var bytes = archive is null
                    ? File.ReadAllBytes(Path.Combine(root, path))
                    : reader.ReadEntry(Path.Combine(root, archive), path) ?? throw new FileNotFoundException($"{path} is not in {archive}");
                var header = TextureHeader.Read(bytes);
                var format = header.Format ?? throw new InvalidDataException($"{path}: the header reader names no format");

                var dir = Path.Combine(scratch, n.ToString());
                Directory.CreateDirectory(dir);
                var input = Path.Combine(dir, "in.dds");
                File.WriteAllBytes(input, bytes);

                var diag = Facts(Run(texdiag, "info", "-nologo", input));
                var headerFails = new List<string>();
                void Same(string key, string ours) { if (diag[key] != ours) headerFails.Add($"{key} {ours} vs texdiag {diag[key]}"); }
                Same("width", header.Width.ToString());
                Same("height", header.Height.ToString());
                Same("mipLevels", header.Mips.ToString());
                var (unit, max, redOnly, texdiagName) = Formats[format];
                Same("arraySize", header.Slices.ToString());
                Same("format", texdiagName ?? format);
                Same("dimension", header.Cubemap ? "Cube" : "2D");

                var target = unit == Unit.Byte ? (header.Srgb ? "R8G8B8A8_UNORM_SRGB" : "R8G8B8A8_UNORM") : "R32G32B32A32_FLOAT";
                var outDir = Path.Combine(dir, "out");
                Directory.CreateDirectory(outDir);
                Run(texconv, "-nologo", "-y", "-dx10", "-ft", "dds", "-f", target, "-m", header.Mips.ToString(), "-o", outDir, input);
                var theirs = File.ReadAllBytes(Path.Combine(outDir, "in.dds"));
                long at = TextureHeader.Read(theirs).HeaderBytes;

                int worst = 0, images = 0;
                foreach (var image in TextureDecode.DecodeUnchecked(bytes, header))
                {
                    int texels = image.Width * image.Height * 4;
                    for (int i = 0; i < texels; i++)
                    {
                        int d = unit switch
                        {
                            Unit.Byte when redOnly && i % 4 is 1 or 2 => image.Rgba8![i] != 0 ? int.MaxValue : Math.Abs(image.Rgba8[i - i % 4] - theirs[at + i]),
                            Unit.Byte => Math.Abs(image.Rgba8![i] - theirs[at + i]),
                            Unit.HalfUlp => HalfSteps(image.RgbaFloat![i], Float(theirs, at + 4L * i)),
                            _ => image.RgbaFloat![i] == Float(theirs, at + 4L * i) ? 0 : int.MaxValue,
                        };
                        if (d > worst) worst = d;
                    }
                    at += unit == Unit.Byte ? texels : 4L * texels;
                    images++;
                }
                if (at != theirs.Length) headerFails.Add($"texconv wrote {theirs.Length - at} bytes past our images");

                bool ok = worst <= max && headerFails.Count == 0;
                output.WriteLine($"{(ok ? "pass" : "FAIL")}  {format,-20} {header.HeaderKind,-6} {(header.Cubemap ? "cube" : "2d"),-4} {header.Width}x{header.Height} {images,3} images  worst {(worst == int.MaxValue ? "unequal" : worst.ToString())} {unit} (max {max})  {mod}\\{archive}\\{path}"
                                 + (headerFails.Count > 0 ? "  header: " + string.Join("; ", headerFails) : ""));
                if (ok) passed.Add(format); else failed.Add($"{format} ({path})");
            }
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        Assert.Empty(failed);
        Assert.Equal(passed.Order(), TextureDecode.DecodeVerified.Order());
    }

    static float Float(byte[] b, long at) => BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan((int)at, 4));

    /// <summary>How many representable half floats lie between two values that are each a half float.</summary>
    static int HalfSteps(float a, float b)
    {
        static int Ordered(float f)
        {
            int bits = BitConverter.HalfToInt16Bits((Half)f);
            return bits < 0 ? -(bits & 0x7fff) : bits;
        }
        return Math.Abs(Ordered(a) - Ordered(b));
    }

    /// <summary>texdiag's "key = value" lines.</summary>
    static Dictionary<string, string> Facts(string text)
        => text.Split('\n').Select(l => l.Split(" = ", 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0].Trim(), p => p[1].Trim());

    static string Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(TimeSpan.FromMinutes(2)))
        {
            p.Kill();
            throw new TimeoutException($"{Path.GetFileName(exe)} {string.Join(' ', args)} ran past two minutes");
        }
        if (p.ExitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(exe)} {string.Join(' ', args)} exited {p.ExitCode}: {stdout.Result}{stderr}");
        return stdout.Result;
    }
}

/// <summary>A dev-instance fact that also needs texconv: <c>HOUSECARL_TEXCONV</c> names texconv.exe, texdiag.exe beside it;
/// skipped when either it or the dev instance is absent.</summary>
public sealed class DevInstanceTexconvFactAttribute : FactAttribute
{
    public static string? Texconv => Environment.GetEnvironmentVariable("HOUSECARL_TEXCONV") is { Length: > 0 } set ? set : null;

    /// <summary>texdiag.exe, beside texconv.</summary>
    public static string Texdiag(string texconv) => Path.Combine(Path.GetDirectoryName(texconv)!, "texdiag.exe");

    public DevInstanceTexconvFactAttribute()
    {
        Skip = new DevInstanceFactAttribute().Skip;
        if (Skip is null && (Texconv is not { } exe || !File.Exists(exe) || !File.Exists(Texdiag(exe))))
            Skip = "HOUSECARL_TEXCONV does not name a texconv.exe with texdiag.exe beside it; set it to run this.";
    }
}
