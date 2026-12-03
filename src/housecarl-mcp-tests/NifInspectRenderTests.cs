using System.Text.RegularExpressions;
using HousecarlCore;
using Xunit;
using static HousecarlMcpTests.NifInspectFixtures;

namespace HousecarlMcpTests;

/// <summary>NifWire.Render, the housecarl_nif_inspect response: alarms before errors, the provider chain on the error
/// path, a mesh whole or not at all, unknown and unrecognized input stated, and the shader section, slot names
/// and every decline reaching the wire rather than only the data model.</summary>
[Trait("tier", "unit")]
public sealed class NifInspectRenderTests
{
    static readonly string[] SummaryOnly = System.Array.Empty<string>();
    static readonly string[] ShaderOnly = { "shader" };
    static readonly string[] ShaderPathsShapes = { "shader", "paths", "shapes" };

    static readonly NifInspect SkMesh = NifService.Inspect(BuildSyntheticSe()).Inspect!;
    static readonly NifInspect Fo4Mesh = NifService.Inspect(BuildSyntheticSe(streamVersion: 130)).Inspect!;
    static readonly NifInspect EffectMesh = NifService.Inspect(BuildSyntheticEffectShader()).Inspect!;

    static string Fo4Render => Render(FakeData(Fo4Mesh, null), ShaderPathsShapes);

    // probe: "success render carries winner + version + SE flag + shape names"
    [Theory]
    [InlineData("read from: \"ModA\" (loose)")]
    [InlineData("20.2.0.7")]
    [InlineData("[Skyrim SE]")]
    [InlineData("Shape0")]
    public void ASuccessRenderCarriesWinnerVersionSeFlagAndShapeNames(string expected)
        => Assert.Contains(expected, Render(FakeData(FakeInspect(3, 1, false), null), SummaryOnly));

    static string AbsentWithBsaFailure => Render(
        FakeData(null, "ABSENT — no active mod or BSA provides this mesh path.", bsaFailures: new[] { "Bad.bsa (loaded by P.esp): truncated" }),
        SummaryOnly);

    // probe: "the read-failure alarm renders BEFORE the ABSENT error (a Q3 alarm can't be buried)"
    [Fact]
    public void TheReadFailureAlarmRendersBeforeTheAbsentError()
    {
        var text = AbsentWithBsaFailure;
        int alarm = text.IndexOf("could NOT be read", StringComparison.Ordinal);
        Assert.True(alarm >= 0, text);
        Assert.True(alarm < text.IndexOf("ABSENT", StringComparison.Ordinal), text);
    }

    // probe: "the error path still shows the winner→loser provider chain, each name inside the delimiter source_provider= takes"
    [Fact]
    public void TheErrorPathStillShowsTheWinnerToLoserProviderChain()
        => Assert.Contains("\"ModA\" (loose) > \"Base.bsa\" (BSA)", AbsentWithBsaFailure);

    // probe: "ambiguity is surfaced as a note"
    [Fact]
    public void AmbiguityIsSurfacedAsANote()
        => Assert.Contains("more than one source", Render(FakeData(FakeInspect(1, 0, false), null, ambiguous: true), SummaryOnly));

    static readonly string[] Bones = { "NPC Pelvis [Pelv]", "NPC Spine [Spn0]", "NPC L Thigh [LThg]" };

    /// <summary>Every shape skinned to <see cref="Bones"/>.</summary>
    static NifInspect Skinned(int shapes)
    {
        var m = FakeInspect(shapes, 0, false);
        return m with { Shapes = m.Shapes.Select(s => s with { Bones = Bones }).ToList() };
    }

    /// <summary>A mesh far wider than the cap: the page carries it whole or not at all, never a section or a shape
    /// cut inside it, and the sections that did not start are not counted inside it either. Swept over caps so a
    /// change in what the response reserves cannot move the case out from under the test.</summary>
    [Fact]
    public void AMeshIsOnThePageWholeOrNotAtAll()
    {
        var data = FakeData(FakeInspect(40, 40, false, partsPerShape: 6), null);
        string[] sections = { "shapes", "partitions", "nodes", "strings" };
        var whole = Render(data, sections);
        for (int cap = 400; cap <= whole.Length + 600; cap += 100)
        {
            var text = Render(data, sections, cap: cap);
            Assert.DoesNotContain(" more omitted at max_chars", text);
            Assert.DoesNotContain("requested section(s) omitted", text);
            if (text.Contains("read from:")) Assert.Equal(whole, text);
            else Assert.DoesNotContain("--- ", text);
        }
    }

    /// <summary>The summary-only block's lists are part of the mesh too: a block-type list wider than the cap is not
    /// clamped inside the line, the mesh goes over whole with the max_chars that shows it.</summary>
    [Fact]
    public void ASummaryWhoseListsDoNotFitIsOversizeNotClamped()
    {
        var m = FakeInspect(200, 0, false);
        m = m with { BlockTypes = Enumerable.Range(0, 200).Select(i => new NifBlockTypeCount("BSSomeLongBlockTypeName" + i, 1)).ToList() };
        var text = Render(FakeData(m, null), SummaryOnly, cap: 2_000);

        Assert.DoesNotContain("more omitted at max_chars", text);
        Assert.DoesNotContain("blocks:", text);
        var needed = int.Parse(Regex.Match(text, @"whole budget; raise max_chars to at least (\d+)").Groups[1].Value);
        Assert.Contains("BSSomeLongBlockTypeName199 x1", Render(FakeData(m, null), SummaryOnly, cap: needed));
    }

    /// <summary>Aaron's pick (Q1, 2026-12-01): shapes carries each skinned shape's bone COUNT, not the names, which were
    /// half of every skinned mesh's shapes text; sections=bones still lists the names, and the file's sections text
    /// is the text answer's.</summary>
    [Fact]
    public void ShapesCarriesTheBoneCountAndTheBonesSectionTheNames()
    {
        var data = FakeData(Skinned(2), null);
        var shapes = Render(data, new[] { "shapes" });
        var bones = Render(data, new[] { "bones" });

        Assert.Equal(2, Regex.Matches(shapes, "^    bones: 3$", RegexOptions.Multiline).Count);
        Assert.DoesNotContain("NPC Spine [Spn0]", shapes);
        Assert.Contains("'Shape0': NPC Pelvis [Pelv], NPC Spine [Spn0], NPC L Thigh [LThg]", bones);
        Assert.Contains(HousecarlMcp.NifWire.SectionsText(data.Results[0], new HashSet<string> { "shapes" })!.TrimEnd('\n'), shapes);
    }

    /// <summary>The json row of a skinned mesh, the one format=json, the spill and to_file= all write, carries the
    /// text answer's shapes section: the bone count, not the names.</summary>
    [Fact]
    public void AJsonRowOfASkinnedMeshCarriesTheTextAnswersShapes()
    {
        var data = FakeData(Skinned(2), null);
        var want = new HashSet<string>(new[] { "shapes" }, StringComparer.OrdinalIgnoreCase);
        var row = HousecarlMcp.NifBatch.RowJson(new HousecarlMcp.MeshRow(data.Results[0].RelPath, false), data.Results[0], want);
        var sections = System.Text.Json.JsonDocument.Parse(row).RootElement.GetProperty("sections").GetString()!;

        Assert.Equal(2, Regex.Matches(sections, "^    bones: 3$", RegexOptions.Multiline).Count);
        Assert.DoesNotContain("NPC Spine [Spn0]", sections);
        Assert.Contains(sections.TrimEnd('\n'), Render(data, new[] { "shapes" }));
    }

    /// <summary>A shape with no skin has no bone line, not a zero count (unchanged behaviour, pinned beside the count).</summary>
    [Fact]
    public void AnUnskinnedShapeHasNoBoneLine()
        => Assert.DoesNotContain("bones:", Render(FakeData(FakeInspect(2, 0, false), null), new[] { "shapes" }));

    // probe: "HasUnknownBlocks with no named types renders 'present', not '0 type(s)'"
    [Fact]
    public void UnknownBlocksWithNoNamedTypesRenderPresent()
    {
        var text = Render(FakeData(FakeInspect(1, 0, true), null), SummaryOnly);
        Assert.Contains("unknown blocks: present", text);
        Assert.DoesNotContain("0 type(s)", text);
    }

    // probe: "an unrecognized sections= token is surfaced, never silently ignored"
    [Fact]
    public void AnUnrecognizedSectionTokenIsSurfaced()
        => Assert.Contains("unrecognized section", Render(FakeData(FakeInspect(1, 0, false), null), SummaryOnly, new[] { "bogus" }));

    // probe: "NOT-SKYRIM-RENDER — the decline is STATED in the shader section and caveated on both slot-listing sections"
    [Fact]
    public void TheSlotDeclineIsStatedInTheShaderSectionAndOnBothSlotSections()
    {
        var text = Fo4Render;
        Assert.Contains("NOT DERIVED for this block", text);
        Assert.Contains("unmodelled, not undetermined", text);
        Assert.True(Regex.Matches(text, "NOT DERIVED").Count >= 3, text);
    }

    // probe: "NOT-SKYRIM-RENDER — the lighting decline states the LAYOUT as its reason, not the library, and prints no value"
    [Fact]
    public void TheLightingDeclineStatesTheLayoutNotTheLibraryAndPrintsNoValue()
    {
        var text = Fo4Render;
        Assert.Contains("lighting values: NOT INTERPRETED for this block", text);
        Assert.Contains("this layout's stream never carried", text);
        Assert.DoesNotContain("NOT READ by this NiflySharp version", text);
        Assert.DoesNotContain("glossiness 80", text);
        Assert.DoesNotContain("glossiness 30", text);
    }

    // probe: "NOT-SKYRIM-RENDER — the decline asserts NO number about this block"
    [Fact]
    public void TheLayoutDeclineAssertsNoNumberAboutTheBlock()
    {
        var text = Fo4Render;
        Assert.DoesNotContain("constant 80", text);
        Assert.DoesNotMatch(@"glossiness is a constant \d", text);
    }

    // probe: "NOT-SKYRIM-RENDER — an ordinary Skyrim mesh carries none of that noise"
    [Fact]
    public void AnOrdinarySkyrimMeshCarriesNoDeclineNoise()
        => Assert.DoesNotContain("NOT DERIVED", Render(FakeData(SkMesh, null), ShaderPathsShapes));

    // probe: "the shader section renders: block, TYPE, layout, decoded flag names, emissive values"
    [Theory]
    [InlineData("--- shader")]
    [InlineData("BSLightingShaderProperty")]
    [InlineData("type SkinTint")]
    [InlineData("[SK layout]")]
    [InlineData("SLSF2 0x02000011")]
    [InlineData("Soft_Lighting")]
    [InlineData("emissive rgb(0.25,0.5,0.75)")]
    public void TheShaderSectionRendersBlockTypeLayoutFlagsAndEmissive(string expected)
        => Assert.Contains(expected, Render(FakeData(SkMesh, null), ShaderOnly));

    // probe: "every lighting value reaches the render with its real number, and no unread caveat is left over"
    [Fact]
    public void EveryLightingValueReachesTheRenderWithNoUnreadCaveat()
    {
        var text = Render(FakeData(SkMesh, null), ShaderOnly);
        Assert.Contains("glossiness 30", text);
        Assert.Contains("specular 1.5 rgb(1,0.5,0.25)", text);
        Assert.Contains("alpha 0.5", text);
        Assert.Contains("emissive rgb(0.25,0.5,0.75) x2.5", text);
        Assert.DoesNotContain("NOT READ by this NiflySharp version", text);
    }

    // probe: "named slots render as 'tex[N] (Name)' and an undetermined slot stays bare 'tex[N]'"
    [Fact]
    public void NamedSlotsRenderWithTheirNameAndAnUnreadSlotSaysSo()
    {
        var text = Render(FakeData(SkMesh, null), new[] { "shader", "shapes" });
        Assert.Contains("tex[2] (SoftLighting): ", text);
        Assert.Contains("tex[7] (Specular): ", text);
        Assert.Contains("tex[4] (not read): ", text);   // a Skin Tint shape holds no environment map
    }

    // probe: "the unread values are NAMED on the wire, and none of them printed as its constant"
    [Fact]
    public void UnreadLightingValuesAreNamedOnTheWireAndNoneAsItsConstant()
    {
        var text = Render(FakeData(EffectMesh, null), ShaderOnly);
        Assert.Contains("NOT READ by this NiflySharp version", text);
        Assert.Contains("glossiness", text);
        Assert.Contains("alpha", text);
        Assert.DoesNotContain("glossiness 0", text);
        Assert.DoesNotContain("alpha 1", text);
    }

    // probe: "the residual reaches the rendered flag line — an unnamed bit is stated, never silently dropped"
    [Fact]
    public void AnUnnamedBitResidualReachesTheRenderedFlagLine()
    {
        var word = NifService.DecodeFlagWord("TEST", (GappedFlags)0x1D);
        var text = Render(FakeData(FakeShaderInspect(word), null), ShaderOnly);
        Assert.Contains("TEST 0x0000001D: Beta, Combo, bit4\n", text);
        Assert.DoesNotContain("unknown bits", text);
    }

    // a word whose set bits are all unnamed lists its bitN tokens, never "(no named bit set)"
    [Fact]
    public void AWordOfOnlyUnnamedBitsListsThemByBit()
    {
        var word = NifService.DecodeFlagWord("TEST", (GappedFlags)0x10);
        var text = Render(FakeData(FakeShaderInspect(word), null), ShaderOnly);
        Assert.Contains("TEST 0x00000010: bit4\n", text);
    }

    // records and nif_inspect spell the same unnamed bit with the same token
    [Fact]
    public void RecordsAndNifInspectSpellAnUnnamedBitAlike()
    {
        var word = NifService.DecodeFlagWord("TEST", (GappedFlags)0x14);
        var leaf = ReadEngine.LeafRead.FlagsValue("Beta", new ReadEngine.FlagBits(0x14, typeof(GappedFlags)));
        var (display, _) = ReadEngine.FlagDecode(leaf);
        Assert.Equal(new[] { "Beta", "bit4" }, word.Tokens());
        Assert.Equal("Beta | bit4", display);
    }

    // named and unnamed bits render together in bit order, and Names keeps only the enum members
    [Fact]
    public void NamedAndUnnamedBitsRenderTogetherInBitOrder()
    {
        var word = NifService.DecodeFlagWord("TEST", (GappedFlags)0x16);
        var text = Render(FakeData(FakeShaderInspect(word), null), ShaderOnly);
        Assert.Contains("TEST 0x00000016: bit1, Beta, bit4\n", text);
        Assert.Equal(new[] { "Beta" }, word.Names);
    }

    // a zero flag word, common on real meshes, reads as it did before bitN
    [Fact]
    public void AZeroFlagWordReadsNoNamedBitSet()
    {
        var word = NifService.DecodeFlagWord("TEST", (GappedFlags)0);
        var text = Render(FakeData(FakeShaderInspect(word), null), ShaderOnly);
        Assert.Contains("TEST 0x00000000: (no named bit set)\n", text);
    }

    // probe: "NiAVObject flags decode by deviation from the nif.xml default + the 0x80000 bit (no invented bit-names)"
    [Theory]
    [InlineData("0x80000 clear")]
    [InlineData("vs BSTriShape default 0x8000E")]
    [InlineData("+0x4000000")]
    [InlineData("-0x80000")]
    public void NiAvObjectFlagsDecodeByDeviationFromTheNifXmlDefault(string expected)
        => Assert.Contains(expected, Render(FakeData(FakeInspect(1, 0, false), null), new[] { "shapes" }));
}
