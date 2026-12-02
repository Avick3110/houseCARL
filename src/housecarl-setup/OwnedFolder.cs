namespace HousecarlSetup;

/// <summary>
/// The one door for every folder setup installs: the Claude tree, the Codex server folder, and each houseCARL skill
/// folder in the shared ~/.agents/skills. Each is houseCARL's whole. An install replaces it with the package's copy,
/// so afterwards it holds the package's files and the server's own files and nothing else; an uninstall removes it
/// whole. A link inside one is removed as the link, never walked into, so what it points at is not touched. A file
/// that will not delete (read-only, or held open) is collected for the caller's note and the run goes on.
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
    /// <paramref name="keep"/> names ('/'-separated, relative to <paramref name="dest"/>), and nothing else. The
    /// folder is emptied first and then copied into, so a link inside it is gone before the copy could write
    /// through it. A <paramref name="dest"/> that is itself a link is written through.</summary>
    internal static void Replace(string source, string dest, IReadOnlyCollection<string> keep, List<string> keptBack)
    {
        if (Directory.Exists(dest)) Empty(dest, "", keep, keptBack);
        Directory.CreateDirectory(dest);
        foreach (string dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dest, Path.GetRelativePath(source, dir)));
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(dest, Path.GetRelativePath(source, file)), overwrite: true);
    }

    /// <summary>Remove a file, a link, or a folder and everything in it. A file that will not go is added to
    /// <paramref name="keptBack"/>, and the folders holding it stay.</summary>
    internal static void Remove(string path, List<string> keptBack)
    {
        try
        {
            if (IsLink(path))
            {
                if (Directory.Exists(path)) Directory.Delete(path); // the link goes; its target does not
                else File.Delete(path);
            }
            else if (Directory.Exists(path))
            {
                Empty(path, "", [], keptBack);
                if (!Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
            }
            else if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { keptBack.Add(path); }
    }

    /// <summary>Remove everything in <paramref name="dir"/> except what <paramref name="keep"/> names, walking
    /// only into real folders that hold a kept entry.</summary>
    static void Empty(string dir, string rel, IReadOnlyCollection<string> keep, List<string> keptBack)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(dir).ToList())
        {
            string path = rel + Path.GetFileName(entry);
            if (keep.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            if (!IsLink(entry) && Directory.Exists(entry)
                && keep.Any(k => k.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)))
                Empty(entry, path + "/", keep, keptBack);
            else
                Remove(entry, keptBack);
        }
    }

    static bool IsLink(string path)
        => (File.Exists(path) || Directory.Exists(path))
        && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
}
