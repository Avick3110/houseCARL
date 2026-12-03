using HousecarlCore;
using HousecarlGenerator;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Skyrim.Assets;
using Mutagen.Bethesda.Plugins.Assets;
using NiflySharp;
using NiflySharp.Blocks;
using NiflySharp.Enums;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>Texture reach (#1505) on synthetic worlds: the texture-set field order, an alternate texture swapping one
/// shape's set, a slot the shader never reads, a null-material type, an effect shader, the archive-binding mark; and each lighter read equal to its heavy twin (mesh, record walk, archive head).</summary>
[Trait("tier", "unit")]
public sealed partial class TextureReachTests
{
    static readonly ModKey Mod = ModKey.FromFileName("HcReach.esp");

    // ---- meshes authored in memory ----

    /// <summary>One lighting shape: name, shader type, flag words and a path per slot (null leaves a slot empty).</summary>
    sealed record Lit(string Name, BSLightingShaderType Type, uint F1, uint F2, string?[] Slots, bool Geometry = false, bool Particle = false,
                      ushort? AlphaFlags = null, byte Threshold = 0);

    static byte[] Mesh(uint stream, params Lit[] shapes) => Mesh(stream, shapes, effect: null);

    static byte[] Mesh(uint stream, Lit[] shapes, (string Name, string Source, string Grey)? effect)
    {
        var f = new NifFile();
        f.Create(new NiVersion { FileVersion = NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = stream }, withRootNode: true);
        var root = f.GetRootNodes().First();
        root.Name = new NiStringRef("Root");
        foreach (var s in shapes)
        {
            var shader = new BSLightingShaderProperty
            {
                Type = NiflySharp.Helpers.ShaderHelper.ShaderGameType.SK,
                ShaderType_SK_FO4 = s.Type,
                ShaderFlags_SSPF1 = (SkyrimShaderPropertyFlags1)s.F1,
                ShaderFlags_SSPF2 = (SkyrimShaderPropertyFlags2)s.F2,
            };
            var set = new BSShaderTextureSet { Textures = s.Slots.Select(p => new NiString4(p ?? "", false)).ToList() };
            set.NumTextures = (uint)set.Textures.Count;
            shader.TextureSetRef = new NiBlockRef<BSShaderTextureSet>(f.AddBlock(set));
            var shaderRef = new NiBlockRef<BSShaderProperty>(f.AddBlock(shader));
            NiObject shape = s.Particle ? new NiParticleSystem { Name = new NiStringRef(s.Name), Flags_ui = 0xE, Scale = 1f, ShaderPropertyRef = shaderRef }
                           : s.Geometry ? new NiTriShape { Name = new NiStringRef(s.Name), Flags_ui = 0xE, Scale = 1f, ShaderPropertyRef = shaderRef }
                                        : new BSTriShape { Name = new NiStringRef(s.Name), Flags_ui = 0xE, Scale = 1f, ShaderPropertyRef = shaderRef };
            if (s.AlphaFlags is { } flags)
            {
                var alpha = new NiAlphaProperty { Threshold = s.Threshold };
                var word = alpha.Flags; word.Value = flags; alpha.Flags = word;
                ((INiShape)shape).AlphaPropertyRef = new NiBlockRef<NiAlphaProperty>(f.AddBlock(alpha));
            }
            root.Children.AddBlockRef(f.AddBlock(shape));
        }
        if (effect is { } e)
        {
            var fx = new BSEffectShaderProperty
            {
                Type = NiflySharp.Helpers.ShaderHelper.ShaderGameType.SK,
                SourceTexture = new NiString4(e.Source, false),
                GreyscaleTexture = new NiString4(e.Grey, false),
            };
            var fxRef = new NiBlockRef<BSShaderProperty>(f.AddBlock(fx));
            NiObject shape = stream < 100   // an LE mesh holds no BSTriShape
                ? new NiTriShape { Name = new NiStringRef(e.Name), Flags_ui = 0xE, Scale = 1f, ShaderPropertyRef = fxRef }
                : new BSTriShape { Name = new NiStringRef(e.Name), Flags_ui = 0xE, Scale = 1f, ShaderPropertyRef = fxRef };
            root.Children.AddBlockRef(f.AddBlock(shape));
        }
        using var ms = new MemoryStream();
        if (f.Save(ms) != 0) throw new InvalidOperationException("authoring the reach mesh failed to save");
        return ms.ToArray();
    }

    static string?[] Slots(string stem, int count = 9) => Enumerable.Range(0, count).Select(i => (string?)$@"textures\{stem}\s{i}.dds").ToArray();

    static MeshShapes Read(byte[] bytes) => new(NifShapeTextures.Heavy(bytes).Shapes, null);

    static TextureReach Reach(IEnumerable<ReachRecord> records, IReadOnlyDictionary<string, byte[]> meshes,
                              IReadOnlyDictionary<FormKey, ReachRecord>? sets = null, Func<string, bool>? uncertain = null)
        => TextureReach.Build(records, sets ?? new Dictionary<FormKey, ReachRecord>(),
                              m => meshes.TryGetValue(m, out var b) ? Read(b) : new MeshShapes(null, "nothing provides the mesh"),
                              uncertain ?? (_ => false));

    static FormKey Key(uint id) => new(Mod, id);

    // ---- texture-set field order ----

    [Fact]
    public void ATextureSetsFieldsReachTheirMeshSlotsInRecordOrder()
    {
        var ts = new TextureSet(Key(0x800), SkyrimRelease.SkyrimSE)
        {
            Diffuse = new AssetLink<SkyrimTextureAssetType>(@"t\tx00.dds"),
            NormalOrGloss = new AssetLink<SkyrimTextureAssetType>(@"t\tx01.dds"),
            EnvironmentMaskOrSubsurfaceTint = new AssetLink<SkyrimTextureAssetType>(@"t\tx02.dds"),
            GlowOrDetailMap = new AssetLink<SkyrimTextureAssetType>(@"t\tx03.dds"),
            Height = new AssetLink<SkyrimTextureAssetType>(@"t\tx04.dds"),
            Environment = new AssetLink<SkyrimTextureAssetType>(@"t\tx05.dds"),
            Multilayer = new AssetLink<SkyrimTextureAssetType>(@"t\tx06.dds"),
            BacklightMaskOrSpecular = new AssetLink<SkyrimTextureAssetType>(@"t\tx07.dds"),
        };
        var r = TextureReachHarvest.Of(ts, prune: true, out _)!;
        // PGPatcher's TXST map (texture-slots.json): TX02 fills slot 5, TX03 slot 2, TX04 slot 3, TX05 slot 4.
        var want = new Dictionary<string, int> { ["tx00"] = 0, ["tx01"] = 1, ["tx02"] = 5, ["tx03"] = 2, ["tx04"] = 3, ["tx05"] = 4, ["tx06"] = 6, ["tx07"] = 7 };
        Assert.Equal(want.OrderBy(kv => kv.Value).Select(kv => (kv.Value, $@"textures\t\{kv.Key}.dds")),
                     r.TextureSetSlots.OrderBy(s => s.Slot).Select(s => (s.Slot, s.Texture)));
        Assert.Empty(r.Textures);   // a field is reached as its slot, not again as a listed path

        var uses = Reach(new[] { r }, new Dictionary<string, byte[]>()).Of(@"textures\t\tx02.dds");
        Assert.Equal((ReachVia.TextureSet, (int?)5, (FormKey?)ts.FormKey), (uses.Single().Via, uses.Single().Slot, uses.Single().TextureSet));
    }

    // ---- alternate texture ----

    [Fact]
    public void AnAlternateTextureSwapsOnlyItsNamedShapesSetForItsRecord()
    {
        const string nif = @"meshes\reach\pair.nif";
        var mesh = Mesh(100, new Lit("Swapped", BSLightingShaderType.Default, 0, 0, Slots("nifa", 2)),
                             new Lit("Kept", BSLightingShaderType.Default, 0, 0, Slots("nifb", 2)));
        var txst = new ReachRecord(Key(0x900), Array.Empty<ReachModel>(), Array.Empty<string>(),
                                   new[] { (0, @"textures\swap\d.dds"), (1, @"textures\swap\n.dds") });
        var withAlt = new ReachRecord(Key(0x801), new[] { new ReachModel(nif, new[] { new ReachAlternate("swapped", 0, txst.Key) }) },
                                      Array.Empty<string>(), Array.Empty<(int, string)>());
        var plain = new ReachRecord(Key(0x802), new[] { new ReachModel(nif, Array.Empty<ReachAlternate>()) }, Array.Empty<string>(), Array.Empty<(int, string)>());
        var reach = Reach(new[] { withAlt, plain }, new Dictionary<string, byte[]> { [nif] = mesh }, new Dictionary<FormKey, ReachRecord> { [txst.Key] = txst });

        var swapped = reach.Of(@"textures\swap\d.dds").Single();
        Assert.Equal((ReachVia.AlternateTexture, "Swapped", (int?)0, (FormKey?)txst.Key), (swapped.Via, swapped.Shape, swapped.Slot, swapped.TextureSet));
        Assert.Equal(new[] { withAlt.Key }, swapped.Records);
        Assert.Equal(new[] { plain.Key }, reach.Of(@"textures\nifa\s0.dds").Single().Records);          // the mesh's own set, for the record that swaps nothing
        Assert.Equal(new[] { withAlt.Key, plain.Key }, reach.Of(@"textures\nifb\s0.dds").Single().Records); // the other shape keeps its set for both
    }

    [Fact]
    public void TheHarvestReadsAModelsAlternateTextures()
    {
        var arma = new ArmorAddon(Key(0x803), SkyrimRelease.SkyrimSE);
        arma.WorldModel = new GenderedItem<Model?>(new Model
        {
            File = new AssetLink<SkyrimModelAssetType>(@"reach\arm.nif"),
            AlternateTextures = new() { new AlternateTexture { Name = "Body", Index = 2, NewTexture = Key(0x900).ToLink<ITextureSetGetter>() } },
        }, null);
        foreach (var prune in new[] { false, true })
        {
            var r = TextureReachHarvest.Of(arma, prune, out _)!;
            var m = r.Models.Single();
            Assert.Equal(@"meshes\reach\arm.nif", m.Mesh);
            Assert.Equal(new ReachAlternate("Body", 2, Key(0x900)), m.Alternates.Single());
        }
    }

    // ---- head part texture set ----

    [Fact]
    public void AHeadPartsTextureSetFillsItsOneShapeMeshInPlaceOfTheMeshsOwnOnARuntimeHead()
    {
        const string nif = @"meshes\reach\eyes.nif";
        var txst = new ReachRecord(Key(0x901), Array.Empty<ReachModel>(), Array.Empty<string>(),
                                   new[] { (0, @"textures\eyes\d.dds"), (1, @"textures\eyes\n.dds") });
        var hdpt = new HeadPart(Key(0x809), SkyrimRelease.SkyrimSE)
        {
            Model = new Model { File = new AssetLink<SkyrimModelAssetType>(@"reach\eyes.nif") },
            TextureSet = txst.Key.ToNullableLink<ITextureSetGetter>(),
        };
        foreach (var prune in new[] { false, true })
        {
            var r = TextureReachHarvest.Of(hdpt, prune, out _)!;
            Assert.Equal(txst.Key, r.HeadPartTextureSet);
            var reach = Reach(new[] { r }, new Dictionary<string, byte[]> { [nif] = Mesh(100, new Lit("Eyes", BSLightingShaderType.EyeEnvmap, 0, 0, Slots("own", 2))) },
                              new Dictionary<FormKey, ReachRecord> { [txst.Key] = txst });
            var d = reach.Of(@"textures\eyes\d.dds").Single();
            // Settled on a one-shape mesh (q3); only a head built at runtime draws it, a baked head draws its bake (T1).
            Assert.Equal((ReachVia.HeadPartTextureSet, "Eyes", (int?)0, (FormKey?)txst.Key, false, true),
                         (d.Via, d.Shape, d.Slot, d.TextureSet, d.EngineRuleUnsettled, d.RuntimeHead));
            Assert.Equal(new[] { hdpt.FormKey }, d.Records);
            Assert.Empty(reach.Of(@"textures\own\s0.dds"));   // the mesh's own set is not reported for the head part
        }
    }

    // ---- what the slot table says ----

    [Fact]
    public void ASlotTheShaderNeverReadsIsReachedButNotRead()
    {
        const string nif = @"meshes\reach\default.nif";
        var reach = Reach(new[] { Model(0x804, nif) }, new Dictionary<string, byte[]> { [nif] = Mesh(100, new Lit("S", BSLightingShaderType.Default, 0, 0, Slots("def"))) });
        Assert.Equal(SlotRead.NotRead, reach.Of(@"textures\def\s4.dds").Single().Use!.Read);   // a Default shape reads no environment map
        Assert.Equal("Diffuse", reach.Of(@"textures\def\s0.dds").Single().Use!.Name);
    }

    [Fact]
    public void ANullMaterialTypeLeavesItsUpperSlotsUnsettled()
    {
        const string nif = @"meshes\reach\tree.nif";
        var reach = Reach(new[] { Model(0x805, nif) }, new Dictionary<string, byte[]> { [nif] = Mesh(100, new Lit("T", BSLightingShaderType.TreeAnim, 0, 0, Slots("tree"))) });
        Assert.Equal(SlotRead.Unsettled, reach.Of(@"textures\tree\s2.dds").Single().Use!.Read);
        Assert.Equal(SlotRead.Read, reach.Of(@"textures\tree\s0.dds").Single().Use!.Read);
    }

    [Fact]
    public void AnEffectShadersTexturesAreReachedBySite()
    {
        const string nif = @"meshes\reach\fx.nif";
        var mesh = Mesh(100, Array.Empty<Lit>(), ("Fx", @"textures\fx\src.dds", @"textures\fx\grey.dds"));
        var reach = Reach(new[] { Model(0x806, nif) }, new Dictionary<string, byte[]> { [nif] = mesh });
        var src = reach.Of(@"textures\fx\src.dds").Single();
        Assert.Equal((NifShapeTextures.EffectSource, (int?)null, (TextureSlotUse?)null), (src.Site, src.Slot, src.Use));
        Assert.Equal(NifShapeTextures.EffectGreyscale, reach.Of(@"textures\fx\grey.dds").Single().Site);
    }

    [Fact]
    public void BothDirectionsAgree()
    {
        const string nif = @"meshes\reach\two.nif";
        var rec = Model(0x807, nif) with { Textures = new[] { @"textures\two\listed.dds" } };   // a listed path has no shape
        var reach = Reach(new[] { rec }, new Dictionary<string, byte[]> { [nif] = Mesh(100, new Lit("A", BSLightingShaderType.Default, 0, 0, Slots("two", 2))) });
        Assert.Single(reach.Of(@"textures\two\listed.dds"));
        var shape = reach.ByShape().Single();
        Assert.Equal((nif, (int?)0), shape.Key);
        foreach (var u in shape) Assert.Contains(u, reach.Of(u.Texture));
    }

    [Fact]
    public void ARowCarriesTheBindingMark()
    {
        const string nif = @"meshes\reach\mark.nif";
        var meshes = new Dictionary<string, byte[]> { [nif] = Mesh(100, new Lit("A", BSLightingShaderType.Default, 0, 0, Slots("mark", 2))) };
        var reach = Reach(new[] { Model(0x808, nif) }, meshes, uncertain: p => p == @"textures\mark\s1.dds");
        Assert.False(reach.Of(@"textures\mark\s0.dds").Single().BsaBindingUncertain);
        Assert.True(reach.Of(@"textures\mark\s1.dds").Single().BsaBindingUncertain);
        Assert.True(Reach(new[] { Model(0x808, nif) }, meshes, uncertain: p => p == nif).Uses.All(u => u.BsaBindingUncertain));   // the mesh's answer marks every use through it
    }

    static ReachRecord Model(uint id, string nif) => new(Key(id), new[] { new ReachModel(nif, Array.Empty<ReachAlternate>()) }, Array.Empty<string>(), Array.Empty<(int, string)>());

    // ---- each lighter read equals its heavy twin ----

    [Theory]
    [InlineData(100u)]
    [InlineData(83u)]
    public void TheLightMeshReadEqualsTheWholeParse(uint stream)
    {
        var bytes = Mesh(stream,
                         new[]
                         {
                             new Lit("Tri", BSLightingShaderType.EnvironmentMap, 0x80, 0x10, Slots("light", 6), AlphaFlags: 0x2EC, Threshold: 100),
                             new Lit("Geom", BSLightingShaderType.FaceTint, 0x1000, 0, new[] { @"textures\g\d.dds", null, @"textures\g\t.dds" }, Geometry: true,
                                     AlphaFlags: 0xED, Threshold: 50),
                             new Lit("Sparks", BSLightingShaderType.Default, 0, 0, Slots("spark", 2), Particle: true),
                         },
                         ("Fx", @"textures\fx\a.dds", @"textures\fx\b.dds"));
        if (stream == 83)   // an LE mesh holds no BSTriShape: author every lighting shape as NiTriShape
            bytes = Mesh(stream, new[] { new Lit("Geom", BSLightingShaderType.FaceTint, 0x1000, 0, new[] { @"textures\g\d.dds", null, @"textures\g\t.dds" }, Geometry: true,
                                                 AlphaFlags: 0x2EC, Threshold: 90) },
                         ("Fx", @"textures\fx\a.dds", @"textures\fx\b.dds"));
        var heavy = NifShapeTextures.Heavy(bytes).Shapes!;
        var seek = NifShapeTextures.Light(new MemoryStream(bytes))!;
        var stream_ = NifShapeTextures.Light(new NoSeek(bytes))!;
        Assert.Contains(heavy, s => s.Effect.Count == 2);   // the effect shape, LE and SE
        if (stream == 100) Assert.Contains(heavy, s => s.Shape == "Sparks" && s.Slots.Count == 2);
        // An alpha property that tests gives its threshold; one that only blends gives none.
        if (stream == 100) Assert.Equal(((byte?)100, (byte?)null), (heavy.Single(s => s.Shape == "Tri").AlphaTest, heavy.Single(s => s.Shape == "Geom").AlphaTest));
        else Assert.Equal((byte?)90, heavy.Single(s => s.Shape == "Geom").AlphaTest);
        Assert.Equal(heavy.Select(s => s.Key()), seek.Select(s => s.Key()));
        Assert.Equal(heavy.Select(s => s.Key()), stream_.Select(s => s.Key()));
    }

    [Fact]
    public void TheLightMeshReadDeclinesAMeshOffTheSkyrimLayouts()
        => Assert.Null(NifShapeTextures.Light(new MemoryStream(NifInspectFixtures.BuildSyntheticSe(streamVersion: 130))));

    [Fact]
    public void ThePrunedRecordWalkEqualsTheWholeWalk()
    {
        var mod = new SkyrimMod(Mod, SkyrimRelease.SkyrimSE);
        var armor = mod.Armors.AddNew("HcArmor");
        armor.WorldModel = new GenderedItem<ArmorModel?>(new ArmorModel { Model = new Model { File = new AssetLink<SkyrimModelAssetType>(@"a\m.nif") } },
                                                         new ArmorModel { Model = new Model { File = new AssetLink<SkyrimModelAssetType>(@"a\f.nif") } });
        var efsh = mod.EffectShaders.AddNew("HcFx");
        efsh.FillTexture = new AssetLink<SkyrimTextureAssetType>(@"fx\fill.dds");
        var stat = mod.Statics.AddNew("HcStatic");
        stat.Model = new Model { File = new AssetLink<SkyrimModelAssetType>(@"s\s.nif") };
        foreach (var rec in new Mutagen.Bethesda.Plugins.Records.IMajorRecordGetter[] { armor, efsh, stat })
        {
            var whole = TextureReachHarvest.Of(rec, prune: false, out _)!;
            var pruned = TextureReachHarvest.Of(rec, prune: true, out _)!;
            Assert.Equal(Describe(whole), Describe(pruned));
        }
        Assert.Equal(@"textures\fx\fill.dds", TextureReachHarvest.Of(efsh, true, out _)!.Textures.Single());
        Assert.Contains(typeof(IArmorGetter), TextureReachHarvest.RecordTypes);
        Assert.DoesNotContain(typeof(IKeywordGetter), TextureReachHarvest.RecordTypes);   // a keyword can list no path, so the light harvest skips its group
    }

    static string Describe(ReachRecord r) => string.Join(";", r.Models.Select(m => m.Mesh + "/" + string.Join(",", m.Alternates))) + "|" + string.Join(";", r.Textures)
                                            + "|" + string.Join(";", r.TextureSetSlots);

    [Theory]
    [InlineData(105u, BsaBuilder.Compressed)]   // SSE, compressed by default: an LZ4 frame
    [InlineData(105u, 0u)]                      // SSE, stored
    [InlineData(104u, 0u)]                      // LE, stored
    public void TheArchiveHeadReadEqualsTheWholeEntry(uint version, uint compress)
        => HeadAndWhole(version, compress, (whole, head) =>
        {
            Assert.Null(head.Error);
            Assert.Equal(whole.Bytes!.LongLength, head.Length);
            Assert.Equal(whole.Bytes[..TextureHeader.HeadLength], head.Head);
        });

    /// <summary>Pins unchanged behaviour: Mutagen's LE (v104) zlib entry stream throws on its Length, so neither the whole
    /// read nor the head read of a compressed LE entry reads; both say why, in the same sentence.</summary>
    [Fact]
    public void AnLeCompressedEntryReadsNeitherWholeNorHead()
        => HeadAndWhole(104u, BsaBuilder.Compressed, (whole, head) =>
        {
            Assert.Null(whole.Bytes);
            Assert.Null(head.Head);
            Assert.Contains("Length is not supported", whole.Error);
            Assert.Equal(whole.Error, head.Error);
        });

    static void HeadAndWhole(uint version, uint compress, Action<(byte[]? Bytes, string? Error), (byte[]? Head, long Length, string? Error)> check)
    {
        // Patterned, so a compressed entry's blocks are compressed, not stored (random bytes would not compress).
        var data = Enumerable.Range(0, 200_000).Select(i => (byte)(i % 97 ^ i / 1000)).ToArray();
        "DDS "u8.CopyTo(data);
        var dir = Path.Combine(Path.GetTempPath(), "hc-reach-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var bsa = Path.Combine(dir, "Head.bsa");
            var archive = BsaBuilder.Build(version, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames | compress,
                                           new[] { (@"textures\head", new[] { ("t.dds", data) }) });
            if (compress != 0) Assert.True(archive.Length < data.Length / 2, "the entry is stored compressed");
            File.WriteAllBytes(bsa, archive);
            using var assets = AssetResolver.Build("", "", dir, Array.Empty<string>(), new[] { new ActiveArchive(bsa, "Head.esp", 0) });
            var view = assets.Capture();
            var source = view.ResolveForPlacement(@"textures\head\t.dds").Sources.Single();
            check(view.ReadSource(source), view.ReadHead(source, TextureHeader.HeadLength));
        }
        finally
        {
            GC.Collect(); GC.WaitForPendingFinalizers();   // a failed LE zlib read leaves its file handle to the finalizer
            Directory.Delete(dir, true);
        }
    }

    // ---- one call over a synthetic instance ----

    /// <summary>HcTr.esp's misc item names a loose mesh; a SkyPatcher line that filters by mod name (no listed target)
    /// gives it a mesh that HcTr.bsa and the wider-only HcTr - Meshes.bsa both hold, at the plugin's one rank.</summary>
    static TextureReach ReachOverInstance()
    {
        var root = Path.Combine(Path.GetTempPath(), "hc-reach-run-" + Guid.NewGuid().ToString("N"));
        try
        {
            var instance = SyntheticInstance.Create(root);
            var mod = new SkyrimMod(ModKey.FromFileName("HcTr.esp"), SkyrimRelease.SkyrimSE);
            var misc = mod.MiscItems.AddNew("HcTrMisc");
            misc.Model = new Model { File = new AssetLink<SkyrimModelAssetType>(@"reach\a.nif") };
            SyntheticInstance.WriteMod(instance, "HcTr", mod);
            var dir = Path.Combine(instance, "mods", "HcTr");
            Directory.CreateDirectory(Path.Combine(dir, "meshes", "reach"));
            File.WriteAllBytes(Path.Combine(dir, "meshes", "reach", "a.nif"), Mesh(100, new Lit("A", BSLightingShaderType.Default, 0, 0, Slots("a", 1))));
            var c = Mesh(100, new Lit("C", BSLightingShaderType.Default, 0, 0, Slots("c", 1)));
            foreach (var bsa in new[] { "HcTr.bsa", "HcTr - Meshes.bsa" })
                File.WriteAllBytes(Path.Combine(dir, bsa), BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames,
                                                                           new[] { (@"meshes\reach", new[] { ("c.nif", c) }) }));
            SkyPatcherSwitchesFile.Write(dir);
            var ini = Path.Combine(dir, "SKSE", "Plugins", "SkyPatcher", "misc");
            Directory.CreateDirectory(ini);
            File.WriteAllText(Path.Combine(ini, "reach.ini"), "filterByModNames=HcTr.esp:model=reach/c.nif\r\n");
            SyntheticInstance.WriteProfile(instance, new[] { "# header", "+HcTr" }, new[] { "# header", "HcTr.esp" }, new[] { "*HcTr.esp" });
            using var svc = HousecarlMcp.LoadOrderService.WithInstance(instance, 0, new UserConfigStore(Path.Combine(root, "user.json")));
            return HousecarlMcp.TextureReachRun.Build(svc, new HousecarlMcp.TextureReachRun.Options(true));
        }
        finally { try { Directory.Delete(root, true); } catch { /* temp */ } }
    }

    [Fact]
    public void ASkyPatcherLineWithNoListedTargetSetsTheMeshReachReads()
    {
        var reach = ReachOverInstance();
        Assert.Equal(new[] { new FormKey(ModKey.FromFileName("HcTr.esp"), 0x800) }, reach.Of(@"textures\c\s0.dds").Single().Records);
        Assert.Empty(reach.Of(@"textures\a\s0.dds"));   // the replayed copy stands in for the winner
    }

    [Fact]
    public void AnArchiveWinnerAtTheWiderArchivesRankIsBindingUncertain()
        => Assert.True(ReachOverInstance().Of(@"textures\c\s0.dds").Single().BsaBindingUncertain);

    /// <summary>A stream that will not seek, as an archive entry's unpacking stream will not.</summary>
    sealed class NoSeek(byte[] b) : MemoryStream(b, false)
    {
        public override bool CanSeek => false;
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }
}
