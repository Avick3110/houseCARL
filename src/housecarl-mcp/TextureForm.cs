using System.Security.Cryptography;

namespace HousecarlMcp;

// TextureForm — asset_status's project={form:"texture"}: the header facts of each selected texture's copies, and which
// copies of a path are byte-identical; contract in docs/architecture/textures.md.

/// <summary>Which copies of a path the texture form reads: the winner, one named provider's, or every provider's.</summary>
public enum TextureCopies { Winner, Named, All }

/// <summary>The detail image's region: its centre in UV (0-1), its side as a share of each copy's crop mip (null: the
/// default, 512 texels on the copy with the most), and the mip it is cut from.</summary>
public sealed record TextureCrop(double U, double V, double? Size, int Mip)
{
    public static readonly TextureCrop Centre = new(0.5, 0.5, null, 0);

    /// <summary>The crop as the to_file= head and the inline head echo it.</summary>
    public string Echo => FormattableString.Invariant($"u {U}, v {V}, size {(object?)Size ?? "default"}, mip {Mip}");
}

/// <summary>The mip levels whose pixel facts a call gives: <see cref="Levels"/> ascending, or null for every level.</summary>
public sealed record TextureMips(IReadOnlyList<int>? Levels)
{
    /// <summary>The default: mip 0, the full-size image.</summary>
    public static readonly TextureMips Top = new([0]);

    /// <summary>Whether the facts of <paramref name="mip"/> are given.</summary>
    public bool Has(int mip) => Levels is null || Levels.Contains(mip);

    /// <summary>The levels as the head and the to_file= query echo them: "all", or the levels.</summary>
    public string Echo => Levels is null ? "all" : string.Join(", ", Levels);
}

/// <summary>What one texture-form call asks: which copies (<see cref="Named"/> spelled as given), whether VRAM, whether
/// each copy's pixel facts and at which <see cref="Mips"/>, and under <see cref="Images"/> (an absolute folder) the path's PNGs: the detail
/// <see cref="Crop"/> and whether the overview is drawn at native size.</summary>
public sealed record TextureAsk(TextureCopies Copies, string? Named, bool Vram, bool Pixels = false,
                                string? Images = null, TextureCrop? Crop = null, bool NativeScale = false)
{
    /// <summary>Under pixels, the mip levels whose facts are given; mip 0 unless asked.</summary>
    public TextureMips Mips { get; init; } = TextureMips.Top;

    /// <summary>The copies token as the caller spells it: '*winner', '*all', or the provider's name.</summary>
    public string Token => Copies switch
    {
        TextureCopies.All => AssetSourceChoice.AllToken,
        TextureCopies.Named => Named!,
        _ => AssetSourceChoice.WinnerToken,
    };

    /// <summary>A source_provider= value read for the texture form: blank and '*winner' the winner, '*all' every copy, else one provider.</summary>
    public static TextureAsk Parse(string? sourceProvider, bool vram, bool pixels = false)
    {
        var s = sourceProvider?.Trim();
        if (string.IsNullOrEmpty(s) || s.Equals(AssetSourceChoice.WinnerToken, StringComparison.OrdinalIgnoreCase))
            return new(TextureCopies.Winner, null, vram, pixels);
        return s.Equals(AssetSourceChoice.AllToken, StringComparison.OrdinalIgnoreCase)
            ? new(TextureCopies.All, null, vram, pixels)
            : new(TextureCopies.Named, s, vram, pixels);
    }

    /// <summary>B: the most texture copies one call's pixel work decodes. The measured budget test
    /// (DevInstanceTexturePixelBudgetTests) decodes a window of this many of the dev instance's largest copies.</summary>
    public const int PixelCopies = 60;

    /// <summary><see cref="PixelCopies"/> spelled for the tool description, which needs a constant string.</summary>
    public const string PixelCopiesText = "60";

    /// <summary>The refusal of pixel work over <see cref="PixelCopies"/>; a to_file= call cannot page, so it is told to.</summary>
    public static string PixelRefusal(int copies, bool wholeSelection) =>
        $"error: pixel work reads {copies} texture copies, over the bound of {PixelCopies}; narrow the selection to a path, " +
        $"a folder or one mod, or {Page(wholeSelection)}.";

    /// <summary>How a refused texture call pages: a to_file= call cannot, so it is told to drop to_file=.</summary>
    internal static string Page(bool wholeSelection) =>
        wholeSelection ? "drop to_file= and page with limit and offset" : "page with limit and offset";
}

/// <summary>One copy of one texture path: where it comes from, its header facts, and the other copies of the path whose
/// bytes equal it (read only when every copy is); <see cref="Error"/> when the copy could not be read or is not there.</summary>
public sealed record TextureRow(
    string Path,
    string? Provider,
    string? ProviderKind,
    string? ProviderMod,
    bool? Wins,
    int ProviderCount,
    string? Generated,
    TextureHeader? Header,
    IReadOnlyList<string>? IdenticalTo,
    string? Error)
{
    /// <summary>Under pixels, the copy's facts per slice and asked mip, or why its pixels were not read.</summary>
    public PixelFacts? Pixels { get; init; }
    public string? PixelError { get; init; }

    /// <summary>Under images, on the path's first row: the PNGs drawn for the path.</summary>
    public IReadOnlyList<TextureImageFile>? Images { get; init; }
}

/// <summary>The texture form's answer: one list of copies per resolved path, in the paths' order, and how many selected
/// paths were not <c>.dds</c> files and so have no row.</summary>
public sealed record TextureAnswer(TextureAsk Ask, IReadOnlyList<IReadOnlyList<TextureRow>> Rows, int NotDds);

/// <summary>Reads the copies of one path the call asks for, one at a time, holding no copy's bytes past its own read.</summary>
internal sealed class TextureCopyReader(AssetResolver.AssetView view, TextureAsk ask)
{
    /// <summary>Each root folder's generator tag, looked up once per call.</summary>
    readonly Dictionary<string, string?> _tags = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="path"/> is a file the texture form reads.</summary>
    internal static bool IsTexture(string path) => path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase);

    /// <summary>One row with no copy: a path that does not resolve, or a named provider that does not ship it.</summary>
    internal static TextureRow Failed(string path, int providerCount, string error)
        => new(path, null, null, null, null, providerCount, null, null, null, error);

    /// <summary>The copies of a resolved path <paramref name="ask"/> reads: every provider's under '*all', else the one
    /// the pick policy gives, active providers only (no off-order lookup); empty when there is none.</summary>
    internal static IReadOnlyList<PlacementSource> Chosen(PlacementResolution resolved, TextureAsk ask) =>
        ask.Copies == TextureCopies.All
            ? resolved.Sources
            : AssetSourceSelection.Select(resolved, ask.Copies == TextureCopies.Named
                  ? AssetSourceChoice.Named(ask.Named!) : AssetSourceChoice.Winner).Source is { } one ? [one] : [];

    /// <summary>The header of each copy of <paramref name="path"/> the call reads, in <see cref="Chosen"/>'s order (null
    /// where it would not read); empty for a path with no such copy. What the images are laid out from.</summary>
    internal IReadOnlyList<TextureHeader?> Heads(string path)
    {
        try { return Chosen(view.ResolveForPlacement(path), ask).Select(s => ReadOne(path, s, identity: false, whole: false).Header).ToList(); }
        catch (ArgumentException) { return []; }
    }

    /// <summary>The path's rows; under images each copy's decoded images are drawn into <paramref name="images"/> as they
    /// are read, and the path's PNGs written once its last copy is.</summary>
    internal IReadOnlyList<TextureRow> Read(string path, TextureImages? images = null)
    {
        var resolved = view.ResolveForPlacement(path);
        var sources = resolved.Sources;
        if (sources.Count == 0) return [Failed(path, 0, "the load order provides no copy of this path.")];
        var chosen = Chosen(resolved, ask);
        if (chosen.Count == 0) return [Failed(path, sources.Count, $"'{ask.Named}' does not provide this path.")];

        // Identity is asked only of every copy, and a path with one provider has nothing to compare.
        bool all = ask.Copies == TextureCopies.All;
        bool identity = all && sources.Count > 1;
        var reads = chosen.Select((s, i) => ReadOne(path, s, identity, ask.Pixels, images is null ? null : img => images.Take(i, img))).ToList();
        if (identity)
        {
            // Size first: a loose copy is hashed only when another copy is the same length.
            for (int i = 0; i < reads.Count; i++)
            {
                var r = reads[i];
                if (r.Hash is not null || r.Header is null || r.Source.LooseFilePath is not { } file) continue;
                if (!reads.Where((o, j) => j != i && o.Header?.Bytes == r.Header.Bytes).Any()) continue;
                try { reads[i] = r with { Hash = HashFile(file) }; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    reads[i] = r with { Error = $"could not read '{r.Source.ProviderName}''s copy of '{path}' to compare it: {Guard.Flatten(ex.Message)}" };
                }
            }
        }

        var rows = new List<TextureRow>(reads.Count);
        for (int i = 0; i < reads.Count; i++)
        {
            var (s, header, hash, error) = reads[i];
            IReadOnlyList<string>? same = null;
            if (all && error is null)
                same = reads.Where((o, j) => j != i && hash is not null && o.Hash is not null && hash.AsSpan().SequenceEqual(o.Hash))
                            .Select(o => o.Source.ProviderName).ToList();
            rows.Add(new TextureRow(path, s.ProviderName, s.Kind == AssetKind.Bsa ? "BSA" : "loose",
                s.OwningMod is { Length: > 0 } mod ? mod : s.ProviderName, ReferenceEquals(s, sources[0]), sources.Count,
                Tag(s), header, same, error) { Pixels = reads[i].Pixels, PixelError = reads[i].PixelError });
        }
        if (images is not null) rows[0] = rows[0] with { Images = images.Write(rows) };
        return rows;
    }

    sealed record CopyRead(PlacementSource Source, TextureHeader? Header, byte[]? Hash, string? Error)
    {
        public PixelFacts? Pixels { get; init; }
        public string? PixelError { get; init; }
    }

    /// <summary>A loose copy's first bytes and length; an archived copy's whole entry, which a BSA read returns, hashed
    /// there when identity is asked so the bytes are not read twice. Under pixels every copy's whole bytes are read once,
    /// for its header, its hash and its pixel facts (each decoded image shown to <paramref name="draw"/>), and dropped
    /// before the next copy.</summary>
    CopyRead ReadOne(string path, PlacementSource s, bool identity, bool whole, Action<DecodedImage>? draw = null)
    {
        if (s.Kind == AssetKind.Loose && !whole)
        {
            try
            {
                using var fs = new FileStream(s.LooseFilePath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var head = new byte[TextureHeader.HeadLength];
                int n = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
                return new CopyRead(s, TextureHeader.Read(head.AsSpan(0, n), fs.Length), null, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new CopyRead(s, null, null, $"could not read '{s.ProviderName}''s copy of '{path}': {Guard.Flatten(ex.Message)}");
            }
        }
        var (bytes, err) = view.ReadSource(s);
        if (bytes is null) return new CopyRead(s, null, null, Guard.Flatten(err!));
        var h = TextureHeader.Read(bytes);
        var read = new CopyRead(s, h, identity ? SHA256.HashData(bytes) : null, null);
        if (!whole) return read;
        var (stats, why) = TexturePixels.Measure(bytes, h, draw, ask.Mips.Has);
        return read with { Pixels = stats, PixelError = why };
    }

    static byte[] HashFile(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
        return SHA256.HashData(fs);
    }

    /// <summary>The generator whose output folder this copy ships from: an archive's folder, or the root a loose file sits
    /// under; never overwrite or the game's Data folder, which hold every tool's files.</summary>
    string? Tag(PlacementSource s)
    {
        if (AssetResolver.IsReservedLayerName((s.Kind == AssetKind.Bsa ? s.OwningMod : s.ProviderName) ?? "")) return null;
        var root = s.Kind == AssetKind.Bsa
            ? System.IO.Path.GetDirectoryName(s.ArchivePath)
            : Mo2ModMeta.ModRootForLooseFile(s.LooseFilePath!, s.EntryPath);
        if (root is null) return null;
        if (!_tags.TryGetValue(root, out var tag)) _tags[root] = tag = GeneratedOutput.ToolOf(root);
        return tag;
    }
}
