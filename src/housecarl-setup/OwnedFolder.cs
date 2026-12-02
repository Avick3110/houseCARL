namespace HousecarlSetup;

/// <summary>
/// The one door for every folder setup installs: the Claude tree, the Codex server folder, and each houseCARL skill
/// folder in the shared ~/.agents/skills. Each is houseCARL's whole. An install replaces it with the package's copy,
/// so afterwards it holds the package's files and the server's own files and nothing else; an uninstall removes it
/// whole. A link inside one is removed as the link, never walked into, so what it points at is not touched. A file
/// that will not delete or be overwritten is collected for the caller's note; docs/architecture/setup-folders.md.
/// </summary>
internal static class OwnedFolder
{
    /// <summary>What the server writes beside houseCARL.user.json (HousecarlCore.UserConfigStore and the server's
    /// results folder): the saved MO2 instance and tool paths, that file's temp and corrupt copy, and the saved
    /// results. An install keeps them; an uninstall takes them with the folder.</summary>
    internal static readonly string[] ServerOwnFiles =
    [
        "houseCARL.user.json", "houseCARL.user.json.tmp", "houseCARL.user.json.corrupt.bak", "results",
    ];

    /// <summary>Make <paramref name="dest"/> hold <paramref name="source"/>'s files plus the entries
    /// <paramref name="keep"/> names ('/'-separated, relative to <paramref name="dest"/>), and nothing else. What
    /// the package does not ship there goes first, every link included, and the package's files are then copied
    /// over the rest, so a file that will not be replaced leaves the old one in place. A read-only file is
    /// collected; a held one throws to the caller. A <paramref name="dest"/> that is itself a link is written
    /// through.</summary>
    internal static void Replace(string source, string dest, IReadOnlyCollection<string> keep, List<string> keptBack)
    {
        if (Directory.Exists(dest)) Empty(dest, "", source, keep, keptBack);
        Directory.CreateDirectory(dest);
        foreach (string dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dest, Path.GetRelativePath(source, dir)));
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(dest, Path.GetRelativePath(source, file));
            try { File.Copy(file, to, overwrite: true); }
            catch (UnauthorizedAccessException) { keptBack.Add(to); }
        }
    }

    /// <summary>Remove a file, a link, or a folder and everything in it; true when it is gone. A file that will not
    /// go is added to <paramref name="keptBack"/>, and the folders holding it stay.</summary>
    internal static bool Remove(string path, List<string> keptBack)
    {
        try
        {
            if (IsFolderLink(path)) Directory.Delete(path); // the link goes; its target does not
            else if (Directory.Exists(path))
            {
                int before = keptBack.Count;
                Empty(path, "", null, [], keptBack);
                if (keptBack.Count > before) return false; // the file that stayed is named; its folders stay too
                Directory.Delete(path);
            }
            else if (File.Exists(path)) File.Delete(path); // a file link goes as the link
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            keptBack.Add(path);
            return false;
        }
    }

    /// <summary>Remove everything in <paramref name="dir"/> except what <paramref name="keep"/> names and the real
    /// files <paramref name="source"/> (when given) ships at the same path, walking only into real folders that
    /// hold a kept entry or that the source also has.</summary>
    static void Empty(string dir, string rel, string? source, IReadOnlyCollection<string> keep, List<string> keptBack)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(dir).ToList())
        {
            string path = rel + Path.GetFileName(entry);
            if (keep.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            string? shipped = source is null ? null : Path.Combine(source, path);
            bool link = File.GetAttributes(entry).HasFlag(FileAttributes.ReparsePoint);
            bool folder = !link && Directory.Exists(entry);
            if (folder && (Directory.Exists(shipped)
                           || keep.Any(k => k.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase))))
                Empty(entry, path + "/", source, keep, keptBack);
            else if (link || folder || !File.Exists(shipped))
                Remove(entry, keptBack);
        }
    }

    internal static bool IsFolderLink(string path)
        => Directory.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
}
