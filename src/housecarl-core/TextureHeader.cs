using System.Buffers.Binary;

namespace HousecarlCore;

// TextureHeader — what a DDS file's header states and the VRAM its whole chain takes, from its bytes alone; contract in
// docs/architecture/textures.md.

/// <summary>Which header a DDS file carries: the legacy DirectDraw one, or that one followed by the DX10 extension.</summary>
public enum DdsHeaderKind { Legacy, Dx10 }

/// <summary>How far the mip chain goes: to 1×1, vanilla-complete, or short of that (docs/architecture/textures.md).</summary>
public enum MipChain { Full, VanillaComplete, Truncated }

/// <summary>The alpha the format can store: none, one bit (BC1, 5:5:5:1), or a full channel.</summary>
public enum AlphaStorage { None, OneBit, Full }

/// <summary>A header fact about whether the file is a usable texture; what each does in game is unsettled.</summary>
public enum TextureValidity
{
    ZeroBytes,
    NotDds,                // no "DDS " magic, a header size field not 124, or fewer bytes than its own header
    DataShort,             // fewer bytes than the header's mip chain needs
    BcNotMultipleOf4,      // a block-compressed top level whose side is not a multiple of 4
    SideOver16384,
    NifScanUnsupported,    // a format NifScan says SSE does not support (texture-slots.json)
    UnknownFormat,         // a pixel format this reader does not name; no VRAM figure
}

/// <summary>The facts one DDS file's header states. Format is the DXGI name Microsoft maps the file's format to, or the
/// D3D9 name where Microsoft lists no DXGI format; LegacyFormat is the D3D9 name of a legacy header's format.
/// VramBytes is the whole chain in memory: every mip, each volume level at its own depth, × faces × array slices;
/// VramInferred marks a format with no DXGI equivalent, whose in-memory size is an inference.</summary>
public sealed record TextureHeader(
    long Bytes,
    DdsHeaderKind? HeaderKind,
    string? Format,
    string? LegacyFormat,
    int Width,
    int Height,
    int Depth,
    int ArraySize,
    int Mips,
    bool Cubemap,
    bool Srgb,
    AlphaStorage? Alpha,
    long? VramBytes,
    bool VramInferred,
    IReadOnlyList<TextureValidity> Validity)
{
    /// <summary>The most bytes a header takes (magic, header, DX10 extension): what a loose read needs.</summary>
    public const int HeadLength = 148;

    const int LegacyLength = 128;
    const int MaxSide = 16384;

    static readonly HashSet<string> NifScanUnsupported = new(TextureSlotTable.Shipped.NifScanUnsupported);

    /// <summary>The header's own length: 148 with the DX10 extension, 128 without, 0 when not a DDS.</summary>
    public int HeaderBytes => HeaderKind switch { DdsHeaderKind.Dx10 => HeadLength, DdsHeaderKind.Legacy => LegacyLength, _ => 0 };

    /// <summary>How far the mip chain goes; null when not a DDS.</summary>
    public MipChain? Chain => HeaderKind is null ? null : ChainOf(Width, Height, Mips);

    /// <summary>The facts of a whole file's bytes (a BSA entry as read, decompressed).</summary>
    public static TextureHeader Read(byte[] file) => Read(file, file.LongLength);

    /// <summary>The facts from the first bytes of a file (<see cref="HeadLength"/> are enough) and its whole length.</summary>
    public static TextureHeader Read(ReadOnlySpan<byte> head, long length)
    {
        if (length == 0) return Unread(length, TextureValidity.ZeroBytes);
        if (head.Length < LegacyLength || !head[..4].SequenceEqual("DDS "u8) || U32(head, 4) != 124)
            return Unread(length, TextureValidity.NotDds);

        uint height = U32(head, 12), width = U32(head, 16), depthField = U32(head, 24), mipField = U32(head, 28);
        uint pfFlags = U32(head, 80), fourCc = U32(head, 84), caps2 = U32(head, 112);
        bool dx10 = (pfFlags & 0x4) != 0 && fourCc == FourCc("DX10");
        if (dx10 && head.Length < HeadLength) return Unread(length, TextureValidity.NotDds);

        DdsFormat? fmt;
        string? legacyName = null;
        bool cube, volume;
        uint arraySize = 1;
        if (dx10)
        {
            uint dxgi = U32(head, 128), dimension = U32(head, 132), misc = U32(head, 136);
            arraySize = Math.Max(1, U32(head, 140));
            fmt = Dxgi.GetValueOrDefault(dxgi);
            cube = (misc & 0x4) != 0;
            volume = dimension == 4;
        }
        else
        {
            (legacyName, fmt) = Legacy(head, pfFlags, fourCc);
            cube = (caps2 & 0x200) != 0;
            volume = (caps2 & 0x200000) != 0;
        }

        int w = (int)Math.Min(width, int.MaxValue), h = (int)Math.Min(height, int.MaxValue);
        int depth = volume ? (int)Math.Clamp(depthField, 1u, (uint)int.MaxValue) : 1;
        int mips = (int)Math.Clamp(mipField, 1u, 64u);
        int headerBytes = dx10 ? HeadLength : LegacyLength;
        int faces = cube ? 6 : 1;
        long slices = (long)faces * arraySize;

        var validity = new List<TextureValidity>();
        long? vram = null;
        if (fmt is null) validity.Add(TextureValidity.UnknownFormat);
        else
        {
            vram = ChainBytes(fmt, w, h, depth, mips, fmt.MemoryBits) * slices;
            long onDisk = fmt.FileBits == fmt.MemoryBits ? vram.Value : ChainBytes(fmt, w, h, depth, mips, fmt.FileBits) * slices;
            if (onDisk > length - headerBytes) validity.Add(TextureValidity.DataShort);
            if (fmt.BlockBytes > 0 && (w % 4 != 0 || h % 4 != 0)) validity.Add(TextureValidity.BcNotMultipleOf4);
            if (NifScanUnsupported.Contains(fmt.Name)) validity.Add(TextureValidity.NifScanUnsupported);
        }
        if (w > MaxSide || h > MaxSide) validity.Add(TextureValidity.SideOver16384);

        return new TextureHeader(length, dx10 ? DdsHeaderKind.Dx10 : DdsHeaderKind.Legacy,
            fmt?.Name, legacyName, w, h, depth, (int)arraySize, mips,
            cube, fmt?.Srgb ?? false, fmt?.Alpha, vram, fmt?.NoDxgi ?? false, validity);
    }

    /// <summary>Faces × array items: the images each mip level has.</summary>
    public int Slices => (Cubemap ? 6 : 1) * ArraySize;

    /// <summary>The bytes one slice's mip level of <see cref="Format"/> takes in the file (a 2D level); null for a
    /// format this reader does not name.</summary>
    internal int? LevelBytes(int mip) => Format is { } name && ByName.TryGetValue(name, out var f)
        ? (int)ChainBytes(f, Math.Max(1, Width >> mip), Math.Max(1, Height >> mip), 1, 1, f.FileBits)
        : null;

    static TextureHeader Unread(long length, TextureValidity why)
        => new(length, null, null, null, 0, 0, 0, 0, 0, false, false, null, null, false, [why]);

    /// <summary>Full when the chain reaches 1×1; vanilla-complete when its mip count is at least log2 of the shorter side.</summary>
    static MipChain ChainOf(int w, int h, int mips)
    {
        int full = FullMips(w, h);
        int vanilla = Log2(Math.Max(Math.Min(w, h), 1));
        return mips >= full ? MipChain.Full : mips >= vanilla ? MipChain.VanillaComplete : MipChain.Truncated;
    }

    static int Log2(int v) => 31 - int.LeadingZeroCount(v);

    /// <summary>The mips a chain from this size down to 1×1 holds.</summary>
    internal static int FullMips(int w, int h) => Log2(Math.Max(Math.Max(w, h), 1)) + 1;

    /// <summary>One slice's bytes over the chain: 4×4 blocks for BC (a level under 4 pads to one block), rows unpadded
    /// otherwise, at <paramref name="bits"/> per texel.</summary>
    static long ChainBytes(DdsFormat f, int w, int h, int d, int mips, int bits)
    {
        long total = 0;
        for (int i = 0; i < mips; i++)
        {
            long mw = Math.Max(1, w >> i), mh = Math.Max(1, h >> i), md = Math.Max(1, d >> i);
            total += md * (f.BlockBytes > 0
                ? ((mw + 3) / 4) * ((mh + 3) / 4) * f.BlockBytes
                : (mw * bits + 7) / 8 * mh);
        }
        return total;
    }

    static uint U32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);

    static uint FourCc(string s) => (uint)(s[0] | s[1] << 8 | s[2] << 16 | s[3] << 24);

    /// <summary>A pixel format: its name, the bytes of one 4×4 block (0 when not block-compressed), bits per texel on
    /// disk and in memory, its alpha, whether it is sRGB, and whether Microsoft maps it to no DXGI format.</summary>
    sealed record DdsFormat(string Name, int BlockBytes, int FileBits, int MemoryBits, AlphaStorage Alpha,
        bool Srgb = false, bool NoDxgi = false);

    static DdsFormat Bc(string name, int block, AlphaStorage alpha, bool srgb = false) => new(name, block, 0, 0, alpha, srgb);
    static DdsFormat Raw(string name, int bits, AlphaStorage alpha, bool srgb = false) => new(name, 0, bits, bits, alpha, srgb);
    static DdsFormat NoDxgi(string name, int fileBits, int memoryBits, AlphaStorage alpha) => new(name, 0, fileBits, memoryBits, alpha, NoDxgi: true);

    // DXGI formats by number (dxgiformat.h), those a DDS for SE is known to carry plus their common neighbours.
    static readonly Dictionary<uint, DdsFormat> Dxgi = new()
    {
        [2] = Raw("R32G32B32A32_FLOAT", 128, AlphaStorage.Full),
        [10] = Raw("R16G16B16A16_FLOAT", 64, AlphaStorage.Full),
        [11] = Raw("R16G16B16A16_UNORM", 64, AlphaStorage.Full),
        [24] = Raw("R10G10B10A2_UNORM", 32, AlphaStorage.Full),
        [28] = Raw("R8G8B8A8_UNORM", 32, AlphaStorage.Full),
        [29] = Raw("R8G8B8A8_UNORM_SRGB", 32, AlphaStorage.Full, srgb: true),
        [34] = Raw("R16G16_FLOAT", 32, AlphaStorage.None),
        [35] = Raw("R16G16_UNORM", 32, AlphaStorage.None),
        [41] = Raw("R32_FLOAT", 32, AlphaStorage.None),
        [49] = Raw("R8G8_UNORM", 16, AlphaStorage.None),
        [54] = Raw("R16_FLOAT", 16, AlphaStorage.None),
        [56] = Raw("R16_UNORM", 16, AlphaStorage.None),
        [61] = Raw("R8_UNORM", 8, AlphaStorage.None),
        [65] = Raw("A8_UNORM", 8, AlphaStorage.Full),
        [71] = Bc("BC1_UNORM", 8, AlphaStorage.OneBit),
        [72] = Bc("BC1_UNORM_SRGB", 8, AlphaStorage.OneBit, srgb: true),
        [74] = Bc("BC2_UNORM", 16, AlphaStorage.Full),
        [75] = Bc("BC2_UNORM_SRGB", 16, AlphaStorage.Full, srgb: true),
        [77] = Bc("BC3_UNORM", 16, AlphaStorage.Full),
        [78] = Bc("BC3_UNORM_SRGB", 16, AlphaStorage.Full, srgb: true),
        [80] = Bc("BC4_UNORM", 8, AlphaStorage.None),
        [81] = Bc("BC4_SNORM", 8, AlphaStorage.None),
        [83] = Bc("BC5_UNORM", 16, AlphaStorage.None),
        [84] = Bc("BC5_SNORM", 16, AlphaStorage.None),
        [85] = Raw("B5G6R5_UNORM", 16, AlphaStorage.None),
        [86] = Raw("B5G5R5A1_UNORM", 16, AlphaStorage.OneBit),
        [87] = Raw("B8G8R8A8_UNORM", 32, AlphaStorage.Full),
        [88] = Raw("B8G8R8X8_UNORM", 32, AlphaStorage.None),
        [91] = Raw("B8G8R8A8_UNORM_SRGB", 32, AlphaStorage.Full, srgb: true),
        [93] = Raw("B8G8R8X8_UNORM_SRGB", 32, AlphaStorage.None, srgb: true),
        [95] = Bc("BC6H_UF16", 16, AlphaStorage.None),
        [96] = Bc("BC6H_SF16", 16, AlphaStorage.None),
        [98] = Bc("BC7_UNORM", 16, AlphaStorage.Full),
        [99] = Bc("BC7_UNORM_SRGB", 16, AlphaStorage.Full, srgb: true),
        [115] = Raw("B4G4R4A4_UNORM", 16, AlphaStorage.Full),
    };

    // Legacy FourCC codes to their DXGI formats (Microsoft's legacy-formats page; DXT2 and DXT4 are premultiplied 3 and 5).
    static readonly Dictionary<uint, (string Legacy, uint Dxgi)> LegacyFourCc = new()
    {
        [FourCc("DXT1")] = ("DXT1", 71), [FourCc("DXT2")] = ("DXT2", 74), [FourCc("DXT3")] = ("DXT3", 74),
        [FourCc("DXT4")] = ("DXT4", 77), [FourCc("DXT5")] = ("DXT5", 77),
        [FourCc("ATI1")] = ("ATI1", 80), [FourCc("BC4U")] = ("BC4U", 80), [FourCc("BC4S")] = ("BC4S", 81),
        [FourCc("ATI2")] = ("ATI2", 83), [FourCc("BC5U")] = ("BC5U", 83), [FourCc("BC5S")] = ("BC5S", 84),
        [36] = ("A16B16G16R16", 11), [111] = ("R16F", 54), [112] = ("G16R16F", 34), [113] = ("A16B16G16R16F", 10),
        [114] = ("R32F", 41), [116] = ("A32B32G32R32F", 2),
    };

    // Legacy uncompressed formats by bit count and RGBA masks, with Microsoft's DXGI mapping; "none" where it lists none.
    static readonly (string Legacy, uint Bits, uint R, uint G, uint B, uint A, DdsFormat Format)[] LegacyMasks =
    [
        ("A8R8G8B8", 32, 0xff0000, 0xff00, 0xff, 0xff000000, Dxgi[87]),
        ("X8R8G8B8", 32, 0xff0000, 0xff00, 0xff, 0, Dxgi[88]),
        ("A8B8G8R8", 32, 0xff, 0xff00, 0xff0000, 0xff000000, Dxgi[28]),
        ("X8B8G8R8", 32, 0xff, 0xff00, 0xff0000, 0, NoDxgi("X8B8G8R8", 32, 32, AlphaStorage.None)),
        ("A2B10G10R10", 32, 0x3ff, 0xffc00, 0x3ff00000, 0xc0000000, Dxgi[24]),
        ("G16R16", 32, 0xffff, 0xffff0000, 0, 0, Dxgi[35]),
        ("R8G8B8", 24, 0xff0000, 0xff00, 0xff, 0, NoDxgi("R8G8B8", 24, 32, AlphaStorage.None)),
        ("R5G6B5", 16, 0xf800, 0x7e0, 0x1f, 0, Dxgi[85]),
        ("A1R5G5B5", 16, 0x7c00, 0x3e0, 0x1f, 0x8000, Dxgi[86]),
        ("X1R5G5B5", 16, 0x7c00, 0x3e0, 0x1f, 0, NoDxgi("X1R5G5B5", 16, 16, AlphaStorage.None)),
        ("A4R4G4B4", 16, 0xf00, 0xf0, 0xf, 0xf000, Dxgi[115]),
        ("A8L8", 16, 0xff, 0, 0, 0xff00, NoDxgi("A8L8", 16, 16, AlphaStorage.Full)),
        ("L16", 16, 0xffff, 0, 0, 0, Dxgi[56]),
        ("L8", 8, 0xff, 0, 0, 0, Dxgi[61]),
        ("A8", 8, 0, 0, 0, 0xff, Dxgi[65]),
    ];

    // Every format by its name, which is unique (a second format under one name throws here).
    static readonly Dictionary<string, DdsFormat> ByName =
        Dxgi.Values.Concat(LegacyMasks.Select(m => m.Format)).Distinct().ToDictionary(f => f.Name);

    /// <summary>A legacy header's D3D9 format name and its format, by FourCC or by bit count and masks.</summary>
    static (string? Legacy, DdsFormat? Format) Legacy(ReadOnlySpan<byte> head, uint pfFlags, uint fourCc)
    {
        if ((pfFlags & 0x4) != 0)
            return LegacyFourCc.TryGetValue(fourCc, out var f) ? (f.Legacy, Dxgi[f.Dxgi]) : (null, null);
        uint bits = U32(head, 88), r = U32(head, 92), g = U32(head, 96), b = U32(head, 100);
        uint a = (pfFlags & 0x3) != 0 ? U32(head, 104) : 0;                      // ALPHAPIXELS or ALPHA: the mask counts
        foreach (var m in LegacyMasks)
            if (m.Bits == bits && m.R == r && m.G == g && m.B == b && m.A == a) return (m.Legacy, m.Format);
        return (null, null);
    }
}
