---
updated: 2026-11-13
covers: [src/housecarl-mcp/ToolCallShim.cs, src/housecarl-mcp/Program.cs, src/housecarl-mcp/Guard.cs, src/housecarl-mcp/ToolAnswer.cs]
---
# The tool-call argument shim

## What it is

The shim is a call-tool filter that runs **before** the SDK binds a call's JSON arguments to the tool
method's parameters. Without it a malformed argument shape throws inside SDK binding and the SDK
genericizes it to "An error occurred invoking '\<tool\>'." — an opaque dead end a caller cannot
self-correct from. Every pass is driven off the tool's own published `InputSchema`, so current and future
parameters are covered without per-tool wiring.

## Contracts

### Pass order, and why it is an order

1. **Retired tool name.** `MatchedPrimitive` is resolved by the SDK before filters run, so this check
   only ever sees a name the server does not register; `AliasTable` answers it with its row: the
   successor call shape, or, for `housecarl_merge_plugins`, the one row with no successor tool, where
   the job is done now (zMerge or xEdit). `RetiredNameRedirectTests` holds every other row to a
   published successor tool.
2. **`ResolveAliases`** renames an argument keyed by an underscore/case variant of a declared parameter
   onto the canonical spelling, on exactly one declared match. Only a key the schema does **not** declare
   is considered, and an explicitly supplied canonical is never clobbered, so a well-formed call is
   byte-identical. It is deliberately not kind-gated: it names the right parameter, so the rename
   proceeds even for an unbindable value and the type pass names the real fault. Skipped when a schema
   opts into free-form args, as pass 5 is: there an undeclared key may be intentional data, and
   rewriting it would destroy it. It must run **before** coercion, so the renamed value is still
   shape-coerced.
3. **`CoerceObviousShapes`** rewrites a value whose JSON kind mismatches the declared type but whose
   intent is unambiguous — a bare string where an array is declared, a string-encoded JSON array, a
   quoted bool or number, a number where only a string is declared. It only ever replaces values for keys
   the schema declares. A parameter declaring both `string` and `array` takes the string as it stands:
   wrapping it would hand the tool the very shape a caller spelled correctly as a scalar.
4. **`MissingRequired`** refuses a schema-required parameter that is absent. An explicit JSON `null`
   counts as missing unless the schema declares null legal, because the SDK binds it and the tool body
   then null-references into a misleading internal-failure message. When the same call also carries an
   undeclared key, the refusal names that key and the accepted list too — this pass returns first, so the
   pass that would otherwise report them does not run.
5. **`UnknownParameters`** refuses an undeclared argument, listing the offenders and the tool's supported
   parameters. Without it the SDK binder silently ignores an undeclared argument, so the call runs with
   that intent dropped and nothing tells the caller. Skipped when a schema opts into free-form args. It
   must run **after** coercion, which only rewrites declared keys.
6. **`InPlaceNamesAFile`** refuses an `in_place=` spelling a boolean, quoted or bare. The parameter takes
   the filename being overwritten, so `"true"`/`"false"` is not a file — and a quoted one satisfies both
   the schema type and the tool body's non-empty check, so the call would otherwise enter the opt-in
   overwrite lane and fail as though overwriting a plugin named `"false"`. The bare spelling is caught
   here too, so one sentence answers both rather than a type error steering the caller into the quoted
   one.
7. **`TypeMismatches`** refuses a declared argument whose JSON kind cannot bind, naming each offender,
   its expected types and the kind received; the SDK binder would otherwise throw a `JsonException`
   carrying a byte offset and no parameter name. It judges only keys declared with a concrete type:
   untyped properties are left for binding, unknown keys belong to pass 5 and an explicit null to pass 4.

No pass maps a 1.x **parameter** name onto a 2.0 one. That table was deleted at 2.0.0 (SPEC §5.4
amendment 2026-09-06), so an old spelling is refused by name like any other unknown parameter. The
retired **tool**-name rows are not scaffolding and have no removal date: nothing is accepted, redirected
or executed there — the call is refused with one sentence naming its 2.0 successor, where the caller
would otherwise get the SDK's bare "Unknown tool" and no way forward.

### What the shim reads of a schema

Stated once, in `docs/architecture/tool-schema-publication.md`, where it is the premise of the depth
cut's floor of 4 — read it there before changing what any pass here reads.

### Named failure, end to end

The passes run inside the same `try` as the call, so a throw from coercion or a refusal pass also comes
back named rather than as the SDK generic. A real request cancellation stays the SDK's, and so does
`McpException` (the protocol surface); an `OperationCanceledException` with a live request token — an
internal HttpClient timeout, say — is not a cancellation and is named here. The full stack goes to
stderr, the MCP log, never to stdout, which is the protocol channel.

`Guard` is the same rule one layer in: every MCP tool body runs inside `Guard.Tool`, so an unconverted
exception returns a named error instead of escaping to the SDK. Every body must stay wrapped — that is
what keeps `Guard`'s "the arguments bound fine" wording true and leaves only pre-body binding failures to
the shim.

### The typed answer, and `isError`

A tool body returns a `ToolAnswer`, never a string, and nothing converts a string into one, so the compiler
makes each return name its kind. It does not check the kind: `Served` takes any string, an "error: …" too.
`ToolAnswer.Served` is the call's answer. A refusal is `ToolAnswer.Refusal(json, message, epoch)`, rendered
by `Guard` per transport — text keeps the message as written, json is the coded error document of
[`typed-result.md`](typed-result.md), `{ok:false, error:{code, text, input}, epoch}`, with the `error: ` prefix
stripped — and `epochLine: true` also puts the stamp on the text, on its own line, for the lanes that did so
before. `ToolAnswer.Refusal(message, code)` is text unless the call answers JSON: a tool with no `format=`, the
`format=` error itself, the config prompt on `records`, `check` and `skse`, the tool-path prompt, and the Guard's
own, each under its code. A call answers JSON when its tool has moved to the typed result (`ToolAnswer.Typed` and
`ToolAnswer.Error`, always JSON) or it passed `format=json`: the shim reads that off the call's arguments before
coercion, builds its own refusals in that shape, and opens the call's verdict with it, which `Guard` reads.
A refused outcome keeps the document its lane renders (`ToolAnswer.Outcome`), so a
failed write's json keeps `lane`, `dry_run` and `ok` on both outcomes, and a scan or check whose outcome
carries the whole-call error is refused exactly where its json writes `ok:false`.

`Guard` renders the answer once: the text is the call's result, and a refusal marks the call's
`CallVerdict`, which the shim opens around `next` and reads after it, setting `isError` on the result. So
`isError` is set on every refusal: the shim's own, before the body runs (a retired tool name, a missing
required argument, an unknown parameter, `in_place` naming a file, a type mismatch, an argument that would
not bind), each built as an error result directly; every body refusal, the config prompt (no tool can do its job
until setup is done) and the tool-path prompt, and the Guard's own (a plugin changed mid-call, the call's record and file views split across a load-order change, a profile
locked mid-re-sort, a refused game language, an explicit-paths overwrite root that is not a folder, a mods folder that
will not open, an unhandled exception). The
mods-folder refusal is its sentence followed by a pointer to `load_order_status`, which still answers: text on a text
call of an unmoved tool, and the coded error `mods_folder_unreadable` on a moved tool or a `format=json` call, as
every Guard refusal is (`docs/architecture/typed-result.md`). The in-place consent prompt is
served: it is a question the next call answers, `needs_acknowledge` in json (on `remove`, the `outcome`, and a
`next` call that acknowledges). A per-row error inside a
served batch is not a refusal. A tool method called directly, outside the filter, opens no verdict and
returns the same text.

The body takes the call's `ToolCall`, which `Guard` opens and disposes around it: it holds the mid-call
mark, the game-language binding and the per-call context (`docs/architecture/load-order-service.md`, "The
per-call context"). `Guard` refuses the call when the context or the mark carries a refusal. When the call's
build carries an order note (some enabled mod folder would not open), `Guard` leads the rendered answer with it,
on the outermost call only: the note's line ahead of a text answer, the first entry of `notes` on a typed answer
and on a JSON error (before any cut), or `order_note` as the first member of another JSON object, which is then
re-serialized indented. On a string answer the note is added after the body was capped, so it is outside
`max_chars` ([`render-budget.md`](render-budget.md)).

## Pinned by

- *Pass order*, pass 3: `ToolCallShimCoercionTests` — what `CoerceObviousShapes` produces, as a value: a bare string
  for an array, a string spelling a real JSON array, a quoted bool or number, and a value of the declared type left
  alone.
- *Pass order*, pass 4: `ToolCallShimWirePathTests.EveryToolWithARequiredParameterRefusesAnEmptyCallNamingEveryMissingParameter`
  and `AnExplicitNullForARequiredParameterIsRefusedAsMissingAndSaysItWasNull` — the named missing-parameter refusal,
  an explicit null counted as missing; `TheOnePointXPluginNameSpellingIsRefusedByName_NotMappedOntoEslFlagsOwnSource`
  — when the call also carries an undeclared key, the refusal names that key and the accepted list too (all in the
  same class).
- *Pass order*, pass 5: `ToolCallShimWirePathTests.AStrayTargetOnEslFlagIsANamedUnknown`
  — an undeclared argument is refused as a named unknown, never rewritten onto another parameter. It does not assert
  the supported list.
- *No pass maps a 1.x parameter name*: `ToolCallShimWirePathTests.CreatePluginTakesPatchAndRefusesTheOldPluginSpellingByName`
  and `EslFlagTakesSourceAndRefusesTheOldPluginSpellingByName` — the old `plugin=` spelling is refused, not
  rebound (on `esl_flag` by pass 4, since `source` is required); `PluginNameNeverBindsToTheOutputFolderPatchOnCompileScript`
  — `plugin_name=` is a named unknown on `compile_script`, never bound onto its output-folder `patch=`.
- *The typed answer*: `TypedAnswerWireTests` — a body refusal and the config prompt reach the client as `isError`,
  text unchanged; `TypedAnswerTests` — a refused write is marked refused and keeps its text and, on json, its
  outcome document; a served write and the consent prompt (text and json) are not; the Guard's own refusal is.

## Where

`src/housecarl-mcp/ToolCallShim.cs` holds the passes, run from `ToolCallShim.LenientArguments`;
`src/housecarl-mcp/Program.cs` registers it as the call-tool filter; `src/housecarl-mcp/Guard.cs` is `Guard.Tool`,
which wraps every tool body, with `ToolCall` and `CallVerdict`; `src/housecarl-mcp/ToolAnswer.cs` is the answer a
body returns. No tool of its own: it runs on every `tools/call`.
