using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Skyrim.Assets;

namespace HousecarlCore;

// TextureReachHarvest — what one record gives texture reach: the meshes it names with their alternate textures, the
// textures it lists, for a texture-set record its textures by mesh slot, and a head part's texture set. A generic walk
// over the record's property graph, never a per-type field list; the texture-set field order is read off Mutagen's own write.

/// <summary>A mesh a record names, with the alternate textures that swap a named shape's texture set for a record's.</summary>
public sealed record ReachModel(string Mesh, IReadOnlyList<ReachAlternate> Alternates);

/// <summary>One alternate texture: the shape it swaps by name, its 3D index as stored, and the texture-set record it puts there.</summary>
public sealed record ReachAlternate(string Shape, int Index, FormKey TextureSet);

/// <summary>What one record reaches: meshes (Data paths, keyed lower case) with their alternates, textures it lists
/// itself, when it is a texture-set record its textures by the mesh slot each field fills, and when it is a head part
/// the texture-set record it links (<see cref="HeadPartTextureSet"/>).</summary>
public sealed record ReachRecord(FormKey Key, IReadOnlyList<ReachModel> Models, IReadOnlyList<string> Textures,
                                 IReadOnlyList<(int Slot, string Texture)> TextureSetSlots, FormKey? HeadPartTextureSet = null);

public static class TextureReachHarvest
{
    /// <summary>One record's reach, or null when it names no mesh and lists no texture. With <paramref name="prune"/> the
    /// walk skips every property whose type can hold no asset link (<see cref="MayHoldAssets"/>); without it the walk
    /// is <see cref="AssetLinkHarvest"/>'s. <paramref name="unread"/> names the first list Mutagen could not parse.</summary>
    public static ReachRecord? Of(IMajorRecordGetter rec, bool prune, out string? unread)
    {
        unread = null;
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var models = new Dictionary<string, List<ReachAlternate>>(StringComparer.OrdinalIgnoreCase);
        Walk(rec, prune, paths, seen, models, new HashSet<object>(ReferenceEqualityComparer.Instance), 0, ref unread);

        var txst = new List<(int, string)>();
        var txstPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (rec is ITextureSetGetter ts)
            foreach (var (prop, slot) in TextureSetFields.Value)
                if (Path(prop.GetValue(ts) as IAssetLinkGetter) is { } p) { txst.Add((slot, p)); txstPaths.Add(p); }

        foreach (var p in paths)
            if (p.EndsWith(".nif", StringComparison.OrdinalIgnoreCase) && !models.ContainsKey(p)) models[p] = new();
        var textures = paths.Where(p => p.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && !txstPaths.Contains(p)).ToList();
        if (models.Count == 0 && textures.Count == 0 && txst.Count == 0) return null;
        FormKey? headSet = rec is IHeadPartGetter { TextureSet.FormKeyNullable: { IsNull: false } hs } ? hs : null;
        return new ReachRecord(rec.FormKey, models.Select(kv => new ReachModel(kv.Key, kv.Value)).ToList(), textures, txst, headSet);
    }

    /// <summary>An asset link's Data path as a lower-case key, or null when unset.</summary>
    internal static string? Path(IAssetLinkGetter? link)
    {
        string? rel = null;
        try { rel = link?.DataRelativePath.Path; } catch { /* an unset link */ }
        return string.IsNullOrWhiteSpace(rel) ? null : TextureReach.PathKey(rel);
    }

    static void Walk(object node, bool prune, List<string> paths, HashSet<string> seen, Dictionary<string, List<ReachAlternate>> models,
                     HashSet<object> visited, int depth, ref string? unread)
    {
        if (depth > 6 || node is string || !visited.Add(node)) return;

        if (node is IAssetLinkGetter asset)
        {
            if (Path(asset) is { } p && seen.Add(p)) paths.Add(p);
            return;
        }
        if (node is ISimpleModelGetter model && Path(model.File) is { } mesh)
        {
            if (!models.TryGetValue(mesh, out var alts)) models[mesh] = alts = new();
            if (model is IModelGetter { AlternateTextures: { } list })
                foreach (var a in list)
                    alts.Add(new ReachAlternate(a.Name ?? "", a.Index, a.NewTexture.FormKey));
        }

        if (node is IEnumerable en and not IFormLinkGetter)
        {
            var it = en.GetEnumerator();
            using var _ = it as IDisposable;
            while (true)
            {
                object? el;
                try
                {
                    if (!it.MoveNext()) break;
                    el = it.Current;
                }
                catch (Exception ex) when (RecordParseFault.Is(ex))
                {
                    unread ??= $"{ex.GetType().Name}: {ex.Message}";
                    break;
                }
                if (el is not null) Walk(el, prune, paths, seen, models, visited, depth + 1, ref unread);
            }
            return;
        }

        var t = node.GetType();
        if (t.Namespace is null || !t.Namespace.StartsWith("Mutagen.Bethesda", StringComparison.Ordinal)) return;
        if (node is IFormLinkGetter) return;

        foreach (var prop in Props(t, prune))
        {
            object? val;
            try { val = prop.GetValue(node); } catch { continue; }
            if (val is null) continue;
            Walk(val, prune, paths, seen, models, visited, depth + 1, ref unread);
        }
    }

    static readonly ConcurrentDictionary<(Type, bool), PropertyInfo[]> PropMemo = new();

    /// <summary>The readable instance properties the walk descends, all of them or, pruned, those that may hold an asset link.</summary>
    static PropertyInfo[] Props(Type t, bool prune) => PropMemo.GetOrAdd((t, prune), static k =>
        k.Item1.GetProperties(BindingFlags.Public | BindingFlags.Instance)
               .Where(p => p.GetIndexParameters().Length == 0 && p.GetGetMethod() is not null && (!k.Item2 || MayHoldAssets(p.PropertyType)))
               .ToArray());

    static readonly ConcurrentDictionary<Type, bool> HoldMemo = new();
    static readonly Lazy<Type[]> MutagenTypes = new(() =>
        new[] { typeof(ISkyrimModGetter).Assembly, typeof(IMajorRecordGetter).Assembly }
            .SelectMany(a => { try { return a.GetTypes(); } catch (ReflectionTypeLoadException e) { return e.Types.OfType<Type>().ToArray(); } })
            .ToArray());

    /// <summary>Can a value of this declared type hold an asset link, through any property, list element, generic
    /// argument or, for an interface or abstract type, any Mutagen type that extends it? An untyped list from outside
    /// Mutagen is kept; an <c>object</c> property is skipped; the dev-instance equality run holds the pruned walk to the whole one.</summary>
    public static bool MayHoldAssets(Type root) => HoldMemo.GetOrAdd(root, static r =>
    {
        var seen = new HashSet<Type>();
        var stack = new Stack<Type>();
        stack.Push(r);
        while (stack.Count > 0)
        {
            var t = stack.Pop();
            if (!seen.Add(t)) continue;
            if (typeof(IAssetLinkGetter).IsAssignableFrom(t)) return true;
            if (t == typeof(object)) continue;                        // no modelled field: Mutagen types every field it reads (IBinaryItem.BinaryWriteTranslator is one)
            if (t.IsPrimitive || t.IsEnum || t == typeof(string) || typeof(IFormLinkGetter).IsAssignableFrom(t)) continue;
            if (t.IsArray) { stack.Push(t.GetElementType()!); continue; }
            if (t.IsGenericType) foreach (var a in t.GetGenericArguments()) stack.Push(a);
            if (typeof(IEnumerable).IsAssignableFrom(t) && !t.IsGenericType && !t.IsArray
                && (t.Namespace is null || !t.Namespace.StartsWith("Mutagen.Bethesda", StringComparison.Ordinal))) return true;
            if (t.Namespace is null || !t.Namespace.StartsWith("Mutagen.Bethesda", StringComparison.Ordinal)) continue;
            foreach (var iface in t.GetInterfaces().Prepend(t))
                foreach (var p in iface.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    if (p.GetIndexParameters().Length == 0) stack.Push(p.PropertyType);
            if (t.IsInterface || t.IsAbstract)
                foreach (var impl in MutagenTypes.Value)
                    // An interface widens to the getter interfaces that extend it (the walker sees a getter's own
                    // members, and an overlay class adds none that list a path); an abstract class to its subclasses.
                    if (impl != t && !impl.IsGenericTypeDefinition && impl.IsInterface == t.IsInterface && t.IsAssignableFrom(impl)) stack.Push(impl);
        }
        return false;
    });

    /// <summary>The record getter types a plugin's groups hold whose records may list an asset path: the light harvest
    /// reads only these.</summary>
    public static IReadOnlyList<Type> RecordTypes => _recordTypes.Value;
    static readonly Lazy<IReadOnlyList<Type>> _recordTypes = new(() =>
        MutagenGroups.HeldTypes.Where(MayHoldAssets).OrderBy(t => t.Name, StringComparer.Ordinal).ToList());

    /// <summary>Each texture-set field (a Mutagen property) and the mesh slot it fills: the field's subrecord signature
    /// is read off Mutagen's own write of a texture set with every field set, then mapped through the slot table's
    /// TX00-TX07 order. A table field no property writes throws, naming it.</summary>
    public static Lazy<IReadOnlyList<(PropertyInfo Prop, int Slot)>> TextureSetFields { get; } = new(() =>
    {
        var props = typeof(ITextureSetGetter).GetProperties()
                                             .Where(p => typeof(IAssetLinkGetter).IsAssignableFrom(Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType))
                                             .ToList();
        var mod = new SkyrimMod(ModKey.FromFileName("HcTxstFields.esp"), SkyrimRelease.SkyrimSE);
        var ts = mod.TextureSets.AddNew("HcTxstFields");
        foreach (var p in props)
            typeof(TextureSet).GetProperty(p.Name)!.SetValue(ts, new AssetLink<SkyrimTextureAssetType>($"hcfield_{p.Name}.dds"));
        using var ms = new MemoryStream();
        mod.WriteToBinary(ms);
        var bytes = ms.ToArray();
        var bySignature = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
        foreach (var p in props)
        {
            int at = bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes($"hcfield_{p.Name}.dds"));
            if (at >= 6) bySignature[Encoding.ASCII.GetString(bytes, at - 6, 4)] = p;
        }
        return TextureSlotTable.Shipped.Txst
            .Select(f => bySignature.TryGetValue(f.Field, out var p) ? (p, f.Slot)
                         : throw new InvalidOperationException($"texture reach: no texture-set property writes {f.Field}."))
            .ToList();
    });
}
