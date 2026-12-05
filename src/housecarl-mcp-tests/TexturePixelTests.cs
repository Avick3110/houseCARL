using System.Buffers.Binary;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>TexturePixels on synthetic DDS bytes (#1525): each image's channel minimum, maximum and mean and its alpha
/// shares, exact, for each uncompressed format, BC1's one-bit alpha, a float format, a cube's faces and a mip under 4
/// texels; and the float image whose value no statistic can state.</summary>
[Trait("tier", "unit")]
public sealed class TexturePixelTests
{
    static IReadOnlyList<PixelStats> Measure(byte[] head, params byte[] data) => Facts(head, data).Images;

    static PixelFacts Facts(byte[] head, params byte[] data)
    {
        var file = head.Concat(data).ToArray();
        var (facts, why) = TexturePixels.Measure(file, TextureHeader.Read(file));
        return facts ?? throw new InvalidOperationException(why);
    }

    static void Channels(PixelStats s, float[] min, float[] max, double[] mean)
    {
        Assert.Equal(min, s.Min);
        Assert.Equal(max, s.Max);
        Assert.Equal(mean, s.Mean);
    }

    /// <summary>One texel of each uncompressed format: every channel's min, max and mean is the decoded texel, and
    /// alpha 255 counts as full.</summary>
    [Theory, MemberData(nameof(TextureDecodeTests.ByteFormats), MemberType = typeof(TextureDecodeTests))]
    public void AnUncompressedTexelsStatsAreItsDecodedChannels(string format, byte[] head, byte[] texel, byte[] rgba)
    {
        var facts = Facts(head, texel);
        var s = Assert.Single(facts.Images);
        Assert.Equal(format, TextureHeader.Read(head, head.Length + texel.Length).Format);
        var v = rgba.Select(b => (float)b).ToArray();
        Channels(s, v, v, v.Select(x => (double)x).ToArray());
        Assert.False(facts.Float);
        Assert.Equal((0d, rgba[3] == 255 ? 1d : 0d), (s.AlphaZeroShare, s.AlphaFullShare));
    }

    /// <summary>Four texels, alpha 0, 128, 255 and 255: min, max and mean per channel, and alpha shares that count only
    /// 0 and 255.</summary>
    [Fact]
    public void FourTexelsGiveEachChannelsMinMaxMeanAndTheAlphaShares()
    {
        var s = Assert.Single(Measure(TextureHeaderTests.Dds(2, 2, dxgi: 28),
            0, 10, 20, 0,
            255, 30, 40, 128,
            1, 50, 60, 255,
            2, 70, 80, 255));
        Channels(s, [0, 10, 20, 0], [255, 70, 80, 255], [64.5, 40, 50, 159.5]);
        Assert.Equal((0, 0, 2, 2), (s.Slice, s.Mip, s.Width, s.Height));
        Assert.Equal((0.25, 0.5), (s.AlphaZeroShare, s.AlphaFullShare));
    }

    /// <summary>A BC1 block in three-colour mode: index 3 is transparent black, index 1 opaque white; half each.</summary>
    [Fact]
    public void Bc1sOneBitAlphaIsCountedAtZeroAndFull()
    {
        // c0 = 0 <= c1 = 0xFFFF; rows 0-1 index 3, rows 2-3 index 1.
        var s = Assert.Single(Measure(TextureHeaderTests.Dds(4, 4, dxgi: 71), 0, 0, 0xff, 0xff, 0xff, 0xff, 0x55, 0x55));
        Channels(s, [0, 0, 0, 0], [255, 255, 255, 255], [127.5, 127.5, 127.5, 127.5]);
        Assert.Equal((0.5, 0.5), (s.AlphaZeroShare, s.AlphaFullShare));
    }

    /// <summary>R16G16B16A16_FLOAT: stats in the decoded float, and alpha 1.0 is full.</summary>
    [Fact]
    public void AFloatFormatsStatsAreInTheDecodedFloat()
    {
        var data = Halves(0.5f, 1f, 2f, -1f, 1.5f, 0f, 0f, 1f);
        var facts = Facts(TextureHeaderTests.Dds(2, 1, dxgi: 10), data);
        var s = Assert.Single(facts.Images);
        Assert.True(facts.Float);
        Channels(s, [0.5f, 0f, 0f, -1f], [1.5f, 1f, 2f, 1f], [1, 0.5, 1, 0]);
        Assert.Equal((0d, 0.5), (s.AlphaZeroShare, s.AlphaFullShare));
    }

    /// <summary>A float texel that is NaN or either infinity is refused in one sentence, not written as a number JSON
    /// cannot hold.</summary>
    [Theory]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(float.NaN)]
    public void AFloatImageHoldingANonFiniteValueIsRefused(float value) =>
        Assert.Equal(TexturePixels.NotFinite, Assert.Throws<InvalidOperationException>(
            () => Measure(TextureHeaderTests.Dds(1, 1, dxgi: 10), Halves(value, 0, 0, 1))).Message);

    /// <summary>A cube's six faces are six slices, each with its own facts.</summary>
    [Fact]
    public void ACubesFacesAreEachTheirOwnSlice()
    {
        var data = Enumerable.Range(0, 6).SelectMany(f => new byte[] { (byte)(10 * f), 0, 0, 255 }).ToArray();
        var stats = Measure(TextureHeaderTests.Dds(1, 1, dxgi: 28, cube: true), data);
        Assert.Equal(Enumerable.Range(0, 6), stats.Select(s => s.Slice));
        Assert.Equal(Enumerable.Range(0, 6).Select(f => 10f * f), stats.Select(s => s.Min[0]));
    }

    /// <summary>A BC mip under 4 texels counts only its own texels, not the block's padding.</summary>
    [Fact]
    public void AMipUnderFourTexelsCountsItsOwnTexels()
    {
        // BC4 4×4 with three mips: 4×4 of 10, 2×2 of 20, 1×1 of 30, each one 8-byte block.
        var stats = Measure(TextureHeaderTests.Dds(4, 4, mips: 3, dxgi: 80),
            10, 10, 0, 0, 0, 0, 0, 0, 20, 20, 0, 0, 0, 0, 0, 0, 30, 30, 0, 0, 0, 0, 0, 0);
        Assert.Equal([(0, 4, 4, 10f), (1, 2, 2, 20f), (2, 1, 1, 30f)], stats.Select(s => (s.Mip, s.Width, s.Height, s.Min[0])));
    }

    internal static byte[] Halves(params float[] v)
    {
        var b = new byte[v.Length * 2];
        for (int i = 0; i < v.Length; i++) BinaryPrimitives.WriteHalfLittleEndian(b.AsSpan(2 * i), (Half)v[i]);
        return b;
    }
}
