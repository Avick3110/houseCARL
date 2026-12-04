using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace HousecarlMcp;

// TextureImages — the texture form's PNGs for one path: an overview of every copy's top level and a detail of one UV
// region of every copy at native texels, each panel labelled from TextureFields, alpha its own panel where the format
// stores it. Contract in docs/architecture/textures.md, Images.

/// <summary>One PNG of a path: overview or detail, its part of how many, where, what was at that file before, or why it
/// was not written.</summary>
public sealed record TextureImageFile(string Kind, int Part, int Parts, string File, PriorFile? Prior, string? Error);

/// <summary>The caps on one call's images, checked from the headers before any copy is decoded.</summary>
internal static class TextureImageCaps
{
    /// <summary>C: the most PNGs one call writes.</summary>
    internal const int Pngs = 120;
    internal const string PngsText = "120";

    /// <summary>Cb: the most bytes of pixels one call's PNGs hold, width x height x 4 of each.</summary>
    internal const long Bytes = 2_000_000_000;
    internal const string BytesText = "2,000,000,000";

    static string Narrow(bool wholeSelection) => wholeSelection
        ? "narrow the selection, or drop to_file= and page with limit and offset"
        : "narrow the selection or page with limit and offset";

    internal static string PngRefusal(int pngs, bool wholeSelection) =>
        $"error: the images would be {pngs} PNG files, over the cap of {PngsText}; {Narrow(wholeSelection)}.";

    internal static string BytesRefusal(long bytes, bool wholeSelection) =>
        $"error: the images would hold {bytes:N0} bytes of pixels (width x height x 4 of each PNG), over the cap of {BytesText}; " +
        $"{Narrow(wholeSelection)}, or leave scale unset.";
}

internal sealed class TextureImages
{
    /// <summary>The long side every PNG but a native overview keeps to: the size Claude's image input is resized to.</summary>
    internal const int Fit = 1568;

    /// <summary>The smallest long side a fitted overview shrinks a copy to, and every panel's least box: past this many
    /// copies, the overview goes on into numbered PNGs.</summary>
    internal const int MinSide = 256;

    /// <summary>The default detail: this many texels across the copy that has the most at its crop mip.</summary>
    internal const int DetailTexels = 512;

    /// <summary>The three sizes spelled for the tool description, which needs constant strings.</summary>
    internal const string FitText = "1,568", MinSideText = "256", DetailTexelsText = "512";

    const int Gap = 8, LineHeight = 14, FontSize = 12;
    static readonly int[] Sides = [1024, 512, MinSide];
    static readonly SKColor Background = new(32, 32, 32), Ink = new(235, 235, 235);

    /// <summary>One panel: the copy it draws, colour or alpha, the texels it shows (0 when the copy is not drawn), how
    /// they are shown, and for a detail the region it cuts.</summary>
    sealed record Cell(int Copy, bool Alpha, int Width, int Height, string Shown, Region? Cut)
    {
        public int BoxWidth => Math.Max(Width, MinSide);
        public int BoxHeight => Math.Max(Height, MinSide);
    }

    /// <summary>A detail's region of one copy: the mip and the texels it covers there.</summary>
    sealed record Region(int Mip, int X, int Y, int Width, int Height);

    sealed record Placed(Cell Cell, int X, int Y);

    sealed class Sheet(string kind, int part, int width, int height, List<Placed> cells)
    {
        public string Kind { get; } = kind;
        public int Part { get; } = part;
        public int Width { get; } = width;
        public int Height { get; } = height;
        public List<Placed> Cells { get; } = cells;
        public int Parts { get; set; }
        public SKBitmap? Bitmap { get; set; }
    }

    readonly string _path;
    readonly TextureAsk _ask;
    readonly int _copies, _band;
    readonly List<Sheet> _sheets;
    readonly HashSet<(int Copy, bool Alpha, string Kind)> _drawn = [];
    readonly HashSet<int> _float = [];

    TextureImages(string path, TextureAsk ask, int copies, int band, List<Sheet> sheets)
        => (_path, _ask, _copies, _band, _sheets) = (path, ask, copies, band, sheets);

    /// <summary>How many PNGs the path's images are.</summary>
    internal int Pngs => _sheets.Count;

    /// <summary>The bytes of pixels the path's PNGs hold, width x height x 4 of each: what the byte cap bounds.</summary>
    internal long RawBytes => _sheets.Sum(s => 4L * s.Width * s.Height);

    /// <summary>Lay out <paramref name="path"/>'s images from the headers of the copies the call reads, before any pixel
    /// is decoded; or the refusal of a crop whose detail would not fit a PNG.</summary>
    internal static (TextureImages? Images, string? Refusal) Plan(string path, IReadOnlyList<TextureHeader?> heads, TextureAsk ask)
    {
        if (heads.Count == 0) return (null, null);
        // The band: the labelled columns, the panel's kind, how it is shown, and one line for that to wrap onto.
        int band = (TextureFields.BandKeys(ask).Count + 3) * LineHeight + 6;
        var drawn = Enumerable.Range(0, heads.Count).Where(i => Drawable(heads[i])).ToList();
        static int W(TextureHeader h, int mip) => Math.Max(1, h.Width >> mip);
        static int H(TextureHeader h, int mip) => Math.Max(1, h.Height >> mip);
        string Slice(TextureHeader h) => h.Slices > 1 ? $", slice 0 of {h.Slices}" : "";

        // Overview: each copy's top level, its long side shown at most `side` (a smaller copy is not enlarged).
        List<Cell> Overview(int side)
        {
            var cells = new List<Cell>();
            for (int i = 0; i < heads.Count; i++)
            {
                if (!drawn.Contains(i)) { cells.Add(new Cell(i, false, 0, 0, "", null)); continue; }
                var h = heads[i]!;
                int fw = W(h, 0), fh = H(h, 0), full = Math.Max(fw, fh), show = Math.Min(side, full);
                int w = (int)Math.Max(1, (long)fw * show / full), hh = (int)Math.Max(1, (long)fh * show / full);
                string how = Scale(w, hh, fw, fh) + Slice(h);
                cells.Add(new Cell(i, false, w, hh, how, null));
                if (h.Alpha is not AlphaStorage.None) cells.Add(new Cell(i, true, w, hh, how, null));
            }
            return cells;
        }
        List<Sheet> overview;
        if (ask.NativeScale)
        {
            var cells = Overview(int.MaxValue);
            overview = Pack("overview", cells, Math.Max(Fit, cells.Max(c => c.BoxWidth)), Math.Max(Fit, cells.Max(c => c.BoxHeight) + band), band);
        }
        else
        {
            overview = [];
            foreach (var side in Sides)
            {
                overview = Pack("overview", Overview(side), Fit, Fit, band);
                if (overview.Count == 1) break;
            }
        }

        // Detail: the same UV region of every copy at native texels of its crop mip (its last, past its chain).
        var crop = ask.Crop ?? TextureCrop.Centre;
        int Mip(TextureHeader h) => Math.Min(crop.Mip, h.Mips - 1);
        double size = crop.Size ?? (drawn.Count == 0 ? 1
            : Math.Min(1.0, (double)DetailTexels / drawn.Max(i => Math.Max(W(heads[i]!, Mip(heads[i]!)), H(heads[i]!, Mip(heads[i]!))))));
        var detail = new List<Cell>();
        for (int i = 0; i < heads.Count; i++)
        {
            if (!drawn.Contains(i)) { detail.Add(new Cell(i, false, 0, 0, "", null)); continue; }
            var h = heads[i]!;
            int mip = Mip(h), mw = W(h, mip), mh = H(h, mip);
            int w = Math.Clamp((int)Math.Round(size * mw), 1, mw), hh = Math.Clamp((int)Math.Round(size * mh), 1, mh);
            int x = Math.Clamp((int)Math.Round(crop.U * mw - w / 2.0), 0, mw - w), y = Math.Clamp((int)Math.Round(crop.V * mh - hh / 2.0), 0, mh - hh);
            if (Math.Max(w, MinSide) > Fit || Math.Max(hh, MinSide) + band > Fit)
                return (null, $"error: project.crop cuts {w}x{hh} texels of copy {i + 1} of '{path}', past the {FitText} px a detail image " +
                              "holds with its label; pass a smaller crop size.");
            var cut = new Region(mip, x, y, w, hh);
            string how = $"native texels of mip {mip} ({mw}x{mh}): x {x}-{x + w - 1}, y {y}-{y + hh - 1}{Slice(h)}";
            detail.Add(new Cell(i, false, w, hh, how, cut));
            if (h.Alpha is not AlphaStorage.None) detail.Add(new Cell(i, true, w, hh, how, cut));
        }
        var sheets = overview.Concat(Pack("detail", detail, Fit, Fit, band)).ToList();
        return (new TextureImages(path, ask, heads.Count, band, sheets), null);
    }

    /// <summary>A copy whose pixels the read decodes: a DDS with no decode refusal.</summary>
    static bool Drawable(TextureHeader? h) => h is { HeaderKind: not null } && HousecarlCore.TextureDecode.Refusal(h) is null;

    /// <summary>How a copy of <paramref name="fw"/>x<paramref name="fh"/> shown at <paramref name="w"/>x<paramref name="h"/>
    /// is scaled, exactly.</summary>
    static string Scale(int w, int h, int fw, int fh) =>
        w == fw && h == fh ? $"shown at native size, {fw}x{fh}"
        : fw % w == 0 && fh % h == 0 && fw / w == fh / h ? $"shown at 1/{fw / w}: {w}x{h} of {fw}x{fh}"
        : $"shown at {w}x{h} of {fw}x{fh}, not an integer scale";

    /// <summary>Lay the cells out left to right in rows no wider than <paramref name="wrap"/>, rows stacked into PNGs no
    /// taller than <paramref name="tall"/>; a row taller than that is a PNG of its own.</summary>
    static List<Sheet> Pack(string kind, List<Cell> cells, int wrap, int tall, int band)
    {
        var rows = new List<(List<(Cell Cell, int X)> Cells, int Width, int Height)>();
        var row = new List<(Cell, int)>();
        int x = 0, rowH = 0;
        foreach (var c in cells)
        {
            if (row.Count > 0 && x + Gap + c.BoxWidth > wrap) { rows.Add((row, x, rowH)); row = []; x = 0; rowH = 0; }
            if (row.Count > 0) x += Gap;
            row.Add((c, x));
            x += c.BoxWidth;
            rowH = Math.Max(rowH, c.BoxHeight + band);
        }
        if (row.Count > 0) rows.Add((row, x, rowH));

        var sheets = new List<Sheet>();
        var placed = new List<Placed>();
        int y = 0, width = 0;
        void Close()
        {
            sheets.Add(new Sheet(kind, sheets.Count + 1, width, y, placed));
            placed = []; y = 0; width = 0;
        }
        foreach (var r in rows)
        {
            if (placed.Count > 0 && y + Gap + r.Height > tall) Close();
            if (placed.Count > 0) y += Gap;
            placed.AddRange(r.Cells.Select(c => new Placed(c.Cell, c.X, y)));
            y += r.Height;
            width = Math.Max(width, r.Width);
        }
        if (placed.Count > 0) Close();
        foreach (var s in sheets) s.Parts = sheets.Count;
        return sheets;
    }

    /// <summary>Draw what copy <paramref name="copy"/>'s panels show of one decoded image: its top level scaled into the
    /// overview, its crop mip cut into the detail; slice 0 only.</summary>
    internal void Take(int copy, HousecarlCore.DecodedImage img)
    {
        if (img.Slice != 0) return;
        byte[]? rgba = null;
        foreach (var sheet in _sheets)
            foreach (var p in sheet.Cells)
            {
                var c = p.Cell;
                if (c.Copy != copy || c.Width == 0 || (c.Cut is { } g ? g.Mip : 0) != img.Mip) continue;
                if (rgba is null)
                {
                    rgba = img.Rgba8 ?? Bytes(img.RgbaFloat!);
                    if (img.Rgba8 is null) _float.Add(copy);
                }
                var shown = c.Cut is { } cut ? Cut(rgba, img.Width, cut) : Shrink(rgba, img.Width, img.Height, c.Width, c.Height);
                sheet.Bitmap ??= Blank(sheet.Width, sheet.Height);
                Blit(sheet.Bitmap, shown, c.Width, c.Height, p.X, p.Y, c.Alpha);
                _drawn.Add((copy, c.Alpha, sheet.Kind));
            }
    }

    /// <summary>Label and write every PNG of the path into the asked folder, then let go of them all.</summary>
    internal IReadOnlyList<TextureImageFile> Write(IReadOnlyList<TextureRow> rows)
    {
        var stem = Stem(_path);
        var files = new List<TextureImageFile>(_sheets.Count);
        foreach (var sheet in _sheets)
        {
            var file = System.IO.Path.Combine(_ask.Images!, $"{stem}__{sheet.Kind}_{sheet.Part}.png");
            try
            {
                if (rows.Count != _copies)
                {
                    files.Add(new TextureImageFile(sheet.Kind, sheet.Part, sheet.Parts, file, null,
                        "the path's copies changed between the layout and the read; call again."));
                    continue;
                }
                var png = Draw(sheet, rows);
                Directory.CreateDirectory(_ask.Images!);
                files.Add(new TextureImageFile(sheet.Kind, sheet.Part, sheet.Parts, file, HousecarlCore.AtomicFile.WriteAllBytes(file, png), null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                files.Add(new TextureImageFile(sheet.Kind, sheet.Part, sheet.Parts, file, null, $"could not write it: {Guard.Flatten(ex.Message)}"));
            }
            finally
            {
                sheet.Bitmap?.Dispose();
                sheet.Bitmap = null;
            }
        }
        return files;
    }

    /// <summary>The file stem: the path's file name without its extension, then the first 8 hex of the SHA-1 of the
    /// whole Data path (lower case, forward slashes), so two paths with one name do not collide.</summary>
    internal static string Stem(string path)
    {
        var key = path.Trim().Replace('\\', '/').ToLowerInvariant();
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..8].ToLowerInvariant();
        return $"{System.IO.Path.GetFileNameWithoutExtension(key)}__{hash}";
    }

    /// <summary>The sheet's PNG: each panel's pixels as drawn, an empty panel saying why where a copy has none, every
    /// label under its panel, and the labels again as the PNG's UTF-8 text.</summary>
    byte[] Draw(Sheet sheet, IReadOnlyList<TextureRow> rows)
    {
        var bmp = sheet.Bitmap ??= Blank(sheet.Width, sheet.Height);
        var text = new StringBuilder($"houseCARL texture {sheet.Kind} {sheet.Part} of {sheet.Parts}: {_path}\n");
        using (var canvas = new SKCanvas(bmp))
        using (var font = new SKFont(SKTypeface.Default, FontSize))
        using (var ink = new SKPaint { Color = Ink, IsAntialias = true })
        using (var clear = new SKPaint { Color = Background })
            for (int n = 0; n < sheet.Cells.Count; n++)
            {
                var (c, x, y) = sheet.Cells[n];
                var row = rows[c.Copy];
                var labels = TextureFields.LabelLines(row, _ask);
                var band = labels.Where(l => !l.InPanel).Select(l => l.Line)
                                 .Append(c.Alpha ? "panel: alpha" : "panel: colour").ToList();
                var inPanel = labels.Where(l => l.InPanel).Select(l => l.Line).ToList();
                if (_drawn.Contains((c.Copy, c.Alpha, sheet.Kind)) && inPanel.Count == 0)
                    band.Add(c.Shown + (_float.Contains(c.Copy) ? ", float clamped to 0-1" : ""));
                else
                {
                    // A copy with no pixels to show: its panel is empty and says why.
                    band.Add("pixels not drawn");
                    if (inPanel.Count == 0) inPanel.Add("not drawn: the copy changed between the layout and the read; call again.");
                    canvas.DrawRect(x, y, c.BoxWidth, c.BoxHeight, clear);
                    Lines(canvas, font, ink, x, y, c.BoxWidth, c.BoxHeight, inPanel);
                }
                Lines(canvas, font, ink, x, y + c.BoxHeight, c.BoxWidth, _band, band);
                text.Append($"\npanel {n + 1}: x {x}, y {y}, width {c.BoxWidth}, height {c.BoxHeight}\n")
                    .Append(string.Join("\n", band.Concat(inPanel))).Append('\n');
            }
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return WithText(data.ToArray(), "Comment", text.ToString().TrimEnd('\n'));
    }

    /// <summary>Lines of text inside a box, each wrapped to its width; what does not fit is clipped.</summary>
    static void Lines(SKCanvas canvas, SKFont font, SKPaint ink, int x, int y, int width, int height, IEnumerable<string> lines)
    {
        canvas.Save();
        canvas.ClipRect(new SKRect(x, y, x + width, y + height));
        int at = 0;
        foreach (var line in lines.SelectMany(l => Wrap(font, l, width - 6)))
            canvas.DrawText(line, x + 3, y + 4 + ++at * LineHeight - 3, SKTextAlign.Left, font, ink);
        canvas.Restore();
    }

    /// <summary>A line broken at spaces so each piece fits <paramref name="width"/> px, a word too long for it on its own.</summary>
    static IEnumerable<string> Wrap(SKFont font, string line, int width)
    {
        var piece = new StringBuilder();
        foreach (var word in line.Split(' '))
        {
            if (piece.Length > 0 && font.MeasureText(piece + " " + word) > width) { yield return piece.ToString(); piece.Clear(); }
            if (piece.Length > 0) piece.Append(' ');
            piece.Append(word);
        }
        yield return piece.ToString();
    }

    static SKBitmap Blank(int width, int height)
    {
        var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        bmp.Erase(Background);
        return bmp;
    }

    /// <summary>Colour as opaque RGB, or alpha as grey, into the bitmap at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    static void Blit(SKBitmap bmp, byte[] src, int w, int h, int x, int y, bool alpha)
    {
        var line = new byte[w * 4];
        IntPtr dst = bmp.GetPixels();
        for (int r = 0; r < h; r++)
        {
            for (int i = 0, s = r * w * 4; i < line.Length; i += 4, s += 4)
            {
                if (alpha) line[i] = line[i + 1] = line[i + 2] = src[s + 3];
                else { line[i] = src[s]; line[i + 1] = src[s + 1]; line[i + 2] = src[s + 2]; }
                line[i + 3] = 255;
            }
            Marshal.Copy(line, 0, dst + (y + r) * bmp.RowBytes + x * 4, line.Length);
        }
    }

    /// <summary>A float image as bytes, each value clamped to 0-1.</summary>
    static byte[] Bytes(float[] px)
    {
        var o = new byte[px.Length];
        for (int i = 0; i < o.Length; i++) o[i] = (byte)Math.Round(Math.Clamp(px[i], 0f, 1f) * 255f);
        return o;
    }

    static byte[] Cut(byte[] px, int width, Region g)
    {
        var o = new byte[g.Width * g.Height * 4];
        for (int y = 0; y < g.Height; y++)
            Buffer.BlockCopy(px, ((g.Y + y) * width + g.X) * 4, o, y * g.Width * 4, g.Width * 4);
        return o;
    }

    /// <summary>An image averaged over the source texels each shown texel covers (a box filter; exact at an integer scale).</summary>
    static byte[] Shrink(byte[] px, int sw, int sh, int tw, int th)
    {
        if (sw == tw && sh == th) return px;
        var o = new byte[tw * th * 4];
        for (int y = 0; y < th; y++)
        {
            int y0 = (int)((long)y * sh / th), y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * sh / th));
            for (int x = 0; x < tw; x++)
            {
                int x0 = (int)((long)x * sw / tw), x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * sw / tw));
                long r = 0, g = 0, b = 0, a = 0;
                for (int yy = y0; yy < y1; yy++)
                    for (int xx = x0, s = (yy * sw + x0) * 4; xx < x1; xx++, s += 4)
                    { r += px[s]; g += px[s + 1]; b += px[s + 2]; a += px[s + 3]; }
                long n = (long)(y1 - y0) * (x1 - x0);
                int d = (y * tw + x) * 4;
                o[d] = (byte)(r / n); o[d + 1] = (byte)(g / n); o[d + 2] = (byte)(b / n); o[d + 3] = (byte)(a / n);
            }
        }
        return o;
    }

    /// <summary>The PNG with <paramref name="text"/> as an iTXt chunk (UTF-8, uncompressed) after its header chunk.</summary>
    internal static byte[] WithText(byte[] png, string keyword, string text)
    {
        // keyword NUL, compression flag 0, method 0, empty language tag NUL, empty translated keyword NUL, then the text.
        byte[] body = [.. Encoding.Latin1.GetBytes(keyword), 0, 0, 0, 0, 0, .. Encoding.UTF8.GetBytes(text)];
        var chunk = new byte[12 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, body.Length);
        Encoding.ASCII.GetBytes("iTXt").CopyTo(chunk, 4);
        body.CopyTo(chunk, 8);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + body.Length), Crc(chunk.AsSpan(4, 4 + body.Length)));
        const int afterHeader = 8 + 25;          // signature, then IHDR (length, type, 13 bytes, CRC)
        return [.. png.AsSpan(0, afterHeader), .. chunk, .. png.AsSpan(afterHeader)];
    }

    /// <summary>The text of a PNG's first iTXt chunk, or null.</summary>
    internal static string? ReadText(byte[] png)
    {
        for (int at = 8; at + 12 <= png.Length;)
        {
            int n = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            if (Encoding.ASCII.GetString(png, at + 4, 4) == "iTXt")
            {
                var body = png.AsSpan(at + 8, n);
                int k = body.IndexOf((byte)0);
                int lang = body[(k + 3)..].IndexOf((byte)0) + k + 3;
                int translated = body[(lang + 1)..].IndexOf((byte)0) + lang + 1;
                return Encoding.UTF8.GetString(body[(translated + 1)..]);
            }
            at += 12 + n;
        }
        return null;
    }

    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint c = 0xFFFFFFFF;
        foreach (var b in bytes) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return ~c;
    }
}
