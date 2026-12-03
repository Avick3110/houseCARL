using System.Text.Json.Nodes;

namespace HousecarlSetup;

/// <summary>
/// Removing houseCARL host by host: its folders whole and its config entries. It is its own file because it is its own job -
/// <see cref="Program"/> stays the install - and every path it deletes comes from <see cref="Program"/>'s path
/// helpers, so a removal cannot go somewhere the install never wrote.
///
/// What it removes, per host:
///   Claude Code - the tree at ClaudeSkillsDest, whole: it is houseCARL's (<see cref="OwnedFolder"/>), so the
///                 saved MO2 instance and saved results beside the server go with it. Plus the
///                 mcpServers.housecarl entry in ~/.claude.json.
///   Codex       - the server dir, whole (the saved MO2 instance and saved results go with it), the skill
///                 folders the Codex record names and no other, the record itself, and the
///                 [mcp_servers.housecarl] table in ~/.codex/config.toml.
///
/// Both config edits are removal splices beside the registrations on <see cref="HostConfig"/>: the file is copied
/// to a ".houseCARL.uninstall.bak" first (a name of its own, so the copy the INSTALL took is still there; a copy
/// already there with other bytes is kept and the new one numbered), the entry is taken out, and every other byte
/// in the file - its BOM, each line's own newline, its trailing state - is left as it was. An entry that is not in the file is reported as not found; nothing is written and nothing
/// claims a removal that did not happen.
///
/// ~/.agents/skills is shared with every other agent's skills, so a folder the record does not list is never
/// touched - an install too old to have left a record removes nothing there and says so.
/// </summary>
public static class Uninstall
{
    /// <summary>What a non-interactive <see cref="TryUninstall"/> did.</summary>
    public enum Outcome
    {
        /// <summary>The run finished. What it actually took off, per host, is in <see cref="Result.Hosts"/>.</summary>
        Removed,
        /// <summary>A houseCARL server file is in use (a live Claude/Codex session is running it), so it could
        /// not be deleted. Nothing was deleted when the refusal was at pre-flight
        /// (<see cref="Result.RefusedBeforeAnyDelete"/>).</summary>
        ServerInUse,
    }

    /// <summary>One destination the run touched, and what it did to it - past tense, decided after the fact.</summary>
    /// <param name="Path">The destination.</param>
    /// <param name="Did">What happened to it, including "nothing" when there was nothing there.</param>
    public sealed record Step(string Path, string Did);

    /// <summary>One host's share of what the run did.</summary>
    /// <param name="Host">The host's name, as the plan and the menu say it.</param>
    /// <param name="Steps">Every destination this host's removal touched, in removal order.</param>
    /// <param name="RemovedSomething">True when at least one of the steps above took something off.</param>
    public sealed record HostResult(string Host, IReadOnlyList<Step> Steps, bool RemovedSomething);

    /// <summary>Result of a non-interactive uninstall - the probeable seam under the interactive prompt.</summary>
    /// <param name="What">What happened.</param>
    /// <param name="Message">Caller-facing detail for a non-<see cref="Outcome.Removed"/> outcome (else null).</param>
    public sealed record Result(Outcome What, string? Message)
    {
        /// <summary>True only when a <see cref="Outcome.ServerInUse"/> refusal happened at PRE-FLIGHT, before
        /// anything was deleted.</summary>
        public bool RefusedBeforeAnyDelete { get; init; }

        /// <summary>What the run did, host by host. Empty on a refusal, because it did nothing.</summary>
        public IReadOnlyList<HostResult> Hosts { get; init; } = Array.Empty<HostResult>();
    }

    /// <summary>
    /// Remove houseCARL for the chosen host(s), non-interactively. The seam <see cref="Program"/> drives after
    /// the plan's confirm, and the one the CI guard drives directly.
    ///
    /// A running session holds its server exe open, so the lock is PRE-FLIGHTED at every destination this target
    /// touches before anything is deleted - the same check the install makes, for the same reason: a delete that
    /// throws partway leaves a half-removed tree. A folder that will not delete for any other reason (a
    /// read-only file inside it, a handle held on one) is collected and said at the end rather than thrown, so
    /// the host-config entry still comes out.
    /// </summary>
    public static Result TryUninstall(Program.Target target, string home, string? homeOverride)
    {
        List<string> destExes = new();
        if (target is Program.Target.Claude or Program.Target.Both) destExes.Add(Program.ClaudeDestExe(home));
        if (target is Program.Target.Codex  or Program.Target.Both) destExes.Add(Program.CodexDestExe(home, homeOverride));

        foreach (string destExe in destExes)
            if (Program.ServerExeInUse(destExe))
                return new Result(Outcome.ServerInUse, "In use, or locked / read-only:  " + destExe)
                    { RefusedBeforeAnyDelete = true };

        List<string> keptBack = new();
        List<HostResult> hosts = new();

        try
        {
            if (target is Program.Target.Claude or Program.Target.Both) hosts.Add(RemoveForClaude(home, keptBack));
            if (target is Program.Target.Codex  or Program.Target.Both) hosts.Add(RemoveForCodex(home, homeOverride, keptBack));
        }
        catch (IOException ex) when (Program.IsSharingViolation(ex))
        {
            return new Result(Outcome.ServerInUse, "The file was the server, or a config file setup writes.");
        }

        ReportKeptBack(keptBack);
        return new Result(Outcome.Removed, null) { Hosts = hosts };
    }

    // ---- Claude Code -------------------------------------------------------

    private static HostResult RemoveForClaude(string home, List<string> keptBack)
    {
        string dest       = Program.ClaudeSkillsDest(home);
        string claudeJson = Program.ClaudeJson(home);
        List<Step> steps  = new();
        bool removedSomething = false;

        if (!Directory.Exists(dest))
        {
            steps.Add(new Step(dest, "nothing was installed here"));
        }
        else
        {
            // The tree is houseCARL's whole, so it goes in one delete, whatever installed it.
            steps.Add(RemoveWhole("Claude Code", dest, keptBack));
            removedSomething = true;
        }

        Removal json = new(ConfigEdit.FileMissing);
        if (File.Exists(claudeJson))
        {
            Ui.Step("Claude Code", "removing the MCP server entry", claudeJson);
            json = UnregisterClaudeMcpServer(claudeJson, McpServerName);
        }
        steps.Add(new Step(claudeJson, ConfigDid(json)));
        // Said only when there WAS a houseCARL here: on a host that never had one, a config with no entry is
        // the expected state, not something to point at.
        if (json.Edit == ConfigEdit.NotFound && removedSomething) ReportEntryNotFound(claudeJson);
        if (json.Edit == ConfigEdit.NotRemoved) ReportNotRemoved(claudeJson, json);
        removedSomething |= json.Edit == ConfigEdit.Removed;

        Console.WriteLine();
        return new HostResult("Claude Code", steps, removedSomething);
    }

    // ---- Codex -------------------------------------------------------------

    private static HostResult RemoveForCodex(string home, string? homeOverride, List<string> keptBack)
    {
        string serverDir  = Program.CodexServerDir(home, homeOverride);
        string skillsRoot = Program.CodexSkillsRoot(home);
        string record     = Program.CodexSkillRecord(home, homeOverride);
        string configToml = Program.CodexConfigToml(home);
        List<Step> steps  = new();
        bool removedSomething = false;

        if (Directory.Exists(serverDir))
        {
            steps.Add(RemoveWhole("Codex", serverDir, keptBack));
            removedSomething = true;
        }
        else steps.Add(new Step(serverDir, "nothing was installed here"));

        List<string> recorded = Program.ReadSkillRecord(record);
        if (recorded.Count > 0)
        {
            Ui.Step("Codex", "removing the skills it installed", skillsRoot);
            List<string> went = Program.RemoveSkillDirs(skillsRoot, recorded, keptBack).Removed;
            foreach (string name in went) Ui.Bullet(name);
            steps.Add(new Step(skillsRoot, went.Count == 0
                ? "the skills the record named were already gone"
                : "removed the " + Count(went.Count, "skill folder") + " the record named"));
            removedSomething |= went.Count > 0;
        }
        else if (Directory.Exists(skillsRoot) && removedSomething)
        {
            // ~/.agents/skills holds every agent's skills. Without the record there is no way to tell which
            // folders there are houseCARL's, and a directory diff would take somebody else's, so nothing goes.
            // Said only when there WAS a houseCARL here: the shared folder is somebody else's the rest of the
            // time, and pointing at it would be pointing at a folder this run had no business in.
            Ui.Note(
                "Setup has no record of which skills it put in the shared skills folder, so it removed none of "
                + "them — delete the houseCARL ones by hand if you want them gone.",
                skillsRoot);
            steps.Add(new Step(skillsRoot, "nothing removed - setup has no record of what it put there"));
        }
        else steps.Add(new Step(skillsRoot, "nothing was installed here"));

        if (File.Exists(record))
        {
            File.Delete(record);
            steps.Add(new Step(record, "removed"));
            removedSomething = true;
        }
        else steps.Add(new Step(record, "was not there"));

        // The data dir exists only to hold the server dir and the record. Empty, it is a leftover; holding
        // anything else, it is not ours to take.
        string dataDir = Path.GetDirectoryName(serverDir)!;
        if (Directory.Exists(dataDir) && !Directory.EnumerateFileSystemEntries(dataDir).Any())
            OwnedFolder.Remove(dataDir, keptBack);

        Removal toml = new(ConfigEdit.FileMissing);
        if (File.Exists(configToml))
        {
            Ui.Step("Codex", "removing the MCP server entry", configToml);
            toml = UnregisterCodexMcpServer(configToml, McpServerName);
        }
        steps.Add(new Step(configToml, ConfigDid(toml)));
        if (toml.Edit == ConfigEdit.NotFound && removedSomething) ReportEntryNotFound(configToml);
        if (toml.Edit == ConfigEdit.NotRemoved) ReportNotRemoved(configToml, toml);
        removedSomething |= toml.Edit == ConfigEdit.Removed;

        Console.WriteLine();
        return new HostResult("Codex", steps, removedSomething);
    }

    private const string McpServerName = "housecarl";

    /// <summary>The suffix of the copy a REMOVAL takes before it edits a config, a name of its own so the copies
    /// the install took and the ones a removal took stay apart. <see cref="HostConfig.CopyName"/> numbers it when
    /// a copy holding other bytes is already there.</summary>
    internal const string BackupSuffix = ".houseCARL.uninstall.bak";

    /// <summary>What a config splice found and did.</summary>
    internal enum ConfigEdit
    {
        /// <summary>The config file is not on this machine, so there was nothing to edit.</summary>
        FileMissing,
        /// <summary>The file is there but carries no houseCARL entry; it was not written to.</summary>
        NotFound,
        /// <summary>The entry was taken out and the file rewritten.</summary>
        Removed,
        /// <summary>A houseCARL entry is there and setup did not take it out; the file was not written to.</summary>
        NotRemoved,
    }

    /// <summary>What a config splice did, the copy of the file as it was when it changed one, and why: for a removal,
    /// why the file still does not load, or null when it loads; for an entry not removed, why not.</summary>
    internal readonly record struct Removal(ConfigEdit Edit, string? Copy = null, string? Why = null);

    /// <summary>What the Claude tree and the Codex server folder hold, as the removal plan says it.</summary>
    internal const string CodexServerHolds = "the server, any saved settings and results, and your own files in it";
    internal const string ClaudeTreeHolds  = "the skills, " + CodexServerHolds;

    /// <summary>The removal plan's line for a houseCARL folder that is a link (OwnedFolder.Remove).</summary>
    internal const string LinkOnly = "the link only; the folder it points at, and everything in it, stays";

    /// <summary>Remove one houseCARL folder whole, saying it as it goes, and return what happened to it.</summary>
    private static Step RemoveWhole(string host, string dir, List<string> keptBack)
    {
        Ui.Step(host, "removing the folder", dir);
        return new Step(dir, OwnedFolder.Remove(dir, keptBack)
            ? "removed"
            : "could not be removed - see the note above");
    }

    /// <summary>"1 item" / "3 items" — a count said as a sentence rather than as "item(s)".</summary>
    private static string Count(int n, string noun) => n + " " + noun + (n == 1 ? "" : "s");

    private static string ConfigDid(Removal removal) => removal.Edit switch
    {
        ConfigEdit.Removed     => "the server entry removed  (the file as it was is kept in "
                                + Path.GetFileName(removal.Copy) + ")"
                                + (removal.Why is null ? "" : "; the file still does not load, as before: " + removal.Why),
        ConfigEdit.NotFound    => "no houseCARL entry was in it, so it was not written to",
        ConfigEdit.NotRemoved  => "the server entry was not removed, and the file was not written to: " + removal.Why,
        _                      => "the file is not on this machine",
    };

    /// <summary>Said when houseCARL's entry is still in a config: the file and why, so it can come out by hand.</summary>
    private static void ReportNotRemoved(string path, Removal removal)
        => Ui.Note(
            "houseCARL's entry is still in this config file, because " + removal.Why + " — take it out by hand, "
            + "or fix the file and run setup's Uninstall again.",
            path);

    /// <summary>Said when a config file is there but carries no entry of ours: the file is named, so somebody
    /// who registered houseCARL by hand under another spelling knows where to look, rather than being told the
    /// entry was removed when it is still there.</summary>
    private static void ReportEntryNotFound(string path)
        => Ui.Note(
            "This config file has no houseCARL entry setup recognises, so it was left alone — if houseCARL is "
            + "still registered in it, the entry was written by hand and has to come out by hand.",
            path);

    /// <summary>Said at the end of an otherwise finished uninstall: what is still on disk.</summary>
    private static void ReportKeptBack(List<string> keptBack)
    {
        if (keptBack.Count == 0) return;
        List<string> detail = new(keptBack.Select(path => "- " + path)) { "" };
        detail.Add("Each is read-only or held open. Everything else is removed.");
        Ui.Note(
            "houseCARL is removed, but these could not be deleted — delete them by hand so nothing of "
            + "houseCARL is left:",
            detail.ToArray());
    }

    // ---- ~/.claude.json removal (JSON splice) ------------------------------

    /// <summary>
    /// Take mcpServers.<paramref name="name"/> out WITHOUT reparsing the whole file, the mirror of
    /// <see cref="HostConfig.ForClaude"/>: only the small mcpServers object is parsed and spliced back, so every
    /// other byte - including the case-differing keys a whole-file parser rejects - is left as it was. Backs the
    /// file up first, and writes nothing at all when there is no entry of ours to take.
    ///
    /// When ours was the only entry, the whole mcpServers member goes with it: the install CREATES that member
    /// in a file that never had one, and an empty object left behind is a key the user never wrote. An empty
    /// mcpServers and no mcpServers mean the same thing to the host, so nothing of theirs is lost either way.
    /// </summary>
    internal static Removal UnregisterClaudeMcpServer(string claudeJsonPath, string name)
    {
        if (!File.Exists(claudeJsonPath)) return new Removal(ConfigEdit.FileMissing);

        var (text, encoding) = HostConfig.Read(claudeJsonPath);
        string? updated;
        try
        {
            updated = HostConfig.FindRootMemberObject(text, "mcpServers") is { } b
                      && HostConfig.ServersIn(text, b) is var servers && servers.Remove(name)
                ? servers.Count == 0 ? RemoveRootMember(text, "mcpServers", b) : HostConfig.WithServers(text, b, servers)
                : null;
        }
        catch (Exception ex) when (HostConfig.CannotEdit(ex))
        {
            // A file that loads with no houseCARL entry (mcpServers null or an array) has none to take.
            return HostRead.Json(text, name).HoldsNone
                ? new Removal(ConfigEdit.NotFound)
                : new Removal(ConfigEdit.NotRemoved, Why: "setup cannot read its mcpServers: " + ex.Message);
        }
        return ReadBack(claudeJsonPath, text, updated, encoding, t => HostRead.Json(t, name),
            "under a key setup does not edit");
    }

    /// <summary>
    /// Cut a root-level <c>"key": { ... }</c> member out of a JSON document, with the line it sits on and the
    /// one comma that separated it from its neighbour - the exact inverse of the block
    /// <see cref="HostConfig.ForClaude"/> splices in when it creates the member. Nothing else in the file moves.
    /// </summary>
    internal static string RemoveRootMember(string text, string key, (int start, int end) value)
    {
        int keyStart = text.LastIndexOf("\"" + key + "\"", value.start, StringComparison.Ordinal);
        if (keyStart < 0) return text; // the caller found it; without the key there is nothing safe to cut

        int cutStart = keyStart;
        int nl = text.LastIndexOf('\n', keyStart);
        if (nl >= 0 && text.AsSpan(nl + 1, keyStart - nl - 1).IsWhiteSpace()) cutStart = nl;

        int cutEnd = value.end + 1;
        int after = cutEnd;
        while (after < text.Length && char.IsWhiteSpace(text[after])) after++;
        if (after < text.Length && text[after] == ',')
        {
            cutEnd = after + 1;
        }
        else
        {
            // Last member of the object: the comma above it is what would be left dangling, so it comes too.
            int before = cutStart - 1;
            while (before >= 0 && char.IsWhiteSpace(text[before])) before--;
            if (before >= 0 && text[before] == ',') cutStart = before;
        }

        return text.Remove(cutStart, cutEnd - cutStart);
    }

    // ---- ~/.codex/config.toml removal (TOML splice) ------------------------

    /// <summary>Take the [mcp_servers.&lt;name&gt;] table out of a TOML config, backing the file up first and
    /// writing nothing when the table is not there.</summary>
    internal static Removal UnregisterCodexMcpServer(string configTomlPath, string name)
    {
        if (!File.Exists(configTomlPath)) return new Removal(ConfigEdit.FileMissing);
        var (text, encoding) = HostConfig.Read(configTomlPath);
        return ReadBack(configTomlPath, text, RemoveTomlTable(text, name), encoding, t => HostRead.Toml(t, name),
            "written in a form setup does not edit: inline ({ ... }), as dotted keys, as [[mcp_servers." + name
            + "]] or with an escape in its name");
    }

    /// <summary>
    /// A removal read back as the host reads it before it is written. It is written when what is left loads with no
    /// houseCARL entry, or when the file did not load before either, which the summary then says. Otherwise nothing
    /// is written and the summary says the entry is still there, and why.
    /// </summary>
    private static Removal ReadBack(
        string path, string text, string? updated, System.Text.Encoding encoding,
        Func<string, HostRead.Reading> read, string notEditable)
    {
        HostRead.Reading before = read(text);
        if (updated is null)
            return before.Reads && before.Entries > 0
                ? new Removal(ConfigEdit.NotRemoved, Why: "the entry is " + notEditable)
                : new Removal(ConfigEdit.NotFound);

        HostRead.Reading after = read(updated);
        if (after.HoldsNone || (!after.Reads && !before.Reads))
        {
            string copy = HostConfig.CopyName(path, BackupSuffix);
            HostConfig.Write(path, copy, updated, encoding);
            return new Removal(ConfigEdit.Removed, copy, after.Error);
        }
        return new Removal(ConfigEdit.NotRemoved, Why: after.Reads
            ? "a houseCARL entry would still be in it, " + notEditable
            : "the file would not load without it: " + after.Error);
    }

    /// <summary>
    /// Drop every block <see cref="TomlFile.Blocks"/> finds, or null when it finds none
    /// (docs/architecture/setup-host-config.md). Line-based, and each line keeps its own terminator, so the file's
    /// newline style, mixed or not, and its trailing state are what they were.
    ///
    /// A table the insert APPENDED to the end of the file was written after a blank line, and one it wrote into
    /// a file it created was written under a comment line. Those go with the table when the table is last in the
    /// file, which is where the insert put them; a table with something after it leaves what is above it alone,
    /// because there the blank line is the user's own separator.
    /// </summary>
    internal static string? RemoveTomlTable(string text, string name)
    {
        TomlFile toml = new(text);
        List<(int First, int Last)> blocks = toml.Blocks(name);
        if (blocks.Count == 0) return null;
        List<string> lines = toml.Lines;

        for (int k = blocks.Count - 1; k >= 0; k--)
        {
            (int first, int last) = blocks[k];
            bool lastInFile = !lines.Skip(last + 1).Any(l => TomlFile.LineBody(l).Trim().Length > 0);
            if (lastInFile)
            {
                while (first > 0 && TomlFile.LineBody(lines[first - 1]).Trim().Length == 0) first--;
                if (first > 0 && TomlFile.LineBody(lines[first - 1]).Trim() == HostConfig.TomlComment) first--;
            }
            lines.RemoveRange(first, last - first + 1);
        }
        return string.Concat(lines);
    }
}
