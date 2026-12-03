using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Parsing;
using Xunit;
using SetupProgram = HousecarlSetup.Program;
using SetupUninstall = HousecarlSetup.Uninstall;

namespace HousecarlMcpTests;

/// <summary>#1449: setup writes a host config only when the host would load it with one houseCARL entry that runs the
/// exe, says installed or removed only for what it read back, and otherwise stops with every file as it was.</summary>
[Collection(SetupInstallerCollection.Name)]
[Trait("tier", "unit")]
public sealed class SetupConfigReadBackTests
{
    const string Other = "[mcp_servers.other]\ncommand = \"x\"\n";

    static SetupInstallerSandbox Box()
    {
        var box = new SetupInstallerSandbox();
        box.WritePackage("skill-one");
        return box;
    }

    static string ClaudeJson(string home) => SetupProgram.ClaudeJson(home);
    static string Toml(string home) => SetupProgram.CodexConfigToml(home);
    static string CodexExe(string home) => SetupProgram.CodexDestExe(home, home);
    static string ClaudeExe(string home) => SetupProgram.ClaudeDestExe(home);

    static SetupProgram.InstallResult Install(SetupInstallerSandbox box, SetupProgram.Target target, string? home = null)
    {
        SetupProgram.InstallResult r = null!;
        SetupInstallerSandbox.Capture(() => r = SetupProgram.TryInstall(target, box.Src, home ?? box.Home, home ?? box.Home));
        return r;
    }

    static (SetupUninstall.Result Result, string Said) Uninstall(SetupInstallerSandbox box, SetupProgram.Target target, string? home = null)
    {
        SetupUninstall.Result r = null!;
        var savedErr = Console.Error;
        using var err = new StringWriter();
        Console.SetError(err);
        string said;
        try { said = SetupInstallerSandbox.Capture(() => r = SetupUninstall.TryUninstall(target, home ?? box.Home, home ?? box.Home)); }
        finally { Console.SetError(savedErr); }
        return (r, said + err);
    }

    /// <summary>config.toml as Codex reads it (TOML 1.1, a key defined twice refused), as a model.</summary>
    static TomlTable ReadToml(string path)
    {
        string text = File.ReadAllText(path);
        SyntaxParser.ParseStrict(text, null, true);
        return TomlSerializer.Deserialize<TomlTable>(text)!;
    }

    static TomlTable? CodexEntry(string path)
        => ReadToml(path).TryGetValue("mcp_servers", out object? s) && s is TomlTable servers
           && servers.TryGetValue("housecarl", out object? e) ? (TomlTable)e : null;

    /// <summary>~/.claude.json as Claude Code reads it, and the command of its houseCARL entry.</summary>
    static string? ClaudeCommand(string path)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { MaxDepth = 1000 });
        return doc.RootElement.GetProperty("mcpServers").GetProperty("housecarl").GetProperty("command").GetString();
    }

    /// <summary>Every file under a folder with a hash of its bytes, and every folder.</summary>
    static Dictionary<string, string> Snapshot(string dir)
        => Directory.Exists(dir)
            ? Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories)
                .ToDictionary(f => Path.GetRelativePath(dir, f),
                    f => File.Exists(f) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))) : "folder")
            : [];

    static void AssertSame(Dictionary<string, string> before, Dictionary<string, string> after)
        => Assert.Equal(before.OrderBy(p => p.Key, StringComparer.Ordinal), after.OrderBy(p => p.Key, StringComparer.Ordinal));

    // ---- the apostrophe -----------------------------------------------------

    public static TheoryData<string, string?> ApostropheStarts => new()
    {
        { "no file", null },
        { "another server", Other },
        { "Codex's own entry", "[mcp_servers.housecarl]\ncommand = '''<home>\\houseCARL\\server\\housecarl-mcp.exe'''\n\n" + Other },
        { "an older setup's entry", "[mcp_servers.housecarl]\ncommand = '<home>\\houseCARL\\server\\housecarl-mcp.exe'\n\n" + Other },
    };

    [Theory]
    [MemberData(nameof(ApostropheStarts))]
    public void AnApostropheHomeGetsACodexEntryThatLoads(string label, string? start)
    {
        using var box = Box();
        string home = Path.Combine(box.Root, "o'neil");
        if (start is not null) SetupInstallerSandbox.WriteFile(Toml(home), start.Replace("<home>", home));

        Assert.Equal(SetupProgram.InstallOutcome.Installed, Install(box, SetupProgram.Target.Codex, home).Outcome);

        Assert.True(CodexExe(home) == (string?)CodexEntry(Toml(home))!["command"], label);
        if (start?.Contains("other") == true)
            Assert.Equal("x", ((TomlTable)((TomlTable)ReadToml(Toml(home))["mcp_servers"])["other"])["command"]);
    }

    // r1 #1, #2: Codex's own entry is houseCARL's: only the command's value changes, and its settings stay. {0} is the
    // old path as it is, {1} with its backslashes escaped, {2} also with TOML 1.1's \xHH, which JSON does not have.
    [Theory]
    [InlineData("'''{0}'''")]
    [InlineData("\"\"\"{1}\"\"\"")]
    [InlineData("\"{2}\"")]
    public void CodexsOwnSpellingOfTheEntryKeepsItsSettings(string spelled)
    {
        using var box = Box();
        string home = Path.Combine(box.Root, "o'neil");
        string old = Path.Combine(home, "old", "housecarl-mcp.exe");
        string escaped = old.Replace(@"\", @"\\");
        string was = "command = " + string.Format(spelled, old, escaped, escaped.Replace("housecarl-mcp", @"\x68ousecarl-mcp")) + "\n";
        const string rest = "args = [\"--x\"]\nenabled = false\n\n[mcp_servers.housecarl.env]\nA = \"1\"\n";
        SetupInstallerSandbox.WriteFile(Toml(home), "[mcp_servers.housecarl]\n" + was + rest);

        SetupProgram.InstallResult r = Install(box, SetupProgram.Target.Codex, home);

        var reg = Assert.Single(r.Registrations);
        Assert.Equal(HousecarlSetup.HostConfig.Did.Registered, reg.Did);
        Assert.Equal(["args", "enabled", "env"], reg.Kept);
        Assert.True(reg.TurnedOff);
        Assert.Equal("[mcp_servers.housecarl]\ncommand = \"" + CodexExe(home).Replace(@"\", @"\\") + "\"\n" + rest,
            File.ReadAllText(Toml(home)));
        Assert.Equal(CodexExe(home), (string?)CodexEntry(Toml(home))!["command"]);
    }

    [Fact]
    public void AnApostropheIsWrittenInABasicString()
    {
        using var box = Box();
        string home = Path.Combine(box.Root, "o'neil");

        Install(box, SetupProgram.Target.Codex, home);

        Assert.EndsWith("command = \"" + CodexExe(home).Replace(@"\", @"\\") + "\"\n", File.ReadAllText(Toml(home)));
    }

    [Fact]
    public void UninstallOverAnOlderSetupsApostropheEntryLoadsAgain()
    {
        using var box = Box();
        string home = Path.Combine(box.Root, "o'neil");
        SetupInstallerSandbox.WriteFile(Toml(home), Other + "\n[mcp_servers.housecarl]\ncommand = '" + CodexExe(home) + "'\n");

        Uninstall(box, SetupProgram.Target.Codex, home);

        Assert.Equal(Other, File.ReadAllText(Toml(home)));
    }

    // ---- ~/.claude.json and its comma --------------------------------------

    [Theory]
    [InlineData("{}")]
    [InlineData("{\n}")]
    [InlineData("\uFEFF{}")]
    [InlineData("{\"a\":1}")]
    public void AClaudeJsonWithNoServersGetsAnEntryThatLoads(string start)
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(ClaudeJson(box.Home), start);

        Assert.Equal(SetupProgram.InstallOutcome.Installed, Install(box, SetupProgram.Target.Claude).Outcome);

        Assert.Equal(ClaudeExe(box.Home), ClaudeCommand(ClaudeJson(box.Home)));
    }

    // r1 #5: Claude Code reads a file nested past .NET's default depth of 64, so setup does too.
    [Fact]
    public void ADeeplyNestedClaudeJsonInstalls()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(ClaudeJson(box.Home), "{\"deep\": " + new string('[', 70) + new string(']', 70) + "}");

        Assert.Equal(SetupProgram.InstallOutcome.Installed, Install(box, SetupProgram.Target.Claude).Outcome);

        Assert.Equal(ClaudeExe(box.Home), ClaudeCommand(ClaudeJson(box.Home)));
    }

    [Fact]
    public void InstallUninstallInstallLeavesAClaudeJsonThatLoads()
    {
        using var box = Box();

        Install(box, SetupProgram.Target.Claude);
        Uninstall(box, SetupProgram.Target.Claude);
        Assert.Equal(SetupProgram.InstallOutcome.Installed, Install(box, SetupProgram.Target.Claude).Outcome);

        Assert.Equal(ClaudeExe(box.Home), ClaudeCommand(ClaudeJson(box.Home)));
    }

    // Claude Code reads the last of a key written twice.
    [Fact]
    public void TheLastRootMcpServersIsTheOneEdited()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(ClaudeJson(box.Home), "{\"mcpServers\":{\"a\":{\"command\":\"x\"}},\"mcpServers\":{\"b\":{\"command\":\"y\"}}}");

        Assert.Equal(SetupProgram.InstallOutcome.Installed, Install(box, SetupProgram.Target.Claude).Outcome);

        Assert.Equal(ClaudeExe(box.Home), ClaudeCommand(ClaudeJson(box.Home)));
        Assert.StartsWith("{\"mcpServers\":{\"a\":{\"command\":\"x\"}},\"mcpServers\":", File.ReadAllText(ClaudeJson(box.Home)));
    }

    // ---- a config the host would not load is not written ---------------------

    /// <summary>Starts a host would not load with houseCARL's entry as setup writes it: the host, the file, and a
    /// word the refusal says.</summary>
    public static TheoryData<string, SetupProgram.Target, string, string> WillNotLoad => new()
    {
        { "inline in [mcp_servers]", SetupProgram.Target.Codex, "[mcp_servers]\nhousecarl = { command = 'C:\\x\\housecarl-mcp.exe' }\n", "would not load in Codex" },
        { "dotted", SetupProgram.Target.Codex, "mcp_servers.housecarl.command = 'C:\\x\\housecarl-mcp.exe'\n", "would not load in Codex" },
        { "inline at the root with ours", SetupProgram.Target.Codex, "mcp_servers = { housecarl = { command = 'x' } }\n", "would not load in Codex" },
        { "inline at the root without ours", SetupProgram.Target.Codex, "mcp_servers = { other = { command = 'x' } }\n", "would not load in Codex" },
        { "TOML already unreadable", SetupProgram.Target.Codex, "model = \n" + Other, "does not read as TOML" },
        { "a byte that is not UTF-8", SetupProgram.Target.Codex, "#\u00E9\n", "does not read as TOML" },
        { "a trailing comma", SetupProgram.Target.Claude, "{\"numStartups\": 1,}", "start Claude Code once" },
        { "0 bytes", SetupProgram.Target.Claude, "", "start Claude Code once" },
        { "mcpServers not an object", SetupProgram.Target.Claude, "{\"mcpServers\": []}", "cannot edit" },
        { "a JSON array", SetupProgram.Target.Claude, "[{}]", "start Claude Code once" },
        { "a server written twice", SetupProgram.Target.Claude, "{\"mcpServers\":{\"housecarl\":{\"command\":\"a\"},\"housecarl\":{\"command\":\"b\"}}}", "cannot edit" },
    };

    // The reader's complaint names the place, never the file's text: a value can be a token.
    [Theory]
    [InlineData(SetupProgram.Target.Codex, "x = 'tok-secret'\nx = 'tok-secret'\n", "line 2, column 1: ")]
    [InlineData(SetupProgram.Target.Claude, "{\"tok-secret\": 1,}", "line 1, byte 18: ")]
    public void TheReaderSaysWhereButNoValue(SetupProgram.Target target, string start, string where)
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(target == SetupProgram.Target.Codex ? Toml(box.Home) : ClaudeJson(box.Home), start);

        string said = string.Join("\n", Install(box, target).Stopped.Single().Stopped!.Detail);

        Assert.Contains("The reader says: " + where, said);
        Assert.DoesNotContain("tok-secret", said);
    }

    // r1 #22: a file that loads and is stopped only by the text setup would write is not sent to fix a place in it.
    [Theory]
    [InlineData(SetupProgram.Target.Codex, "mcp_servers = { other = { command = \"x\" } }\n")]
    [InlineData(SetupProgram.Target.Claude, "{\"mcp\\u0053ervers\": {}}")]
    public void AStopMadeBySetupsTextSaysTheTextIsSetups(SetupProgram.Target target, string start)
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(target == SetupProgram.Target.Codex ? Toml(box.Home) : ClaudeJson(box.Home), start);

        var stop = Install(box, target).Stopped.Single().Stopped!;

        Assert.StartsWith("The reader says, of the file as setup would write it: ", stop.Detail[1]);
        Assert.DoesNotContain("fix the place", stop.Sentence);
    }

    [Theory]
    [MemberData(nameof(WillNotLoad))]
    public void AConfigTheHostWouldNotLoadStopsTheRunWithNothingChanged(
        string label, SetupProgram.Target target, string start, string said)
    {
        using var box = Box();
        string path = target == SetupProgram.Target.Codex ? Toml(box.Home) : ClaudeJson(box.Home);
        byte[] bytes = label == "a byte that is not UTF-8" ? [(byte)'#', 0xE9, (byte)'\n'] : Encoding.UTF8.GetBytes(start);
        SetupInstallerSandbox.WriteFile(path, bytes);
        var before = Snapshot(box.Home);

        SetupProgram.InstallResult r = Install(box, target);

        Assert.Equal(SetupProgram.InstallOutcome.ConfigWillNotLoad, r.Outcome);
        Assert.True(r.RefusedBeforeAnyCopy, label);
        Assert.Contains(said, Assert.Single(r.Stopped).Stopped!.Sentence);
        AssertSame(before, Snapshot(box.Home));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BothWithOneBadFileChangesNeitherAndNamesTheOtherHost(bool codexBad)
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box.Home), codexBad ? "mcp_servers = { other = { command = 'x' } }\n" : Other);
        SetupInstallerSandbox.WriteFile(ClaudeJson(box.Home), codexBad ? "{}" : "{\"a\":1,}");
        var before = Snapshot(box.Home);

        SetupProgram.InstallResult r = Install(box, SetupProgram.Target.Both);

        Assert.Equal(SetupProgram.InstallOutcome.ConfigWillNotLoad, r.Outcome);
        Assert.Equal(codexBad ? "Claude Code" : "Codex", r.AloneHost);
        AssertSame(before, Snapshot(box.Home));
    }

    [Fact]
    public void ADoubledTableIsRefusedNamingBothAndUninstallTakesBoth()
    {
        using var box = Box();
        string doubled = "[mcp_servers.housecarl]\ncommand = 'C:\\x\\housecarl-mcp.exe'\n\n" + Other
                       + "\n[mcp_servers.\"housecarl\"]\ncommand = 'C:\\x\\housecarl-mcp.exe'\n";
        SetupInstallerSandbox.WriteFile(Toml(box.Home), doubled);

        SetupProgram.InstallResult r = Install(box, SetupProgram.Target.Codex);

        Assert.Equal(SetupProgram.InstallOutcome.ConfigWillNotLoad, r.Outcome);
        Assert.Contains("at lines 1 and 7", string.Join("\n", r.Stopped[0].Stopped!.Detail));
        Assert.Equal(doubled, File.ReadAllText(Toml(box.Home)));

        Uninstall(box, SetupProgram.Target.Codex);

        Assert.Equal("\n" + Other, File.ReadAllText(Toml(box.Home)));
        Assert.Null(CodexEntry(Toml(box.Home)));
    }

    // The registration is worked out again at the write: here the Claude copy puts a broken config.toml where the
    // Codex step then registers.
    [Fact]
    public void AConfigChangedAfterTheCheckStopsAtTheWrite()
    {
        using var box = Box();
        string codexHome = Path.Combine(SetupProgram.ClaudeSkillsDest(box.Home), "codex");
        SetupInstallerSandbox.WriteFile(Path.Combine(box.Src, "codex", "config.toml"), "model = \n");
        Environment.SetEnvironmentVariable("CODEX_HOME", codexHome);

        SetupProgram.InstallResult r = Install(box, SetupProgram.Target.Both);

        Assert.Equal(SetupProgram.InstallOutcome.ConfigWillNotLoad, r.Outcome);
        Assert.False(r.RefusedBeforeAnyCopy);
        Assert.Equal("model = \n", File.ReadAllText(Path.Combine(codexHome, "config.toml")));
        // The Claude step before it was written.
        Assert.Equal(ClaudeExe(box.Home), ClaudeCommand(ClaudeJson(box.Home)));
    }

    // r1 #19: the Claude write is worked out again too. ~/.claude.json is a hard link to a file the Claude copy writes
    // over, so the copy breaks it between the check and the write.
    [Fact]
    public void AClaudeJsonChangedAfterTheCheckStopsAtTheWrite()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(ClaudeJson(box.Home), "{}");
        SetupInstallerSandbox.WriteFile(Path.Combine(box.Src, "claude.json"), "{\"a\":1,}");
        string linked = Path.Combine(SetupProgram.ClaudeSkillsDest(box.Home), "claude.json");
        Directory.CreateDirectory(Path.GetDirectoryName(linked)!);
        using (var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                   $"/c mklink /H \"{linked}\" \"{ClaudeJson(box.Home)}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
            mk!.WaitForExit();
        Assert.True(File.Exists(linked), "the hard link was not made");

        SetupProgram.InstallResult r = Install(box, SetupProgram.Target.Claude);

        Assert.Equal(SetupProgram.InstallOutcome.ConfigWillNotLoad, r.Outcome);
        Assert.False(r.RefusedBeforeAnyCopy);
        Assert.Equal("{\"a\":1,}", File.ReadAllText(ClaudeJson(box.Home)));
    }

    // r1 #21: in a file left open no setting is named, even when the open bracket is in the table setup replaces and
    // the file loads afterwards.
    [Fact]
    public void NoSettingIsNamedWhenTheOpenBracketWasInTheReplacedTable()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box.Home),
            "[mcp_servers.housecarl]\ncommand = [\n\n" + Other + "\n[mcp_servers.housecarl.c2VjcmV0dG9rZW4]\n");

        SetupProgram.InstallResult r = Install(box, SetupProgram.Target.Codex);

        Assert.Equal(SetupProgram.InstallOutcome.Installed, r.Outcome);
        Assert.Empty(Assert.Single(r.Registrations).Kept);
    }

    // r1 #17: a replaced table keeps the blank line between it and the next server.
    [Fact]
    public void AReplacedTableKeepsTheBlankLineAfterIt()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box.Home), "[mcp_servers.housecarl]\nurl = 'u'\n\n" + Other);

        Install(box, SetupProgram.Target.Codex);

        Assert.Equal("[mcp_servers.housecarl]\ncommand = '" + CodexExe(box.Home) + "'\n\n" + Other, File.ReadAllText(Toml(box.Home)));
    }

    // r1 #18: the mcpServers member setup adds before the file's first member is followed by a comma and that member.
    [Fact]
    public void AnAddedMcpServersIsFollowedByTheFirstMemberAsItWas()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(ClaudeJson(box.Home), "{\"a\":1}");

        Install(box, SetupProgram.Target.Claude);

        Assert.EndsWith("},\"a\":1}", File.ReadAllText(ClaudeJson(box.Home)));
    }

    [Fact]
    public void ATomlOnePointOneFileInstalls()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box.Home), "x = {\n  a = 1,\n  b = 2,\n}\ny = \"\\e\"\nz = 10:20\n");

        Assert.Equal(SetupProgram.InstallOutcome.Installed, Install(box, SetupProgram.Target.Codex).Outcome);

        Assert.Equal(CodexExe(box.Home), (string?)CodexEntry(Toml(box.Home))!["command"]);
    }

    // An older setup's apostrophe line: the file does not read before, and does after.
    [Fact]
    public void AnOlderSetupsBrokenLineIsReplacedAndLoads()
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box.Home), "[mcp_servers.housecarl]\ncommand = 'C:\\o'neil\\housecarl-mcp.exe'\n");

        Assert.Equal(SetupProgram.InstallOutcome.Installed, Install(box, SetupProgram.Target.Codex).Outcome);

        Assert.Equal(CodexExe(box.Home), (string?)CodexEntry(Toml(box.Home))!["command"]);
    }

    // ---- uninstall ------------------------------------------------------------

    public static TheoryData<string, string, string> TablesOfOurs => new()
    {
        { "env after another server",
          "[mcp_servers.housecarl]\ncommand = 'x'\n\n" + Other + "\n[mcp_servers.housecarl.env]\nA = '1'\n",
          "\n" + Other },
        { "env before the table",
          "[mcp_servers.housecarl.env]\nA = '1'\n\n" + Other + "\n[mcp_servers.housecarl]\ncommand = 'x'\n",
          "\n" + Other },
        { "an array of tables",
          "[mcp_servers.housecarl]\ncommand = 'x'\n\n" + Other + "\n[[mcp_servers.housecarl.env_vars]]\nname = 'A'\n",
          "\n" + Other },
    };

    [Theory]
    [MemberData(nameof(TablesOfOurs))]
    public void UninstallTakesEveryTableOfOurs(string label, string start, string left)
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(Toml(box.Home), start);

        Uninstall(box, SetupProgram.Target.Codex);

        Assert.True(left == File.ReadAllText(Toml(box.Home)), label);
        Assert.Null(CodexEntry(Toml(box.Home)));
    }

    [Fact]
    public void AnInlineEntryLeftIsSaidNotRemoved()
    {
        using var box = Box();
        const string start = "[mcp_servers]\nhousecarl = { command = 'x' }\n";
        SetupInstallerSandbox.WriteFile(Toml(box.Home), start);

        var (result, said) = Uninstall(box, SetupProgram.Target.Codex);

        Assert.Equal(start, File.ReadAllText(Toml(box.Home)));
        Assert.Contains("was not removed", result.Hosts.Single().Steps.Last().Did);
        Assert.Contains("still in this config file", said);
    }

    // A subtable added to a dotted entry: taking the table would leave the entry, so nothing is taken.
    [Fact]
    public void AnEntryThatWouldStillBeThereIsNotRemoved()
    {
        using var box = Box();
        const string start = "mcp_servers.housecarl.command = 'x'\n\n[mcp_servers.housecarl.env]\nA = '1'\n";
        SetupInstallerSandbox.WriteFile(Toml(box.Home), start);

        var (result, _) = Uninstall(box, SetupProgram.Target.Codex);

        Assert.Equal(start, File.ReadAllText(Toml(box.Home)));
        Assert.Contains("would still be in it", result.Hosts.Single().Steps.Last().Did);
    }

    [Fact]
    public void AClaudeMcpServersSetupCannotReadIsNotRemoved()
    {
        using var box = Box();
        const string start = "{\"mcpServers\":{\"housecarl\":{\"command\":\"x\"},}}";
        SetupInstallerSandbox.WriteFile(ClaudeJson(box.Home), start);

        var (result, said) = Uninstall(box, SetupProgram.Target.Claude);

        Assert.Equal(start, File.ReadAllText(ClaudeJson(box.Home)));
        Assert.Contains("cannot read its mcpServers", result.Hosts.Single().Steps.Last().Did);
        Assert.Contains("still in this config file", said);
    }

    // r1 #24: an mcpServers that is not an object holds no entry, so none is said to be left.
    [Theory]
    [InlineData("{\"mcpServers\": null}")]
    [InlineData("{\"mcpServers\": []}")]
    public void AClaudeMcpServersThatIsNotAnObjectHasNoEntry(string start)
    {
        using var box = Box();
        SetupInstallerSandbox.WriteFile(ClaudeJson(box.Home), start);

        var (result, said) = Uninstall(box, SetupProgram.Target.Claude);

        Assert.Equal(start, File.ReadAllText(ClaudeJson(box.Home)));
        Assert.Equal("no houseCARL entry was in it, so it was not written to", result.Hosts.Single().Steps.Last().Did);
        Assert.DoesNotContain("still in this config file", said);
    }

    // Two entries that both run the exe are not one entry: the run stops rather than say it is registered.
    [Fact]
    public void TwoClaudeEntriesThatRunTheExeStopTheRun()
    {
        using var box = Box();
        string exe = JsonSerializer.Serialize(ClaudeExe(box.Home));
        SetupInstallerSandbox.WriteFile(ClaudeJson(box.Home),
            "{\"mcpServers\":{\"housecarl\":{\"type\":\"stdio\",\"command\":" + exe + "},\"housecarl\":{\"type\":\"stdio\",\"command\":" + exe + "}}}");

        Assert.Equal(SetupProgram.InstallOutcome.ConfigWillNotLoad, Install(box, SetupProgram.Target.Claude).Outcome);
    }

    // An unreadable file still has the entry taken out, and the summary says it still does not read.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnUnreadableFileStillHasTheEntryTakenOut(bool json)
    {
        using var box = Box();
        string path = json ? ClaudeJson(box.Home) : Toml(box.Home);
        SetupInstallerSandbox.WriteFile(path, json
            ? "{\"mcpServers\":{\"housecarl\":{\"command\":\"x\"},\"o\":{}},\"a\":1,}"
            : "model = \n\n[mcp_servers.housecarl]\ncommand = 'x'\n");

        var (result, _) = Uninstall(box, json ? SetupProgram.Target.Claude : SetupProgram.Target.Codex);

        Assert.DoesNotContain("housecarl", File.ReadAllText(path));
        Assert.Contains("still does not load", result.Hosts.Single().Steps.Last().Did);
    }

    // ---- unchanged ------------------------------------------------------------

    // Pins unchanged behaviour: a path with no apostrophe is written as before.
    [Fact]
    public void APlainPathIsALiteralString()
    {
        using var box = Box();

        Install(box, SetupProgram.Target.Codex);

        Assert.EndsWith("command = '" + CodexExe(box.Home) + "'\n", File.ReadAllText(Toml(box.Home)));
    }
}
