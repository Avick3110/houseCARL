using HousecarlCore;
using HousecarlMcp;
using Mutagen.Bethesda.Plugins;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>The near-miss sentence for a legal <c>editorid =</c> that matched nothing: the winner lane filters on
/// the winner's body, so a name a losing copy carries reads as a clean zero. One sentence when the order holds
/// such a record, nothing at all when it does not (#669).</summary>
[Collection("records")]
[Trait("tier", "integration")]
public sealed class WhereNearMissTests : RecordsTestBase
{
    public WhereNearMissTests(RecordsFixture f) : base(f) { }

    [Fact]
    public void ARenamedRecordNamesTheLosingCopyAndTheWinnersOwnEditorId()
    {
        var r = RecordsTools.Records(Svc, types: new[] { "ARMO" },
                                     where: new[] { $"editorid = {RecordsWorld.RenamedArmorOldEid}" });
        Assert.Contains("near miss", r);
        Assert.Contains(W.MasterName, r);                              // the plugin whose losing copy carries the name asked for
        Assert.Contains(W.OverrideName, r);                            // the winner
        Assert.Contains(RecordsWorld.RenamedArmorNewEid, r);           // the name that WOULD match
        Assert.Contains(Fid(W.RenamedArmor), r);
    }

    [Fact]
    public void AnEditoridNoPluginCarriesGetsNoSentence_ThePlainZeroRowResultStands()
    {
        var r = RecordsTools.Records(Svc, types: new[] { "ARMO" }, where: new[] { "editorid = HcRecNoSuchArmorAnywhere" });
        Assert.DoesNotContain("near miss", r);
    }

    [Fact]
    public void AMatchingScanIsUntouched_TheHintOnlyRunsOnZeroRows()
    {
        var r = RecordsTools.Records(Svc, types: new[] { "ARMO" },
                                     where: new[] { $"editorid = {RecordsWorld.RenamedArmorNewEid}" });
        Assert.DoesNotContain("near miss", r);
        Assert.Contains(RecordsWorld.RenamedArmorNewEid, r);
    }

    /// <summary>Was AContainsTermGetsNoSentence: any un-negated EditorID term is the same one cause (#1470).</summary>
    [Theory]
    [InlineData("contains OldNa")]
    [InlineData("startswith HcRecArmoOld")]
    [InlineData("in [HcRecArmoOldName, HcRecNoSuchArmorAnywhere]")]
    public void AWidenedEditorIdTermNamesTheLosingCopyAndTheWinnersOwnEditorId(string term)
    {
        var r = RecordsTools.Records(Svc, types: new[] { "ARMO" }, where: new[] { $"editorid {term}" });
        Assert.Contains("near miss", r);
        Assert.Contains($"carries '{RecordsWorld.RenamedArmorOldEid}'", r);
        Assert.Contains(RecordsWorld.RenamedArmorNewEid, r);
        Assert.Contains(Fid(W.RenamedArmor), r);
    }

    /// <summary>The losing copy passes both terms and the winner fails the first, yet a negated term is not a name
    /// to look for, so the set is not the hint's shape.</summary>
    [Fact]
    public void ANegatedEditorIdTermGetsNoSentence_ItIsNotANameToLookFor()
    {
        var r = RecordsTools.Records(Svc, types: new[] { "ARMO" },
                                     where: new[] { "editorid startswith HcRecArmoOld", "editorid not contains Winner" });
        Assert.Contains("0 match", r);
        Assert.DoesNotContain("near miss", r);
    }

    [Fact]
    public void AWinnerThatDroppedTheEditorIdGetsTheFormIdRemedy_NotAskForThatName()
    {
        var r = RecordsTools.Records(Svc, types: new[] { "ARMO" },
                                     where: new[] { $"editorid = {RecordsWorld.DroppedEidArmorOldEid}" });
        Assert.Contains("near miss", r);
        Assert.Contains("NO EditorID", r);
        Assert.Contains("ask by FormID", r);
        Assert.Contains(Fid(W.DroppedEidArmor), r);
        Assert.DoesNotContain("names it", r);          // there is no name to re-ask for
    }

    // ---- the gate: only where the sentence's one cause is the only cause ---------------------------

    [Fact]
    public void ASecondPredicateGetsNoSentence_TheZeroHasAnotherCandidateCause()
    {
        var r = RecordsTools.Records(Svc, types: new[] { "ARMO" },
                                     where: new[] { $"editorid = {RecordsWorld.RenamedArmorOldEid}", "Value > 9000" });
        Assert.DoesNotContain("near miss", r);
    }

    [Fact]
    public void AFormidSetGetsNoSentence_TheCallerAskedAboutNamedRecords()
    {
        var r = RecordsTools.Records(Svc, formids: new[] { Fid(W.Armor) },
                                     where: new[] { $"editorid = {RecordsWorld.RenamedArmorOldEid}" });
        Assert.DoesNotContain("near miss", r);
    }

    [Fact]
    public void ConflictsOnlyGetsNoSentence_TheZeroCouldBeTheDepthFilter()
    {
        var r = RecordsTools.Records(Svc, types: new[] { "ARMO" }, conflicts_only: true,
                                     where: new[] { $"editorid = {RecordsWorld.RenamedArmorOldEid}" });
        Assert.DoesNotContain("near miss", r);
    }

    [Fact]
    public void AReferencesFilterGetsNoSentence_TheZeroCouldBeTheLinkFilter()
    {
        var r = RecordsTools.Records(Svc, types: new[] { "ARMO" }, references: new[] { Fid(W.MgefA) },
                                     where: new[] { $"editorid = {RecordsWorld.RenamedArmorOldEid}" });
        Assert.DoesNotContain("near miss", r);
    }

    [Fact]
    public void AReferencesNoneFilterGetsNoSentence_TheZeroCouldBeTheExclusion()
    {
        var r = RecordsTools.Records(Svc, types: new[] { "ARMO" }, references: new[] { "!" + Fid(W.MgefA) },
                                     where: new[] { $"editorid = {RecordsWorld.RenamedArmorOldEid}" });
        Assert.DoesNotContain("near miss", r);
    }

    [Fact]
    public void AnAggregateGetsNoSentence_TheGroupedAnswerCarriesNoScanNoteRow()
    {
        var r = RecordsTools.Records(Svc, types: new[] { "ARMO" },
                                     where: new[] { $"editorid = {RecordsWorld.RenamedArmorOldEid}" },
                                     project: new RecordsTools.RecordsProject { form = "aggregate", group_by = "winner" });
        Assert.DoesNotContain("near miss", r);
    }

    // ---- the scoped lane: where= judged the scoped copy, and the winner carries the name (#1470) ----------

    string Scoped(string[] where, string? whereSource = null, string? format = null, bool definedIn = false) =>
        RecordsTools.Records(Svc, plugins: new RecordsTools.RecordsScope { names = new[] { W.MasterName }, defined_in = definedIn },
                             types: new[] { "ARMO" }, where: where, where_source: whereSource, format: format);

    /// <summary>Was APluginScopeGetsNoSentence: the winner's name on a scoped scan is the near miss.</summary>
    [Theory]
    [InlineData("editorid = HcRecArmoWinnerName")]
    [InlineData("editorid startswith HcRecArmoWinner")]
    [InlineData("editorid contains WinnerNa")]
    [InlineData("editorid startswith HcRecArmo", "editorid contains Winner")]
    public void AScopedScanOnTheWinnersNameNamesBothNamesTheFormIdAndWhereSource(params string[] where)
    {
        var r = Scoped(where);
        Assert.Contains("0 match", r);
        Assert.Contains("near miss", r);
        Assert.Contains($"'{RecordsWorld.RenamedArmorOldEid}' → '{RecordsWorld.RenamedArmorNewEid}' at {Fid(W.RenamedArmor)}", r);
        Assert.Contains("where_source=\"winner\"", r);
    }

    [Fact]
    public void AScopedScanWithNoTypesGetsTheSameSentence() =>
        Assert.Contains(Fid(W.RenamedArmor), RecordsTools.Records(Svc, plugins: new RecordsTools.RecordsScope { names = new[] { W.MasterName } },
                                                                  where: new[] { $"editorid = {RecordsWorld.RenamedArmorNewEid}" }));

    [Fact]
    public void AScopedDefinedInScanGetsTheSameSentence() =>
        Assert.Contains(Fid(W.RenamedArmor), Scoped(new[] { "editorid startswith HcRecArmoWinner" }, definedIn: true));

    [Theory]
    [InlineData("json")]
    [InlineData("dense")]
    public void AScopedSentenceRidesTheJsonAndDenseNotes(string format)
    {
        var r = Scoped(new[] { "editorid startswith HcRecArmoWinner" }, format: format);
        Assert.Contains("near miss", r);
        Assert.Contains(Fid(W.RenamedArmor), r);
    }

    [Fact]
    public void AScopedScanWithANonEditorIdTermGetsNoSentence() =>
        Assert.DoesNotContain("near miss", Scoped(new[] { "editorid startswith HcRecArmoWinner", "Value > 9000" }));

    [Fact]
    public void AScopedScanNoWinnerNamesGetsNoSentence() =>
        Assert.DoesNotContain("near miss", Scoped(new[] { "editorid = HcRecNoSuchArmorAnywhere" }));

    [Fact]
    public void AScopedScanAlreadyOnTheWinnerGetsNoScopedSentence() =>
        Assert.DoesNotContain("near miss", Scoped(new[] { $"editorid = {RecordsWorld.RenamedArmorOldEid}" }, whereSource: "winner"));

    // ---- the scoped look's reads: candidates in scan order, each winner group walked once ----------------

    string? ScopedLook(FormKey[] candidates, params string[] passing)
    {
        var pin = Svc.CapturePin();
        var missed = candidates.Select(fk => (fk, (string?)null, W.MasterName, pin.View.ResolveWinner(fk)!.Value.WinnerPlugin)).ToList();
        return EditorIdNearMiss.ScopedSentence(pin.Resolver, pin.View, missed, eid => passing.Contains(eid));
    }

    /// <summary>The second candidate's winner sits in another group, which a look that already has its answer never walks.</summary>
    [Fact]
    public void AScopedLookWhoseFirstCandidatePassesReadsNoOtherWinnerGroup()
    {
        int before = Svc.Counters.GroupReads.GetValueOrDefault((W.OverrideName, "Weapons"));
        var sentence = ScopedLook(new[] { W.RenamedArmor, W.Weapons[0] }, RecordsWorld.RenamedArmorNewEid);
        Assert.Contains(Fid(W.RenamedArmor), sentence);
        Assert.Equal(before, Svc.Counters.GroupReads.GetValueOrDefault((W.OverrideName, "Weapons")));
    }

    [Fact]
    public void AScopedCopyWithNoEditorIdIsWordedAsHavingNone_NotQuotedAsAName()
    {
        var sentence = ScopedLook(new[] { W.RenamedArmor }, RecordsWorld.RenamedArmorNewEid);
        Assert.Contains($"NO EditorID → '{RecordsWorld.RenamedArmorNewEid}'", sentence);
        Assert.DoesNotContain("<none>", sentence);
    }

    /// <summary>The armor group is walked before the weapon group, yet the weapon is earlier in scan order, so it is the example.</summary>
    [Fact]
    public void AScopedLookNamesTheFirstPassingCandidateInScanOrder_NotTheFirstWalked()
    {
        var sentence = ScopedLook(new[] { W.DroppedEidArmor, W.Weapons[0], W.RenamedArmor }, "HcRecW0", RecordsWorld.RenamedArmorNewEid);
        Assert.Contains(Fid(W.Weapons[0]), sentence);
        Assert.DoesNotContain(Fid(W.RenamedArmor), sentence);
    }
}
