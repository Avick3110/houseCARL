using System.Security.Cryptography;

namespace HousecarlMcp;

// TextureForm — asset_status's project={form:"texture"}: the header facts of each selected texture's copies, and which
// copies of a path are byte-identical; contract in docs/architecture/textures.md.

/// <summary>Which copies of a path the texture form reads: the winner, one named provider's, or every provider's.</summary>
public enum TextureCopies { Winner, Named, All }

/// <summary>What one texture-form call asks: which copies (<see cref="Named"/> spelled as given), whether VRAM, and
/// whether each copy's pixel facts.</summary>
public sealed record TextureAsk(TextureCopies Copies, string? Named, bool Vram, bool Pixels = false)
{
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
        (wholeSelection ? "a folder or one mod, or drop to_file= and page with limit and offset."
                        : "a folder or one mod, or page with limit and offset.");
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
    /// <summary>Under pixels, the copy's facts per slice and mip, or why its pixels were not read.</summary>
    public IReadOnlyList<PixelStats>? Pixels { get; init; }
    public string? PixelError { get; init; }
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

    internal IReadOnlyList<TextureRow> Read(string path)
    {
        var resolved = view.ResolveForPlacement(path);
        var sources = resolved.Sources;
        if (sources.Count == 0) return [Failed(path, 0, "the load order provides no copy of this path.")];
        // One copy through the one pick policy, active providers only: no off-order lookup.
        IReadOnlyList<PlacementSource> chosen = ask.Copies == TextureCopies.All
            ? sources
            : AssetSourceSelection.Select(resolved, ask.Copies == TextureCopies.Named
                  ? AssetSourceChoice.Named(ask.Named!) : AssetSourceChoice.Winner).Source is { } one ? [one] : [];
        if (chosen.Count == 0) return [Failed(path, sources.Count, $"'{ask.Named}' does not provide this path.")];

        // Identity is asked only of every copy, and a path with one provider has nothing to compare.
        bool all = ask.Copies == TextureCopies.All;
        bool identity = all && sources.Count > 1;
        var reads = chosen.Select(s => ReadOne(path, s, identity)).ToList();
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
        return rows;
    }

    sealed record CopyRead(PlacementSource Source, TextureHeader? Header, byte[]? Hash, string? Error)
    {
        public IReadOnlyList<PixelStats>? Pixels { get; init; }
        public string? PixelError { get; init; }
    }

    /// <summary>A loose copy's first bytes and length; an archived copy's whole entry, which a BSA read returns, hashed
    /// there when identity is asked so the bytes are not read twice. Under pixels every copy's whole bytes are read once,
    /// for its header, its hash and its pixel facts, and dropped before the next copy.</summary>
    CopyRead ReadOne(string path, PlacementSource s, bool identity)
    {
        if (ask.Pixels)
        {
            var (file, readErr) = view.ReadSource(s);
            if (file is null) return new CopyRead(s, null, null, Guard.Flatten(readErr!));
            var h = TextureHeader.Read(file);
            var read = new CopyRead(s, h, identity ? SHA256.HashData(file) : null, null);
            if (TextureDecode.Refusal(h) is { } why) return read with { PixelError = why };
            try { return read with { Pixels = TexturePixels.Measure(file, h) }; }
            catch (InvalidOperationException ex) when (ex.Message == TexturePixels.NotFinite) { return read with { PixelError = ex.Message }; }
        }
        if (s.Kind == AssetKind.Loose)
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
        return new CopyRead(s, TextureHeader.Read(bytes), identity ? SHA256.HashData(bytes) : null, null);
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
