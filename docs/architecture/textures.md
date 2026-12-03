---
updated: 2026-12-03
covers: [src/housecarl-core/TextureHeader.cs, src/housecarl-core/TextureDecode.cs, src/housecarl-core/texture-slots.json, src/housecarl-core/TextureSlots.cs]
---
# Textures

## What it is
`TextureHeader` reads what a DDS file's header states and the VRAM its whole mip chain takes, from bytes alone: the
first 148 bytes and the length of a loose file, or the whole entry a BSA read returns. No tool answers with it yet; the
texture form and the textures check family build on it. It holds nothing between calls and decodes no pixels;
`TextureDecode` (below) does.

## Contracts
- Format is the DXGI name Microsoft's legacy-formats page maps the file's format to, or the D3D9 name where it lists
  none (`R8G8B8`, `X1R5G5B5`, `X8B8G8R8`, `A8L8`); `LegacyFormat` is the D3D9 name of a legacy header's format.
- VRAM is 4×4 blocks (a level under 4 pads to one block) or unpadded rows, summed over the header's mip count, × 6 for a
  cubemap, × the DX10 array size, each volume level at its own depth. It is never a file or stored size.
- A format with no DXGI equivalent is counted at its in-memory size (RGB24 at 4 bytes a texel) and marked `VramInferred`.
- The chain is `Full` when it reaches 1×1, `VanillaComplete` when its mip count is at least log2 of the shorter side,
  rounded down (vanilla's convention: on power-of-two sides it reaches where the shorter side is 2, and a shorter side
  of 1 makes any chain at least this), else `Truncated`. A mip count of 0 is one level, as DirectXTex reads it.
- Alpha storage is what the format can hold (BC1 and 5:5:5:1 one bit), not what the pixels use.
- Validity facts: `ZeroBytes`; `NotDds` (no magic, a header size field not 124, or fewer bytes than the header);
  `DataShort` (fewer bytes than the chain needs; trailing bytes past it are not a fact); `BcNotMultipleOf4`;
  `SideOver16384`; `NifScanUnsupported`, the formats `texture-slots.json` lists under `nifscanUnsupported` with their
  source; `UnknownFormat`, which carries no VRAM. What each does in game is unsettled.

## Decode
`TextureDecode` turns a file's bytes in memory into pixels: one `DecodedImage` per slice (cube face or array item) and
mip, slice by slice and each slice's mips from the top, decoded lazily one at a time as the caller enumerates them. It
writes no file and holds nothing between calls. BC formats go through BCnEncoder.NET; uncompressed formats are read here.
Each level's size comes from `TextureHeader.LevelBytes`, the same arithmetic as its VRAM and `DataShort`, so the walk
and the facts cannot disagree; `TextureHeader.Slices` is faces × array items.
- 8-bit-or-narrower formats give `Rgba8` (four bytes a texel); 16-bit and BC6H give `RgbaFloat` (four floats a texel).
- Channels are those of the DXGI format DirectXTex maps the file to, checked against texconv's decode, not against the
  game. R8G8B8 and X1R5G5B5 map to no DXGI format, and B5G6R5 and X1R5G5B5 are NifScan-unsupported: what the game
  shows for them is unsettled. A channel the format lacks is 0, a missing alpha opaque. So
  BC4 and L8 (R8) fill red only, BC5 and A8L8 (R8G8, luminance in red, alpha in green) red and green. texconv copies a
  red-only format's red into green and blue when it widens to RGBA; houseCARL does not.
- 5- and 6-bit channels widen to 8 bits by repeating their high bits (texconv's result); BC1 index 3 in three-colour
  mode is transparent black; sRGB formats are their stored values, no colour conversion.
- `DecodeVerified` lists the formats whose decode matched texconv's on the dev instance, every mip: BC1-BC7 (BC4 and
  BC5 unsigned only), the sRGB BC3 and BC7, R16G16B16A16 float and UNORM, R8G8B8A8, B8G8R8A8, B8G8R8X8, R8G8B8,
  B5G6R5, X1R5G5B5, A8L8 and R8 (L8). Tolerance: 0 for uncompressed and BC7, 2/255 for BC1-BC5, 1 half-float ULP
  for BC6H; measured worst was 1/255 for BC1-BC4 and 0 elsewhere.
- `Refusal` gives the one sentence pixel work says instead: not a DDS, a format not on `DecodeVerified`, fewer bytes
  than the chain, a volume texture. `Decode` throws with that sentence.

## Pinned by
- `TextureHeaderTests` — every format name, header kind, cube, sRGB, alpha, chain, each validity fact, RGB24, the VRAM
  arithmetic, and a compressed archive entry's figure against its stored size.
- `DevInstanceTextureHeaderTests` (local, `HOUSECARL_DEV_INSTANCE`) — every loose texture not `VramInferred`, any format
  and either header: VRAM is its file less its header, none short and none with a chain's worth of bytes past it (an
  under-count), the total to 3 decimals; every vanilla `Skyrim - Textures0.bsa` entry's VRAM is its decompressed data.
- `TextureHeaderTests` also pins `LevelBytes`: every named format's levels sum to its chain, and the sizes follow the
  `Format` a header names, however it was built.
- `TextureDecodeTests` — each uncompressed format's texel, BC1 three-colour alpha, BC4 and BC5 channels, one block per
  BC2, BC3, BC6H and BC7 format against texconv's decode (BC6H's alpha opaque), image order and sizes, a non-square
  image's width and height, array slices, a BC mip under 4 texels taking one whole block, every `DecodeVerified` format
  having a decoder, and every refusal sentence.
- `DevInstanceTextureDecodeTests` (local, `HOUSECARL_DEV_INSTANCE` and `HOUSECARL_TEXCONV` = texconv.exe with
  texdiag.exe beside it) — R26: one file per (format, header kind, cube) the G1 census lists on the dev instance's
  enabled mods and vanilla archives (29 files), every slice and mip against texconv's decode, the header facts against
  `texdiag info`, and `DecodeVerified` equal to the formats that pass.

## Where
`src/housecarl-core/TextureHeader.cs`, `src/housecarl-core/TextureDecode.cs`; the unsupported-format list in
`src/housecarl-core/texture-slots.json`, printed into the texture-reference skill.

## Related
- `nif.md` — the slot table the format list shares a file with.
- `assets.md` — `AssetResolver.ReadSource`, the bytes of any copy.
