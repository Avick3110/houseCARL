namespace HousecarlMcp;

// TexturePixelPass — the texture form's second pass over one path's rows: how the load order uses the path (reach), and
// under pixels:true each copy's pixel facts, findings and relations and the path's images, one copy decoded at a time.
// Contract in docs/architecture/textures.md, Pixels.

internal static class TextureBounds
{
    /// <summary>B: the most copies one call's pixel work reads. Step 1 measured the worst copy at 4.3 s (an 8K BC7) and a
    /// cold whole-order reach at about 200 s, which every pixel call builds; 40 copies keep reach, pixels and images
    /// inside the 600 s bound. The PNG count needs no bound of its own: two per path, and a path has at least one copy.</summary>
    internal const int PixelCopies = 40;

    /// <summary>Cb: the raw bytes (width × height × 4 per drawn panel) one call's images may draw.</summary>
    internal const long ImageBytes = 2_000_000_000;

    internal static string PixelRefusal(int copies) =>
        $"error: pixel work reads {copies} texture copies, over the bound of {PixelCopies}; narrow the selection to a path, a folder or one mod, or page with limit and offset.";

    internal static string ImageRefusal(long bytes) =>
        $"error: the images would draw {bytes:N0} raw bytes (width x height x 4 per panel), over the cap of {ImageBytes:N0}; draw fewer paths, a smaller crop, or leave scale unset.";
}

internal sealed class TexturePixelPass(TextureCopyReader reader, TextureAsk ask, TextureReach? reach)
{
    /// <summary>One path's rows with reach, and with pixels when asked; <paramref name="images"/> is the path's plan, laid
    /// out before any pixel was read.</summary>
    internal IReadOnlyList<TextureRow> Run(IReadOnlyList<TextureRow> rows, TextureImages? images)
    {
        if (reach is null) return rows;
        var path = rows[0].Path;
        var uses = reach.Of(path);
        var (cls, source) = ClassOf(uses, path);
        var groups = Group(uses);
        bool uncertain = uses.Any(u => u.BsaBindingUncertain);
        var output = rows.Select(r => r with { SlotUse = groups, Class = cls, ClassSource = source, BindingUncertain = uncertain }).ToList();
        if (!ask.Pixels) return output;

        // Coverage is counted at each threshold an alpha-tested shape reading the path as its diffuse sets.
        var thresholds = uses.Where(u => u.On?.AlphaTest is not null
                                         && ((u.Slot == 0 && u.Use?.Read == SlotRead.Read) || u.Site == NifShapeTextures.EffectSource))
                             .Select(u => (int)u.On!.AlphaTest!.Value).Distinct().Order().ToList();
        var readable = output.Where(r => r.Error is null && r.Header is { HeaderKind: not null } && r.Source is not null).ToList();
        (int, int)? greySize = ask.Copies == TextureCopies.All && readable.Count > 1
            ? TexturePixels.RelationSize(readable.Select(r => (r.Header!.Width, r.Header.Height))) : null;
        var greys = new Dictionary<int, float[]>();
        for (int i = 0; i < output.Count; i++)
        {
            var r = output[i];
            if (r.Error is not null || r.Header is not { HeaderKind: not null } h || r.Source is not { } s) continue;
            if (TextureDecode.Refusal(h) is { } why) { output[i] = r with { PixelError = why }; continue; }
            var (bytes, err) = reader.Bytes(s);
            if (bytes is null) { output[i] = r with { PixelError = err }; continue; }
            PixelRead read;
            try { read = TexturePixels.Read(bytes, h, thresholds, cls == "Normal", ask.Crop?.Mip ?? 0, greySize); }
            catch (Exception ex) { output[i] = r with { PixelError = $"its pixels would not decode: {Guard.Flatten(ex.Message)}" }; continue; }
            output[i] = r with { Pixels = read.Facts, Findings = TexturePixels.Findings(read.Facts, uses, reach) };
            if (read.Grey is not null) greys[i] = read.Grey;
            images?.Take(i, read);
        }

        if (greySize is not null)
            for (int i = 0; i < output.Count; i++)
            {
                if (output[i].Pixels is null) continue;
                var rel = new List<CopyRelation>();
                for (int j = 0; j < output.Count; j++)
                {
                    if (j == i || output[j].Provider is not { } other) continue;
                    if (output[i].IdenticalTo?.Contains(other) == true) rel.Add(new CopyRelation(other, "identical", null));
                    else if (greys.TryGetValue(i, out var a) && greys.TryGetValue(j, out var b))
                    {
                        var (relation, corr) = TexturePixels.Relate(a, b);
                        rel.Add(new CopyRelation(other, relation, corr));
                    }
                }
                output[i] = output[i] with { Relations = rel };
            }

        if (images is not null)
        {
            var files = images.Write(output, ask);
            for (int i = 0; i < output.Count; i++) output[i] = output[i] with { Images = files };
        }
        return output;
    }

    /// <summary>What the path is: the table's name for the slot reach reads it in most (a normal map wherever it is read
    /// as one), else a guess from an _n or _msn suffix, else nothing.</summary>
    static (string? Class, string? Source) ClassOf(IReadOnlyList<TextureUse> uses, string path)
    {
        var read = uses.Where(u => u.Use is { Read: SlotRead.Read, Name: not null }).ToList();
        if (read.Any(u => u.Slot == 1)) return ("Normal", "reach");
        if (read.Count > 0) return (read.GroupBy(u => u.Use!.Name!).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key, "reach");
        var stem = System.IO.Path.GetFileNameWithoutExtension(path);
        return stem.EndsWith("_n", StringComparison.OrdinalIgnoreCase) || stem.EndsWith("_msn", StringComparison.OrdinalIgnoreCase)
            ? ("Normal", "path_guess") : (null, null);
    }

    /// <summary>The uses grouped by slot (or effect site) and what the slot is on the shape.</summary>
    static IReadOnlyList<SlotUseGroup> Group(IReadOnlyList<TextureUse> uses)
        => uses.GroupBy(u => (u.Slot, u.Site, Use: UseOf(u), Read: u.Use is { } x ? TextureFields.Snake(x.Read) : null))
               .Select(g =>
               {
                   var settled = g.SelectMany(u => u.Records.Except(u.Assumed)).ToHashSet();
                   var assumed = g.SelectMany(u => u.Assumed).Where(k => !settled.Contains(k)).ToHashSet();
                   return new SlotUseGroup(g.Key.Slot, g.Key.Site, g.Key.Use, g.Key.Read,
                       g.Select(u => TextureFields.Snake(u.Via)).Distinct().Order(StringComparer.Ordinal).ToList(), g.Count(),
                       g.Where(u => u.Mesh is not null).Select(u => u.Mesh!).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                       settled.Count, assumed.Count, g.Count(u => u.RuntimeHead));
               })
               .OrderBy(g => g.Slot ?? int.MaxValue).ThenBy(g => g.Site, StringComparer.Ordinal).ThenBy(g => g.Use, StringComparer.Ordinal).ToList();

    /// <summary>What a use is: its slot's name on the shape (or unsettled, not read), an effect site, a texture-set
    /// record's field, or a path a record lists outright.</summary>
    static string UseOf(TextureUse u) => u.Use?.Label ?? u.Site ?? u.Via switch
    {
        ReachVia.TextureSet => "texture set field",
        ReachVia.Record => "record path",
        _ => "no slot table",
    };
}
