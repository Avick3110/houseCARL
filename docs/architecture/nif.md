---
updated: 2026-12-02
covers: [src/housecarl-core/NifService.cs, src/housecarl-core/NifLinks.cs, src/housecarl-mcp/NifTools.cs, src/housecarl-mcp/NifBatch.cs, src/housecarl-mcp/MeshSelection.cs]
---
# The NIF layer: reading mesh values, and the two write gates

## What it is

`NifService` is pure format logic: raw mesh bytes in, the model behind `nif_inspect` out — header and version, block
census, shapes, node tree, header string table. It knows nothing of MO2, the VFS or which mod won; the service layer
resolves the winning bytes and hands them here. Geometry, vertices and `.dds` pixels are out of scope: this reads and
writes DATA VALUES.

## Contracts

Reads ride NiflySharp, source-generated from `nif.xml`, as houseCARL's own build of a fork: NuGet `Nifly`
1.1.0-housecarl.5, vendored in `packages/local` and added by the root `nuget.config`. The fork is upstream 1.1.0's
commit plus two changes. The first: every count, string length and unknown-block size is checked against the bytes left before
anything is allocated for it (inside a block, against what the block's stored size has left), and a block that reads
past its stored size stops the load. Both throw
`InvalidDataException` naming the block (or header field) and the number, where 1.1.0 could allocate gigabytes for one corrupted count
(#926). When a block and its stored size disagree, the exception carries `NifLoadErrors.BlockSizeMismatchKey`, and
`NifService` words that case apart from a count that does not fit the file by that key, never by the message text.
The key does not say whether the count or the stored size is wrong, so that wording leads with the count, the usual cause.
The second is upstream's own footer change (#1553): the library reads the footer's root list after the blocks
(`NiHeader.RootBlockIds`) and writes it back as read, where 1.1.0 read none and wrote one root, block 0. It still
writes block 0 for a list it read empty or whose count it could not use (below 0 or over 1,048,576); a list the file
ends inside is kept as far as it was read.
How the package is built and checked is under *The vendored NiflySharp fork* below. One library quirk binds every read: the
alpha / shader / skin refs are read DIRECTLY off `INiShape`, never via `NifFile.GetPropertyOfType<T>`, which NREs on
SE-style shapes whose legacy `Properties` list is null.

A parse failure is a named, recoverable outcome (`NifInspectOutcome.Error`), never a throw and never a half-built
model. The fork's `InvalidDataException` renders as "the mesh is malformed and was not read", carrying the block or
field and the number from its message. A file that loaded but threw while its structure was read is a real defect
and fails loud with the type and message. Unknown blocks are preserved byte-for-byte and reported by their REAL on-disk type from the header's
block-type table — `GetType().Name` would flatten every one of them to `NiUnknown`.

### Selecting the meshes

`nif_inspect` takes `asset_status`'s selection (`FileSelection.Select`, through `AssetLayers.SelectMeshes`):
`paths=`, `under=`, `provider=`, `formids=` and `@file`. The rows come in this order: `paths=` as given, then each
`formids=` NPC's head mesh, then the `under=` or whole-provider matches, sorted. A match that is not a `.nif` is left out
and counted in a note. An explicit path is never filtered. `formids=` names both halves of each FaceGen pair. Only the
head mesh is read, and a note counts the tints. A malformed FormID is one error row, as on `asset_status`. A
`source_provider=` mod folder's own plugins are read after the active order for the face door, as before. Past the
path bound, the call is refused in this tool's words, and nothing is read.

A `paths=` entry that is a full path (`Path.IsPathFullyQualified`) is a file on disk, read as that file, as
`decompile_script` reads one. Its row has no winner and no providers, and says "read from: the file on disk". One inside
the mods tree is read the same way, and its row names the Data path and mod folder (`paths=[…] source_provider=…`) that
read the same copy through the load order: a note in the text block, `disk_note` on a json or `to_file=` row. Before #1081 such a path was refused with that address. Every other entry is
a Data path. Each Data path is read from its winner, or from the copy `source_provider=` names. The "winner above was
read" note prints only when the copy read is the winner (`NifInspectData.ReadIsWinner`, the comparison `nif_set` makes
for its own note), not for a named loser or an off-order copy. An off-order copy's `[!]` line, on both tools, is
`WriteSentences.SourceOffOrder`: where the bytes came from. `place` alone adds what that means for the copy it placed
(`PlaceSourceOffOrder`). `provider=` picks which
meshes; it does not pick whose copy is read. Beside any `paths=` entry (a Data path or a file on disk) or `formids=`,
with no `under=`, it selects nothing. `decompile_script` (no `formids=`), with no `under=`, selects nothing beside a Data
path, but beside only files on disk walks everything the provider ships. With `under=`, `provider=` narrows the `under=`
walk in both tools. A note counts the meshes the `provider=` walk matched that
another provider wins, and names `source_provider=` as the knob. A call that reads only files on disk, without `sections=paths`, needs no MO2
instance, and its inline answer captures no view; a spill or `to_file=` stamps the epoch (`AssetTools.TryStamp`),
which captures one on a configured instance. With `sections=paths`, a file on disk's links resolve against the load order.

Transport is SPEC §2.1's. `limit=` and `offset=` choose which meshes this call reads. `counts_only=` reads the whole
selection and returns the census: read and not read (absent among them), loose, BSA and file on disk, SE stream or not,
and unknown blocks. `format=json` gives one row per mesh: the summary as fields, and the requested sections as the text
the text answer prints. `to_file=` writes every mesh, one parsed mesh held at a time, and renders the manifest. The text
answer is the per-mesh blocks, unchanged, then the notes, then the `[accounting]` line. A mesh is the batch's unit and
is laid whole or not at all: `BatchRender` hands its item renderer no room, so no section, shape, link or summary list
is cut inside a mesh, `rendered` counts only meshes on the page whole, and the next page starts at the first mesh not
shown. In the text answer, a mesh that would not fit the budget even right after the header shows none of its text:
the answer is the header, any alarms, the meshes before it, the oversize notice naming the `max_chars` that shows it in
one call (#1475), then the notes, the spill and the `[accounting]` line. A mesh that would fit right after the header
but not where it falls (after the alarms or the meshes before it) gets the plain cut notice, with no number. When the
capped render differs from the uncapped one (a mesh not shown, or an alarm list clamped to the budget), the window is
written whole to the results directory, and the answer names the file (§2.1.1). The json lane returns the uncut
document when it fits `max_chars`, or when the window holds no mesh. Otherwise a row is cut, so the window is spilled
once, and the leading rows that fit beside the document as written with none (its notes, the accounting at its widest
counts, every advice member and the spill state) are listed in one pass (`TransportAccounting.FitLeading`), each row
costing its own json and the indented writer's framing. It names no `max_chars`: a mesh that does not fit leaves the
rows before it, `next_offset` at it, and the spill. When no mesh fitted, `skip_offset` (the offset past it, the text lane's skip)
replaces `next_limit`/`next_offset`, which would repeat the call's own offset (#1533). One view is captured per call, so each archive's table is read once.

`sections=shapes` carries each skinned shape's bone COUNT (`bones: 46`); the names are under `sections=bones` (and
`all`). The names were about half of a skinned mesh's shapes text, and readers asked for them only as `bones`. It also
prints a `shared:` line under a shape whose alpha, shader, texture-set or skin-instance block other shapes link, and
`sections=alpha` and `sections=shader` end that shape's line with `(shared with ...)`; the rule is under the write gates.

`nif_set` takes its mesh as `paths=`, a one-entry list. A second entry is refused in one sentence, and the retired
`mesh_path=` is refused naming `paths=`. Its `target=` is unchanged (SPEC §5.2), and it does not take a selection
(concern 10).

### Coverage comes from the library, never a hand list

The coverage cornerstone applies inside the format layer, and three pieces implement it:

- **`ReallyReads`** — whether a concrete shader block genuinely implements an `INiShader` value accessor, or merely
  inherits the interface's DEFAULT IMPLEMENTATION, which returns a CONSTANT whatever the mesh holds. Derived from the
  interface map, so a library bump is self-correcting: the day upstream implements a value houseCARL reports it, and the
  day upstream stubs one that value goes quiet instead of turning into a wrong number. On NiflySharp 1.1.0
  `BSLightingShaderProperty` implements all six and `BSEffectShaderProperty` stubs all six.
- **`ReallyWrites`** — the write side needs its own check, because `INiShader` declares all six values GET-ONLY: there
  is no `set_` accessor on the interface map to detect, so the setters are reflected off the CONCRETE block class.
  Getter-real and setter-present are independent facts that merely happen to agree today. Component arity is read off
  the property's own type (Single → 1, an R/G/B-bearing struct → 3), so a future widening cannot silently change the
  arity houseCARL enforces. Without this gate a write through the interface is a silent no-op: value discarded,
  success returned, mesh unchanged.
- **`DecodeFlagWord`** — flag-bit names come from `Enum.GetValues` over nifly's own enum, so coverage is the library's.
  The peel is the records one (`ReadEngine.PeelFlagBits`): members largest-first, so a combo member wins over its
  constituent bits. `Names` holds only enum members, in bit order, each with its mask in `NameMasks`; whatever no member
  covers is kept as the `UnknownBits` mask, and `Tokens()` renders it one `bitN` token per bit, merged with the members
  in bit order. Only that token matches `housecarl_records` (`ReadEngine.UnnamedBitToken`); the two join their lists
  differently. An unnamed bit is something the mesh really carries. The nifly version houseCARL ships names every Skyrim
  shader flag bit, so real meshes read as before.

### The Skyrim-layout gate

Two layers of nifly dispatch on which game's stream a block was read as, and both produce a CONFIDENT DEFAULT rather
than a blank when read wrong:

- a value accessor may be layout-dispatched, reading a field only some games' streams carry. Glossiness is the live
  case — served before FO4, Smoothness from FO4 on — so on an FO4 layout it returns its `nif.xml` constructor default
  (80) whatever the mesh holds. `ReallyReads` keys on block TYPE and structurally cannot see that.
- the `Has*` / `IsType*` helpers return `true` UNCONDITIONALLY for a layout where nifly does not model the concept.
  On an FO4-layout block with an all-zero flag word, `HasSoftlight`, `HasBacklight` and `Parallax` are all true. So
  slot naming does not call them: it reads the raw shader type and both SSPF flag words, on an SK layout only.

The shader TYPE is read wrong in two more ways, each also answering a confident `Default` rather than a blank, and each
is why one line of `ShaderTypeName` cannot be removed. WRONG BLOCK: a `BSEffectShaderProperty` serializes no shader
type at all, but the property sits on the shared base, so reading it there yields 0 — which is what the
`blockType == nameof(BSEffectShaderProperty)` guard exists for. WRONG FIELD: the type property is layout-dispatched,
not shared, so `ShaderType_SK_FO4` reads 0 on a block parsed as FO76/SF while `ShaderType_FO76_SF` is garbage on an SK
block — which is why the switch picks the field by the LAYOUT the block was parsed as, never by its type name. A layout
with no type field of its own reports null and the renderer says so plainly.

So houseCARL's claim is scoped to its own coverage: it interprets a SKYRIM shader. The lighting values and the slot
semantics are reported only on an SK-layout block, and `nif_inspect` reads non-SE meshes on purpose, so this is
reachable rather than theoretical. The DECLINE is stated, not just performed — an SK-layout slot always carries a label
(a name, `unsettled` or `not read`), so a bare `tex[2]:` means "this layout is not modelled at all", and the caveat line
says so rather than leaving the reader to infer it — and the reason names
scope rather than blaming the library, since several of those values would read fine elsewhere. Slot semantics cannot
be reflected out of the library at all (nifly models slots as a bare path list; the meanings are an engine convention),
so they come from the slot table below. The index is always printed beside the label, because the index is what
`nif_set`'s `texture_slot=` takes.

### Slot table

`src/housecarl-core/texture-slots.json`, embedded and read by `TextureSlotTable` (`TextureSlots.cs`), says per slot
what a Skyrim lighting shape reads there, from its shader type, both flag words and the True PBR bit (SLSF2 bit 23,
`Unused01` in NiflySharp, on the `Default` type). `NifService.SlotUse` asks it for each slot of an SK-layout shader
(off the layout it answers null and the slot prints bare, as above), and every surface prints the answer's label:
the slot's name where the shader reads it, `unsettled` where no source settles it, `not read` where the shader never
loads it. The rows follow the shader TYPE, because the engine's material class and its texture members do (CommonLib
`CreateMaterial`); a flag set without the type that uses it (Glow_Map, Parallax, an environment flag) is `unsettled`,
never named, since what the engine does when type and flag disagree is open. The pixel shader is another matter: the
engine sets its technique from the flags in turn, the type no input, `Facegen_Detail_Map` setting FaceGen (4) and a
later technique flag replacing it (Ghidra 0x1414adfb0). So types with no lighting material (Tree Anim, LOD objects,
Cloud), the landscape types, and a shape with flags `Facegen_Detail_Map` and `Rim_Lighting` on any type (the stock
shader package has no FaceGen pixel shader with rim light) are `unsettled` on slots 2 to 7, checked before the rows
(`unsettledShapes`). A FaceTint shape's slot 2 with neither Soft_Lighting nor Rim_Lighting is `not read`: its material
holds the facegen subsurface map there, but no stock shader without those flags samples it, neither the FaceGen
technique (with `Facegen_Detail_Map`) nor technique 0 (without), whose shaders sample it only with Soft or Rim (#1514). Slot 8 is `not read` on every type, checked first. Each rule carries its source, and a rule no verified
source backs is not in the table. Types and flags are NiflySharp's enum names, checked when the table loads: a name
it does not know fails the load, naming it.

The generator's `skill-text` mode prints the table into the `texture-reference` skill's marked regions
(`TextureSlotSkillText`); `TextureSlotSourceTests` holds the committed text equal to a fresh print. Pinned by
`NifShaderDecodeTests.ASlotPrintsTheSlotTablesMeaning` (one row per rule that changed a shipped label),
`AFaceTintSlotFollowsTheStockShaders` (the FaceTint slot 2 and FaceGen+Rim rows) and `ASlotKeepsTheNameItShippedWith`,
and on the dev instance by `DevInstanceSlotTests` (`HOUSECARL_DEV_INSTANCE`; `AVanillaChildHeadsSlot2IsNotRead` for a
child head's slot 2).

The `paths` section is the mesh's links as `NifLinks` reads them, the one reader `asset_status links=` and the walk
use (slots, effect-shader textures, the root's SMP and `BODYTRI` strings; [assets.md](assets.md), A mesh's links).
Each is resolved by the same resolve (`AssetLayers.ResolveLinks`), off the parse `Inspect` already made, and printed by the same line `links=` prints
(`AssetWire.AppendLink`): the kind, where in the mesh, the string as stored, then a `data path:` line with the load
order's winner, `ABSENT` (with the hidden copy's sentence when MO2 hides it), or `none — <why>` when the door
([assets.md](assets.md), From a link to a Data path) makes no Data path of it. So a FaceGen head's three forms
(`Actors\…`, `textures\…`, `data\textures\…`) name the winner a direct `asset_status` call on the mapped path names,
except on a FaceGen head's own FaceTint slot 6, whose string prints no winner (below).
Two differences from `links=`, both deliberate: `paths` lists every site, so a file at two slots (or an effect texture
and a slot) is two lines, because `texture_slot=` names a slot; `links=` and the walk keep each file once at its first
site (`NifLinks.FirstSites`). And `paths` adds the slot table's label. On both surfaces a slot the shader never loads
that names no file prints `not read — this shape's shader never loads the slot, and nothing provides it`, never
`ABSENT`, because a missing file there changes nothing in game; a file there still prints its winner. Where `links=` keeps a file once, the kept site carries the most-read use among its sites (`NifLinks.FirstSites`), so
an unread first site never hides a read one. A FaceGen head's FaceTint slot 6 is the one site whose string is not
the file it loads ([assets.md](assets.md), A head's slot 6): its `data path:` line says `not loaded` with no standing,
and a `face tint:` line names the keyed tint with its winner or `ABSENT`, or `no NPC in this order draws this head`.
A null, empty or
whitespace-only string is no link on either surface. The section first says whose copy the links came from (the
`read from:` copy, a `source_provider=` copy included) and that each standing is the load order's: each Data path
resolves against the load order, never against the named copy's own mod. None of `asset_status`'s per-path ABSENT hedges rides a link line,
so an unread archive or an unlisted root is named only in the header's notes. The `shapes` section keeps the raw slot
strings, and `nif_set` writes the string it is given (Pinned by: `NifOneReaderTests`, `AssetLinkDataPathTests`; a head's slot 6 by `FaceTintSlotSixTests`).

`NifService.Load` is the parse every mesh opens through: `Inspect`, `NifLinks.Read` and `nif_set`'s `Set`. `Inspect`
and `Set` also share one structure read (`ReadStructure`), so a mesh that will not open gets the same sentence from
both tools; `Set` adds " Nothing was written." after one full stop (Pinned by: `NifSetRefusalTests`). That is how
`Set` opens the mesh, not every parse in it: after the edit, the two gates parse again with their own `new NifFile()`,
each over bytes this call already opened or nifly itself saved. `NifSaveChanges.Measure` loads the original to save
it unedited, then loads the original and that save again to compare them, under its own refusal sentences; gate 1,
`CompareBlockContent`, takes that save as its baseline, and its block slicer, `SliceBlocks`, loads both buffers again
and returns no sentence, only no layout, which gate 1 refuses by name; `VerifyReadBack` reloads the written mesh and
reads its structure with its own `Build`, not `ReadStructure`, under its own sentences. `VerifyBlockContent`, which
makes its own baseline before gate 1, is for tests only.

An `INiShader` widening is narrowed back on read: emissive is a Color3 on disk and the interface widens it to Color4,
so the fourth component is a synthetic 0 that would render as a fully transparent emissive. RGB only, on read, on
write (any component past B is carried over from the current value, never invented) and on read-back (comparing a
synthetic A would fail every colour write).

### The two write gates

`NifService.Set` is bytes-in / VERIFIED-bytes-out. It refuses, with nothing written, when: the mesh will not parse; it
is not a Skyrim SE stream (user 12 / stream 100 — a normalized cross-game write is untested); a target is not found or
is ambiguous; or an op cannot apply. It also refuses when every op's target already reads as asked: before each op it
puts gate 2's own question (`ReadBackMatches`) to the unedited mesh, then applies the op as usual, so the op's own
refusals answer first. When every op was already there, it stops before the save with the header-string form's words
(`<op> on '<target>' already reads <value> — nothing to change. Nothing was written.`) and marks the outcome
`Unchanged`. One meaning of "reads as asked" serves before and after, so the same 1e-6 tolerance applies: a value given
back as `nif_inspect` prints it is already there. With two ops, one already there and one not, the call writes. Both
lanes come after `Set`, so the answer cuts no folder, overwrites no file, and neither asks for nor spends in-place
consent. `AssetLayers` adds the copy it compared against, and, when that copy is not the winner, `housecarl_place` as
the way to make it win. Nothing changed, so a shared block names no other shapes. Every successful write passes two
OFFSET-IMMUNE gates before its bytes are returned:

1. **block-content diff** (`CompareBlockContent`) — take the unedited save `NifSaveChanges.Measure` made and the
   edited save, both through nifly's writer with the same options, slice BOTH by their own block-size tables, and compare block CONTENT by index. Content, not byte
   position: a raw position diff false-aborts on a length-changing rename. The compare is STRING-BLIND: a string ref's
   bytes are its index into the header table, and nifly rebuilds that table on every save (one entry per distinct
   string, in first-reference order, unreferenced entries dropped), so a swap onto a string already in the table
   shifts every later index. Each side's exposed non-empty refs are set to one sentinel and saved again before the
   bytes are compared, and each block's ordered string VALUES are compared apart. Only the block(s) or header the op
   declares may differ, in bytes or in values; a stray block, geometry, string value or footer change aborts. A rename
   or swap declares the block(s) holding the refs it moved. The compared header carries the blinded table, so a
   legitimate change there is an expected block that changed SIZE, which mechanically updates the header's derived
   block-size table, plus whatever a rename or swap, which declares the header, still excuses. A ref nifly does not expose is neither blinded nor re-indexed: nifly's
   save rebuilds the table from exposed refs only, so that ref keeps its raw index on both sides and the gate sees no
   change in it, as on every `nif_set` save.
2. **semantic read-back** (`VerifyReadBack`) — reload the written bytes, re-inspect, and assert each op's target now
   reads as REQUESTED, the block census and unknown-block count are unchanged, and the SE stream is intact. This is
   what catches a write that did not take (a value that was already there is caught before the save, above), and for
   `set_shader_value` it re-reads the CONCRETE property rather than the interface,
   so a value accepted in memory and never serialized is caught even if the write gate ever mis-answers.

Cannot verify means will not write: a layout the diff cannot recover REFUSES rather than passing silently. Both gates
are `internal` so a probe can feed them a collateral change and a write that did not take directly.

Every `nif_set` save passes `SortBlocks = false` (`NifSaveChanges.Options`), the library's own option: its default
re-sorts the block list into its own tree order and puts each node's child nodes ahead of its shapes, and a record's
3D index names a child by that order (#1434: a sign's alternate texture moved to another shape). It also passes
`RemoveUnreferencedBlocks = false`: the default deletes every block no ref points to except the one root node the
library picks (block 0 if it is a node, else the first node), and a file's footer can name more roots than that, or a
different one (#1553: `sos_skeleton.nif`'s extra roots, the scene root at block 1 of `dlc2vvardenfellplume.nif`). No
`nif_set` op adds, drops or re-points a ref, so the removal only ever deleted what the file already held loose; the
mesh is written with every block it had (Aaron, Q1: keep). Block ids are still resolved after the save (#732 was the
re-sort renumbering them). An id that no longer resolves means the save replaced the block, so nothing can vouch for
the edit.

### What the save changes on its own

The gates see what the EDIT changed: both sides went through the same save. The save itself also changes some meshes
whatever the edit (#1434), in the library, with no option to stop it: it rewrites a skinned SE shape's partition to
the shape's vertex layout, so eye data or vertex colours are added or dropped (`FinalizeData`); it drops empty slots
from every ref list; it writes a root list it read empty, or whose count it could not use, as one root, block 0; and it writes nothing it did not
read, such as bytes past the root list. `NifSaveChanges.Measure` measures these once per write, on the UNEDITED original: saved with
the same options and reloaded, each block's bytes in the save are compared with that block's bytes in the file,
both sliced by their own header's block sizes from where the header ends, as the library reads it, string refs
blinded and string values compared apart, as gate 1 does. A ref's bytes are found where the library's per-block
writer (`Sync`) puts two different table indices differently. The file's own bytes, not the library's writer over
the loaded file, are the before side, so a value the writer recomputes (a manager-controlled
`NiBlendFloatInterpolator`'s array size, 0 on disk, written as 2) is named. Each block that
differs is one line on `NifSetReport.SaveChanges`: block id, type, its own name or the nearest named block whose
refs reach it (the library's `GetParentBlock` walk), and each stored value that differs, found by reflection over
the library's model (public fields and public properties with a setter, public or private, such as a shape's
`VertexDesc`; a get-only property is derived and not read, and a value that throws when read is left out; a ref list
as both index lists, any other list as its counts and how many items differ; a one-bit-per-name enum as the flags
added and dropped). Where no value the model shows differs, the line
gives the block's size before and after. Bytes the file holds past its blocks other than the root list are one line.
The header is not measured: the save rebuilds it every time (its string table with unused strings dropped, its
block-size table), and no line names that. When the list is not empty the answer prints it under "the save also
changed", and the write goes ahead: Aaron's ruling, write and name. An empty list prints no such line.

The footer is the exception. Both sides' root lists are the library's own read (`Header.RootBlockIds`), and the
blocks end where the header ends plus every block's stored size (`NifSaveChanges.LoadAt`, which `SliceBlocks` uses
too). The library writes the list back as read, so a cart whose root is a `BSFadeNode` at block 1, or a skeleton
whose footer names three roots, is written with that list. A save that would change the list is refused, with a NIF
editor that keeps the list as the way on (Aaron, Q2: refuse). Three lists are refused, nothing written, each quoting
what the file holds:
- one naming a block the mesh does not have: the library writes it back as read, but nothing can say what it roots;
- one the library could not read where the blocks end (a count below 0 or over 1,048,576, a file that ends before or
  inside the list, or a list other than the one the library read, as when it read a block short): the refusal names
  what the save writes in its place, block 0 for a count it could not use, else what the library read;
- an empty list, which the library writes as block 0: the refusal names that root as the one the save would add.

Bytes between the blocks and the list are read by the library as the list. When they read as an empty list the mesh is
refused as one, naming the bytes that follow, and as an unusable list it is refused as one; any other read is written
as the root list, and the bytes after it are named as not written. A value the library reads lossily
is lossy on both sides of the compare and stays unseen: the library's limit, as Mutagen's is for plugins.

Known limits of the compare (no dev mesh shows the first):
- An enum whose named values are each one bit is printed as flags added and dropped, so an ordinal one such as
  `CycleType` (loop 0, reverse 1, clamp 2) would read "+CYCLE_CLAMP -CYCLE_REVERSE" where "CYCLE_REVERSE ->
  CYCLE_CLAMP" is meant.
- A mesh that ends at its last block, with no root list, is refused, nothing written, with "this mesh ends before its
  footer's root list" and that any save would change it; the save would add a list naming block 0. Before #1434 such
  a mesh was written.
- A block the library reads short (fewer bytes than its header size; the library accepts that) leaves the library's
  read of the root list short of where the blocks end, so the list it read is not the file's: refused, quoting both.

The gates are true of BLOCKS, and an op is addressed by SHAPE. `set_alpha`, `set_partition`, `set_shader_value` and
`set_path` with a slot edit a block the named shape links, and other shapes can link the same block (a hair and its
hairline on one texture set, a basket's flowers on one alpha block). The edit changes them all, as NifSkope and
Outfit Studio do: the edit writes the one block and never splits it into a copy per shape.
`ShapesByBlock` is the one answer to who else reads a block: for each shape (`GetShapes()`, particle systems
included) it takes the blocks those four ops would edit through that shape (`EditableBlocks`: the alpha block, the
shader, the shader's texture set, a BSDismember skin instance), found by the same lookups the ops use, so a link of
another type or outside the block list is no block. Blocks no op edits (controllers, interpolators, geometry data,
skin data and partitions, extra data) are never listed, even when two shapes link them. `Set` looks up every block an op touched and carries
the other shapes in `NifOpResult.Shared`; the answer prints them under the op with the value they now read, and its
gates line says they changed with it. An unnamed sharer prints as (unnamed), and a name several sharers carry prints
once with its count. A header-string swap or a rename is addressed by the string, not a shape, so it names none.
`nif_inspect sections=shapes` prints each shape's shared blocks from the same function (`NifShape.Shared`), so the
sharing is visible before an edit.

Two NiflySharp rules bind every op: a bitfield sub-value or a struct in a list (alpha flags, a partition) must be
read-modified-written and RE-ASSIGNED, and a block must be mutated via its OWNING ref — a freshly-built one does not
persist on save.

### Refusals, and what a green verify proves

Ambiguity is a named refusal, never a first-match write. `set_path` carries two addressing forms in one op, and the
header-string form refuses two cases by redirect rather than swapping: a shape's or node's NAME goes to
`rename_shape` / `rename_node`, which refuse renaming onto any shape's or node's existing name; and an extra-data
block's Name is the KEY the engine looks the block up by, so swapping it would hide the block. A replacement already in
the table is a merge and writes: the old entry is dropped once nothing references it, and the string-blind gate sees
the renumbered indices as no change.

Out-of-convention shader values WARN and proceed rather than refuse. The 0–1 range is a convention, and real meshes
carry values outside it (negative and above-1 emissive components, alpha well above 1), so refusing would refuse edits
to meshes that exist. The warning names the NifSkope 0–255 colour picker, because that is the mistake it catches.

Every answer the service's `NifSet` returns, each refusal and the in-place consent prompt, carries the mesh path the
call named and the active profile; the path is stamped once, at `NifSet`'s exit. The argument refusals the tool raises
before it calls the service (an unconfigured instance, `patch=` beside `into=`, the retired `mesh_path=`, no path or more than one, a
missing op or target, an op whose arguments do not build) carry neither: they are plain error lines with no header. A refusal the service raises before the asset
build (no path, no op, `in_place=` beside `into=`) names the profile the service holds, deriving the roots first (no
build). The `in_place=` + `into=` refusal states each lane as the tool's description does and names which to drop;
with `patch=` also given, it names `patch=` beside `in_place` as what to drop to write into the folder, since `patch=`
cannot sit beside `into=`.

The in-place consent prompt is asked after `Set` has built and verified the edit, so it carries that report:
`NifSetResult.NeedsAck` holds it, and `NifSetWire.Render` writes it with the same code as the written answer (the
edited copy and providers, each op's before and after with the shapes sharing its block, the verification, what the save
also changes), skips the lane outcome, then writes the notes and the handshake. In the prompt the report opens with a
line saying nothing is written yet, and its lead, shared-block and save lines say what the acknowledged call would
write, not what was written. The prompt names what the write would land, by construction. When it is asked is
unchanged: the first landed in-place write per resolved path. Known limits: the acknowledged call reads the mesh again
and writes what it measures then, so a file changed between the two calls is written as the second read finds it,
named in the answer; and a fresh file at a path acknowledged earlier (a mod reinstall) is not asked about again, its
save changes named only after the overwrite.

The in-place lane overwrites the chosen loose copy in the active order: the winner, or an in-order copy
`source_provider=` names, shadowed or not. Its two refusals state that copy's own facts, the ones the success answer
prints. An off-order copy (an unticked mod, an archive no plugin binds, an enabled mod's folder that did not list) is
refused as not in the active order as the build read it, with the same provenance reason a read gives; a copy in an archive is refused as not loose, and the refusal says the path
resolves to that archive only when it is the winner (#1549).

A green verify proves the DATA VALUE landed and that the edit changed nothing else — not that the face or the armour
RENDERS right, and not that only the edited value changed in the file: what the save changes on its own is written, and
listed in the written answer and, in place, in the consent prompt before anything is written (the report described
above). The geometry, the pixels and the final render stay unseen, so a rewritten path or a renamed shape still needs
the in-game check.

### The vendored NiflySharp fork

The fork is https://github.com/Avick3110/NiflySharp. The package in `packages/local` is built from commit
`9925867b30d8fe7cebc003826696aabb561911ec` (branch `fix/footer-roots`): upstream `ousnius/NiflySharp` at `7b55e88a`
(the commit Nifly 1.1.0 was built from), plus five commits:
- the first adds the bounds and the block-end check;
- the second caches each element type's smallest size without a lock;
- the third bounds a count inside a block by what the block's stored size has left, and marks a block-size
  disagreement with a data key;
- the fourth takes the footer part of upstream `9553eff` (2026-07-28, in no release yet): the root list read after
  the blocks, written back in place of `1, 0`, dropped or shifted when a block is removed, remapped when blocks are
  re-ordered, and `NifConstants.BlockIndexLimit`. The rest of that commit (Morrowind files, ref and bool handling, a
  larger array limit) is not taken;
- the fifth is upstream's regenerated `LoadAndSave_LooseBlocks_SE.nif` expectation for it.

The assembly is still `NiflySharp 1.1.0.0`. Its public API is 1.1.0's plus `NifLoadErrors`, `NiHeader.RootBlockIds`,
`SetRootBlockIds`, `ReadFooter`, `WriteFooter` and `NifConstants.BlockIndexLimit`. The
THIRD-PARTY-NOTICES entry names the same commit.

To rebuild it: clone the fork, check out that commit, and run `git submodule update --init` for `nifxml` (it should
be at `292bb940`). Then, with the .NET 10 SDK, run:

```
dotnet build NiflySharp/NiflySharp.csproj -c Release -p:Version=1.1.0-housecarl.5 -p:ContinuousIntegrationBuild=true -p:RepositoryUrl=https://github.com/Avick3110/NiflySharp -p:PackageProjectUrl=https://github.com/Avick3110/NiflySharp
```

The project builds the package itself, into `NiflySharp/bin/Release/`. A bare `dotnet pack` fails with NU5026 on a
fresh clone, because it packs before the builds exist. `ContinuousIntegrationBuild` keeps the build folder's path out
of the DLLs, so two clones at different paths give the same DLLs byte for byte.

NuGet keeps each version it has restored in `~/.nuget/packages` and does not read the local source again for that
version. CI leaves `~/.nuget/packages/nifly` out of its package cache, so every CI run restores the fork from
`packages/local`.

Before a new build replaces the vendored one, check it the way each earlier version was checked:

- **Every real mesh, file by file.** Load and round-trip every loose `.nif` in the instance's mod folders, and every
  mesh in `Skyrim - Meshes0.bsa` and `Meshes1.bsa`, once with the old library and once with the new. Then compare
  the two runs file by file. The dev corpus's `spike-nif` scanner and `diff_ab.py` do this. Matching totals is not
  the check, because two runs can match in total and still disagree about which files they read. housecarl.4 against
  1.1.0: 22,047 archive meshes and 72,861 loose meshes, 0 files changed verdict.
- **Random corruption of the authored test mesh.** Change 4 random bytes (seeds 0 to 22,112), and change one byte at
  each of the 998 positions. Each input runs in a child process that is stopped at 10 s or 2 GB. On 1.1.0, 137 + 38
  inputs passed 2 GB. On housecarl.4, 0 did: each of those is a named error, and the worst input took 101 ms and
  26 MB. Of the 847 seeds that 1.1.0 reads, 829 read to the same result. The other 18 each carry a corrupted size
  that the fork now checks.
- **A corrupted count in the largest real mesh.** The largest loose mesh in the instance is a 40 MB FaceGen head
  (`00013386.nif`, 172 blocks). A copy of it was given a count of 10,000,000 in three places: the root node's
  children, the root node's extra data, and block 3's children. On 1.1.0, each ran past 2 GB in about 4 s. On
  housecarl.3 (bounded only by the bytes left in the file), each was refused after about 0.9 s and 450 MB. On
  housecarl.4, each was refused in 27 ms at a 66 MB peak, with the 40 MB file already in memory. Unchanged, the mesh
  reads the same on all three in about 0.6 s at 167 MB.

housecarl.5 against housecarl.4 (2026-12-05, #1553), on the dev instance (`D:/Modlists/ReSkyrimed`, 54,917 loose
meshes of every version and the 22,047 in its two archives), with a scratch probe in place of `spike-nif`, which
reads no archive:
- Every mesh: 0 files changed load verdict or block count. With the library's default save, 0 archive meshes and 1
  loose mesh wrote different bytes (`norextwallbg1way01water.nif`, whose extra roots something references, so they
  now survive the removal). With `nif_set`'s options (housecarl.4 with `SortBlocks = false`, housecarl.5 with
  `RemoveUnreferencedBlocks = false` too), 0 archive meshes and 121 loose meshes wrote different bytes: the 48 SE
  meshes #1553 holds (37 root lists, 11 loose-block meshes) and 73 non-SE meshes `nif_set` refuses.
- Random corruption, on a 903-byte real mesh (`shackwall02_lod_0.nif`) for want of the earlier harness and mesh:
  seeds 0 to 22,112 and each of the 903 positions XOR 0xFF, each chunk in a child process capped at a 2 GB heap.
  0 inputs ran away on either; 0 changed load verdict; the worst input took under 100 ms. With the default save, 12 seeds
  and 1 position (a root ref the corruption made negative) throw `ArgumentOutOfRangeException` where housecarl.4
  wrote `[0]`: upstream's re-sort remaps a root by indexing with it. `nif_set` never re-sorts, and with its options
  0 inputs throw on save.
- The footer count of the largest loose mesh (`alduin.nif`, 35 MB, 165 blocks) set to 0, -1, 2, 1,048,576,
  1,048,577 and both int limits: each loads and saves in under 0.8 s, the largest list at 217 MB against 213 MB
  unchanged. The block reads did not change, so the head's three corrupted counts were not re-run.

Earlier, 1.0.0 to 1.1.0 (2026-07-26, #287) was checked the same way: 12 more loose meshes read, and no file read
worse.

## Pinned by

- *Selecting the meshes*: `NifSelectionTests` — a provider's loose and archived meshes in one call with the
  won-elsewhere and not-a-mesh notes, `source_provider=` reading the shadowed copy, a file on disk beside the
  selection and alone with no instance, the window, the census, json, `to_file=` and its re-entry, the spill past the
  ceiling (text and json), one table read per archive, the retired names, and `nif_set`'s one-entry `paths=`;
  `NifSourceLaneNpcTests` — `formids=` reads the head and counts the tint, and a malformed FormID is one row;
  `RawModsPathRefusalTests.NifInspectReadsARawModsPathAsThatFileAndNamesItsLoadOrderAddress`;
  `NifInspectWinnerNoteTests` — the winner note only on the winner; `NifOffOrderLineTests` — the NIF tools' off-order
  line has no place clause (unticked folder, unbound archive), and place's line is unchanged, text and json.
- *Refusals*, the header and the lanes: `NifSetLaneRefusalTests` — `in_place=` beside `into=` states both lanes and
  writes nothing; each refusal and the consent prompt name the mesh and the profile; `NifInPlaceChosenCopyTests` —
  the in-place refusals name the chosen copy (unticked loose copy, an enabled mod's copy its folder did not list,
  unbound archive, named archive loser, archive winner unnamed and named by `*winner` or its own name), and the
  `source_provider=` text names what in_place refuses.
- *The consent prompt carries the report*: `NifSetConsentReportTests` — before any write, the prompt lists what the save
  also changes (the file byte-identical after), each op's before and after, the shapes sharing an edited block, a
  shader-value warning, and no save line when the save changes nothing; its report is the written answer's line for
  line; it ends with the handshake; the written answer is unchanged.
- *Contracts*, the parse-failure paragraph: `NifInspectDecodeTests` — empty bytes and non-NIF garbage each return a
  named error, never a throw or a half-model (`EmptyBytesReturnANamedError`, `NonNifGarbageReturnsANamedErrorNotAThrow`);
  `NifInspectMalformedTests` — through the built server under a 2 GB heap cap and a 30 s call timeout, meshes that ran
  1.1.0 out of memory come back from `nif_inspect` and `nif_set` as the malformed error. One case per library throw:
  a count past its block's stored size and a block that reads past it (both keyed, count wording), an unknown block and
  a header count larger than the file (damaged-file wording), and the write refusal ending "Nothing was written."
- *Coverage comes from the library, never a hand list*: `NifShaderDecodeTests` and `NifInspectRenderTests` pin both
  branches of `ReallyReads`, `NifSetShaderValueTests` pins all three `ReallyWrites` states including the
  unmarshalable one via a stand-in type, and the flag decode's gap and combo-peel behaviour is pinned rather than
  assumed (`NifShaderDecodeTests.AnUnnamedBitIsAResidualMaskAndAComboPeelsBeforeItsParts`).
- *The Skyrim-layout gate*: `NifShaderDecodeTests` and `NifInspectRenderTests` — the FO4-layout Glossiness default
  `ReallyReads` cannot see, and a texture slot the shader does not read gets no name, only `not read`
  (`NifShaderDecodeTests.AnUndeterminedSlotStaysUnnamed`, `NifInspectRenderTests.NamedSlotsRenderWithTheirNameAndAnUnreadSlotSaysSo`).
- *The two write gates*: both gates are fed a collateral change and a write that did not take directly, which
  `NifSetVerifyGateTests` does — gate 1 refuses the collateral change and gate 2 the write that did not take; `NifSetRefusalTests` pins
  the refusals — a target not found or ambiguous, an op that cannot apply, and a non-SE stream.
- *The two write gates*: `NifSetBlockOrderTests.SetPathWritesOnAMeshWhoseStoredBlockOrderIsNotTheSaveOrder` — the
  save keeps the file's block order, so the confirmed block is the texture set at its stored id;
  `AnEditKeepsTheFilesBlockAndChildOrder` — children keep the file's order;
  `TheFixtureMeshStoresItsTextureSetAtADifferentIdThanASaveGivesIt` in the same class — the library's default save
  really would move it.
- *What the save changes on its own*: `NifSetSaveChangesTests` — a partition whose eye data the save drops or adds is
  written and named (`EyeDataTheSaveDropsIsWrittenAndNamed`, `EyeDataTheSaveAddsIsWrittenAndNamed`), an empty child
  slot is named with the node and its count, bytes after the root list are named and bytes before it that read as an
  empty list are refused (`BytesAfterTheFooterAreNamed`, `BytesBeforeTheRootListReadAsAnEmptyListAreRefused`), a root
  list other than block 0, several roots, or more than 64, are written back as read
  (`ARootListOtherThanBlockZeroIsWrittenBack`, `SeveralRootsAreWrittenBack`, `ARootListOfAnyLengthIsWrittenBack`,
  `AnUneditedSaveWritesTheRootListBackByteForByte`), a root or a block nothing references is kept
  (`ARootNothingReferencesIsWrittenWithItsBlock`, `ASceneRootAfterItsChildNodeIsKept`, `ABlockNothingReferencesIsWritten`),
  an empty list, one the library cannot read and one naming no block are refused quoting it
  (`AnEmptyRootListIsRefusedAsARootChange`, `ARootListTheLibraryCannotReadIsRefusedNamingIt`,
  `AMeshEndingAtItsBlocksIsRefused`, `ABlockTheLibraryReadsShortIsRefusedAtTheRootList`,
  `ARootListNamingNoBlockIsRefusedWithThatList`), a mesh the save leaves alone
  names nothing, the answer, the description and the consent say so, and the field compare names each value that
  differs and stops at a fixed depth.
- *The two write gates*, string-blind: `NifSetVerifyGateTests.BlockContentGateRefusesACollateralStringValueChange` —
  a string value changed in an undeclared block is refused though its blinded bytes match.
- *Refusals, and what a green verify proves*, the merge: `NifSetHeaderStringTests` — a replacement already in the table
  writes (`AReplacementAlreadyInTheTableWrites`, `ASwapOntoAStringAlreadyInTheTableWritesAndVerifies`), every other
  block keeps its values and fields (`ASwapOntoAStringAlreadyInTheTableKeepsEveryOtherBlock`), the swap declares every
  block holding the moved ref (`ASwapReportsTheBlockHoldingTheMovedRef`, `ASwapDeclaresEveryBlockHoldingTheMovedRef`)
  and the report line lists it (`ASwapReportLineListsTheOwnerBlock`), and a path equal to a node's NAME writes
  (`ASwapOntoANodeNameWrites`); `NifSetRefusalTests.ARenameShapeOntoANodeNameRefuses` and
  `ARenameNodeOntoAShapeNameRefuses` — a rename refuses onto a name of the other kind.
- *The two write gates*, shared blocks: `NifSetSharedBlockTests` — each of the four block-linking ops on a shared block
  names every other shape (three or more, an unnamed one, two of one name, a particle system), an unshared block and
  a header-string swap or rename name none, a link of another type, past the last block or below -1 is not a sharer,
  a block no op edits and a skin's pointers back to nodes are never listed, a texture set under two shaders is, a value
  already equal writes nothing and names no sharer, the bytes match the same edit made directly, `nif_inspect`'s shapes section prints
  the shared blocks and says nothing on a mesh that shares none, and the description and consent text say so.
- *The two write gates*, a value already there: `NifSetAlreadyThereTests` — each of the eight ops and a scalar and a
  colour shader value to its own value says so and returns no bytes, a value given back as printed is already there,
  one of two alpha values differing or a path differing in case writes, two ops write unless both are already there,
  and an op's refusal and the header-string form's sentence are unchanged; `NifSetAlreadyThereLaneTests` — no folder
  is cut, an in-place file is left byte-identical with no prompt and no consent spent, an `into=` folder and an
  archive winner get no file, a losing copy is named with `housecarl_place`, and the tool text says so.
- *Refusals, and what a green verify proves*: `NifSetHeaderStringTests.AShapeNameIsSentToRenameShape` — a shape's NAME is
  refused and sent to `rename_shape`. No arm sends `set_path` onto a node's name, so that half is not pinned.

## Where

`src/housecarl-core/NifService.cs` is the format layer: `Inspect`, `Set`, `ReallyReads`, `ReallyWrites`,
`DecodeFlagWord`, `SlotUse` (from the slot table in `TextureSlots.cs`), and the two gates `CompareBlockContent` and `VerifyReadBack`. `src/housecarl-core/NifSaveChanges.cs` measures what
the save changes on its own.
`src/housecarl-mcp/NifTools.cs` is the tool front. Tools: `housecarl_nif_inspect`, `housecarl_nif_set`.
`src/housecarl-mcp/NifBatch.cs` is `nif_inspect`'s transport: the window, census, json rows, spill and `to_file=`.
`src/housecarl-mcp/MeshSelection.cs` is its selection (`SelectMeshes`) and its one-mesh read (`InspectMesh`).
The result records are in `src/housecarl-mcp/AssetResults.cs` ([`assets.md`](assets.md)).
The service code, which resolves the winning bytes and writes the result into the VFS, is in `src/housecarl-mcp/AssetLayers.cs` ([`assets.md`](assets.md)).
