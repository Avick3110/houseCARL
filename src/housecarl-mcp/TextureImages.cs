using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace HousecarlMcp;

// TextureImages — the texture form's two PNGs per path: an overview of every copy's top mip, fitted to 1,568 px, and a
// detail of one UV region of every copy at native pixels; each panel labelled from TextureFields, alpha its own panel
// where the format stores it. Contract in docs/architecture/textures.md, Images.

internal sealed class TextureImages
{
    /// <summary>The long side an overview fits (where Claude's image input is resized).</summary>
    internal const int Fit = 1568;
    const int Gap = 8, MinCell = 180, LineHeight = 14, FontSize = 12;

    /// <summary>One panel: the row it draws, colour or alpha, its shown size and the line saying how it is shown.</summary>
    sealed record Panel(int Row, bool Alpha, int Width, int Height, string Shown);

    /// <summary>A copy's region in its crop mip: the mip, its left, top, width and height in texels.</summary>
    sealed record Region(int Mip, int X, int Y, int Width, int Height);

    readonly List<Panel> _overview = new(), _detail = new();
    readonly Dictionary<int, Region> _regions = new();
    readonly Dictionary<(int Row, bool Alpha, bool Detail), byte[]> _pixels = new();

    /// <summary>The raw bytes the two images draw, width × height × 4 per panel: what the byte cap bounds.</summary>
    internal long RawBytes => _overview.Concat(_detail).Sum(p => 4L * p.Width * p.Height);

    /// <summary>Lay out a path's two images from its rows' headers, before any pixel is read: the copies whose pixels
    /// can be read, each with an alpha panel where its format stores alpha.</summary>
    internal static TextureImages Plan(IReadOnlyList<TextureRow> rows, TextureAsk ask)
    {
        var t = new TextureImages();
        var drawn = Enumerable.Range(0, rows.Count).Where(i => Drawable(rows[i])).ToList();
        if (drawn.Count == 0) return t;
        int lines = TextureFields.LabelKeys(ask).Count + 2;
        int band = lines * LineHeight + 6;

        // Overview: one shown long side for every copy (a copy smaller than it is not enlarged), the largest power of two
        // whose grid fits Fit square; native size when asked.
        int Long(int i) => Math.Max(rows[i].Header!.Width, rows[i].Header!.Height);
        List<Panel> Overview(int side)
        {
            var list = new List<Panel>();
            foreach (var i in drawn)
            {
                var h = rows[i].Header!;
                int l = Long(i), show = Math.Min(side, l);
                int w = Math.Max(1, (int)((long)h.Width * show / l)), hh = Math.Max(1, (int)((long)h.Height * show / l));
                string how = show == l ? $"shown at native size, {h.Width}x{h.Height}"
                           : l % show == 0 ? $"shown at 1/{l / show} of {h.Width}x{h.Height}"
                           : $"shown at {w}x{hh} of {h.Width}x{h.Height}";
                list.Add(new Panel(i, false, w, hh, how));
                if (h.Alpha is not AlphaStorage.None) list.Add(new Panel(i, true, w, hh, how));
            }
            return list;
        }
        if (ask.NativeScale) t._overview.AddRange(Overview(int.MaxValue));
        else
        {
            int side = 1;
            while (side * 2 <= drawn.Max(Long)) side *= 2;
            if (side < drawn.Max(Long)) side *= 2;
            for (; side > 1; side /= 2)
            {
                var (w, h) = GridSize(Overview(side), band);
                if (w <= Fit && h <= Fit) break;
            }
            t._overview.AddRange(Overview(side));
        }

        // Detail: the same UV region of every copy, native texels of the asked mip (the centre and 512 px of the
        // largest copy by default).
        var crop = ask.Crop ?? new TextureCrop(0.5, 0.5, Math.Min(1.0, 512.0 / drawn.Max(Long)), 0);
        foreach (var i in drawn)
        {
            var h = rows[i].Header!;
            int mip = Math.Min(crop.Mip, h.Mips - 1);
            int mw = Math.Max(1, h.Width >> mip), mh = Math.Max(1, h.Height >> mip);
            int w = Math.Clamp((int)Math.Round(crop.Size * mw), 1, mw), hh = Math.Clamp((int)Math.Round(crop.Size * mh), 1, mh);
            int x = Math.Clamp((int)Math.Round(crop.U * mw - w / 2.0), 0, mw - w), y = Math.Clamp((int)Math.Round(crop.V * mh - hh / 2.0), 0, mh - hh);
            t._regions[i] = new Region(mip, x, y, w, hh);
            string how = $"native texels of mip {mip} ({mw}x{mh}): x {x}-{x + w - 1}, y {y}-{y + hh - 1}";
            t._detail.Add(new Panel(i, false, w, hh, how));
            if (h.Alpha is not AlphaStorage.None) t._detail.Add(new Panel(i, true, w, hh, how));
        }
        return t;
    }

    /// <summary>A copy whose pixels the pass reads: a DDS with no decode refusal.</summary>
    static bool Drawable(TextureRow r) => r.Error is null && r.Header is { HeaderKind: not null } h && HousecarlCore.TextureDecode.Refusal(h) is null;

    /// <summary>Keep what row <paramref name="row"/>'s panels show of its read: the overview scaled from its top mip, the
    /// detail cut from its crop mip.</summary>
    internal void Take(int row, HousecarlCore.PixelRead read)
    {
        foreach (var p in _overview.Where(p => p.Row == row))
            _pixels[(row, p.Alpha, false)] = Channel(Scale(read.Top, p.Width, p.Height), p.Alpha);
        if (_regions.TryGetValue(row, out var g))
            foreach (var p in _detail.Where(p => p.Row == row))
                _pixels[(row, p.Alpha, true)] = Channel(Cut(read.At, g), p.Alpha);
    }

    /// <summary>Draw and write both images of <paramref name="rows"/>' path into the asked folder.</summary>
    internal IReadOnlyList<TextureImageFile> Write(IReadOnlyList<TextureRow> rows, TextureAsk ask)
    {
        var stem = Stem(rows[0].Path);
        var files = new List<TextureImageFile>();
        foreach (var (kind, panels, detail) in new[] { ("overview", _overview, false), ("detail", _detail, true) })
        {
            var file = System.IO.Path.Combine(ask.Images!, $"{stem}__{kind}.png");
            if (panels.Count == 0) { files.Add(new TextureImageFile(kind, file, null, "no copy of this path has pixels to draw.")); continue; }
            try
            {
                Directory.CreateDirectory(ask.Images!);
                var png = Draw(rows, ask, panels, detail);
                files.Add(new TextureImageFile(kind, file, HousecarlCore.AtomicFile.WriteAllBytes(file, png), null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                files.Add(new TextureImageFile(kind, file, null, $"could not write it: {Guard.Flatten(ex.Message)}"));
            }
        }
        _pixels.Clear();   // the panels are drawn: hold none of them past this path
        return files;
    }

    /// <summary>The file stem: the path's last segment without its extension, and the first 8 hex of the SHA-1 of the
    /// whole Data path (lower case, backslashes), so two paths with one name do not collide.</summary>
    internal static string Stem(string path)
    {
        var key = HousecarlCore.TextureReach.PathKey(path);
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..8].ToLowerInvariant();
        return $"{System.IO.Path.GetFileNameWithoutExtension(key)}__{hash}";
    }

    /// <summary>Each panel's label lines: the row's label fields as TextureFields writes them, which panel, how it is shown.</summary>
    internal static IReadOnlyList<string> Label(TextureRow r, TextureAsk ask, bool alpha, string shown)
        => TextureFields.LabelLines(r, ask).Append(alpha ? "panel: alpha" : "panel: colour").Append(shown).ToList();

    static (int Width, int Height) GridSize(List<Panel> panels, int band)
    {
        int width = 0, height = 0, x = 0, rowH = 0;
        foreach (var p in panels)
        {
            int cell = Math.Max(p.Width, MinCell);
            if (x > 0 && x + Gap + cell > Fit) { height += rowH + Gap; x = 0; rowH = 0; }
            x += (x > 0 ? Gap : 0) + cell;
            rowH = Math.Max(rowH, p.Height + band);
            width = Math.Max(width, x);
        }
        return (width, height + rowH);
    }

    byte[] Draw(IReadOnlyList<TextureRow> rows, TextureAsk ask, List<Panel> panels, bool detail)
    {
        int lines = TextureFields.LabelKeys(ask).Count + 2, band = lines * LineHeight + 6;
        // Place each panel on the grid: left to right, a new grid row past Fit (or past the widest panel, if wider).
        int wrap = Math.Max(Fit, panels.Max(p => Math.Max(p.Width, MinCell)));
        var at = new List<(Panel P, int X, int Y)>();
        int x = 0, y = 0, rowH = 0, width = 0;
        foreach (var p in panels)
        {
            int cell = Math.Max(p.Width, MinCell);
            if (x > 0 && x + Gap + cell > wrap) { y += rowH + Gap; x = 0; rowH = 0; }
            if (x > 0) x += Gap;
            at.Add((p, x, y));
            x += cell;
            rowH = Math.Max(rowH, p.Height + band);
            width = Math.Max(width, x);
        }
        int height = y + rowH;

        using var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(bmp)) canvas.Clear(new SKColor(32, 32, 32));
        var text = new StringBuilder();
        var labels = new List<(int X, int Y, IReadOnlyList<string> Lines)>();
        IntPtr dst = bmp.GetPixels();
        int stride = bmp.RowBytes;
        for (int n = 0; n < at.Count; n++)
        {
            var (p, px, py) = at[n];
            if (_pixels.TryGetValue((p.Row, p.Alpha, detail), out var src))
                for (int row = 0; row < p.Height; row++)
                    Marshal.Copy(src, row * p.Width * 4, dst + (py + row) * stride + px * 4, p.Width * 4);
            var label = Label(rows[p.Row], ask, p.Alpha, src is null ? "pixels not read: " + (rows[p.Row].PixelError ?? "the read failed") : p.Shown);
            labels.Add((px, py + p.Height, label));
            text.Append($"panel {n + 1}\n").Append(string.Join("\n", label)).Append("\n\n");
        }
        using (var canvas = new SKCanvas(bmp))
        using (var font = new SKFont(SKTypeface.Default, FontSize))
        using (var paint = new SKPaint { Color = new SKColor(235, 235, 235), IsAntialias = true })
            foreach (var (lx, ly, lineTexts) in labels)
                for (int i = 0; i < lineTexts.Count; i++)
                    canvas.DrawText(lineTexts[i], lx + 3, ly + 4 + (i + 1) * LineHeight - 3, SKTextAlign.Left, font, paint);

        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return WithText(data.ToArray(), "Comment", text.ToString().TrimEnd('\n'));
    }

    /// <summary>The labels as a PNG tEXt chunk after the header chunk, so a reader gets the same text the panels show.</summary>
    internal static byte[] WithText(byte[] png, string keyword, string text)
    {
        var body = Encoding.Latin1.GetBytes(keyword + "\0" + text);
        var chunk = new byte[12 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, body.Length);
        Encoding.ASCII.GetBytes("tEXt").CopyTo(chunk, 4);
        body.CopyTo(chunk, 8);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + body.Length), Crc(chunk.AsSpan(4, 4 + body.Length)));
        const int afterHeader = 8 + 25;          // signature, then IHDR (length, type, 13 bytes, CRC)
        return [.. png.AsSpan(0, afterHeader), .. chunk, .. png.AsSpan(afterHeader)];
    }

    /// <summary>The labels a PNG carries in its tEXt chunk, or null.</summary>
    internal static string? ReadText(byte[] png)
    {
        for (int at = 8; at + 12 <= png.Length;)
        {
            int n = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            if (Encoding.ASCII.GetString(png, at + 4, 4) == "tEXt")
            {
                var s = Encoding.Latin1.GetString(png, at + 8, n);
                return s[(s.IndexOf('\0') + 1)..];
            }
            at += 12 + n;
        }
        return null;
    }

    static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint c = 0xFFFFFFFF;
        foreach (var b in bytes)
        {
            c ^= b;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return ~c;
    }

    /// <summary>Colour as opaque RGB, or alpha as grey.</summary>
    static byte[] Channel(HousecarlCore.Rgba img, bool alpha)
    {
        var o = new byte[img.Pixels.Length];
        for (int i = 0; i < o.Length; i += 4)
        {
            if (alpha) o[i] = o[i + 1] = o[i + 2] = img.Pixels[i + 3];
            else { o[i] = img.Pixels[i]; o[i + 1] = img.Pixels[i + 1]; o[i + 2] = img.Pixels[i + 2]; }
            o[i + 3] = 255;
        }
        return o;
    }

    static HousecarlCore.Rgba Cut(HousecarlCore.Rgba img, Region g)
    {
        var o = new byte[g.Width * g.Height * 4];
        for (int y = 0; y < g.Height; y++)
            Buffer.BlockCopy(img.Pixels, ((g.Y + y) * img.Width + g.X) * 4, o, y * g.Width * 4, g.Width * 4);
        return new HousecarlCore.Rgba(g.Width, g.Height, o);
    }

    /// <summary>An image averaged over the source area each shown texel covers (a box filter; exact at a power-of-two scale).</summary>
    static HousecarlCore.Rgba Scale(HousecarlCore.Rgba img, int tw, int th)
    {
        if (img.Width == tw && img.Height == th) return img;
        var o = new byte[tw * th * 4];
        for (int y = 0; y < th; y++)
        {
            int y0 = (int)((long)y * img.Height / th), y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * img.Height / th));
            for (int x = 0; x < tw; x++)
            {
                int x0 = (int)((long)x * img.Width / tw), x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * img.Width / tw));
                long r = 0, g = 0, b = 0, a = 0;
                for (int yy = y0; yy < y1; yy++)
                    for (int xx = x0; xx < x1; xx++)
                    {
                        int s = (yy * img.Width + xx) * 4;
                        r += img.Pixels[s]; g += img.Pixels[s + 1]; b += img.Pixels[s + 2]; a += img.Pixels[s + 3];
                    }
                long n = (long)(y1 - y0) * (x1 - x0);
                int d = (y * tw + x) * 4;
                o[d] = (byte)(r / n); o[d + 1] = (byte)(g / n); o[d + 2] = (byte)(b / n); o[d + 3] = (byte)(a / n);
            }
        }
        return new HousecarlCore.Rgba(tw, th, o);
    }
}
