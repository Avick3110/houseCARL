using HousecarlCore;
using HousecarlMcp;
using Xunit;
using Xunit.Abstractions;
using static HousecarlMcpTests.NifSetMeshes;

namespace HousecarlMcpTests;

/// <summary>nif_set into= a folder that already holds the mesh, with no source_provider=, edits that folder's own copy,
/// so a second edit keeps the first (#1439); a named other copy replaces it and the answer says so.</summary>
[Trait("tier", "integration")]
public sealed class NifSetIntoFolderCopyTests(ITestOutputHelper log)
{
    const string Rel = NifSetInstance.MeshRel;
    const uint FirstFlags = 0x800000E;
    const float SecondScale = 2f;

    static NifSetOp[] Flags(uint f = FirstFlags) => new[] { new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: f) };
    static NifSetOp[] Scale(string target = "GuardShape") => new[] { new NifSetOp(NifSetOpKind.SetScale, target, Scale: SecondScale) };

    static string ModsDir(NifSetInstance w) => Path.Combine(w.Root, "inst", "mods");
    static string CopyIn(NifSetInstance w, string folder) => Path.Combine(ModsDir(w), folder, Rel);

    static void WriteModlist(NifSetInstance w, params string[] lines)
    {
        var p = Path.Combine(w.Root, "inst", "profiles", "Default", "modlist.txt");
        File.WriteAllText(p, "# header\r\n" + string.Join("\r\n", lines) + "\r\n");
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddSeconds(5));
    }

    /// <summary>The first edit: flags, into a fresh folder named Edit; returns that folder's name.</summary>
    static string First(NifSetInstance w)
    {
        var r = w.Svc.NifSet(Rel, Flags(), null, "Edit", null, inPlace: false, acknowledge: false);
        Assert.Null(r.Error);
        return Path.GetFileName(r.OutputModFolder!);
    }

    NifSetResult Into(NifSetInstance w, string folder, NifSetOp[] ops, string? source = null)
    {
        var r = w.Svc.NifSet(Rel, ops, source, null, folder, inPlace: false, acknowledge: false);
        log.WriteLine(NifSetWire.Render(r));
        return r;
    }

    /// <summary>Asserts the folder's copy carries both edits: the first's flags and the second's scale.</summary>
    static void BothOnDisk(NifSetInstance w, string folder)
    {
        var shape = ShapeOf(File.ReadAllBytes(CopyIn(w, folder)), "GuardShape")!;
        Assert.Equal(FirstFlags, shape.Flags);
        Assert.Equal(SecondScale, shape.Scale);
    }

    /// <summary>Guard with flags no other test writes, standing for a copy changed or placed by other means.</summary>
    static byte[] Marked() => NifService.Set(Guard(), Flags(0x123E)).WrittenBytes!;

    [Fact]
    public void ASecondIntoEditOfAnUnlistedFolderKeepsTheFirst()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        Assert.Null(Into(w, folder, Scale()).Error);
        BothOnDisk(w, folder);
    }

    [Fact]
    public void ASecondIntoEditOfAnUntickedFolderKeepsTheFirst()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        WriteModlist(w, "-" + folder, "+FaceMod");
        Assert.Null(Into(w, folder, Scale()).Error);
        BothOnDisk(w, folder);
    }

    [Fact]
    public void ASecondIntoEditOverABsaWinnerKeepsTheFirst()
    {
        using var w = new NifSetInstance(Guard());
        File.WriteAllBytes(Path.Combine(w.ModDir, "Dummy.bsa"), NifSourceLaneInstance.Archive(Rel, Guard()));
        File.Delete(w.LoosePath);
        var first = w.Svc.NifSet(Rel, Flags(), null, "Edit", null, inPlace: false, acknowledge: false);
        Assert.Null(first.Error);
        Assert.Equal("BSA", first.Edited!.Kind);
        var folder = Path.GetFileName(first.OutputModFolder!);
        Assert.Null(Into(w, folder, Scale()).Error);
        BothOnDisk(w, folder);
    }

    [Fact]
    public void ASecondIntoEditOfAFolderEnabledBelowTheWinnerKeepsTheFirst()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        WriteModlist(w, "+FaceMod", "+" + folder);
        Assert.Null(Into(w, folder, Scale()).Error);
        BothOnDisk(w, folder);
    }

    [Fact]
    public void ASecondIntoEditUnderAnOverwriteWinnerKeepsTheFirst()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        var ow = Path.Combine(w.Root, "inst", "overwrite", Rel);
        Directory.CreateDirectory(Path.GetDirectoryName(ow)!);
        File.Copy(w.LoosePath, ow);
        WriteModlist(w, "+" + folder, "+FaceMod");
        Assert.Null(Into(w, folder, Scale()).Error);
        BothOnDisk(w, folder);
    }

    [Fact]
    public void AnIntoEditStartsFromAChangeMadeInTheFolderByOtherMeans()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        File.WriteAllBytes(CopyIn(w, folder), Marked());
        Assert.Null(Into(w, folder, Scale()).Error);
        var shape = ShapeOf(File.ReadAllBytes(CopyIn(w, folder)), "GuardShape")!;
        Assert.Equal(0x123Eu, shape.Flags);
        Assert.Equal(SecondScale, shape.Scale);
    }

    [Fact]
    public void AnIntoEditStartsFromACopyPlacedInTheFolder()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        NifSourceLaneInstance.Loose(Path.Combine(ModsDir(w), "OtherFace"), Rel, Marked());
        WriteModlist(w, "+FaceMod", "+OtherFace");
        var placed = w.Svc.PlaceAssets(new[] { new PlaceRequest(Rel, null, "OtherFace") }, null, folder);
        Assert.All(placed.Results, r => Assert.True(r.Placed));
        Assert.Null(Into(w, folder, Scale()).Error);
        var shape = ShapeOf(File.ReadAllBytes(CopyIn(w, folder)), "GuardShape")!;
        Assert.Equal(0x123Eu, shape.Flags);
        Assert.Equal(SecondScale, shape.Scale);
    }

    [Fact]
    public void AnEditByTheNewNameAfterARenameLands()
    {
        using var w = new NifSetInstance(Guard());
        var r = w.Svc.NifSet(Rel, new[] { new NifSetOp(NifSetOpKind.RenameShape, "GuardShape", NewName: "Renamed") }, null, "Edit", null, false, false);
        var folder = Path.GetFileName(r.OutputModFolder!);
        Assert.Null(Into(w, folder, Scale("Renamed")).Error);
        Assert.Equal(SecondScale, ShapeOf(File.ReadAllBytes(CopyIn(w, folder)), "Renamed")!.Scale);
    }

    [Fact]
    public void AnEditByTheOldNameAfterARenameRefusesAndSaysHowToStartAgain()
    {
        using var w = new NifSetInstance(Guard());
        var r = w.Svc.NifSet(Rel, new[] { new NifSetOp(NifSetOpKind.RenameShape, "GuardShape", NewName: "Renamed") }, null, "Edit", null, false, false);
        var folder = Path.GetFileName(r.OutputModFolder!);
        var before = File.ReadAllBytes(CopyIn(w, folder));
        var refused = Into(w, folder, Scale());
        Assert.Contains("Nothing was written", refused.Error);
        Assert.Contains(WriteSentences.NifIntoFolderCopyRead, refused.Error);
        Assert.Equal(before, File.ReadAllBytes(CopyIn(w, folder)));
    }

    [Fact]
    public void APathOnlyTheFolderHoldsIsEditedNotAbsent()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        File.Delete(w.LoosePath);
        var r = Into(w, folder, Scale());
        Assert.Null(r.Error);
        BothOnDisk(w, folder);
    }

    [Fact]
    public void TheAnswerNamesTheFolderAsTheEditedCopy()
    {
        using var w = new NifSetInstance(Guard());
        NifSourceLaneInstance.Loose(Path.Combine(ModsDir(w), "OtherFace"), Rel, Guard());
        WriteModlist(w, "+FaceMod", "+OtherFace");
        var folder = First(w);
        var r = Into(w, folder, Scale());
        Assert.Equal(folder, r.Edited!.Name);
        var text = NifSetWire.Render(r);
        Assert.Contains("the into= folder's own copy, so this edit builds on it", text);
        Assert.DoesNotContain("the winner above was edited", text);
        Assert.DoesNotContain("you named it", text);
    }

    // Pins unchanged behaviour: with two providers and the winner edited, the note still says so.
    [Fact]
    public void AnEditOfTheWinnerAmongTwoProvidersSaysTheWinnerWasEdited()
    {
        using var w = new NifSetInstance(Guard());
        NifSourceLaneInstance.Loose(Path.Combine(ModsDir(w), "OtherFace"), Rel, Guard());
        WriteModlist(w, "+FaceMod", "+OtherFace");
        var r = w.Svc.NifSet(Rel, Scale(), null, "Edit", null, false, false);
        Assert.True(r.Ambiguous);
        Assert.Contains("the winner above was edited", NifSetWire.Render(r));
    }

    // The in-place lane writes as before; its answer drops the same note when a shadowed copy was named.
    [Fact]
    public void AnInPlaceEditOfAShadowedCopyDoesNotSayTheWinnerWasEdited()
    {
        using var w = new NifSetInstance(Guard());
        NifSourceLaneInstance.Loose(Path.Combine(ModsDir(w), "OtherFace"), Rel, Guard());
        WriteModlist(w, "+FaceMod", "+OtherFace");
        var r = w.Svc.NifSet(Rel, Scale(), "OtherFace", null, null, inPlace: true, acknowledge: true);
        Assert.Null(r.Error);
        Assert.True(r.Ambiguous);
        var text = NifSetWire.Render(r);
        Assert.Contains("SHADOWS", text);
        Assert.DoesNotContain("the winner above was edited", text);
    }

    [Fact]
    public void ANamedOtherCopyIsEditedAndTheAnswerSaysTheFolderCopyWasReplaced()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        var r = Into(w, folder, Scale(), source: "FaceMod");
        Assert.Equal("FaceMod", r.Edited!.Name);
        Assert.Equal(NifFolderCopy.Replaced, r.FolderCopy);
        Assert.Contains(WriteSentences.Twins.FileReplacedOwnFolder, NifSetWire.Render(r));
        var shape = ShapeOf(File.ReadAllBytes(CopyIn(w, folder)), "GuardShape")!;
        Assert.Equal(0x400000Eu, shape.Flags);
        Assert.Equal(SecondScale, shape.Scale);
    }

    // Pins unchanged behaviour: a named copy whose edit matches the folder's bytes replaces nothing and says nothing.
    [Fact]
    public void ANamedCopyWhoseEditMatchesTheFolderCopySaysNothingReplaced()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        var r = Into(w, folder, Flags(), source: "FaceMod");
        Assert.Null(r.Error);
        Assert.Equal(NifFolderCopy.None, r.FolderCopy);
        Assert.DoesNotContain("replaced:", NifSetWire.Render(r));
    }

    // Pins unchanged behaviour: a copy the folder holds only in its own archive is the one edited.
    [Fact]
    public void ACopyOnlyInTheFoldersArchiveIsEdited()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        File.Delete(CopyIn(w, folder));
        File.WriteAllBytes(Path.Combine(ModsDir(w), folder, "Own.bsa"), NifSourceLaneInstance.Archive(Rel, Marked()));
        var r = Into(w, folder, Scale());
        Assert.Null(r.Error);
        Assert.Equal(NifFolderCopy.Edited, r.FolderCopy);
        var shape = ShapeOf(File.ReadAllBytes(CopyIn(w, folder)), "GuardShape")!;
        Assert.Equal(0x123Eu, shape.Flags);
        Assert.Equal(SecondScale, shape.Scale);
    }

    /// <summary>Asserts the answer says the edit built on the folder's own copy, and nothing of a replaced or off-order one.</summary>
    static void SaysItBuiltOnTheFolderCopy(NifSetResult r)
    {
        Assert.Null(r.Error);
        Assert.Equal(NifFolderCopy.Edited, r.FolderCopy);
        var text = NifSetWire.Render(r);
        Assert.Contains("the into= folder's own copy, so this edit builds on it", text);
        Assert.DoesNotContain("replaced:", text);
        Assert.DoesNotContain("[!] read from", text);
    }

    [Fact]
    public void NamingTheUnlistedIntoFolderBuildsOnItsCopy()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        SaysItBuiltOnTheFolderCopy(Into(w, folder, Scale(), source: folder));
        BothOnDisk(w, folder);
    }

    [Fact]
    public void TheWinnerPoleOverTheIntoFolderOnTopBuildsOnItsCopy()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        WriteModlist(w, "+" + folder, "+FaceMod");
        SaysItBuiltOnTheFolderCopy(Into(w, folder, Scale(), source: AssetSourceChoice.WinnerToken));
        BothOnDisk(w, folder);
    }

    [Fact]
    public void ANamedIntoFolderCopyThatIsNotAMeshSaysHowToStartAgain()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        File.WriteAllBytes(CopyIn(w, folder), "not a mesh"u8.ToArray());
        var r = Into(w, folder, Scale(), source: folder);
        Assert.Contains("Nothing was written", r.Error);
        Assert.Contains(WriteSentences.NifIntoFolderCopyRead, r.Error);
    }

    [Fact]
    public void AFolderCopyThatIsNotAMeshRefusesAndIsLeftByteIdentical()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        byte[] junk = "not a mesh"u8.ToArray();
        File.WriteAllBytes(CopyIn(w, folder), junk);
        var r = Into(w, folder, Scale());
        Assert.Contains("Nothing was written", r.Error);
        Assert.Contains(WriteSentences.NifIntoFolderCopyRead, r.Error);
        Assert.Equal(junk, File.ReadAllBytes(CopyIn(w, folder)));
    }

    [Fact]
    public void AFolderOnTopWhoseCopyIsNotAMeshDoesNotSendTheCallerToTheSameCopy()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        File.WriteAllBytes(CopyIn(w, folder), "not a mesh"u8.ToArray());
        WriteModlist(w, "+" + folder, "+FaceMod");
        var r = Into(w, folder, Scale());
        Assert.Contains("Nothing was written", r.Error);
        Assert.DoesNotContain(AssetSourceChoice.WinnerToken, r.Error);
    }

    [Fact]
    public void AnUntickedFolderWhoseCopyIsNotAMeshSendsTheCallerToTheWinnerWhichEdits()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        File.WriteAllBytes(CopyIn(w, folder), "not a mesh"u8.ToArray());
        WriteModlist(w, "-" + folder, "+FaceMod");
        Assert.Contains(WriteSentences.NifIntoFolderCopyRead, Into(w, folder, Scale()).Error);
        var r = Into(w, folder, Scale(), source: AssetSourceChoice.WinnerToken);
        Assert.Null(r.Error);
        Assert.Equal("FaceMod", r.Edited!.Name);
    }

    // A value the folder's copy already reads is answered as already there, without the start-again sentence.
    [Fact]
    public void AValueTheFolderCopyAlreadyReadsIsNotSentToTheWinner()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        var r = Into(w, folder, Flags());
        Assert.Contains("already reads", r.Error);
        Assert.DoesNotContain(AssetSourceChoice.WinnerToken, r.Error);
    }

    [Fact]
    public void AnOperandTheWinnerRefusesTooDoesNotSendTheCallerToIt()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        var r = Into(w, folder, new[] { new NifSetOp(NifSetOpKind.SetPartition, "GuardShape", BodyPartId: 70000, PartitionIndex: 0) });
        Assert.Contains("did NOT take effect", r.Error);
        Assert.DoesNotContain(AssetSourceChoice.WinnerToken, r.Error);
    }

    [Fact]
    public void AnUnreadableFolderWithNoWinnerDoesNotSendTheCallerToOne()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        File.Delete(CopyIn(w, folder));
        File.Delete(w.LoosePath);
        File.WriteAllBytes(Path.Combine(ModsDir(w), folder, "Broken.bsa"), Enumerable.Repeat((byte)0xFF, 64).ToArray());
        var r = Into(w, folder, Scale());
        Assert.Contains("could not read '" + folder + "', the into= folder", r.Error);
        Assert.DoesNotContain(AssetSourceChoice.WinnerToken, r.Error);
    }

    [Fact]
    public void AFolderCopyThatWillNotReadRefusesAndIsLeftByteIdentical()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        var before = File.ReadAllBytes(CopyIn(w, folder));
        NifSetResult r;
        using (new FileStream(CopyIn(w, folder), FileMode.Open, FileAccess.Read, FileShare.None))
            r = Into(w, folder, Scale());
        Assert.Contains("Nothing was written", r.Error);
        Assert.Contains(WriteSentences.NifIntoFolderCopyRead, r.Error);
        Assert.Equal(before, File.ReadAllBytes(CopyIn(w, folder)));
    }

    [Fact]
    public void AFolderWhoseArchiveWillNotReadRefuses()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        File.Delete(CopyIn(w, folder));
        File.WriteAllBytes(Path.Combine(ModsDir(w), folder, "Broken.bsa"), Enumerable.Repeat((byte)0xFF, 64).ToArray());
        var r = Into(w, folder, Scale());
        Assert.Contains("could not read '" + folder + "', the into= folder", r.Error);
        Assert.Contains(WriteSentences.NifIntoFolderCopyRead, r.Error);
        Assert.False(File.Exists(CopyIn(w, folder)));
    }

    [Fact]
    public void AHiddenFolderCopyIsNotReadAndIsLeftAlone()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        var hidden = CopyIn(w, folder) + ".mohidden";
        File.Move(CopyIn(w, folder), hidden);
        var before = File.ReadAllBytes(hidden);
        var r = Into(w, folder, Scale());
        Assert.Null(r.Error);
        Assert.Equal("FaceMod", r.Edited!.Name);
        Assert.Equal(before, File.ReadAllBytes(hidden));
    }

    // Pins unchanged behaviour: a folder without the mesh edits the winner.
    [Fact]
    public void AnIntoFolderWithoutTheMeshEditsTheWinner()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        File.Delete(CopyIn(w, folder));
        var r = Into(w, folder, Scale());
        Assert.Equal("FaceMod", r.Edited!.Name);
        Assert.Equal(NifFolderCopy.None, r.FolderCopy);
        Assert.Equal(0x400000Eu, ShapeOf(File.ReadAllBytes(CopyIn(w, folder)), "GuardShape")!.Flags);
    }

    [Fact]
    public void AnUnknownIntoFolderRefusesAheadOfAnAbsentMesh()
    {
        using var w = new NifSetInstance(Guard());
        var r = w.Svc.NifSet(@"meshes\nope\absent.nif", Scale(), null, null, "NoSuchFolder", false, false);
        Assert.NotNull(r.Error);
        Assert.DoesNotContain("ABSENT", r.Error);
        Assert.Contains("NoSuchFolder", r.Error);
    }

    // Pins unchanged behaviour: patch= twice cuts a second folder, each from the winner.
    [Fact]
    public void PatchTwiceStillCutsASecondFolderFromTheWinner()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        var second = w.Svc.NifSet(Rel, Scale(), null, "Edit", null, false, false);
        Assert.NotEqual(folder, Path.GetFileName(second.OutputModFolder!));
        Assert.Equal(0x400000Eu, ShapeOf(File.ReadAllBytes(Path.Combine(second.OutputModFolder!, Rel)), "GuardShape")!.Flags);
    }

    // A folder enabled on top already wins, as before, and keeps both edits; its copy was edited, not replaced.
    [Fact]
    public void AnEnabledFolderOnTopStillSaysItAlreadyWins()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        WriteModlist(w, "+" + folder, "+FaceMod");
        var text = NifSetWire.Render(Into(w, folder, Scale()));
        Assert.Contains("ALREADY WINS", text);
        Assert.DoesNotContain("replaces its own earlier copy", text);
        BothOnDisk(w, folder);
    }

    // HELD: a read handle on the folder's own copy refuses the into= edit with the held-file sentence alone.
    [Fact]
    public void AHeldCopyInTheFolderAnswersTheHeldSentenceAlone()
    {
        using var w = new NifSetInstance(Guard());
        var folder = First(w);
        var copy = CopyIn(w, folder);
        NifSetResult r;
        using (new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read))
            r = Into(w, folder, Scale());

        Assert.Equal(AtomicCommitGuardTests.Held(copy), r.Error);
    }
}
