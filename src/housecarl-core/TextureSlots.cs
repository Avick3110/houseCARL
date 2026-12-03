using System.Text.Json;
using NiflySharp.Enums;

namespace HousecarlCore;

/// <summary>Whether a Skyrim lighting shape's shader reads a texture-set slot: it does, it never does, or no source
/// settles it.</summary>
public enum SlotRead { Read, NotRead, Unsettled }

/// <summary>What one slot of one shape is: its meaning where read (<paramref name="Name"/>), else unsettled or not read.</summary>
public sealed record TextureSlotUse(SlotRead Read, string? Name)
{
    /// <summary>The name, else "unsettled" or "not read": how every surface labels the slot.</summary>
    public string Label => Name ?? (Read == SlotRead.Unsettled ? "unsettled" : "not read");
}

/// <summary>A shader-type set and the two flag words' masks, resolved from their NiflySharp names once at load.</summary>
public readonly record struct ShapeMatch(ulong Types, uint Flags1, uint Flags2)
{
    /// <summary>The type is in the set (an empty set takes any type) and every masked flag is set.</summary>
    public bool Matches(BSLightingShaderType type, uint flags1, uint flags2)
        => (Types == 0 || (Types & (1UL << (int)type)) != 0) && (flags1 & Flags1) == Flags1 && (flags2 & Flags2) == Flags2;

    /// <summary>Resolve type names and "SLSF1.Name" / "SLSF2.Name" flags; a name NiflySharp does not know throws, naming it.</summary>
    public static ShapeMatch Of(IEnumerable<string> types, IEnumerable<string> flags)
    {
        ulong t = 0; uint f1 = 0, f2 = 0;
        foreach (var name in types) t |= 1UL << (int)TextureSlotTable.Type(name);
        foreach (var flag in flags)
        {
            var (first, bit) = TextureSlotTable.FlagBit(flag);
            if (first) f1 |= bit; else f2 |= bit;
        }
        return new(t, f1, f2);
    }
}

/// <summary>One rule of the table: shader types (any of; none = any) and flags (all of; none = no flag needed).</summary>
public sealed record SlotRule(string? Name, IReadOnlyList<string> Types, IReadOnlyList<string> Flags, string Source, string? Why)
{
    /// <summary>The types and flags as masks, for the per-slot lookup.</summary>
    public ShapeMatch Match { get; } = ShapeMatch.Of(Types, Flags);
}

/// <summary>One slot's row: a meaning every shape reads, or the read rules, the unsettled rules and its True PBR meaning.</summary>
public sealed record SlotRow(int Slot, string NifXml, string? Universal, IReadOnlyList<SlotRule> Reads, IReadOnlyList<SlotRule> Unsettled,
                             string? PbrName, string Source);

/// <summary>One pixel finding kind: its token, the rule that raises it, and the source that makes it real.</summary>
public sealed record PixelFindingRule(string Kind, string Rule, string Source);

/// <summary>The pixel rules of the table: the alpha-test rule coverage counts by, the relation thresholds, the numbers the
/// pixel findings read, and the finding kinds.</summary>
public sealed record PixelRules(string AlphaTest, double Derived, double Edited, string RelationSource,
                                int NearBlack, double NearBlackShare, double CoverageLoss, IReadOnlyList<PixelFindingRule> Findings);

/// <summary>The slot table (texture-slots.json): which texture-set slot a Skyrim SE lighting shape reads and what it
/// holds, by shader type, flags and the True PBR bit. nif_inspect's slot names read it; the generator prints it into the
/// texture-reference skill. Contract in docs/architecture/nif.md, Slot table.</summary>
public sealed record TextureSlotTable(
    IReadOnlyDictionary<string, string> Sources,
    string PbrFlag, string PbrType, string PbrSource, string PbrOtherType,
    IReadOnlyList<SlotRule> UnsettledTypes,
    IReadOnlyList<SlotRow> Slots,
    IReadOnlyList<(string Field, int Slot)> Txst, string TxstSource,
    IReadOnlyList<string> NifScanUnsupported, string NifScanSource,
    PixelRules Pixels)
{
    static TextureSlotTable? _shipped;
    static readonly TextureSlotUse NotRead = new(SlotRead.NotRead, null), Unsettled = new(SlotRead.Unsettled, null);

    /// <summary>The embedded table (memoized); a type or flag NiflySharp does not name fails the load, naming it.</summary>
    public static TextureSlotTable Shipped => _shipped ??= From(EmbeddedJson.Read("texture-slots.json", "texture slot table"));

    readonly ShapeMatch _pbr = ShapeMatch.Of(Array.Empty<string>(), new[] { PbrFlag });
    readonly BSLightingShaderType _pbrType = Type(PbrType);

    /// <summary>The slot's use on a shape with this shader type and flag words.</summary>
    public TextureSlotUse Use(int slot, BSLightingShaderType type, uint flags1, uint flags2)
    {
        if (slot < 0 || slot >= Slots.Count) return NotRead;
        var row = Slots[slot];
        if (row.Universal is { } u) return new(SlotRead.Read, u);
        if (row.Reads.Count == 0 && row.Unsettled.Count == 0) return NotRead;   // never read, on any shape

        if (_pbr.Matches(type, flags1, flags2))
            return type != _pbrType ? Unsettled : row.PbrName is { } p ? new(SlotRead.Read, p) : NotRead;
        if (First(UnsettledTypes, type, flags1, flags2) is not null) return Unsettled;
        if (First(row.Reads, type, flags1, flags2) is { } read) return new(SlotRead.Read, read.Name);
        return First(row.Unsettled, type, flags1, flags2) is not null ? Unsettled : NotRead;
    }

    static SlotRule? First(IReadOnlyList<SlotRule> rules, BSLightingShaderType type, uint flags1, uint flags2)
    {
        for (int i = 0; i < rules.Count; i++)
            if (rules[i].Match.Matches(type, flags1, flags2)) return rules[i];
        return null;
    }

    /// <summary>The word (true = SLSF1) and bit a "SLSF1.Name" or "SLSF2.Name" flag names, as NiflySharp's enums give it.</summary>
    public static (bool First, uint Bit) FlagBit(string flag) => flag.Split('.', 2) switch
    {
        ["SLSF1", var n] when Enum.TryParse<SkyrimShaderPropertyFlags1>(n, out var f) && Enum.IsDefined(f) => (true, (uint)f),
        ["SLSF2", var n] when Enum.TryParse<SkyrimShaderPropertyFlags2>(n, out var f) && Enum.IsDefined(f) => (false, (uint)f),
        _ => throw new InvalidOperationException($"texture slot table: '{flag}' is not a flag NiflySharp names; spell it SLSF1.<name> or SLSF2.<name>."),
    };

    /// <summary>The shader type NiflySharp names <paramref name="name"/>; any other name throws, naming it.</summary>
    public static BSLightingShaderType Type(string name)
        => Enum.TryParse<BSLightingShaderType>(name, out var t) && Enum.IsDefined(t) ? t
           : throw new InvalidOperationException($"texture slot table: '{name}' is not a shader type NiflySharp names.");

    /// <summary>Parse a table from source text; a shader type or flag NiflySharp does not name throws, naming it.</summary>
    public static TextureSlotTable From(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var pbr = root.GetProperty("pbr");
        var txst = root.GetProperty("txst");
        var nifScan = root.GetProperty("nifscanUnsupported");
        return new TextureSlotTable(
            root.GetProperty("sources").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!),
            Text(pbr, "flag"), Text(pbr, "type"), Text(pbr, "source"), Text(pbr, "otherType"),
            root.GetProperty("unsettledTypes").EnumerateArray().Select(Rule).ToList(),
            root.GetProperty("slots").EnumerateArray().Select(Row).ToList(),
            txst.GetProperty("fields").EnumerateArray().Select(f => (Text(f, "field"), f.GetProperty("slot").GetInt32())).ToList(),
            Text(txst, "source"),
            nifScan.GetProperty("formats").EnumerateArray().Select(f => f.GetString()!).ToList(), Text(nifScan, "source"),
            PixelRulesOf(root.GetProperty("pixels")));
    }

    static PixelRules PixelRulesOf(JsonElement p)
    {
        var rel = p.GetProperty("relation");
        return new PixelRules(Text(p, "alphaTest"), rel.GetProperty("derived").GetDouble(), rel.GetProperty("edited").GetDouble(), Text(rel, "source"),
                              p.GetProperty("nearBlack").GetInt32(), p.GetProperty("nearBlackShare").GetDouble(), p.GetProperty("coverageLoss").GetDouble(),
                              p.GetProperty("findings").EnumerateArray().Select(f => new PixelFindingRule(Text(f, "kind"), Text(f, "rule"), Text(f, "source"))).ToList());
    }

    static SlotRow Row(JsonElement e)
    {
        List<SlotRule> Rules(string key) => e.TryGetProperty(key, out var a) ? a.EnumerateArray().Select(Rule).ToList() : new();
        string? pbr = e.TryGetProperty("pbr", out var p) && p.ValueKind == JsonValueKind.Object ? Text(p, "name") : null;
        string? universal = e.TryGetProperty("universal", out var u) ? u.GetString() : null;
        string source = e.TryGetProperty("source", out var s) ? s.GetString()! : "";
        return new SlotRow(e.GetProperty("slot").GetInt32(), Text(e, "nifxml"), universal, Rules("read"), Rules("unsettled"), pbr, source);
    }

    static SlotRule Rule(JsonElement e)
    {
        List<string> List(string key) => e.TryGetProperty(key, out var a) ? a.EnumerateArray().Select(x => x.GetString()!).ToList() : new();
        return new SlotRule(e.TryGetProperty("name", out var n) ? n.GetString() : null, List("types"), List("flags"), Text(e, "source"),
                            e.TryGetProperty("why", out var w) ? w.GetString() : null);
    }

    static string Text(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.GetString() is { } s ? s
        : throw new InvalidOperationException($"texture slot table: a block has no '{key}'.");
}
