using System.Text.Json;
using System.Text.RegularExpressions;
using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Parsing;

namespace HousecarlSetup;

/// <summary>
/// A config's text read as its host reads it: ~/.claude.json as JSON (Claude Code's reader: no comments, no trailing
/// comma, a repeated key allowed, the last one counting) and config.toml as TOML 1.1 (Codex's reader). Setup reads
/// the text it is about to write through here and writes it only when the host would load it with the entry it
/// means; the removals do the same.
/// </summary>
internal static class HostRead
{
    /// <summary>What a host makes of a config's text.</summary>
    /// <param name="Error">Why the host would not load the file, as its reader says it, or null when it would.</param>
    /// <param name="Entries">How many houseCARL entries the server list holds.</param>
    /// <param name="Command">The command of the houseCARL entry the host uses, when it is a string.</param>
    internal readonly record struct Reading(string? Error, int Entries, string? Command)
    {
        internal bool Reads => Error is null;

        /// <summary>True when the file loads and holds exactly one houseCARL entry that runs <paramref name="exe"/>.</summary>
        internal bool Runs(string exe) => Reads && Entries == 1 && Command == exe;

        /// <summary>True when the file loads and holds no houseCARL entry.</summary>
        internal bool HoldsNone => Reads && Entries == 0;
    }

    /// <summary>Claude Code's reader has no depth limit of its own; .NET's default stops at 64.</summary>
    private static readonly JsonDocumentOptions AnyDepth = new() { MaxDepth = int.MaxValue };

    /// <summary>~/.claude.json as Claude Code reads it.</summary>
    internal static Reading Json(string text, string name)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text, AnyDepth);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return new("the file is not a JSON object", 0, null);

            JsonElement? servers = null;
            foreach (JsonProperty p in doc.RootElement.EnumerateObject())
                if (p.Name == "mcpServers") servers = p.Value;
            if (servers is not { ValueKind: JsonValueKind.Object } list) return new(null, 0, null);

            int entries = 0;
            string? command = null;
            foreach (JsonProperty p in list.EnumerateObject())
            {
                if (p.Name != name) continue;
                entries++;
                command = p.Value.ValueKind == JsonValueKind.Object
                          && p.Value.TryGetProperty("command", out JsonElement c) && c.ValueKind == JsonValueKind.String
                    ? c.GetString()
                    : null;
            }
            return new(null, entries, command);
        }
        catch (JsonException ex)
        {
            // The reader counts lines and bytes from 0, and its message ends with advice about its own options.
            string what = ex.Message.Split(". ")[0].TrimEnd('.') + ".";
            return new(ex.LineNumber is { } line
                ? "line " + (line + 1) + ", byte " + (ex.BytePositionInLine + 1) + ": " + what
                : what, 0, null);
        }
    }

    /// <summary>config.toml as Codex reads it.</summary>
    internal static Reading Toml(string text, string name)
    {
        try
        {
            SyntaxParser.ParseStrict(text, sourceName: null, validate: true);
        }
        catch (TomlException ex)
        {
            return new(Said(ex.Message), 0, null);
        }

        TomlTable root = TomlSerializer.Deserialize<TomlTable>(text)!;
        if (!root.TryGetValue("mcp_servers", out object? servers) || servers is not TomlTable list
            || !list.TryGetValue(name, out object? entry))
            return new(null, 0, null);
        string? command = entry is TomlTable t && t.TryGetValue("command", out object? c) ? c as string : null;
        return new(null, 1, command);
    }

    /// <summary>The TOML reader's first complaint, "(line,column) : error : what", as "line L, column C: what". The
    /// reader quotes the file's text between backticks, and a setting's value can be a token, so none is printed.</summary>
    private static string Said(string message)
    {
        string first = message.Split('\n')[0].Trim();
        first = Regex.Replace(first, "`[^`]*`", "`...`");
        Match at = Regex.Match(first, @"^\((\d+),(\d+)\)\s*:\s*error\s*:\s*(.*)$");
        return at.Success ? "line " + at.Groups[1].Value + ", column " + at.Groups[2].Value + ": " + at.Groups[3].Value : first;
    }
}
