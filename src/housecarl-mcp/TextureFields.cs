using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HousecarlMcp;

// TextureFields — the one field table a texture row is written from: every JSON key, the result file's row_schema and
// its units note come from it, so they cannot disagree.

/// <summary>One column: its key, the unit its key names (null when none), what it reads off a row, when the call asks
/// for it (null: always), whether it is written only where it has a value, and whether an image panel's label prints it.</summary>
internal sealed record TextureField(string Key, string? Unit, Func<TextureRow, TextureAsk, object?> Get,
                                    Func<TextureAsk, bool>? Asked = null, bool OnlyWhenSet = false, bool Label = false);

internal static partial class TextureFields
{
    internal static readonly IReadOnlyList<TextureField> All =
    [
        new("path", null, (r, _) => r.Path),
        new("provider", null, (r, _) => r.Provider, Label: true),
        new("provider_kind", null, (r, _) => r.ProviderKind),
        new("provider_mod", null, (r, _) => r.ProviderMod),
        new("wins", null, (r, _) => r.Wins, Label: true),
        new("provider_count", null, (r, _) => r.ProviderCount),
        new("generated", null, (r, _) => r.Generated),
        new("size_bytes", "bytes (an archived copy's unpacked length)", (r, _) => r.Header?.Bytes, Label: true),
        new("header_kind", null, (r, _) => r.Header?.HeaderKind?.ToString().ToLowerInvariant()),
        new("format", null, (r, _) => r.Header?.Format, Label: true),
        new("legacy_format", null, (r, _) => r.Header?.LegacyFormat),
        new("width_px", "px", (r, _) => Dds(r)?.Width, Label: true),
        new("height_px", "px", (r, _) => Dds(r)?.Height, Label: true),
        new("depth_px", "px", (r, _) => Dds(r)?.Depth),
        new("array_size", null, (r, _) => Dds(r)?.ArraySize),
        new("mips", null, (r, _) => Dds(r)?.Mips, Label: true),
        new("mip_chain", null, (r, _) => r.Header?.Chain is { } c ? Snake(c) : null, Label: true),
        new("cubemap", null, (r, _) => Dds(r)?.Cubemap),
        new("srgb", null, (r, _) => Dds(r)?.Srgb, Label: true),
        new("alpha_storage", null, (r, _) => r.Header?.Alpha is { } a ? Snake(a) : null, Label: true),
        new("validity", null, (r, _) => r.Header?.Validity.Select(v => Snake(v)).ToList()),
        new("vram_bytes", "bytes", (r, _) => r.Header?.VramBytes, Asked: a => a.Vram),
        new("identical_to", null, (r, _) => r.IdenticalTo, Asked: a => a.Copies == TextureCopies.All),
        new("class", null, (r, _) => r.Class, Asked: a => a.Reach, Label: true),
        new("class_source", null, (r, _) => r.ClassSource, Asked: a => a.Reach),
        new("slot_use", null, (r, _) => r.SlotUse is { } s ? SlotUseJson(s) : null, Asked: a => a.Reach),
        new("pixel_error", null, (r, _) => r.PixelError, Asked: a => a.Pixels, OnlyWhenSet: true),
        new("alpha_by_mip", "alpha 0-255; coverage a share of texels", (r, _) => r.Pixels is { } p ? AlphaJson(p) : null, Asked: a => a.Pixels),
        new("normal", "length of 2c-1; shares of texels", (r, _) => r.Pixels?.Normal is { } n ? NormalJson(n) : null, Asked: a => a.Pixels),
        new("halves_corr_left_right", null, (r, _) => Round(r.Pixels?.HalvesLeftRight), Asked: a => a.Pixels),
        new("halves_corr_top_bottom", null, (r, _) => Round(r.Pixels?.HalvesTopBottom), Asked: a => a.Pixels),
        new("relations", null, (r, _) => r.Relations is { } l ? RelationsJson(l) : null, Asked: a => a.Pixels && a.Copies == TextureCopies.All),
        new("findings", null, (r, _) => r.Findings is { } f ? FindingsJson(f) : null, Asked: a => a.Pixels),
        new("images", null, (r, _) => r.Images is { } i ? ImagesJson(i) : null, Asked: a => a.Images is not null),
        new("caveats", null, (r, a) => r.Header is null ? null : Caveats(r, r.Header, a)),
        new("error", null, (r, _) => r.Error, OnlyWhenSet: true),
    ];

    /// <summary>The keys an image panel's label prints, in order.</summary>
    internal static IReadOnlyList<string> LabelKeys(TextureAsk ask) => For(ask).Where(f => f.Label).Select(f => f.Key).ToList();

    /// <summary>A row's label lines, "key: value", each value spelled as the row's JSON writes it (a string bare).</summary>
    internal static IEnumerable<string> LabelLines(TextureRow r, TextureAsk ask)
        => For(ask).Where(f => f.Label).Select(f => $"{f.Key}: {Text(f.Get(r, ask))}");

    static string Text(object? v) => v switch
    {
        null => "null",
        string s => s,
        bool b => b ? "true" : "false",
        IFormattable n => n.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException($"a label field has no text for {v.GetType().Name}"),
    };

    static double? Round(double? v) => v is { } d ? Math.Round(d, 4) : null;

    static JsonArray SlotUseJson(IReadOnlyList<SlotUseGroup> groups) => new(groups.Select(g => (JsonNode)new JsonObject
    {
        ["slot"] = g.Slot, ["site"] = g.Site, ["use"] = g.Use, ["read"] = g.Read,
        ["via"] = new JsonArray(g.Via.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()),
        ["uses"] = g.Uses, ["meshes"] = g.Meshes, ["records"] = g.Records, ["records_assumed"] = g.RecordsAssumed,
        ["runtime_head_uses"] = g.RuntimeHeadUses,
    }).ToArray());

    static JsonArray AlphaJson(PixelFacts p) => new(p.AlphaByMip.Select(m => (JsonNode)new JsonObject
    {
        ["mip"] = m.Mip, ["width_px"] = m.Width, ["height_px"] = m.Height, ["min"] = m.Min, ["max"] = m.Max, ["mean"] = Round(m.Mean),
        ["coverage"] = new JsonArray(p.Thresholds.Select((t, i) => (JsonNode)new JsonObject { ["threshold"] = t, ["share"] = Round(m.Coverage[i]) }).ToArray()),
    }).ToArray());

    static JsonObject NormalJson(NormalFacts n) => new()
    {
        ["length_mean"] = Round(n.LengthMean), ["z_negative_share"] = Round(n.ZNegativeShare),
        ["alpha_zero_texels"] = n.AlphaZeroTexels, ["near_black_where_alpha_zero_share"] = Round(n.NearBlackShare),
    };

    static JsonArray RelationsJson(IReadOnlyList<CopyRelation> l) => new(l.Select(x => (JsonNode)new JsonObject
    {
        ["provider"] = x.Provider, ["relation"] = x.Relation, ["correlation"] = Round(x.Correlation),
    }).ToArray());

    static JsonArray FindingsJson(IReadOnlyList<PixelFinding> l) => new(l.Select(f =>
    {
        var evidence = new JsonObject();
        foreach (var (k, v) in f.Evidence) evidence[k] = Round(v);
        return (JsonNode)new JsonObject { ["kind"] = f.Kind, ["mesh"] = f.Mesh, ["shape"] = f.Shape, ["shapes"] = f.Shapes, ["evidence"] = evidence };
    }).ToArray());

    static JsonArray ImagesJson(IReadOnlyList<TextureImageFile> l) => new(l.Select(i => (JsonNode)new JsonObject
    {
        ["kind"] = i.Kind, ["path"] = i.Path, ["written"] = i.Error is null,
        ["replaced"] = i.Prior is { } p && p != PriorFile.None, ["replaced_same_bytes"] = i.Prior == PriorFile.SameBytes,
        ["replaced_note"] = i.Prior switch
        {
            PriorFile.SameBytes => "the image already at that path held these bytes.",
            PriorFile.Replaced => "an image already at that path was replaced; houseCARL keeps no backup.",
            _ => null,
        },
        ["error"] = i.Error,
    }).ToArray());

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
                case double d: w.WriteNumberValue(d); break;
                case JsonNode n: n.WriteTo(w); break;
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
    static List<string> Caveats(TextureRow r, TextureHeader h, TextureAsk ask)
    {
        var c = new List<string>();
        if (ask.Vram && h.VramBytes is not null)
        {
            c.Add("installed_not_resident");
            if (h.VramInferred) c.Add("vram_inferred");
        }
        foreach (var v in h.Validity) c.Add("effect_unsettled:" + Snake(v));
        if (ask.Reach) c.Add("reach_records_meshes_rules");
        if (r.BindingUncertain) c.Add("bsa_binding_uncertain");
        // Coverage counts the texture's alpha; the shader tests it times material and vertex alpha, which no fact here reads.
        if (r.Pixels is { Thresholds.Count: > 0 }) c.Add("effect_unsettled:material_and_vertex_alpha");
        return c;
    }

    /// <summary>An enum value as a lower snake-case token: VanillaComplete is vanilla_complete, SideOver16384 side_over_16384.</summary>
    internal static string Snake<T>(T value) where T : struct, Enum => WordStart().Replace(value.ToString(), "_").ToLowerInvariant();

    [GeneratedRegex("(?<=[a-z])(?=[A-Z0-9])")]
    private static partial Regex WordStart();
}
