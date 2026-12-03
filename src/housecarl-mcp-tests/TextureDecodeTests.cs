using System.Buffers.Binary;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>TextureDecode on synthetic DDS bytes (#1504): each format's texel layout, the channels a format lacks, the
/// image order and sizes, and every refusal sentence. The check against texconv is DevInstanceTextureDecodeTests.</summary>
[Trait("tier", "unit")]
public sealed class TextureDecodeTests
{
    /// <summary>A header followed by <paramref name="data"/>, and its facts.</summary>
    static (byte[] File, TextureHeader Header) File(byte[] head, params byte[] data)
    {
        var file = head.Concat(data).ToArray();
        return (file, TextureHeader.Read(file));
    }

    static DecodedImage One(byte[] head, params byte[] data)
    {
        var (file, header) = File(head, data);
        return Assert.Single(TextureDecode.Decode(file, header));
    }

    static byte[] Dx10(uint dxgi, int w = 1, int h = 1) => TextureHeaderTests.Dds(w, h, dxgi: dxgi);
    static byte[] Masks(uint bits, uint r, uint g, uint b, uint a) => TextureHeaderTests.Dds(1, 1, masks: (bits, r, g, b, a));

    public static TheoryData<string, byte[], byte[], byte[]> ByteFormats() => new()
    {
        { "R8G8B8A8_UNORM", Dx10(28), [1, 2, 3, 4], [1, 2, 3, 4] },
        { "B8G8R8A8_UNORM", Dx10(87), [1, 2, 3, 4], [3, 2, 1, 4] },
        { "B8G8R8X8_UNORM", Dx10(88), [1, 2, 3, 4], [3, 2, 1, 255] },
        { "R8G8B8", Masks(24, 0xff0000, 0xff00, 0xff, 0), [1, 2, 3], [3, 2, 1, 255] },
        // 5- and 6-bit channels widen by repeating their high bits: 5-bit 3 is 24 and 6-bit 11 is 44 (rounding would
        // give 25 and 45).
        { "B5G6R5_UNORM", Dx10(85), U16(31 << 11 | 11 << 5 | 3), [255, 44, 24, 255] },
        { "X1R5G5B5", Masks(16, 0x7c00, 0x3e0, 0x1f, 0), U16(0x8000 | 3 << 10 | 31 << 5), [24, 255, 0, 255] },
        { "A8L8", Masks(16, 0xff, 0, 0, 0xff00), [10, 20], [10, 20, 0, 255] },
        { "R8_UNORM", Masks(8, 0xff, 0, 0, 0), [7], [7, 0, 0, 255] },
    };

    [Theory, MemberData(nameof(ByteFormats))]
    public void AnEightBitFormatDecodesToItsChannelsAsTheGameLoadsThem(string format, byte[] head, byte[] texel, byte[] rgba)
    {
        var image = One(head, texel);
        Assert.Equal(format, TextureHeader.Read(head, head.Length + texel.Length).Format);
        Assert.Equal(rgba, image.Rgba8);
        Assert.Null(image.RgbaFloat);
    }

    [Fact]
    public void AHalfFloatFormatDecodesToFloats()
    {
        var data = new byte[8];
        float[] want = [0.5f, 1f, 2f, -1f];
        for (int c = 0; c < 4; c++) BinaryPrimitives.WriteHalfLittleEndian(data.AsSpan(2 * c), (Half)want[c]);
        var image = One(Dx10(10), data);
        Assert.Equal(want, image.RgbaFloat);
        Assert.Null(image.Rgba8);
    }

    [Fact]
    public void ASixteenBitUnormFormatDecodesToFloatsFromZeroToOne()
    {
        var data = new byte[8];
        ushort[] raw = [0, 65535, 32768, 1];
        for (int c = 0; c < 4; c++) BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2 * c), raw[c]);
        var f = One(Dx10(11), data).RgbaFloat!;
        Assert.Equal(0f, f[0]);
        Assert.Equal(1f, f[1], 1e-6f);
        Assert.Equal(32768 / 65535f, f[2], 1e-6f);
        Assert.Equal(1 / 65535f, f[3], 1e-9f);
    }

    [Fact]
    public void ABc1BlockInThreeColourModeDecodesIndexThreeAsTransparentBlack()
    {
        // c0 = 0 <= c1 = 0xFFFF selects three colours plus transparent black; every index is 3.
        var image = One(Dx10(71, 4, 4), 0, 0, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff);
        Assert.All(image.Rgba8!.Chunk(4), t => Assert.Equal(new byte[] { 0, 0, 0, 0 }, t));
    }

    [Fact]
    public void ABc4BlockFillsRedOnlyAndIsOpaque()
    {
        var image = One(Dx10(80, 4, 4), 200, 100, 0, 0, 0, 0, 0, 0);
        Assert.All(image.Rgba8!.Chunk(4), t => Assert.Equal(new byte[] { 200, 0, 0, 255 }, t));
    }

    [Fact]
    public void ABc5BlockFillsRedAndGreenAndIsOpaque()
    {
        var image = One(Dx10(83, 4, 4), 200, 100, 0, 0, 0, 0, 0, 0, 50, 10, 0, 0, 0, 0, 0, 0);
        Assert.All(image.Rgba8!.Chunk(4), t => Assert.Equal(new byte[] { 200, 50, 0, 255 }, t));
    }

    // One 4×4 block per format; each expected texel is texconv's decode of that block.
    static readonly byte[] Bc2Block = [0x10, 0x32, 0x54, 0x76, 0x98, 0xba, 0xdc, 0xfe, 0x1f, 0, 0, 0, 0, 0, 0, 0];  // alpha 0, 17 … 255; blue
    static readonly byte[] Bc3Block = [200, 100, 0, 0, 0, 0, 0, 0, 0, 0xf8, 0, 0, 0, 0, 0, 0];                    // alpha 200; red
    static readonly byte[] Bc7Block = [0xc0, 0x3f, 0, 0x04, 0, 0, 0x80, 0x80, 0, 0, 0, 0, 0, 0, 0, 0];             // mode 6, endpoint 0
    static readonly byte[] Bc6Block = [0xe3, 0x7f, 0, 0, 0xf8, 0x1f, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];                // mode 11, red 0x3FF

    static byte[] Texels(Func<int, byte[]> texel) => [.. Enumerable.Range(0, 16).SelectMany(texel)];

    public static TheoryData<uint, int, byte[], byte[]> BcBlocks() => new()
    {
        { 74, 4, Bc2Block, Texels(i => [0, 0, 255, (byte)(17 * i)]) },
        { 77, 4, Bc3Block, Texels(_ => [255, 0, 0, 200]) },
        { 78, 4, Bc3Block, Texels(_ => [255, 0, 0, 200]) },
        { 98, 4, Bc7Block, Texels(_ => [255, 65, 1, 129]) },
        { 99, 4, Bc7Block, Texels(_ => [255, 65, 1, 129]) },
        // BC4 8×4, two blocks (red 200, then 100): BC5's decoder would read them as one block's red and green.
        { 80, 8, [200, 200, 0, 0, 0, 0, 0, 0, 100, 100, 0, 0, 0, 0, 0, 0],
            [.. Enumerable.Range(0, 32).SelectMany(i => new byte[] { (byte)(i % 8 < 4 ? 200 : 100), 0, 0, 255 })] },
    };

    [Theory, MemberData(nameof(BcBlocks))]
    public void ABlockCompressedFormatDecodesAsTexconvDoes(uint dxgi, int width, byte[] block, byte[] rgba)
    {
        var image = One(Dx10(dxgi, width, 4), block);
        Assert.Equal(rgba, image.Rgba8);
        Assert.Null(image.RgbaFloat);
    }

    // texconv: unsigned 0x3FF is the largest half, 65504; signed 0x3FF is -1, which BC6H widens to -93 × 2^-24.
    [Theory]
    [InlineData(95u, 65504f)]
    [InlineData(96u, -93f / (1 << 24))]
    public void ABc6hBlockDecodesToFloatsWithAnOpaqueAlpha(uint dxgi, float red)
    {
        var image = One(Dx10(dxgi, 4, 4), Bc6Block);
        Assert.Equal(64, image.RgbaFloat!.Length);
        Assert.All(image.RgbaFloat.Chunk(4), t => Assert.Equal([red, 0f, 0f, 1f], t));
        Assert.Null(image.Rgba8);
    }

    [Fact]
    public void ImagesComeSliceBySliceWithEachSlicesMipsFromTheTop()
    {
        // A 2×2 cube with two mips: per face 4 + 1 texels, each texel's red the image's own number.
        var head = TextureHeaderTests.Dds(2, 2, mips: 2, dxgi: 28, cube: true);
        var data = new List<byte>();
        for (int n = 0; n < 12; n++)
            for (int t = 0; t < (n % 2 == 0 ? 4 : 1); t++) data.AddRange([(byte)n, 0, 0, 255]);
        var (file, header) = File(head, [.. data]);
        var images = TextureDecode.Decode(file, header).ToList();
        Assert.Equal(12, images.Count);
        for (int n = 0; n < 12; n++)
        {
            Assert.Equal((n / 2, n % 2), (images[n].Slice, images[n].Mip));
            Assert.Equal(n % 2 == 0 ? 2 : 1, images[n].Width);
            Assert.All(images[n].Rgba8!.Chunk(4), t => Assert.Equal(n, t[0]));
        }
    }

    [Fact]
    public void ANonSquareImageKeepsItsWidthAndHeight()
    {
        // 2 wide, 1 high, two mips: 2×1 then 1×1; each texel's red its column.
        var (file, header) = File(TextureHeaderTests.Dds(2, 1, mips: 2, dxgi: 28), 0, 0, 0, 255, 1, 0, 0, 255, 9, 0, 0, 255);
        var images = TextureDecode.Decode(file, header).ToList();
        Assert.Equal([(2, 1, 8), (1, 1, 4)], images.Select(i => (i.Width, i.Height, i.Rgba8!.Length)));
        Assert.Equal([0, 1], images[0].Rgba8!.Chunk(4).Select(t => (int)t[0]));
    }

    [Fact]
    public void AnArraysItemsAreItsSlices()
    {
        var (file, header) = File(TextureHeaderTests.Dds(1, 1, dxgi: 28, arraySize: 2), 1, 0, 0, 255, 2, 0, 0, 255);
        Assert.Equal([1, 2], TextureDecode.Decode(file, header).Select(i => (int)i.Rgba8![0]));
    }

    [Fact]
    public void ABlockCompressedMipUnderFourTexelsTakesOneWholeBlock()
    {
        // BC4 4×4 with three mips: 4×4, 2×2 and 1×1 each fill one 8-byte block.
        var (file, header) = File(TextureHeaderTests.Dds(4, 4, mips: 3, dxgi: 80),
            10, 10, 0, 0, 0, 0, 0, 0, 20, 20, 0, 0, 0, 0, 0, 0, 30, 30, 0, 0, 0, 0, 0, 0);
        var images = TextureDecode.Decode(file, header).ToList();
        Assert.Equal([(4, 16, 10), (2, 4, 20), (1, 1, 30)], images.Select(i => (i.Width, i.Rgba8!.Length / 4, (int)i.Rgba8[0])));
    }

    [Fact]
    public void EveryVerifiedFormatHasADecoder()
    {
        // A 4×4 header for every format the header reader names: each DXGI number, and the masks of those with none.
        var heads = Enumerable.Range(0, 256).Select(n => Dx10((uint)n, 4, 4))
            .Concat([TextureHeaderTests.Dds(4, 4, masks: (24, 0xff0000, 0xff00, 0xff, 0)),
                TextureHeaderTests.Dds(4, 4, masks: (16, 0x7c00, 0x3e0, 0x1f, 0)),
                TextureHeaderTests.Dds(4, 4, masks: (16, 0xff, 0, 0, 0xff00))]);
        var byName = new Dictionary<string, byte[]>();
        foreach (var head in heads)
            if (TextureHeader.Read(head, long.MaxValue).Format is { } name) byName.TryAdd(name, head);
        foreach (var format in TextureDecode.DecodeVerified)
        {
            Assert.True(byName.TryGetValue(format, out var head), $"{format} is no format the header reader names");
            var (file, header) = File(head, new byte[256]);
            var image = Assert.Single(TextureDecode.Decode(file, header));
            Assert.Equal((4, 4), (image.Width, image.Height));
        }
    }

    public static TheoryData<byte[], string> Refused() => new()
    {
        { "not a texture"u8.ToArray(), "It is not a DDS texture, so it has no pixels to read." },
        { Dx10(24).Concat(new byte[4]).ToArray(), "Its format R10G10B10A2_UNORM has no decode checked against texconv, so its pixels are not read." },
        { Masks(16, 0x1, 0x2, 0x4, 0).Concat(new byte[2]).ToArray(), "Its format is unknown and has no decode checked against texconv, so its pixels are not read." },
        { Dx10(98, 4, 4), "It holds fewer bytes than its header's mip chain, so its pixels are not read." },
        { TextureHeaderTests.Dds(1, 1, dxgi: 28, depth: 2).Concat(new byte[8]).ToArray(), "It is a volume texture, which has no decode checked against texconv, so its pixels are not read." },
        // Carried from step 4's review (#1507): what the decode does not take, each with the bytes its chain needs.
        { TextureHeaderTests.Dds(16392, 4, fourCc: "DXT1").Concat(new byte[4098 * 8]).ToArray(), "A side is over 16,384 px, past Direct3D 11's limit, so its pixels are not read." },
        { TextureHeaderTests.Dds(4, 4, mips: 5, fourCc: "DXT1").Concat(new byte[5 * 8]).ToArray(), "Its header names 5 mips, past the full chain of 3, so its pixels are not read." },
        { TextureHeaderTests.Dds(6, 6, fourCc: "DXT1").Concat(new byte[4 * 8]).ToArray(), "It is block-compressed with a side that is not a multiple of 4, so its pixels are not read." },
    };

    [Theory, MemberData(nameof(Refused))]
    public void ATextureWhosePixelsAreNotReadIsRefusedInOneSentence(byte[] file, string sentence)
    {
        var header = TextureHeader.Read(file);
        Assert.Equal(sentence, TextureDecode.Refusal(header));
        Assert.Equal(sentence, Assert.Throws<InvalidOperationException>(() => TextureDecode.Decode(file, header).ToList()).Message);
    }

    static byte[] U16(int v) => [(byte)v, (byte)(v >> 8)];
}
