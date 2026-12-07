using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace HousecarlCore;

/// <summary>One record an NPC's face is drawn from, with its FaceGen pair by Mutagen's resolved link, or the reason
/// Mutagen names none (<see cref="Reason"/> set, both paths null); <see cref="Via"/> names the SkyPatcher line the
/// walk reached it through, null when it did not.</summary>
public sealed record FaceRoot(FormKey Root, string? Mesh, string? Tint, string? Reason, FaceGap Gap = FaceGap.None, string? Via = null);

/// <summary>A SkyPatcher line that sets an NPC's face from other NPCs at runtime (SkyPatcher writes the NPC's face
/// root): the donors, one for <c>copyVisualStyle</c>, a form list's NPCs for a random visual style, and the line in
/// words (empty when no one line is named). With <see cref="Why"/> set the line does not hop and the NPC keeps its own
/// face; Why says so.</summary>
public sealed record FaceLink(IReadOnlyList<FormKey> Donors, string Line, string? Why = null);

/// <summary>A face walk: the roots, the chain's errors, the line each root was reached through, the notes of lines
/// that reach an NPC on the walk without hopping, and whether a line hopped.</summary>
public sealed record FaceWalk(IReadOnlyList<INpcGetter> Roots, IReadOnlyList<string> Errors,
                              IReadOnlyDictionary<FormKey, string> Via, IReadOnlyList<string> Notes, bool Redirected);

/// <summary>Which gate input left a face root with no pair, for a lane that counts them.</summary>
public enum FaceGap { None, NoRace, RaceUnread, NoFaceGenHead, TraitsNoTemplate, UseTemplate, Other }

/// <summary>An NPC's one FaceGen answer (docs/facegen.md): the roots its face is drawn from, each with a pair or a
/// reason; the template chain's errors; and a <see cref="Reason"/> when the key names no NPC at all,
/// <see cref="Undefined"/> when nothing the lane reads defines it.</summary>
public sealed record NpcFaceAnswer(FormKey Npc, IReadOnlyList<FaceRoot> Roots, IReadOnlyList<string> Errors, string? Reason, bool Undefined = false,
                                   IReadOnlyList<string>? Notes = null, bool Redirected = false)
{
    /// <summary>An answer with no roots: the key names no NPC, or its record was not read.</summary>
    public static NpcFaceAnswer Fail(FormKey npc, string reason) => new(npc, Array.Empty<FaceRoot>(), Array.Empty<string>(), reason);

    /// <summary>The one sentence a formids=, npc= or place row says when an NPC has no FaceGen pair.</summary>
    public static string NoPair(string why) => "no FaceGen pair — " + why;

    /// <summary>The line a root's pair carries: the NPC it is drawn from by a SkyPatcher line, or the template root it
    /// is, one of N for several; the notes of lines that reach it without hopping; null for the NPC's own with none.</summary>
    public string? NoteFor(FaceRoot r)
    {
        var of = RootLabel(r) is { } label ? "the face of " + label : null;
        if (of is not null && Roots.Count > 1) of += $", one of {Roots.Count}";
        var parts = (of is null ? Array.Empty<string>() : new[] { of }).Concat(Notes ?? Array.Empty<string>()).ToList();
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    /// <summary>Every reason this answer has no pair for, one sentence each: the record's, a chain error's, a root's.</summary>
    public IEnumerable<string> Reasons()
    {
        if (Reason is not null) { yield return Reason; yield break; }
        foreach (var e in Errors) yield return e;
        foreach (var r in Roots)
            if (r.Reason is { } why) yield return RootLabel(r) is { } label ? $"{label}: {why}" : why;
    }

    /// <summary>Which root a row is, when not the NPC's own: the root a SkyPatcher line led the walk to (the chain's
    /// first line, whose donor may be a step before this root), or a template root.</summary>
    string? RootLabel(FaceRoot r)
        => r.Via is { } line ? $"{FormIdToken.Of(r.Root)}, through SkyPatcher line {line}"
         : r.Root == Npc ? null : $"template root {FormIdToken.Of(r.Root)}";
}

/// <summary>The one door every lane asks for an NPC's face (DECISIONS 2026-11-05 (19)): the pair is Mutagen's resolved
/// FaceGen link, asked on each face root as that root is. houseCARL adds only what Mutagen lacks: the face root walk
/// (<see cref="FaceRoots"/>: the Traits template and the SkyPatcher lines <c>link</c> names) and, where Mutagen names
/// nothing, the first gate input the record leaves unmet, stated once. Records come through the lane's own
/// <c>fetch</c>, and <c>unset</c> says where it looked for a key it finds nothing at; <c>link</c> is the host's
/// SkyPatcher layer, null when the lane has none; races are kept per door.</summary>
public sealed class NpcFace(Func<FormKey, IMajorRecordGetter?> fetch, string unset = NpcFace.Unset, Func<FormKey, FaceLink?>? link = null)
{
    /// <summary>The SkyPatcher line that sets this NPC's face, or null when none reaches it: a cheap gate before
    /// <see cref="Of"/>, whose answer is what a lane reads.</summary>
    public FaceLink? LinkOf(FormKey npc) => link?.Invoke(npc);

    public const string Unset = "no plugin in this order defines it";
    const string NoRace = "it names no race";
    public const string TraitsNoTemplate = "Traits flag with no Template: Mutagen names no face";
    public const string UseTemplateFlag = "ACBS flag 0x100 ('Use Template?'): Mutagen names no face for it";

    readonly Dictionary<FormKey, (IAssetLinkCache? Cache, IRaceGetter? Race, string? Why)> _races = new();

    /// <summary>The face of the record at <paramref name="key"/>, whose body the lane read (<paramref name="body"/>,
    /// null when nothing defines it).</summary>
    public NpcFaceAnswer Of(FormKey key, IMajorRecordGetter? body)
    {
        if (body is null) return NpcFaceAnswer.Fail(key, unset) with { Undefined = true };
        if (body is not INpcGetter npc)
            return NpcFaceAnswer.Fail(key, $"it is a {RecordNaming.StripOverlay(body.GetType().Name)}, not an NPC");
        var walk = FaceRoots(npc, fetch, link);
        return new(key, walk.Roots.Select(r => Pair(r) with { Via = walk.Via.GetValueOrDefault(r.FormKey) }).ToList(), walk.Errors, null,
                   Notes: walk.Notes, Redirected: walk.Redirected);
    }

    /// <summary>One root's pair by Mutagen's resolved link over a cache holding only its race, or the reason it has none.</summary>
    FaceRoot Pair(INpcGetter root)
    {
        if (root.Race.IsNull) return new(root.FormKey, null, null, NoRace, FaceGap.NoRace);
        if (!_races.TryGetValue(root.Race.FormKey, out var race)) _races[root.Race.FormKey] = race = RaceOf(root.Race.FormKey);
        if (race.Cache is null) return new(root.FormKey, null, null, race.Why, FaceGap.RaceUnread);
        // A race without FaceGenHead can only yield nothing, so the links are not enumerated for it.
        if (!race.Race!.Flags.HasFlag(Race.Flag.FaceGenHead)) { var (no, noGap) = Unmet(root, race.Race); return new(root.FormKey, null, null, no, noGap); }
        List<string> files;
        try
        {
            files = root.EnumerateAssetLinks(AssetLinkQuery.Resolved, race.Cache)
                        .Select(l => l.DataRelativePath.Path)
                        .Where(p => p.Contains(@"\facegendata\", StringComparison.OrdinalIgnoreCase))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) { return new(root.FormKey, null, null, $"its FaceGen link was not resolved: {ex.Message}", FaceGap.Other); }
        var mesh = files.FirstOrDefault(p => p.EndsWith(".nif", StringComparison.OrdinalIgnoreCase));
        var tint = files.FirstOrDefault(p => p.EndsWith(".dds", StringComparison.OrdinalIgnoreCase));
        if (mesh is not null && tint is not null) return new(root.FormKey, mesh, tint, null);
        var (why, gap) = Unmet(root, race.Race!);
        return new(root.FormKey, null, null, why, gap);
    }

    /// <summary>The first input of Mutagen's FaceGen gate the root leaves unmet, read off the record.</summary>
    static (string, FaceGap) Unmet(INpcGetter root, IRaceGetter race)
    {
        if (!race.Flags.HasFlag(Race.Flag.FaceGenHead))
            return ($"race {FormIdToken.Of(race.FormKey)} has no FaceGenHead flag: no FaceGen, as the CK bakes none", FaceGap.NoFaceGenHead);
        if (root.Configuration.TemplateFlags.HasFlag(NpcConfiguration.TemplateFlag.Traits)) return (TraitsNoTemplate, FaceGap.TraitsNoTemplate);
        if (root.Configuration.Flags.HasFlag(NpcConfiguration.Flag.UseTemplate)) return (UseTemplateFlag, FaceGap.UseTemplate);
        return ("Mutagen names no FaceGen pair for it", FaceGap.Other);
    }

    /// <summary>A race's link cache and record, or why there is none: not found, not read, or a record of another type.</summary>
    (IAssetLinkCache?, IRaceGetter?, string?) RaceOf(FormKey fk)
    {
        IMajorRecordGetter? got;
        try { got = fetch(fk); }
        catch (Exception ex) { return (null, null, $"its race {FormIdToken.Of(fk)} was not read: {ex.Message}"); }
        return got switch
        {
            IRaceGetter r => (RaceCache(r), r, null),
            null => (null, null, $"its race {FormIdToken.Of(fk)} was not read: {unset}"),
            _ => (null, null, $"its race link {FormIdToken.Of(fk)} names a {RecordNaming.StripOverlay(got.GetType().Name)}, not a race"),
        };
    }

    /// <summary>A cap on a Traits template chain, far past any real one, so a malformed order cannot spin.</summary>
    public const int TemplateChainCap = 64;

    /// <summary>The NPCs whose FaceGen an NPC's face is drawn from, the end of the engine's face root chain: the donors
    /// of a SkyPatcher line <paramref name="link"/> names for it (SkyPatcher writes the root after the template does,
    /// so the line hops first), else the first NPC down its Template chain with the Traits flag off, every member of a
    /// leveled-list template once each, through nested leveled lists; each hop continues from where it lands. A loop,
    /// a link that does not resolve, or a record <paramref name="fetch"/> throws on is an error naming the chain; the
    /// other members still count. A line whose donor's chain leads back is not followed, and said. A record walk,
    /// which Mutagen's asset links do not do.</summary>
    public static FaceWalk FaceRoots(INpcGetter npc, Func<FormKey, IMajorRecordGetter?> fetch, Func<FormKey, FaceLink?>? link = null)
    {
        var roots = new List<INpcGetter>();
        var errors = new List<string>();
        var via = new Dictionary<FormKey, string>();
        var notes = new List<string>();
        bool redirected = false;
        void Follow(FormKey next, List<string> chain, string? line)
        {
            var hops = chain.Append(FormIdToken.Of(next)).ToList();
            if (chain.Count >= TemplateChainCap || chain.Contains(FormIdToken.Of(next)))
            { errors.Add($"the Traits template chain loops: {string.Join(" → ", hops)}"); return; }
            IMajorRecordGetter? body;
            try { body = fetch(next); }
            catch (Exception ex) { errors.Add($"a record in the Traits template chain was not read: {string.Join(" → ", hops)} — {ex.Message}"); return; }
            if (body is INpcGetter t) { Walk(t, hops, line); return; }
            if (body is ILeveledNpcGetter)
            {
                foreach (var r in TemplateHops(body)) Follow(r, hops, line);
                return;
            }
            errors.Add($"the Traits template chain ends on a record that does not resolve to an NPC or a leveled list: {string.Join(" → ", hops)}");
        }
        void Walk(INpcGetter n, List<string> chain, string? line)
        {
            if (LineHop(n) is { } l)
            {
                redirected = true;
                foreach (var d in l.Donors) Follow(d, chain, line ?? l.Line);
                return;
            }
            if (TemplateHops(n).FirstOrDefault() is { IsNull: false } next) { Follow(next, chain, line); return; }
            if (roots.Any(r => r.FormKey == n.FormKey)) return;
            roots.Add(n);
            if (line is not null) via[n.FormKey] = line;
        }
        // The line that hops from n, or null with the reason noted when one reaches n and does not hop.
        FaceLink? LineHop(INpcGetter n)
        {
            if (link?.Invoke(n.FormKey) is not { } l) return null;
            if (l.Why is { } why) { notes.Add(l.Line.Length == 0 ? why : $"SkyPatcher line {l.Line}: {why}"); return null; }
            foreach (var d in l.Donors)
                if (Reaches(d, n.FormKey, fetch, link))
                {
                    notes.Add($"SkyPatcher line {l.Line} would draw this face from {FormIdToken.Of(d)}, whose face leads back to "
                            + $"{FormIdToken.Of(n.FormKey)}: SkyPatcher 8 skips such a line, and before 8 the game's face walk would not end; "
                            + "the face is read without the line");
                    return null;
                }
            return l;
        }
        Walk(npc, new List<string> { FormIdToken.Of(npc.FormKey) }, null);
        return new FaceWalk(roots, errors, via, notes.Distinct().ToList(), redirected);
    }

    /// <summary>Whether the face root chain from <paramref name="start"/> (lines that hop, then templates) reaches <paramref name="target"/>.</summary>
    static bool Reaches(FormKey start, FormKey target, Func<FormKey, IMajorRecordGetter?> fetch, Func<FormKey, FaceLink?> link)
    {
        var seen = new HashSet<FormKey>();
        var next = new Stack<FormKey>(new[] { start });
        while (next.Count > 0)
        {
            var k = next.Pop();
            if (k == target) return true;
            if (!seen.Add(k)) continue;
            IMajorRecordGetter? body;
            try { body = fetch(k); }
            catch (Exception) { continue; }
            var hops = body is INpcGetter && link(k) is { Why: null } l ? l.Donors : TemplateHops(body);
            foreach (var h in hops) next.Push(h);
        }
        return false;
    }

    /// <summary>Whether the NPC's face is a template root's: the Traits flag with a Template set.</summary>
    public static bool DrawsFromTemplate(INpcGetter n)
        => n.Configuration.TemplateFlags.HasFlag(NpcConfiguration.TemplateFlag.Traits) && !n.Template.IsNull;

    /// <summary>The next hop of a Traits template chain from <paramref name="body"/>: an NPC's Template when its Traits
    /// flag is set, every member of a leveled list; none for anything else.</summary>
    static IEnumerable<FormKey> TemplateHops(IMajorRecordGetter? body)
    {
        if (body is INpcGetter n)
        {
            if (DrawsFromTemplate(n)) yield return n.Template.FormKey;
        }
        else if (body is ILeveledNpcGetter lv)
            foreach (var e in lv.Entries ?? Array.Empty<ILeveledNpcEntryGetter>())
                if (e.Data?.Reference is { IsNull: false } r) yield return r.FormKey;
    }

    /// <summary>An asset-link cache holding only <paramref name="race"/>, which is all the FaceGen link resolves.</summary>
    public static IAssetLinkCache RaceCache(IRaceGetter race)
    {
        var mod = new SkyrimMod(race.FormKey.ModKey, SkyrimRelease.SkyrimSE);
        mod.Races.Add(race.DeepCopy());
        return mod.ToImmutableLinkCache().CreateImmutableAssetLinkCache();
    }

    /// <summary>Every record the door will ask for <paramref name="npcs"/>, read a round per hop: the door runs over what
    /// <paramref name="peek"/> knows, and every key it asks that is not known yet goes to <paramref name="read"/> as the
    /// next round, so the templates, donors and races are in hand before <see cref="Of"/> asks.</summary>
    public static void Prefetch(IEnumerable<INpcGetter> npcs, Func<FormKey, (bool Known, IMajorRecordGetter? Body)> peek,
                                Action<IReadOnlyCollection<FormKey>> read, Func<FormKey, FaceLink?>? link = null)
    {
        var pending = npcs.ToList();
        while (pending.Count > 0)
        {
            var round = new HashSet<FormKey>();
            var unread = new List<INpcGetter>();
            foreach (var npc in pending)
            {
                bool asked = false;
                if (!npc.Race.IsNull && !peek(npc.Race.FormKey).Known) round.Add(npc.Race.FormKey);
                FaceRoots(npc, k =>
                {
                    var (known, body) = peek(k);
                    if (!known) { round.Add(k); asked = true; return null; }
                    if (body is INpcGetter { Race.IsNull: false } n && !peek(n.Race.FormKey).Known) round.Add(n.Race.FormKey);
                    return body;
                }, link);
                if (asked) unread.Add(npc);
            }
            if (round.Count > 0) read(round);
            pending = unread;
        }
    }
}

/// <summary>Records read a round of keys at a time and kept by key: a key read as null stays null; one whose read threw
/// throws with that cause each time it is asked.</summary>
public sealed class RoundReads(Func<IReadOnlyCollection<FormKey>, Func<FormKey, IMajorRecordGetter?>> round)
{
    readonly Dictionary<FormKey, (IMajorRecordGetter? Body, Exception? Error)> _read = new();

    public void Read(IEnumerable<FormKey> keys)
    {
        var want = keys.Where(k => !_read.ContainsKey(k)).Distinct().ToList();
        if (want.Count == 0) return;
        Func<FormKey, IMajorRecordGetter?> got;
        try { got = round(want); }
        catch (Exception ex) { foreach (var k in want) _read[k] = (null, ex); return; }
        foreach (var k in want)
            try { _read[k] = (got(k), null); }
            catch (Exception ex) { _read[k] = (null, ex); }
    }

    public (bool Known, IMajorRecordGetter? Body) Peek(FormKey fk)
        => _read.TryGetValue(fk, out var r) ? (true, r.Body) : (false, null);

    /// <summary>One key's body, read as a round of one if no round has read it.</summary>
    public IMajorRecordGetter? Get(FormKey fk)
    {
        if (!_read.ContainsKey(fk)) Read(new[] { fk });
        var (body, error) = _read[fk];
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        return body;
    }

    /// <summary>The NPCs' face inputs (templates, donors, races) read in rounds, through <see cref="NpcFace.Prefetch"/>.</summary>
    public void FaceInputs(IEnumerable<INpcGetter> npcs, Func<FormKey, FaceLink?>? link = null) => NpcFace.Prefetch(npcs, Peek, Read, link);
}
