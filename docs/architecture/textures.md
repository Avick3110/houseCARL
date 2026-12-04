---
updated: 2026-12-04
covers: [src/housecarl-core/TextureHeader.cs, src/housecarl-core/TextureDecode.cs, src/housecarl-core/TexturePixels.cs, src/housecarl-core/texture-slots.json, src/housecarl-core/TextureSlots.cs, src/housecarl-core/GeneratedOutput.cs, src/housecarl-mcp/TextureForm.cs, src/housecarl-mcp/TextureFields.cs, src/housecarl-mcp/TextureJson.cs]
---
# Textures

## What it is
`TextureHeader` reads what a DDS file's header states and the VRAM its whole mip chain takes, from bytes alone: the
first 148 bytes and the length of a loose file, or the whole entry a BSA read returns. It holds nothing
between calls and decodes no pixels; `TextureDecode` (below) does.

`asset_status project={form:"texture", vram, pixels}` answers with it: one JSON row per copy of each selected `.dds`
path, the copies chosen by `source_provider=`, byte identity between a path's copies, and under `pixels` each copy's
channel statistics (`TexturePixels`, below).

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
  than the chain, a volume texture, a side over 16,384, more mips than reach 1×1, a block-compressed side not a multiple
  of 4 (the last three are shapes Direct3D 11 would not load, refused rather than decoded as no game would). `Decode`
  throws with that sentence.

## Pixel facts
`TexturePixels.Measure` walks `Decode`'s images and, for each slice and mip, counts each channel's minimum, maximum and
mean, and the share of texels whose alpha is 0 and whose alpha is full (255; 1.0 in a float image, where an alpha above
1 counts as neither). It keeps four running sums per image, so no image outlives its own pass. Values are in the decoded
unit: bytes for an `Rgba8` decode, the decoded float for `RgbaFloat`. A channel the format lacks is reported as the
decoder fills it (Decode above: 0, alpha opaque), so BC5's blue is 0 and every opaque format's alpha shares are 0 and 1.
A float image holding NaN or an infinity is refused (`TexturePixels.NotFinite`): no number states it and JSON has none.
Exact counts only: no threshold, class, verdict or finding (Aaron's parity ruling, 2026-12-04).

## The texture form
- **Surface.** `project` absent is the answer `asset_status` always gave. `project` without `form`, or a form other than
  `texture`, is refused; so are `format="text"`, `walk=`, `links=` and `counts_only=`, each in one sentence. An unset
  format answers JSON. Selection (`paths`, `under`, `formids`, `provider`, `exclude`), `limit`/`offset` and `to_file=`
  are the tool's own; `limit` and `offset` count paths, and a path's copies are rendered together or not at all. The
  result file stamps `identity_repeats`, so `paths=@file` re-enters each path once (output-and-artifacts.md).
- **Which paths.** Only `.dds` paths get rows; the rest of the selection is counted in `non_dds_paths` and left out of the
  window, so a page holds textures only.
- **Which copies.** `source_provider=` `*winner` (or unset) reads the winning copy, an active provider's name its copy
  (winner-first among a mod's own copies, as `AssetSourceSelection.NameMatches` matches), `*all` every provider's,
  winner first. `*all` is a token only this form reads; elsewhere it stays an ordinary (absent) provider name. A name
  no active provider has is refused through `FileSelection.UnknownProvider`, the door `provider=` uses, so while an
  enabled mod folder would not open the refusal says the name may be in it; a provider that does not ship one path is an error row on that path, as is a path
  nothing provides.
- **One table.** Every row is written from `TextureFields` (key, unit, getter, when asked): the inline rows, the
  result file's rows, its `row_schema` order and its units note. `vram_bytes` is written only under `vram:true`,
  `identical_to` only under `*all`, `error` only on a row that failed; under `pixels:true`, `pixels_0_255` or
  `pixels_float` only on a copy with pixel facts and `pixel_error` only on one without (Pixels, below). Shape facts of a file that is not a DDS are null.
  `size_bytes` is the file's length; an archived copy's is its unpacked length, the bytes the archive read returns.
- **Caveats** are tokens, not prose: `installed_not_resident` on every VRAM figure, `vram_inferred` beside it on a
  format with no DXGI equivalent, `effect_unsettled:<fact>` for each validity fact.
- **Identity** (`*all` only) is by bytes, size first: an archived copy is hashed (SHA-256) as it is read, because its
  whole entry is read for the header anyway; a loose copy is hashed only when another copy of the path has its length,
  except under `pixels:true`, where every copy's whole bytes are read and hashed as they are (Pixels, below).
  `identical_to` names the other providers whose hash equals this copy's, among the copies that read: empty when none
  of them does or the path has one provider. A copy that cannot be read is an error row with `identical_to` null, and
  is left out of every other row's list, so a copy whose only twin would not read shows `[]`; that row's `error` says why.
- **Generated tag.** `generated` names the tool from `GeneratedOutput.Marked` whose plugin or marker file sits at the
  root of the folder the copy ships from (the mod folder of a loose file, the folder of an archive). A copy in MO2's
  overwrite or the game's Data folder is never tagged: every tool writes there, so a generator's plugin left there does
  not make the other files its output, and real generator output left there goes untagged. `Occlusion.esp`, which
  DynDOLOD and xLODGen both write, tags its folder `DynDOLOD or xLODGen`; a folder that also holds a DynDOLOD plugin is
  `DynDOLOD`. TexGen, xLODGen and
  Synthesis are listed but never tagged alone: no file only one of them writes marks its output (TexGen's billboard `.txt` and
  xLODGen's `.btr` ship in ordinary mods too). The server instructions' generated-output sentence is printed from the
  same list.
- **Pixels** (`pixels:true`). Each copy's whole bytes are read once, for its header, its hash (under `*all`) and its
  pixel facts, then dropped before the next copy. The facts go under `pixels_0_255` or `pixels_float`, the key naming the
  unit; a copy whose pixels are not read gets `pixel_error`, `Refusal`'s sentence or `NotFinite`, on its own row, and keeps
  its header facts and identity. Off, the answer is byte-identical to the header form's.
- **The copy bound** (R10). Pixel work is refused, before any copy is read, when the window (after `limit`/`offset`)
  holds more than `TextureAsk.PixelCopies` = 60 copies, the ones the form would read (`TextureCopyReader.Chosen`): the
  winner's, the named provider's or under `*all` every provider's; a `to_file=` call counts the whole selection and is told
  to drop `to_file=` to page. A path with no such copy (nothing provides it, the named provider does not ship it, or the
  resolver will not take it: `..`, drive-rooted) counts none and is its own error row. The figure comes from decode
  cost alone: the measured budget test below decodes a window of 60 of the dev instance's largest copies. Header reads
  keep no bound.
- **Cost.** One copy is read at a time; no copy's bytes outlive its read and nothing is held between calls. Over the
  whole order (`under=["textures/**"]`, `*all`, `vram:true`, `to_file=`) on the dev instance, 2026-12-03: 62,116 paths,
  79,356 copies (44,889 archived), no error row, in 236 s with a peak working set of 2.07 GiB
  (`DevInstanceTextureFormBudgetTests` prints these).
- **Not here yet.** Slot use and reached-by, a mark on a use whose answer would change under the wider
  `X*.bsa` archive rule, and images. A texture reach engine
  (which shapes and slots reach each texture) was built and then removed, unwired, on Aaron's scope ruling (2026-12-04).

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
- `TexturePixelTests` — stats exact on each uncompressed format's texel, four texels with graded alpha, BC1's one-bit
  alpha, a float format, a cube's six slices and a BC mip under 4 texels; the refusal of a float NaN and of either infinity.
- `TexturePixelFormTests` — every copy's facts (archived too) with identity unchanged, the float key, each per-copy
  `pixel_error` beside a copy that reads, a refused copy's header facts and identity, every other key unchanged under
  `pixels`, an invalid path's error row under `*all`, the answer and its notes unchanged without `pixels`, the bound
  under `*winner`, under a named provider by the copies it ships, with no count for a path with no copy, under `*all`
  by provider count and on `to_file=` (each sentence, `*all` too), no bound on header reads, every pixel key from
  `TextureFields` with its units note, and the described bound.
- `DevInstanceTexturePixelBudgetTests` (local) — a header read of every copy ranks them by decoded texels; the paths
  of the largest (BC7 first among equals), each taken whole, fill a 60-copy window, archived and loose; one `pixels:true`
  call over it: peak working set under 16 GB and time under 10 minutes, both printed.
- `DevInstanceTextureDecodeTests` (local, `HOUSECARL_DEV_INSTANCE` and `HOUSECARL_TEXCONV` = texconv.exe with
  texdiag.exe beside it) — R26: one file per (format, header kind, cube) the G1 census lists on the dev instance's
  enabled mods and vanilla archives (29 files), every slice and mip against texconv's decode, the header facts against
  `texdiag info`, and `DecodeVerified` equal to the formats that pass.
- `TextureFormTests` — each refusal sentence, the default answer unchanged, the header facts, VRAM only when asked,
  the caveats, the copy poles, identity across loose and archived copies, the generated tag (none in overwrite or Data), `non_dds_paths`, paging by path,
  every key and `row_schema` entry from `TextureFields`, and the generated-output sentence; an archived copy that will
  not read (its error, `identical_to` null, its twin's `[]`), `provider_mod` of a loose and a Data copy, the result
  file's shared and per-column notes, the to_file= head, a `max_chars` cut rendering whole paths, and the
  description naming every key, and a result file re-entering each path once. `ModsFolderUnreadableTests` — a copy pole that may sit in an unopened folder.
- `DevInstanceTextureFormBudgetTests` (local) — the whole-order call above: fewer than 1 in 100 copies an error row,
  archived copies read, peak working set (sampled and the process's own) under 16 GB and time under 10 minutes, all
  printed.

## Where
`src/housecarl-core/TextureHeader.cs`, `src/housecarl-core/TextureDecode.cs`, `src/housecarl-core/TexturePixels.cs`; the unsupported-format list in
`src/housecarl-core/texture-slots.json`, printed into the texture-reference skill; the form in
`src/housecarl-mcp/TextureForm.cs` (copies and identity), `TextureFields.cs` (the table) and `TextureJson.cs` (head, rows, result file), entered from `AssetTools.AssetStatus` and
`AssetLayers.AssetStatus`; the generator list in `src/housecarl-core/GeneratedOutput.cs`.

## Related
- `nif.md` — the slot table the format list shares a file with.
- `assets.md` — `AssetResolver.ReadSource`, the bytes of any copy, and the copy poles.
