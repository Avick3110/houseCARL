using HousecarlCore;
using Mutagen.Bethesda.Plugins;

namespace HousecarlMcp;

internal sealed partial class RecordWrites
{
    /// <summary>The refusal for a plugin no houseCARL folder owns: its header is not houseCARL's to change.</summary>
    internal static string NotAHouseCarlPatch(string name)
        => $"refused: '{name}' is not a houseCARL patch (no houseCARL mod folder holds it), and houseCARL sets the light flag "
         + "only on its own patches; tick ESL in xEdit's file header instead. Nothing was written.";

    /// <summary>Set or clear the light flag on one houseCARL patch, found the way <c>into=</c> finds it, moving no FormID.</summary>
    public LightFlag.SetOutcome SetLightFlag(string source, bool light)
    {
        lock (_host.WriteGate)                                           // one write at a time, resolve through commit
        {
            var snapshot = _host.ConfiguredRoots();
            string path;
            try { path = ResolveOutputPath(snapshot, patchName: null, into: source, out _, out _); }
            catch (InvalidOperationException) when (Directory.Exists(snapshot.Roots.ModsDir) && OutputLocations.ReachesNoOwnedFolder(snapshot.Roots, source))
                { return LightFlag.SetOutcome.Fail(NotAHouseCarlPatch(Path.GetFileName(source.Trim()))); }
            catch (Exception ex) { return LightFlag.SetOutcome.Fail(ex.Message); }
            return LightFlag.Set(_host.Resolver, path, light);
        }
    }

    // ---- every record-write lane ends, on success, with the light offer when its patch is houseCARL's, not light, and fits ----

    /// <summary>The offer after a successful, non-dry write of <paramref name="path"/>; null for a folder houseCARL does not own.</summary>
    static string? LightOfferAfter(bool written, string? path)
        => written && !string.IsNullOrEmpty(path) && HousecarlOwnerMeta.MarksOwned(Path.GetDirectoryName(path))
            ? LightFlag.OfferFor(path)
            : null;

    public WritePatchBuilder.PatchOutcome ApplyEdits(IReadOnlyList<BulkOp> ops, string? patchName, string? into,
        bool fullReadback, string? target, bool inPlace, bool acknowledge,
        bool dryRun, IReadOnlyList<string?>? fromRecords, IReadOnlyList<string?>? opOrigins)
    {
        var o = ApplyEditsUnoffered(ops, patchName, into, fullReadback, target, inPlace, acknowledge, dryRun, fromRecords, opOrigins);
        return LightOfferAfter(o.Success && !o.DryRun, o.OutputPath) is { } offer ? o with { Note = JoinNotes(o.Note, offer) } : o;
    }

    public WritePatchBuilder.RemovalOutcome RemoveRecords(IReadOnlyList<string> formids, string? patch,
        string? target, bool inPlace, bool acknowledge)
    {
        var o = RemoveRecordsUnoffered(formids, patch, target, inPlace, acknowledge);
        return LightOfferAfter(o.Success, o.OutputPath) is { } offer ? o with { Note = JoinNotes(o.Note, offer) } : o;
    }

    public WritePatchBuilder.ForwardOutcome ForwardRecords(IReadOnlyList<string> formids, string fromPlugin, string? patchName, string? into,
        bool fullReadback, string? target, bool inPlace, bool acknowledge, bool dryRun)
    {
        var o = ForwardRecordsUnoffered(formids, fromPlugin, patchName, into, fullReadback, target, inPlace, acknowledge, dryRun);
        return LightOfferAfter(o.Success && !o.DryRun, o.OutputPath) is { } offer ? o with { Note = JoinNotes(o.Note, offer) } : o;
    }

    public WritePatchBuilder.CreateOutcome CreateRecordsBatch(IReadOnlyList<CreateOp> records, string? patchName, string? into, bool fullReadback,
        string? target, bool inPlace, bool acknowledge, bool replace)
    {
        var o = CreateRecordsBatchUnoffered(records, patchName, into, fullReadback, target, inPlace, acknowledge, replace);
        return LightOfferAfter(o.Success, o.OutputPath) is { } offer ? o with { Note = JoinNotes(o.Note, offer) } : o;
    }

    internal ClosureCopyOutcome CopyClosure(
        FormKey sourceKey, IReadOnlyList<string> sourcePoles,
        IReadOnlyList<string> seedPaths, IReadOnlyList<WalkExclusion> exclusions,
        FormKey? targetKey, string? newEditorid,
        string? patchName, string? into)
    {
        var o = CopyClosureUnoffered(sourceKey, sourcePoles, seedPaths, exclusions, targetKey, newEditorid, patchName, into);
        return LightOfferAfter(o.Success, o.OutPath) is { } offer ? o with { Note = offer } : o;
    }
}
