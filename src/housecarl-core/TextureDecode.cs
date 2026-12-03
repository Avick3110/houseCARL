using System.Buffers.Binary;
using System.Runtime.InteropServices;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;

namespace HousecarlCore;

// TextureDecode — a DDS file's pixels, from its bytes in memory, for the formats whose decode matches texconv; contract
// in docs/architecture/textures.md.

/// <summary>One decoded image of a texture: a slice (cube face or array item) at one mip level. Rgba8 holds four bytes a
/// texel (R, G, B, A) for an 8-bit-or-narrower format; RgbaFloat holds four floats a texel for a 16-bit or HDR format.
/// Exactly one is set. Channels follow the DXGI format the game loads: a channel the format lacks is 0, a missing alpha
/// is opaque.</summary>
public sealed record DecodedImage(int Slice, int Mip, int Width, int Height, byte[]? Rgba8, float[]? RgbaFloat);

public static class TextureDecode
{
    /// <summary>The formats whose decode matched texconv's on the dev instance's files, every mip, within the tolerance
    /// DevInstanceTextureDecodeTests holds per format (R26). Pixel work on any other format is refused.</summary>
    public static readonly IReadOnlySet<string> DecodeVerified = new HashSet<string>
    {
        "BC1_UNORM", "BC2_UNORM", "BC3_UNORM", "BC3_UNORM_SRGB", "BC4_UNORM", "BC5_UNORM", "BC6H_UF16", "BC6H_SF16",
        "BC7_UNORM", "BC7_UNORM_SRGB", "R16G16B16A16_FLOAT", "R16G16B16A16_UNORM", "R8G8B8A8_UNORM", "B8G8R8A8_UNORM",
        "B8G8R8X8_UNORM", "R8G8B8", "B5G6R5_UNORM", "X1R5G5B5", "A8L8", "R8_UNORM",
    };

    /// <summary>Why this texture's pixels are not read, as one sentence; null when they can be.</summary>
    public static string? Refusal(TextureHeader h)
    {
        if (h.HeaderKind is null) return "It is not a DDS texture, so it has no pixels to read.";
        if (h.Format is not { } format || !DecodeVerified.Contains(format))
            return $"Its format {h.Format ?? h.LegacyFormat ?? "is unknown and"} has no decode checked against texconv, so its pixels are not read.";
        if (h.Validity.Contains(TextureValidity.DataShort))
            return "It holds fewer bytes than its header's mip chain, so its pixels are not read.";
        if (h.Depth > 1) return "It is a volume texture, which has no decode checked against texconv, so its pixels are not read.";
        return null;
    }

    /// <summary>Every image of the file, slice by slice and each slice's mips from the top, decoded one at a time as the
    /// caller asks for it. Throws with <see cref="Refusal"/>'s sentence when the pixels are not read.</summary>
    public static IEnumerable<DecodedImage> Decode(byte[] file, TextureHeader header)
    {
        if (Refusal(header) is { } why) throw new InvalidOperationException(why);
        return DecodeUnchecked(file, header);
    }

    /// <summary>Decode a file of any format with a decoder, checked against texconv or not: the R26 test's way in.</summary>
    internal static IEnumerable<DecodedImage> DecodeUnchecked(byte[] file, TextureHeader header)
    {
        var f = Formats[header.Format!];
        int slices = (header.Cubemap ? 6 : 1) * header.ArraySize;
        long at = header.HeaderBytes;
        for (int s = 0; s < slices; s++)
            for (int m = 0; m < header.Mips; m++)
            {
                int w = Math.Max(1, header.Width >> m), h = Math.Max(1, header.Height >> m);
                int size = f.LevelBytes(w, h);
                yield return f.Decode(file.AsMemory((int)at, size), w, h) with { Slice = s, Mip = m };
                at += size;
            }
    }

    /// <summary>How one format's level is laid out and decoded: 4×4 blocks of <c>Block</c> bytes, or rows of
    /// <c>Texel</c> bytes with no padding.</summary>
    sealed record Layout(int Block, int Texel, Func<ReadOnlyMemory<byte>, int, int, DecodedImage> Decode)
    {
        public int LevelBytes(int w, int h) => Block > 0 ? (w + 3) / 4 * ((h + 3) / 4) * Block : w * h * Texel;
    }

    static readonly Dictionary<string, Layout> Formats = new()
    {
        ["BC1_UNORM"] = Bc(CompressionFormat.Bc1WithAlpha, 8),
        ["BC2_UNORM"] = Bc(CompressionFormat.Bc2, 16),
        ["BC3_UNORM"] = Bc(CompressionFormat.Bc3, 16),
        ["BC3_UNORM_SRGB"] = Bc(CompressionFormat.Bc3, 16),
        ["BC4_UNORM"] = Bc(CompressionFormat.Bc4, 8),
        ["BC5_UNORM"] = Bc(CompressionFormat.Bc5, 16),
        ["BC6H_UF16"] = BcHdr(CompressionFormat.Bc6U),
        ["BC6H_SF16"] = BcHdr(CompressionFormat.Bc6S),
        ["BC7_UNORM"] = Bc(CompressionFormat.Bc7, 16),
        ["BC7_UNORM_SRGB"] = Bc(CompressionFormat.Bc7, 16),
        ["R16G16B16A16_FLOAT"] = Floats(8, (s, o) => { for (int c = 0; c < 4; c++) o[c] = (float)BinaryPrimitives.ReadHalfLittleEndian(s[(2 * c)..]); }),
        ["R16G16B16A16_UNORM"] = Floats(8, (s, o) => { for (int c = 0; c < 4; c++) o[c] = BinaryPrimitives.ReadUInt16LittleEndian(s[(2 * c)..]) * (1f / 65535f); }),
        ["R8G8B8A8_UNORM"] = Bytes(4, (s, o) => s.CopyTo(o)),
        ["B8G8R8A8_UNORM"] = Bytes(4, (s, o) => { o[0] = s[2]; o[1] = s[1]; o[2] = s[0]; o[3] = s[3]; }),
        ["B8G8R8X8_UNORM"] = Bytes(4, (s, o) => { o[0] = s[2]; o[1] = s[1]; o[2] = s[0]; o[3] = 255; }),
        ["R8G8B8"] = Bytes(3, (s, o) => { o[0] = s[2]; o[1] = s[1]; o[2] = s[0]; o[3] = 255; }),
        ["B5G6R5_UNORM"] = Bytes(2, (s, o) =>
        {
            int v = BinaryPrimitives.ReadUInt16LittleEndian(s);
            o[0] = Five(v >> 11); o[1] = Six(v >> 5 & 63); o[2] = Five(v & 31); o[3] = 255;
        }),
        ["X1R5G5B5"] = Bytes(2, (s, o) =>
        {
            int v = BinaryPrimitives.ReadUInt16LittleEndian(s);
            o[0] = Five(v >> 10 & 31); o[1] = Five(v >> 5 & 31); o[2] = Five(v & 31); o[3] = 255;
        }),
        ["A8L8"] = Bytes(2, (s, o) => { o[0] = s[0]; o[1] = s[1]; o[2] = 0; o[3] = 255; }),       // loaded as R8G8_UNORM
        ["R8_UNORM"] = Bytes(1, (s, o) => { o[0] = s[0]; o[1] = 0; o[2] = 0; o[3] = 255; }),
    };

    // A 5- or 6-bit channel as 8 bits by repeating its high bits, as texconv expands them.
    static byte Five(int v) => (byte)(v << 3 | v >> 2);
    static byte Six(int v) => (byte)(v << 2 | v >> 4);

    // BCnEncoder leaves the channels BC4 and BC5 lack at 0 and alpha opaque, as the game loads them (TextureDecodeTests).
    static Layout Bc(CompressionFormat format, int block) => new(block, 0, (data, w, h) =>
    {
        var texels = new BcDecoder().DecodeRaw(Stream(data), w, h, format);
        return new DecodedImage(0, 0, w, h, MemoryMarshal.AsBytes(texels.AsSpan()).ToArray(), null);
    });

    static Layout BcHdr(CompressionFormat format) => new(16, 0, (data, w, h) =>
    {
        var texels = new BcDecoder().DecodeRawHdr(Stream(data), w, h, format);
        var rgba = new float[texels.Length * 4];
        for (int i = 0; i < texels.Length; i++)
        {
            rgba[4 * i] = texels[i].r; rgba[4 * i + 1] = texels[i].g; rgba[4 * i + 2] = texels[i].b; rgba[4 * i + 3] = 1f;
        }
        return new DecodedImage(0, 0, w, h, null, rgba);
    });

    delegate void ByteTexel(ReadOnlySpan<byte> source, Span<byte> rgba);
    delegate void FloatTexel(ReadOnlySpan<byte> source, Span<float> rgba);

    static Layout Bytes(int texel, ByteTexel one) => new(0, texel, (data, w, h) =>
    {
        var src = data.Span;
        var rgba = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++) one(src.Slice(i * texel, texel), rgba.AsSpan(i * 4, 4));
        return new DecodedImage(0, 0, w, h, rgba, null);
    });

    static Layout Floats(int texel, FloatTexel one) => new(0, texel, (data, w, h) =>
    {
        var src = data.Span;
        var rgba = new float[w * h * 4];
        for (int i = 0; i < w * h; i++) one(src.Slice(i * texel, texel), rgba.AsSpan(i * 4, 4));
        return new DecodedImage(0, 0, w, h, null, rgba);
    });

    static MemoryStream Stream(ReadOnlyMemory<byte> data)
        => MemoryMarshal.TryGetArray(data, out var seg)
            ? new MemoryStream(seg.Array!, seg.Offset, seg.Count, writable: false)
            : new MemoryStream(data.ToArray(), writable: false);
}
