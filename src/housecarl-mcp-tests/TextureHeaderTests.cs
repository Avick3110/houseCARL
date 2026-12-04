using System.Buffers.Binary;
using System.Text;
using HousecarlGenerator;
using Xunit;

namespace HousecarlMcpTests;

/// <summary>The DDS header facts and VRAM TextureHeader reads from synthetic bytes, one fact per test (#1503).</summary>
[Trait("tier", "unit")]
public sealed class TextureHeaderTests
{
    /// <summary>A DDS header: DX10 when <paramref name="dxgi"/> is set, else legacy by FourCC or by bit count and masks.</summary>
    internal static byte[] Dds(int w, int h, int mips = 1, uint? dxgi = null, string? fourCc = null,
        (uint Bits, uint R, uint G, uint B, uint A)? masks = null, bool cube = false, uint arraySize = 1, int depth = 0)
    {
        var b = new byte[dxgi is null ? 128 : 148];
        void Put(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v);
        Encoding.ASCII.GetBytes("DDS ").CopyTo(b, 0);
        Put(4, 124);
        Put(8, 0x1007 | 0x20000u | (depth > 0 ? 0x800000u : 0));
        Put(12, (uint)h); Put(16, (uint)w); Put(24, (uint)depth); Put(28, (uint)mips);
        Put(76, 32);
        if (dxgi is { } d)
        {
            Put(80, 0x4); Encoding.ASCII.GetBytes("DX10").CopyTo(b, 84);
            Put(128, d); Put(132, depth > 0 ? 4u : 3u); Put(136, cube ? 0x4u : 0); Put(140, arraySize);
        }
        else if (fourCc is not null)
        {
            Put(80, 0x4);
            if (fourCc.Length == 4) Encoding.ASCII.GetBytes(fourCc).CopyTo(b, 84); else Put(84, uint.Parse(fourCc));
        }
        else if (masks is { } m)
        {
            Put(80, 0x40 | (m.A != 0 ? 0x1u : 0)); Put(88, m.Bits); Put(92, m.R); Put(96, m.G); Put(100, m.B); Put(104, m.A);
        }
        if (cube && dxgi is null) Put(112, 0x200 | 0xFC00);
        if (depth > 0 && dxgi is null) Put(112, 0x200000);
        return b;
    }

    /// <summary>The facts of a header followed by exactly the chain it declares, and the chain's VRAM.</summary>
    static TextureHeader Whole(byte[] head)
    {
        var probe = TextureHeader.Read(head, long.MaxValue);
        var fileBytes = probe.LegacyFormat == "R8G8B8" ? probe.VramBytes!.Value / 4 * 3 : probe.VramBytes!.Value;
        return TextureHeader.Read(head, head.Length + fileBytes);
    }

    public static TheoryData<uint, string> DxgiNames() => new()
    {
        { 2, "R32G32B32A32_FLOAT" }, { 10, "R16G16B16A16_FLOAT" }, { 11, "R16G16B16A16_UNORM" }, { 24, "R10G10B10A2_UNORM" },
        { 28, "R8G8B8A8_UNORM" }, { 29, "R8G8B8A8_UNORM_SRGB" }, { 34, "R16G16_FLOAT" }, { 35, "R16G16_UNORM" },
        { 41, "R32_FLOAT" }, { 49, "R8G8_UNORM" }, { 54, "R16_FLOAT" }, { 56, "R16_UNORM" }, { 61, "R8_UNORM" },
        { 65, "A8_UNORM" }, { 71, "BC1_UNORM" }, { 72, "BC1_UNORM_SRGB" }, { 74, "BC2_UNORM" }, { 75, "BC2_UNORM_SRGB" },
        { 77, "BC3_UNORM" }, { 78, "BC3_UNORM_SRGB" }, { 80, "BC4_UNORM" }, { 81, "BC4_SNORM" }, { 83, "BC5_UNORM" },
        { 84, "BC5_SNORM" }, { 85, "B5G6R5_UNORM" }, { 86, "B5G5R5A1_UNORM" }, { 87, "B8G8R8A8_UNORM" },
        { 88, "B8G8R8X8_UNORM" }, { 91, "B8G8R8A8_UNORM_SRGB" }, { 93, "B8G8R8X8_UNORM_SRGB" }, { 95, "BC6H_UF16" },
        { 96, "BC6H_SF16" }, { 98, "BC7_UNORM" }, { 99, "BC7_UNORM_SRGB" }, { 115, "B4G4R4A4_UNORM" },
    };

    [Theory, MemberData(nameof(DxgiNames))]
    public void ADx10HeaderNamesItsDxgiFormat(uint dxgi, string name)
    {
        var t = TextureHeader.Read(Dds(64, 64, dxgi: dxgi), long.MaxValue);
        Assert.Equal(name, t.Format);
        Assert.Equal(DdsHeaderKind.Dx10, t.HeaderKind);
        Assert.Equal(148, t.HeaderBytes);
        Assert.Null(t.LegacyFormat);
    }

    public static TheoryData<string, string, string> FourCcNames() => new()
    {
        { "DXT1", "DXT1", "BC1_UNORM" }, { "DXT2", "DXT2", "BC2_UNORM" }, { "DXT3", "DXT3", "BC2_UNORM" },
        { "DXT4", "DXT4", "BC3_UNORM" }, { "DXT5", "DXT5", "BC3_UNORM" }, { "ATI1", "ATI1", "BC4_UNORM" },
        { "BC4U", "BC4U", "BC4_UNORM" }, { "BC4S", "BC4S", "BC4_SNORM" }, { "ATI2", "ATI2", "BC5_UNORM" },
        { "BC5U", "BC5U", "BC5_UNORM" }, { "BC5S", "BC5S", "BC5_SNORM" }, { "36", "A16B16G16R16", "R16G16B16A16_UNORM" },
        { "111", "R16F", "R16_FLOAT" }, { "112", "G16R16F", "R16G16_FLOAT" }, { "113", "A16B16G16R16F", "R16G16B16A16_FLOAT" },
        { "114", "R32F", "R32_FLOAT" }, { "116", "A32B32G32R32F", "R32G32B32A32_FLOAT" },
    };

    [Theory, MemberData(nameof(FourCcNames))]
    public void ALegacyFourCcNamesItsD3d9AndDxgiFormat(string fourCc, string legacy, string name)
    {
        var t = TextureHeader.Read(Dds(64, 64, fourCc: fourCc), long.MaxValue);
        Assert.Equal((legacy, name), (t.LegacyFormat, t.Format));
        Assert.Equal(DdsHeaderKind.Legacy, t.HeaderKind);
        Assert.Equal(128, t.HeaderBytes);
    }

    public static TheoryData<uint, uint, uint, uint, uint, string, string> MaskNames() => new()
    {
        { 32, 0xff0000, 0xff00, 0xff, 0xff000000, "A8R8G8B8", "B8G8R8A8_UNORM" },
        { 32, 0xff0000, 0xff00, 0xff, 0, "X8R8G8B8", "B8G8R8X8_UNORM" },
        { 32, 0xff, 0xff00, 0xff0000, 0xff000000, "A8B8G8R8", "R8G8B8A8_UNORM" },
        { 32, 0xff, 0xff00, 0xff0000, 0, "X8B8G8R8", "X8B8G8R8" },
        { 32, 0x3ff, 0xffc00, 0x3ff00000, 0xc0000000, "A2B10G10R10", "R10G10B10A2_UNORM" },
        { 32, 0xffff, 0xffff0000, 0, 0, "G16R16", "R16G16_UNORM" },
        { 24, 0xff0000, 0xff00, 0xff, 0, "R8G8B8", "R8G8B8" },
        { 16, 0xf800, 0x7e0, 0x1f, 0, "R5G6B5", "B5G6R5_UNORM" },
        { 16, 0x7c00, 0x3e0, 0x1f, 0x8000, "A1R5G5B5", "B5G5R5A1_UNORM" },
        { 16, 0x7c00, 0x3e0, 0x1f, 0, "X1R5G5B5", "X1R5G5B5" },
        { 16, 0xf00, 0xf0, 0xf, 0xf000, "A4R4G4B4", "B4G4R4A4_UNORM" },
        { 16, 0xff, 0, 0, 0xff00, "A8L8", "A8L8" },
        { 16, 0xffff, 0, 0, 0, "L16", "R16_UNORM" },
        { 8, 0xff, 0, 0, 0, "L8", "R8_UNORM" },
        { 8, 0, 0, 0, 0xff, "A8", "A8_UNORM" },
    };

    [Theory, MemberData(nameof(MaskNames))]
    public void ALegacyMaskSetNamesItsD3d9AndDxgiFormat(uint bits, uint r, uint g, uint b, uint a, string legacy, string name)
    {
        var t = TextureHeader.Read(Dds(64, 64, masks: (bits, r, g, b, a)), long.MaxValue);
        Assert.Equal((legacy, name), (t.LegacyFormat, t.Format));
    }

    // Pins unchanged behaviour: each level's size sums to the chain the file holds, every named format.
    [Theory, MemberData(nameof(DxgiNames))]
    public void ADx10FormatsLevelsSumToItsChain(uint dxgi, string name) => LevelsSumToTheChain(Dds(64, 32, 7, dxgi: dxgi), name);

    [Theory, MemberData(nameof(MaskNames))]
    public void ALegacyMaskFormatsLevelsSumToItsChain(uint bits, uint r, uint g, uint b, uint a, string legacy, string name)
        => LevelsSumToTheChain(Dds(64, 32, 7, masks: (bits, r, g, b, a)), name);

    static void LevelsSumToTheChain(byte[] head, string name)
    {
        var t = Whole(head);
        Assert.Equal(name, t.Format);
        Assert.Equal(t.Bytes - t.HeaderBytes, Enumerable.Range(0, t.Mips).Sum(m => (long)t.LevelBytes(m)!.Value));
    }

    [Fact]
    public void LevelSizesFollowTheFormatAHeaderNamesHoweverItWasBuilt()
    {
        var bc4 = TextureHeader.Read(Dds(4, 4, dxgi: 80), long.MaxValue);
        Assert.Equal(8, bc4.LevelBytes(0));
        Assert.Equal(16, (bc4 with { Format = "BC5_UNORM" }).LevelBytes(0));
        var built = new TextureHeader(164, DdsHeaderKind.Dx10, "R8G8B8A8_UNORM", null, 2, 2, 1, 1, 1, false, false,
            AlphaStorage.Full, 16, false, []);
        Assert.Equal(16, built.LevelBytes(0));
        Assert.Null((built with { Format = "NOT_A_FORMAT" }).LevelBytes(0));
    }

    [Fact]
    public void AnAlphaMaskWithoutTheAlphaFlagDoesNotCount()
    {
        var head = Dds(64, 64, masks: (32, 0xff0000, 0xff00, 0xff, 0xff000000));
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(80), 0x40);
        Assert.Equal("X8R8G8B8", TextureHeader.Read(head, long.MaxValue).LegacyFormat);
    }

    [Fact]
    public void TheAlphaFlagAloneCountsTheAlphaMask()
    {
        var head = Dds(64, 64, masks: (8, 0, 0, 0, 0xff));
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(80), 0x2);
        var t = TextureHeader.Read(head, long.MaxValue);
        Assert.Equal(("A8", "A8_UNORM"), (t.LegacyFormat, t.Format));
    }

    [Fact]
    public void AnUnmatchedLegacyMaskSetOrFourCcIsAnUnknownFormat()
    {
        foreach (var head in new[] { Dds(64, 64, masks: (16, 0x1, 0x2, 0x4, 0)), Dds(64, 64, fourCc: "ABCD") })
        {
            var t = TextureHeader.Read(head, long.MaxValue);
            Assert.Null(t.LegacyFormat);
            Assert.Null(t.Format);
            Assert.Equal([TextureValidity.UnknownFormat], t.Validity);
        }
    }

    [Fact]
    public void AnUnknownFormatIsAFactWithNoVram()
    {
        var t = TextureHeader.Read(Dds(64, 64, dxgi: 200), long.MaxValue);
        Assert.Null(t.Format);
        Assert.Null(t.VramBytes);
        Assert.Equal([TextureValidity.UnknownFormat], t.Validity);
    }

    [Fact]
    public void ACubemapIsReadFromEitherHeaderAndCountsSixFaces()
    {
        var legacy = Whole(Dds(64, 64, fourCc: "DXT1", cube: true));
        var dx10 = Whole(Dds(64, 64, dxgi: 71, cube: true));
        Assert.True(legacy.Cubemap);
        Assert.True(dx10.Cubemap);
        Assert.Equal(6 * 16 * 16 * 8, legacy.VramBytes);
        Assert.Equal(legacy.VramBytes, dx10.VramBytes);
        Assert.False(TextureHeader.Read(Dds(64, 64, fourCc: "DXT1"), long.MaxValue).Cubemap);
    }

    [Fact]
    public void SrgbIsTheFormatsOwnFlag()
    {
        Assert.True(TextureHeader.Read(Dds(64, 64, dxgi: 99), long.MaxValue).Srgb);
        Assert.False(TextureHeader.Read(Dds(64, 64, dxgi: 98), long.MaxValue).Srgb);
        Assert.False(TextureHeader.Read(Dds(64, 64, fourCc: "DXT5"), long.MaxValue).Srgb);
    }

    [Theory]
    [InlineData(71u, AlphaStorage.OneBit)]
    [InlineData(77u, AlphaStorage.Full)]
    [InlineData(98u, AlphaStorage.Full)]
    [InlineData(80u, AlphaStorage.None)]
    [InlineData(83u, AlphaStorage.None)]
    [InlineData(88u, AlphaStorage.None)]
    [InlineData(87u, AlphaStorage.Full)]
    [InlineData(86u, AlphaStorage.OneBit)]
    public void AlphaStorageIsWhatTheFormatCanHold(uint dxgi, AlphaStorage alpha)
        => Assert.Equal(alpha, TextureHeader.Read(Dds(64, 64, dxgi: dxgi), long.MaxValue).Alpha);

    [Theory]
    [InlineData(1024, 1024, 11, MipChain.Full)]
    [InlineData(1024, 1024, 10, MipChain.VanillaComplete)]
    [InlineData(4096, 2048, 13, MipChain.Full)]
    [InlineData(4096, 2048, 11, MipChain.VanillaComplete)]
    [InlineData(4096, 2048, 12, MipChain.VanillaComplete)]
    [InlineData(4096, 2048, 10, MipChain.Truncated)]
    [InlineData(512, 512, 1, MipChain.Truncated)]
    [InlineData(1, 1, 1, MipChain.Full)]
    [InlineData(2, 2, 1, MipChain.VanillaComplete)]
    [InlineData(2048, 4096, 13, MipChain.Full)]                      // the taller side sets the full chain
    [InlineData(2048, 4096, 12, MipChain.VanillaComplete)]
    public void TheMipChainIsFullVanillaCompleteOrTruncated(int w, int h, int mips, MipChain chain)
    {
        var t = TextureHeader.Read(Dds(w, h, mips, dxgi: 28), long.MaxValue);
        Assert.Equal(chain, t.Chain);
        Assert.Equal(mips, t.Mips);
    }

    [Fact]
    public void AMipCountOfZeroIsOneLevel() => Assert.Equal(1, TextureHeader.Read(Dds(64, 64, 0, dxgi: 98), long.MaxValue).Mips);

    [Fact]
    public void AZeroByteFileIsAFact()
    {
        var t = TextureHeader.Read([]);
        Assert.Equal([TextureValidity.ZeroBytes], t.Validity);
        Assert.Null(t.HeaderKind);
        Assert.Null(t.VramBytes);
    }

    [Fact]
    public void BytesWithoutTheMagicOrAWholeHeaderAreNotADds()
    {
        Assert.Equal([TextureValidity.NotDds], TextureHeader.Read(Encoding.ASCII.GetBytes(new string('x', 200))).Validity);
        Assert.Equal([TextureValidity.NotDds], TextureHeader.Read(Dds(64, 64, fourCc: "DXT1")[..100]).Validity);
        Assert.Equal([TextureValidity.NotDds], TextureHeader.Read(Dds(64, 64, dxgi: 98)[..140]).Validity);
    }

    [Fact]
    public void AFileShorterThanItsChainIsDataShortAndTrailingBytesAreNot()
    {
        var head = Dds(64, 64, 7, fourCc: "DXT1");
        var need = head.Length + Whole(head).VramBytes!.Value;
        Assert.Equal([TextureValidity.DataShort], TextureHeader.Read(head, need - 1).Validity);
        Assert.Empty(TextureHeader.Read(head, need).Validity);
        Assert.Empty(TextureHeader.Read(head, need + 56).Validity);
    }

    [Fact]
    public void ABlockCompressedTopLevelNotAMultipleOf4IsAFact()
    {
        Assert.Equal([TextureValidity.BcNotMultipleOf4], Whole(Dds(6, 8, dxgi: 98)).Validity);
        Assert.Empty(Whole(Dds(8, 8, dxgi: 98)).Validity);
        Assert.Empty(Whole(Dds(6, 8, dxgi: 28)).Validity);
        Assert.Equal([TextureValidity.BcNotMultipleOf4], Whole(Dds(8, 6, dxgi: 98)).Validity);
    }

    [Fact]
    public void ASideOver16384IsAFact()
    {
        Assert.Equal([TextureValidity.SideOver16384], Whole(Dds(16388, 4, dxgi: 71)).Validity);
        Assert.Empty(Whole(Dds(16384, 4, dxgi: 71)).Validity);
        Assert.Equal([TextureValidity.SideOver16384], Whole(Dds(4, 16388, dxgi: 71)).Validity);
    }

    [Fact]
    public void AHeaderWhoseSizeFieldIsNot124IsNotADds()
    {
        var head = Dds(64, 64, fourCc: "DXT1");
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), 100);
        Assert.Equal([TextureValidity.NotDds], TextureHeader.Read(head, long.MaxValue).Validity);
    }

    [Theory]
    [InlineData(16u, 0xf800u, 0x7e0u, 0x1fu, 0u)]
    [InlineData(16u, 0x7c00u, 0x3e0u, 0x1fu, 0u)]
    public void AFormatNifScanCallsUnsupportedIsAFact(uint bits, uint r, uint g, uint b, uint a)
        => Assert.Equal([TextureValidity.NifScanUnsupported], Whole(Dds(64, 64, masks: (bits, r, g, b, a))).Validity);

    [Fact]
    public void TheDx10SpellingOfR5G6B5IsUnsupportedTooAndItsNeighboursAreNot()
    {
        Assert.Equal([TextureValidity.NifScanUnsupported], Whole(Dds(64, 64, dxgi: 85)).Validity);
        Assert.Empty(Whole(Dds(64, 64, masks: (16, 0x7c00, 0x3e0, 0x1f, 0x8000))).Validity);
        Assert.Empty(Whole(Dds(64, 64, masks: (32, 0xff0000, 0xff00, 0xff, 0xff000000))).Validity);
    }

    [Fact]
    public void Rgb24IsCountedAtFourBytesAndMarkedInferred()
    {
        var head = Dds(512, 512, masks: (24, 0xff0000, 0xff00, 0xff, 0));
        var t = TextureHeader.Read(head, head.Length + 512 * 512 * 3);
        Assert.True(t.VramInferred);
        Assert.Equal(512 * 512 * 4, t.VramBytes);
        Assert.Empty(t.Validity);
        Assert.Equal([TextureValidity.DataShort], TextureHeader.Read(head, head.Length + 512 * 512 * 3 - 1).Validity);
        Assert.False(TextureHeader.Read(Dds(512, 512, dxgi: 87), long.MaxValue).VramInferred);
    }

    [Theory]
    [InlineData(4, 4, 1, 71u, 8L)]                                   // one BC1 block
    [InlineData(2, 2, 1, 71u, 8L)]                                   // under 4×4 pads to a block
    [InlineData(1024, 1024, 11, 98u, 1398128L)]                       // BC7, full chain: 1 B/px × 4/3 plus padded tails
    [InlineData(1024, 1024, 11, 71u, 699064L)]                        // BC1 is half
    [InlineData(256, 128, 1, 87u, 256 * 128 * 4L)]                   // 32-bit, one level
    [InlineData(3, 3, 2, 61u, 9L + 1L)]                              // 8-bit, odd sides, rows unpadded
    public void VramIsBlocksTimesMips(int w, int h, int mips, uint dxgi, long vram)
        => Assert.Equal(vram, TextureHeader.Read(Dds(w, h, mips, dxgi: dxgi), long.MaxValue).VramBytes);

    [Fact]
    public void VramCountsEveryArraySliceAndEveryVolumeLayer()
    {
        Assert.Equal(3 * 16 * 16 * 16, TextureHeader.Read(Dds(64, 64, dxgi: 98, arraySize: 3), long.MaxValue).VramBytes);
        var volume = TextureHeader.Read(Dds(8, 8, 2, masks: (8, 0xff, 0, 0, 0), depth: 4), long.MaxValue);
        Assert.Equal(4, volume.Depth);
        Assert.Equal(8 * 8 * 4 + 4 * 4 * 2, volume.VramBytes);
    }

    [Fact]
    public void ADx10VolumeIsReadFromItsDimension()
    {
        var volume = TextureHeader.Read(Dds(8, 8, 2, dxgi: 61, depth: 4), long.MaxValue);
        Assert.Equal(4, volume.Depth);
        Assert.Equal(8 * 8 * 4 + 4 * 4 * 2, volume.VramBytes);
    }

    [Fact]
    public void ADx10ArraySizeOfZeroIsOneSlice()
    {
        var t = TextureHeader.Read(Dds(64, 64, dxgi: 98, arraySize: 0), long.MaxValue);
        Assert.Equal(1, t.ArraySize);
        Assert.Equal(16 * 16 * 16, t.VramBytes);
    }

    /// <summary>A compressed archive stores far fewer bytes than the texture takes; the figure is the header's chain.</summary>
    [Fact]
    public void ACompressedArchiveEntrysVramIsItsHeadersNotItsStoredSize()
    {
        var head = Dds(1024, 1024, 11, dxgi: 98);
        var file = new byte[head.Length + 1398128];
        head.CopyTo(file, 0);
        var archive = BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames | BsaBuilder.Compressed,
            [("textures", [("flat.dds", file)])]);
        var path = Path.Combine(Path.GetTempPath(), "hc-texhead-" + Guid.NewGuid().ToString("N") + ".bsa");
        File.WriteAllBytes(path, archive);
        try
        {
            var bytes = new ArchiveReader().ReadEntry(path, "textures/flat.dds")!;
            var t = TextureHeader.Read(bytes);
            Assert.Equal(1398128, t.VramBytes);
            Assert.Empty(t.Validity);
            Assert.True(archive.Length < 20000, $"the archive stores {archive.Length} bytes");
        }
        finally { File.Delete(path); }
    }

    /// <summary>Pins unchanged behaviour (assets.md, Known limits): Mutagen's LE (v104) zlib entry stream throws on its
    /// Length, so a compressed LE entry does not read and the read says why.</summary>
    [Fact]
    public void AnLeCompressedEntryDoesNotRead()
    {
        // Patterned, so the entry's blocks are compressed, not stored (random bytes would not compress).
        var data = Enumerable.Range(0, 200_000).Select(i => (byte)(i % 97 ^ i / 1000)).ToArray();
        "DDS "u8.CopyTo(data);
        var dir = Path.Combine(Path.GetTempPath(), "hc-le-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var bsa = Path.Combine(dir, "Le.bsa");
            var archive = BsaBuilder.Build(104, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames | BsaBuilder.Compressed,
                                           [(@"textures\le", [("t.dds", data)])]);
            Assert.True(archive.Length < data.Length / 2, "the entry is stored compressed");
            File.WriteAllBytes(bsa, archive);
            using var assets = AssetResolver.Build("", "", dir, Array.Empty<string>(), [new ActiveArchive(bsa, "Le.esp", 0)]);
            var view = assets.Capture();
            var (bytes, error) = view.ReadSource(view.ResolveForPlacement(@"textures\le\t.dds").Sources.Single());
            Assert.Null(bytes);
            Assert.Contains("Length is not supported", error);
        }
        finally
        {
            GC.Collect(); GC.WaitForPendingFinalizers();   // a failed LE zlib read leaves its file handle to the finalizer
            Directory.Delete(dir, true);
        }
    }
}
