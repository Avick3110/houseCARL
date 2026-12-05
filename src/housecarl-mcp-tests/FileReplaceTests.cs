using System.ComponentModel;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using HousecarlCore;
using HousecarlMcp;
using Xunit;
using static HousecarlMcpTests.PlaceInstance;

namespace HousecarlMcpTests;

/// <summary><see cref="AtomicFile.WriteAllBytes"/> says what was at the path, from the swap it made: nothing, the same
/// bytes, or another file, which an unreadable old file still counts as.</summary>
[Trait("tier", "unit")]
public sealed class AtomicFilePriorTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-atomic-prior-" + Guid.NewGuid().ToString("N"));
    public AtomicFilePriorTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { /* temp */ } }

    string At(string name) => Path.Combine(_dir, name);

    [Fact]
    public void NothingThereIsNone() => Assert.Equal(PriorFile.None, AtomicFile.WriteAllBytes(At("a.bin"), new byte[] { 1 }));

    [Fact]
    public void TheSameBytesThereIsSameBytes()
    {
        File.WriteAllBytes(At("a.bin"), new byte[] { 1, 2 });
        Assert.Equal(PriorFile.SameBytes, AtomicFile.WriteAllBytes(At("a.bin"), new byte[] { 1, 2 }));
    }

    [Fact]
    public void AnotherFileThereIsReplaced()
    {
        File.WriteAllBytes(At("a.bin"), new byte[] { 9, 9 });
        Assert.Equal(PriorFile.Replaced, AtomicFile.WriteAllBytes(At("a.bin"), new byte[] { 1, 2 }));
        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(At("a.bin")));
    }

    [Fact]
    public void AFileThereUnderAnotherCaseIsReplaced()
    {
        File.WriteAllBytes(At("A.BIN"), new byte[] { 9 });
        Assert.Equal(PriorFile.Replaced, AtomicFile.WriteAllBytes(At("a.bin"), new byte[] { 1 }));
    }

    [Fact]
    public void AnOldFileThatCannotBeReadButIsReplacedIsReplacedNotNothing()
    {
        var path = At("a.bin");
        File.WriteAllBytes(path, new byte[] { 1, 2 });
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().Name, FileSystemRights.ReadData, AccessControlType.Deny);
        var fi = new FileInfo(path);
        var sec = fi.GetAccessControl();
        sec.AddAccessRule(rule);
        fi.SetAccessControl(sec);
        Assert.ThrowsAny<UnauthorizedAccessException>(() => File.ReadAllBytes(path));

        // The same bytes, so only the unread old file keeps this from claiming them.
        Assert.Equal(PriorFile.Replaced, AtomicFile.WriteAllBytes(path, new byte[] { 1, 2 }));
    }

    /// <summary>Two 128 KB chunks that differ, so each chunk of the new bytes is compared at its own offset.</summary>
    static byte[] TwoChunks(byte first, byte second)
    {
        const int Chunk = 1 << 17;
        var b = new byte[2 * Chunk];
        Array.Fill(b, first, 0, Chunk);
        Array.Fill(b, second, Chunk, Chunk);
        return b;
    }

    [Fact]
    public void AFileDifferingOnlyPastTheFirstChunkIsReplaced()
    {
        File.WriteAllBytes(At("big.bin"), TwoChunks(1, 1));
        Assert.Equal(PriorFile.Replaced, AtomicFile.WriteAllBytes(At("big.bin"), TwoChunks(1, 2)));
    }

    [Fact]
    public void AFileIdenticalAcrossChunksIsSameBytes()
    {
        File.WriteAllBytes(At("big.bin"), TwoChunks(1, 2));
        Assert.Equal(PriorFile.SameBytes, AtomicFile.WriteAllBytes(At("big.bin"), TwoChunks(1, 2)));
    }

    /// <summary>The file-to-file compare to_file= stages through: one chunk at its own offset, a length, an unreadable or missing old file.</summary>
    [Fact]
    public void HoldsFileBytesComparesTheTwoFilesWhole()
    {
        File.WriteAllBytes(At("old"), TwoChunks(1, 2));
        File.WriteAllBytes(At("same"), TwoChunks(1, 2));
        File.WriteAllBytes(At("late"), TwoChunks(1, 1));
        File.WriteAllBytes(At("short"), new byte[] { 1 });
        Assert.True(AtomicFile.HoldsFileBytes(At("old"), At("same")));
        Assert.False(AtomicFile.HoldsFileBytes(At("old"), At("late")));
        Assert.False(AtomicFile.HoldsFileBytes(At("old"), At("short")));
        Assert.False(AtomicFile.HoldsFileBytes(At("missing"), At("same")));

        var fi = new FileInfo(At("old"));
        var sec = fi.GetAccessControl();
        sec.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().Name, FileSystemRights.ReadData, AccessControlType.Deny));
        fi.SetAccessControl(sec);
        Assert.False(AtomicFile.HoldsFileBytes(At("old"), At("same")));
    }

    [Fact]
    public void CommitSaysWhetherAFileWasThere()
    {
        File.WriteAllBytes(At("s1"), new byte[] { 1 });
        Assert.Equal(PriorFile.None, AtomicFile.Commit(At("s1"), At("f")));
        File.WriteAllBytes(At("s2"), new byte[] { 1 });
        Assert.Equal(PriorFile.Replaced, AtomicFile.Commit(At("s2"), At("f")));
    }
}

/// <summary>housecarl_place says, per row and on both transports, what the write found at the destination file: a
/// different file, the same bytes, nothing, or the file an earlier row of the same call placed. The answer comes from
/// the write, so it holds whatever the folder's standing in MO2.</summary>
[Trait("tier", "integration")]
public sealed class PlaceReplaceTests
{
    const string Rel = @"meshes\w\sword.nif";
    static readonly byte[] Old = { 7, 7, 7, 7, 7 };
    static readonly byte[] New = { 1, 2, 3 };

    /// <summary>A houseCARL folder "houseCARL - Pl" holding <paramref name="held"/> at <see cref="Rel"/>, under the given mod list.</summary>
    static (PlaceInstance P, LoadOrderService Svc, string Src) World(byte[]? held, params string[] modlist)
    {
        var p = new PlaceInstance();
        var folder = p.Mod("houseCARL - Pl");
        File.WriteAllText(Path.Combine(folder, "meta.ini"), $"[General]\r\n{HousecarlOwnerMeta.Section}\r\ngenerated=true\r\n");
        if (held is not null) Loose(folder, Rel, held);
        p.Profile(Array.Empty<string>(), Array.Empty<string>(), modlist);
        return (p, p.Open(), p.Scratch("new.nif", New));
    }

    static string PlaceText(LoadOrderService svc, string src, string? format = null)
        => PlaceTools.Place(svc, new[] { new PlaceTarget { Path = Rel, Source = src } }, into: "houseCARL - Pl", format: format);

    [Theory]
    [InlineData("unlisted")]
    [InlineData("-houseCARL - Pl")]
    [InlineData("+houseCARL - Pl")]
    [InlineData("below another")]
    [InlineData("overwrite wins")]
    public void ADifferentFileInTheFolderIsSaidReplacedWhateverItsStanding(string standing)
    {
        var modlist = standing switch
        {
            "unlisted" => Array.Empty<string>(),
            "below another" => new[] { "+Other", "+houseCARL - Pl" },
            "overwrite wins" => new[] { "+houseCARL - Pl" },
            _ => new[] { standing },
        };
        var (p, svc, src) = World(Old, modlist);
        using var _ = p;
        if (standing == "below another") Loose(p.Mod("Other"), Rel, Old);
        if (standing == "overwrite wins") Loose(p.Overwrite, Rel, Old);
        p.TouchModlist();

        var text = PlaceText(svc, src);

        Assert.Contains(WriteSentences.Twins.FileReplacedOwnFolder, text);
        Assert.Equal(New, File.ReadAllBytes(Path.Combine(p.Mods, "houseCARL - Pl", Rel)));
    }

    [Fact]
    public void ADifferentFileIsSaidReplacedInJson()
    {
        var (p, svc, src) = World(Old);
        using var _ = p;
        var row = JsonDocument.Parse(PlaceText(svc, src, "json")).RootElement.GetProperty("results")[0];
        Assert.True(row.GetProperty("replaced").GetBoolean());
        Assert.False(row.GetProperty("replaced_same_bytes").GetBoolean());
        Assert.Equal(WriteSentences.Twins.FileReplacedOwnFolder, row.GetProperty("replaced_note").GetString());
    }

    [Fact]
    public void TheSameBytesAreSaidAsTheSameFileWithNoAlarm()
    {
        var (p, svc, src) = World(New);
        using var _ = p;
        var text = PlaceText(svc, src);
        Assert.Contains(WriteSentences.Twins.FileSameBytes, text);
        Assert.DoesNotContain("REPLACED", text);
        var row = JsonDocument.Parse(PlaceText(svc, src, "json")).RootElement.GetProperty("results")[0];
        Assert.True(row.GetProperty("replaced_same_bytes").GetBoolean());
    }

    [Fact]
    public void NothingThereSaysNoReplace()
    {
        var (fresh, freshSvc, freshSrc) = World(null);
        using (fresh)
        {
            var first = JsonDocument.Parse(PlaceText(freshSvc, freshSrc, "json")).RootElement.GetProperty("results")[0];
            Assert.False(first.GetProperty("replaced").GetBoolean());
            Assert.False(first.GetProperty("replaced_same_bytes").GetBoolean());
            Assert.Equal(JsonValueKind.Null, first.GetProperty("replaced_note").ValueKind);
        }

        var (p, svc, src) = World(null);
        using var _ = p;
        var text = PlaceText(svc, src);
        Assert.DoesNotContain("REPLACED", text);
        Assert.DoesNotContain("EXACTLY these bytes", text);
        var row = JsonDocument.Parse(PlaceText(svc, p.Scratch("other.nif", Old), "json")).RootElement.GetProperty("results")[0];
        Assert.True(row.GetProperty("replaced").GetBoolean());   // the second call does find the first one's file
    }

    [Fact]
    public void AWinningFolderIsNotSaidToReplaceItsOwnEarlierCopy()
    {
        var (p, svc, src) = World(Old, "+houseCARL - Pl");
        using var _ = p;
        var text = PlaceText(svc, src);
        Assert.DoesNotContain("its own earlier copy", text);
        Assert.Contains("already provided this path", text);
        Assert.Contains(WriteSentences.Twins.FileReplacedOwnFolder, text);
    }

    [Fact]
    public void OnePathTwiceInOneCallTheSecondRowSaysItReplacedTheFirst()
    {
        using var p = new PlaceInstance();
        p.Profile(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());
        var svc = p.Open();
        var text = PlaceTools.Place(svc, new[]
        {
            new PlaceTarget { Path = Rel, Source = p.Scratch("a.nif", Old) },
            // The same file spelled another way: the rows are matched on the path written, not the path typed.
            new PlaceTarget { Path = Rel.Replace('\\', '/').ToUpperInvariant(), Source = p.Scratch("b.nif", New) },
        }, patch: "Twice");

        int first = text.IndexOf(Rel, StringComparison.OrdinalIgnoreCase), second = text.IndexOf(Rel, first + 1, StringComparison.OrdinalIgnoreCase);
        Assert.True(second > first, text);
        Assert.DoesNotContain("REPLACED", text[..second]);
        Assert.Contains(WriteSentences.Twins.FileReplacedEarlierRow, text[second..]);
    }

    // HELD: a read handle on the file in the folder refuses the place with the held-file sentence, without the lane's lead.
    [Fact]
    public void AHeldFileInTheFolderAnswersTheHeldSentenceWithoutTheLead()
    {
        var (p, svc, src) = World(Old);
        using var _ = p;
        var dest = Path.Combine(p.Mods, "houseCARL - Pl", Rel);
        string text;
        using (new FileStream(dest, FileMode.Open, FileAccess.Read, FileShare.Read))
            text = PlaceText(svc, src);

        Assert.Contains(AtomicCommitGuardTests.Held(dest), text);
        Assert.DoesNotContain("into the patch folder:", text);
        Assert.Equal(Old, File.ReadAllBytes(dest));
    }

    [Fact]
    public void TheToolTextNoLongerSaysOriginalsAreNeverTouched()
    {
        var d = typeof(PlaceTools).GetMethod(nameof(PlaceTools.Place))!.GetCustomAttribute<DescriptionAttribute>()!.Description;
        Assert.DoesNotContain("originals are never touched", d);
        Assert.Contains("is replaced", d);
    }
}

/// <summary>compile_script builds in a private folder and writes the one .pex through the door that says what was
/// there; driven by a stand-in compiler (a .cmd that drops a .pas and a .pex into its -o folder), so it runs on CI.</summary>
[Trait("tier", "integration")]
[Collection(Serial)]
public sealed class CompileReplaceTests : IDisposable
{
    /// <summary>The compile classes run one at a time, so a private build folder seen in the temp folder is this test's.</summary>
    public const string Serial = "papyrus-compile";

    static readonly byte[] Built = { 0xFA, 0x57, 0xC0, 0xDE };
    readonly string _root = Path.Combine(Path.GetTempPath(), "hc-compile-replace-" + Guid.NewGuid().ToString("N"));
    readonly string _compiler, _out;

    // Takes the last argument as the output folder ('=' and ';' split arguments in cmd, so -o='s value is the last token).
    const string FakeCompiler = """
        @echo off
        set "here=%~dp0"
        set "obj=%~1"
        :next
        if "%~1"=="" goto done
        set "last=%~1"
        shift
        goto next
        :done
        if exist "%here%fail" exit /b 0
        > "%last%\%obj%.pas" echo assembly
        copy /y "%here%built.pex" "%last%\%obj%.pex" >nul
        if exist "%here%unreadable" icacls "%last%\%obj%.pex" /deny "%USERDOMAIN%\%USERNAME%:(RD)" >nul
        exit /b 0
        """;

    public CompileReplaceTests()
    {
        var bin = Path.Combine(_root, "bin");
        _out = Path.Combine(_root, "mod", "Scripts");
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(_out);
        _compiler = Path.Combine(bin, "FakeCompiler.cmd");
        File.WriteAllText(_compiler, FakeCompiler.Replace("\n", "\r\n"));
        File.WriteAllBytes(Path.Combine(bin, "built.pex"), Built);
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        try { Directory.Delete(_root, recursive: true); } catch { /* temp */ }
    }

    string Pex => Path.Combine(_out, "tbscript.pex");
    CompileResult Compile() => PapyrusCompile.CompileObject(_compiler, "tbscript", new[] { _root }, _out);

    [Fact]
    public void AnExistingPexIsReplacedAndSaidSo()
    {
        File.WriteAllBytes(Pex, new byte[] { 1 });
        var r = Compile();
        Assert.True(r.Success, r.Stdout + r.Stderr + r.WriteError);
        Assert.Equal(PriorFile.Replaced, r.Prior);
        Assert.Equal(Built, File.ReadAllBytes(Pex));
    }

    [Fact]
    public void NoPexThereIsNone()
    {
        var r = Compile();
        Assert.True(r.Success, r.Stdout + r.Stderr + r.WriteError);
        Assert.Equal(PriorFile.None, r.Prior);
        Assert.Equal(Pex, r.PexPath);
    }

    [Fact]
    public void APasBesideItIsLeftAloneAndNoneIsLeftBehind()
    {
        var mine = Path.Combine(_out, "tbscript.pas");
        File.WriteAllText(mine, "the modder's own");
        Assert.True(Compile().Success);
        Assert.Equal("the modder's own", File.ReadAllText(mine));

        File.Delete(mine);
        Assert.True(Compile().Success);
        Assert.False(File.Exists(mine));
    }

    [Fact]
    public void AFailedBuildLeavesTheOldPex()
    {
        File.WriteAllBytes(Pex, new byte[] { 1 });
        File.WriteAllText(Path.Combine(_root, "bin", "fail"), "");
        var r = Compile();
        Assert.False(r.Success);
        Assert.Null(r.WriteError);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Pex));
    }

    [Fact]
    public void AReadOnlyPexIsRefusedUnharmed()
    {
        File.WriteAllBytes(Pex, new byte[] { 1 });
        File.SetAttributes(Pex, FileAttributes.ReadOnly);
        var r = Compile();
        Assert.False(r.Success);
        Assert.NotNull(r.WriteError);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Pex));
        Assert.Contains(r.WriteError!, CompileRenderFixtures.Render(r, CompileRenderFixtures.Plan(), true));
    }

    [Fact]
    public void APexHeldOpenWithoutDeleteSharingIsRefusedUnharmed()
    {
        File.WriteAllBytes(Pex, new byte[] { 1 });
        CompileResult r;
        // Read and write sharing, so a plain overwrite would get through; only the swap needs delete sharing.
        using (new FileStream(Pex, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            r = Compile();
        Assert.False(r.Success);
        Assert.NotNull(r.WriteError);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Pex));
    }

    [Fact]
    public void ABuiltPexThatCannotBeReadIsNotCalledAFailedWriteToTheDestination()
    {
        File.WriteAllBytes(Pex, new byte[] { 1 });
        File.WriteAllText(Path.Combine(_root, "bin", "unreadable"), "");
        var r = Compile();
        Assert.False(r.Success);
        Assert.NotNull(r.WriteError);
        Assert.Contains("private build file", r.WriteError);
        Assert.DoesNotContain(Pex, r.WriteError);
        // The rendered reply says the destination is unchanged once, says to re-run, and has no stray ".;".
        var reply = CompileRenderFixtures.Render(r, CompileRenderFixtures.Plan(), true);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(reply, "unchanged|not touched"));
        Assert.Contains("Re-run the compile.", reply);
        Assert.DoesNotContain(".;", reply);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Pex));
        Assert.False(Directory.Exists(Path.GetDirectoryName(r.WriteError!.Split('\'')[1])), "the private build folder was left");
    }

    [Fact]
    public void AnOutputFolderNotThereYetIsMade()
    {
        Directory.Delete(_out);
        var r = Compile();
        Assert.True(r.Success, r.WriteError);
        Assert.Equal(Built, File.ReadAllBytes(Pex));
    }

    [Fact]
    public void ThePrivateBuildFolderIsRemoved()
    {
        string[] Private() => Directory.GetDirectories(Path.GetTempPath(), "houseCARL-compile-*");
        var before = Private();
        Assert.True(Compile().Success);
        Assert.Empty(Private().Except(before));
    }

    static CompileResult Ok(PriorFile prior) => CompileRenderFixtures.Ok with { Prior = prior };

    [Fact]
    public void OutPathOverAPexSaysTheFolderYouNamedForm()
    {
        var text = CompileRenderFixtures.Render(Ok(PriorFile.Replaced), CompileRenderFixtures.Plan(), true);
        Assert.Contains(WriteSentences.FileReplacedUserFolder, text);
    }

    [Fact]
    public void IntoOverAPexSaysTheHouseCarlFolderForm()
    {
        var text = CompileRenderFixtures.Render(Ok(PriorFile.Replaced), CompileRenderFixtures.Plan(), false);
        Assert.Contains(WriteSentences.Twins.FileReplacedOwnFolder, text);
        Assert.DoesNotContain(WriteSentences.FileReplacedUserFolder, text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSameBytesThereAreSaidAsTheSameFile(bool userChoseOutputDir)
    {
        var text = CompileRenderFixtures.Render(Ok(PriorFile.SameBytes), CompileRenderFixtures.Plan(), userChoseOutputDir);
        Assert.Contains(WriteSentences.Twins.FileSameBytes, text);
        Assert.DoesNotContain("REPLACED", text);
    }

    [Fact]
    public void AWriteErrorKeepsTheImportPathAndTheWarnings()
    {
        var plan = CompileRenderFixtures.Plan();
        var r = CompileRenderFixtures.Ok with
        {
            Success = false, PexPath = null, WriteError = "the .pex compiled but could not be written.",
            Diagnostics = new[] { CompileRenderFixtures.Diag("first note"), CompileRenderFixtures.Diag("second note") },
        };
        var text = CompileRenderFixtures.Render(r, plan, true);
        Assert.Contains(r.WriteError, text);
        Assert.Contains("left unchanged", text);
        Assert.Contains(CompileTools.ImportSummary(plan), text);
        foreach (var d in r.Diagnostics) Assert.Contains(d.ToString(), text);
    }

    [Fact]
    public void NoPexThereSaysNoReplace()
    {
        var text = CompileRenderFixtures.Render(Ok(PriorFile.None), CompileRenderFixtures.Plan(), true);
        Assert.DoesNotContain("REPLACED", text);
    }

    [Fact]
    public void TheToolTextNoLongerSaysOriginalsAreUntouched()
    {
        var d = typeof(CompileTools).GetMethod(nameof(CompileTools.CompileScript))!.GetCustomAttribute<DescriptionAttribute>()!.Description;
        Assert.DoesNotContain("originals are", d);
        Assert.Contains("is replaced", d);
    }
}

/// <summary>compile_script itself, out_path= and into= over an existing .pex, each says its own replace form; driven by
/// a stand-in PapyrusCompiler.exe built here with the .NET Framework's csc, since the tool takes only an .exe.</summary>
[Trait("tier", "integration")]
[Collection(CompileReplaceTests.Serial)]
public sealed class CompileScriptReplaceTests : IDisposable
{
    static readonly byte[] Built = { 0xFA, 0x57, 0xC0, 0xDE };
    readonly PlaceInstance _p = new();
    readonly string _script, _compiler;

    // Copies built.pex beside the exe to <-o folder>\<object>.pex.
    const string StandIn = """
        using System.IO;
        class P
        {
            static void Main(string[] a)
            {
                string o = null;
                foreach (var s in a) if (s.StartsWith("-o=")) o = s.Substring(3).Trim('"');
                var here = Path.GetDirectoryName(typeof(P).Assembly.Location);
                File.Copy(Path.Combine(here, "built.pex"), Path.Combine(o, a[0] + ".pex"), true);
            }
        }
        """;

    public CompileScriptReplaceTests()
    {
        var bin = Path.Combine(_p.Root, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "StandIn.cs"), StandIn);
        File.WriteAllBytes(Path.Combine(bin, "built.pex"), Built);
        _compiler = Path.Combine(bin, "PapyrusCompiler.exe");
        var csc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET", "Framework64", "v4.0.30319", "csc.exe");
        using (var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(csc)
               { ArgumentList = { "/nologo", "/out:" + _compiler, Path.Combine(bin, "StandIn.cs") }, UseShellExecute = false, CreateNoWindow = true })!)
            proc.WaitForExit();
        Assert.True(File.Exists(_compiler), "csc did not build the stand-in compiler");

        var src = Path.Combine(_p.Root, "src");
        Directory.CreateDirectory(src);
        _script = Path.Combine(src, "tbscript.psc");
        File.WriteAllText(_script, "ScriptName tbscript\n");

        var own = _p.Mod("houseCARL - Sc");
        File.WriteAllText(Path.Combine(own, "meta.ini"), $"[General]\r\n{HousecarlOwnerMeta.Section}\r\ngenerated=true\r\n");
        _p.Profile(Array.Empty<string>(), Array.Empty<string>(), new[] { "+houseCARL - Sc", "+Mine" });
    }

    public void Dispose() => _p.Dispose();

    string CompileText(string? into = null, string? out_path = null)
    {
        var store = new UserConfigStore(Path.Combine(_p.Root, "user.json"));
        var bridge = new ToolPathResolver(store);
        Assert.True(bridge.Save(ToolDependency.PapyrusCompiler, _compiler).ok);
        return CompileTools.CompileScript(_p.Open(), bridge, store, _script, auto_imports: false, into: into, out_path: out_path);
    }

    static string OldPexIn(string modFolder)
    {
        var scripts = Path.Combine(modFolder, "Scripts");
        Directory.CreateDirectory(scripts);
        var pex = Path.Combine(scripts, "tbscript.pex");
        File.WriteAllBytes(pex, new byte[] { 1 });
        return pex;
    }

    [Fact]
    public void OutPathOverAPexSaysTheFolderYouNamedForm()
    {
        var pex = OldPexIn(_p.Mod("Mine"));
        var text = CompileText(out_path: _p.Mod("Mine"));
        Assert.Contains(WriteSentences.FileReplacedUserFolder, text);
        Assert.DoesNotContain(WriteSentences.Twins.FileReplacedOwnFolder, text);
        Assert.Equal(Built, File.ReadAllBytes(pex));
    }

    [Fact]
    public void IntoOverAPexSaysTheHouseCarlFolderForm()
    {
        var pex = OldPexIn(_p.Mod("houseCARL - Sc"));
        var text = CompileText(into: "houseCARL - Sc");
        Assert.Contains(WriteSentences.Twins.FileReplacedOwnFolder, text);
        Assert.DoesNotContain(WriteSentences.FileReplacedUserFolder, text);
        Assert.Equal(Built, File.ReadAllBytes(pex));
    }
}
