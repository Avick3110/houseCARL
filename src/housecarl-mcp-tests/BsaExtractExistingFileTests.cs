using HousecarlGenerator;
using HousecarlMcp;
using Xunit;
using static HousecarlMcpTests.BsaExtractArchives;

namespace HousecarlMcpTests;

/// <summary>housecarl_bsa_extract out_path= into a folder that already holds files at the archive's paths, as a mod's
/// own folder does (#1437): a different or unreadable file refuses the extract, nothing is written, and every such
/// file is named. The out_path= lane never touches the service, so it is passed as null.</summary>
[Trait("tier", "unit")]
public sealed class BsaExtractExistingFileTests : IDisposable
{
    readonly string _work;
    readonly string _archive;
    readonly string _dest;

    static readonly byte[] Theirs = BsaBuilder.Bytes("modder's own", 40);

    public BsaExtractExistingFileTests()
    {
        _work = Path.Combine(Path.GetTempPath(), "hc-bsa-existing-" + Guid.NewGuid().ToString("N"));
        _dest = Path.Combine(_work, "mod");
        Directory.CreateDirectory(_dest);
        _archive = Write(_work, "mod.bsa", BsaBuilder.Build(105, Named, ThreeFiles));
    }

    public void Dispose() { try { Directory.Delete(_work, recursive: true); } catch { /* temp scratch */ } }

    string At(string relative) => Path.Combine(_dest, Rel(relative));

    string Put(string relative, byte[] bytes)
    {
        var path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    string Extract() => BsaTools.BsaExtract(null!, _archive, out_path: _dest);

    static string Rel(string relative) => relative.Replace('/', Path.DirectorySeparatorChar);

    // Q1 option B: a different file refuses the call; nothing is written, the file is named and keeps its bytes.
    [Fact]
    public void ADifferentFileAtAnEntryPathRefusesAndNothingIsWritten()
    {
        var mine = Put("scripts/main.pex", Theirs);

        var r = Extract();

        Assert.StartsWith("error:", r);
        Assert.Contains("- " + Rel("scripts/main.pex"), r);
        Assert.Equal(Theirs, File.ReadAllBytes(mine));
        Assert.False(File.Exists(At("scripts/helper.pex")));
        Assert.Single(Directory.GetFiles(_dest, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void EveryDifferentFileIsNamed()
    {
        Put("scripts/main.pex", Theirs);
        Put("scripts/helper.pex", Theirs);

        var r = Extract();

        Assert.Contains("[!] already there (2)", r);
        Assert.Contains("- " + Rel("scripts/main.pex"), r);
        Assert.Contains("- " + Rel("scripts/helper.pex"), r);
    }

    // The header check counts the files already there: a sound archive with one is refused for that file, not as corrupt.
    [Fact]
    public void TheHeaderCheckCountsTheFilesAlreadyThere()
    {
        Put("scripts/main.pex", Theirs);

        var r = Extract();

        Assert.Contains("1 of the 3 file(s)", r);
        Assert.DoesNotContain("declares", r);
    }

    [Fact]
    public void AnAllDifferentExtractSaysSoAndNotThatTheArchiveWasEmpty()
    {
        Put("scripts/main.pex", Theirs);
        Put("scripts/helper.pex", Theirs);
        Put("sound/voice/test.esp/femalecommoner/hello_000012ab_1.fuz", Theirs);

        var r = Extract();

        Assert.Contains("3 of the 3 file(s)", r);
        Assert.DoesNotContain("contained no files", r);
    }

    // under= filters before the compare: a different file at a path the filter leaves out does not refuse the extract.
    [Fact]
    public void ADifferentFileOutsideUnderDoesNotRefuse()
    {
        var mine = Put("scripts/helper.pex", Theirs);

        var r = BsaTools.BsaExtract(null!, _archive, out_path: _dest, under: new[] { "scripts/main.pex" });

        Assert.StartsWith("extracted", r);
        Assert.True(File.Exists(At("scripts/main.pex")));
        Assert.Equal(Theirs, File.ReadAllBytes(mine));
    }

    // An existing file another program holds unshared cannot be compared: it is named as unreadable, never taken as absent.
    [Fact]
    public void AFileThatCannotBeReadIsLeftAndNamed()
    {
        var mine = Put("scripts/main.pex", Theirs);

        string r;
        using (new FileStream(mine, FileMode.Open, FileAccess.Read, FileShare.None))
            r = Extract();

        Assert.Contains("- " + Rel("scripts/main.pex") + " (could not be read)", r);
        Assert.Equal(Theirs, File.ReadAllBytes(mine));
        Assert.Single(Directory.GetFiles(_dest, "*", SearchOption.AllDirectories));
    }

    // #1437's failing write: a byte-range lock through another program's handle. The file keeps every byte.
    [Fact]
    public void AByteRangeLockedFileKeepsItsBytes()
    {
        var mine = Put("scripts/main.pex", Theirs);

        string r;
        using (var held = new FileStream(mine, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            held.Lock(0, 16);
            r = Extract();
            held.Unlock(0, 16);
        }

        Assert.StartsWith("error:", r);
        Assert.Equal(Theirs, File.ReadAllBytes(mine));
    }

    // Spelled in another case on disk, it is the same file.
    [Fact]
    public void AFileSpelledInAnotherCaseIsTheSameFile()
    {
        var mine = Put("SCRIPTS/MAIN.PEX", Theirs);

        var r = Extract();

        Assert.StartsWith("error:", r);
        Assert.Contains("[!] already there (1)", r);
        Assert.Equal(Theirs, File.ReadAllBytes(mine));
    }

    // A write that fails leaves nothing at its path: the staged write's temp is blocked by a folder of its name.
    [Fact]
    public void AFailedWriteLeavesNothingAtItsPath()
    {
        Directory.CreateDirectory(At("scripts/main.pex") + ".houseCARL-tmp");

        var r = Extract();

        Assert.StartsWith("extract FAILED:", r);
        Assert.False(File.Exists(At("scripts/main.pex")));
    }

    // A write that fails after its temp is written leaves no temp: the commit is blocked by a folder at the entry's own path.
    [Fact]
    public void AWriteThatFailsAfterItsTempIsWrittenLeavesNoTemp()
    {
        Directory.CreateDirectory(At("scripts/main.pex"));

        var r = Extract();

        Assert.StartsWith("extract FAILED:", r);
        Assert.False(File.Exists(At("scripts/main.pex") + ".houseCARL-tmp"));
    }

    // The list of files already there is cut at the answer's size, with the full count kept.
    [Fact]
    public void ALongListIsCutWithItsFullCount()
    {
        const int n = 600;
        var files = Enumerable.Range(0, n)
            .Select(i => ($"a_rather_long_mesh_name_so_that_six_hundred_of_them_overrun_the_answer_{i:D4}.nif", BsaBuilder.Bytes("arc" + i, 8)))
            .ToArray();
        var archive = Write(_work, "many.bsa", BsaBuilder.Build(105, Named, new[] { ("meshes", files) }));
        foreach (var (name, _) in files) Put("meshes/" + name, Theirs);

        var r = BsaTools.BsaExtract(null!, archive, out_path: _dest);

        Assert.Contains($"[!] already there ({n})", r);
        int shown = r.Split("\n  - ").Length - 1;
        Assert.InRange(shown, 1, n - 1);
        Assert.Contains($"[{n - shown} more file(s) not shown]", r);
        Assert.True(r.Length <= Wire.DefaultMaxChars, $"{r.Length} chars");
    }
}
