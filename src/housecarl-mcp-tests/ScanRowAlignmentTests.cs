using HousecarlMcp;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>A kept row whose summary read throws is counted unscannable and leaves no gap in the scan's row lists, so
/// every later row keeps its own EditorID (#1470).</summary>
[Trait("tier", "integration")]
public sealed class ScanRowAlignmentTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-scan-align-" + Guid.NewGuid().ToString("N"));

    public ScanRowAlignmentTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* temp cleanup best-effort */ } }

    /// <summary>Three armors; only the middle one has a Name, and the plugin is flagged localized with no strings
    /// files, so reading that Name throws after its EditorID term passed.</summary>
    (LoadOrderService Svc, string Path, FormKey[] Armors) World()
    {
        var mod = new SkyrimMod(new ModKey("HcScanAlign", ModType.Plugin), SkyrimRelease.SkyrimSE);
        var a = mod.Armors.AddNew(); a.EditorID = "HcAlignA";
        var bad = mod.Armors.AddNew(); bad.EditorID = "HcAlignBad"; bad.Name = "Unreadable";
        var c = mod.Armors.AddNew(); c.EditorID = "HcAlignC";
        var path = System.IO.Path.Combine(_dir, mod.ModKey.FileName.String);
        mod.BeginWrite.ToPath(path).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        var bytes = File.ReadAllBytes(path);
        bytes[8] |= 0x80;   // TES4 record flags: Localized
        File.WriteAllBytes(path, bytes);
        var resolver = HousecarlCore.LoadOrderResolver.Build(new[] { path });
        var svc = LoadOrderService.ForGuard(resolver, new UserConfigStore(System.IO.Path.Combine(_dir, "houseCARL.user.json")));
        return (svc, path, new[] { a.FormKey, bad.FormKey, c.FormKey });
    }

    [Fact]
    public void TheThrowingRowIsUnscannable_TheOtherRowsKeepTheirOwnSummaries()
    {
        var (svc, _, armors) = World();
        var q = svc.ReadArea.CrossQuery(type: "ARMO", references: null, editoridContains: null, conflictsOnly: false,
                                        plugins: new[] { "HcScanAlign.esp" }, where: new[] { "editorid startswith HcAlign" }, limit: 500);

        Assert.Null(q.Error);
        Assert.Equal(new[] { armors[0], armors[2] }, q.Keys);
        Assert.Equal(q.Keys, q.Prefilled!.Select(p => p.FormKey));
        Assert.Contains("1 record instance(s) could not be scanned", q.ScanNote);
    }

    [Theory]
    [InlineData("summary")]
    [InlineData("fields")]
    public void NoRowAfterTheThrowCarriesAnotherRowsEditorId(string form)
    {
        var (svc, _, armors) = World();
        var r = RecordsTools.Records(svc, types: new[] { "ARMO" }, plugins: new RecordsTools.RecordsScope { names = new[] { "HcScanAlign.esp" } },
                                     where: new[] { "editorid startswith HcAlign" },
                                     project: new RecordsTools.RecordsProject { form = form, fields = form == "fields" ? new[] { "EditorID" } : null });

        var rows = r.Split('\n').Where(l => l.Contains("editorid=", StringComparison.Ordinal)).ToList();
        Assert.Contains("editorid=HcAlignC", Assert.Single(rows, l => l.Contains(RecordsWorld.Fid(armors[2]), StringComparison.Ordinal)));
        Assert.Single(rows, l => l.Contains("editorid=HcAlignC", StringComparison.Ordinal));   // no other row borrows C's name
        Assert.DoesNotContain(rows, l => l.Contains(RecordsWorld.Fid(armors[1]), StringComparison.Ordinal));
        Assert.Contains("could not be scanned", r);
    }
}
