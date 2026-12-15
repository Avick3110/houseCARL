using System.Text.Json;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>asset_status project={form:"texture", pixels:true} (#1525): each copy's pixel facts under the key for their
/// unit, a copy's refusal on its own row, the copy bound under '*winner', '*all' and to_file=, and the answer unchanged
/// without pixels.</summary>
[Trait("tier", "integration")]
public sealed class TexturePixelFormTests(TexturePixelWorld w) : IClassFixture<TexturePixelWorld>, IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-texture-pixels-out-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static readonly AssetTools.AssetProject Texture = new() { form = "texture" };
    static readonly AssetTools.AssetProject Pixels = new() { form = "texture", pixels = true };

    static JsonElement Doc(string answer) => JsonDocument.Parse(answer).RootElement;
    static List<JsonElement> Rows(string answer) => Doc(answer).GetProperty("rows").EnumerateArray().ToList();
    static string Error(string answer) => Doc(answer).GetProperty("error").GetProperty("text").GetString()!;
    static JsonElement Row(List<JsonElement> rows, string provider) => Assert.Single(rows, r => r.GetProperty("provider").GetString() == provider);

    static string Bound(int copies, bool toFile) =>
        $"pixel work reads {copies} texture copies, over the bound of 60; narrow the selection to a path, a folder or one mod, or " +
        (toFile ? "drop to_file= and page with limit and offset." : "page with limit and offset.");

    // ---- the facts ------------------------------------------------------------------------------------------

    /// <summary>Every copy's facts, the archived one's too, each from its own bytes; identity is read as without pixels.</summary>
    [Fact]
    public void EveryCopyCarriesItsOwnPixelFacts()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Bytes }, source_provider: "*all", project: Pixels));
        Assert.Equal(3, rows.Count);
        foreach (var provider in new[] { "PxHigh", TexturePixelWorld.Archive })
        {
            var stats = Assert.Single(Row(rows, provider).GetProperty("pixels_0_255").EnumerateArray());
            Assert.Equal((0, 0, 2, 2), (stats.GetProperty("slice").GetInt32(), stats.GetProperty("mip").GetInt32(),
                                        stats.GetProperty("width_px").GetInt32(), stats.GetProperty("height_px").GetInt32()));
            Assert.Equal([0, 10, 20, 0, 255, 70, 80, 255], new[] { "r_min", "g_min", "b_min", "a_min", "r_max", "g_max", "b_max", "a_max" }
                                                                .Select(k => stats.GetProperty(k).GetDouble()));
            Assert.Equal([64.5, 40, 50, 159.5], new[] { "r_mean", "g_mean", "b_mean", "a_mean" }.Select(k => stats.GetProperty(k).GetDouble()));
            Assert.Equal((0.25, 0.5), (stats.GetProperty("alpha_zero_share").GetDouble(), stats.GetProperty("alpha_full_share").GetDouble()));
        }
        var low = Assert.Single(Row(rows, "PxLow").GetProperty("pixels_0_255").EnumerateArray());
        Assert.Equal(9, low.GetProperty("r_mean").GetDouble());
        Assert.Equal([TexturePixelWorld.Archive], Row(rows, "PxHigh").GetProperty("identical_to").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["PxHigh"], Row(rows, TexturePixelWorld.Archive).GetProperty("identical_to").EnumerateArray().Select(e => e.GetString()));
        Assert.Empty(Row(rows, "PxLow").GetProperty("identical_to").EnumerateArray());
    }

    /// <summary>A float decode's facts are under pixels_float, in the decoded float, and the row has no pixels_0_255.</summary>
    [Fact]
    public void AFloatCopysFactsAreUnderPixelsFloat()
    {
        var row = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Float }, project: Pixels)));
        Assert.False(row.TryGetProperty("pixels_0_255", out _));
        var stats = Assert.Single(row.GetProperty("pixels_float").EnumerateArray());
        Assert.Equal([0.25, 0.5, 2, 1], new[] { "r_mean", "g_mean", "b_mean", "a_mean" }.Select(k => stats.GetProperty(k).GetDouble()));
        Assert.Equal(1, stats.GetProperty("alpha_full_share").GetDouble());
    }

    /// <summary>A copy whose pixels are not read says why on its own row, beside rows that read, and the call answers.</summary>
    [Theory]
    [InlineData(TexturePixelWorld.Empty, "It is not a DDS texture, so it has no pixels to read.")]
    [InlineData(TexturePixelWorld.BcOdd, "It is block-compressed with a side that is not a multiple of 4, so its pixels are not read.")]
    [InlineData(TexturePixelWorld.Infinite, TexturePixels.NotFinite)]
    public void ACopyWhosePixelsAreNotReadIsAPixelErrorOnItsRow(string path, string why)
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { path, TexturePixelWorld.Float }, project: Pixels));
        Assert.Equal(why, rows[0].GetProperty("pixel_error").GetString());
        Assert.False(rows[0].TryGetProperty("error", out _));
        Assert.False(rows[0].TryGetProperty("pixels_0_255", out _) || rows[0].TryGetProperty("pixels_float", out _));
        Assert.True(rows[1].TryGetProperty("pixels_float", out _));
    }

    /// <summary>A float copy whose mip 1 holds an infinity is refused whichever mips are asked, its finite mip 0 too.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("[0]")]
    [InlineData("\"all\"")]
    public void ANonFiniteValueInAnyMipRefusesTheCopy(string? mips)
    {
        var project = mips is null ? Pixels : new AssetTools.AssetProject { form = "texture", pixels = true, mips = JsonDocument.Parse(mips).RootElement };
        var row = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.InfiniteMip1 }, project: project)));
        Assert.Equal(TexturePixels.NotFinite, row.GetProperty("pixel_error").GetString());
        Assert.False(row.TryGetProperty("pixels_0_255", out _) || row.TryGetProperty("pixels_float", out _));
    }

    /// <summary>A refused copy keeps its header facts and, under '*all', its identity.</summary>
    [Fact]
    public void ARefusedCopyKeepsItsHeaderFactsAndIdentity()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.BcOdd }, source_provider: "*all", project: Pixels));
        Assert.Equal(2, rows.Count);
        foreach (var (provider, other) in new[] { ("PxHigh", "PxLow"), ("PxLow", "PxHigh") })
        {
            var row = Row(rows, provider);
            Assert.True(row.TryGetProperty("pixel_error", out _), row.ToString());
            Assert.Equal("BC1_UNORM", row.GetProperty("format").GetString());
            Assert.Equal(6, row.GetProperty("width_px").GetInt32());
            Assert.Contains("bc_not_multiple_of_4", row.GetProperty("validity").EnumerateArray().Select(v => v.GetString()));
            Assert.Equal([other], row.GetProperty("identical_to").EnumerateArray().Select(e => e.GetString()));
        }
    }

    /// <summary>A path the resolver will not take is its own error row under '*all', not a failed call.</summary>
    [Fact]
    public void AnInvalidPathUnderEveryCopyIsItsOwnErrorRow()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { @"textures\..\..\x.dds", TexturePixelWorld.Bytes }, source_provider: "*all", project: Pixels));
        Assert.True(rows[0].TryGetProperty("error", out _), rows[0].ToString());
        Assert.Equal(3, rows.Count(r => r.TryGetProperty("pixels_0_255", out _)));
    }

    /// <summary>Pins unchanged behaviour: without pixels, or with pixels=false, the answer is the same bytes, its notes
    /// are the header form's, and it has no pixel key.</summary>
    [Fact]
    public void WithoutPixelsTheAnswerIsUnchanged()
    {
        var plain = AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Bytes, TexturePixelWorld.Empty }, source_provider: "*all", project: Texture);
        var off = AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Bytes, TexturePixelWorld.Empty }, source_provider: "*all",
                                         project: new AssetTools.AssetProject { form = "texture", pixels = false });
        Assert.Equal(plain, off);
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "off.jsonl");
        AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Bytes, TexturePixelWorld.Empty }, source_provider: "*all", to_file: file,
                               project: new AssetTools.AssetProject { form = "texture", pixels = false });
        var notes = JsonDocument.Parse(File.ReadLines(file).First()).RootElement.GetProperty("notes").EnumerateArray().Select(n => n.GetString()!).ToList();
        Assert.Equal("One row per copy of a texture path the call read ('copies' in the query: the winner, one provider, or every " +
                     "provider); 'wins' marks the copy the game uses. Facts are the DDS header's; nothing here decodes pixels.", notes[0]);
        Assert.DoesNotContain(notes, n => n.Contains("pixel_error"));
        Assert.All(Rows(plain), r => Assert.DoesNotContain(r.EnumerateObject(), p => p.Name.StartsWith("pixel")));
    }

    /// <summary>Under pixels every copy's other keys are the ones the same call gives without pixels.</summary>
    [Fact]
    public void UnderPixelsEveryOtherKeyIsTheHeaderAnswers()
    {
        string[] paths = [TexturePixelWorld.Bytes, TexturePixelWorld.Float, TexturePixelWorld.Empty, TexturePixelWorld.BcOdd, TexturePixelWorld.Infinite];
        static List<string> Header(string answer) => Rows(answer).Select(r => string.Join(",", r.EnumerateObject()
            .Where(p => !p.Name.StartsWith("pixel")).Select(p => p.Name + "=" + p.Value.GetRawText()))).ToList();
        Assert.Equal(Header(AssetTools.AssetStatus(w.Svc, paths, source_provider: "*all", project: Texture)),
                     Header(AssetTools.AssetStatus(w.Svc, paths, source_provider: "*all", project: Pixels)));
    }

    // ---- which mips (#1531) ---------------------------------------------------------------------------------

    static AssetTools.AssetProject Mips(string json) =>
        new() { form = "texture", pixels = true, mips = JsonDocument.Parse(json).RootElement };

    /// <summary>A row's pixel entries as (slice, mip), each checked against the texels the world wrote at its place.</summary>
    static List<(int Slice, int Mip)> Entries(JsonElement row) =>
        row.GetProperty("pixels_0_255").EnumerateArray().Select(e =>
        {
            var (slice, mip) = (e.GetProperty("slice").GetInt32(), e.GetProperty("mip").GetInt32());
            Assert.Equal(TexturePixelWorld.Level(slice, mip), e.GetProperty("r_mean").GetDouble());
            return (slice, mip);
        }).ToList();

    static List<(int, int)> Places(int slices, params int[] mips) =>
        [.. Enumerable.Range(0, slices).SelectMany(s => mips.Select(m => (s, m)))];

    /// <summary>Unset, each copy's entries are mip 0 of every slice: a 2D copy 1, a cube 6, an array of 3 items 3.</summary>
    [Fact]
    public void UnsetGivesMipZeroOfEverySlice()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Chain, TexturePixelWorld.Cube, TexturePixelWorld.Items }, project: Pixels));
        Assert.Equal([Places(1, 0), Places(6, 0), Places(3, 0)], rows.Select(Entries));
        Assert.Equal([3, 2, 2], rows.Select(r => r.GetProperty("mips").GetInt32()));
    }

    /// <summary>A list gives exactly those levels of every slice, in decode order however it is spelled; "all" every level.</summary>
    [Theory]
    [InlineData("[0, 1]", new[] { 0, 1 })]
    [InlineData("[1, 0, 1]", new[] { 0, 1 })]
    [InlineData("[1]", new[] { 1 })]
    [InlineData("\"all\"", new[] { 0, 1 })]
    [InlineData("\"ALL\"", new[] { 0, 1 })]
    [InlineData("\" all \"", new[] { 0, 1 })]
    public void AskedMipsGiveExactlyThoseLevels(string mips, int[] levels)
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Cube, TexturePixelWorld.Items }, project: Mips(mips)));
        Assert.Equal([Places(6, levels), Places(3, levels)], rows.Select(Entries));
    }

    /// <summary>"all" on a 3-mip chain gives its three levels.</summary>
    [Fact]
    public void AllGivesEveryLevelOfTheChain() =>
        Assert.Equal(Places(1, 0, 1, 2), Entries(Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Chain }, project: Mips("\"all\""))))));

    /// <summary>A level past one copy's chain is left out of that copy's entries only; a copy with none of the asked
    /// levels has an empty list under its unit's key, and no pixel_error.</summary>
    [Fact]
    public void ALevelPastACopysChainIsLeftOutOfThatCopyOnly()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Chain }, source_provider: "*all", project: Mips("[0, 2]")));
        Assert.Equal(Places(1, 0, 2), Entries(Row(rows, "PxHigh")));
        Assert.Equal(Places(1, 0), Entries(Row(rows, "PxLow")));

        rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Chain }, source_provider: "*all", project: Mips("[2]")));
        Assert.Equal(Places(1, 2), Entries(Row(rows, "PxHigh")));
        Assert.Empty(Entries(Row(rows, "PxLow")));
        Assert.False(Row(rows, "PxLow").TryGetProperty("pixel_error", out _));
    }

    /// <summary>A float copy holding none of the asked levels has an empty list under pixels_float, not pixels_0_255.</summary>
    [Fact]
    public void AFloatCopyWithNoAskedLevelKeepsItsUnitsKey()
    {
        var row = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Float }, project: Mips("[1]"))));
        Assert.Empty(row.GetProperty("pixels_float").EnumerateArray());
        Assert.False(row.TryGetProperty("pixels_0_255", out _) || row.TryGetProperty("pixel_error", out _));
    }

    /// <summary>mips without pixels is refused, as images is; so is a value that is not a list of levels or "all".</summary>
    [Theory]
    [InlineData("[0]", false, "project.mips needs project.pixels=true; it picks the mip levels whose pixel facts are given.")]
    [InlineData("\"all\"", false, "project.mips needs project.pixels=true; it picks the mip levels whose pixel facts are given.")]
    [InlineData("[]", true, "project.mips=[] is not a list of mip levels (0 or more, e.g. [0, 1]) or \"all\".")]
    [InlineData("[-1]", true, "project.mips=[-1] is not a list of mip levels (0 or more, e.g. [0, 1]) or \"all\".")]
    [InlineData("[1.5]", true, "project.mips=[1.5] is not a list of mip levels (0 or more, e.g. [0, 1]) or \"all\".")]
    [InlineData("\"some\"", true, "project.mips=\"some\" is not a list of mip levels (0 or more, e.g. [0, 1]) or \"all\".")]
    [InlineData("1", true, "project.mips=1 is not a list of mip levels (0 or more, e.g. [0, 1]) or \"all\".")]
    [InlineData("[\"0\"]", true, "project.mips=[\"0\"] is not a list of mip levels (0 or more, e.g. [0, 1]) or \"all\".")]
    [InlineData("[3000000000]", true, "project.mips=[3000000000] is not a list of mip levels (0 or more, e.g. [0, 1]) or \"all\".")]
    [InlineData("[null]", true, "project.mips=[null] is not a list of mip levels (0 or more, e.g. [0, 1]) or \"all\".")]
    public void MipsIsRefusedWithoutPixelsOrALevelList(string mips, bool pixels, string error) =>
        Assert.Equal(error, Error(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Chain },
            project: new AssetTools.AssetProject { form = "texture", pixels = pixels, mips = JsonDocument.Parse(mips).RootElement })));

    /// <summary>The inline head's mip keys and note, the to_file= query echo and the result file's pixel note all come
    /// from TextureFields, and the note says which mips the entries cover and how to ask for the rest.</summary>
    [Theory]
    [InlineData(null, "0")]
    [InlineData("[2, 0, 2]", "0, 2")]
    [InlineData("\"all\"", "all")]
    public void TheMipKeysAndNoteComeFromTheFieldTable(string? mips, string echo)
    {
        var project = mips is null ? Pixels : Mips(mips);
        var ask = new TextureAsk(TextureCopies.Winner, null, false, true)
        {
            Mips = mips switch { null => TextureMips.Top, "\"all\"" => new TextureMips(null), _ => new TextureMips([0, 2]) },
        };
        var head = Doc(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Chain }, project: project));
        var pixelHead = TextureFields.PixelHead(ask).ToList();
        Assert.Equal(["mips", "pixel_note"], pixelHead.Select(p => p.Key));
        Assert.All(pixelHead, p => Assert.Equal(p.Value, head.GetProperty(p.Key).GetString()));
        Assert.Equal(echo, head.GetProperty("mips").GetString());
        Assert.Equal(TextureFields.MipsNote(ask), head.GetProperty("pixel_note").GetString());

        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".jsonl");
        Assert.False(Doc(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Chain }, to_file: file, project: project)).TryGetProperty("error", out _));
        var manifest = JsonDocument.Parse(File.ReadLines(file).First()).RootElement;
        Assert.Equal(echo, manifest.GetProperty("query").GetProperty("mips").GetString());
        Assert.Single(manifest.GetProperty("notes").EnumerateArray(), n => n.GetString()!.EndsWith(" " + TextureFields.MipsNote(ask)));
    }

    /// <summary>Pins the default note's words: mip 0 of every slice, and how to ask for the rest.</summary>
    [Fact]
    public void TheDefaultNoteSaysMipZeroAndHowToAskForMore() =>
        Assert.Equal("The pixel entries cover mip 0, the full-size image, of every slice (each cube face and array item); a row's " +
                     "'mips' is its chain's length, and project.mips asks for the smaller ones: a list of levels such as [0, 1], or \"all\".",
                     TextureFields.MipsNote(new TextureAsk(TextureCopies.Winner, null, false, true)));

    /// <summary>Pins the note's words for "all" and for a level list.</summary>
    [Fact]
    public void TheNoteSaysWhichMipsForAllAndForAList()
    {
        Assert.Equal("The pixel entries cover every mip of every slice.",
                     TextureFields.MipsNote(new TextureAsk(TextureCopies.Winner, null, false, true) { Mips = new TextureMips(null) }));
        Assert.Equal("The pixel entries cover mip(s) 0, 2 of every slice (each cube face and array item); a level past a copy's " +
                     "chain (its 'mips' is the chain's length) is left out of that copy's entries, and project.mips=\"all\" gives every level.",
                     TextureFields.MipsNote(new TextureAsk(TextureCopies.Winner, null, false, true) { Mips = new TextureMips([0, 2]) }));
    }

    /// <summary>Without pixels neither the head nor the to_file= query echo has mip keys.</summary>
    [Fact]
    public void WithoutPixelsTheHeadHasNoMipKeys()
    {
        var head = Doc(AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Chain }, project: Texture));
        Assert.False(head.TryGetProperty("mips", out _) || head.TryGetProperty("pixel_note", out _));
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".jsonl");
        AssetTools.AssetStatus(w.Svc, new[] { TexturePixelWorld.Chain }, to_file: file, project: Texture);
        Assert.False(JsonDocument.Parse(File.ReadLines(file).First()).RootElement.GetProperty("query").TryGetProperty("mips", out _));
    }

    // ---- the bound ------------------------------------------------------------------------------------------

    [Fact]
    public void TheWinnersOfMorePathsThanTheBoundAreRefused() =>
        Assert.Equal(Bound(61, toFile: false), Error(AssetTools.AssetStatus(w.Svc, under: new[] { TexturePixelWorld.Many }, project: Pixels)));

    [Fact]
    public void AWindowAtTheBoundIsRead() =>
        Assert.Equal(60, Rows(AssetTools.AssetStatus(w.Svc, under: new[] { TexturePixelWorld.Many }, limit: 60, max_chars: 1_000_000, project: Pixels)).Count);

    /// <summary>Under '*all' the bound counts every provider's copy: 31 paths, 62 copies.</summary>
    [Fact]
    public void EveryCopyCountsTowardTheBound()
    {
        Assert.Equal(Bound(62, toFile: false),
            Error(AssetTools.AssetStatus(w.Svc, under: new[] { TexturePixelWorld.Many }, source_provider: "*all", limit: 31, project: Pixels)));
        Assert.Equal(60, Rows(AssetTools.AssetStatus(w.Svc, under: new[] { TexturePixelWorld.Many }, source_provider: "*all", limit: 30, max_chars: 1_000_000, project: Pixels)).Count);
    }

    /// <summary>Under one named provider the bound counts the copies it ships: PxLow ships 31 of the 61 paths, PxHigh
    /// all 61.</summary>
    [Fact]
    public void ANamedProviderCountsOnlyTheCopiesItShips()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, under: new[] { TexturePixelWorld.Many }, source_provider: "PxLow", max_chars: 1_000_000, project: Pixels));
        Assert.Equal((61, 31), (rows.Count, rows.Count(r => r.TryGetProperty("pixels_0_255", out _))));
        Assert.Equal(Bound(61, toFile: false),
            Error(AssetTools.AssetStatus(w.Svc, under: new[] { TexturePixelWorld.Many }, source_provider: "PxHigh", project: Pixels)));
    }

    /// <summary>A path nothing provides, or one the resolver will not take, counts no copy under '*winner'.</summary>
    [Fact]
    public void APathWithNoCopyCountsNone()
    {
        var paths = Enumerable.Range(0, 60).Select(i => $@"textures\nowhere\m{i:00}.dds").Append(@"textures\..\..\x.dds").Append(TexturePixelWorld.Bytes).ToArray();
        var rows = Rows(AssetTools.AssetStatus(w.Svc, paths, max_chars: 1_000_000, project: Pixels));
        Assert.Equal((62, 1), (rows.Count, rows.Count(r => r.TryGetProperty("pixels_0_255", out _))));
    }

    /// <summary>A to_file= call counts the whole selection, whatever limit says, every provider's copy under '*all', and
    /// is told to drop to_file= to page.</summary>
    [Fact]
    public void AToFileCallCountsTheWholeSelection()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "many.jsonl");
        Assert.Equal(Bound(61, toFile: true),
            Error(AssetTools.AssetStatus(w.Svc, under: new[] { TexturePixelWorld.Many }, limit: 10, to_file: file, project: Pixels)));
        Assert.Equal(Bound(92, toFile: true),
            Error(AssetTools.AssetStatus(w.Svc, under: new[] { TexturePixelWorld.Many }, source_provider: "*all", limit: 10, to_file: file, project: Pixels)));
        Assert.False(File.Exists(file));
    }

    /// <summary>Header reads keep no bound.</summary>
    [Fact]
    public void WithoutPixelsThereIsNoCopyBound() =>
        Assert.Equal(92, Rows(AssetTools.AssetStatus(w.Svc, under: new[] { TexturePixelWorld.Many }, source_provider: "*all", max_chars: 1_000_000, project: Texture)).Count);

    // ---- one table ------------------------------------------------------------------------------------------

    /// <summary>A pixel call's file: every key and row_schema entry from TextureFields, the query echo names pixels, and
    /// the units note names each pixel key's unit.</summary>
    [Fact]
    public void APixelFilesKeysComeFromTheFieldTable()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "px.jsonl");
        var manifest = Doc(AssetTools.AssetStatus(w.Svc, under: new[] { @"textures\px" }, source_provider: "*all", to_file: file,
                                                  project: new AssetTools.AssetProject { form = "texture", vram = true, pixels = true }));
        Assert.False(manifest.TryGetProperty("error", out var e), e.ToString());
        var keys = TextureFields.All.Select(f => f.Key).ToHashSet();
        var written = File.ReadLines(file).Skip(1).Where(l => l.Length > 0)
                          .SelectMany(l => JsonDocument.Parse(l).RootElement.EnumerateObject().Select(p => p.Name)).ToHashSet();
        Assert.Subset(keys, written);
        Assert.Superset(new HashSet<string> { "pixels_0_255", "pixels_float", "pixel_error" }, written);
        RowSchemaAgreement.AssertAgrees(file);
        var head = JsonDocument.Parse(File.ReadLines(file).First()).RootElement;
        Assert.Equal("texture, vram, pixels", head.GetProperty("query").GetProperty("project").GetString());
        var notes = head.GetProperty("notes").EnumerateArray().Select(n => n.GetString()!).ToList();
        Assert.Contains(notes, n => n.Contains("pixels_0_255 in the decoded byte, 0-255") && n.Contains("pixels_float in the decoded float"));
    }

    /// <summary>The tool description spells the bound the code enforces.</summary>
    [Fact]
    public void TheDescribedBoundIsTheBound() => Assert.Equal(TextureAsk.PixelCopies.ToString(), TextureAsk.PixelCopiesText);
}
