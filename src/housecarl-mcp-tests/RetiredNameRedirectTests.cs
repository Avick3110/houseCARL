using System.Text.Json;
using System.Text.RegularExpressions;
using HousecarlMcp;
using Xunit;
using Xunit.Abstractions;

namespace HousecarlMcpTests;

/// <summary>
/// The retired-name redirect, swept against what 1.9 actually published rather than against a maintained list.
///
/// <para>The subject set is every tool houseCARL 1.9.0 published, captured off the shipped 1.9 server
/// (data/tools-list-1.9.0.json). Each one is either still on the surface or must redirect. Taking the subjects
/// from <c>AliasTable</c> instead would only prove the rows it already has: a tool deleted with no row added
/// would be invisible, and a caller on old docs would get a bare "Unknown tool".</para>
/// </summary>
[Collection("server")]
[Trait("tier", "stdio")]
public sealed class RetiredNameRedirectTests
{
    readonly ServerFixture _s;
    readonly ITestOutputHelper _out;
    public RetiredNameRedirectTests(ServerFixture s, ITestOutputHelper output) { _s = s; _out = output; }

    static readonly Regex ToolToken = new("housecarl_[a-z0-9_]+", RegexOptions.Compiled);

    static string FixturePath =>
        Path.Combine(HarnessPaths.RepoRoot, "src", "housecarl-mcp-tests", "data", "tools-list-1.9.0.json");

    /// <summary>What 1.9.0 published — read from the frozen capture, one theory row each.</summary>
    public static IEnumerable<object[]> ToolsPublishedBy19()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(FixturePath));
        foreach (var t in doc.RootElement.GetProperty("tools").EnumerateArray())
            yield return new object[] { t.GetString()! };
    }

    /// <summary>Names a tool token only where the next character cannot extend it — 'housecarl_create' is a
    /// prefix of 'housecarl_create_record', and three of the 2.0 successors are prefixes of names they
    /// absorbed, so a bare Contains would accept a response that never mentions the successor at all.</summary>
    static bool NamesToolAtBoundary(string text, string tool)
    {
        int from = 0;
        while ((from = text.IndexOf(tool, from, StringComparison.Ordinal)) >= 0)
        {
            int after = from + tool.Length;
            char next = after < text.Length ? text[after] : ' ';
            if (!(char.IsLetterOrDigit(next) || next == '_')) return true;
            from = after;
        }
        return false;
    }

    [Theory]
    [MemberData(nameof(ToolsPublishedBy19))]
    public void EveryToolNineteenPublishedIsStillLiveOrRedirectsToRegisteredSuccessors(string old)
    {
        if (_s.PublishedNames.Contains(old)) return;    // still on the surface: nothing was retired here

        var row = AliasTable.AllRetiredTools.FirstOrDefault(r =>
            string.Equals(r.Old, old, StringComparison.OrdinalIgnoreCase));

        Assert.True(row.Old is not null,
            $"{old} was published by houseCARL 1.9.0 and is not registered now, and AliasTable has no " +
            "retired-tool row for it. A caller on 1.x docs gets a bare 'Unknown tool' — which is the dead " +
            "end the redirect exists to prevent, and the omission a maintained subject set cannot see.");

        // ALL of what the row names, not any of it: housecarl_validate_dialogue was SPLIT and names two
        // successors, and "at least one registered" would let that row pass on one while the other is dead.
        var promises = ToolToken.Matches(row.Successor).Select(m => m.Value)
                                .Where(t => !string.Equals(t, old, StringComparison.Ordinal))
                                .Distinct(StringComparer.Ordinal).ToArray();

        // Merging alone is a job houseCARL no longer does, so its row alone names no successor tool; it names where the
        // job is done, and the live response has to say that row. Every other row must promise a tool.
        Assert.True(promises.Length > 0 || old == "housecarl_merge_plugins",
            $"{old}'s row names no successor tool: {row.Successor}");
        if (promises.Length == 0)
        {
            var spoken = _s.Call(old, "{}");
            Assert.True(spoken.Text.Contains(row.Successor, StringComparison.Ordinal),
                $"{old}'s row names no successor tool, and the response does not say the row: {spoken.Describe()}");
            return;
        }

        var unregistered = promises.Where(t => !_s.PublishedNames.Contains(t)).ToArray();
        Assert.True(unregistered.Length == 0,
            $"{old}'s row points at [{string.Join(", ", unregistered)}], which tools/list does not publish.");

        // And the LIVE response has to say them — a row nobody reads redirects nobody.
        var r = _s.Call(old, "{}");
        var unspoken = promises.Where(t => !NamesToolAtBoundary(r.Text, t)).ToArray();
        Assert.True(unspoken.Length == 0,
            $"{old}'s row promises [{string.Join(", ", unspoken)}] but the response does not name them: {r.Describe()}");
    }

    /// <summary>The refusal itself, as a sentence: a 1.x tool name is REFUSED — not accepted, redirected or
    /// executed — and the refusal names the tool called and the successor to call instead. The parameter shim
    /// was deleted at 2.0.0 and these rows were kept for exactly this, so the wording is pinned rather than
    /// left to the sweep above, which only asks that the successor be mentioned somewhere.</summary>
    [Fact]
    public void ARetiredToolNameIsRefusedInOneSentenceNamingItsSuccessor_NothingRuns()
    {
        var r = _s.Call("housecarl_read_record", """{"formid":"0F1AC1:Skyrim.esm"}""");

        Assert.True(r.IsError, r.Describe());
        Assert.False(r.BodyRan, r.Describe());
        Assert.StartsWith("error: housecarl_read_record is not on this surface — absorbed into housecarl_records",
                          r.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(ServerFixture.GenericError, r.Text, StringComparison.Ordinal);
    }

    /// <summary>compact_plugin is refused in one sentence naming esl_flag for a houseCARL patch and xEdit for any
    /// other plugin; nothing runs.</summary>
    [Fact]
    public void CompactPluginIsRefusedInOneSentenceNamingEslFlagAndXEdit()
    {
        var r = _s.Call("housecarl_compact_plugin", """{"source":"MyPatch.esp","in_place":true,"acknowledge":true}""");

        Assert.True(r.IsError, r.Describe());
        Assert.False(r.BodyRan, r.Describe());
        Assert.Equal("error: housecarl_compact_plugin is not on this surface — removed: to flag a houseCARL patch light (ESL) "
                     + "without moving a FormID call housecarl_esl_flag, and to compact any other plugin's FormIDs use xEdit's "
                     + "Compact FormIDs for ESL.", r.Text);
    }

    /// <summary>merge_plugins is refused in one sentence naming zMerge and xEdit; nothing runs.</summary>
    [Fact]
    public void MergePluginsIsRefusedInOneSentenceNamingZMergeAndXEdit()
    {
        var r = _s.Call("housecarl_merge_plugins", """{"plugins":["A.esp","B.esp"],"patch":"Merged"}""");

        Assert.True(r.IsError, r.Describe());
        Assert.False(r.BodyRan, r.Describe());
        Assert.Equal("error: housecarl_merge_plugins is not on this surface — removed: merge plugins with zMerge or xEdit.", r.Text);
    }

    /// <summary>
    /// If every 1.9 name is still registered, the theory above asserts nothing and passes on every row — a
    /// vacuous sweep reported as a clean one.
    /// </summary>
    [Fact]
    public void TheSweepHasSubjects_SomeToolNineteenPublishedIsGoneFromTheSurface()
    {
        var retired = ToolsPublishedBy19().Select(r => (string)r[0])
                                          .Where(n => !_s.PublishedNames.Contains(n))
                                          .OrderBy(n => n, StringComparer.Ordinal).ToArray();

        _out.WriteLine($"1.9 published {ToolsPublishedBy19().Count()}, now registered {_s.PublishedNames.Count}, " +
                       $"retired and gone {retired.Length}: {string.Join(", ", retired)}");

        Assert.NotEmpty(retired);
    }
}
