using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>A writing <c>to_file=</c> parameter's published text says, before the call, that a file already at the
/// path is replaced, a same-call <c>@file</c> list included (#1548). The rows are the published tools that take
/// <c>to_file</c>, not named by hand; decompile_script, which only refuses it, is held out.</summary>
[Collection("server")]
[Trait("tier", "stdio")]
public sealed class ToFileTextSurfaceTests
{
    readonly ServerFixture _s;
    public ToFileTextSurfaceTests(ServerFixture s) => _s = s;

    string? ToFileDescription(string tool) =>
        _s.PublishedTools[tool].GetProperty("inputSchema").GetProperty("properties")
          .TryGetProperty("to_file", out var p) ? p.GetProperty("description").GetString() : null;

    IEnumerable<string> Writers() =>
        _s.PublishedTools.Keys.Where(t => t != ToolNames.DecompileScript && ToFileDescription(t) is not null);

    [Fact]
    public void TheWritersAreTheFourToolsThatWriteAToFileArtifact() =>
        Assert.Equal(new[] { ToolNames.AssetStatus, ToolNames.Check, ToolNames.NifInspect, ToolNames.Records }.Order(),
                     Writers().Order());

    [Fact]
    public void EveryWritingToFileDescriptionCarriesTheReplaceClause()
    {
        foreach (var tool in Writers())
            Assert.True(ToFileDescription(tool)!.Contains(ToFileText.Replaces), $"{tool}: {ToFileDescription(tool)}");
    }

    /// <summary>The claims, written out here rather than read off the constant they check.</summary>
    [Fact]
    public void TheClauseStatesReplacedNoBackupAndTheSameCallList()
    {
        foreach (var claim in new[] { "already at the path", "REPLACED", "a list this call reads from it included", "keeps no backup" })
            Assert.Contains(claim, ToFileText.Replaces);
    }

    /// <summary>Pins unchanged text: decompile only refuses to_file=, so it does not gain the clause.</summary>
    [Fact]
    public void DecompileToFileTextIsUnchanged()
    {
        var d = ToFileDescription(ToolNames.DecompileScript)!;
        Assert.StartsWith("Not taken:", d);
        Assert.DoesNotContain(ToFileText.Replaces, d);
    }

    /// <summary>Pins unchanged text: the @file list sentence is read by tools with no to_file= too, so it stays clear of the clause.</summary>
    [Fact]
    public void NoListParameterTextCarriesTheClause()
    {
        foreach (var s in new[] { ListText.FormIds, ListText.Paths, ListText.Plugins, ListText.Names })
            Assert.DoesNotContain("REPLACED", s);
        foreach (var (tool, def) in _s.PublishedTools)
            foreach (var p in def.GetProperty("inputSchema").GetProperty("properties").EnumerateObject())
                if (p.Name != "to_file" && p.Value.TryGetProperty("description", out var d))
                    Assert.False(d.GetString()!.Contains(ToFileText.Replaces), $"{tool}.{p.Name}");
    }
}
