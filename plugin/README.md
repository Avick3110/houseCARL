# houseCARL

houseCARL is an MCP server that exposes a Skyrim Special Edition load order at the data layer. It reads a Mod Organizer 2 instance's profile and presents every plugin record, every Data-relative asset, the compiled Papyrus, the SKSE plugin layer and the SkyPatcher, SPID, KID, BOS and FLM INI layers to an AI assistant as a set of tools. It is built on [Mutagen](https://github.com/Mutagen-Modding/Mutagen). The host is [Claude Code](https://claude.com/claude-code) or OpenAI Codex.

A write produces a new plugin in a new MO2 mod folder. Editing an existing plugin in place is an opt-in that names the file. MO2 does not need to be running. No plugin file handle is held between calls.

| | |
|---|---|
| Process | One C#/.NET 10 executable, MCP over stdio |
| Substrate | Mutagen.Bethesda.Skyrim 0.54.4 |
| Tools | 30 |
| Skills | 7 |
| Record coverage | 133 record types, 242 sub-structures, 497 polymorphic arms, 280 enums, generated at build time |
| Licence | GPL-3.0-only |

## Tools

All 30 tools carry the `housecarl_` prefix.

| Substrate | Tools |
|---|---|
| Records | `records` `check` `apply` `create` `remove` `forward` `copy` `write_seq` `create_plugin` `esl_flag` |
| Assets | `asset_status` `place` |
| NIF | `nif_inspect` `nif_set` |
| Papyrus | `compile_script` `decompile_script` |
| BSA | `bsa_list` `bsa_extract` `bsa_repack` |
| SkyPatcher, SPID, KID, BOS, FLM | `layer` |
| SKSE | `skse` |
| Nexus | `nexus_search` `nexus_mod` `nexus_graphql` `nexus_check_updates` `nexus_identify` |
| Session | `set_mo2_instance` `set_tool_path` `load_order_status` `update_status` |

Every operation is one call composed from orthogonal axes: select a set of records, project what to read, apply one of a fixed set of write verbs. There is no verb per job and no single/bulk tool pair. The axes, the predicate language, the write verbs and worked examples are in the [repository README](https://github.com/Avick3110/houseCARL#readme).

## Skills

Eight skills ship with the plugin: `/housecarl:<name>` in Claude Code, `$<name>` in Codex. Each is a `SKILL.md`, and all but `texture-reference` carry a `references/` tree. Reference corpora are read by grep, never loaded whole.

| Skill | Carries |
|---|---|
| `mutagen-reference` | The schema of every modelled record type: fields, types, cardinality, writability, enum values. Emitted by the same generator pass as the server's rulebook. |
| `papyrus-reference` | Papyrus, SKSE and shipped SKSE-plugin API signatures (PapyrusUtil, JContainers, MCMHelper, po3, SkyUI), 7,345 entries, from [papyrus-index](https://github.com/BellCubeDev/papyrus-index). A function the corpus does not carry is reported as absent. |
| `skypatcher-authoring` | SkyPatcher 8.0.1 INI grammar. |
| `spid-authoring` | SPID 7.3.0 `_DISTR.ini` grammar. |
| `kid-authoring` | KID 4.1.0 `_KID.ini` grammar. |
| `open-animation-replacer` | OAR 3.0.0 `config.json` / `user.json` conditions, submod priorities, DAR `_conditions.txt` conversion. |
| `skse-plugin-authoring` | Native SKSE plugin DLLs on CommonLibSSE-NG: lifecycle, event sinks, trampoline and Address Library hooks, native Papyrus functions, SE + AE + VR from one DLL. |
| `texture-reference` | Which texture slot of a Skyrim SE mesh shape the game reads and what it holds, by shader type, flags and the True PBR bit, each rule with its engine source; the texture-set record to mesh slot map. Printed from the table `nif_inspect`'s slot labels read. |

Dialogue and facegen are not skills. Their tools carry the bookkeeping: `check findings=["facegen"]` reports the dark, grey and black-face NPC bug one row per NPC, and the dialogue order rules are in [docs/dialogue.md](https://github.com/Avick3110/houseCARL/blob/main/docs/dialogue.md).

## Requirements

- Windows, x64.
- .NET Runtime 10.0, x64, from the [.NET 10 download page](https://dotnet.microsoft.com/download/dotnet/10.0). Take the x64 build: the download page offers arm64 by default on an ARM machine, and an arm64 runtime does not run the x64 server or the x64 setup utility. houseCARL ships framework-dependent — the server and the setup utility both — so setup needs the base runtime to start at all: if its window opens and closes with nothing in it, that is the missing runtime, so install it and run setup again. Running it from an open terminal instead shows the message, which the double-clicked window closes over.
- [Mod Organizer 2](https://www.modorganizer.org/) with a profile. MO2 does not need to be running.
- Claude Code v2.1.143 or newer (the terminal CLI, or the Claude desktop app's Code tab), or OpenAI Codex.

## Install

### From a release

1. Download `houseCARL-<version>.zip` from the [latest release](https://github.com/Avick3110/houseCARL/releases).
2. Extract it and run `houseCARL-Setup.exe`.
3. Select the host: `[1] Claude Code`, `[2] Codex`, `[3] Both`, `[4] Uninstall`.
   - Claude Code: skills to `~/.claude/skills/housecarl/`, server registered in `~/.claude.json`. The terminal CLI and the desktop app's Code tab both read these.
   - Codex: server under `%LOCALAPPDATA%\houseCARL\server\`, skills flat under `~/.agents/skills/`, server registered as `[mcp_servers.housecarl]` in `~/.codex/config.toml`.
4. Read the plan. Setup prints what it found on the machine and then every path it installs to, with what it will do there, and writes nothing until Enter; `q` quits.
5. Restart the host. The closing block says what was done at each path and what to do next.

Flags, for an unattended run: `--claude` / `--codex` / `--both` pick the host, `--yes` skips the confirm at the plan, and `--uninstall` removes instead of installing. A run whose input is redirected has nobody to answer a question, so it stops and names the flag that answers it rather than assuming one.

Updating: quit Claude Code and Codex first. Setup cannot replace a server a session is running; if one is, it stops and says so. Setup replaces each houseCARL folder whole (`~/.claude/skills/housecarl`, the Codex server folder, and each houseCARL skill folder in `~/.agents/skills`), so anything else in them goes, your own files too; only what the server saves beside itself survives a re-run: `houseCARL.user.json` (the saved MO2 instance, tool paths and in-place acknowledgements), its `.tmp` and `.corrupt.bak` copies, and the `results` folder. Put a skill of your own beside the houseCARL folders, not in them: at `~/.claude/skills/<name>/` for Claude Code, or at `~/.agents/skills/<name>/` for Codex, under a name houseCARL does not ship. The settings on houseCARL's entry in `~/.claude.json` and `~/.codex/config.toml` survive too: an `env`, a timeout, the tools turned on, off or always allowed, and houseCARL turned off in Codex. Setup sets only the path to the server on that entry, and in `~/.claude.json` its `type`; a config that already has them is not written to. One it changes is first copied beside it to a `.houseCARL.bak`, numbered (`.houseCARL.2.bak`) when that name already holds an earlier, different copy. An entry setup does not recognise as running `housecarl-mcp.exe` is replaced; its settings are then in the copy. Setup writes a config only when the host would load it with one houseCARL entry that runs the server: a config the host would not load, already or with the entry added (in `~/.codex/config.toml`, a server written inline or as dotted keys, or houseCARL's written as `[[mcp_servers.housecarl]]` or with an escape in its name), stops the run before anything is copied, and names the file and the place.

### By hand

The package is plain enough to install without the setup utility, which is the way out if the exe will not run on a machine. Done as below, it leaves the layout setup leaves.

1. Extract the zip. On a first install, move the whole `housecarl` folder to `~/.claude/skills/housecarl`. Over an earlier install, first delete everything in that folder except, inside its `server` folder, `houseCARL.user.json`, its `.tmp` and `.corrupt.bak` copies and the `results` folder; then move the contents of the new `housecarl` folder into it. Moving the new folder over the old one as it is merges the two and leaves old files in place. Either way the folder holds `.claude-plugin/`, `server/` and `skills/`, and Claude Code loads the skills out of it.
2. Register the server in `~/.claude.json`, under the top-level `mcpServers` object, leaving everything else in the file alone:

   ```json
   "housecarl": {
     "type": "stdio",
     "command": "<full path to server\\housecarl-mcp.exe from step 1>",
     "args": []
   }
   ```

   The path is the `.exe`, not the `.dll`, and its backslashes are doubled, as JSON requires.
3. Restart the host.

`~/.claude.json` is Claude Code's file — the terminal CLI and the desktop app's Code tab. The desktop app's plain chat is a separate surface with its own file, `%APPDATA%\Claude\claude_desktop_config.json`, which takes the same `mcpServers` entry; put houseCARL there as well if that is where you want it. Neither surface reads `~/.claude/claude_mcp_config.json`, so editing that file changes nothing and leaves the host spawning whatever server it had registered before.

Uninstalling: `[4] Uninstall`, or `--uninstall` with a host flag. It removes the houseCARL folders whole (`~/.claude/skills/housecarl`, the Codex server folder, and the skill folders the Codex record names) and the `housecarl` entry in `~/.claude.json` and `~/.codex/config.toml` — a config that holds the entry is copied beside it first, to a `.houseCARL.uninstall.bak`, numbered (`.houseCARL.uninstall.2.bak`) when that name already holds an earlier, different copy. Every houseCARL table in `~/.codex/config.toml` goes, wherever it sits. An entry setup cannot take out is left, its file is not written, and the run names it: in `~/.codex/config.toml` one written inline, as dotted keys, as `[[mcp_servers.housecarl]]` or with an escape in its name, and in `~/.claude.json` one in an `mcpServers` setup cannot read. Nothing else in either config changes, except `mcpServers` in `~/.claude.json`: the servers that stay in it keep the same values but may be spaced or escaped differently, and it goes too when houseCARL was the only one. Anything else in those folders goes with them, your own files too. `houseCARL.user.json` and the saved results sit beside the server and go with it; the patches houseCARL wrote live in the MO2 mods folder and are left alone.

### From source

Requires a .NET 10.0 SDK, feature band 400 or later, Windows and PowerShell.

```powershell
git clone https://github.com/Avick3110/houseCARL.git
cd houseCARL
./scripts/build-plugin.ps1
```

The script regenerates the rulebook, publishes the server framework-dependent with trimming off, bundles the skills, builds the setup utility, and packs `release/houseCARL-<version>.zip`. Install the output with `houseCARL-Setup.exe`, with `claude --plugin-dir ./dist/housecarl`, or through the bundled local marketplace descriptor. The `--plugin-dir` and marketplace routes read the plugin manifest: builds before v2.1.143 ignore the plugin's `displayName`, and loading a zipped plugin with `--plugin-dir ./x.zip` needs v2.1.128 or newer.

## Pointing it at a modlist

On first use, houseCARL asks for the MO2 instance folder, the one containing `ModOrganizer.ini`. On the `--plugin-dir` and marketplace routes the folder is a required plugin setting instead, so Claude Code shows a folder picker when the plugin is enabled and the server boots already pointed at it. Everything else follows from the folder: the mods folder, the active profile, and the load order. The instance can be changed at any time by asking.

```
> point houseCARL at D:\Modding\ARR

> which plugins override Hulda's NPC record, and what does each change

> drop iron sword damage to 12 in every mod that touches it, into a patch called IronRebalance
```

## Writing

Three lanes, mutually exclusive. `patch=` is the default: a new mod folder `houseCARL - <name>` holding one plugin, with existing files untouched. `into=` extends an existing houseCARL patch, and touches that patch only. `in_place=` overwrites the named plugin, including one houseCARL did not author; it keeps no backup and has no undo, and the first in-place write to a given plugin returns a confirmation instead of writing. An in-place or `into=` write is refused, file untouched, if re-serializing the unedited plugin would drop a subrecord or change its length; the refusal names the record and the subrecords. Four measured losses that carry no information are allowed: an all-zero LTEX `INAM` below form version 43, a deleted REFR's `NAME`, an all-zero REFR `XRMR`, and a RACE `PHWT` written back as its own leading bytes with an all-zero tail cut.

Every op is checked before any file is opened for writing: record type, field path, enum value, verb against cardinality, value range, writability, record identity, the target type of every FormLink. One failing op refuses the whole call. `dry_run=true` runs the full pipeline and stops before disk.

Each write lands as its own MO2 mod folder. Refresh MO2, review the plugin, sort it, enable it. houseCARL does none of those.

## Licence

GPL-3.0-only. See [LICENSE](LICENSE). Required by Mutagen (GPL-3.0-only, no linking exception), which houseCARL is built on and bundles. Third-party components and licences are listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) with corresponding-source pointers.

## Credits

- [Mutagen](https://github.com/Mutagen-Modding/Mutagen), Noggog. The Bethesda-format library houseCARL is built on.
- [papyrus-index](https://github.com/BellCubeDev/papyrus-index), BellCube. Source corpus for `papyrus-reference`.
- Zzyxzz (SkyPatcher), powerofthree (SPID, KID, BOS) and MaskedRPGFan (FLM). Public documentation the SkyPatcher, SPID, KID and BOS grammars were drawn from; FLM's rules come from its 1.7.0 source and 1.8.1's binary.
- DrHeisen. The `open-animation-replacer` skill, and two earlier skills since retired.

The grammar, the predicate language, coverage, the runtime layers and the internals are in the [repository README](https://github.com/Avick3110/houseCARL#readme).
