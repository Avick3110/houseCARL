using System.Text.Json;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>asset_status json measures each path before it writes it (#1530): a path that does not fit the room left is
/// cut, the texture form's wide pixel paths included; one wider than the whole budget is named with the max_chars that
/// renders it; and the document passes max_chars only when its fixed part does, saying so.</summary>
[Trait("tier", "integration")]
public sealed class AssetStatusJsonCapTests : IClassFixture<TexturePixelWorld>, IClassFixture<AssetSelectWorld>,
                                              IClassFixture<AssetWalkWorld>
{
    readonly TexturePixelWorld _px;
    readonly AssetSelectWorld _select;
    readonly AssetWalkWorld _walk;

    public AssetStatusJsonCapTests(TexturePixelWorld px, AssetSelectWorld select, AssetWalkWorld walk) =>
        (_px, _select, _walk) = (px, select, walk);

    static readonly AssetTools.AssetProject Pixels = new() { form = "texture", pixels = true };

    const string Oversize = "the next path does not fit beside this response's head";

    static JsonElement Doc(string answer) => JsonDocument.Parse(answer).RootElement;
    static int Acct(JsonElement doc, string key) => doc.GetProperty("accounting").GetProperty(key).GetInt32();
    static string Note(JsonElement doc) => doc.TryGetProperty("truncated_note", out var n) ? n.GetString()! : "";
    static int Needed(string note) => JsonOverrun.Stated(note, "raise max_chars to at least ");

    /// <summary>The widest collision suffix a spill name can take.</summary>
    static readonly int WidestSuffix = ("-" + int.MaxValue).Length;

    static readonly System.Text.RegularExpressions.Regex SpillName =
        new(@"^(asset_status_)\d{8}-\d{6}(_[0-9A-Za-z-]*?)(-\d+)?\.jsonl$");

    /// <summary>A spill file name's collision suffix, "" for the bare name.</summary>
    static string SpillSuffix(string fileName)
    {
        var m = SpillName.Match(fileName);
        Assert.True(m.Success, fileName);
        return m.Groups[3].Value;
    }

    /// <summary>Take every name a later spill of <paramref name="fileName"/>'s tool and epoch could reserve in the next
    /// ten seconds, up to suffix -<paramref name="fill"/>; returns the files made, for the caller to delete.</summary>
    static List<string> TakeSpillNames(string dir, string fileName, int fill)
    {
        var m = SpillName.Match(fileName);
        Assert.True(m.Success, fileName);
        var taken = new List<string>();
        var now = DateTime.UtcNow;
        for (int s = 0; s < 10; s++)
        {
            var stem = Path.Combine(dir, m.Groups[1].Value + now.AddSeconds(s).ToString("yyyyMMdd-HHmmss") + m.Groups[2].Value);
            for (int n = 1; n <= fill; n++)
            {
                var path = n == 1 ? stem + ".jsonl" : $"{stem}-{n}.jsonl";
                if (File.Exists(path)) continue;
                File.WriteAllText(path, "");
                taken.Add(path);
            }
        }
        return taken;
    }

    /// <summary>A wide pixel path after a narrow one, over caps from below the fixed part until both render: the
    /// response fits max_chars at each cap the fixed part fits, and at every cap that admits the narrow one but not the wide, the wide path is
    /// cut whole and the result file holds every row.</summary>
    [Fact]
    public void AWiderLaterPathIsCutAndTheResponseFitsMaxChars()
    {
        // The float path is one copy; the bytes path is three, each with its pixel facts.
        string Call(int cap) => AssetTools.AssetStatus(_px.Svc, new[] { TexturePixelWorld.Float, TexturePixelWorld.Bytes },
                                                       source_provider: "*all", max_chars: cap, project: Pixels);
        int whole = Call(1_000_000).Length;
        var (admittedNone, admittedFirstOnly, admittedBoth) = (0, 0, 0);
        for (int cap = 1_000; admittedBoth == 0 && cap < whole + 4_000; cap += 50)
        {
            var answer = Call(cap);
            var doc = Doc(answer);
            int rendered = Acct(doc, "rendered");
            Assert.Equal(2 - rendered, Acct(doc, "truncated"));
            // Over max_chars only below the fixed part, which renders no path and says so.
            if (answer.Length > cap)
            {
                Assert.True(rendered == 0 && doc.TryGetProperty("max_chars_overrun", out _),
                            $"{answer.Length} chars at max_chars={cap} ({rendered} rendered)");
                continue;
            }
            Assert.False(doc.TryGetProperty("max_chars_overrun", out _), $"max_chars_overrun at max_chars={cap}");
            if (rendered == 0)
            {
                admittedNone++;
                Assert.Equal(4, doc.GetProperty("spilled").GetProperty("row_count").GetInt32());
            }
            if (rendered == 2) admittedBoth++;
            if (rendered != 1) continue;
            admittedFirstOnly++;
            // Whole paths: the float path's one copy, none of the bytes path's.
            var row = Assert.Single(doc.GetProperty("rows").EnumerateArray());
            Assert.Equal(TexturePixelWorld.Float, row.GetProperty("path").GetString(), ignoreCase: true);
            Assert.Equal(4, doc.GetProperty("spilled").GetProperty("row_count").GetInt32());
        }
        Assert.True(admittedNone > 0 && admittedFirstOnly > 0 && admittedBoth > 0,
                    $"caps that fit and admitted no path: {admittedNone}, the first only: {admittedFirstOnly}, both: {admittedBoth}");
    }

    /// <summary>One pixel path wider than the whole budget: no rows, no next page at its own offset but the skip past
    /// it, and the note's max_chars, passed back, renders it inside that cap.</summary>
    [Fact]
    public void APathWiderThanTheWholeBudgetIsNamedWithTheCapThatRendersIt()
    {
        string Call(int cap) => AssetTools.AssetStatus(_px.Svc, new[] { TexturePixelWorld.Bytes }, source_provider: "*all",
                                                       max_chars: cap, project: Pixels);
        int cap = Call(1_000_000).Length - 1;

        var answer = Call(cap);
        var doc = Doc(answer);
        Assert.True(answer.Length <= cap, $"{answer.Length} chars at max_chars={cap}");
        Assert.False(doc.TryGetProperty("max_chars_overrun", out _));
        Assert.Empty(doc.GetProperty("rows").EnumerateArray());
        Assert.Equal((0, 1), (Acct(doc, "rendered"), Acct(doc, "truncated")));
        Assert.Contains(Oversize, Note(doc));
        // A cut that rendered nothing still spills: the result file holds the path's three rows.
        Assert.Equal(3, doc.GetProperty("spilled").GetProperty("row_count").GetInt32());
        // No next page at its own offset, which would loop; the offset past the path, as the text lane names its skip.
        Assert.False(doc.TryGetProperty("next_offset", out _), "next_offset beside a cut that rendered nothing");
        int skip = doc.GetProperty("skip_offset").GetInt32();
        var counts = new TransportCounts(Acct(doc, "total"), Acct(doc, "rendered"), Acct(doc, "skipped"), Acct(doc, "capped"),
                                         Acct(doc, "truncated"), Acct(doc, "offset"), Acct(doc, "remaining"), Acct(doc, "notes"),
                                         TransportAccounting.DefaultPageLimit);
        Assert.Contains($"skip it with offset={skip} ", TransportAccounting.Compose(counts, "path(s)", everySentence: false));

        int needed = Needed(Note(doc));
        var again = Call(needed);
        var redoc = Doc(again);
        Assert.True(again.Length <= needed, $"{again.Length} chars at the named max_chars={needed}");
        // Bounded from above too: the answer plus the tail reserve, under twice the answer here.
        Assert.True(needed < 3 * again.Length, $"max_chars={needed} named for a {again.Length}-char answer");
        Assert.Equal(1, Acct(redoc, "rendered"));
        Assert.Equal(3, redoc.GetProperty("rows").GetArrayLength());
    }

    /// <summary>The named max_chars still renders the path when the re-call, cutting a later path, spills to a result
    /// file whose name takes a wider collision suffix than this call's did.</summary>
    [Fact]
    public void TheNamedCapRendersThePathWhenTheReCallsSpillNameCollides()
    {
        // The later paths are more than the tail reserve's slack, so the re-call cuts one and spills.
        var paths = new[] { TexturePixelWorld.Bytes, TexturePixelWorld.Float, TexturePixelWorld.Infinite, TexturePixelWorld.BcOdd };
        string Call(int cap) => AssetTools.AssetStatus(_px.Svc, paths, source_provider: "*all", max_chars: cap, project: Pixels);
        var doc = Doc(Call(4_000));
        Assert.Equal(0, Acct(doc, "rendered"));
        Assert.Contains(Oversize, Note(doc));
        int needed = Needed(Note(doc));

        // Every name the re-call could take in the next ten seconds is taken while its suffix is no wider than this
        // call's file's, so the re-call's suffix is wider.
        var first = Path.GetFileName(doc.GetProperty("spilled").GetProperty("path").GetString()!);
        int suffix = SpillSuffix(first).Length;
        int fill = Math.Max(9, (int)Math.Pow(10, Math.Max(suffix - 1, 1)) - 1);
        var taken = TakeSpillNames(_px.Svc.ResultsDir, first, fill);
        try
        {
            var again = Call(needed);
            var redoc = Doc(again);
            Assert.True(redoc.TryGetProperty("spilled", out var spilled), "the re-call cut no later path");
            var second = Path.GetFileName(spilled.GetProperty("path").GetString()!);
            Assert.True(second.Length > first.Length, $"{second} is no wider than {first}");
            Assert.True(again.Length <= needed, $"{again.Length} chars at the named max_chars={needed}");
            Assert.Equal(1, Acct(redoc, "rendered"));
        }
        finally
        {
            foreach (var path in taken) File.Delete(path);
        }
    }

    /// <summary>The plain form, with links= and without, and with several selector notes ahead of the rows: each
    /// band's service and its call at a cap and offset.</summary>
    (string Name, LoadOrderService Svc, Func<int, int, string> Call)[] Bands()
    {
        // Selectors that match nothing each add a note, so the head as written grows past its fixed part.
        var noted = Enumerable.Range(0, 6).Select(i => $"meshes/hcnothing{i}/**/*.nif").Append(@"meshes\actors\**\*.nif").ToArray();
        return new (string, LoadOrderService, Func<int, int, string>)[]
        {
            ("plain", _select.Svc, (cap, offset) => AssetTools.AssetStatus(_select.Svc, under: new[] { @"meshes\actors\**\*.nif" },
                                                                            offset: offset, format: "json", max_chars: cap)),
            ("notes", _select.Svc, (cap, offset) => AssetTools.AssetStatus(_select.Svc, under: noted, offset: offset, format: "json",
                                                                            max_chars: cap)),
            ("links", _walk.Svc, (cap, offset) => AssetTools.AssetStatus(_walk.Svc, new[] { AssetWalkWorld.HairNif, AssetWalkWorld.CapeNif,
                                                                          AssetWalkWorld.FxNif, AssetWalkWorld.OvHairNif, AssetWalkWorld.DupNif },
                                                                          links: true, offset: offset, format: "json", max_chars: cap)),
        };
    }

    /// <summary>What the page's spilled block may add over the cut's, which the verdict does not forecast (#1546): a
    /// collision suffix the cut's name did not take, at its widest, and <c>"complete": false</c> for a window where the
    /// cut's file held the whole selection.</summary>
    static readonly int PageSpillSlack = WidestSuffix + "false".Length - "true".Length;

    /// <summary>A cut that says page: the next page renders a path at the same max_chars, less nothing but what its
    /// spilled block may add.</summary>
    static void AssertThePageRenders(string name, Func<int, int, string> page, int cap, int rendered) =>
        Assert.True(Acct(Doc(page(cap + PageSpillSlack, rendered)), "rendered") > 0,
                    $"{name}: the page after {rendered} at max_chars={cap} (+{PageSpillSlack} for its spilled block) renders nothing");

    /// <summary>Over a band of caps per form: the response passes max_chars only with max_chars_overrun, only when no
    /// path was written, and that member's number clears it in one step. Each cut's remedy works: the next page at the
    /// same cap, plus what its spilled block may add, renders the next path, or, where paging cannot help, it renders nothing
    /// and the named max_chars renders the path.</summary>
    [Fact]
    public void ThePlainFormPassesMaxCharsOnlyWhenItsFixedPartDoes()
    {
        foreach (var (name, _, page) in Bands())
        {
            string call(int cap) => page(cap, 0);
            int whole = call(1_000_000).Length;
            var (paged, named) = (0, 0);
            for (int cap = 200; cap <= whole + 50; cap += Math.Max(7, whole / 120))
            {
                var answer = call(cap);
                var doc = Doc(answer);
                int rendered = Acct(doc, "rendered");
                if (Acct(doc, "truncated") > 0 && !Note(doc).Contains(Oversize))
                {
                    // Not wider than the whole budget: the next page at this cap renders it.
                    paged++;
                    AssertThePageRenders(name, page, cap, rendered);
                }
                else if (Acct(doc, "truncated") > 0)
                {
                    named++;
                    // Less the widest collision suffix, by which the two calls' spill names can differ.
                    int pageCap = cap - WidestSuffix;
                    Assert.True(Acct(Doc(page(pageCap, rendered)), "rendered") == 0, $"{name}: the page after {rendered} at max_chars={pageCap} renders a path the note says paging cannot reach");
                    int needed = Needed(Note(doc));
                    var again = call(needed);
                    Assert.True(again.Length <= needed, $"{name}: {again.Length} chars at the named max_chars={needed}");                    Assert.True(Acct(Doc(again), "rendered") > rendered, $"{name}: max_chars={needed} does not render the named path (max_chars={cap})");
                }
                if (answer.Length <= cap) continue;
                Assert.True(doc.TryGetProperty("max_chars_overrun", out var overrun),
                            $"{name}: {answer.Length} chars at max_chars={cap} with no max_chars_overrun");
                Assert.Equal(0, Acct(doc, "rendered"));
                int clears = Needed(overrun.GetString()!);
                Assert.False(Doc(call(clears)).TryGetProperty("max_chars_overrun", out _),
                             $"{name}: max_chars_overrun's {clears} does not clear it");
            }
            Assert.True(paged > 0 && named > 0, $"{name}: the band cut {paged} time(s) to page and named {named} oversize path(s)");
        }
    }

    /// <summary>The paged branch with the spill names pinned at their widest gap (#1546): the cut call takes the bare
    /// name, as the first spill of its UTC second does, and the page a -10. Over each band, the page still renders.</summary>
    [Fact]
    public void ThePageRendersWhenItsSpillNameIsWiderThanTheCuts()
    {
        foreach (var (name, svc, page) in Bands())
        {
            int whole = page(1_000_000, 0).Length;
            int paged = 0;
            try
            {
                for (int cap = 200; cap <= whole + 50; cap += Math.Max(7, whole / 120))
                {
                    // An empty results folder, so the cut's name has no suffix in any second.
                    var dir = SpillFolders.Emptied(svc);
                    var doc = Doc(page(cap, 0));
                    int rendered = Acct(doc, "rendered");
                    if (Acct(doc, "truncated") == 0 || Note(doc).Contains(Oversize)) continue;
                    paged++;
                    var first = Path.GetFileName(doc.GetProperty("spilled").GetProperty("path").GetString()!);
                    Assert.Equal("", SpillSuffix(first));
                    // Every bare and one-digit name for the next ten seconds is taken, so the page's takes -10.
                    TakeSpillNames(dir, first, 9);
                    AssertThePageRenders(name, page, cap, rendered);
                }
            }
            finally { SpillFolders.Emptied(svc); }
            Assert.True(paged > 0, $"{name}: the band cut to page at no max_chars");
        }
    }
}
