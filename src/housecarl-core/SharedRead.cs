using System.IO.Abstractions;
using Microsoft.Win32.SafeHandles;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Archives;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Skyrim;

namespace HousecarlCore;

/// <summary>The one door houseCARL opens a plugin or archive through for reading: every read handle shares Delete, so
/// no read in this process can block another call's commit (File.Replace) of the same file; contract in
/// docs/architecture/write-path.md.</summary>
public static class SharedRead
{
    /// <summary>The share every read handle takes: other readers, and a swap or delete of the file under it, which the
    /// handle survives, still reading the bytes it opened.</summary>
    const FileShare Share = FileShare.Read | FileShare.Delete;

    /// <summary>A read stream on <paramref name="path"/> that shares Delete.</summary>
    public static FileStream File(string path, int bufferSize = 4096, FileOptions options = FileOptions.None)
        => Opening(path, () => new FileStream(path, FileMode.Open, FileAccess.Read, Share, bufferSize, options));

    /// <summary>Open <paramref name="path"/>; an open that fails while another call in this process commits that path
    /// met the commit's swap, so it is that call's change on disk, the mid-call refusal (#1539); any other sharing or
    /// lock violation is another program holding the file, named as that (#1541), unless the call wrote the file.</summary>
    static T Opening<T>(string path, Func<T> open)
    {
        var mark = AtomicFile.SwapMark(path);
        BeforeOpen.Value?.Invoke(path);
        try { return open(); }
        catch (IOException) when (AtomicFile.SwappedSince(path, mark)) { throw MidCallChange.SwappedUnder(path); }
        catch (IOException ex) when (AtomicFile.HeldOpen(ex) && !MidCallChange.Wrote(path)) { throw new FileHeldOpenException(path, ex); }
    }

    /// <summary>Test seam: runs with the path in each open, after its swap mark is taken and before the open.</summary>
    internal static readonly AsyncLocal<Action<string>?> BeforeOpen = new();

    /// <summary>The whole file at <paramref name="path"/>, read on a handle that shares Delete.</summary>
    public static byte[] AllBytes(string path)
    {
        using var fs = File(path, bufferSize: 1);
        var bytes = new byte[fs.Length];
        fs.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>The real file system, except that every read open shares Delete; Mutagen opens a plugin's header, body,
    /// record-type cache and strings, and an archive's every read, through the one it is handed.</summary>
    public static readonly IFileSystem Files = new ShareDeleteFileSystem();

    /// <summary>A lazy overlay of the plugin at <paramref name="path"/>, Mutagen's own path overlay with its reads opened
    /// through <see cref="Files"/>, in the read parameters <see cref="PluginTextEncoding.ReadFor"/> gives it.</summary>
    public static ISkyrimModDisposableGetter Overlay(string path, string? dataDir = null)
        => SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE, Params(path, dataDir));

    /// <summary>The whole plugin at <paramref name="path"/> read into memory, Mutagen's own path read with its reads
    /// opened through <see cref="Files"/>, in the read parameters <see cref="PluginTextEncoding.ReadFor"/> gives it.</summary>
    public static SkyrimMod Mod(string path, bool fileLane = true)
        => SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE, Params(path, null, fileLane));

    static BinaryReadParameters Params(string path, string? dataDir, bool fileLane = true)
        => PluginTextEncoding.ReadFor(path, dataDir, fileLane) with { FileSystem = Files };

    /// <summary>An archive reader whose every open shares Delete.</summary>
    public static IArchiveReader Archive(string path)
        => Mutagen.Bethesda.Archives.Archive.CreateReader(GameRelease.SkyrimSE, path, Files);

    static FileShare ForRead(FileAccess access, FileShare share) => access == FileAccess.Read ? share | FileShare.Delete : share;

    /// <summary>The real file system with the read opens of <see cref="IFile"/> and <see cref="IFileStreamFactory"/> sharing Delete.</summary>
    sealed class ShareDeleteFileSystem : FileSystem
    {
        public ShareDeleteFileSystem()
        {
            File = new ShareDeleteFile(this);
            FileStream = new ShareDeleteStreams(this, base.FileStream);
        }

        public override IFile File { get; }
        public override IFileStreamFactory FileStream { get; }

        sealed class ShareDeleteFile(IFileSystem fs) : FileWrapper(fs)
        {
            public override FileSystemStream Open(string path, FileMode mode, FileAccess access, FileShare share)
                => Opening(path, () => base.Open(path, mode, access, ForRead(access, share)));

            public override FileSystemStream Open(string path, FileMode mode, FileAccess access)
                => Opening(path, () => access == FileAccess.Read ? base.Open(path, mode, access, Share) : base.Open(path, mode, access));

            public override FileSystemStream OpenRead(string path)
                => Opening(path, () => base.Open(path, FileMode.Open, FileAccess.Read, Share));
        }

        sealed class ShareDeleteStreams(IFileSystem fs, IFileStreamFactory real) : IFileStreamFactory
        {
            public IFileSystem FileSystem => fs;
            public FileSystemStream New(string path, FileMode mode) => real.New(path, mode);
            public FileSystemStream New(string path, FileMode mode, FileAccess access)
                => Opening(path, () => access == FileAccess.Read ? real.New(path, mode, access, Share) : real.New(path, mode, access));
            public FileSystemStream New(string path, FileMode mode, FileAccess access, FileShare share)
                => Opening(path, () => real.New(path, mode, access, ForRead(access, share)));
            public FileSystemStream New(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize)
                => Opening(path, () => real.New(path, mode, access, ForRead(access, share), bufferSize));
            public FileSystemStream New(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize, bool useAsync)
                => Opening(path, () => real.New(path, mode, access, ForRead(access, share), bufferSize, useAsync));
            public FileSystemStream New(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize, FileOptions options)
                => Opening(path, () => real.New(path, mode, access, ForRead(access, share), bufferSize, options));
            public FileSystemStream New(string path, FileStreamOptions options)
                => Opening(path, () => real.New(path, options.Access == FileAccess.Read ? CopyWithShare(options) : options));
            public FileSystemStream New(SafeFileHandle handle, FileAccess access) => real.New(handle, access);
            public FileSystemStream New(SafeFileHandle handle, FileAccess access, int bufferSize) => real.New(handle, access, bufferSize);
            public FileSystemStream New(SafeFileHandle handle, FileAccess access, int bufferSize, bool isAsync) => real.New(handle, access, bufferSize, isAsync);
            public FileSystemStream Wrap(System.IO.FileStream fileStream) => real.Wrap(fileStream);

            static FileStreamOptions CopyWithShare(FileStreamOptions o) => new()
            {
                Mode = o.Mode, Access = o.Access, Share = o.Share | FileShare.Delete, Options = o.Options, BufferSize = o.BufferSize,
            };
        }
    }
}

/// <summary>A read refused because another program holds the file open for writing or without sharing it; keeps the
/// violation's HResult, so it still reads as held to <see cref="AtomicFile.HeldOpen"/>.</summary>
public sealed class FileHeldOpenException : IOException
{
    public FileHeldOpenException(string path, IOException inner)
        : base($"houseCARL could not read '{path}': another program has it open, one writing it (Synthesis or another " +
               "patcher, MO2 installing over it, xEdit saving it, another houseCARL session committing it) or a scan, " +
               "so houseCARL changed nothing in it; rerun the call when that program is done.", inner)
        => (FilePath, HResult) = (path, inner.HResult);

    /// <summary>The file another program holds.</summary>
    public string FilePath { get; }
}
