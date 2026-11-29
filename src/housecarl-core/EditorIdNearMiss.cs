using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;

namespace HousecarlCore;

/// <summary>The near-miss hint for a scan whose where= is nothing but EditorID terms and matched nothing: a record
/// whose copies carry different names is invisible to a name only the copy the scan did not judge carries. Gate and
/// walk contracts in docs/architecture/check-scripts-and-dialogue-families.md.</summary>
public static class EditorIdNearMiss
{
    /// <summary>The record copies the look will read a header off before giving up — the backstop for an unusually
    /// broad type set, not the normal stop.</summary>
    public const int Budget = 400_000;

    /// <summary>The winner lane's sentence, or null when nothing was found within the budget: a losing copy whose
    /// EditorID passes <paramref name="passes"/> under a winner whose does not. <paramref name="getterTypes"/> is the
    /// scan's own type scope, so the look reads exactly the records the scan read.</summary>
    public static string? Sentence(LoadOrderResolver resolver, LoadOrderResolver.IndexView view,
                                   IReadOnlyList<Type>? getterTypes, Func<string?, bool> passes, CancellationToken ct = default)
    {
        int seen = 0;
        using var session = resolver.OpenSession();
        // In load order, so the base game's own copy — the likeliest carrier of a renamed record's original name —
        // ends the walk early.
        foreach (var plugin in view.ScannablePluginNames)
        {
            var one = new[] { plugin };
            try
            {
                foreach (var (fk, depth, body, source) in view.RecordsIn(one, getterTypes))
                {
                    ct.ThrowIfCancellationRequested();   // a client that aborted stops the walk, as it stops the scan
                    if (++seen > Budget) return null;
                    if (depth <= 1) continue;                      // only one plugin provides it, so its copy IS the winner the scan already read
                    if (!passes(body.EditorID)) continue;
                    if (view.ResolveWinner(fk) is not { } w) continue;
                    if (string.Equals(w.WinnerPlugin, source, StringComparison.OrdinalIgnoreCase)) continue;   // this IS the winner — the scan saw this name and judged it
                    // A winner body that will not fetch skips this candidate, not the walk.
                    var winnerBody = BodyGather.Winners(view, session, new[] { fk })(fk);
                    if (winnerBody is null) continue;
                    var winnerEid = winnerBody.EditorID;
                    if (winnerEid is null)
                        return $"near miss: {source} carries '{body.EditorID}' at {FormIdToken.Of(fk)}, but {w.WinnerPlugin} wins that record and gives it NO EditorID, "
                             + $"so no editorid= value reaches it — ask by FormID, or scope the scan with plugins=[\"{source}\"].";
                    if (passes(winnerEid)) continue;                    // the winner's own name passes too — not the rename this is for
                    return $"near miss: {source} carries '{body.EditorID}' at {FormIdToken.Of(fk)}, but {w.WinnerPlugin} wins that record and names it "
                         + $"'{winnerEid}' — editorid= is matched against the winner, so ask for that name, or scope the scan with plugins=[\"{source}\"].";
                }
            }
            // Out of memory is the machine's fault, not this plugin's: it leaves by the same door the body gather does.
            catch (OutOfMemoryException) { throw; }
            // A cancelled call is the caller's answer, not a fault to absorb.
            catch (OperationCanceledException) { throw; }
            // Any other fault on one plugin is skipped; the rest of the order still answers.
            catch (Exception) { continue; }
        }
        return null;
    }

    /// <summary>The scoped lane's sentence, or null when none of <paramref name="missed"/> fits: the scan's own failed
    /// rows that another plugin wins, in scan order; the first whose winner's EditorID passes <paramref name="passes"/>
    /// is the example.</summary>
    public static string? ScopedSentence(LoadOrderResolver resolver, LoadOrderResolver.IndexView view,
                                         IReadOnlyList<(FormKey fk, string? editorId, string source, string winner)> missed,
                                         Func<string?, bool> passes, CancellationToken ct = default)
    {
        using var session = resolver.OpenSession();
        // The first candidate alone, so a rename it carries answers with no other winner body read.
        var (at, winnerEid) = FirstPassing(view, session, missed, 0, Math.Min(1, missed.Count), passes, ct);
        if (at < 0) (at, winnerEid) = FirstPassing(view, session, missed, 1, missed.Count, passes, ct);
        if (at < 0) return null;
        var (fk, eid, source, winner) = missed[at];
        return $"near miss: {(eid is null ? "NO EditorID" : $"'{eid}'")} → '{winnerEid}' at {FormIdToken.Of(fk)} — where= judged {source}'s own copy, "
             + $"and {winner} wins that record under the second name, so pass where_source=\"winner\" to match on the winner's names.";
    }

    /// <summary>The lowest index in [<paramref name="from"/>, <paramref name="to"/>) whose winner's EditorID passes,
    /// with that name, or -1: each winner (plugin, group) walked once and held only while it is tested.</summary>
    static (int at, string? winnerEid) FirstPassing(LoadOrderResolver.IndexView view, LoadOrderResolver.OverlaySession session,
                                                    IReadOnlyList<(FormKey fk, string? editorId, string source, string winner)> missed,
                                                    int from, int to, Func<string?, bool> passes, CancellationToken ct)
    {
        var index = new Dictionary<FormKey, int>(Math.Max(0, to - from));
        for (int i = from; i < to; i++) index.TryAdd(missed[i].fk, i);
        int best = -1;
        string? name = null;
        // A winner body that will not fetch skips this candidate, not the look.
        OrderedGather.ForEachGroup(view, session, index.Select(e => (missed[e.Value].winner, e.Key)), (_, bodies, _) =>
        {
            foreach (var (fk, body) in bodies)
            {
                int i = index[fk];
                if ((best < 0 || i < best) && passes(body.EditorID)) { best = i; name = body.EditorID; }
            }
        }, new Dictionary<string, PluginUnreadableException>(StringComparer.OrdinalIgnoreCase), ct);
        return (best, name);
    }
}
