using System.Text.Json;

namespace HousecarlCore;

/// <summary>The result artifact: one JSONL file whose line 1 is the manifest and lines 2+ are the rows, immutable once written; contract in docs/architecture/output-and-artifacts.md.</summary>
public static class ResultArtifact
{
    /// <summary>The manifest-format version stamped as the <c>housecarl_artifact</c> value; its PRESENCE is what marks a file as an artifact rather than a plain formid list.</summary>
    public const int ManifestVersion = 1;

    /// <summary>Leading characters stripped before sniffing or parsing line 1: a UTF-8 BOM and ordinary indentation.</summary>
    static readonly char[] LineNoise = { '\uFEFF', ' ', '\t' };

    // ---- writing ------------------------------------------------------------------------------------

    /// <summary>Accumulates JSONL rows for one artifact in memory, then <see cref="Save"/> writes manifest and rows into the target's file; no server-side state survives the call.</summary>
    public sealed class Writer : IDisposable
    {
        // Counts as it writes, so a shared row writer measures characters without rescanning the buffer.
        readonly CharCountedStream _rows = new();
        readonly Dictionary<string, int> _typeCounts = new(StringComparer.Ordinal);
        // Every top-level key the rows wrote: how many rows carry it, and, first-seen, the key it followed.
        readonly Dictionary<string, int> _keyCounts = new(StringComparer.Ordinal);
        readonly List<(string Key, string? After)> _keysSeen = new();
        int _rowCount;

        /// <summary>The rows whose read was cut at its line budget; a row writer whose read is not a <see cref="RecordFields"/> counts its own here.</summary>
        public RecordCuts Cuts { get; } = new();

        /// <summary>Append one row, newline-terminated, counting <paramref name="type"/> into the manifest, and <paramref name="read"/> when its deep read was cut; the artifact passes an unreachable cap, so no row is cut at max_chars, and a cut read is counted into the manifest.</summary>
        public void WriteRow(Action<Utf8JsonWriter, CharCountedStream> write, string? type = null, RecordFields? read = null)
        {
            Cuts.Add(read);
            var start = (int)_rows.Length;
            using (var w = new Utf8JsonWriter(_rows, JsonTextEncoder.OneLine))   // deliberately NOT indented — one row, one line
            {
                write(w, _rows);
                w.Flush();
            }
            CountKeys(_rows.GetBuffer().AsSpan(start, (int)_rows.Length - start));
            _rows.WriteByte((byte)'\n');
            _rowCount++;
            if (type is not null) _typeCounts[type] = _typeCounts.GetValueOrDefault(type) + 1;
        }

        public int RowCount => _rowCount;

        /// <summary>Count the top-level keys of the row just written, read back off its own bytes.</summary>
        void CountKeys(ReadOnlySpan<byte> row)
        {
            var reader = new Utf8JsonReader(row);
            reader.Read();   // the row's StartObject
            string? after = null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var key = reader.GetString()!;
                reader.Read();
                reader.Skip();   // a nested value; a no-op on a scalar
                if (_keyCounts.TryGetValue(key, out var n)) _keyCounts[key] = n + 1;
                else { _keyCounts[key] = 1; _keysSeen.Add((key, after)); }
                after = key;
            }
        }

        /// <summary>The row_schema the rows bear out: <paramref name="declared"/> gives the order only (a <c>?</c> on it is
        /// ignored), a key no row wrote is left out, a key the caller did not declare follows the key it was first written
        /// after, in first-seen order, and a key only some rows carry is marked <c>key?</c>; with no rows, the declared list as given.</summary>
        IReadOnlyList<string> SchemaOfRows(IReadOnlyList<string> declared)
        {
            if (_rowCount == 0) return declared;
            var keys = declared.Select(k => k.TrimEnd('?')).Where(_keyCounts.ContainsKey).ToList();
            var placed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (key, after) in _keysSeen)
            {
                if (keys.Contains(key)) continue;
                var at = keys.IndexOf(after!) + 1;   // a row's first key: IndexOf(null) is -1, so the front
                while (at < keys.Count && placed.Contains(keys[at])) at++;   // behind keys already placed after the same key
                keys.Insert(at, key);
                placed.Add(key);
            }
            return keys.Select(k => _keyCounts[k] == _rowCount ? k : k + "?").ToList();
        }

        /// <summary>How many cut records the manifest's statement names; <c>cut_records</c> lists them all.</summary>
        const int ManifestNames = 10;

        /// <summary>Write the finished artifact, returning the manifest it stamped or a named error; never throws for an IO failure. <paramref name="total"/> exceeds <see cref="RowCount"/> only when the producing lane windowed.</summary>
        /// <param name="rowSchema">The columns' order; the manifest's <c>row_schema</c> is what the rows wrote (<see cref="SchemaOfRows"/>).</param>
        /// <param name="notes">Response-level statements the ROWS depend on for their meaning, stated once here rather than per row.</param>
        /// <param name="epochUncovered">The verdict classes <paramref name="epoch"/> does NOT describe (SPEC §2.1); non-empty stamps <c>epoch_covers_all_inputs: false</c>.</param>
        /// <param name="excludedPlugins">Plugins the build lost to a load failure, from the response's own <c>OrderStamp</c>; non-empty stamps <c>order_degraded: true</c>.</param>
        /// <param name="identityRepeats">Several rows carry one identity value; stamps <c>identity_repeats: true</c>.</param>
        public (Manifest? Manifest, string? Error) Save(
            ArtifactTarget target, string tool, IReadOnlyList<KeyValuePair<string, string>> query, string? identity,
            IReadOnlyList<string> rowSchema, string sort, int total, string epoch,
            IReadOnlyList<string>? notes = null, IReadOnlyList<string>? epochUncovered = null,
            IReadOnlyList<string>? excludedPlugins = null, bool identityRepeats = false)
        {
            // The cut rows' statement rides line 1 with the rest, since line 1 is all a caller reads before trusting the file.
            if (Cuts.Sentence(ManifestNames) is { } cut) notes = (notes ?? Array.Empty<string>()).Append(cut).ToList();
            var manifest = new Manifest(tool, query, identity, SchemaOfRows(rowSchema), sort, _rowCount, total,
                                        _typeCounts.Count > 0 ? _typeCounts : null, epoch,
                                        DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
                                        notes is { Count: > 0 } ? notes : null,
                                        // Empty included: null is "no coverage claim", empty is "the stamp covers everything".
                                        epochUncovered,
                                        excludedPlugins is { Count: > 0 } ? excludedPlugins : null,
                                        Cuts.Count, Cuts.Count > 0 ? Cuts.Budget : null, Cuts.Count > 0 ? Cuts.FormIds : null)
                           { CutNote = Cuts.Sentence(), IdentityRepeats = identityRepeats };
            target.EnsureUnwritten();   // a target is single-use; writing one twice is a bug, not an IO failure
            try
            {
                // The target decides where the bytes land, and cleans up after itself if this throws.
                var prior = target.Write(fs =>
                {
                    using (var w = new Utf8JsonWriter(fs, JsonTextEncoder.OneLine)) { manifest.WriteTo(w); w.Flush(); }
                    fs.WriteByte((byte)'\n');
                    _rows.Position = 0;
                    _rows.CopyTo(fs);
                });
                return (manifest with { Prior = prior }, null);
            }
            // The held-file sentence already names the path and the recovery; it is said whole.
            catch (TargetHeldOpenException ex) { return (null, ex.Message); }
            catch (Exception ex)
            {
                return (null, $"could not write the result artifact to '{target.Path}' — {ex.GetType().Name}: {ex.Message}");
            }
        }

        public void Dispose() => _rows.Dispose();
    }

    /// <summary>Line 1 of an artifact, parsed. <see cref="Identity"/> names the column an <c>@file</c> re-entry extracts, or is null for a count table, which re-entry refuses by name.</summary>
    public sealed record Manifest(
        string Tool,
        IReadOnlyList<KeyValuePair<string, string>> Query,
        string? Identity,
        IReadOnlyList<string> RowSchema,
        string Sort,
        int RowCount,
        int Total,
        IReadOnlyDictionary<string, int>? TypeCounts,
        string Epoch,
        string Created,
        IReadOnlyList<string>? Notes = null,
        IReadOnlyList<string>? EpochUncovered = null,
        IReadOnlyList<string>? ExcludedPlugins = null,
        int RecordsCut = 0,
        int? CutBudget = null,
        IReadOnlyList<string>? CutRecords = null)
    {
        /// <summary>The short statement over the cut rows a response shows beside this manifest; set by the writer and
        /// not written to the file, whose <see cref="Notes"/> carry the longer one.</summary>
        public string? CutNote { get; init; }

        /// <summary>What the write found at the file's path; set by the writer and not written to the file.</summary>
        public PriorFile Prior { get; init; }

        /// <summary>Several rows carry one identity value (one row per copy of a path), so re-entry takes each value once.</summary>
        public bool IdentityRepeats { get; init; }

        /// <summary>Does <see cref="Epoch"/> describe everything these rows were read off? Null when the producing lane made no coverage claim.</summary>
        public bool? EpochCoversAllInputs => EpochUncovered is null ? null : EpochUncovered.Count == 0;

        /// <summary>Did the build these rows came from lose plugins to a load failure (SPEC §2.1)?</summary>
        public bool OrderDegraded => ExcludedPlugins is { Count: > 0 };

        internal void WriteTo(Utf8JsonWriter w)
        {
            w.WriteStartObject();
            w.WriteNumber("housecarl_artifact", ManifestVersion);   // the marker: presence = "this file is an artifact"
            w.WriteString("tool", Tool);
            w.WriteStartObject("query");
            foreach (var kv in Query) w.WriteString(kv.Key, kv.Value);
            w.WriteEndObject();
            if (Identity is null) w.WriteNull("identity"); else w.WriteString("identity", Identity);
            if (IdentityRepeats) w.WriteBoolean("identity_repeats", true);
            w.WriteStartArray("row_schema");
            foreach (var c in RowSchema) w.WriteStringValue(c);
            w.WriteEndArray();
            w.WriteString("sort", Sort);
            w.WriteNumber("row_count", RowCount);
            w.WriteNumber("total", Total);
            // Beside the row counts: rows that are all here but not whole.
            if (RecordsCut > 0)
            {
                w.WriteNumber("records_cut", RecordsCut);
                if (CutBudget is { } b) w.WriteNumber("cut_budget", b);
                w.WriteStartArray("cut_records");
                foreach (var c in CutRecords ?? Array.Empty<string>()) w.WriteStringValue(c);
                w.WriteEndArray();
            }
            if (TypeCounts is not null)
            {
                w.WriteStartObject("type_counts");
                foreach (var kv in TypeCounts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal))
                    w.WriteNumber(kv.Key, kv.Value);
                w.WriteEndObject();
            }
            w.WriteString("epoch", Epoch);
            // The §2.1 coverage stamp and degraded-order roster, in JsonWire.WriteSweepEpoch's vocabulary.
            if (EpochCoversAllInputs is { } covers)
            {
                w.WriteBoolean("epoch_covers_all_inputs", covers);
                if (EpochUncovered is { Count: > 0 })
                {
                    w.WriteStartArray("epoch_uncovered");
                    foreach (var u in EpochUncovered) w.WriteStringValue(u);
                    w.WriteEndArray();
                }
            }
            if (ExcludedPlugins is { Count: > 0 })
            {
                w.WriteBoolean("order_degraded", true);
                w.WriteStartArray("excluded_plugins");
                foreach (var p in ExcludedPlugins) w.WriteStringValue(p);
                w.WriteEndArray();
            }
            w.WriteString("created", Created);
            if (Notes is { Count: > 0 })   // response-level statements the rows' own annotations rely on
            {
                w.WriteStartArray("notes");
                foreach (var n in Notes) w.WriteStringValue(n);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
    }

    // ---- reading (the @file re-entry) ---------------------------------------------------------------

    /// <summary>Cheap sniff on already-read content: is line 1 a manifest? Anything that fails to parse as one is NOT an artifact, never a crash.</summary>
    public static bool LooksLikeArtifact(string content)
    {
        var firstLine = FirstLine(content).TrimStart(LineNoise);
        if (!firstLine.StartsWith("{", StringComparison.Ordinal)) return false;
        try
        {
            using var doc = JsonDocument.Parse(firstLine);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("housecarl_artifact", out _);
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Parse an artifact's manifest and extract its identity-column tokens in row order, or return a named error; error rows are skipped, not identity-bearing — re-entry contract in docs/architecture/output-and-artifacts.md.</summary>
    /// <param name="noRowsIsEmpty">An artifact with no rows is an empty list, not a refusal: a set subtracted, where nothing is a real answer.</param>
    public static (Manifest? Manifest, List<string>? Tokens, string? Error) ReadIdentity(string path, string content, bool noRowsIsEmpty = false)
    {
        Manifest? manifest;
        {
            var (m, err) = ParseManifest(path, FirstLine(content));
            if (err is not null) return (null, null, err);
            manifest = m;
        }
        if (manifest!.Identity is null)
            return (null, null, $"artifact '{path}' (from {manifest.Tool}) declares NO identity column — its rows are " +
                                $"aggregate/count rows, not per-record rows, so there is no list to re-enter with. " +
                                $"Re-run the producing query without group_by= (or with to_file=) to get a per-record artifact.");

        var tokens = new List<string>(manifest.RowCount);
        var seen = manifest.IdentityRepeats ? new HashSet<string>(StringComparer.Ordinal) : null;
        int lineNo = 1, errorRows = 0;
        foreach (var line in EnumerateLines(content))
        {
            lineNo++;
            if (line.Length == 0) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                // Not identity-bearing — see the doc. A null error is no error: the walk's rows carry the column on every node.
                if (doc.RootElement.TryGetProperty("error", out var errProp) && errProp.ValueKind != JsonValueKind.Null) { errorRows++; continue; }
                if (!doc.RootElement.TryGetProperty(manifest.Identity, out var idProp) || idProp.ValueKind != JsonValueKind.String)
                    return (null, null, $"artifact '{path}': row on line {lineNo} carries no '{manifest.Identity}' identity value — " +
                                        $"the file does not match its own manifest (was it edited?). Regenerate it from the producing query.");
                var token = idProp.GetString()!;
                if (seen is null || seen.Add(token)) tokens.Add(token);
            }
            catch (JsonException ex)
            {
                return (null, null, $"artifact '{path}': line {lineNo} is not a valid JSON row ({ex.Message}) — " +
                                    $"the file does not match its own manifest (was it edited?). Regenerate it from the producing query.");
            }
        }
        if (tokens.Count == 0 && (errorRows > 0 || !noRowsIsEmpty))
            return (null, null, errorRows > 0
                ? $"artifact '{path}': all {errorRows} row(s) are ERROR rows (failed inputs of the producing call) — nothing resolved, so there is no {manifest.Identity} list to re-enter with."
                : $"artifact '{path}' has a manifest but no rows — the producing query matched nothing; there is no list to re-enter with.");
        return (manifest, tokens, null);
    }

    static (Manifest? M, string? Error) ParseManifest(string path, string firstLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(firstLine.TrimStart(LineNoise));
            var r = doc.RootElement;
            var query = new List<KeyValuePair<string, string>>();
            if (r.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.Object)
                foreach (var p in q.EnumerateObject()) query.Add(new(p.Name, p.Value.ToString()));
            var schema = new List<string>();
            if (r.TryGetProperty("row_schema", out var rs) && rs.ValueKind == JsonValueKind.Array)
                foreach (var c in rs.EnumerateArray()) schema.Add(c.ToString());
            Dictionary<string, int>? typeCounts = null;
            if (r.TryGetProperty("type_counts", out var tc) && tc.ValueKind == JsonValueKind.Object)
            {
                typeCounts = new(StringComparer.Ordinal);
                foreach (var p in tc.EnumerateObject()) typeCounts[p.Name] = p.Value.GetInt32();
            }
            // Parsed back so a round-trip cannot strip the sentence the rows depend on.
            List<string>? notes = null;
            if (r.TryGetProperty("notes", out var nt) && nt.ValueKind == JsonValueKind.Array)
            {
                notes = new List<string>();
                foreach (var n in nt.EnumerateArray()) if (n.ValueKind == JsonValueKind.String) notes.Add(n.GetString()!);
            }
            // Parsed back too, so a re-read file never claims more coverage than the write did.
            List<string>? uncovered = null;
            if (r.TryGetProperty("epoch_covers_all_inputs", out var cov) && cov.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                uncovered = new List<string>();
                if (r.TryGetProperty("epoch_uncovered", out var un) && un.ValueKind == JsonValueKind.Array)
                    foreach (var u in un.EnumerateArray()) if (u.ValueKind == JsonValueKind.String) uncovered.Add(u.GetString()!);
            }
            List<string>? excluded = null;
            if (r.TryGetProperty("excluded_plugins", out var ex) && ex.ValueKind == JsonValueKind.Array)
            {
                excluded = new List<string>();
                foreach (var p in ex.EnumerateArray()) if (p.ValueKind == JsonValueKind.String) excluded.Add(p.GetString()!);
            }
            return (new Manifest(
                        r.TryGetProperty("tool", out var t) ? t.GetString() ?? "?" : "?",
                        query,
                        r.TryGetProperty("identity", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null,
                        schema,
                        r.TryGetProperty("sort", out var s) ? s.GetString() ?? "?" : "?",
                        r.TryGetProperty("row_count", out var rc) ? rc.GetInt32() : 0,
                        r.TryGetProperty("total", out var tot) ? tot.GetInt32() : 0,
                        typeCounts,
                        r.TryGetProperty("epoch", out var e) ? e.GetString() ?? "?" : "?",
                        r.TryGetProperty("created", out var cr) ? cr.GetString() ?? "?" : "?",
                        notes, uncovered, excluded)
                    { IdentityRepeats = r.TryGetProperty("identity_repeats", out var ir) && ir.ValueKind == JsonValueKind.True },
                    null);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return (null, $"artifact '{path}': line 1 looked like a manifest but did not parse as one ({ex.Message}) — " +
                          $"was the file edited? Regenerate it from the producing query.");
        }
    }

    static string FirstLine(string content)
    {
        int nl = content.IndexOfAny(new[] { '\r', '\n' });
        return nl < 0 ? content : content[..nl];
    }

    static IEnumerable<string> EnumerateLines(string content)
    {
        bool first = true;
        using var reader = new StringReader(content);
        for (string? line = reader.ReadLine(); line is not null; line = reader.ReadLine())
        {
            if (first) { first = false; continue; }   // line 1 = the manifest
            yield return line.Trim();
        }
    }
}

/// <summary>Where one artifact is written: a caller-named <c>to_file=</c> path, or a RESERVED auto-spill path whose exclusive handle this owns; contract in docs/architecture/output-and-artifacts.md.</summary>
public sealed class ArtifactTarget : IDisposable
{
    readonly FileStream? _reserved;
    bool _wrote;

    ArtifactTarget(string path, FileStream? reserved) { Path = path; _reserved = reserved; }

    /// <summary>The file this artifact is written to — what the response names.</summary>
    public string Path { get; }

    /// <summary>A caller-named target: no reservation, written through a temp committed over any file there.</summary>
    public static ArtifactTarget Named(string path) => new(path, null);

    /// <summary>A reserved target: the open, exclusive handle that holds the name.</summary>
    public static ArtifactTarget Reserved(string path, FileStream held) => new(path, held);

    /// <summary>Put the artifact on disk and say what was at the path: a reservation writes through the handle that claimed the name (nothing was there), a named target through a same-directory temp committed by <see cref="AtomicFile.Commit"/> — one path per kind, because the hazards are opposite.</summary>
    internal PriorFile Write(Action<Stream> writeInto)
    {
        if (_reserved is not null)
        {
            using (_reserved) writeInto(_reserved);
            _wrote = true;
            return PriorFile.None;
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = Path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) writeInto(fs);
            bool same = AtomicFile.HoldsFileBytes(Path, tmp);
            var prior = AtomicFile.Commit(tmp, Path);
            _wrote = true;
            return prior == PriorFile.Replaced && same ? PriorFile.SameBytes : prior;
        }
        catch (Exception)
        {
            // Best-effort: a full-size temp is never left behind, and a second failure must not mask the first.
            try { File.Delete(tmp); } catch (Exception) { }
            throw;
        }
    }

    /// <summary>A target is written once; a second write would fail against the reservation's closed stream and take the landed artifact with it.</summary>
    internal void EnsureUnwritten()
    {
        if (_wrote) throw new InvalidOperationException($"the artifact target '{Path}' has already been written");
    }

    public void Dispose()
    {
        if (_reserved is null) return;   // a named target owns no handle and no file of its own
        _reserved.Dispose();
        if (!_wrote) try { File.Delete(Path); } catch (Exception) { }
    }
}

/// <summary>An epoch obligation carried by an artifact-backed list input: the consuming call must compare <see cref="Epoch"/> against the build it captures, AFTER its own Capture() and inside the service.</summary>
public sealed record ArtifactDemand(string Path, string Epoch, IReadOnlyList<string>? Notes = null);
