using System.Text.Json;
using HousecarlCore;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>A result file's <c>row_schema</c> against the rows it heads (#1476): a plain key is on every row, a
/// <c>key?</c> on some, and every key a row carries is listed.</summary>
public static class RowSchemaAgreement
{
    /// <summary>The file's row_schema, as written.</summary>
    public static List<string> Schema(string file) =>
        JsonDocument.Parse(File.ReadLines(file).First()).RootElement.GetProperty("row_schema")
                    .EnumerateArray().Select(e => e.GetString()!).ToList();

    /// <summary>Every plain key on every row, every <c>key?</c> on some rows and missing from others, every row key listed.</summary>
    public static void AssertAgrees(string file)
    {
        var schema = Schema(file);
        var rows = File.ReadLines(file).Skip(1).Where(l => l.Length > 0)
                       .Select(l => JsonDocument.Parse(l).RootElement.EnumerateObject().Select(p => p.Name).ToHashSet()).ToList();
        Assert.NotEmpty(rows);
        foreach (var col in schema)
        {
            var key = col.TrimEnd('?');
            if (col.EndsWith('?'))
            {
                Assert.Contains(rows, r => !r.Contains(key));
                Assert.Contains(rows, r => r.Contains(key));
            }
            else Assert.All(rows, r => Assert.Contains(key, r));
        }
        var listed = schema.Select(c => c.TrimEnd('?')).ToHashSet();
        Assert.All(rows, r => Assert.Subset(listed, r));
    }
}

/// <summary>The writer builds row_schema off the rows it wrote; the declared list is the column order only.</summary>
[Trait("tier", "unit")]
public sealed class ResultArtifactRowSchemaTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-rowschema-" + Guid.NewGuid().ToString("N"));

    public ResultArtifactRowSchemaTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    /// <summary>Write <paramref name="rows"/> (each a list of key/value pairs, null a JSON null) under <paramref name="declared"/>; the file.</summary>
    string Write(string[] declared, params (string Key, string? Value)[][] rows)
    {
        var file = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".jsonl");
        using var writer = new ResultArtifact.Writer();
        foreach (var row in rows)
            writer.WriteRow((w, _) =>
            {
                w.WriteStartObject();
                foreach (var (k, v) in row)
                    if (v is null) w.WriteNull(k);
                    else if (v == "{}") { w.WriteStartObject(k); w.WriteStartArray("inner"); w.WriteEndArray(); w.WriteEndObject(); }
                    else w.WriteString(k, v);
                w.WriteEndObject();
            });
        var (_, err) = writer.Save(ArtifactTarget.Named(file), "housecarl_test", Array.Empty<KeyValuePair<string, string>>(),
                                   "path", declared, "input order", rows.Length, "e");
        Assert.Null(err);
        return file;
    }

    [Fact]
    public void AKeyOnSomeRowsIsMarkedAndAKeyOnEveryRowIsPlain()
    {
        var file = Write(new[] { "path", "version", "error" },
                         new[] { ("path", "a"), ("version", "1") },
                         new[] { ("path", "b"), ("version", (string?)null), ("error", "gone") });
        Assert.Equal(new[] { "path", "version", "error?" }, RowSchemaAgreement.Schema(file));
        RowSchemaAgreement.AssertAgrees(file);
    }

    /// <summary>A declared <c>?</c> is the old hand mark; the rows decide, so a key every row carries is plain, and it
    /// keeps its declared place.</summary>
    [Fact]
    public void ADeclaredMarkIsIgnoredWhenEveryRowCarriesTheKey()
    {
        var file = Write(new[] { "path", "name?", "slot" }, new[] { ("path", "a"), ("slot", "s"), ("name", "x") });
        Assert.Equal(new[] { "path", "name", "slot" }, RowSchemaAgreement.Schema(file));
    }

    [Fact]
    public void ADeclaredKeyNoRowWroteIsNotListed()
    {
        var file = Write(new[] { "path", "links", "error" }, new[] { ("path", "a") });
        Assert.Equal(new[] { "path" }, RowSchemaAgreement.Schema(file));
    }

    /// <summary>An undeclared key follows the key it was first written after; a nested object's keys are not columns.</summary>
    [Fact]
    public void AnUndeclaredKeyFollowsTheKeyItWasWrittenAfter()
    {
        var file = Write(new[] { "path", "slot", "exists" },
                         new[] { ("path", "a"), ("slot", "s"), ("face_note", "n"), ("exists", "{}") },
                         new[] { ("path", "b"), ("slot", "s"), ("exists", "{}"), ("hidden", "{}") });
        Assert.Equal(new[] { "path", "slot", "face_note?", "exists", "hidden?" }, RowSchemaAgreement.Schema(file));
        RowSchemaAgreement.AssertAgrees(file);
    }

    [Fact]
    public void UndeclaredKeysWrittenAfterTheSameKeyKeepTheirFirstSeenOrder()
    {
        var file = Write(new[] { "a" }, new[] { ("a", "1"), ("x", "1") }, new[] { ("a", "2"), ("y", "2") });
        Assert.Equal(new[] { "a", "x?", "y?" }, RowSchemaAgreement.Schema(file));
        RowSchemaAgreement.AssertAgrees(file);
    }

    /// <summary>Pins unchanged behaviour: with no row there is nothing to read the schema off, so it is the declared list as given.</summary>
    [Fact]
    public void AnEmptyResultKeepsTheDeclaredList()
    {
        var file = Write(new[] { "path", "winner?", "error" });
        Assert.Equal(new[] { "path", "winner?", "error" }, RowSchemaAgreement.Schema(file));
    }

    /// <summary>Pins unchanged behaviour: the rows are written byte for byte as the row writer put them.</summary>
    [Fact]
    public void TheRowsAreTheBytesTheRowWriterWrote()
    {
        var file = Write(new[] { "path", "error" }, new[] { ("path", "a") }, new[] { ("path", "b"), ("error", "gone") });
        Assert.Equal(new[] { "{\"path\":\"a\"}", "{\"path\":\"b\",\"error\":\"gone\"}" }, File.ReadAllLines(file).Skip(1));
    }
}
