---
updated: 2026-12-02
covers: [src/housecarl-setup/HostConfig.cs, src/housecarl-setup/HostRead.cs, src/housecarl-setup/TomlFile.cs, src/housecarl-setup/Program.cs, src/housecarl-setup/Uninstall.cs]
---
# How setup edits a host's config

## What it is
houseCARL-Setup keeps one entry in `~/.claude.json` and one table in `~/.codex/config.toml`. Both registrations go
through `HostConfig`, which finds the entry, sets only setup's keys on it, and writes nothing when that changes nothing.
Every text setup would write is first read back the way the host reads it (`HostRead`), and written only when it passes.

## Contracts
- Setup's keys are `type` and `command` on the Claude entry and `command` in the Codex table; `args: []` goes only into
  an entry setup creates. Every other key is the user's or the host's and stays. No list of those keys is kept.
- An entry is setup's when the command setup reads on it has the file name `housecarl-mcp.exe`, wherever the file sits.
  A Codex `command` is read by the TOML reader when the file reads, so any of TOML's four string kinds on the command's
  own line is read (Codex's own `codex mcp add` writes `'''...'''`); in a file that does not read, the line is read by
  hand and a basic string with an escape JSON does not have (`\U`, `\e`, `\x`) is not. Any other entry is replaced by a
  fresh one and the run says so: a wrapper, a `url` with no command, a Claude entry that holds a key twice, a Codex
  `command` over lines.
- The read-back: the file parses as the host parses it (JSON nested to any depth, with no comment or trailing comma, a key
  written twice allowed, for Claude Code; TOML 1.1 through Tomlyn's strict parser, a key defined twice refused, for Codex) and holds
  exactly one houseCARL entry whose `command` is the exe being installed. A root key written twice counts as its last;
  houseCARL's name written twice in `mcpServers` is two entries, so it fails. A removal's read-back is that no
  houseCARL entry is left.
- An install works out both hosts' texts beside the lock check, before anything is copied. A text that fails stops the
  run: exit 1, nothing written or copied, and one sentence naming the file, what stopped it and what to do, with the
  reader's complaint under it (its line, and its column, or for JSON the byte in the line; the file's own text between backticks is not printed, as a value
  can be a token). A file that did not load before is said to be already unreadable, and its own complaint is the one
  printed; for Claude Code the sentence says to start Claude Code once. For a file that did load, the complaint is said
  to be of the text setup would write, whose lines can run past the file's. A Codex file holding houseCARL's table more than
  once names their lines. With `--both`, one host stopping stops both, and the host that would load is named as one to
  install alone. The text is worked out and read back again at the write, after the copy: a stop there writes nothing
  to the file and says the folders were already replaced.
- The plan prints a stopped registration as the place the run stops, and the run stops there with its refusal, without
  asking to install.
- The Codex `command` is a literal string (single quotes) unless the path holds an apostrophe, which a literal string
  cannot; then it is a basic string with its backslashes and quotes escaped. A path with no apostrophe is written as
  before, byte for byte.
- In a Codex table that is setup's only the bytes of the `command` value change, and no other byte of the file. That
  holds for a file that is valid in the encoding its byte order mark names, UTF-8 with no mark. Adding a table trims
  the newlines at the end of the file and puts a blank line above the table; a replaced table is cut and written
  again. The table is found however its header is spelled; a line inside a multi-line value is never a header or a key,
  unless the file leaves a bracket or triple quote open.
- In `~/.claude.json` only the last root `mcpServers` object is rewritten, and only when setup's keys on the entry
  change. A file with no `mcpServers` gets one after its opening brace, with a comma after it only when a member
  follows. `mcpServers` that is not an object stops the run.
- A copy is taken only before a change. The first name that is free or already holds the same bytes is the copy
  (`.houseCARL.bak`, `.houseCARL.2.bak`, ...); one holding other bytes is never written over. A removal does the same
  under `.houseCARL.uninstall.bak`.
- The plan and the summary print the registration's own answer: registered, already registered, or replaced; the kept
  settings by key name, never a value, and none by name in a `config.toml` that leaves a bracket or triple quote open;
  the copy's real name; and, for a kept `enabled = false`, that houseCARL is still turned off in Codex.
- The removal's plan reads no config, so it says what happens if the entry is there; its summary says what was done.
- A removal takes the entry, its settings with it: on Codex every table at or below `[mcp_servers.housecarl]` and every
  array of tables below it, wherever each sits (a doubled table among them), with blank and comment lines between two
  of them; an array of tables at `[[mcp_servers.housecarl]]` itself is not taken. It is written when what is left loads
  with no houseCARL entry, or when the file did not load before either, and then the summary says it still does not
  load. An entry setup does not take is left, the file is not written, and the summary and a note say it was not
  removed: on Codex one written inline, as dotted keys, as `[[mcp_servers.housecarl]]` or with an escape in its name; on
  Claude Code one in an `mcpServers` setup cannot read, whether or not the file loaded before. A file that loads with
  no houseCARL entry, an `mcpServers` that is `null` or an array among them, is said to have none.

## Known limits
- The settings of a replaced entry are not kept and not named, `enabled = false` among them; the copy holds them. On
  Codex the table and the subtables right after it are replaced. A subtable before the table or after another server's,
  an array of tables, and a subtable after that array stay as they were; the run names them.
- A kept `enabled_tools` or `disabled_tools` that names 1.x tools is kept as it is.
- A Codex table with both houseCARL's exe and a `url`, which Codex refuses, keeps the `url`: the read-back is TOML and
  the entry's command, not Codex's own check of a server's settings.
- A Codex entry written inline, as dotted keys, as `[[mcp_servers.housecarl]]` or with an escape in its name, or an
  inline `mcp_servers`, is not edited: the install stops at it and says to write each server as its own
  `[mcp_servers.<name>]` table and houseCARL's as one plain `[mcp_servers.housecarl]`; the removal leaves it and says
  so.
- The read-back is Tomlyn's TOML 1.1 and .NET's JSON reader, not Codex's or Claude Code's own: a file one of them
  reads differently from the host is refused or let through on the reader's word.

## Pinned by
- `SetupConfigReadBackTests` — the read-back: the apostrophe, the JSON comma, the stops and that nothing changes, the
  stop at the write, every table of ours on removal, an entry not removed.
- `SetupSettingsTests` — the kept keys, the bytes that change, the entries that are replaced, and the copies.
- `SetupRunTextTests` — what the built exe says in the plan, the summary and a stop.
- `SetupUninstallTests` — what a removal takes and leaves.

## Where
`src/housecarl-setup/HostConfig.cs` (the registrations, the copy step), `HostRead.cs` (the read-back), `TomlFile.cs`
(the table finder), called from `Program.cs` (the check before the copy), `Plan.cs` and `Uninstall.cs`.
