using System.Globalization;
using NiflySharp;
using NiflySharp.Blocks;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>Synthetic Skyrim SE meshes the nif_set tests write against, authored through NiflySharp at test time so no
/// third-party mesh ships in the repo. Moved here from the retired nif-set-guard probe.</summary>
static class NifSetMeshes
{
    /// <summary>The main mesh's asset-reference header string: a BODYTRI value, not any shape or node's name.</summary>
    public const string GuardTriPath = @"meshes\actors\character\character assets\guard.tri";

    /// <summary>The slot-6 path the textured mesh carries, a facegen facetint like the one the probe's smoke mesh had.</summary>
    public const string FaceTintPath = @"textures\actors\character\facegendata\facetint\guard.esp\00000001.dds";

    static NiVersion Se => new() { FileVersion = NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 };

    public static byte[] Save(NifFile f, NifFileSaveOptions? options = null)
    {
        using var ms = new MemoryStream();
        Assert.Equal(0, f.Save(ms, options));
        return ms.ToArray();
    }

    /// <summary>Root, a GuardChildA node, a full GuardShape (flags 0x400000E, scale 1.25, alpha 0x12ED/128, partitions
    /// 30 and 31), a BareShape carrying none of those, and a BODYTRI extra-data string on the root.</summary>
    public static byte[] Guard()
    {
        var f = new NifFile();
        f.Create(Se, withRootNode: true);
        var root = f.GetRootNodes().First();
        root.Name = new NiStringRef("GuardRoot"); root.Flags_ui = 0xE;

        root.Children.AddBlockRef(f.AddBlock(new NiNode { Name = new NiStringRef("GuardChildA"), Flags_ui = 0x40000E }));

        var shape = new BSTriShape { Name = new NiStringRef("GuardShape"), Flags_ui = 0x400000E, Scale = 1.25f };
        root.Children.AddBlockRef(f.AddBlock(shape));
        var alpha = new NiAlphaProperty { Threshold = 128 }; alpha.Flags.Value = 0x12ED;
        shape.AlphaPropertyRef = new NiBlockRef<NiAlphaProperty>(f.AddBlock(alpha));
        shape.SkinInstanceRef = new NiBlockRef<NiObject>(f.AddBlock(Dismember(30, 31)));

        root.Children.AddBlockRef(f.AddBlock(new BSTriShape { Name = new NiStringRef("BareShape"), Flags_ui = 0x400000E, Scale = 1f }));

        var tri = new NiStringExtraData { Name = new NiStringRef("BODYTRI"), StringData = new NiStringRef(GuardTriPath) };
        root.ExtraDataList ??= new NiBlockRefArray<NiExtraData>();
        root.ExtraDataList.AddBlockRef(f.AddBlock(tri));
        root.NumExtraDataList = (uint)root.ExtraDataList.Count;
        return Save(f);
    }

    /// <summary>TwoTri's first BODYTRI value: a stale path, first in the string table.</summary>
    public const string StaleTriPath = @"armor\amuletsandrings\akatosh\ancientnordamulet.tri";

    /// <summary>TwoTri's second BODYTRI value: the right path, after the stale one in the table.</summary>
    public const string RightTriPath = @"armor\amuletsandrings\ancientnord\ancientnordamulet.tri";

    /// <summary>Shaped like a BodySlide amulet (#1471): TwoTriShape carries two BODYTRI extra-data strings, stale then
    /// right, and a TwoTriTail node's name follows both in the table, so pointing the stale ref at the right string
    /// renumbers every later index. <paramref name="staleCopies"/> extra-data blocks hold the stale value.</summary>
    public static byte[] TwoTri(int staleCopies = 1)
    {
        var f = new NifFile();
        f.Create(Se, withRootNode: true);
        var root = f.GetRootNodes().First();
        root.Name = new NiStringRef("TwoTriRoot"); root.Flags_ui = 0xE;
        root.Children.AddBlockRef(f.AddBlock(new NiNode { Name = new NiStringRef("TwoTriBone"), Flags_ui = 0xE }));

        var shape = new BSTriShape { Name = new NiStringRef("TwoTriShape"), Flags_ui = 0x400000E, Scale = 1.5f };
        root.Children.AddBlockRef(f.AddBlock(shape));
        shape.ExtraDataList ??= new NiBlockRefArray<NiExtraData>();
        foreach (var p in Enumerable.Repeat(StaleTriPath, staleCopies).Append(RightTriPath))
            shape.ExtraDataList.AddBlockRef(f.AddBlock(new NiStringExtraData { Name = new NiStringRef("BODYTRI"), StringData = new NiStringRef(p) }));
        shape.NumExtraDataList = (uint)shape.ExtraDataList.Count;

        root.Children.AddBlockRef(f.AddBlock(new NiNode { Name = new NiStringRef("TwoTriTail"), Flags_ui = 0x2E }));
        return Save(f);
    }

    /// <summary>A mesh's bytes loaded, asserting the load succeeded.</summary>
    public static NifFile Load(byte[] bytes)
    {
        var nif = new NifFile();
        using (var ms = new MemoryStream(bytes)) Assert.Equal(0, nif.Load(ms));
        return nif;
    }

    /// <summary>Each block's string values, in block order.</summary>
    public static List<string[]> StringValues(byte[] bytes)
    {
        var nif = Load(bytes);
        return nif.Blocks.Select(b => b?.StringRefs?.Select(r => r?.String ?? "").ToArray() ?? Array.Empty<string>()).ToList();
    }

    /// <summary>The block id of the first block satisfying <paramref name="match"/>.</summary>
    public static int BlockIndex(byte[] bytes, Func<NiflySharp.INiObject, bool> match)
    {
        var nif = Load(bytes);
        return nif.Blocks.ToList().FindIndex(b => b is not null && match(b));
    }

    static BSDismemberSkinInstance Dismember(params int[] parts)
    {
        var skin = new BSDismemberSkinInstance
        {
            Partitions = parts.Select(p => new NiflySharp.Structs.BodyPartList
            {
                BodyPart = (NiflySharp.Enums.BSDismemberBodyPartType)p, PartFlag = (NiflySharp.Enums.BSPartFlag)257,
            }).ToList(),
        };
        skin.NumPartitions = (uint)skin.Partitions.Count;
        return skin;
    }

    /// <summary>A head-like shape with a lighting shader, a nine-slot texture set whose slot 6 is a facetint, flags and
    /// two partitions: the synthetic stand-in for the probe's real facegen smoke mesh.</summary>
    public static byte[] Textured() => Textured(new[]
    {
        @"textures\actors\character\female\femalehead.dds", @"textures\actors\character\female\femalehead_msn.dds",
        "", "", "", "", FaceTintPath, "", "",
    });

    /// <summary>The same head-like mesh with its texture set holding <paramref name="slots"/> as given.</summary>
    public static byte[] Textured(IReadOnlyList<string> slots)
    {
        var f = new NifFile();
        f.Create(Se, withRootNode: true);
        var root = f.GetRootNodes().First();
        root.Name = new NiStringRef("FaceRoot"); root.Flags_ui = 0xE;

        var texSet = new BSShaderTextureSet { Textures = slots.Select(s => new NiString4(s, false)).ToList() };
        texSet.NumTextures = (uint)texSet.Textures.Count;
        var shader = new BSLightingShaderProperty
        {
            Type = NiflySharp.Helpers.ShaderHelper.ShaderGameType.SK,
            ShaderType_SK_FO4 = NiflySharp.Enums.BSLightingShaderType.FaceTint,
        };
        shader.TextureSetRef = new NiBlockRef<BSShaderTextureSet>(f.AddBlock(texSet));

        var head = new BSTriShape { Name = new NiStringRef("FemaleHead"), Flags_ui = 0x400000E, Scale = 1f };
        head.ShaderPropertyRef = new NiBlockRef<BSShaderProperty>(f.AddBlock(shader));
        head.SkinInstanceRef = new NiBlockRef<NiObject>(f.AddBlock(Dismember(30, 230)));
        root.Children.AddBlockRef(f.AddBlock(head));
        return Save(f);
    }

    /// <summary>LitShape with a BSLightingShaderProperty whose six lighting values are all away from their defaults,
    /// EffShape with a BSEffectShaderProperty, and NoShaderShape with no shader.</summary>
    public static byte[] Shader()
    {
        var f = new NifFile();
        f.Create(Se, withRootNode: true);
        var root = f.GetRootNodes().First(); root.Name = new NiStringRef("ShaderRoot"); root.Flags_ui = 0xE;

        var lit = new BSTriShape { Name = new NiStringRef("LitShape"), Flags_ui = 0x400000E, Scale = 1f };
        root.Children.AddBlockRef(f.AddBlock(lit));
        var lsp = new BSLightingShaderProperty
        {
            Glossiness = 30f,
            SpecularStrength = 1.5f,
            EmissiveMultiple = 2.5f,
            Alpha = 0.5f,
            EmissiveColor = new NiflySharp.Structs.Color4(0.25f, 0.5f, 0.75f, 0f),
            SpecularColor = new NiflySharp.Structs.Color3(1f, 0.5f, 0.25f),
        };
        lit.ShaderPropertyRef = new NiBlockRef<BSShaderProperty>(f.AddBlock(lsp));

        var eff = new BSTriShape { Name = new NiStringRef("EffShape"), Flags_ui = 0x400000E, Scale = 1f };
        root.Children.AddBlockRef(f.AddBlock(eff));
        eff.ShaderPropertyRef = new NiBlockRef<BSShaderProperty>(f.AddBlock(new BSEffectShaderProperty()));

        root.Children.AddBlockRef(f.AddBlock(new BSTriShape { Name = new NiStringRef("NoShaderShape"), Flags_ui = 0x400000E, Scale = 1f }));
        return Save(f);
    }

    /// <summary>The material path the shared shader is named by, a header string.</summary>
    public const string SharedMaterial = @"materials\shared\hair.bgsm";

    /// <summary>One shader, texture set and alpha block linked by Hair, Hairline, an unnamed shape, two shapes named Dup
    /// and the particle system Sparks; Hair and Hairline also share one skin instance, whose skeleton root and bone point
    /// back at nodes. Solo links blocks of its own,
    /// WrongType links the shared texture set through its alpha link, and Dangling's alpha link points past the last block.</summary>
    public static byte[] SharedBlocks()
    {
        var f = new NifFile();
        f.Create(Se, withRootNode: true);
        var root = f.GetRootNodes().First(); root.Name = new NiStringRef("SharedRoot"); root.Flags_ui = 0xE;

        (int Alpha, int Shader, int TexSet) Props(string tex)
        {
            var texSet = new BSShaderTextureSet { Textures = new[] { tex, "", "", "", "", "", "", "", "" }.Select(s => new NiString4(s, false)).ToList() };
            texSet.NumTextures = (uint)texSet.Textures.Count;
            int ts = f.AddBlock(texSet);
            var shader = new BSLightingShaderProperty { Type = NiflySharp.Helpers.ShaderHelper.ShaderGameType.SK, Glossiness = 20f };
            shader.TextureSetRef = new NiBlockRef<BSShaderTextureSet>(ts);
            var alpha = new NiAlphaProperty { Threshold = 128 }; alpha.Flags.Value = 0x12ED;
            return (f.AddBlock(alpha), f.AddBlock(shader), ts);
        }
        var shared = Props(@"textures\hair\shared.dds");
        ((BSLightingShaderProperty)f.Blocks[shared.Shader]).Name = new NiStringRef(SharedMaterial);
        // The shared skin points back at the scene graph, as a real skin does: its skeleton root and a bone node.
        var hairSkin = Dismember(31);
        int bone = f.AddBlock(new NiNode { Name = new NiStringRef("HairBone"), Flags_ui = 0xE });
        root.Children.AddBlockRef(bone);
        f.GetBlockIndex(root, out int rootId);
        hairSkin.SkeletonRoot = new NiBlockPtr<NiNode>(rootId);
        hairSkin.Bones = new NiBlockPtrArray<NiNode>();
        hairSkin.Bones.AddBlockRef(bone);
        hairSkin.NumBones = 1;
        int skin = f.AddBlock(hairSkin);

        // BSTriShape and NiParticleSystem share no settable type for these two links, hence two setters.
        void Link(NiGeometry g, (int Alpha, int Shader, int TexSet) p)
        {
            g.AlphaPropertyRef = new NiBlockRef<NiAlphaProperty>(p.Alpha);
            g.ShaderPropertyRef = new NiBlockRef<BSShaderProperty>(p.Shader);
        }
        BSTriShape Tri(string name, (int Alpha, int Shader, int TexSet)? p)
        {
            var s = new BSTriShape { Name = new NiStringRef(name), Flags_ui = 0x400000E, Scale = 1f };
            if (p is { } props) { s.AlphaPropertyRef = new NiBlockRef<NiAlphaProperty>(props.Alpha); s.ShaderPropertyRef = new NiBlockRef<BSShaderProperty>(props.Shader); }
            root.Children.AddBlockRef(f.AddBlock(s));
            return s;
        }
        Tri("Hair", shared).SkinInstanceRef = new NiBlockRef<NiObject>(skin);
        Tri("Hairline", shared).SkinInstanceRef = new NiBlockRef<NiObject>(skin);
        Tri("", shared);
        Tri("Dup", shared);
        Tri("Dup", shared);
        var sparks = new NiParticleSystem { Name = new NiStringRef("Sparks"), Flags_ui = 0x8000E, Scale = 1f };
        Link(sparks, shared);
        root.Children.AddBlockRef(f.AddBlock(sparks));
        Tri("Solo", Props(@"textures\solo.dds")).SkinInstanceRef = new NiBlockRef<NiObject>(f.AddBlock(Dismember(32)));
        Tri("WrongType", null).AlphaPropertyRef = new NiBlockRef<NiAlphaProperty>(shared.TexSet);
        Tri("Dangling", null).AlphaPropertyRef = new NiBlockRef<NiAlphaProperty>(9999);
        return Save(f);
    }

    /// <summary>Shaped like DynDOLOD's creek LOD (AEFABBF6): Foam and Foam2 share one alpha block, one effect shader
    /// carrying a float controller (interpolator, float data), one geometry data, one extra-data string and one skin
    /// instance with its skin data and partition. Earring and Earring2 each have their own shader over one texture set.</summary>
    public static byte[] SharedEffect()
    {
        var f = new NifFile();
        f.Create(Se, withRootNode: true);
        var root = f.GetRootNodes().First(); root.Name = new NiStringRef("EffectRoot"); root.Flags_ui = 0xE;

        var interp = new NiFloatInterpolator { Data = new NiBlockRef<NiFloatData>(f.AddBlock(new NiFloatData())) };
        var ctrl = new BSEffectShaderPropertyFloatController { Interpolator = new NiBlockRef<NiInterpolator>(f.AddBlock(interp)) };
        var shader = new BSEffectShaderProperty { Controller = new NiBlockRef<NiTimeController>(f.AddBlock(ctrl)) };
        int sh = f.AddBlock(shader);
        var alpha = new NiAlphaProperty { Threshold = 128 }; alpha.Flags.Value = 0x12ED;
        int al = f.AddBlock(alpha);
        int geo = f.AddBlock(new NiTriShapeData());
        int ed = f.AddBlock(new NiStringExtraData { Name = new NiStringRef("Note"), StringData = new NiStringRef("foam") });
        var skin = Dismember(32);
        skin.Data = new NiBlockRef<NiSkinData>(f.AddBlock(new NiSkinData()));
        skin.SkinPartition = new NiBlockRef<NiSkinPartition>(f.AddBlock(new NiSkinPartition()));
        int sk = f.AddBlock(skin);
        foreach (var name in new[] { "Foam", "Foam2" })
        {
            var s = new NiTriShape
            {
                Name = new NiStringRef(name), Flags_ui = 0xE, Scale = 1f,
                DataRef = new NiBlockRef<NiGeometryData>(geo), AlphaPropertyRef = new NiBlockRef<NiAlphaProperty>(al),
                ShaderPropertyRef = new NiBlockRef<BSShaderProperty>(sh), SkinInstanceRef = new NiBlockRef<NiSkinInstance>(sk),
                ExtraDataList = new NiBlockRefArray<NiExtraData>(), NumExtraDataList = 1,
            };
            s.ExtraDataList.AddBlockRef(ed);
            root.Children.AddBlockRef(f.AddBlock(s));
        }

        var texSet = new BSShaderTextureSet { Textures = new[] { @"textures\earring.dds", "", "", "", "", "", "", "", "" }.Select(t => new NiString4(t, false)).ToList() };
        texSet.NumTextures = (uint)texSet.Textures.Count;
        int ts = f.AddBlock(texSet);
        foreach (var name in new[] { "Earring", "Earring2" })
        {
            var lit = new BSLightingShaderProperty { Type = NiflySharp.Helpers.ShaderHelper.ShaderGameType.SK, TextureSetRef = new NiBlockRef<BSShaderTextureSet>(ts) };
            var s = new BSTriShape { Name = new NiStringRef(name), Flags_ui = 0x400000E, Scale = 1f, ShaderPropertyRef = new NiBlockRef<BSShaderProperty>(f.AddBlock(lit)) };
            root.Children.AddBlockRef(f.AddBlock(s));
        }
        return Save(f);
    }

    /// <summary>One shape, Neg, whose alpha link reads -2 on disk, below the -1 that means no link. NiflySharp loads it
    /// but will not save it, so the link is saved as a marker index and patched in the bytes.</summary>
    public static byte[] NegativeLink()
    {
        const int marker = 0x5A5A5A5A;
        var f = new NifFile();
        f.Create(Se, withRootNode: true);
        var root = f.GetRootNodes().First(); root.Name = new NiStringRef("NegRoot"); root.Flags_ui = 0xE;
        root.Children.AddBlockRef(f.AddBlock(new BSTriShape
        {
            Name = new NiStringRef("Neg"), Flags_ui = 0x400000E, Scale = 1f, AlphaPropertyRef = new NiBlockRef<NiAlphaProperty>(marker),
        }));
        var bytes = Save(f);
        var m = BitConverter.GetBytes(marker);
        int at = bytes.AsSpan().IndexOf(m);
        Assert.True(at >= 0 && bytes.AsSpan(at + 1).IndexOf(m) < 0, "the marker index must occur exactly once");
        BitConverter.GetBytes(-2).CopyTo(bytes, at);
        return bytes;
    }

    /// <summary>Two shapes both named 'Dup'.</summary>
    public static byte[] DupNames()
    {
        var f = new NifFile();
        f.Create(Se, withRootNode: true);
        var root = f.GetRootNodes().First(); root.Name = new NiStringRef("Root"); root.Flags_ui = 0xE;
        root.Children.AddBlockRef(f.AddBlock(new BSTriShape { Name = new NiStringRef("Dup"), Flags_ui = 0x400000E, Scale = 1f }));
        root.Children.AddBlockRef(f.AddBlock(new BSTriShape { Name = new NiStringRef("Dup"), Flags_ui = 0x400000E, Scale = 1f }));
        return Save(f);
    }

    /// <summary>A stream-83 (Oldrim) mesh; authoring failures surface as the exception or a failed assert with the reason.</summary>
    public static byte[] NonSe()
    {
        var f = new NifFile();
        f.Create(new NiVersion { FileVersion = NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 83 }, withRootNode: true);
        var root = f.GetRootNodes().First(); root.Name = new NiStringRef("GuardShape"); root.Flags_ui = 0xE;
        var bytes = Save(f);
        var back = NifService.Inspect(bytes);
        Assert.True(back.Inspect is { IsSkyrimSE: false }, $"the stream-83 fixture did not read back as non-SE: {back.Error ?? "it read as SE"}");
        return bytes;
    }

    /// <summary>The Guard mesh with GuardShape's flags AND GuardChildA's flags changed, plus both block ids.</summary>
    public static (byte[] Edited, int ShapeIdx, int ChildIdx) TwoBlockEdit(byte[] guard)
    {
        var nif = new NifFile();
        using (var ms = new MemoryStream(guard)) nif.Load(ms);
        var shape = nif.GetShapes().First(s => s.Name?.String == "GuardShape");
        var child = nif.Blocks.OfType<NiNode>().First(n => n.Name?.String == "GuardChildA");
        ((NiAVObject)shape).Flags_ui = 0x800000E;
        child.Flags_ui = 0x123456;
        nif.GetBlockIndex(shape, out int shapeIdx);
        nif.GetBlockIndex(child, out int childIdx);
        return (Save(nif), shapeIdx, childIdx);
    }

    /// <summary>Root, a Mouth node, and a skinned shape Eyes (three vertices) whose skin partition stores its vertices
    /// with eye data or without: the shape's own vertex layout is patched in the bytes, as a save would copy it over
    /// the partition's. Shaped like Serana's head (partition with, shape without) and Aval Atheron's (the reverse).</summary>
    public static byte[] SkinnedEyes(bool shapeHasEye, bool partitionHasEye)
    {
        byte[] Build(bool eye)
        {
            var f = new NifFile();
            f.Create(Se, withRootNode: true);
            var root = f.GetRootNodes().First(); root.Name = new NiStringRef("EyesRoot"); root.Flags_ui = 0xE;
            root.Children.AddBlockRef(f.AddBlock(new NiNode { Name = new NiStringRef("Mouth"), Flags_ui = 0xE, Scale = 1f }));
            var shape = new BSTriShape { Name = new NiStringRef("Eyes"), Flags_ui = 0xE, Scale = 1f };
            var tri = new NiflySharp.Structs.Triangle(0, 1, 2);
            shape.Create(Se, new List<System.Numerics.Vector3> { new(0, 0, 0), new(1, 0, 0), new(0, 1, 0) }, new List<NiflySharp.Structs.Triangle> { tri },
                new List<NiflySharp.Structs.TexCoord> { new(0, 0), new(1, 0), new(0, 1) },
                new List<System.Numerics.Vector3> { new(0, 0, 1), new(0, 0, 1), new(0, 0, 1) });
            shape.IsSkinned = true;
            if (eye) shape.SetEyeData(new List<float> { 1, 1, 1 });
            root.Children.AddBlockRef(f.AddBlock(shape));
            var part = new NiflySharp.Structs.SkinPartition
            {
                NumVertices = 3, NumTriangles = 1, Bones = new(), HasVertexMap = false, HasVertexWeights = false, StripLengths = new(),
                HasFaces = true, Triangles = new() { tri }, TrianglesCopy = new() { tri }, HasBoneIndices = false,
                VertexDesc = new NiflySharp.Bitfields.BSVertexDesc(),
            };
            var skin = new BSDismemberSkinInstance { Partitions = new(), NumPartitions = 0 };
            skin.Data = new NiBlockRef<NiSkinData>(f.AddBlock(new NiSkinData()));
            skin.SkinPartition = new NiBlockRef<NiSkinPartition>(f.AddBlock(new NiSkinPartition { Partitions = new() { part }, NumPartitions = 1 }));
            shape.SkinInstanceRef = new NiBlockRef<NiObject>(f.AddBlock(skin));
            return Save(f);
        }
        ulong Desc(byte[] b) => Load(b).GetShapes().OfType<BSTriShape>().Single().VertexDesc.Value;

        var bytes = Build(partitionHasEye);
        if (shapeHasEye == partitionHasEye) return bytes;
        // The shape's layout is the first copy of the word in the file: the shape block is written before its partition.
        var (from, to) = (Desc(bytes), Desc(Build(shapeHasEye)));
        int at = bytes.AsSpan().IndexOf(BitConverter.GetBytes(from));
        BitConverter.GetBytes(to).CopyTo(bytes, at);
        var back = Load(bytes);
        Assert.Equal(to, back.GetShapes().OfType<BSTriShape>().Single().VertexDesc.Value);
        Assert.Equal(from, back.Blocks.OfType<NiSkinPartition>().Single().VertexDesc.Value);
        return bytes;
    }

    /// <summary>Root, a Mouth node, and a shape Strands (three vertices, UVs, normals) whose stored vertex layout gives
    /// the UVs another offset than the library computes and writes. Shaped like Visual Animated Enchants'
    /// L3sChilldrenFX.nif block 70 (UV1 offset 4 on disk, written as 0), or, dynamic, like VHR's 00hairbase.nif hairline.</summary>
    public static byte[] StaleVertexLayout(bool dynamic)
    {
        var f = new NifFile();
        f.Create(Se, withRootNode: true);
        var root = f.GetRootNodes().First(); root.Name = new NiStringRef("StrandsRoot"); root.Flags_ui = 0xE;
        root.Children.AddBlockRef(f.AddBlock(new NiNode { Name = new NiStringRef("Mouth"), Flags_ui = 0xE, Scale = 1f }));
        var shape = dynamic ? new BSDynamicTriShape() : new BSTriShape();
        shape.Name = new NiStringRef("Strands"); shape.Flags_ui = 0xE; shape.Scale = 1f;
        shape.Create(Se, new List<System.Numerics.Vector3> { new(0, 0, 0), new(1, 0, 0), new(0, 1, 0) },
            new List<NiflySharp.Structs.Triangle> { new(0, 1, 2) },
            new List<NiflySharp.Structs.TexCoord> { new(0, 0), new(1, 0), new(0, 1) },
            new List<System.Numerics.Vector3> { new(0, 0, 1), new(0, 0, 1), new(0, 0, 1) });
        root.Children.AddBlockRef(f.AddBlock(shape));
        var bytes = Save(f);

        var desc = Load(bytes).GetShapes().OfType<BSTriShape>().Single().VertexDesc;
        ulong from = desc.Value;
        desc.UV1Offset += 1;
        int at = bytes.AsSpan().IndexOf(BitConverter.GetBytes(from));
        BitConverter.GetBytes(desc.Value).CopyTo(bytes, at);
        Assert.Equal(desc.Value, Load(bytes).GetShapes().OfType<BSTriShape>().Single().VertexDesc.Value);
        return bytes;
    }

    /// <summary>Root whose child list holds Kept and then an empty slot, kept on save the way an exporter that writes
    /// its own lists keeps it.</summary>
    public static byte[] EmptyChildSlot()
    {
        var f = new NifFile();
        f.Create(Se, withRootNode: true);
        var root = f.GetRootNodes().First(); root.Name = new NiStringRef("SlotRoot"); root.Flags_ui = 0xE;
        root.Children.AddBlockRef(f.AddBlock(new NiNode { Name = new NiStringRef("Kept"), Flags_ui = 0xE, Scale = 1f }));
        root.Children.AddBlockRef(-1);
        root.Children.KeepEmptyRefs = true;
        var bytes = Save(f);
        Assert.Equal(2, Load(bytes).Blocks.OfType<NiNode>().Single(n => n.Name?.String == "SlotRoot").Children.Count);
        return bytes;
    }

    /// <summary>Root, a GuardShape, and a NiNode nothing references, kept on save the way an exporter keeps one.</summary>
    public static byte[] Unreferenced()
    {
        var f = new NifFile();
        f.Create(Se, withRootNode: true);
        var root = f.GetRootNodes().First(); root.Name = new NiStringRef("LooseRoot"); root.Flags_ui = 0xE;
        root.Children.AddBlockRef(f.AddBlock(new BSTriShape { Name = new NiStringRef("GuardShape"), Flags_ui = 0xE, Scale = 1f }));
        f.AddBlock(new NiNode { Name = new NiStringRef("Orphan"), Flags_ui = 0xE, Scale = 1f });
        using var ms = new MemoryStream();
        Assert.Equal(0, f.Save(ms, new NifFileSaveOptions { RemoveUnreferencedBlocks = false }));
        Assert.Equal(3, Load(ms.ToArray()).Blocks.Count);
        return ms.ToArray();
    }

    /// <summary>Shaped like Embers XD's fxfirewithembers04.nif: Flame's effect shader carries a float controller whose
    /// interpolator is a manager-controlled NiBlendFloatInterpolator, its array size 0 on disk. The library writes it
    /// back as 2, so the save changes that block.</summary>
    public static byte[] BlendInterpolator()
    {
        var f = new NifFile();
        f.Create(Se, withRootNode: true);
        var root = f.GetRootNodes().First(); root.Name = new NiStringRef("BlendRoot"); root.Flags_ui = 0xE;
        var blend = new NiBlendFloatInterpolator { Flags = NiflySharp.Enums.InterpBlendFlags.ManagerControlled };
        var ctrl = new BSEffectShaderPropertyFloatController { Interpolator = new NiBlockRef<NiInterpolator>(f.AddBlock(blend)) };
        var shader = new BSEffectShaderProperty { Controller = new NiBlockRef<NiTimeController>(f.AddBlock(ctrl)) };
        root.Children.AddBlockRef(f.AddBlock(new BSTriShape
        {
            Name = new NiStringRef("Flame"), Flags_ui = 0xE, Scale = 1f, ShaderPropertyRef = new NiBlockRef<BSShaderProperty>(f.AddBlock(shader)),
        }));
        var bytes = Save(f);

        // The array size is the block's second byte, after the flags byte.
        var nif = new NifFile();
        using (var ms = new MemoryStream(bytes)) Assert.Equal(0, nif.Load(ms));
        int at = bytes.Length - 8;
        for (int i = nif.Blocks.Count - 1; i >= 0; i--) { at -= nif.Header.GetBlockSize(i); if (nif.Blocks[i] is NiBlendFloatInterpolator) break; }
        Assert.Equal(2, (int)bytes[at + 1]);
        bytes[at + 1] = 0;
        return bytes;
    }

    /// <summary>A mesh's bytes with its footer's root list replaced, the way a file whose scene root is not block 0, or
    /// that lists several roots, ends.</summary>
    public static byte[] WithRoots(byte[] mesh, params int[] roots)
        => WithFooter(mesh, BitConverter.GetBytes(roots.Length).Concat(roots.SelectMany(BitConverter.GetBytes)).ToArray());

    /// <summary><paramref name="mesh"/> with its root list replaced by <paramref name="footer"/>'s bytes.</summary>
    public static byte[] WithFooter(byte[] mesh, byte[] footer)
    {
        // A mesh built here has no root list of its own, so the library saves it with one root, block 0: the count 1 and the ref 0.
        Assert.Equal(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 }, mesh[^8..]);
        return mesh[..^8].Concat(footer).ToArray();
    }

    /// <summary>The root list the library reads from <paramref name="bytes"/>.</summary>
    public static int[] RootsOf(byte[] bytes) => [.. Load(bytes).Header.RootBlockIds];

    /// <summary>Shaped like cart01.nif: a BSXFlags at block 0, the scene root a BSFadeNode at block 1 holding GuardShape;
    /// root list [1].</summary>
    public static byte[] ExtraDataFirst()
    {
        var f = new NifFile();
        f.Create(Se);
        var bsx = f.AddBlock(new BSXFlags { Name = new NiStringRef("BSX"), IntegerData = 2 });
        var root = new BSFadeNode { Name = new NiStringRef("CartRoot"), Flags_ui = 0xE, Scale = 1f };
        f.AddBlock(root);
        root.ExtraDataList = new NiBlockRefArray<NiExtraData>();
        root.ExtraDataList.AddBlockRef(bsx);
        root.NumExtraDataList = 1;
        root.Children.AddBlockRef(f.AddBlock(new BSTriShape { Name = new NiStringRef("GuardShape"), Flags_ui = 0xE, Scale = 1f }));
        return WithRoots(Save(f, KeepOrderAndBlocks), 1);
    }

    /// <summary>A save that keeps the built order and every block, spelled here so a fixture does not follow nif_set's options.</summary>
    static NifFileSaveOptions KeepOrderAndBlocks => new() { SortBlocks = false, RemoveUnreferencedBlocks = false };

    /// <summary>Shaped like dlc2vvardenfellplume.nif: block 0 a NiNode holding GuardShape, the scene root a BSFadeNode at
    /// block 1 whose child it is, which nothing references; root list [1].</summary>
    public static byte[] RootAfterItsChild()
    {
        var f = new NifFile();
        f.Create(Se, withRootNode: true);
        var child = f.GetRootNodes().First(); child.Name = new NiStringRef("PlumeChild"); child.Flags_ui = 0xE;
        var root = new BSFadeNode { Name = new NiStringRef("Plume"), Flags_ui = 0xE, Scale = 1f };
        f.AddBlock(root);
        root.Children.AddBlockRef(0);
        child.Children.AddBlockRef(f.AddBlock(new BSTriShape { Name = new NiStringRef("GuardShape"), Flags_ui = 0xE, Scale = 1f }));
        return WithRoots(Save(f, KeepOrderAndBlocks), 1);
    }

    public static NifShape? ShapeOf(byte[]? bytes, string name)
        => bytes is null ? null : NifService.Inspect(bytes).Inspect?.Shapes.FirstOrDefault(s => s.Name == name);

    /// <summary>A nullable shader scalar as invariant text; "(unread)" never equals a number.</summary>
    public static string Fmt(float? v) => v is { } f ? f.ToString(CultureInfo.InvariantCulture) : "(unread)";

    public static string Rgb(NifColor? c) => c is { } k ? $"rgb({Fmt(k.R)},{Fmt(k.G)},{Fmt(k.B)})" : "(unread)";

    /// <summary>A settable lighting value of a type houseCARL does not marshal: the ReallyWrites state no real shader block produces.</summary>
    public sealed class UnmarshalableShaderStandIn { public string Glossiness { get; set; } = ""; }

    /// <summary>A lighting value the class itself declares get-only, so the no-setter answer comes from CanWrite rather than a missing property.</summary>
    public sealed class GetOnlyShaderStandIn { public float Glossiness { get; } = 1f; }
}

/// <summary>A temporary MO2 instance with one enabled mod, FaceMod, carrying <see cref="MeshRel"/> as a loose file and a
/// dummy plugin. Each instance is its own folder with its own user-config store, so consent never leaks between tests.</summary>
sealed class NifSetInstance : IDisposable
{
    public const string MeshRel = @"meshes\actors\character\facegendata\facegeom\Test.esp\00000001.nif";

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "hc-nifset-" + Guid.NewGuid().ToString("N"));
    public string ModDir => Path.Combine(Root, "inst", "mods", "FaceMod");
    public string LoosePath => Path.Combine(ModDir, MeshRel);
    public string StorePath => Path.Combine(Root, "houseCARL.user.json");
    public HousecarlMcp.LoadOrderService Svc { get; }

    public NifSetInstance(byte[] mesh)
    {
        var inst = Path.Combine(Root, "inst");
        var prof = Path.Combine(inst, "profiles", "Default");
        foreach (var d in new[] { ModDir, Path.Combine(inst, "game", "Data"), prof }) Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"),
            "[General]\r\ngameName=Skyrim Special Edition\r\nselected_profile=@ByteArray(Default)\r\ngamePath=@ByteArray("
            + Path.Combine(inst, "game").Replace(@"\", @"\\") + ")\r\n");
        Directory.CreateDirectory(Path.GetDirectoryName(LoosePath)!);
        File.WriteAllBytes(LoosePath, mesh);
        File.WriteAllText(Path.Combine(ModDir, "Dummy.esp"), "x");
        File.WriteAllText(Path.Combine(prof, "loadorder.txt"), "# header\r\nDummy.esp\r\n");
        File.WriteAllText(Path.Combine(prof, "plugins.txt"), "*Dummy.esp\r\n");
        File.WriteAllText(Path.Combine(prof, "modlist.txt"), "# header\r\n+FaceMod\r\n");
        File.WriteAllText(Path.Combine(prof, "Skyrim.ini"), "[Archive]\r\nsResourceArchiveList=\r\n");
        Svc = HousecarlMcp.LoadOrderService.WithInstance(inst, 0, new UserConfigStore(StorePath));
    }

    public void Dispose()
    {
        Svc.Dispose();
        try { Directory.Delete(Root, recursive: true); } catch { /* temp scratch */ }
    }
}
