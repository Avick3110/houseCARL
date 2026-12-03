using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using Xunit;
using SetupProgram = HousecarlSetup.Program;

namespace HousecarlMcpTests;

/// <summary>What a run of the built setup exe says about houseCARL's entry, in the plan before it writes and in the
/// summary after.</summary>
[Collection(SetupInstallerCollection.Name)]
[Trait("tier", "unit")]
public sealed class SetupRunTextTests
{
    const string OldExe = @"C:\old\housecarl-mcp.exe";
    // Codex settings that turn houseCARL off, with a value that must not be printed.
    const string KeptOff = "enabled = false\ntool_timeout_sec = 600\n\n[mcp_servers.housecarl.env]\nTOKEN = \"tok-secret\"\n";

    static SetupInstallerSandbox Box()
    {
        var box = new SetupInstallerSandbox();
        box.WritePackage("skill-one");
        Directory.CreateDirectory(box.Home);
        // The published exe carries Tomlyn inside it; the built one reads it from beside it.
        foreach (string file in Directory.GetFiles(AppContext.BaseDirectory, "houseCARL-Setup.*").Append(Path.Combine(AppContext.BaseDirectory, "Tomlyn.dll")))
            File.Copy(file, Path.Combine(Path.GetDirectoryName(box.Src)!, Path.GetFileName(file)));
        return box;
    }

    sealed record Ran(int ExitCode, string Out, string Err)
    {
        static readonly string[] Closings = [" is installed for ", "houseCARL is removed from "];
        int Cut => Closings.Select(c => Out.IndexOf(c, StringComparison.Ordinal)).Max();
        public string Plan => Out[..Cut];
        public string Summary => Out[Cut..];
    }

    static Ran Setup(SetupInstallerSandbox box, params string[] args) => Run(box, args.Append("--yes").ToArray());

    /// <summary>The run with nobody to answer: without --yes it reaches the confirm only to be refused there.</summary>
    static Ran Run(SetupInstallerSandbox box, string[] args)
    {
        ProcessStartInfo psi = new(Path.Combine(Path.GetDirectoryName(box.Src)!, "houseCARL-Setup.exe"))
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        psi.Environment["HOUSECARL_SETUP_HOME"] = box.Home;
        using Process p = Process.Start(psi)!;
        p.StandardInput.Close();
        Task<string> said = p.StandardOutput.ReadToEndAsync();
        Task<string> err = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(60_000)) { p.Kill(entireProcessTree: true); Assert.Fail("setup did not finish"); }
        return new Ran(p.ExitCode, said.Result, err.Result);
    }

    static string Toml(SetupInstallerSandbox box) => SetupProgram.CodexConfigToml(box.Home);
    static string ClaudeJson(SetupInstallerSandbox box) => SetupProgram.ClaudeJson(box.Home);

    static void WriteToml(SetupInstallerSandbox box, string exe, string rest)
        => SetupInstallerSandbox.WriteFile(Toml(box), "[mcp_servers.housecarl]\ncommand = '" + exe + "'\n" + rest);

    static void WriteClaude(SetupInstallerSandbox box, JsonObject entry)
        => SetupInstallerSandbox.WriteFile(ClaudeJson(box),
            new JsonObject { ["mcpServers"] = new JsonObject { ["housecarl"] = entry } }.ToJsonString());

    /// <summary>What the plan or the summary says beside a config's path.</summary>
    static string ConfigLine(string part, string path)
        => part.Split(Environment.NewLine).Select(l => l.Trim())
            .Single(l => l.StartsWith(path + " ", StringComparison.Ordinal))[path.Length..].Trim();

    [Fact]
    public void AFirstInstallSaysRegisteredAndNamesTheCopy()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box), "model = \"m\"\n");

        Ran ran = Setup(box, "--both");

        Assert.Equal(0, ran.ExitCode);
        Assert.Contains("registers the server", ran.Plan);
        Assert.Contains("registered the server", ran.Summary);
        Assert.Contains("is kept in config.toml.houseCARL.bak", ran.Plan);
        Assert.Contains("is kept in config.toml.houseCARL.bak", ran.Summary);
        Assert.DoesNotContain(".claude.json.houseCARL", ran.Out);
        Assert.DoesNotContain("your settings", ran.Out);
    }

    [Fact]
    public void KeptClaudeSettingsAreNamedWithoutTheirValues()
    {
        using var box = Box();
        WriteClaude(box, new JsonObject
        {
            ["type"] = "stdio", ["command"] = OldExe, ["args"] = new JsonArray("--x"),
            ["env"] = new JsonObject { ["TOKEN"] = "tok-secret" }, ["timeout"] = 600000,
        });

        Ran ran = Setup(box, "--claude");

        Assert.Contains("keeps your settings on it: args, env, timeout" + Environment.NewLine, ran.Plan);
        Assert.Contains("kept your settings on it: args, env, timeout" + Environment.NewLine, ran.Summary);
        Assert.Contains("registered the server", ran.Summary);
        Assert.DoesNotContain("tok-secret", ran.Out);
        Assert.DoesNotContain("600000", ran.Out);
    }

    [Fact]
    public void SetupsOwnClaudeKeysAreNotNamedAsTheUsers()
    {
        using var box = Box();
        WriteClaude(box, new JsonObject { ["type"] = "stdio", ["command"] = OldExe, ["args"] = new JsonArray() });

        Assert.DoesNotContain("your settings", Setup(box, "--claude").Out);
    }

    [Fact]
    public void KeptCodexSettingsAreNamedWithoutTheirValues()
    {
        using var box = Box();
        WriteToml(box, OldExe, "# a = 1\nx.a = 1\nx.b = '''\n[mcp_servers.housecarl.fake]\n'''\n" + KeptOff + "\n[mcp_servers.other]\ncommand = 'x'\n\n[mcp_servers.other.env]\nB = '1'\n"
            + "\n[mcp_servers.housecarl.tools.a]\napproval_mode = \"approve\"\n\n[mcp_servers.housecarl.tools.b]\n"
            + "\n[[mcp_servers.housecarl.env_vars]]\nname = \"A\"\n");

        Ran ran = Setup(box, "--codex");

        Assert.Contains("keeps your settings on it: x, enabled, tool_timeout_sec, env, tools, env_vars" + Environment.NewLine, ran.Plan);
        Assert.Contains("kept your settings on it: x, enabled, tool_timeout_sec, env, tools, env_vars" + Environment.NewLine, ran.Summary);
        Assert.DoesNotContain("tok-secret", ran.Out);
        Assert.DoesNotContain("600", ran.Out.Replace(box.Root, ""));
    }

    [Theory]
    [InlineData("x = [\n[mcp_servers.housecarl]\ncommand = '" + OldExe + "'\ncert = '''\nc2VjcmV0dG9rZW4=\n'''\n")]
    [InlineData("x = 1]\n[mcp_servers.housecarl]\ncommand = '" + OldExe + "'\ncert = '''\nc2VjcmV0dG9rZW4=\n'''\n")]
    [InlineData("x = '''\n[mcp_servers.housecarl]\ncommand = '" + OldExe + "'\ncert = '''\nc2VjcmV0dG9rZW4=\n'''\n")]
    [InlineData("x = [\n[mcp_servers.housecarl]\nurl = 'u'\n[mcp_servers.other]\ncommand = 'x'\n[mcp_servers.housecarl.c2VjcmV0dG9rZW4]\n")]
    [InlineData("x = [\n[mcp_servers.housecarl.c2VjcmV0dG9rZW4]\n")]
    public void NoSettingIsNamedInAConfigLeftOpen(string toml)
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box), toml);

        Ran ran = Setup(box, "--codex");

        // Such a file does not load in Codex, so the run stops at it; what the reader says names no value either.
        Assert.Equal(1, ran.ExitCode);
        Assert.Contains("does not read as TOML", ran.Err);
        Assert.DoesNotContain("c2VjcmV0dG9rZW4", ran.Out + ran.Err);
        Assert.DoesNotContain("your settings", ran.Out);
    }

    [Fact]
    public void AConfigThatWillNotLoadIsRefusedNamingTheFileAndNothingChanged()
    {
        using var box = Box();
        WriteToml(box, OldExe, "enabled = false\nx = [\n");

        Ran ran = Setup(box, "--codex");

        Assert.Equal(1, ran.ExitCode);
        Assert.Contains("config.toml does not read as TOML, so setup did not write to it", ran.Err);
        Assert.Contains("Nothing was changed.", ran.Err);
        Assert.DoesNotContain("is installed", ran.Out);
        Assert.Contains("stops here", ConfigLine(ran.Out, Toml(box)));
    }

    /// <summary>Every file and folder under a folder, with each file's bytes.</summary>
    static string[] Entries(string dir)
        => Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories)
            .Select(e => e + "|" + (File.Exists(e) ? Convert.ToHexString(File.ReadAllBytes(e)) : "")).Order().ToArray();

    // r1 #9: a run the plan says stops is not asked to install; it stops at the plan with every file and folder as it was.
    [Fact]
    public void ARunThePlanSaysStopsIsNotAskedToInstall()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box), "[mcp_servers]\nhousecarl = { command = 'C:\\x\\housecarl-mcp.exe' }\n");
        string[] before = Entries(box.Root);

        Ran ran = Run(box, ["--codex"]);

        Assert.Equal(1, ran.ExitCode);
        Assert.Contains("stops here", ConfigLine(ran.Out, Toml(box)));
        Assert.Contains("would not load in Codex", ran.Err);
        Assert.Contains("Nothing was changed.", ran.Err);
        Assert.DoesNotContain("Press Enter", ran.Out + ran.Err);
        Assert.DoesNotContain("confirm", ran.Out + ran.Err);
        Assert.Equal(before, Entries(box.Root));
    }

    // Pins unchanged behaviour: a config setup cannot read at all is asked about as before; the run reports it.
    [Fact]
    public void AConfigSetupCannotOpenIsStillAskedAbout()
    {
        using var box = Box();
        WriteToml(box, OldExe, "");
        FileInfo toml = new(Toml(box));
        FileSystemAccessRule noRead = new(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny);
        FileSecurity acl = toml.GetAccessControl();
        acl.AddAccessRule(noRead);
        toml.SetAccessControl(acl);
        try
        {
            Ran ran = Run(box, ["--codex"]);

            Assert.Contains("cannot ask you to confirm", ran.Err);
        }
        finally
        {
            acl.RemoveAccessRule(noRead);
            toml.SetAccessControl(acl);
        }
    }

    [Theory]
    [InlineData("enabled = false # for now\n", true)]
    [InlineData("enabled = true\n", false)]
    [InlineData("\n[mcp_servers.housecarl.tools]\nenabled = false\n", false)]
    public void TheSummarySaysWhenCodexStillHasHouseCarlOff(string settings, bool off)
    {
        using var box = Box();
        WriteToml(box, OldExe, settings);

        Assert.Equal(off, Setup(box, "--codex").Summary.Contains("still turned off in Codex"));
        // The second run changes nothing, and says so still.
        Assert.Equal(off, Setup(box, "--codex").Summary.Contains("still turned off in Codex"));
    }

    [Fact]
    public void AReRunThatChangesNothingSaysAlreadyRegistered()
    {
        using var box = Box();
        Setup(box, "--both");
        File.AppendAllText(Toml(box), KeptOff);

        Ran ran = Setup(box, "--both");

        foreach (string part in new[] { ran.Plan, ran.Summary })
        {
            Assert.Equal(2, part.Split("already registered, so this file is not written to").Length - 1);
            Assert.DoesNotContain("registers the server", part);
            Assert.DoesNotContain("registered the server", part);
            Assert.DoesNotContain(".bak", part);
        }
        Assert.Contains("kept your settings on it: enabled, tool_timeout_sec, env", ran.Summary);
    }

    [Fact]
    public void ThePlanOfARunThatChangesNothingNamesTheSettingsAndThatHouseCarlIsOff()
    {
        using var box = Box();
        WriteToml(box, SetupProgram.CodexDestExe(box.Home, box.Home), KeptOff);

        Ran ran = Setup(box, "--codex");

        Assert.Contains("enabled, tool_timeout_sec, env" + Environment.NewLine, ran.Plan);
        Assert.Contains("still turned off in Codex", ran.Plan);
    }

    [Fact]
    public void ThePlanNamesTheCopyOfAReplacedEntry()
    {
        using var box = Box();
        WriteToml(box, @"C:\x\wrapper.exe", "");

        Assert.Contains("config.toml.houseCARL.bak", Setup(box, "--codex").Plan);
    }

    [Fact]
    public void AReRunThatChangesNothingDoesNotSayItWritesOrRegisters()
    {
        using var box = Box();
        Setup(box, "--both");

        Ran ran = Setup(box, "--both");

        Assert.DoesNotContain("This will replace", ran.Plan);
        Assert.DoesNotContain("This will write", ran.Plan);
        Assert.DoesNotContain("registering", ran.Plan);
    }

    [Fact]
    public void AFirstInstallOverAnEntryThatIsThereDoesNotSayItWrites()
    {
        using var box = Box();
        WriteToml(box, SetupProgram.CodexDestExe(box.Home, box.Home), "");

        Assert.DoesNotContain("This will write", Setup(box, "--codex").Plan);
    }

    [Fact]
    public void ARemovalPlanDoesNotSayAnEntryIsThere()
    {
        using var box = Box();
        Setup(box, "--both");
        File.Delete(ClaudeJson(box));
        SetupInstallerSandbox.WriteFile(Toml(box), "model = \"m\"\n");

        Ran ran = Setup(box, "--uninstall", "--both");

        foreach (string path in new[] { ClaudeJson(box), Toml(box) })
            Assert.StartsWith("if ", ConfigLine(ran.Plan, path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(Toml(box))!, "*.bak"));
    }

    [Fact]
    public void AReplacedEntryIsSaidWithItsCopy()
    {
        using var box = Box();
        WriteClaude(box, new JsonObject { ["command"] = "cmd", ["timeout"] = 5 });
        SetupInstallerSandbox.WriteFile(Toml(box), "[mcp_servers.housecarl]\nurl = 'http://127.0.0.1:1'\nenabled = false\n");

        Ran ran = Setup(box, "--both");

        foreach (string path in new[] { ClaudeJson(box), Toml(box) })
        {
            Assert.Contains("replaces", ConfigLine(ran.Plan, path));
            Assert.Contains("replaced", ConfigLine(ran.Summary, path));
        }
        Assert.Contains("is kept in .claude.json.houseCARL.bak", ran.Summary);
        Assert.Contains("is kept in config.toml.houseCARL.bak", ran.Summary);
        Assert.DoesNotContain("your settings", ran.Out);
        Assert.DoesNotContain("still turned off", ran.Out);
    }

    [Theory]
    [InlineData("\"env\":{\"A\":\"1\"},\"env\":{\"B\":\"2\"}")]
    [InlineData("\"args\":[],\"args\":[]")]
    public void AClaudeEntryThatHoldsAKeyTwiceIsSaidReplacedWithItsCopy(string twice)
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(ClaudeJson(box),
            "{\"mcpServers\":{\"housecarl\":{\"type\":\"stdio\",\"command\":\"C:/old/housecarl-mcp.exe\"," + twice + "}}}");

        Ran ran = Setup(box, "--claude");

        Assert.Equal(0, ran.ExitCode);
        Assert.Contains("replaces", ConfigLine(ran.Plan, ClaudeJson(box)));
        Assert.Contains("replaced", ConfigLine(ran.Summary, ClaudeJson(box)));
        foreach (string part in new[] { ran.Plan, ran.Summary })
        {
            Assert.Contains(".claude.json.houseCARL.bak", part);
            Assert.DoesNotContain("your settings", part);
        }
    }

    [Fact]
    public void ASubtableThatWasThereBeforeTheTableIsNamed()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box), "[mcp_servers.housecarl.tools.a]\nx = 1\n[mcp_servers.housecarl.tools.b]\nx = 1\n");

        Assert.Contains("kept your settings on it: tools" + Environment.NewLine, Setup(box, "--codex").Summary);
    }

    // An entry with no command, and one a subtable of stays: no false reason, and not the whole of it.
    [Theory]
    [InlineData("[mcp_servers.housecarl]\nenabled = false\n")]
    [InlineData("[mcp_servers.housecarl]\nurl = 'u'\n\n[mcp_servers.other]\ncommand = 'x'\n\n[mcp_servers.housecarl.env]\nA = '1'\n")]
    public void AReplacedEntryIsNotGivenAFalseReason(string toml)
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box), toml);

        Ran ran = Setup(box, "--codex");

        foreach (string said in new[] { ConfigLine(ran.Plan, Toml(box)), ConfigLine(ran.Summary, Toml(box)) })
        {
            Assert.Contains("replace", said);
            Assert.DoesNotContain("its command", said);
            Assert.DoesNotContain("whole", said);
        }
    }

    // r1 #1: the spelling Codex's own `codex mcp add` writes is houseCARL's entry, not one setup replaces.
    [Fact]
    public void CodexsOwnTripleQuotedEntryIsSaidRegisteredWithItsSettings()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box), "[mcp_servers.housecarl]\ncommand = '''" + OldExe + "'''\nenabled = false\n");

        Ran ran = Setup(box, "--codex");

        Assert.Equal("registers the server", ConfigLine(ran.Plan, Toml(box)));
        Assert.DoesNotContain("recognise", ran.Out);
        Assert.Contains("keeps your settings on it: enabled", ran.Plan);
        Assert.Contains("still turned off in Codex", ran.Summary);
    }

    [Fact]
    public void ASubtableLeftOutsideAReplacedTableIsNamed()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box), "[mcp_servers.housecarl]\nurl = 'u'\n\n[mcp_servers.housecarl.http_headers]\nA = '1'\n"
            + "\n[[mcp_servers.housecarl.env_vars]]\nname = 'A'\n\n[mcp_servers.other]\ncommand = 'x'\n\n[mcp_servers.housecarl.env]\nA = '1'\n");

        Assert.Contains("kept your settings on it: env_vars, env" + Environment.NewLine, Setup(box, "--codex").Summary);
    }

    [Fact]
    public void ANumberedCopyIsNamedInThePlanAndTheSummary()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box) + ".houseCARL.bak", "an older file");
        WriteToml(box, OldExe, "");

        Ran ran = Setup(box, "--codex");

        Assert.Contains("is kept in config.toml.houseCARL.2.bak", ran.Plan);
        Assert.Contains("is kept in config.toml.houseCARL.2.bak", ran.Summary);
    }

    [Fact]
    public void ARemovalSummaryNamesItsNumberedCopy()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box) + ".houseCARL.uninstall.bak", "an older file");
        SetupInstallerSandbox.WriteFile(ClaudeJson(box) + ".houseCARL.uninstall.bak", "an older file");
        WriteToml(box, OldExe, "");
        WriteClaude(box, new JsonObject { ["command"] = OldExe });

        Ran ran = Setup(box, "--uninstall", "--both");

        Assert.Contains("is kept in config.toml.houseCARL.uninstall.2.bak", ran.Summary);
        Assert.Contains("is kept in .claude.json.houseCARL.uninstall.2.bak", ran.Summary);
        Assert.DoesNotContain(".houseCARL.uninstall.bak", ran.Plan);
    }

    [Fact]
    public void BothWithOneBadFileNamesTheHostToInstallAlone()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box), "model = \n");

        Ran ran = Setup(box, "--both");

        Assert.Equal(1, ran.ExitCode);
        // The menu's "3" sets Both too, so the line names no --both (the menu cannot run with input redirected).
        Assert.Contains("To install houseCARL for Claude Code alone, run setup again and pick only Claude Code, or run it with --claude.", ran.Err);
        Assert.DoesNotContain("--both", ran.Err);
        Assert.False(File.Exists(ClaudeJson(box)));
    }

    // The Claude copy puts a broken config.toml where the Codex step then registers (CODEX_HOME inside the tree).
    [Fact]
    public void AStopAtTheWriteSaysTheFoldersWereReplaced()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Path.Combine(box.Src, "codex", "config.toml"), "model = \n");
        Environment.SetEnvironmentVariable("CODEX_HOME", Path.Combine(SetupProgram.ClaudeSkillsDest(box.Home), "codex"));

        Ran ran = Setup(box, "--both");

        Assert.Equal(1, ran.ExitCode);
        Assert.Contains("Setup wrote nothing to this file. The houseCARL folders above were already replaced", ran.Err);
        Assert.DoesNotContain("Nothing was changed.", ran.Err);
    }

    // The plan says the run stops at the file; no copy is taken, so none is promised, and no folder is copied.
    [Fact]
    public void AConfigThatDoesNotParseIsNamedInThePlanAndStopsTheRun()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(ClaudeJson(box), "{\"mcpServers\":{\"a\":{},}}");

        Ran ran = Setup(box, "--claude");

        Assert.Equal(1, ran.ExitCode);
        Assert.Contains("stops here", ConfigLine(ran.Out, ClaudeJson(box)));
        Assert.DoesNotContain("copy", ConfigLine(ran.Out, ClaudeJson(box)));
        Assert.Contains(".claude.json does not read as a JSON object", ran.Err);
        Assert.Contains("start Claude Code once", ran.Err);
        Assert.Empty(Directory.GetFiles(box.Home, "*.bak"));
        Assert.False(Directory.Exists(SetupProgram.ClaudeSkillsDest(box.Home)));
    }

    // #1436: the install plan and summary say each houseCARL folder is replaced and that the saved results stay; the
    // old line about skill folders a previous houseCARL installed is gone.
    [Fact]
    public void AnInstallSaysTheFoldersAreReplacedAndNamesTheSavedResults()
    {
        using var box = Box();

        Ran ran = Setup(box, "--both");

        Assert.Equal(0, ran.ExitCode);
        const string kept = "your saved settings (houseCARL.user.json and its copies) and the results folder beside the server";
        // Once per host: the Claude tree and the Codex server folder.
        Assert.Equal(2, ran.Plan.Split("replaces the whole folder; " + kept + " stay, if there").Length - 1);
        Assert.Equal(2, ran.Summary.Split("replaced the whole folder; " + kept + " stayed, if there").Length - 1);
        Assert.DoesNotContain("keeping the saved MO2 instance", ran.Out);
        Assert.Contains("replaces each houseCARL skill folder whole; no other folder", ran.Plan);
        Assert.Contains("replaced each houseCARL skill folder whole; no other folder", ran.Summary);
        Assert.Contains("Each houseCARL folder above is replaced with this package's copy", ran.Plan);
        Assert.DoesNotContain("Under the skills paths above", ran.Out);
    }

    // r2 #2, #37: the Codex skills line claims a removal only for a folder the record names, and says a folder that
    // will not delete stays in the record and is named, so a first install with no record, and an upgrade whose
    // dropped folder stayed, are not told a folder was removed.
    [Fact]
    public void TheCodexSkillsLineClaimsOnlyWhatThePruneDoes()
    {
        using var box = Box();

        Ran ran = Setup(box, "--codex");

        Assert.Equal(0, ran.ExitCode);
        Assert.DoesNotContain("removes the recorded", ran.Plan);
        Assert.DoesNotContain("removed the recorded", ran.Summary);
        Assert.Contains("deletes any folder the record below names that this version no longer ships; one that", ran.Plan);
        Assert.Contains("will not delete stays in the record and is named when the run ends", ran.Plan);
        Assert.Contains("deleted any folder the record named that this version no longer ships; one that", ran.Summary);
        Assert.Contains("would not delete stayed in the record and is named in the note above", ran.Summary);
    }

    // #1436: the removal plan names the saved results and the user's own files at both hosts, the summary says each
    // folder went, and the run says nothing about the record route or what was left.
    [Fact]
    public void ARemovalNamesTheSavedResults()
    {
        using var box = Box();
        Setup(box, "--both");

        Ran ran = Setup(box, "--uninstall", "--both");

        Assert.Equal(0, ran.ExitCode);
        Assert.Contains("the whole folder: the skills, the server, any saved settings and results, and your own files in it", ran.Plan);
        Assert.Contains("the whole folder: the server, any saved settings and results, and your own files in it", ran.Plan);
        Assert.Contains("Each houseCARL folder above goes whole, with everything in it,", ran.Plan);
        // The step lines say the folder went, not what it held: nothing here was ever saved.
        Assert.Equal("removed", ConfigLine(ran.Summary, SetupProgram.ClaudeSkillsDest(box.Home)));
        Assert.Equal("removed", ConfigLine(ran.Summary, SetupProgram.CodexServerDir(box.Home, box.Home)));
        Assert.DoesNotContain("saved", ran.Summary);
        Assert.DoesNotContain("began recording", ran.Out);
        Assert.DoesNotContain("still holds these", ran.Out);
    }

    // r2 #22: over a Claude tree that is a link, the removal plan says only the link goes, and the files it points at
    // are there afterwards.
    [Fact]
    public void ARemovalOverALinkedTreeSaysOnlyTheLinkGoes()
    {
        using var box = Box();
        string tree = SetupProgram.ClaudeSkillsDest(box.Home);
        string target = Path.Combine(box.Root, "elsewhere");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(Path.GetDirectoryName(tree)!);
        SetupInstallerSandbox.Junction(tree, target);
        Setup(box, "--claude");

        Ran ran = Setup(box, "--uninstall", "--claude");

        Assert.Equal(0, ran.ExitCode);
        Assert.Equal("the link only; the folder it points at, and everything in it, stays", ConfigLine(ran.Plan, tree));
        Assert.True(File.Exists(Path.Combine(target, "server", "housecarl-mcp.exe")));
    }

    // #1436: the three pages say the folders are houseCARL's and replaced, not that a file houseCARL did not install
    // stays.
    [Theory]
    [InlineData("README.md")]
    [InlineData("plugin/README.md")]
    [InlineData("packaging/START-HERE.txt")]
    public void ThePagesSayTheFoldersAreReplacedWhole(string page)
    {
        string text = File.ReadAllText(Path.Combine(HarnessPaths.RepoRoot, page)).ReplaceLineEndings(" ");
        while (text.Contains("  ")) text = text.Replace("  ", " ");

        Assert.Contains("replaces each houseCARL folder whole", text);
        Assert.Contains("your own files too", text);
        Assert.Contains(".tmp and .corrupt.bak", text.Replace("`", ""));
        Assert.Contains("~/.agents/skills/<name>/", text);
        Assert.DoesNotContain("did not install stays", text);
        Assert.DoesNotContain("overwrites only the files in the package", text);
        Assert.DoesNotContain("put in those folders yourself stays", text);
        Assert.DoesNotContain("recorded installing, the server, the rest of", text);
    }

    // Pins unchanged behaviour: a config another program holds open is the "fully quit" refusal, not a stop at the plan.
    [Fact]
    public void AHeldConfigIsReportedByTheRunNotThePlan()
    {
        using var box = Box();
        WriteToml(box, OldExe, "");

        Ran ran;
        using (new FileStream(Toml(box), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            ran = Setup(box, "--codex");

        Assert.Equal(1, ran.ExitCode);
        Assert.Contains("fully quit", ran.Err);
        Assert.Contains("registers", ConfigLine(ran.Out, Toml(box)));
        Assert.DoesNotContain("copy", ConfigLine(ran.Out, Toml(box)));
    }
}
