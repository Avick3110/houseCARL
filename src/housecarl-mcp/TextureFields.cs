using System.Text.Json;
using System.Text.RegularExpressions;

namespace HousecarlMcp;

// TextureFields — the one field table a texture row is written from: every JSON key, the result file's row_schema and
// its units note come from it, so they cannot disagree.

/// <summary>One column: its key, the unit its key names (null when none), what it reads off a row, when the call asks
/// for it (null: always), and whether it is written only where it has a value.</summary>
internal sealed record TextureField(string Key, string? Unit, Func<TextureRow, TextureAsk, object?> Get,
                                    Func<TextureAsk, bool>? Asked = null, bool OnlyWhenSet = false);

internal static partial class TextureFields
{
    internal static readonly IReadOnlyList<TextureField> All =
    [
        new("path", null, (r, _) => r.Path),
        new("provider", null, (r, _) => r.Provider),
        new("provider_kind", null, (r, _) => r.ProviderKind),
        new("provider_mod", null, (r, _) => r.ProviderMod),
        new("wins", null, (r, _) => r.Wins),
        new("provider_count", null, (r, _) => r.ProviderCount),
        new("generated", null, (r, _) => r.Generated),
        new("size_bytes", "bytes (an archived copy's unpacked length)", (r, _) => r.Header?.Bytes),
        new("header_kind", null, (r, _) => r.Header?.HeaderKind?.ToString().ToLowerInvariant()),
        new("format", null, (r, _) => r.Header?.Format),
        new("legacy_format", null, (r, _) => r.Header?.LegacyFormat),
        new("width_px", "px", (r, _) => Dds(r)?.Width),
        new("height_px", "px", (r, _) => Dds(r)?.Height),
        new("depth_px", "px", (r, _) => Dds(r)?.Depth),
        new("array_size", null, (r, _) => Dds(r)?.ArraySize),
        new("mips", null, (r, _) => Dds(r)?.Mips),
        new("mip_chain", null, (r, _) => r.Header?.Chain is { } c ? Snake(c) : null),
        new("cubemap", null, (r, _) => Dds(r)?.Cubemap),
        new("srgb", null, (r, _) => Dds(r)?.Srgb),
        new("alpha_storage", null, (r, _) => r.Header?.Alpha is { } a ? Snake(a) : null),
        new("validity", null, (r, _) => r.Header?.Validity.Select(v => Snake(v)).ToList()),
        new("vram_bytes", "bytes", (r, _) => r.Header?.VramBytes, Asked: a => a.Vram),
        new("identical_to", null, (r, _) => r.IdenticalTo, Asked: a => a.Copies == TextureCopies.All),
        new("caveats", null, (r, a) => r.Header is null ? null : Caveats(r.Header, a)),
        new("error", null, (r, _) => r.Error, OnlyWhenSet: true),
    ];

    /// <summary>The columns a call with <paramref name="ask"/> writes, in order.</summary>
    internal static IEnumerable<TextureField> For(TextureAsk ask) => All.Where(f => f.Asked?.Invoke(ask) ?? true);

    /// <summary>The keys in order, the row_schema's column order.</summary>
    internal static IReadOnlyList<string> Keys(TextureAsk ask) => For(ask).Select(f => f.Key).ToList();

    /// <summary>The units the keys name, one sentence for a result file's manifest.</summary>
    internal static string UnitsNote(TextureAsk ask) =>
        "Units: " + string.Join(", ", For(ask).Where(f => f.Unit is not null).Select(f => $"{f.Key} in {f.Unit}")) + ".";

    /// <summary>One row as a JSON object, every column from the table.</summary>
    internal static void WriteRow(Utf8JsonWriter w, TextureRow r, TextureAsk ask)
    {
        w.WriteStartObject();
        foreach (var f in For(ask))
        {
            var v = f.Get(r, ask);
            if (v is null && f.OnlyWhenSet) continue;
            w.WritePropertyName(f.Key);
            switch (v)
            {
                case null: w.WriteNullValue(); break;
                case string s: w.WriteStringValue(s); break;
                case bool b: w.WriteBooleanValue(b); break;
                case int i: w.WriteNumberValue(i); break;
                case long l: w.WriteNumberValue(l); break;
                case IEnumerable<string> list:
                    w.WriteStartArray();
                    foreach (var item in list) w.WriteStringValue(item);
                    w.WriteEndArray();
                    break;
                default: throw new InvalidOperationException($"texture field '{f.Key}' has no JSON spelling for {v.GetType().Name}");
            }
        }
        w.WriteEndObject();
    }

    /// <summary>The row's header when it is a DDS; the shape facts of a file that is not one are null, not zero.</summary>
    static TextureHeader? Dds(TextureRow r) => r.Header is { HeaderKind: not null } h ? h : null;

    /// <summary>What the row's figures do not settle: VRAM is installed cost, an inferred format's figure an inference,
    /// and what each validity fact does in game.</summary>
    static List<string> Caveats(TextureHeader h, TextureAsk ask)
    {
        var c = new List<string>();
        if (ask.Vram && h.VramBytes is not null)
        {
            c.Add("installed_not_resident");
            if (h.VramInferred) c.Add("vram_inferred");
        }
        foreach (var v in h.Validity) c.Add("effect_unsettled:" + Snake(v));
        return c;
    }

    /// <summary>An enum value as a lower snake-case token: VanillaComplete is vanilla_complete, SideOver16384 side_over_16384.</summary>
    internal static string Snake<T>(T value) where T : struct, Enum => WordStart().Replace(value.ToString(), "_").ToLowerInvariant();

    [GeneratedRegex("(?<=[a-z])(?=[A-Z0-9])")]
    private static partial Regex WordStart();
}
