using System.Text.Json;
using HousecarlCore;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>The facegen family driven end to end over <see cref="FaceGenWorld"/>: real plugins, real loose files,
/// one assertion per class the join has to tell apart.</summary>
[Trait("tier", "integration")]
public sealed class FaceGenFamilyTests : IClassFixture<FaceGenClassFixture>
{
    readonly FaceGenWorld _w;
    public FaceGenFamilyTests(FaceGenClassFixture w) => _w = w;

    string Sweep(params string[] findings)
        => CheckTools.CheckTool(_w.Svc, findings: findings, max_chars: 60000);

    static string RowFor(string response, string editorId)
    {
        var at = response.IndexOf("'" + editorId + "'", StringComparison.Ordinal);
        Assert.True(at >= 0, $"no row for {editorId} in:\n{response}");
        var start = response.LastIndexOf('[', at);
        var end = response.IndexOf("\n\n", at, StringComparison.Ordinal);
        return response[start..(end < 0 ? response.Length : end)];
    }

    [Fact]
    public void EachMismatchShapeLandsInItsOwnClass()
    {
        var text = Sweep("facegen");
        Assert.Contains("[TINT_ABSENT]", RowFor(text, "HcFgTintAbsent"));
        Assert.Contains("[MESH_ABSENT]", RowFor(text, "HcFgMeshAbsent"));
        Assert.Contains("[BAKE_ABSENT]", RowFor(text, "HcFgBakeAbsent"));
        Assert.Contains("[SPLIT_BAKE]", RowFor(text, "HcFgSplit"));
        // A missing half a mod holds only hidden says so (#1281).
        foreach (var npc in new[] { "HcFgTintAbsent", "HcFgMeshAbsent", "HcFgBakeAbsent" })
            Assert.Contains("hidden by MO2 (skipped by MO2's VFS, by the '.mohidden' suffix) in '" + FaceGenWorld.OtherMod + "', as",
                            RowFor(text, npc));
        Assert.Contains("[STALE_BAKE]", RowFor(text, "HcFgStale"));
    }

    /// <summary>A mesh half nothing holds, hidden or not, carries no detail line.</summary>
    [Fact]
    public void AMeshAbsentRowWithNothingHiddenCarriesNoDetail()
    {
        var json = CheckTools.CheckTool(_w.Svc, findings: new[] { "facegen" }, format: "json", max_chars: 60000);
        var row = System.Text.Json.JsonDocument.Parse(json).RootElement.EnumerateObject()
            .SelectMany(Rows).Single(r => r.TryGetProperty("editorid", out var e) && e.GetString() == "HcFgMeshAbsentPlain");
        Assert.Equal("mesh_absent", row.GetProperty("class").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, row.GetProperty("detail").ValueKind);
    }

    /// <summary>Every object in the document that carries a 'class' member.</summary>
    static IEnumerable<System.Text.Json.JsonElement> Rows(System.Text.Json.JsonProperty p) => Rows(p.Value);

    static IEnumerable<System.Text.Json.JsonElement> Rows(System.Text.Json.JsonElement e)
    {
        if (e.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            if (e.TryGetProperty("class", out _)) yield return e;
            foreach (var c in e.EnumerateObject().SelectMany(Rows)) yield return c;
        }
        else if (e.ValueKind == System.Text.Json.JsonValueKind.Array)
            foreach (var c in e.EnumerateArray().SelectMany(Rows)) yield return c;
    }

    [Fact]
    public void AMatchedPairWhoseRecordAgreesIsNotReported()
        => Assert.DoesNotContain("'HcFgClean'", Sweep("facegen"), StringComparison.Ordinal);

    [Fact]
    public void AStaleRowNamesTheFacegenOwnersPluginAsThePoleAndTheFieldThatDisagrees()
    {
        var row = RowFor(Sweep("facegen"), "HcFgStale");
        Assert.Contains(FaceGenWorld.MasterName, row, StringComparison.Ordinal);
        Assert.Contains("TextureLighting", row, StringComparison.Ordinal);
    }

    [Fact]
    public void ATemplatedNpcAndOneOnARaceThatBakesNoHeadAreExcludedAndCounted()
    {
        var text = Sweep("facegen");
        Assert.DoesNotContain("'HcFgTemplated'", text, StringComparison.Ordinal);
        Assert.DoesNotContain("'HcFgBeast'", text, StringComparison.Ordinal);
        Assert.Contains("1 Template+Traits", text, StringComparison.Ordinal);
        Assert.Contains("1 on a race with no FaceGenHead flag", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePlayerAndAPresetAreNeverBakedCountedAndListedOnlyByName()
    {
        var text = Sweep("facegen");
        Assert.DoesNotContain("'HcFgCharGenPreset'", text, StringComparison.Ordinal);
        Assert.DoesNotContain(FaceGenCheck.PlayerFormKey.ToString(), text, StringComparison.Ordinal);
        Assert.Contains("never_baked=2", text, StringComparison.Ordinal);
        Assert.Contains("(1 CharGen face preset(s), 1 Player)", text, StringComparison.Ordinal);
        Assert.Contains("findings=[\"never_baked\"]", text, StringComparison.Ordinal);
        // HcFgBakeAbsent, HcFgTemplateSource, HcFgNoHeadParts and HcFgNoHeadPartsFaceData.
        Assert.Contains("bake_absent=4", text, StringComparison.Ordinal);
        Assert.Contains("usually a voice or dummy actor", RowFor(text, "HcFgNoHeadParts"));
        Assert.Contains("[BAKE_ABSENT]", RowFor(text, "HcFgNoHeadParts"));
        Assert.DoesNotContain("dummy actor", RowFor(text, "HcFgNoHeadPartsFaceData"));
        // The same kinds with a half on disk classify like any NPC.
        Assert.Contains("[TINT_ABSENT]", RowFor(text, "HcFgCharGenPresetBaked"));
        Assert.Contains("[TINT_ABSENT]", RowFor(text, "HcFgNoHeadPartsBaked"));
        Assert.Contains("[TINT_ABSENT]", RowFor(text, "HcFgTintAbsent"));
        Assert.DoesNotContain("'HcFgClean'", text, StringComparison.Ordinal);

        var named = Sweep("never_baked");
        Assert.Contains("CharGen face preset", RowFor(named, "HcFgCharGenPreset"));
        Assert.Contains("the Player", RowFor(named, "Player"));
        Assert.DoesNotContain("'HcFgNoHeadParts'", named, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(CheckTools.CheckTool(
            _w.Svc, findings: new[] { "facegen" }, format: "json", max_chars: 60000));
        var family = doc.RootElement.GetProperty("families").GetProperty("facegen");
        Assert.Equal(1, family.GetProperty("never_baked_chargen_preset").GetInt32());
        Assert.Equal(1, family.GetProperty("never_baked_player").GetInt32());
        Assert.False(family.GetProperty("never_baked_listed").GetBoolean());
        Assert.Equal(2, family.GetProperty("counts_by_class").GetProperty("never_baked").GetInt32());
        Assert.Equal(4, family.GetProperty("counts_by_class").GetProperty("bake_absent").GetInt32());

        var path = Path.Combine(_w.Root, "never-baked.jsonl");
        CheckTools.CheckTool(_w.Svc, findings: new[] { "facegen" }, to_file: path, max_chars: 60000);
        Assert.Equal(2, File.ReadAllLines(path).Skip(1).Where(l => l.Length > 0)
                            .Count(l => JsonDocument.Parse(l).RootElement.GetProperty("class").GetString() == "never_baked"));
    }

    [Fact]
    public void TheBenignFamilySplitIsCountedButNotListedUntilItsClassIsNamed()
    {
        var whole = Sweep("facegen");
        Assert.DoesNotContain("'HcFgFamily'", whole, StringComparison.Ordinal);
        Assert.Contains("family_split=1", whole, StringComparison.Ordinal);
        Assert.Contains("[FAMILY_SPLIT]", RowFor(Sweep("family_split"), "HcFgFamily"));
    }

    [Fact]
    public void AFileNoActorReadsIsInertAndAForeignIndexByteIsItsOwnClass()
    {
        var text = Sweep("facegen");
        Assert.Contains("00099999.nif", text, StringComparison.Ordinal);          // no record defines it
        Assert.Contains(FaceGenWorld.OffOrderFolder, text, StringComparison.Ordinal);
        Assert.Contains("notahexname.nif", text, StringComparison.Ordinal);
        Assert.Contains("[FOREIGN_INDEX]", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AClassTokenNarrowsTheFamilyAndAnUnknownOneIsRefusedWithTheWholeVocabulary()
    {
        var narrowed = Sweep("tint_absent");
        Assert.Contains("'HcFgTintAbsent'", narrowed, StringComparison.Ordinal);
        Assert.DoesNotContain("'HcFgSplit'", narrowed, StringComparison.Ordinal);
        Assert.Contains("'stale_bake'", Sweep("facegen_nonsense"), StringComparison.Ordinal);
    }

    [Fact]
    public void TheFamilyIsNotInTheDefaultSetAndTheResponseSpellsWhatAddsIt()
    {
        var defaulted = CheckTools.CheckTool(_w.Svc, max_chars: 60000);
        Assert.DoesNotContain("[facegen]", defaulted, StringComparison.Ordinal);
        Assert.Contains("findings=[\"facegen\"]", defaulted, StringComparison.Ordinal);
    }

    [Fact]
    public void CountsOnlyGivesTheHistogramsAndNoRows()
    {
        var counts = CheckTools.CheckTool(_w.Svc, findings: new[] { "facegen" }, counts_only: true, max_chars: 60000);
        Assert.Contains("facegen findings by class", counts, StringComparison.Ordinal);
        Assert.Contains("facegen findings by owning mod", counts, StringComparison.Ordinal);
        Assert.DoesNotContain("[STALE_BAKE]", counts, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBoundaryStatesWhatTheFamilyDoesNotClaim()
    {
        var text = Sweep("facegen");
        Assert.Contains("purple or white face", text, StringComparison.Ordinal);
        Assert.Contains("never the render", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TheJsonLaneCarriesTheSameRowsAsData()
    {
        using var doc = JsonDocument.Parse(CheckTools.CheckTool(
            _w.Svc, findings: new[] { "facegen" }, format: "json", max_chars: 60000));
        var family = doc.RootElement.GetProperty("families").GetProperty("facegen");
        Assert.True(family.GetProperty("npcs_excluded_no_facegen_race").GetInt32() == 1);
        var classes = family.GetProperty("findings").EnumerateArray()
                            .Select(r => r.GetProperty("class").GetString()).ToList();
        Assert.Contains("tint_absent", classes);
        Assert.Contains("stale_bake", classes);
        Assert.DoesNotContain("family_split", classes);
    }

    [Fact]
    public void ToFileWritesEveryFindingAsAJsonlArtifactAndRendersTheManifest()
    {
        var path = Path.Combine(_w.Root, "facegen.jsonl");
        var text = CheckTools.CheckTool(_w.Svc, findings: new[] { "facegen" }, to_file: path, max_chars: 60000);
        Assert.Contains("spilled:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("[STALE_BAKE]", text, StringComparison.Ordinal);

        var lines = File.ReadAllLines(path);
        using var manifest = JsonDocument.Parse(lines[0]);
        Assert.Equal(1, manifest.RootElement.GetProperty("housecarl_artifact").GetInt32());
        Assert.Contains("mesh_winner", manifest.RootElement.GetProperty("row_schema").EnumerateArray()
                                               .Select(e => e.GetString()));
        // Pins unchanged behaviour (#1476): every check row carries every column, so the schema is the declared list.
        Assert.Equal(16, RowSchemaAgreement.Schema(path).Count(c => !c.EndsWith('?')));
        RowSchemaAgreement.AssertAgrees(path);
        var rows = lines.Skip(1).Where(l => l.Length > 0)
                        .Select(l => JsonDocument.Parse(l).RootElement).ToList();
        Assert.All(rows, r => Assert.Equal("facegen", r.GetProperty("family").GetString()));
        Assert.Contains(rows, r => r.GetProperty("class").GetString() == "stale_bake");
        // The benign class the RESPONSE withholds is still in the file: complete findings, with the class column
        // telling them apart, and a total that matches so a consumer cannot read the omission as a cut listing.
        Assert.Contains(rows, r => r.GetProperty("class").GetString() == "family_split");
        Assert.Equal(rows.Count, manifest.RootElement.GetProperty("total").GetInt32());
    }

    [Fact]
    public void AWithheldBenignRowDoesNotMakeACompleteListingClaimTheBudgetRanOut()
    {
        var text = Sweep("facegen");
        Assert.DoesNotContain("were listed", text, StringComparison.Ordinal);
        Assert.Contains("family_split=1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ExcludeNarrowsAnUnscopedSweepAndSaysSo()
    {
        // Excluding the master drops every NPC only it touches; HcFgStale stays, because the overhaul the caller
        // kept touches it too — exclude= narrows the selection, not the judgement.
        var text = CheckTools.CheckTool(_w.Svc, findings: new[] { "facegen" },
                                        exclude: new[] { FaceGenWorld.MasterName }, max_chars: 60000);
        Assert.Contains("exclude= left out 1 plugin(s)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("'HcFgTintAbsent'", text, StringComparison.Ordinal);
        Assert.Contains("'HcFgStale'", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AnExcludeNamingNothingIsRefusedByName()
    {
        var refusal = CheckTools.CheckTool(_w.Svc, findings: new[] { "facegen" },
                                           exclude: new[] { "HcFgNoSuch.esp" }, max_chars: 60000);
        Assert.Contains("HcFgNoSuch.esp", refusal, StringComparison.Ordinal);
        Assert.Contains("not in the scope this facegen sweep would cover", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void ARecordScopeAlsoTurnsTheFileHalfOff()
    {
        var scoped = CheckTools.CheckTool(_w.Svc, findings: new[] { "facegen" },
                                          editorid_contains: "HcFgStale", max_chars: 60000);
        Assert.Contains("only on an UNSCOPED sweep", scoped, StringComparison.Ordinal);
        Assert.DoesNotContain("00099999.nif", scoped, StringComparison.Ordinal);
        Assert.DoesNotContain("notahexname.nif", scoped, StringComparison.Ordinal);
        Assert.Contains("'HcFgStale'", scoped, StringComparison.Ordinal);
    }

    [Fact]
    public void ARelativeToFilePathIsRefusedBeforeAnythingIsWritten()
    {
        var relative = "hc-facegen-" + Guid.NewGuid().ToString("N") + ".jsonl";

        var refusal = CheckTools.CheckTool(_w.Svc, findings: new[] { "facegen" }, to_file: relative);

        Assert.Contains("is not an absolute path", refusal, StringComparison.Ordinal);
        Assert.False(File.Exists(relative));
    }

    [Fact]
    public void AToFileSweepWhoseOnlyFamilyRefusedSaysWhyAndWritesNothing()
    {
        var path = Path.Combine(_w.Root, "refused.jsonl");
        var refusal = CheckTools.CheckTool(_w.Svc, findings: new[] { "facegen" },
                                           exclude: new[] { "HcFgNoSuch.esp" }, to_file: path, max_chars: 60000);
        Assert.Contains("not in the scope this facegen sweep would cover", refusal, StringComparison.Ordinal);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void AToFileSweepStatesARefusedFamilysGroundBesideTheFamiliesThatRan()
    {
        // The dialogue family refuses on cost with no seeds=; the facegen family beside it still answers, so the
        // artifact keeps its rows and the manifest render carries the refusal rather than only the boundary.
        var path = Path.Combine(_w.Root, "mixed.jsonl");
        var text = CheckTools.CheckTool(_w.Svc, findings: new[] { "facegen", "dialogue" },
                                        to_file: path, max_chars: 60000);
        Assert.Contains("spilled:", text, StringComparison.Ordinal);
        Assert.Contains("seeds=", text, StringComparison.Ordinal);
        Assert.True(File.Exists(path));
        Assert.Contains(File.ReadAllLines(path).Skip(1).Where(l => l.Length > 0),
                        l => JsonDocument.Parse(l).RootElement.GetProperty("family").GetString() == "facegen");
    }

    [Fact]
    public void TheDefaultSweepPointsAtTheSpellingThatListsTheWithheldBenignRows()
    {
        var whole = Sweep("facegen");
        Assert.Contains("are NOT listed", whole, StringComparison.Ordinal);
        Assert.Contains("findings=[\"family_split\"]", whole, StringComparison.Ordinal);
        // Named explicitly, the rows are listed and the note becomes the inference caveat instead.
        var named = Sweep("family_split");
        Assert.DoesNotContain("are NOT listed", named, StringComparison.Ordinal);
        Assert.Contains("NAME-BASED inference", named, StringComparison.Ordinal);
    }

    [Fact]
    public void AForeignIndexMeshIsNotVouchedForByACanonicalTintOfTheSameLocalId()
    {
        // facegeom\...\05<id>.nif beside facetint\...\00<id>.dds: two trees, one master folder name. The .dds is
        // not the .nif's canonical file, so the mesh is still a foreign-index bake.
        var name = "05" + _w.Npcs["HcFgMeshAbsent"].ID.ToString("X6") + ".nif";
        var text = Sweep("foreign_index");
        Assert.Contains(name, text, StringComparison.Ordinal);
    }

    [Fact]
    public void ToFileBesideCountsOnlyIsRefusedByName()
    {
        var refusal = CheckTools.CheckTool(_w.Svc, findings: new[] { "facegen" }, counts_only: true,
                                           to_file: Path.Combine(_w.Root, "never.jsonl"));
        Assert.Contains("counts_only=", refusal, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_w.Root, "never.jsonl")));
    }

    [Fact]
    public void AModFolderThatWillNotListIsNamedAndItsPairCountedApartFromOneThatShipsNoPlugin()
    {
        Assert.True(_w.UnlistedStaged, "the listing deny on " + FaceGenWorld.UnlistedMod + " did not bite on this host");

        var text = Sweep("facegen");
        Assert.Contains(BatchRender.RootFailureLead + FaceGenWorld.UnlistedMod + ":", text, StringComparison.Ordinal);
        Assert.Contains("2 clean pair(s) could NOT be tested", text, StringComparison.Ordinal);
        Assert.DoesNotContain("'HcFgUnlisted'", text, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(CheckTools.CheckTool(
            _w.Svc, findings: new[] { "facegen" }, format: "json", max_chars: 60000));
        var family = doc.RootElement.GetProperty("families").GetProperty("facegen");
        Assert.Equal(1, family.GetProperty("clean_pairs_owner_folder_unreadable").GetInt32());
        Assert.Equal(1, family.GetProperty("clean_pairs_without_comparison_pole").GetInt32());   // FgBakesOnly alone
        Assert.Contains(doc.RootElement.GetProperty("root_read_failures").EnumerateArray(),
                        e => e.GetString()!.StartsWith(FaceGenWorld.UnlistedMod + ":", StringComparison.Ordinal));
    }

    [Fact]
    public void AToFileSweepNamesTheUnlistedFolderAndTheUntestedCount()
    {
        Assert.True(_w.UnlistedStaged, "the listing deny on " + FaceGenWorld.UnlistedMod + " did not bite on this host");

        var path = Path.Combine(_w.Root, "unlisted.jsonl");
        var text = CheckTools.CheckTool(_w.Svc, findings: new[] { "facegen" }, to_file: path, max_chars: 60000);
        Assert.Contains(BatchRender.RootFailureLead + FaceGenWorld.UnlistedMod + ":", text, StringComparison.Ordinal);
        Assert.Contains("1 because the owner's folder could not be listed", text, StringComparison.Ordinal);

        using var manifest = JsonDocument.Parse(File.ReadAllLines(path)[0]);
        var note = Assert.Single(manifest.RootElement.GetProperty("notes").EnumerateArray(),
                                 n => n.GetString()!.StartsWith("facegen:", StringComparison.Ordinal)).GetString()!;
        Assert.Contains("1 because the owner's folder could not be listed", note, StringComparison.Ordinal);
        Assert.DoesNotContain("root read failures", note, StringComparison.Ordinal);   // the file carries no such list

        using var doc = JsonDocument.Parse(CheckTools.CheckTool(
            _w.Svc, findings: new[] { "facegen" }, format: "json", to_file: path, max_chars: 60000));
        Assert.Contains(doc.RootElement.GetProperty("root_read_failures").EnumerateArray(),
                        e => e.GetString()!.StartsWith(FaceGenWorld.UnlistedMod + ":", StringComparison.Ordinal));
        Assert.Contains("1 because the owner's folder could not be listed",
                        doc.RootElement.GetProperty("facegen_untested").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void APluginScopeSaysTheFileHalfOfThePopulationDidNotRun()
    {
        var scoped = CheckTools.CheckTool(_w.Svc, plugins: new[] { FaceGenWorld.OverhaulName },
                                          findings: new[] { "facegen" }, max_chars: 60000);
        Assert.Contains("only on an UNSCOPED sweep", scoped, StringComparison.Ordinal);
        Assert.DoesNotContain("00099999.nif", scoped, StringComparison.Ordinal);
        Assert.Contains("'HcFgStale'", scoped, StringComparison.Ordinal);
    }

    /// <summary>The response text above its first family section, where the build caveats are stated once.</summary>
    static string RootBlock(string text)
    {
        var at = new[] { "errors", "scripts", "facegen", "dialogue" }
            .Select(f => text.IndexOf("\n[" + f + "] ", StringComparison.Ordinal))
            .Where(i => i >= 0).DefaultIfEmpty(-1).Min();
        Assert.True(at >= 0, "no family section in the response:\n" + text);
        return text[..at];
    }

    static int ArchiveLinesNaming(string root, string archive)
        => root.Split('\n').Count(l => l.StartsWith(BatchRender.ArchiveFailureList(Array.Empty<string>()).Lead, StringComparison.Ordinal)
                                     && l.Contains(archive, StringComparison.Ordinal));

    [Fact]
    public void TheAssetBuildsWarningsAndFailedArchivesAreNamedBesideTheReadIncompleteNote()
    {
        // The staged empty sResourceArchiveList raises the discovery warning; the staged archives will not open.
        using var w = new FaceGenWorld(degradedAssets: true);
        var text = CheckTools.CheckTool(w.Svc, findings: new[] { "facegen" }, max_chars: 60000);
        var root = RootBlock(text);
        Assert.Equal(1, ArchiveLinesNaming(root, "HcFgOverhaul.bsa"));
        Assert.Contains("sResourceArchiveList", root, StringComparison.Ordinal);
        Assert.Contains("failed to read this build", text, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(CheckTools.CheckTool(
            w.Svc, findings: new[] { "facegen" }, format: "json", max_chars: 60000));
        Assert.Contains(doc.RootElement.GetProperty("archive_read_failures").EnumerateArray(),
                        e => e.GetString()!.Contains("HcFgOverhaul.bsa", StringComparison.Ordinal));
        Assert.Contains(doc.RootElement.GetProperty("warnings").EnumerateArray(),
                        e => e.GetString()!.Contains("sResourceArchiveList", StringComparison.Ordinal));
        Assert.True(doc.RootElement.GetProperty("families").GetProperty("facegen").GetProperty("read_incomplete").GetBoolean());
        w.AssertNoHandlesLeft();
    }

    [Fact]
    public void TheBuildsWarningsFailedArchivesAndRootsShareOneQuarterOfMaxChars()
    {
        using var w = new FaceGenWorld(degradedAssets: true);
        string Call(int cap, string format) => CheckTools.CheckTool(w.Svc, findings: new[] { "facegen" },
                                                                    counts_only: true, format: format, max_chars: cap);
        static List<string> Strings(JsonElement e, string name)
            => e.GetProperty(name).EnumerateArray().Select(x => x.GetString()!).ToList();
        using var whole = JsonDocument.Parse(Call(60000, "json"));
        var warnings = Strings(whole.RootElement, "warnings");
        var archives = Strings(whole.RootElement, "archive_read_failures");
        var roots = Strings(whole.RootElement, "root_read_failures");
        Assert.True(archives.Count > 1, $"the world must stage more than one failed archive; it named {archives.Count}");

        (IReadOnlyList<string> Shown, int Omitted) Shared(int c)
            => BatchRender.CaveatBlockCut(c, BatchRender.WarningList(warnings), BatchRender.ArchiveFailureList(archives),
                                          BatchRender.RootFailureList(roots))[1];
        // A cap where the one shared quarter cuts the archives that a quarter of their own would show whole.
        var cap = Enumerable.Range(1, 400).Select(i => i * 50).FirstOrDefault(c =>
            Shared(c).Omitted > 0 && BatchRender.CaveatBlockCut(c, BatchRender.ArchiveFailureList(archives))[0].Omitted == 0);
        Assert.True(cap > 0, "no max_chars in 50..20000 where the shared cut bites and a cut of its own would not");

        using var cut = JsonDocument.Parse(Call(cap, "json"));
        Assert.Equal(Shared(cap).Omitted, cut.RootElement.GetProperty("archive_read_failures_omitted").GetInt32());
        var lead = BatchRender.ArchiveFailureList(archives).Lead;
        Assert.Equal(Shared(cap).Shown.Count,
                     Call(cap, "text").Split('\n').Count(l => l.StartsWith(lead, StringComparison.Ordinal)));
        w.AssertNoHandlesLeft();
    }

    [Fact]
    public void TheJsonBuildCaveatsAreEmptyWhenASweepRanAndNullWhenNoneLooked()
    {
        using var ran = JsonDocument.Parse(CheckTools.CheckTool(
            _w.Svc, findings: new[] { "facegen" }, format: "json", max_chars: 60000));
        Assert.Equal(0, ran.RootElement.GetProperty("archive_read_failures").GetArrayLength());
        Assert.Equal(0, ran.RootElement.GetProperty("archive_read_failures_omitted").GetInt32());
        // The one warning is the unlistable enabled mod folder's BSAs going unscanned.
        var warnings = ran.RootElement.GetProperty("warnings").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Equal(_w.UnlistedStaged ? 1 : 0, warnings.Count);
        if (_w.UnlistedStaged) Assert.Contains(FaceGenWorld.UnlistedMod, warnings[0]);
        Assert.Equal(0, ran.RootElement.GetProperty("warnings_omitted").GetInt32());
        // The base world stages an unlistable mod folder, so its roots were computed and need not be empty.
        Assert.Equal(JsonValueKind.Array, ran.RootElement.GetProperty("root_read_failures").ValueKind);
        Assert.Equal(JsonValueKind.Number, ran.RootElement.GetProperty("root_read_failures_omitted").ValueKind);

        using var none = JsonDocument.Parse(CheckTools.CheckTool(
            _w.Svc, findings: new[] { "errors" }, format: "json", max_chars: 60000));
        foreach (var list in new[] { "warnings", "archive_read_failures", "root_read_failures" })
        {
            Assert.Equal(JsonValueKind.Null, none.RootElement.GetProperty(list).ValueKind);
            Assert.Equal(JsonValueKind.Null, none.RootElement.GetProperty(list + "_omitted").ValueKind);
        }
    }

    [Fact]
    public void TheScriptsFamilyNamesTheFailedArchivesAndBesideFacegenEachIsNamedOnce()
    {
        using var w = new FaceGenWorld(degradedAssets: true);
        var scriptsOnly = RootBlock(CheckTools.CheckTool(w.Svc, findings: new[] { "scripts" }, max_chars: 60000));
        Assert.Equal(1, ArchiveLinesNaming(scriptsOnly, "HcFgOverhaul.bsa"));
        Assert.Contains("sResourceArchiveList", scriptsOnly, StringComparison.Ordinal);

        var both = RootBlock(CheckTools.CheckTool(w.Svc, findings: new[] { "facegen", "scripts" }, max_chars: 60000));
        Assert.Equal(1, ArchiveLinesNaming(both, "HcFgOverhaul.bsa"));
        Assert.Equal(1, both.Split("sResourceArchiveList").Length - 1);
        w.AssertNoHandlesLeft();
    }

    [Fact]
    public void AFacegenSweepThatRefusedLocallyPutsNothingOfItsBuildAtTheRoot()
    {
        using var w = new FaceGenWorld(degradedAssets: true);
        var text = CheckTools.CheckTool(w.Svc, findings: new[] { "errors", "facegen" },
                                        exclude: new[] { "HcFgNoSuch.esp" }, max_chars: 60000);
        Assert.Contains("not in the scope this facegen sweep would cover", text, StringComparison.Ordinal);
        var root = RootBlock(text);
        Assert.Equal(0, ArchiveLinesNaming(root, ".bsa"));
        Assert.DoesNotContain("sResourceArchiveList", root, StringComparison.Ordinal);

        // No family that captures warnings ran, so json says they were not looked for, not that none were found.
        using var doc = JsonDocument.Parse(CheckTools.CheckTool(w.Svc, findings: new[] { "errors", "facegen" },
                                                                exclude: new[] { "HcFgNoSuch.esp" }, format: "json",
                                                                max_chars: 60000));
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("warnings").ValueKind);
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("archive_read_failures").ValueKind);
        w.AssertNoHandlesLeft();
    }
}

/// <summary>The <c>to_file=</c> render's root-failure lines and untested-pair note, on a staged result.</summary>
[Trait("tier", "unit")]
public sealed class FaceGenToFileRenderTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-facegen-tofile-" + Guid.NewGuid().ToString("N"));
    public FaceGenToFileRenderTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    static FaceGenCheckResult Result(IReadOnlyList<string> roots, int unreadable) =>
        new(Array.Empty<FaceGenFinding>(), 0, 0, 0, 0, 0, null, null, false,
            new Dictionary<string, string>(), null, WholeOrder: true, RootFailures: roots,
            NoComparisonPoleUnreadable: unreadable);

    (string Text, JsonDocument Json) Render(FaceGenCheckResult r, int cap)
    {
        var sweep = new CheckSweep(CheckErrorsFixtures.Sel("facegen"), FaceGen: r);
        var (spill, err) = CheckArtifact.Write(sweep, Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".jsonl"),
                                               Array.Empty<KeyValuePair<string, string>>());
        Assert.Null(err);
        return (CheckArtifact.RenderManifestOnly(sweep, spill!, json: false, cap),
                JsonDocument.Parse(CheckArtifact.RenderManifestOnly(sweep, spill!, json: true, cap)));
    }

    [Fact]
    public void ALongRootFailureListIsCutToTheCapWithACountedMarkerInBothTransports()
    {
        var roots = Enumerable.Range(0, 40).Select(i => $"Mod{i:D2}: could not read '\\' — Access to the path is denied.").ToList();
        var (text, json) = Render(Result(roots, 40), 2000);
        using (json)
        {
            Assert.Contains("of 40 loose root read failure(s)", text, StringComparison.Ordinal);
            Assert.True(json.RootElement.GetProperty("root_read_failures_omitted").GetInt32() > 0);
        }
    }

    [Fact]
    public void WithNoRootFailuresAndNoUntestedPairsTheJsonCarriesNeitherKey()
    {
        var (_, json) = Render(Result(Array.Empty<string>(), 0), 60000);
        using (json)
        {
            Assert.False(json.RootElement.TryGetProperty("root_read_failures", out _));
            Assert.False(json.RootElement.TryGetProperty("facegen_untested", out _));
        }
    }
}

/// <summary>The Player with a half on disk classifies like any NPC; it needs its own world, since there is one Player.</summary>
[Trait("tier", "integration")]
public sealed class FaceGenBakedPlayerTests : IDisposable
{
    readonly FaceGenWorld _w = new(playerBaked: true);

    public void Dispose() => _w.Dispose();

    [Fact]
    public void APlayerWithAMeshOnDiskStillReportsTintAbsent()
    {
        var text = CheckTools.CheckTool(_w.Svc, findings: new[] { "facegen" }, max_chars: 60000);
        Assert.Contains("[TINT_ABSENT]", RowFor(text, "Player"));
        Assert.Contains("0 Player)", text, StringComparison.Ordinal);
        _w.AssertNoHandlesLeft();
    }

    static string RowFor(string response, string editorId)
    {
        var at = response.IndexOf("'" + editorId + "'", StringComparison.Ordinal);
        Assert.True(at >= 0, $"no row for {editorId} in:\n{response}");
        return response[response.LastIndexOf('[', at)..at];
    }
}

/// <summary>The pieces that need no world: the path key parse and the class vocabulary.</summary>
[Trait("tier", "unit")]
public sealed class FaceGenClassVocabularyTests
{
    [Theory]
    [InlineData("00013BBF.nif", 0x00, 0x013BBFu)]
    [InlineData("050008AB.nif", 0x05, 0x0008ABu)]
    public void AKeyedFilenameParsesIntoItsIndexByteAndLocalId(string name, byte index, uint local)
    {
        var parsed = FaceGenCheck.ParseKeyFile(name);
        Assert.NotNull(parsed);
        Assert.Equal(index, parsed!.Value.Index);
        Assert.Equal(local, parsed.Value.Local);
    }

    [Theory]
    [InlineData("0013BBF.nif")]
    [InlineData("notahexname.nif")]
    [InlineData("00013BBG.nif")]
    public void AFilenameThatIsNotTheEightHexFormParsesToNothing(string name)
        => Assert.Null(FaceGenCheck.ParseKeyFile(name));

    [Fact]
    public void EveryRegisteredClassRoundTripsThroughItsTokenAndCarriesAFix()
    {
        foreach (var c in FaceGenCheck.Registered)
        {
            Assert.Equal(c, FaceGenCheck.ClassFor(FaceGenCheck.Token(c)));
            Assert.NotEqual("", FaceGenCheck.Fix(c));
            Assert.Contains("'" + FaceGenCheck.Token(c) + "'", FaceGenCheck.Vocabulary, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AClassTokenSelectsTheFacegenFamilyNarrowedToThatClass()
    {
        Assert.True(SweepFamilySelection.TryParse(new[] { "split_bake" }, out var sel, out var err));
        Assert.Null(err);
        Assert.Equal(new[] { SweepFamily.Facegen }, sel.Ran);
        Assert.Equal(FaceGenFindingClass.SplitBake, sel.FaceGenClasses);
    }

    [Fact]
    public void TheFamilyTokenSelectsEveryClass()
    {
        Assert.True(SweepFamilySelection.TryParse(new[] { "facegen" }, out var sel, out _));
        Assert.Equal(FaceGenFindingClass.All, sel.FaceGenClasses);
    }
}
