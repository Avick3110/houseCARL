---
updated: 2026-12-02
covers: [src/housecarl-setup/OwnedFolder.cs, src/housecarl-setup/Plan.cs, src/housecarl-setup/Program.cs, src/housecarl-setup/Uninstall.cs, README.md, plugin/README.md, packaging/START-HERE.txt]
---
# The folders setup installs

## What it is
Every folder houseCARL-Setup installs is houseCARL's whole: the Claude tree (`~/.claude/skills/housecarl`), the Codex
server folder (`%LOCALAPPDATA%\houseCARL\server`), and each skill folder setup puts in the shared `~/.agents/skills`
(a name the package ships, or one the Codex record names). `OwnedFolder` is the one door for all of them.

## Contracts
- An install first removes from each folder everything the package does not ship there (every link inside it
  included), then copies the package's files over what is left. Afterwards it holds the package's files and the
  server's own files, nothing else: a skill a newer version dropped, an old page inside a kept skill, an edit to a
  shipped page and a file somebody else put there all go. No record of files is kept or read.
- A file at a path the package ships is overwritten, never deleted first, so a copy that stops partway leaves the
  old file there and the folder still loads. A held one stops the run with the "fully quit" refusal; a read-only one
  is collected and named, and the run goes on.
- The server's own files are `OwnedFolder.ServerOwnFiles`: `houseCARL.user.json`, its `.tmp` and `.corrupt.bak`, and
  `results/`. An install keeps them; an uninstall takes them with the folder. With `HOUSECARL_DATA_DIR` set the server
  keeps them elsewhere, and none are in the folder.
- An uninstall removes the Claude tree and the Codex server folder whole, and the skill folders the Codex record names.
- In `~/.agents/skills` only the shipped names and the recorded names are touched. With no Codex record the shipped
  names are replaced and nothing else is removed. A record line that is not a bare folder name is dropped.
- A link inside a folder is removed as the link, on install and on uninstall, and what it points at is not touched. A
  folder root that is itself a link is written through.
- A file that will not delete is collected and named at the end, and the run goes on to the registration. A path
  the copy rewrote is never named.
- A package with no skills folder is refused before any write; the install also keeps the installed skills folder in
  that case, so a missing package folder never removes an installed one.
- The Claude install no longer writes `installed-skills.txt`; nothing reads it.

## Known limits
- A user's own file inside a houseCARL folder goes on install and on uninstall. The pages say to keep a skill of one's
  own beside the folders, at `~/.claude/skills/<name>/` or `~/.agents/skills/<name>/`.
- Another tool's same-named skill in `~/.agents/skills` is replaced, and a file another installer puts in the Codex
  server folder goes.
- A folder root that is a link to the user's own folder is written through, so anything else in its target goes.
  An uninstall over such a root removes the link only; the files stay in its target.
- A `housecarl` folder or manifest another tool wrote is taken as houseCARL's (`Detect.cs`).
- An older 2.x setup run after this one finds no Claude record and says the install predates recording.

## Pinned by
- `SetupFolderReplaceTests` — what an install leaves in each folder, the server's own files, links.
- `SetupSkillPruneTests` — the Codex record prune.
- `SetupUninstallTests` — what a removal takes.
- `SetupRunTextTests` — what the plan, the summary and the three pages say.

## Where
`src/housecarl-setup/OwnedFolder.cs`, called from `Program.cs` (install, the Codex prune) and `Uninstall.cs`.
