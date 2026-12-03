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
        w.WriteNumber("not_dds", t.NotDds);
    }

    /// <summary>Every row of the path at <paramref name="index"/> in the answer.</summary>
    internal static void WritePath(Utf8JsonWriter w, TextureAnswer t, int index)
    {
        foreach (var row in t.Rows[index]) TextureFields.WriteRow(w, row, t.Ask);
    }

    /// <summary>The result file: one row per copy, columns from <see cref="TextureFields"/>, identity column 'path'.</summary>
    internal static (SpillInfo? Spill, string? Error) Write(AssetStatusData d, TextureAnswer t, ArtifactTarget target, string reason,
                                                           OrderStamp? order, IReadOnlyList<KeyValuePair<string, string>> query,
                                                           string? noEpochBecause)
    {
        using var writer = new ResultArtifact.Writer();
        foreach (var rows in t.Rows)
            foreach (var row in rows) writer.WriteRow((w, _) => TextureFields.WriteRow(w, row, t.Ask));

        var notes = new List<string>
        {
            "One row per copy of a texture path the call read ('copies' in the query: the winner, one provider, or every " +
            "provider); 'wins' marks the copy the game uses. Facts are the DDS header's; nothing here decodes pixels.",
            TextureFields.UnitsNote(t.Ask),
            "'vram_bytes' is the whole mip chain installed in video memory, not what is resident in game: a runtime " +
            "downscaler lowers it. 'caveats' says so per row, and names each validity fact whose in-game effect is unsettled.",
            "'identical_to' (every copy read) names the other providers of the path whose bytes equal this copy's; empty " +
            "when it differs from every one.",
            $"'total' counts the selected texture paths and 'row_count' their copies; {t.NotDds} selected path(s) were not .dds files and have no row.",
        };
        if (noEpochBecause is not null)
            notes.Add("'epoch' is EMPTY: the load order could not be read for a fingerprint when this was written — " + noEpochBecause);
        var (manifest, err) = writer.Save(target, ToolNames.AssetStatus, query, identity: "path", TextureFields.Keys(t.Ask),
                                          sort: "paths= in the order given, then formids=, then under= matches sorted; each path's copies winner first",
                                          total: d.Selected, epoch: order?.Epoch ?? "", notes: notes,
                                          epochUncovered: ["the MO2 VFS layer and the texture files: every row is read off mod folders and archives"],
                                          excludedPlugins: order?.ExcludedPlugins);
        return err is not null
            ? (null, err)
            : (new SpillInfo(target.Path, manifest!, reason) { EpochUnavailable = noEpochBecause }, null);
    }
}
