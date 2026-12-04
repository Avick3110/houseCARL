using System.Text.Json;
using HousecarlMcp;
using SkiaSharp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>asset_status project={form:"texture", pixels, images, crop, scale} (#1507): every refusal, the bounds, the
/// pixel facts, each pixel finding and its never-matters twin, relation between providers, slot use, and the PNGs.</summary>
[Trait("tier", "integration")]
public sealed class TexturePixelTests(TexturePixelWorld w) : IClassFixture<TexturePixelWorld>, IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-texture-pixels-out-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static readonly AssetTools.AssetProject Pixels = new() { form = "texture", pixels = true };

    AssetTools.AssetProject Images(AssetTools.TextureCropArg? crop = null, string? scale = null)
        => new() { form = "texture", pixels = true, images = _dir, crop = crop, scale = scale };

    static JsonElement Doc(string answer) => JsonDocument.Parse(answer).RootElement;
    static List<JsonElement> Rows(string answer) => Doc(answer).GetProperty("rows").EnumerateArray().ToList();
    static string Error(string answer) => Doc(answer).GetProperty("error").GetString()!;

    JsonElement Winner(string path, AssetTools.AssetProject? project = null)
        => Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { path }, project: project ?? Pixels)));

    static string[] Kinds(JsonElement row) => row.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("kind").GetString()!).ToArray();

    // ---- refusals ----------------------------------------------------------------------------------------------

    [Fact]
    public void ImagesWithoutPixelsAreRefused() =>
        Assert.Equal("project.images needs project.pixels=true; the images are drawn from the decoded pixels.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Grid }, project: new AssetTools.AssetProject { form = "texture", images = _dir })));

    [Fact]
    public void ACropWithoutImagesIsRefused() =>
        Assert.Equal("project.crop needs project.images; it re-draws the detail image.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Grid },
                project: new AssetTools.AssetProject { form = "texture", pixels = true, crop = new() { size = 0.5 } })));

    [Fact]
    public void AScaleWithoutImagesIsRefused() =>
        Assert.Equal("project.scale needs project.images; it sizes the overview image.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Grid },
                project: new AssetTools.AssetProject { form = "texture", pixels = true, scale = "native" })));

    [Fact]
    public void AScaleThatIsNotNativeIsRefused() =>
        Assert.Equal("project.scale='half' is not a scale; the one scale is \"native\".",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Grid }, project: Images(scale: "half"))));

    [Fact]
    public void ARelativeImagesFolderIsRefused() =>
        Assert.Equal("project.images must be an absolute folder path; got 'pngs'.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Grid },
                project: new AssetTools.AssetProject { form = "texture", pixels = true, images = "pngs" })));

    [Fact]
    public void ACropOutsideItsRangeIsRefused() =>
        Assert.Equal("project.crop needs size over 0 up to 1, u and v in 0-1 and mip 0 or more.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Grid }, project: Images(new() { u = 1.5, size = 0.5 }))));

    [Fact]
    public void PixelWorkPastTheCopyBoundIsRefused()
    {
        Assert.Equal("pixel work reads 41 texture copies, over the bound of 40; narrow the selection to a path, a folder or one mod, or page with limit and offset.",
            Error(AssetTools.AssetStatus(w.Svc, under: new[] { TexturePixelWorld.ManyFolder }, project: Pixels)));
        // A window of the bound is served: paging is the way through.
        var page = Doc(AssetTools.AssetStatus(w.Svc, under: new[] { TexturePixelWorld.ManyFolder }, limit: 40, project: Pixels));
        Assert.False(page.TryGetProperty("error", out _));
        Assert.NotEmpty(page.GetProperty("rows").EnumerateArray());
    }

    [Fact]
    public void PixelWorkToAFileCountsTheWholeSelection()
    {
        Directory.CreateDirectory(_dir);
        Assert.Equal("pixel work reads 41 texture copies, over the bound of 40; narrow the selection to a path, a folder or one mod, or page with limit and offset.",
            Error(AssetTools.AssetStatus(w.Svc, under: new[] { TexturePixelWorld.ManyFolder }, limit: 5, to_file: Path.Combine(_dir, "many.jsonl"), project: Pixels)));
    }

    /// <summary>Every copy a call reads is counted: under '*all' a path counts each provider.</summary>
    [Fact]
    public void EveryProvidersCopyCountsTowardTheBound()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Rel }, source_provider: "*all", project: Pixels));
        Assert.Equal(5, rows.Count);
    }

    [Fact]
    public void ImagesPastTheByteCapAreRefusedBeforeAnyPixelIsRead()
    {
        // One 16,384-square BC1 copy at native size: a colour and an alpha panel of 16,384² × 4 bytes each, and the
        // detail's two 512² panels.
        var answer = AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Huge }, project: Images(scale: "native"));
        Assert.Equal("the images would draw 2,149,580,800 raw bytes (width x height x 4 per panel), over the cap of 2,000,000,000; " +
                     "draw fewer paths, a smaller crop, or leave scale unset.", Error(answer));
        Assert.False(Directory.Exists(_dir));
    }

    /// <summary>The PNG count needs no refusal: two per path, and the copy bound already caps the paths.</summary>
    [Fact]
    public void AFullWindowWritesTwoImagesAPath()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, under: new[] { TexturePixelWorld.ManyFolder }, limit: TextureBounds.PixelCopies, project: Images()));
        Assert.Equal(2 * TextureBounds.PixelCopies, Directory.GetFiles(_dir, "*.png").Length);
        Assert.All(rows, r => Assert.Equal(["overview", "detail"], r.GetProperty("images").EnumerateArray().Select(i => i.GetProperty("kind").GetString()!)));
    }

    // ---- pixel facts and findings ------------------------------------------------------------------------------

    [Fact]
    public void AlphaPerMipAndCoverageAtTheShapesThreshold()
    {
        var row = Winner(TexturePixelWorld.LeafD);
        var mips = row.GetProperty("alpha_by_mip").EnumerateArray().ToList();
        Assert.Equal(5, mips.Count);
        Assert.Equal((0, 255, 127.5), (mips[0].GetProperty("min").GetInt32(), mips[0].GetProperty("max").GetInt32(), mips[0].GetProperty("mean").GetDouble()));
        var cover = Assert.Single(mips[0].GetProperty("coverage").EnumerateArray());
        Assert.Equal((128, 0.5), (cover.GetProperty("threshold").GetInt32(), cover.GetProperty("share").GetDouble()));
        Assert.Equal(0.0, mips[1].GetProperty("coverage")[0].GetProperty("share").GetDouble());
        Assert.Contains("effect_unsettled:material_and_vertex_alpha", row.GetProperty("caveats").EnumerateArray().Select(c => c.GetString()));
    }

    /// <summary>G7 rows 29, 40: with no env mask the reflection is masked by normal alpha; white alpha reflects everywhere.</summary>
    [Fact]
    public void AnEnvShapeWithNoMaskAndWhiteNormalAlphaIsAFinding()
    {
        var row = Winner(TexturePixelWorld.EnvN);
        var f = Assert.Single(row.GetProperty("findings").EnumerateArray());
        Assert.Equal(("env_by_normal_alpha", @"meshes\pix\env.nif", "Env", 1),
                     (f.GetProperty("kind").GetString(), f.GetProperty("mesh").GetString(), f.GetProperty("shape").GetString(), f.GetProperty("shapes").GetInt32()));
        Assert.Equal("Normal", row.GetProperty("class").GetString());
    }

    [Fact]
    public void AnEnvShapeWithAMaskIsNoFinding() => Assert.Empty(Kinds(Winner(TexturePixelWorld.EnvMaskedN)));

    /// <summary>Audit §3, C13: near-black normal alpha is intended matte, a fact and never a finding, even on an env
    /// shape with no mask.</summary>
    [Fact]
    public void NearBlackNormalAlphaIsNoFinding()
    {
        var row = Winner(TexturePixelWorld.MatteN);
        Assert.Empty(Kinds(row));
        Assert.Equal(5, row.GetProperty("alpha_by_mip")[0].GetProperty("max").GetInt32());
    }

    /// <summary>Audit §3: a shape whose slot 5 reads no env mask has no env path, so white normal alpha is no finding.</summary>
    [Fact]
    public void WhiteNormalAlphaOnAShapeWithNoEnvIsNoFinding() => Assert.Empty(Kinds(Winner(TexturePixelWorld.PlainN)));

    [Fact]
    public void ANormalMapWithAValidNormalWhereAlphaIsZeroIsNoFinding()
    {
        var row = Winner(TexturePixelWorld.CleanN);
        Assert.Empty(Kinds(row));
        Assert.Equal(0.0, row.GetProperty("normal").GetProperty("near_black_where_alpha_zero_share").GetDouble());
    }

    /// <summary>Decision 10: unreached, a texture named _n is taken for a normal map, said as a guess.</summary>
    [Fact]
    public void AnUnreachedNormalMapsClassIsGuessedFromItsName()
    {
        var row = Winner(TexturePixelWorld.LooseN);
        Assert.Equal(("Normal", "path_guess"), (row.GetProperty("class").GetString(), row.GetProperty("class_source").GetString()));
        Assert.Equal(1.0, row.GetProperty("normal").GetProperty("near_black_where_alpha_zero_share").GetDouble());
        Assert.Empty(Kinds(row));   // a finding needs a shape that reads it
    }

    /// <summary>Each record keeps its own mark: one assumed in one use and settled in none counts as assumed only.</summary>
    [Fact]
    public void SlotUseCountsARecordAssumedOnlyWhereNoSettledRouteReachesIt()
    {
        var a = new Mutagen.Bethesda.Plugins.FormKey(Mutagen.Bethesda.Plugins.ModKey.FromFileName("A.esp"), 0x800);
        var b = new Mutagen.Bethesda.Plugins.FormKey(Mutagen.Bethesda.Plugins.ModKey.FromFileName("A.esp"), 0x801);
        HousecarlCore.TextureUse Use(string mesh, IReadOnlyList<Mutagen.Bethesda.Plugins.FormKey> records, IReadOnlyList<Mutagen.Bethesda.Plugins.FormKey> assumed) =>
            new(@"textures\t\d.dds", HousecarlCore.ReachVia.Mesh, mesh, 0, "S", 0, null, new HousecarlCore.TextureSlotUse(HousecarlCore.SlotRead.Read, "Diffuse"),
                null, records, false, assumed.Count > 0) { Assumed = assumed };
        var one = Assert.Single(TexturePixelPass.Group([Use(@"meshes\a.nif", [a, b], [b])]));
        Assert.Equal((1, 1), (one.Records, one.RecordsAssumed));
        var two = Assert.Single(TexturePixelPass.Group([Use(@"meshes\a.nif", [a, b], [b]), Use(@"meshes\b.nif", [b], [])]));
        Assert.Equal((2, 0, 2), (two.Records, two.RecordsAssumed, two.Meshes));
    }

    [Fact]
    public void ARowWhoseUseChangesUnderTheWiderBindingSaysSo()
    {
        var ask = new TextureAsk(TextureCopies.Winner, null, true);
        var header = HousecarlCore.TextureHeader.Read(new byte[] { 0 }, 0);
        string Caveats(bool uncertain)
        {
            using var ms = new MemoryStream();
            using (var jw = new System.Text.Json.Utf8JsonWriter(ms))
                TextureFields.WriteRow(jw, new TextureRow("t.dds", "M", "loose", "M", true, 1, null, header, null, null) { BindingUncertain = uncertain }, ask);
            return JsonDocument.Parse(ms.ToArray()).RootElement.GetProperty("caveats").GetRawText();
        }
        Assert.Contains("bsa_binding_uncertain", Caveats(true));
        Assert.DoesNotContain("bsa_binding_uncertain", Caveats(false));
    }

    [Fact]
    public void AnAlphaTestedShapeWithFlatAlphaIsAFinding()
    {
        var f = Assert.Single(Winner(TexturePixelWorld.CardD).GetProperty("findings").EnumerateArray());
        Assert.Equal("flat_cutout_alpha", f.GetProperty("kind").GetString());
        Assert.Equal((255.0, 128.0), (f.GetProperty("evidence").GetProperty("alpha").GetDouble(), f.GetProperty("evidence").GetProperty("threshold").GetDouble()));
    }

    /// <summary>Audit §3: diffuse alpha without an alpha property is not used for transparency.</summary>
    [Fact]
    public void FlatAlphaOnAShapeWithNoAlphaTestIsNoFinding() => Assert.Empty(Kinds(Winner(TexturePixelWorld.OpaqueD)));

    [Fact]
    public void FoliageLosingCoverageInItsMipsIsAFinding()
    {
        var f = Assert.Single(Winner(TexturePixelWorld.LeafD).GetProperty("findings").EnumerateArray());
        Assert.Equal("foliage_mip_coverage", f.GetProperty("kind").GetString());
        var e = f.GetProperty("evidence");
        Assert.Equal((128.0, 1.0, 0.5, 0.0), (e.GetProperty("threshold").GetDouble(), e.GetProperty("mip").GetDouble(),
                                              e.GetProperty("coverage_top").GetDouble(), e.GetProperty("coverage_at_mip").GetDouble()));
    }

    [Fact]
    public void FoliageKeepingItsCoverageIsNoFinding() => Assert.Empty(Kinds(Winner(TexturePixelWorld.LeafKeepD)));

    /// <summary>G5 row 47: a resize with premultiplied alpha blackens a normal map's RGB where alpha is 0.</summary>
    [Fact]
    public void ANormalMapBlackWhereAlphaIsZeroIsAFinding()
    {
        var row = Winner(TexturePixelWorld.BlackN);
        Assert.Equal(["normal_black_rgb"], Kinds(row));
        var n = row.GetProperty("normal");
        Assert.Equal((128, 1.0), (n.GetProperty("alpha_zero_texels").GetInt32(), n.GetProperty("near_black_where_alpha_zero_share").GetDouble()));
        Assert.Equal(0.5, n.GetProperty("z_negative_share").GetDouble());
    }

    [Fact]
    public void TheSamePixelsReadAsADiffuseAreNoFinding()
    {
        var row = Winner(TexturePixelWorld.BlackDiffuse);
        Assert.Empty(Kinds(row));
        Assert.Equal(("Diffuse", "reach"), (row.GetProperty("class").GetString(), row.GetProperty("class_source").GetString()));
        Assert.Equal(JsonValueKind.Null, row.GetProperty("normal").ValueKind);
    }

    [Fact]
    public void ACopyWhosePixelsAreRefusedSaysWhyOnItsRow()
    {
        var row = Winner(TexturePixelWorld.Odd);
        Assert.Equal("It is block-compressed with a side that is not a multiple of 4, so its pixels are not read.", row.GetProperty("pixel_error").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("alpha_by_mip").ValueKind);
    }

    [Fact]
    public void RepeatedHalvesAreMeasured()
    {
        var grid = Winner(TexturePixelWorld.Grid);       // a ramp: each half is the other plus a constant, so they correlate fully
        Assert.Equal((1.0, 1.0), (grid.GetProperty("halves_corr_left_right").GetDouble(), grid.GetProperty("halves_corr_top_bottom").GetDouble()));
        var noise = Winner(TexturePixelWorld.Rel);       // noise: its halves are unrelated
        Assert.InRange(noise.GetProperty("halves_corr_left_right").GetDouble(), -0.5, 0.5);
        Assert.Equal(JsonValueKind.Null, Winner(TexturePixelWorld.CardD).GetProperty("halves_corr_left_right").ValueKind);   // flat: no correlation
    }

    // ---- slot use ----------------------------------------------------------------------------------------------

    [Fact]
    public void SlotUseSaysHowTheLoadOrderUsesThePath()
    {
        var row = Winner(TexturePixelWorld.EnvN, new AssetTools.AssetProject { form = "texture", vram = true });
        var use = Assert.Single(row.GetProperty("slot_use").EnumerateArray());
        Assert.Equal((1, "Normal", "read", 1, 1, 1, 0), (use.GetProperty("slot").GetInt32(), use.GetProperty("use").GetString(), use.GetProperty("read").GetString(),
            use.GetProperty("uses").GetInt32(), use.GetProperty("meshes").GetInt32(), use.GetProperty("records").GetInt32(), use.GetProperty("records_assumed").GetInt32()));
        Assert.Equal(["mesh"], use.GetProperty("via").EnumerateArray().Select(v => v.GetString()!));
        Assert.Contains("reach_records_meshes_rules", row.GetProperty("caveats").EnumerateArray().Select(c => c.GetString()));
        Assert.False(row.TryGetProperty("alpha_by_mip", out _));   // vram alone reads no pixels
    }

    [Fact]
    public void APathNothingReachesHasNoSlotUseAndASuffixGuess()
    {
        var row = Winner(TexturePixelWorld.Odd, new AssetTools.AssetProject { form = "texture", vram = true });
        Assert.Empty(row.GetProperty("slot_use").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("class").ValueKind);
    }

    // ---- relation ----------------------------------------------------------------------------------------------

    [Fact]
    public void ProvidersRelateAsIdenticalDerivedEditedOrDifferentArt()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Rel }, source_provider: "*all", project: Pixels));
        var b = rows.Single(r => r.GetProperty("provider").GetString() == TexturePixelWorld.RelBase);
        var rel = b.GetProperty("relations").EnumerateArray().ToDictionary(r => r.GetProperty("provider").GetString()!, r => r);
        Assert.Equal("identical", rel[TexturePixelWorld.RelCopy].GetProperty("relation").GetString());
        Assert.Equal("derived", rel[TexturePixelWorld.RelHalf].GetProperty("relation").GetString());
        Assert.True(rel[TexturePixelWorld.RelHalf].GetProperty("correlation").GetDouble() >= 0.9);
        Assert.Equal("edited", rel[TexturePixelWorld.RelEdited].GetProperty("relation").GetString());
        var c = rel[TexturePixelWorld.RelEdited].GetProperty("correlation").GetDouble();
        Assert.InRange(c, 0.6, 0.9);
        // Different art is said, with no similarity score.
        Assert.Equal("different_art", rel[TexturePixelWorld.RelOther].GetProperty("relation").GetString());
        Assert.Equal(JsonValueKind.Null, rel[TexturePixelWorld.RelOther].GetProperty("correlation").ValueKind);
    }

    // ---- images ------------------------------------------------------------------------------------------------

    static byte[] Png(JsonElement row, string kind)
        => File.ReadAllBytes(row.GetProperty("images").EnumerateArray().Single(i => i.GetProperty("kind").GetString() == kind).GetProperty("path").GetString()!);

    static List<string[]> Panels(byte[] png)
        => TextureImages.ReadText(png)!.Split("\n\n").Select(p => p.Split('\n')).ToList();

    [Fact]
    public void APanelsLabelIsItsRowsFieldText()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Grid }, source_provider: "*all", project: Images()));
        var panels = Panels(Png(rows[0], "overview"));
        Assert.Equal(2, panels.Count);   // no alpha stored: one colour panel a copy, winner first
        var keys = TextureFields.LabelKeys(new TextureAsk(TextureCopies.All, null, false, Pixels: true, Images: _dir));
        for (int i = 0; i < 2; i++)
        {
            var want = keys.Select(k => $"{k}: " + (rows[i].GetProperty(k) is { ValueKind: JsonValueKind.String } s ? s.GetString() : rows[i].GetProperty(k).GetRawText()));
            Assert.Equal([$"panel {i + 1}", .. want, "panel: colour"], panels[i][..^1]);
        }
    }

    [Fact]
    public void TheOverviewFitsAndItsLabelledScaleIsExact()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Big }, source_provider: "*all", project: Images()));
        var png = Png(rows[0], "overview");
        using var bmp = SKBitmap.Decode(png);
        Assert.True(bmp.Width <= TextureImages.Fit && bmp.Height <= TextureImages.Fit, $"{bmp.Width}x{bmp.Height}");
        var panels = Panels(png);
        // Each copy at 512 px: the 4096 one at 1/8, the 1024 one at 1/2, colour and alpha (BC1 stores one bit) side by side.
        Assert.Equal(["shown at 1/8 of 4096x4096", "shown at 1/8 of 4096x4096", "shown at 1/2 of 1024x1024", "shown at 1/2 of 1024x1024"],
                     panels.Select(p => p[^1]));
        Assert.Equal(3 * 512 + 2 * 8, bmp.Width);
    }

    [Fact]
    public void ACropDrawsTheSameUvRegionOfEveryCopyAtNativeTexels()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Grid }, source_provider: "*all",
                                               project: Images(new() { u = 0.25, v = 0.25, size = 0.25 })));
        var png = Png(rows[0], "detail");
        var panels = Panels(png);
        Assert.Equal("native texels of mip 0 (64x64): x 8-23, y 8-23", panels[0][^1]);
        Assert.Equal("native texels of mip 0 (32x32): x 4-11, y 4-11", panels[1][^1]);
        using var bmp = SKBitmap.Decode(png);
        // The first texel of each panel is UV (0.125, 0.125): red and green 32 on both copies.
        var hi = bmp.GetPixel(0, 0);
        var lo = bmp.GetPixel(180 + 8, 0);
        Assert.Equal((32, 32), (hi.Red, hi.Green));
        Assert.Equal((32, 32), (lo.Red, lo.Green));
        Assert.Equal((92, 92), (bmp.GetPixel(15, 15).Red, bmp.GetPixel(15, 15).Green));   // 16 native texels on the 64 copy
    }

    [Fact]
    public void ARewrittenImageSaysItReplacedTheSameBytes()
    {
        Winner(TexturePixelWorld.Grid, Images());
        var again = Winner(TexturePixelWorld.Grid, Images()).GetProperty("images")[0];
        Assert.True(again.GetProperty("replaced").GetBoolean());
        Assert.True(again.GetProperty("replaced_same_bytes").GetBoolean());
        Assert.Equal("the image already at that path held these bytes.", again.GetProperty("replaced_note").GetString());
    }

    // ---- one table ---------------------------------------------------------------------------------------------

    /// <summary>Every key the table holds is written by some row of one call that asks for everything.</summary>
    [Fact]
    public void EveryKeyComesFromTheFieldTable()
    {
        var paths = new[] { TexturePixelWorld.EnvN, TexturePixelWorld.BlackN, TexturePixelWorld.Odd, TexturePixelWorld.Rel, TexturePixelWorld.Grid, @"textures\pix\nowhere.dds" };
        var project = new AssetTools.AssetProject { form = "texture", vram = true, pixels = true, images = _dir };
        var rows = Rows(AssetTools.AssetStatus(w.Svc, paths, source_provider: "*all", project: project));
        Assert.Equal(TextureFields.All.Select(f => f.Key).ToHashSet(), rows.SelectMany(r => r.EnumerateObject().Select(p => p.Name)).ToHashSet());
    }
}
