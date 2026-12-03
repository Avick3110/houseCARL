using System.Text.Json;

namespace HousecarlMcp;

// TextureJson — the texture form's JSON: its head members, each path's rows, and its result file, every row through
// TextureFields.

internal static class TextureJson
{
    /// <summary>The members a texture answer adds ahead of its rows: the form, which copies were read, and how many
    /// selected paths were not .dds files.</summary>
    internal static void WriteHead(Utf8JsonWriter w, TextureAnswer t)
    {
        w.WriteString("form", "texture");
        w.WriteString("copies", t.Ask.Token);
        w.WriteNumber("non_dds_paths", t.NotDds);
    }

    /// <summary>Every row of the path at <paramref name="index"/> in the answer.</summary>
    internal static void WritePath(Utf8JsonWriter w, TextureAnswer t, int index)
    {
        foreach (var row in t.Rows[index]) TextureFields.WriteRow(w, row, t.Ask);
    }

    /// <summary>The texture lane of asset_status's result file: one row per copy, columns from <see cref="TextureFields"/>.</summary>
    internal static AssetArtifact.ArtifactLane Lane(TextureAnswer t)
    {
        var keys = TextureFields.Keys(t.Ask);
        var notes = new List<string>
        {
            "One row per copy of a texture path the call read ('copies' in the query: the winner, one provider, or every " +
            "provider); 'wins' marks the copy the game uses. Facts are the DDS header's" +
            (t.Ask.Pixels ? ", and under pixels each copy's decoded pixels'." : "; nothing here decodes pixels."),
            TextureFields.UnitsNote(t.Ask),
            "'caveats' names each validity fact whose in-game effect is unsettled.",
        };
        // A column's note only where the rows hold that column.
        if (keys.Contains("vram_bytes"))
            notes.Add("'vram_bytes' is the whole mip chain installed in video memory, not what is resident in game: a runtime " +
                      "downscaler lowers it; 'caveats' says so per row.");
        if (keys.Contains("identical_to"))
            notes.Add("'identical_to' (every copy read) names the other providers of the path whose bytes equal this copy's, among " +
                      "the copies that read: empty when it equals none of them, null on an error row, whose copy is left out of " +
                      "the others' lists.");
        if (keys.Contains("slot_use"))
            notes.Add("'slot_use' (with vram or pixels) is how the whole load order uses the path, the same on every copy's row: " +
                      "one entry per slot or effect site and what it is there; a record whose reach of an entry rests only on an " +
                      "assumed rule counts in records_assumed, not records. 'class' is the slot name read most, or a guess from the " +
                      "path's suffix ('class_source').");
        if (keys.Contains("findings"))
            notes.Add("'findings' are the texture-reference skill's pixel rules raised on the shapes that reach the path, each " +
                      "with the first such shape, how many raise it, and its numbers; coverage counts the texture's alpha only " +
                      "(caveat effect_unsettled:material_and_vertex_alpha).");
        if (keys.Contains("images"))
            notes.Add("'images' names the path's two PNGs (the same on every copy's row) and whether each replaced a file.");
        notes.Add("'total' counts the selected texture paths; 'row_count' the rows written, the copies of the paths the call " +
                  $"resolved (every path on to_file=, the window on a spill past max_chars); {t.NotDds} selected path(s) were " +
                  "not .dds files and have no row.");
        return new AssetArtifact.ArtifactLane(
            writer => { foreach (var rows in t.Rows) foreach (var row in rows) writer.WriteRow((w, _) => TextureFields.WriteRow(w, row, t.Ask)); },
            notes, keys,
            "paths= in the order given, then formids=, then under= matches sorted; each path's copies winner first",
            "the MO2 VFS layer and the texture files: every row is read off mod folders and archives",
            PathRepeats: true);
    }
}
