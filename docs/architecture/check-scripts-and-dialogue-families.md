---
updated: 2026-10-16
covers: [src/housecarl-core/ScriptPropertyCheck.cs, src/housecarl-core/EditorIdNearMiss.cs]
---
# The scripts and dialogue families, and the EditorID near-miss hint

## What it is
The contracts of the scripts family's sweep, the dialogue family's seed words and the records scan's EditorID
near-miss hint, cited from `ScriptPropertyCheck`, `EditorIdNearMiss` and `CheckOutcome` under ADR 0001. The
axes, the budget and the outcome every family shares are in [`check-families.md`](check-families.md).

## Contracts

### The script-property sweep's boundary

What counts as a finding is kept high-signal, so that a clean result is trustworthy:

- **UNBOUND OBJECT property** — an `Auto` property of a form/object type declared in the chain but absent from the
  VMAD. Unbound means `None` at runtime: the silent-no-op footgun. HIGH.
- **UNBOUND SCALAR with no initializer** — defaults to 0 / 0.0 / false / "". MEDIUM. A scalar that DOES carry a
  baked initializer is not flagged: it has the author's intended default, so leaving it unbound is correct.
- **BOUND-BUT-NULL object property** — in the VMAD with a null Object link AND not bound to a quest alias instead
  (`Alias < 0`, because an alias-bound property has a null Object by design). Advisory.

And the degraded modes, every one named rather than silent: `Auto` properties only, because full properties with
custom Get/Set handlers are code-driven; a script whose OWN `.pex` is unreadable is reported UNVERIFIABLE, and a
missing ANCESTOR truncates the chain with a named note while the properties that could be read are still checked; a
BSA that failed to read this build is surfaced, so a "not found" that may merely be unscanned is never an
authoritative absence. An unbound object property is a flag to VERIFY, not a proven defect: it is sometimes filled
by script at runtime.

#### Each .pex is read once per sweep

One sweep reads each `.pex` once (`ScriptPropertyCheck.PexReads`), so a parent shared by many children, or many
scripts packed in one archive, costs one read. `PexReads` keeps only that cache: a packed `.pex`'s bytes come through
the sweep's asset view (`AssetView.ReadEntry`), whose archive reader reads each BSA's table once for the view, keeps an
archive that will not open as one failure, and checks no stamp mid-sweep (contract in [`assets.md`](assets.md), "One
build per call"). Only the parsed properties and parent are kept, and only for that sweep; the next call reads the
disk afresh. The memo is keyed by the class name's exact spelling, so every name and reason is worded as a fresh load
would word it.

#### Unverifiable attachments ride through every filter

A script whose `.pex` could not be read might be the very one declaring the property being filtered for, so dropping
its note under a filter would turn "could not check" into a clean answer. They are outside `limit=` too. They are
therefore **collapsed** instead: a repeat of a note already listed for the same script class is counted in
`UnverifiableCollapsed` and in the total, and listed once — one unreadable class hits every record that attaches it,
and an uncapped wall of one sentence would push the findings the caller asked for past `max_chars`. A NAMELESS
attachment is exempt from the collapse, because it names no class and the record is the only identity the defect
has.

### The dialogue family's four seed words

Fixed here and nowhere else, so each has exactly one meaning wherever the response says it:

- **named** — how many seeds the caller wrote in `seeds=`.
- **reached** — how many of those the seed budget let this call actually try.
- **validated** — how many reached seeds produced a validation report.
- **unreachable** — how many reached seeds produced a named refusal instead. These are the `[X]` rows.

`named ≥ reached`, and the difference is the seed budget's cut — the one subtraction, taken once on
`DialogueOutcome`. `validated` and `unreachable` are each counted off the reached seeds independently rather than
asserted to sum to it.

### The EditorID near-miss hint

The winner lane of a records scan filters on the LOAD-ORDER WINNER's body, so a record whose winner RENAMES it is
invisible to `editorid = <the old name>`: the name the caller typed is real, it is simply carried by a losing copy.
A `plugins=` scope with the default `where_source=` is the mirror: it filters on the scoped copy, so the winner's
name finds nothing. Either reads as a clean "0 matches", which is the one answer the scan must not leave standing
unexplained.

**One sentence, and only a real one.** The look runs ONLY where that cause is the only one available — the scan's
own gate holds it to a zero-row scan (`types=`-bounded on the winner lane, `plugins=`-bounded on the scoped lane,
never under `where_source="winner"` there) whose `where=` is nothing but un-negated `editorid` `=`, `startswith`,
`contains` or `in` terms; `FieldPredicateSet.EditorIdTest` is that set as a test on one name. The winner lane reads
each candidate copy's EDID header and stops at the FIRST losing copy whose name passes under a winner whose does
not. The scoped lane keeps, while the scan still has no match, the failed rows another plugin wins (up to `Budget`,
collected as the scan judges each row), and reads their winner bodies: the first candidate alone, then the rest in
one pass that walks each winner (plugin, group) once and holds only the group it tests. Its example is the first
passing candidate in scan order, named `<scoped> → <winner>` at its FormID with `where_source="winner"`; a scoped
copy with no EditorID is worded as having none. No candidate, no sentence: the plain zero-row result stands as it did.

The winner lane's walk is taken one plugin at a time, in load order, so the base game's own copy ends it early and a
plugin that indexed but will not open NOW skips rather than ending the stream — the hint must not switch itself off
for a whole order because one file moved. The scoped lane has no such early end: each winner is read where it sits,
in the read door's (plugin, group) order, and a winner plugin that will not open skips its candidates. Out-of-memory
and cancellation still leave by the same door the scan lane sends them out of.

## Pinned by
- *The EditorID near-miss hint*: `WhereNearMissTests`, whose arms cover the rename sentence (exact, `contains`,
  `startswith`, `in`), the winner that dropped its EditorID, the scoped sentence (one and two terms, no `types=`,
  `defined_in`, json and dense, a copy with no EditorID), the scoped look's reads (a passing first candidate walks no
  other winner group; the example is the first in scan order), and each gate that must produce no sentence at all: a negated term, a second non-EditorID
  predicate (both lanes), a `formids=` set, `conflicts_only`, a `references=` filter, an aggregate, a scoped scan
  no winner names, and a scoped scan under `where_source="winner"`.
- *Each .pex is read once per sweep*: `ScriptsReadOnceTests` — one archive table read and three `.pex` loads for two
  children sharing a parent, and four loads, each finding keeping its own spelling, when the children spell the parent
  differently.

## Where
- `src/housecarl-core/ScriptPropertyCheck.cs` — the scripts family: `ScriptPropertyCheck.Run`,
  `ScriptCheckResult`, `ScriptUnverifiable`.
- `src/housecarl-core/EditorIdNearMiss.cs` — `EditorIdNearMiss.Sentence` (the winner lane) and
  `EditorIdNearMiss.ScopedSentence` (the scoped lane), both called from the scan lane in
  `src/housecarl-mcp/RecordQuery.cs`, which also collects the scoped lane's candidates as it judges each row.
- `DialogueOutcome` in `src/housecarl-mcp/CheckOutcome.cs` (covered by [`check-families.md`](check-families.md))
  — the four seed words as fields.
- Tools: `housecarl_check` (`findings=["scripts"]`, `findings=["dialogue"]`), `housecarl_records` (the scan).
