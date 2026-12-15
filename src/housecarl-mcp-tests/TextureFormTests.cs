using System.Text.Json;
using HousecarlCore;
using HousecarlMcp;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>asset_status project={form:"texture"} (#1506): the parameter, every refusal sentence, the header facts, byte
/// identity across providers, the generated tag, and that every key comes from <see cref="TextureFields"/>.</summary>
[Trait("tier", "integration")]
public sealed class TextureFormTests(TextureFormWorld w) : IClassFixture<TextureFormWorld>, IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-texture-form-out-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static readonly AssetTools.AssetProject Texture = new() { form = "texture" };
    static readonly AssetTools.AssetProject TextureVram = new() { form = "texture", vram = true };

    static JsonElement Doc(string answer) => JsonDocument.Parse(answer).RootElement;

    static List<JsonElement> Rows(string answer) => Doc(answer).GetProperty("rows").EnumerateArray().ToList();

    static string Error(string answer) => Doc(answer).GetProperty("error").GetProperty("text").GetString()!;

    static JsonElement Row(List<JsonElement> rows, string provider) =>
        Assert.Single(rows, r => r.GetProperty("provider").GetString() == provider);

    static string[] Strings(JsonElement e) => e.EnumerateArray().Select(x => x.GetString()!).ToArray();

    // ---- refusals, one per sentence ------------------------------------------------------------------------

    [Fact]
    public void AProjectWithNoFormIsRefused() =>
        Assert.Equal("project.form is required; the one form is \"texture\".",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, project: new AssetTools.AssetProject())));

    [Fact]
    public void AFormThatIsNotTextureIsRefused() =>
        Assert.Equal("project.form='pixels' is not a form; the one form is \"texture\".",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, project: new AssetTools.AssetProject { form = "pixels" })));

    [Fact]
    public void TheTextFormatIsRefused() =>
        Assert.Equal("error: the texture form answers in JSON only; leave format unset or pass format=\"json\".",
            AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, format: "text", project: Texture));

    [Fact]
    public void AWalkIsRefused() =>
        Assert.Equal("the texture form takes no walk=; select textures by paths, under, formids or provider.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, walk: JsonDocument.Parse("true").RootElement, project: Texture)));

    [Fact]
    public void LinksAreRefused() =>
        Assert.Equal("the texture form takes no links=; select textures by paths, under, formids or provider.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, links: true, project: Texture)));

    [Fact]
    public void ACensusIsRefused() =>
        Assert.Equal("the texture form takes no counts_only=; select textures by paths, under, formids or provider.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, counts_only: true, project: Texture)));

    [Fact]
    public void ACopyPoleNamingNoProviderIsRefused() =>
        Assert.Equal("source_provider='NoSuchMod' is not a provider in the active order; name an enabled mod folder, " +
                     "'overwrite', 'Data' or an active archive's filename, or pass '*winner' or '*all'.",
            Error(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, source_provider: "NoSuchMod", project: Texture)));

    // ---- the answer -----------------------------------------------------------------------------------------

    /// <summary>Pins unchanged behaviour: no project is today's answer, with its results array and no texture member.</summary>
    [Fact]
    public void NoProjectIsTodaysAnswer()
    {
        var doc = Doc(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, format: "json"));
        Assert.True(doc.TryGetProperty("results", out _));
        Assert.False(doc.TryGetProperty("form", out _));
        Assert.False(doc.TryGetProperty("rows", out _));
    }

    [Fact]
    public void TheWinnersHeaderFactsAreOneRowInJsonByDefault()
    {
        var doc = Doc(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, project: Texture));
        Assert.Equal("texture", doc.GetProperty("form").GetString());
        Assert.Equal("*winner", doc.GetProperty("copies").GetString());
        var row = Assert.Single(doc.GetProperty("rows").EnumerateArray());
        Assert.Equal("TexHigh", row.GetProperty("provider").GetString());
        Assert.Equal("loose", row.GetProperty("provider_kind").GetString());
        Assert.True(row.GetProperty("wins").GetBoolean());
        Assert.Equal(4, row.GetProperty("provider_count").GetInt32());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("generated").ValueKind);
        Assert.Equal(128 + TextureFormWorld.SharedVram, row.GetProperty("size_bytes").GetInt64());
        Assert.Equal("legacy", row.GetProperty("header_kind").GetString());
        Assert.Equal("BC1_UNORM", row.GetProperty("format").GetString());
        Assert.Equal("DXT1", row.GetProperty("legacy_format").GetString());
        Assert.Equal(64, row.GetProperty("width_px").GetInt32());
        Assert.Equal(64, row.GetProperty("height_px").GetInt32());
        Assert.Equal(7, row.GetProperty("mips").GetInt32());
        Assert.Equal("full", row.GetProperty("mip_chain").GetString());
        Assert.False(row.GetProperty("cubemap").GetBoolean());
        Assert.False(row.GetProperty("srgb").GetBoolean());
        Assert.Equal("one_bit", row.GetProperty("alpha_storage").GetString());
        Assert.Empty(Strings(row.GetProperty("validity")));
        Assert.Empty(Strings(row.GetProperty("caveats")));
        Assert.False(row.TryGetProperty("error", out _));
    }

    [Fact]
    public void VramBytesIsAbsentUnlessAsked()
    {
        var plain = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, project: Texture)));
        Assert.False(plain.TryGetProperty("vram_bytes", out _));
        var asked = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, project: TextureVram)));
        Assert.Equal(TextureFormWorld.SharedVram, asked.GetProperty("vram_bytes").GetInt64());
        Assert.Equal(["installed_not_resident"], Strings(asked.GetProperty("caveats")));
    }

    [Fact]
    public void AnInferredVramFigureSaysSo()
    {
        var row = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Rgb24 }, project: TextureVram)));
        Assert.Equal("R8G8B8", row.GetProperty("format").GetString());
        Assert.Equal(4 * 4 * 4, row.GetProperty("vram_bytes").GetInt64());
        Assert.Equal(["installed_not_resident", "vram_inferred"], Strings(row.GetProperty("caveats")));
    }

    [Fact]
    public void AValidityFactIsAFactWithItsEffectUnsettled()
    {
        var row = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Empty }, project: Texture)));
        Assert.Equal(0, row.GetProperty("size_bytes").GetInt64());
        Assert.Equal(["zero_bytes"], Strings(row.GetProperty("validity")));
        Assert.Equal(["effect_unsettled:zero_bytes"], Strings(row.GetProperty("caveats")));
        Assert.Equal(JsonValueKind.Null, row.GetProperty("width_px").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("mip_chain").ValueKind);
    }

    /// <summary>source_provider= is the form's own input here, so no note calls it walk-only.</summary>
    [Fact]
    public void ANamedProvidersCopyIsRead()
    {
        var doc = Doc(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, source_provider: "TexOther", project: Texture));
        Assert.False(doc.TryGetProperty("notes", out _));
        var row = Assert.Single(doc.GetProperty("rows").EnumerateArray());
        Assert.Equal("TexOther", row.GetProperty("provider").GetString());
        Assert.False(row.GetProperty("wins").GetBoolean());
    }

    [Fact]
    public void AnArchiveIsNamedByItsFilenameAndItsMod()
    {
        var row = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, source_provider: TextureFormWorld.Archive, project: Texture)));
        Assert.Equal("BSA", row.GetProperty("provider_kind").GetString());
        Assert.Equal("ArcMod", row.GetProperty("provider_mod").GetString());
        Assert.Equal(128 + TextureFormWorld.SharedVram, row.GetProperty("size_bytes").GetInt64());
    }

    [Fact]
    public void ANamedProviderThatDoesNotShipThePathIsAnErrorRow()
    {
        var row = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.LowOnly }, source_provider: "TexHigh", project: Texture)));
        Assert.Equal("'TexHigh' does not provide this path.", row.GetProperty("error").GetString());
        Assert.Equal(1, row.GetProperty("provider_count").GetInt32());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("provider").ValueKind);
    }

    [Fact]
    public void APathNothingProvidesIsAnErrorRow()
    {
        var row = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Nowhere }, project: Texture)));
        Assert.Equal("the load order provides no copy of this path.", row.GetProperty("error").GetString());
    }

    /// <summary>Every provider's copy, winner first; identity by bytes, across loose and archived copies, and a copy of
    /// the same length with other bytes is not identical.</summary>
    [Fact]
    public void EveryCopyIsReadAndByteIdentityNamesTheSameBytes()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, source_provider: "*all", project: Texture));
        Assert.Equal(["TexHigh", "TexLow", "TexOther", TextureFormWorld.Archive], rows.Select(r => r.GetProperty("provider").GetString()!).ToArray());
        Assert.Equal([true, false, false, false], rows.Select(r => r.GetProperty("wins").GetBoolean()).ToArray());
        Assert.Equal(["TexLow", TextureFormWorld.Archive], Strings(Row(rows, "TexHigh").GetProperty("identical_to")));
        Assert.Equal(["TexHigh", TextureFormWorld.Archive], Strings(Row(rows, "TexLow").GetProperty("identical_to")));
        Assert.Equal(["TexHigh", "TexLow"], Strings(Row(rows, TextureFormWorld.Archive).GetProperty("identical_to")));
        Assert.Empty(Strings(Row(rows, "TexOther").GetProperty("identical_to")));
        Assert.Equal(Row(rows, "TexHigh").GetProperty("size_bytes").GetInt64(), Row(rows, "TexOther").GetProperty("size_bytes").GetInt64());
    }

    /// <summary>An archived copy that will not read is an error row, its identical_to null, its error one line ending in
    /// one period; its byte-identical twin's identical_to is over the copies that read, so it is empty.</summary>
    [Fact]
    public void ACopyThatWouldNotReadIsAnErrorRowAndItsTwinComparesOnlyWithCopiesThatRead()
    {
        var rows = Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Broken }, source_provider: "*all", project: Texture));
        Assert.Empty(Strings(Row(rows, "TexHigh").GetProperty("identical_to")));
        var failed = Row(rows, TextureFormWorld.BadArchive);
        Assert.Equal(JsonValueKind.Null, failed.GetProperty("identical_to").ValueKind);
        Assert.Equal(JsonValueKind.Null, failed.GetProperty("size_bytes").ValueKind);
        var error = failed.GetProperty("error").GetString()!;
        Assert.Equal($"could not read archive '{TextureFormWorld.BadArchive}': Unexpected end of stream. Data might be corrupted.", error);
        Assert.DoesNotContain('\n', error);
    }

    /// <summary>Pins unchanged behaviour: an archive's copy is also named by the mod folder that ships it.</summary>
    [Fact]
    public void AnArchivesCopyIsNamedByItsOwningMod()
    {
        var row = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, source_provider: "ArcMod", project: Texture)));
        Assert.Equal(TextureFormWorld.Archive, row.GetProperty("provider").GetString());
        Assert.False(row.GetProperty("wins").GetBoolean());
    }

    /// <summary>Pins unchanged behaviour: a loose copy's provider_mod is its mod folder, and a copy in the game's Data
    /// folder names 'Data'.</summary>
    [Fact]
    public void ALooseCopysProviderModIsItsFolder()
    {
        var mod = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, project: Texture)));
        Assert.Equal("TexHigh", mod.GetProperty("provider_mod").GetString());
        var data = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.InData }, project: Texture)));
        Assert.Equal("Data", data.GetProperty("provider").GetString());
        Assert.Equal("Data", data.GetProperty("provider_mod").GetString());
    }

    /// <summary>One provider has nothing to compare: identical_to is empty, and only '*all' writes it.</summary>
    [Fact]
    public void ASoleProviderIsIdenticalToNothingAndOnlyEveryCopyCarriesTheKey()
    {
        var all = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.LowOnly }, source_provider: "*all", project: Texture)));
        Assert.Empty(Strings(all.GetProperty("identical_to")));
        var winner = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.LowOnly }, project: Texture)));
        Assert.False(winner.TryGetProperty("identical_to", out _));
    }

    [Fact]
    public void ACopyInAGeneratorsOutputFolderIsTagged()
    {
        var row = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Generated }, project: Texture)));
        Assert.Equal("PGPatcher", row.GetProperty("generated").GetString());
        var archived = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.GeneratedArchived }, project: Texture)));
        Assert.Equal("BSA", archived.GetProperty("provider_kind").GetString());
        Assert.Equal("DynDOLOD", archived.GetProperty("generated").GetString());
    }

    /// <summary>Occlusion.esp, which DynDOLOD and xLODGen both write, marks its folder generated without naming DynDOLOD.</summary>
    [Fact]
    public void AFolderHoldingOnlyOcclusionEspIsGeneratedByNeitherToolAlone()
    {
        var row = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Occluded }, project: Texture)));
        Assert.Equal("DynDOLOD or xLODGen", row.GetProperty("generated").GetString());
    }

    /// <summary>A generator plugin left in overwrite or the game's Data folder does not tag the copies there.</summary>
    [Fact]
    public void ACopyInOverwriteOrDataIsNeverTagged()
    {
        var overwrite = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.InOverwrite }, project: Texture)));
        Assert.Equal("overwrite", overwrite.GetProperty("provider").GetString());
        Assert.Equal(JsonValueKind.Null, overwrite.GetProperty("generated").ValueKind);
        var data = Assert.Single(Rows(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.InData }, project: Texture)));
        Assert.Equal(JsonValueKind.Null, data.GetProperty("generated").ValueKind);
    }

    [Fact]
    public void AFileThatIsNotDdsHasNoRowAndIsCounted()
    {
        var doc = Doc(AssetTools.AssetStatus(w.Svc, under: new[] { @"textures\hc" }, project: Texture));
        Assert.Equal(1, doc.GetProperty("non_dds_paths").GetInt32());
        Assert.DoesNotContain(doc.GetProperty("rows").EnumerateArray(), r => r.GetProperty("path").GetString()!.EndsWith(".txt"));
        Assert.Equal(6, doc.GetProperty("accounting").GetProperty("total").GetInt32());
    }

    /// <summary>Limit and offset page over paths; a path's copies stay together.</summary>
    [Fact]
    public void LimitCountsPathsNotCopies()
    {
        var doc = Doc(AssetTools.AssetStatus(w.Svc, under: new[] { @"textures\hc" }, source_provider: "*all", limit: 1, offset: 5, project: Texture));
        var rows = doc.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(4, rows.Count);
        Assert.All(rows, r => Assert.Equal(TextureFormWorld.Shared, r.GetProperty("path").GetString(), ignoreCase: true));
        Assert.Equal(1, doc.GetProperty("accounting").GetProperty("rendered").GetInt32());
    }

    /// <summary>A to_file= call's inline answer carries the texture head members beside the manifest.</summary>
    [Fact]
    public void AToFileAnswerCarriesTheTextureHead()
    {
        Directory.CreateDirectory(_dir);
        var doc = Doc(AssetTools.AssetStatus(w.Svc, under: new[] { @"textures\hc" }, source_provider: "*all",
                                             to_file: Path.Combine(_dir, "head.jsonl"), project: Texture));
        Assert.Equal("texture", doc.GetProperty("form").GetString());
        Assert.Equal("*all", doc.GetProperty("copies").GetString());
        Assert.Equal(1, doc.GetProperty("non_dds_paths").GetInt32());
    }

    /// <summary>A texture file of every copy, re-entered as paths=@file, reads each path once.</summary>
    [Fact]
    public void ATextureFileReEntersEachPathOnce()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "copies.jsonl");
        AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, source_provider: "*all", to_file: file, project: Texture);
        Assert.Equal(5, File.ReadAllLines(file).Length);   // the manifest and four copies
        var doc = Doc(AssetTools.AssetStatus(w.Svc, new[] { "@" + file }, source_provider: "*all", project: Texture));
        Assert.Equal(1, doc.GetProperty("accounting").GetProperty("total").GetInt32());
        Assert.Equal(4, doc.GetProperty("rows").GetArrayLength());
    }

    /// <summary>A to_file= texture file holds every selected path, so it is complete whatever its copy count.</summary>
    [Theory]
    [InlineData("*all")]
    [InlineData("*winner")]
    public void AToFileTextureFileIsComplete(string copies)
    {
        Directory.CreateDirectory(_dir);
        var spilled = Doc(AssetTools.AssetStatus(w.Svc, under: new[] { @"textures\hc" }, source_provider: copies,
                                                 to_file: Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".jsonl"), project: Texture))
                      .GetProperty("spilled");
        Assert.True(spilled.GetProperty("complete").GetBoolean(), spilled.ToString());
    }

    /// <summary>A spilled window of three of the six paths is not complete, though its copies number six.</summary>
    [Fact]
    public void ASpilledWindowOfSomePathsIsNotComplete()
    {
        var doc = Doc(AssetTools.AssetStatus(w.Svc, under: new[] { @"textures\hc" }, source_provider: "*all", limit: 3, offset: 3,
                                             max_chars: 1500, project: Texture));
        var spilled = doc.GetProperty("spilled");
        Assert.Equal(6, spilled.GetProperty("row_count").GetInt32());
        Assert.Equal(6, spilled.GetProperty("total").GetInt32());
        Assert.False(spilled.GetProperty("complete").GetBoolean(), spilled.ToString());
    }

    /// <summary>A max_chars cut renders whole paths only: every rendered path carries all its copies, 'rendered'
    /// counts paths, and the window spills to a file.</summary>
    [Fact]
    public void ACutRendersWholePathsAndSpills()
    {
        var doc = Doc(AssetTools.AssetStatus(w.Svc, under: new[] { @"textures\hc" }, source_provider: "*all", max_chars: 6000, project: Texture));
        var rows = doc.GetProperty("rows").EnumerateArray().ToList();
        var paths = rows.GroupBy(r => r.GetProperty("path").GetString()!, StringComparer.OrdinalIgnoreCase).ToList();
        int rendered = doc.GetProperty("accounting").GetProperty("rendered").GetInt32();
        Assert.InRange(rendered, 1, 5);
        Assert.Equal(paths.Count, rendered);
        Assert.All(paths, p => Assert.Equal(Math.Max(1, p.First().GetProperty("provider_count").GetInt32()), p.Count()));
        Assert.Equal("over_inline_ceiling", doc.GetProperty("spilled").GetProperty("reason").GetString());
    }

    // ---- one table ------------------------------------------------------------------------------------------

    /// <summary>Every key an inline row and a result file's row carry, and every row_schema entry, is a TextureFields key.</summary>
    [Fact]
    public void EveryJsonKeyAndRowSchemaEntryComesFromTheFieldTable()
    {
        // The keys a header call writes; the pixel keys are TexturePixelFormTests'.
        var keys = TextureFields.For(new TextureAsk(TextureCopies.All, null, true)).Select(f => f.Key).ToHashSet();
        var inline = Rows(AssetTools.AssetStatus(w.Svc, under: new[] { @"textures\hc" }, paths: new[] { TextureFormWorld.Nowhere },
                                                 source_provider: "*all", project: TextureVram));
        Assert.All(inline, r => Assert.Subset(keys, r.EnumerateObject().Select(p => p.Name).ToHashSet()));
        // Every key the table holds is written by some row of this call, error included.
        Assert.Equal(keys, inline.SelectMany(r => r.EnumerateObject().Select(p => p.Name)).ToHashSet());

        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "textures.jsonl");
        var manifest = Doc(AssetTools.AssetStatus(w.Svc, under: new[] { @"textures\hc" }, paths: new[] { TextureFormWorld.Nowhere },
                                                  source_provider: "*all", to_file: file, project: TextureVram));
        Assert.False(manifest.TryGetProperty("error", out _));
        Assert.True(File.Exists(file));
        var schema = RowSchemaAgreement.Schema(file);
        Assert.Subset(keys, schema.Select(c => c.TrimEnd('?')).ToHashSet());
        Assert.Equal(TextureFields.Keys(new TextureAsk(TextureCopies.All, null, true)).Where(k => k != "error"),
                     schema.Where(c => !c.EndsWith('?')));
        RowSchemaAgreement.AssertAgrees(file);
        var query = JsonDocument.Parse(File.ReadLines(file).First()).RootElement.GetProperty("query");
        Assert.Equal("texture, vram", query.GetProperty("project").GetString());
        Assert.Equal("*all", query.GetProperty("copies").GetString());
        Assert.Equal(inline.Count, File.ReadLines(file).Skip(1).Count(l => l.Length > 0));
    }

    /// <summary>The result file's notes, off its manifest line.</summary>
    string[] FileNotes(string? sourceProvider, AssetTools.AssetProject project)
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".jsonl");
        var manifest = Doc(AssetTools.AssetStatus(w.Svc, new[] { TextureFormWorld.Shared }, source_provider: sourceProvider, to_file: file, project: project));
        Assert.False(manifest.TryGetProperty("error", out var e), e.ToString());
        return Strings(JsonDocument.Parse(File.ReadLines(file).First()).RootElement.GetProperty("notes"));
    }

    /// <summary>The texture file carries the asset_status file's shared notes, the ABSENT-row one included.</summary>
    [Fact]
    public void ATextureFileCarriesTheSharedAbsentRowNote() =>
        Assert.Contains("An ABSENT row is authoritative only where the response's read-failure and discovery alarms were empty; " +
                        "the manifest's query echo names whether they were.", FileNotes(null, Texture));

    /// <summary>A column's note is in the file only when its rows hold that column.</summary>
    [Fact]
    public void AColumnsNoteIsInTheFileOnlyWhenItsRowsHoldIt()
    {
        var plain = FileNotes(null, Texture);
        Assert.DoesNotContain(plain, n => n.StartsWith("'vram_bytes'") || n.StartsWith("'identical_to'"));
        var every = FileNotes("*all", TextureVram);
        Assert.Contains(every, n => n.StartsWith("'vram_bytes'"));
        Assert.Contains(every, n => n.StartsWith("'identical_to'"));
    }

    /// <summary>project='s description, from its row list on, with its vram and pixels members', names every field-table key.</summary>
    [Fact]
    public void TheDescriptionNamesEveryRowKey()
    {
        static string Said(System.Reflection.ICustomAttributeProvider p) =>
            p.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
             .Cast<System.ComponentModel.DescriptionAttribute>().Single().Description;
        var project = Said(typeof(AssetTools).GetMethod(nameof(AssetTools.AssetStatus))!.GetParameters().Single(p => p.Name == "project"));
        int at = project.IndexOf("Each row:", StringComparison.Ordinal);
        Assert.True(at >= 0, project);
        var text = project[at..] + " " + Said(typeof(AssetTools.AssetProject).GetProperty(nameof(AssetTools.AssetProject.vram))!)
                   + " " + Said(typeof(AssetTools.AssetProject).GetProperty(nameof(AssetTools.AssetProject.pixels))!);
        foreach (var key in TextureFields.All.Select(f => f.Key))
            Assert.True(System.Text.RegularExpressions.Regex.IsMatch(text, $@"(?<![a-z_]){key}(?![a-z_])"),
                        $"the description does not name '{key}': {text}");
    }

    /// <summary>Pins unchanged behaviour: the server instructions' generated-output sentence, now printed from the list.</summary>
    [Fact]
    public void TheGeneratedOutputSentenceIsTheOneTheServerAlwaysGave() =>
        Assert.Equal("NEVER COPY GENERATED OUTPUT or build on it; its tool re-derives it: Requiem " +
                     "for the Indifferent.esp, PGPatcher.esp, PG_1.esp, DynDOLOD.esm, DynDOLOD.esp, Occlusion.esp, a folder " +
                     "holding NPC_Token.json or ParallaxGen_Diff.json, Synthesis, TexGen or xLODGen output. ",
                     GeneratedOutput.Sentence);
}
