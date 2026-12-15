---
updated: 2026-12-01
covers: [src/housecarl-mcp/RenderCap.cs, src/housecarl-mcp/RenderBudget.cs, src/housecarl-mcp/RenderBounds.cs, src/housecarl-mcp/ComparisonMeter.cs, src/housecarl-mcp/SweepEmission.cs, src/housecarl-mcp/SweepDemand.cs, src/housecarl-mcp/BodyAllocation.cs, src/housecarl-mcp/BatchRender.cs, src/housecarl-mcp/TransportAccounting.cs, src/housecarl-mcp/RowProjection.cs, src/housecarl-core/CharCountedStream.cs, src/housecarl-core/JsonTextEncoder.cs]
---
# The render budget: what `max_chars` counts, and who gets to spend it

## What it is

Two budgets share the word, and are not the same thing: **`max_chars`**, how WIDE the response may be, and
**the render bound** (`RenderBudget`), how LONG a call may spend rendering before it refuses up front. This
file is the home of both, cited from the code under ADR 0001.

## Contracts

### One default, decided once

`max_chars=0` means `Wire.DefaultMaxChars`, 40,000 characters (#1093: a 74k answer fit the old 80k default and
the client rejected it). Every tool resolves it through `Wire.Cap`; none keeps its own copy of the number.

### The unit is CHARACTERS, not bytes

`max_chars` counts UTF-16 code units — what `string.Length` returns for the finished response, and what the
text lane's StringBuilder measures. The json lane is written as UTF-8, so its stream's `Length` is a byte
count and is not the number the caller capped; `CharCountedStream` converts as the bytes go past and is the
one place that lane takes its length from, so no site can measure one unit and state the other.

`JsonTextEncoder` is the encoder behind every json an unmoved tool writes, inline response and spilled artifact
alike (a typed result and its cut file use `UnsafeRelaxedJsonEscaping` instead; `docs/architecture/typed-result.md`), so the same row cannot spell the same name two ways depending on where it landed. `Utf8JsonWriter`'s
default escapes every character above ASCII; `UnicodeRanges.All` widens the set left UNESCAPED to the Basic
Multilingual Plane (#754), and two constraints hold that bound:

- the HTML-sensitive set (`<`, `>`, `&`, `'`, `+`) is still escaped exactly as before;
- .NET offers no encoder that widens past the BMP without also unescaping that set
  (`UnsafeRelaxedJsonEscaping` does both), so the plane is where this stops. Above it a character rides as an
  escape pair, which is ASCII and counted as the characters it is, so the cap is right on both sides.

### The bound holds by layout, never by trimming

`RenderCap` carries two numbers together so neither is used where the other belongs: `Cap` is the `max_chars`
the caller passed — the number a cut notice names and the finished response may not exceed — and `Budget` is
the room content has once everything written after it is charged. A unit is written only when it fits whole,
so nothing is cut mid-token, and what did not fit is counted in a notice.

One arm may exceed the cap, and says so: where `max_chars` is smaller than what the response must carry
whatever the budget, the answer ships and `RenderCap.Settle` appends an overrun notice naming the number that
clears it in one step. The notice is part of the response whose length it states, so it settles to a fixed
point. The merged sweep's `max_chars_overrun` has the same shape (#361).

### A merged response water-fills its body budget over measured demand

`housecarl_check` can run several families in one response, and the room its body may occupy is divided
**max-min fair**: every child gets `min(its demand, λ)`, where λ is the level at which the budget is
exhausted. The fill is **hierarchical** — one top-level participant per family, plus one for the response's
own subjects (the excluded-plugin roster) — and each participant's subjects then fill its share.

It is computed **before** anything is written, so each share is a function of the budget and the demand vector
alone, never of render order. `BodyAllocation.Done` is therefore deliberately a no-op.

**Every demand is measured, never estimated** — the cumulative width of a subject's actual units, composed by
the same helper that will write them, in the transport's own unit. Measurement is bounded: a subject whose
units exceed the room its parent could give it is `BodyAllocation.Unconstrained` and measuring stops there.
That is exact, not approximate, because such a subject is cut whatever λ turns out to be, and it makes the
pass cost O(budget) rather than O(all rows).

**The fixed part is outside allocation entirely** — the title, the scope sentence, each family's head, each
subject's unconditional lines and closing disclosure, the accounting, the boundary. It is measured, not
assembled from a roster of write sites: the render composes the whole response once through
`BoundedBody.Skeleton`, which admits one unit per subject, and what comes back less what those units wrote is
the fixed part. The pieces that vary with the cut go through `BoundedBody.Reserve` as an upper bound instead.

`BoundedBody` is the one place either transport appends anything `max_chars` can refuse; every body write goes
through `Emit`, and a subject's own share sits on top of the response-wide test, not instead of it. One line is
added outside it: the order note `Guard` leads an answer with while some enabled mod folder would not open
([`tool-call-argument-shim.md`](tool-call-argument-shim.md)) is added after the body was capped, so such an
answer can run past `max_chars` by the note's length, and an overrun sentence's "this response is N chars" leaves
it out (a known gap in the `max_chars` exactness family, kept as is).

#### Known under-fills — open gaps, not design

No-stranding is a claim about the **allocation**, not about spending, and two measured shapes under-fill:

- **#398** — a biting cap leaves a few hundred characters no row can use: reserve that was held and never
  written, plus whole-unit granularity.
- **#400** — a child subject's demand counts units the render can never reach, because some units are only
  reachable through another subject's, and the render breaks the outer loop when the parent's subject stops.

Both are over-measures in the safe direction: monotonicity holds and no response overruns. Neither is intended
behaviour — they are filed gaps. `BoundedBody`'s `ReservedWrittenBy*` counters say which holder is sitting on
the unspent reserve; nothing in a response branches on them.

### The row-shape contract

Everything the caller may be refused is a **unit**, and a unit is emitted whole or not at all — per-plugin
sections, per-record sections, dialogue topic blocks, facegen finding rows and histogram rows alike.

- **A declared cost is an upper bound for the test; the charge is what was measured.** A site declaring 0
  overshoots by one unit and no more, because the response's length only ever grows. `BatchRender` writes an
  item and retracts it (`sb.Length = mark`) rather than pre-measuring at all. Its item renderer takes no room
  argument, so an item cannot cut inside itself and the count it keeps is of whole items (#1475: nif_inspect's
  sections used to cut against the room left and the mesh was still counted).
  asset_status's json row loop is its twin (`JsonWire.RenderAssetStatus`): each path, the first too, is measured
  with `JsonWire.MeasureUnit` and written only if it fits the room left, so the document passes `max_chars` only
  when its fixed part does. A path that would not fit an empty rows array under the head as written (its caveats cut
  to the budget, which every page repeats) gets `truncated_note` saying it does not fit beside the head, with the
  `max_chars` that renders it: the uncut head, the paths before it and its own cost, plus the tail reserve settled at
  that cap, plus room for a spill file's collision suffix. When no path fitted, `skip_offset` (the offset past that
  path, the text lane's skip) replaces `next_limit`/`next_offset`, which would repeat the call's own offset; that rule
  is `TransportAccounting.NoneFitted`, read by the text `Compose` and the json `WritePageAdviceJson` alike, so the json
  lanes that name it (asset_status, the paged walk, nif_inspect) say it the same way (#1533). decompile_script's json
  writes its advice through the same helper but counts the whole window as rendered (its next page starts after the
  window), so it never names a skip; the SKSE json lanes write the accounting and no paging advice. The tail
  reserve prices that note's widest spelling and both advice spellings (#1530: one texture path under pixels and `*all` is ~86k chars, and the old loop admitted it whole whenever the
  document was under budget, forcing the first).
  Known limit (#1546): asset_status's page-or-oversize verdict holds back only this call's own `spilled` block (json
  `JsonWire.cs:2878`; text `BatchRender.cs:46`, reserve from `AssetTools.cs:627`), while the page it promises writes a
  wider one, with a collision suffix this call's name may not have taken and the window form (json `"complete": false`,
  1 char; text's WINDOW sentence, about 100), so at a cap inside that difference the page at the same `max_chars`
  renders nothing.
- **An allocated subject's units are measured before the render**, in both transports, by the demand pass
  composing them with the same helper that will write them. For the dialogue topic blocks that measurement is
  exact: composing the blocks independently and concatenating them is byte-identical to a one-pass render, and
  the allocation depends on that holding.
- **Every cut is named.** `HistogramCut` is computed once from the emitting loop's own facts, consumed by both
  transports, and names the knob that stopped the axis. `BatchRender` names its cut, and names an oversize
  item separately with the `max_chars` that clears it. `TransportAccounting`'s block counts each of its four
  omission causes once, so `skipped + rendered + truncated + capped == total`, with `remaining` and the next
  page measured off what was RENDERED rather than off the window.
- **A closing disclosure is never refusable**, out of room `BoundedBody.Reserve` held back before the body
  renders, because the pressure that cut the rows would cut the line reporting the cut.

### Spilling to a file

The spill dispositions themselves — `to_file=` and the `ceiling` auto-spill — are stated in
[output-and-artifacts.md](output-and-artifacts.md), the note covering `src/housecarl-mcp/Artifacts.cs`. What a
spilled `check` artifact contains is here.

**One artifact, one row shape, a `family` column.** A merged call runs several families and they find different
things. A file per family would leave the caller joining them, and a row shape per family would leave the manifest's
`row_schema` describing none of them — so every family's finding is flattened onto one wide row, and the columns a
family does not use are null, which is what a jsonl consumer greps on anyway.

**Rows are the SWEEP's own findings, not the render's.** The artifact is written from the results, so a row is never
missing because the inline body ran out of characters. What `limit=` already cut before the results were built is
cut here too, and the manifest says so by carrying `total` above `row_count`. Each family's listing cut (dangling
refs, unbound and null-object script properties, facegen findings) is added back into `total` for that reason.
The dialogue family's rows come from `DialogueSweep.Findings`, the same list its finding count is taken from, so
every kind it counts — topic and seed-level issues, scan gaps (`scan_error`), the `.seq` lint (`seq_unconfirmed`,
both its `[!]` and `[?]` grades), silent lines, result scripts that will not fire — has a row (the file or path it
names rides `target`, one file per row: a result script missing two `.pex` files is two rows; the `.seq` row's
`target` is `SEQ/<plugin>.seq` for the plugin its verdict names, the winning override when it defers to one; an INFO
row's `plugin` and `editorid` are null, since the report carries only its topic's). Its `total` is that count plus
the unreachable seeds. `total` counts only findings found, so `total - row_count` is the rows missing: a seed
`limit=` never tried may hold any number of findings, so it adds nothing to `total` and instead sets the response's
`complete` to false, with its own sentence in the manifest's `notes`.
Errors writes one `scan_error` row per unscannable-record sample the core keeps (three per plugin, each with its
`formid`) and counts every unscannable record into `total`. Scripts counts the unverifiable notes the core collapses
as repeats into `total` without a row. The untried seeds and the collapsed notes are named in the manifest's `notes`
and appended to that family's boundary in the manifest-only response, which renders no other note.

The benign facegen class the RESPONSE withholds IS written to the file — "the complete findings" means every class
the sweep found, and the `class` column tells the two apart.

**The manifest-only render** states the scope sentence, each family's refusal or boundary, and the manifest; the
rows ARE the file. A family that refused states its ground there, because the scope sentence says a family refused
but never why. It is stated beside that family's boundary rather than refusing the whole call, since `exclude=` is
validated against each family's own scope and one family's refusal must not discard rows another family already
wrote. A FOLDED dialogue call carries its frame in both the manifest notes and this render: those rows hold verdicts
read against a plugin the order does not load, a manifest-only render is the ONLY render such a call gets, and a
projection without its frame reads as the live answer.

### What a merged response's accounting may claim

`CheckAccounting` is the one accounting of what a sweep response left out, shared by both transports so the text and
json answers cannot disagree. Its rules:

- **Every omission is a subtraction against the sweep's own totals, taken after emission stops**, so the separate
  causes sum to the total exactly rather than by two counters happening to agree. The accounting line and the
  boundary footer are reserved out of the caller's `max_chars` before the body renders, never appended past it;
  only the order note above is added past it.
- **A lane declares the SUBJECTS it actually has** (`SweepSubject`), and every sentence, json field, remedy and
  reserve derives from that set — so a lane without sections cannot claim about them and a lane with them cannot
  fail to. Subjects are lane facts, never a findings taxonomy. A json field named for a subject is present exactly
  where that subject is, never a zero standing in for "this lane has no such thing".
- **A refused family declares nothing.** A family-local refusal renders as its own section, so the writer is
  reachable with a failed result, and declaring subjects anyway would assert completeness over a sweep that never
  ran.
- **Registration happens where a unit LANDED**, from `BoundedBody.Emit`, never where a section is entered: a section
  total would claim entries for a section the cut left half-written. A subject the lane did not declare is ignored
  rather than counted, which lets the histogram rows share the one bounded-emission path without acquiring an
  accounting sentence of their own.
- **Exactly one accounting declares the excluded-plugin roster.** The roster is a scope fact emitted once per
  response however many families ran, so a second declarer would state the same cut twice.
- **The worst case is measured, not estimated.** The reserve is composed from the same predicate and the same
  composer the real line uses, with every count at the total's digit width and every optional clause present. The
  roster holds the LONGEST source names rather than the largest, because a partly-listed response can promote a
  long-named small source into it — "largest" is not a bound and "longest" is. The json lane measures by serializing
  at the depth the object actually lands at, because the document is indented and the two encodings differ.

The two transports need different slack over that worst case. The text lane composes each unit and tests
`length + cost` before appending, so it needs only the newlines its blocks are wrapped in; the merged check's json
entries are tested before the write rather than measured, so the last entry lands over and its slack has to cover one
whole entry plus `BoundedBody`'s post-check. That slack is this lane's own arrangement, not a licence to overshoot: a
`Utf8JsonWriter` cannot be asked what an object would cost, but it can be made to write one into a throwaway document,
which is what `JsonWire.MeasureUnit` does and what the `housecarl_skse` family documents admit their rows on (#859).

**The overrun notice** names which of the two overruns happened — a `max_chars` too small to hold the response's
fixed part, or a body unit that ran past what the budget had left after that fixed part fit. One sentence cannot
cover both, because the fixed-part explanation is false of the second. It is asked of the FINISHED response's
length and answers only about that; predicted from a header length plus the reserve it would be a statement about
the worst case instead. Its remedy is not simply that length: raising the cap widens every `max_chars` this response
prints back, so the growth is added from two measured terms — how many places print it, counted in the finished
response rather than derived from the number of accountings, and how many digits the number gains. The notice's own
length is excluded, because it disappears the moment the response fits.

### The render bound is a time budget, not a width one

`RenderBudget` states up front what a scan's RENDER will cost and refuses past it, because the scan terms
bound the scan and nothing bounded the render (#582). Each lane carries its own measured per-row cost and its
own row bound, because the lanes are orders of magnitude apart: named fields, whole-record
(`form='everything'`) and asset-path resolution; the comparison forms are metered instead (below). Every bound is
ten minutes at that lane's per-row cost — a third of the 30-minute idle timeout a Claude Code client gives a
call. What a call spent comes back as `render_ms`, which is how the estimates are checked against a real order. The bounds are
per-service settings (`Bounds` on the service, `MaxAssetPaths` on the assets area) so a test lowers only its
own world's; production never assigns them. `AccountingReserve` is held back from
`max_chars` so the accounting line is paid for inside the cap.

`CutReserve` (600 chars) is held back the same way for the statement naming the records a deep read cut, on the
batch and scan lanes in both transports. `CutHold` charges it once, from the first row whose read was cut, so an
answer with no cut row holds nothing and renders as before. The delta and tree forms need no hold: their statement
is written in the header, ahead of the rows the cap is checked against. The dense table holds none: like its
`read_note`, the statement rides the unreserved trailer after the rows.

The comparison forms (delta/tree) are **measured, not predicted** (#932). The first reset dropped a predicted
per-row cost, because each of four reviews found a read path it missed. The second dropped a flat worst-row price,
because it was no ceiling either (a tree over records with 30–40 providers, a heavy `fields=` list, both poles
replaying) while it over-refused deltas about threefold.

So a comparison first meets a **floor** (30 ms a row reading whole records, 0.04 ms with `fields=` named, each under
the cheapest row #976 measured; a SkyPatcher post-state pole adds nothing), which refuses before any read only a count
past ten minutes even at that price, so it can never refuse a feasible job.

What passes is **metered** (`ComparisonMeter`):

- **Only rows that read are chunked.** Both batches settle up front, with no body read, the rows whose pole holds no
  version (a malformed id, one the order does not hold, one a named `source=` does not touch, one the off-order file
  lacks), and chunk only the live rows. Each pole's one-time work (the off-order sweep, the SkyPatcher replay's open)
  runs before the first chunk, and only when a row will read.
- **The check.** After a chunk, the batch takes its rate so far (time since its first chunk began over the rows read),
  projects it over the rows left, and adds the time spent since the call began, so the scan, the index build and that
  one-time work count as time spent, not as rate. The moment that passes ten minutes it refuses naming the rate, with
  every row dropped and nothing further read; under it the batch runs on, so nothing is read twice.
- **When it checks.** Never on the first chunk alone, since on ARR a cold first chunk measured about 1.4 times the
  steady rate: at most two chunks (64 rows) are read before the first check can refuse. Never with one chunk or less
  left, since that work is kept rather than thrown away to save it. Otherwise after every chunk, so warm-up the first
  chunk pays (lazy plugin opens, the replay's INI parse and EditorID sweep) dilutes, and a list sorted cheap-first is
  caught at the chunk that shows it. A delta reads in windows of 32, 32, then doubling up to 2,048 rows
  (`DeltaWindowCapRows`), then 2,048 each, each pole a group at a time, so past 64 rows it checks at 128, 256 and so on
  up to 2,048, then every 2,048 rows (Aaron, 2026-10-17); the cap bounds the subject readings a window holds. A refused
  delta spends at most the budget plus one window, a tree the budget plus one chunk. The budget covers the call up to the batch's end; the render after it is not charged.
- **The figure it names.** "About K rows fit" is 90% of the budget left after the time spent before the batch, at that
  rate, rounded down, so feeding it back as `limit=` or as fewer ids clears the refusal on a steady rate. A census or a
  `to_file=` artifact says "narrow the selection to about K matches" instead, since `limit=` does not lower what it
  reads. When the time before the batch leaves no room, the refusal names that time as the cause and gives no figure.

`RenderBounds.ComparisonRows` overrides the floor for tests, and `ComparisonMeter.TestClock` (an `AsyncLocal`, so it
reaches only the calling test's flow) is the meter's clock for tests.

## Pinned by

- *The unit is CHARACTERS, not bytes*: `CheckCapCharsTests` — non-ASCII is carried unescaped, the overrun notice
  states its own length and clears in one step, and an astral character escapes and is counted as written. Each
  transport states its own length about the same sweep (`TheTextLaneStatesItsOwnLengthOnTheSameSweep` for text); no
  test compares the two lengths with each other.
- *A merged response water-fills its body budget over measured demand*: the properties, in
  `src/housecarl-mcp-tests/CheckMergeAllocationTests.cs` (the arm names below are the retired `check-guard`
  probe's, kept as one-line comments above each test):

| property | what it holds |
|---|---|
| `ALLOCATION-MONOTONE-IN-MAX-CHARS` | over every integer cap in a wide band, no subject spends fewer characters at a wider cap — what makes the response's own "raise `max_chars=`" remedy true |
| `ALLOCATION-NO-STRANDING` | a call whose whole demand fits its budget renders every unit and claims no cut, in both transports |
| `ALLOCATION-EQUALS-SPEND` | on a response with **nothing cut**, what a subject was allocated is what it spent, to the byte. At a biting cap a subject spends the largest whole-unit prefix under λ, so it spends less — the #398 granularity term |
| `ALLOCATION-SECOND-FAMILY-DOES-NOT-WAIT-ITS-TURN` | a later family is not starved by an earlier one spending first (#394) |
| `RESERVE-DECLARED-IS-RESERVE-DEMANDED` | the demand pass's reserve and the render's reserve are one number |
| `RESERVE-COVERS-WHAT-IT-RESERVES-FOR` | a reserve is wide enough for the sentence it was held back for |

- *A merged response water-fills its body budget over measured demand*: `CheckMergeShapeMatrixTests` drives the
  same properties over a shape matrix (`MATRIX-MONOTONE-IN-MAX-CHARS`, `MATRIX-JSON-PARSES-AT-EVERY-CAP`), every
  eleventh cap per shape, and its one-budget fact **bounds** `OutstandingHigh` by `ReservedForRows` — it
  fails only on `>`. Equality is the diagnostic reading, that the up-front measurement was not exceeded, and not the
  asserted property.
- *What a merged response's accounting may claim*:
  `CheckCapCharsTests.TheOverrunNoticeStatesItsOwnLengthAndClearsInOneStep` — the overrun notice states the finished
  response's length, and its remedy clears the overrun in one step.
- *The comparison forms' floor and meter*: `ComparisonBoundTests` — the battery delta, the 5,798-REFR whole tree and the
  all-NPC_ narrowed tree pass the floor, a count past it refuses before any read, and a whole-record refusal leads with
  `fields=`. `ComparisonMeterTests`, on a clock read in order or driven by the read counters:
  - on each lane (list delta, list tree, scan, off-order), a projection past ten minutes refuses after two chunks naming
    the clock's rate, with nothing read past them;
  - the first chunk alone never refuses, a dear first chunk then a cheap second runs, and one chunk left is never
    refused;
  - a list dear in the middle refuses at the third chunk;
  - the named figure runs when fed back, through two checks;
  - a projection just past the budget reads 10.1 minutes, not 10;
  - time before the batch is named as the cause, and a census names a narrower selection;
  - a delta chunks only rows that read: malformed and unresolved ids, ids the off-order file lacks, and a named source
    that does not touch an id walks no plugin for it;
  - a call under the budget reads every row once, a delta each group once per window (the exact (plugin, group)
    counts are pinned), and a delta cheap at 64 rows and dear at 128 refuses at 128;
  - with the window cap lowered to 64, a 300-row delta checks at 64, 128, 192 and 256
    (`ADeltaPastTheWindowCapChecksAfterEveryCappedWindow`).

  `RecordsRenderCostTests.TheEstimateReadsProperlyJustOverTheComparisonBound` — the floor constants: 20,000 whole and
  15,000,000 narrowed rows run, one more refuses.
- *The render bound is a time budget, not a width one*: `RecordsRenderCostTests.TheAccountingLineIsReservedFromTheRowBudget`
  — the accounting line at its widest fits inside `AccountingReserve`. It renders nothing against a cap, so that the
  reserve is taken out of `max_chars` is not asserted.

## Where

`src/housecarl-mcp/RenderCap.cs` holds `Cap`, `Budget` and `RenderCap.Settle`; `RenderBudget.cs` is the render bound;
`SweepDemand.cs` is the demand pass and `BodyAllocation.cs` the max-min fill; `SweepEmission.cs` holds `SweepSubject`
and `BoundedBody`; `BatchRender.cs` is the write-and-retract batch render; `TransportAccounting.cs` is the four-cause
omission block; `RowProjection.cs` is the `rows` project form. `src/housecarl-core/CharCountedStream.cs` is where the
json lane takes its length from, and `src/housecarl-core/JsonTextEncoder.cs` is the unmoved tools' encoder. Entry points:
`max_chars=` on every tool that takes it, the merged `housecarl_check` response, and the render bound on
`housecarl_records` and `housecarl_asset_status`.

## Related

- `docs/architecture/check-family-tests.md` — which lane a check-family fact is driven from.
- `docs/architecture/tool-schema-publication.md` — the published-schema passes, including `SchemaDepthCap`.
