using System.Security.Cryptography;
using HousecarlCore;
using HousecarlMcp;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>A write whose staged file Mutagen's full read cannot open is refused before the commit, so nothing lands:
/// a Global with no value (no FLTV), made by a create or by removing its Data, on every lane (#1456).</summary>
[Trait("tier", "integration")]
public sealed class UnreadableStageTests : IDisposable
{
    const string Refusal = "refused: Mutagen's full read";
    const string Held = "houseCARL could not re-open its staged copy";

    readonly ScratchMo2 _mo2 = new("hc-stage-check-");
    readonly LoadOrderService _svc;
    readonly string _userPath;
    readonly FormKey _global, _userKw, _userGlobal, _bareSrcList;

    public UnreadableStageTests()
    {
        var mk = new ModKey("HcUsMaster", ModType.Master);
        var m = new SkyrimMod(mk, SkyrimRelease.SkyrimSE);
        var g = new GlobalFloat(m) { EditorID = "HcUsHour", Data = 8 };
        m.Globals.Add(g);
        _global = g.FormKey;
        m.BeginWrite.ToPath(_mo2.InMod("MasterMod", mk)).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();

        var uk = new ModKey("HcUsUser", ModType.Plugin);
        var u = new SkyrimMod(uk, SkyrimRelease.SkyrimSE);
        var kw = u.Keywords.AddNew(); kw.EditorID = "HcUsUserKw";
        _userKw = kw.FormKey;
        var ug = new GlobalInt(u) { EditorID = "HcUsUserHour", Data = 3 };
        u.Globals.Add(ug);
        _userGlobal = ug.FormKey;
        _userPath = _mo2.InMod("UserMod", uk);
        u.BeginWrite.ToPath(_userPath).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();

        // A plugin Mutagen wrote with a Global left without Data, which a FormList holds: the overlay reads it, the full
        // parse does not.
        var bk = new ModKey("HcUsBareSrc", ModType.Plugin);
        var b = new SkyrimMod(bk, SkyrimRelease.SkyrimSE);
        var bg = new GlobalFloat(b) { EditorID = "HcUsBareSrcG" };
        b.Globals.Add(bg);
        var bl = b.FormLists.AddNew(); bl.EditorID = "HcUsBareSrcList";
        bl.Items.Add(bg.FormKey);
        _bareSrcList = bl.FormKey;
        b.BeginWrite.ToPath(_mo2.InMod("BareSrcMod", bk)).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();

        _mo2.Profile(mk.FileName + "\r\n" + uk.FileName + "\r\n" + bk.FileName + "\r\n",
            "*" + mk.FileName + "\r\n*" + uk.FileName + "\r\n*" + bk.FileName + "\r\n",
            "+BareSrcMod\r\n+UserMod\r\n+MasterMod\r\n");
        _svc = _mo2.Open();
    }

    public void Dispose() { _svc.Dispose(); _mo2.Delete(); }

    static CreateOp Rec(string type, string edid, string? data = null) => new()
    {
        RecordType = type, Editorid = edid,
        Operations = data is null ? null : new[] { new BulkOp { FieldPath = "Data", Value = data } },
    };

    WritePatchBuilder.CreateOutcome Create(string? patch, string? into, params CreateOp[] records)
        => _svc.CreateRecordsBatch(records, patch, into);

    WritePatchBuilder.CreateOutcome CreateInPlace(params CreateOp[] records)
        => _svc.CreateRecordsBatch(records, null, null, target: "HcUsUser.esp", inPlace: true, acknowledge: true);

    BulkOp[] RemoveData => new[] { new BulkOp { Formid = ScratchMo2.Fid(_global), FieldPath = "Data", Verb = "Remove" } };

    /// <summary>The refusal quotes Mutagen's own message, which names the missing FLTV, inside its parentheses.</summary>
    static void QuotesMutagensFltv(string? error)
        => Assert.Matches(@"cannot read the file this write staged \([^()]*FLTV[^()]*\)", error);

    static string Sha(string p) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)));

    [Theory]
    [InlineData("GlobalFloat")]
    [InlineData("GlobalInt")]
    [InlineData("GlobalShort")]
    public void ABareGlobalInANewPatchIsRefusedNamingItAndLeavesNoFolder(string type)
    {
        var o = Create("HcUsBare" + type, null, Rec(type, "HcUsBare" + type));
        Assert.False(o.Success);
        Assert.StartsWith(Refusal, o.Error);
        QuotesMutagensFltv(o.Error);
        Assert.Contains("no 'HcUsBare" + type + ".esp' was made", o.Error);
        Assert.Empty(Directory.EnumerateDirectories(_mo2.ModsDir, "houseCARL - HcUsBare*"));
    }

    [Fact]
    public void ABareGlobalIntoAnExistingPatchIsRefusedAndThePatchKeepsItsBytes()
    {
        var first = Create("HcUsInto", null, Rec("GlobalFloat", "HcUsValued", "1"));
        Assert.True(first.Success, first.Error);
        var before = Sha(first.OutputPath);

        var o = Create(null, "HcUsInto.esp", Rec("GlobalInt", "HcUsBareInto"));
        Assert.False(o.Success);
        Assert.StartsWith(Refusal, o.Error);
        Assert.Contains("'HcUsInto.esp' is untouched", o.Error);
        Assert.Equal(before, Sha(first.OutputPath));
    }

    [Fact]
    public void ABareGlobalInPlaceIsRefusedAndTheTargetKeepsItsBytes()
    {
        var before = Sha(_userPath);
        var o = CreateInPlace(Rec("GlobalShort", "HcUsBareInPlace"));
        Assert.False(o.Success);
        Assert.StartsWith(Refusal, o.Error);
        Assert.Contains("'HcUsUser.esp' is untouched", o.Error);
        Assert.Equal(before, Sha(_userPath));
    }

    [Fact]
    public void RemovingAGlobalsDataIntoAPatchIsRefused()
    {
        var o = _svc.ApplyEdits(RemoveData,
            "HcUsRemove", null);
        Assert.False(o.Success);
        Assert.StartsWith(Refusal, o.Error);
        QuotesMutagensFltv(o.Error);
        Assert.Empty(Directory.EnumerateDirectories(_mo2.ModsDir, "houseCARL - HcUsRemove*"));
    }

    [Fact]
    public void RemovingAGlobalsDataInPlaceIsRefusedAndTheTargetKeepsItsBytes()
    {
        var before = Sha(_userPath);
        var o = _svc.ApplyEdits(new[] { new BulkOp { Formid = ScratchMo2.Fid(_userGlobal), FieldPath = "Data", Verb = "Remove" } },
            null, null, target: "HcUsUser.esp", inPlace: true, acknowledge: true);
        Assert.False(o.Success);
        Assert.StartsWith(Refusal, o.Error);
        Assert.Contains("'HcUsUser.esp' is untouched", o.Error);
        Assert.Equal(before, Sha(_userPath));
    }

    [Fact]
    public void CopyingAListHoldingABareGlobalIntoANewPatchIsRefusedAndLeavesNoFolder()
    {
        var o = _svc.CopyClosure(_bareSrcList, new[] { SourcePoles.Winner }, new[] { "Items" }, Array.Empty<WalkExclusion>(),
            null, "HcUsCopiedList", "HcUsCopy", null);
        Assert.False(o.Success);
        Assert.StartsWith(Refusal, o.EngineError);
        Assert.Empty(Directory.EnumerateDirectories(_mo2.ModsDir, "houseCARL - HcUsCopy*"));
    }

    static CreateOp Gmst(string edid, string text) => new()
    {
        RecordType = "GameSettingString", Editorid = edid,
        Operations = new[] { new BulkOp { FieldPath = "Data", Value = text } },
    };

    /// <summary>A new patch of <paramref name="name"/> with only 1252-spellable text, after a refused one whose stage went out UTF-8.</summary>
    void TheNextPatchOfItsNameIsWritten1252(string name)
    {
        Assert.Equal(PluginTextLane.AsciiOnly, PluginTextEncoding.LaneOf(name + ".esp"));
        var next = Create(name, null, Gmst("s" + name + "Narrow", "Café"));
        Assert.True(next.Success, next.Error);
        var bytes = File.ReadAllBytes(next.OutputPath);
        Assert.True(bytes.AsSpan().IndexOf("Café"u8) < 0, "the text went out UTF-8");
        Assert.True(bytes.AsSpan().IndexOf(new byte[] { (byte)'C', (byte)'a', (byte)'f', 0xE9 }) >= 0, "the text is not in Windows-1252");
    }

    // A new patch whose UTF-8 stage the full read refuses leaves no lane under its name.
    [Fact]
    public void AUtf8StageRefusedByTheFullReadLeavesNoLaneAndTheNextPatchOfItsNameIsWritten1252()
    {
        var refused = Create("HcUsLane", null, Gmst("sHcUsLaneWide", "Café 日本"), Rec("GlobalFloat", "HcUsLaneBare"));
        Assert.False(refused.Success);
        Assert.StartsWith(Refusal, refused.Error);
        TheNextPatchOfItsNameIsWritten1252("HcUsLane");
    }

    // A new patch whose UTF-8 stage reads clean but whose commit check finds a file the call relied on changed leaves no lane.
    [Fact]
    public void AUtf8StageRefusedAtTheCommitCheckLeavesNoLaneAndTheNextPatchOfItsNameIsWritten1252()
    {
        var relied = Path.Combine(_mo2.Root, "relied.txt");
        File.WriteAllText(relied, "x");
        bool touched = false;
        WritePatchBuilder.CreateOutcome refused;
        using (MidCallChange.Begin())                   // the tool guard's call mark
        {
            MidCallChange.Open(relied, () => 0);         // the call relies on it
            SharedRead.BeforeOpen.Value = p =>
            {
                if (touched || !p.Contains(".housecarl-tmp", StringComparison.OrdinalIgnoreCase)) return;
                File.SetLastWriteTimeUtc(relied, DateTime.UtcNow.AddSeconds(5));
                touched = true;
            };
            try { refused = Create("HcUsLaneMid", null, Gmst("sHcUsLaneMidWide", "Café 日本")); }
            finally { SharedRead.BeforeOpen.Value = null; }
        }
        Assert.True(touched);
        Assert.False(refused.Success);
        Assert.Contains("'relied.txt' changed on disk during this call", refused.Error);
        TheNextPatchOfItsNameIsWritten1252("HcUsLaneMid");
    }

    // A new patch whose UTF-8 stage reads clean but whose swap fails leaves no lane.
    [Fact]
    public void AUtf8StageRefusedAtTheSwapLeavesNoLaneAndTheNextPatchOfItsNameIsWritten1252()
    {
        AtomicFile.BeforeSwap.Value = p =>
        {
            if (Path.GetFileName(p).Equals("HcUsLaneSwap.esp", StringComparison.OrdinalIgnoreCase)) throw new IOException("swap refused");
        };
        WritePatchBuilder.CreateOutcome refused;
        try { refused = Create("HcUsLaneSwap", null, Gmst("sHcUsLaneSwapWide", "Café 日本")); }
        finally { AtomicFile.BeforeSwap.Value = null; }
        Assert.False(refused.Success);
        Assert.Contains("swap refused", refused.Error);
        TheNextPatchOfItsNameIsWritten1252("HcUsLaneSwap");
    }

    // Unchanged: the dry run predicts without serializing, so it does not see the refusal (a known limit).
    [Fact]
    public void ADryRunOfRemovingAGlobalsDataStillPredictsSuccess()
    {
        var o = _svc.ApplyEdits(RemoveData,
            "HcUsRemoveDry", null, dryRun: true);
        Assert.True(o.Success, o.Error);
    }

    // Unchanged: a Global given its value writes, and the next write into that file and in place opens it.
    [Fact]
    public void AGlobalWithItsValueTakesTheNextWriteIntoThePatchAndInPlace()
    {
        var first = Create("HcUsValued", null, Rec("GlobalFloat", "HcUsValuedG", "1"));
        Assert.True(first.Success, first.Error);
        var next = Create(null, "HcUsValued.esp", Rec("Keyword", "HcUsValuedKw"));
        Assert.True(next.Success, next.Error);

        var inPlace = CreateInPlace(Rec("GlobalInt", "HcUsValuedIp", "2"));
        Assert.True(inPlace.Success, inPlace.Error);
        var again = CreateInPlace(Rec("Keyword", "HcUsValuedIpKw"));
        Assert.True(again.Success, again.Error);
    }

    /// <summary>Hold the first staged copy the full-parse check opens, so the check meets a sharing violation.</summary>
    static T WithStageHeld<T>(Func<T> call)
    {
        FileStream? held = null;
        SharedRead.BeforeOpen.Value = p =>
        {
            if (held is null && p.Contains(".housecarl-tmp", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
                held = new FileStream(p, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete);
        };
        try { return call(); }
        finally { SharedRead.BeforeOpen.Value = null; held?.Dispose(); }
    }

    [Fact]
    public void AStagedCopyHeldAtTheCheckSaysRerunNotUnreadable()
    {
        var o = WithStageHeld(() => Create("HcUsHeld", null, Rec("Keyword", "HcUsHeldKw")));
        Assert.False(o.Success);
        Assert.StartsWith(Held, o.Error);
        Assert.Contains("rerun the call", o.Error);
    }

    [Fact]
    public void AStagedCopyHeldAtTheCheckOfANewPluginSaysRerun()
    {
        var o = WithStageHeld(() => _svc.CreatePlugin("HcUsHeldPlugin"));
        Assert.False(o.Success);
        Assert.StartsWith(Held, o.Error);
    }

    [Fact]
    public void AStagedCopyHeldAtTheCheckOfAnInPlaceRemovalSaysRerun()
    {
        var o = WithStageHeld(() => _svc.RemoveRecords(new[] { ScratchMo2.Fid(_userKw) }, null, target: "HcUsUser.esp", inPlace: true, acknowledge: true));
        Assert.False(o.Success);
        Assert.StartsWith(Held, o.Error);
    }
}
