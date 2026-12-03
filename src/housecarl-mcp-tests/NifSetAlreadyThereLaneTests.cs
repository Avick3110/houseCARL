using System.ComponentModel;
using System.Reflection;
using HousecarlCore;
using HousecarlMcp;
using Xunit;
using static HousecarlMcpTests.NifSetMeshes;
using W = HousecarlMcpTests.NifSourceLaneWorld;

namespace HousecarlMcpTests;

/// <summary>#1451 on the service lanes: a value already there cuts no folder, overwrites no file, asks for and spends no
/// in-place consent, and names the copy it compared against.</summary>
[Trait("tier", "integration")]
public sealed class NifSetAlreadyThereLaneTests
{
    const string MeshRel = NifSetInstance.MeshRel;
    static readonly byte[] Mesh = Guard();

    /// <summary>GuardShape's flags as both fixtures author them.</summary>
    static NifSetOp[] SameFlags() => new[] { new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: 0x400000E) };

    static NifSetOp[] OtherScale() => new[] { new NifSetOp(NifSetOpKind.SetScale, "GuardShape", Scale: 2f) };

    static string[] ModFolders(string inst) => Directory.GetDirectories(Path.Combine(inst, "mods")).Select(Path.GetFileName).Order().ToArray()!;

    [Fact]
    public void TheDefaultLaneCutsNoFolderAndNamesTheCopyRead()
    {
        using var w = new NifSetInstance(Mesh);
        var before = ModFolders(Path.Combine(w.Root, "inst"));

        var r = w.Svc.NifSet(MeshRel, SameFlags(), null, "FaceFix", null, inPlace: false, acknowledge: false);

        Assert.Equal(NifSetState.Refused, r.State);
        Assert.Equal("SetFlags on 'GuardShape' already reads 0x400000E — nothing to change. Nothing was written. "
                     + "Compared against the copy read: \"FaceMod\" (loose).", r.Error);
        Assert.Null(r.OutputModFolder);
        Assert.Equal(before, ModFolders(Path.Combine(w.Root, "inst")));
        Assert.Equal(Mesh, File.ReadAllBytes(w.LoosePath));
    }

    [Fact]
    public void InPlaceWithoutAcknowledgeAsksNothingAndLeavesTheFile()
    {
        using var w = new NifSetInstance(Mesh);

        var r = w.Svc.NifSet(MeshRel, SameFlags(), null, null, null, inPlace: true, acknowledge: false);

        Assert.False(r.NeedsAcknowledge);
        Assert.Contains("already reads 0x400000E", r.Error);
        Assert.Equal(Mesh, File.ReadAllBytes(w.LoosePath));
    }

    [Fact]
    public void InPlaceWithAcknowledgeLeavesTheFileAndSpendsNoConsent()
    {
        using var w = new NifSetInstance(Mesh);

        var r = w.Svc.NifSet(MeshRel, SameFlags(), null, null, null, inPlace: true, acknowledge: true);

        Assert.Contains("already reads 0x400000E", r.Error);
        Assert.Equal(Mesh, File.ReadAllBytes(w.LoosePath));
        var next = w.Svc.NifSet(MeshRel, OtherScale(), null, null, null, inPlace: true, acknowledge: false);
        Assert.True(next.NeedsAcknowledge);
        Assert.Equal(Mesh, File.ReadAllBytes(w.LoosePath));
    }

    [Fact]
    public void IntoAnExistingFolderLeavesItsFilesUnchanged()
    {
        using var w = new NifSetInstance(Mesh);
        var into = Path.Combine(w.Root, "inst", "mods", "My Fixes");
        Directory.CreateDirectory(into);
        OutputLocations.WriteOwnerMeta(into, "");
        File.WriteAllText(Path.Combine(into, "keep.txt"), "kept");
        var files = Directory.GetFiles(into, "*", SearchOption.AllDirectories).Order().ToArray();

        var r = w.Svc.NifSet(MeshRel, SameFlags(), null, null, "My Fixes", inPlace: false, acknowledge: false);

        Assert.Contains("already reads 0x400000E", r.Error);
        Assert.Equal(files, Directory.GetFiles(into, "*", SearchOption.AllDirectories).Order().ToArray());
    }

    [Fact]
    public void AnArchiveWinnerGetsNoLooseCopy()
    {
        var root = Path.Combine(Path.GetTempPath(), "hc-nifset-arc-" + Guid.NewGuid().ToString("N"));
        var inst = Path.Combine(root, "inst");
        var (mods, prof) = NifSourceLaneInstance.Make(inst);
        var arc = Path.Combine(mods, "ArcMod");
        Directory.CreateDirectory(arc);
        FaceNpcPlugin.Write(arc, "Test.esp", 0x000801);
        File.WriteAllBytes(Path.Combine(arc, "Test.bsa"), NifSourceLaneInstance.Archive(W.FaceRel, NifInspectFixtures.BuildSyntheticSe()));
        NifSourceLaneInstance.Profile(prof, new[] { "Test.esp" }, new[] { "*Test.esp" }, new[] { "+ArcMod" });
        try
        {
            using var svc = LoadOrderService.WithInstance(inst, 0, new UserConfigStore(Path.Combine(root, "u.json")));

            var r = svc.NifSet(W.FaceRel, SameFlags(), null, "ArcFix", null, inPlace: false, acknowledge: false);

            Assert.Contains("already reads 0x400000E", r.Error);
            Assert.Contains("Compared against the copy read: \"Test.bsa\"", r.Error);
            Assert.DoesNotContain("to make it win", r.Error);
            Assert.Equal(new[] { "ArcMod" }, ModFolders(inst));
        }
        finally { try { Directory.Delete(root, true); } catch { /* temp cleanup best-effort */ } }
    }

    [Theory]
    [InlineData(W.BsaOnlyMod, "\"Test.bsa\" (BSA)")]
    [InlineData(W.PrefixMod, "\"Donor\" (loose)")]
    public void ALosingCopyNamesItselfAndSendsToPlace(string provider, string copy)
    {
        using var w = new NifSourceLaneWorld();
        var inst = Path.Combine(w.Root, "inst");
        var before = ModFolders(inst);

        var r = w.Svc.NifSet(W.FaceRel, SameFlags(), provider, "Lose", null, inPlace: false, acknowledge: false);

        Assert.Contains("already reads 0x400000E", r.Error);
        Assert.Contains($"Compared against the copy read: {copy}.", r.Error);
        Assert.EndsWith($"That copy is not the one the game loads; to make it win, use {ToolNames.Place}.", r.Error);
        Assert.Equal(before, ModFolders(inst));
    }

    const string SameFlagsOnFaceMod = "SetFlags on 'GuardShape' already reads 0x400000E — nothing to change. Nothing was written. "
                                      + "Compared against the copy read: \"FaceMod\" (loose).";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InPlaceOnTheWinnerAnswersInFull(bool acknowledge)
    {
        using var w = new NifSetInstance(Mesh);

        var r = w.Svc.NifSet(MeshRel, SameFlags(), null, null, null, inPlace: true, acknowledge: acknowledge);

        Assert.Equal(SameFlagsOnFaceMod, r.Error);
    }

    [Fact]
    public void IntoAnExistingFolderAnswersInFull()
    {
        using var w = new NifSetInstance(Mesh);
        var into = Path.Combine(w.Root, "inst", "mods", "My Fixes");
        Directory.CreateDirectory(into);
        OutputLocations.WriteOwnerMeta(into, "");

        var r = w.Svc.NifSet(MeshRel, SameFlags(), null, null, "My Fixes", inPlace: false, acknowledge: false);

        Assert.Equal(SameFlagsOnFaceMod, r.Error);
    }

    [Fact]
    public void TheToolAnswerCarriesTheCopyRead()
    {
        using var w = new NifSetInstance(Mesh);
        var text = NifTools.NifSet(w.Svc, paths: new[] { MeshRel }, op: "set_flags", target: "GuardShape", flags: "0x400000E");
        Assert.Contains(SameFlagsOnFaceMod, text);
    }

    [Fact]
    public void TheToolTextSaysAValueAlreadyThereWritesNothing()
    {
        var op = typeof(NifTools).GetMethod(nameof(NifTools.NifSet))!.GetParameters().Single(p => p.Name == "op")
            .GetCustomAttribute<DescriptionAttribute>()!.Description;
        Assert.Contains("A value the target already reads is refused as already there, with nothing written; the refusal names "
                        + "the copy read, except set_path's header-string form, which names none.", op);
    }

    [Fact]
    public void TheToolAnswerIsARefusalNamingTheCopy()
    {
        using var w = new NifSetInstance(Mesh);
        var text = NifTools.NifSet(w.Svc, paths: new[] { MeshRel }, op: "set_flags", target: "GuardShape", flags: "0x400000E");
        Assert.Contains("SetFlags on 'GuardShape' already reads 0x400000E — nothing to change. Nothing was written.", text);
        Assert.DoesNotContain("applied + VERIFIED", text);
    }
}
