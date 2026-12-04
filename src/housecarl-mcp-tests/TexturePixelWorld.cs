using System.Buffers.Binary;
using System.Text;
using HousecarlMcp;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Skyrim.Assets;
using NiflySharp;
using NiflySharp.Blocks;
using NiflySharp.Enums;

namespace HousecarlMcpTests;

/// <summary>A synthetic MO2 instance for the texture form's pixel half (#1507): a plugin whose statics reach meshes
/// that hold each pixel finding's case and its never-matters twin, a path five providers ship (identical, derived,
/// edited, different art), a grid texture at two resolutions for the detail crop, a 4096 texture for the overview's
/// fit, a 16,384 texture for the byte cap, 41 small textures for the copy bound, and a BC1 texture of side 6.</summary>
public sealed class TexturePixelWorld : IDisposable
{
    public string Root { get; }
    public LoadOrderService Svc { get; }

    public const string EnvN = @"textures\pix\env_n.dds";          // env-mapped shape, no mask, normal alpha 255: a finding
    public const string EnvMaskedN = @"textures\pix\envm_n.dds";   // the same with a mask in slot 5: none
    public const string MatteN = @"textures\pix\matte_n.dds";      // C13-style near-black normal alpha, env shape with no mask: none
    public const string PlainN = @"textures\pix\plain_n.dds";      // white normal alpha on a Default shape, which has no env: none
    public const string CleanN = @"textures\pix\clean_n.dds";      // a normal map with alpha-0 texels whose RGB is a valid normal: none
    public const string LooseN = @"textures\pix\loose_n.dds";      // a normal map nothing reaches: its class is guessed from its name
    public const string CardD = @"textures\pix\card_d.dds";        // alpha-tested shape, flat alpha: a finding
    public const string OpaqueD = @"textures\pix\opaque_d.dds";    // the same pixels on a shape with no alpha test: none
    public const string LeafD = @"textures\pix\leaf_d.dds";        // alpha-tested, mip 1 keeps no coverage: a finding
    public const string LeafKeepD = @"textures\pix\leafkeep_d.dds";// alpha-tested, coverage kept: none
    public const string BlackN = @"textures\pix\black_n.dds";      // normal map, RGB near black where alpha is 0: a finding
    public const string BlackDiffuse = @"textures\pix\blackdiff.dds"; // the same pixels read as a diffuse: none
    public const string Odd = @"textures\pix\odd.dds";             // BC1 of side 6: its pixels are refused
    public const string Rel = @"textures\rel\rel.dds";
    public const string Grid = @"textures\grid\grid.dds";
    public const string Big = @"textures\big\big.dds";
    public const string Huge = @"textures\huge\huge.dds";
    public const string ManyFolder = @"textures\many";

    public const string RelBase = "RelBase", RelCopy = "RelCopy", RelHalf = "RelHalf", RelEdited = "RelEdited", RelOther = "RelOther";
    public const string GridHi = "GridHi", GridLo = "GridLo", BigHi = "BigHi", BigLo = "BigLo";

    public const byte Threshold = 128;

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

        // Meshes: each shape with its type, flags, slots and alpha test.
        Put(mods, "PixMeshes", @"meshes\pix\env.nif", Mesh("Env", BSLightingShaderType.EnvironmentMap, null, null, EnvN, null, null, @"textures\pix\cube_e.dds"));
        Put(mods, "PixMeshes", @"meshes\pix\envmasked.nif", Mesh("Env", BSLightingShaderType.EnvironmentMap, null, null, EnvMaskedN, null, null, @"textures\pix\cube_e.dds", @"textures\pix\mask_m.dds"));
        Put(mods, "PixMeshes", @"meshes\pix\matte.nif", Mesh("Matte", BSLightingShaderType.EnvironmentMap, null, null, MatteN, null, null, @"textures\pix\cube_e.dds"));
        Put(mods, "PixMeshes", @"meshes\pix\plain.nif", Mesh("Plain", BSLightingShaderType.Default, null, null, PlainN));
        Put(mods, "PixMeshes", @"meshes\pix\clean.nif", Mesh("Clean", BSLightingShaderType.Default, null, null, CleanN));
        Put(mods, "PixMeshes", @"meshes\pix\card.nif", Mesh("Card", BSLightingShaderType.Default, Threshold, CardD));
        Put(mods, "PixMeshes", @"meshes\pix\opaque.nif", Mesh("Opaque", BSLightingShaderType.Default, null, OpaqueD));
        Put(mods, "PixMeshes", @"meshes\pix\leaf.nif", Mesh("Leaf", BSLightingShaderType.Default, Threshold, LeafD));
        Put(mods, "PixMeshes", @"meshes\pix\leafkeep.nif", Mesh("Leaf", BSLightingShaderType.Default, Threshold, LeafKeepD));
        Put(mods, "PixMeshes", @"meshes\pix\black.nif", Mesh("Black", BSLightingShaderType.Default, null, null, BlackN));
        Put(mods, "PixMeshes", @"meshes\pix\blackdiff.nif", Mesh("BlackDiff", BSLightingShaderType.Default, null, BlackDiffuse));

        // Textures, uncompressed R8G8B8A8 so every texel is exact.
        Put(mods, "PixTex", EnvN, Rgba(16, 16, (x, y) => (128, 128, 255, 255)));
        Put(mods, "PixTex", EnvMaskedN, Rgba(16, 16, (x, y) => (128, 128, 255, 255)));
        Put(mods, "PixTex", MatteN, Rgba(16, 16, (x, y) => (128, 128, 255, 5)));
        Put(mods, "PixTex", PlainN, Rgba(16, 16, (x, y) => (128, 128, 255, 255)));
        Put(mods, "PixTex", CleanN, Rgba(16, 16, (x, y) => x < 8 ? (128, 128, 255, 255) : (128, 128, 255, 0)));
        Put(mods, "PixTex", LooseN, Rgba(16, 16, (x, y) => x < 8 ? (128, 128, 255, 255) : (2, 2, 3, 0)));
        Put(mods, "PixTex", CardD, Rgba(16, 16, (x, y) => (90, 120, 60, 255)));
        Put(mods, "PixTex", OpaqueD, Rgba(16, 16, (x, y) => (90, 120, 60, 255)));
        Put(mods, "PixTex", LeafD, Rgba(16, 16, (x, y, m) => (40, 120, 40, (m == 0 ? ((x + y) % 2 == 0 ? 255 : 0) : 100))));
        Put(mods, "PixTex", LeafKeepD, Rgba(16, 16, (x, y, m) => (40, 120, 40, (x + y) % 2 == 0 ? 255 : 0)));
        Put(mods, "PixTex", BlackN, Rgba(16, 16, (x, y) => x < 8 ? (128, 128, 255, 255) : (2, 2, 3, 0)));
        Put(mods, "PixTex", BlackDiffuse, Rgba(16, 16, (x, y) => x < 8 ? (128, 128, 255, 255) : (2, 2, 3, 0)));
        Put(mods, "PixTex", Odd, Dxt1(6, 6, 1));

        // One path, five providers: the base, a byte copy, a half-size derivative, an edit, and other art.
        var rng = new Random(1507);
        var baseLum = Noise(rng, 32);
        var otherLum = Noise(rng, 32);
        byte[] Grey(int side, Func<int, int, byte> v) => Rgba(side, side, (x, y) => (v(x, y), v(x, y), v(x, y), 255), mips: 1);
        var baseFile = Grey(32, (x, y) => baseLum[y * 32 + x]);
        Put(mods, RelBase, Rel, baseFile);
        Put(mods, RelCopy, Rel, baseFile);
        Put(mods, RelHalf, Rel, Grey(16, (x, y) => (byte)((baseLum[2 * y * 32 + 2 * x] + baseLum[2 * y * 32 + 2 * x + 1]
                                                            + baseLum[(2 * y + 1) * 32 + 2 * x] + baseLum[(2 * y + 1) * 32 + 2 * x + 1]) / 4)));
        Put(mods, RelEdited, Rel, Grey(32, (x, y) => (byte)((baseLum[y * 32 + x] + otherLum[y * 32 + x]) / 2)));
        Put(mods, RelOther, Rel, Grey(32, (x, y) => otherLum[y * 32 + x]));

        // A grid whose red and green say the texel's U and V, at 64 and 32: the same UV is the same colour.
        Put(mods, GridHi, Grid, Bgrx(64, (x, y) => ((byte)(x * 4), (byte)(y * 4))));
        Put(mods, GridLo, Grid, Bgrx(32, (x, y) => ((byte)(x * 8), (byte)(y * 8))));
        Put(mods, BigHi, Big, Dxt1(4096, 4096, 1));
        Put(mods, BigLo, Big, Dxt1(1024, 1024, 1));
        // 16,384 square BC1, one mip: its file is sized without writing its blocks.
        var huge = Path.Combine(mods, "HugeMod", Huge);
        Directory.CreateDirectory(Path.GetDirectoryName(huge)!);
        using (var fs = new FileStream(huge, FileMode.Create))
        {
            fs.Write(Dxt1(16384, 16384, 1, header: true));
            fs.SetLength(128 + 16384L * 16384 / 2);
        }
        for (int i = 0; i <= 40; i++) Put(mods, "ManyMod", $@"{ManyFolder}\t{i:D2}.dds", Rgba(4, 4, (x, y) => (1, 2, 3, 255), mips: 1));

        // The plugin: one static per mesh.
        var key = ModKey.FromFileName("HcPix.esp");
        var mod = new SkyrimMod(key, SkyrimRelease.SkyrimSE);
        uint id = 0x800;
        foreach (var nif in new[] { "env", "envmasked", "matte", "plain", "clean", "card", "opaque", "leaf", "leafkeep", "black", "blackdiff" })
            mod.Statics.Add(new Static(new FormKey(key, id++), SkyrimRelease.SkyrimSE)
            {
                EditorID = "HcPix" + nif,
                Model = new Model { File = new AssetLink<SkyrimModelAssetType>($@"pix\{nif}.nif") },
            });
        mod.BeginWrite.ToPath(Path.Combine(data, "HcPix.esp")).WithNoLoadOrder().Write();
        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "# header\r\nHcPix.esp\r\n");
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*HcPix.esp\r\n");
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# header\r\n" + string.Join("\r\n",
            new[] { "PixMeshes", "PixTex", RelBase, RelCopy, RelHalf, RelEdited, RelOther, GridHi, GridLo, BigHi, BigLo, "HugeMod", "ManyMod" }
                .Select(m => "+" + m)) + "\r\n");
        File.WriteAllText(Path.Combine(profile, "Skyrim.ini"), "[Archive]\r\nsResourceArchiveList=\r\n");
        Svc = LoadOrderService.WithInstance(instance, 0, new UserConfigStore(Path.Combine(Root, "houseCARL.user.json")));
    }

    /// <summary>One shape: its shader type, its alpha-test threshold (null: no alpha property), and slot 0 onward.</summary>
    static byte[] Mesh(string shape, BSLightingShaderType type, byte? test, params string?[] slots)
    {
        var f = new NifFile();
        f.Create(new NiVersion { FileVersion = NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 }, withRootNode: true);
        var root = f.GetRootNodes().First();
        root.Name = new NiStringRef("Root");
        var shader = new BSLightingShaderProperty { Type = NiflySharp.Helpers.ShaderHelper.ShaderGameType.SK, ShaderType_SK_FO4 = type };
        var set = new BSShaderTextureSet { Textures = Enumerable.Range(0, 9).Select(i => new NiString4(i < slots.Length ? slots[i] ?? "" : "", false)).ToList() };
        set.NumTextures = (uint)set.Textures.Count;
        shader.TextureSetRef = new NiBlockRef<BSShaderTextureSet>(f.AddBlock(set));
        var tri = new BSTriShape { Name = new NiStringRef(shape), Flags_ui = 0xE, Scale = 1f, ShaderPropertyRef = new NiBlockRef<BSShaderProperty>(f.AddBlock(shader)) };
        if (test is { } t)
        {
            var alpha = new NiAlphaProperty { Threshold = t };
            var word = alpha.Flags; word.Value = 0x200; alpha.Flags = word;
            tri.AlphaPropertyRef = new NiBlockRef<NiAlphaProperty>(f.AddBlock(alpha));
        }
        root.Children.AddBlockRef(f.AddBlock(tri));
        using var ms = new MemoryStream();
        if (f.Save(ms) != 0) throw new InvalidOperationException("authoring the pixel mesh failed to save");
        return ms.ToArray();
    }

    static byte[] Rgba(int w, int h, Func<int, int, (int, int, int, int)> texel, int? mips = null)
        => Rgba(w, h, (x, y, _) => texel(x, y), mips);

    /// <summary>A DX10 R8G8B8A8_UNORM file, every mip to 1×1 unless <paramref name="mips"/> says fewer, each texel from its
    /// coordinates in that mip and the mip.</summary>
    static byte[] Rgba(int w, int h, Func<int, int, int, (int R, int G, int B, int A)> texel, int? mips = null)
    {
        int n = mips ?? 32 - int.LeadingZeroCount(Math.Max(w, h));
        var body = new List<byte>();
        for (int m = 0; m < n; m++)
        {
            int mw = Math.Max(1, w >> m), mh = Math.Max(1, h >> m);
            for (int y = 0; y < mh; y++)
                for (int x = 0; x < mw; x++)
                {
                    var (r, g, b, a) = texel(x, y, m);
                    body.AddRange([(byte)r, (byte)g, (byte)b, (byte)a]);
                }
        }
        return [.. Dx10Header(w, h, n, 28), .. body];
    }

    /// <summary>A one-mip DX10 B8G8R8X8_UNORM file of side <paramref name="side"/>: red and green from the texel.</summary>
    static byte[] Bgrx(int side, Func<int, int, (byte R, byte G)> texel)
    {
        var body = new byte[side * side * 4];
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                var (r, g) = texel(x, y);
                int i = (y * side + x) * 4;
                body[i] = 0; body[i + 1] = g; body[i + 2] = r; body[i + 3] = 0;
            }
        return [.. Dx10Header(side, side, 1, 88), .. body];
    }

    /// <summary>A legacy DXT1 file of one or more mips, its blocks zero (black, opaque); <paramref name="header"/> alone gives the header.</summary>
    static byte[] Dxt1(int w, int h, int mips, bool header = false)
    {
        long data = 0;
        for (int i = 0; i < mips; i++) data += (long)((Math.Max(1, w >> i) + 3) / 4) * ((Math.Max(1, h >> i) + 3) / 4) * 8;
        var b = new byte[128 + (header ? 0 : data)];
        void Put(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v);
        Encoding.ASCII.GetBytes("DDS ").CopyTo(b, 0);
        Put(4, 124); Put(8, 0x1007 | 0x20000u); Put(12, (uint)h); Put(16, (uint)w); Put(28, (uint)mips); Put(76, 32);
        Put(80, 0x4); Encoding.ASCII.GetBytes("DXT1").CopyTo(b, 84);
        return b;
    }

    static byte[] Dx10Header(int w, int h, int mips, uint dxgi)
    {
        var b = new byte[148];
        void Put(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v);
        Encoding.ASCII.GetBytes("DDS ").CopyTo(b, 0);
        Put(4, 124); Put(8, 0x1007 | 0x20000u); Put(12, (uint)h); Put(16, (uint)w); Put(28, (uint)mips); Put(76, 32);
        Put(80, 0x4); Encoding.ASCII.GetBytes("DX10").CopyTo(b, 84);
        Put(128, dxgi); Put(132, 3); Put(140, 1);
        return b;
    }

    static byte[] Noise(Random rng, int side)
    {
        var b = new byte[side * side];
        rng.NextBytes(b);
        return b;
    }

    static void Put(string mods, string mod, string rel, byte[] bytes)
    {
        var p = Path.Combine(mods, mod, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, bytes);
    }

    public void Dispose()
    {
        Svc.Dispose();
        try { Directory.Delete(Root, true); } catch { /* temp cleanup best-effort */ }
    }
}
