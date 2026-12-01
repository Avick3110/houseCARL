using HousecarlCore;
using HousecarlMcp;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;
using HousecarlGenerator;

namespace HousecarlMcpTests;

/// <summary>A write finishes on the view its in-gate pin took: a mod switched off, or a profile switch, after the pin and
/// before the post-write file reads changes none of its checks (#992). Each case runs cold (no file
/// view built before the call) and warm (an earlier call built one).</summary>
[Trait("tier", "integration")]
public sealed class CallViewWriteTests : IDisposable
{
    readonly ScratchMo2 _mo2 = new("hc-call-view-");
    readonly ModKey _a = new("HcCvA", ModType.Plugin);
    readonly FormKey _npcA, _topic;
    LoadOrderService? _svc;

    public CallViewWriteTests()
    {
        var a = new SkyrimMod(_a, SkyrimRelease.SkyrimSE);
        var npcA = a.Npcs.AddNew("HcCvNpcA");
        _npcA = npcA.FormKey;
        var questA = new Quest(a.GetNextFormKey(), SkyrimRelease.SkyrimSE) { EditorID = "HcCvQuestA", Flags = Quest.Flag.StartGameEnabled };
        a.Quests.Add(questA);
        var voice = a.VoiceTypes.AddNew("HcCvVoice");
        npcA.Voice.SetTo(voice.FormKey);
        var topic = a.DialogTopics.AddNew("HcCvTopic");
        topic.Quest.SetTo(questA.FormKey);
        _topic = topic.FormKey;
        a.BeginWrite.ToPath(_mo2.InMod("AMod", _a)).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        // A's face files and .seq ship in a separate loose mod, as "X - Faces" mods do.
        Loose("AFace", _npcA);
        Directory.CreateDirectory(Path.Combine(_mo2.ModsDir, "AFace", "SEQ"));
        File.WriteAllBytes(Path.Combine(_mo2.ModsDir, "AFace", "SEQ", "HcCvA.seq"), new byte[] { 0x00, 0x08, 0x00, 0x00 });
        // The voice file the line the create test makes would speak, shipped in a loose mod of its own.
        var fuz = Path.Combine(_mo2.ModsDir, "VFace",
            VoicePath.For(new FormKey(new ModKey("CvCreate", ModType.Plugin), 0x800), "HcCvVoice", "HcCvQuestA", "HcCvTopic", 1, VoiceFile.Fuz));
        Directory.CreateDirectory(Path.GetDirectoryName(fuz)!);
        File.WriteAllBytes(fuz, new byte[] { 0, 1, 2 });
        // The result script the created line binds, compiled into the same loose mod.
        Directory.CreateDirectory(Path.Combine(_mo2.ModsDir, "VFace", "Scripts"));
        File.WriteAllBytes(Path.Combine(_mo2.ModsDir, "VFace", "Scripts", "HcCvScript.pex"), new byte[] { 0, 1, 2 });
        _mo2.Profile(Order(), Plugins(), Modlist(), "Default");
        // Other switches off the loose face and voice mods, so a write that took Other's files would carry or find less.
        _mo2.Profile(Order(), Plugins(), Modlist(aFace: false, vFace: false), "Other");
    }

    void Loose(string mod, FormKey npc)
    {
        foreach (var (_, rel) in FaceGenFixturePath.Both(npc))
        {
            var p = Path.Combine(_mo2.ModsDir, mod, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, new byte[] { 0xFA, 0xCE });
        }
    }

    string Order() => _a.FileName + "\r\n";
    string Plugins() => "*" + _a.FileName + "\r\n";
    static string Modlist(bool aFace = true, bool vFace = true) =>
        (vFace ? "+" : "-") + "VFace\r\n" + (aFace ? "+" : "-") + "AFace\r\n+AMod\r\n";

    public void Dispose() { _svc?.Dispose(); _mo2.Delete(); }

    /// <summary>The change each case lands after the in-gate pin and before the post-write file reads.</summary>
    Action? Change(string kind) => kind switch
    {
        "none" => null,
        "loose-mod-off" => () => _mo2.Profile(Order(), Plugins(), Modlist(aFace: false)),
        "voice-mod-off" => () => _mo2.Profile(Order(), Plugins(), Modlist(vFace: false)),
        _ => () => _mo2.SelectProfile("Other"),
    };

    LoadOrderService Open(bool warm)
    {
        _svc = _mo2.Open();
        if (warm) _svc.AssetStatus(new[] { "meshes/x.nif" });   // a previous call built the file view
        return _svc;
    }

    /// <summary>Run <paramref name="body"/> as one tool call, which must be served, and return what it produced.</summary>
    static T InCall<T>(Func<T> body)
    {
        T result = default!;
        Assert.Equal("ok", Guard.Tool("housecarl_probe", _ => { result = body(); return ToolAnswer.Served("ok"); }));
        return result;
    }

    // An in-place apply still judges the .seq its pin's build serves: A's ships in AFace and lists no quest at its FormID.
    [Theory]
    [InlineData("none", false)]
    [InlineData("none", true)]
    [InlineData("loose-mod-off", false)]
    [InlineData("loose-mod-off", true)]
    [InlineData("switch", false)]
    [InlineData("switch", true)]
    public void AnInPlaceApplyJudgesTheSeqItsPinServes(string kind, bool warm)
    {
        var svc = Open(warm);
        svc.WriteArea.AfterCommitForGuard = Change(kind);
        var outcome = InCall(() => svc.ApplyEdits(new[] { new BulkOp { Formid = ScratchMo2.Fid(_npcA), FieldPath = "EditorID", Value = "HcCvNpcEdited" } },
                                                  null, null, target: _a.FileName.String, inPlace: true, acknowledge: true));
        svc.WriteArea.AfterCommitForGuard = null;
        Assert.True(outcome.Success, outcome.Error);
        Assert.Contains("the .seq for 'HcCvA.esp' no longer lists its start-game-enabled quest", outcome.Note);
    }

    // A created line's voice and script checks read the files its pin's build serves: its .fuz and .pex ship in VFace.
    [Theory]
    [InlineData("none", false)]
    [InlineData("none", true)]
    [InlineData("voice-mod-off", false)]
    [InlineData("voice-mod-off", true)]
    [InlineData("switch", false)]
    [InlineData("switch", true)]
    public void ACreatedLinesChecksReadTheFilesItsPinServes(string kind, bool warm)
    {
        var svc = Open(warm);
        svc.WriteArea.AfterCommitForGuard = Change(kind);
        var outcome = InCall(() => svc.CreateRecordsBatch(new[]
        {
            new CreateOp
            {
                RecordType = "DialogResponses", Editorid = "HcCvLine", Parent = ScratchMo2.Fid(_topic),
                Operations = new[]
                {
                    new BulkOp { FieldPath = "Speaker", Value = ScratchMo2.Fid(_npcA) },
                    new BulkOp { FieldPath = "Responses", Verb = "Add", Compose = new StructInput { Type = "DialogResponse", Fields = new() { ["ResponseNumber"] = "1" } } },
                    new BulkOp { FieldPath = "VirtualMachineAdapter.Scripts", Verb = "Add", Compose = new StructInput { Type = "ScriptEntry", Fields = new() { ["Name"] = "HcCvScript" } } },
                },
            },
        }, "CvCreate", null));
        svc.WriteArea.AfterCommitForGuard = null;
        Assert.True(outcome.Success, outcome.Error);
        Assert.Null(outcome.ScriptBinding!.CheckError);
        Assert.Equal(ScriptBindingStatus.BoundAndCompiled, Assert.Single(outcome.ScriptBinding.Findings).Status);
        var line = Assert.Single(outcome.Voice!.Lines);
        Assert.True(line.FuzPresent, line.FuzPath);
        Assert.Null(outcome.Voice.CheckError);
    }

    // A create commits its patch, then the voice check opens the speaker's plugin, which another program saved after
    // the commit: the call refuses the rest, naming the file already written, not "nothing was written".
    [Fact]
    public void AChangeAfterACreateCommitsNamesThePatchAlreadyWritten()
    {
        var svc = Open(warm: false);
        var aPath = Path.Combine(_mo2.ModsDir, "AMod", _a.FileName.String);
        bool committed = false, saved = false;
        svc.WriteArea.AfterCommitForGuard = () => committed = true;
        MidCallChange.BeforeCheck.Value = name =>
        {
            if (!committed || saved || name != _a.FileName.String) return;
            File.SetLastWriteTimeUtc(aPath, DateTime.UtcNow.AddSeconds(5)); saved = true;
        };
        string answer;
        try
        {
            answer = Guard.Tool("housecarl_probe", _ =>
            {
                var o = svc.CreateRecordsBatch(new[]
                {
                    new CreateOp
                    {
                        RecordType = "DialogResponses", Editorid = "HcCvLine", Parent = ScratchMo2.Fid(_topic),
                        Operations = new[]
                        {
                            new BulkOp { FieldPath = "Speaker", Value = ScratchMo2.Fid(_npcA) },
                            new BulkOp { FieldPath = "Responses", Verb = "Add", Compose = new StructInput { Type = "DialogResponse", Fields = new() { ["ResponseNumber"] = "1" } } },
                        },
                    },
                }, "CvCreate", null);
                Assert.True(o.Success, o.Error);
                return ToolAnswer.Served("ok");
            });
        }
        finally { MidCallChange.BeforeCheck.Value = null; svc.WriteArea.AfterCommitForGuard = null; }
        Assert.True(saved);
        Assert.Contains($"'{_a.FileName}' changed on disk during this call, after houseCARL had written CvCreate.esp", answer);
        Assert.DoesNotContain("nothing was answered or written", answer);
    }
}
