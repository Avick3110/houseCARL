using System.Text.Json;
using System.Text.RegularExpressions;
using HousecarlMcp;
using SkiaSharp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>asset_status project={form:"texture", pixels:true, images} (#1526): each path's overview and detail PNGs,
/// their labels from the row's own fields and in the PNG's UTF-8 text, the 1,568 px fit, the exact scale, the crop, a
/// refused copy's empty panel, what a write replaced, the echo, and every refusal.</summary>
[Trait("tier", "integration")]
public sealed class TextureImageTests(TextureImageWorld w) : IClassFixture<TextureImageWorld>, IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-texture-images-out-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    AssetTools.AssetProject Images(AssetTools.TextureCropArg? crop = null, string? scale = null) =>
        new() { form = "texture", pixels = true, images = _dir, crop = crop, scale = scale };

    static JsonElement Doc(string answer) => JsonDocument.Parse(answer).RootElement;
    static List<JsonElement> Rows(string answer)
    {
        var doc = Doc(answer);
        Assert.False(doc.TryGetProperty("error", out var e), e.ToString());
        return doc.GetProperty("rows").EnumerateArray().ToList();
    }
    static string Error(string answer) => Doc(answer).GetProperty("error").GetProperty("text").GetString()!;

    /// <summary>The PNG entries on the path's first row.</summary>
    static List<JsonElement> Files(List<JsonElement> rows) => rows[0].GetProperty("images").EnumerateArray().ToList();

    /// <summary>One panel as the PNG's text places and labels it.</summary>
    sealed record Panel(int X, int Y, int Width, int Height, List<string> Lines)
    {
        public string Get(string key) => Assert.Single(Lines, l => l.StartsWith(key + ": ", StringComparison.Ordinal))[(key.Length + 2)..];
    }

    static List<Panel> Panels(string file)
    {
        var text = ReadText(File.ReadAllBytes(file));
        Assert.NotNull(text);
        var panels = new List<Panel>();
        foreach (var block in text!.Split("\n\n").Skip(1))
        {
            var lines = block.Split('\n').ToList();
            var m = Regex.Match(lines[0], @"^panel \d+: x (\d+), y (\d+), width (\d+), height (\d+)$");
            Assert.True(m.Success, lines[0]);
            panels.Add(new Panel(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value),
                                 int.Parse(m.Groups[4].Value), lines.Skip(1).ToList()));
        }
        return panels;
    }

    /// <summary>The text of a PNG's first iTXt chunk (keyword, flag, method, language, translated keyword, then UTF-8), or
    /// null; its CRC, over the chunk's type and data, checked.</summary>
    static string? ReadText(byte[] png)
    {
        for (int at = 8; at + 12 <= png.Length;)
        {
            int n = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            if (System.Text.Encoding.ASCII.GetString(png, at + 4, 4) == "iTXt")
            {
                Assert.Equal(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at + 8 + n)), Crc32(png.AsSpan(at + 4, 4 + n)));
                var body = png.AsSpan(at + 8, n);
                int k = body.IndexOf((byte)0);
                int lang = body[(k + 3)..].IndexOf((byte)0) + k + 3;
                int translated = body[(lang + 1)..].IndexOf((byte)0) + lang + 1;
                return System.Text.Encoding.UTF8.GetString(body[(translated + 1)..]);
            }
            at += 12 + n;
        }
        return null;
    }

    /// <summary>The PNG chunk CRC: CRC-32, polynomial 0xEDB88320, bit by bit.</summary>
    static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint c = 0xFFFFFFFF;
        foreach (var b in bytes)
        {
            c ^= b;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return ~c;
    }

    static (int Width, int Height) Size(string file)
    {
        using var codec = SKCodec.Create(file);
        return (codec.Info.Width, codec.Info.Height);
    }

    static string Written(JsonElement image)
    {
        Assert.True(image.GetProperty("written").GetBoolean(), image.ToString());
        return image.GetProperty("file").GetString()!;
    }

    // ---- labels ---------------------------------------------------------------------------------------------

    /// <summary>Every panel's label line is its row's own field, spelled as the row's JSON writes it; the labelled keys are
    /// the eleven named.</summary>
    [Fact]
    public void ALabelIsItsRowsFieldText()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Uv }, source_provider: "*all", project: Images()));
        var byProvider = rows.ToDictionary(r => r.GetProperty("provider").GetString()!);
        int checkedLines = 0;
        foreach (var file in Files(rows).Select(Written))
            foreach (var panel in Panels(file))
            {
                var row = byProvider[panel.Get("provider")];
                // The panel's kind is second, after how it is shown, so a clipped band loses the keys' tail first.
                Assert.Matches("^panel: (alpha|colour)$", panel.Lines[1]);
                // Every line but, first, how it is shown, and the panel's kind.
                var fields = panel.Lines.Skip(1).Where(l => !l.StartsWith("panel: ")).ToList();
                foreach (var line in fields)
                {
                    var key = line[..line.IndexOf(": ", StringComparison.Ordinal)];
                    var v = row.GetProperty(key);
                    var spelled = v.ValueKind switch
                    {
                        JsonValueKind.String => v.GetString(),
                        JsonValueKind.Array => "[" + string.Join(", ", v.EnumerateArray().Select(e => e.GetString())) + "]",
                        _ => v.GetRawText(),
                    };
                    Assert.Equal($"{key}: {spelled}", line);
                    checkedLines++;
                }
                Assert.Equal(TextureFields.BandKeys(new TextureAsk(TextureCopies.All, null, false, true, _dir)),
                             fields.Select(l => l[..l.IndexOf(": ", StringComparison.Ordinal)]));
            }
        Assert.True(checkedLines > 0);
        Assert.Equal(["provider", "provider_kind", "wins", "format", "width_px", "height_px", "mips", "mip_chain", "srgb",
                      "alpha_storage", "identical_to"],
                     TextureFields.BandKeys(new TextureAsk(TextureCopies.All, null, false, true, _dir)));
    }

    /// <summary>A Cyrillic provider name comes back whole from the PNG's text.</summary>
    [Fact]
    public void ACyrillicProviderNameRoundTripsThePngText()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Cyrillic }, project: Images()));
        foreach (var file in Files(rows).Select(Written))
            Assert.All(Panels(file), p => Assert.Equal(TextureImageWorld.CyrillicMod, p.Get("provider")));
    }

    /// <summary>The PNGs are listed on each path's first row only, each path's its own.</summary>
    [Fact]
    public void ImagesAreOnEachPathsFirstRow()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Uv, TextureImageWorld.One }, source_provider: "*all", project: Images()));
        Assert.Equal([true, false, true], rows.Select(r => r.TryGetProperty("images", out _)));
        Assert.Equal(["overview", "detail"], Files(rows).Select(f => f.GetProperty("kind").GetString()));
        // Named for the path: its file name, then the first 8 hex of the SHA-1 of its lower-cased, forward-slashed spelling.
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData("textures/img/uv.dds"u8.ToArray()))[..8].ToLowerInvariant();
        Assert.Equal([Path.Combine(_dir, $"uv__{hash}__overview_1.png"), Path.Combine(_dir, $"uv__{hash}__detail_1.png")],
                     Files(rows).Select(f => f.GetProperty("file").GetString()));
        // The second path's images are its own: its name, its one copy.
        var one = rows[2].GetProperty("images").EnumerateArray().ToList();
        Assert.All(one, f => Assert.StartsWith("one__", Path.GetFileName(f.GetProperty("file").GetString())));
        var overview = Panels(Written(one[0]));
        Assert.Equal(["Img00", "Img00"], overview.Select(p => p.Get("provider")));
        Assert.All(overview, p => Assert.Equal("shown at native size, 64x64", p.Lines[0]));
    }

    // ---- fit and scale --------------------------------------------------------------------------------------

    /// <summary>With 1, 4 and 40 copies every PNG keeps to 1,568 px; past what fits one PNG the panels go on into numbered
    /// ones, a copy never shown under 256 px.</summary>
    [Theory]
    [InlineData(TextureImageWorld.One, 1)]
    [InlineData(TextureImageWorld.Four, 4)]
    [InlineData(TextureImageWorld.Forty, 40)]
    public void EveryFittedPngKeepsToTheFit(string path, int copies)
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { path }, source_provider: "*all", max_chars: 1_000_000, project: Images()));
        Assert.Equal(copies, rows.Count);
        var files = Files(rows);
        foreach (var kind in new[] { "overview", "detail" })
        {
            var parts = files.Where(f => f.GetProperty("kind").GetString() == kind).ToList();
            Assert.Equal(Enumerable.Range(1, parts.Count), parts.Select(f => f.GetProperty("part").GetInt32()));
            Assert.All(parts, f => Assert.Equal(parts.Count, f.GetProperty("parts").GetInt32()));
            var panels = parts.Select(Written).SelectMany(f =>
            {
                var (pw, ph) = Size(f);
                Assert.True(pw <= TextureImages.Fit && ph <= TextureImages.Fit, $"{f} is {pw}x{ph}");
                return Panels(f);
            }).ToList();
            // Every copy has a colour and an alpha panel (BC1 and R8G8B8A8 store alpha).
            Assert.Equal(copies * 2, panels.Count);
        }
        if (copies == 40)
        {
            var overview = files.Where(f => f.GetProperty("kind").GetString() == "overview").ToList();
            Assert.True(overview.Count > 1);
            Assert.All(overview.Select(Written).SelectMany(Panels), p => Assert.EndsWith("shown at 1/4: 256x256 of 1024x1024", p.Lines[0]));
        }
    }

    /// <summary>Each label says its exact scale: a power-of-two copy at 1/4, a non-power-of-two copy beside it at the size
    /// it was drawn, with no integer scale claimed; under scale="native", every copy at native size, past 1,568 px.</summary>
    [Fact]
    public void TheLabelledScaleIsExact()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Odd }, source_provider: "*all", project: Images()));
        var overview = Panels(Written(Files(rows)[0]));
        Assert.Equal(4, overview.Count);
        Assert.All(overview.Where(p => p.Get("provider") == "ImgBig"), p => Assert.Equal("shown at 1/4: 512x512 of 2048x2048", p.Lines[0]));
        Assert.All(overview.Where(p => p.Get("provider") == "ImgSmall"), p => Assert.Equal("shown at 512x307 of 1000x600, not an integer scale", p.Lines[0]));

        var native = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Odd }, source_provider: "*all", project: Images(scale: "native")));
        var files = Files(native).Where(f => f.GetProperty("kind").GetString() == "overview").Select(Written).ToList();
        var panels = files.SelectMany(Panels).ToList();
        Assert.All(panels.Where(p => p.Get("provider") == "ImgBig"), p => Assert.Equal("shown at native size, 2048x2048", p.Lines[0]));
        Assert.All(panels.Where(p => p.Get("provider") == "ImgSmall"), p => Assert.Equal("shown at native size, 1000x600", p.Lines[0]));
        Assert.Contains(files, f => Size(f).Width >= 2048);
    }

    /// <summary>A shrunk copy's texel is the average of the source texels it covers: the 1000×600 picture's alpha at
    /// shown (1, 1) covers x 1-2, y 1-2, alpha 2, 3, 3 and 4.</summary>
    [Fact]
    public void AShrunkTexelIsTheBoxAverage()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Odd }, source_provider: "*all", project: Images()));
        var file = Written(Files(rows)[0]);
        var alpha = Panels(file).Single(p => p.Get("provider") == "ImgSmall" && p.Lines.Contains("panel: alpha"));
        using var png = SKBitmap.Decode(file);
        Assert.Equal(3, png.GetPixel(alpha.X + 1, alpha.Y + 1).Red);
    }

    /// <summary>The default detail is the centre, 512 texels across the copy with the most, the same UV share of the other.</summary>
    [Fact]
    public void TheDefaultDetailIs512TexelsOfTheLargestCopy()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Odd }, source_provider: "*all", project: Images()));
        var panels = Panels(Written(Files(rows).Single(f => f.GetProperty("kind").GetString() == "detail")));
        Assert.All(panels.Where(p => p.Get("provider") == "ImgBig"), p => Assert.Equal("native texels of mip 0 (2048x2048): x 768-1279, y 768-1279", p.Lines[0]));
        Assert.All(panels.Where(p => p.Get("provider") == "ImgSmall"), p => Assert.Equal("native texels of mip 0 (1000x600): x 375-624, y 225-374", p.Lines[0]));
    }

    /// <summary>A float copy is drawn clamped to 0-1, and its label says so.</summary>
    [Fact]
    public void AFloatCopyIsDrawnClamped()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Float }, project: Images()));
        var file = Written(Files(rows)[0]);
        var colour = Panels(file).Single(p => p.Lines.Contains("panel: colour"));
        Assert.Equal("shown at native size, 1x1, float clamped to 0-1", colour.Lines[0]);
        using var png = SKBitmap.Decode(file);
        var px = png.GetPixel(colour.X, colour.Y);
        Assert.Equal((64, 128, 255), (px.Red, px.Green, px.Blue));
    }

    /// <summary>A copy refused after it was decoded (a float infinity) has its panel emptied and says why.</summary>
    [Fact]
    public void ACopyRefusedAfterItsDecodeHasAnEmptyPanel()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Infinite }, project: Images()));
        Assert.Equal(TexturePixels.NotFinite, rows[0].GetProperty("pixel_error").GetString());
        var file = Written(Files(rows)[0]);
        using var png = SKBitmap.Decode(file);
        foreach (var p in Panels(file))
        {
            Assert.Contains("pixels not drawn", p.Lines);
            Assert.Equal(TexturePixels.NotFinite, p.Get("pixel_error"));
            var px = png.GetPixel(p.X, p.Y);
            Assert.Equal((32, 32, 32), (px.Red, px.Green, px.Blue));
        }
    }

    /// <summary>A float copy whose mip 1 holds an infinity, cropped at mip 1, has every panel emptied and says why.</summary>
    [Fact]
    public void ACopyNonFiniteInALowerMipHasAnEmptyPanel()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.InfiniteMip1 },
                                               project: Images(new AssetTools.TextureCropArg { mip = 1 })));
        Assert.Equal(TexturePixels.NotFinite, rows[0].GetProperty("pixel_error").GetString());
        var files = Files(rows);
        Assert.Equal(["overview", "detail"], files.Select(f => f.GetProperty("kind").GetString()));
        foreach (var f in files)
        {
            var file = Written(f);
            using var png = SKBitmap.Decode(file);
            foreach (var p in Panels(file))
            {
                Assert.Contains("pixels not drawn", p.Lines);
                Assert.Equal(TexturePixels.NotFinite, p.Get("pixel_error"));
                var px = png.GetPixel(p.X, p.Y);
                Assert.Equal((32, 32, 32), (px.Red, px.Green, px.Blue));
            }
        }
    }

    /// <summary>A cubemap is drawn from its first face, and its label says which slice of how many.</summary>
    [Fact]
    public void ACubeIsDrawnFromItsFirstFace()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Cube }, project: Images()));
        var file = Written(Files(rows)[0]);
        var colour = Panels(file).Single(p => p.Lines.Contains("panel: colour"));
        Assert.Equal("shown at native size, 4x4, slice 0 of 6", colour.Lines[0]);
        using var png = SKBitmap.Decode(file);
        Assert.Equal(40, png.GetPixel(colour.X + 3, colour.Y + 3).Red);
    }

    /// <summary>An archived copy is laid out from its entry's header and drawn like a loose one.</summary>
    [Fact]
    public void AnArchivedCopyIsDrawn()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Archived }, project: Images()));
        Assert.Equal("ImgArc", rows[0].GetProperty("provider_mod").GetString());
        var file = Written(Files(rows)[0]);
        var colour = Panels(file).Single(p => p.Lines.Contains("panel: colour"));
        Assert.Equal("shown at native size, 4x4", colour.Lines[0]);
        using var png = SKBitmap.Decode(file);
        var px = png.GetPixel(colour.X + 2, colour.Y + 3);
        var (r, g, _, _) = TextureImageWorld.Texel(2, 3, 4, 4);
        Assert.Equal((r, g), (px.Red, px.Green));
    }

    /// <summary>Only a format that stores alpha gets an alpha panel.</summary>
    [Fact]
    public void OnlyAFormatThatStoresAlphaHasAnAlphaPanel()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.NoAlpha }, project: Images()));
        Assert.Equal("none", rows[0].GetProperty("alpha_storage").GetString());
        foreach (var file in Files(rows).Select(Written))
            Assert.Equal(["panel: colour"], Panels(file).SelectMany(p => p.Lines.Where(l => l.StartsWith("panel: "))));
    }

    // ---- crop -----------------------------------------------------------------------------------------------

    /// <summary>A crop cuts the same UV region of a 64 px and a 32 px copy of one picture, each at native texels.</summary>
    [Fact]
    public void ACropCutsTheSameRegionAtTwoResolutions()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Uv }, source_provider: "*all",
                                               project: Images(new AssetTools.TextureCropArg { u = 0.25, v = 0.25, size = 0.25 })));
        var file = Written(Files(rows).Single(f => f.GetProperty("kind").GetString() == "detail"));
        var panels = Panels(file);
        using var png = SKBitmap.Decode(file);
        foreach (var (provider, side, from, to) in new[] { ("ImgBig", 64, 8, 23), ("ImgSmall", 32, 4, 11) })
        {
            var colour = panels.Single(p => p.Get("provider") == provider && p.Lines.Contains("panel: colour"));
            Assert.Equal($"native texels of mip 0 ({side}x{side}): x {from}-{to}, y {from}-{to}", colour.Lines[0]);
            // Its first texel is the picture's at UV 0.125 in both: red and green 32.
            var px = png.GetPixel(colour.X, colour.Y);
            Assert.Equal((32, 32, 0), (px.Red, px.Green, px.Blue));
            var last = png.GetPixel(colour.X + to - from, colour.Y + to - from);
            var (r, g, _, _) = TextureImageWorld.Texel(to, to, side, side);
            Assert.Equal((r, g), (last.Red, last.Green));
            var alpha = panels.Single(p => p.Get("provider") == provider && p.Lines.Contains("panel: alpha"));
            var a = png.GetPixel(alpha.X, alpha.Y);
            Assert.Equal(TextureImageWorld.Texel(from, from, side, side).A, a.Red);
        }
    }

    /// <summary>A crop mip past a one-mip copy's chain cuts that copy's last mip, and says so; each copy's texels are its
    /// crop mip's.</summary>
    [Fact]
    public void ACropMipPastACopysChainIsItsLast()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Uv }, source_provider: "*all",
                                               project: Images(new AssetTools.TextureCropArg { mip = 2, size = 0.5 })));
        var file = Written(Files(rows).Single(f => f.GetProperty("kind").GetString() == "detail"));
        var panels = Panels(file);
        Assert.All(panels.Where(p => p.Get("provider") == "ImgBig"), p => Assert.Equal("native texels of mip 2 (16x16): x 4-11, y 4-11", p.Lines[0]));
        Assert.All(panels.Where(p => p.Get("provider") == "ImgSmall"), p => Assert.Equal("native texels of mip 0 (32x32): x 8-23, y 8-23", p.Lines[0]));
        // Each panel's texels are its own mip's: both regions start at UV 0.25, red and green 64.
        using var png = SKBitmap.Decode(file);
        foreach (var colour in panels.Where(p => p.Lines.Contains("panel: colour")))
        {
            var px = png.GetPixel(colour.X, colour.Y);
            Assert.Equal((64, 64), (px.Red, px.Green));
        }
    }

    // ---- a copy that is not drawn ---------------------------------------------------------------------------

    /// <summary>A copy refused for pixels has an empty panel in both images, labelled with its pixel_error.</summary>
    [Fact]
    public void ARefusedCopyHasAnEmptyPanelSayingWhy()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Refused }, source_provider: "*all", project: Images()));
        var why = rows[0].GetProperty("pixel_error").GetString();
        foreach (var file in Files(rows).Select(Written))
        {
            var panels = Panels(file);
            var refused = Assert.Single(panels, p => p.Get("provider") == "ImgBig");
            Assert.Equal("pixels not drawn", refused.Lines.Single(l => l.StartsWith("pixels not") || l.StartsWith("shown") || l.StartsWith("native")));
            Assert.Equal(why, refused.Get("pixel_error"));
            using var png = SKBitmap.Decode(file);
            var px = png.GetPixel(refused.X + refused.Width - 1, refused.Y + refused.Height - 1);
            Assert.Equal((32, 32, 32), (px.Red, px.Green, px.Blue));
            Assert.Equal(2, panels.Count(p => p.Get("provider") == "ImgSmall"));
        }
    }

    // ---- writes ---------------------------------------------------------------------------------------------

    /// <summary>A file the write finds is said as place says it: the same bytes, or another file it replaced; a folder
    /// that cannot be written is each image's error, and the call still answers.</summary>
    [Fact]
    public void AReplacedFileAndAFailedWrite()
    {
        var first = Files(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.One }, project: Images())));
        Assert.All(first, f => Assert.False(f.GetProperty("replaced").GetBoolean()));
        var again = Files(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.One }, project: Images())));
        Assert.All(again, f => Assert.True(f.GetProperty("replaced_same_bytes").GetBoolean()));
        Assert.Equal(WriteSentences.Twins.FileSameBytes, again[0].GetProperty("replaced_note").GetString());

        File.WriteAllBytes(Written(again[0]), [1, 2, 3]);
        var replaced = Files(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.One }, project: Images())))[0];
        Assert.True(replaced.GetProperty("replaced").GetBoolean());
        Assert.False(replaced.GetProperty("replaced_same_bytes").GetBoolean());
        // The note says only what the write knows: other bytes were there, not whose they were.
        Assert.Equal("another file was at that path in the images folder and has been REPLACED; houseCARL keeps no backup.",
                     replaced.GetProperty("replaced_note").GetString());

        // A folder that is a file cannot hold the PNGs.
        Directory.CreateDirectory(_dir);
        var blocked = Path.Combine(_dir, "a-file");
        File.WriteAllText(blocked, "");
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.One }, project: new AssetTools.AssetProject
            { form = "texture", pixels = true, images = blocked }));
        Assert.True(rows[0].TryGetProperty("pixels_0_255", out _));
        Assert.All(Files(rows), f =>
        {
            Assert.False(f.GetProperty("written").GetBoolean());
            Assert.StartsWith("could not write it: ", f.GetProperty("error").GetString());
            Assert.False(f.GetProperty("replaced").GetBoolean());
        });
    }

    /// <summary>Under images every other key of every row is the one the same call gives without images.</summary>
    [Fact]
    public void UnderImagesEveryOtherKeyIsThePixelAnswers()
    {
        string[] paths = [TextureImageWorld.Uv, TextureImageWorld.Refused, TextureImageWorld.One];
        static List<string> Keys(string answer) => Rows(answer).Select(r => string.Join(",", r.EnumerateObject()
            .Where(p => p.Name != "images").Select(p => p.Name + "=" + p.Value.GetRawText()))).ToList();
        Assert.Equal(Keys(AssetTools.AssetStatus(w.Svc, paths, source_provider: "*all", project: new AssetTools.AssetProject { form = "texture", pixels = true })),
                     Keys(AssetTools.AssetStatus(w.Svc, paths, source_provider: "*all", project: Images())));
    }

    // ---- echo -----------------------------------------------------------------------------------------------

    /// <summary>A to_file= result's head echoes the folder, the crop and the scale; the inline head says them too.</summary>
    [Fact]
    public void TheToFileHeadEchoesCropAndScale()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "images.jsonl");
        var crop = new AssetTools.TextureCropArg { u = 0.25, v = 0.75, size = 0.5 };
        var manifest = Doc(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Uv }, source_provider: "*all", to_file: file,
                                                  project: Images(crop, "native")));
        Assert.False(manifest.TryGetProperty("error", out var e), e.ToString());
        var query = JsonDocument.Parse(File.ReadLines(file).First()).RootElement.GetProperty("query");
        Assert.Equal("texture, pixels, images", query.GetProperty("project").GetString());
        Assert.Equal(_dir, query.GetProperty("images").GetString());
        Assert.Equal("u 0.25, v 0.75, size 0.5, mip 0", query.GetProperty("crop").GetString());
        Assert.Equal("native", query.GetProperty("scale").GetString());
        RowSchemaAgreement.AssertAgrees(file);

        var inline = Doc(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.One }, project: Images()));
        Assert.Equal(("u 0.5, v 0.5, size default, mip 0", "fitted"), (inline.GetProperty("crop").GetString(), inline.GetProperty("scale").GetString()));
    }

    // ---- refusals -------------------------------------------------------------------------------------------

    [Fact]
    public void ImagesWithoutPixelsAreRefused() =>
        Assert.Equal("project.images needs project.pixels=true; the images are drawn from the decoded pixels.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.One }, project: new AssetTools.AssetProject { form = "texture", images = _dir })));

    [Fact]
    public void ACropWithoutImagesIsRefused() =>
        Assert.Equal("project.crop needs project.images; it moves the detail image's region.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.One }, project: new AssetTools.AssetProject
                { form = "texture", pixels = true, crop = new AssetTools.TextureCropArg { size = 0.5 } })));

    [Fact]
    public void AScaleWithoutImagesIsRefused() =>
        Assert.Equal("project.scale needs project.images; it sizes the overview image.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.One }, project: new AssetTools.AssetProject { form = "texture", pixels = true, scale = "native" })));

    [Fact]
    public void AFolderThatIsNotAbsoluteIsRefused() =>
        Assert.Equal("project.images='pngs' is not an absolute folder path; pass one, e.g. 'D:/texture-images'.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.One }, project: new AssetTools.AssetProject { form = "texture", pixels = true, images = "pngs" })));

    [Fact]
    public void AScaleThatIsNotNativeIsRefused() =>
        Assert.Equal("project.scale='half' is not a scale; the one scale is \"native\".",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.One }, project: Images(scale: "half"))));

    [Theory]
    [InlineData(-0.1, 0.5, 0.5, 0)]
    [InlineData(0.5, 1.5, 0.5, 0)]
    [InlineData(0.5, 0.5, 0, 0)]
    [InlineData(0.5, 0.5, 1.5, 0)]
    [InlineData(0.5, 0.5, 0.5, -1)]
    public void ACropOutOfRangeIsRefused(double u, double v, double size, int mip) =>
        Assert.Equal("project.crop takes u and v from 0 to 1, size over 0 up to 1, and mip 0 or more.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.One }, project: Images(new AssetTools.TextureCropArg { u = u, v = v, size = size, mip = mip }))));

    /// <summary>A crop whose region would not fit a 1,568 px PNG is refused before any copy is decoded.</summary>
    [Fact]
    public void ACropPastTheFitIsRefused()
    {
        Assert.Equal($"project.crop cuts 2048x2048 texels of copy 1 of '{TextureImageWorld.Odd}', past the 1,568 px a detail image holds with its label; pass a smaller crop size.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Odd }, source_provider: "*all", project: Images(new AssetTools.TextureCropArg { size = 1 }))));
        Assert.False(Directory.Exists(_dir));
    }

    /// <summary>A crop whose detail with its label is exactly 1,568 px wide or tall is drawn, not refused.</summary>
    [Theory]
    [InlineData(TextureImageWorld.Wide, 1568, 64)]
    [InlineData(TextureImageWorld.Tall, 64, 1380)]
    public void ACropThatJustFitsIsDrawn(string path, int width, int height)
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { path }, project: Images(new AssetTools.TextureCropArg { size = 1 })));
        var file = Written(Files(rows).Single(f => f.GetProperty("kind").GetString() == "detail"));
        var colour = Panels(file).Single(p => p.Lines.Contains("panel: colour"));
        Assert.Equal($"native texels of mip 0 ({width}x{height}): x 0-{width - 1}, y 0-{height - 1}", colour.Lines[0]);
        Assert.Equal(TextureImages.Fit, Math.Max(colour.Width, colour.Height + 188));
    }

    /// <summary>The caps let through exactly C PNGs and Cb bytes of pixels, and refuse one more of either.</summary>
    [Fact]
    public void TheCapsHoldAtTheirBounds()
    {
        Assert.Null(TextureImageCaps.Refusal(120, 2_000_000_000, false));
        Assert.StartsWith("error: the images would be 121 PNG files", TextureImageCaps.Refusal(121, 2_000_000_000, false));
        Assert.StartsWith("error: the images would hold 2,000,000,001 bytes", TextureImageCaps.Refusal(120, 2_000_000_001, false));
    }

    /// <summary>Past C PNGs the call is refused before any copy is decoded: 40 copies at native size, crop whole, are
    /// 80 overview and 80 detail PNGs.</summary>
    [Fact]
    public void PastThePngCapIsRefused()
    {
        Assert.Equal("the images would be 160 PNG files, over the cap of 120; leave scale unset, pass a smaller crop size, narrow the selection, or page with limit and offset.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Forty }, source_provider: "*all",
                                         project: Images(new AssetTools.TextureCropArg { size = 1 }, "native"))));
        Directory.CreateDirectory(_dir);
        Assert.Equal("the images would be 160 PNG files, over the cap of 120; leave scale unset, pass a smaller crop size, narrow the selection, or drop to_file= and page with limit and offset.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Forty }, source_provider: "*all", to_file: Path.Combine(_dir, "c.jsonl"),
                                         project: Images(new AssetTools.TextureCropArg { size = 1 }, "native"))));
        Assert.Empty(Directory.EnumerateFiles(_dir));
    }

    /// <summary>The caps hold the call's PNGs, every path's summed: 31 paths of 4 PNGs (the winner's 1,024 px copy at native
    /// size, crop whole: a colour and an alpha PNG each) are 124, and a 12,288 px copy at native size twice holds about
    /// 2.45 GB of pixels, though each path alone is under both caps.</summary>
    [Fact]
    public void TheCapsAreSummedAcrossPaths()
    {
        Assert.Equal("the images would be 124 PNG files, over the cap of 120; leave scale unset, pass a smaller crop size, narrow the selection, or page with limit and offset.",
            Error(AssetTools.AssetStatus(w.Svc, Enumerable.Repeat(TextureImageWorld.Forty, 31).ToArray(),
                                         project: Images(new AssetTools.TextureCropArg { size = 1 }, "native"))));
        Assert.StartsWith("the images would hold ",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Big, TextureImageWorld.Big }, project: Images(scale: "native"))));
        Assert.False(Directory.Exists(_dir));
    }

    /// <summary>Past Cb bytes of pixels the call is refused before any copy is decoded: one 16,384 px copy at native size
    /// is a colour and an alpha PNG of over a gigabyte each. The figure is every PNG's width x height x 4, its label band
    /// (188 px: ten labelled keys and three more lines, 14 px each, and 6) and gaps included: two overview PNGs of 16,384
    /// x (16,384 + 188) and one detail PNG of two 512 px panels, 1,032 x (512 + 188).</summary>
    [Fact]
    public void PastTheByteCapIsRefused()
    {
        var error = Error(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Huge }, project: Images(scale: "native")));
        Assert.Equal($"the images would hold {4L * (2 * 16384 * (16384 + 188) + 1032 * (512 + 188)):N0} bytes of pixels (width x height x 4 of each PNG), " +
                     "over the cap of 2,000,000,000; leave scale unset, narrow the selection, or page with limit and offset.", error);
        Assert.False(Directory.Exists(_dir));
    }

    /// <summary>The caps refuse before any copy is decoded: the refused call allocates a fraction of the 16,384 px copy's
    /// gigabyte of decoded texels.</summary>
    [Fact]
    public void TheCapsRefuseBeforeTheDecode()
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        Error(AssetTools.AssetStatus(w.Svc, new[] { TextureImageWorld.Huge }, project: Images(scale: "native")));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 64L << 20);
    }

    /// <summary>The tool description spells the sizes and caps the code holds.</summary>
    [Fact]
    public void TheDescribedSizesAreTheSizes()
    {
        Assert.Equal((TextureImages.Fit.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), TextureImages.MinSide.ToString(), TextureImages.DetailTexels.ToString()),
                     (TextureImages.FitText, TextureImages.MinSideText, TextureImages.DetailTexelsText));
        Assert.Equal((TextureImageCaps.Pngs.ToString(), TextureImageCaps.Bytes.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)),
                     (TextureImageCaps.PngsText, TextureImageCaps.BytesText));
    }
}
