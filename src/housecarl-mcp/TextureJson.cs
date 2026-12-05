using System.Text.Json;

namespace HousecarlMcp;

// TextureJson — the texture form's JSON: its head members, each path's rows, and its result file, every row through
// TextureFields.

internal static class TextureJson
{
    /// <summary>The members a texture answer adds ahead of its rows: the form, which copies were read, how many
    /// selected paths were not .dds files, under pixels the mips asked and their note, and under images the image echo.</summary>
    internal static void WriteHead(Utf8JsonWriter w, TextureAnswer t)
    {
        w.WriteString("form", "texture");
        w.WriteString("copies", t.Ask.Token);
        w.WriteNumber("non_dds_paths", t.NotDds);
        foreach (var (key, value) in TextureFields.PixelHead(t.Ask)) w.WriteString(key, value);
        if (t.Ask.Images is not null) foreach (var (key, value) in ImageEcho(t.Ask)) w.WriteString(key, value);
    }

    /// <summary>Under images, the folder, the detail crop and the overview scale, as the head and the to_file= query echo them.</summary>
    internal static IEnumerable<KeyValuePair<string, string>> ImageEcho(TextureAsk ask) =>
    [
        new("images", ask.Images!),
        new("crop", (ask.Crop ?? TextureCrop.Centre).Echo),
        new("scale", ask.NativeScale ? "native" : "fitted"),
    ];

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
        if (t.Ask.Pixels)
            notes.Add("'pixels_0_255' (a format decoded to bytes) or 'pixels_float' (decoded to floats: R16G16B16A16 and BC6H) holds one entry per slice and " +
                      "asked mip in decode order: each channel's min, max and mean, and the share of texels whose alpha is 0 and whose " +
                      "alpha is full (255, or 1.0); a channel the format lacks is as the decoder fills it. 'pixel_error' says why a " +
                      "copy's pixels were not read; that copy's header facts and identity stand. " + TextureFields.MipsNote(t.Ask));
        if (t.Ask.Images is not null)
            notes.Add("'images' (on a path's first row; none on a path with no copy to read, whose row is its error) lists the path's PNGs: kind (overview or detail), part of parts, file, " +
                      "written, error, and replaced, replaced_same_bytes and replaced_note for a file the write found there.");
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
