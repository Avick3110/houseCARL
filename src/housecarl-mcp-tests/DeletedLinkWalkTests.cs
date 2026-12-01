using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using HousecarlGenerator;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>A DELETED record links to nothing (#279), in the link walker the records scan does not cover:
/// <c>ErrorCheck.Run</c>'s dangling-ref sweep. Mutagen cannot author
/// either shape, so the fixtures are written normally and patched on disk through <c>ProbeBytes</c>: the Deleted flag
/// OR-ed on, and one EPFT byte corrupted so a deleted perk's lazy parse throws. Each fixture is checked to still show
/// the pre-fix hazard (the intact body still yields its link, the corrupt one still throws), so a pass means the rule
/// held. Each test gets its own temp folder.</summary>
[Trait("tier", "integration")]
public sealed class DeletedLinkWalkTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-deleted-link-walk-" + Guid.NewGuid().ToString("N"));

    public DeletedLinkWalkTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* temp cleanup best-effort */ } }

    static PerkEntryPointModifyActorValue Effect() => new()
    {
        EntryPoint = APerkEntryPointEffect.EntryType.CalculateWeaponDamage,
        ActorValue = ActorValue.OneHanded,
        Value = 1f,
        Modification = PerkEntryPointModifyActorValue.ModificationType.AddAVMult,
    };

    static bool Throws(IMajorRecordGetter r)
    {
        try { _ = ((IFormLinkContainerGetter)r).EnumerateFormLinks().Count(); return false; }
        catch (Exception) { return true; }
    }

    // ---- the errors family: HcDlwGhost.esm on disk but not loaded, HcDlwErr.esp linking into it ----

    sealed record ErrFixture(string Path, FormKey GhostRace, FormKey LiveNpc, FormKey DeadNpc, FormKey DeadPerk);

    ErrFixture BuildErr()
    {
        var ghostPath = Path.Combine(_dir, "HcDlwGhost.esm");
        var errPath = Path.Combine(_dir, "HcDlwErr.esp");
        var ghost = new SkyrimMod(new ModKey("HcDlwGhost", ModType.Master), SkyrimRelease.SkyrimSE);
        var race = ghost.Races.AddNew(); race.EditorID = "HcDlwGhostRace";
        ghost.BeginWrite.ToPath(ghostPath).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();

        var err = new SkyrimMod(new ModKey("HcDlwErr", ModType.Plugin), SkyrimRelease.SkyrimSE);
        var live = err.Npcs.AddNew(); live.EditorID = "HcDlwLiveDangler"; live.Race.SetTo(race.FormKey);
        var dead = err.Npcs.AddNew(); dead.EditorID = "HcDlwDeadDangler"; dead.Race.SetTo(race.FormKey);
        var thrower = err.Perks.AddNew(); thrower.EditorID = "HcDlwDeadThrower";
        thrower.Effects.Add(Effect());
        err.BeginWrite.ToPath(errPath).WithLoadOrder(new ISkyrimModGetter[] { ghost }).Write();

        const uint ownIndex = 1u << 24;   // one declared master, so the plugin's own records sit at index 1
        Assert.Equal(1, ProbeBytes.CorruptEpftBytes(errPath));
        Assert.Equal(1, ProbeBytes.SetDeletedFlag(errPath, "NPC_", ownIndex | dead.FormKey.ID));
        Assert.Equal(1, ProbeBytes.SetDeletedFlag(errPath, "PERK", ownIndex | thrower.FormKey.ID));
        return new ErrFixture(errPath, race.FormKey, live.FormKey, dead.FormKey, thrower.FormKey);
    }

    static ErrorCheckResult Sweep(ErrFixture f)
    {
        using var resolver = LoadOrderResolver.Build(new[] { f.Path });
        var r = ErrorCheck.Run(resolver, null, limit: 100);
        Assert.True(r.Success, r.Error);
        return r;
    }

    // CONTROL: the deleted NPC reads as Deleted and its intact body STILL yields the ghost link; the deleted perk STILL throws
    [Fact]
    public void TheErrorsFixtureStillShowsThePreFixHazard()
    {
        var f = BuildErr();
        using var ov = SkyrimMod.CreateFromBinaryOverlay(f.Path, SkyrimRelease.SkyrimSE);
        var npc = ov.Npcs.First(n => n.FormKey == f.DeadNpc);
        Assert.True(npc.IsDeleted);
        Assert.Contains(((IFormLinkContainerGetter)npc).EnumerateFormLinks(), l => l.FormKey == f.GhostRace);
        var perk = ov.Perks.First(p => p.FormKey == f.DeadPerk);
        Assert.True(perk.IsDeleted);
        Assert.True(Throws(perk));
    }

    // CONTROL: the LIVE dangling ref is still reported (no false clean)
    [Fact]
    public void TheLiveDanglingRefIsStillReported()
    {
        var f = BuildErr();
        Assert.Contains(Sweep(f).Reports.SelectMany(p => p.Dangling), d => d.Source == f.LiveNpc && d.Target == f.GhostRace);
    }

    // SEMANTIC: the DELETED record's link is NOT reported dangling (#279)
    [Fact]
    public void ADeletedRecordsLinkIsNotReportedDangling()
    {
        var f = BuildErr();
        var r = Sweep(f);
        Assert.Equal(1, r.TotalDangling);
        Assert.DoesNotContain(r.Reports.SelectMany(p => p.Dangling), d => d.Source == f.DeadNpc);
    }

    // CRASH-CLASS: the DELETED throwing record is NOT accounted unscannable (#279)
    [Fact]
    public void ADeletedThrowingRecordIsNotUnscannableToTheSweep()
    {
        var f = BuildErr();
        var r = Sweep(f);
        Assert.Equal(0, r.TotalUnscannableRecords);
        Assert.DoesNotContain(r.Reports.SelectMany(p => p.UnscannableSamples),
            s => s.Contains(f.DeadPerk.ToString(), StringComparison.OrdinalIgnoreCase));
    }
}
