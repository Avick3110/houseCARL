namespace HousecarlCore;

// TexturePixels — what one texture copy's decoded pixels say: alpha per mip, coverage at the reaching shapes'
// alpha-test thresholds, normal-map validity, repeated halves, a luminance image for relating copies, and the pixel
// findings the slot table's rules raise. One copy at a time; nothing held between calls. Contract in
// docs/architecture/textures.md, Pixels.

/// <summary>One mip's alpha over every slice: its size, lowest, highest and mean alpha (0-255), and the share of texels
/// at or above each asked threshold, in the order the thresholds were asked.</summary>
public sealed record AlphaMip(int Mip, int Width, int Height, int Min, int Max, double Mean, IReadOnlyList<double> Coverage);

/// <summary>A normal map's top mip as vectors: mean length of 2c-1, the share of texels whose Z is below 0, how many
/// texels have alpha 0, and the share of those whose R, G and B are each at most the table's nearBlack.</summary>
public sealed record NormalFacts(double LengthMean, double ZNegativeShare, long AlphaZeroTexels, double NearBlackShare);

/// <summary>A copy's pixel facts: the thresholds its coverage is counted at, alpha per mip, normal facts when it is read as
/// a normal map, and the luminance correlation of its top mip's left and right halves and of its top and bottom halves
/// (1.0: the image is one half repeated).</summary>
public sealed record PixelFacts(IReadOnlyList<int> Thresholds, IReadOnlyList<AlphaMip> AlphaByMip, NormalFacts? Normal,
                                double? HalvesLeftRight, double? HalvesTopBottom);

/// <summary>An image as four bytes a texel, R, G, B, A, rows unpadded.</summary>
public sealed record Rgba(int Width, int Height, byte[] Pixels);

/// <summary>One copy's read: its facts, its first slice's top mip and the mip a crop asks for, and its luminance at the
/// size its path's copies are related at (null when not asked).</summary>
public sealed record PixelRead(PixelFacts Facts, Rgba Top, Rgba At, float[]? Grey);

/// <summary>A pixel finding: its kind, the first shape (mesh and name) that raises it, how many shapes do, and the
/// numbers it rests on.</summary>
public sealed record PixelFinding(string Kind, string? Mesh, string? Shape, int Shapes, IReadOnlyList<(string Key, double Value)> Evidence);

public static class TexturePixels
{
    static PixelRules Rules => TextureSlotTable.Shipped.Pixels;

    /// <summary>Decode <paramref name="file"/> once, mip by mip, and measure it. <paramref name="thresholds"/> are the
    /// alpha-test thresholds coverage is counted at; <paramref name="normal"/> asks the normal facts;
    /// <paramref name="keepMip"/> is the mip a crop draws (past the chain, the last); <paramref name="grey"/> the size
    /// luminance is related at. Throws with <see cref="TextureDecode.Refusal"/>'s sentence when the pixels are not read.</summary>
    public static PixelRead Read(byte[] file, TextureHeader h, IReadOnlyList<int> thresholds, bool normal, int keepMip, (int Width, int Height)? grey)
    {
        keepMip = Math.Clamp(keepMip, 0, Math.Max(0, h.Mips - 1));
        var acc = new MipAcc[Math.Max(1, h.Mips)];
        Rgba? top = null, at = null;
        foreach (var img in TextureDecode.Decode(file, h))
        {
            var px = Bytes(img);
            var a = acc[img.Mip] ??= new MipAcc(img.Width, img.Height, thresholds.Count);
            a.Add(px, thresholds);
            if (img.Slice != 0) continue;
            if (img.Mip == 0) top = new Rgba(img.Width, img.Height, px);
            if (img.Mip == keepMip) at = new Rgba(img.Width, img.Height, px);
        }
        var mips = acc.Where(a => a is not null).Select((a, m) => a!.Done(m)).ToList();
        var lum = Luminance(top!);
        var facts = new PixelFacts(thresholds, mips, normal ? Normal(top!) : null,
                                   Halves(lum, top!.Width, top.Height, leftRight: true), Halves(lum, top.Width, top.Height, leftRight: false));
        return new PixelRead(facts, top, at!, grey is { } g ? Resample(lum, top.Width, top.Height, g.Width, g.Height) : null);
    }

    /// <summary>The size a path's copies are related at: the smallest top mip's, halved until its long side is 1,024 or less.</summary>
    public static (int Width, int Height) RelationSize(IEnumerable<(int Width, int Height)> sizes)
    {
        var (w, h) = sizes.MinBy(s => (long)s.Width * s.Height);
        while (Math.Max(w, h) > 1024) { w = Math.Max(1, w / 2); h = Math.Max(1, h / 2); }
        return (w, h);
    }

    /// <summary>How two copies relate by luminance correlation at one size: derived, edited, or different art, with the
    /// correlation except across different art; undetermined, with none, when either image is flat.</summary>
    public static (string Relation, double? Correlation) Relate(float[] a, float[] b)
    {
        if (Correlation(a, b) is not { } c) return ("undetermined", null);
        return c >= Rules.Derived ? ("derived", c) : c >= Rules.Edited ? ("edited", c) : ("different_art", null);
    }

    /// <summary>A use as an alpha-tested diffuse: slot 0 of a lighting shape whose alpha property tests. An effect shader's
    /// source texture is not counted yet.</summary>
    public static bool Cutout(TextureUse u) => u.On?.AlphaTest is not null && u.Slot == 0 && u.Use?.Read == SlotRead.Read;

    /// <summary>The pixel findings of one copy over the uses that reach its path.</summary>
    public static IReadOnlyList<PixelFinding> Findings(PixelFacts f, IReadOnlyList<TextureUse> uses, TextureReach reach)
    {
        var found = new List<PixelFinding>();
        var normals = uses.Where(u => u.On is not null && u.Slot == 1 && u.Use?.Read == SlotRead.Read).ToList();
        var cutouts = uses.Where(Cutout).ToList();
        var top = f.AlphaByMip[0];

        void Add(string kind, List<TextureUse> by, params (string, double)[] evidence)
        {
            if (by.Count == 0) return;
            found.Add(new PixelFinding(kind, by[0].Mesh, by[0].Shape, by.Select(u => (u.Mesh, u.ShapeIndex)).Distinct().Count(), evidence));
        }

        if (top.Min == 255)
            Add("env_by_normal_alpha", normals.Where(u => u.On!.Use(5) is { Read: SlotRead.Read, Name: "EnvironmentMask" } && !reach.Fills(u, 5)).ToList(),
                ("alpha_min", 255));
        if (top.Min == top.Max)
            Add("flat_cutout_alpha", cutouts, ("alpha", top.Min), ("threshold", cutouts.Select(u => (int)u.On!.AlphaTest!.Value).DefaultIfEmpty().Min()));
        for (int t = 0; t < f.Thresholds.Count; t++)
        {
            double c0 = top.Coverage[t];
            if (c0 <= 0) continue;
            var thin = f.AlphaByMip.Skip(1).FirstOrDefault(m => Math.Min(m.Width, m.Height) >= 4 && m.Coverage[t] < c0 * Rules.CoverageLoss);
            if (thin is null) continue;
            Add("foliage_mip_coverage", cutouts.Where(u => u.On!.AlphaTest == f.Thresholds[t]).ToList(),
                ("threshold", f.Thresholds[t]), ("mip", thin.Mip), ("coverage_top", c0), ("coverage_at_mip", thin.Coverage[t]));
        }
        if (f.Normal is { AlphaZeroTexels: > 0 } n && n.NearBlackShare >= Rules.NearBlackShare)
            Add("normal_black_rgb", normals, ("alpha_zero_texels", n.AlphaZeroTexels), ("near_black_share", n.NearBlackShare));
        return found;
    }

    sealed class MipAcc(int width, int height, int thresholds)
    {
        int _min = 255, _max;
        long _sum, _n;
        readonly long[] _cov = new long[thresholds];

        public void Add(byte[] px, IReadOnlyList<int> at)
        {
            for (int i = 3; i < px.Length; i += 4)
            {
                int a = px[i];
                if (a < _min) _min = a;
                if (a > _max) _max = a;
                _sum += a;
                for (int t = 0; t < at.Count; t++) if (a >= at[t]) _cov[t]++;
            }
            _n += px.Length / 4;
        }

        public AlphaMip Done(int mip) => new(mip, width, height, _min, _max, _n == 0 ? 0 : (double)_sum / _n,
                                             _cov.Select(c => _n == 0 ? 0 : (double)c / _n).ToList());
    }

    /// <summary>An image as four bytes a texel; a float image clamped to 0-1 and scaled to 255.</summary>
    static byte[] Bytes(DecodedImage img)
    {
        if (img.Rgba8 is { } b) return b;
        var f = img.RgbaFloat!;
        var o = new byte[f.Length];
        for (int i = 0; i < f.Length; i++) o[i] = (byte)Math.Round(Math.Clamp(f[i], 0f, 1f) * 255f);
        return o;
    }

    /// <summary>Luminance as PIL's "L" weighs it: 0.299 R + 0.587 G + 0.114 B.</summary>
    static float[] Luminance(Rgba img)
    {
        var l = new float[img.Width * img.Height];
        for (int i = 0; i < l.Length; i++)
            l[i] = 0.299f * img.Pixels[4 * i] + 0.587f * img.Pixels[4 * i + 1] + 0.114f * img.Pixels[4 * i + 2];
        return l;
    }

    static NormalFacts Normal(Rgba img)
    {
        double len = 0; long zneg = 0, a0 = 0, black = 0;
        int n = img.Width * img.Height, nb = Rules.NearBlack;
        var p = img.Pixels;
        for (int i = 0; i < n; i++)
        {
            double x = p[4 * i] / 127.5 - 1, y = p[4 * i + 1] / 127.5 - 1, z = p[4 * i + 2] / 127.5 - 1;
            len += Math.Sqrt(x * x + y * y + z * z);
            if (z < 0) zneg++;
            if (p[4 * i + 3] != 0) continue;
            a0++;
            if (p[4 * i] <= nb && p[4 * i + 1] <= nb && p[4 * i + 2] <= nb) black++;
        }
        return new NormalFacts(len / n, (double)zneg / n, a0, a0 == 0 ? 0 : (double)black / a0);
    }

    /// <summary>The correlation of the two halves of a luminance image, side by side or one over the other; null when a
    /// side is under 2 px or a half is flat.</summary>
    static double? Halves(float[] l, int w, int h, bool leftRight)
    {
        if ((leftRight ? w : h) < 2) return null;
        int hw = leftRight ? w / 2 : w, hh = leftRight ? h : h / 2, shift = leftRight ? hw : hh * w;
        // In place: texel y*w+x of the first half against the same texel shifted by half the image.
        double sa = 0, sb = 0, n = (double)hw * hh;
        for (int y = 0; y < hh; y++)
            for (int x = 0; x < hw; x++) { sa += l[y * w + x]; sb += l[y * w + x + shift]; }
        double ma = sa / n, mb = sb / n, cov = 0, va = 0, vb = 0;
        for (int y = 0; y < hh; y++)
            for (int x = 0; x < hw; x++)
            {
                double da = l[y * w + x] - ma, db = l[y * w + x + shift] - mb;
                cov += da * db; va += da * da; vb += db * db;
            }
        return va <= 1e-9 || vb <= 1e-9 ? null : cov / Math.Sqrt(va * vb);
    }

    /// <summary>Pearson correlation of two equal-length runs; null when either is flat.</summary>
    static double? Correlation(float[] a, float[] b)
    {
        int n = a.Length;
        double sa = 0, sb = 0;
        for (int i = 0; i < n; i++) { sa += a[i]; sb += b[i]; }
        double ma = sa / n, mb = sb / n, cov = 0, va = 0, vb = 0;
        for (int i = 0; i < n; i++)
        {
            double da = a[i] - ma, db = b[i] - mb;
            cov += da * db; va += da * da; vb += db * db;
        }
        return va <= 1e-9 || vb <= 1e-9 ? null : cov / Math.Sqrt(va * vb);
    }

    /// <summary>A luminance image averaged over the source area each target texel covers.</summary>
    static float[] Resample(float[] src, int sw, int sh, int tw, int th)
    {
        if (sw == tw && sh == th) return src;
        var o = new float[tw * th];
        for (int y = 0; y < th; y++)
        {
            int y0 = (int)((long)y * sh / th), y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * sh / th));
            for (int x = 0; x < tw; x++)
            {
                int x0 = (int)((long)x * sw / tw), x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * sw / tw));
                double s = 0;
                for (int yy = y0; yy < y1; yy++) for (int xx = x0; xx < x1; xx++) s += src[yy * sw + xx];
                o[y * tw + x] = (float)(s / ((y1 - y0) * (x1 - x0)));
            }
        }
        return o;
    }
}
