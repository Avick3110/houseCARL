---
updated: 2026-12-03
covers: [src/housecarl-core/TextureHeader.cs, src/housecarl-core/texture-slots.json, src/housecarl-core/TextureSlots.cs]
---
# Textures

## What it is
`TextureHeader` reads what a DDS file's header states and the VRAM its whole mip chain takes, from bytes alone: the
first 148 bytes and the length of a loose file, or the whole entry a BSA read returns. No tool answers with it yet; the
texture form and the textures check family build on it. It holds nothing between calls and decodes no pixels.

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

## Pinned by
- `TextureHeaderTests` — every format name, header kind, cube, sRGB, alpha, chain, each validity fact, RGB24, the VRAM
  arithmetic, and a compressed archive entry's figure against its stored size.
- `DevInstanceTextureHeaderTests` (local, `HOUSECARL_DEV_INSTANCE`) — every loose texture not `VramInferred`, any format
  and either header: VRAM is its file less its header, none short and none with a chain's worth of bytes past it (an
  under-count), the total to 3 decimals; every vanilla `Skyrim - Textures0.bsa` entry's VRAM is its decompressed data.

## Where
`src/housecarl-core/TextureHeader.cs`; the unsupported-format list in `src/housecarl-core/texture-slots.json`, printed
into the texture-reference skill.

## Related
- `nif.md` — the slot table the format list shares a file with.
- `assets.md` — `AssetResolver.ReadSource`, the bytes of any copy.
