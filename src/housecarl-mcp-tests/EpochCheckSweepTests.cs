using System.Text.Json;
using HousecarlCore;
using HousecarlMcp;
using Xunit;
using static HousecarlMcpTests.CheckErrorsFixtures;

namespace HousecarlMcpTests;

/// <summary>The epoch-stamp facts of <c>CheckTextRender.RenderCheck</c> / <c>JsonWire.RenderCheck</c> and
/// <c>housecarl_records</c>. Driven on <see cref="EpochWorld"/> rather than a shared world because the off-order
/// tests need an OFF-ORDER plugin and the refusal test an ENABLED-but-unparseable one, which no other fixture
/// carries.</summary>
[Collection("epoch")]
[Trait("tier", "integration")]
public sealed class EpochCheckSweepTests
{
    readonly EpochWorld W;
    public EpochCheckSweepTests(EpochFixture f) => W = f.W;

    LoadOrderService Svc => W.Svc;

    // ---- fact E2 -----------------------------------------------------------------------------------------
    // A single successful record read's JSON render carries the capture's epoch at the document's top level.
    // Its text half is covered by RecordsListLaneTests.

    [Fact]
    public void FactE2_ASingleRecordReadsJsonRenderCarriesTheCapturesEpoch()
    {
        var current = Svc.Stats().epoch;
        var fid = $"{W.Weapon.ID:X6}:{W.Weapon.ModKey.FileName}";

        var json = RecordsTools.Records(Svc, formids: new[] { fid },
            project: new RecordsTools.RecordsProject { form = "fields", fields = new[] { "EditorID" } },
            format: "json");

        Assert.Equal(current, JsonDocument.Parse(json).RootElement.GetProperty("epoch").GetString());
    }

    // ---- fact E4 --------------------------------------------------------------------------------------
    // A successful sweep stamps the swept build and both renders carry it, for the errors family and the
    // scripts family.

    [Fact]
    public void FactE4_ASuccessfulSweepStampsTheSweptBuild_ForErrorsAndScripts()
    {
        var current = Svc.Stats().epoch;

        var errors = Svc.CheckErrors(null, 1000);
        Assert.Equal(current, errors.Epoch);
        var errText = CheckTextRender.RenderCheck(new CheckSweep(Sel("errors"), Errors: errors), 20000);
        var errJson = JsonWire.RenderCheck(new CheckSweep(Sel("errors"), Errors: errors), 20000);
        Assert.Contains($"epoch={current}", errText);
        Assert.Equal(current, ErrorsFamily(errJson).GetProperty("epoch").GetString());

        var scripts = Svc.ValidateScripts(null, 1000);
        Assert.Equal(current, scripts.Epoch);
        var scrText = CheckTextRender.RenderCheck(new CheckSweep(Sel("scripts"), Scripts: scripts), 20000);
        var scrJson = JsonWire.RenderCheck(new CheckSweep(Sel("scripts"), Scripts: scripts), 20000);
        Assert.Contains($"epoch={current}", scrText);
        Assert.Equal(current,
            JsonDocument.Parse(scrJson).RootElement.GetProperty("families").GetProperty("scripts")
                        .GetProperty("epoch").GetString());
    }

    // ---- facts E5 / E6 ----------------------------------------------------------------------------------
    // Every sweep REFUSAL is a real document carrying the stamp — the errors family's locate refusal, its
    // CORE-frame excluded-plugin refusal, and the scripts family's not-in-order refusal — in text and json, and
    // NONE carries an epoch_covers_all_inputs claim: coverage is a success-path assertion only.

    [Fact]
    public void FactE5_6_EverySweepRefusalIsAStampedRealDocument_CarryingNoCoverageClaim()
    {
        var current = Svc.Stats().epoch;

        var locate = Svc.CheckErrors(new[] { "Nope.esp" }, 1000);
        Assert.NotNull(locate.Error);
        Assert.Equal(current, locate.Epoch);
        var locateJson = JsonWire.RenderCheck(new CheckSweep(Sel("errors"), Errors: locate), 20000);
        Assert.True(locateJson.Length > 2, "the refusal rendered as an empty string");
        var locateDoc = JsonDocument.Parse(locateJson).RootElement;
        Assert.False(locateDoc.GetProperty("ok").GetBoolean());
        Assert.Equal(current, locateDoc.GetProperty("epoch").GetString());
        // Read over the WHOLE document, not its root: the key's one writer sits inside the family object, so a
        // root TryGetProperty is false whatever the refusal path does and could never fail. FactE8 reads the same
        // key back off the success path, so this negative is not vacuous.
        Assert.DoesNotContain("epoch_covers_all_inputs", locateJson);

        var excluded = Svc.CheckErrors(new[] { EpochWorld.BadName }, 1000);
        // The whole composed refusal, anchored to the plugin it names: the bare word "excluded" is emitted by
        // other refusals too and survives any rewording around it.
        Assert.Contains($"plugin '{EpochWorld.BadName}' was excluded from this session because it could not be " +
                         "parsed", excluded.Error);
        Assert.Contains("fix or remove it upstream; it cannot be checked.", excluded.Error);
        Assert.Equal(current, excluded.Epoch);
        var excludedText = CheckTextRender.RenderCheck(new CheckSweep(Sel("errors"), Errors: excluded), 20000);
        Assert.Contains($"epoch={current}", excludedText);

        var scriptsRefusal = Svc.ValidateScripts(new[] { "Nope.esp" }, 1000);
        Assert.NotNull(scriptsRefusal.Error);
        Assert.Equal(current, scriptsRefusal.Epoch);
        var scriptsText = CheckTextRender.RenderCheck(new CheckSweep(Sel("scripts"), Scripts: scriptsRefusal), 20000);
        var scriptsJson = JsonWire.RenderCheck(new CheckSweep(Sel("scripts"), Scripts: scriptsRefusal), 20000);
        Assert.Contains($"epoch={current}", scriptsText);
        Assert.Equal(current, JsonDocument.Parse(scriptsJson).RootElement.GetProperty("epoch").GetString());
    }

    // ---- fact E7 ---------------------------------------------------------------------------------------
    // An off-order sweep qualifies its text stamp with "(indexed plugins only …"; an all-indexed sweep carries
    // no qualifier.

    [Fact]
    public void FactE7_AnOffOrderSweepQualifiesItsTextStamp_AnAllIndexedSweepDoesNot()
    {
        var offOrder = Svc.CheckErrors(new[] { EpochWorld.OldName }, 1000);
        Assert.True(offOrder.Error is null && offOrder.OffOrderScanned is { Count: > 0 });
        var offOrderText = CheckTextRender.RenderCheck(new CheckSweep(Sel("errors"), Errors: offOrder), 20000);
        // The WHOLE qualifier: a prefix of it leaves the half saying what the qualifier MEANS unpinned.
        Assert.Contains("(indexed plugins only — off-order file content is outside the fingerprint)", offOrderText);

        var allIndexed = Svc.CheckErrors(null, 1000);
        var allIndexedText = CheckTextRender.RenderCheck(new CheckSweep(Sel("errors"), Errors: allIndexed), 20000);
        // The negative stays on the SHORT needle: a longer one would pass over a reworded qualifier.
        Assert.DoesNotContain("(indexed plugins only", allIndexedText);
    }

    // ---- fact E8 ---------------------------------------------------------------------------------------
    // The sweep json carries epoch_covers_all_inputs as data: false when off-order files were swept, true
    // otherwise.

    [Fact]
    public void FactE8_TheSweepJsonCarriesEpochCoverageAsData()
    {
        var offOrder = Svc.CheckErrors(new[] { EpochWorld.OldName }, 1000);
        var offOrderJson = JsonWire.RenderCheck(new CheckSweep(Sel("errors"), Errors: offOrder), 20000);
        Assert.False(ErrorsFamily(offOrderJson).GetProperty("epoch_covers_all_inputs").GetBoolean());

        var allIndexed = Svc.CheckErrors(null, 1000);
        var allIndexedJson = JsonWire.RenderCheck(new CheckSweep(Sel("errors"), Errors: allIndexed), 20000);
        Assert.True(ErrorsFamily(allIndexedJson).GetProperty("epoch_covers_all_inputs").GetBoolean());
    }

    // ---- fact E9 ---------------------------------------------------------------------------------------
    // Families that did not answer off one build tear the whole call: the response is a refusal naming both
    // epochs, with no family section and no order marker, rather than a marker from one build beside another
    // build's findings.

    [Fact]
    public void FactE9_AnOrderSeamRefusesTheWholeCall_WithNoSectionAndNoMarker()
    {
        var errors = Svc.CheckErrors(null, 1000);
        const string seam = "the load order changed while this check was running (epoch=e2-aaa when the call " +
                            "started, epoch=e2-bbb when the errors family answered) — the response would " +
                            "describe two builds. Retry the call.";
        var torn = new CheckSweep(Sel("errors"), Errors: errors, OrderSeamError: seam);

        Assert.Contains(seam, CheckTextRender.RenderCheck(torn, 20000));

        var doc = JsonDocument.Parse(JsonWire.RenderCheck(torn, 20000)).RootElement;
        Assert.Equal(seam, doc.GetProperty("error").GetProperty("text").GetString());
        Assert.False(doc.TryGetProperty("families", out _));       // no section survives a torn seam
        Assert.False(doc.TryGetProperty("order_degraded", out _)); // and no marker from a build in doubt
    }
}
