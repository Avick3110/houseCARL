using HousecarlCore;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>The next-step arms a service call cannot reach on its own: modlist.txt unread against a loose winner, and
/// the rider renders, whose tools need the Papyrus compiler or BSArch; plus how an output folder reads its standing.</summary>
[Trait("tier", "unit")]
public sealed class DestinationStandingArmTests
{
    static PlaceResult Row(string winner, ModFolderState state, StepNeed sort, bool losesOnEnable = false, bool overwrite = false)
        => new PlaceResult("meshes/hc/a.nif", true, 42, "src (loose)", winner, null)
            { FolderState = state, SortNeed = sort, WinnerLosesOnEnable = losesOnEnable, WinnerIsOverwrite = overwrite };

    static PlaceOutcome Outcome(params PlaceResult[] rows)
        => new(rows, @"C:\mods\houseCARL - Fix", Array.Empty<string>(), null, null);

    // With modlist.txt unread a loose winner cannot exist (no enabled mod), so these arms take a built result.
    [Fact]
    public void NifSetWithAnUnreadStandingAgainstALooseWinnerSaysBothStepsConditionally()
    {
        var d = NifSetResult.OkNewFolder("m.nif", new NifProvider("FaceMod", "loose"), Array.Empty<NifProvider>(), false, true,
                    new NifSetReport(Array.Empty<NifOpResult>(), Array.Empty<int>(), false, 0, Array.Empty<string>()),
                    @"C:\mods\houseCARL - Patch", false, "\"FaceMod\" (loose)", Array.Empty<string>(), "Default")
                with { FolderState = ModFolderState.Unknown, SortNeed = StepNeed.Maybe };
        Assert.Contains("enable this folder in MO2 if it is not enabled already, and sort it ABOVE \"FaceMod\" (loose) if it sits below it",
                        NifSetWire.Render(d));
    }

    [Fact]
    public void PlaceWithAnUnreadStandingAgainstALooseWinnerSaysBothStepsConditionally()
    {
        var o = Outcome(Row("Other (loose)", ModFolderState.Unknown, StepNeed.Maybe));
        var next = PlaceWire.EnableAndSort(o, o.ModFolder, 1);
        Assert.Contains("in MO2 if it is not enabled already and SORT it", next);
        Assert.Contains("where it sits below them", next);
        Assert.Contains("sort 'houseCARL - Fix' ABOVE it if it sits below it", PlaceWire.WinnerLine(o.Results[0], "houseCARL - Fix", false));
    }

    [Fact]
    public void PlaceIntoAnEnabledFolderOverADataWinnerIsNotToldToEnable()
    {
        var o = Outcome(Row("Data (loose)", ModFolderState.Enabled, StepNeed.No, losesOnEnable: true));
        Assert.Contains("nothing to enable or sort", PlaceWire.EnableAndSort(o, o.ModFolder, 1));
        Assert.Contains("is enabled, so the placed copy wins once MO2 picks up the new file", PlaceWire.WinnerLine(o.Results[0], "houseCARL - Fix", false));
    }

    [Fact]
    public void PlaceIntoAnEnabledFolderAboveALooseWinnerBesideAnOverwriteWinnerOnlyNamesTheOverwriteCopy()
    {
        var o = Outcome(Row("Other (loose)", ModFolderState.Enabled, StepNeed.No),
                        Row("overwrite (loose)", ModFolderState.Enabled, StepNeed.No, overwrite: true));
        var next = PlaceWire.EnableAndSort(o, o.ModFolder, 2);
        Assert.Contains("is enabled already, and it already sits ABOVE the loose current winner(s)", next);
        Assert.Contains("move or delete the overwrite copy", next);
        Assert.DoesNotContain("once enabled", next);
    }

    [Fact]
    public void PlaceIntoAFolderAboveOneLooseWinnerAndBelowAnotherAsksToSortOnlyAboveTheRowThatSaysSo()
    {
        var o = Outcome(Row("Lower (loose)", ModFolderState.Enabled, StepNeed.No),
                        Row("Higher (loose)", ModFolderState.Enabled, StepNeed.Yes));
        var next = PlaceWire.EnableAndSort(o, o.ModFolder, 2);
        Assert.Contains("SORT it (left pane) ABOVE each current winner listed above whose row says to sort it", next);
        Assert.DoesNotContain("the current winner(s) listed above", next);
        Assert.DoesNotContain("sort", PlaceWire.WinnerLine(o.Results[0], "houseCARL - Fix", false));
    }

    [Fact]
    public void ACompileIntoAnEnabledFolderIsNotToldToEnableIt()
    {
        var text = CompileTools.Render(CompileRenderFixtures.Ok, CompileRenderFixtures.Plan(), false, ModFolderState.Enabled);
        Assert.DoesNotContain("enable it in MO2", text);
        Assert.Contains("enabled in MO2 already", text);
    }

    [Fact]
    public void ACompileIntoAFolderOfUnreadStandingIsToldToEnableItConditionally()
    {
        var text = CompileTools.Render(CompileRenderFixtures.Ok, CompileRenderFixtures.Plan(), false, ModFolderState.Unknown);
        Assert.Contains("enable it in MO2 if it is not enabled already", text);
    }

    [Fact]
    public void ARepackIntoAnEnabledFolderIsNotCalledNewNorToldToEnableIt()
    {
        var r = new BsaPackResult(true, 3, 3, Array.Empty<string>(), "", null, null);
        var text = BsaTools.PackReport(r, "Test.bsa", @"C:\mods\Test.bsa", "-sse", compress: false, freshFolder: false, ModFolderState.Enabled);
        Assert.DoesNotContain("a new houseCARL mod folder", text);
        Assert.DoesNotContain("enable it in MO2", text);
    }

    [Theory]
    [InlineData(ModFolderState.Disabled, "enable it in MO2 to use the archive")]
    [InlineData(ModFolderState.Unlisted, "enable it in MO2 to use the archive")]
    [InlineData(ModFolderState.Unknown, "enable it in MO2 if it is not enabled already, to use the archive")]
    public void ARepackIntoAFolderNotKnownEnabledIsCalledExistingAndToldToEnableIt(ModFolderState state, string step)
    {
        var r = new BsaPackResult(true, 3, 3, Array.Empty<string>(), "", null, null);
        var text = BsaTools.PackReport(r, "Test.bsa", @"C:\mods\Test.bsa", "-sse", compress: false, freshFolder: false, state);
        Assert.Contains("(an existing houseCARL mod folder — " + step + ".)", text);
    }

    // An enabled folder alone does not load an archive; a plugin of its name does, and so does the game INI's archive list, so the answer claims no exclusivity.
    [Fact]
    public void ARepackIntoAnEnabledFolderSaysAPluginOfItsNameLoadsTheArchive()
    {
        var r = new BsaPackResult(true, 3, 3, Array.Empty<string>(), "", null, null);
        var text = BsaTools.PackReport(r, "Test.bsa", @"C:\mods\Test.bsa", "-sse", compress: false, freshFolder: false, ModFolderState.Enabled);
        Assert.Contains("loads the archive if an active plugin is named 'Test' (.esp, .esm or .esl).)", text);
        Assert.DoesNotContain("the game reads the archive", text);
        Assert.DoesNotContain("only", text);
    }

    // ArchiveDiscovery binds "X - Textures.bsa" to plugin X as well as to a plugin of its own full stem.
    [Fact]
    public void ARepackOfATexturesArchiveNamesBothPluginsThatLoadIt()
    {
        var r = new BsaPackResult(true, 3, 3, Array.Empty<string>(), "", null, null);
        var text = BsaTools.PackReport(r, "Foo - Textures.bsa", @"C:\mods\Foo - Textures.bsa", "-sse", compress: false, freshFolder: false, ModFolderState.Enabled);
        Assert.Contains("loads the archive if an active plugin is named 'Foo' or 'Foo - Textures' (.esp, .esm or .esl).)", text);
        Assert.DoesNotContain("only", text);
    }
}

/// <summary>An output folder's standing is read from modlist.txt when it resolves: a fresh one is unlisted, an into=
/// one is looked up by its own name.</summary>
[Trait("tier", "integration")]
public sealed class OutputFolderStandingTests : IDisposable
{
    readonly SeqWriteWorld W = new();
    public void Dispose() => W.Dispose();

    void Modlist(string body) => File.WriteAllText(Path.Combine(W.Root, "instance", "profiles", "Default", "modlist.txt"), "# header\r\n" + body);

    [Fact]
    public void AnIntoFolderTakesItsTickFromModlist()
    {
        Modlist("+houseCARL - HcSeqSvc\r\n");
        Assert.Equal(ModFolderState.Enabled, W.Svc.ResolveCompiledScriptFolder(null, "houseCARL - HcSeqSvc").Standing.State);
        Modlist("-houseCARL - HcSeqSvc\r\n");
        Assert.Equal(ModFolderState.Disabled, W.Svc.ResolveCompiledScriptFolder(null, "houseCARL - HcSeqSvc").Standing.State);
        Modlist("");
        Assert.Equal(ModFolderState.Unlisted, W.Svc.ResolveCompiledScriptFolder(null, "houseCARL - HcSeqSvc").Standing.State);
    }

    [Fact]
    public void AFreshFolderIsUnlisted()
        => Assert.Equal(ModFolderState.Unlisted, W.Svc.ResolveCompiledScriptFolder("HcNewScripts", null).Standing.State);

    [Fact]
    public void AnAbsentModlistLeavesTheStandingUnknown()
    {
        File.Delete(Path.Combine(W.Root, "instance", "profiles", "Default", "modlist.txt"));
        Assert.Equal(ModFolderState.Unknown, W.Svc.ResolveCompiledScriptFolder(null, "houseCARL - HcSeqSvc").Standing.State);
    }

    [Fact]
    public void ASlotAboveTheRivalOwesNoSortAndOneBelowDoes()
    {
        var list = new Mo2ModList(new[] { ("A", false), ("Rival", true), ("B", true) }, true);
        Assert.Equal(StepNeed.No, list.StandingOf("A").SortAbove("Rival"));
        Assert.Equal(StepNeed.Yes, list.StandingOf("B").SortAbove("Rival"));
        Assert.Equal(StepNeed.No, list.StandingOf("NotListed").SortAbove("Rival"));
        Assert.Equal(StepNeed.Maybe, Mo2ModList.Unread.StandingOf("A").SortAbove("Rival"));
    }

    // No render reads a no-winner SortNeed, so the null-rival answer is pinned here directly.
    [Fact]
    public void NoRivalOwesNoSort()
    {
        var list = new Mo2ModList(new[] { ("A", true) }, true);
        Assert.Equal(StepNeed.No, list.StandingOf("A").SortAbove(null));
        Assert.Equal(StepNeed.No, ModListStanding.Fresh.SortAbove(null));
    }
}
