using System.Collections;
using System.Reflection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace HousecarlCore;

/// <summary>Copy records into a mod under new keys and repoint their links; copy's closure builds on it.</summary>
public static class RemapEngine
{
    /// <summary>The result of building a renumbered mod: records copied and renumbered, or a named refusal.</summary>
    public sealed record RenumberResult(bool Success, string? Error, int RecordsCopied, int RecordsRenumbered)
    {
        public static RenumberResult Fail(string error) => new(false, error, 0, 0);
    }

    /// <summary>Copy <paramref name="sources"/> into the (typically fresh) mod <paramref name="target"/> under their new
    /// keys — a source not in <paramref name="dict"/> at its OWN key — then <c>RemapLinks</c>; flat groups only.</summary>
    public static RenumberResult RenumberRecordsInto(
        SkyrimMod target, IEnumerable<IMajorRecordGetter> sources, IReadOnlyDictionary<FormKey, FormKey> dict,
        Func<FormKey, bool> isFaction)
    {
        int copied = 0, renumbered = 0;
        foreach (var rec in sources)
        {
            bool isRenumber = dict.TryGetValue(rec.FormKey, out var newKey);
            if (!isRenumber) newKey = rec.FormKey;                        // unmapped (e.g. an override) — copy at its own key

            IMajorRecord dup;
            try { dup = rec.Duplicate(newKey); }
            catch (Exception ex)
            {
                return RenumberResult.Fail(
                    $"could not duplicate {RecordNaming.StripOverlay(rec.GetType().Name)} {FormIdToken.Of(rec.FormKey)} under {newKey} " +
                    $"({WriteEngine.Describe(ex)}) — the renumber is abandoned with nothing shippable (Q3).");
            }

            if (!TryAddToFlatGroup(target, dup))
                return RenumberResult.Fail(
                    $"{RecordNaming.StripOverlay(rec.GetType().Name)} {FormIdToken.Of(rec.FormKey)} lives only in a NESTED group (Cell / placed " +
                    "ref / INFO / navmesh / landscape), which has no flat top-level group to place the duplicate into. The nested " +
                    "duplicate-into placement is a later wave — refusing rather than silently dropping the record (Q3).");

            copied++;
            if (isRenumber) renumbered++;
        }

        // Repoint every internal reference, flat AND nested; the nested limit above is about PLACING, not repointing.
        OwnerRanks.Settle(target, isFaction);   // while each owner still names its real plugin
        target.RemapLinks(dict);
        return new RenumberResult(true, null, copied, renumbered);
    }

    /// <summary>Place a record into the target's matching flat top-level group; false when no flat group fits.</summary>
    internal static bool TryAddToFlatGroup(SkyrimMod target, IMajorRecord dup)
    {
        foreach (var (prop, tMajor, _) in WriteEngine.EnumerateFlatGroups(target.GetType()))
        {
            if (!tMajor.IsInstanceOfType(dup)) continue;
            var group = prop.GetValue(target)
                ?? throw new InvalidOperationException($"flat group '{prop.Name}' was null on the target mod (engine inconsistency, Q3).");
            var add = group.GetType().GetMethod("Add", new[] { tMajor })
                      ?? group.GetType().GetMethods()
                          .FirstOrDefault(m => m.Name == "Add" && m.GetParameters().Length == 1
                                               && m.GetParameters()[0].ParameterType.IsInstanceOfType(dup));
            if (add is null)
                throw new InvalidOperationException(
                    $"flat group '{prop.Name}' ({group.GetType().Name}) exposes no Add accepting {dup.GetType().Name} (Q3).");
            add.Invoke(group, new object[] { dup });
            return true;
        }
        return false;
    }
}
