# Dark faces: what causes them, and what fixes each

A baked NPC face is two preprocessed per-NPC files — a head mesh (`.nif` under `facegeom`) and a face tint
(`.dds` under `facetint`) — and two independent systems decide who wins them. Plugin load order decides which
mod's `NPC_` record wins. The MO2 virtual file system decides which mod's file wins. A dark, grey or black face
is almost always the **desync** between those two: the file that wins was baked from a different appearance than
the record that wins, or nothing wins the keyed path at all and the engine regenerates the head from the record
and drops the tint. That is why xEdit shows no conflict while the face is dark.

`housecarl_check findings=["facegen"]` reports that desync one row per NPC. This page is the reference behind it:
what each class actually means, what fixes it, and the cases the check deliberately does not claim.

## The path is a pure function of the FormID

```
meshes\actors\character\facegendata\facegeom\<defining master>\00<6-hex local id>.nif
textures\actors\character\facegendata\facetint\<defining master>\00<6-hex local id>.dds
```

The folder is the **defining master** — the plugin after the colon in `XXXXXX:Plugin.esp` — never the conflict
winner. For a vanilla NPC an overhaul re-dresses, that is `Skyrim.esm\`, not the overhaul's folder. There is no
cross-folder fallback: the engine reads that one path and regenerates if nothing wins there. The leading index
byte is masked to `00` because the file already lives in the defining plugin's own named folder.

## One answer per NPC

Which pair an NPC's face is drawn from is one answer, and every tool reads the same one: `housecarl_asset_status`
`formids=` and `walk=true` and `housecarl_nif_inspect formids=` name it, `housecarl_place formid=` places it (and
refuses an NPC with several roots, a leveled template's or a random visual style's), and this check judges an NPC's
own pair and leaves the rest out, naming no pair, except that the NPC a SkyPatcher line draws a face from is judged
at its own key, whatever the call's `plugins=`, `exclude=` or record scope. The pair is
Mutagen's resolved FaceGen link (the path above, spelled `Meshes\`/`Textures\`), asked on the NPC its face is drawn
from. houseCARL adds three
things Mutagen does not do:

- **The Traits template walk.** An NPC whose `Template` is set with the `Traits` flag draws its face from the first
  NPC down that chain without the flag, so the answer is that root's pair, with the line "the face of template root
  X". A leveled-list template gives each member's pair, marked "one of N".
- **The SkyPatcher face lines.** The game draws the face from the end of the NPC's face root chain, and the Traits
  template is one writer of that root; SkyPatcher's `copyVisualStyle` is another, written after the template, at
  data load and again after a save loads. An NPC a `copyVisualStyle` line applies to (the last such line in apply
  order) draws its face from the line's donor: the donor's pair at the donor's key, judged against the donor's head
  parts. The walk goes on from the donor, through its own template or its own line, and the answer is the pair
  where it ends, with the line "the face of X, through SkyPatcher line <file>:<line> (copyVisualStyle=…)": X is
  that end, and the line is the first on the way, so its donor is X only when the walk stops there. A
  `setRandomVisualStyle` or `addRandomVisualStyle` line picks one NPC of its form list per save, so each NPC in the
  list is a root, "one of N". A line that does not hop is read as absent, with a note saying why, so the NPC answers
  its own pair, or its template root's when it has a Traits template: its donor names no NPC in the order
  (SkyPatcher applies nothing), an unresolved face line comes after the last one that applies (whether it applies
  to this NPC has no static evaluation), the donor's face leads back to this NPC (SkyPatcher 8 skips such a line;
  before 8 the game's face walk would not end), or the SkyPatcher replay of the NPC failed. A line in an INI the
  game does not read (shadowed, its filename gate unmet, or its folder switched off) is not read here either. xEdit
  and the Creation Kit show none of this.
- **A reason when Mutagen names no pair**, the first input of its gate the record leaves unmet, stated once:
  - the race is not set, not read, or not a race;
  - the race has no `FaceGenHead` flag (a horse, a dragon, a draugr shell): no FaceGen, as the CK bakes none;
  - the `Traits` flag is set with no `Template`: Mutagen names no face;
  - `ACBS` flag `0x100` (xEdit's 'Use Template?'): Mutagen names no face for it, though the CK bakes some of
    these NPCs (vanilla ships `Skyrim.esm\000F9644.nif` for `AudioTemplateHorse`).

  A FormID no plugin in the order defines, or one that is not an NPC, is a reason too. Each tool shows a reason
  where it would show the pair: an `asset_status` or `nif_inspect` `formids=` row, a walk note, a `place` refusal, a counted exclusion
  here.

The file layer therefore answers for a whole order in one call: `housecarl_asset_status` with `formids=` a list
of NPCs reads each NPC, then resolves both halves of its pair together, one row per path, each naming the other
half's winner beside its own. The whole-order sweep is two calls — `housecarl_records types=["NPC_"]
to_file=<file>` for the identity set, then `housecarl_asset_status formids=["@<file>"] to_file=<file2>` — and the
artifact's `winner_mod`, `pair_winner_mod`, `winner_kind`, `pair_differs` and `face_note` columns are the pairing
map. A templated NPC's rows are its root's pair, so a root shared by many NPCs appears once per NPC; an NPC with no
pair is a row per reason in `error` (a leveled template's pairless member or broken chain entry is one, beside the
other members' pair rows). Use it when you want the file-layer provenance over the order;
`housecarl_check findings=["facegen"]` is what adds the record winner and the classes below. `formids=` does not
know the two kinds `check` puts in `never_baked` rather than `bake_absent` (the Player and CharGen presets; below),
and it lists a templated NPC the check leaves out. A row count off the artifact is therefore not a finding count,
and the artifact's `pair_exists=false` total will not match `check`'s `bake_absent`.

`pair_differs` is decided on the winners' owning **mods** (`winner_mod` / `pair_winner_mod`), not on their
provider names (`winner` / `pair_winner`, which for a BSA is the archive's own filename). Vanilla ships every
head in `Skyrim - Meshes0.bsa` and every tint in `Skyrim - Textures0.bsa` — two archives, one product — so
comparing names calls most of the order split; on the measured order that is 2,719 NPCs against 375.

And `pair_differs` is provenance, not a class: it is true for a cross-product `split_bake` and for a
`family_split` alike — on that same order the 375 include 220 NPCs whose head is Additional Dremora Faces and
whose tint is its own texture pack, which is the benign one. Separating them is `housecarl_check
findings=["facegen"]`'s job, using the table below.

## The check's classes, and the fix for each

| Class | What it means | Fix |
|---|---|---|
| `tint_absent` | The mesh wins; the `.dds` has no provider anywhere. | Place the pair from the mesh's source. If the tint exists nowhere, re-bake (Ctrl+F4). |
| `mesh_absent` | The tint wins; the `.nif` has no provider. | Place the pair from the tint's source. |
| `bake_absent` | The NPC needs a bake and has neither half anywhere. | Nothing to place — re-bake in the Creation Kit. |
| `split_bake` | Both halves win, from different products: the head from one mod, the tint from another. | Re-place both halves from one source. |
| `stale_bake` | A clean same-source pair whose winning record disagrees with the facegen owner's plugin on the face fields. | Forward the appearance from the facegen owner, or re-bake. |
| `family_split` | Both halves win, from two mods of one product or a repack of its own archive. Benign by default; a few carry real risk. | Usually nothing. Verify only if that NPC renders wrong. |
| `foreign_index` | A same-local-id file in the same folder carrying a different load-order index byte — a bake keyed to somebody else's order. | Rename it to the canonical `00`-prefixed name, or re-bake. |
| `inert` | The key resolves to a placed reference, to no record at all, to a plugin not in the order, or the filename is malformed. | Nothing. No actor reads that path. |
| `never_baked` | Neither half anywhere, for the Player or a CharGen preset, which the Creation Kit never bakes. Counted, listed only under its own token. | Usually nothing. If it is placed and renders dark, bake it (Ctrl+F4). |

The check leaves out, and counts by reason in its header, every NPC whose one answer is not its own pair: a
Traits-templated NPC, whose face is its template root's bake (`housecarl_asset_status formids=` names that pair),
an NPC a SkyPatcher line draws from another NPC ("drawn from another NPC by a SkyPatcher line",
`npcs_excluded_skypatcher_face`), whose face root the check judges once at its own key instead, in or out of the
scope, and each NPC with a reason above — a race without `FaceGenHead`, the `Traits` flag with no `Template`, and `ACBS`
flag `0x100`, each its own count, and one count (`npcs_excluded_race_unresolved`) for the rest: no race, a race not
read, or no pair for another reason. None is ever a finding.

The Creation Kit does not bake four kinds of NPC (measured on the vanilla masters, 2026-09-26): a Traits-templated
NPC (2 of 2,464 baked), one on a race without `FaceGenHead` (1 of 1,940), a CharGen face preset (the
`IsCharGenFacePreset` flag in `ACBS`; 0 of 201), and the Player (`000007:Skyrim.esm`). The first two are among the exclusions above. A preset or the Player with
neither half on disk is `never_baked`, not `bake_absent`: counted in the header, listed only when named, like
`family_split`, and carried in every `to_file=` artifact. A preset duplicated into a placed follower and never baked
lands there too, so list the class when auditing followers. An NPC with no head parts (`PNAM`) is not on that list:
the CK bakes it from the race's default head (146 of the 178 untemplated vanilla ones on a race that bakes, with no
face data either, are baked), and a placed one without a bake shows dark. It reports `bake_absent`. When it also has no `FaceMorph`, `FaceParts` or
`TintLayers`, the row says so and asks whether it is placed, because the unbaked vanilla ones are voice and dummy
actors (`InvisibleNPC`, the `VoiceType*` speakers). Any NPC of these kinds with a half on disk classifies like every
other NPC.

## What the sweep covers, and what it will not claim

**The population is a union.** Every `NPC_` in scope that needs a bake, plus every facegen file on disk whose key
resolves to nothing. Enumerating from the records alone misses an orphaned folder; enumerating from the files alone
misses an NPC that has no facegen at all. Neither half is the answer on its own.

**The file half is reported only on an unscoped sweep.** Under `plugins=`, `exclude=` or a record scope
(`formids=`, `editorid_contains=`), a file for an NPC outside the narrowing is not inert — it is out of scope, and
calling it inert would be a claim about records the call never read. The response says so rather than leaving the
absence to silence.

**`stale_bake` compares against the bake's own plugin, not the runner-up.** The pole is a plugin that both ships in
the winning half's MO2 layer and actually touches the record, because the bake was made from it; the plugin one step
below the winner is a different question and was ~25% false on the measured order. Two deltas are excluded from the
verdict: `HairColor`, which is applied at runtime and is not in the baked files, and a list whose items are the same
in a different order, because the Creation Kit bakes from the values rather than the order a plugin wrote them in.

**Records are read one plugin at a time, never one NPC at a time.** A one-record seek rebuilds the plugin's whole
NPC group, so the poles' copies are gathered by pole plugin after the selection and compared there, and under
`plugins=` the winners are gathered by winner plugin the same way. Only each NPC's verdict outlives its plugin's
group; the winner's face fields are held until its pole is read, and no pole is read when `stale_bake` is not asked
for. The rows keep the selection order, so the answer is the same as reading each NPC alone.

**A clean pair whose record test could not run is counted apart, never counted clean.** When the facegen owner's mod
ships no plugin that defines the NPC — a texture-only mod, overwrite, Data — there is no pole, and the header states
the count. When the owner's folder could not be listed at all, its plugins are unknown: those pairs are counted
separately and the folder is named with the reason. A test that did not run must not read as a test that passed.

**`family_split` is a name-based inference, not a verdict.** Two layers are called one product when one name is a
boundary prefix of the other (at least six characters, and the next character is not alphanumeric), which is all the
data layer has: an update folder beside its base folder is structurally identical to a genuine cross-bake. It is
counted in the header and listed only when the caller names the class — on the measured order 268 of 408 pair
mismatches were one product's two halves, and listing them by default buries the 126 that are real. Withheld, not
dropped: a `to_file=` artifact carries every class.

## The causes behind the classes

**Record winner versus file winner.** The dominant cause. Load order picks record B while the VFS picks mod A's
file, so the head that renders was built from an appearance the winning record does not carry. Often a
non-appearance plugin — a bug-fix patch, a behaviour mod — wins the record and reverts head parts toward vanilla
while the overhaul's file still wins.

**A winner that ships no facegen.** An override changed the appearance but the author shipped only the plugin, so
the record points at a bake that exists nowhere.

**Precedence traps in the files themselves.** A correct bake sitting in a BSA that loses the VFS race; a leftover
loose file from an old, disabled or uninstalled mod winning over the correct archive — loose beats BSA even when
the mod providing it is disabled.

**ESL compaction and merges.** Compacting FormIDs renumbers local ids but does not rename the facegen files, so
the engine looks up the new id and finds nothing. A merge changes the defining master too, so both the folder and
the filename move. Renaming the files to the new key is the fix. Each head `.nif` also names a FaceTint `.dds`
in texture slot 6, and a rename leaves that string at the old FormID, but the face does not come from it: the game
builds the tint path from the face root's key (the defining master's folder and the local id, as above; the root
is a Traits-templated NPC's template root, or the NPC a SkyPatcher line draws the face from) and loads that `.dds`, whatever slot 6 names ([an in-game A/B by
Piranha91](https://github.com/Piranha91/NPC-Plugin-Chooser-2/blob/master/docs/FaceTintEngineTest-2026-08.md) pointed
slot 6 at a missing file and then at another NPC's tint; the face followed the keyed `.dds` both times). Rewriting
slot 6 too (`housecarl_nif_set` `op="set_path"`, `texture_slot=6`) keeps the mesh consistent for tools that read
it, such as NifSkope and Outfit Studio; FaceGenEslify leaves it at the old id, while ESLifier patches it to the new one.

**Head parts and dependencies.** A record referencing a head part whose mesh is absent or replaced, or a required
appearance framework (High Poly Head, KS Hairdos) disabled while the record still references it, gives partial
darkness, clipping, or floating geometry rather than a flat dark face.

**Baked against the wrong order.** Facegen generated in the Creation Kit while a different override resolved
produces the right filename with the wrong content — a wrong face, not a dark one.

**A missing master or an orphan override.** The record cannot resolve at all. The tell is a dark actor whose
*correct* file wins — a file fix will not cure it.

## What is not this

These are real dark-face reports that the check cannot see, and reaching for a file placement on one changes
nothing the user can observe.

- **A purple or bright-white face** is a missing texture file, a different lane entirely. A dark face has a file;
  it is the wrong one.
- **Player-only grey**, with NPCs fine, after a reload, crash or game update, is RaceMenu/SKEE co-save state. If
  every RaceMenu slider and overlay is gone game-wide, `skee64.dll` did not load: match SKSE, the runtime and
  RaceMenu, and read `skse64.log`.
- **A brown face matching nothing** is weight baked into the save. Re-issue `setnpcweight`; if it is save-baked, a
  new game or ReSaver.
- **Grey that clears on save-and-reload** with a matched record and file is texture memory — oversized or
  uncompressed `.dds` files. Compress them with Cathedral Assets Optimizer or Ordenator.
- **An appearance distributed at runtime** by SPID, or an `FFxxxxxx` base id on a dynamically spawned actor, is
  not in the plugin records houseCARL reads. SkyPatcher *is* readable: its visual-style lines are part of the one
  answer above, and `housecarl_records` with `source={"overlay":"skypatcher","state":"post"}` returns a record
  after that layer replays.
- **A face built from a RaceMenu `.jslot` preset** with no exported head is not facegen at all. Sculpt → Export
  Head, or Ctrl+F4, and then the files can be placed.
- **A neck seam with a correctly coloured face** is a skin-path problem, not a tint one: the head `.nif` hardcodes
  the vanilla skin while a per-race body framework gives a different body. `housecarl_nif_inspect` reads the
  slot-0/1 skin paths and `housecarl_nif_set` rewrites them.

## Fixing it

**Make the right files win.** `housecarl_place` with a `formid` member and no `kind` places both halves of the
pair the NPC's face is drawn from at once, into a new MO2 mod folder the user then enables. For a Traits-templated
NPC that is its template root's pair, the face of every NPC on that root, and the row says "face: the face of
template root X"; for an NPC a SkyPatcher `copyVisualStyle` line draws from a donor, the donor's pair at the
donor's key, with the line on the row. The NPC is read from the active order or the `into=` patch; several roots
(a leveled template's, or a random visual style's list), or an NPC with no pair, refuses the call; place one root by its own FormID, or the file by `path=`. Place both halves from the same source — one alone re-creates the
mismatch. No placement needs a slot-6 edit for the tint to render: the game loads the tint from the keyed path
of the NPC the face is drawn from, not from the `.nif`'s slot 6. After a renumber or a re-home slot 6 still names the old key; rewriting it is
optional tidiness for tools that read the mesh.

**Bring the right appearance onto the record.** When the file is the intended appearance and a non-appearance
plugin won the record, `housecarl_forward` copies the whole `NPC_` from the appearance plugin into a winning
override. For a partial mask, `housecarl_apply` with the seven face fields — `HeadParts`, `FaceMorph`,
`FaceParts`, `TintLayers`, `HairColor`, `HeadTexture`, `TextureLighting` — writes just those.

**Re-bake, when nothing correct exists.** Only the Creation Kit writes new geometry. Open the CK, load the plugin
and Set as Active File, reach the actors through the Actors tree (Ctrl+F4 does not fire on results found through
the `*All` search), select them and press Ctrl+F4. Do not include child actors — a unique child TRI gives the
"shiny potato" result. houseCARL has no CK automation; this is a procedure to hand over, never a claim to have
done it.

**Face Discoloration Fix** is a runtime safety net, not a fix: it regenerates tint from the record so a missing
bake renders in the right colour rather than black. It does not restore a custom sculpt that lived only in the
baked mesh, and it masks the on-disk desync — so "looks fine in game" with FDF installed does not mean the
diagnosis is clean.

## What a green result does not prove

The check reports provenance: which mod wins each half, and which plugin wins the record. It cannot read a
`.dds`'s pixels, cannot bake geometry, and cannot judge a render. Verification past that point is not
houseCARL's: reload the actor's head in game with `setnpcweight`, check the face with FDF disabled, and confirm on
a save where the NPC never loaded — residue baked into a save is ReSaver's job, not this tool's.
