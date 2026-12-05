namespace HousecarlCore;

/// <summary>What a write found at its path, from the swap it made: nothing, the same bytes, or another file it replaced.</summary>
public enum PriorFile { None, SameBytes, Replaced }

/// <summary>Atomic file commit — the <c>File.Replace</c> swap every houseCARL write's FINAL step funnels through; contract in docs/architecture/output-and-artifacts.md.</summary>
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

    /// <summary>Commit a fully-written <paramref name="stagedPath"/> onto <paramref name="finalPath"/>, which must be on the same volume, and say whether a file was there; throws rather than degrading.</summary>
    public static PriorFile Commit(string stagedPath, string finalPath)
    {
        try
        {
            BeforeSwap.Value?.Invoke(finalPath);
            return Swap(stagedPath, finalPath);
        }
        // A sharing violation on the target or the staged copy, whose holder the swap cannot name.
        catch (IOException ex) when (HeldOpen(ex)) { throw new TargetHeldOpenException(finalPath, ex); }
    }

    /// <summary>Test seam: runs with the target path inside each commit, before the swap.</summary>
    internal static readonly AsyncLocal<Action<string>?> BeforeSwap = new();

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
            using var fs = SharedRead.File(path, 1, FileOptions.SequentialScan);
            if (fs.Length != bytes.Length) return false;
            var buf = new byte[Math.Min(bytes.Length, 1 << 17)];
            for (int at = 0; at < bytes.Length;)
            {
                int n = fs.Read(buf, 0, Math.Min(buf.Length, bytes.Length - at));
                if (n <= 0 || !buf.AsSpan(0, n).SequenceEqual(bytes.AsSpan(at, n))) return false;
                at += n;
            }
            return true;
        }
        catch { return false; }
    }
}

/// <summary>A commit refused because the target or its staged copy is held open; the target is as it was.</summary>
public sealed class TargetHeldOpenException(string path, IOException inner) : IOException(
    $"houseCARL could not write '{path}': it or houseCARL's staged copy of it is open, in another program (xEdit, the " +
    "game or a virus scan, for example) or in another houseCARL call reading it, so the file is as it was; close any " +
    "program holding it and rerun the call.", inner);
