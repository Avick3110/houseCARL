using System.Text;
using HousecarlCore;

namespace HousecarlGenerator;

/// <summary>Prints the texture slot table (texture-slots.json) into the texture-reference skill's marked regions, in
/// the region form RuntimeFormatSkillText rewrites; TextureSlotSourceTests holds the committed text to a fresh print.</summary>
public static class TextureSlotSkillText
{
    /// <summary>The skill-relative files that hold this table's regions, under <c>.claude/skills/</c>.</summary>
    public static readonly string[] Files = { "texture-reference/SKILL.md" };

    /// <summary>Every region's text by tag, printed from <paramref name="t"/>.</summary>
    public static IReadOnlyDictionary<string, string> Regions(TextureSlotTable t) => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["texture.slots"] = Slots(t),
        ["texture.txst"] = Txst(t),
        ["texture.formats"] = $"DDS formats NifScan says SSE does not support, by DXGI name or, where Microsoft maps none, D3D9 name: {string.Join(", ", t.NifScanUnsupported.Select(f => $"`{f}`"))} ({t.NifScanSource}). What such a file does in game is not settled by any engine source.",
        ["texture.pixels"] = Pixels(t.Pixels),
        ["texture.sources"] = string.Join("\n", t.Sources.Select(kv => $"- **{kv.Key}**: {kv.Value}.")),
    };

    static string Pixels(PixelRules p)
    {
        var sb = new StringBuilder();
        sb.Append($"- **Alpha test.** {p.AlphaTest}\n");
        sb.Append($"- **Relation between copies of one path.** Derived at {p.Derived} or more, edited from {p.Edited} up to that, different art below. {p.RelationSource}\n");
        sb.Append($"- **Numbers the findings read.** nearBlack {p.NearBlack} (of 255), nearBlackShare {p.NearBlackShare}, coverageLoss {p.CoverageLoss}.\n\n");
        sb.Append("| Finding | Raised when | Source |\n|---|---|---|\n");
        foreach (var f in p.Findings) sb.Append($"| `{f.Kind}` | {f.Rule} | {f.Source} |\n");
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>The shipped table's regions.</summary>
    public static IReadOnlyDictionary<string, string> Regions() => Regions(TextureSlotTable.Shipped);

    static string Slots(TextureSlotTable t)
    {
        var sb = new StringBuilder();
        sb.Append("| Slot | nif.xml name | Read as (first match wins, before Unsettled when) | Unsettled when | True PBR |\n|---|---|---|---|---|\n");
        foreach (var s in t.Slots)
        {
            var reads = s.Universal is { } u ? $"**{u}**, on every shader type ({s.Source})"
                : s.Reads.Count == 0 ? $"never ({s.Source})"
                : string.Join("; ", s.Reads.Select(r => $"**{r.Name}** when {When(r)} ({r.Source})"));
            var open = s.Unsettled.Count == 0 ? "—" : string.Join("; ", s.Unsettled.Select(r => $"{When(r)}: {r.Why} ({r.Source})"));
            var pbr = s.Universal is not null ? "same" : s.PbrName ?? "not read";
            sb.Append($"| {s.Slot} | {s.NifXml} | {reads} | {open} | {pbr} |\n");
        }
        sb.Append('\n').Append("Within a row the read rules come first, in order, and the first match names the slot; the Unsettled column applies only when no read rule matches. A slot neither column matches is **not read**: the shader never loads it, so a path there is inert and a missing file there is no fault.\n\n");
        sb.Append($"Before the rows, {1 + t.UnsettledTypes.Count} cases decide every slot from 2 to 7:\n\n");
        sb.Append($"- **True PBR**: flag `{t.PbrFlag}` on shader type `{t.PbrType}` reads each slot as the True PBR column says ({t.PbrSource}). On any other type the slot is unsettled: {t.PbrOtherType}.\n");
        foreach (var r in t.UnsettledTypes)
            sb.Append($"- **{string.Join(", ", r.Types.Select(x => $"`{x}`"))}**: unsettled, because {r.Why} ({r.Source}).\n");
        return sb.ToString().TrimEnd('\n');
    }

    static string When(SlotRule r)
    {
        var parts = new List<string>();
        if (r.Types.Count > 0) parts.Add("type " + string.Join(" or ", r.Types.Select(x => $"`{x}`")));
        if (r.Flags.Count > 0) parts.Add("flag " + string.Join(" and ", r.Flags.Select(x => $"`{x}`")));
        return string.Join(", ", parts);
    }

    static string Txst(TextureSlotTable t)
        => $"A texture-set record's fields map to mesh slots in this order ({t.TxstSource}):\n\n| Record field | Mesh slot |\n|---|---|\n"
           + string.Join("\n", t.Txst.Select(x => $"| {x.Field} | {x.Slot} |"));

    /// <summary>Rewrite the regions in place under <paramref name="skillsDir"/>; returns how many files changed.</summary>
    public static int Apply(string skillsDir) => RuntimeFormatSkillText.Apply(skillsDir, Files, Regions());
}
