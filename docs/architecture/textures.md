---
updated: 2026-12-03
covers: [src/housecarl-core/TextureHeader.cs, src/housecarl-core/TextureDecode.cs, src/housecarl-core/TexturePixels.cs, src/housecarl-mcp/TexturePixelPass.cs, src/housecarl-mcp/TextureImages.cs, src/housecarl-core/texture-slots.json, src/housecarl-core/TextureSlots.cs, src/housecarl-core/GeneratedOutput.cs, src/housecarl-mcp/TextureForm.cs, src/housecarl-mcp/TextureFields.cs, src/housecarl-mcp/TextureJson.cs, src/housecarl-core/TextureReach.cs, src/housecarl-core/TextureReachHarvest.cs, src/housecarl-core/TextureReachBodies.cs, src/housecarl-core/NifShapeTextures.cs, src/housecarl-mcp/TextureReachRun.cs]
---
# Textures

## What it is
`TextureHeader` reads what a DDS file's header states and the VRAM its whole mip chain takes, from bytes alone: the
first 148 bytes and the length of a loose file, or the whole entry a BSA read returns. It holds nothing
between calls and decodes no pixels; `TextureDecode` (below) does.

`asset_status project={form:"texture", vram}` answers with it: one JSON row per copy of each selected `.dds` path,
the copies chosen by `source_provider=`, and byte identity between a path's copies. The textures check family will
build on the same header.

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
  `identical_to` only under `*all`, `error` only on a row that failed. Shape facts of a file that is not a DDS are null.
  `size_bytes` is the file's length; an archived copy's is its unpacked length, the bytes the archive read returns.
- **Caveats** are tokens, not prose: `installed_not_resident` on every VRAM figure, `vram_inferred` beside it on a
  format with no DXGI equivalent, `effect_unsettled:<fact>` for each validity fact.
- **Identity** (`*all` only) is by bytes, size first: an archived copy is hashed (SHA-256) as it is read, because its
  whole entry is read for the header anyway; a loose copy is hashed only when another copy of the path has its length.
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
- **Cost.** One copy is read at a time; no copy's bytes outlive its read and nothing is held between calls. Over the
  whole order (`under=["textures/**"]`, `*all`, `vram:true`, `to_file=`) on the dev instance, 2026-12-03: 62,116 paths,
  79,356 copies (44,889 archived), no error row, in 236 s with a peak working set of 2.07 GiB
  (`DevInstanceTextureFormBudgetTests` prints these).
- **Slot use.** With `vram:true` or `pixels:true` the call builds reach (below) over the whole order and every row of a
  path carries how the order uses that path: `slot_use`, its uses grouped by slot (or effect site) and what the slot is
  on the shape (`use`, `read`), with the routes (`via`), how many uses, meshes and records, `records_assumed` and
  `runtime_head_uses`; `class`, the slot name it is read in most (`Normal` wherever it is read as one), else `Normal`
  from an `_n` or `_msn` name (`class_source` `reach` or `path_guess`). Each record carries its own mark: a record whose
  every route to an entry is an assumed rule counts in `records_assumed`, else in `records`, so an entry shared by a
  settled and an assumed record no longer marks both (reach's `TextureUse.Assumed`). Caveats add
  `reach_records_meshes_rules` and, where a use's answer changes under the wider archive binding, `bsa_binding_uncertain`.

## Pixels
`pixels:true` decodes each copy (`TexturePixels.Read`, through `TextureDecode`), one at a time: its bytes, its decode and
its top images live only while that copy is read; the path's images keep only their drawn panels until written.
- **Bound.** A call whose window (to_file=: the whole selection) holds more than 40 copies is refused before any is
  read (`TextureBounds.PixelCopies`; under `*all` each provider counts). Every pixel call builds reach, measured at about
  200 s cold over the dev instance's whole order (plan step 5b), and the worst copy measured 4.3 s (an 8K BC7, step 1),
  so 40 copies keep reach, pixels and images inside the 600 s bound; `DevInstanceTexturePixelTests` measures a full
  window.
- **Refused copies.** A copy `TextureDecode.Refusal` names is a row with `pixel_error`: not a DDS, a format off
  `DecodeVerified`, fewer bytes than its chain, a volume, a side over 16,384, more mips than the full chain, or a BC top
  level whose side is not a multiple of 4.
- **Facts.** `alpha_by_mip`: per mip over every slice, min, max and mean alpha and the share of texels at or above each
  alpha-test threshold of a shape that reads the path as its diffuse (slot 0 read, or an effect shader's source); a
  texel equal to the threshold passes (texture-reference skill, Pixel rules). `normal` (class Normal only): mean length
  of 2c-1, share with Z below 0, texels of alpha 0 and the share of those near black. `halves_corr_left_right` and
  `halves_corr_top_bottom`: luminance (PIL's L weights) correlation of the top mip's halves, null when a half is flat.
  A float format is clamped to 0-1 and read as bytes.
- **Findings.** `TexturePixels.Findings` raises the four kinds the slot table's `pixels.findings` lists, each with its
  source: `env_by_normal_alpha` (a slot-1 normal on a shape whose slot 5 reads an env mask, no slot-5 texture from the
  same set, top-mip alpha all 255), `flat_cutout_alpha` (an alpha-tested diffuse whose top-mip alpha is one value),
  `foliage_mip_coverage` (an alpha-tested diffuse keeping less than `coverageLoss` of its top coverage at a mip of 4 px
  or more a side), `normal_black_rgb` (a normal whose alpha-0 texels are at least `nearBlackShare` near black). The
  three numbers are the table's choice, not sourced; the kinds' mechanisms are. Alpha here is the texture's alone (the
  shader multiplies material and vertex alpha), so a row with coverage carries
  `effect_unsettled:material_and_vertex_alpha`. Env map scale is not read: a shape with scale 0 would still be raised.
- **Relation** (`*all`): every pair of copies that decoded, at the smallest copy's size (halved to 1,024 at most),
  luminance resampled by area: `identical` from `identical_to`, else `derived` (correlation 0.9 or more), `edited` (0.6
  up), `different_art` with no correlation, or `undetermined` when either image is flat.

## Images
`images` (an absolute folder; needs `pixels`) writes two PNGs per path through `AtomicFile.WriteAllBytes`, named
`<file name>__<first 8 hex of the SHA-1 of the lower-case Data path>__overview.png` and `__detail.png`, and every row of
the path lists both in `images` with `replaced`, `replaced_same_bytes` and `replaced_note`, as `place` spells a prior
file. Each copy that decodes is a colour panel and, where its format stores alpha, an alpha panel (grey); a copy whose
pixels were not read draws an empty panel saying why. Each panel's label is the row's label fields
(`TextureFields`, `Label`), spelled as its JSON, then which panel and how it is shown; the same text is the PNG's
`Comment` tEXt chunk.
- **Overview.** Every copy at one shown long side, the largest power of two whose grid (panels left to right, a new row
  past 1,568 px) fits 1,568 px square; a copy smaller than it stays native. The label says `shown at 1/k of WxH` when
  the scale divides exactly, else the shown size. `scale:"native"` draws full size.
- **Detail.** The same UV region of every copy at native texels of one mip: `crop` `{u, v, size, mip}` (default the
  centre, side 512 px of the largest copy, mip 0; a mip past a copy's chain is its last), the label naming the texel
  range.
- **Caps.** The raw bytes the call's panels draw (width × height × 4) are summed from the headers before any pixel is
  read and refused past 2,000,000,000 (`TextureBounds.ImageBytes`). The PNG count needs no cap of its own: two per path
  and at most 40 copies, so at most 80.

## Reach
`TextureReach` says which shapes and slots reach each texture, and the textures of each reached shape: built per call
from what the call read, nothing held between calls, always over the whole order. The texture form reads it under
`vram` or `pixels` (above). A use keeps the shape it sits on (`On`, with its alpha-test threshold) and the records whose
own route to it is assumed (`Assumed`); `Fills` says whether a shape has a texture in a slot from the same set.
- **What reaches.** Every winning record (`TextureReachHarvest.Of`: a generic walk, no per-type list) gives the meshes
  it names with their alternate textures, the textures it lists outright (`Record`), and, for a texture-set record,
  its fields by mesh slot (`TextureSet`; the field to signature map is read off Mutagen's own write of a texture set,
  then mapped through the slot table's TX00-TX07 order). A SkyPatcher target's replayed copy stands in for its winner.
  BOS is not read: a swap's target is itself a winning record, so it is in already.
- **Meshes.** Each named mesh's winning copy gives its shapes (`NifShapeTextures`): a lighting shader's texture-set
  slots (`Mesh`), an effect shader's source and greyscale textures by site, and each slot's use by the slot table from
  the shape's shader type and flags. An alternate texture matched to a shape by name (case ignored) puts its
  texture-set record's fields in that shape's slots for that record only (`AlternateTexture`); a missing set leaves the
  mesh's own. Records sharing a use are one row. A texture set put on a shape fills the slots by the TX00-TX07 map.
  A slot it leaves empty where the shape has a path is assumed, not proven: a head set keeps the shape's path there
  (as the CK bake does), a row of that set marked `EngineRuleUnsettled`; a skin set clears it (every plugin that
  applies skin sets clears the material first), and that set's rows on the shape are marked `EngineRuleUnsettled`.
  The rules below are the knowledge note `knowledge/engine/texture-sets-on-shapes.md` (authoria-domain-knowledge) and
  the research's rule table (`dev/lanes/texture-skin-face/research.md`); none rests on decompiled engine code.
- **Heads.** Each NPC's face roots come through the one face door (`NpcFace.Of`, Traits templates followed, as the
  facegen check reads them), one face per NPC and root. A root's FaceGen mesh, when something provides it, is the
  drawn bake, read as any mesh (`FaceGen`), reached by the NPC and so by every NPC templated on it; the face shape's
  slot 6 is its facetint. Any provided bake counts: its shape names are not checked against the NPC's head parts. A
  baked NPC's `HeadTexture` and its head parts' `TextureSet` do not reach the bake. A head the engine builds at runtime
  (a root whose FaceGen file nothing provides; every head when the INI the profile runs the game on, `GameIni.For`,
  sets `[General] bUseFaceGenPreprocessedHeads=0`) takes the root's `HeadTexture` on the Face Tint shapes of its Face
  head part's mesh (the NPC's own, else its race's default for its sex) (`HeadTexture`); a root with no `HeadTexture`
  or no Face head part mesh gives no row. A root the face door gives no pair (no race, race not read, a race without
  FaceGenHead, ACBS 0x100, Traits with no Template, a link that threw) is assumed runtime-built, which no source
  settles: its rows are marked `EngineRuleUnsettled`. A head part's `TextureSet` fills every shape of its own mesh not
  matched by an alternate (`HeadPartTextureSet`); settled on a one-shape mesh, the only kind vanilla has,
  `EngineRuleUnsettled` on a mesh of several. Both kinds of row are `RuntimeHead`: only a runtime-built head (the
  player's, a RaceMenu preset's, a missing bake's, one whose bake's shape names do not match its head parts) draws
  them. Which of a head's two sets wins (the NPC's over the face part's) is per NPC and not resolved: each row says
  what its own record gives.
- **Skin.** An armour addon's `SkinTexture` (male, female) fills the skin shapes of its world mesh for that sex:
  Skin Tint type with SLSF1 `FaceGen_RGB_Tint` (`SkinTexture`); other shapes keep their own paths, and an alternate
  texture matched to a skin shape fills it in place of any skin set. An addon a skin
  armor lists (an NPC's `WornArmor`, else its race's `Skin`) takes only its own set. A worn addon with no set for a sex
  takes each wearer's: a wearer is a race with a skin armor (every race's, and every NPC's own beside its race), the
  addon must serve the race (`Race` or `AdditionalRaces`), and the set is the first of the skin armor's addons sharing
  a biped slot and serving the race; the row's records are the worn addon and the skin armor. Where a wearer's skin
  gives no set, or no one wears the addon, the mesh's own paths stand. A worn addon's own set beating a wearer's
  different one is assumed, so its rows are `EngineRuleUnsettled` when a wearer's skin gives another set.
- **Not reached.** Meshes and textures the engine finds by convention (other than FaceGen) or that scripts, skeletons
  or another mesh load; a race's default face texture set (`HeadData` `DefaultFaceTexture`); an addon's first-person
  mesh's skin shapes, which keep their own paths; an addon's skin texture swap lists (`NAM2`, `NAM3`); a mesh nothing
  provides or that will not read is in `Meshes` with its error and gives no row. Wearers are read off each NPC's own
  `Race` and `WornArmor`, not through its template. An NPC with a RaceMenu preset, or whose bake's shape names do not
  match its head parts, has a runtime-built head, but reach does not tell them apart: it counts the bake.
- **Binding.** `bsa_binding_uncertain` is set on a use whose mesh or texture answer changes under the wider `X*.bsa`
  rule (`ArchiveDiscovery.WiderBound`): an archive only that rule loads holds the path, and nothing provides it now
  or its winner is an archive at that archive's rank or below.
- **Lighter reads, each held equal to its heavy twin on the dev instance.** A texture header off the copy's head and
  length (`AssetView.ReadHead`): a loose file is opened with a 4096-byte buffer (`AssetView.OpenSource`) and its first
  148 bytes taken; an archive entry is read as Mutagen's entry stream (`ArchiveReader.OpenEntry`), so a stored entry
  reads its head straight off the file, an SSE (v105) compressed entry decodes LZ4 frame blocks only until the head is
  in hand. An LE (v104) compressed entry is not held equal: neither read gives its bytes (assets.md, Known limits).
  A mesh off its header and its shape, shader and texture-set blocks (`NifShapeTextures.Light`), every other block skipped by its stored size (seeked over where the
  stream seeks, read past where it does not, as in a compressed archive entry), stopping after the last block it
  needs; a mesh not 20.2.0.7 user 12 stream 83 or 100, a shape kind it does not lay out, or bytes that do not lay out
  as stated are read whole through NiflySharp (`Heavy`). Records of the types whose getter can hold an asset link
  (`RecordTypes`), with the walk pruned to properties that can (`MayHoldAssets`; an `object` property is no modelled
  field and is skipped). Heavy and light both read winners only; they differ by the record types read and the pruning.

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
- `TextureFormTests` — each refusal sentence, the default answer unchanged, the header facts, VRAM only when asked,
  the caveats, the copy poles, identity across loose and archived copies, the generated tag (none in overwrite or Data), `non_dds_paths`, paging by path,
  every key and `row_schema` entry from `TextureFields`, and the generated-output sentence; an archived copy that will
  not read (its error, `identical_to` null, its twin's `[]`), `provider_mod` of a loose and a Data copy, the result
  file's shared and per-column notes, the to_file= head, a `max_chars` cut rendering whole paths, and the
  description naming every key, and a result file re-entering each path once. `ModsFolderUnreadableTests` — a copy pole that may sit in an unopened folder.
- `DevInstanceTextureFormBudgetTests` (local) — the whole-order call above: fewer than 1 in 100 copies an error row,
  archived copies read, peak working set (sampled and the process's own) under 16 GB and time under 10 minutes, all
  printed.
- `TextureReachTests` — the texture-set field order, an alternate texture on one shape for one record, an unread slot,
  a null-material type, effect sites, both directions, the binding mark; the light mesh read equal to the
  whole parse (SE and LE, seekable or not), the pruned walk to the whole walk, an archive head to the whole entry.
  `TextureReachBodiesTests.cs` (same class): a FaceGen mesh reached by its NPC and the NPCs templated on it, facetint
  in slot 6; a baked NPC's head texture set reaching nothing; a runtime head (absent file, a race that bakes none, a
  templated NPC, preprocessed heads off) taking its root's set on Face Tint shapes, the NPC's own face part or the race
  default; a row shared by a settled and an assumed NPC marking only the assumed one; a head part's set on several shapes unsettled, its empty field keeping the mesh's path; an addon's skin set
  on skin shapes only (type and flag), by sex; a worn addon taking each wearer's set (race and NPC skin, slot and race
  match); the mesh standing where no set comes; a worn addon's own set marked unsettled, the mark kept across records;
  a skin set's empty field clearing the slot, its rows marked.
- `TexturePixelTests` — each sub-parameter refusal, the copy bound (inline and to_file=), the byte cap before any read,
  two PNGs a path, alpha per mip and coverage, each pixel finding and its never-matters twin, a refused copy's
  `pixel_error`, halves, slot use, relation (identical, derived, edited, different art), a label equal to its row's
  text, the overview's fit and exact scale, a crop's same UV region at two resolutions, a rewritten image's prior, and
  every key from `TextureFields`. `TextureDecodeTests` holds the three carried refusals; `TextureReachTests` the light
  read's alpha test equal to the whole parse.
- `DevInstanceTexturePixelTests` (local) — 40 of Skyland AIO's biggest paths with pixels and images, peak and time
  printed and bounded; every texture of Chainmail Armor with its slot use.
- `DevInstanceTextureReachTests` (local) — every `Skyrim.ccc` plugin a layer ships, `_ResourcePack.esl` and the masters
  in the order with their archives active; each lighter read's whole-order answer equal to the heavy one's; a Nord's
  iron cuirass reaching the skin set only on skin shapes, Ulfric's face reaching his FaceGen paths and not his head
  texture set.

## Where
`src/housecarl-core/TextureHeader.cs`, `src/housecarl-core/TextureDecode.cs`; the unsupported-format list in
`src/housecarl-core/texture-slots.json`, printed into the texture-reference skill; the form in
`src/housecarl-mcp/TextureForm.cs` (copies and identity), `TextureFields.cs` (the table) and `TextureJson.cs` (head, rows, result file),
`TexturePixelPass.cs` (slot use, pixels, relation, the bounds) and `TextureImages.cs` (the PNGs), with
`src/housecarl-core/TexturePixels.cs` (facts, findings, relation) and the pixel rules in `texture-slots.json`, entered from `AssetTools.AssetStatus` and
`AssetLayers.AssetStatus`; the generator list in `src/housecarl-core/GeneratedOutput.cs`. Reach in
`src/housecarl-core/TextureReach.cs` (the index), `TextureReachHarvest.cs` (one record's reach),
`TextureReachBodies.cs` (faces, skin facts and wearers off NPCs, races, armour and head parts), `NifShapeTextures.cs`
(a mesh's shapes, heavy and light) and `src/housecarl-mcp/TextureReachRun.cs` (one call's reads over the instance).

## Related
- `nif.md` — the slot table the format list shares a file with.
- `assets.md` — `AssetResolver.ReadSource`, the bytes of any copy, and the copy poles.
