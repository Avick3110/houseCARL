using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HousecarlSetup;

/// <summary>
/// The one door to houseCARL's entry in a host's config: find the entry, set only setup's own keys on it
/// (<c>type</c> and <c>command</c> in ~/.claude.json, <c>command</c> in ~/.codex/config.toml), and write nothing
/// when that changes nothing. Every other key on the entry is the user's or the host's and stays. The removals on
/// <see cref="Uninstall"/> read, find and copy through here too.
/// </summary>
public static class HostConfig
{
    /// <summary>The suffix of the copy a registration takes before it changes a config.</summary>
    internal const string InstallCopySuffix = ".houseCARL.bak";

    /// <summary>What a registration does to houseCARL's entry.</summary>
    internal enum Did
    {
        /// <summary>The entry goes in, or setup's keys on the one that is there change.</summary>
        Registered,
        /// <summary>The file would come out the same, so it is not written to.</summary>
        Unchanged,
        /// <summary>The entry is not one setup recognises as running houseCARL's server exe, so a fresh one takes its
        /// place.</summary>
        Replaced,
    }

    /// <summary>What a registration does, decided before anything is written.</summary>
    /// <param name="Path">The config.</param>
    /// <param name="Did">What happens to the entry.</param>
    /// <param name="Text">The file's new text, or null when there is nothing to write.</param>
    /// <param name="Encoding">How the file is written.</param>
    /// <param name="Copy">Where the file as it was is kept, or null when there is no such file or no change.</param>
    /// <param name="Kept">The names of the settings on the entry that are not setup's.</param>
    /// <param name="TurnedOff">True when the kept settings turn houseCARL off in the host.</param>
    /// <param name="Stopped">Why the host would not load the file as it would come out, or null when it would load
    /// it with one houseCARL entry that runs the exe. A stopped registration has nothing to write.</param>
    internal sealed record Registration(
        string Path, Did Did, string? Text, Encoding Encoding, string? Copy, IReadOnlyList<string> Kept, bool TurnedOff,
        Stop? Stopped = null);

    /// <summary>Why setup will not write a config: one plain sentence, and the lines under it.</summary>
    internal sealed record Stop(string Sentence, IReadOnlyList<string> Detail);

    /// <summary>Write a registration, copying the file first.</summary>
    internal static Registration Apply(Registration r)
    {
        if (r.Text is not null) Write(r.Path, r.Copy, r.Text, r.Encoding);
        return r;
    }

    /// <summary>The registration for a file, given the text it would come out as, read back as the host reads it.
    /// <paramref name="before"/> is null for a file that is not there.</summary>
    private static Registration Decide(
        string path, string? before, string after, Encoding encoding, Did did, IReadOnlyList<string> kept,
        bool json, string name, string command, bool turnedOff = false)
    {
        List<string> names = kept.Distinct().ToList();
        Registration r = before == after
            ? new Registration(path, Did.Unchanged, null, encoding, null, names, turnedOff)
            : new Registration(path, did, after, encoding, before is null ? null : CopyName(path, InstallCopySuffix), names, turnedOff);

        HostRead.Reading reading = Reading(after, json, name);
        if (reading.Runs(command)) return r;

        // A file that did not load before is reported as it is, not as setup's text would leave it.
        bool brokenBefore = false;
        if (before is not null && Reading(before, json, name) is { Reads: false } was) (reading, brokenBefore) = (was, true);
        string file = System.IO.Path.GetFileName(path);
        string sentence = (brokenBefore, json) switch
        {
            (true, true) => file + " does not read as a JSON object, so setup did not write to it — start Claude Code "
                          + "once so it writes the file again, or fix what the reader says below, then run setup again.",
            (true, false) => file + " does not read as TOML, so setup did not write to it — fix the place named below, "
                           + "then run setup again.",
            (false, true) => file + " would not load in Claude Code with houseCARL's entry as setup would write it, so "
                           + "setup did not write to it — what the reader says below is of that text, not of the file "
                           + "as it is now, so register houseCARL in it by hand.",
            (false, false) => file + " would not load in Codex with houseCARL's table added, so setup did not write to "
                            + "it — write each server, inline ({ ... }) or as dotted keys, as its own [mcp_servers.<name>] "
                            + "table, and houseCARL's as one [mcp_servers." + name + "] table, not [[mcp_servers." + name
                            + "]] and with no escape in its name, then run setup again.",
        };
        string says = brokenBefore ? "The reader says: " : "The reader says, of the file as setup would write it: ";
        List<string> detail = [path, says + (reading.Error ?? "its houseCARL entry would not run " + command)];
        if (!json && before is not null && new TomlFile(before).TableHeads(name) is { Count: > 1 } heads)
            detail.Add("houseCARL's table is in it " + heads.Count + " times, at lines "
                       + string.Join(" and ", heads.Select(h => h + 1)) + "; setup's Uninstall for Codex takes them all out.");
        return r with { Text = null, Copy = null, Stopped = new Stop(sentence, detail) };
    }

    private static HostRead.Reading Reading(string text, bool json, string name)
        => json ? HostRead.Json(text, name) : HostRead.Toml(text, name);

    /// <summary>True when a command is houseCARL's server exe, wherever it sits.</summary>
    private static bool RunsHouseCarl(string? command)
        => string.Equals(Path.GetFileName(command), Program.ServerExeName, StringComparison.OrdinalIgnoreCase);

    // ---- reading, writing and copying a config -----------------------------

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Read a config as text with the encoding its byte order mark names, so it is written back with the
    /// mark it had and no other.</summary>
    internal static (string Text, Encoding Encoding) Read(string path)
    {
        using StreamReader reader = new(path, Utf8NoBom, detectEncodingFromByteOrderMarks: true);
        string text = reader.ReadToEnd();
        return (text, reader.CurrentEncoding);
    }

    /// <summary>Where the file as it is now is kept: the first name in the series that is free or already holds
    /// these bytes (".houseCARL.bak", ".houseCARL.2.bak", ...). A copy holding other bytes is never the answer.</summary>
    internal static string CopyName(string path, string suffix)
    {
        byte[] bytes = File.ReadAllBytes(path);
        for (int n = 1; ; n++)
        {
            string copy = path + (n == 1 ? suffix : Path.ChangeExtension(suffix, null) + "." + n + Path.GetExtension(suffix));
            if (!File.Exists(copy) || File.ReadAllBytes(copy).AsSpan().SequenceEqual(bytes)) return copy;
        }
    }

    /// <summary>Write a config, keeping the file as it was first at the name <see cref="CopyName"/> gave.</summary>
    internal static void Write(string path, string? copy, string text, Encoding encoding)
    {
        if (copy is not null && !File.Exists(copy)) File.Copy(path, copy);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, encoding);
    }

    // ---- ~/.claude.json (JSON splice) --------------------------------------

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>
    /// The registration of mcpServers.<paramref name="name"/> WITHOUT reparsing the whole file. ~/.claude.json
    /// can hold keys that differ only by case (Windows path history), which case-insensitive parsers
    /// reject; we parse ONLY the small, duplicate-free mcpServers object and splice it back, leaving the
    /// rest of the file byte-for-byte intact.
    /// </summary>
    internal static Registration ForClaude(string path, string name, string command)
    {
        JsonObject fresh = new()
        {
            ["type"]    = "stdio",
            ["command"] = command,
            ["args"]    = new JsonArray(),
        };

        if (!File.Exists(path))
        {
            JsonObject newRoot = new() { ["mcpServers"] = new JsonObject { [name] = fresh } };
            return Decide(path, null, newRoot.ToJsonString(Indented), Utf8NoBom, Did.Registered, [], true, name, command);
        }

        (string text, Encoding encoding) = Read(path);
        try
        {
            return ForClaudeText(path, text, encoding, name, command, fresh);
        }
        catch (Exception ex) when (CannotEdit(ex))
        {
            // A file that reads but cannot be edited is stopped as such; one that does not read is read back as it is.
            HostRead.Reading reading = HostRead.Json(text, name);
            return reading.Reads && !reading.Runs(command)
                ? new Registration(path, Did.Registered, null, encoding, null, [], false, new Stop(
                    System.IO.Path.GetFileName(path) + " holds something setup cannot edit, so setup did not write to "
                    + "it — fix the place named below, then run setup again.",
                    [path, ex.Message]))
                : Decide(path, text, text, encoding, Did.Registered, [], true, name, command);
        }
    }

    /// <summary>True for what JsonObject throws over a ~/.claude.json it cannot edit; ArgumentException is a server
    /// name written twice in mcpServers.</summary>
    internal static bool CannotEdit(Exception ex) => ex is InvalidDataException or JsonException or ArgumentException;

    private static Registration ForClaudeText(
        string path, string text, Encoding encoding, string name, string command, JsonObject fresh)
    {
        if (FindRootMemberObject(text, "mcpServers") is not { } b)
        {
            int rootBrace = text.IndexOf('{');
            if (rootBrace < 0) throw new InvalidDataException("~/.claude.json is not a JSON object.");
            // The comma goes in only when a member follows; "{}" gets the member alone.
            int next = rootBrace + 1;
            while (next < text.Length && char.IsWhiteSpace(text[next])) next++;
            bool more = next < text.Length && text[next] != '}';
            string end = more ? "," : text.AsSpan(rootBrace + 1, next - rootBrace - 1).Contains('\n') ? "" : "\n";
            JsonObject created = new() { [name] = fresh };
            string block = "\n  \"mcpServers\": " + Reindent(created.ToJsonString(Indented), "  ") + end;
            string added = string.Concat(text.AsSpan(0, rootBrace + 1), block, text.AsSpan(rootBrace + 1));
            return Decide(path, text, added, encoding, Did.Registered, [], true, name, command);
        }

        JsonObject servers = ServersIn(text, b);
        Did did = servers.ContainsKey(name) ? Did.Replaced : Did.Registered;
        List<string> kept = new();
        bool same = false;
        if (EntryIn(servers, name) is { } entry && RunsHouseCarl(StringOf(entry["command"])))
        {
            did = Did.Registered;
            kept = entry.Where(p => !IsSetupsClaudeKey(p.Key, p.Value)).Select(p => p.Key).ToList();
            same = StringOf(entry["type"]) == "stdio" && StringOf(entry["command"]) == command;
            entry["type"]    = "stdio";
            entry["command"] = command;
        }
        else servers[name] = fresh;

        return Decide(path, text, same ? text : WithServers(text, b, servers), encoding, did, kept, true, name, command);
    }

    /// <summary>The mcpServers object at these bounds.</summary>
    internal static JsonObject ServersIn(string text, (int start, int end) b)
        => JsonNode.Parse(text.Substring(b.start, b.end - b.start + 1)) as JsonObject
            ?? throw new InvalidDataException("mcpServers is not a JSON object.");

    /// <summary>The entry as an object, or null when it is not one or holds a key twice, which JsonObject does not
    /// read.</summary>
    private static JsonObject? EntryIn(JsonObject servers, string name)
    {
        JsonObject? entry = servers[name] as JsonObject;
        try
        {
            _ = entry?.Count; // the keys are read on first use
            return entry;
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>The file with the mcpServers object at these bounds written as <paramref name="servers"/>.</summary>
    internal static string WithServers(string text, (int start, int end) b, JsonObject servers)
        => string.Concat(
            text.AsSpan(0, b.start),
            Reindent(servers.ToJsonString(Indented), LeadingIndentOfLineAt(text, b.start)),
            text.AsSpan(b.end + 1));

    private static string? StringOf(JsonNode? node)
        => node is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    /// <summary>The keys setup writes on a Claude entry. An <c>args</c> with something in it is the user's.</summary>
    private static bool IsSetupsClaudeKey(string key, JsonNode? value)
        => key is "type" or "command" || (key == "args" && value is JsonArray { Count: 0 });

    /// <summary>Finds the `{ ... }` value of a DEPTH-1 (root-level) member named <paramref name="key"/>. String-aware.
    /// A key written twice counts as its last, as Claude Code reads it.</summary>
    internal static (int start, int end)? FindRootMemberObject(string text, string key)
    {
        string token = "\"" + key + "\"";
        int depth = 0;
        bool inString = false, escape = false;
        (int start, int end)? found = null;
        bool notObject = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (escape) escape = false;
                else if (c == '\\') escape = true;
                else if (c == '"') inString = false;
                continue;
            }
            if (c == '"')
            {
                if (depth == 1 && i + token.Length <= text.Length
                    && string.CompareOrdinal(text, i, token, 0, token.Length) == 0)
                {
                    int j = i + token.Length;
                    while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                    if (j < text.Length && text[j] == ':')
                    {
                        j++;
                        while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                        notObject = !(j < text.Length && text[j] == '{');
                        found = notObject ? null : MatchBraces(text, j);
                    }
                }
                inString = true;
            }
            else if (c == '{') depth++;
            else if (c == '}') depth--;
        }
        if (notObject) throw new InvalidDataException("mcpServers exists but its value is not an object.");
        return found;
    }

    private static (int start, int end)? MatchBraces(string text, int openIndex)
    {
        int depth = 0;
        bool inString = false, escape = false;
        for (int i = openIndex; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (escape) escape = false;
                else if (c == '\\') escape = true;
                else if (c == '"') inString = false;
            }
            else if (c == '"') inString = true;
            else if (c == '{') depth++;
            else if (c == '}') { if (--depth == 0) return (openIndex, i); }
        }
        return null;
    }

    private static string LeadingIndentOfLineAt(string text, int index)
    {
        int lineStart = text.LastIndexOf('\n', index) + 1;
        int j = lineStart;
        while (j < text.Length && (text[j] == ' ' || text[j] == '\t')) j++;
        return text.Substring(lineStart, j - lineStart);
    }

    private static string Reindent(string json, string indent)
    {
        if (indent.Length == 0) return json;
        string[] lines = json.Split('\n');
        for (int i = 1; i < lines.Length; i++) lines[i] = indent + lines[i];
        return string.Join('\n', lines);
    }

    // ---- ~/.codex/config.toml (TOML splice) --------------------------------

    /// <summary>The line written above a [mcp_servers.housecarl] table setup created the file for. The removal
    /// splice takes it back with the table, so the two spellings are one const.</summary>
    internal const string TomlComment = "# houseCARL MCP server (added by houseCARL-Setup)";

    /// <summary>
    /// The registration of [mcp_servers.<paramref name="name"/>] in a TOML config.toml. On a table that is setup's
    /// only the value of <c>command</c> changes (docs/architecture/setup-host-config.md).
    /// </summary>
    internal static Registration ForCodex(string path, string name, string command)
    {
        string head  = "[mcp_servers." + name + "]";
        string value = TomlString(command);
        string set   = "command = " + value;

        if (!File.Exists(path))
            return Decide(path, null, TomlComment + "\n" + head + "\n" + set + "\n", Utf8NoBom, Did.Registered, [],
                false, name, command);

        (string text, Encoding encoding) = Read(path);
        string nl = text.Contains("\r\n") ? "\r\n" : "\n";
        TomlFile toml = new(text);

        // In a file left open a line of a value can read as a key, so no name in it is printed.
        Registration Decided(string after, Did did, IReadOnlyList<string> kept, bool off = false)
            => Decide(path, text, after, encoding, did, toml.LeftOpen ? [] : kept, false, name, command, off);

        if (toml.FindTable(name) is not { } table)
        {
            string trimmed = text.TrimEnd('\r', '\n');
            string above = trimmed.Length == 0 ? TomlComment + nl : trimmed + nl + nl;
            return Decided(above + head + nl + set + nl, Did.Registered, toml.SubtableNames(name));
        }

        List<string> lines = toml.Lines;
        List<TomlFile.Key> keys = toml.KeysOf(table);
        // The command is the TOML reader's when the file reads, so Codex's own '''...''' is read as Codex reads it.
        if (keys.Find(k => k.Is("command")) is { } key && TomlFile.StringAt(lines[key.Line], key.ValueStart) is { } at
            && (HostRead.Toml(text, name) is { Reads: true } read ? read.Command : at.Value) is { } was && RunsHouseCarl(was))
        {
            List<string> kept = keys.Select(k => k.Parts[0]).Where(k => k != "command")
                .Concat(toml.SubtableNames(name)).ToList();
            bool off = keys.Any(k => k.Is("enabled")
                && TomlFile.StripComment(lines[k.Line][k.ValueStart..]).Trim() == "false");

            string line = lines[key.Line];
            if (was != command)
                lines[key.Line] = string.Concat(line.AsSpan(0, key.ValueStart), value, line.AsSpan(at.End));
            return Decided(string.Concat(lines), Did.Registered, kept, off);
        }

        lines.RemoveRange(table.Head, table.Last - table.Head + 1);
        lines.InsertRange(table.Head, [head + nl, set + nl]);
        string replaced = string.Concat(lines);
        // A subtable of ours that is not right after the table is not part of what was cut.
        return Decided(replaced, Did.Replaced, new TomlFile(replaced).SubtableNames(name));
    }

    /// <summary>A path as a TOML string: a literal string (single quotes), which keeps Windows backslashes as they
    /// are, unless the path holds an apostrophe, which a literal string cannot; then a basic string with its
    /// backslashes and quotes escaped.</summary>
    internal static string TomlString(string s)
        => s.Contains('\'') ? "\"" + s.Replace(@"\", @"\\").Replace("\"", "\\\"") + "\"" : "'" + s + "'";
}
