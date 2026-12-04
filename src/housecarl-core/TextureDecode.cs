using System.Buffers.Binary;
using System.Runtime.InteropServices;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;

namespace HousecarlCore;

// TextureDecode — a DDS file's pixels, from its bytes in memory, for the formats whose decode matches texconv; contract
// in docs/architecture/textures.md.

/// <summary>One decoded image of a texture: a slice (cube face or array item) at one mip level. Rgba8 holds four bytes a
/// texel (R, G, B, A) for an 8-bit-or-narrower format; RgbaFloat holds four floats a texel for a 16-bit or HDR format.
/// Exactly one is set. Channels are those of the DXGI format DirectXTex maps the file to, checked against texconv, not
/// the game (docs/architecture/textures.md).</summary>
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

    /// <summary>Why this texture's pixels are not read, as one sentence; null when they can be. Past the decode list, a
    /// shape Direct3D 11 would not load (a side over 16,384, more mips than reach 1×1, a BC side not a multiple of 4) is
    /// refused rather than decoded as no game would.</summary>
    public static string? Refusal(TextureHeader h)
    {
        if (h.HeaderKind is null) return "It is not a DDS texture, so it has no pixels to read.";
        if (h.Format is not { } format || !DecodeVerified.Contains(format))
            return $"Its format {h.Format ?? "is unknown and"} has no decode checked against texconv, so its pixels are not read.";
        if (h.Validity.Contains(TextureValidity.DataShort))
            return "It holds fewer bytes than its header's mip chain, so its pixels are not read.";
        if (h.Depth > 1) return "It is a volume texture, which has no decode checked against texconv, so its pixels are not read.";
        if (h.Validity.Contains(TextureValidity.SideOver16384))
            return "A side is over 16,384 px, past Direct3D 11's limit, so its pixels are not read.";
        if (FullChain(h.Width, h.Height) is var full && h.Mips > full)
            return $"Its header names {h.Mips} mips, past the full chain of {full}, so its pixels are not read.";
        if (h.Validity.Contains(TextureValidity.BcNotMultipleOf4))
            return "It is block-compressed with a side that is not a multiple of 4, so its pixels are not read.";
        return null;
    }

    /// <summary>The mips a chain from this size down to 1×1 holds.</summary>
    static int FullChain(int width, int height) => 32 - int.LeadingZeroCount(Math.Max(1, Math.Max(width, height)));

    /// <summary>Every image of the file, slice by slice and each slice's mips from the top, decoded one at a time as the
    /// caller asks for it. Throws with <see cref="Refusal"/>'s sentence when the pixels are not read.</summary>
    public static IEnumerable<DecodedImage> Decode(byte[] file, TextureHeader header)
    {
        if (Refusal(header) is { } why) throw new InvalidOperationException(why);
        return DecodeUnchecked(file, header);
    }

    /// <summary>Decode a file of any format with a decoder, checked against texconv or not: the R26 test's way in. Level
    /// sizes come from the header's own format, so the walk and the DataShort fact agree.</summary>
    internal static IEnumerable<DecodedImage> DecodeUnchecked(byte[] file, TextureHeader header)
    {
        var level = Formats[header.Format!];
        int at = header.HeaderBytes;
        for (int s = 0; s < header.Slices; s++)
            for (int m = 0; m < header.Mips; m++)
            {
                int w = Math.Max(1, header.Width >> m), h = Math.Max(1, header.Height >> m), size = header.LevelBytes(m)!.Value;
                var (rgba8, rgbaFloat) = level(new Level(file, at, size, w, h));
                yield return new DecodedImage(s, m, w, h, rgba8, rgbaFloat);
                at += size;
            }
    }

    /// <summary>One mip level's bytes in the file and its size in texels.</summary>
    readonly record struct Level(byte[] File, int At, int Size, int Width, int Height)
    {
        public ReadOnlySpan<byte> Bytes => File.AsSpan(At, Size);
        public MemoryStream Stream() => new(File, At, Size, writable: false);
    }

    static readonly Dictionary<string, Func<Level, (byte[]?, float[]?)>> Formats = new()
    {
        ["BC1_UNORM"] = Bc(CompressionFormat.Bc1WithAlpha),
        ["BC2_UNORM"] = Bc(CompressionFormat.Bc2),
        ["BC3_UNORM"] = Bc(CompressionFormat.Bc3),
        ["BC3_UNORM_SRGB"] = Bc(CompressionFormat.Bc3),
        ["BC4_UNORM"] = Bc(CompressionFormat.Bc4),
        ["BC5_UNORM"] = Bc(CompressionFormat.Bc5),
        ["BC6H_UF16"] = BcHdr(CompressionFormat.Bc6U),
        ["BC6H_SF16"] = BcHdr(CompressionFormat.Bc6S),
        ["BC7_UNORM"] = Bc(CompressionFormat.Bc7),
        ["BC7_UNORM_SRGB"] = Bc(CompressionFormat.Bc7),
        ["R16G16B16A16_FLOAT"] = Floats((s, o) => { for (int c = 0; c < 4; c++) o[c] = (float)BinaryPrimitives.ReadHalfLittleEndian(s[(2 * c)..]); }),
        ["R16G16B16A16_UNORM"] = Floats((s, o) => { for (int c = 0; c < 4; c++) o[c] = BinaryPrimitives.ReadUInt16LittleEndian(s[(2 * c)..]) * (1f / 65535f); }),
        ["R8G8B8A8_UNORM"] = l => (l.Bytes.ToArray(), null),
        ["B8G8R8A8_UNORM"] = Bytes((s, o) => { o[0] = s[2]; o[1] = s[1]; o[2] = s[0]; o[3] = s[3]; }),
        ["B8G8R8X8_UNORM"] = Bytes((s, o) => { o[0] = s[2]; o[1] = s[1]; o[2] = s[0]; o[3] = 255; }),
        ["R8G8B8"] = Bytes((s, o) => { o[0] = s[2]; o[1] = s[1]; o[2] = s[0]; o[3] = 255; }),
        ["B5G6R5_UNORM"] = Bytes((s, o) =>
        {
            int v = BinaryPrimitives.ReadUInt16LittleEndian(s);
            o[0] = Five(v >> 11); o[1] = Six(v >> 5 & 63); o[2] = Five(v & 31); o[3] = 255;
        }),
        ["X1R5G5B5"] = Bytes((s, o) =>
        {
            int v = BinaryPrimitives.ReadUInt16LittleEndian(s);
            o[0] = Five(v >> 10 & 31); o[1] = Five(v >> 5 & 31); o[2] = Five(v & 31); o[3] = 255;
        }),
        ["A8L8"] = Bytes((s, o) => { o[0] = s[0]; o[1] = s[1]; o[2] = 0; o[3] = 255; }),       // as R8G8_UNORM, DirectXTex's mapping
        ["R8_UNORM"] = Bytes((s, o) => { o[0] = s[0]; o[1] = 0; o[2] = 0; o[3] = 255; }),
    };

    // A 5- or 6-bit channel as 8 bits by repeating its high bits, as texconv expands them.
    static byte Five(int v) => (byte)(v << 3 | v >> 2);
    static byte Six(int v) => (byte)(v << 2 | v >> 4);

    // BCnEncoder leaves the channels BC4 and BC5 lack at 0 and alpha opaque (TextureDecodeTests).
    static Func<Level, (byte[]?, float[]?)> Bc(CompressionFormat format) => l =>
    {
        var texels = new BcDecoder().DecodeRaw(l.Stream(), l.Width, l.Height, format);
        return (MemoryMarshal.AsBytes(texels.AsSpan()).ToArray(), null);
    };

    static Func<Level, (byte[]?, float[]?)> BcHdr(CompressionFormat format) => l =>
    {
        var texels = new BcDecoder().DecodeRawHdr(l.Stream(), l.Width, l.Height, format);
        var rgba = new float[texels.Length * 4];
        for (int i = 0; i < texels.Length; i++)
        {
            rgba[4 * i] = texels[i].r; rgba[4 * i + 1] = texels[i].g; rgba[4 * i + 2] = texels[i].b; rgba[4 * i + 3] = 1f;
        }
        return (null, rgba);
    };

    delegate void Texel<T>(ReadOnlySpan<byte> source, Span<T> rgba);

    static Func<Level, (byte[]?, float[]?)> Bytes(Texel<byte> one) => l => (Texels(l, one), null);
    static Func<Level, (byte[]?, float[]?)> Floats(Texel<float> one) => l => (null, Texels(l, one));

    /// <summary>A level of uncompressed texels, rows unpadded, each widened to four channels.</summary>
    static T[] Texels<T>(Level l, Texel<T> one)
    {
        var src = l.Bytes;
        int n = l.Width * l.Height, stride = src.Length / n;
        var rgba = new T[n * 4];
        for (int i = 0; i < n; i++) one(src.Slice(i * stride, stride), rgba.AsSpan(i * 4, 4));
        return rgba;
    }
}
