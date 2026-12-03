using System.Collections.Concurrent;
using System.Text;
using NiflySharp;
using NiflySharp.Blocks;
using NiflySharp.Enums;
using NiflySharp.Helpers;

namespace HousecarlCore;

// NifShapeTextures — per shape of one mesh, what texture reach needs and nothing else: the shape's name, its shader's
// type and flag words, its texture-set paths, its effect-shader textures and its alpha test. Two reads give the same answer: Heavy
// parses the whole mesh through NiflySharp; Light reads the header and only the shape, shader and texture-set blocks,
// skipping every other block by its stored size. Contract in docs/architecture/textures.md, Reach.

/// <summary>One shape's textures: its name and place among the mesh's shapes, its lighting shader's type and flag words
/// (null type off a lighting shader), whether the shader is the Skyrim layout, its texture-set slots, and its
/// effect-shader textures by site, and the alpha-test threshold of its NiAlphaProperty (null when it does not test).</summary>
public sealed record ShapeTextures(int Index, string Shape, uint? ShaderType, uint Flags1, uint Flags2, bool SkyrimLayout,
                                   IReadOnlyList<(int Slot, string Path)> Slots, IReadOnlyList<(string Site, string Path)> Effect,
                                   byte? AlphaTest = null)
{
    /// <summary>What the slot is on this shape by the slot table; null off a Skyrim-layout lighting shader, as
    /// <see cref="NifService.SlotUse"/> answers.</summary>
    public TextureSlotUse? Use(int slot) => SkyrimLayout && ShaderType is { } t
        ? TextureSlotTable.Shipped.Use(slot, (BSLightingShaderType)t, Flags1, Flags2) : null;

    /// <summary>A skin shape an armour addon's skin texture set fills: Skyrim-layout Skin Tint type with SLSF1
    /// FaceGen_RGB_Tint (research texture-skin-face, T2: the type alone also takes 3BA's own-atlas shapes).</summary>
    public bool IsSkin => SkyrimLayout && ShaderType == (uint)BSLightingShaderType.SkinTint
                          && (Flags1 & (uint)SkyrimShaderPropertyFlags1.FaceGen_RGB_Tint) != 0;

    /// <summary>A face shape an NPC's head texture set fills: Skyrim-layout Face Tint type.</summary>
    public bool IsFace => SkyrimLayout && ShaderType == (uint)BSLightingShaderType.FaceTint;

    /// <summary>Every fact as one line, so two reads compare row for row.</summary>
    public string Key() => $"{Index}|{Shape}|{ShaderType}|{Flags1:X8}|{Flags2:X8}|{SkyrimLayout}|"
                           + string.Join(";", Slots.Select(s => $"{s.Slot}={s.Path}")) + "|" + string.Join(";", Effect.Select(e => $"{e.Site}={e.Path}")) + $"|{AlphaTest}";
}

public static class NifShapeTextures
{
    /// <summary>The effect-shader texture sites, in the order NifLinks lists them.</summary>
    public const string EffectSource = "effect source", EffectGreyscale = "effect greyscale", EffectEnvMap = "effect env map",
                        EffectNormal = "effect normal", EffectEnvMask = "effect env mask";

    /// <summary>Every shape's textures from a whole parse through NiflySharp, or why the mesh will not read.</summary>
    public static (IReadOnlyList<ShapeTextures>? Shapes, string? Error) Heavy(byte[] bytes)
    {
        var (nif, err) = NifService.Load(bytes);
        if (nif is null) return (null, err);
        try
        {
            var shapes = new List<ShapeTextures>();
            int index = 0;
            foreach (var shape in nif.GetShapes())
            {
                var name = shape.Name?.String ?? "";
                var slots = new List<(int, string)>();
                var effect = new List<(string, string)>();
                uint? type = null; uint f1 = 0, f2 = 0; bool sk = false;
                switch (nif.GetShader(shape))
                {
                    case BSLightingShaderProperty l:
                        sk = l.Type == ShaderHelper.ShaderGameType.SK;
                        type = (uint)l.ShaderType_SK_FO4; f1 = (uint)l.ShaderFlags_SSPF1; f2 = (uint)l.ShaderFlags_SSPF2;
                        if (l.TextureSetRef is not null && nif.GetBlock(l.TextureSetRef) is BSShaderTextureSet ts)
                            for (int i = 0; i < ts.Textures.Count; i++)
                                if (!string.IsNullOrWhiteSpace(ts.Textures[i]?.Content)) slots.Add((i, ts.Textures[i].Content));
                        break;
                    case BSEffectShaderProperty fx:
                        sk = fx.Type == ShaderHelper.ShaderGameType.SK;
                        f1 = (uint)fx.ShaderFlags_SSPF1; f2 = (uint)fx.ShaderFlags_SSPF2;
                        void Add(string site, string? p) { if (!string.IsNullOrWhiteSpace(p)) effect.Add((site, p)); }
                        Add(EffectSource, fx.SourceTexture?.Content);
                        Add(EffectGreyscale, fx.GreyscaleTexture?.Content);
                        Add(EffectEnvMap, fx.EnvMapTexture?.Content);
                        Add(EffectNormal, fx.NormalTexture?.Content);
                        Add(EffectEnvMask, fx.EnvMaskTexture?.Content);
                        break;
                }
                byte? test = shape.HasAlphaProperty && nif.GetBlock<NiAlphaProperty>(shape.AlphaPropertyRef) is { } ap && ap.Flags.AlphaTest
                    ? ap.Threshold : null;
                shapes.Add(new ShapeTextures(index++, name, type, f1, f2, sk, slots, effect, test));
            }
            return (shapes, null);
        }
        catch (Exception ex) { return (null, $"the mesh parsed but reading its shapes failed — {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>Every shape's textures read off the header and the shape, shader and texture-set blocks alone; null
    /// when the mesh is not a Skyrim LE or SE mesh (20.2.0.7, user version 12, stream 83 or 100) or holds a shape kind
    /// this read does not lay out, so the caller reads it whole. THROWS on bytes that do not lay out as stated; the
    /// caller then reads it whole too. A seekable stream skips the other blocks; any other reads past them.</summary>
    public static IReadOnlyList<ShapeTextures>? Light(Stream stream)
    {
        var r = new BlockReader(stream);
        var line = r.Line();
        if (!line.StartsWith("Gamebryo File Format, Version ", StringComparison.Ordinal)) return null;
        if (r.U32() != 0x14020007 || r.U8() != 1 || r.U32() != 12) return null;
        uint blocks = r.U32();
        uint stream_ = r.U32();
        if (stream_ != 83 && stream_ != 100) return null;
        r.ExportString(); r.ExportString(); r.ExportString();           // author, process script, export script
        int typeCount = r.U16();
        var kinds = new Kind[typeCount];
        for (int i = 0; i < typeCount; i++) kinds[i] = KindOf(r.SizedString());
        var kindOf = new Kind[blocks];
        for (int b = 0; b < blocks; b++)
        {
            int t = r.U16() & 0x7FFF;
            kindOf[b] = t < typeCount ? kinds[t] : Kind.None;
            if (kindOf[b] == Kind.Unsupported) return null;
        }
        var sizes = new uint[blocks];
        for (int b = 0; b < blocks; b++) sizes[b] = r.U32();
        uint stringCount = r.U32();
        r.U32();                                                         // max string length
        var strings = new string[stringCount];
        for (int i = 0; i < stringCount; i++) strings[i] = r.SizedString();
        r.Skip(4L * r.U32());                                            // groups

        int last = Array.FindLastIndex(kindOf, k => k != Kind.None);
        var shapes = new List<(string Name, int Shader, int Alpha)>();
        var alphas = new Dictionary<int, byte?>();
        var shaders = new Dictionary<int, (uint? Type, uint F1, uint F2, int TexSet, List<(string, string)> Effect)>();
        var texSets = new Dictionary<int, List<(int, string)>>();
        string Name(int i) => i >= 0 && i < strings.Length ? strings[i] : "";
        for (int b = 0; b <= last; b++)
        {
            long end = r.Position + sizes[b];
            switch (kindOf[b])
            {
                case Kind.Tri or Kind.Particle or Kind.Geometry:
                {
                    var name = Name(r.I32());
                    r.Skip(4L * r.U32() + 4);                            // extra data refs, controller
                    r.Skip(4 + 12 + 36 + 4 + 4);                         // flags, translation, rotation, scale, collision
                    if (kindOf[b] == Kind.Tri || (kindOf[b] == Kind.Particle && stream_ >= 100)) r.Skip(16 + 4);   // bounding sphere, skin
                    else
                    {
                        r.Skip(8);                                       // data, skin instance
                        r.Skip(8L * r.U32() + 4 + 1);                    // material names and extra data, active material, needs update
                    }
                    shapes.Add((name, r.I32(), r.I32()));                 // shader, alpha property
                    break;
                }
                case Kind.Lighting:
                {
                    uint type = r.U32();
                    r.I32(); r.Skip(4L * r.U32() + 4);                   // name, extra data refs, controller
                    uint f1 = r.U32(), f2 = r.U32();
                    r.Skip(16);                                          // UV offset, UV scale
                    shaders[b] = (type, f1, f2, r.I32(), new());
                    break;
                }
                case Kind.Effect:
                {
                    r.I32(); r.Skip(4L * r.U32() + 4);
                    uint f1 = r.U32(), f2 = r.U32();
                    r.Skip(16);
                    var effect = new List<(string, string)>();
                    void Add(string site, string p) { if (!string.IsNullOrWhiteSpace(p)) effect.Add((site, p)); }
                    Add(EffectSource, r.SizedString());
                    r.Skip(4 + 16 + 16 + 4 + 4);                         // clamp, influence, env LOD, unused; falloff; base colour, scale; soft depth
                    Add(EffectGreyscale, r.SizedString());
                    shaders[b] = (null, f1, f2, -1, effect);             // the env map, normal and env mask textures are stream 130 and later
                    break;
                }
                case Kind.Alpha:
                {
                    r.I32(); r.Skip(4L * r.U32() + 4);                   // name, extra data refs, controller
                    ushort flags = r.U16();
                    byte threshold = r.U8();
                    alphas[b] = (flags & 0x200) != 0 ? threshold : null;  // bit 9: alpha test on
                    break;
                }
                case Kind.TextureSet:
                {
                    uint n = r.U32();
                    var list = new List<(int, string)>();
                    for (int i = 0; i < n; i++) { var p = r.SizedString(); if (!string.IsNullOrWhiteSpace(p)) list.Add((i, p)); }
                    texSets[b] = list;
                    break;
                }
            }
            if (r.Position > end) throw new InvalidDataException($"block {b} reads past its stored size");
            r.Skip(end - r.Position);
        }

        var result = new List<ShapeTextures>(shapes.Count);
        foreach (var (name, shaderRef, alphaRef) in shapes)
        {
            var test = alphas.GetValueOrDefault(alphaRef);
            if (!shaders.TryGetValue(shaderRef, out var sh))
            {
                result.Add(new ShapeTextures(result.Count, name, null, 0, 0, false, Array.Empty<(int, string)>(), Array.Empty<(string, string)>(), test));
                continue;
            }
            var slots = sh.Type is not null && texSets.TryGetValue(sh.TexSet, out var ts) ? ts : new List<(int, string)>();
            result.Add(new ShapeTextures(result.Count, name, sh.Type, sh.F1, sh.F2, true, slots, sh.Effect, test));
        }
        return result;
    }

    enum Kind { None, Tri, Particle, Geometry, Lighting, Effect, TextureSet, Alpha, Unsupported }

    static readonly ConcurrentDictionary<string, Kind> Kinds = new(StringComparer.Ordinal);

    /// <summary>What a block type name is to this read, by the NiflySharp class of that name: a shape laid out as a
    /// BSTriShape, a particle system or another NiGeometry, a lighting or effect shader, a texture set, a shape this read
    /// does not lay out, or none of these.</summary>
    static Kind KindOf(string typeName) => Kinds.GetOrAdd(typeName, static n =>
    {
        var t = typeof(NiTriShape).Assembly.GetType("NiflySharp.Blocks." + n, throwOnError: false);
        if (t is null) return Kind.None;
        if (typeof(BSTriShape).IsAssignableFrom(t)) return Kind.Tri;
        if (typeof(NiParticleSystem).IsAssignableFrom(t)) return Kind.Particle;
        if (typeof(NiGeometry).IsAssignableFrom(t)) return Kind.Geometry;
        if (typeof(INiShape).IsAssignableFrom(t)) return Kind.Unsupported;
        if (typeof(BSLightingShaderProperty).IsAssignableFrom(t)) return Kind.Lighting;
        if (typeof(BSEffectShaderProperty).IsAssignableFrom(t)) return Kind.Effect;
        if (typeof(BSShaderTextureSet).IsAssignableFrom(t)) return Kind.TextureSet;
        if (typeof(NiAlphaProperty).IsAssignableFrom(t)) return Kind.Alpha;
        return Kind.None;
    });

    /// <summary>Little-endian reads off a stream, counting the position; a skip seeks when it can, else reads past.</summary>
    sealed class BlockReader(Stream s)
    {
        readonly byte[] _buf = new byte[8192];
        public long Position { get; private set; }

        Span<byte> Take(int n)
        {
            if (n > _buf.Length) throw new InvalidDataException($"a field of {n} bytes is larger than this read takes");
            s.ReadExactly(_buf, 0, n);
            Position += n;
            return _buf.AsSpan(0, n);
        }

        public byte U8() => Take(1)[0];
        public ushort U16() => BitConverter.ToUInt16(Take(2));
        public uint U32() => BitConverter.ToUInt32(Take(4));
        public int I32() => BitConverter.ToInt32(Take(4));

        public string Line()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < 256; i++) { byte c = U8(); if (c == 0x0A) break; sb.Append((char)c); }
            return sb.ToString();
        }

        public void ExportString() => Skip(U8());

        public string SizedString()
        {
            uint n = U32();
            if (n > _buf.Length) throw new InvalidDataException($"a string of {n} bytes is longer than this read takes");
            return Encoding.Latin1.GetString(Take((int)n)).TrimEnd('\0');
        }

        public void Skip(long n)
        {
            if (n < 0) throw new InvalidDataException("a count is negative");
            if (n == 0) return;
            if (s.CanSeek)
            {
                if (s.Position + n > s.Length) throw new EndOfStreamException();
                s.Seek(n, SeekOrigin.Current);
            }
            else
                for (long left = n; left > 0;)
                {
                    int got = s.Read(_buf, 0, (int)Math.Min(left, _buf.Length));
                    if (got == 0) throw new EndOfStreamException();
                    left -= got;
                }
            Position += n;
        }
    }
}
