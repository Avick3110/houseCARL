---
updated: 2026-12-01
covers: [src/housecarl-mcp/RecordWrites.cs, src/housecarl-mcp/RecordCopy.cs, src/housecarl-mcp/RecordCreates.cs,
  src/housecarl-mcp/RecordLightFlag.cs, src/housecarl-core/LightFlag.cs,
  src/housecarl-mcp/RecordReshape.cs, src/housecarl-mcp/WriteMappers.cs, src/housecarl-mcp/InPlaceConsent.cs,
  src/housecarl-mcp/WriteSentences.cs, src/housecarl-core/WriteEngine.cs,
  src/housecarl-core/WriteVerbs.cs, src/housecarl-core/RemapEngine.cs, src/housecarl-core/ClosureCopy.cs,
  src/housecarl-core/MergeInjection.cs, src/housecarl-core/MergeLoadPosition.cs,
  src/housecarl-core/WritePatchBuilder.cs, src/housecarl-core/OwnerRanks.cs,
  src/housecarl-mcp/ApplyTools.cs, src/housecarl-mcp/CreateTools.cs, src/housecarl-mcp/ForwardTools.cs,
  src/housecarl-mcp/RemoveTools.cs, src/housecarl-mcp/CopyTools.cs, src/housecarl-mcp/WriteTools.cs,
  src/housecarl-mcp/WriteTextRender.cs, src/housecarl-core/LocalizedStrings.cs, src/housecarl-core/SubrecordInventory.cs]
---
# The write path, service side

## What it is
The service half of every write verb: from a call's parsed ops to a plugin on disk, and the one catalogue the
resulting prose is rendered from. Every lane writes a new plugin by default: apply, create, remove and forward also
take the `in_place=true` opt-in described below; closure copy, merge and create_plugin have no in-place route at all;
and compact can overwrite its source, but under its own per-call confirm rather than the persistent handshake.
Pre-flight belongs to [`corpus-rulebook.md`](corpus-rulebook.md); where a write lands belongs to
[`output-and-artifacts.md`](output-and-artifacts.md). Neither is repeated here.

The core half of the same path is `WritePatchBuilder`: the one `(edits) → (patch)` surface every write tool goes
through, and the home of the `PatchEdit` / `CreateSpec` / `ForwardSpec` shapes the service maps a call onto and of the
`PatchOutcome` / `CreateOutcome` / `RemovalOutcome` / `ForwardOutcome` shapes it renders back.

## Contracts
- `in_place=true` requires `target=`, is mutually exclusive with `into=` / `patch=`, and `target=` without
  `in_place` is refused by name rather than ignored, on apply, create, remove and forward alike.
- An in-place `target=` is resolved to an on-disk path by plugin filename through the load order, and a name that
  is not an active plugin is refused; a coincidentally-named folder is never a target.
- Consent is a persistent first-touch handshake keyed off the resolved path, shared by the edit, create, remove and
  forward lanes, so acknowledging a plugin once covers all four. `acknowledge=true` waives the consent axis only,
  never a post-write verify.
- Compact is outside that handshake: an in-place compaction re-confirms per call with its own overwrite list, so a
  prior acknowledgement of that plugin never authorizes one.
- Compact is also the one in-place lane that takes a target outside the active order, located on disk. Its outcome
  carries the target's `PluginStanding` (folder unlisted or disabled, plugin unticked), and the header
  says that step instead of "already active" (#1469); the new-file lane drops "DISABLE the original" when the
  original's folder is not loaded.
- The acknowledgement is recorded only after the write has landed. A refused call records nothing, so the prompt
  says it is shown until an in-place write LANDS rather than calling itself one-time, and its file claim is
  direction-neutral.
- A dry run neither needs nor records consent, and stamps nothing: no marker, no `.seq` note.
- An in-place write stamps `[houseCARL] editedInPlace=<ISO>` into the target mod's `meta.ini` and never
  `generated=true`, so the user's mod keeps failing the ownership gate and a later `into=` cannot overwrite it. Only
  for a mod folder under ModsDir.
- A localized target is refused by each lane's own pre-flight BEFORE the consent gate, in that lane's words, with the
  file untouched. The unwritable-parent probe answers AFTER the gate and before anything is staged, so a first touch
  of a read-only folder meets the consent prompt first.
- Side-effect notes after a landed write — consent, the marker, a now-stale `.seq` — are best-effort; none can fail
  the write, and the engine's own note is joined first so it survives the merge.
- One write at a time: `_writeGate` is held from resolve through commit, while argument parsing and op mapping run
  outside it, so a malformed call never queues behind a real write.
- Every response from the four record lanes — apply, create, remove, forward — decided after a capture carries that
  build's epoch: success, refusal, dry run and consent prompt alike, and an outcome that consulted no build carries
  none. Only their four outcomes hold a `Stamp`; compact, merge, copy and create_plugin capture a view but render no
  epoch at all.
- A write response states only what it re-read from the written FILE: the file's value, `not-checked` where the file
  could not answer, and a did-not-land verdict only off a walk that succeeded. Never the applied in-memory value.
  An opaque `bytes` leaf re-reads as a byte count with its structure NOT checked.
- A file's text encoding follows whose text it carries, never a file name standing in for it. A file rewritten from
  its own text (in place, or compacted to a copy that keeps its basename, so its lane, keyed by that name, is the source's) keeps the lane its read resolved to
  (`PluginTextEncoding.WriteInPlace`) and refuses a value that lane cannot spell; an all-ASCII file there takes the
  language's code page, UTF-8 only in a language with none (DECISIONS 2026-10-25 (11)). Every other file is new
  text: a patch (`WritePatch`, `NewFileIsUtf8`) and a merge (`WriteEngine.WriteMerged`, `MergedIsUtf8`) go out UTF-8
  when a copy decoded UTF-8 text into them, else in the strict code page with the whole file written again as UTF-8
  when that cannot spell a value; a merge in a language with no code page is UTF-8 outright, as xEdit's is, and an
  `into=` patch whose own read was UTF-8 stays UTF-8. A copy is any record or field taken out of a plugin into the
  file, each run through `PluginTextEncoding.CopyInto`: `GenericGetOrAddAsOverride` (apply, forward, create's parents,
  copy onto a target), CopyFrom's field, the closure copy's renumber, and the merge's build. The provenance is text
  decoded inside the copy, so an override whose own name is Windows-1252 keeps it whatever its record's origin, and a
  localized plugin's tables count only where they count toward its lane (English), and only its English tables: a copy
  of a localized record decodes every language's table Mutagen finds, which a new file never writes (it keeps only the
  English value), so a French or Russian table in UTF-8 does not mark the file (#1457). Text decoded before the copy does
  not count: the copy lane's source chain (`RecordCopy.cs`, through `OwnerRanks.Settled`) deep-copies, before the
  scope opens, every record it fetches, root or dependency, attach or clone, that holds an entry whose owner Mutagen
  left untyped and the faction test resolves to a faction. That record's text does not mark the file, so the file goes
  out in the code page unless something else marks it or the code page cannot spell its text (then the second pass
  writes it UTF-8). Text decoded during the copy counts even
  when it is not kept: a merge whose UTF-8 donor loses every non-ASCII record to a Windows-1252 donor goes out UTF-8.
  This rule replaces 2.0.1's (a new file is UTF-8 if its own name, a master's, or a record's origin resolved as UTF-8)
  and changes three outputs on purpose: a merge of a UTF-8 and a Windows-1252 donor rewrites the Windows-1252 donor's
  text as UTF-8; a patch over a Windows-1252 override of a UTF-8 plugin's record stays Windows-1252; and, with the
  master-name and record-origin arms gone, a file whose only tie to a UTF-8 plugin is mastering it or holding a record
  it defines goes out in the code page when that can spell its text, so an `into=` patch mastering a UTF-8 plugin
  keeps its own Windows-1252 text. A merge keeps the in-place shape
  (own masters, the counter verbatim, no baseline) but none of its encoding: no file of its name was read.
- Every lane that rewrites a file it read runs the round-trip check in `SubrecordInventory` before any op touches
  it, dry run included: apply, create, remove and forward in place; apply, create, forward, copy and remove on an
  existing patch (`into=`); and the in-place compact over its target and every referencer it would repoint, on the
  acknowledged call, after the writable-folder pre-flight and before the compacted plugin is written. Create runs it after its spec pre-flight, as apply
  does. The unedited file is serialized through `WriteEngine.SerializeInPlace` into a capture that holds the bytes in
  memory and refuses every other file-system call, over the target's own declared masters only: the session's overlays
  of them on apply, create, forward and every `into=` lane (the write reuses them), the ones the write itself opens on
  the in-place remove, and ones opened from the view on compact. The whole order is not
  opened: beyond the declared masters it only sorts the header's master list, which the walk maps away. No load order at
  all is not used, because it changes what the serialize does (a record below the FormID floor refuses, a FormID 0
  record is written differently). A master the order lacks or cannot open is left out and retried with no load order,
  so the lane's own write meets it in its own words; one that fails to open mid-call refuses in its own sentence. The `into=` lanes stage through `WritePatch`,
  whose chain differs in the header masters, the FormID floor and the text encoding: the check embeds the encoding the
  file was read in, while `WritePatch` goes to UTF-8 when `NewFileIsUtf8` holds, so a non-ASCII string in a patch read
  in the legacy encoding can come back at another length on the real write. The legacy encoding is the code page
  Mutagen gives the call's game language (`PluginTextEncoding.LegacyBundle`: Windows-1252 for English and Western
  languages, 1250, 1251, 1253, 1254, 1256 and 932 for the others, and Windows-1252 for every language Mutagen gives no
  code page, so a legacy file's bytes round-trip there and a new file needing more goes out UTF-8, as does an
  ASCII-only file written in place), wherever the file lands, and the unspellable-value refusal names it (for a
  language with no code page, it says the file's text is not UTF-8). That is a re-encode, not a loss; the check
  models the in-place encoding on purpose, since modelling the write's would refuse every such re-encode as a length
  change, and the `into=` renders claim nothing about the check. The file's bytes and those bytes are walked the same way — per FormKey through each side's
  own master list, a multiset of (signature, payload length), through Mutagen's record and subrecord framing
  (`MajorRecordFrame.Decompress`, `RecordSpanExtensions.EnumerateSubrecords`, which folds `XXXX` into the length it
  carries and faults on a truncated subrecord) — and any record whose written side lacks a subrecord the file holds, or keeps it at another
  length, refuses the whole call in one sentence naming the record and the subrecords, with nothing written. A record
  the op drops whole is not counted: a removed record and everything nested under it, a forwarded record, and a record
  create's upsert replaces. An unedited round trip isolates what the writer cannot keep from what the ops remove, so no
  edited field is excluded. Payload bytes are NOT compared: a subrecord kept at its length with a changed value passes.
  Two allowances, both data: `Renames`, a lost signature paired with a gained one in the same record, holds
  `BODT`→`BOD2` alone; `InformationFree` holds the measured losses that carry no information and nothing beyond them
  (Aaron, 2026-09-29): an LTEX `INAM` of all zero bytes below form version 43, the `NAME` of a REFR flagged deleted, a
  REFR `XRMR` of all zero bytes, and a RACE `PHWT` every occurrence of which is written back as its own leading bytes
  with only an all-zero tail cut (dev/plans/INPLACE_ROUNDTRIP_MEASURE_2026-09-28.md). An `INAM` with a flag set, or a
  `PHWT` whose cut tail holds a value, still refuses. When the check cannot run — the file does not
  parse, cannot be read, or the walk faults — the call is refused in the check's own sentence, never passed. A serialize
  fault on an in-place lane is reported as one the write would meet the same way; on an `into=` lane, whose write goes
  through another chain, it is reported as the check not running.
  A localized target is not walked: the service lanes refuse it before consent and `WriteInPlace`, `WriteMerged` and
  `WritePatch` refuse it before staging, so no write the check could stop lands. Compaction never reaches that guard:
  in place it is refused at the service, and the new-file lane clears LOCALIZED in `CompactBuild` and writes the
  plugin de-localized. The header is out of scope (unused masters are
  dropped there on purpose). Merge, a compact into a new plugin and a fresh patch do not run it: their output is a new
  file whose content is the parse, which is the read half of #961, not a write that destroys the original. The check
  reads the target through the full parse while the in-place compact copies from the overlay, so on compact it
  approximates that write rather than repeating it. Every in-place render that ran the check carries
  `WriteSentences.RoundTripChecked`, which claims only that: every subrecord kept at its length, gains, the rename and
  the four measured losses allowed, values not compared; the `into=` renders claim nothing about it.
- A read-back proves what is in the file, never what wins in the ORDER.
- A walk's source universe is the caller's pole list in order, resolved first-hit-wins, with no separate single-pole
  path: a length-1 list is the same loop running once.
- An off-order source — a `CopyFrom` source, a `forward` source, a walk pole — is located by the on-disk locate
  every other lane uses, and its overlay is handed back OPEN because bodies are deep-copied during the serialize; the
  caller disposes it only after the write returns.
- A caller's PATH that names the order's own copy of an active plugin is re-spelled to that plugin's name before
  anything keys on it, so one rewrite reaches the arm decision, the winner comparison and every rendered sentence.
- A refused write removes a mod folder it created this call, gated on that folder holding nothing but our own
  `meta.ini` and an empty staging directory.
- Every folder allocation is serialized on one gate, because the check-then-create of a unique stem is race-free
  only then.
- The fresh-patch remedy arguments pass through to the extend refusals, so the calling operation states how, or
  whether, its own fresh-write path works. Both default to claiming nothing, so a lane added later cannot inherit a
  sentence that is false for it.
- The sentence catalogue: every user-facing write sentence has ONE source in `WriteSentences`, because each outcome
  renders twice (text and json). `Twins` holds what BOTH transports must state; a sentence that is prose on one
  transport by design stays on the outer class.
- Every catalogue const DECIDES: `[MustState]` phrases that must still appear in it, or `[NoClaims]` with a stated
  reason. An undecorated const fails by name rather than going unchecked, and a phrase is the claim, not the topic.
- The engine is blind to which record it edits, so coverage is a property of Mutagen's model; a path it cannot
  navigate or a value it cannot coerce is refused by name, never skipped.
- `ApplyVerb` is public and runs no rulebook check, so pre-flight is the CALLER's: a direct or CLI caller that skips
  it mutates unvalidated, including record identity, which is settable on every concrete Mutagen record. What
  pre-flight decides, and which recognisers it shares with apply, is [`corpus-rulebook.md`](corpus-rulebook.md)'s.
- Flat-versus-nested is ONE decision — does a flat `SkyrimGroup<T>` match — off one `EnumerateFlatGroups`
  enumeration the override, create, removal-type and seek-type lanes all derive from; a nested record needs the
  source link cache to rebuild its parent chain and fails loud without it. The session builds that cache once per
  source plugin and keeps it for the call; releasing a plugin's overlay before an in-place swap drops its cache too.
- A flat group typed by an abstract base is created by naming a concrete arm, discovered from the runtime hierarchy;
  the bare base is refused with the discovered arms listed, never a guessed default.
- Create is idempotent through upsert: a record the patch ITSELF defines is replaced at the same FormKey, while a
  carried override, duplicate residue and a cross-type editorid collision are each refused rather than absorbed.
- A replace is never silent: the upsert returns whether an existing record was replaced and the caller MUST surface
  that, because a replace discards the prior record's state, including any field edits made since the original create.
- An owned child is created into a parent's modeled slot, collection or singular, and an occupied singular slot is
  refused before any FormID is allocated; a cell is filed by coordinate instead, through derived block arithmetic.
- Every allocation floors the patch's `HEDR.NextObjectID` at 0x800 and past every record the patch defines, and
  every patch write persists that counter verbatim; an in-place write floors nothing and keeps the author's own.
- A patch write is handed the whole load order to resolve and sort masters while Mutagen derives the lean list from
  the records' own links, and force-includes Skyrim.esm + Update.esm filtered to the ones that order carries; an
  in-place write force-includes nothing and declares only the target's own masters.
- Every write lane retypes each `UntypedOwner` whose owner is a faction into a `FactionOwner` (`OwnerRanks.Settle`).
  Plugins open with no link cache, so an owner in another plugin reads untyped and its rank word as a FormID; written,
  remapped or walked as one, -1 is a link into a record that does not exist and the plugin it seems to point into
  becomes a master (#1204). The rank is the word's low 24 bits sign-extended, exact for any rank within ±2^23. The
  faction test is one lookup, `OwnerRanks.FactionIn(view)`: the order's winning record for the owner's key is a FACT,
  wherever it lives, so an injected faction counts; the dry-run master preview uses the same lookup. It runs where a
  lane takes its records: the renumber, merge and repoint lanes on their copies before the remap, so the merge
  build's donor-dangling check sees a typed owner; closure copy on each record its source chain fetches, so the walk never
  follows the word, and on the patch it extends; and at the serialize doors, `WritePatch` and `WriteInPlace`, before
  their catch blocks, with the faction test the lane hands them, for the owners an opened file, an override or a field
  copy brought in. The test is a required argument: the apply, remove, forward, record-create and closure-copy lanes
  hand one; the renumber, merge and repoint lanes, settled before their remap, and plugin creation pass `null`; the
  round-trip check serializes through `SerializeInPlace`, which settles nothing. An NPC owner and an owner
  the order cannot name stay untyped. A load-order link cache on the open was measured instead and rejected: on ARR its
  first owner lookup cost 13 s and 4 GB. The getter-side walks still see the word: records reads, the reverse-reference
  index and `references=`, the compaction and merge referencer scans, the errors check, and two that refuse a write:
  merge's donor pre-flight (`TryScanMergeDonor` and `MergeInjection.UnremappableLink`, before the build) and closure
  copy's leak check on an attach target (`FindBoundLeak`, on the target's override before it is settled) (#1235).
- Every write stages into a `.housecarl-tmp` sibling of the target and commits through `AtomicFile.Commit`, so the
  target only ever holds the old or the new complete file; the caller must release every handle it holds on the
  target first, and a failed stage leaves nothing behind.
- A localized plugin carries only integer indices into sibling `.STRINGS` tables, and a write commits the PLUGIN
  alone, so a rewrite's renumbered indices would be read against the old tables and values would land on records
  they do not belong to — which is why no arrangement of those tables is rewritten in place.
- Both write choke points refuse a localized target off the mod in memory and nothing else, before the staging
  directory exists; the re-read of the destination supplies the sentence, never the decision.
- A serialize-boundary `NullReferenceException` — bare, or wrapped in the parallel writer's aggregate, and only when
  every leaf's root is one — is re-stamped as a named null-arm refusal; any other serialize error keeps its own type
  and message.
- A forward that replaces a FormKey the destination already carries lifts that record's owned child records off
  before the drop and re-attaches them after the copy, and refuses rather than choosing when the copy arrives
  carrying children of its own or when the counts disagree afterwards.
- The child-bearing property set is reflected RECURSIVELY and links are cut, so a container two levels down is
  reached; the depth bound is a tripwire rather than a correctness assumption, because a deeper nesting drops the
  property out of the set and the count check refuses.
- Apply dispatches at the leaf on its RUNTIME shape — whole-coercible, dict, list, scalar — and materializes an
  absent intermediate substruct or collection so a first write into it works; a `Remove` on an absent collection
  refuses instead, before anything is materialized.
- A compose builds from parts through one primitive: the constructor its own fields satisfy is the one invoked, and
  its nested `sets` replay through `ApplyVerb` itself, so a built struct cannot miss a field kind apply handles.
- A compose given nothing at all is refused, because the object built from nothing serializes to zero bytes and the
  write would otherwise report a change the file does not carry.
- Each list index verb keeps its OWN bound — overwrite and remove-by-index address an element that exists, insert
  addresses a gap and admits the append slot — checked against the live length as an expected rejection.
- Every `Add` reports whether the list already carried what it appended, and a composed batch counts an element the
  list held before the write apart from a repeat within the batch.
- A flags-enum `Add` / `Remove` is a bit operation on the leaf's current value, so one flag flips without the caller
  re-listing the others; a VALUELESS `Remove` is the whole-field clear instead.
- `Remove` on a required FormLink fails loud rather than writing an empty link. On a nullable one it leaves the link
  unset, so the subrecord is not written; a null-synonym `Set` (`"0"`) is the other shape, the subrecord present
  with FormID zero. The two differ in game (an INFO's PNAM: absent puts the line last, present zero pins it first),
  so they are never conflated (#1144). The same unset link fills a nullable gendered half a compose leaves out, and
  `CopyFrom` carries the source link's nullable key, so an absent one copies as absent. One helper,
  `FormLinkShape`, judges nullable against required and builds, sets and clears a link for every lane.
- A condition `FormLinkOrIndex` is set through the parent-aware branch, which infers form-versus-index from the
  value and sets the owning arm's discriminator to match.
- The gendered `[0]` / `[1]` alias maps to the pair's named arms through the same materialize-and-write-back the
  named hop uses, off one index→arm mapping the read render also reads, so a fresh arm is never an orphan.
- Coercion recognition and conversion are one family: passing no text makes each rule a pure recogniser, so
  `CanCoerce` and `Coerce` cannot disagree about what is coercible.
- Three apply-time refusal categories stay distinct: a live-state rejection the schema-only gate cannot see, the
  target record's own malformed data, and a genuine gate/apply inconsistency.
- A localized refusal renders one sentence per ARRANGEMENT and the decision may collapse while the words may not,
  so the unreadable arm claims no localization state at all.
- The copy-from and off-order-forward source lanes take their own capture and the engine captures again; a write
  pins one resolver whose name table is never rebuilt, so the two captures cannot disagree about membership.
- Off-order-ness is decided by `WritePatchBuilder.IsOffOrderCopySource`, the one predicate the engine consumes
  through.
- The core note the four in-place lanes join first is the master-grow re-sort warning, emitted by
  `WritePatchBuilder`, not by the engine or the service.
- The in-place write's localized backstop names no lane, which is why each service lane pre-flights localization
  itself.
- `RemapEngine.LocalizedAmong` fails closed on a referencer it could not open, which is what forces the two-class
  split in `SplitBlockedReferencers`.
- A call's destinations are mutually exclusive — `patch=` / `into=` / `in_place=`, and the `out_path=` of `write_seq`,
  `compile_script` and `decompile_script`, which supersedes the `patch=`/`into=` pair, says so, and is checked before
  it — and a named lane is honoured or refused BY NAME rather than accepted-and-ignored. Emptiness is judged one way
  for a lane string, so the exclusivity checks and the write cannot disagree about whether a lane was named.
- `patch=` beside `into=` is refused by apply, create, forward, copy, write_seq, compile_script, decompile_script,
  nif_set, place and bsa_repack, in one sentence per kind from `LaneSentences` (a patch plugin, or a mod folder naming
  what lands in it). The two shared resolvers, `RecordWrites.ResolveOutputPath` and
  `OutputLocations.ResolvePatchModFolder`, refuse the pair before touching a folder, so every lane that reaches them is
  covered; bsa_repack relies on that alone. The others do real work first (an index build, a compile, a mesh edit),
  so each also calls the same check at its top, before any work and before a dry run. On nif_set, `in_place=` ignores
  `patch=`, so with it the conflict reported is `into=` beside `in_place=`.
- `format=` is resolved BEFORE the unconfigured-MO2 prompt, which is prose a json caller could not parse, and every
  refusal below it answers in the requested format with a null epoch.
- The lane a response reports is the one the CALL named, never one derived from the outcome's flags, which sit at
  their defaults on a refusal.
- The copy zip is a ZIP and never a product — N assignments × M bundle paths is N*M ops over N sources — and each
  generated op carries the caller's own spelling, `assignments[i]` × `bundle[j]`, so a refusal names something the
  caller wrote.
- A record missing from the written file is said ABOVE the rows and outside their budget, so a row cut cannot remove
  it. A nested child whose PARENT is missing belongs in both lists, each selected on its own flag.
- Whether re-issuing a write to widen a truncated display is safe is a property of the LANE, not of the verb: safe on
  `into=` and on a dry run, a SECOND patch mod on the default lane, a read-back on `in_place=`, and a READ rather
  than a re-issue after a create, which would allocate the records again. A removal is the one exception with no lane
  to consult — it is all-or-nothing over the `formids=` passed, so those rows ARE that set and a re-issue is refused.
  The budget and cut-notice mechanics are [`render-budget.md`](render-budget.md)'s.
- The touched-record verify is forced on the in-place lane and renders compact by default, in full only on
  `full_readback=true`. A dry run's records come from the in-memory would-be content and the render says so first, so
  a dry run can never read like a write.
- A read-back's field values render as a read renders them: the full dump of apply, create and forward goes through
  the read's own leaf render, so a flags value carries the same decode (named bits, `slotNN`/`bitN`, a biped field's
  slot numbers) and a blob the same byte-count annotation (#1109).
  The json read-back therefore carries the read's leaf keys (`display`, `slots`, `note_ref`). In text, an edit line's
  file value and the compact verify's `landed` clause append the same decode, taken from the re-read leaf, and a dry
  run's `would become` value the decode of its in-memory reading. The json op row carries that same decode as the
  read's key `display`, beside `after_on_disk` (a dry run's: beside `after`), which stays a bare token. The decode is
  taken only from the leaf's own read line, never from another field's.
- An external OVERRIDER is warned about by name rather than routed through the referencer path, an override being an
  identity and not a link; a merge's swap is PLUGIN-level, not mod-level, because the merged records still reference
  the donors' files by path; and the light, master, localized and header-text notes are keyed on what the DONORS
  carried, never on the donor count.
- A `.seq` write gives "already current" and "replaced" their own headlines and states the absent epoch, the bytes
  being load-order-independent and a skipped write reported as a write reading like a silent failure.
- Which write verbs work on a collection leaf is derived ONCE from its SHAPE — list or dict, crossed with how an
  element gets in (a coerced value, built from parts, or an owned child record) — and each site filters that table by
  purpose rather than naming verbs, so a dict caller cannot be offered a list verb and a verb added to the surface
  reaches every message at once.
- That table is indexed by SHAPE while the gate is indexed by VERB, and the two are held together by measurement
  rather than by copying: every collection field in the corpus is bucketed by shape, and each bucket replays a
  well-formed request through the real `CorpusRulebook.Validate` for every verb the table names (each must be
  ACCEPTED) and every verb it omits (each REFUSED).
- The two routes to a shape — the corpus `FieldSchema` route and the live-property route the engine's own throws use
  — must give the same answer for every collection field in the corpus, because the engine keeps its
  schema-blindness by never taking the corpus.
- An owned-child-record collection's menu is `Remove` alone: it has no placing verb, so the how-to-place site prints
  the record-axis route rather than naming one. The rule itself — an owned child is written on the record axis by its
  own FormID, never built into a parent by a write verb — and that route's `parent=` / `collection=` remedy are
  [`corpus-rulebook.md`](corpus-rulebook.md)'s. `CopyFrom` is absent from every dict shape too, a dict transplant not
  being built.
- A list's keyed menu leads with `SetAtIndex`, not `InsertAtIndex`: a caller who bracketed an index that already
  holds an element and read the menu top-down would otherwise append, which the gate ACCEPTS, and on a CTDA OR-run
  that changes what the record gates on.
- The create and nested-compose verb sets are DERIVED by subtraction from the one vocabulary, never hand-typed, and
  each subtraction throws at startup when its subtrahend is absent from that vocabulary, because a subtraction
  matching nothing would silently publish the whole set.
- The caller-facing recitals are separate compile-time consts because an attribute argument must be constant, and a
  description must CONCATENATE one rather than type the names out. The full recital's LAST token is load-bearing:
  `BulkOp.verb` glues a gloss straight onto its tail, so appending or reordering a verb moves that gloss onto a
  different verb.
- Renumbering a record is `record.Duplicate(newKey)` into a FRESH mod followed by `RemapLinks(dict)`. `RemapLinks`
  repoints outgoing references only, and the record's own FormKey setter — reachable but non-public — leaves the
  FormKey-keyed group cache stale, so it is never used.
- The identify pass is one whole-order walk per operation, never a held index, and its coverage is accounted: a
  record whose link walk throws is counted and sampled, and a plugin that could not be read THROUGH is named with
  its cause and is not counted as scanned.
- The two unscannable causes stay apart because the remedies differ — a file that would not OPEN is almost always
  another program holding it, while one that opened and then faulted part-way is not. A header read that faults
  falls THROUGH to the records, a different read that may well succeed, and the plugin is named once, for the fault
  that came first.
- An external REFERENCER is found by outgoing link and can be repointed; an external OVERRIDER is found by record
  IDENTITY, cannot be auto-repointed, and is warned about instead. The identity test runs BEFORE the link test, and
  the deleted-record skip scopes to the link walk alone, so a deleted override is still a dependent.
- A third dependent kind is read from HEADERS: a plugin declaring a transform-set plugin as a master while
  referencing and overriding none of its records. Listed only where the record walk did not already find it, dropped
  for a plugin whose record walk faulted, and opt-in because it costs one extra open per plugin and only a caller
  that RENAMES the set has anything to report.
- The light flag is set by `housecarl_esl_flag` (`LightFlag.Set`), by `create_plugin esl=true` (its default is
  false), and by `compact_plugin`, whose `esl` defaults to true on both its lanes, `in_place` included; no other lane
  sets it. `housecarl_esl_flag esl=false` clears it on a houseCARL patch. `housecarl_esl_flag` reaches only what
  `into=` reaches (a folder with the ownership marker); any other plugin is refused, pointing at xEdit's file header.
  It opens and writes the patch the way an `into=` write does (`WritePatch`, the same master re-derivation, after the
  same round-trip check), so no FormID moves. The window is the engine's (BEES `LoaderHooks.cpp`): 0x800–0xFFF, or 0x001–0xFFF for a 1.71 header that declares a master, which is why a 1.71 patch with a master and an
  own id of 0x001 flags. `LightFlag.Assess` takes Mutagen's `GetSmallMasterRange` and raises its floor: on Mutagen 0.54.4
  it gives 0x000–0xFFF for any 1.71 header, master or not, and its serializer checks only that, so Mutagen's own check
  is the looser one and never refuses a file the window admits. Setting it refuses when an own id is outside
  the window or the patch defines a worldspace; an own interior cell flags with the Engine Fixes 7.0.13 note.
- `WritePatch` refuses a light patch that, after the write, would hold an own id outside the window, on either side,
  already in the file or new (`LightWindowExceededException`, rendered whole by `SerializeFailure`), before anything is
  staged, naming `esl=false`: clearing the flag keeps every id, and the next write allocates from 0x1000. That is the
  new-patch and `into=` door only; an `in_place=` write goes through `WriteInPlace`, which has no such check.
- A successful, non-dry write whose file sits in a houseCARL-owned folder, is not light, and fits, carries the offer
  to flag it in its note (`RecordLightFlag.cs`, around each writes-area entry: apply, remove, forward, create, copy; read off the written
  file, so a read fault drops only the line, never the write).
- Allocation into an id window refuses LOUD when the source overflows it and never truncates; for an ESL compaction
  that is the light-master ceiling, the usable window being 0x800–0xFFF INCLUSIVE, 2048 ids.
- A compaction is the same plugin renumbered, so `CompactBuild` deep-copies the source's whole header onto the output
  in both lanes (#1215): flags, the HEDR version as-is (an old 0.94 or 1.70 header stays at it), author (CNAM),
  description (SNAM), overridden forms (ONAM, mapped by the renumber's `RemapLinks`), INTV and INCC. It then clears
  LOCALIZED (the output carries its strings inline), sets LIGHT from `esl` and sets NextObjectID to the floor plus the
  originating record count, moved or not; the write sets the masters and the record count. Merge does not do this: it names each donor
  header it drops instead.
- The plugin itself is renumbered and serialised whole, but everything downstream of the renumber gets only the
  records it MOVES, the map entries whose id changes (#1205): the identify pass, the referencer repoint and the
  report's count. The facegen and voice carries go by lane: in place they take the moved records only, since an
  unmoved record keeps its id and so its file paths, and whatever wins them still applies; into a new file they take
  every record the plugin defines, since the new mod folder starts empty and an unmoved NPC or voiced line would
  otherwise lose its face or voice once the original mod is disabled. A new-file copy takes the face or voice winning
  at compaction time, so a later change to the mod that won it no longer reaches the compacted plugin. A run where every originating record already sits at its compacted id
  (a re-run, or a first compaction of an already-contiguous plugin) therefore finds no referencer to refuse or
  rewrite, and in place carries nothing; it says that no id moved and, conditionally, that it does not repair an earlier
  failed repoint, and does not call itself a clean compaction. A partial move repoints only a referencer of a moved
  record. The referencer refusal says a link left on an old id may resolve to a different record of the plugin, not only dangle,
  because the renumber starts at 0x800 where the plugin's records usually already sit.
- A merge KEEPS an object id wherever it is in-window and unclaimed, donors claiming in load order, and allocates a
  fresh id only for a collision or an id below the write floor.
- A record living only in a NESTED group has no flat top-level group, so the flat renumber refuses it by name rather
  than dropping it; the structural renumber walks the source mod's structure instead, which is what keeps parentage,
  and re-files a renumbered interior cell by its NEW id.
- A cross-donor conflict on one FormKey resolves to the LOAD-ORDER WINNER and is reported per losing donor; donors
  walk in reverse load order so the winner places first, and a losing donor's nested children the winner does not
  re-list are GRAFTED into the winner's container. A structural mismatch on the winner's side, or an unrecognized
  nested block shape, THROWS into the all-or-nothing refusal — any engine fault abandons the renumber or merge with
  nothing shippable — rather than dropping a child.
- A repoint result's entry count is the size of the dict APPLIED, not the number of links rewritten, which Mutagen
  does not report.
- The in-place repoint opens the single target mutable, resolves the target's OWN declared masters to overlays and
  re-serializes over itself; a declared master that is inactive, unopenable or missing from disk is a loud refusal
  with the file untouched, because this runs only once the compacted plugin is already on disk.
- Every remap method opens at most one plugin mutable at a time and disposes its master overlays after the write, so
  the load order is never held parsed.
- An INJECTED record — carried by one donor under another plugin's FormID — originates to no donor, so it is given
  to the FIRST donor carrying it and renumbered with that donor's own records; left out of the dict it is copied at
  an identity naming a plugin the merge removes, and the write fails with a raw missing-mod fault after the whole
  merge is built. Which plugin DEFINES it is not decidable from the order, so nothing claims it.
- A donor link whose target no donor holds is refused before anything is built, and only the links that SURVIVE the
  merge are asked about: the merge keeps the load-order winner's body, so a stale reference a later donor already
  fixed must not refuse the merge.
- The merged plugin must load after its masters and AT the last donor's position, because the merge baked the donors'
  conflict outcomes in as they stood there. Positions come in 0-based from the resolver and are reported 1-based, and
  a master that is not flagged ESM can sit after the last donor — an order the advice cannot satisfy, so it is
  FLAGGED rather than an impossible slot printed.
- The placement names no other plugins: the records whose winner it decides are the overrides the donors carry at
  their MASTERS' FormIDs, which no pass in a merge enumerates, so the constraint is stated and the roster is not
  guessed at.
- A closure copy internalizes the walk's reached set with `Duplicate(newKey)` + `RemapLinks`, never field by field,
  so no field can be forgotten; allocation comes off the patch's own counter, so an EXTENDED patch keeps counting.
- Those duplicates are built in a SCRATCH mod sharing the patch's ModKey and transplanted in. That is a correctness
  step, not an optimization: the remap runs over the whole target mod and would otherwise repoint a record the caller
  had already put in an extended patch.
- After internalize and remap, any link still pointing into the bound source universe was not part of what was
  copied, and is removed by link identity with every removal named; a REQUIRED link that cannot be cleared is a loud
  refusal, because keeping it would master the plugin the artifact claims to be free of.
- Whether a link may be nulled is judged on the record model's `IFormLinkNullable<T>`, never on whether a
  `SetToNull` method exists: Mutagen's required links expose one too, so deciding by method presence writes a null
  into a required field.
- The strip is two passes and the first does not mutate — a read-only scan refuses an unclearable shape before
  anything is removed — so a refusal never leaves a half-stripped record. Nulling a link-bearing substruct takes the
  WHOLE property rather than just the offending link, and the entry is marked so the render says so.
- The attach lane writes links already mapped rather than fixing them up with a mod-wide pass, so a patch record the
  caller never named is unreachable from it. A target inside the bound universe is refused, and a target in a NESTED
  group is a typed refusal naming the shape rather than a throw rendered as an internal fault.
- An unset or empty source seed CLEARS the target's value rather than leaving it, and the clear is reported as a
  clear rather than as a no-op or a zero count. A single link that is PRESENT with FormID zero is not unset: it is
  copied as a present zero, nullable or required, and reported as one; a zero entry in a link list keeps its index
  (#1144). A seed's shape is classified once, by the walk's own classifier, so the attach and clone lanes cannot
  disagree about a field.
- The off-order link check is per lane: the attach lane asks UP FRONT, nothing stripping there, while the clone lane
  asks the ARTIFACT after the strip, and the refusal splits by cause so the remedy names something the caller did —
  their own `stop`, a record a previous call left in the patch, or an unseeded field carried across.
- The post-attach leak check is scoped to BOUND keys only: a broader "any link that does not resolve" test would also
  catch the target's pre-existing dangling reference, which is not this operation's defect.
- Asset paths are harvested from the IN-PATCH duplicates and before the serialize, the donor bodies being
  overlay-backed and released there, and an unreadable asset link is a report rather than a reason to fail a written
  copy.
- Copy passes its own walk caps, 128 records and 32 hops, by value, so a change to the walk engine's defaults does
  not move them. The reached records take new FormIDs in the walk's reached order (breadth first, seeds and list
  entries in order, a record at its first pull) off the patch's counter, from 0x800 on a fresh patch; the clone takes
  the next one after them, unless the walk reached it first.
- A walk that cycles back to the `from` record has already internalized it, so the clone reuses that copy rather
  than minting a second duplicate sharing its EditorID.
- Every closure-copy refusal returns with nothing usable written, while a post-commit read-back failure is a WARNING
  on a success: the patch is on disk by then, and mislabelling it invites a duplicate re-run.
- One complete `.esp` per call. A fresh patch by default; `extend:true` opens the existing patch and adds to it, so the
  disk file IS the accumulating state and a multi-session build survives a server restart with no server-held state.
- Originals untouched is structural on the patch lane: it only ever writes the output path the caller sandboxed, and
  every original is opened read-only as a lazy overlay.
- All-or-nothing on every lane: resolve and pre-flight collect EVERY problem, report them in the caller's edit order,
  and refuse the whole call with no file written rather than emit a partial patch.
- Phase 1 resolves every edit of one call against ONE captured view. A per-edit capture would let a freshness rebuild
  landing mid-loop resolve two edits of one call against two builds' winners — a silently MIXED patch.
- A target absent from the load order that the EXTENDED patch itself defines resolves to the patch's own settable copy.
  That consults only the named output artifact of the current authoring session, never an arbitrary un-enabled plugin;
  an override the patch merely CARRIES still resolves through the load order, so its definer must be enabled.
- A dry run stops AT the point of no return: the same resolve, pre-flight and in-memory apply the real write uses have
  already run, and the one Phase-4 hazard the halt skips — a reference to a plugin outside the serialize's resolution
  context — is re-checked by the same membership test, so a dry run never says "would apply" about a write that would
  fail. It is the real path halted, never a parallel validate-lite.
- A nested create hosts its child in the parent's DEFINING plugin's version, not the load-order winner's: the child
  lives in the parent's child group and survives the parent record losing, so the winner's fields would cost a master
  the child never needed and freeze another mod's content. The winner stays a fallback for an injected or excluded
  definer, and which copy was read is reported per record.
- Only the LAST op touching a leaf is answerable by the written file: an earlier one's reading was taken mid-sequence,
  so it is marked superseded and shown with the leaf's final state, rather than compared and wrongly reported as not
  landed.
- The dry run's unopenable-reference threshold is a MEASURED header rule, not something `set.Count > 1` states on its
  own: a header carrying ONE master writes even when that master is the unopenable plugin, because Mutagen derives the
  entry from the record's own FormKey, and a header that must be SORTED — two or more — refuses. Dropping the count
  test so that any unopenable reference refuses turns a legal write into a refusal.
- BOUND on the dry-run guarantee above: `DryRunMastersPreview` asks `resolver.IsUnopenable`, which reads the resolver's
  CURRENT snapshot, while the write lanes resolve against a pinned `IndexView` — so a rebuild between the prediction
  and the write lets the two disagree. Inherited from the method taking a resolver rather than a view; the failure mode
  is a stale prediction, never a bad write.
- That agreement about membership is also why the engine's off-order re-check is KEPT although it cannot currently
  change the arm: it is a structural invariant at one dictionary lookup, so the right behaviour is already there if
  membership ever can move under a live resolver. Not dead code to delete.
- What the per-op file compare CATCHES is content that is GONE — a container whose count moved, a leaf that held
  something and now holds nothing. It is not a judgement that the write landed: a real difference cannot be told
  reliably from a representational one ([`json-wire.md`](json-wire.md) carries that reading), and an element that
  landed but serialized with fewer fields than the caller supplied is bounded from the other end instead, by
  `WriteEngine.EmptyComposeRefusal` refusing the case where nothing was supplied at all.
- The localized classifier supplies WORDS, never the in-place outcome, which is the same for every
  shape. Its shapes are `NotLocalized`, `Unreadable` (the header was never read), `LooseComplete`,
  `LoosePartial` (a missing kind would be materialised holding empty values), `LooseWithGameDataDuplicate`,
  `BsaEmbedded` (including an archive that would not parse), `GameDataOnly` (a write beside the plugin
  would shadow, not replace), `StringsFolderUnreadable`, `ModFolderUnreadable` and `Nowhere`. The last
  three claim what houseCARL could FIND, never that the plugin has no strings.
- Every folder look has the same three answers the plugin header read has — absent, listed,
  unlistable — because "enumerated it and found nothing" and "could not enumerate it" are different
  facts, and collapsing them makes an absence claim nothing checked.

- A target record a parse-excluded plugin overrides after its winner is refused by default-lane apply and by forward (default and in-place), per edit, with `IndexView.ExcludedTouchRefusal`'s sentence: the patch would be built without that plugin's version and could undo its change. In-place apply does not refuse. Contract in docs/architecture/load-order-resolver.md, Exclusion.

- Mutagen writes a few non-nullable fields as 0-byte subrecords on a record it constructs (today MESG INAM, IDLE
  ANAM, CPTH ANAM, PACK XNAM, FSTS DATA), where vanilla always carries data. houseCARL fills none of them, since
  a default it chose would be hand-written coverage, and the gap is Mutagen's to fix; the create says so, one
  sentence per subrecord on `CreatedRecord.EmptySubrecords`, hoisted once per kind above the budgeted rows
  (`empty_subrecords` on the json wire). The write still happens.
- Membership is generated, not listed: `EmptyOnCreateProbe` (generator) creates every record type bare through the
  create door, writes it, and lists the 0-byte subrecords into `TypeSchema.EmptyOnCreate` with the fields that fill
  each. Its one data table is the vanilla 0-byte markers (NPC_ DATA, QUST NEXT, the RACE markers, SCEN HNAM, from
  Skyrim.esm); a 0-byte subrecord that is neither a marker nor filled by a field is a coverage anomaly. When Mutagen
  fixes a field the probe stops listing it and the sentence goes with no code change.
- The rule is per created record. A probed field that one of that record's own edits touches is the author's value and
  silent, an explicit empty or a value of the wrong size included; a probed field no edit of that record touched is
  reported, and in a batch the hoisted line stands while any record left it untouched. Records read from disk and
  carried (forward, copy-as-new, merge, compact, in-place re-emit) keep their bytes and carry no sentence: only
  `CreateRecords` says it.

## Pinned by
- `EslFlagTests` — the flag on an override-only, a 1.71-with-master id 0x001, and a new-interior-cell patch; the
  refusals for a 1.70 id 0x001, a worldspace and a plugin no houseCARL folder holds; the resolver's own refusal kept
  for an owned folder it cannot pick from; 2,048 ids flag, the 2,049th write refuses naming `esl=false`, the rebuild
  keeps every id and the next write lands at 0x1000; the offer on apply, create, forward, remove and copy, and none
  for a light patch, a dry run, an in-place write on a plugin houseCARL does not own, or a patch that does not fit.
- `NewFileTextEncodingTests` — under English a rename of a UTF-8 Japanese or accented plugin keeps its UTF-8 bytes,
  and a merge of a UTF-8 and a Windows-1252 donor is UTF-8 throughout (Japanese plus 1252 written, not refused);
  under Japanese a rename of a UTF-8 Japanese-only or accented plugin is UTF-8, not Shift-JIS or refused; a 1252
  rename keeps its bytes in English and Japanese, and a Korean one is UTF-8; a merge that cannot write names the merge
  with no exception type or `in_place=`; a compacted copy keeps its source's encoding; a clone, a patch over a UTF-8
  override, a forward of it and a CopyFrom of a UTF-8 name are UTF-8; a patch over a 1252 override of a UTF-8 record
  stays 1252; removing from a UTF-8 patch keeps it UTF-8; Japanese typed into a patch with no UTF-8 contributor is
  Shift-JIS under Japanese; Japanese in place into an all-ASCII plugin under English refuses. Under English, a
  localized record whose only UTF-8 text is in its French table leaves a Windows-1252 patch 1252 (#1457), each way it
  can reach one: an apply `into=` and a later write into it, one `patch=` call beside a 1252 record, a forward, a copy
  clone, a CopyFrom of its name, and a merge with a 1252 donor; a compacted copy of a localized plugin with 1252 English
  tables stays 1252; a localized plugin's lane is its English tables' (ASCII, or 1252) while its French value still
  decodes; and a patch over a localized record with UTF-8 English tables is UTF-8.
- `EmptyOnCreateTests` — each of the five probed fields written at 0 bytes and named by a bare create (text and json);
  a Message upsert-replace and a Message create editing an unrelated field still name INAM; an explicit empty and an
  author value silent; a batch of one type says the line once, and a row cut keeps it (text and json); vanilla
  markers, GLOB / GMST / interior cell / nested creates silent; forward, merge and compact carry a 4-byte INAM
  unchanged; the probe reaches every record type with no anomaly and lists exactly the class with each member's fields.
- `InPlaceGuardContractTests` — the `in_place`⇔`target=` contract and the `into=` / `patch=` exclusion on the edit,
  create and remove lanes, and a target that is not an active plugin refused; `ForwardFromPluginTests`'
  `TheInPlaceContractIsRefusedByNameOnTheForwardLane` for the forward lane's three halves.
- `InPlaceGuardConsentTests` — the handshake refuses, then writes under `acknowledge=true`, does not re-prompt,
  persists, and one acknowledgement covers the edit and remove lanes; a refused in-place write spends no consent on
  any of the four lanes, one that lands records it, and the prompt states when it stops and keeps its file claim
  direction-neutral.
- `InPlaceGuardMarkerTests` — the marker is stamped, `generated=true` is not, a later `into=` on that folder is
  still refused, and the create and remove lanes ride the same acknowledgement and marker.
- `InPlaceGuardLocalizedPreflightTests` — the localized pre-flight answers before consent in each lane's own words,
  no consent spent, on the real call and the dry run alike; `InPlaceGuardEditTests` / `InPlaceGuardRemoveTests` —
  the write's own refusal of a localized target, file untouched and nothing staged.
- `ApplyGuardTransportTests` — the APPLY lane's render carries the epoch on both transports, on success, on a json refusal
  and on the consent prompt; `DegradedOrderMarkerTests.TheWriteLaneCarriesTheClauseBesideItsStamp` renders a DRY RUN
  and asserts the degraded clause that rides beside the stamp. The other three record lanes are unpinned for it.
- `WriteEditLineSourceTests.ThePerEditLinePrintsTheFileValueNotTheAppliedOne`,
  `…AnOpTheFileCouldNotAnswerForIsNotCheckedRatherThanTheAppliedValue`,
  `…ARecordMissingFromTheWrittenFileIsSaidOutright` and `…AFailedWalkIsNotCheckedRatherThanAVerdict` — the W0 rule's
  four readings.
- `OpaqueBytesVerifyTests.TheVerifySentenceNamesTheOpaqueFieldItReReadAsBytesOnly` — the opaque-leaf caveat.
- `InPlaceRoundTripTests` — the #961 subrecord order refuses the in-place apply and its dry run, create, remove and
  forward, and apply, create, forward and remove on `into=`, each naming `MOD2, MO2T, MOD4, MO4T` with the file
  byte-identical; removing or forwarding over that record itself writes; create's spec error comes before the check;
  the standard order writes, keeps the male models and renders `RoundTripChecked`; a `BODT` record writes (the rename);
  each of the four allowed losses writes, and a loss outside their conditions (an `INAM` with IsSnow set, a `PHWT` tail with a value) still refuses; a subrecord grown past
  its length refuses; a file the check cannot read or parse is refused in the check's own words; a target linking an
  inactive plugin still gets the lane's "NOT active" sentence; and
  `TheParserStillReadsTheReproductionWithoutTheMaleModels` pins Mutagen 0.54.4's read of that order.
  `CompactRoundTripTests` — an in-place compact of such a target, and a repoint of such a referencer, refused with
  every file byte-identical; the unacknowledged compact asks for consent without the check; a copy `into=` such a
  patch refused.
- `WriteSurfaceTwinParityTests` — every `WriteSentences` const decides and still states its declared phrases, every `Twins`
  member is rendered by both lanes, and every outer `[MustState]` sentence reaches a render.
- `FormIdFloorWorkflowTests` — the 0x800 floor before an allocation and the in-memory counter persisted verbatim by the
  serialize.
- `AtomicCommitGuardTests` — the staged commit lands a fresh file, replaces an existing one
  byte-exact, and throws with the prior target intact when the source is missing or the target is held.
- `LocalizedWriteShapeTests`, `LocalizedInPlaceRefusalTests` and `LocalizedUnclassifiableDestinationTests` — the
  in-place refusal over every arrangement, each named accurately and ending on no lane clause, the plugin and its
  tables byte-untouched, and a destination that cannot be classified refusing rather than reading as not-localized.
- `NullArmSerializeTests` — a composed record missing a required arm surfaces as the named null-arm refusal, bare or
  aggregate-wrapped, with nothing on disk.
- `GenderedNavReadTests`, `GenderedNavWriteTests`, `GenderedNavRefusalTests` and `GenderedArmShapeTests` — the
  `[0]` / `[1]` alias navigates and writes an absent pair or arm back through the named-hop setter, off the mapping
  the read render shares.
- `InsertAtIndexApplyTests` and `InsertAtIndexSerializeTests` — insert's append-inclusive bound, and a tail that
  keeps the same objects in the same order through a real serialize and re-read.
- `FlagsBitVerbGateTests` and `FlagsBitVerbApplyTests` — a flags `Add` / `Remove` flips one bit and preserves every
  unlisted one, gate and apply keyed off the same test.
- `FormLinkRemoveTests` — `Remove` clears a nullable FormLink instead of throwing, and fails loud on a required
  one when pre-flight is bypassed.
- `NullableLinkRemoveTests` — on a written file, a `Remove`d nullable link has no subrecord and a `Set "0"` one has
  a zero subrecord, the apply echo reads each back, `info_order` places them last and first, and a copy keeps the
  source's shape, through `CopyFrom` and through the `copy target=` seed lane, single links and link lists alike.
- `SubclassRemoveTests` — `RemovalTypeFor` routes the typed remove through the flat group's `T`, so a record whose
  concrete class is a subclass of it is really removed rather than silently skipped.
- `UpsertCreateTests` (RERUN / OVERRIDE / CROSS-TYPE / DUP) — the replace at a stable FormKey, every replace surfaced
  on the outcome rather than silently, and the three collisions refused loud with the file untouched.
- `AbstractGroupCreateTests` (G1 / G2) — a concrete arm of either abstract group creates, keyed off the
  runtime hierarchy rather than a per-type case.
- `NestedCreateSlotTests`, `CoordCellCreateTests` and `CreateInteriorCellTests` — the modeled-slot nested create,
  and the coordinate-keyed cell routes. `CoordCellCreateTests` creates through `CreateRecords` and re-opens the
  written file for both the exterior and the interior route; `CreateInteriorCellTests` builds the interior cell in
  memory with `WriteEngine.AddInteriorCell`.
- `OwnedChildLifecycleTests.EveryChildBearingPropertyIsASlotCreateCanNameOrACoordinateRouteItNames` — every
  child-bearing property the reflected set answers is a slot create can name or a coordinate route it names.
- `ApplyGuardVerifyTests.AnEmptyComposeIsRefusedBeforeTheFileIsTouched` — a compose given no fields is refused as
  having no serializable content.
- `CoerceAuditTests` — every writable scalar, enum, value, formlink and coercible-element leaf in the corpus resolves to
  a coercible type; `CoerceSampleTests` — each value-type rule builds an instance assignable to its target.
- `CompactRepointReferencerTests`, the REPOINT-MIXED tests — both refusals split on the shape `LocalizedAmong`
  returns, rendered on the real renderers. They do not pin the fail-closed half:
  `AHeldReferencerIsDroppedByTheIdentifyPassBeforeThePreflight` shows a held referencer never reaches the
  pre-flight, because the identify pass drops it first, so that half is unpinned.
- `FreshnessCaptureTests.OneMultiEditWrite_ResolvesEveryEditAgainstOneBuild` — one call's patch carries ONE build's bodies. The two captures agreeing about
  membership is not separately pinned.
- `RemedyVerbsAgreementTests` (population / routes / agreement) and `RemedyVerbsSiteTests` (sites) — the shape-indexed verb table: every shape's
  corpus population stated out loud, the schema and runtime routes agreeing on every collection field, the measured
  accept-and-refuse sweep through the real gate in both directions, and each consuming message carrying this
  cardinality's verbs and not the other's.
- `RemedyVerbsSiteTests.TheBracketRemedyNamesSetAtIndexBeforeInsertAtIndex` — the bracketed-leaf remedy names `SetAtIndex` before
  `InsertAtIndex`, asserted as a POSITION comparison so a reorder of the table fails it where membership would not;
  `ElementRefusalRemedyTests.AListElementRemedyNamesOnlyVerbsThatTakeTheKeyItPrinted` asserts the same ordering on
  the rendered remedy, beside the keyless `Add` being withheld.
- `ApplyGuardZipTests` — the copy zip: a bundle copied BETWEEN records, the zip composing with `ops=` in one call,
  and a bad FormID in an assignment refused NAMING THE ASSIGNMENT rather than a phantom `ops[2]` the caller never
  wrote, which is the caller's-own-spelling half.
- `WriteSurfaceTransportTests`, `WriteSurfaceInPlaceTransportTests` and `WriteSurfaceReportRenderTests` — the
  `lane` value names the lane the CALL asked for on an `into=` refusal and on an in-place consent prompt as much as
  on a success, and is spelled the same on apply / create / remove / forward; the lane-aware truncation remedy on
  `into=` (the plain re-issue), on the default lane (a SECOND patch mod) and on `in_place=` (a READ, never
  re-serializing the caller's original); `write_seq`'s `patch=`/`into=` pair refused BY NAME on both transports,
  and its absent epoch stated with its reason on both.
- `WriteReadbackFromFileTests.ThePerEditLineMatchesAFreshReadOfTheFile` and `TheJsonOpCarriesTheFilesOwnReading` —
  the verify ran and rendered its compact per-op clause with no `full_readback=true` passed; `ApplyGuardVerifyTests`
  drives the same clause off the written file on the in-place lane, which is the forced half.
- `DryRunGuardPatchLaneTests` and `DryRunGuardForwardTests` (the former `dry-run-guard` RENDER HONESTY arm) — a dry
  outcome leads with DRY RUN and nothing-written and never reads like a write, with the `full_readback` dump labelled
  as the IN-MEMORY preview.
- `PatchIntoLaneRefusalTests` — compile_script, decompile_script, copy, nif_set and place refuse `patch=` beside
  `into=` with no folder cut (place in both formats), compile and decompile with `out_path=` state the ignored pair
  instead of refusing, a blank `patch=` or `into=` on copy is no name so `new_editorid=` names the patch, and nif_set
  with `in_place=` reports `into=` beside `in_place=`; `PatchArtifactCollisionTests` holds the same refusal on
  bsa_repack through the resolver, and `ApplyGuardLaneTests` on apply.
- `SeqWriteToolLaneTests` and `SeqWriteUnchangedTests` (the former `seq-write-guard` arms TOOL-LANE and UNCHANGED /
  -DIFFERS / RENDER-UNCHANGED / JSON-UNCHANGED) — `out_path=` wins
  over `patch=`/`into=` with the ignored lane STATED, and a byte-identical destination is left alone and renders as
  its own state on both transports while a stale one is rewritten.
- `DescriptionVocabularyScanTests` (the former `description-vocab-guard` arms) INV4-HOMES / INV4-CREATEHOMES /
  INV4-COMPOSEHOMES — each verb list and its recital agree with each other and with a vocabulary written
  independently in the test, which is what lets the derived subtractions fail; INV4-MARK — the recital marks exactly
  one verb as the default; INV4-TAILGLOSS — the verb the recital ends with is the one the glued gloss describes.
- `RemapFlatRenumberTests` (the former `remap-wave1-guard` arms HAPPY / CAPACITY / NESTED) — the whole compact proven on disk (records renumbered into the
  ESL window, an internal reference repointed, the identify pass finding the external referencer and not the donor,
  the in-place repoint rewriting it), the window-overflow refusal, and the flat renumber's nested-only refusal.
- `RemapNestedCompactTests` (the former `remap-wave2-compact-guard` arms NESTED / EXTERNAL) — the structural renumber keeping every nesting shape
  (cell→placed, worldspace→exterior cell→placed, topic→INFO) with internal references repointed, and the
  identify-plus-repoint half over it.
- `MergeServiceCombineTests` (the former `merge-service-guard` arms MERGE / WINNER / GRAFT) — the first donor's ids
  kept, a later donor's collision renumbered, the cross-donor reference repointed, conflicts resolved to the
  load-order winner and reported with winner and loser named, and the losing donor's un-relisted INFO grafted into the
  winning topic; `MergeServiceRenameTests` (arm HEADER) — the light, master and header-text notes keyed on what the
  donors carried; `MergeServiceDeclarerTests` (arm DECLARER) — a declarer-only dependent reaching the rendered report.
- `CompactHeaderTests` — an ESM-flagged plugin with author, description, ONAM (a self entry mapped), INTV, INCC and
  HEDR 1.70 keeps all of them and gets the compaction's own NextObjectID, in place and into a new plugin; a second
  compaction moves nothing, neither refuses nor rewrites the referencer, and its report says so with no renumber count
  or clean line; a partial move repoints only a referencer of a moved record; the referencer refusal no longer claims
  the old ids cease to exist.
- `CompactOverriderDetectTests` — an overrider is a warn that lets the compaction succeed
  while a referencer is refused and named, the contrast that holds the two apart.
- `MasterDeclarerScanTests.ADeclarerOnlyDependentIsFoundAndNamed`, `AReferencerIsNotAlsoListedAsADeclarer`,
  `APluginThePassCouldNotReadIsNotCalledADeclarer`, `APluginDeclaringAMasterOutsideTheTransformSetIsNotADeclarer` and
  `ACorruptMasterTableReadsTheSameForBothCallers` — the declarer category's exclusions and the header-fault reading.
- `IdentifyScanCoverageTests.AReferencerLockedAfterTheIndexWasBuiltIsReportedUnscannable` and
  `TheReportSaysAnUnreadablePluginCouldNotBeOpened` — a plugin that could not be read through is named with its
  cause; `InPlaceCompactRefusesWhenAReferencerCouldNotBeRead` — what that gap costs the caller.
- `MergeInjectedRecordTests.AnInjectedRecordCarriedByADonorIsRenumberedIntoTheOutput` and
  `APluginOutsideTheMergeCarryingTheSameInjectedRecordIsWarnedAboutByName` — the injected-record rule and its posture
  toward a plugin outside the merge; `ADonorReferenceNoDonorHoldsIsRefusedBeforeAnythingIsBuilt`,
  `AStaleReferenceALaterDonorAlreadyFixedDoesNotRefuseTheMerge` and
  `ADeletedRecordsStaleReferenceDoesNotRefuseTheMerge` — the unremappable-link refusal and the two links it does not
  ask about.
- `MergeSitingTests.PositionsComeInZeroBasedAndComeBackOneBased` and `AMasterBelowTheLastDonorIsFlagged` — the
  placement derivation itself; `MergePlacementTests.ThePlacementParagraphGivesTheDonorRangeAndTheSlot`,
  `…NamesTheLastMasterAndItsPosition`, `…ClaimsNoWinnerOverARenumberedRecord` (the paragraph names the donors'
  overrides at their masters' FormIDs and no roster) and `ASingleDonorGetsItsOwnPositionAndClaimsNothingAboutAnInterval`
  — the rendered paragraph.
- `ClosureCopyInternalizeTests`, `ClosureCopyStripTests`, `ClosureCopyLeakTests` and `ClosureCopyAttachTests` —
  fresh keys off the patch's own counter with an extended patch still counting, the scratch-mod step (a record the
  caller already put in the patch survives untouched, and the arm fails if the step is removed), nullability judged
  on the record model's interface, the required-link refusal checkable in both directions, a surviving bound link
  being a leak while a pre-existing dangling one is not, the walk's arm attribution surviving into the report, and attach setting the internalized keys and refusing a target inside the source.
- `CopyServiceLaneTests`, `CopyServiceBoundUniverseTests` and `CopyServiceRefusalTests` — the closure copy wired
  through the service over a disabled donor: attach and clone written and read back, an in-patch target on an
  extended patch, every named arm binding, a base-game donor rendered as a transplant, the off-order refusal split
  by cause, the post-attach leak check, an unset seed cleared on disk, and the asset paths reported.
- `CopyEndToEndTests` — the closure copy through `housecarl_copy`: its four walk refusals (a source miss and a source
  fault, at `from` and inside the walk) each leaving the world unchanged, copy's own caps of 128 and 32 from both
  sides, the reached order and FormID map in the answer and the written patch, and a walk that cycles back to `from`.
- The seam `FreshnessCaptureTests.OneMultiEditWrite_ResolvesEveryEditAgainstOneBuild` parks the write on is `WritePatchBuilder.InsidePhase1ResolveForGuard`,
  which is why that flip is staged rather than timed and no runner can be too fast to land it inside the resolve loop.
  The field has no product caller.
- `ExcludedMasterWriteTests` — the unopenable-reference threshold, pinned BOTH ways on BOTH lanes: a one-master header
  WRITES and a two-master header REFUSES naming the unopenable plugin and its remedy, on the patch lane and on the
  in-place lane, with the dry run predicting the real call's refusal verbatim and still predicting success for a write
  that does not reference it.
- `LocalizedStringsSourceTests` / `LocalizedModFolderUnreadableTests` / `StatusLocalizedLookupTests`,
  and `StringsResolveProbe` / `StringsDecisionGuardTests` / `LocalizedShapeSweep` — the shapes and the
  three-answer folder reads.

## Where
The writes area is one class, `RecordWrites`, across `RecordWrites.cs`, `RecordCopy.cs`, `RecordCreates.cs`,
`RecordReshape.cs` and `WriteMappers.cs`. The head builds it over itself (`IWriteHost`, declared at the top of
`RecordWrites.cs`) and the `OutputLocations` instance, and reaches it through one-line delegators
([`load-order-service.md`](load-order-service.md)).
- `src/housecarl-mcp/RecordWrites.cs` — among others: `ApplyEdits`, `RemoveRecords`, `ForwardRecords` and their
  `…InPlace` branches, the shared in-place seams (`ResolveActivePluginPath`, `InPlaceHandshakeText`,
  `MergeEditedInPlaceMarker`, `SeqStaleInPlaceNote`), the
  copy-from and off-order-forward sources (`PrepareCopyFromSources`, `ResolveOffOrderForwardSource`,
  `RespellActiveCopySourcePaths`), `ResolveOutputPath`, and small helpers such as `SoleEspInFolder`,
  `RemoveFolderCreatedThisCall`, `IsUnderModsDir` and `JoinNotes`.
- `src/housecarl-mcp/RecordCopy.cs` — the closure copy, among others: `BuildSourceChain`, `CopyClosure`.
- `src/housecarl-mcp/RecordCreates.cs` — among others: `CreateRecordsBatch`, `BuildCreateSpec`, `CommitCreate`,
  `CommitCreateInPlace`, the post-write `EnrichWith*` checks.
- `src/housecarl-mcp/RecordReshape.cs` — the plugin-level lanes, among others: `CreatePlugin`, `CompactPlugin`
  (which overwrites inside its own lane), `MergePlugins`, and the blocked-referencer helpers (`BlockedReferencer*`).
- `src/housecarl-mcp/InPlaceConsent.cs` — `InPlaceConsent`, the in-place consent the write lanes and `nif_set` share
  through `ILoadOrderHost`: `IsAcknowledged`, `Persist`, `ParentUnwritable`, `HandshakeLead`.
- `src/housecarl-mcp/WriteMappers.cs` — the wire mappers, among others: `MapEdit`, `MapCreateEdit`, `MapStruct`,
  `MapComposes`, `MapFromPlugin`, `SplitPath`.
- `src/housecarl-mcp/WriteSentences.cs` — the catalogue, `WriteSentences.Twins`, and the `[MustState]` /
  `[NoClaims]` attributes.
- `src/housecarl-core/WriteEngine.cs` — the reflection-driven engine underneath every lane: the patch-mod lifecycle
  (`GenericGetOrAddAsOverride`, `NestedGetOrAddAsOverride`, `EnumerateFlatGroups`, `RemovalTypeFor`, `SeekTypeFor`),
  create (`CanCreateType`, `GenericAddNew`, `GenericUpsertNew`, `NestedAddNew`, `AddExteriorCell`, `AddInteriorCell`,
  `EnsureFormIdFloor`), the child-group carry (`CaptureChildGroup`, `RestoreChildGroup`, `ChildBearingProperties`),
  the serialize (`WritePatch`, `WriteInPlace`, `WriteMerged`, `SerializeNew`, `SerializeInPlace`, `CommitStagedPatch`,
  `RootNullArm`, `PluginIsLocalized`), path
  navigation and the verbs (`ApplyVerb`, `ApplyScalarVerb`, `ApplyListVerb`, `ApplyDictVerb`, `BuildStruct`,
  `StepIntoElement`, `SetFloi`, `CopyField`), the coercion family (`Coerce` / `CanCoerce` and the `Try*` rules), the
  refusal types (`ExpectedApplyRejectionException`, `MalformedTargetDataException`, `NullArmSerializeException`,
  `CompositionRequiredException`, `LocalizedTargetUnsupportedException`), and the `patch` / `show` /
  `condition-patch` dev harnesses.
- Tools: `housecarl_apply`, `housecarl_create`, `housecarl_remove`, `housecarl_forward`, `housecarl_copy`,
  `housecarl_compact_plugin`, `housecarl_merge_plugins`, `housecarl_create_plugin`, `housecarl_esl_flag`.
- `src/housecarl-core/WriteVerbs.cs` — the write-verb vocabulary, `CollectionShape`, `WriteVerbs.On` and the purpose
  filters (`HowToPlace`, `HowToPlaceOne`, `HowToPlaceOneAt`, `HowToAddress`), plus the two routes to a shape
  (`OfField`, `OfRuntimeType` / `OfElement`).
- `src/housecarl-core/RemapEngine.cs` — the shared foundation under compact and merge:
  `IdentifyExternalReferencers`, `BuildSequentialRemap` / `BuildMergeRemap`, `RenumberRecordsInto` /
  `RenumberModInto`, `MergeModsInto` with its graft helpers, `LocalizedAmong` and `RepointInPlace`.
- `src/housecarl-core/ClosureCopy.cs` — `Internalize`, `StripBoundLinks`, `AttachSeedFields`, `FindBoundLeak` and
  `BuildAndWrite`, behind `housecarl_copy`; the walk that feeds it is
  [`walk-and-reverse.md`](walk-and-reverse.md)'s.
- `src/housecarl-core/MergeInjection.cs` (`Renumberable`, `UnremappableLink`) and
  `src/housecarl-core/MergeLoadPosition.cs` (`Derive`, `MergeSiting`) — the two merge pre-flights.
- The tool fronts: `src/housecarl-mcp/ApplyTools.cs`, `CreateTools.cs`, `ForwardTools.cs` and `RemoveTools.cs` —
  argument reading and the lane and transport gates.
- `src/housecarl-mcp/WriteTools.cs` — the three plugin-level tools (`housecarl_create_plugin`,
  `housecarl_compact_plugin`, `housecarl_merge_plugins`), plus the retired 1.x wire DTOs (`BulkOp`, `CreateOp`,
  `StructInput`, `NestedSet`).
- `src/housecarl-mcp/WriteTextRender.cs` — the other half of `static partial class WriteTools`: every write
  tool's text render (every `Render*`), the readback and report appenders, the remedy and read-back helpers the json
  render in `JsonWire.cs` shares, and `CreateRootFailures`, at the same `WriteTools.` addresses.
- `src/housecarl-core/WritePatchBuilder.cs` — the core half: `Apply` / `ApplyInPlace`, `CreateRecords` /
  `CreateRecordsInPlace`, `RemoveRecords` / `RemoveRecordsInPlace`, `ForwardRecords` / `ForwardRecordsInPlace`,
  `CreatePlugin`, `CompactBuild` and `MergeBuild`. The four record lanes — apply, create, remove, forward — are the
  ones that split a `…Core` body, so the one captured build's fingerprint stamps every one of THEIR outcomes from a
  single place; `CreatePlugin`, `CompactBuild` and `MergeBuild` have no such split and their results carry no stamp at
  all. Plus the shared seams: `LinkTypeLookup`, `ResolveForwardSources`,
  `SyncEditedTopicMarkers`, `DryRunMastersPreview`, `MasterGrowNote`, `SerializeFailure`, `ReadBackInFull`,
  `VerifyLandedAgainstFile` and `VerifyCreatedAgainstFile`.
- `src/housecarl-core/LocalizedStrings.cs` — the strings-shape classifier, whose localized language set is Mutagen's
  `Language` enum; the write lanes' pre-flights call
  `LocalizedStrings.RefusalFor`.
