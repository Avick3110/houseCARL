---
updated: 2026-10-11
covers: [src/housecarl-core/FieldPredicate.cs, src/housecarl-core/ContainmentIndex.cs]
---
# Select and walk

## What it is

The selection half of the tool surface: the `where=` value predicate, and the two edge kinds it and the
walk construct travel (the form link, and containment). The closure walk and its ordered source
universe, and the whole-order reverse index behind an unbounded `references=`, are
`docs/architecture/walk-and-reverse.md`. The deep field comparison behind the conflict tree is
`docs/architecture/read-engine.md`, and the localized-strings classifier that decides what a refusal
may say about a plugin's text is `docs/architecture/write-path.md`.

Nothing here carries a record-type vocabulary. The predicate extracts through the read engine's own
path walk, and containment comes off Mutagen's context walk.

## Contracts

- A filterable path is exactly a readable path: the predicate pulls each candidate's value through
  `ReadEngine.ReadLeaf`, and the comparison vocabulary is the token forms that walk emits — enum
  name, invariant numeric round-trip, `True`/`False`, `XXXXXX:Plugin.esp` — read per leaf kind (below).
- An `=`, `!=`, `in` or `not in` literal is read by the kind of leaf the schema says the path ends on,
  decided once at plan time (`LeafRefusal`), so the same text is never silently false on one kind and
  meant on another (#1464). An integer leaf (`byte` to `ulong`, and `[*count]`) takes a whole decimal
  number in its range, compared by value as today (`10.0` and `1e1` are 10; `1.5`, `NaN` and `300` on a
  `byte` are refused), or `0x` hex, which is the leaf's bits at its own width (`LeafRead.IntBits`, the same
  bits `has` tests): `MajorRecordFlagsRaw = 0x80000400` matches the records that read `-2147482624`,
  and hex wider than the field or signed (`-0x4`) is refused. A float leaf takes a decimal number, a link
  leaf (a form link or a `FormKey`) `XXXXXX:Plugin.esp` or a runtime FormID, an enum or `[Flags]` leaf
  its names or a whole number (below), and a string, `bool` or other value leaf any text (`Name = 0x4`
  is a text compare). A leaf the schema cannot type (a path ending on raw bytes or `Object`, or a step
  below one) and a condition target, which holds a FormID or an index, take any text but a runtime
  FormID the order cannot resolve. They keep the token compare, except that `0x` hex matches by bits
  where the read carries an integer's bits (a raw-bytes element such as `Unknown2[0]`); a condition
  target's read carries none. A literal no leaf in scope can hold refuses the call with what each kind
  takes; with several kinds in scope (an untyped scan, or several `types=`) it refuses only when none
  reads it, and each leaf compares by its own kind. A bare
  runtime FormID is resolved at parse, but one that does not resolve is refused only at plan and only
  when a link or can't-tell leaf is in scope and no other leaf reads it, so an eight-digit number on an
  integer field (`Value = 90000000`) is a number. Range ops still refuse hex at parse.
- The operators: `=` and `!=` compare across that whole token vocabulary; `>` `>=` `<` `<=` are
  numeric-only; `contains` and `startswith` are case-insensitive substring and prefix; `has`,
  `has_any` and `has_none` are BITWISE set-tests over a `[Flags]` enum or plain integer leaf — every
  bit of the operand set, at least one set, none set — on the leaf's bits at its own width, which
  `ReadEngine.EmitToken` carries beside the token (`LeafRead.IntBits`), so a signed leaf holding a
  negative value (`MajorRecordFlagsRaw` with bit 31 set reads `-2147482624`) is tested on its bits
  and an operand bit above the width is never set. Only a `[Flags]` enum and an integer primitive
  (`byte` to `ulong`) carry bits; every other leaf is refused, a string (even one of digits), a
  float, a `bool` and a non-`[Flags]` enum included, and `[*count]` is refused at plan time. They
  express what `=` (exact value) and the range ops cannot, and their operand is a bit value or a
  flag name, or several split the way an `in` list splits with the flags decode's `|` as a
  separator too (`[Body, Hands]` = `Body, Hands` = `Body | Hands`), and the decode's `slotNN`
  (biped) or `bitN` token for an unnamed bit; `=` and `!=` on a flags leaf resolve the same
  spellings, once per operand and enum. On `SkyrimMajorRecordFlags` of a record type with its own
  `MajorFlag`, `has`, `=`, `!=`, `in` and `not in` all take the read's
  vocabulary: that type's own names first, then the generic header names for the bits those leave
  unnamed (`GLOB … = Constant | CantWait`). A literal no type in scope can name (a typo, or
  `STAT … = NotPlayable`, a generic name the type renames) is refused at plan time under `=`, `!=`,
  `in` and `not in`, with a did-you-mean and what to try: one type's own names and `MajorFlags` (and the generic names
  when a type with no `MajorFlag` of its own is in scope), or under several such types a bit value,
  `MajorFlags` and listing one type alone in `types=` to see its names.
  `has`, `has_any` and `has_none` refuse such a literal when they read the first record, with no
  did-you-mean: with the type's own names and `MajorFlags` when that record's type has a `MajorFlag`
  of its own, with the generic sentence ("is not a bit value or a valid `<enum>` flag name") otherwise. Known limit:
  on a multi-type `types=` or an untyped (`plugins=`, `formids=`) scope, any literal one type in scope
  can name and another cannot (a generic name one type renames, or one type's own name) passes plan
  time; `has`, `has_any` and `has_none` then refuse the call at the first record of a type that cannot
  name it, while `=`/`in` are false there and `!=`/`not in` true, with no note. On a list or dict path the
  has-family refuses the call from the schema, before any record is read:
  a form-link list with form operands gets the list members' own spelling (`Keywords[*none] in [X]`),
  other form links a `->` step (`Keywords->editorid = X`), a dict one entry, any other list the
  scalar sub-path advice (`Factions[*any].<field> has 1`); the display's spaced `slot 32` is refused naming `slot32`; `exists` and `missing` take no
  operand; `in` and `not in` take a list. A leading `not` negates a string operator only.
- On an enum leaf the schema names, a `=`, `!=`, `in` or `not in` literal that is neither a whole number (compared to
  the enum's underlying value) nor one of that enum's names (a comma list only on a `[Flags]` enum) refuses the call at
  plan time with a "did you mean", when every enum the path can end on rejects it; a `->` right side is checked over
  the target types that carry the field. The header leaf is checked in each record type's vocabulary above, so a
  literal one type in `types=` holds still passes.
- Whether a path names a field is decided from the generated schema before any record is read (#1160),
  by `SchemaPathWalk`: one walk over each side of a term that carries the SET of types a step can be on —
  struct fields, list elements, dict values, every arm of a union, `.Male`/`.Female` and `[0]`/`[1]` on a
  gendered field, the records that can contain the type for `*parent`, and for `->` the link's declared
  targets (an aspect interface by `IsAssignableFrom`, an any-record link or a struct left side as all
  record types). A step below a `value`, scalar or enum field (`EditorID.Length`), or below a link
  (`Race.FormKey`, `Items[*any].IsNull`), is judged by reflection on its CLR type; `Object` and raw
  bytes are can't-tell and pass, and so is an integer key on raw bytes (`Unknown2[0]`). A path that names no field on any type it can be on, a quantifier on a
  step that is not a list, a bracket key a list can never take, a dotted step through a list, or a value
  operator on a list or dict leaf refuses the call, with the case slip or nearest name. With several
  `types=`, a type that lacks the path gets one fixed note (`'ArmorRating' is not a field of Weapon; no
  Weapon can match`) and is not scanned; the call refuses only when no listed type has the path. With
  no `types=` the walk runs over every record type, refusing a path on none, and each record class is
  judged the first time the scan meets it: a class lacking the path is skipped with no note of its own,
  and one sentence says so only when no class the scan met carries the path, or, for several
  predicates, when no class met carries all of them. A pseudo right side of `->` (`editorid`,
  `formid`) walks only its `*parent` hops. The schema and the read
  walk carry the same members, bar a named list of class-only drops: `SchemaWalkAgreementTests` holds
  them to it.
- `editorid` reads the record's EditorID off the early EDID subrecord, never a reflection walk, so it
  answers on a record whose deep body Mutagen cannot parse. `winner` is the PROVENANCE term — which
  plugin wins the record, not its content — evaluated through the scan's bound resolution, so naming
  it forces winner resolution over the whole scanned scope.
- A term starting `spid reaches ` or `kid reaches ` is not a field predicate: `ReachTerm.Split` takes it off the list
  before `FieldPredicateSet.Parse`, the rest of the entry being one distributor line, and the scan intersects the
  records it says yes to ([`record-reach.md`](record-reach.md)). Every other term parses exactly as before.
- A membership list separates on commas and newlines ONLY, never a bare space, because a plugin
  filename can legally contain one; brackets and quotes are stripped per token, so a pasted JSON
  array parses as written. `@<absolute path>` reads a list FILE, and when that file is a result
  ARTIFACT its identity column IS the list and carries an epoch obligation the consuming scan checks
  against its own captured build, refusing loud on a mismatch and naming both epochs.
- A predicate never returns a silently wrong answer: every candidate that produced no value is
  accounted per cause (no containing record, container, read fault, unresolved link target, a member
  the plan passed but the read walk did not find on the record, genuinely unset), and a numeric operator on a
  non-numeric field is a named `FatalError` on the first value-bearing candidate. A step into an
  element the record does not carry (a null gendered arm such as a male-only addon's `WorldModel[1]`,
  an absent list, dict key, or an index past the end) is unset, never a read fault (#1071). A read
  past a list's end prints `(absent: list has N element(s))`, and `CopyFrom` names the source's
  missing value.
- A bracket key a list can never take (a word such as `Conditions[any]`, a negative index, a `*` key
  on an indexing walk, a gendered index other than 0 or 1) is a wrong path, never a read fault
  (`PathKeyShapeException`). A scan refuses it from the schema before any record is read. Only the
  `where=` refusal adds the star hint (`Conditions[*any]`); other read lanes print the plain note.
- The value operators take scalar-leaf paths only. `exists`/`missing` are the exception that matches
  a carried substruct or non-empty list; `in`/`not in` on `formid` test identity and read no body.
- `exists`/`missing` read a PRESENT subrecord carrying FormID zero as PRESENT rather than absent, so
  `missing:PreviousDialog` never matches a head-marked INFO (#697). An empty modeled list or dict is
  absent; a carried substruct is present; a no-such-field or a read fault matches neither operator.
- The accounting is loud or soft by ratio. No readable value on ANY candidate is a LOUD line saying
  the zero is not a confirmed nothing-matches; no value on MORE THAN HALF of them is a soft note; and
  a read FAULT on any candidate is said whatever the ratio, because those records could not be judged
  at all and passing them off as non-matches is the silently degraded answer.
- An `editorid in` or `formid in` term on the candidate itself (no `->` side, no `*parent` hop)
  names the members that have no record in the selection, in list order and as the caller typed them
  (#1092). The selection is the records the scan's selectors let through: `types=`, `plugins=` (on a
  scoped scan, the highest-loading copy only), `formids=`, `editorid_contains=`, `references=` /
  `references_none=`, `conflicts_only=`, `defined_in=`, or the `source=` file of an off-order scan.
  Other `where` terms never exclude a member: a record they drop, a deleted one under a body term
  included, still counts as matched. When the scan could not judge everything (a plugin the build could
  not load or the scan could not read, a record it could not scan), the note says that cause and that a
  record may exist, instead of "have no record". The text note and json `unmatched` name the first
  `UnmatchedShown`; the note counts the rest ("and N more"), pointing at `to_file=`, or at the manifest
  when one was written. A manifest's `notes` carries the whole list.
- A predicate set whose every term is header-only — `editorid`, `winner`, `formid` membership, or a
  side led by a `*parent` hop — must still see DELETED records. A deleted record has no live body for
  a content filter, but its EditorID, its winner resolution and its containing record are real facts,
  which is what keeps a patch-deleted placed reference in the results of
  `where=["*parent.EditorID = SomeCell"]`, the crash-log lookup that step exists for.
- The near-miss hint fires only on a zero-row scan whose predicate set is nothing but one exact,
  un-negated `editorid =` term read on the candidate itself. With a second term ANDed in the zero has
  another candidate cause, so the hint would assert one it has not established.
- A scan row's EditorID is the copy `where=` judged (`CrossQueryOutcome.Named`), whichever pole
  `fields_source=` / `where_source=` displays; the fields, a projected `EditorID` among them, are the
  display pole's. Summary rows already carry the judged copy. An in-order `source=` scan scans the
  pole's plugin, so its rows carry the pole's copy, or the winner's under `where_source="winner"`.
- A `plugins=`-scoped zero under the default `where_source=` whose `where=` has any term on the
  candidate's own EditorID (any operator, negated or not; `FieldPredicateSet.ReadsOwnEditorId`) carries
  one fixed note: `where=` tested each scoped plugin's own EditorIDs, and `where_source="winner"` tests
  the winner's. It reads nothing and names no record or plugin; it rides the scan note to every render.
  A scoped zero on field terms only, or on `editorid_contains=` alone, stays a bare 0.
- An operand or list entry that mixes the two FormID notations is refused at parse; a bare runtime
  FormID is resolved through the call's own FormID door, so it compares as the record it addresses.
- A leading `not` flips a string operator's verdict only where that verdict is DEFINITE, so a
  mistyped path under `not contains` cannot match everything.
- A quantified step (`[*any]`, `[*all]`, `[*none]`, `[*count]`) folds elements into a boolean or a
  number; the bare `[*]` set token is refused. An empty list is a definite verdict, and one element
  that could not be judged sinks a fold the judged elements have not already decided. A quantified
  step behind an unset step (an absent substruct, a missing gendered arm, an index past the end)
  folds an empty list, so `[*all]` and `[*none]` match vacuously and `[*count] = 0` matches.
- `*parent` is the containment step and leads a path by definition. Its grammar is
  `ContainmentIndex.SplitHops`, shared with the read walk, so both surfaces refuse the same mistake
  in the same words. Everything below the hop reads the containing record with no second rule.
- The containment climb is index-only: a chain reads a body for the record its terms run on, and
  what carries across candidates is the VERDICT, not the body (#720). The `->` step keeps the same
  shape: its verdict is memoised per predicate and target, with the notes the accounting sentence
  quotes, so a hit names the same field a fresh read would; the target body is dropped as soon as
  it is judged, so a link scan holds no target bodies for the call (#1158).
- A scan gathers its containing records a CHUNK at a time (#1147): the scan lanes buffer up to
  10,000 candidates, `FieldPredicateSet.HoldParents` collects the distinct parent keys, with no
  memoized verdict yet, of the chunk's rows that pass the filters run before `where=`
  (`editorid_contains`, `references=`, the deleted-record rule, the set lane's `conflicts_only`), and `ContainmentIndex.GatherContainers` reads them through
  `WinnerBodies.For`, one walk per winner (plugin, group), typed by the order index like every fetch
  (load-order-resolver.md). The bodies are dropped when the chunk drains, so the
  chunk is the memory bound and only verdicts outlive it. A winner plugin a gather cannot walk is named
  once in the scan's unreadable list. A parent the chunk did not gather (a hop on a `->` target) is
  fetched alone through the one-at-a-time fetch, and its fault is the row's own, as before the
  gather. Stream bodies held in a chunk outlive their plugin's overlay: a chunk can span several
  plugins, and a Mutagen body reads after its overlay is disposed. A projection's `*parent` read
  gathers its render chunk's first-hop parents the same way, once per chunk, on the first row that
  reads one; a winner that gather could not walk answers each later row with the same fault instead
  of reopening the plugin. A walk's `*parent` hop is not batched; its one fetch is typed by the index.
- Containment is captured at index build from Mutagen's context walk, merged per plugin in priority
  order with the last declaration standing, and a plugin that throws part-way merges nothing.

## Pinned by

- `WhereGrammarTests` — the operator, operand and pseudo-path refusals at parse.
- `WhereQuantifierTests` — the quantified step's folds and its refusals, and its `has` / `has_any` /
  `has_none` block pins the bitwise set-test bullet including the zero-mask refusal.
- `PresentNullLinkRenderTests.PresenceSweepsTellTheTwoShapesApart` — the #697 bullet: a head-marked
  INFO answers `exists` and only a plain one answers `missing`.
- `RecordsContainmentTests.ADeletedPlacedReferenceIsStillFilteredByTheCellThatHoldsIt` — the
  header-only-set-still-sees-deleted-records bullet, with a body-reading predicate dropping it beside.
- `ValuePredicateTests.Ge_OnAPathOneListedTypeLacksGetsThePlanNote_NotTheSoftOne` — a type lacking the path
  gets the fixed plan note and is not scanned.
- `SchemaFirstPathTests` — the #1160 bullet: the real-use wrong paths refused at plan time, the real ones planned clean,
  the per-type note with several `types=`, no per-type note without them, and the steps below a link; `SchemaWalkAgreementTests` the schema and the walk.
- `RecordsArtifactTests` — `formid in @<artifact>` re-entry, its epoch check, and
  `APlainAtFileListStillEntersWithNoManifestAndNoEpochClaim` for the plain list file beside it.
- `WhereContainmentTests` / `RecordsContainmentTests` — the `*parent` step and its no-verdict rollups.
- `WhereContainmentCostTests` — `ParentBodiesHeld` / `ParentBodyHighWater` / `ParentBodyFetches`, the
  #720 invariant that no containing record outlives the candidate that read it.
- `WhereContainmentBatchTests` / `RecordsContainmentBatchTests` — the #1147 chunk gather: one gather
  per chunk, each parent once, the same answer across a chunk boundary, and on
  the real scan, set lane, projection and walk no lone seek and only typed walks (`CostCounters.TypedSeeks`,
  `TypedCollectPasses`); rows dropped before `where=` gather nothing; a chunk crossing a plugin
  boundary; a projection hop walks only the rows it reads and does not reopen a faulted winner.
- `LinkStepVerdictTests` — the `->` step judges each target once and holds no target body (#1158); a wrong side is the plan's refusal.
- `WhereAccountingCauseTests` — the per-cause accounting sentences.
- `RecordsUnmatchedMembersTests` — the unmatched-members bullet: text, json, `@file`, the cap, the manifest,
  a member only a lower scoped copy carries, a FormID named as typed; `UnmatchedMembersJudgementTests`,
  `UnmatchedMembersUnreadableTests`, `UnmatchedMembersDegradedOrderTests` and `UnmatchedMembersOffOrderTests`
  the deleted, unscannable, unreadable, load-failure, `where_source=winner` and off-order cases.
- `WhereNearMissTests.ASecondPredicateGetsNoSentence_TheZeroHasAnotherCandidateCause` and
  `AContainsTermGetsNoSentence_TheHintIsForTheExactSpellingOnly` — the near-miss hint's sole-term
  rule. They assert the rendered sentence, so they pin that bullet and not `ExactEditorId` itself,
  which no test names.
- `RecordsScanIdentityTests` — the scan-row EditorID bullet: text, json, dense, the body lane, the
  reverse split, both poles the winner, no split, and summary rows.
- `ScopedEditorIdNoteTests` — the scoped-zero note: each EditorID shape in text, json and dense, its absence
  on a field-only term, under `where_source="winner"`, on a match and on the winner lane, and no extra group read.
- `ValuePredicateTests` — the by-construction extraction through `ReadEngine.ReadLeaf`, over records built in memory: each operator's matched set against a
  brute-force set from the records' known values.
- `GenderedArmAccountingTests` / `AbsentStepAccountingTests` — the #1071 bullet: a missing gendered arm,
  absent list or index past the end is unset (and answers `missing`), and a genuine parse failure stays a read fault.
- `RecordsOutputAgreementTests` (`Has_*`, `EqAndIn_*`, `NeAndNotIn_*`, `Eq_*`, `In_*`) — the header leaf's
  vocabulary: `has`, `=`, `in` and their complements take a type's own names and the generic remainder, refuse a
  generic name the type renames with the type's names and `MajorFlags` as the remedy, keep integer operands and KYWD's
  generic names, and a multi-type `types=` keeps a literal one of its types holds.

## Where

`src/housecarl-core/FieldPredicate.cs` (the `where=` grammar, its plan and its accounting),
`SchemaPathWalk.cs` (the schema walk over a path),
`ContainmentIndex.cs` (the child-to-parent map and the `*parent` grammar).
Entry points: `housecarl_records` (`where=`).
