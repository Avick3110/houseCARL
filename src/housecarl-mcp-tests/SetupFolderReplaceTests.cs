using Xunit;
using SetupProgram = HousecarlSetup.Program;
using SetupUninstall = HousecarlSetup.Uninstall;

namespace HousecarlMcpTests;

/// <summary>#1436 and #1454: every folder setup installs is houseCARL's whole. An install leaves it holding the
/// package's files and the server's own files and nothing else; an uninstall removes it whole; a link inside one is
/// removed as the link.</summary>
[Collection(SetupInstallerCollection.Name)]
[Trait("tier", "unit")]
public sealed class SetupFolderReplaceTests
{
    /// <summary>What the server writes beside houseCARL.user.json, relative to its folder.</summary>
    static readonly string[] ServerOwn =
    [
        "houseCARL.user.json", "houseCARL.user.json.corrupt.bak", "houseCARL.user.json.tmp", "results/r1.json",
    ];

    static string Tree(SetupInstallerSandbox box) => SetupProgram.ClaudeSkillsDest(box.Home);
    static string Shared(SetupInstallerSandbox box) => SetupProgram.CodexSkillsRoot(box.Home);
    static string CodexServer(SetupInstallerSandbox box) => SetupProgram.CodexServerDir(box.Home, box.Home);

    static void SeedServerOwn(string serverDir)
    {
        foreach (string f in ServerOwn) SetupInstallerSandbox.WriteFile(Path.Combine(serverDir, f), "saved " + f);
    }

    static void AssertServerOwnKept(string serverDir)
    {
        foreach (string f in ServerOwn) Assert.Equal("saved " + f, File.ReadAllText(Path.Combine(serverDir, f)));
    }

    // A Claude upgrade over an earlier layout with no record (1.x, or by hand): the tree is the package plus the
    // server's own files. A dropped skill, an old page in a kept skill, an old server file, setup's old record, a
    // user's skill and a user's file all go.
    [Fact]
    public void AClaudeUpgradeLeavesOnlyThePackageAndTheServersOwnFiles()
    {
        using var box = new SetupInstallerSandbox();
        box.WritePackage("kept-one");
        string tree = Tree(box);
        foreach (string f in new[]
                 {
                     ".claude-plugin/plugin.json", "server/housecarl-mcp.exe", "server/old-server.dll",
                     "skills/kept-one/SKILL.md", "skills/kept-one/references/old-page.md", "skills/dropped/SKILL.md",
                     "skills/users-own/SKILL.md", "installed-skills.txt", "my-notes.txt",
                 })
            SetupInstallerSandbox.WriteFile(Path.Combine(tree, f), "old");
        SeedServerOwn(Path.Combine(tree, "server"));

        SetupProgram.InstallResult result = null!;
        SetupInstallerSandbox.Capture(() => result = box.Install(SetupProgram.Target.Claude));
        Assert.Equal(SetupProgram.InstallOutcome.Installed, result.Outcome);

        List<string> expected = SetupInstallerSandbox.Files(box.Src)
            .Concat(ServerOwn.Select(f => "server/" + f)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(expected, SetupInstallerSandbox.Files(tree));
        AssertServerOwnKept(Path.Combine(tree, "server"));
    }

    // #1454: an old file inside a skill the new version keeps is gone after an upgrade, at both hosts.
    [Fact]
    public void AnOldFileInsideAKeptSkillIsGoneAfterAnUpgrade()
    {
        using var box = new SetupInstallerSandbox();
        box.WritePackage("kept-one");
        SetupInstallerSandbox.Capture(() => box.Install(SetupProgram.Target.Both));
        string claudePage = Path.Combine(Tree(box), "skills", "kept-one", "references", "old-page.md");
        string codexPage = Path.Combine(Shared(box), "kept-one", "references", "old-page.md");
        SetupInstallerSandbox.WriteFile(claudePage, "old");
        SetupInstallerSandbox.WriteFile(codexPage, "old");

        SetupInstallerSandbox.Capture(() => box.Install(SetupProgram.Target.Both));

        Assert.False(File.Exists(claudePage));
        Assert.False(File.Exists(codexPage));
        Assert.True(File.Exists(Path.Combine(Tree(box), "skills", "kept-one", "SKILL.md")));
        Assert.True(File.Exists(Path.Combine(Shared(box), "kept-one", "SKILL.md")));
    }

    // A Codex upgrade: the server folder holds the package's server plus the server's own files, each shipped
    // skill folder holds exactly the package's copy, and a folder of another name in the shared root is untouched.
    [Fact]
    public void ACodexUpgradeLeavesEachHouseCarlFolderHoldingThePackageOnly()
    {
        using var box = new SetupInstallerSandbox();
        box.WritePackage("kept-one", "kept-two");
        SetupInstallerSandbox.Capture(() => box.Install(SetupProgram.Target.Codex));
        SetupInstallerSandbox.WriteFile(Path.Combine(CodexServer(box), "old-server.dll"), "old");
        SeedServerOwn(CodexServer(box));
        SetupInstallerSandbox.WriteFile(Path.Combine(Shared(box), "kept-one", "old-page.md"), "old");
        SetupInstallerSandbox.WriteFile(Path.Combine(Shared(box), "kept-two", "notes", "mine.md"), "old");
        SetupInstallerSandbox.WriteFile(Path.Combine(Shared(box), "someone-elses-skill", "SKILL.md"), "not ours");

        SetupInstallerSandbox.Capture(() => box.Install(SetupProgram.Target.Codex));

        Assert.Equal(
            SetupInstallerSandbox.Files(Path.Combine(box.Src, "server")).Concat(ServerOwn).Order(StringComparer.Ordinal),
            SetupInstallerSandbox.Files(CodexServer(box)));
        AssertServerOwnKept(CodexServer(box));
        foreach (string skill in new[] { "kept-one", "kept-two" })
            Assert.Equal(SetupInstallerSandbox.Files(Path.Combine(box.Src, "skills", skill)),
                         SetupInstallerSandbox.Files(Path.Combine(Shared(box), skill)));
        Assert.Equal("not ours", File.ReadAllText(Path.Combine(Shared(box), "someone-elses-skill", "SKILL.md")));
    }

    // With no Codex record the shipped names are replaced and no other folder in the shared root is removed.
    [Fact]
    public void WithNoCodexRecordOnlyTheShippedSkillFoldersAreReplaced()
    {
        using var box = new SetupInstallerSandbox();
        box.WritePackage("kept-one");
        SetupInstallerSandbox.WriteFile(Path.Combine(Shared(box), "kept-one", "old-page.md"), "old");
        SetupInstallerSandbox.WriteFile(Path.Combine(Shared(box), "an-old-dropped-one", "SKILL.md"), "unrecorded");

        SetupInstallerSandbox.Capture(() => box.Install(SetupProgram.Target.Codex));

        Assert.Equal(["SKILL.md"], SetupInstallerSandbox.Files(Path.Combine(Shared(box), "kept-one")));
        Assert.True(File.Exists(Path.Combine(Shared(box), "an-old-dropped-one", "SKILL.md")));
    }

    // A Codex record line that is not a bare folder name is dropped, so it cannot point the prune outside the root.
    [Fact]
    public void ACodexRecordLineThatIsNotAFolderNameIsDropped()
    {
        using var box = new SetupInstallerSandbox();
        box.WritePackage("kept-one");
        SetupInstallerSandbox.Capture(() => box.Install(SetupProgram.Target.Codex));
        string outside = Path.Combine(box.Home, ".agents", "outside");
        SetupInstallerSandbox.WriteFile(Path.Combine(outside, "mine.txt"), "mine");
        string record = SetupProgram.CodexSkillRecord(box.Home, box.Home);
        File.WriteAllLines(record, File.ReadAllLines(record).Append(@"..\outside").Append("../outside"));

        SetupInstallerSandbox.Capture(() => box.Install(SetupProgram.Target.Codex));

        Assert.True(File.Exists(Path.Combine(outside, "mine.txt")));
        Assert.DoesNotContain(File.ReadAllLines(record), l => l.Contains("outside"));
    }

    // A link inside the tree is removed as the link on install, also where the package writes: what it points at
    // keeps its files, and the package's copy lands in a real folder.
    [Fact]
    public void AnInstallRemovesALinkInsideTheTreeAsTheLink()
    {
        using var box = new SetupInstallerSandbox();
        box.WritePackage("kept-one");
        SetupInstallerSandbox.Capture(() => box.Install(SetupProgram.Target.Claude));
        string mineA = Path.Combine(box.Root, "mine-a");
        string mineB = Path.Combine(box.Root, "mine-b");
        SetupInstallerSandbox.WriteFile(Path.Combine(mineA, "SKILL.md"), "mine");
        SetupInstallerSandbox.WriteFile(Path.Combine(mineB, "SKILL.md"), "mine");
        string shippedName = Path.Combine(Tree(box), "skills", "kept-one");
        Directory.Delete(shippedName, recursive: true);
        SetupInstallerSandbox.Junction(shippedName, mineA);
        SetupInstallerSandbox.Junction(Path.Combine(Tree(box), "skills", "linked"), mineB);
        // The server folder holds the kept files, so it is the one folder the install walks into; a link there is
        // still not walked.
        string mineC = Path.Combine(box.Root, "mine-c");
        SetupInstallerSandbox.WriteFile(Path.Combine(mineC, "mine.txt"), "mine");
        string server = Path.Combine(Tree(box), "server");
        Directory.Delete(server, recursive: true);
        SetupInstallerSandbox.Junction(server, mineC);

        SetupInstallerSandbox.Capture(() => box.Install(SetupProgram.Target.Claude));

        Assert.Equal("mine", File.ReadAllText(Path.Combine(mineA, "SKILL.md")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(mineB, "SKILL.md")));
        Assert.Equal(["mine.txt"], SetupInstallerSandbox.Files(mineC));
        Assert.Null(new DirectoryInfo(server).LinkTarget);
        Assert.Null(new DirectoryInfo(shippedName).LinkTarget);
        Assert.Equal("kept-one", File.ReadAllText(Path.Combine(shippedName, "SKILL.md")));
        Assert.False(Directory.Exists(Path.Combine(Tree(box), "skills", "linked")));
    }

    // A link inside the tree is removed as the link on uninstall; what it points at keeps its files.
    [Fact]
    public void AnUninstallRemovesALinkInsideTheTreeAsTheLink()
    {
        using var box = new SetupInstallerSandbox();
        box.WritePackage("kept-one");
        SetupInstallerSandbox.Capture(() => box.Install(SetupProgram.Target.Claude));
        string mine = Path.Combine(box.Root, "mine");
        SetupInstallerSandbox.WriteFile(Path.Combine(mine, "SKILL.md"), "mine");
        SetupInstallerSandbox.Junction(Path.Combine(Tree(box), "skills", "linked"), mine);

        SetupInstallerSandbox.Capture(() => SetupUninstall.TryUninstall(SetupProgram.Target.Claude, box.Home, box.Home));

        Assert.False(Directory.Exists(Tree(box)));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(mine, "SKILL.md")));
    }

    /// <summary>A Claude install of a package that also ships server/aaa.dll (copied before the exe), then a fresh
    /// claude.json, so a later registration shows.</summary>
    static string InstalledWithASecondServerFile(SetupInstallerSandbox box)
    {
        box.WritePackage("kept-one");
        SetupInstallerSandbox.WriteFile(Path.Combine(box.Src, "server", "aaa.dll"), "new dll");
        SetupInstallerSandbox.Capture(() => box.Install(SetupProgram.Target.Claude));
        File.Delete(SetupProgram.ClaudeJson(box.Home));
        return Path.Combine(Tree(box), "server", "aaa.dll");
    }

    // r1 #2: a held file at a path the package ships stops the run, and the tree still holds the manifest, the server
    // and the skills, because a shipped path is overwritten rather than deleted first.
    [Fact]
    public void AHeldFileAtAShippedPathLeavesATreeThatStillLoads()
    {
        using var box = new SetupInstallerSandbox();
        string dll = InstalledWithASecondServerFile(box);

        SetupProgram.InstallResult result = null!;
        using (new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.Read))
            SetupInstallerSandbox.Capture(() => result = box.Install(SetupProgram.Target.Claude));

        Assert.Equal(SetupProgram.InstallOutcome.ServerInUse, result.Outcome);
        foreach (string f in new[] { ".claude-plugin/plugin.json", "server/housecarl-mcp.exe", "skills/kept-one/SKILL.md" })
            Assert.True(File.Exists(Path.Combine(Tree(box), f)), f + " is gone");
    }

    // r1 #5: a read-only file at a path the package ships is named at the end, and the run still registers.
    [Fact]
    public void AReadOnlyFileAtAShippedPathIsNamedAndTheRunRegisters()
    {
        using var box = new SetupInstallerSandbox();
        string dll = InstalledWithASecondServerFile(box);
        File.SetAttributes(dll, FileAttributes.ReadOnly);

        SetupProgram.InstallResult result = null!;
        string said = SetupInstallerSandbox.Capture(() => result = box.Install(SetupProgram.Target.Claude));

        Assert.Equal(SetupProgram.InstallOutcome.Installed, result.Outcome);
        Assert.Contains("housecarl", File.ReadAllText(SetupProgram.ClaudeJson(box.Home)));
        Assert.Contains(said.Split('\n'), l => l.Trim() == "- " + dll);
    }

    // r1 #3: a file that will not delete but takes the overwrite (open elsewhere without delete sharing) is the new
    // package's file afterwards, and the end note does not name it.
    [Fact]
    public void AFileTheCopyRewroteIsNotNamed()
    {
        using var box = new SetupInstallerSandbox();
        string dll = InstalledWithASecondServerFile(box);
        SetupInstallerSandbox.WriteFile(dll, "old dll");

        SetupProgram.InstallResult result = null!;
        string said;
        using (new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            said = SetupInstallerSandbox.Capture(() => result = box.Install(SetupProgram.Target.Claude));

        Assert.Equal(SetupProgram.InstallOutcome.Installed, result.Outcome);
        Assert.Equal("new dll", File.ReadAllText(dll));
        Assert.DoesNotContain(dll, said);
    }

    // r1 #11: what setup keeps is what the server writes beside its config: the config, the copy a corrupt one is
    // moved to, the temp a write that could not commit leaves, and the results folder.
    [Fact]
    public void TheServerOwnFilesAreWhatTheServerWritesBesideItsConfig()
    {
        using var box = new SetupInstallerSandbox();
        string dir = Path.Combine(box.Root, "server");
        var store = new UserConfigStore(Path.Combine(dir, "houseCARL.user.json"));
        SetupInstallerSandbox.WriteFile(store.FilePath, "{ not json");
        store.Load();
        SetupInstallerSandbox.WriteFile(store.FilePath, "{}");
        File.SetAttributes(store.FilePath, FileAttributes.ReadOnly);
        Assert.False(store.Update(_ => { }).ok);
        string results = HousecarlMcp.LoadOrderService.WithInstance(null, 0, store).ResultsDir;

        List<string> written = Directory.GetFileSystemEntries(dir).Select(e => Path.GetFileName(e))
            .Append(Path.GetRelativePath(dir, results)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(HousecarlSetup.OwnedFolder.ServerOwnFiles.Order(StringComparer.Ordinal), written);
    }

    // A tree root that is itself a link is written through: the link stays and its target becomes the package's.
    [Fact]
    public void ATreeRootThatIsALinkIsWrittenThrough()
    {
        using var box = new SetupInstallerSandbox();
        box.WritePackage("kept-one");
        string target = Path.Combine(box.Root, "elsewhere");
        SetupInstallerSandbox.WriteFile(Path.Combine(target, "skills", "kept-one", "old-page.md"), "old");
        SetupInstallerSandbox.Junction(Tree(box), target);

        SetupInstallerSandbox.Capture(() => box.Install(SetupProgram.Target.Claude));

        Assert.NotNull(new DirectoryInfo(Tree(box)).LinkTarget);
        Assert.Equal(SetupInstallerSandbox.Files(box.Src), SetupInstallerSandbox.Files(target));
    }
}
