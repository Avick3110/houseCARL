using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using HousecarlCore;

namespace HousecarlMcp.Results;

/// <summary>The serializer settings every typed answer is written under: compact, snake_case member names, and the
/// relaxed encoder, so an apostrophe, <c>&lt;</c> and <c>&gt;</c> are written as themselves (a double quote is still
/// escaped, as JSON requires).</summary>
internal static class ResultJson
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    /// <summary>One value as compact JSON.</summary>
    internal static string Of(object? value) =>
        value is null ? "null" : JsonSerializer.Serialize(value, value.GetType(), Options);

    /// <summary>The member name a C# property is written under.</summary>
    internal static string Name(System.Reflection.PropertyInfo p) =>
        p.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute), false) is [System.Text.Json.Serialization.JsonPropertyNameAttribute a, ..]
            ? a.Name
            : Options.PropertyNamingPolicy!.ConvertName(p.Name);
}

/// <summary>The tools moved onto the typed result, which answer JSON only, and the test for a call that asked for it.</summary>
internal static class TypedTools
{
    static readonly IReadOnlySet<string> Moved = new HashSet<string>(StringComparer.Ordinal) { ToolNames.Remove };

    /// <summary>Does <paramref name="tool"/> answer JSON whatever the call asks?</summary>
    internal static bool AnswersJson(string? tool) => tool is not null && Moved.Contains(tool);

    /// <summary>Does this call answer JSON: a moved tool, or <c>format="json"</c> on any other?</summary>
    internal static bool AnswersJson(string? tool, IDictionary<string, JsonElement>? args) =>
        AnswersJson(tool)
        || (args is not null && args.TryGetValue("format", out var f) && f.ValueKind == JsonValueKind.String
            && string.Equals(f.GetString()?.Trim(), "json", StringComparison.OrdinalIgnoreCase));
}

/// <summary>The head every typed answer opens with, in this order: <c>ok</c>, <c>epoch</c>, <c>excluded_plugins</c> when
/// the build lost plugins, then <c>notes</c> (the order's note first, then the degraded-order note, then the tool's).</summary>
internal sealed record Envelope(bool Ok, OrderStamp? Stamp, IReadOnlyList<Note> Notes)
{
    /// <summary>Append the envelope's members, the opening brace included, with <paramref name="lead"/> ahead of the notes.</summary>
    internal void WriteOpen(StringBuilder sb, IReadOnlyList<Note> lead)
    {
        sb.Append('{');
        Member(sb, "ok", Ok, first: true);
        WriteStamp(sb, Stamp);
        Member(sb, "notes", NotesOf(lead, Stamp, Notes));
    }

    /// <summary><c>epoch</c>, and <c>excluded_plugins</c> beside it when the build lost plugins: every answer and error.</summary>
    internal static void WriteStamp(StringBuilder sb, OrderStamp? stamp)
    {
        Member(sb, "epoch", stamp?.Epoch);
        if (stamp is { Degraded: true } s) Member(sb, "excluded_plugins", s.ExcludedPlugins.Select(PluginName.Of).ToList());
    }

    /// <summary>The notes in their one order: the lead, the degraded-order note, the answer's own.</summary>
    internal static List<Note> NotesOf(IReadOnlyList<Note> lead, OrderStamp? stamp, IReadOnlyList<Note> own)
    {
        var notes = lead.ToList();
        if (stamp?.Note is { } degraded) notes.Add(Sentences.OrderDegraded.Note(("text", degraded)));
        notes.AddRange(own);
        return notes;
    }

    /// <summary>The member names the envelope owns; a tool's head may not reuse one.</summary>
    internal static readonly IReadOnlySet<string> Keys = new HashSet<string>(StringComparer.Ordinal)
        { "ok", "epoch", "excluded_plugins", "notes", "next", "page", "cut", "accounting", "error" };

    /// <summary>One <c>"name":value</c> member, comma-led unless first.</summary>
    internal static void Member(StringBuilder sb, string name, object? value, bool first = false) =>
        Raw(sb, name, ResultJson.Of(value), first);

    /// <summary>One member whose value is already JSON.</summary>
    internal static void Raw(StringBuilder sb, string name, string json, bool first = false)
    {
        if (!first) sb.Append(',');
        sb.Append('"').Append(name).Append("\":").Append(json);   // member names are snake_case ASCII, nothing to escape
    }
}
