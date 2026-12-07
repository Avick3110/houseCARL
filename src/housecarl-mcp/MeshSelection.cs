using HousecarlCore;

namespace HousecarlMcp;

/// <summary>One mesh a nif_inspect call reads: its Data path or file on disk, on a formids= row the FormID, the row's
/// own error or face line, and whether an under= or provider= walk matched it.</summary>
internal readonly record struct MeshRow(string Path, bool OnDisk, string? FormId = null, string? Error = null, string? FaceNote = null,
                                        bool Matched = false);

/// <summary>A mesh selection: the call's asset capture (null when only files on disk are read and nothing needs the
/// load order), the rows in order, how many matched files were not meshes, how many formids= tints were left out, the
/// selector notes, and the refusal under which nothing was selected.</summary>
internal sealed record MeshSelectionData(AssetCapture? Captured, IReadOnlyList<MeshRow> Rows, int NotMeshes, int Tints,
                                         IReadOnlyList<string> Notes, string? Refusal = null);

internal sealed partial class AssetLayers
{
    /// <summary>The meshes the shared selection names (<see cref="FileSelection.Select"/>, asset_status's selectors and
    /// refusals), over one captured view: the <paramref name="entries"/> as given (files on disk among them), then each
    /// formids= NPC's head mesh (its tint counted, not listed), then each match that is a <c>.nif</c> (the rest
    /// counted). <paramref name="needView"/> captures the view even when no entry is a Data path.</summary>
    internal MeshSelectionData SelectMeshes(IReadOnlyList<(string Path, bool OnDisk)> entries, IReadOnlyList<string>? under,
                                            string? provider, IReadOnlyList<FaceGenSeed>? seeds, FaceSources? faceSources,
                                            bool needView, FileExclusion? exclude = null)
    {
        var dataPaths = entries.Where(e => !e.OnDisk).Select(e => e.Path).ToList();
        bool selecting = dataPaths.Count > 0 || under is { Count: > 0 } || !string.IsNullOrWhiteSpace(provider) || seeds is { Count: > 0 }
                         || exclude is not null;
        if (!selecting)
        {
            var onlyDisk = entries.Select(e => new MeshRow(e.Path, true)).ToList();
            return new MeshSelectionData(needView ? _host.CaptureAssets() : null, onlyDisk, 0, 0, Array.Empty<string>());
        }
        var capture = CaptureForSelection(seeds, faceSources);
        var chosen = FileSelection.Select(capture, dataPaths, under, provider, MaxAssetPaths, filesOnDisk: dataPaths.Count < entries.Count,
                                          exclude: exclude);
        MeshSelectionData Refused(string why) => new(capture.Captured, Array.Empty<MeshRow>(), 0, 0, chosen.Notes, why);
        if (chosen.Refusal is { } unknown) return Refused(unknown);
        if (chosen.StoppedAt is { } stoppedAt)
            return Refused(FileSelection.BoundRefusal(stoppedAt, MaxAssetPaths, "read", "meshes/**/*.nif"));

        // paths= entries as given, files on disk among them; a Data path exclude= removed has no row.
        var rows = new List<MeshRow>(chosen.Entries.Count + entries.Count);
        rows.AddRange(FileSelection.KeptAsGiven(entries, e => e.OnDisk, chosen.Entries).Select(e => new MeshRow(e.Path, e.OnDisk)));
        int notMeshes = 0, tints = 0;
        foreach (var f in chosen.Entries.Where(f => f.Given < 0))
        {
            if (f.FormId is not null)
            {
                // A tint is the pair's texture half: counted, since asset_status formids= is where it is read.
                if (f.Slot == FaceGenSlot.Tint) { tints++; continue; }
                rows.Add(new MeshRow(f.Path, false, f.FormId, f.Error, f.FaceNote));
                continue;
            }
            if (!f.Path.EndsWith(".nif", StringComparison.OrdinalIgnoreCase)) { notMeshes++; continue; }
            rows.Add(new MeshRow(f.Path, false, Matched: true));
        }
        return new MeshSelectionData(capture.Captured, rows, notMeshes, tints, chosen.Notes);
    }

    /// <summary>One selected mesh read: a file on disk as that file, or a Data path through <paramref name="view"/> to its
    /// winner or <paramref name="sourceProvider"/>'s copy. Every failure is that row's named error, never a throw. <paramref name="heads"/>, when given, reads its links too.</summary>
    internal static NifInspectData InspectMesh(AssetResolver.AssetView? view, string? modsRoot, MeshRow row, string? sourceProvider, HeadDraws? heads)
    {
        var rel = row.Path.Trim();
        NifInspectData data;
        if (row.Error is { } bad) data = NifInspectData.Fail(rel, bad);
        else
            try { data = row.OnDisk ? InspectFile(view, modsRoot, rel, heads) : NifInspectOne(view!.Value, rel, sourceProvider, heads); }
            catch (Exception ex) { data = NifInspectData.Fail(rel, $"unexpected error inspecting this path — {ex.GetType().Name}: {ex.Message}"); }
        // Every row, failed or read, is on disk as its selection row says.
        data = data with { OnDisk = row.OnDisk };
        return row.FaceNote is { } note ? data with { FaceNote = note } : data;
    }

    /// <summary>A mesh file on disk, read as that file. One inside the mods tree names its Data path and mod folder, the
    /// address that reads the same copy through the load order.</summary>
    static NifInspectData InspectFile(AssetResolver.AssetView? view, string? modsRoot, string path, HeadDraws? heads)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return NifInspectData.Fail(path, $"invalid path — {ex.Message}") with { OnDisk = true }; }
        if (!File.Exists(full)) return NifInspectData.Fail(full, $"no such file: '{full}'.") with { OnDisk = true };
        byte[] bytes;
        try { bytes = SharedRead.AllBytes(full); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return NifInspectData.Fail(full, $"could not read the file — {ex.Message}") with { OnDisk = true }; }

        var inMod = ModsPathAddress.Split(full, modsRoot);
        string? note = inMod is { RelPath: { } inside } hit
            ? $"this file is in the mod folder '{hit.ModFolder}' and was read as the file on disk; " +
              $"paths=[\"{inside}\"] source_provider=\"{hit.ModFolder}\" reads that copy through the load order."
            : null;
        var outcome = NifService.Inspect(bytes, heads is not null, inMod?.RelPath);
        var data = new NifInspectData(full, null, Array.Empty<NifProvider>(), false, false, outcome.Inspect, outcome.Error)
            { OnDisk = true, DiskNote = note };
        if (heads is null || outcome.Inspect is null) return data;
        if (view is not { } v) return data with { LinksError = "no load order is read on this call, so the Data paths this mesh names were not resolved" };
        var (read, linksErr) = ResolveLinks(v, (outcome.Links, outcome.LinksError), heads);
        return data with { Links = read, LinksError = linksErr };
    }
}
