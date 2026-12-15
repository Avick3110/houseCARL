---
updated: 2026-12-15
covers: [src/housecarl-mcp/Results/Envelope.cs, src/housecarl-mcp/Results/ResultWriter.cs, src/housecarl-mcp/Results/Identity.cs, src/housecarl-mcp/Results/Sentences.cs, src/housecarl-mcp/Results/Errors.cs, src/housecarl-mcp/RemoveTools.cs]
---
# The typed result: one result per answer, the answer is its JSON

## What it is
A tool moved onto the typed result builds one record per answer and answers that record written as compact JSON: no
text mode, prose only as coded sentences inside it. `housecarl_remove` is the first; the others move one by one and
keep their own renderers until then. Their errors already take the shape below when a call asks for `format=json`.

## Contracts
- **One envelope, in this order:** `ok`, `epoch`, `excluded_plugins` (only when the build lost plugins), `notes`,
  `page` (only when paged), `next`, the tool's own members, the row list, `cut` (only when cut), `accounting` (only
  when the answer has one; remove's consent answer has none). A head member may not reuse an envelope name; the
  writer refuses it.
- **One writer.** Every member and every row is written by the serializer from its type; nobody writes a key by
  hand. The rows are written one per line, measured, and kept or not against `max_chars`; `cut` and `accounting`
  come after them, so nothing is written twice. Compact, snake_case, and the relaxed encoder: an apostrophe, `<` and
  `>` are themselves, a double quote is still escaped.
- **A sentence is a coded note**, `{code, text}`. Codes are snake_case and stable, and a test asserts codes, never
  wording. The catalogue (`Sentences`) holds one entry per code with its claim phrases, and each code's test pins
  them; an entry whose text is built elsewhere and passed through whole says so (`NoClaims`) instead. Every fact a
  sentence states is also a member. A next step that is a call the tool accepts as given is a `next` entry,
  `{code, tool, args, text}`; a step that needs arguments the answer cannot know is a note.
- **One name, type and format per identity**: `formid` (`FormIdValue`, `"013255:Skyrim.esm"`), `editorid`
  (`EditorIdValue`, null when none), `plugin` (`PluginName`), `mod` (`ModName`, `"Data"` and `"overwrite"` as
  themselves), `archive` (`ArchiveName`), `path` (`DataPath`, Data-relative, forward slashes), `type`
  (`RecordTypeName`, catalog name, its `signature` beside it on a row). A role is a prefix (`seed_formid`); a result
  member under one of these names, or a role prefix of one, has that type. `output_path` is an absolute file path,
  not a Data path.
- **A page is not a cut.** A page says its total and gives the next page as a `next` call; it writes no file.
- **A cut is `max_chars` only.** It keeps the whole rows that fit and says `cut {shown, total, max_chars, fits_at,
  reason, file, next, notes}`: `fits_at` is the smallest `max_chars` the whole answer fits in, `reason` a coded
  sentence, `file` a result artifact holding every row (manifest line first, identity column named, so it re-enters
  other tools by `@file`). No file is written past the render row ceiling (`RenderBudget.DefaultMaxRenderRows`), or
  when the write fails; the reason says which, and `file` is null. When the answer without its rows, with a cut
  keeping none, is already past `max_chars`, no row is kept and the reason says the cap is below it; the answer then overruns, and `fits_at` names the cap.
- **An error is `{ok:false, error:{code, text, input}, epoch}`**, with the order's notes after it when the call read
  an order that carries one. `input` is the one offending item (past 200 characters, its first 200, one fewer when the 200th would split a surrogate pair, then `…`) or the parameter's name
  for a whole-call refusal, null when no input caused it. Errors are never capped and never carry rows. The text
  lane's `error: ` lead is stripped.
- **Which calls get it:** every error of a moved tool; on any other tool, every error of a call that asked for
  `format=json`, the shim's binding refusals and the Guard's own included, since the shim reads the call's
  arguments and opens the call's verdict with that. A text call on an unmoved tool keeps its text error. An unmoved
  tool's refusal carries the code `refused` until its tool moves; the config prompt is `mo2_not_configured`
  everywhere.
- **A consent prompt is not an error**: a served answer, `ok:true`, `outcome:"needs_acknowledge"`, the prompt as the
  note `in_place_consent`, and a `next` that is the same call with `acknowledge=true` (its `formids`, `in_place`, and `max_chars` when set).
- **The order's note** goes into `notes` first, before any cut, on a typed answer and on a JSON error; a string
  answer of an unmoved tool keeps today's lead.
- **`format=` on a moved tool:** `json` (any case) changes nothing, `text` is refused with `format_text_refused`,
  any other value with `format_unknown`.
- **remove's answer:** `outcome`, `lane` (the lane the call named), `plugin`, `output_path`, `mod`, `bytes`,
  `remaining_records`, `masters`, `total_removed`, and `removed [{formid, editorid, type, signature}]`. Its notes:
  in place, `in_place_rewritten`, `round_trip_checked`, `mod_already_active`; the write lanes' joined note as
  `write_note`; a file left empty, `plugin_now_empty` (in place) or `patch_now_empty`; else `resort_if_winner_changed`
  on `into=`, and on in place `remove_more_in_place` (a note: removing more needs `formids=`). A cut adds the note `removed_all_or_nothing`:
  the rows are the `formids=` passed and a repeat is refused. Its own error codes are in `ErrorCodes`.

## Pinned by
- *One envelope*, *one writer*: `RemoveAnswerTests.TheAnswerIsCompactWithOneRowPerLineAndTheEnvelopeFirst`;
  `ResultWriterTests` — the lead and degraded-order notes first, a head member reusing an envelope name, the encoder.
- *A sentence is a coded note*: `SentenceCatalogueTests.EachSentenceStatesItsClaims` (one case per code),
  `CodesAreUniqueAndSnakeCase`, `AHoleLeftOrInventedThrows`; `RemoveAnswerTests.AnUnknownFormatIsEchoedAsSpelled` (a
  value holding a hole's name is not filled again).
- *One name per identity*: `IdentityRuleTests` — a raw string under `formid` fails the rule, every result type keeps
  it, each identity is written as its string.
- *Page* and *cut*: `ResultWriterTests` (`APageGivesTheNextPageAsANextCall`, `ACutWritesEveryRowToTheFileItNames`,
  `TheBelowReasonIsSaidOnlyWhenNoCutFits`, `PastTheRowCeilingNoFileIsWrittenAndTheCutSaysSo`, `AFileThatCannotBeWrittenIsNamed`);
  `WriteSurfaceTransportTests.RemoveCapWritesEveryRowToTheFileItNames` and `RemoveCapKeepsTheRowsThatFitWhole`.
- *An error*, *which calls get it*: `ErrorEnvelopeTests` (the Guard's refusal, internal failure, mid-call change and
  each named refusal's code on the moved tool, and on an unmoved tool by the call's format; the input's cap), `ErrorEnvelopeWireTests` (a binding refusal and the config prompt
  under `format=json`, the moved tool's config prompt), `ToolCallShimWirePathTests.AStrayTargetOnRemoveIsTheCodedUnknownParameterError`.
- *A consent prompt*: `RemoveInPlaceAnswerTests.TheConsentAnswerIsServedAndItsNextIsTheAcknowledgedCall`,
  `TheConsentsNextCarriesMaxChars`, `TheConsentsNextRepeatsAnAtFileListAsSpelled`.
- *The order's note*: `ErrorEnvelopeTests.TheOrderNoteIsTheFirstNoteNeverAMember`.
- *`format=`*: `RemoveAnswerTests.FormatTextIsRefusedAndJsonChangesNothing`, `FormatJsonOnAServedRemovalChangesNothing`.
- *remove's answer*: `RemoveAnswerTests`, `RemoveInPlaceAnswerTests.AnInPlaceRemovalSaysTheFileWasRewrittenAndHowToRemoveMore`,
  `ExtendResolveRefusalTests.TheInPlaceLaneTheRefusalNoLongerNamesStillRemovesTheRecord` (`plugin_now_empty`);
  `RemoveAnswerTests.TheDescriptionNamesEveryAnswerKey` holds the description's key list to the result types.

## Where
`src/housecarl-mcp/Results/`: `Envelope.cs` (the envelope, `ResultJson`, `TypedTools`), `ResultWriter.cs`
(`TypedDocument`, `Cut`, `Page`, `Accounting`, `RowList`), `Identity.cs`, `Sentences.cs`, `Errors.cs` (`ErrorCodes`,
`ErrorAnswer`). `ToolAnswer.Typed` and `ToolAnswer.Error` carry an answer to `Guard`. `RemoveTools.cs` holds
remove's result types. Entry point: `housecarl_remove`.

## Related
- `docs/architecture/tool-call-argument-shim.md` — `Guard`, the verdict, `isError`.
- `docs/architecture/json-wire.md` — the unmoved tools' JSON, until each moves.
