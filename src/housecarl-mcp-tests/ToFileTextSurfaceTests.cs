using System.Text.Json;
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
            Assert.Contains(ToFileText.Replaces, ToFileDescription(tool));
    }

    /// <summary>The claims, written out here rather than read off the constant they check.</summary>
    [Fact]
    public void TheClauseStatesReplacedNoBackupAndTheSameCallList()
    {
        foreach (var claim in new[] { "already at the path", "REPLACED", "a list this call reads from it included", "keeps no backup" })
            Assert.Contains(claim, ToFileText.Replaces);
    }

    /// <summary>Pins unchanged text: decompile only refuses to_file=, so its text stays as it was, without the clause.</summary>
    [Fact]
    public void DecompileToFileTextIsUnchanged() =>
        Assert.Equal("Not taken: decompile writes .psc files, and its output is the folder (out_path=, patch=, into=). " +
                     "A call passing it is refused.", ToFileDescription(ToolNames.DecompileScript));

    /// <summary>Every string in a published tool definition, by its JSON path: the tool's own description, each
    /// parameter's, and those of the members nested inside object parameters.</summary>
    static IEnumerable<(string Path, string Text)> Strings(JsonElement e, string path)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.String:
                yield return (path, e.GetString()!);
                break;
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                    foreach (var s in Strings(p.Value, path + "." + p.Name)) yield return s;
                break;
            case JsonValueKind.Array:
                int i = 0;
                foreach (var item in e.EnumerateArray())
                    foreach (var s in Strings(item, $"{path}[{i++}]")) yield return s;
                break;
        }
    }

    /// <summary>Pins unchanged text: nothing published but a writer's to_file= text carries the clause, the tool
    /// descriptions, nested members and the @file list sentences (read by tools with no to_file= too) included.</summary>
    [Fact]
    public void NoOtherPublishedTextCarriesTheClause()
    {
        foreach (var (tool, def) in _s.PublishedTools)
            foreach (var (path, text) in Strings(def, tool))
                if (path != tool + ".inputSchema.properties.to_file.description")
                    Assert.False(text.Contains(ToFileText.Replaces), path);
    }
}
