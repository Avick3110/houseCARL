using HousecarlCore;
using HousecarlMcp;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;
using Xunit.Abstractions;
using static HousecarlMcpTests.NifSetMeshes;

namespace HousecarlMcpTests;

/// <summary>A write's next step is read from where its destination stands in modlist.txt, not from the lane it took
/// (#1469, #1473): an in-place compact of an off-order plugin is not "already active", and an into= folder is told to
/// enable or sort only what its tick and slot still owe.</summary>
[Trait("tier", "integration")]
public sealed class CompactStandingTests(ITestOutputHelper log)
{
    static readonly ModKey OffKey = new("HcCsOff", ModType.Plugin);

    static void WriteOff(CompactServiceWorld w, string folder) =>
        w.WriteMod(folder, OffKey, m =>
            m.Weapons.Add(new Weapon(new FormKey(OffKey, 0x1A01), SkyrimRelease.SkyrimSE) { EditorID = "HcCsOffWeap", BasicStats = new WeaponBasicStats { Damage = 3 } }));

    static void AddToModlist(CompactServiceWorld w, string line)
    {
        var modlist = Path.Combine(w.Root, "instance", "profiles", "Default", "modlist.txt");
        File.AppendAllText(modlist, line + "\r\n");
        File.SetLastWriteTimeUtc(modlist, DateTime.UtcNow.AddSeconds(5));
    }

    string CompactInPlace(CompactServiceWorld w, string plugin)
    {
        var o = w.Svc.CompactPlugin(plugin, inPlace: true, acknowledge: true);
        Assert.True(o.Success, o.Error);
        var text = WriteTools.RenderCompact(o);
        log.WriteLine(text);
        return text;
    }

    [Fact]
    public void InPlaceCompactOfAPluginInAnUnlistedFolderSaysToEnableItNotAlreadyActive()
    {
        using var w = new CompactServiceWorld();
        WriteOff(w, "OffOrderMod");
        var text = CompactInPlace(w, "HcCsOff.esp");
        Assert.DoesNotContain("already active in your load order", text);
        Assert.Contains("MO2 has not registered this folder yet: enable it", text);
        Assert.Contains("is not in the active load order", text);   // the off-order note stays
    }

    [Fact]
    public void InPlaceCompactOfAPluginInADisabledFolderSaysToEnableIt()
    {
        using var w = new CompactServiceWorld();
        WriteOff(w, "OffOrderMod");
        AddToModlist(w, "-OffOrderMod");
        var text = CompactInPlace(w, "HcCsOff.esp");
        Assert.DoesNotContain("already active in your load order", text);
        Assert.Contains("switched OFF in MO2: enable it", text);
    }

    [Fact]
    public void InPlaceCompactOfAPluginUntickedInAnEnabledFolderSaysToTickIt()
    {
        using var w = new CompactServiceWorld();
        WriteOff(w, "TickMod");
        AddToModlist(w, "+TickMod");
        var text = CompactInPlace(w, "HcCsOff.esp");
        Assert.DoesNotContain("already active in your load order", text);
        Assert.Contains("tick it in MO2's right pane", text);
    }

    // Data is not a folder MO2 switches, so the unticked line must not call it enabled.
    [Fact]
    public void InPlaceCompactOfAnUntickedPluginInTheGameDataFolderDoesNotCallItEnabled()
    {
        using var w = new CompactServiceWorld();
        WriteOff(w, "StagingMod");
        File.Move(Path.Combine(w.Mods, "StagingMod", OffKey.FileName.String), Path.Combine(w.Root, "game", "Data", OffKey.FileName.String));
        Directory.Delete(Path.Combine(w.Mods, "StagingMod"));
        var text = CompactInPlace(w, "HcCsOff.esp");
        Assert.Contains("mod folder: Data  — 'HcCsOff.esp' is not active in your load order: tick it in MO2's right pane", text);
        Assert.Contains("refresh MO2 first if the pane does not list it yet", text);
        Assert.DoesNotContain("enabled", text.Split('\n').First(l => l.StartsWith("mod folder:")));
    }

    // Pins unchanged behaviour: an active target keeps the line apply, remove, forward and create also print.
    [Fact]
    public void InPlaceCompactOfAnActivePluginStillSaysAlreadyActive()
    {
        using var w = new CompactServiceWorld();
        var text = CompactInPlace(w, CompactServiceWorld.SelfKey.FileName);
        Assert.Contains("already active in your load order; re-sort only if a winner changed", text);
    }

    [Fact]
    public void NewFileCompactOfAnOffOrderSourceDoesNotAskToDisableTheOriginal()
    {
        using var w = new CompactServiceWorld();
        WriteOff(w, "OffOrderMod");
        var o = w.Svc.CompactPlugin("HcCsOff.esp", inPlace: false, acknowledge: false);
        Assert.True(o.Success, o.Error);
        var text = WriteTools.RenderCompact(o);
        log.WriteLine(text);
        Assert.DoesNotContain("DISABLE the original", text);
        Assert.Contains("nothing to disable", text);
    }

    // Pins unchanged behaviour: an active source is still to be disabled beside its compacted copy.
    [Fact]
    public void NewFileCompactOfAnActiveSourceStillAsksToDisableTheOriginal()
    {
        using var w = new CompactServiceWorld();
        var o = w.Svc.CompactPlugin(CompactServiceWorld.SelfKey.FileName, inPlace: false, acknowledge: false);
        Assert.True(o.Success, o.Error);
        Assert.Contains("DISABLE the original", WriteTools.RenderCompact(o));
    }
}

/// <summary>nif_set into= an existing houseCARL folder, per that folder's modlist.txt standing against a loose winner,
/// an overwrite winner and a game Data winner; and modlist.txt absent.</summary>
[Trait("tier", "integration")]
public sealed class NifSetIntoStandingTests(ITestOutputHelper log)
{
    static NifSetOp[] Flags() => new[] { new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: 0x800000E) };

    static string Modlist(NifSetInstance w) => Path.Combine(w.Root, "inst", "profiles", "Default", "modlist.txt");

    /// <summary>A first write cuts the owned folder, then its copy is removed so FaceMod's copy wins again.</summary>
    static string OwnedFolder(NifSetInstance w)
    {
        var first = w.Svc.NifSet(NifSetInstance.MeshRel, Flags(), null, "Patch", null, inPlace: false, acknowledge: false);
        Assert.Null(first.Error);
        File.Delete(Path.Combine(first.OutputModFolder!, NifSetInstance.MeshRel));
        return Path.GetFileName(first.OutputModFolder!);
    }

    static void WriteModlist(NifSetInstance w, string body)
    {
        File.WriteAllText(Modlist(w), "# header\r\n" + body);
        File.SetLastWriteTimeUtc(Modlist(w), DateTime.UtcNow.AddSeconds(5));
    }

    string Into(NifSetInstance w, string folder)
    {
        var r = w.Svc.NifSet(NifSetInstance.MeshRel, Flags(), null, null, folder, inPlace: false, acknowledge: false);
        Assert.Null(r.Error);
        var text = NifSetWire.Render(r);
        log.WriteLine(text);
        return text;
    }

    [Fact]
    public void AnUnlistedFolderIsToldToEnableWithNoSort()
    {
        using var w = new NifSetInstance(Guard());
        var folder = OwnedFolder(w);
        WriteModlist(w, "+FaceMod\r\n");
        var text = Into(w, folder);
        Assert.Contains("enable this folder in MO2 — MO2 registers a folder it has not seen at the highest priority", text);
        Assert.DoesNotContain("sort it ABOVE", text);
    }

    [Fact]
    public void ADisabledFolderAboveTheWinnerIsToldToEnableWithNoSort()
    {
        using var w = new NifSetInstance(Guard());
        var folder = OwnedFolder(w);
        WriteModlist(w, $"-{folder}\r\n+FaceMod\r\n");
        var text = Into(w, folder);
        Assert.Contains("enable this folder in MO2 — it already sits ABOVE", text);
        Assert.DoesNotContain("sort it ABOVE", text);
    }

    [Fact]
    public void ADisabledFolderBelowTheWinnerIsToldToEnableAndSort()
    {
        using var w = new NifSetInstance(Guard());
        var folder = OwnedFolder(w);
        WriteModlist(w, $"+FaceMod\r\n-{folder}\r\n");
        var text = Into(w, folder);
        Assert.Contains("enable this folder in MO2 and sort it ABOVE \"FaceMod\"", text);
    }

    [Fact]
    public void AnEnabledFolderAboveTheWinnerIsToldNothing()
    {
        using var w = new NifSetInstance(Guard());
        var folder = OwnedFolder(w);
        WriteModlist(w, $"+{folder}\r\n+FaceMod\r\n");
        var text = Into(w, folder);
        Assert.Contains("nothing to enable or sort", text);
        Assert.DoesNotContain("enable this folder", text);
        Assert.DoesNotContain("sort it ABOVE", text);
    }

    [Fact]
    public void AnEnabledFolderBelowTheWinnerIsToldToSortOnly()
    {
        using var w = new NifSetInstance(Guard());
        var folder = OwnedFolder(w);
        WriteModlist(w, $"+FaceMod\r\n+{folder}\r\n");
        var text = Into(w, folder);
        Assert.Contains("sort it ABOVE \"FaceMod\"", text);
        Assert.DoesNotContain("enable this folder", text);
    }

    [Fact]
    public void AnEnabledFolderUnderAnOverwriteWinnerIsNotToldToEnable()
    {
        using var w = new NifSetInstance(Guard());
        var folder = OwnedFolder(w);
        var ow = Path.Combine(w.Root, "inst", "overwrite", NifSetInstance.MeshRel);
        Directory.CreateDirectory(Path.GetDirectoryName(ow)!);
        File.Copy(w.LoosePath, ow);
        WriteModlist(w, $"+{folder}\r\n+FaceMod\r\n");
        var text = Into(w, folder);
        Assert.Contains("move or delete the copy in", text);
        Assert.DoesNotContain("enable this folder", text);
    }

    [Fact]
    public void AnEnabledFolderOverADataWinnerIsNotToldToEnable()
    {
        using var w = new NifSetInstance(Guard());
        var folder = OwnedFolder(w);
        var data = Path.Combine(w.Root, "inst", "game", "Data", NifSetInstance.MeshRel);
        Directory.CreateDirectory(Path.GetDirectoryName(data)!);
        File.Move(w.LoosePath, data);
        WriteModlist(w, $"+{folder}\r\n+FaceMod\r\n");
        var text = Into(w, folder);
        Assert.Contains("at any priority", text);
        Assert.Contains("nothing to enable or sort", text);
        Assert.DoesNotContain("enable this folder", text);
    }

    [Fact]
    public void AnAbsentModlistGivesAConditionalStep()
    {
        using var w = new NifSetInstance(Guard());
        var folder = OwnedFolder(w);
        var data = Path.Combine(w.Root, "inst", "game", "Data", NifSetInstance.MeshRel);
        Directory.CreateDirectory(Path.GetDirectoryName(data)!);
        File.Move(w.LoosePath, data);
        File.Delete(Modlist(w));
        var text = Into(w, folder);
        Assert.Contains("enable this folder in MO2 if it is not enabled already", text);
    }

    [Fact]
    public void AnEnabledFolderWithNoOtherProviderIsToldNothing()
    {
        using var w = new NifSetInstance(Guard());
        var folder = OwnedFolder(w);
        // The only copy sits in a disabled mod, read by name, so no enabled layer provides the path.
        var off = Path.Combine(w.Root, "inst", "mods", "OffFace", NifSetInstance.MeshRel);
        Directory.CreateDirectory(Path.GetDirectoryName(off)!);
        File.Move(w.LoosePath, off);
        WriteModlist(w, $"+{folder}\r\n+FaceMod\r\n-OffFace\r\n");
        var r = w.Svc.NifSet(NifSetInstance.MeshRel, Flags(), "OffFace", null, folder, inPlace: false, acknowledge: false);
        Assert.Null(r.Error);
        var text = NifSetWire.Render(r);
        log.WriteLine(text);
        Assert.Contains("nothing else provides this path", text);
        Assert.Contains("nothing to enable or sort", text);
    }

    // Pins unchanged behaviour (#632): a folder this call cut is told to enable, with no sort.
    [Fact]
    public void AFreshFolderKeepsItsEnableWithNoSortArm()
    {
        using var w = new NifSetInstance(Guard());
        var r = w.Svc.NifSet(NifSetInstance.MeshRel, Flags(), null, "Patch", null, inPlace: false, acknowledge: false);
        Assert.Null(r.Error);
        var text = NifSetWire.Render(r);
        Assert.Contains("TO MAKE IT WIN: enable this folder in MO2 — MO2 registers a folder it has not seen at the highest priority, so it out-ranks", text);
    }
}

/// <summary>place into= an existing houseCARL folder, per that folder's modlist.txt standing against a loose winner,
/// through the text render and the json next_step and winner_note.</summary>
[Trait("tier", "integration")]
public sealed class PlaceIntoStandingTests(ITestOutputHelper log)
{
    const string Rel = PlaceInstance.FacegenRel;

    /// <summary>WrongFace provides the path; a first place cuts the owned folder, whose copy is then removed.</summary>
    static (PlaceInstance P, LoadOrderService Svc, string Folder, string Src) World(Func<string, string[]> modlist)
    {
        var p = new PlaceInstance();
        PlaceInstance.Loose(p.Mod("WrongFace"), Rel, new byte[] { 0xBA, 0xD0 });
        var src = p.Scratch("face.nif", new byte[] { 1, 2, 3, 4 });
        p.ProfileWithDummy("WrongFace", "+WrongFace");
        var svc = p.Open();
        var first = svc.PlaceAssets(new[] { new PlaceRequest(Rel, src) }, patchName: "Fix", into: null);
        Assert.True(first.Results[0].Placed, first.Results[0].Error);
        File.Delete(Path.Combine(first.ModFolder!, Rel));
        var folder = Path.GetFileName(first.ModFolder!);
        var path = Path.Combine(p.Prof, "modlist.txt");
        File.WriteAllText(path, "# header\r\n" + string.Join("\r\n", modlist(folder)) + "\r\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        return (p, svc, folder, src);
    }

    (string Text, string NextStep, string WinnerNote) Into(Func<string, string[]> modlist)
    {
        var (p, svc, folder, src) = World(modlist);
        using (p)
        {
            var o = svc.PlaceAssets(new[] { new PlaceRequest(Rel, src) }, patchName: null, into: folder);
            Assert.True(o.Results[0].Placed, o.Results[0].Error);
            var text = PlaceWire.Render(o, 80_000);
            log.WriteLine(text);
            using var doc = System.Text.Json.JsonDocument.Parse(JsonWire.RenderPlaceOutcome(o, 80_000));
            return (text, doc.RootElement.GetProperty("next_step").GetString()!,
                    doc.RootElement.GetProperty("results")[0].GetProperty("winner_note").GetString()!);
        }
    }

    // Pins unchanged behaviour (#632), now decided by the fresh folder's unlisted standing alone.
    [Fact]
    public void AFreshFolderKeepsItsEnableWithNoSortArm()
    {
        var (p, svc, _, src) = World(f => new[] { "+WrongFace", "+" + f });
        using (p)
        {
            var o = svc.PlaceAssets(new[] { new PlaceRequest(Rel, src) }, patchName: "Fix2", into: null);
            Assert.True(o.Results[0].Placed, o.Results[0].Error);
            var next = PlaceWire.EnableAndSort(o, o.ModFolder, 1);
            Assert.Contains("MO2 registers a folder it has not seen at the highest priority, so once enabled the placed copy out-ranks the current winner(s) with no sorting", next);
            Assert.Contains("a folder MO2 has not seen registers at the highest priority", PlaceWire.WinnerLine(o.Results[0], o.ModFolder, true));
        }
    }

    [Fact]
    public void AnUnlistedFolderIsToldToEnableWithNoSort()
    {
        var (text, next, note) = Into(f => new[] { "+WrongFace" });
        Assert.DoesNotContain("SORT it (left pane)", text);
        Assert.Contains("out-ranks the current winner(s) with no sorting", next);
        Assert.Contains("registers at the highest priority", note);
    }

    [Fact]
    public void ADisabledFolderAboveTheWinnerIsToldToEnableWithNoSort()
    {
        var (text, next, note) = Into(f => new[] { "-" + f, "+WrongFace" });
        Assert.DoesNotContain("SORT it (left pane)", text);
        Assert.Contains("Enable the mod", next);
        Assert.Contains("already sits ABOVE the current winner(s)", next);
        Assert.Contains("already sits ABOVE it, so the placed copy wins once", note);
    }

    [Fact]
    public void ADisabledFolderBelowTheWinnerIsToldToEnableAndSort()
    {
        var (_, next, note) = Into(f => new[] { "+WrongFace", "-" + f });
        Assert.Contains("Enable the mod", next);
        Assert.Contains("and SORT it (left pane) ABOVE the current winner(s) listed above", next);
        Assert.Contains("ABOVE it", note);
        Assert.StartsWith("currently wins the VFS: WrongFace (loose) — sort '", note);
    }

    [Fact]
    public void AnEnabledFolderAboveTheWinnerIsToldNothing()
    {
        var (text, next, note) = Into(f => new[] { "+" + f, "+WrongFace" });
        Assert.Contains("nothing to enable or sort", next);
        Assert.DoesNotContain("Enable the mod", text);
        Assert.DoesNotContain("SORT it", text);
        Assert.Contains("is enabled and already sits ABOVE it", note);
    }

    [Fact]
    public void AnEnabledFolderBelowTheWinnerIsToldToSortOnly()
    {
        var (_, next, note) = Into(f => new[] { "+WrongFace", "+" + f });
        Assert.DoesNotContain("Enable the mod", next);
        Assert.Contains("is enabled already. SORT it (left pane) ABOVE the current winner(s) listed above", next);
        Assert.StartsWith("currently wins the VFS: WrongFace (loose) — sort '", note);
    }
}

/// <summary>compile_script, write_seq and bsa_repack into= a folder already enabled in MO2 owe no "enable it".</summary>
[Trait("tier", "integration")]
public sealed class RiderStandingTests : IDisposable
{
    readonly SeqWriteWorld W = new();
    public void Dispose() => W.Dispose();

    void EnableOwnedFolder()
    {
        var path = Path.Combine(W.Root, "instance", "profiles", "Default", "modlist.txt");
        File.WriteAllText(path, "# header\r\n+houseCARL - HcSeqSvc\r\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
    }

    [Fact]
    public void ASeqIntoAnEnabledFolderIsNotToldToEnableIt()
    {
        EnableOwnedFolder();
        var o = W.Svc.WriteSeq(W.SvcPlugin, null, null);
        Assert.True(o.Success, o.Error);
        var text = SeqTools.Render(o);
        Assert.DoesNotContain("enable it in MO2", text);
        Assert.DoesNotContain("enabling that one mod", text);
        Assert.Contains("enabled in MO2 already", text);
    }

    // The folder's tick says nothing about the plugin's own, even in the plugin's own folder.
    [Fact]
    public void ASeqIntoThePluginsOwnEnabledFolderStillNamesThePlugin()
    {
        EnableOwnedFolder();
        var o = W.Svc.WriteSeq(W.SvcPlugin, null, null);
        Assert.True(o.Success, o.Error);
        Assert.True(o.WroteIntoPluginFolder);
        Assert.Contains("make sure the plugin itself is enabled too", SeqTools.Render(o));
    }

    [Fact]
    public void ASeqAlreadyCurrentInAnEnabledFolderIsNotToldToEnableIt()
    {
        EnableOwnedFolder();
        Assert.True(W.Svc.WriteSeq(W.SvcPlugin, null, null).Success);
        var o = W.Svc.WriteSeq(W.SvcPlugin, null, null);
        Assert.True(o.Unchanged);
        Assert.DoesNotContain("enabling that one mod", SeqTools.Render(o));
    }

    [Fact]
    public void ASeqNamedIntoAnEnabledFolderIsNotToldToEnableItButStillNamesThePlugin()
    {
        EnableOwnedFolder();
        var o = W.Svc.WriteSeq(W.SvcPlugin, null, "houseCARL - HcSeqSvc");
        Assert.True(o.Success, o.Error);
        var text = SeqTools.Render(o);
        Assert.DoesNotContain("enable it in MO2", text);
        Assert.Contains("make sure the plugin itself is enabled too", text);
    }
}
