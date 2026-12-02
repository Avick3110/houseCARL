namespace HousecarlSetup;

/// <summary>
/// What the run is about to do, printed before it does any of it. Every destination here comes from the same
/// path helpers on <see cref="Program"/> that <see cref="Program.TryInstall"/> copies to, so the plan cannot say
/// one path and the install write another.
/// </summary>
public static class Plan
{
    /// <summary>One destination the install touches, and what it puts there. An empty path says more about the
    /// line above.</summary>
    public sealed record Line(string Path, string What);

    /// <summary>One host's share of the plan.</summary>
    public sealed record HostPlan(Detect.HostState Host, IReadOnlyList<Line> Lines);

    /// <summary>The plan for a target, host by host, in install order. With <paramref name="done"/>, what each
    /// host-config line says is what the run did instead of what it is about to do.</summary>
    internal static List<HostPlan> For(
        Program.Target target, string home, string? homeOverride,
        Detect.HostState claude, Detect.HostState codex,
        IReadOnlyList<HostConfig.Registration>? done = null)
    {
        List<HostPlan> plans = new();
        string replaces = done is null ? "replaces" : "replaced";
        string keeping  = replaces + " the whole folder; your saved settings (houseCARL.user.json and its copies) and"
                        + " the results folder beside the server " + (done is null ? "stay" : "stayed") + ", if there";

        if (target is Program.Target.Claude or Program.Target.Both)
            plans.Add(new HostPlan(claude, new List<Line>
            {
                new(Program.ClaudeSkillsDest(home), "skills + server"),
                new("",                             keeping),
            }
            .Concat(ConfigLines(Program.ClaudeJson(home), done, () => Program.ClaudeRegistration(home))).ToList()));

        if (target is Program.Target.Codex or Program.Target.Both)
            plans.Add(new HostPlan(codex, new List<Line>
            {
                new(Program.CodexServerDir(home, homeOverride),    "server"),
                new("",                                            keeping),
                new(Program.CodexSkillsRoot(home),                 "skills"),
                new("",                                            replaces + " each houseCARL skill folder whole; no other folder"),
                new("", done is null
                    ? "deletes any folder the record below names that this version no longer ships; one that"
                    : "deleted any folder the record named that this version no longer ships; one that"),
                new("", done is null
                    ? "will not delete stays in the record and is named when the run ends"
                    : "would not delete stayed in the record and is named in the note above"),
                new(Program.CodexSkillRecord(home, homeOverride),  "records which skills were installed"),
            }
            .Concat(ConfigLines(Program.CodexConfigToml(home), done,
                () => Program.CodexRegistration(home, homeOverride))).ToList()));

        return plans;
    }

    /// <summary>The plan for a removal, host by host, in removal order. Same destinations as the install, said
    /// as what comes off them, so the two cannot name different paths.</summary>
    public static List<HostPlan> ForRemoval(
        Program.Target target, string home, string? homeOverride,
        Detect.HostState claude, Detect.HostState codex)
    {
        List<HostPlan> plans = new();

        if (target is Program.Target.Claude or Program.Target.Both)
            plans.Add(new HostPlan(claude, new List<Line>
            {
                new(Program.ClaudeSkillsDest(home), Goes(Program.ClaudeSkillsDest(home), Uninstall.ClaudeTreeHolds)),
                new(Program.ClaudeJson(home),       RemovesEntry),
            }));

        if (target is Program.Target.Codex or Program.Target.Both)
            plans.Add(new HostPlan(codex, new List<Line>
            {
                new(Program.CodexServerDir(home, homeOverride),   Goes(Program.CodexServerDir(home, homeOverride), Uninstall.CodexServerHolds)),
                new(Program.CodexSkillsRoot(home),                "only the skills the record below names"),
                new(Program.CodexSkillRecord(home, homeOverride), "the record itself"),
                new(Program.CodexConfigToml(home),                RemovesEntry),
            }));

        return plans;
    }

    /// <summary>What a removal takes at a houseCARL folder: a link goes as the link, a real folder whole.</summary>
    private static string Goes(string dir, string holds)
        => OwnedFolder.IsFolderLink(dir) ? Uninstall.LinkOnly : "the whole folder: " + holds;

    /// <summary>The lines for one host config: what happens to houseCARL's entry, the settings on it that stay
    /// (by name only: an env can hold a token), and the copy of the file, which the plan would otherwise not name.
    /// A config that cannot be read yet gets the plain line; the run itself reports what is wrong with it.</summary>
    private static List<Line> ConfigLines(
        string path, IReadOnlyList<HostConfig.Registration>? done, Func<HostConfig.Registration> planned)
    {
        bool wrote = done is not null;
        HostConfig.Registration r;
        if (done is not null) r = done.Single(d => d.Path == path);
        else
        {
            try { r = planned(); }
            catch (Exception) { return [new(path, "registers the server, or stops at this file if setup cannot read it or edit what is in it")]; }
        }
        if (r.Stopped is not null)
            return [new(path, "stops here: the host would not load this file with the server registered (why is said below)")];

        List<Line> lines = [new(path, (r.Did, wrote) switch
        {
            (HostConfig.Did.Unchanged, _)    => "the server is already registered, so this file is not written to",
            (HostConfig.Did.Replaced, false) => "replaces the houseCARL entry, because setup does not recognise it as running " + Program.ServerExeName,
            (HostConfig.Did.Replaced, true)  => "replaced the houseCARL entry, because setup did not recognise it as running " + Program.ServerExeName,
            (_, false)                       => "registers the server",
            (_, true)                        => "registered the server",
        })];
        if (r.Kept.Count > 0)
            lines.Add(new("", (wrote ? "kept" : "keeps") + " your settings on it: " + string.Join(", ", r.Kept)));
        if (r.Copy is not null)
            lines.Add(new("", "the file as it " + (wrote ? "was" : "is now") + " is kept in " + Path.GetFileName(r.Copy)));
        if (r.TurnedOff)
            lines.Add(new("", "houseCARL is still turned off in Codex"));
        return lines;
    }

    /// <summary>The removal plan's line for a host config. That plan reads no config.</summary>
    private const string RemovesEntry = "if the server entry is in it, removes it and keeps a copy of the file beside it";

    /// <summary>Print the plan: a heading per host saying install, upgrade or removal, then one line per
    /// destination.</summary>
    public static void Print(List<HostPlan> plans, string version, bool removing = false)
    {
        bool anyHostInstalled = plans.Any(p => p.Host.Installed);
        bool everyHostUpgrading = plans.Count > 0 && plans.All(p => p.Host.Installed);
        Ui.Heading(removing ? "This will remove:" : everyHostUpgrading ? "This will install over the present houseCARL:" : "This will install:");

        // One path column across every host, so the "what" side reads as a column rather than a ragged edge.
        int pathWidth = plans.SelectMany(p => p.Lines).Select(l => l.Path.Length).DefaultIfEmpty(0).Max();

        bool first = true;
        foreach (HostPlan plan in plans)
        {
            if (!first) Console.WriteLine();
            first = false;
            Ui.PlanHost(plan.Host.Name, removing ? RemovalAction(plan.Host) : HostAction(plan.Host, version));
            foreach (Line line in plan.Lines)
                Ui.PlanLine(line.Path, line.What, pathWidth);
        }

        // The run deletes as well as writes, and the paths above are the only place that shows. A host with
        // nothing installed has no recorded skills to remove, so that sentence is printed only when one of the
        // hosts above is already installed.
        List<string> body = new();
        if (removing)
        {
            body.Add("Each houseCARL folder above goes whole, with everything in it,");
            body.Add("your own files too; one that is a link goes as the link only.");
            body.Add("Nothing else in those two config files is touched, and the patches");
            body.Add("houseCARL wrote — which live in your MO2 mods folder — are left alone.");
        }
        else
        {
            body.Add("Each houseCARL folder above is replaced with this package's copy,");
            body.Add("so anything else in it is deleted, your own files too. Keep your");
            body.Add("own skills beside the houseCARL folder, not in it.");
            if (anyHostInstalled)
            {
                body.Add("Skill folders a previous houseCARL installed and this version no");
                body.Add("longer ships are deleted.");
            }
            body.Add("Your game, your mods and your MO2 profile are not read.");
        }
        Ui.Body(body.ToArray());
    }

    /// <summary>
    /// The block that closes a finished install: what went where, and then what the person does next. The paths
    /// are the plan's; each host-config line says what the run did there, because a config that already had the
    /// entry is not written to.
    /// </summary>
    internal static void PrintSummary(List<HostPlan> plans, string version)
    {
        List<string> hosts = plans.Select(p => p.Host.Name).ToList();

        Console.WriteLine();
        Ui.Rule();
        Ui.Done("houseCARL " + version + " is installed for " + string.Join(" and ", hosts) + ".");
        PrintBlock("Installed", plans.Select(p => (p.Host.Name, (IReadOnlyList<Line>)p.Lines)).ToList());

        Ui.Heading("Next");
        foreach (string host in hosts) Ui.Bullet(host + ": fully quit and reopen it.");
        FullyMeans();
        Ui.Bullet("On the first use of a houseCARL tool it asks you for your Mod Organizer 2");
        Console.WriteLine("        folder, the one holding ModOrganizer.ini.");
        if (plans.Count > 1)
            Ui.Bullet("Each host runs its own server copy, so that folder is set once per host.");
        Console.WriteLine();
    }

    /// <summary>
    /// The block that closes a finished removal. Unlike the install's, it is NOT the plan printed again: a
    /// removal's plan is what the run intends to take off, and a host with nothing installed, or a config with
    /// no entry of ours, is a line the run does not act on. Every line here is what one step actually did,
    /// carried back from <see cref="Uninstall.TryUninstall"/>, so the block cannot claim a removal that did not
    /// happen.
    /// </summary>
    public static void PrintRemovalSummary(IReadOnlyList<Uninstall.HostResult> hosts)
    {
        string names = string.Join(" and ", hosts.Select(h => h.Host));
        bool anything = hosts.Any(h => h.RemovedSomething);

        Console.WriteLine();
        Ui.Rule();
        Ui.Done(anything
            ? "houseCARL is removed from " + names + "."
            : "There was no houseCARL to remove from " + names + ", so nothing was changed.");

        PrintBlock(anything ? "Removed" : "Looked at", hosts
            .Select(h => (h.Host, (IReadOnlyList<Line>)h.Steps.Select(s => new Line(s.Path, s.Did)).ToList()))
            .ToList());

        if (anything)
        {
            Ui.Heading("Next");
            foreach (var h in hosts.Where(h => h.RemovedSomething)) Ui.Bullet(h.Host + ": fully quit and reopen it.");
            FullyMeans();
        }
        Console.WriteLine();
    }

    /// <summary>The path-and-what block both summaries print, one heading and one group per host.</summary>
    private static void PrintBlock(string heading, List<(string Host, IReadOnlyList<Line> Lines)> blocks)
    {
        Ui.Heading(heading);
        int pathWidth = blocks.SelectMany(b => b.Lines).Select(l => l.Path.Length).DefaultIfEmpty(0).Max();
        bool first = true;
        foreach (var block in blocks)
        {
            if (!first) Console.WriteLine();
            first = false;
            Ui.PlanHost(block.Host, "");
            foreach (Line line in block.Lines)
                Ui.PlanLine(line.Path, line.What, pathWidth);
        }
    }

    private static void FullyMeans()
    {
        Console.WriteLine("        \"Fully\" means every window, every terminal session, and any");
        Console.WriteLine("        background session.");
    }

    /// <summary>What this run is to this host on a removal: what is there to take, said before it is taken.</summary>
    internal static string RemovalAction(Detect.HostState host)
        => !host.Installed          ? "houseCARL is not installed for it"
         : host.InstalledVersion is null ? "remove the installed houseCARL"
         :                            "remove houseCARL " + host.InstalledVersion;

    /// <summary>
    /// What this run is to this host: a first install, or what it does to the version already there. The two
    /// versions are compared, not just tested for equality, so a package older than the install says
    /// "downgrade" rather than claiming the opposite of what it is about to do. A version either side cannot
    /// parse gets "replace", which is true whichever direction it turns out to be.
    /// </summary>
    internal static string HostAction(Detect.HostState host, string version)
    {
        if (!host.Installed) return "install " + version;

        string? installed = host.InstalledVersion;
        if (installed is null) return "replace the installed version with " + version;
        if (installed == version) return "reinstall " + version;

        if (Number(installed) is not { } had || Number(version) is not { } coming)
            return "replace " + installed + " with " + version;

        int cmp = had.CompareTo(coming);
        // Equal numbers with unequal strings is a pre-release either side (2.0.0-rc1 against 2.0.0), where the
        // direction is real but not in the numbers, so this says what it knows rather than "reinstall".
        return cmp < 0 ? "upgrade "   + installed + " to " + version
             : cmp > 0 ? "downgrade " + installed + " to " + version
             :           "replace "   + installed + " with " + version;
    }

    /// <summary>
    /// The numeric part of a version, or null when it does not parse. A pre-release or build suffix
    /// ("2.0.0-rc1", "2.0.0+abc") is cut off first, and the unspecified components are filled with zero so a
    /// manifest's "2.0.0" and an exe resource's "2.0.0.0" compare equal instead of one reading as newer.
    /// </summary>
    private static Version? Number(string text)
    {
        int cut = text.IndexOfAny(new[] { '-', '+' });
        string numeric = cut >= 0 ? text[..cut] : text;
        if (!Version.TryParse(numeric, out Version? v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    }
}
