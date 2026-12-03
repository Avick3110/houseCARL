using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace HousecarlSetup;

/// <summary>
/// houseCARL desktop setup - a no-CLI, no-GUI double-click installer.
///
/// houseCARL can be hosted by TWO agents; this utility installs for either or both, behind a
/// pick-a-number prompt (or a --claude / --codex / --both flag for an unattended run):
///
///   [1] Claude Code - replaces ~/.claude/skills/housecarl/ with the bundled plugin (the desktop app
///                     auto-loads its skills) and registers the MCP server in ~/.claude.json (the
///                     desktop spawns it per session).
///   [2] Codex       - replaces the server folder %LOCALAPPDATA%\houseCARL\server\ and each skill folder
///                     the package ships, FLAT in ~/.agents/skills/ (the location a fresh Codex install was
///                     confirmed to scan), and registers the server as [mcp_servers.housecarl] in
///                     ~/.codex/config.toml.
///   [3] Both        - both of the above.
///   [4] Uninstall   - removes houseCARL's folders whole and its config entries, for either host or both. Its own file,
///                     <see cref="Uninstall"/>, which says exactly what comes off per host.
///
/// The MO2 folder is intentionally NOT set here; houseCARL asks for it in chat on first use and stores
/// it in user.json beside whichever server copy is running.
///
/// Codex layout note: Codex scans ~/.agents/skills/ for skill FOLDERS, so the skills go there flat (not
/// nested inside a plugin folder), and the server - which is not a skill - lives in its own neutral dir.
/// For a Both install each host runs its own server copy (so MO2 is set once per host); unifying to a
/// single shared server is a deferred clean-up that would re-touch the proven Claude path.
/// </summary>
public static class Program
{
    private const string PluginFolderName = "housecarl"; // plugin dir shipped beside this exe
    private const string McpServerName    = "housecarl"; // server key under mcpServers / [mcp_servers.*]
    internal const string ServerExeName   = "housecarl-mcp.exe";

    public enum Target { Claude, Codex, Both }

    /// <summary>What a non-interactive <see cref="TryInstall"/> did.</summary>
    public enum InstallOutcome
    {
        /// <summary>Skills + server copied and the MCP server registered for the chosen host(s).</summary>
        Installed,
        /// <summary>A houseCARL server file at a destination is in use (a live Claude/Codex session is
        /// running it), so it could not be overwritten. Nothing usable was changed when the refusal was at
        /// pre-flight (<see cref="InstallResult.RefusedBeforeAnyCopy"/>).</summary>
        ServerInUse,
        /// <summary>A host would not load its config with houseCARL's entry as setup would write it
        /// (<see cref="InstallResult.Stopped"/>), so that config was not written. Nothing was changed when the
        /// refusal was before the copy (<see cref="InstallResult.RefusedBeforeAnyCopy"/>).</summary>
        ConfigWillNotLoad,
    }

    /// <summary>Result of a non-interactive install attempt — the probeable seam under the interactive prompt.</summary>
    /// <param name="Outcome">What happened.</param>
    /// <param name="Message">Caller-facing detail for a non-<see cref="InstallOutcome.Installed"/> outcome (else null).</param>
    public sealed record InstallResult(InstallOutcome Outcome, string? Message)
    {
        /// <summary>True only when a <see cref="InstallOutcome.ServerInUse"/> refusal happened at PRE-FLIGHT,
        /// before any file was copied (so nothing was changed). False for the mid-copy defense-in-depth catch.</summary>
        public bool RefusedBeforeAnyCopy { get; init; }

        /// <summary>What the run did to houseCARL's entry in each host config.</summary>
        internal IReadOnlyList<HostConfig.Registration> Registrations { get; init; } = [];

        /// <summary>For <see cref="InstallOutcome.ConfigWillNotLoad"/>: the registrations that stopped, and the
        /// host whose config would load, which can be installed alone, or null.</summary>
        internal IReadOnlyList<HostConfig.Registration> Stopped { get; init; } = [];
        internal string? AloneHost { get; init; }
    }

    /// <summary>A registration that stopped at the write, after the copy.</summary>
    private sealed class StoppedAtWrite(HostConfig.Registration r) : Exception
    {
        internal HostConfig.Registration Registration { get; } = r;
    }

    private static int Main(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine("houseCARL setup - installs houseCARL into Claude Code and/or Codex.");
            Console.WriteLine();
            Console.WriteLine("  Just run it (double-click) and pick which host(s) to install for.");
            Console.WriteLine("  Or pass a flag to skip the prompt:");
            Console.WriteLine("    --claude   install for Claude Code only");
            Console.WriteLine("    --codex    install for Codex only");
            Console.WriteLine("    --both     install for both");
            Console.WriteLine("    --yes      skip the confirm at the plan (it still asks which host,");
            Console.WriteLine("               so an unattended run needs a host flag as well)");
            Console.WriteLine("    --uninstall   remove houseCARL instead of installing it, from the host");
            Console.WriteLine("                  named by --claude/--codex/--both");
            Console.WriteLine();
            Console.WriteLine("  Setup asks two questions - which host, and the confirm at the plan - and it");
            Console.WriteLine("  never answers one for you. A run whose input is redirected has nobody to ask,");
            Console.WriteLine("  so it refuses and names the flag it needed: --claude/--codex/--both for the");
            Console.WriteLine("  host, --yes for the confirm.");
            return 0;
        }

        try
        {
            Ui.Banner(SetupVersion());

            // Locate the plugin shipped beside this program.
            string pkgDir      = AppContext.BaseDirectory;
            string pluginSrc   = Path.Combine(pkgDir, PluginFolderName);
            string srcManifest = Path.Combine(pluginSrc, ".claude-plugin", "plugin.json");
            string srcExe      = Path.Combine(pluginSrc, "server", ServerExeName);
            // The skills folder is checked with the manifest and the exe: a package always ships one, and a
            // package missing it is a broken unzip, not a version that dropped every skill.
            string srcSkills   = Path.Combine(pluginSrc, "skills");

            // HOUSECARL_SETUP_HOME overrides the home dir (testing / unusual setups).
            string? homeOverride = Environment.GetEnvironmentVariable("HOUSECARL_SETUP_HOME");
            string home = string.IsNullOrWhiteSpace(homeOverride)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : homeOverride;

            // ---- detection ---------------------------------------------------
            // Read the machine before writing to it: which hosts are here, what houseCARL each already has,
            // and where the .NET runtime came from. Reading only, so a run cancelled at the plan below leaves
            // everything as it found it.
            //
            // Setup and the server share one target framework and both are framework-dependent (#734), so
            // setup running at all proves the runtime the server needs, unless roll-forward (DOTNET_ROLL_FORWARD)
            // moves setup to a later major. What is left to say is a runtime only
            // this process can see (a DOTNET_ROOT the agent will not inherit).
            string? runtimeOwnRoot = OwnRootOnlyRuntime();
            Detect.HostState claude = Detect.Claude(home);
            Detect.HostState codex  = Detect.Codex(home, homeOverride);
            ReportDetected(claude, codex, runtimeOwnRoot);

            Answer chose = ResolveChoice(args, claude, codex, out Mode mode, out Target target);
            if (chose == Answer.NoOneToAsk) return Finish(1);
            if (chose == Answer.Quit)
            {
                Console.WriteLine("Cancelled - nothing was changed.");
                return Finish(0);
            }

            // The package is the install's, so it is checked after the choice: a removal reads nothing out of
            // it — what it takes off the machine is what the install put there — and refusing before the menu
            // would leave a broken or half-unzipped package with no way to reach [4] Uninstall.
            if (mode == Mode.Install
                && (!File.Exists(srcManifest) || !File.Exists(srcExe) || !Directory.Exists(srcSkills)))
            {
                ReportBrokenPackage(pluginSrc, srcManifest, srcExe, srcSkills);
                return Finish(1);
            }

            // ---- the plan, before anything is written ------------------------
            string version = Detect.PluginVersion(srcManifest) ?? SetupVersion();
            List<Plan.HostPlan> plans = mode == Mode.Install
                ? Plan.For(target, home, homeOverride, claude, codex)
                : Plan.ForRemoval(target, home, homeOverride, claude, codex);
            Plan.Print(plans, version, removing: mode == Mode.Uninstall);
            if (mode == Mode.Install && StopShownInThePlan(target, home, homeOverride) is { } shown)
            {
                Console.WriteLine();
                ReportConfigStops(shown);
                return Finish(1);
            }
            Answer confirmed = Confirm(args, mode);
            if (confirmed == Answer.NoOneToAsk) return Finish(1);
            if (confirmed == Answer.Quit)
            {
                Console.WriteLine(mode == Mode.Install
                    ? "Cancelled - nothing was installed."
                    : "Cancelled - nothing was removed.");
                return Finish(0);
            }

            Console.WriteLine();

            if (mode == Mode.Uninstall)
            {
                Uninstall.Result removal = Uninstall.TryUninstall(target, home, homeOverride);
                if (removal.What == Uninstall.Outcome.ServerInUse)
                {
                    ReportServerInUse(removal.Message, removal.RefusedBeforeAnyDelete
                        ? "A houseCARL server file is in use, so setup stopped before removing anything — fully "
                          + "quit Claude Code and Codex, then run this setup again."
                        : "A houseCARL file went into use partway through the removal, so setup stopped — fully "
                          + "quit Claude Code and Codex, then run this setup again to finish it.");
                    return Finish(1);
                }
                Plan.PrintRemovalSummary(removal.Hosts);
                return Finish(0);
            }

            InstallResult result = TryInstall(target, pluginSrc, home, homeOverride);
            if (result.Outcome == InstallOutcome.ServerInUse)
            {
                ReportServerInUse(result.Message, result.RefusedBeforeAnyCopy
                    ? "A houseCARL server file is in use, so setup stopped before changing anything — fully quit "
                      + "Claude Code and Codex, then run this setup again."
                    : "A houseCARL file went into use partway through the update, so setup stopped — fully quit "
                      + "Claude Code and Codex, then run this setup again to finish it.");
                return Finish(1);
            }
            if (result.Outcome == InstallOutcome.ConfigWillNotLoad)
            {
                ReportConfigStops(result);
                return Finish(1);
            }

            Plan.PrintSummary(Plan.For(target, home, homeOverride, claude, codex, result.Registrations), version);
            return Finish(0);
        }
        catch (Exception ex)
        {
            Ui.Problem(
                "houseCARL setup hit an error it does not have a fix for and stopped before finishing — the "
                + "line below is what the failure reported, and the steps above it are how far it got.",
                ex.Message);
            return Finish(1);
        }
    }

    /// <summary>The detection block: one row per thing setup looked for, printed before any choice is offered.</summary>
    private static void ReportDetected(
        Detect.HostState claude, Detect.HostState codex, string? runtimeOwnRoot)
    {
        Ui.Heading("Checking your machine");
        Ui.Row(".NET Runtime", [Ui.StatusWord.Good(Environment.Version.ToString())]);
        Ui.Row(claude.Name, HostStatus(claude));
        Ui.Row(codex.Name,  HostStatus(codex));

        // A framework only setup's own runtime could see is one the host may not see: the host is launched
        // from Explorer or the Start menu and does not inherit a DOTNET_ROOT set in this shell.
        if (runtimeOwnRoot is not null)
            Ui.Note("That runtime was found where setup is running from, not in the machine-wide install, so "
                  + "the server may not start if your agent is launched without it.",
                    runtimeOwnRoot);
    }

    /// <summary>A host row's status: the host being here, and what houseCARL is to it. A host that is not here
    /// is not a problem - either mode has the other host to work on - so it reads plain.</summary>
    private static Ui.StatusWord[] HostStatus(Detect.HostState host)
        => !host.Present    ? [Ui.StatusWord.Plain("not found")]
         : !host.Installed  ? [Ui.StatusWord.Good("found"), Ui.StatusWord.Plain("houseCARL not installed")]
         : host.InstalledVersion is null
                            ? [Ui.StatusWord.Good("found"), Ui.StatusWord.Good("houseCARL installed")]
         :                     [Ui.StatusWord.Good("found"), Ui.StatusWord.Good("houseCARL " + host.InstalledVersion + " installed")];

    /// <summary>What came back from a question setup had to ask a person.</summary>
    private enum Answer
    {
        /// <summary>They answered it: go on.</summary>
        Yes,
        /// <summary>They said no: stop, having changed nothing.</summary>
        Quit,
        /// <summary>There was nobody to ask (redirected input) and no flag that answered it in advance. The
        /// refusal has already been printed; the run stops.</summary>
        NoOneToAsk,
    }

    /// <summary>
    /// The plan's confirm. It stands on every attended run, including one started with a host flag, because the
    /// paths are the thing worth reading before they are written. <c>--yes</c> is the one way past it. A run
    /// whose input is redirected has nobody to press a key, so without that flag it is refused rather than read
    /// as a yes: the same rule as the host menu, which is the other question setup asks.
    /// </summary>
    private static Answer Confirm(string[] args, Mode mode)
    {
        if (args.Contains("--yes")) return Answer.Yes;
        string go = mode == Mode.Install ? "install" : "remove";
        while (true)
        {
            string? s = Console.IsInputRedirected
                ? null
                : Ui.Prompt("  Press Enter to " + go + ", or q to quit.  > ");
            if (s is null)
            {
                Ui.Problem(
                    "Setup cannot ask you to confirm the plan above, because its input is redirected and there "
                    + "is nobody to press a key — re-run with --yes to " + go + " without stopping at the plan.",
                    "Nothing was changed.");
                return Answer.NoOneToAsk;
            }
            string answer = s.Trim().ToLowerInvariant();
            if (answer.Length == 0) return Answer.Yes;
            if (answer is "q" or "quit") return Answer.Quit;
            Console.WriteLine("  Press Enter to " + go + ", or type q to quit.");
        }
    }

    /// <summary>Said when the package beside this exe cannot be installed from: either the plugin folder is not
    /// there at all, or it is there and missing a piece, which is a partial unzip and names the piece.</summary>
    private static void ReportBrokenPackage(string pluginSrc, string srcManifest, string srcExe, string srcSkills)
    {
        if (!Directory.Exists(pluginSrc))
        {
            Ui.Problem(
                "The houseCARL plugin folder is not next to this program, so there is nothing to "
                + "install — keep this program beside the unzipped 'housecarl' folder and run it again.",
                "Looked in:  " + pluginSrc);
            return;
        }

        // The folder is there, so this is an incomplete unzip: name the piece that is missing.
        string missingWhat = !File.Exists(srcManifest) ? "manifest"
                           : !File.Exists(srcExe)      ? "server"
                           :                             "skills folder";
        string missingPath = !File.Exists(srcManifest) ? srcManifest
                           : !File.Exists(srcExe)      ? srcExe
                           :                             srcSkills;
        Ui.Problem(
            "The houseCARL plugin folder beside this program is missing its " + missingWhat
            + ", so the download did not unzip completely — unzip it again and run this setup.",
            "Looked in:  " + pluginSrc,
            "Missing:    " + missingPath);
    }

    // ---- non-interactive install (the probeable seam under the prompt) -----

    /// <summary>
    /// Copy the plugin + register the MCP server for the chosen host(s), non-interactively. This is the seam
    /// <see cref="Main"/> drives after the prompt, and the one the CI guard drives directly.
    ///
    /// Re-running setup over a LIVE install would have <see cref="OwnedFolder.Replace"/> overwrite the running
    /// <c>housecarl-mcp.exe</c> (File.Copy overwrite:true), throw mid-copy, and leave a half-updated tree
    /// behind a generic "did not complete". So we PRE-FLIGHT the lock at EVERY destination this target
    /// touches, before copying anything, and refuse with actionable guidance. A clean first install (no destination exe yet) is never blocked. As defense in depth, a
    /// sharing violation that slips past the pre-flight (a held sibling DLL, or a session started between the
    /// check and the copy) is caught and surfaced with the same guidance instead of the generic failure.
    ///
    /// Every houseCARL folder is replaced whole (<see cref="OwnedFolder"/>) before the registration; a file it
    /// cannot delete, or a read-only one it cannot overwrite, is collected rather than thrown and named at the end.
    /// </summary>
    public static InstallResult TryInstall(Target target, string pluginSrc, string home, string? homeOverride)
    {
        List<string> destExes = new();
        if (target is Target.Claude or Target.Both) destExes.Add(ClaudeDestExe(home));
        if (target is Target.Codex  or Target.Both) destExes.Add(CodexDestExe(home, homeOverride));

        foreach (string destExe in destExes)
            if (ServerExeInUse(destExe))
                return new InstallResult(InstallOutcome.ServerInUse,
                        "In use, or locked / read-only:  " + destExe)
                    { RefusedBeforeAnyCopy = true };

        if (CheckConfigs(target, home, homeOverride) is { } refused) return refused;

        // Files the replace or the prune could not delete or overwrite. Cleanup never fails an otherwise good install, so
        // the failures are collected and said at the end instead of thrown.
        List<string> keptBack = new();
        List<HostConfig.Registration> registrations = new();

        try
        {
            if (target is Target.Claude or Target.Both)
                registrations.Add(InstallForClaude(pluginSrc, home, keptBack));
            if (target is Target.Codex or Target.Both)
                registrations.Add(InstallForCodex(pluginSrc, home, homeOverride, keptBack));
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            // The try wraps the copy AND the host-config registration, so the locked file may be the server
            // exe/DLL or a config file (e.g. ~/.codex/config.toml open in an editor) — name both honestly.
            return new InstallResult(InstallOutcome.ServerInUse,
                "The file was the server, or a config file setup writes.");
        }
        catch (StoppedAtWrite stop)
        {
            return new InstallResult(InstallOutcome.ConfigWillNotLoad, null) { Stopped = [stop.Registration] };
        }

        ReportKeptBack(keptBack);
        return new InstallResult(InstallOutcome.Installed, null) { Registrations = registrations };
    }

    /// <summary>Each config worked out and read back before anything is copied, so a host that would not load it stops
    /// the run with every file as it was; null when every one would load. The write works it out again: a host may
    /// have changed it since.</summary>
    private static InstallResult? CheckConfigs(Target target, string home, string? homeOverride)
    {
        List<(string Host, HostConfig.Registration R)> planned = new();
        try
        {
            if (target is Target.Claude or Target.Both) planned.Add(("Claude Code", ClaudeRegistration(home)));
            if (target is Target.Codex  or Target.Both) planned.Add(("Codex", CodexRegistration(home, homeOverride)));
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            return new InstallResult(InstallOutcome.ServerInUse, "The file was a config file setup writes.")
                { RefusedBeforeAnyCopy = true };
        }
        if (!planned.Any(p => p.R.Stopped is not null)) return null;
        return new InstallResult(InstallOutcome.ConfigWillNotLoad, null)
        {
            RefusedBeforeAnyCopy = true,
            Stopped = planned.Where(p => p.R.Stopped is not null).Select(p => p.R).ToList(),
            AloneHost = planned.Count > 1 ? planned.Where(p => p.R.Stopped is null).Select(p => p.Host).SingleOrDefault() : null,
        };
    }

    /// <summary>The stop the plan has already shown, so the run ends there without asking to install; null when the
    /// plan shows none. A config it cannot work out is left to the install, as before.</summary>
    private static InstallResult? StopShownInThePlan(Target target, string home, string? homeOverride)
    {
        try { return CheckConfigs(target, home, homeOverride) is { Outcome: InstallOutcome.ConfigWillNotLoad } r ? r : null; }
        catch (Exception) { return null; }
    }

    // ---- destination paths (one source of truth for pre-flight, plan and installer) ----

    /// <summary>Where the Claude install puts the plugin tree.</summary>
    internal static string ClaudeSkillsDest(string home)
        => Path.Combine(home, ".claude", "skills", PluginFolderName);

    /// <summary>The Claude config file the MCP server is registered in.</summary>
    internal static string ClaudeJson(string home)
        => Path.Combine(home, ".claude.json");

    /// <summary>The Claude install's server exe path. Single source of truth so pre-flight == installer.</summary>
    internal static string ClaudeDestExe(string home)
        => Path.Combine(ClaudeSkillsDest(home), "server", ServerExeName);

    /// <summary>The plugin manifest the Claude install copies, which carries the installed version.</summary>
    internal static string ClaudeDestManifest(string home)
        => Path.Combine(ClaudeSkillsDest(home), ".claude-plugin", "plugin.json");

    /// <summary>The shared, cross-agent skills root the Codex install copies skill folders into, flat.</summary>
    internal static string CodexSkillsRoot(string home)
        => Path.Combine(home, ".agents", "skills");

    /// <summary>Codex's own config dir, honouring CODEX_HOME if the user set it.</summary>
    internal static string CodexConfigHome(string home)
    {
        string? codexHomeEnv = Environment.GetEnvironmentVariable("CODEX_HOME");
        return string.IsNullOrWhiteSpace(codexHomeEnv) ? Path.Combine(home, ".codex") : codexHomeEnv;
    }

    /// <summary>The Codex config file the MCP server is registered in.</summary>
    internal static string CodexConfigToml(string home)
        => Path.Combine(CodexConfigHome(home), "config.toml");

    /// <summary>The Codex install's server dir. Under a test home (HOUSECARL_SETUP_HOME) it hangs off that
    /// home so tests never touch the real LOCALAPPDATA; otherwise it lives under %LOCALAPPDATA%.</summary>
    internal static string CodexServerDir(string home, string? homeOverride)
    {
        string dataBase = string.IsNullOrWhiteSpace(homeOverride)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : home;
        return Path.Combine(dataBase, "houseCARL", "server");
    }

    /// <summary>The Codex install's server exe path. Single source of truth so pre-flight == installer.</summary>
    internal static string CodexDestExe(string home, string? homeOverride)
        => Path.Combine(CodexServerDir(home, homeOverride), ServerExeName);

    /// <summary>Where the Codex install records the skill folders it put in the shared ~/.agents/skills, so a
    /// later upgrade can take back exactly those and nothing else. It sits in houseCARL's own data dir, beside
    /// the server dir, not in the shared skills dir. The plan names it, because it is a file the install
    /// writes outside the three roots the other lines cover.</summary>
    internal static string CodexSkillRecord(string home, string? homeOverride)
        => Path.Combine(Path.GetDirectoryName(CodexServerDir(home, homeOverride))!, "installed-skills.txt");

    /// <summary>What an install does to houseCARL's entry in ~/.claude.json: the plan says it, the install does it.</summary>
    internal static HostConfig.Registration ClaudeRegistration(string home)
        => HostConfig.ForClaude(ClaudeJson(home), McpServerName, ClaudeDestExe(home));

    /// <summary>The same for the table in ~/.codex/config.toml.</summary>
    internal static HostConfig.Registration CodexRegistration(string home, string? homeOverride)
        => HostConfig.ForCodex(CodexConfigToml(home), McpServerName, CodexDestExe(home, homeOverride));

    /// <summary>
    /// True if <paramref name="destExe"/> already exists AND can't be opened for writing — i.e. a live
    /// Claude/Codex session is running it (a running image denies write sharing). A missing file (a clean
    /// first install) returns false, so it's never falsely blocked. The handle is opened then immediately
    /// closed and never written, so a held server's exe stays byte-intact.
    ///
    /// CONSERVATIVE BY DESIGN: FileShare.None reports "in use" if ANYTHING else holds the file (an AV
    /// on-demand scan, the Search indexer, a backup tool with full sharing) — a possible false positive
    /// that self-resolves on retry. That is the SAFE direction: a false positive is an annoying "quit and
    /// re-run"; a false negative is the exact mid-copy corruption this exists to prevent. Do NOT "tighten"
    /// this (e.g. to FileShare.Read) into a false-negative.
    /// </summary>
    internal static bool ServerExeInUse(string destExe)
    {
        if (!File.Exists(destExe)) return false;
        try
        {
            using FileStream _ = new(destExe, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false; // got exclusive write access -> nothing holds it -> safe to overwrite
        }
        catch (IOException)                 { return true; } // in use by a running session
        catch (UnauthorizedAccessException) { return true; } // locked / read-only -> can't overwrite either
    }

    // ERROR_SHARING_VIOLATION (32) / ERROR_LOCK_VIOLATION (33): the file-in-use cases. We re-stamp ONLY these
    // as "server in use" so an unrelated IOException (disk full, path too long) still surfaces as the honest
    // generic failure rather than a misleading "quit Claude" message (Q3 — no silently wrong diagnosis).
    private const int HrSharingViolation = unchecked((int)0x80070020);
    private const int HrLockViolation    = unchecked((int)0x80070021);

    internal static bool IsSharingViolation(IOException ex)
        => ex.HResult == HrSharingViolation || ex.HResult == HrLockViolation;

    // ---- where the runtime came from ---------------------------------------

    /// <summary>
    /// The root this process's runtime came from, when that root is the only place the runtime shows: a
    /// DOTNET_ROOT or portable install with `dotnet` off PATH, which the host may not inherit. Null when
    /// `dotnet --list-runtimes` or the machine-wide shared-framework folder also has it.
    ///
    /// On Windows-on-ARM the arm64 `dotnet` host and the arm64 machine-wide folder describe frameworks the
    /// win-x64 server cannot use, so when the process and the OS disagree on architecture they get no say.
    /// </summary>
    private static string? OwnRootOnlyRuntime()
    {
        string machineWide = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared");
        string? ownRoot = OwnSharedFrameworkRoot();
        if (ownRoot is null
            || string.Equals(Path.TrimEndingDirectorySeparator(ownRoot),
                             Path.TrimEndingDirectorySeparator(machineWide),
                             StringComparison.OrdinalIgnoreCase))
            return null;

        bool ownRootOnly = RuntimeInformation.OSArchitecture != RuntimeInformation.ProcessArchitecture;
        bool elsewhere = !ownRootOnly && (DotnetListsRuntime() || HasRuntime(machineWide));
        return elsewhere ? null : ownRoot;
    }

    /// <summary>Whether `dotnet --list-runtimes` reports Microsoft.NETCore.App at this process's major.</summary>
    private static bool DotnetListsRuntime()
    {
        string prefix = "Microsoft.NETCore.App " + Environment.Version.Major + ".";
        try
        {
            ProcessStartInfo psi = new("dotnet", "--list-runtimes")
            {
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute        = false,
                CreateNoWindow         = true,
            };
            using Process? p = Process.Start(psi);
            if (p is null) return false;
            // Drain stderr asynchronously so a broken dotnet host writing errors can't fill the pipe and
            // deadlock the stdout read, and bound the whole interaction so a wedged host can't hang setup.
            p.ErrorDataReceived += (_, _) => { };
            p.BeginErrorReadLine();
            Task<string> stdoutTask = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(15000))
            {
                try { p.Kill(entireProcessTree: true); } catch { /* already exited */ }
            }
            return stdoutTask.Wait(2000)
                && stdoutTask.Result.Split('\n').Any(l => l.Trim().StartsWith(prefix, StringComparison.Ordinal));
        }
        catch { return false; /* dotnet not on PATH -- the folder scan still gets a say */ }
    }

    /// <summary>Whether one shared-framework root has Microsoft.NETCore.App at this process's major. A version
    /// folder must actually contain assemblies - an empty one left by an aborted install does not count.</summary>
    private static bool HasRuntime(string sharedDir)
    {
        string fxDir = Path.Combine(sharedDir, "Microsoft.NETCore.App");
        return Directory.Exists(fxDir)
            && Directory.GetDirectories(fxDir, Environment.Version.Major + ".*")
                .Any(d => Directory.EnumerateFiles(d, "*.dll").Any());
    }

    /// <summary>The shared-framework root this process is running out of, or null if the layout is not the
    /// expected one. GetRuntimeDirectory() is ...\shared\Microsoft.NETCore.App\&lt;version&gt;\, so its
    /// grandparent is that install's shared root.</summary>
    private static string? OwnSharedFrameworkRoot()
    {
        try
        {
            string? own = Path.GetDirectoryName(
                Path.GetDirectoryName(
                    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory())));
            return string.IsNullOrEmpty(own) ? null : own;
        }
        catch { return null; /* an unexpected layout just leaves the machine-wide scan to answer */ }
    }

    // ---- target selection (flag or interactive prompt) --------------------

    /// <summary>Whether this run puts houseCARL on the machine or takes it off.</summary>
    public enum Mode { Install, Uninstall }

    /// <summary>
    /// What this run does and to which host(s): the flags if any were passed, else the menu. A run whose input is
    /// redirected has nobody to pick, so it is refused naming the flags rather than defaulting to a host — the
    /// same rule the plan's confirm follows. <c>--uninstall</c> takes the same host flags, so an unattended
    /// removal is <c>--uninstall --both --yes</c>.
    /// </summary>
    private static Answer ResolveChoice(
        string[] args, Detect.HostState claude, Detect.HostState codex, out Mode mode, out Target target)
    {
        mode   = args.Contains("--uninstall") ? Mode.Uninstall : Mode.Install;
        target = Target.Claude;
        if (args.Contains("--both"))   { target = Target.Both;   return Answer.Yes; }
        if (args.Contains("--codex"))  { target = Target.Codex;  return Answer.Yes; }
        if (args.Contains("--claude")) { target = Target.Claude; return Answer.Yes; }

        string verb = mode == Mode.Install ? "install houseCARL for" : "remove houseCARL from";
        if (Console.IsInputRedirected)
        {
            Ui.Problem(
                "Setup cannot ask which agent to " + verb + ", because its input is redirected and "
                + "there is nobody to answer — re-run with --claude, --codex or --both to say which.",
                "Nothing was changed.");
            return Answer.NoOneToAsk;
        }

        if (mode == Mode.Install)
        {
            Ui.Heading("Install houseCARL for which agent?");
            Ui.MenuItem("1", claude.Name, HostStatus(claude));
            Ui.MenuItem("2", codex.Name,  HostStatus(codex));
            Ui.MenuItem("3", "Both");
            Ui.MenuItem("4", "Uninstall", Ui.StatusWord.Plain("remove houseCARL instead"));
            Console.WriteLine();
        }
        else
        {
            Ui.Heading("Remove houseCARL from which agent?");
            Ui.MenuItem("1", claude.Name, HostStatus(claude));
            Ui.MenuItem("2", codex.Name,  HostStatus(codex));
            Ui.MenuItem("3", "Both");
            Console.WriteLine();
        }

        // Exactly one host on this machine leaves nothing to choose between, so a bare Enter takes it.
        Target? onlyHost = claude.Present && !codex.Present  ? Target.Claude
                         : codex.Present  && !claude.Present ? Target.Codex
                         :                                     null;
        string keys     = mode == Mode.Install ? "1, 2, 3, or 4" : "1, 2, or 3";
        string question = onlyHost is null
            ? "  Enter " + keys + " (or q to quit): "
            : "  Enter " + keys + ", or press Enter for "
              + (onlyHost == Target.Claude ? claude.Name : codex.Name) + " (q to quit): ";

        while (true)
        {
            string? s = Ui.Prompt(question);
            if (s is null)
            {
                // The stream ended mid-question: nobody to ask, same as a redirected run.
                Ui.Problem(
                    "Setup cannot ask which agent to " + verb + ", because its input ended — re-run "
                    + "with --claude, --codex or --both to say which.",
                    "Nothing was changed.");
                return Answer.NoOneToAsk;
            }
            string answer = s.Trim().ToLowerInvariant();
            if (answer.Length == 0 && onlyHost is not null) { target = onlyHost.Value; return Answer.Yes; }
            switch (answer)
            {
                case "1": target = Target.Claude; return Answer.Yes;
                case "2": target = Target.Codex;  return Answer.Yes;
                case "3": target = Target.Both;   return Answer.Yes;
                // The menu's fourth key is the removal, and it asks the same host question over again, because
                // which host to remove from is a different answer from which host to install for.
                case "4" when mode == Mode.Install:
                    return ResolveChoice(args.Append("--uninstall").ToArray(), claude, codex, out mode, out target);
                case "q": case "quit": return Answer.Quit;
                default: Console.WriteLine("  Please type " + keys + ", or q."); break;
            }
        }
    }

    // ---- Claude Code install ----------------------------------------------

    private static HostConfig.Registration InstallForClaude(string pluginSrc, string home, List<string> keptBack)
    {
        string skillsDest = ClaudeSkillsDest(home);
        string claudeJson = ClaudeJson(home);

        // The tree is houseCARL's whole, so it becomes the package's copy plus the server's own files. A package
        // with no skills folder is a broken unzip, not a version that dropped every skill, so the installed
        // skills folder is kept rather than emptied.
        List<string> keep = OwnedFolder.ServerOwnFiles.Select(f => "server/" + f).ToList();
        if (ShippedSkillNames(pluginSrc) is null)
        {
            ReportNoSkillsShipped("Claude Code");
            keep.Add("skills");
        }
        Ui.Step("Claude Code", "replacing the folder with skills + server", skillsDest);
        OwnedFolder.Replace(pluginSrc, skillsDest, keep, keptBack);

        Ui.Step("Claude Code", "making sure the MCP server is registered", claudeJson);
        HostConfig.Registration registered = Register(ClaudeRegistration(home));
        Console.WriteLine();
        return registered;
    }

    /// <summary>Write a registration, or stop the run at it when the host would not load the file.</summary>
    private static HostConfig.Registration Register(HostConfig.Registration r)
        => r.Stopped is null ? HostConfig.Apply(r) : throw new StoppedAtWrite(r);

    // ---- Codex install -----------------------------------------------------

    private static HostConfig.Registration InstallForCodex(
        string pluginSrc, string home, string? homeOverride, List<string> keptBack)
    {
        // Server + corpus go to a neutral per-user dir, NOT the skills dir: Codex scans ~/.agents/skills
        // for skill FOLDERS, and the server is not a skill. Under a test home (HOUSECARL_SETUP_HOME) the
        // data dir hangs off that home so tests never touch the real LOCALAPPDATA.
        string serverDest = CodexServerDir(home, homeOverride);

        // Skills go FLAT under ~/.agents/skills/ (the cross-agent, user-scope skills dir).
        string skillsRoot = CodexSkillsRoot(home);

        // ~/.codex/config.toml, honoring CODEX_HOME if the user set it.
        string configToml = CodexConfigToml(home);

        Ui.Step("Codex", "replacing the server folder", serverDest);
        OwnedFolder.Replace(Path.Combine(pluginSrc, "server"), serverDest, OwnedFolder.ServerOwnFiles, keptBack);

        // Each skill folder the package ships is houseCARL's whole; every other folder in the shared root is not
        // looked at.
        Ui.Step("Codex", "replacing houseCARL's skill folders", skillsRoot);
        List<string>? shippedSkills = ShippedSkillNames(pluginSrc);
        foreach (string name in shippedSkills ?? [])
            OwnedFolder.Replace(Path.Combine(pluginSrc, "skills", name), Path.Combine(skillsRoot, name), [], keptBack);

        // Drop the folders a previous version put here and this package no longer ships. ~/.agents/skills is
        // shared with every other agent's skills, so this prunes ONLY the folder names houseCARL recorded
        // installing — never a directory diff of a dir we do not own. A package with no skills folder ships no
        // list to reconcile against, so the prune and the record write are both refused.
        if (shippedSkills is null)
        {
            ReportNoSkillsShipped("Codex");
        }
        else
        {
            // The record names the skills this package ships plus any old folder the prune could not take back,
            // so the next upgrade retries that folder and an uninstall takes back exactly those names.
            string recordPath = CodexSkillRecord(home, homeOverride);
            List<string> staleSkills = ReadSkillRecord(recordPath)
                .Where(n => !shippedSkills.Contains(n, StringComparer.OrdinalIgnoreCase))
                .ToList();
            var prune = RemoveSkillDirs(skillsRoot, staleSkills, keptBack);
            ReportRemoved("Codex", skillsRoot, prune.Removed);

            Directory.CreateDirectory(Path.GetDirectoryName(recordPath)!);
            File.WriteAllLines(recordPath, shippedSkills.Concat(prune.Failed));
        }

        Ui.Step("Codex", "making sure the MCP server is registered", configToml);
        HostConfig.Registration registered = Register(CodexRegistration(home, homeOverride));
        Console.WriteLine();
        return registered;
    }

    /// <summary>The refusal for a config the host would not load: each file's sentence and what its reader said, then
    /// what was changed, and the host that can be installed alone.</summary>
    private static void ReportConfigStops(InstallResult result)
    {
        foreach (HostConfig.Registration r in result.Stopped)
        {
            List<string> detail = [.. r.Stopped!.Detail];
            detail.Add(result.RefusedBeforeAnyCopy
                ? "Nothing was changed."
                : "Setup wrote nothing to this file. The houseCARL folders above were already replaced; run setup "
                  + "again once the file is fixed.");
            if (result.AloneHost is not null)
                detail.Add("To install houseCARL for " + result.AloneHost + " alone, run setup again and pick only "
                           + result.AloneHost + ", or pass " + (result.AloneHost == "Claude Code" ? "--claude" : "--codex")
                           + " instead of --both.");
            Ui.Problem(r.Stopped.Sentence, detail.ToArray());
        }
    }

    /// <summary>The held-file refusal, shared by the install and the removal: the caller's sentence, the path the
    /// seam named, and what "fully" means.</summary>
    private static void ReportServerInUse(string? detailFromSeam, string sentence)
    {
        List<string> detail = new();
        if (detailFromSeam is not null) detail.Add(detailFromSeam);
        detail.Add("");
        detail.Add("\"Fully\" means every desktop window, every terminal session, and any");
        detail.Add("background session.");
        Ui.Problem(sentence, detail.ToArray());
    }

    /// <summary>This exe's own stamped version, with any "+sha" metadata trimmed. build-plugin.ps1 passes
    /// -p:Version from plugin.json at publish, so the banner and the shipped server report the same number;
    /// an unstamped dev build says 0.0.0-dev rather than the 1.0.0 the SDK defaults to.</summary>
    private static string SetupVersion()
    {
        string? info = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(info)) return "0.0.0-dev";
        int plus = info.IndexOf('+');
        return plus > 0 ? info[..plus] : info;
    }

    private static int Finish(int exitCode)
    {
        Console.WriteLine();
        Console.Write("Press any key to close...");
        try { Console.ReadKey(intercept: true); } catch { /* no interactive console (redirected) */ }
        Console.WriteLine();
        return exitCode;
    }

    // ---- stale skill folders ----------------------------------------------

    /// <summary>The skill folder names this package ships, or null when the package has no skills folder at
    /// all. Null is not an empty list: a package that ships no skills folder is a broken package (a partial
    /// unzip, a quarantined folder), not a version that dropped every skill, and a prune that read it as the
    /// latter would delete the user's whole installed skill set.</summary>
    private static List<string>? ShippedSkillNames(string pluginSrc)
    {
        string skillsSrc = Path.Combine(pluginSrc, "skills");
        return Directory.Exists(skillsSrc)
            ? Directory.GetDirectories(skillsSrc).Select(d => Path.GetFileName(d)!).ToList()
            : null;
    }

    /// <summary>The skill folder names a previous Codex install recorded. Anything that is not a bare folder
    /// name is dropped, so a hand-edited record can never point the delete below at another path.</summary>
    internal static List<string> ReadSkillRecord(string recordPath)
    {
        if (!File.Exists(recordPath)) return new List<string>();
        return File.ReadAllLines(recordPath)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && l != "." && l != ".." && l == Path.GetFileName(l))
            .ToList();
    }

    /// <summary>Delete the named skill folders under <paramref name="skillsRoot"/>; returns the ones that went
    /// and the ones that would not. A file that will not delete (read-only, a held handle) is added to
    /// <paramref name="keptBack"/> for the report at the end, and the run goes on to the next folder and the MCP
    /// registration: cleanup cannot fail an install that otherwise worked.</summary>
    internal static (List<string> Removed, List<string> Failed) RemoveSkillDirs(
        string skillsRoot, IEnumerable<string> names, List<string> keptBack)
    {
        List<string> removed = new();
        List<string> failed  = new();
        foreach (string name in names)
        {
            string dir = Path.Combine(skillsRoot, name);
            if (!Directory.Exists(dir)) continue;
            (OwnedFolder.Remove(dir, keptBack) ? removed : failed).Add(name);
        }
        return (removed, failed);
    }

    private static void ReportRemoved(string host, string skillsRoot, List<string> removed)
    {
        if (removed.Count == 0) return;
        Ui.Step(host, "removed skills this version no longer ships", skillsRoot);
        foreach (string name in removed)
            Ui.Bullet(name);
    }

    /// <summary>Said when the package has no skills folder: the prune is refused, and the reason is stated
    /// rather than left as a silently skipped step.</summary>
    private static void ReportNoSkillsShipped(string host)
    {
        Ui.Note(
            "This package has no skills folder, so setup removed no installed " + host + " skill.",
            "A package always ships skills, so unzip the download again if this is not",
            "what you expect.");
    }

    /// <summary>Said at the end of an otherwise finished install: what the replace or the prune could not delete
    /// or overwrite.</summary>
    private static void ReportKeptBack(List<string> keptBack)
    {
        if (keptBack.Count == 0) return;
        Ui.Note(
            "houseCARL is installed, but these could not be deleted or replaced — delete them by hand, then run "
            + "setup again:",
            keptBack.Select(path => "- " + path).ToArray());
    }
}
