using HousecarlMcp;
using Xunit;
using static HousecarlMcpTests.NifSetMeshes;

namespace HousecarlMcpTests;

/// <summary>#1552: nif_set's in-place consent prompt shows the verified report the write would land (each op's before
/// and after, the shapes sharing an edited block, what the save also changes, the notes) before anything is written,
/// rendered by the same code as the written answer.</summary>
[Trait("tier", "integration")]
public sealed class NifSetConsentReportTests
{
    const string Prompt = "first-time confirmation";

    static string Ask(NifSetInstance w, params NifSetOp[] ops)
        => NifSetWire.Render(w.Svc.NifSet(NifSetInstance.MeshRel, ops, null, null, null, inPlace: true, acknowledge: false));

    static string Write(NifSetInstance w, params NifSetOp[] ops)
        => NifSetWire.Render(w.Svc.NifSet(NifSetInstance.MeshRel, ops, null, null, null, inPlace: true, acknowledge: true));

    static NifSetOp FlagMouth => new(NifSetOpKind.SetFlags, "Mouth", Flags: 0x100E);
    static NifSetOp FlagGuard => new(NifSetOpKind.SetFlags, "GuardShape", Flags: 0x800000E);

    [Fact]
    public void ThePromptListsWhatTheSaveAlsoChangesBeforeAnyWrite()
    {
        var mesh = SkinnedEyes(shapeHasEye: false, partitionHasEye: true);
        using var w = new NifSetInstance(mesh);
        var text = Ask(w, FlagMouth);
        int save = text.IndexOf("  the save also changes (NiflySharp's save does this with or without the edit; the acknowledged call writes it as listed):\n    block ", StringComparison.Ordinal);
        Assert.True(save >= 0, text);
        Assert.Contains("NiSkinPartition (of 'Eyes'): ", text);
        Assert.Contains("VertexDesc.VertexAttributes -Eye_Data", text);
        Assert.True(save < text.IndexOf(Prompt, StringComparison.Ordinal), text);
        Assert.Equal(mesh, File.ReadAllBytes(w.LoosePath));
    }

    [Fact]
    public void ThePromptListsTheOpsBeforeAndAfter()
    {
        using var w = new NifSetInstance(Guard());
        var text = Ask(w, FlagGuard);
        Assert.Contains("built + VERIFIED in memory (two gates: only the op's block(s) change with the edit; reload re-reads the value; census intact):", text);
        Assert.Contains("\n    SetFlags on 'GuardShape': 0x400000E  ->  0x800000E\n", text);
    }

    // Nothing above the handshake reads as written: the first report line says so, and the ops and save lines still precede it.
    [Fact]
    public void ThePromptSaysNothingIsWrittenAboveTheHandshake()
    {
        using var w = new NifSetInstance(SkinnedEyes(shapeHasEye: false, partitionHasEye: true));
        var text = Ask(w, FlagMouth);
        var lines = text.Split('\n');
        Assert.Equal("  " + NifSetWire.NothingWrittenYet, lines[1]);
        var report = text[..text.IndexOf(Prompt, StringComparison.Ordinal)];
        foreach (var landed in new[] { "applied + VERIFIED", "the save also changed", "written as listed", "also changed:", "now reads", "overwrote" })
            Assert.DoesNotContain(landed, report);
        Assert.Contains("\n    SetFlags on 'Mouth': ", report);
        Assert.Contains("  the save also changes (", report);
        Assert.Contains("VertexDesc.VertexAttributes -Eye_Data", report);
    }

    [Fact]
    public void ThePromptNamesTheShapesSharingAnEditedBlock()
    {
        using var w = new NifSetInstance(SharedBlocks());
        var text = Ask(w, new NifSetOp(NifSetOpKind.SetAlpha, "Hair", AlphaThreshold: 200));
        Assert.Contains("also changes: 'Hairline', (unnamed), 'Dup' (2 shapes), 'Sparks' (they share this NiAlphaProperty, so each will read 0x12ED/thr200)", text);
    }

    [Fact]
    public void ThePromptCarriesAShaderValueWarning()
    {
        using var w = new NifSetInstance(Shader());
        var text = Ask(w, new NifSetOp(NifSetOpKind.SetShaderValue, "LitShape", ShaderValue: "specular_color", ShaderNumbers: new[] { 255f, 255f, 255f }));
        int notes = text.IndexOf("\n  notes:\n    - ", StringComparison.Ordinal);
        Assert.True(notes >= 0, text);
        Assert.Contains("specular_color component values 255, 255, 255 are outside the 0-1 range Skyrim's shader treats this value as. Kept as asked (the format stores", text[notes..]);
        Assert.DoesNotContain("Written as asked", text);
        Assert.DoesNotContain("was set to", text);
    }

    [Fact]
    public void ThePromptWithNothingElseChangedHasNoSaveLine()
    {
        using var w = new NifSetInstance(Guard());
        var text = Ask(w, FlagGuard);
        Assert.Contains("built + VERIFIED in memory", text);
        Assert.DoesNotContain("  the save also change", text);
    }

    // A loose winner over an archive copy: the prompt names the winner as the copy the acknowledged call edits, not as edited;
    // the acknowledged call keeps the written note.
    [Fact]
    public void ThePromptSaysWhichOfSeveralSourcesIsEdited()
    {
        using var own = new NifSourceLaneWorld();
        string Call(bool ack) => NifSetWire.Render(own.Svc.NifSet(NifSourceLaneWorld.FaceRel, new[] { new NifSetOp(NifSetOpKind.SetFlags, "GuardShape", Flags: 0x800000E) },
                                                                 null, null, null, inPlace: true, acknowledge: ack));
        var text = Call(false);
        var report = text[..text.IndexOf(Prompt, StringComparison.Ordinal)];
        Assert.Contains("  note: more than one source provides this mesh — the winner above is the copy the acknowledged call edits (loose beats BSA). Pass source_provider= to edit another copy.\n", report);
        Assert.DoesNotContain("was edited", report);
        Assert.Contains("  note: more than one source provides this mesh — the winner above was edited (loose beats BSA). Pass source_provider= to edit another copy.\n", Call(true));
    }

    // The prompt's report is the written answer's, line for line, up to where the written answer says where it went,
    // but for its not-yet-written line and its tense.
    [Fact]
    public void ThePromptsReportIsTheWrittenAnswersReport()
    {
        using var w = new NifSetInstance(SkinnedEyes(shapeHasEye: false, partitionHasEye: true));
        var ask = Ask(w, FlagMouth)
            .Replace("  " + NifSetWire.NothingWrittenYet + "\n", "")
            .Replace("built + VERIFIED in memory", "applied + VERIFIED")
            .Replace(" change with the edit", " changed by the edit")
            .Replace("the save also changes (NiflySharp's save does this with or without the edit; the acknowledged call writes it as listed)",
                     "the save also changed (NiflySharp's save does this with or without the edit; written as listed)");
        var written = Write(w, FlagMouth);
        var report = written[..written.IndexOf("\n\n  IN-PLACE: overwrote ", StringComparison.Ordinal)];
        Assert.StartsWith(report + "\n\n  notes:\n", ask);
    }

    [Fact]
    public void ThePromptEndsWithTheHandshake()
    {
        using var w = new NifSetInstance(Guard());
        var text = Ask(w, FlagGuard);
        Assert.EndsWith("Re-call the SAME edit with acknowledge=true to proceed.", text);
        Assert.DoesNotContain("IN-PLACE: overwrote", text);
    }

    // Pins unchanged behaviour: the written answer for an acknowledged call, whole.
    [Fact]
    public void TheWrittenAnswerIsUnchanged()
    {
        using var w = new NifSetInstance(Guard());
        var text = Write(w, FlagGuard);
        Assert.Equal(WrittenGuard.Replace("{loose}", w.LoosePath), text);
    }

    // As origin/main 075a42e5 renders it.
    const string WrittenGuard =
        @"nif set — meshes\actors\character\facegendata\facegeom\Test.esp\00000001.nif  (profile 'Default')" + "\n" +
        "  edited copy: \"FaceMod\" (loose)\n" +
        "  providers (1): \"FaceMod\" (loose)\n" +
        "\n" +
        "  applied + VERIFIED (two gates: only the op's block(s) changed by the edit; reload re-reads the value; census intact):\n" +
        "    SetFlags on 'GuardShape': 0x400000E  ->  0x800000E\n" +
        "  verification: no header change + block(s) [3]; net size vs source +0 byte(s) (the whole file: the edit, the save's own changes and its rebuilt header)\n" +
        "\n" +
        "  IN-PLACE: overwrote {loose} (your original — no houseCARL backup). The edit is live where the file already wins the VFS.\n" +
        "\n" +
        "  notes:\n" +
        "    - could not read the [Archive] sResourceArchiveList from SkyrimCustom.ini or Skyrim.ini (looked in the profile folder) — the base-game BSAs (Skyrim - Textures*.bsa, etc.) are NOT in the asset scan, so an asset present ONLY in a vanilla archive may read as absent. Make sure the active profile has a Skyrim.ini that lists the base archives.";
}
