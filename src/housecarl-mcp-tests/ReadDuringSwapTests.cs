using System.Collections.Concurrent;
using System.Text.Json;
using HousecarlCore;
using HousecarlGenerator;
using HousecarlMcp;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>A read whose open lands inside another call's commit of the same file (#1539): the door sees the commit's
/// swap mark and the call answers the mid-call refusal, on every lane; an open no in-process commit overlaps keeps its
/// own answer.</summary>
[Trait("tier", "integration")]
public sealed class ReadDuringSwapTests : IDisposable
{
    readonly ScratchMo2 _mo2 = new("hc-rds-");
    readonly LoadOrderService _svc;
    readonly string _fid;

    public ReadDuringSwapTests()
    {
        var key = new ModKey("HcRdsMaster", ModType.Master);
        var m = new SkyrimMod(key, SkyrimRelease.SkyrimSE);
        var w = m.Weapons.AddNew(); w.EditorID = "HcRdsWeap"; w.BasicStats = new WeaponBasicStats { Damage = 10 };
        m.BeginWrite.ToPath(_mo2.InMod("MasterMod", key)).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        _mo2.Profile(key.FileName + "\r\n", "*" + key.FileName + "\r\n", "+MasterMod\r\n");
        _fid = ScratchMo2.Fid(w.FormKey);
        _svc = _mo2.Open();
    }

    public void Dispose() { _svc.Dispose(); _mo2.Delete(); }

    static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    const string Changed = "changed on disk during this call";

    /// <summary>The patch HcRdsLive.esp, written by a first apply; enabled in the order unless <paramref name="enable"/> is false.</summary>
    string Patch(bool enable = true)
    {
        var seed = ApplyTools.Apply(_svc, ops: Ops("50"), patch: "HcRdsLive");
        Assert.True(Answered(seed), seed);
        if (enable)
            _mo2.Profile("HcRdsMaster.esm\r\nHcRdsLive.esp\r\n", "*HcRdsMaster.esm\r\n*HcRdsLive.esp\r\n",
                "+houseCARL - HcRdsLive\r\n+MasterMod\r\n");
        return Path.Combine(_mo2.ModsDir, "houseCARL - HcRdsLive", "HcRdsLive.esp");
    }

    JsonElement Ops(string dmg) => JsonDocument.Parse(
        $"[{{\"formid\":\"{_fid}\",\"field_path\":\"BasicStats.Damage\",\"value\":\"{dmg}\"}}]").RootElement.Clone();

    string Read() => RecordsTools.Records(_svc, formids: new[] { _fid });

    static bool Answered(string a) => !a.StartsWith("error") && !a.StartsWith("refused");

    /// <summary>What a reader meets inside File.Replace: the target held for write and delete sharing only Delete, or its name absent.</summary>
    enum Phase { Held, Absent }

    static IDisposable Enter(string target, Phase phase)
    {
        if (phase == Phase.Held) return new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete);
        var away = target + ".hc-away";
        File.Move(target, away);
        return new Undo(() => File.Move(away, target));
    }

    static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>A commit of <paramref name="target"/>'s own bytes over it, as every write lane's final step makes.</summary>
    static void Recommit(string target) => AtomicFile.WriteAllBytes(target, File.ReadAllBytes(target));

    /// <summary>Run <paramref name="read"/> from inside <paramref name="commit"/>'s swap of <paramref name="target"/>, in
    /// <paramref name="phase"/>, on the caller's own context (its call mark), not the commit's.</summary>
    static T ReadInsideCommit<T>(string target, Phase phase, Action commit, Func<T> read)
    {
        var caller = ExecutionContext.Capture()!;
        T result = default!;
        int seen = 0;
        var writer = Task.Run(() =>
        {
            AtomicFile.BeforeSwap.Value = p =>
            {
                if (!Same(p, target) || Interlocked.Exchange(ref seen, 1) == 1) return;
                using (Enter(target, phase))
                {
                    Task r;
                    using (ExecutionContext.SuppressFlow())
                        r = Task.Run(() => ExecutionContext.Run(caller, _ => result = read(), null));
                    Assert.True(r.Wait(Limit), "the read did not finish inside the commit");
                }
            };
            commit();
        });
        Assert.True(writer.Wait(Limit), "the commit did not finish");
        Assert.Equal(1, seen);
        return result;
    }

    /// <summary>Run <paramref name="read"/>; at its first open of <paramref name="target"/>, after the door's mark, a
    /// commit of it starts on a flow of its own and the open goes ahead once that commit is inside its swap, in <paramref name="phase"/>.</summary>
    static T ReadMeetingCommit<T>(string target, Phase phase, Func<T> read)
    {
        using var inSwap = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        Task? writer = null;
        int seen = 0;
        SharedRead.BeforeOpen.Value = p =>
        {
            if (!Same(p, target) || Interlocked.Exchange(ref seen, 1) == 1) return;
            using (ExecutionContext.SuppressFlow())
                writer = Task.Run(() =>
                {
                    AtomicFile.BeforeSwap.Value = q => { if (Same(q, target)) using (Enter(target, phase)) { inSwap.Set(); done.Wait(Limit); } };
                    Recommit(target);
                });
            Assert.True(inSwap.Wait(Limit), "the commit did not reach its swap");
        };
        try { return read(); }
        finally
        {
            SharedRead.BeforeOpen.Value = null;
            done.Set();
            Assert.True(writer?.Wait(Limit) ?? false, "the commit did not run");
        }
    }

    // SESSION ROW: a records read started inside another call's commit of the enabled patch, which holds it as
    // File.Replace's first phase does, refuses with the mid-call sentence naming the patch and is marked refused.
    [Fact]
    public void ARecordsReadInsideACommitOfThePatchRefusesMidCall()
    {
        var path = Patch();
        Assert.True(Answered(Read()));

        var (text, refused) = ReadInsideCommit(path, Phase.Held, () => Recommit(path), () => TypedAnswerTests.Answer(Read));

        Assert.True(refused, text);
        Assert.Contains($"'HcRdsLive.esp' {Changed}", text);
        Assert.DoesNotContain("failed unexpectedly", text);
    }

    // NOT-FOUND FORM: the read's stamp check passed, then the commit renamed the patch away under its open.
    [Fact]
    public void ARecordsReadWhoseOpenFindsThePatchAbsentInsideACommitRefusesMidCall()
    {
        var path = Patch();
        Assert.True(Answered(Read()));

        var (text, refused) = ReadMeetingCommit(path, Phase.Absent, () => TypedAnswerTests.Answer(Read));

        Assert.True(refused, text);
        Assert.Contains($"'HcRdsLive.esp' {Changed}", text);
        Assert.DoesNotContain("FileNotFound", text);
    }

    // COLLECT-MODE SCAN: a type scan over the order refuses whole, with no row blaming another program.
    [Fact]
    public void ATypeScanInsideACommitOfThePatchRefusesWhole()
    {
        var path = Patch();
        string Scan() => RecordsTools.Records(_svc, types: new[] { "WEAP" });
        Assert.True(Answered(Scan()));

        var (text, refused) = ReadInsideCommit(path, Phase.Held, () => Recommit(path), () => TypedAnswerTests.Answer(Scan));

        Assert.True(refused, text);
        Assert.Contains($"'HcRdsLive.esp' {Changed}", text);
        Assert.DoesNotContain("another program", text);
    }

    // PATH-OPENED ROW: a read of the patch as an off-order pole (not in the order) inside a commit of it.
    [Fact]
    public void AnOffOrderPoleReadInsideACommitOfThePatchRefusesMidCall()
    {
        var path = Patch(enable: false);
        string Pole() => RecordsTools.Records(_svc, formids: new[] { _fid },
            source: JsonDocument.Parse(JsonSerializer.Serialize(new { file = path })).RootElement.Clone());
        Assert.True(Answered(Pole()));

        var (text, refused) = ReadInsideCommit(path, Phase.Held, () => Recommit(path), () => TypedAnswerTests.Answer(Pole));

        Assert.True(refused, text);
        Assert.Contains($"'HcRdsLive.esp' {Changed}", text);
    }

    // LOOSE ROW, mesh: a nif_inspect of a loose mesh inside a commit of that mesh (nif_set's final step).
    [Fact]
    public void ANifInspectInsideACommitOfTheMeshRefusesMidCall()
    {
        var mesh = Path.Combine(_mo2.ModsDir, "MeshMod", "meshes", "hcrds.nif");
        Directory.CreateDirectory(Path.GetDirectoryName(mesh)!);
        File.WriteAllBytes(mesh, NifInspectFixtures.BuildSyntheticSe());

        var (text, refused) = ReadInsideCommit(mesh, Phase.Held, () => Recommit(mesh),
            () => TypedAnswerTests.Answer(() => NifTools.NifInspect(_svc, paths: new[] { mesh })));

        Assert.True(refused, text);
        Assert.Contains($"'hcrds.nif' {Changed}", text);
    }

    // LOOSE ROW, .seq: the dialogue check's .seq read inside a commit of that .seq (write_seq's final step) folds its
    // failure into a note, and the call still refuses whole.
    [Fact]
    public void ADialogueSeqReadInsideACommitOfTheSeqRefusesTheCall()
    {
        using var world = new SeqStalenessLintFixture();
        string? why = ReadInsideCommit(world.OkSeq, Phase.Held, () => Recommit(world.OkSeq), () =>
        {
            using var call = MidCallChange.Begin();
            world.Lint(world.Ok);
            return call.Settle();
        });
        Assert.Equal(new LoadOrderChangedMidCallException("HcDvSeqOk.seq").Message, why);
    }

    // ARCHIVE ROW: an archive read opened inside a bsa_repack commit of that archive.
    [Fact]
    public void AnArchiveReadInsideARepackOfItRefusesTheCall()
    {
        var target = Path.Combine(_mo2.Root, "HcRds.bsa");
        var body = BsaBuilder.Bytes("OLD", 64);
        File.WriteAllBytes(target, BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames,
            new[] { ("meshes", new[] { ("a.nif", body) }) }));
        var packed = BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames,
            new[] { ("meshes", new[] { ("a.nif", BsaBuilder.Bytes("NEW", 64)) }) });
        var src = Path.Combine(_mo2.Root, "src", "meshes");
        Directory.CreateDirectory(src);
        File.WriteAllBytes(Path.Combine(src, "a.nif"), body);

        string? why = ReadInsideCommit(target, Phase.Held, () =>
        {
            var r = BsaArchive.Pack("bsarch.exe", Path.GetDirectoryName(src)!, target, "-sse", compress: false,
                packer: (_, _, tmp, _, _, _) => { File.WriteAllBytes(tmp, packed); return (0, "", "", null); });
            Assert.True(r.Success, r.Raw);
        }, () =>
        {
            using var call = MidCallChange.Begin();
            try { using var s = SharedRead.Archive(target).Files.Single().AsStream(); }
            catch (Exception) { /* the lane's own handling; the mark decides the call */ }
            return call.Settle();
        });
        Assert.Equal(new LoadOrderChangedMidCallException("HcRds.bsa").Message, why);
    }

    // A commit that started and ended after the read's mark, then an open that fails: the file changed under the read.
    [Fact]
    public void AnOpenThatFailsAfterACommitEndedSinceItsMarkRefuses()
    {
        var path = Path.Combine(_mo2.Root, "HcRdsDone.esp");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        FileStream? held = null;
        SharedRead.BeforeOpen.Value = p =>
        {
            if (held is not null || !Same(p, path)) return;
            using (ExecutionContext.SuppressFlow()) Task.Run(() => Recommit(path)).Wait(Limit);
            held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete);
        };
        try
        {
            using var call = MidCallChange.Begin();
            Assert.Throws<LoadOrderChangedMidCallException>(() => SharedRead.AllBytes(path));
            Assert.Equal(new LoadOrderChangedMidCallException("HcRdsDone.esp").Message, call.Settle());
        }
        finally { SharedRead.BeforeOpen.Value = null; held?.Dispose(); }
    }

    /// <summary>Read a new file <paramref name="name"/> through the door in a call, its mark taken inside a commit of it;
    /// the open goes ahead under a stand-in holder as that commit ends, between its two count steps, or after it ended.</summary>
    (Exception? Thrown, string? Why) OpenMarkedInsideCommit(string name, bool asItEnds)
    {
        var path = Path.Combine(_mo2.Root, name);
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        using var marked = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        var caller = ExecutionContext.Capture()!;
        (Exception?, string?) result = default;
        Task? reader = null;
        void OpenHeld()
        {
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete))
            {
                go.Set();
                Assert.True(reader!.Wait(Limit), "the read did not finish");
            }
        }
        Task writer;
        using (ExecutionContext.SuppressFlow())
            writer = Task.Run(() =>
            {
                AtomicFile.BeforeSwap.Value = p =>
                {
                    if (!Same(p, path) || reader is not null) return;
                    using (ExecutionContext.SuppressFlow())
                        reader = Task.Run(() => ExecutionContext.Run(caller, _ =>
                        {
                            SharedRead.BeforeOpen.Value = q => { if (Same(q, path)) { marked.Set(); go.Wait(Limit); } };
                            using var call = MidCallChange.Begin();
                            var thrown = Record.Exception(() => SharedRead.AllBytes(path));
                            result = (thrown, call.Settle());
                        }, null));
                    Assert.True(marked.Wait(Limit), "the read took no mark");
                };
                if (asItEnds) AtomicFile.Leaving.Value = () => { if (reader is not null) OpenHeld(); };
                Recommit(path);
            });
        Assert.True(writer.Wait(Limit), "the commit did not finish");
        if (!asItEnds) OpenHeld();
        return result;
    }

    // SWAP COUNT, as the commit ends: an open marked inside a commit that fails between the commit's two count steps
    // refuses mid-call, not raw.
    [Fact]
    public void AnOpenMarkedInsideACommitThatFailsAsItEndsRefuses()
    {
        var (thrown, why) = OpenMarkedInsideCommit("HcRdsLeave.esp", asItEnds: true);
        Assert.IsType<LoadOrderChangedMidCallException>(thrown);
        Assert.Equal(new LoadOrderChangedMidCallException("HcRdsLeave.esp").Message, why);
    }

    // SWAP COUNT, after the commit: an open marked inside a commit that fails once that commit has ended refuses
    // mid-call; the commit's end alone moved the count since the mark.
    [Fact]
    public void AnOpenMarkedInsideACommitThatFailsAfterItEndedRefuses()
    {
        var (thrown, why) = OpenMarkedInsideCommit("HcRdsAfter.esp", asItEnds: false);
        Assert.IsType<LoadOrderChangedMidCallException>(thrown);
        Assert.Equal(new LoadOrderChangedMidCallException("HcRdsAfter.esp").Message, why);
    }

    // OWN WRITE: a call that wrote the file, meeting another call's commit of it on a later open, is not marked, so
    // the light offer's read after the gate still only drops its line.
    [Fact]
    public void AnOpenInsideACommitOfAFileTheCallWroteIsNotMarked()
    {
        var path = Path.Combine(_mo2.Root, "HcRdsOwn.esp");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        using var call = MidCallChange.Begin();
        MidCallChange.AfterCommit(path);

        var threw = ReadInsideCommit(path, Phase.Held, () => Recommit(path), () =>
        {
            try { SharedRead.AllBytes(path); return false; }
            catch (LoadOrderChangedMidCallException) { return true; }
        });

        Assert.True(threw);
        Assert.Null(call.Settle());
    }

    // OWN PROBE: a write whose same-bytes probe opens its target inside another call's commit of it lands, and its call
    // answers.
    [Fact]
    public void AWriteWhoseProbeMeetsAnotherCommitLandsAndAnswers()
    {
        var path = Path.Combine(_mo2.Root, "HcRdsProbe.pex");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        using var inSwap = new ManualResetEventSlim();
        using var probed = new ManualResetEventSlim();
        Task other;
        using (ExecutionContext.SuppressFlow())
            other = Task.Run(() =>
            {
                AtomicFile.BeforeSwap.Value = p => { if (Same(p, path)) using (Enter(path, Phase.Held)) { inSwap.Set(); probed.Wait(Limit); } };
                File.WriteAllBytes(path + ".other", new byte[] { 9 });   // a staged copy of its own, not the write's
                AtomicFile.Commit(path + ".other", path);
            });
        Assert.True(inSwap.Wait(Limit), "the other commit did not reach its swap");
        AtomicFile.BeforeSwap.Value = p => { if (Same(p, path)) { probed.Set(); Assert.True(other.Wait(Limit), "the other commit did not finish"); } };
        try
        {
            using var call = MidCallChange.Begin();
            Assert.Equal(PriorFile.Replaced, AtomicFile.WriteAllBytes(path, new byte[] { 4, 5 }));
            Assert.Null(call.Settle());
        }
        finally { AtomicFile.BeforeSwap.Value = null; probed.Set(); }
        Assert.Equal(new byte[] { 4, 5 }, File.ReadAllBytes(path));
    }

    // OWN PROBE, write_seq: the same-bytes check (SameBytesOnDisk) inside another call's commit of the .seq answers
    // not the same and leaves the call unmarked.
    [Fact]
    public void ASameBytesCheckInsideAnotherCommitIsNotAChange()
    {
        var path = Path.Combine(_mo2.Root, "HcRdsProbe.seq");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        var (same, why) = ReadInsideCommit(path, Phase.Held, () => Recommit(path), () =>
        {
            using var call = MidCallChange.Begin();
            return (AtomicFile.HoldsBytes(path, new byte[] { 1, 2, 3 }), call.Settle());
        });
        Assert.False(same);
        Assert.Null(why);
    }

    // A foreign holder taken after the read's check, with no in-process commit overlapping the open, is another
    // program holding the file, not a change mid-call (#1541).
    [Fact]
    public void AForeignHolderAfterTheCheckIsNamedHeldNotMidCall()
    {
        var path = Patch();
        Assert.True(Answered(Read()));
        FileStream? held = null;
        MidCallChange.BeforeCheck.Value = name =>
        {
            if (held is null && name.Equals("HcRdsLive.esp", StringComparison.OrdinalIgnoreCase))
                held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete);
        };
        string text;
        try { text = Read(); }
        finally { MidCallChange.BeforeCheck.Value = null; held?.Dispose(); }
        Assert.Equal("error: " + new FileHeldOpenException(path, new IOException()).Message, text);
        Assert.DoesNotContain(Changed, text);
    }

    // LOAD ROW: tool-level reads of the enabled patch beside tool-level into= writes into it; every read answers or
    // refuses mid-call, never a raw failure. HC_RDS_N sets the rounds (four reads each), HC_RDS_OUT a file for the counts.
    [Fact]
    public void ReadsBesideIntoWritesAnswerOrRefuseMidCall()
    {
        Patch();
        var n = int.TryParse(Environment.GetEnvironmentVariable("HC_RDS_N"), out var v) ? v : 100;
        var kinds = new ConcurrentDictionary<string, int>();
        var refusedWrites = new ConcurrentBag<string>();
        for (int i = 0; i < n; i++)
        {
            using var barrier = new Barrier(2);
            var dmg = (100 + i % 50).ToString();
            var tW = Task.Run(() => { barrier.SignalAndWait(); return ApplyTools.Apply(_svc, ops: Ops(dmg), into: "HcRdsLive"); });
            var tR = Task.Run(() =>
            {
                barrier.SignalAndWait();
                for (int k = 0; k < 4; k++)
                {
                    var a = Read();
                    kinds.AddOrUpdate(a.Contains(Changed) ? "mid-call" : Answered(a) ? "answered" : a,
                        1, (_, c) => c + 1);
                }
            });
            var w = tW.GetAwaiter().GetResult();
            tR.GetAwaiter().GetResult();
            if (!Answered(w)) refusedWrites.Add(w);
        }
        var counts = $"rounds={n} answered={kinds.GetValueOrDefault("answered")} mid-call={kinds.GetValueOrDefault("mid-call")} " +
                     $"other={kinds.Where(k => k.Key is not ("answered" or "mid-call")).Sum(k => k.Value)} writes-refused={refusedWrites.Count}";
        if (Environment.GetEnvironmentVariable("HC_RDS_OUT") is { } outFile) File.AppendAllText(outFile, counts + "\n");
        Assert.True(kinds.Keys.All(k => k is "answered" or "mid-call"), counts + "\n" + string.Join("\n", kinds.Keys));
    }

    sealed class Undo(Action undo) : IDisposable { public void Dispose() => undo(); }
}
