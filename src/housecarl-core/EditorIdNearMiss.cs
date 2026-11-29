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

    /// <summary>The scoped lane's winner bodies fetched per gather, so the first example ends the look early.</summary>
    const int ScopedChunk = 2_000;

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

    /// <summary>The scoped lane's sentence, or null when nothing was found within the budget: a scanned copy, from
    /// <paramref name="candidates"/> (the scan's own rows, every one of which failed), whose winner's EditorID passes
    /// <paramref name="passes"/>.</summary>
    public static string? ScopedSentence(LoadOrderResolver resolver, LoadOrderResolver.IndexView view,
                                         IEnumerable<(FormKey fk, string? editorId, string source)> candidates,
                                         Func<string?, bool> passes, CancellationToken ct = default)
    {
        int seen = 0;
        using var session = resolver.OpenSession();
        var chunk = new List<(FormKey fk, string? editorId, string source)>(ScopedChunk);
        // One chunk's winner bodies, judged in the scan's own order; the first pass is the example.
        string? Drain()
        {
            var bodies = WinnerBodies.For(view, session, chunk.Select(c => c.fk).ToList(), out _, ct);
            foreach (var (fk, eid, source) in chunk)
            {
                // A winner body that will not fetch skips this candidate, not the look.
                if (!bodies.TryGetValue(fk, out var winnerBody) || !passes(winnerBody.EditorID)) continue;
                var winner = view.ResolveWinner(fk)!.Value.WinnerPlugin;
                return $"near miss: '{eid ?? "<none>"}' → '{winnerBody.EditorID}' at {FormIdToken.Of(fk)} — where= judged {source}'s own copy, "
                     + $"and {winner} wins that record under the second name, so pass where_source=\"winner\" to match on the winner's names.";
            }
            chunk.Clear();
            return null;
        }
        foreach (var c in candidates)
        {
            ct.ThrowIfCancellationRequested();   // a client that aborted stops the look, as it stops the scan
            if (++seen > Budget) return null;
            // Only a copy some other plugin wins can carry a different name.
            if (view.ResolveWinner(c.fk) is not { } w || string.Equals(w.WinnerPlugin, c.source, StringComparison.OrdinalIgnoreCase)) continue;
            chunk.Add(c);
            if (chunk.Count == ScopedChunk && Drain() is { } hit) return hit;
        }
        return chunk.Count > 0 ? Drain() : null;
    }
}
