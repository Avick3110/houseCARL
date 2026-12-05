using System.IO.Abstractions;
using System.Reflection;
using System.Reflection.Emit;
using HousecarlCore;
using HousecarlGenerator;
using HousecarlMcp;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Archives;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>The read door (<see cref="SharedRead"/>): every read open it makes shares Delete, so a commit of the file
/// lands while the handle is held and the handle keeps reading the bytes it opened; and no product code opens a
/// plugin or archive any other way.</summary>
[Trait("tier", "unit")]
public sealed class SharedReadTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-shared-read-" + Guid.NewGuid().ToString("N"));

    public SharedReadTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { /* temp scratch */ } }

    /// <summary>Every read-open form of the door's file system, as Mutagen's archive, header, body and strings readers call it.</summary>
    public static TheoryData<string> Opens() => new(Forms.Keys);

    static readonly Dictionary<string, Func<IFileSystem, string, Stream>> Forms = new()
    {
        ["File.OpenRead"] = (fs, p) => fs.File.OpenRead(p),
        ["File.Open(mode, access)"] = (fs, p) => fs.File.Open(p, FileMode.Open, FileAccess.Read),
        ["File.Open(mode, access, share)"] = (fs, p) => fs.File.Open(p, FileMode.Open, FileAccess.Read, FileShare.Read),
        ["FileStream.New(mode, access)"] = (fs, p) => fs.FileStream.New(p, FileMode.Open, FileAccess.Read),
        ["FileStream.New(mode, access, share)"] = (fs, p) => fs.FileStream.New(p, FileMode.Open, FileAccess.Read, FileShare.Read),
        ["FileStream.New(.., bufferSize)"] = (fs, p) => fs.FileStream.New(p, FileMode.Open, FileAccess.Read, FileShare.Read, 4096),
        ["FileStream.New(.., useAsync)"] = (fs, p) => fs.FileStream.New(p, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, false),
        ["FileStream.New(.., options)"] = (fs, p) => fs.FileStream.New(p, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.None),
        ["FileStream.New(FileStreamOptions)"] = (fs, p) => fs.FileStream.New(p, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.Read }),
        ["SharedRead.File"] = (_, p) => SharedRead.File(p),
    };

    /// <summary>Stage <paramref name="bytes"/> beside <paramref name="path"/> and commit them over it.</summary>
    static PriorFile CommitOver(string path, byte[] bytes)
    {
        var staged = path + ".staged";
        File.WriteAllBytes(staged, bytes);
        return AtomicFile.Commit(staged, path);
    }

    [Theory]
    [MemberData(nameof(Opens))]
    public void ACommitLandsWhileTheDoorHoldsTheFileAndTheHandleReadsItsOwnBytes(string form)
    {
        var path = Path.Combine(_dir, "a.esp");
        File.WriteAllBytes(path, new byte[] { 1, 1, 1, 1 });
        using (var held = Forms[form](SharedRead.Files, path))
        {
            Assert.Equal(PriorFile.Replaced, CommitOver(path, new byte[] { 2, 2 }));
            var old = new byte[4];
            held.ReadExactly(old);
            Assert.Equal(new byte[] { 1, 1, 1, 1 }, old);
        }
        Assert.Equal(new byte[] { 2, 2 }, File.ReadAllBytes(path));
    }

    // Each read form, opened inside a commit of the file while the target is held, refuses mid-call naming the file.
    [Theory]
    [MemberData(nameof(Opens))]
    public void AnOpenInsideACommitOfTheFileRefusesMidCall(string form)
    {
        var path = Path.Combine(_dir, "b.esp");
        File.WriteAllBytes(path, new byte[] { 1, 1 });
        Exception? seen = null;
        AtomicFile.BeforeSwap.Value = p =>
        {
            using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete);
            seen = Record.Exception(() => Forms[form](SharedRead.Files, path).Dispose());
        };
        try { Assert.Equal(PriorFile.Replaced, CommitOver(path, new byte[] { 2 })); }
        finally { AtomicFile.BeforeSwap.Value = null; }
        Assert.Equal(new LoadOrderChangedMidCallException("b.esp").Message, Assert.IsType<LoadOrderChangedMidCallException>(seen).Message);
    }

    // A plugin's whole read into memory through the door, so a commit right after it meets no handle left behind.
    [Fact]
    public void AWholeReadThroughTheDoorReadsThePluginAndHoldsNothing()
    {
        var path = Path.Combine(_dir, "HcShared.esp");
        var mod = new SkyrimMod(ModKey.FromFileName("HcShared.esp"), SkyrimRelease.SkyrimSE);
        mod.Weapons.AddNew().EditorID = "HcSharedWeap";
        mod.BeginWrite.ToPath(path).WithNoLoadOrder().Write();

        var read = SharedRead.Mod(path);

        Assert.Equal("HcSharedWeap", read.Weapons.Single().EditorID);
        Assert.Equal(PriorFile.Replaced, CommitOver(path, new byte[] { 3 }));
    }

    // ARCHIVE ROW: a bsa_repack commit lands while an asset read holds a file of the archive open, and that read
    // keeps reading the old archive.
    [Fact]
    public void ARepackLandsWhileAnAssetReadHoldsTheArchive()
    {
        var target = Path.Combine(_dir, "Out.bsa");
        var oldBody = BsaBuilder.Bytes("OLD", 64);
        File.WriteAllBytes(target, BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames,
            new[] { ("meshes", new[] { ("a.nif", oldBody) }) }));
        var src = Path.Combine(_dir, "src", "meshes");
        Directory.CreateDirectory(src);
        var newBody = BsaBuilder.Bytes("NEW", 64);
        File.WriteAllBytes(Path.Combine(src, "a.nif"), newBody);
        var packed = BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames, new[] { ("meshes", new[] { ("a.nif", newBody) }) });

        using (var held = SharedRead.Archive(target).Files.Single().AsStream())
        {
            var result = BsaArchive.Pack("bsarch.exe", Path.GetDirectoryName(src)!, target, "-sse", compress: false,
                packer: (_, _, tmp, _, _, _) => { File.WriteAllBytes(tmp, packed); return (0, "", "", null); });
            Assert.True(result.Success, result.Raw);
            var read = new byte[oldBody.Length];
            held.ReadExactly(read);
            Assert.Equal(oldBody, read);
        }
        using var now = SharedRead.Archive(target).Files.Single().AsStream();
        var after = new byte[newBody.Length];
        now.ReadExactly(after);
        Assert.Equal(newBody, after);
    }

    /// <summary>Repack <paramref name="target"/> with a stand-in packer that writes a valid one-file archive.</summary>
    BsaPackResult RepackOver(string target)
    {
        var src = Path.Combine(_dir, "src", "meshes");
        Directory.CreateDirectory(src);
        var body = BsaBuilder.Bytes("NEW", 64);
        File.WriteAllBytes(Path.Combine(src, "a.nif"), body);
        var packed = BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames, new[] { ("meshes", new[] { ("a.nif", body) }) });
        return BsaArchive.Pack("bsarch.exe", Path.GetDirectoryName(src)!, target, "-sse", compress: false,
            packer: (_, _, tmp, _, _, _) => { File.WriteAllBytes(tmp, packed); return (0, "packed", "", null); });
    }

    // HELD, archive lane: an archive another program holds refuses the repack with the held-file sentence once, after
    // the packer's own output, and no lead naming the archive again.
    [Fact]
    public void AHeldArchiveAnswersTheHeldSentenceOnce()
    {
        var target = Path.Combine(_dir, "Held.bsa");
        File.WriteAllBytes(target, new byte[] { 1, 2, 3 });
        BsaPackResult r;
        using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read))
            r = RepackOver(target);

        Assert.False(r.Success);
        Assert.Equal("packed\n\n" + AtomicCommitGuardTests.Held(target), r.Raw);   // stdout, the empty stderr, the sentence
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(target));
    }

    // NOT HELD (unchanged behaviour): a repack commit refused for another reason keeps the lane's own lead.
    [Fact]
    public void ARepackRefusedForAnotherReasonKeepsTheLead()
    {
        var target = Path.Combine(_dir, "ReadOnly.bsa");
        File.WriteAllBytes(target, new byte[] { 1, 2, 3 });
        File.SetAttributes(target, FileAttributes.ReadOnly);
        try
        {
            var r = RepackOver(target);
            Assert.False(r.Success);
            Assert.Contains($"could not place the packed archive at '{target}': ", r.Raw);
        }
        finally { File.SetAttributes(target, FileAttributes.Normal); }
    }

    /// <summary>The product methods that read a whole LOOSE file (never a plugin or archive) with File.ReadAllBytes, by
    /// top-level type and method; a loose file is outside the door (write-path.md).</summary>
    static readonly HashSet<string> LooseWholeReads = new(StringComparer.Ordinal)
    {
        "BsaArchive.SameOnDisk",                  // a loose file compared with an archive body
        "Mo2LoadOrder.ReadPluginsLines",          // plugins.txt
        "PapyrusCompile.Run",                     // the compiler's private build .pex
        "SksePeek.Scan",                          // an SKSE DLL
        "AssetLayers.ReadExplicitSource",         // a placed file's named source
        "AssetLayers.ReadResolvedSource",         // a placed file's resolved source
        "RecordWrites.SeqStaleInPlaceNote",       // a .seq
    };

    /// <summary>The product methods that open their own read FileStream sharing Delete, outside the door's swap mark, by
    /// top-level type and method (write-path.md).</summary>
    static readonly HashSet<string> OwnDeleteSharingReads = new(StringComparer.Ordinal)
    {
        "TextureCopyReader.ReadOne",              // a loose texture's header
        "TextureCopyReader.HashFile",             // a loose texture's hash
        "PluginTextEncoding.IsLocalized",         // the localized-flag peek
        "SksePluginReader.Read",                  // an SKSE DLL
        "AtomicFile.HoldsBytes",                  // a write's same-bytes probe, which must not mark its call
        "AtomicFile.HoldsFileBytes",              // the same probe against a staged file (to_file=)
    };

    // CONSTRUCTION: the door is the only caller of Mutagen's path factories for a plugin or an archive, and of
    // File.OpenRead, in the product assemblies; a read opened any other way would not share Delete. Nor does any
    // product code open a read FileStream without Delete in its share, or with it outside the reads named above (such
    // a read skips the door's swap mark), or read a whole file with File.ReadAllBytes outside the loose-file reads named above.
    [Fact]
    public void NoProductCodeOpensAPluginOrArchiveOutsideTheDoor()
    {
        var banned = typeof(SkyrimMod).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name is "CreateFromBinaryOverlay" or "CreateFromBinary" && m.GetParameters()[0].ParameterType == typeof(ModPath))
            .Concat(typeof(Archive).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == "CreateReader"))
            .Append(typeof(File).GetMethod(nameof(File.OpenRead))!)
            .Cast<MethodBase>()
            .ToList();
        Assert.True(banned.Count >= 4, "the banned factories were not found; did Mutagen rename them?");
        var readAll = typeof(File).GetMethod(nameof(File.ReadAllBytes), new[] { typeof(string) })!;

        var hits = new List<string>();
        foreach (var asm in new[] { typeof(SharedRead).Assembly, ToolSurface.Assembly })
            foreach (var type in Types(asm))
            {
                if (Within(type, typeof(SharedRead))) continue;
                const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                foreach (var m in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
                {
                    var body = Instructions(m).ToList();
                    for (int k = 0; k < body.Count; k++)
                    {
                        if (body[k].Callee is not { } callee) continue;
                        var at = $"{type.FullName}.{m.Name} calls {callee.DeclaringType?.Name}.{callee.Name}";
                        if (banned.Any(b => b.Module == callee.Module && b.MetadataToken == callee.MetadataToken)) hits.Add(at);
                        else if (Same(callee, readAll) && !LooseWholeReads.Contains(Owner(type, m))) hits.Add(at + $" (as {Owner(type, m)})");
                        else if (callee is ConstructorInfo { DeclaringType: var d } c && d == typeof(FileStream) && ReadShare(c, body, k) is { } share)
                        {
                            if (!share) hits.Add(at + " for reading without FileShare.Delete");
                            else if (!OwnDeleteSharingReads.Contains(Owner(type, m))) hits.Add(at + $" for reading outside the door (as {Owner(type, m)})");
                        }
                    }
                }
            }
        Assert.True(hits.Count == 0, string.Join("\n", hits));
    }

    static bool Same(MethodBase a, MethodBase b) => a.Module == b.Module && a.MetadataToken == b.MetadataToken;

    /// <summary>The top-level type and source method a body belongs to, a lambda or local function named for its host.</summary>
    static string Owner(Type type, MethodBase m)
    {
        var top = type;
        while (top.DeclaringType is not null) top = top.DeclaringType;
        var name = m.Name;
        if (name.StartsWith('<') && name.IndexOf('>') is > 1 and var end) name = name[1..end];
        else if (type != top && type.Name.StartsWith('<') && type.Name.IndexOf('>') is > 1 and var tEnd) name = type.Name[1..tEnd];
        return $"{top.Name}.{name}";
    }

    /// <summary>For a FileStream constructor taking a share that opens for reading, whether that share holds Delete; null
    /// for any other open. An access not passed as a constant counts as reading, a share not passed as one as no Delete.</summary>
    static bool? ReadShare(ConstructorInfo ctor, List<(int? I4, MethodBase? Callee)> body, int at)
    {
        var ps = ctor.GetParameters();
        int access = Array.FindIndex(ps, p => p.ParameterType == typeof(FileAccess)), share = Array.FindIndex(ps, p => p.ParameterType == typeof(FileShare));
        if (access < 0 || share < 0) return null;
        int? Arg(int index) => at - (ps.Length - index) is var j and >= 0 ? body[j].I4 : null;
        if (Arg(access) is { } a && (FileAccess)a != FileAccess.Read) return null;
        return Arg(share) is { } s && ((FileShare)s & FileShare.Delete) != 0;
    }

    /// <summary>Every instruction of a body, with the constant an ldc.i4 form pushes and the method a call or newobj names.</summary>
    static IEnumerable<(int? I4, MethodBase? Callee)> Instructions(MethodBase m)
    {
        byte[]? il;
        try { il = m.GetMethodBody()?.GetILAsByteArray(); }
        catch { yield break; }
        if (il is null) yield break;
        var typeArgs = m.DeclaringType is { IsGenericType: true } dt ? dt.GetGenericArguments() : null;
        var methodArgs = m.IsGenericMethod ? m.GetGenericArguments() : null;
        for (int i = 0; i < il.Length;)
        {
            short value = il[i] == 0xFE ? (short)(0xFE00 | il[i + 1]) : il[i];
            i += il[i] == 0xFE ? 2 : 1;
            var op = OpCodesByValue[value];
            MethodBase? callee = null;
            int? i4 = value switch
            {
                >= 0x15 and <= 0x1E => value - 0x16,             // ldc.i4.m1 … ldc.i4.8
                0x1F => (sbyte)il[i],                             // ldc.i4.s
                0x20 => BitConverter.ToInt32(il, i),              // ldc.i4
                _ => null,
            };
            if (op.OperandType == OperandType.InlineMethod)
            {
                try { callee = m.Module.ResolveMethod(BitConverter.ToInt32(il, i), typeArgs, methodArgs); }
                catch { /* a member of an assembly not loaded here: not one of the banned ones */ }
            }
            yield return (i4, callee);
            i += op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, i),
                _ => 4,
            };
        }
    }

    static bool Within(Type? t, Type outer)
    {
        for (; t is not null; t = t.DeclaringType) if (t == outer) return true;
        return false;
    }

    static IEnumerable<Type> Types(Assembly a)
    {
        try { return a.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t is not null)!; }
    }

    static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => o.Value);

}
