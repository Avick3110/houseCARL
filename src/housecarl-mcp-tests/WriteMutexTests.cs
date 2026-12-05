using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using HousecarlCore;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>Concurrent writes through the service never share an output folder or cross-commit, two extends of one
/// patch both land, a refused write leaves no folder behind, a dotted patch name keeps every segment, and a failed
/// rider removes only an empty fresh folder. Migrated from the write-mutex-guard probe.</summary>
[Trait("tier", "integration")]
public sealed class WriteMutexTests : IDisposable
{
    readonly ScratchMo2 _mo2 = new("hc-write-mutex-");
    readonly LoadOrderService _svc;
    readonly FormKey _weap;
    readonly string _fid;

    public WriteMutexTests()
    {
        var key = new ModKey("HcWmxMaster", ModType.Master);
        var m = new SkyrimMod(key, SkyrimRelease.SkyrimSE);
        var w = m.Weapons.AddNew(); w.EditorID = "HcWmxWeap"; w.BasicStats = new WeaponBasicStats { Damage = 10 };
        _weap = w.FormKey;
        m.BeginWrite.ToPath(_mo2.InMod("MasterMod", key)).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        _mo2.Profile(key.FileName + "\r\n", "*" + key.FileName + "\r\n", "+MasterMod\r\n");
        _fid = ScratchMo2.Fid(_weap);
        _svc = _mo2.Open();
    }

    public void Dispose() { _svc.Dispose(); _mo2.Delete(); }

    BulkOp Op(string field, string value) => new() { Formid = _fid, FieldPath = field, Verb = "Set", Value = value };

    (ushort Damage, float Weight) Written(string path)
    {
        using var ov = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        var s = ov.Weapons.Single(x => x.FormKey == _weap).BasicStats!;
        return (s.Damage, s.Weight);
    }

    // CONCURRENT: every concurrent write succeeded; every call got its OWN output path; every written file carries ITS OWN edit
    [Fact]
    public void SimultaneousDefaultNameWritesGetTheirOwnFileWithTheirOwnEdit()
    {
        var all = new List<(int Dmg, WritePatchBuilder.PatchOutcome O)>();
        for (int i = 0; i < 6; i++)
        {
            int a = 100 + i * 2, b = 101 + i * 2;
            using var barrier = new Barrier(2);
            var tA = Task.Run(() => { barrier.SignalAndWait(); return _svc.ApplyEdits(new[] { Op("BasicStats.Damage", a.ToString()) }, null, null); });
            var tB = Task.Run(() => { barrier.SignalAndWait(); return _svc.ApplyEdits(new[] { Op("BasicStats.Damage", b.ToString()) }, null, null); });
            all.Add((a, tA.GetAwaiter().GetResult()));
            all.Add((b, tB.GetAwaiter().GetResult()));
        }
        Assert.All(all, x => Assert.True(x.O.Success, x.O.Error));
        Assert.Equal(all.Count, all.Select(x => x.O.OutputPath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(all, x => Assert.Equal((ushort)x.Dmg, Written(x.O.OutputPath).Damage));
    }

    // EXTEND: both extends succeeded, each answer carrying its light offer or none; BOTH edits survive in the final
    // file (no lost update). Repeated, because the offer's read of the patch can overlap the other write's commit.
    // The lone seed write carries the offer, so a read that never yields one fails here; a racing answer may drop
    // it, since its read can open during the other write's swap and be refused (#1539).
    [Fact]
    public void TwoSimultaneousExtendsOfOnePatchBothLand()
    {
        var seed = _svc.ApplyEdits(new[] { Op("BasicStats.Damage", "50") }, "HcWmxExtend", null);
        Assert.True(seed.Success, seed.Error);
        Assert.Contains("fits the light (ESL) window", seed.Note);
        for (int i = 0; i < 20; i++)
        {
            string dmg = (60 + i).ToString(), weight = (7 + i).ToString();
            using var barrier = new Barrier(2);
            var tA = Task.Run(() => { barrier.SignalAndWait(); return _svc.ApplyEdits(new[] { Op("BasicStats.Damage", dmg) }, null, "HcWmxExtend"); });
            var tB = Task.Run(() => { barrier.SignalAndWait(); return _svc.ApplyEdits(new[] { Op("BasicStats.Weight", weight) }, null, "HcWmxExtend"); });
            foreach (var o in new[] { tA.GetAwaiter().GetResult(), tB.GetAwaiter().GetResult() })
            {
                Assert.True(o.Success, o.Error);
                Assert.True(o.Note is null || o.Note.Contains("fits the light (ESL) window"), o.Note);
            }

            var w = Written(seed.OutputPath);
            Assert.Equal((ushort)(60 + i), w.Damage);
            Assert.Equal(7f + i, w.Weight);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    /// <summary>A handle on <paramref name="path"/> with the Delete access a swap opens its target with, sharing read and delete.</summary>
    static SafeFileHandle HeldForSwap(string path)
    {
        const uint Delete = 0x00010000;
        var h = CreateFileW(path, Delete, FileShare.Read | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        if (h.IsInvalid) throw new IOException($"could not open '{path}' for delete: Win32 error {Marshal.GetLastWin32Error()}");
        return h;
    }

    // OFFER ROW: the light offer's read of the patch opens while a swap holds the patch for delete, so its read can
    // never refuse a commit it overlaps, and the offer is still given (the deterministic form of the race above).
    [Fact]
    public void TheOfferReadsThePatchWhileASwapHoldsItForDelete()
    {
        var seed = _svc.ApplyEdits(new[] { Op("BasicStats.Damage", "50") }, "HcWmxOffer", null);
        Assert.True(seed.Success, seed.Error);
        string? offer;
        using (HeldForSwap(seed.OutputPath))
            offer = LightFlag.OfferFor(seed.OutputPath);
        Assert.Contains("fits the light (ESL) window", offer);
    }

    // HELD READ: a read of the patch opened through the door and held across an into= write lets the write land, and
    // keeps reading the bytes it opened (the deterministic form of the race above).
    [Fact]
    public void AReadHeldOnThePatchLetsAnExtendLandAndKeepsReadingItsOwnBytes()
    {
        var seed = _svc.ApplyEdits(new[] { Op("BasicStats.Damage", "50") }, "HcWmxHeld", null);
        Assert.True(seed.Success, seed.Error);
        var held = LoadOrderResolver.OpenOverlay(seed.OutputPath, null);
        try
        {
            Assert.Equal((ushort)50, held.Weapons.Single().BasicStats!.Damage);
            var w = _svc.ApplyEdits(new[] { Op("BasicStats.Damage", "60") }, null, "HcWmxHeld");
            Assert.True(w.Success, w.Error);
            Assert.Equal((ushort)50, held.Weapons.Single().BasicStats!.Damage);
        }
        finally { ((IDisposable)held).Dispose(); }
        Assert.Equal((ushort)60, Written(seed.OutputPath).Damage);
    }

    // READ ROW: with the patch enabled, a records read of its record started together with an into= write into it
    // never refuses the write. The read itself may refuse (it spans the commit, or opens during the swap).
    [Fact]
    public void ReadsOfAnEnabledPatchBesideItsExtendsNeverRefuseTheWrite()
    {
        var seed = _svc.ApplyEdits(new[] { Op("BasicStats.Damage", "50") }, "HcWmxLive", null);
        Assert.True(seed.Success, seed.Error);
        _mo2.Profile("HcWmxMaster.esm\r\nHcWmxLive.esp\r\n", "*HcWmxMaster.esm\r\n*HcWmxLive.esp\r\n",
            "+houseCARL - HcWmxLive\r\n+MasterMod\r\n");
        for (int i = 0; i < 300; i++)
        {
            using var barrier = new Barrier(2);
            var dmg = (100 + i % 50).ToString();
            var tW = Task.Run(() => { barrier.SignalAndWait(); return _svc.ApplyEdits(new[] { Op("BasicStats.Damage", dmg) }, null, "HcWmxLive"); });
            var tR = Task.Run(() =>
            {
                barrier.SignalAndWait();
                for (int k = 0; k < 3; k++)
                {
                    try { _svc.ResolveBatch(new[] { _fid }, null, true); }
                    catch (LoadOrderChangedMidCallException) { }
                    // Opened during the other call's swap, which holds the name or has it briefly absent (#1539).
                    catch (IOException ex) when (AtomicFile.HeldOpen(ex) || ex is FileNotFoundException) { }
                }
            });
            var w = tW.GetAwaiter().GetResult();
            tR.GetAwaiter().GetResult();
            Assert.True(w.Success, $"iteration {i}: {w.Error}");
        }
    }

    // SENTENCE: a commit refused because another program holds the patch names the file, says to close that program
    // and rerun, and does not blame a serialize; the file is untouched.
    [Fact]
    public void ACommitRefusedByAnotherProgramNamesTheFileAndSaysToCloseIt()
    {
        var seed = _svc.ApplyEdits(new[] { Op("BasicStats.Damage", "50") }, "HcWmxOther", null);
        Assert.True(seed.Success, seed.Error);
        var before = File.ReadAllBytes(seed.OutputPath);
        WritePatchBuilder.PatchOutcome w;
        using (new FileStream(seed.OutputPath, FileMode.Open, FileAccess.Read, FileShare.Read))   // another program's handle
            w = _svc.ApplyEdits(new[] { Op("BasicStats.Damage", "60") }, null, "HcWmxOther");

        Assert.False(w.Success);
        Assert.Equal(AtomicCommitGuardTests.Held(seed.OutputPath), w.Error);
        Assert.Equal(before, File.ReadAllBytes(seed.OutputPath));
    }

    // ORPHAN: both bad writes refused; refusal says NO patch written; no orphan folder remains;
    // a later good write gets the BASE stem, not an accreted _NNN
    [Fact]
    public void ARefusedWriteLeavesNoFolderAndALaterWriteGetsTheBaseStem()
    {
        var bad = Op("NoSuchFieldAnywhere", "1");
        var r1 = _svc.ApplyEdits(new[] { bad }, "HcWmxOrphan", null);
        var r2 = _svc.ApplyEdits(new[] { bad }, "HcWmxOrphan", null);
        Assert.False(r1.Success);
        Assert.False(r2.Success);
        Assert.Contains("NO patch written", r1.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateDirectories(_mo2.ModsDir, "houseCARL - HcWmxOrphan*"));

        var good = _svc.ApplyEdits(new[] { Op("BasicStats.Damage", "75") }, "HcWmxOrphan", null);
        Assert.True(good.Success, good.Error);
        Assert.EndsWith(Path.Combine("houseCARL - HcWmxOrphan", "HcWmxOrphan.esp"), good.OutputPath, StringComparison.OrdinalIgnoreCase);
    }

    // DOTTED: the dotted stem survives — folder + plugin keep every segment;
    // into='My.Cool.Patch.esp' resolves the SAME folder — extension stripped, inner dots kept
    [Fact]
    public void ADottedPatchNameKeepsEverySegmentAndIntoStripsOnlyTheExtension()
    {
        var dot = _svc.ApplyEdits(new[] { Op("BasicStats.Damage", "80") }, "My.Cool.Patch", null);
        Assert.True(dot.Success, dot.Error);
        Assert.EndsWith(Path.Combine("houseCARL - My.Cool.Patch", "My.Cool.Patch.esp"), dot.OutputPath, StringComparison.OrdinalIgnoreCase);

        var ext = _svc.ApplyEdits(new[] { Op("BasicStats.Weight", "9") }, null, "My.Cool.Patch.esp");
        Assert.True(ext.Success, ext.Error);
        Assert.Equal(dot.OutputPath, ext.OutputPath, ignoreCase: true);
    }

    // RIDER RESIDUE: a fresh rider folder is created; a genuinely-empty fresh rider folder is DELETED on failure
    [Fact]
    public void AnEmptyFreshRiderFolderIsDeleted()
    {
        var rf = _svc.OutputArea.ResolvePatchModFolder("HcRiderEmpty", null, "HcRiderDefault", BsaTools.RepackNaming);
        Assert.True(rf.CreatedFresh);
        Assert.True(Directory.Exists(rf.ModFolder));

        Assert.Null(OutputLocations.RemoveOrNameRiderResidue(rf));
        Assert.False(Directory.Exists(rf.ModFolder));
    }

    // RIDER RESIDUE: a fresh rider folder holding REAL output is KEPT and its path named
    [Fact]
    public void AFreshRiderFolderHoldingOutputIsKeptAndNamed()
    {
        var rf = _svc.OutputArea.ResolvePatchModFolder("HcRiderFull", null, "HcRiderDefault", BsaTools.RepackNaming);
        File.WriteAllText(Path.Combine(rf.OutputDir, "Output.bsa"), "data");

        Assert.Equal(rf.ModFolder, OutputLocations.RemoveOrNameRiderResidue(rf));
        Assert.True(Directory.Exists(rf.ModFolder));
    }

    // RIDER RESIDUE: an into= reuse is not flagged fresh; an into= reused folder is NEVER deleted or named
    [Fact]
    public void AnIntoReusedRiderFolderIsNeverTouched()
    {
        _svc.OutputArea.ResolvePatchModFolder("HcRiderInto", null, "HcRiderDefault", BsaTools.RepackNaming);
        var reuse = _svc.OutputArea.ResolvePatchModFolder(null, "HcRiderInto", "HcRiderDefault", BsaTools.RepackNaming);
        Assert.False(reuse.CreatedFresh);

        Assert.Null(OutputLocations.RemoveOrNameRiderResidue(reuse));
        Assert.True(Directory.Exists(reuse.ModFolder));
    }
}
