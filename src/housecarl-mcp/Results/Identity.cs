using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using HousecarlCore;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace HousecarlMcp.Results;

// The seven identity types of the typed result: one name, one type, one format each; contract in
// docs/architecture/typed-result.md. Each is written as a JSON string (EditorID: null when the record has none).

/// <summary>A FormID, written <c>"013255:Skyrim.esm"</c>, the form every input takes.</summary>
[JsonConverter(typeof(IdentityConverter<FormIdValue>))]
internal readonly record struct FormIdValue(string Token) : IIdentity
{
    public static FormIdValue Of(FormKey key) => new(FormIdToken.Of(key));
    public string? Wire => Token;
    public static FormIdValue Read(string s) => new(s);
}

/// <summary>An EditorID; null when the record has none, never <c>""</c> or a placeholder.</summary>
[JsonConverter(typeof(IdentityConverter<EditorIdValue>))]
internal readonly record struct EditorIdValue(string? Value) : IIdentity
{
    public static EditorIdValue Of(string? editorId) => new(string.IsNullOrEmpty(editorId) ? null : editorId);
    public string? Wire => Value;
    public static EditorIdValue Read(string s) => Of(s);
}

/// <summary>A plugin, by its file name: <c>"Skyrim.esm"</c>.</summary>
[JsonConverter(typeof(IdentityConverter<PluginName>))]
internal readonly record struct PluginName(string Name) : IIdentity
{
    public static PluginName Of(string fileNameOrPath) => new(FormIdToken.Plugin(Path.GetFileName(fileNameOrPath)));
    public string? Wire => Name;
    public static PluginName Read(string s) => new(s);
}

/// <summary>An MO2 mod folder by its name; the game's own folder is <c>"Data"</c> and MO2's is <c>"overwrite"</c>.</summary>
[JsonConverter(typeof(IdentityConverter<ModName>))]
internal readonly record struct ModName(string Name) : IIdentity
{
    /// <summary>The folder a file sits in, by that folder's own name.</summary>
    public static ModName Holding(string filePath) => new(Path.GetFileName(Path.GetDirectoryName(filePath) ?? ""));
    public string? Wire => Name;
    public static ModName Read(string s) => new(s);
}

/// <summary>An archive, by its file name: <c>"Skyrim - Meshes0.bsa"</c>.</summary>
[JsonConverter(typeof(IdentityConverter<ArchiveName>))]
internal readonly record struct ArchiveName(string Name) : IIdentity
{
    public string? Wire => Name;
    public static ArchiveName Read(string s) => new(s);
}

/// <summary>A Data-relative path, forward slashes, case as resolved on disk.</summary>
[JsonConverter(typeof(IdentityConverter<DataPath>))]
internal readonly record struct DataPath(string Path) : IIdentity
{
    public static DataPath Of(string path) => new(path.Replace('\\', '/'));
    public string? Wire => Path;
    public static DataPath Read(string s) => Of(s);
}

/// <summary>A record type by its catalog name (<c>"Armor"</c>); <see cref="Signature"/> gives its four letters.</summary>
[JsonConverter(typeof(IdentityConverter<RecordTypeName>))]
internal readonly record struct RecordTypeName(string Name) : IIdentity
{
    public string? Wire => Name;
    public static RecordTypeName Read(string s) => new(s);

    static readonly ConcurrentDictionary<string, string?> Signatures = new(StringComparer.Ordinal);

    /// <summary>The type's xEdit signature (<c>"ARMO"</c>), off its Mutagen registration; null when Mutagen has no such record class.</summary>
    public string? Signature => Signatures.GetOrAdd(Name, static name =>
    {
        var concrete = typeof(SkyrimMod).Assembly.GetType("Mutagen.Bethesda.Skyrim." + name);
        var reg = concrete?.GetProperty("StaticRegistration", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        var f = reg?.GetType().GetField("TriggeringRecordType",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
        return f?.GetValue(reg) is RecordType rt ? rt.ToString() : null;
    });
}

/// <summary>What every identity type is: one string, or null where the type allows it.</summary>
internal interface IIdentity
{
    string? Wire { get; }
}

/// <summary>Writes an identity as its string, and reads it back for tests and the no-fact-lost script.</summary>
internal sealed class IdentityConverter<T> : JsonConverter<T> where T : struct, IIdentity
{
    static readonly Func<string, T> Reader =
        (Func<string, T>)Delegate.CreateDelegate(typeof(Func<string, T>), typeof(T).GetMethod("Read", BindingFlags.Public | BindingFlags.Static)!);

    public override bool HandleNull => false;

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        Reader(reader.GetString() ?? "");

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        if (value.Wire is { } s) writer.WriteStringValue(s); else writer.WriteNullValue();
    }
}

/// <summary>The D3 table as data: each identity key and the one type a result member under it (or under a role prefix
/// of it, <c>seed_formid</c>) must have.</summary>
internal static class IdentityKeys
{
    internal static readonly IReadOnlyDictionary<string, Type> Table = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        ["formid"] = typeof(FormIdValue),
        ["editorid"] = typeof(EditorIdValue),
        ["plugin"] = typeof(PluginName),
        ["mod"] = typeof(ModName),
        ["archive"] = typeof(ArchiveName),
        ["path"] = typeof(DataPath),
        ["type"] = typeof(RecordTypeName),
    };

    /// <summary>The names the design gives a non-Data path, so they keep a role suffix without being a <see cref="DataPath"/>:
    /// an output plugin is <c>output_path</c>, an absolute file on disk.</summary>
    internal static readonly IReadOnlySet<string> NotDataPaths = new HashSet<string>(StringComparer.Ordinal) { "output_path" };

    /// <summary>The identity type a member named <paramref name="key"/> must have, or null when the name is not an identity.</summary>
    internal static Type? Required(string key)
    {
        if (Table.TryGetValue(key, out var t)) return t;
        if (NotDataPaths.Contains(key)) return null;
        foreach (var (k, type) in Table)
            if (key.EndsWith("_" + k, StringComparison.Ordinal)) return type;
        return null;
    }
}
