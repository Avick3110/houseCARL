using System.Buffers.Binary;
using System.Text;
using HousecarlGenerator;
using HousecarlMcp;

namespace HousecarlMcpTests;

/// <summary>A synthetic MO2 instance for asset_status's texture form (#1506): one path four providers ship, three of
/// them byte-identical (two loose, one archived) and one the same length with different bytes; a PGPatcher output folder;
/// a zero-byte texture, an RGB24 one, and a file that is not a texture.</summary>
public sealed class TextureFormWorld : IDisposable
{
    public string Root { get; }
    public LoadOrderService Svc { get; }

    /// <summary>Shipped by TexHigh (wins), TexLow (same bytes), TexOther (same length, other bytes) and HcTex.bsa (same bytes).</summary>
    public const string Shared = @"textures\hc\shared.dds";
    /// <summary>Shipped by TexLow alone.</summary>
    public const string LowOnly = @"textures\hc\lowonly.dds";
    /// <summary>A zero-byte file under a .dds name, in TexHigh.</summary>
    public const string Empty = @"textures\hc\empty.dds";
    /// <summary>A 4×4 legacy R8G8B8 texture, in TexHigh: no DXGI equivalent, so its VRAM is inferred.</summary>
    public const string Rgb24 = @"textures\hc\rgb24.dds";
    /// <summary>A text file under textures, in TexHigh.</summary>
    public const string Note = @"textures\hc\note.txt";
    /// <summary>Shipped by the PGPatcher output folder alone.</summary>
    public const string Generated = @"textures\hc\pg_m.dds";
    /// <summary>Shipped by the DynDOLOD output folder's archive alone; the folder holds DynDOLOD.esp, which binds it.</summary>
    public const string GeneratedArchived = @"textures\hc\dyn_lod.dds";
    /// <summary>A path nothing provides.</summary>
    public const string Nowhere = @"textures\hc\nowhere.dds";
    /// <summary>Shipped by TexHigh (wins) and, the same bytes, by BadTex.bsa, whose entry will not decompress.</summary>
    public const string Broken = @"textures\other\broken.dds";
    /// <summary>A loose file in the game's own Data folder, which also holds Requiem for the Indifferent.esp.</summary>
    public const string InData = @"textures\other\indata.dds";
    /// <summary>A loose file in MO2's overwrite folder, which also holds PGPatcher.esp.</summary>
    public const string InOverwrite = @"textures\gen\inoverwrite.dds";
    /// <summary>Shipped by a folder holding Occlusion.esp alone, which DynDOLOD and xLODGen both write.</summary>
    public const string Occluded = @"textures\gen\occluded.dds";

    public const string OcclusionOutput = "Occlusion Output";

    public const string BadArchive = "BadTex.bsa";

    public const string PgOutput = "PGPatcher Output";
    public const string DynOutput = "DynDOLOD Output";
    public const string Archive = "HcTex.bsa";

    /// <summary>The 64×64 BC1 chain's bytes, every mip to 1×1.</summary>
    public const long SharedVram = 2048 + 512 + 128 + 32 + 8 + 8 + 8;

    /// <summary>A legacy DXT1 file of <paramref name="side"/>², a full mip chain, its data every byte <paramref name="fill"/>.</summary>
    public static byte[] Dxt1(int side, byte fill)
    {
        int mips = 31 - int.LeadingZeroCount(side) + 1;
        long data = 0;
        for (int i = 0; i < mips; i++) { long s = Math.Max(1, side >> i); data += ((s + 3) / 4) * ((s + 3) / 4) * 8; }
        var b = Header(side, side, mips, 128 + (int)data);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(80), 0x4);
        Encoding.ASCII.GetBytes("DXT1").CopyTo(b, 84);
        b.AsSpan(128).Fill(fill);
        return b;
    }

    /// <summary>A 4×4 one-mip legacy R8G8B8 file.</summary>
    static byte[] R8G8B8()
    {
        var b = Header(4, 4, 1, 128 + 4 * 4 * 3);
        void Put(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v);
        Put(80, 0x40); Put(88, 24); Put(92, 0xff0000); Put(96, 0xff00); Put(100, 0xff);
        return b;
    }

    static byte[] Header(int w, int h, int mips, int length)
    {
        var b = new byte[length];
        void Put(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v);
        Encoding.ASCII.GetBytes("DDS ").CopyTo(b, 0);
        Put(4, 124); Put(8, 0x1007 | 0x20000u); Put(12, (uint)h); Put(16, (uint)w); Put(28, (uint)mips); Put(76, 32);
        return b;
    }

    public TextureFormWorld()
    {
        Root = Path.Combine(Path.GetTempPath(), "hc-texture-form-" + Guid.NewGuid().ToString("N"));
        var instance = Path.Combine(Root, "instance");
        var profile = Path.Combine(instance, "profiles", "Default");
        var mods = Path.Combine(instance, "mods");
        var data = Path.Combine(Root, "game", "Data");
        foreach (var d in new[] { profile, data }) Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(instance, "ModOrganizer.ini"),
            "[General]\r\ngameName=Skyrim Special Edition\r\nselected_profile=@ByteArray(Default)\r\ngamePath=@ByteArray("
            + Path.Combine(Root, "game").Replace(@"\", @"\\") + ")\r\n");

        var shared = Dxt1(64, 0x11);
        Put(mods, "TexHigh", Shared, shared);
        Put(mods, "TexHigh", Empty, []);
        Put(mods, "TexHigh", Rgb24, R8G8B8());
        Put(mods, "TexHigh", Note, "note"u8.ToArray());
        Put(mods, "TexLow", Shared, shared);
        Put(mods, "TexLow", LowOnly, Dxt1(16, 0x22));
        Put(mods, "TexOther", Shared, Dxt1(64, 0x33));
        Put(mods, PgOutput, Generated, Dxt1(16, 0x44));
        System.IO.File.WriteAllText(Path.Combine(mods, PgOutput, "ParallaxGen_Diff.json"), "{}");
        Directory.CreateDirectory(Path.Combine(mods, "ArcMod"));
        System.IO.File.WriteAllBytes(Path.Combine(mods, "ArcMod", Archive),
            BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames,
                [(@"textures\hc", [("shared.dds", shared)])]));
        // A generator folder told by its plugin, shipping its texture in the archive that plugin binds.
        Directory.CreateDirectory(Path.Combine(mods, DynOutput));
        FaceNpcPlugin.Write(Path.Combine(mods, DynOutput), "DynDOLOD.esp");
        System.IO.File.WriteAllBytes(Path.Combine(mods, DynOutput, "DynDOLOD.bsa"),
            BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames,
                [(@"textures\hc", [("dyn_lod.dds", Dxt1(16, 0x55))])]));

        // A compressed archive cut short inside its one entry's LZ4 frame: its table reads, its entry does not.
        var broken = Dxt1(16, 0x66);
        Put(mods, "TexHigh", Broken, broken);
        var bad = BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames | BsaBuilder.Compressed,
                                   [(@"textures\other", [("broken.dds", broken)])]);
        Directory.CreateDirectory(Path.Combine(mods, "BadArc"));
        System.IO.File.WriteAllBytes(Path.Combine(mods, "BadArc", BadArchive), bad[..^8]);
        Put(Path.Combine(Root, "game"), "Data", InData, Dxt1(16, 0x77));
        // Generator plugins left in the two layers every tool writes to: neither tags the copies there.
        System.IO.File.WriteAllText(Path.Combine(data, "Requiem for the Indifferent.esp"), "");
        Put(instance, "overwrite", InOverwrite, Dxt1(16, 0x88));
        System.IO.File.WriteAllText(Path.Combine(instance, "overwrite", "PGPatcher.esp"), "");
        Put(mods, OcclusionOutput, Occluded, Dxt1(16, 0x99));
        System.IO.File.WriteAllText(Path.Combine(mods, OcclusionOutput, "Occlusion.esp"), "");

        FaceNpcPlugin.Write(data, "HcTex.esp");
        FaceNpcPlugin.Write(data, "BadTex.esp");
        System.IO.File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "# header\r\nHcTex.esp\r\nBadTex.esp\r\nDynDOLOD.esp\r\n");
        System.IO.File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*HcTex.esp\r\n*BadTex.esp\r\n*DynDOLOD.esp\r\n");
        // Listed first = higher priority.
        System.IO.File.WriteAllText(Path.Combine(profile, "modlist.txt"),
            "# header\r\n+" + PgOutput + "\r\n+" + DynOutput + "\r\n+" + OcclusionOutput + "\r\n+TexHigh\r\n+TexLow\r\n+TexOther\r\n+ArcMod\r\n+BadArc\r\n");
        System.IO.File.WriteAllText(Path.Combine(profile, "Skyrim.ini"), "[Archive]\r\nsResourceArchiveList=\r\n");
        Svc = LoadOrderService.WithInstance(instance, 0, new UserConfigStore(Path.Combine(Root, "houseCARL.user.json")));
    }

    static void Put(string mods, string mod, string rel, byte[] bytes)
    {
        var p = Path.Combine(mods, mod, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllBytes(p, bytes);
    }

    public void Dispose()
    {
        Svc.Dispose();
        try { Directory.Delete(Root, true); } catch { /* temp cleanup best-effort */ }
    }
}
