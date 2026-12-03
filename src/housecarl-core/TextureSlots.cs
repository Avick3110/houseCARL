using System.Text.Json;
using NiflySharp.Enums;

namespace HousecarlCore;

/// <summary>Whether a Skyrim lighting shape's shader reads a texture-set slot: it does, it never does, or no source
/// settles it.</summary>
public enum SlotRead { Read, NotRead, Unsettled }

/// <summary>What one slot of one shape is: its meaning where read (<paramref name="Name"/>), or why it is unsettled.</summary>
public sealed record TextureSlotUse(SlotRead Read, string? Name, string? Why = null)
{
    /// <summary>The name, else "unsettled" or "not read": how every surface labels the slot.</summary>
    public string Label => Name ?? (Read == SlotRead.Unsettled ? "unsettled" : "not read");
}

/// <summary>One rule of the table: shader types (any of; none = any) and flags (all of; none = no flag needed).</summary>
public sealed record SlotRule(string? Name, IReadOnlyList<string> Types, IReadOnlyList<string> Flags, string Source, string? Why);

/// <summary>One slot's row: a meaning every shape reads, or the read rules, the unsettled rules and its True PBR meaning.</summary>
public sealed record SlotRow(int Slot, string NifXml, string? Universal, IReadOnlyList<SlotRule> Reads, IReadOnlyList<SlotRule> Unsettled,
                             string? PbrName, string Source);

/// <summary>The slot table (texture-slots.json): which texture-set slot a Skyrim SE lighting shape reads and what it
/// holds, by shader type, flags and the True PBR bit. nif_inspect's slot names read it; the generator prints it into the
/// texture-reference skill. Contract in docs/architecture/nif.md, Slot table.</summary>
public sealed record TextureSlotTable(
    IReadOnlyDictionary<string, string> Sources,
    string PbrFlag, string PbrType, string PbrSource, string PbrOtherType,
    IReadOnlyList<SlotRule> UnsettledTypes,
    IReadOnlyList<SlotRow> Slots,
    IReadOnlyList<(string Field, int Slot)> Txst, string TxstSource)
{
    static TextureSlotTable? _shipped;

    /// <summary>The embedded table (memoized); a type or flag NiflySharp does not name fails the load, naming it.</summary>
    public static TextureSlotTable Shipped => _shipped ??= From(EmbeddedJson.Read("texture-slots.json", "texture slot table"));

    /// <summary>The slot's use on a shape with this shader type and flag words.</summary>
    public TextureSlotUse Use(int slot, BSLightingShaderType type, uint flags1, uint flags2)
    {
        if (slot < 0 || slot >= Slots.Count) return new(SlotRead.NotRead, null);
        var row = Slots[slot];
        if (row.Universal is { } u) return new(SlotRead.Read, u);
        if (row.Reads.Count == 0 && row.Unsettled.Count == 0) return new(SlotRead.NotRead, null);   // never read, on any shape
        var typeName = type.ToString();
        bool Has(string flag) => (FlagBit(flag) & (flag.StartsWith("SLSF1.", StringComparison.Ordinal) ? flags1 : flags2)) != 0;
        bool Matches(SlotRule r) => (r.Types.Count == 0 || r.Types.Contains(typeName)) && r.Flags.All(Has);

        if (Has(PbrFlag))
            return typeName == PbrType ? new(row.PbrName is null ? SlotRead.NotRead : SlotRead.Read, row.PbrName)
                                       : new(SlotRead.Unsettled, null, PbrOtherType);
        if (UnsettledTypes.FirstOrDefault(Matches) is { } ut) return new(SlotRead.Unsettled, null, ut.Why);
        if (row.Reads.FirstOrDefault(Matches) is { } read) return new(SlotRead.Read, read.Name);
        if (row.Unsettled.FirstOrDefault(Matches) is { } open) return new(SlotRead.Unsettled, null, open.Why);
        return new(SlotRead.NotRead, null);
    }

    /// <summary>The bit a "SLSF1.Name" or "SLSF2.Name" flag names, as NiflySharp's enums give it.</summary>
    public static uint FlagBit(string flag) => flag.Split('.', 2) switch
    {
        ["SLSF1", var n] when Enum.TryParse<SkyrimShaderPropertyFlags1>(n, out var f) && Enum.IsDefined(f) => (uint)f,
        ["SLSF2", var n] when Enum.TryParse<SkyrimShaderPropertyFlags2>(n, out var f) && Enum.IsDefined(f) => (uint)f,
        _ => throw new InvalidOperationException($"texture slot table: '{flag}' is not a flag NiflySharp names; spell it SLSF1.<name> or SLSF2.<name>."),
    };

    /// <summary>Parse a table from source text; a shader type or flag NiflySharp does not name throws, naming it.</summary>
    public static TextureSlotTable From(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var sources = root.GetProperty("sources").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        var pbr = root.GetProperty("pbr");
        var slots = root.GetProperty("slots").EnumerateArray().Select(Row).ToList();
        for (int i = 0; i < slots.Count; i++)
            if (slots[i].Slot != i) throw new InvalidOperationException($"texture slot table: row {i} is slot {slots[i].Slot}; rows run 0, 1, 2 in order.");
        var txst = root.GetProperty("txst");
        var table = new TextureSlotTable(sources,
            Text(pbr, "flag"), Text(pbr, "type"), Text(pbr, "source"), Text(pbr, "otherType"),
            root.GetProperty("unsettledTypes").EnumerateArray().Select(Rule).ToList(),
            slots,
            txst.GetProperty("fields").EnumerateArray().Select(f => (Text(f, "field"), f.GetProperty("slot").GetInt32())).ToList(),
            Text(txst, "source"));
        FlagBit(table.PbrFlag);
        Type(table.PbrType);
        foreach (var r in table.UnsettledTypes.Concat(slots.SelectMany(s => s.Reads.Concat(s.Unsettled))))
        {
            foreach (var t in r.Types) Type(t);
            foreach (var f in r.Flags) FlagBit(f);
        }
        return table;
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

    static void Type(string name)
    {
        if (!Enum.TryParse<BSLightingShaderType>(name, out var t) || !Enum.IsDefined(t))
            throw new InvalidOperationException($"texture slot table: '{name}' is not a shader type NiflySharp names.");
    }

    static string Text(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.GetString() is { } s ? s
        : throw new InvalidOperationException($"texture slot table: a block has no '{key}'.");
}
