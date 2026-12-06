using HousecarlCore;
using HousecarlMcp;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>A plugin another program holds open for writing, or without sharing it, through a call (#1541): the read
/// door names the file as held by another program and the call refuses with that sentence, not an internal failure.</summary>
[Trait("tier", "integration")]
public sealed class OutsideHolderTests : IDisposable
{
    readonly ScratchMo2 _mo2 = new("hc-oh-");
    LoadOrderService _svc;
    readonly string _fid;
    readonly string _ownFid;
    readonly string _held;

    public OutsideHolderTests()
    {
        var key = new ModKey("HcOhMaster", ModType.Master);
        var m = new SkyrimMod(key, SkyrimRelease.SkyrimSE);
        var w = m.Weapons.AddNew(); w.EditorID = "HcOhWeap"; w.BasicStats = new WeaponBasicStats { Damage = 10 };
        m.BeginWrite.ToPath(_mo2.InMod("MasterMod", key)).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        // The plugin the holder takes: it wins the master's weapon and defines a record of its own.
        var pkey = new ModKey("HcOhHeld", ModType.Plugin);
        var p = new SkyrimMod(pkey, SkyrimRelease.SkyrimSE);
        var ov = (Weapon)w.DeepCopy(); ov.BasicStats!.Damage = 50; p.Weapons.Add(ov);
        var own = p.Weapons.AddNew(); own.EditorID = "HcOhOwn"; own.BasicStats = new WeaponBasicStats { Damage = 7 };
        _held = _mo2.InMod("HeldMod", pkey);
        p.BeginWrite.ToPath(_held).WithLoadOrder(new[] { m }).Write();
        _mo2.Profile("HcOhMaster.esm\r\nHcOhHeld.esp\r\n", "*HcOhMaster.esm\r\n*HcOhHeld.esp\r\n", "+HeldMod\r\n+MasterMod\r\n");
        _fid = ScratchMo2.Fid(w.FormKey);
        _ownFid = ScratchMo2.Fid(own.FormKey);
        _svc = _mo2.Open();
    }

    public void Dispose() { _svc.Dispose(); _mo2.Delete(); }

    /// <summary>The door's held sentence for <paramref name="path"/>, word for word.</summary>
    internal static string Held(string path) =>
        $"houseCARL could not read '{path}': another program has it open, one writing it (Synthesis or another " +
        "patcher, MO2 installing over it, xEdit saving it, another houseCARL session committing it) or a scan, so " +
        "houseCARL changed nothing in it; rerun the call when that program is done.";

    string HeldSentence => Held(_held);

    string Read(string fid) => RecordsTools.Records(_svc, formids: new[] { fid });

    ToolPathResolver Tools() => new(new UserConfigStore(Path.Combine(_mo2.Root, "user.json")));

    FileStream Hold(FileAccess access, FileShare share) => new(_held, FileMode.Open, access, share);

    static bool Answered(string a) => ReadDuringSwapTests.Answered(a);

    // SESSION ROW: a holder taken after the index is built and kept through the call, share None (xEdit's new-plugin
    // save, a second houseCARL's commit) or Write sharing Read (Mutagen's in-place write): the read refuses naming the file.
    [Theory]
    [InlineData(FileAccess.ReadWrite, FileShare.None)]
    [InlineData(FileAccess.Write, FileShare.Read)]
    public void ARecordsReadOfAHeldPluginRefusesNamingTheFile(FileAccess access, FileShare share)
    {
        Assert.True(Answered(Read(_fid)));
        (string Text, bool Refused) winner, own;
        using (Hold(access, share))
        {
            winner = TypedAnswerTests.Answer(() => Read(_fid));
            own = TypedAnswerTests.Answer(() => Read(_ownFid));
        }
        foreach (var (text, refused) in new[] { winner, own })
        {
            Assert.True(refused, text);
            Assert.Equal("error: " + HeldSentence, text);
        }
        Assert.True(Answered(Read(_fid)));
    }

    // PATH-OPENED ROW: forward source= opens the held plugin by path and refuses with the same sentence.
    [Fact]
    public void AForwardFromAHeldPluginRefusesNamingTheFile()
    {
        Assert.True(Answered(Read(_fid)));
        (string Text, bool Refused) a;
        using (Hold(FileAccess.ReadWrite, FileShare.None))
            a = TypedAnswerTests.Answer(() => ForwardTools.Forward(_svc, formids: new[] { _fid }, source: "HcOhHeld.esp", patch: "HcOhFwd"));
        Assert.True(a.Refused, a.Text);
        Assert.Equal("error: " + HeldSentence, a.Text);
    }

    // READ-BACK ROW: another program takes the patch an apply just committed before its read-back opens it; the
    // answer says the patch was written, not that houseCARL changed nothing and to rerun.
    [Fact]
    public void AHeldReadBackOfTheCallsOwnPatchSaysItWasWritten()
    {
        FileStream? held = null;
        SharedRead.BeforeOpen.Value = p =>
        {
            if (held is null && Path.GetFileName(p) == "HcOhPatch.esp" && !p.Contains(".housecarl-tmp") && File.Exists(p))
                held = new FileStream(p, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        };
        string a;
        try
        {
            a = ApplyTools.Apply(_svc, patch: "HcOhPatch", ops: System.Text.Json.JsonDocument.Parse(
                "[{\"formid\":\"" + _ownFid + "\",\"field_path\":\"BasicStats.Damage\",\"value\":\"12\"}]").RootElement.Clone());
        }
        finally { SharedRead.BeforeOpen.Value = null; held?.Dispose(); }
        Assert.NotNull(held);
        Assert.StartsWith("error: patch written but could not be re-opened", a);
        Assert.DoesNotContain("changed nothing", a);
        Assert.DoesNotContain("rerun the call", a);
    }

    // COLLECT-MODE ROW: a type scan still answers, the held plugin named as a coverage gap with the scan's own outer
    // sentence (unchanged), and the door's sentence inside it in place of the .NET text.
    [Fact]
    public void ATypeScanNamesTheHeldPluginAsACoverageGap()
    {
        Assert.True(Answered(Read(_fid)));
        string a;
        using (Hold(FileAccess.ReadWrite, FileShare.None))
            a = RecordsTools.Records(_svc, types: new[] { "WEAP" });
        Assert.True(Answered(a), a);
        Assert.Contains("coverage gap", a);
        Assert.Contains("could not read 'HcOhHeld.esp': it opened when the load order was indexed but not now — another program is probably holding it open", a);
        Assert.Contains(HeldSentence, a);
    }

    // INDEX-BUILD ROW: a plugin held when the index builds is excluded, its reason naming it held until the order
    // changes, not the .NET text and not the door's "rerun the call".
    [Fact]
    public void APluginHeldAtTheIndexBuildIsExcludedNamingItHeld()
    {
        _svc.Dispose();
        string status;
        using (Hold(FileAccess.ReadWrite, FileShare.None))
        {
            _svc = _mo2.Open();
            Assert.Contains("winner=HcOhMaster.esm", Read(_fid));
            var scan = RecordsTools.Records(_svc, types: new[] { "WEAP" });   // excluded, so the scan does not open it
            Assert.Contains("winner=HcOhMaster.esm", scan);
            Assert.DoesNotContain("coverage gap", scan);
            status = StatusTools.LoadOrderStatus(_svc, Tools(), filter: "HcOhHeld.esp");
        }
        Assert.Contains($"EXCLUDED this session: could not be opened — another program held '{_held}' open while houseCARL " +
                        "indexed the load order; the load order is indexed again only when a plugin file, the plugin set or " +
                        "order, a watched folder, or the instance or profile changes, or houseCARL restarts; the " +
                        "records it overrides", status);
        Assert.DoesNotContain("rerun the call", status);
        Assert.DoesNotContain(".;", status);
        Assert.DoesNotContain("System.IO.IOException", status);
    }

    // GUARD ROW: a door open of a held file inside a tool body renders as a named refusal, text with the refusal prefix
    // on every transport.
    [Fact]
    public void TheGuardRendersTheHeldOpenAsARefusal()
    {
        ToolAnswer Open(ToolCall _) { SharedRead.AllBytes(_held); return ToolAnswer.Served("read"); }
        (string Text, bool Refused) a;
        using (Hold(FileAccess.ReadWrite, FileShare.None))
            a = TypedAnswerTests.Answer(() => Guard.Tool("housecarl_probe", Open));
        Assert.True(a.Refused, a.Text);
        Assert.Equal("error: " + HeldSentence, a.Text);
    }

    // UNCHANGED: a read-only holder sharing Read (xEdit's mapping) does not block a read.
    [Fact]
    public void AReadOnlyHolderSharingReadLetsReadsAnswer()
    {
        Assert.True(Answered(Read(_fid)));
        string a;
        using (Hold(FileAccess.Read, FileShare.Read))
            a = Read(_fid);
        Assert.True(Answered(a), a);
        Assert.Contains("winner=HcOhHeld.esp", a);
    }

    // UNCHANGED: the header read status makes swallows the hold and says only that the header could not be read.
    [Fact]
    public void StatusOfAHeldPluginKeepsTheUnreadHeaderLine()
    {
        Assert.True(Answered(Read(_fid)));
        string a;
        using (Hold(FileAccess.ReadWrite, FileShare.None))
            a = StatusTools.LoadOrderStatus(_svc, Tools(), filter: "HcOhHeld.esp");
        Assert.Contains("localized:   UNKNOWN — houseCARL could not read this plugin's header", a);
        Assert.DoesNotContain(HeldSentence, a);
    }

    // UNCHANGED: a missing file through the door keeps its own exception, not the held one.
    [Fact]
    public void AMissingFileThroughTheDoorIsNotHeld()
    {
        var gone = Path.Combine(_mo2.Root, "HcOhGone.esp");
        Assert.IsType<FileNotFoundException>(Record.Exception(() => SharedRead.AllBytes(gone)));
    }

    // UNCHANGED: a missing file met through the door inside a tool body still reaches the Guard's internal-failure
    // sentence, not a named refusal. A records read of a plugin removed after the index does not get here: the next
    // call rebuilds the index and excludes it.
    [Fact]
    public void TheGuardKeepsAMissingFileAnInternalFailure()
    {
        var gone = Path.Combine(_mo2.Root, "HcOhGone.esp");
        ToolAnswer Open(ToolCall _) { SharedRead.AllBytes(gone); return ToolAnswer.Served("read"); }
        var a = TypedAnswerTests.Answer(() => Guard.Tool("housecarl_probe", Open));
        Assert.True(a.Refused, a.Text);
        Assert.Contains("failed unexpectedly", a.Text);
    }

    // DOOR: the held exception is an IOException carrying the path and the violation's HResult, so lanes that catch
    // IOException, or test HeldOpen, keep working.
    [Fact]
    public void TheDoorThrowsTheHeldExceptionKeepingTheViolation()
    {
        Exception? thrown;
        using (Hold(FileAccess.ReadWrite, FileShare.None))
            thrown = Record.Exception(() => SharedRead.AllBytes(_held));
        var held = Assert.IsAssignableFrom<IOException>(thrown);
        Assert.Equal(HeldSentence, held.Message);
        Assert.Equal(32, held.HResult & 0xFFFF);
        Assert.IsAssignableFrom<IOException>(held.InnerException);
    }
}
