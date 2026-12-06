using System.Text.Json;
using HousecarlCore;
using HousecarlMcp;
using Xunit;
using S = HousecarlMcpTests.NifSourceSoleWorld;
using W = HousecarlMcpTests.NifSourceLaneWorld;

namespace HousecarlMcpTests;

/// <summary>A ticked mod whose root archive holds the only copy of a path; <c>bound</c> says whether its active plugin
/// binds that archive (so the path resolves to it) or a plugin of another mod is the only one active.</summary>
public abstract class NifArchiveWorld : IDisposable
{
    public string Root { get; }
    public LoadOrderService Svc { get; }

    protected NifArchiveWorld(string mod, string rel, string stem, bool bound)
    {
        Root = Path.Combine(Path.GetTempPath(), "hc-nif-" + stem.ToLowerInvariant() + "-" + Guid.NewGuid().ToString("N"));
        var inst = Path.Combine(Root, "inst");
        var (mods, prof) = NifSourceLaneInstance.Make(inst);
        var pluginMod = bound ? mod : "Base";
        var plugin = (bound ? stem : "Base") + ".esp";
        Directory.CreateDirectory(Path.Combine(mods, pluginMod));
        File.WriteAllText(Path.Combine(mods, pluginMod, plugin), "x");
        Directory.CreateDirectory(Path.Combine(mods, mod));
        File.WriteAllBytes(Path.Combine(mods, mod, stem + ".bsa"), NifSourceLaneInstance.Archive(rel, NifInspectFixtures.BuildSyntheticSe()));
        NifSourceLaneInstance.Profile(prof, new[] { plugin }, new[] { "*" + plugin },
                                      bound ? new[] { "+" + mod } : new[] { "+Base", "+" + mod });
        Svc = LoadOrderService.WithInstance(inst, 0, new UserConfigStore(Path.Combine(Root, "u.json")));
    }

    public void Dispose()
    {
        Svc.Dispose();
        try { Directory.Delete(Root, true); } catch { /* temp cleanup best-effort */ }
    }
}

/// <summary>A ticked mod whose root archive no active plugin binds, holding the only copy of <see cref="Rel"/>.</summary>
public sealed class NifUnboundArchiveWorld() : NifArchiveWorld(Mod, Rel, "Unbound", bound: false)
{
    public const string Mod = "Unbound Archive";
    public const string Rel = @"meshes\hcprobe\unbound.nif";
}

/// <summary>A ticked mod whose only copy of <see cref="Rel"/> is inside the archive its active plugin binds, so the path
/// resolves to that archive.</summary>
public sealed class NifBoundArchiveWorld() : NifArchiveWorld(Mod, Rel, "Bound", bound: true)
{
    public const string Mod = "Bound Archive";
    public const string Rel = @"meshes\hcprobe\bound.nif";
}

/// <summary>#1499: the NIF tools' off-order line says where the bytes came from, without place's clause about "the copy
/// just placed"; place keeps its whole line, text and json.</summary>
[Trait("tier", "integration")]
public sealed class NifOffOrderLineTests : IClassFixture<NifSourceLaneWorld>, IClassFixture<NifUnboundArchiveWorld>, IClassFixture<PlaceOffOrderWorld>
{
    const string PlaceTail = "copy just placed";

    readonly NifSourceLaneWorld _w;
    readonly NifUnboundArchiveWorld _unbound;
    readonly PlaceOffOrderWorld _place;
    public NifOffOrderLineTests(NifSourceLaneWorld w, NifUnboundArchiveWorld unbound, PlaceOffOrderWorld place)
        => (_w, _unbound, _place) = (w, unbound, place);

    [Fact]
    public void NifInspectOfAnUntickedModSaysWhereTheBytesCameFromWithoutPlacesClause()
    {
        var text = NifTools.NifInspect(_w.Svc, new[] { W.FaceRel }, source_provider: W.PrefixMod);

        Assert.Contains("NOT enabled in MO2", text);
        Assert.Contains("the bytes are that mod's.", text);
        Assert.DoesNotContain(PlaceTail, text);
    }

    [Fact]
    public void NifSetFromAnUntickedModSaysTheSameAndKeepsItsWinLine()
    {
        using var own = new NifSourceSoleWorld();

        var text = NifTools.NifSet(own.Svc, paths: new[] { S.SoleRel }, op: "set_flags", target: "GuardShape",
                                   flags: "0x800000E", source_provider: S.SoleMod, patch: "NifSole");

        Assert.Contains("NOT enabled in MO2", text);
        Assert.Contains("the bytes are that mod's.", text);
        Assert.DoesNotContain(PlaceTail, text);
        Assert.Contains("TO MAKE IT WIN: nothing else provides this path — once 'houseCARL - NifSole' is enabled in MO2, "
                        + "the edited copy wins. 'Wrote it' is not 'it wins' until you do.", text);
    }

    [Fact]
    public void NifInspectOfATickedModsUnboundArchiveCarriesNoPlaceClause()
    {
        var text = NifTools.NifInspect(_unbound.Svc, new[] { NifUnboundArchiveWorld.Rel }, source_provider: NifUnboundArchiveWorld.Mod);

        Assert.Contains("root archive the engine does NOT load", text);
        Assert.Contains("the bytes are that mod's.", text);
        Assert.DoesNotContain(PlaceTail, text);
    }

    // Unchanged: place's line, byte for byte, on each arm.
    [Theory]
    [InlineData(true, AssetKind.Bsa, "read from 'M', out of a root archive the engine does NOT load (no active plugin binds it) — you named the mod, so houseCARL looked inside its own archives; the bytes are that mod's, and nothing about that archive has to change for the copy just placed")]
    [InlineData(true, AssetKind.Loose, "read from 'M', a mod folder that IS enabled in MO2, but whose folder did not read this build — you named it, so houseCARL read the file off disk; the bytes are that mod's")]
    [InlineData(false, AssetKind.Loose, "read from 'M', a mod folder that is NOT enabled in MO2 — you named it, so houseCARL read it off disk; the bytes are that mod's, and enabling it is not required for the copy just placed")]
    public void PlacesOffOrderLineIsUnchanged(bool ownerEnabled, AssetKind kind, string line)
        => Assert.Equal(line, WriteSentences.PlaceSourceOffOrder("M", ownerEnabled, kind));

    // Unchanged: place's text and json still carry the clause.
    [Fact]
    public void PlaceTextAndJsonStillEndForTheCopyJustPlaced()
    {
        const string line = "read from 'Disabled1', a mod folder that is NOT enabled in MO2 — you named it, so houseCARL "
                          + "read it off disk; the bytes are that mod's, and enabling it is not required for the copy just placed";
        var target = new[] { new PlaceTarget { Path = PlaceOffOrderWorld.OnlyDisabled } };

        var text = PlaceTools.Place(_place.Svc, target, source_provider: "Disabled1", patch: "OffLineText");
        var json = PlaceTools.Place(_place.Svc, target, source_provider: "Disabled1", patch: "OffLineJson", format: "json");

        Assert.Contains(line + "\n", text);
        Assert.Equal(line, Find(JsonDocument.Parse(json).RootElement, "source_off_order_note"));
    }

    static string? Find(JsonElement e, string key)
    {
        if (e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject())
                if (p.NameEquals(key)) return p.Value.GetString();
                else if (Find(p.Value, key) is { } hit) return hit;
        if (e.ValueKind == JsonValueKind.Array)
            foreach (var x in e.EnumerateArray())
                if (Find(x, key) is { } hit) return hit;
        return null;
    }
}
