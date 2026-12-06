using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using HousecarlCore;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>to_file= onto a path that already holds a file says what was there (#1494): another file is REPLACED with no
/// backup, the same bytes are said as the same file, and a fresh path answers as it always did.</summary>
[Trait("tier", "integration")]
public sealed class ToFileReplaceTests : ArtifactTestBase, IClassFixture<ArtifactFixture>
{
    public ToFileReplaceTests(ArtifactFixture f) : base(f) { }

    internal const string Mine = "the caller's own file\n";

    internal static string ReplacedLine => "  replaced: " + WriteSentences.Twins.FileReplacedToFile + "\n";

    /// <summary>A list file passed as its own call's @list and to_file=: the answer says REPLACED and the file now holds
    /// <paramref name="tool"/>'s artifact, whose manifest echoes the list it was read from.</summary>
    internal static void AssertListReplacedByItsOwnCall(string answer, string list, string tool, string listParam)
    {
        Assert.Contains(ReplacedLine, answer);
        var (m, _, err) = ResultArtifact.ReadIdentity(list, File.ReadAllText(list));
        Assert.Null(err);
        Assert.Equal(tool, m!.Tool);
        Assert.Contains(new KeyValuePair<string, string>(listParam, "@" + list), m.Query);
    }

    string Own(string name)
    {
        var p = Art(name);
        File.WriteAllText(p, Mine);
        return p;
    }

    /// <summary>Deny this user ReadData on <paramref name="path"/>, so the file stays but cannot be read.</summary>
    internal static void DenyRead(string path)
    {
        var fi = new FileInfo(path);
        var sec = fi.GetAccessControl();
        sec.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().Name, FileSystemRights.ReadData, AccessControlType.Deny));
        fi.SetAccessControl(sec);
    }

    static JsonElement Spilled(string json) => Je(json).GetProperty("spilled");

    [Fact]
    public void OntoAnotherFileTheTextSaysItWasReplaced()
    {
        var art = Own("replace-text.jsonl");

        var text = RecordsTools.Records(Svc, types: new[] { "SPEL" }, to_file: art);

        Assert.Contains(ReplacedLine, text);
        Assert.NotEqual(Mine, File.ReadAllText(art));
    }

    [Fact]
    public void OntoAnotherFileTheJsonSaysItWasReplaced()
    {
        var art = Own("replace-json.jsonl");

        var s = Spilled(RecordsTools.Records(Svc, types: new[] { "SPEL" }, format: "json", to_file: art));

        Assert.True(s.GetProperty("replaced").GetBoolean());
        Assert.False(s.GetProperty("replaced_same_bytes").GetBoolean());
        Assert.Equal(WriteSentences.Twins.FileReplacedToFile, s.GetProperty("replaced_note").GetString());
    }

    /// <summary>The manifest's created stamp is to the second, so the same bytes land only when both calls fall in
    /// one second; a pair that crossed a second is tried again.</summary>
    [Fact]
    public void OntoTheSameBytesItSaysTheSameFile()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var first = Art($"same-a-{attempt}.jsonl");
            var second = Art($"same-b-{attempt}.jsonl");
            RecordsTools.Records(Svc, types: new[] { "SPEL" }, format: "json", to_file: first);
            File.Copy(first, second, overwrite: true);
            var json = RecordsTools.Records(Svc, types: new[] { "SPEL" }, format: "json", to_file: second);
            if (!File.ReadAllBytes(first).AsSpan().SequenceEqual(File.ReadAllBytes(second))) continue;

            var s = Spilled(json);
            Assert.True(s.GetProperty("replaced").GetBoolean());
            Assert.True(s.GetProperty("replaced_same_bytes").GetBoolean());
            Assert.Equal(WriteSentences.Twins.FileSameBytes, s.GetProperty("replaced_note").GetString());
            return;
        }
        Assert.Fail("five pairs of calls each crossed a second of the manifest's created stamp");
    }

    /// <summary>The text says the same bytes as the same file too; rendered from a manifest, since a call lands them only by timing.</summary>
    [Fact]
    public void TheTextSaysTheSameBytesAsTheSameFile()
    {
        var spill = new SpillInfo(Art("same-text.jsonl"), new ResultArtifact.Manifest(ToolNames.Records,
            Array.Empty<KeyValuePair<string, string>>(), "formid", new[] { "formid" }, "scan order", 1, 1, null, "", "")
            { Prior = PriorFile.SameBytes }, "to_file");
        var text = new StringBuilder();

        Artifacts.AppendSpillText(text, spill);

        Assert.Contains("  replaced: " + WriteSentences.Twins.FileSameBytes + "\n", text.ToString());
    }

    /// <summary>The list was read whole before the write, so the file it came from is replaced like any other, and said.</summary>
    [Fact]
    public void AListFileWrittenOverByItsOwnCallIsSaidReplaced()
    {
        var list = Art("own-list.jsonl");
        File.WriteAllText(list, string.Join("\n", Ids) + "\n");

        var text = RecordsTools.Records(Svc, formids: new[] { "@" + list }, project: SummaryForm, to_file: list);

        Assert.Contains(ReplacedLine, text);
        Assert.Equal(ToolNames.Records, ManifestOf(list).Tool);
    }

    [Fact]
    public void AnOldFileThatCannotBeReadIsSaidReplaced()
    {
        var art = Own("unreadable.jsonl");
        DenyRead(art);
        Assert.ThrowsAny<UnauthorizedAccessException>(() => File.ReadAllBytes(art));

        Assert.Contains(ReplacedLine, RecordsTools.Records(Svc, types: new[] { "SPEL" }, to_file: art));
    }

    /// <summary>A path named in another case replaces the file under the spelling given; either spelling re-enters it.</summary>
    [Fact]
    public void APathInAnotherCaseKeepsTheSpellingGiven()
    {
        var dir = Path.GetDirectoryName(W.Scratch("tofile-case", "x"))!;
        var onDisk = Path.Combine(dir, "case-old.jsonl");
        File.WriteAllText(onDisk, Mine);
        var given = Path.Combine(dir, "CASE-OLD.jsonl");

        Assert.Contains(ReplacedLine, RecordsTools.Records(Svc, types: new[] { "SPEL" }, to_file: given));

        Assert.Equal(new[] { "CASE-OLD.jsonl" }, Directory.GetFiles(dir).Select(Path.GetFileName).ToArray());
        Assert.Equal(ToolNames.Records, ManifestOf(onDisk).Tool);
        Assert.Equal(ToolNames.Records, ManifestOf(given).Tool);
    }

    /// <summary>Unchanged: a folder at the path is refused, the folder kept and no temp left.</summary>
    [Fact]
    public void AFolderAtThePathIsRefusedAndKept()
    {
        var art = W.Scratch("tofile-folder", "folder.jsonl");
        Directory.CreateDirectory(art);

        var text = RecordsTools.Records(Svc, types: new[] { "SPEL" }, to_file: art);

        Assert.Contains("could not write the result artifact to '" + art + "'", text);
        Assert.True(Directory.Exists(art));
        Assert.Empty(Directory.GetFileSystemEntries(Path.GetDirectoryName(art)!, "*.tmp-*"));
    }

    /// <summary>Unchanged: a read-only file at the path is refused, the file kept as it was and no temp left.</summary>
    [Fact]
    public void AReadOnlyFileAtThePathIsRefusedAndKept()
    {
        var art = W.Scratch("tofile-readonly", "readonly.jsonl");
        File.WriteAllText(art, Mine);
        File.SetAttributes(art, FileAttributes.ReadOnly);
        try
        {
            var text = RecordsTools.Records(Svc, types: new[] { "SPEL" }, to_file: art);

            Assert.Contains("could not write the result artifact to '" + art + "'", text);
            Assert.Equal(Mine, File.ReadAllText(art));
            Assert.True(File.GetAttributes(art).HasFlag(FileAttributes.ReadOnly));
            Assert.Empty(Directory.GetFileSystemEntries(Path.GetDirectoryName(art)!, "*.tmp-*"));
        }
        finally { File.SetAttributes(art, FileAttributes.Normal); }
    }

    /// <summary>Unchanged: nothing at the path says nothing about a replace, on either transport.</summary>
    [Fact]
    public void AFreshPathSaysNoReplace()
    {
        var text = RecordsTools.Records(Svc, types: new[] { "SPEL" }, to_file: Art("fresh-" + Guid.NewGuid().ToString("N") + ".jsonl"));
        var s = Spilled(RecordsTools.Records(Svc, types: new[] { "SPEL" }, format: "json",
                                             to_file: Art("fresh-" + Guid.NewGuid().ToString("N") + ".jsonl")));

        Assert.DoesNotContain("replaced", text);
        Assert.Matches(@"\n  written at your request \(to_file=\): only this manifest is rendered inline\.\n"
                     + @"  manifest: rows=\d+  identity=formid  epoch=\S+\n", text);
        Assert.False(s.TryGetProperty("replaced", out _));
        Assert.False(s.TryGetProperty("replaced_note", out _));
    }
}
