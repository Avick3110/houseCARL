using System.Text;
using System.Text.Json;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>The json row lanes when max_chars cuts every row (#1533): the paging advice names the offset past the row
/// as <c>skip_offset</c>, never a <c>next_offset</c> equal to the call's own offset, in the one helper every json lane
/// pages through; nif_inspect and decompile_script fit their rows beside the document as written, not beside a fixed
/// 4,096-char guess. The world: Arch ships a loose mesh whose sections=all row is wide, and the call names an absent
/// mesh whose row is narrow.</summary>
[Trait("tier", "integration")]
public sealed class JsonPagingSkipTests : IDisposable
{
    const string Wide = @"meshes\hcjp\wide.nif", Narrow = @"meshes\hcjp\absent.nif";

    readonly PlaceInstance _p = new();
    readonly LoadOrderService _svc;

    public JsonPagingSkipTests()
    {
        PlaceInstance.Loose(_p.Mod("Arch"), Wide, NifSetMeshes.Textured());
        _p.ProfileWithDummy("Arch", "+Arch");
        _svc = _p.Open();
    }

    public void Dispose() => _p.Dispose();

    string Nif(int cap, int offset = 0) =>
        NifTools.NifInspect(_svc, paths: new[] { Wide, Narrow }, sections: "all", format: "json", offset: offset, max_chars: cap);

    static JsonElement Doc(string text) => JsonDocument.Parse(text).RootElement;

    static int Acct(JsonElement doc, string name) => doc.GetProperty("accounting").GetProperty(name).GetInt32();

    /// <summary>The helper itself: no row fitted with rows left gives skip_offset = offset + 1 and no next page, and
    /// the text twin's skip sentence names the same offset; one row rendered keeps next_limit/next_offset; everySentence
    /// writes every member, skip_offset included.</summary>
    [Fact]
    public void TheHelperNamesTheSkipTheTextTwinNamesWhenNoRowFitted()
    {
        static string Advice(TransportCounts c, bool everySentence = false)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                TransportAccounting.WritePageAdviceJson(w, c, "row(s)", everySentence);
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        var none = new TransportCounts(Total: 5, Rendered: 0, Skipped: 3, Capped: 0, Truncated: 2, Offset: 3, Remaining: 2, Notes: 0, NextLimit: 200);
        Assert.Equal("{\"skip_offset\":4}", Advice(none));
        Assert.Contains("or skip it with offset=4 to reach the rest", TransportAccounting.Compose(none, "row(s)", everySentence: false));

        var one = none with { Rendered = 1, Truncated = 1, Remaining = 1 };
        Assert.Equal("{\"next_limit\":200,\"next_offset\":4}", Advice(one));

        // The reserve's spelling writes every member, the skip included, whatever the counts.
        var every = Doc(Advice(one, everySentence: true));
        foreach (var name in new[] { "skip_offset", "next_limit", "next_offset", "offset_note" })
            Assert.True(every.TryGetProperty(name, out _), $"no {name} with everySentence");
    }

    /// <summary>The issue's call: at a cap where the wide first row does not fit beside the document, the json names
    /// skip_offset and no next_offset (nor a max_chars number), and following the skip moves to the narrow row.</summary>
    [Fact]
    public void NifJsonWhereTheFirstRowDoesNotFitNamesASkipThatMoves()
    {
        // The smallest cap that renders the wide row; the cap below it renders nothing.
        int lo = 1, hi = Nif(0).Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (Acct(Doc(Nif(mid)), "rendered") > 0) hi = mid; else lo = mid + 1;
        }
        int skipAt = lo - 1;
        foreach (int cap in new[] { 200, skipAt })
        {
            var doc = Doc(Nif(cap));
            Assert.Equal(0, Acct(doc, "rendered"));
            Assert.Equal(1, doc.GetProperty("skip_offset").GetInt32());
            Assert.False(doc.TryGetProperty("next_offset", out _), $"next_offset at max_chars={cap}");
            Assert.False(doc.TryGetProperty("next_limit", out _), $"next_limit at max_chars={cap}");
            Assert.False(doc.TryGetProperty("truncated_note", out _), $"truncated_note at max_chars={cap}");
        }

        var next = Doc(Nif(skipAt, offset: 1));
        Assert.Equal(1, Acct(next, "offset"));
        Assert.Equal(1, Acct(next, "rendered"));
        Assert.Equal(Narrow, next.GetProperty("rows")[0].GetProperty("path").GetString(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A cap the size of the uncut document renders every row, and the document is the uncut one byte for byte.</summary>
    [Fact]
    public void NifJsonAtTheUncutLengthRendersEveryRow()
    {
        var whole = Nif(0);
        Assert.True(Acct(Doc(whole), "rendered") == 2, whole);

        var capped = Nif(whole.Length);

        Assert.Equal(whole, capped);
    }

    /// <summary>An offset past the end at a max_chars below its document: the window holds no row to cut, so nothing is
    /// spilled. Pins unchanged behaviour.</summary>
    [Fact]
    public void NifJsonPastTheEndBelowItsDocumentNamesNoSpill()
    {
        var whole = Nif(0, offset: 5);
        var answer = Nif(100, offset: 5);

        Assert.True(whole.Length > 100, whole);
        Assert.Equal(0, Acct(Doc(answer), "rendered"));
        Assert.False(Doc(answer).TryGetProperty("spilled", out _), answer);
    }

    /// <summary>Eight narrow rows, at every seventh cap below the uncut document down to the first that renders none: each
    /// document that renders a row and cuts one stays within max_chars, the spill state it writes included, and the
    /// indented writer's framing paid per row.</summary>
    [Fact]
    public void NifJsonThatCutsARowStaysWithinMaxChars()
    {
        var paths = Enumerable.Range(1, 8).Select(i => $@"meshes\hcjp\absent{i}.nif").ToArray();
        string Call(int cap) => NifTools.NifInspect(_svc, paths: paths, format: "json", max_chars: cap);
        int whole = Call(0).Length, seen = 0;
        for (int cap = whole - 1; cap > 0; cap -= 7)
        {
            var answer = Call(cap);
            var doc = Doc(answer);
            if (Acct(doc, "rendered") == 0) break;
            Assert.True(answer.Length <= cap, $"{answer.Length} chars at max_chars={cap}");
            Assert.True(doc.TryGetProperty("spilled", out _), $"no spill at max_chars={cap}");
            seen++;
        }
        Assert.True(seen > 0, "no cap cut a row and rendered one");
    }

    /// <summary>Three hundred narrow rows cut just under the uncut document: the writer's separator between rows is
    /// paid per row, so the page stays within max_chars however many rows it holds.</summary>
    [Fact]
    public void NifJsonPaysEachRowsSeparator()
    {
        var paths = Enumerable.Range(1, 300).Select(i => $@"meshes\hcjp\many{i:D3}.nif").ToArray();
        string Call(int cap) => NifTools.NifInspect(_svc, paths: paths, format: "json", max_chars: cap);
        int whole = Call(400_000).Length;
        foreach (int cap in new[] { whole - 1, whole - 200, whole - 400 })
        {
            var answer = Call(cap);
            Assert.True(Acct(Doc(answer), "rendered") > 250, $"{Acct(Doc(answer), "rendered")} rendered at max_chars={cap}");
            Assert.True(answer.Length <= cap, $"{answer.Length} chars at max_chars={cap}");
        }
    }
}

/// <summary><see cref="TransportAccounting.FitLeading"/> prices the first row with its own framing, apart from each
/// later row's separator: a measure whose first row adds 20 chars of framing and each later row 1. Pins unchanged
/// behaviour.</summary>
[Trait("tier", "unit")]
public sealed class FitLeadingTests
{
    [Fact]
    public void TheFirstRowPaysItsOwnFraming()
    {
        static int Measure(string[] rows) => rows.Length == 0 ? 10 : 30 + rows.Sum(r => r.Length) + rows.Length - 1;
        string[] rows = ["abc", "abc"];

        Assert.Equal(0, TransportAccounting.FitLeading(rows, Measure, 32));
        Assert.Equal(1, TransportAccounting.FitLeading(rows, Measure, 33));
        Assert.Equal(1, TransportAccounting.FitLeading(rows, Measure, 36));
        Assert.Equal(2, TransportAccounting.FitLeading(rows, Measure, 37));
    }
}

/// <summary>The paged asset walk's json at a cap where no node fits names skip_offset, not a next_offset equal to its
/// own offset (#1533).</summary>
[Trait("tier", "unit")]
public sealed class AssetWalkJsonSkipTests : IClassFixture<AssetWalkWorld>
{
    readonly AssetWalkWorld _w;
    public AssetWalkJsonSkipTests(AssetWalkWorld w) => _w = w;

    [Fact]
    public void AWalkPageWhereNoNodeFitsNamesASkip()
    {
        int found = 0;
        for (int cap = 3000; cap >= 200 && found == 0; cap -= 50)
        {
            var doc = JsonDocument.Parse(AssetTools.AssetStatus(_w.Svc, paths: AssetWalkWorld.ManyTex, walk: Walks.On,
                source_provider: AssetWalkWorld.DonorMod, limit: 50, offset: 4, format: "json", max_chars: cap)).RootElement;
            var acct = doc.GetProperty("accounting");
            if (acct.GetProperty("rendered").GetInt32() > 0) continue;
            Assert.True(acct.GetProperty("remaining").GetInt32() > 0);
            Assert.Equal(5, doc.GetProperty("skip_offset").GetInt32());
            Assert.False(doc.TryGetProperty("next_offset", out _), $"next_offset at max_chars={cap}");
            found = cap;
        }
        Assert.True(found > 0, "no cap rendered no node");
    }
}
