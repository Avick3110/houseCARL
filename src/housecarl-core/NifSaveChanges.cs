using System.Collections;
using System.Globalization;
using System.Reflection;
using NiflySharp;
using NiflySharp.Stream;

namespace HousecarlCore;

/// <summary>What NiflySharp's save changes in a mesh with no edit made: the unedited original saved and reloaded, each
/// block's bytes compared with the file's own, and the footer's root list with the file's. nif_set writes these changes
/// and names each one; a root list the save would not write back as read is refused (docs/architecture/nif.md).</summary>
static class NifSaveChanges
{
    /// <summary>The save every nif_set path uses: the library's own options that keep the file's block and child order
    /// and every block it holds, a root or a block nothing references included.</summary>
    internal static NifFileSaveOptions Options => new() { SortBlocks = false, RemoveUnreferencedBlocks = false };

    /// <summary>The original saved unedited with <see cref="Options"/>, or gate 1's normalization refusal.</summary>
    internal static (byte[]? Saved, string? Error) SaveUnedited(byte[] original) => SaveUnedited(original, out _, out _);

    /// <summary>As above, with the root list the library read, taken before its save can fill an empty one, and the block count.</summary>
    static (byte[]? Saved, string? Error) SaveUnedited(byte[] original, out int[] roots, out int blocks)
    {
        (roots, blocks) = ([], 0);
        try
        {
            var b = new NifFile();
            using var ms = new MemoryStream(original, writable: false);
            if (b.Load(ms) != 0) return (null, "verification could not re-parse the original mesh to normalize it — refusing to write.");
            (roots, blocks) = ([.. b.Header.RootBlockIds], b.Blocks.Count);
            using var outMs = new MemoryStream();
            if (b.Save(outMs, Options) != 0) return (null, "verification could not normalize the original mesh — refusing to write.");
            return (outMs.ToArray(), null);
        }
        catch (Exception ex) { return (null, $"verification threw while normalizing the original mesh ({ex.GetType().Name}) — refusing to write."); }
    }

    internal const string CannotCompare = "verification could not reload, re-save or slice a mesh into blocks to compare — refusing to write (nothing changed on disk).";

    /// <summary>The unedited save of <paramref name="original"/> and one line per change it makes, or a refusal.</summary>
    internal static (byte[]? Saved, IReadOnlyList<string> Changes, string? Error) Measure(byte[] original)
    {
        var (saved, err) = SaveUnedited(original, out var wasRoots, out int blockCount);
        if (saved is null) return (null, [], err);

        // A root naming no block is written back as read, but nothing can say what it roots.
        if (wasRoots.Any(r => r < 0 || r >= blockCount))
            return (null, [], RootRefusal($"this mesh's footer root list is [{string.Join(", ", wasRoots)}], which names a block the mesh does not have (it has {blockCount})",
                                          "houseCARL cannot check a save against a root it cannot find"));

        // The save wrote the file back byte for byte: nothing to name.
        if (saved.AsSpan().SequenceEqual(original)) return (saved, [], null);

        var (was, wasEnd) = LoadAt(original);
        var (now, nowEnd) = LoadAt(saved);
        if (was is null || now is null) return (null, [], CannotCompare);

        int[] nowRoots = [.. now.Header.RootBlockIds];
        if (RootsUnread(original, wasEnd, wasRoots) is { } unread)
            return (null, [], RootRefusal(unread, $"{Library} could not read that list and writes {RootsText(now, nowRoots)} in its place, so any save would change it"));
        if (!wasRoots.SequenceEqual(nowRoots))
            return (null, [], RootRefusal((wasRoots.Length == 0 ? "this mesh's footer lists no scene root" : $"this mesh's footer lists its scene root(s) as {RootsText(was, wasRoots)}")
                                          + (Unread(original, wasEnd, wasRoots) is > 0 and var more ? $", then holds {more} more byte(s)" : ""),
                                          $"{Library} writes that list as {RootsText(now, nowRoots)}, so any save would {RootsChange(was, wasRoots, now, nowRoots)}"));
        var (wasAt, nowAt) = (BlockStarts(was, wasEnd), BlockStarts(now, nowEnd));
        if (wasAt is null || nowAt is null) return (null, [], CannotCompare);

        var changes = new List<string>();
        try
        {
            for (int i = 0; i < was.Blocks.Count; i++)
            {
                var a = was.Blocks[i]; var b = now.Blocks[i];
                var (ba, bb) = (FileBlockBytes(original, wasAt, was, i), FileBlockBytes(saved, nowAt, now, i));
                if (StringValues(a).SequenceEqual(StringValues(b)) && ba.AsSpan().SequenceEqual(bb)) continue;
                var fields = FieldChanges(a, b);
                changes.Add($"block {i} {a.GetType().Name}{Whose(was, a)}: "
                          + (fields.Count > 0 ? string.Join("; ", fields) : $"bytes differ in a value the library's model does not show ({ba.Length} -> {bb.Length} bytes)"));
            }
        }
        catch { return (null, [], CannotCompare); }
        long wasUnread = Unread(original, wasEnd, wasRoots), nowUnread = Unread(saved, nowEnd, nowRoots);
        if (wasUnread != nowUnread)
            changes.Add($"the {wasUnread} byte(s) the file holds outside its blocks and root list are not written");
        return (saved, changes, null);
    }

    /// <summary>A loaded mesh and where its blocks end: the end of the header, as the library reads it, plus every
    /// block's stored size. The library reads the footer's root list from where its read of the blocks stopped.</summary>
    internal static (NifFile? Nif, long BlocksEnd) LoadAt(byte[] buf)
    {
        try
        {
            var n = new NifFile();
            using (var ms = new MemoryStream(buf, writable: false))
                if (n.Load(ms) != 0) return (null, 0);
            using var hs = new MemoryStream(buf, writable: false);
            new NiHeader().Read(new NiStreamReader(hs, n));
            long end = hs.Position;
            for (int i = 0; i < n.Header.BlockCount; i++)
            {
                int size = n.Header.GetBlockSize(i);
                if (size < 0) return (null, 0);
                end += size;
            }
            return end <= buf.LongLength ? (n, end) : (null, 0);
        }
        catch { return (null, 0); }
    }

    /// <summary>The bytes past the blocks other than the root list.</summary>
    static long Unread(byte[] buf, long blocksEnd, int[] roots) => buf.LongLength - blocksEnd - (4 + 4L * roots.Length);

    const string Library = "NiflySharp, the library houseCARL saves meshes with,";

    static string RootRefusal(string what, string why)
        => $"{what}; {why}. Refusing, nothing written. Edit this mesh in a NIF editor that keeps its root list.";

    /// <summary>What the root list where the blocks end holds, when the library's list is not that list; null when it is.</summary>
    static string? RootsUnread(byte[] buf, long at, int[] roots)
    {
        if (at + 4 > buf.LongLength) return "this mesh ends before its footer's root list";
        int n = BitConverter.ToInt32(buf, (int)at);
        if (n < 0 || n > NifConstants.BlockIndexLimit) return $"this mesh's footer gives {n} roots";
        if (at + 4 + 4L * n > buf.LongLength) return $"this mesh's footer gives {n} root(s) but the file ends before them";
        var file = Enumerable.Range(0, n).Select(r => BitConverter.ToInt32(buf, (int)(at + 4 + 4L * r))).ToArray();
        return file.SequenceEqual(roots) ? null
             : $"this mesh's footer root list, where its blocks end, is [{string.Join(", ", file)}], which NiflySharp read as [{string.Join(", ", roots)}]";
    }

    /// <summary>The roots a save drops from the file's list and the ones it adds.</summary>
    static string RootsChange(NifFile was, int[] wasRoots, NifFile now, int[] nowRoots)
    {
        var (dropped, added) = (wasRoots.Except(nowRoots).ToArray(), nowRoots.Except(wasRoots).ToArray());
        var parts = new List<string>();
        if (dropped.Length > 0) parts.Add($"drop {RootsText(was, dropped)} from it");
        if (added.Length > 0) parts.Add($"add {RootsText(now, added)}");
        return parts.Count > 0 ? string.Join(" and ", parts) : "change it";
    }

    static string RootsText(NifFile nif, int[] roots)
        => (roots.Length == 1 ? "block " : "blocks ") + string.Join(", ", roots.Select(r => r + " " + nif.Blocks[r].GetType().Name + NameOf(nif.Blocks[r])));

    static string NameOf(INiObject block)
        => block is NiflySharp.Blocks.NiObjectNET { Name.String: { Length: > 0 } n } ? $" '{n}'" : "";

    /// <summary>The block's own name, else the nearest named block whose refs reach it, by the library's parent walk.</summary>
    static string Whose(NifFile nif, INiObject block)
    {
        if (NameOf(block) is { Length: > 0 } own) return own;
        var cur = nif.GetParentBlock(block);
        for (int k = 0; k < nif.Blocks.Count && cur is not null; k++, cur = nif.GetParentBlock(cur))
            if (NameOf(cur) is { Length: > 0 } n) return $" (of{n})";
        return "";
    }

    static string[] StringValues(INiObject block)
        => NifService.BlockStringRefs(block).Select(r => r.String ?? "").ToArray();

    /// <summary>Where each block starts in the file: the header's block sizes counted back from where the blocks end.</summary>
    static long[]? BlockStarts(NifFile nif, long blocksEnd)
    {
        var starts = new long[nif.Blocks.Count];
        long at = blocksEnd;
        for (int i = starts.Length - 1; i >= 0; i--) starts[i] = at -= nif.Header.GetBlockSize(i);
        return at < 0 ? null : starts;
    }

    /// <summary>Block <paramref name="i"/> as the file holds it, each string ref's table index zeroed so a renumbered
    /// table reads as no change. The refs sit where the library's writer puts two different indices differently.</summary>
    static byte[] FileBlockBytes(byte[] buf, long[] starts, NifFile nif, int i)
    {
        var raw = buf.AsSpan((int)starts[i], (int)nif.Header.GetBlockSize(i)).ToArray();
        if (!NifService.BlockStringRefs(nif.Blocks[i]).Any()) return raw;
        var (zero, ones) = (BlockBytes(nif, i, 0), BlockBytes(nif, i, -1));
        if (zero.Length == raw.Length)
            for (int k = 0; k < raw.Length; k++) if (zero[k] != ones[k]) raw[k] = 0;
        return raw;
    }

    /// <summary>One block written by the library's own per-block writer, each string ref's table index set to
    /// <paramref name="index"/>; the indices are put back after.</summary>
    static byte[] BlockBytes(NifFile nif, int i, int index)
    {
        var refs = nif.Blocks[i].StringRefs?.Where(r => r is not null).ToList() ?? [];
        var kept = refs.Select(r => r.Index).ToList();
        try
        {
            foreach (var r in refs) r.Index = index;
            using var ms = new MemoryStream();
            var w = new NiStreamWriter(ms, nif);
            ((INiStreamable)nif.Blocks[i]).Sync(new NiStreamReversible(w));
            w.Writer.Flush();
            return ms.ToArray();
        }
        finally { for (int k = 0; k < refs.Count; k++) refs[k].Index = kept[k]; }
    }

    // ---- the field compare, by reflection over the library's block model ----

    /// <summary>How deep the compare follows nested values; reflection cannot rule out a model type that holds itself.</summary>
    const int MaxDepth = 6;

    /// <summary>Each stored value that differs between two blocks of one type, as "Field before -> after"; empty when
    /// every value the model shows compares equal or the compare throws.</summary>
    internal static List<string> FieldChanges(object a, object b)
    {
        var lines = new List<string>();
        try { Diff(a, b, "", lines, 0); } catch { lines.Clear(); }
        return lines;
    }

    static bool IsLeaf(Type t) => t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal);

    static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, (string Name, Func<object, object?> Get)[]> MemberCache = new();

    /// <summary>A type's stored values: its public fields and its public properties that have a setter, public or not
    /// (a shape's <c>VertexDesc</c> has a private one). A get-only property is derived and is not read.</summary>
    static (string Name, Func<object, object?> Get)[] Members(Type t) => MemberCache.GetOrAdd(t, static t =>
        t.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => (f.Name, Read(f.GetValue)))
         .Concat(t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
             .Where(p => p.GetMethod is { IsPublic: true } && HasSetter(p) && p.GetIndexParameters().Length == 0)
             .Select(p => (p.Name, Read(p.GetValue))))
         .ToArray());

    /// <summary>Whether a property has a setter; a base class's private setter shows only on its declaring type.</summary>
    static bool HasSetter(PropertyInfo p)
        => p.SetMethod is not null || p.DeclaringType!.GetProperty(p.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                                                                   null, p.PropertyType, Type.EmptyTypes, null)?.SetMethod is not null;

    /// <summary>A value that threw when read; it compares equal to itself, so the block's other values are still named.</summary>
    static readonly object Unreadable = new();

    static Func<object, object?> Read(Func<object, object?> get) => o =>
    {
        try { return get(o); }
        catch { return Unreadable; }
    };

    static bool Same(object? a, object? b, int depth)
    {
        if (a is null || b is null) return a is null && b is null;
        var t = a.GetType();
        if (t != b.GetType()) return false;
        if (IsLeaf(t)) return a.Equals(b);
        switch (a)
        {
            case NiStringRef sa: return sa.String == ((NiStringRef)b).String;
            case NiRef ra: return ra.Index == ((NiRef)b).Index;
            case NiRefArray xa: return Indices(xa).SequenceEqual(Indices((NiRefArray)b));
            case IEnumerable ea:
            {
                var la = ea.Cast<object?>().ToList(); var lb = ((IEnumerable)b).Cast<object?>().ToList();
                return la.Count == lb.Count && Enumerable.Range(0, la.Count).All(k => Same(la[k], lb[k], depth + 1));
            }
        }
        var members = Members(t);
        // No stored value to read, or too deep: a struct's own equality where it has one; a class, or a struct with
        // none, cannot be compared and counts as the same, which leaves the block its size line.
        if (members.Length == 0 || depth > MaxDepth) return !t.IsValueType || ValueEquals(a, b);
        return members.All(m => Same(m.Get(a), m.Get(b), depth + 1));
    }

    /// <summary>A struct's built-in equality; an inline array has none and counts as the same.</summary>
    static bool ValueEquals(object a, object b)
    {
        try { return a.Equals(b); }
        catch (NotSupportedException) { return true; }
    }

    static IEnumerable<int> Indices(NiRefArray x) => x.References?.Select(r => r.Index) ?? [];

    static void Diff(object? a, object? b, string path, List<string> lines, int depth)
    {
        if (Same(a, b, depth)) return;
        string at = path.Length == 0 ? "" : path + " ";
        var members = a is null || b is null || a.GetType() != b.GetType() || IsLeaf(a.GetType()) || a is NiStringRef or NiRef
            ? null : Members(a.GetType());
        if (members is null || (members.Length == 0 && a is not IEnumerable))
        {
            lines.Add(a?.GetType() is { IsEnum: true } et && b is not null && BitEnum(et) ? at + FlagsDelta(et, a, b) : $"{at}{Show(a)} -> {Show(b)}");
            return;
        }
        switch (a)
        {
            case NiRefArray xa:
                lines.Add($"{at}[{string.Join(", ", Indices(xa))}] -> [{string.Join(", ", Indices((NiRefArray)b!))}]");
                return;
            case IEnumerable ea:
            {
                var la = ea.Cast<object?>().ToList(); var lb = ((IEnumerable)b!).Cast<object?>().ToList();
                int differ = Enumerable.Range(0, Math.Max(la.Count, lb.Count)).Count(k => k >= la.Count || k >= lb.Count || !Same(la[k], lb[k], depth + 1));
                lines.Add($"{at}{la.Count} -> {lb.Count} items, {differ} differ");
                return;
            }
        }
        foreach (var (name, get) in members)
            Diff(get(a!), get(b!), path.Length == 0 ? name : path + "." + name, lines, depth + 1);
    }

    static string Show(object? v) => v switch
    {
        null => "none",
        _ when ReferenceEquals(v, Unreadable) => "(unreadable)",
        NiStringRef s => $"'{s.String}'",
        NiRef r => $"ref {r.Index}",
        IFormattable x => x.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };

    /// <summary>An enum whose every named value is one bit, read as a set of flags whatever its attribute says.</summary>
    static bool BitEnum(Type t)
        => Enum.GetValues(t).Cast<object>().Select(v => Convert.ToUInt64(v, CultureInfo.InvariantCulture))
               .All(v => v == 0 || (v & (v - 1)) == 0);

    /// <summary>The flags one value adds and drops against another: +Name for an added bit, -Name for a dropped one.</summary>
    static string FlagsDelta(Type t, object a, object b)
    {
        ulong va = Convert.ToUInt64(a, CultureInfo.InvariantCulture), vb = Convert.ToUInt64(b, CultureInfo.InvariantCulture);
        IEnumerable<string> Bits(ulong mask, char sign)
            => Enumerable.Range(0, 64).Select(k => 1UL << k).Where(bit => (mask & bit) != 0)
                         .Select(bit => sign + (Enum.GetName(t, Enum.ToObject(t, bit)) ?? $"0x{bit:X}"));
        return string.Join(" ", Bits(vb & ~va, '+').Concat(Bits(va & ~vb, '-')));
    }
}
