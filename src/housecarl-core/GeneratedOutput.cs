namespace HousecarlCore;

// GeneratedOutput — the tools whose output is re-derived on every run, and the files at a folder's root that mark one
// as that output; the server-instruction sentence and the texture form's generated tag both read this one list.

/// <summary>A generator: its name, the plugins it writes, and the other files it leaves at its output folder's root.</summary>
public sealed record GeneratorTool(string Name, IReadOnlyList<string> Plugins, IReadOnlyList<string> Markers);

public static class GeneratedOutput
{
    /// <summary>The generators an output folder can be told by: a root file only that tool (or that pair) writes.</summary>
    public static readonly IReadOnlyList<GeneratorTool> Marked =
    [
        new("Reqtificator", ["Requiem for the Indifferent.esp"], []),
        new("PGPatcher", ["PGPatcher.esp", "PG_1.esp"], ["ParallaxGen_Diff.json"]),
        new("DynDOLOD", ["DynDOLOD.esm", "DynDOLOD.esp"], []),
        // Both tools write Occlusion.esp, so it marks a folder without telling which.
        new("DynDOLOD or xLODGen", ["Occlusion.esp"], []),
        new("NPC Plugin Chooser 2", [], ["NPC_Token.json"]),
    ];

    /// <summary>Generators whose output folder holds no file only that tool writes (Synthesis's plugin is named by the
    /// user; TexGen's billboard .txt and xLODGen's .btr ship in ordinary mods too), so a folder is never tagged as theirs alone.</summary>
    public static readonly IReadOnlyList<string> Unmarked = ["Synthesis", "TexGen", "xLODGen"];

    /// <summary>The server instructions' sentence on generated output, printed from the lists above.</summary>
    public static string Sentence
    {
        get
        {
            var plugins = Marked.SelectMany(t => t.Plugins);
            var markers = Marked.SelectMany(t => t.Markers).Order(StringComparer.Ordinal);
            return "NEVER COPY GENERATED OUTPUT or build on it; its tool re-derives it: " + string.Join(", ", plugins) +
                   ", a folder holding " + string.Join(" or ", markers) + ", " +
                   string.Join(", ", Unmarked.SkipLast(1)) + " or " + Unmarked[^1] + " output. ";
        }
    }

    /// <summary>The generator whose output <paramref name="root"/> is, by a plugin or marker file at its top, or null.</summary>
    public static string? ToolOf(string root)
    {
        foreach (var tool in Marked)
            if (tool.Plugins.Concat(tool.Markers).Any(f => File.Exists(Path.Combine(root, f))))
                return tool.Name;
        return null;
    }
}
