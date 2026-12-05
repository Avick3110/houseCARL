namespace HousecarlCore;

/// <summary>What a write found at its path, from the swap it made: nothing, the same bytes, or another file it replaced.</summary>
public enum PriorFile { None, SameBytes, Replaced }

/// <summary>Atomic file commit — the <c>File.Replace</c> swap houseCARL's plugin, asset, archive, config and <c>to_file=</c> writes end in (not <c>meta.ini</c> stamps or the auto-spill); contract in docs/architecture/output-and-artifacts.md.</summary>
public static class AtomicFile
{
    /// <summary>Atomically write <paramref name="bytes"/> to <paramref name="finalPath"/> via a sibling temp and say what was there; throws on any failure, leaving the prior file byte-intact.</summary>
    public static PriorFile WriteAllBytes(string finalPath, byte[] bytes)
    {
        var staged = finalPath + ".houseCARL-tmp";                 // sibling of the target ⇒ same volume ⇒ Commit's invariant holds
        try { if (File.Exists(staged)) File.Delete(staged); } catch { /* a stuck temp surfaces on the write below */ }
        try
        {
            File.WriteAllBytes(staged, bytes);
            bool same = HoldsBytes(finalPath, bytes);
            var prior = Commit(staged, finalPath);
            return prior == PriorFile.Replaced && same ? PriorFile.SameBytes : prior;
        }
        catch
        {
            try { if (File.Exists(staged)) File.Delete(staged); } catch { /* best-effort: never mask the real failure */ }
            throw;
        }
    }

    /// <summary><see cref="Commit"/>, narrowing <c>Replaced</c> to <c>SameBytes</c> when the old file held the staged bytes, compared before the commit.</summary>
    public static PriorFile CommitStaged(string stagedPath, string finalPath)
    {
        bool held = HoldsFileBytes(finalPath, stagedPath);
        var prior = Commit(stagedPath, finalPath);
        return prior == PriorFile.Replaced && held ? PriorFile.SameBytes : prior;
    }

    /// <summary>Commit a fully-written <paramref name="stagedPath"/> onto <paramref name="finalPath"/>, which must be on the same volume, and say whether a file was there; throws rather than degrading.</summary>
    public static PriorFile Commit(string stagedPath, string finalPath)
    {
        var swap = Swaps.GetOrAdd(MidCallChange.Key(finalPath), _ => new SwapState());
        swap.Enter();
        try
        {
            BeforeSwap.Value?.Invoke(finalPath);
            return Swap(stagedPath, finalPath);
        }
        // A sharing violation on the target or the staged copy, whose holder the swap cannot name.
        catch (IOException ex) when (HeldOpen(ex)) { throw new TargetHeldOpenException(finalPath, ex); }
        finally { swap.Leave(); }
    }

    /// <summary>Test seam: runs with the target path inside each commit, after its swap mark is set and before the swap.</summary>
    internal static readonly AsyncLocal<Action<string>?> BeforeSwap = new();

    /// <summary>Test seam: runs as each commit ends, between its two swap-count steps.</summary>
    internal static readonly AsyncLocal<Action?> Leaving = new();

    /// <summary>Per target path, the commits of it this process has under way; a read open that fails with this moved met one (#1539).
    /// An entry is never removed: removing it when idle would race a read holding its mark.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SwapState> Swaps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many commits of one path are under way, and a count bumped as each starts and ends.</summary>
    sealed class SwapState
    {
        int _active;
        long _moves;
        public void Enter() { Interlocked.Increment(ref _active); Interlocked.Increment(ref _moves); }
        /// <summary>Bump the count before lowering the active number, so a read that sees no commit active sees the count moved.</summary>
        public void Leave() { Interlocked.Increment(ref _moves); Leaving.Value?.Invoke(); Interlocked.Decrement(ref _active); }
        public long Moves => Interlocked.Read(ref _moves);
        public bool Active => Volatile.Read(ref _active) > 0;
    }

    /// <summary>The swap mark of <paramref name="path"/>, taken before a read opens it; 0 for a path never committed in this process.</summary>
    internal static long SwapMark(string path) => Swaps.TryGetValue(MidCallChange.Key(path), out var s) ? s.Moves : 0;

    /// <summary>Whether a commit of <paramref name="path"/> is under way, or one started or ended, since <paramref name="mark"/> was taken.</summary>
    internal static bool SwappedSince(string path, long mark)
        => Swaps.TryGetValue(MidCallChange.Key(path), out var s) && (s.Active || s.Moves != mark);

    /// <summary>Whether <paramref name="ex"/> is the Win32 sharing or lock violation another handle on the file causes.</summary>
    internal static bool HeldOpen(IOException ex)
        => ex is not (FileNotFoundException or DirectoryNotFoundException) && (ex.HResult & 0xFFFF) is 32 or 33;

    static PriorFile Swap(string stagedPath, string finalPath)
    {
        try
        {
            File.Replace(stagedPath, finalPath, destinationBackupFileName: null);
            return PriorFile.Replaced;
        }
        // FileNotFoundException ONLY: every other failure must stay loud — see the note.
        catch (FileNotFoundException)
        {
            // File.Replace cannot create, so the fresh-file case is served by a rename; a missing source still throws.
            File.Move(stagedPath, finalPath, overwrite: true);
            return PriorFile.None;
        }
    }

    /// <summary>Whether the file at <paramref name="path"/> holds exactly <paramref name="bytes"/>, read in chunks that stop at the first difference; a file that cannot be read is not the same.</summary>
    public static bool HoldsBytes(string path, byte[] bytes)
    {
        try
        {
            // Outside the door: a probe failing inside another call's commit is not a change under this call.
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.SequentialScan);
            using var expected = new MemoryStream(bytes, writable: false);
            return SameContent(fs, expected);
        }
        catch { return false; }
    }

    /// <summary>Whether the file at <paramref name="path"/> holds exactly the bytes of the file at <paramref name="stagedPath"/>; a file that cannot be read is not the same.</summary>
    internal static bool HoldsFileBytes(string path, string stagedPath)
    {
        try
        {
            // Outside the door, as HoldsBytes.
            using var old = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.SequentialScan);
            using var staged = new FileStream(stagedPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.SequentialScan);
            return SameContent(old, staged);
        }
        catch { return false; }
    }

    /// <summary>Whether two streams hold the same bytes, read in chunks that stop at the first difference.</summary>
    static bool SameContent(Stream actual, Stream expected)
    {
        if (actual.Length != expected.Length) return false;
        var a = new byte[Math.Min(expected.Length, 1 << 17)];
        var b = new byte[a.Length];
        while (true)
        {
            int n = expected.ReadAtLeast(b, b.Length, throwOnEndOfStream: false);
            if (n == 0) return true;
            if (actual.ReadAtLeast(a.AsSpan(0, n), n, throwOnEndOfStream: false) != n || !a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n))) return false;
        }
    }
}

/// <summary>A commit refused because the target or its staged copy is held open; the target is as it was.</summary>
public sealed class TargetHeldOpenException(string path, IOException inner) : IOException(
    $"houseCARL could not write '{path}': it or houseCARL's staged copy of it is open, in another program (xEdit, the " +
    "game or a virus scan, for example) or in another houseCARL call reading it, so the file is as it was; close any " +
    "program holding it and rerun the call.", inner);
