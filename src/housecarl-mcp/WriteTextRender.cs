using System.Text;
using HousecarlCore;

namespace HousecarlMcp;

// The write text renders: every write tool's confirmation, dry-run, readback and refusal text, and the helpers they share.

static partial class WriteTools
{
    /// <summary>Confirmation of a write: what changed plus the IDs needed for follow-up, or on a refusal every
    /// malformed or rejected op.</summary>
    internal static string Render(WritePatchBuilder.PatchOutcome o, int maxChars = 0, bool fullDump = false)   // internal: tests render this outcome directly
    {
        if (o.NeedsAcknowledge) return o.Error! + Epoch(o);  // the in-place consent prompt is a required confirmation, not an error
        if (!o.Success) return "error: " + o.Error + Epoch(o);
        if (o.DryRun) return RenderDryRun(o, maxChars, fullDump);
        var file = Path.GetFileName(o.OutputPath);
        var modFolder = Path.GetFileName(Path.GetDirectoryName(o.OutputPath) ?? "");
        var sb = new StringBuilder();
        if (o.InPlace)
            sb.Append("edited ").Append(file).Append(" IN PLACE (").Append(o.Bytes)
              .Append(" bytes — ").Append(WriteSentences.InPlaceRewritten).Append(")\n")
              .Append(WriteSentences.InPlaceModFolder(modFolder))
              .Append(WriteSentences.RoundTripChecked);
        else
            sb.Append(WriteSentences.NewOrExtendedArtifact(o.Extended, file, o.Bytes, modFolder));
        sb.Append(WriteSentences.Masters(o.Masters));
        // Said ABOVE the ops and outside their budget; contract in docs/architecture/write-path.md.
        int absent = o.Ops.Count(op => op.RecordAbsentFromFile);
        if (absent > 0)
            sb.Append("! ").Append(absent).Append(absent == 1 ? " edit did NOT land: " : " edits did NOT land: ")
              .Append(WriteSentences.RecordAbsentFromWrittenFile).Append(". ")
              .Append(WriteSentences.AbsentRecordList(
                  o.Ops.Where(op => op.RecordAbsentFromFile).Select(op => FormIdToken.Of(op.Target))
                       .Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
              .Append('\n');
        sb.Append(o.Ops.Count).Append(o.Ops.Count == 1 ? " edit:\n" : " edits:\n");
        // Budgeted like every sibling render, the json one budgeting the same array.
        int opCap = Wire.Cap(maxChars);
        for (int i = 0; i < o.Ops.Count; i++)
        {
            if (sb.Length >= opCap)
            {
                sb.Append("  ... [truncated: ").Append(i).Append(" of ").Append(o.Ops.Count)
                  .Append(" edit(s) listed at max_chars=").Append(opCap).Append("; ")
                  .Append(WriteSentences.RowsCutOperationIntact(false, "applied", absent > 0))
                  .Append(" — ").Append(ApplyAgainRemedy(o, file)).Append("]\n");
                break;
            }
            var op = o.Ops[i];
            sb.Append("  ").Append(op.RecordType).Append(' ').Append(FormIdToken.Of(op.Target)).Append("  ").Append(op.Label)
              .Append(EditLineValue(op)).Append(ApplyNote(op)).Append('\n');
        }
        // The .fuz/.lip and result-script checks run on CREATE only, so an edit carries the same hazard unflagged.
        if (o.Ops.Any(op => string.Equals(op.RecordType, VoiceCheck.InfoCatalogName, StringComparison.Ordinal)))
            sb.Append("note: this edit touched a dialogue line (INFO). Voice (.fuz) and result-script coverage are checked on CREATE, not on edits — ")
              .Append("run " + ToolNames.Check + " findings=[\"dialogue\"] with the topic (or its owning quest) in seeds= to audit voice + result-script coverage and the topic graph over the edited line and every other line in the topic.\n");
        // The touched-record verify renders COMPACT by default; contract in docs/architecture/write-path.md.
        if (o.ReadBack is { } rb)
        {
            if (fullDump) AppendFullReadback(sb, rb, maxChars, freshPatch: !o.Extended && !o.InPlace);
            else AppendCompactReadback(sb, o.Ops, rb, maxChars);
        }
        if (o.Warning is { } warn) sb.Append("warning: ").Append(warn).Append('\n');
        if (o.Note is { } note) sb.Append("note: ").Append(note).Append('\n');
        sb.Append(o.InPlace
            ? InPlaceAgainHint("to make more in-place edits to this plugin", file)
            : $"to add more edits to THIS patch, pass into=\"{file}\".");
        sb.Append(Epoch(o));
        return sb.ToString();
    }

    /// <summary>The epoch stamp: one thin adapter per outcome record over <see cref="WriteSentences.Epoch"/>.</summary>
    static string Epoch(WritePatchBuilder.PatchOutcome o) => WriteSentences.Epoch(o.Stamp);
    static string Epoch(WritePatchBuilder.CreateOutcome o) => WriteSentences.Epoch(o.Stamp);
    static string Epoch(WritePatchBuilder.RemovalOutcome o) => WriteSentences.Epoch(o.Stamp);
    static string Epoch(WritePatchBuilder.ForwardOutcome o) => WriteSentences.Epoch(o.Stamp);

    /// <summary>The "keep going on this plugin" line for a completed IN-PLACE write, in the one declared spelling.</summary>
    static string InPlaceAgainHint(string verb, string file) =>
        $"{verb}, pass in_place=\"{file}\" again (no further confirmation needed for it).";

    /// <summary>The dry_run=true confirmation: the same pipeline ran and stopped at the point of no return, so this
    /// reports what WOULD change with nothing on disk, and says so first. Contract in docs/architecture/write-path.md.</summary>
    static string RenderDryRun(WritePatchBuilder.PatchOutcome o, int maxChars, bool fullDump)
    {
        var file = Path.GetFileName(o.OutputPath);
        var sb = new StringBuilder();
        sb.Append(WriteSentences.DryRunHeader);
        sb.Append(WriteSentences.DryRunWouldWrite(o.InPlace, o.Extended, file, "edit"));
        sb.Append(WriteSentences.DryRunMasters(o.Masters));
        sb.Append(o.Ops.Count).Append(o.Ops.Count == 1 ? " edit would apply:\n" : " edits would apply:\n");
        // Budgeted as the real render's loop is, the cut notice taking the dry run's own wording.
        int dryCap = Wire.Cap(maxChars);
        for (int i = 0; i < o.Ops.Count; i++)
        {
            if (sb.Length >= dryCap)
            {
                sb.Append("  ... [truncated: ").Append(i).Append(" of ").Append(o.Ops.Count)
                  .Append(" edit(s) listed at max_chars=").Append(dryCap).Append("; ")
                  .Append(WriteSentences.RowsCutOperationIntact(true, "applied"))
                  .Append(" — ").Append(ApplyAgainRemedy(o, file)).Append("]\n");
                break;
            }
            var op = o.Ops[i];
            sb.Append("  ").Append(op.RecordType).Append(' ').Append(FormIdToken.Of(op.Target)).Append("  ").Append(op.Label)
              .Append(op.After is not null ? "  -> would become " + op.After + Annotate(op.Display) : "  -> would apply").Append(ApplyNote(op)).Append('\n');
        }
        if (fullDump && o.ReadBack is { } rb) AppendFullReadback(sb, rb, maxChars, dryRun: true);
        if (o.Warning is { } warn) sb.Append("warning: ").Append(warn).Append('\n');
        if (o.Note is { } note) sb.Append("note: ").Append(note).Append('\n');
        sb.Append(WriteSentences.DryRunClose("every op passed resolve + pre-flight", "apply"))
          .Append(Epoch(o));
        return sb.ToString();
    }

    /// <summary>The full_readback=true section: each touched or created record IN FULL, re-read from the written file
    /// and labelled as its content rather than load-order truth, bounded at the lower
    /// <see cref="Wire.ReadbackMaxChars"/> default.</summary>
    /// <param name="freshPatch">The LANE: a fresh patch needs only enabling, an extended or in-place one a re-sort.</param>
    static void AppendFullReadback(StringBuilder sb, IReadOnlyList<WritePatchBuilder.FullReadback> rb, int maxChars,
        bool dryRun = false, bool freshPatch = false)
    {
        int cap = WriteSentences.ReadbackCap(maxChars);
        // A dry run's records come from the IN-MEMORY would-be content — say so, never imply a file exists.
        sb.Append(dryRun
            ? "full preview — the ENTIRE record(s) as they WOULD be written, read from the in-memory would-be content (nothing is on disk):\n"
            : "full read-back — the ENTIRE record(s) as written, re-read from the patch file on disk " +
              "(the written file's content, NOT load-order truth; the patch wins nothing until it is enabled"
              + (freshPatch ? "" : " and sorted") + " in MO2):\n");
        string hint = dryRun ? "; raise max_chars" : "; raise max_chars, or enable the patch in MO2 and use " + ToolNames.Records;
        for (int i = 0; i < rb.Count; i++)
        {
            if (sb.Length >= cap)
            {
                sb.Append("  ... [truncated: full read-back rendered ").Append(i).Append(" of ").Append(rb.Count)
                  .Append(" record(s) at max_chars=").Append(cap).Append(hint).Append("]\n");
                return;
            }
            var r = rb[i];
            if (r.Error is not null) { sb.Append("  ").Append(FormIdToken.Of(r.Target)).Append("  error: ").Append(r.Error).Append('\n'); continue; }
            var rec = r.Record!;
            sb.Append("  ").Append(rec.Type).Append(' ').Append(rec.FormKey).Append("  editorid=").Append(rec.EditorId ?? "<none>").Append('\n');
            foreach (var f in rec.Fields)
            {
                if (sb.Length >= cap)
                {
                    sb.Append("    ... [truncated: this record's field lines hit max_chars=").Append(cap)
                      .Append("; ").Append(rb.Count - i - 1).Append(" further record(s) not rendered")
                      .Append(hint).Append("]\n");
                    return;
                }
                Wire.AppendFieldLine(sb, "    ", f);
            }
        }
    }

    /// <summary>The DEFAULT render of the touched-record verify: per record a re-read-clean marker and field count or
    /// the NAMED failure, then each op's "what landed" identity. The forced re-read still ran; this reports it
    /// compactly, over every record and bounded by the same cap.</summary>
    static void AppendCompactReadback(StringBuilder sb, IReadOnlyList<WritePatchBuilder.OpResult> ops,
        IReadOnlyList<WritePatchBuilder.FullReadback> rb, int maxChars)
    {
        int cap = WriteSentences.ReadbackCap(maxChars);
        // The banner claims only the re-read; each per-op clause says whose answer it is.
        sb.Append("verified — every edited record re-read off the written file (compact; pass readback=true for the ")
          .Append("full field-by-field dump):\n");
        for (int i = 0; i < rb.Count; i++)
        {
            if (sb.Length >= cap)
            {
                sb.Append("  ... [truncated: ").Append(i).Append(" of ").Append(rb.Count)
                  .Append(" record(s) shown at max_chars=").Append(cap).Append("; raise max_chars]\n");
                return;
            }
            var r = rb[i];
            // A re-read that failed is surfaced LOUD and NAMED, never counted as clean.
            if (r.Error is not null) { sb.Append("  ✗ ").Append(FormIdToken.Of(r.Target)).Append(" — ").Append(r.Error).Append('\n'); continue; }
            var rec = r.Record!;
            sb.Append("  ✓ ").Append(rec.Type).Append(' ').Append(rec.FormKey)
              .Append(" — re-read clean (").Append(rec.Fields.Count).Append(" field(s)")
              .Append(OpaqueBytesCaveat(rec)).Append(')');
            // The per-op clause is the FILE's answer where there was one, and marked as the edit's claim otherwise.
            var landed = ops.Where(op => op.Target == r.Target && (op.LandedOnDisk ?? op.Landed) is not null)
                             // No ApplyNote here: the op line above already carried it, and readback is FORCED on the
                             // in-place lane, so appending it would print the same sentence twice for the same op.
                             .Select(op => $"{op.Label}: {op.LandedOnDisk ?? op.Landed}"
                                           + (op.LandedOnDisk is not null ? DisplayClause(op) : "") + LandedProvenance(op))
                             .ToList();
            if (landed.Count > 0) sb.Append("; ").Append(string.Join("; ", landed));
            sb.Append('\n');
        }
    }

    /// <summary>The clause that keeps "re-read clean" honest over an opaque blob (#529), bounded by
    /// <see cref="OpaqueFieldsNamed"/>; contract in docs/architecture/write-path.md.</summary>
    static string OpaqueBytesCaveat(RecordFields rec)
    {
        var opaque = rec.Fields.Where(f => f.Bytes is not null).ToList();
        if (opaque.Count == 0) return "";
        var named = string.Join(", ", opaque.Take(OpaqueFieldsNamed).Select(f => f.Path + " (" + f.Bytes + " byte(s))"));
        var more = opaque.Count > OpaqueFieldsNamed ? " and " + (opaque.Count - OpaqueFieldsNamed) + " more" : "";
        return ", except " + named + more + " — re-read as bytes only, structure NOT checked";
    }

    /// <summary>How many opaque fields the verify caveat names before it falls back to a count.</summary>
    const int OpaqueFieldsNamed = 3;

    /// <summary>The op's apply-time note as a trailing clause: what the write DID that the file cannot say afterwards.</summary>
    static string ApplyNote(WritePatchBuilder.OpResult op) => op.ApplyNote is { } n ? "  [" + n + "]" : "";

    /// <summary>The value clause on a per-edit line: what the WRITTEN FILE holds at that op's leaf (#683); contract in docs/architecture/write-path.md.</summary>
    static string EditLineValue(WritePatchBuilder.OpResult op, string? absentClause = null) =>
        // A sentence about what the write did, not a field reading — nothing to re-read.
        op.AfterIsNote && op.After is not null ? "  -> " + op.After
        // The REMEDY differs by lane and the reading does not, so the create render passes its own clause.
        : op.RecordAbsentFromFile ? "  -> DID NOT LAND — " + (absentClause ?? WriteSentences.RecordAbsentFromWrittenFile)
        : op.AfterOnDisk is { } disk
            ? "  -> " + disk + DisplayClause(op) + (op.SupersededInCall ? "  [the leaf as the file now holds it; a later op in this call wrote it too]" : "")
              // The file ANSWERED and nothing parsed the answer, so the value is printed only with that said (#529).
              + (op.AfterOnDiskBytes is { } n ? WriteSentences.OpaqueLeafCaveat(n) : "")
        : op.VerifyAttempted ? "  -> not-checked [the re-opened file did not answer for this op]"
        : "  -> not-checked [no file check ran for this op]";

    /// <summary>The read's flags decode of the file's value, annotated as a read's field line annotates it.</summary>
    static string DisplayClause(WritePatchBuilder.OpResult op) => Annotate(op.DisplayOnDisk);

    static string Annotate(string? display) => display is { } d ? "   (" + d + ")" : "";

    /// <summary>Where a per-op "what landed" clause came from when it is not the plain file answer; silence means the
    /// file was re-read for this op and agreed.</summary>
    static string LandedProvenance(WritePatchBuilder.OpResult op) =>
        op.SupersededInCall ? " [as applied — a later op in this call wrote the same field; the file shows that op's result]"
        : op.LandedOnDisk is not null ? ""
        // The same split the json render makes; the second arm is defensive, such ops being filtered out upstream.
        : op.VerifyAttempted ? " [as applied — the re-opened file did not answer for this op]"
        : " [as applied — this lane ran no file check]";

    /// <summary>Confirmation for housecarl_remove: what was dropped, the now-lean masters, and how many records remain
    /// (0 means inert), or on a refusal the named reason.</summary>
    internal static string RenderRemoval(WritePatchBuilder.RemovalOutcome o, int maxChars = 0)   // internal: housecarl_remove renders the same outcome
    {
        if (o.NeedsAcknowledge) return o.Error! + Epoch(o);  // the in-place consent prompt is a required confirmation, not an error
        if (!o.Success) return "error: " + o.Error + Epoch(o);
        var file = Path.GetFileName(o.OutputPath);
        var modFolder = Path.GetFileName(Path.GetDirectoryName(o.OutputPath) ?? "");
        var sb = new StringBuilder();
        sb.Append("removed ").Append(o.Removed.Count).Append(o.Removed.Count == 1 ? " record from " : " records from ")
          .Append(file);
        if (o.InPlace)
            sb.Append(" IN PLACE (").Append(o.Bytes).Append(" bytes; ")
              .Append(o.RemainingRecords).Append(o.RemainingRecords == 1 ? " record remains" : " records remain")
              .Append(" — ").Append(WriteSentences.InPlaceRewritten).Append(")\n")
              .Append(WriteSentences.InPlaceModFolder(modFolder))
              .Append(WriteSentences.RoundTripChecked);
        else
        {
            sb.Append(" (").Append(o.Bytes).Append(" bytes; ")
              .Append(o.RemainingRecords).Append(o.RemainingRecords == 1 ? " record remains)\n" : " records remain)\n");
            // Not NewOrExtendedArtifact: a removal creates no artifact and grows no patch.
            sb.Append("mod folder: ").Append(modFolder).Append('\n');
        }
        // Budgeted, with the masters line and the closing guidance OUTSIDE the budget as the accounting still needed.
        int cap = Wire.Cap(maxChars);
        for (int i = 0; i < o.Removed.Count; i++)
        {
            if (sb.Length >= cap)
            {
                // NOT "raise max_chars to see the rest": the records are gone, and the rows ARE the formids= passed.
                sb.Append("  ... [truncated: ").Append(i).Append(" of ").Append(o.Removed.Count)
                  .Append(" removed record(s) listed at max_chars=").Append(cap).Append("; ")
                  .Append(WriteSentences.RowsCutOperationIntact(false, "removed"))
                  .Append(" — ").Append(RemovedRowsRemedy).Append("]\n");
                break;
            }
            var r = o.Removed[i];
            sb.Append("  - ").Append(r.RecordType).Append(' ').Append(FormIdToken.Of(r.Target)).Append("  ")
              .Append(r.EditorId ?? "<no editorid>").Append('\n');
        }
        sb.Append(WriteSentences.Masters(o.Masters));
        if (o.Note is { } note) sb.Append("note: ").Append(note).Append('\n');
        if (o.InPlace)
            sb.Append(o.RemainingRecords == 0
                ? "this plugin now carries no records — it's an inert shell; disable or delete the mod in MO2 if you don't need it."
                : InPlaceAgainHint("to remove more records from this plugin in place", file));
        else
            sb.Append(o.RemainingRecords == 0
                ? "this patch now carries no records — it's inert; disable or delete the mod folder in MO2 if you don't need it."
                : "re-sort in MO2 if dropping this override changes a conflict winner.");
        sb.Append(Epoch(o));
        return sb.ToString();
    }

    /// <summary>Confirmation for housecarl_forward: per record what was copied, the source it came FROM, the winner it
    /// out-ranks once enabled, and a NOTE where the copied version was already winning — never silently a no-op.</summary>
    internal static string RenderForward(WritePatchBuilder.ForwardOutcome o, int maxChars = 0)   // internal: a test asserts the would-be phrasing
    {
        if (o.NeedsAcknowledge) return o.Error! + Epoch(o);  // the in-place consent prompt is a required confirmation, not an error
        if (!o.Success) return "error: " + o.Error + Epoch(o);
        var file = Path.GetFileName(o.OutputPath);
        var modFolder = Path.GetFileName(Path.GetDirectoryName(o.OutputPath) ?? "");
        var sb = new StringBuilder();
        if (o.DryRun)
        {
            // The SAME dry-run sentences the apply lane renders: nothing was written first, then what would happen.
            sb.Append(WriteSentences.DryRunHeader);
            sb.Append(WriteSentences.DryRunWouldWrite(o.InPlace, o.Extended, file, "forward into"));
            sb.Append(WriteSentences.DryRunMasters(o.Masters));
        }
        else if (o.InPlace)
            sb.Append("forwarded into ").Append(file).Append(" IN PLACE (").Append(o.Bytes)
              .Append(" bytes — ").Append(WriteSentences.InPlaceRewritten).Append(")\n")
              .Append(WriteSentences.InPlaceModFolder(modFolder))
              .Append(WriteSentences.RoundTripChecked);
        else
            sb.Append(WriteSentences.NewOrExtendedArtifact(o.Extended, file, o.Bytes, modFolder));
        if (!o.DryRun)
            sb.Append(WriteSentences.Masters(o.Masters));
        // WHICH copy an off-order source read, stated once for the call, one source= serving it all.
        if (o.OffOrderSource is { } oo)
        {
            sb.Append("source: '").Append(oo.Plugin).Append("' is NOT in the active load order — the bodies were read OFF-ORDER from ")
              .Append(oo.Path).Append(" (").Append(oo.Where).Append("). The epoch below fingerprints the ACTIVE order, which that file is outside of.\n");
            if (oo.ExcludedReason is { } exWhy)
                sb.Append("  NOTE: that file is this session's copy of a plugin EXCLUDED from the index (").Append(exWhy)
                  .Append(") — addressing it by PATH reads it directly, which is why this resolved at all. Copying one record out is not the ")
                  .Append("whole-file re-serialize the exclusion refusal guards, but the body is only what Mutagen could parse: verify it (readback=true) before relying on it.\n");
        }
        sb.Append(o.DryRun ? "would forward " : "forwarded ").Append(o.Forwarded.Count)
          .Append(o.Forwarded.Count == 1 ? " record:\n" : " records:\n");
        // Budgeted for the same reason as the created-records block, the json render truncating the identical array.
        int fwdCap = Wire.Cap(maxChars);
        for (int fi = 0; fi < o.Forwarded.Count; fi++)
        {
            if (sb.Length >= fwdCap)
            {
                sb.Append("  ... [truncated: ").Append(fi).Append(" of ").Append(o.Forwarded.Count)
                  .Append(" record(s) listed at max_chars=").Append(fwdCap)
                  .Append("; ").Append(WriteSentences.RowsCutOperationIntact(o.DryRun, "forwarded"))
                  .Append(" — ").Append(ForwardAgainRemedy(o, file)).Append(']')
                  .Append('\n');
                break;
            }
            var f = o.Forwarded[fi];
            sb.Append("  ").Append(f.RecordType).Append(' ').Append(FormIdToken.Of(f.Target)).Append("  ").Append(f.EditorId ?? "<no editorid>")
              .Append(o.DryRun ? "  — would be copied from " : "  — copied from ").Append(f.FromPlugin);
            // The sentence matches what the replace does, and states the count rather than implying it.
            if (f.ReplacedExisting)
                sb.Append(f.PreservedChildren > 0
                    ? (o.DryRun
                        ? $"  [would REPLACE the patch's own existing override of this record — the old FIELDS would be gone (xEdit's copy-as-override-into overwrite), but the {f.PreservedChildren} record(s) nested under it would be KEPT]"
                        : $"  [REPLACED the patch's own existing override of this record — the old FIELDS are gone (xEdit's copy-as-override-into overwrite); the {f.PreservedChildren} record(s) nested under it were KEPT]")
                    : (o.DryRun
                        ? "  [would REPLACE the patch's own existing override of this record — the old body would be gone (xEdit's copy-as-override-into overwrite); it carries no nested records]"
                        : "  [REPLACED the patch's own existing override of this record — the old body is gone (xEdit's copy-as-override-into overwrite); it carried no nested records]"));
            if (f.WasAlreadyWinner)
                sb.Append("  [NOTE: this source IS already the load-order winner — the override just re-asserts the content that already wins (a no-op in effect)]");
            else if (f.PriorWinner is null)
                // No active plugin defines this record, so no ranking is rendered against a winner that does not exist.
                sb.Append("  (no active plugin currently defines this record — nothing to out-rank; it takes effect once this patch is enabled)");
            else
                // Record precedence is the PLUGIN load order; where a new patch lands in it is the artifact line's job.
                sb.Append($"  (out-ranks the current winner {f.PriorWinner} once this patch is enabled and loaded after it)");
            sb.Append('\n');
        }
        if (o.ReadBack is { } rb) AppendFullReadback(sb, rb, maxChars, dryRun: o.DryRun, freshPatch: !o.Extended && !o.InPlace);
        if (o.Warning is { } warn) sb.Append("warning: ").Append(warn).Append('\n');
        if (o.Note is { } note) sb.Append("note: ").Append(note).Append('\n');
        sb.Append(o.DryRun
            ? WriteSentences.DryRunClose("every record resolved from its source", "forward")
            : o.InPlace
                ? InPlaceAgainHint("to forward more into this plugin", file)
                : $"to forward more into THIS patch (incl. from a different source plugin), pass into=\"{file}\".");
        sb.Append(Epoch(o));
        return sb.ToString();
    }

    /// <summary>Confirmation for housecarl_create_plugin: the empty plugin's path and mod folder, its ESL flag, master
    /// header, record count and size, the MO2 enable reminder and what the trigger does.</summary>
    static string RenderCreatePlugin(WritePatchBuilder.CreatePluginOutcome o)
    {
        if (!o.Success) return "error: " + o.Error;
        var file = Path.GetFileName(o.OutputPath);
        var modFolder = Path.GetFileName(Path.GetDirectoryName(o.OutputPath) ?? "");
        var sb = new StringBuilder();
        sb.Append("wrote ").Append(file).Append(o.Esl ? " (header-only, ESL-flagged; " : " (header-only; ")
          .Append(o.Bytes).Append(" bytes, ").Append(o.RecordCount).Append(o.RecordCount == 1 ? " record)\n" : " records)\n");
        sb.Append("mod folder: ").Append(modFolder).Append("  — enable it in MO2 to use it\n");
        sb.Append(WriteSentences.Masters(o.Masters));
        sb.Append("this is a trigger/placeholder plugin: it carries no records, so it changes nothing in game by itself — ")
          .Append("its only job is to make the basename '").Append(Path.GetFileNameWithoutExtension(file))
          .Append("' present in the load order (so a basename-bound SKSE config resolves, a FormID range is reserved, etc.).");
        return sb.ToString();
    }

    /// <summary>Confirmation for housecarl_esl_flag: the flag as re-read, the records it covers, and the cell note.</summary>
    static string RenderEslFlag(LightFlag.SetOutcome o)
    {
        if (!o.Success) return "error: " + o.Error;
        var file = Path.GetFileName(o.OutputPath);
        if (!o.Changed)
            return o.Light
                ? $"'{file}' is already light (ESL); nothing was written."
                : $"'{file}' is already a full plugin (not light); nothing was written.";
        var fit = o.Fit!;   // set on every success
        var high = LightFlag.Hex(fit.High);
        var sb = new StringBuilder();
        sb.Append(o.Light ? $"flagged {file} light (ESL)" : $"rebuilt {file} as a full plugin (light flag cleared)")
          .Append(" in its houseCARL folder (").Append(o.Bytes).Append(" bytes); no FormID moved: its ")
          .Append(fit.Own).Append(fit.Own == 1 ? " own record keeps its id" : " own records keep their ids")
          .Append(fit.Highest is { } h ? ", the highest at " + LightFlag.Hex(h) : "").Append(".\n");
        sb.Append("mod folder: ").Append(Path.GetFileName(Path.GetDirectoryName(o.OutputPath) ?? "")).Append('\n');
        sb.Append(WriteSentences.Masters(o.Masters));
        if (o.Light)
        {
            sb.Append($"it now takes no full load-order slot; a later into= write that would leave one of its own records outside "
                      + $"{LightFlag.Hex(fit.Low)}–{high} is refused with the way to rebuild it full (an in_place= write is not checked).");
            if (LightFlag.InteriorCellNote(fit) is { } cell) sb.Append("\nnote: ").Append(cell);
        }
        else sb.Append($"it now takes a full load-order slot, and writes into it can go past {high}.");
        return sb.ToString();
    }

    /// <summary>Confirmation for housecarl_create: each new record's ALLOCATED FormID, editorid and type, the patch
    /// path and its derived masters, and the fields applied.</summary>
    internal static string RenderCreate(WritePatchBuilder.CreateOutcome o, int maxChars = 0, bool fullDump = false)   // internal: housecarl_create renders the same outcome
    {
        if (o.NeedsAcknowledge) return o.Error! + Epoch(o);  // the in-place consent prompt is a required confirmation, not an error
        if (!o.Success) return "error: " + o.Error + Epoch(o);
        var file = Path.GetFileName(o.OutputPath);
        var modFolder = Path.GetFileName(Path.GetDirectoryName(o.OutputPath) ?? "");
        var sb = new StringBuilder();
        if (o.InPlace)
            // "created into X", not "X rewritten": every sibling in-place headline is verb-then-file.
            sb.Append("created into ").Append(file).Append(" IN PLACE (").Append(o.Bytes)
              .Append(" bytes — ").Append(WriteSentences.InPlaceRewritten).Append(")\n")
              .Append(WriteSentences.InPlaceModFolder(modFolder))
              .Append(WriteSentences.RoundTripChecked);
        else
            sb.Append(WriteSentences.NewOrExtendedArtifact(o.Extended, file, o.Bytes, modFolder));
        sb.Append(WriteSentences.Masters(o.Masters));
        // Said ABOVE the created rows and outside their budget; contract in docs/architecture/write-path.md.
        var notLanded = o.Created.Where(c => c.AbsentFromFile || c.ParentAbsentFromFile).ToList();
        if (notLanded.Count > 0)
        {
            sb.Append("! ").Append(notLanded.Count)
              .Append(notLanded.Count == 1 ? " created record did NOT land: " : " created records did NOT land: ")
              .Append(WriteSentences.CreateRecordAbsentFromWrittenFile(ReadBackCall(o, file))).Append(". ");
            // TWO lists, never one; contract in docs/architecture/write-path.md.
            var absentCreated = notLanded.Where(c => c.AbsentFromFile).Select(c => FormIdToken.Of(c.FormKey))
                                         .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var absentParents = notLanded.Where(c => c.ParentAbsentFromFile).Select(c => FormIdToken.Of(c.ParentKey!.Value))
                                         .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (absentCreated.Count > 0) sb.Append(WriteSentences.AbsentRecordList(absentCreated)).Append(' ');
            if (absentParents.Count > 0)
                sb.Append("Their parent record(s), which the file does not hold either: ")
                  .Append(WriteSentences.AbsentRecordList(absentParents));
            sb.Append('\n');
        }
        var replacedCount = o.Created.Count(c => c.ReplacedExisting);
        sb.Append("created ").Append(o.Created.Count).Append(o.Created.Count == 1 ? " record" : " records");
        if (replacedCount > 0)
            sb.Append(" (").Append(replacedCount).Append(replacedCount == 1 ? " REPLACED an existing record" : " REPLACED existing records")
              .Append(" — same FormID kept, prior contents discarded)");
        sb.Append(":\n");
        // Budgeted: the render's LARGEST block, and the json render budgets the same array.
        int createCap = Wire.Cap(maxChars);
        // Which version of a contested parent this artifact carries is hoisted out of the budget below, one line per
        // distinct host, selected on the FLAG, and bounded on Wire so the json render shares the bound.
        var contested = o.Created.Where(c => c.ParentContested && c.ParentHost is not null)
                         .Select(c => c.ParentHost!).Distinct(StringComparer.Ordinal).ToList();
        foreach (var host in contested.Take(Wire.ContestedHostsShown))
            sb.Append("  ! ").Append(host).Append('\n');
        if (contested.Count > Wire.ContestedHostsShown)
            sb.Append("  ! … and ").Append(contested.Count - Wire.ContestedHostsShown)
              .Append(" further contested parent(s) — each is named on its own record's `parent:` line below.\n");
        // Each subrecord Mutagen wrote at 0 bytes, said once per kind and outside the row budget.
        foreach (var empty in o.EmptySubrecordLines)
            sb.Append("  ! ").Append(empty).Append('\n');
        int listed = 0;
        for (int ci = 0; ci < o.Created.Count; ci++)
        {
            if (sb.Length >= createCap)
            {
                // The remedy points at a READ, never at re-issuing: a repeated CREATE allocates the records AGAIN.
                sb.Append("  ... [truncated: ").Append(ci).Append(" of ").Append(o.Created.Count)
                  .Append(" created record(s) listed at max_chars=").Append(createCap).Append("; ")
                  .Append(WriteSentences.CreateRowsCutRemedy(ReadBackCall(o, file), notLanded.Count > 0)).Append("]\n");
                break;
            }
            var c = o.Created[ci];
            listed++;
            sb.Append("  ").Append(c.RecordType).Append(' ').Append(FormIdToken.Of(c.FormKey)).Append("  ").Append(c.EditorId);
            // "this patch" belongs to the artifact lanes; in place the file is the caller's own plugin.
            if (c.ReplacedExisting) sb.Append("  [REPLACED: ").Append(o.InPlace ? file : "this patch")
                                      .Append(" already defined this editorid — re-created fresh at the same FormID; prior contents, including any " + ToolNames.Apply + " edits since, were discarded]");
            // The record's own verdict from the written file, beside its row, and a walk that never ran says so. The
            // PARENT arm is first, not an alternative: testing the child first would never name what went missing.
            if (c.ParentAbsentFromFile)
                sb.Append("  -> DID NOT LAND — its parent ").Append(FormIdToken.Of(c.ParentKey!.Value))
                  .Append(" is not in the written file, so this child is not in it either. ")
                  .Append(WriteSentences.CreateRecordAbsentFromWrittenFile(ReadBackCall(o, file)));
            else if (c.AbsentFromFile)
                sb.Append("  -> DID NOT LAND — ").Append(WriteSentences.CreateRecordAbsentFromWrittenFile(ReadBackCall(o, file)));
            else if (!c.VerifyAttempted)
                sb.Append("  -> not-checked [the re-opened file could not be walked]");
            sb.Append('\n');
            // WHOSE version of the parent a nested create copied in is not visible in the record afterwards.
            if (c.ParentHost is { } host) sb.Append("      parent: ").Append(host).Append('\n');
            // The SAME clause the edit lane's per-edit lines carry (#763), the READING only: the record row above
            // states the create lane's remedy in full.
            var opAbsent = WriteSentences.RecordAbsentReading
                         + ", so this field is not in it — the record line above says what to do";
            foreach (var op in c.Ops)
                sb.Append("      ").Append(op.Label).Append(EditLineValue(op, opAbsent)).Append(ApplyNote(op)).Append('\n');
        }
        // Both coverage checks read ONE asset build, so the folders it could not read are the RESPONSE's: named once
        // under the reports that hedge on them, out of room held back from both rather than spent after them.
        var roots = BatchRender.RootFailureLines(CreateRootFailures(o), Wire.Cap(maxChars), indent: "  ");
        AppendVoiceReport(sb, o.Voice, maxChars, roots.Length);
        AppendScriptBindingReport(sb, o.ScriptBinding, maxChars, roots.Length);
        sb.Append(roots);
        AppendCellShellReport(sb, o.CellShell, maxChars);
        // The same compact-by-default verify as the edit lane; the created records' set fields are listed above.
        if (o.ReadBack is { } rb)
        {
            if (fullDump) AppendFullReadback(sb, rb, maxChars, freshPatch: !o.Extended && !o.InPlace);
            else AppendCompactReadback(sb, Array.Empty<WritePatchBuilder.OpResult>(), rb, maxChars);
        }
        if (o.Warning is { } warn) sb.Append("warning: ").Append(warn).Append('\n');
        if (o.Note is { } note) sb.Append("note: ").Append(note).Append('\n');
        // Gated on rows having actually rendered, a small max_chars being able to drop every row, and on the SAME
        // count as the hoist above, so no arm contradicts it or points at a FormID this render never printed.
        sb.Append(listed > 0 && notLanded.Count == 0
            ? "the new FormID above is how you reference this record (SkyPatcher/SPID, or a follow-up edit). "
            : listed > 0
            ? $"{notLanded.Count} of the record(s) above did NOT land, so their FormIDs are NOT in the written file — do not reference them. Read the artifact back with {ReadBackCall(o, file)} to see which FormIDs exist. "
            : notLanded.Count > 0
            ? $"no records are listed above — the char budget cut the whole list. All {o.Created.Count} were attempted, and the {notLanded.Count} named above did NOT land. Read them back with {ReadBackCall(o, file)} to see which FormIDs exist. "
            : $"no records are listed above — the char budget cut the whole list, though all {o.Created.Count} WERE created. Read them back with {ReadBackCall(o, file)} to get their FormIDs. ");
        sb.Append(o.InPlace
            ? InPlaceAgainHint("To create more records in this plugin", file)
            : $"To add more to THIS patch, pass into=\"{file}\".");
        sb.Append(Epoch(o));
        return sb.ToString();
    }

    /// <summary>What a truncated REMOVE render tells the caller; contract in docs/architecture/write-path.md.</summary>
    internal const string RemovedRowsRemedy =                       // internal: the json render says the same thing
        "removal is all-or-nothing, so these rows are exactly the formids= you passed — nothing here is unrecoverable. "
      + "Do NOT re-issue to widen this: the records are gone, so a repeat is refused as 'not carried by' the file";

    /// <summary>What a truncated FORWARD render tells the caller to do, which depends on the LANE.</summary>
    internal static string ForwardAgainRemedy(WritePatchBuilder.ForwardOutcome o, string file)   // internal: the json render says the same thing
        => WriteAgainRemedy(o.DryRun, o.InPlace, o.Extended, file, "patch mod carrying the same overrides");

    /// <summary>The lane rule generalized; contract in docs/architecture/write-path.md.</summary>
    static string WriteAgainRemedy(bool dryRun, bool inPlace, bool extended, string file, string duplicateNoun)
        => dryRun || extended
            ? "raise max_chars to see the rest"
            : inPlace
                ? $"to see the rest, read the rows back with {ToolNames.Records} source=\"{file}\" formids=[the ids you passed] — re-issuing would re-serialize your ORIGINAL file a second time just to widen this render"
                : $"to see the rest, raise max_chars AND pass into=\"{file}\" — a bare re-issue on the default patch= lane writes a SECOND {duplicateNoun}";

    /// <summary>The <c>apply</c> lane's wording of <see cref="WriteAgainRemedy"/>.</summary>
    internal static string ApplyAgainRemedy(WritePatchBuilder.PatchOutcome o, string file)
        => WriteAgainRemedy(o.DryRun, o.InPlace, o.Extended, file, "patch mod carrying the same edits");

    /// <summary>The read-back call a truncated create render points the caller at — one that actually RESOLVES, which
    /// means <c>types=</c>, the select term that carries over a patch MO2 has not enabled.</summary>
    internal static string ReadBackCall(WritePatchBuilder.CreateOutcome o, string file)   // internal: the json render points at the SAME call
    {
        var types = o.Created.Select(c => c.RecordType).Where(t => !string.IsNullOrWhiteSpace(t))
                             .Distinct(StringComparer.OrdinalIgnoreCase)
                             .OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
        // Every distinct type, never a sampled head; the empty fallback is unreachable but a bare source= is refused.
        return types.Count > 0
            ? $"{ToolNames.Records} source=\"{file}\" types=[{string.Join(", ", types.Select(t => $"\"{t}\""))}]"
            : $"{ToolNames.Records} source=\"{file}\" types=[<the record types you created>]";
    }

    /// <summary>Render the voice-coverage report for a dialogue-line create, so a byte-valid line is never silently a
    /// silent one; it reports on-disk state, naming where audio goes, and never generates any.</summary>
    /// <param name="reserve">room this render leaves for what its caller writes under it — the named roots.</param>
    static void AppendVoiceReport(StringBuilder sb, VoiceReport? report, int maxChars, int reserve = 0)
    {
        if (report is null || report.IsEmpty) return;
        // Budget-bounded like the full read-back, stopping with an explicit notice rather than a silent cut. The tail
        // is composed BEFORE the rows and its room held back, and the loops BREAK rather than return, so a report the
        // cap cut still carries its hedge and the roots under it — the cut case is the one that needs them.
        int ceiling = Wire.Cap(maxChars);
        bool anyReadIncomplete = report.Lines.Any(l => l.ReadIncomplete);
        var tail = (anyReadIncomplete ? WriteSentences.ScanIncomplete("an \"absent\"") : "")
                 + (report.CheckError is null
                        ? ""
                        : WriteSentences.CheckCouldNotRun("voice", report.CheckError, "the records",
                                                          "verify voice files manually."));
        int cap = Math.Max(1, ceiling - reserve - tail.Length);
        int total = report.Lines.Count + report.Undetermined.Count, rendered = 0;
        bool cut = false;
        sb.Append("voice coverage — created dialogue lines (").Append(WriteSentences.Twins.VoiceStake)
          .Append("; the audio is yours to provide):\n");

        foreach (var l in report.Lines)
        {
            if (sb.Length >= cap) { cut = true; break; }
            var who = string.IsNullOrEmpty(l.TopicEditorId) ? FormIdToken.Of(l.Info) : $"{l.TopicEditorId} ({FormIdToken.Of(l.Info)})";
            if (l.FuzPresent)
            {
                sb.Append("  OK   ").Append(who).Append(" resp ").Append(l.ResponseNumber)
                  .Append("  — voice present (").Append(l.FuzWinner ?? "?").Append(')');
                if (l.FuzAmbiguous) sb.Append(" [more than one source provides it — contended]");
                if (!l.LipPresent) sb.Append("; no .lip (no lip-sync)");
                sb.Append('\n');
            }
            else
            {
                sb.Append("  [!] WILL BE SILENT  ").Append(who).Append(" resp ").Append(l.ResponseNumber)
                  .Append("  — no .fuz at ").Append(l.FuzPath)
                  .Append(l.FuzHidden is { } h ? "  (" + h.Sentence() + ")" : "  (place the audio here)");
                if (!l.LipPresent) sb.Append("; .lip also absent (").Append(l.LipPath).Append(')');
                sb.Append('\n');
            }
            rendered++;
        }
        foreach (var u in report.Undetermined)
        {
            if (cut || sb.Length >= cap) { cut = true; break; }
            var who = string.IsNullOrEmpty(u.TopicEditorId) ? FormIdToken.Of(u.Info) : $"{u.TopicEditorId} ({FormIdToken.Of(u.Info)})";
            sb.Append("  [?] ").Append(who).Append("  — ").Append(u.Reason).Append('\n');
            rendered++;
        }
        if (cut) AppendVoiceTrunc(sb, rendered, total, ceiling);
        sb.Append(tail);
    }

    /// <summary>The explicit voice-coverage truncation notice, closing on the
    /// <see cref="WriteSentences.Twins.ReportBlockCut"/> the result-script notice and the json render share.</summary>
    static void AppendVoiceTrunc(StringBuilder sb, int rendered, int total, int cap)
        => sb.Append("  ... [voice coverage truncated: rendered ").Append(rendered).Append(" of ").Append(total)
             .Append(" line(s) at max_chars=").Append(cap).Append("; ").Append(WriteSentences.Twins.ReportBlockCut).Append("]\n");

    /// <summary>Render the structural-shell report for a cell create: houseCARL authors no world content, so this lists
    /// per cell what the author must still provide in the Creation Kit.</summary>
    static void AppendCellShellReport(StringBuilder sb, CellShellReport? report, int maxChars)
    {
        if (report is null || report.IsEmpty) return;
        // Budgeted like its two siblings, the inner MustProvide loop included, one cell's work list being able to blow
        // the budget by itself.
        int cap = Wire.Cap(maxChars);
        int total = report.Cells.Count, rendered = 0;
        bool cut = false;
        sb.Append("cell shell — ").Append(WriteSentences.Twins.CellStake).Append(" (provide these in the Creation Kit):\n");
        foreach (var c in report.Cells)
        {
            if (sb.Length >= cap) { cut = true; break; }
            sb.Append("  ").Append(c.Interior ? "INTERIOR " : "EXTERIOR ").Append(c.EditorId).Append(" (").Append(FormIdToken.Of(c.Cell)).Append("):\n");
            foreach (var m in c.MustProvide)
            {
                if (sb.Length >= cap) { cut = true; break; }
                sb.Append("      - ").Append(m).Append('\n');
            }
            if (cut) break;
            rendered++;
        }
        // The notice, then the two notes, which stay OUTSIDE the budget as the removal render's accounting does.
        if (cut)
            sb.Append("  ... [cell shell truncated: rendered ").Append(rendered).Append(" of ").Append(total)
              .Append(" cell(s) at max_chars=").Append(cap).Append("; ").Append(WriteSentences.Twins.ReportBlockCut).Append("]\n");
        // The un-checked grid-occupancy seam, declared; only an EXTERIOR cell collides on a grid.
        if (report.Cells.Any(c => !c.Interior))
            sb.Append("  note: ").Append(WriteSentences.Twins.GridOccupancy).Append('\n');
        if (report.CheckError is not null)
            sb.Append(WriteSentences.CheckCouldNotRun("cell-shell", report.CheckError, "the cell(s)", "review world content manually."));
    }

    /// <summary>Render the result-script coverage report for a dialogue-line create, so a byte-valid script is never
    /// silently an inert one: "WILL NOT FIRE" with the missing path, "OK", or a NAMED reason.</summary>
    /// <param name="reserve">room this render leaves for what its caller writes under it — the named roots.</param>
    static void AppendScriptBindingReport(StringBuilder sb, ScriptBindingReport? report, int maxChars, int reserve = 0)
    {
        if (report is null || report.IsEmpty) return;
        // Its sibling's rule, for its sibling's reason: the tail is charged before the rows and the loop breaks, so a
        // cut report still says a folder went unread and which.
        int ceiling = Wire.Cap(maxChars);
        bool anyReadIncomplete = report.Findings.Any(f => f.ReadIncomplete);
        var tail = (anyReadIncomplete ? WriteSentences.ScanIncomplete("a \"missing .pex\"") : "")
                 + (report.CheckError is null
                        ? ""
                        : WriteSentences.CheckCouldNotRun("result-script", report.CheckError, "the records",
                                                          "verify the script binding manually."));
        int cap = Math.Max(1, ceiling - reserve - tail.Length);
        int total = report.Findings.Count, rendered = 0;
        bool cut = false;
        sb.Append("result-script coverage — created dialogue lines (").Append(WriteSentences.Twins.ScriptStake).Append("):\n");
        foreach (var f in report.Findings)
        {
            if (sb.Length >= cap) { cut = true; break; }
            var who = string.IsNullOrEmpty(f.TopicEditorId) ? FormIdToken.Of(f.Info) : $"{f.TopicEditorId} ({FormIdToken.Of(f.Info)})";
            switch (f.Status)
            {
                case ScriptBindingStatus.BoundAndCompiled:
                    sb.Append("  OK   ").Append(who).Append("  — ").Append(f.Detail).Append('\n');
                    break;
                case ScriptBindingStatus.ScriptNotCompiled:
                    sb.Append("  [!] WILL NOT FIRE  ").Append(who).Append("  — ").Append(f.Detail);
                    if (f.MissingPex.Count > 0) sb.Append("  (missing: ").Append(string.Join(", ", f.MissingPex)).Append(')');
                    sb.Append('\n');
                    break;
                case ScriptBindingStatus.BindingIncomplete:
                    sb.Append("  [!] WILL NOT FIRE  ").Append(who).Append("  — ").Append(f.Detail).Append('\n');
                    break;
                default: // Undetermined
                    sb.Append("  [?] ").Append(who).Append("  — ").Append(f.Detail).Append('\n');
                    break;
            }
            rendered++;
        }
        if (cut)
            sb.Append("  ... [result-script coverage truncated: rendered ").Append(rendered).Append(" of ").Append(total)
              .Append(" line(s) at max_chars=").Append(ceiling).Append("; ").Append(WriteSentences.Twins.ReportBlockCut).Append("]\n");
        sb.Append(tail);
    }

    /// <summary>The loose roots a create's coverage checks could not read, UNIONED: they scan different subtrees
    /// (<c>Sound\Voice</c> against <c>Scripts</c>) and each materialises the list at its own return off a dictionary
    /// that fills lazily, so the one that ran first carries the shorter one. Taking either alone would name the folder
    /// that hid a voice file and not the one that hid the .pex, which is the defect this work removes.</summary>
    internal static IReadOnlyList<string> CreateRootFailures(WritePatchBuilder.CreateOutcome o)
        => (o.Voice is { IsEmpty: false } v ? v.RootFailures : Array.Empty<string>())
           .Concat(o.ScriptBinding is { IsEmpty: false } s ? s.RootFailures : Array.Empty<string>())
           .Distinct(StringComparer.OrdinalIgnoreCase)
           .OrderBy(r => r, StringComparer.OrdinalIgnoreCase)
           .ToList();
}
