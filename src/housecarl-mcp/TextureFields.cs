using System.Text.Json;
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
        new("provider_kind", null, (r, _) => r.ProviderKind, Label: true),
        new("provider_mod", null, (r, _) => r.ProviderMod),
        new("wins", null, (r, _) => r.Wins, Label: true),
        new("provider_count", null, (r, _) => r.ProviderCount),
        new("generated", null, (r, _) => r.Generated),
        new("size_bytes", "bytes (an archived copy's unpacked length)", (r, _) => r.Header?.Bytes),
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
        new("identical_to", null, (r, _) => r.IdenticalTo, Asked: a => a.Copies == TextureCopies.All, Label: true),
        new("pixels_0_255", "the decoded byte, 0-255 for each channel's min, max and mean (alpha shares: of the image's texels; slice and mip: indexes; width_px, height_px: px)", (r, _) => Stats(r, isFloat: false),
            Asked: a => a.Pixels, OnlyWhenSet: true),
        new("pixels_float", "the decoded float for each channel's min, max and mean (alpha shares: of the image's texels; slice and mip: indexes; width_px, height_px: px)", (r, _) => Stats(r, isFloat: true),
            Asked: a => a.Pixels, OnlyWhenSet: true),
        new("pixel_error", null, (r, _) => r.PixelError, Asked: a => a.Pixels, OnlyWhenSet: true, Label: true),
        new("images", null, (r, _) => r.Images, Asked: a => a.Images is not null, OnlyWhenSet: true),
        new("caveats", null, (r, a) => r.Header is null ? null : Caveats(r.Header, a)),
        new("error", null, (r, _) => r.Error, OnlyWhenSet: true, Label: true),
    ];

    /// <summary>The columns a call with <paramref name="ask"/> writes, in order.</summary>
    internal static IEnumerable<TextureField> For(TextureAsk ask) => All.Where(f => f.Asked?.Invoke(ask) ?? true);

    /// <summary>The keys every image panel's label band prints, in order: the labelled columns written on every row.</summary>
    internal static IReadOnlyList<string> BandKeys(TextureAsk ask) => For(ask).Where(f => f.Label && !f.OnlyWhenSet).Select(f => f.Key).ToList();

    /// <summary>A row's label lines, "key: value", each value spelled as the row's JSON writes it (a string bare, a list in
    /// brackets); <c>InPanel</c> marks a column written only where set (an error), which an empty panel prints.</summary>
    internal static IReadOnlyList<(string Line, bool InPanel)> LabelLines(TextureRow r, TextureAsk ask) =>
        For(ask).Where(f => f.Label).Select(f => (f, v: f.Get(r, ask))).Where(x => x.v is not null || !x.f.OnlyWhenSet)
                .Select(x => ($"{x.f.Key}: {Text(x.v)}", x.f.OnlyWhenSet)).ToList();

    static string Text(object? v) => v switch
    {
        null => "null",
        string s => s,
        bool b => b ? "true" : "false",
        IEnumerable<string> list => "[" + string.Join(", ", list) + "]",
        IFormattable n => n.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException($"a label column has no text for {v.GetType().Name}"),
    };

    /// <summary>The keys in order, the row_schema's column order.</summary>
    internal static IReadOnlyList<string> Keys(TextureAsk ask) => For(ask).Select(f => f.Key).ToList();

    /// <summary>The units the keys name, one sentence for a result file's manifest.</summary>
    internal static string UnitsNote(TextureAsk ask) =>
        "Units: " + string.Join(", ", For(ask).Where(f => f.Unit is not null).Select(f => $"{f.Key} in {f.Unit}")) + ".";

    /// <summary>Under pixels, the mip levels asked, as the inline head and the to_file= query echo them.</summary>
    internal static IEnumerable<KeyValuePair<string, string>> MipsEcho(TextureAsk ask) =>
        ask.Pixels ? [new("mips", ask.Mips.Echo)] : [];

    /// <summary>Under pixels, what the inline head adds: <see cref="MipsEcho"/> and <see cref="MipsNote"/>.</summary>
    internal static IEnumerable<KeyValuePair<string, string>> PixelHead(TextureAsk ask) =>
        ask.Pixels ? [.. MipsEcho(ask), new("pixel_note", MipsNote(ask))] : [];

    /// <summary>Which mips the pixel entries cover, and how to ask for the rest.</summary>
    internal static string MipsNote(TextureAsk ask) => ask.Mips.Levels switch
    {
        null => "The pixel entries cover every mip of every slice.",
        [0] => "The pixel entries cover mip 0, the full-size image, of every slice (each cube face and array item); a row's " +
               "'mips' is its chain's length, and project.mips asks for the smaller ones: a list of levels such as [0, 1], or \"all\".",
        var levels => $"The pixel entries cover mip(s) {string.Join(", ", levels)} of every slice (each cube face and array item); " +
                       "a level past a copy's chain (its 'mips' is the chain's length) is left out of that copy's entries, and " +
                       "project.mips=\"all\" gives every level.",
    };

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
                case PixelFacts facts: WriteStats(w, facts.Images); break;
                case IReadOnlyList<TextureImageFile> files: WriteImages(w, files); break;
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

    /// <summary>The row's pixel facts under the key for their unit: an 8-bit decode's under pixels_0_255, a float one's
    /// under pixels_float; null under the other.</summary>
    static PixelFacts? Stats(TextureRow r, bool isFloat) => r.Pixels is { } p && p.Float == isFloat ? p : null;

    static readonly string[] Channels = ["r", "g", "b", "a"];

    /// <summary>One object per slice and mip: its place and size, each channel's min, max and mean, and the alpha shares.</summary>
    static void WriteStats(Utf8JsonWriter w, IReadOnlyList<PixelStats> stats)
    {
        w.WriteStartArray();
        foreach (var s in stats)
        {
            w.WriteStartObject();
            w.WriteNumber("slice", s.Slice);
            w.WriteNumber("mip", s.Mip);
            w.WriteNumber("width_px", s.Width);
            w.WriteNumber("height_px", s.Height);
            for (int c = 0; c < 4; c++)
            {
                w.WriteNumber(Channels[c] + "_min", s.Min[c]);
                w.WriteNumber(Channels[c] + "_max", s.Max[c]);
                w.WriteNumber(Channels[c] + "_mean", s.Mean[c]);
            }
            w.WriteNumber("alpha_zero_share", s.AlphaZeroShare);
            w.WriteNumber("alpha_full_share", s.AlphaFullShare);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>One object per PNG: which image and part, its file, whether it was written, and what was at that file
    /// before, in place's keys.</summary>
    static void WriteImages(Utf8JsonWriter w, IReadOnlyList<TextureImageFile> files)
    {
        w.WriteStartArray();
        foreach (var f in files)
        {
            w.WriteStartObject();
            w.WriteString("kind", f.Kind);
            w.WriteNumber("part", f.Part);
            w.WriteNumber("parts", f.Parts);
            w.WriteString("file", f.File);
            w.WriteBoolean("written", f.Error is null);
            w.WriteBoolean("replaced", f.Prior is { } p && p != PriorFile.None);
            w.WriteBoolean("replaced_same_bytes", f.Prior == PriorFile.SameBytes);
            JsonWire.WriteNullable(w, "replaced_note", ReplacedNote(f.Prior));
            JsonWire.WriteNullable(w, "error", f.Error);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>What was at an image's file before this call wrote it, or null for nothing.</summary>
    static string? ReplacedNote(PriorFile? prior) => prior switch
    {
        PriorFile.SameBytes => WriteSentences.Twins.FileSameBytes,
        PriorFile.Replaced => ImageReplaced,
        _ => null,
    };

    /// <summary>The note for an image file that replaced other bytes at its path.</summary>
    internal const string ImageReplaced =
        "another file was at that path in the images folder and has been REPLACED; houseCARL keeps no backup.";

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
