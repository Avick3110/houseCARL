using System.Text.Json;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>Reading a typed answer (D1–D5) in a test: assert on members and sentence codes, never on wording, which
/// each catalogue entry pins once by its claim phrases.</summary>
internal static class TypedResult
{
    /// <summary>The answer's root object; fails when the answer is not one JSON document.</summary>
    public static JsonElement Root(string answer)
    {
        using var d = JsonDocument.Parse(answer);
        return d.RootElement.Clone();
    }

    /// <summary>A served answer's root: <c>ok:true</c>.</summary>
    public static JsonElement Served(string answer)
    {
        var root = Root(answer);
        Assert.True(root.GetProperty("ok").GetBoolean(), answer);
        return root;
    }

    /// <summary>An error's body (D5): <c>ok:false</c> and <c>error {code, text, input}</c>.</summary>
    public static (string Code, string Text, string? Input) Error(string answer)
    {
        var root = Root(answer);
        Assert.False(root.GetProperty("ok").GetBoolean(), answer);
        var e = root.GetProperty("error");
        return (e.GetProperty("code").GetString()!, e.GetProperty("text").GetString()!,
                e.GetProperty("input").ValueKind == JsonValueKind.Null ? null : e.GetProperty("input").GetString());
    }

    /// <summary>The codes of the answer's notes, in order.</summary>
    public static IReadOnlyList<string> NoteCodes(JsonElement root) =>
        root.GetProperty("notes").EnumerateArray().Select(n => n.GetProperty("code").GetString()!).ToList();

    /// <summary>The text of the one note under <paramref name="code"/>.</summary>
    public static string Note(JsonElement root, string code) =>
        Assert.Single(root.GetProperty("notes").EnumerateArray(), n => n.GetProperty("code").GetString() == code)
            .GetProperty("text").GetString()!;

    /// <summary>The answer's next calls.</summary>
    public static IReadOnlyList<JsonElement> Next(JsonElement root) => root.GetProperty("next").EnumerateArray().ToList();

    /// <summary>A row list's rows.</summary>
    public static IReadOnlyList<JsonElement> Rows(JsonElement root, string key) => root.GetProperty(key).EnumerateArray().ToList();

    /// <summary>A string member, null when JSON null.</summary>
    public static string? Str(JsonElement e, string name) =>
        e.GetProperty(name).ValueKind == JsonValueKind.Null ? null : e.GetProperty(name).GetString();
}
