# ADR 0006 — Tools answer one typed result

**Class:** ARCHIVE (ADR). Immutable once merged; superseded by a later ADR, never edited.
**Date:** 2026-12-15 · **Status:** accepted · **PR:** #1583

## Context

Each tool rendered its answer twice, once as text and once as JSON, from the same outcome. The two renders drifted:
a fact one stated, the other dropped; a sentence one coded, the other wrote as prose; an error was a bare string on
one and a sentence on the other. A script could not branch on an error, and a test had to pin wording.

## Decision

**A tool moves onto the typed result one at a time. A moved tool builds one record per answer and answers that
record written as compact JSON; it has no text mode.** `housecarl_remove` is the first.

- One typed result per moved tool: one writer serializes every member and row from its type, prose only as coded
  sentences (`{code, text}`) from one catalogue, next steps as `next` calls.
- JSON only: `format=json` changes nothing on a moved tool, `format=text` is refused.
- Coded errors on every `format=json` call: every error of a moved tool, and every error of a call to any other tool
  that asked for `format=json`, the argument shim's and the Guard's included, is
  `{ok:false, error:{code, text, input}, epoch}`.

The contracts are in `docs/architecture/typed-result.md`.

## Consequences

- An unmoved tool keeps its own text and JSON renderers until its slice moves it; a text call to it keeps its text
  error.
- A moved tool's callers that read text must read JSON; the changelog lists each renamed key.
- A test of a moved tool asserts members and codes, never wording; each catalogue entry pins its claim phrases once.
