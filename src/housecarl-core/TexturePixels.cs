namespace HousecarlCore;

// TexturePixels — one texture copy's channel statistics per slice and mip, counted while each image is decoded; no
// image outlives its own pass (a drawing caller keeps only what it draws). Contract in docs/architecture/textures.md, Pixel facts.

/// <summary>One decoded image's channel facts: its slice, mip and size; per channel (R, G, B, A) the lowest, highest and
/// mean value in the decoded unit (0-255, or the decoded float when its copy's <see cref="PixelFacts.Float"/>); and the
/// share of its texels whose alpha is 0 and whose alpha is full (255, or 1.0 for a float image).</summary>
public sealed record PixelStats(int Slice, int Mip, int Width, int Height,
                                float[] Min, float[] Max, double[] Mean, double AlphaZeroShare, double AlphaFullShare);

/// <summary>One copy's facts: whether it decodes to floats, and one entry per image counted (none when no counted mip is
/// in its chain).</summary>
public sealed record PixelFacts(bool Float, IReadOnlyList<PixelStats> Images);

public static class TexturePixels
{
    /// <summary>The facts of every image whose mip <paramref name="mip"/> takes (null: every mip), in
    /// <see cref="TextureDecode.Decode"/>'s order; or, with no facts, why not: <see cref="TextureDecode.Refusal"/>'s
    /// sentence, or <see cref="NotFinite"/> when any float image, counted or not, holds a value no statistic can state.
    /// <paramref name="each"/> sees every decoded image, counted or not, so a caller drawing it decodes nothing twice.</summary>
    public static (PixelFacts? Facts, string? Refusal) Measure(byte[] file, TextureHeader header, Action<DecodedImage>? each = null,
                                                               Func<int, bool>? mip = null)
    {
        if (TextureDecode.Refusal(header) is { } why) return (null, why);
        var stats = new List<PixelStats>();
        bool? isFloat = null;
        foreach (var img in TextureDecode.Decode(file, header))
        {
            each?.Invoke(img);
            isFloat ??= img.Rgba8 is null;     // the format sets it, so the first image speaks for every one
            bool counted = mip?.Invoke(img.Mip) != false;
            if (img.Rgba8 is { } b) { if (counted) stats.Add(Bytes(img, b)); }
            else if (Floats(img, img.RgbaFloat!) is not { } f) return (null, NotFinite);
            else if (counted) stats.Add(f);
        }
        return (new PixelFacts(isFloat == true, stats), null);
    }

    /// <summary>The sentence a copy whose float pixels hold NaN or an infinity gets instead of its facts.</summary>
    public const string NotFinite = "Its pixels hold a value that is not a finite number (NaN or an infinity), which no minimum, maximum or mean can state, so its pixel facts are not given.";

    static PixelStats Bytes(DecodedImage img, byte[] px)
    {
        int[] min = [255, 255, 255, 255], max = new int[4];
        var sum = new long[4];
        long zero = 0, full = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            for (int c = 0; c < 4; c++)
            {
                int v = px[i + c];
                if (v < min[c]) min[c] = v;
                if (v > max[c]) max[c] = v;
                sum[c] += v;
            }
            if (px[i + 3] == 0) zero++;
            else if (px[i + 3] == 255) full++;
        }
        long n = px.Length / 4;
        return new PixelStats(img.Slice, img.Mip, img.Width, img.Height,
            min.Select(v => (float)v).ToArray(), max.Select(v => (float)v).ToArray(),
            sum.Select(s => (double)s / n).ToArray(), (double)zero / n, (double)full / n);
    }

    /// <summary>A float image's facts; null when a value is NaN or an infinity.</summary>
    static PixelStats? Floats(DecodedImage img, float[] px)
    {
        float[] min = [float.MaxValue, float.MaxValue, float.MaxValue, float.MaxValue],
                max = [float.MinValue, float.MinValue, float.MinValue, float.MinValue];
        var sum = new double[4];
        long zero = 0, full = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            for (int c = 0; c < 4; c++)
            {
                float v = px[i + c];
                if (!float.IsFinite(v)) return null;
                if (v < min[c]) min[c] = v;
                if (v > max[c]) max[c] = v;
                sum[c] += v;
            }
            if (px[i + 3] == 0f) zero++;
            else if (px[i + 3] == 1f) full++;
        }
        long n = px.Length / 4;
        return new PixelStats(img.Slice, img.Mip, img.Width, img.Height, min, max,
            sum.Select(s => s / n).ToArray(), (double)zero / n, (double)full / n);
    }
}
