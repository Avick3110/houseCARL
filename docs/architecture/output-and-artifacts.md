---
updated: 2026-11-17
covers: [src/housecarl-mcp/OutputLocations.cs, src/housecarl-mcp/PatchStemShadow.cs, src/housecarl-mcp/SeqTools.cs, src/housecarl-mcp/Artifacts.cs, src/housecarl-mcp/ListInput.cs, src/housecarl-mcp/ListParams.cs, src/housecarl-mcp/ResultsStore.cs, src/housecarl-core/ResultArtifact.cs, src/housecarl-core/AtomicFile.cs, src/housecarl-core/FileStamp.cs, src/housecarl-core/OrderStamp.cs, src/housecarl-core/PathArguments.cs, src/housecarl-core/ListFile.cs]
---
# Output locations and result artifacts: where a write lands, and the contracts that hold it

## What it is

Everything houseCARL writes lands in a houseCARL-owned MO2 mod folder, a folder the caller named outright, or a
result artifact file. These are the contracts those three share, cited from the files above under ADR 0001.

## Contracts

### Where output lands

- **A houseCARL-owned mod folder, by default.** Plugins and every non-`.esp` rider — compiled scripts, a packed
  `.bsa`, extracted loose files, a generated `.seq` — go into `<ModsDir>\houseCARL - <stem>`. Ownership is
  `[houseCARL] generated=true` in the folder's `meta.ini`, a mod-root file USVFS still maps but MO2's Data view and
  houseCARL leave out (assets.md, Visibility). A missing or stripped marker reads as NOT owned.
- **`into=` extends an owned folder** through one resolver shared by the `.esp`, rider and asset lanes. Four
  ownership-gated arms, in order: canonical `houseCARL - <stem>`; the owned folder holding `<stem>.esp` (the `.esp`
  basename is fixed by whatever binds the patch, the folder name is the user's to rename); the folder's own name;
  then a refusal naming every place searched, offering only `into=` spellings that resolve back. `needEsp` tightens
  the canonical arm for the record lane.
- **A fresh stem is auto-suffixed** to `<stem>_NNN` when a mod folder of that name exists or an ACTIVE plugin is
  named `<stem>.esp`. Two departures from suffixing:
  - a stem that would shadow a plugin the active order is NOT loading REFUSES (#561);
  - a lane whose artifact's exact basename is load-bearing (the `.bsa` the game auto-loads under its plugin's
    basename, written by `bsa_repack`) refuses a TAKEN stem **the caller named**; a defaulted stem is suffixed like any
    other.
- **`out_path=` is the escape hatch:** the caller names a mod-folder ROOT and houseCARL appends the artifact's
  subfolder (`Scripts\`, `SEQ\`), never doubling a segment already there. The folder is the user's, so
  `CreatedFresh=false` and residue cleanup never touches it; `into=` stays ownership-gated on these lanes.
- **Deployability is a shape rule**, shared by every `out_path=` lane that emits a game-loaded file (`Scripts`,
  `SEQ`); the decompile lane appends nothing and checks nothing, because a `.psc` is compiler input. MO2 overlays
  a mod folder's CONTENTS onto the Data root, so the served shapes are exactly
  `<mods>\<modFolder>\<sub>`, `<overwriteDir>\<sub>` and
  `<data>\<sub>`; anything else warns. The rule is shared, the sentence naming what a mis-placed artifact costs
  stays with each caller.
- **A rider that failed after cutting a fresh folder** deletes it when it holds nothing but our own `meta.ini`, and
  otherwise keeps it and names its path. A reused `into=` folder is never touched.
- **Result artifacts:** an auto-spill goes to the server-managed results directory (`HOUSECARL_DATA_DIR`, else the
  server binary's folder, plus `results\`), pruned after `ResultsStore.PruneAfterDays` days. A caller-named
  `to_file=` never lands there, and one pointing into it is refused by name.
- **Two dispositions write one:** `to_file=`, because the caller asked, which renders only the manifest inline; and
  the `ceiling` auto-spill, because the inline render hit `max_chars`, which renders the prefix it managed and claims
  the complete result only when the file holds every match, naming where the missing matches are when it cannot.
- **`row_schema` is what the rows carry:** a key without `?` is on every row of the file, `key?` on some (a key
  written as JSON `null` counts as present). `Writer.WriteRow` reads each row's top-level keys back off its own bytes
  and `Save` builds the list from them, so no lane writes it by hand (#1476). The list a lane passes is the column
  ORDER only: a declared key no row wrote is left out, a `?` on it is ignored, and a key a row writes that the lane
  did not declare follows the key it was first written after, behind any undeclared key already placed there, so two
  such keys keep the order they were first seen in. That order still turns on which row comes first, so a lane whose
  column order must not flip declares its optional keys (`AssetArtifact.RowSchema` does). A file with no rows carries the declared list as
  given. Nested keys are not columns. The rows themselves are untouched: an ok row still leaves out `error`.
- **A cut row is counted on line 1:** the writer counts each row whose deep read was cut at its line budget
  (`Writer.Cuts`, beside `type_counts`; a delta or tree row counts a comparison whose side was cut), and the manifest
  carries `records_cut`, `cut_budget`, `cut_records` (every cut FormID) and a `notes` clause naming the first ten.
  `SpillInfo.Complete` is false while any row is cut, so the spill block says `every row, NOT every row whole` with a
  `cut:` line naming the first three (json: `complete: false`, `records_cut`, `cut_budget`, `cut_note`). `row_count`,
  `total` and `type_counts` count rows as before. The budget a `to_file=` read runs under is in
  `docs/architecture/read-engine.md`.

### The reservation is the file

An auto-spill claims its path by CREATING the file with `FileMode.CreateNew`, not by probing `File.Exists`, and the
artifact is written through that same exclusive handle.

A caller-named target carries the opposite hazard — it is the CALLER's file and may already hold an artifact they
want — so it is written through a same-directory temp committed by `AtomicFile.Commit` (below). A crash mid-write
cannot pass a half artifact off as a whole one: the manifest is line 1 and carries `row_count`, so a short file fails
its own manifest. An artifact is immutable once written; a re-run writes a new file, or replaces a caller-named target
wholesale and says so (#1494).

What the commit found rides the returned manifest as `Prior`, set at save and never written to line 1, so every
`to_file=` lane says it through the one spill render: under the `to_file=` line, `replaced:` and
`WriteSentences.Twins.FileReplacedToFile` (a file not shown to hold these bytes, no backup, a list the call read from
it included) or `FileSameBytes`; in json, `spilled.replaced`, `replaced_same_bytes` and `replaced_note`, the write_seq
and place spellings, written only when a file was there, so a fresh path answers as before. The same bytes are found by
comparing the staged temp with the old file before the commit (`AtomicFile.CommitStaged`; `WriteAllBytes` compares
the bytes it holds), which keeps the `.tmp-<id>` name the results-folder prune knows and the artifact in memory once. A
file held open is refused with the held-file sentence alone, the file kept. A path named in another case replaces the
file under the spelling given.

The caller reads the same thing before the call: every writing `to_file=` parameter's text ends with
`ToFileText.Replaces` (`ListInput.cs`, beside `ListText`), one constant, so that last sentence cannot drift apart
across the four; the text before it is each tool's own (#1548). It is not in `WriteSentences`: every `[MustState]` sentence there must reach an answer render, and this one
is description text only. decompile_script's `to_file=`, which only refuses, does not carry it, and neither does the
`@file` list sentence, which tools with no `to_file=` publish too.

### Re-entering an artifact

An `@<path>` list input whose target is an artifact yields that artifact's IDENTITY column as the list, and
server-side consumption is EPOCH-CHECKED against the current build: a mismatch is a loud refusal naming both
epochs, with deliberately NO stale-override parameter. The check happens after the consuming call's own capture,
inside the service, so the check and the answer read the same build. An artifact whose identity column is not the
one the parameter takes is refused by name, and an identity that is not a FormID is not epoch-checked at all,
because it names no record that could go stale; `exclude=` alone compares a `path` artifact's epoch, into a note,
never a refusal (assets.md, "Selecting a set of paths").

**Every list parameter goes through one list door.** A tool's list parameter is typed `ListArg`, not `string[]`,
and its entries are read only through `ListDoor.Read`, so a new list takes `@file` without having to opt in. The
spec objects' own lists (`plugins.names`, `project.fields`, `walk.seed_paths`, `walk.through`) go through the same
door at the head of `housecarl_records`; the JSON-element lists (`ops`, `assignments`, create's `records`, place's
`assets`) keep their JSON shape but read their file through the same reader. The door owns the whole convention:

- an entry with a leading `@` stands in place of the whole list, so one beside inline entries is refused;
- `@@x` is the literal `@x` as an inline entry, except after `references=`' `!` (`!@@x` stays as written); the
  JSON-element lists' bare-string spelling (`ops="@@x"`) is a file path, never an entry;
- the path must follow the `@` and be absolute, and the file must be readable and not blank; each of those failures
  is one sentence (`HousecarlCore.ListFile`), the same on every list and on `where=`'s `in @<file>` operand. A file
  that is not blank but parses to no entry (separators only, or `[]`) gets its reader's own sentence: the door's
  `ListFile.Empty` on most lists, `ListParams`' empty-array sentence on the JSON-element lists, and the operand's
  own on `in @<file>`;
- the parameter's `ListKind` says what the file may hold: `formid` (lines or commas, or a `formid` artifact),
  `path` (lines, a JSON array, or a `path` artifact), `plugin` and `name` (lines or a JSON array). A `formid` file
  is split on commas and line breaks, each entry trimmed of brackets, quotes, spaces and tabs, empties dropped, and
  never parsed as JSON. A `path`, `plugin` or `name` file opening with `[` that parses is read as a JSON array, each
  element trimmed of whitespace and blank ones dropped, and any other such file as lines, each trimmed of double
  quotes, spaces and tabs, blank lines dropped;
- `references=`'s `!` before an `@file` entry negates every token the file holds.

The door returns the `ArtifactDemand` and never checks it: each consumer checks it against its own capture. The
asset walk checks `formids=` and `records=` each, `nif_inspect formids=` and `check formids=`/`seeds=` check theirs,
`exclude=` reads its demand's epoch and walk notes into notes (`FileExclusion`), and `forward`/`remove` still refuse
a `formid` artifact outright. An artifact with a manifest and no rows is refused as no list, except under
`exclude=` (`ListKind.Exclusion`, `ReadIdentity`'s `noRowsIsEmpty`), where it is the empty set; an all-error
artifact is refused there too. Four string-typed lists, `compile_script import_dirs=`,
`nexus_check_updates mods=`, `nexus_identify md5=` and `nif_inspect sections=`, have their own separators and take
no `@file`. Neither does an op's `values=` inside `ops=`, which is data written to a record.

**Error rows are not identity-bearing.** A row carrying a non-null `error` member documents a failure and does not
name a record, so extraction SKIPS them (a null `error`, which the asset walk writes on every node, is no error: #1319): re-entering an artifact means "the records this file resolved". An all-error
artifact refuses by its real cause, never by accusing the file; the "was it edited?" refusal is reserved for a
SUCCESS row missing the identity column, which a server-written artifact never contains.

**A file whose rows repeat their identity says so.** A lane writing several rows per identity value (the texture
form: one row per copy of a path) stamps `identity_repeats: true` in the manifest, and re-entry takes each value once,
at its first row. Every other artifact leaves the member out and re-enters every row's value as written. There
`total` counts paths and `row_count` copies, so the spill's `complete` compares `total` with the paths the file
holds (`SpillInfo.Covered`), not with `row_count`; every other lane compares `row_count`.

### The atomic-write contract

`AtomicFile.Commit` is the one swap houseCARL's plugin, asset, archive, config and `to_file=` writes end in; a
`meta.ini` stamp and the auto-spill's `CreateNew` reservation are written outside it. The caller stages a complete
file into a temp on the SAME volume as the final path, then hands it here: an existing target is swapped with
`File.Replace`, which keeps the destination's NTFS identity and creation time; an absent one is served by
`File.Move`, because `File.Replace` cannot create.

The swap says what it found (`PriorFile`): `Commit` returns `None` or `Replaced` from which of the two ran, and
`WriteAllBytes` narrows `Replaced` to `SameBytes` when the old file held exactly the new bytes. An old file that cannot
be read is `Replaced`, never `None`. A caller that tells the modder about a replaced file takes it from here, not from
its own `File.Exists` (place, compile_script, write_seq, a `to_file=` artifact). write_seq's same-bytes note alone
comes from its own first read, the one whose timestamp refresh failed and sent the identical file down the write.

Two contracts hold it. Same-volume staging is the caller's, and the `FileNotFoundException`-ONLY catch is what
keeps that honest: a cross-volume swap surfaces as `IOException` and an EFS or special-ACL target as a
metadata-merge error, and both must stay loud with the original byte-intact rather than degrade into a non-atomic
copy. The 3-argument overload is deliberate — the 4-argument `ignoreMetadataErrors: true` would swallow that
failure. `AtomicFile` holds no handle at rest. A sharing or lock violation from either swap is rethrown as
`TargetHeldOpenException`, still an `IOException`, whose message names the target and claims only what the swap
knows: the target or its staged copy is held, by another program or another houseCARL call, and the file is as it
was. Plugin and archive reads share Delete and cannot hold it; loose-file reads can ([`write-path.md`](write-path.md)).

Crash-atomicity itself is not demonstrable in one process and is not claimed anywhere. Fresh-CREATE writes
deliberately do not funnel through it: there is no original to lose.

### The freshness stamp: last write plus size

`FileStamp` is one filesystem entry's last-write time AND its length, and it is THE key every houseCARL cache
stamps against — the plugin read cache, the MO2 profile gate, the BSA and loose-subtree tables, the SkyPatcher INI
parse cache — so there is one answer to "has this changed" rather than one per cache. Length is in the key because
an edit inside the filesystem's timestamp granularity, or one whose tool restores the timestamp it found, leaves
the mtime where it was (#406). Both terms come from ONE stat. `FileStamp.Absent`, with its negative length, is the
single sentinel for missing, locked and unreadable.

### The order stamp: epoch plus health

`OrderStamp` carries an index build's epoch AND the plugins that build lost to a load failure as ONE value, because
a legitimate reorder changes the epoch too and the epoch alone cannot tell a degraded order from a reordered one
(#353). The health is a SIBLING of the epoch, never folded into it: the epoch is opaque and compared only for
equality.

Standing notices are stateless; relevance, never memory: a call carries what bears on its own records, the same on every call, and points to where the rest is listed.

### The absolute-path rule

Every path a CALLER names — an `out_path=` folder, a `to_file=` artifact, an `@file` list, a draft INI — must be
FULLY QUALIFIED, not merely rooted: the server's working directory is not the caller's, and `C:work` or `\work`
resolve against the server's own directory while the response names the path that was typed. One definition,
`PathArguments.NotAbsolute`, in core because the predicate and draft readers are there, and carrying no `error:`
prefix so a throwing lane and a returning lane can both use it.

## Pinned by

- *Where output lands*, ownership: `ExtendResolveRenamedPatchTests.AnUnownedHousecarlFolderIsRefusedOnBothLanesAndLeftByteIntact`
  pins the refusal of an unmarked folder on the record and rider lanes, with its plugin left byte-intact, and
  `ExtendResolveRefusalTests.EveryWriteToolsUnownedRefusalNamesTheCandidatesAndNoInPlaceLane` the same refusal on
  every write tool; both folders have no `meta.ini` at all. *These do not pin a `meta.ini` present with the marker
  stripped.*
- *Where output lands*, `into=`: `ExtendResolveRenamedPatchTests` pins each arm alone (canonical folder, by-plugin,
  by-folder name, ambiguous, two-plugin). By-plugin before the folder-name catch-all is pinned by
  `ExtendResolveCandidateTests.AFolderWhoseNameResolvesElsewhereIsOfferedByItsPluginAndThatSpellingResolves`. *No test pins
  the canonical folder before by-plugin: no test has both a canonical folder and another owned folder holding its
  `.esp`.*
- *Where output lands*, `into=` on the copy lane: `CopyServiceLaneTests` — a patch that does not exist refuses offering
  to create it fresh, the patch's own `.esp` name extends it, and a refusal after a fresh folder was cut leaves no folder.
- *Where output lands*, the shadowing stem: `PatchStemShadowTests.AStemThatWouldShadowAnInactivePluginInAForeignModFolderIsRefused`,
  with `…AForeignEsmOfTheSameStemIsNoShadowForTheEspTheLaneWrites` for the boundary.
- *Where output lands*, a caller-named taken stem: `PatchArtifactCollisionTests.Repack_folder_collision_refuses_by_name_rather_than_renaming_the_archive`,
  which names the stem, with `…Repack_refuses_an_archive_already_in_the_into_folder_instead_of_replacing_it` and
  `…Repack_refuses_patch_and_into_together_naming_both`.
- *Where output lands*, result artifacts: `RecordsArtifactTests.ToFileIntoTheServersResultsDirectoryIsRefusedNamingThePruneHazard`.
- *Where output lands*, the two dispositions: `RecordsTransportTests.ToFile_TheArtifactIsWrittenAndTheResponseIsManifestOnlyInline`,
  with `RecordsArtifactTests.ToFileJson_TheRowsAreOmittedWhileTheTrueTotalStaysIntact` for the json twin; and
  `RecordsArtifactTests.AnAutoSpillAnnouncesTheCompleteResultWithItsRowCountNotTheRenderedPrefix` and
  `…AWindowedAutoSpillSaysWindowAndNeverClaimsTheCompleteResult` for the `ceiling` auto-spill.
- *`row_schema` is what the rows carry*: `ResultArtifactRowSchemaTests` pins the writer (a key on some rows marked, a
  declared mark ignored, a declared key no row wrote left out, an undeclared key's place and first-seen order, the empty file, the row
  bytes); `RowSchemaAgreement.AssertAgrees` checks a lane's file:
  - records scan, every form but delta, tree, chain and info_order:
    `RecordsArtifactTests.EveryFormThatSpillsToAFile_StampsTheToolThatWroteIt`; a rows file with `matches`:
    `RecordsScanProjectionTests.ASpilledBodyLaneArtifactCarriesTheMatchesColumn`;
  - records list, summary and fields with an error row: `RecordsArtifactTests.ABadFormidsRowMarksErrorAndEveryKeyItLacks`;
  - delta: `PartialFormWinnerTests.TheDeltaArtifactsManifestDeclaresTheWinnerItWrites`; tree:
    `PartialFormWinnerTests.TheTreeArtifactsManifestDeclaresTheWinnerItWrites` and
    `RecordsOwnedChildTests.Artifact_ThePreciseTiersRowSchemaNamesTheChildDeclarersColumn`;
  - nif_inspect: `NifSelectionTests.ToFileSchemaMarksErrorOnlyWhereAMeshDidNotRead`;
  - asset_status: `NpcFaceDoorTests.AToFileSchemaListsFaceNoteAndMarksErrorOnlyBesideABadFormid`,
    `HiddenReasonTests.AToFileRowCarriesTheHiddenRule`, and with `links=` `AssetWalkTests.LinksReachTheFileOrAreRefused` and
    `AssetWalkTests.ALinksFilesColumnsKeepTheirOrderWhicheverRowComesFirst`;
  - the asset walk: `HiddenReasonTests.AWalkFileWithAHiddenAndAPresentNodeMarksHidden`;
  - check: `FaceGenFamilyTests.ToFileWritesEveryFindingAsAJsonlArtifactAndRendersTheManifest`.

  *Unchecked at file level: a scan error row, a `source=` pole row, and any chain, effect-chain or info_order file;
  the writer test stands for them.*
- *The reservation is the file*: the claims and their pins, three in `RecordsArtifactResultsStoreTests` and two in
  `RecordsArtifactTests`:

| contract | pinned by |
|---|---|
| two same-second reservations get distinct paths, because reserving creates the file | `RecordsArtifactResultsStoreTests.SameSecondReservationsGetDistinctNamesBecauseReservingCreatesTheFile` |
| the exclusive handle stays open across the write | `RecordsArtifactResultsStoreTests.NothingElseCanOpenAReservedFileWhileTheSpillIsBeingWritten` |
| disposing a reservation nothing wrote deletes the file it owns | `RecordsArtifactResultsStoreTests.AReservationNoSpillWroteIsDeletedWhenItIsDisposed` |
| a spill still lands while a scanner holds every new file without share-delete (#766) | `RecordsArtifactTests.AnAutoSpillLandsWhileAScannerGrabsEveryFileTheResultsDirectoryGains` |
| a failed write to a caller-named target leaves that file as it was | `RecordsArtifactTests.ToFile_AWriteThatFailsAfterItStartedLeavesTheCallersFileAsItWas` |

- *Re-entering an artifact*: `RecordsArtifactEpochTests.StaleReEntry_TheBodyLaneRefusalNamesBothEpochsAndTheNoOverridePosture`
  — the epoch mismatch refuses naming both epochs, with no override. `RecordsArtifactTests.AnArtifactDeclaringNoIdentityColumnRefusesReEntryByName`
  — an artifact with no identity column refuses re-entry by name. `RecordsScopeAtFileTests.AFormIdArtifactIsRefusedByItsIdentityInOneShortSentence`
  — an artifact whose identity column is not the one the parameter takes is refused by that identity in one sentence.
- *Re-entering an artifact*, the list door: `ListDoorTests` — a file answers as the same list inline on every
  list kind (`AWalkRecordsArtifactWalksTheSameNodesAsTheListInline` is #1284), a FormID artifact is epoch-checked on
  the walk, `nif_inspect formids=` and `check`, `@@` is literal everywhere, and each file mistake is one sentence on
  every list; `ListDoorSurfaceTests` that every `ListArg` parameter is published as an array of strings carrying
  the `["@<absolute path>"]` sentence. *No test pins `copy` reading a file into a write that
  lands; it is pinned on a refusal reached through the file.*
- *Re-entering an artifact*, error rows: pinned across `RecordsArtifactTests`' re-entry facts —
  `AMixedArtifactReEntersOnItsResolvedRowsWithNoWasItEditedMisdiagnosis` (error rows are skipped) and
  `AnAllErrorArtifactIsRefusedByItsRealCauseNeverByAccusingTheFile` (an all-error artifact refuses by its real cause).
- *The atomic-write contract*: what `AtomicCommitGuardTests` pins is that the code takes
  `File.Replace`'s path rather than `File.Move`'s — except on a host whose filesystem tunneling masks creation time,
  where that test stops at its control — that a fresh target still lands, and that a pre- or mid-swap
  failure throws with the prior target byte-for-byte intact.
- *The freshness stamp: last write plus size*: pinned by `FreshnessKeyTests` — an edit that leaves the mtime alone is
  still stale, the shared stamp separates two files that differ only in length, and one sentinel stands for a path
  that cannot be statted.
- *The order stamp: epoch plus health*: pinned by `DegradedOrderMarkerTests` —
  `ADegradedBuildsJsonResponseCarriesTheMarkerAndNamesWhatIsMissing` and
  `ADegradedBuildsTextHeadCarriesTheClauseBesideTheEpoch` for the marker riding beside the epoch on both transports,
  `HealthyOrderMarkerTests.AHealthyBuildCarriesNoMarkerOnEitherLane` for the silence on a healthy build — and by
  `AssetStatusSetTests.TheDegradedOrderRosterSurvivesTheArtifactRoundTrip` for the roster travelling with an
  artifact.
- *The absolute-path rule*: pinned per lane by `AbsolutePathArgumentTests`.

## Where

`src/housecarl-mcp/OutputLocations.cs` holds the output folders, the ownership marker, `into=`, the stem suffix,
`out_path=`, the `.seq` writer and the on-disk plugin locate, as the class `OutputLocations`, which the head builds over
itself and hands, as the same instance, to `AssetLayers`; what it takes from the head is `IOutputHost` at the top of that file, which adds nothing to the shared door: `ConfiguredRoots()` (one hold for the
configured check, the roots and the built plugin names) and `WriteGate`. The folder allocation
lock, `FolderAllocationGate`, is the class's; the write lanes take the same one. `src/housecarl-mcp/PatchStemShadow.cs`
is the shadow sweep a fresh stem runs; `src/housecarl-mcp/SeqTools.cs` is `housecarl_write_seq`'s tool front.
`src/housecarl-mcp/Artifacts.cs` is what a response says when its result lives in an artifact, including the owned-child
annotation a spilled scan carries ([`records-owned-child-declarers.md`](records-owned-child-declarers.md));
`LoadOrderService.ResultsDir` is the server-managed results directory, `results` beside `houseCARL.user.json`;
`src/housecarl-mcp/ResultsStore.cs` is the reservation and the prune inside the folder it is given.
`src/housecarl-core/ResultArtifact.cs` is the artifact, its manifest, and the identity read re-entry takes
(`ReadIdentity`); `AtomicFile.cs` is `AtomicFile.Commit`;
`FileStamp.cs` and `OrderStamp.cs` are the two stamps; `PathArguments.cs` is `PathArguments.NotAbsolute`. Entry
points: the output lanes of the write tools (`patch=`, `into=`, `out_path=`), and `to_file=` and the auto-spill on
the tools that take them.
