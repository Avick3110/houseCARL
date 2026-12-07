---
updated: 2026-12-07
covers: [src/housecarl-core/WalkParts.cs, src/housecarl-core/walk-parts.json, src/housecarl-core/OwnedChildUnion.cs, src/housecarl-core/AssetResolver.cs, src/housecarl-core/LooseListings.cs, src/housecarl-core/ArchiveReader.cs, src/housecarl-core/NifLinks.cs, src/housecarl-core/AssetWalkEdges.cs, src/housecarl-mcp/AssetWalk.cs, src/housecarl-mcp/AssetWalkWire.cs, src/housecarl-core/AssetSourceSelection.cs, src/housecarl-core/OffOrderAssetSource.cs, src/housecarl-core/AssetGlob.cs, src/housecarl-core/AssetLinkHarvest.cs, src/housecarl-core/AssetPathHint.cs, src/housecarl-core/AssetDataPath.cs, src/housecarl-core/Mo2SkipRules.cs, src/housecarl-core/ArchiveDiscovery.cs, src/housecarl-core/BsaArchive.cs, src/housecarl-core/VoicePath.cs, src/housecarl-core/VoiceCheck.cs, src/housecarl-mcp/AssetLayers.cs, src/housecarl-mcp/FileSelection.cs, src/housecarl-mcp/AssetResults.cs, src/housecarl-mcp/AssetTools.cs, src/housecarl-mcp/AssetArtifact.cs, src/housecarl-mcp/BsaTools.cs, src/housecarl-mcp/PlaceTools.cs, src/housecarl-mcp/ModsPathAddress.cs]
---
# The asset layer: which copy of a file the game uses

## What it is

FaceGen's own contracts — the FormID→path transform, the check's classes, what a dark face is — are in
[`docs/facegen.md`](../facegen.md), not here.

## Contracts

### Precedence

- **Loose beats BSA-packed.**
- **Among loose:** overwrite, then each enabled mod highest-priority-first, then the game's Data folder; first
  sighting wins, the same walk `Mo2LoadOrder.BuildFilenameMap` does for plugins.
- **Among BSAs:** the higher plugin load-order rank, with the archive filename as a deterministic tie-break.

`ArchiveDiscovery` ranks the archives off the same static profile the load order reads: the `[Archive]` set of the
INI the game reads (`GameIni`, see [`load-order-resolver.md`](load-order-resolver.md): the profile's own INIs or My
Games, SkyrimCustom.ini over Skyrim.ini per key) takes the low block, each active plugin's `X.bsa` and
`X - Textures.bsa` rank above it in load order, and each archive *filename* resolves through the same overwrite > mods
> Data map. An archive list that cannot be found is a surfaced warning, never a silent omission; so is an enabled mod
folder that exists but will not list, whose BSAs are left out of the scan under one warning naming it (the plugin
side of that fault is [`mo2-instance.md`](mo2-instance.md), *A folder that will not open*). The order build's
string-table winners (`GameLanguage.Read`) take the same archive list and ranks, so a change to the winner rule here
moves where plugin names are read from too.

### Visibility

Precedence decides which copy wins among files the VFS holds; visibility decides what it holds. MO2 maps the whole mod
folder, and USVFS skips two things: a file whose name ends with a skip suffix, and anything under a folder named as a
skip directory. MO2 also leaves three root names out of its own Data view (its Data and Conflicts tabs), though USVFS
still maps them: a root `meta.ini`, a root `readme.txt` and anything in a root `fomod\` folder. houseCARL follows MO2's
view, so these answer absent; a launched process can still open `Data\meta.ini`. The same names below the root are
normal files. `Mo2SkipRules.Hides` is that one predicate, and it says WHICH rule hid a path (`HiddenRule`: root name,
then skip folder, then skip suffix). It is asked where a path is resolved (`ResolveProviders`), where a folder is
walked (`EnumerateUnder`), where a root's top-level files are listed (`LooseRootFiles`) and before the named-folder
lane's loose probe (`OffOrderAssetSource`), so every consumer sees the same Data view. It is applied on the
Data-relative path and not inside a directory listing, because one listing cannot see a `.git` segment above it.

- **The skip lists apply to linked roots only**: a mod folder and overwrite. USVFS never links the game's own Data
  folder, so a real `Data\x.mohidden` is visible to the game and resolves like any Data file; the root names apply to
  Data too, as MO2's merged view drops them there.
- **Hidden is carried, not re-derived.** `ResolveProviders` keeps the roots whose listing holds the hidden name, and,
  for a shown name `x`, those holding only `x` + a skip suffix (MO2's Hide renames `x` to `x.mohidden`), off the same
  warm listing. `AssetHit.Hidden` and `PlacementResolution.Hidden` carry the rule and those holders (`HiddenCopies`);
  `Exists`, `Winner`, `Providers` and `Ambiguous` are unchanged, so a hidden copy counts nowhere. `EnumerateUnder`
  and `AssetGlob.Select` fill a `HiddenTally` with what the rule dropped in scope, counting a twin `x.mohidden` when
  the selector matches the `x` it hides. Every render reads that carried value, never probing a name: the
  `asset_status` ABSENT line, the walk, the NIF lanes and the json members through `AbsentWords` ("hidden by MO2
  (rule) in 'Mod'" where a root holds it, "no active mod or BSA provides" where none does); the rest call
  `HiddenCopies.Sentence()` directly (the archive-wins note, `links=`, the place refusal, the voice, script-binding,
  script-property and FaceGen checks), or `Unnamed()` where the line already names the holder (the `provider=`
  standing, a walk's or a named folder's own hidden copy). The json `hidden` object lists at most ten holders and
  counts them all in `holders_total`.

- **The lists are MO2's own**, read off `ModOrganizer.ini` (`skip_file_suffixes`, `skip_directories`) at each asset
  build: unset keeps MO2's defaults, `.mohidden` and `.git`; `@Invalid()` or a blank value is the empty list, which
  skips nothing; a value that is not a list keeps the default and is a build warning naming the key. An empty item is
  dropped, since it would hide every file. Explicit-paths mode has no ini and takes the defaults.
- **Only file names and folder names.** A folder named `x.mohidden` and Root Builder's `root\` are real VFS paths, so
  they stay listed. The three root names are MO2 constants checked before the lists, so an empty or custom list does
  not un-hide them. Archives are not filtered; the watch baseline stays the full listing, so hiding or unhiding a
  file between two calls is seen.
- One limit, said rather than papered over: an edit to the skip lists alone, with no mod, profile or file change
  beside it, is read on the next asset rebuild, not the next call.

**The order is injected.** `AssetResolver.Build` takes the roots, the enabled-mod priority list and the resolved
archives with their ranks. The BSA winner is only as correct as those ranks, which the service computes; the
resolver reads no profile.

### What an answer may claim

- **Every provider comes back, not just the winner.** `Ambiguous` is more than one provider, or a loose copy
  coexisting with a BSA copy — the one edge the common rule cannot promise under MO2's managed archives. It flags
  contention to verify, never a verdict.
- **An archive that will not read is named, never treated as empty.** It lands in `BsaFailures` and sets
  `ReadIncomplete`, which is the caveat an `Exists=false` depends on.
- **A loose root that will not read is named the same way.** A walk or a subtree listing that throws lands in
  `RootFailures` and sets `ReadIncomplete` too, so a root neither lane could read is said rather than silently
  omitted. **These lanes name the roots**, because a hedge that does not name the folder leaves the modder nothing to
  act on: `asset_status`, the three `skse` families, the SkyPatcher layer and the NIF batch, beside their archive
  failures; the check sweep, dialogue family included, at the response root above its family sections, beside the
  failed archives and build warnings of its facegen and scripts families; the `place`
  lane, above its rows, which is where its source-scan hedge points; `nif_set`'s no-copy refusals (a named source,
  the `*winner` pole, or no source), which share that hedge, under the error line (a text-only lane with no
  max_chars, so cut at the server default); and the create lane, under the coverage reports whose hedges depend on
  them. The dialogue and `place` hedges fire on a
  failed archive too, which those responses do not list, so they point at the named roots for the loose half only
  and send the archive half to `asset_status`, which names it.
  Whichever place, it is **once per response and in both transports**: a lane that names them twice in one document
  prints one list twice, so the response unions its families' or checks' lists and renders them once — a union, not
  whichever ran last, because two families in one call can answer off two asset builds. `BatchRender.CaveatBlockCut`
  is the one cut rule, with no transport and no caller's indent priced into it, and every json lane writes the array
  through `JsonWire.WriteCaveatCut` off that same cut — so the text lines and the json `root_read_failures` of one
  build name the same roots. The `skse` families cut their warnings and archive failures by it too, and the SkyPatcher
  layer its warnings: a block's lists share a quarter of `max_chars` max-min fair, each charged what its cut took.
  Bounding the json array against the json stream instead prices an element differently and the two counts drift
  apart, which is what the `skse` families did. A block inside a capped document is charged before that document's
  rows, never appended once its budget is spent. One exception, named as such rather than papered over:
  `ScriptPropertyCheck`'s per-property ".pex not on disk" reason has no block to point at, so it names the first root
  and counts the rest inside the sentence. A directory that will not even stat counts: `Directory.Exists` answers "not there" for one this account cannot reach, so an absence is trusted only where a
  readable ancestor lists the name as missing; the ancestor stats and their listings are memoized for the build — for
  THIS verdict only, never as a freshness baseline (see the watch below).
  **A memo never makes a failure.** Before a root is called unreadable the disk is asked again, uncached, so a name
  that has gone since the listing was cached, and a name that is a file rather than a directory, are absences like any
  other. It is filled lazily and kept for the life of the build, so a later
  call names a root an earlier one found unreadable — the flag is the build's, not the call's. **What clears it is a
  new build**, which `RefreshIfStale` makes when an archive or a warmed subtree changes and the service makes when
  the mod set or profile changes. Granting permission moves no mtime, so it clears nothing on its own: the modder
  toggles something in MO2, or restarts the server, and the next call reads the folder again.
- **One listing per loose folder per file view** (`LooseListings`, #1310). Every loose read a view makes — a resolve's
  warm, the `EnumerateUnder` walk, `LooseRootFiles`, the freshness check at the call's first file read, and an ENABLED
  folder's off-order probe — reads a folder off the view's one listing of it, taken at first touch and dropped with
  the view, so a file the view lists is never absent later in it, and one it resolves is never missing from its
  listing. Each enters a folder the one way, `LooseListings.Descend`: from the root's own folder (as the build keys
  it, never re-spelt) down through the listing of each folder on the way, so a folder the view listed as absent stays
  absent below it, and one it listed stays listed after it goes. A call holds one file view (`Frozen(listings)`), so
  one set of listings. A write takes a second set inside the write gate only when its first read there moves past the
  held view (load-order-service.md): an asset-only write's first in-gate file read, or a record write's in-gate pin
  once the asset build has moved; otherwise its reads before the gate and inside it share one listing. Outside a call, each
  `Capture()` or single-shot read is its own. A listing taken before a view began never answers it, and a folder that
  will not list keeps its failure for the view, then falls back to the stat-and-prove path.
- **A folder is warmed across roots top-down**, each root answered off the call's listings of its mod folder and of
  each folder below it that its parent lists as a directory, so a call warming many folders lists each directory on the
  way once, not once per folder per root. A warm watches, per root, the folder the subtree resolves from (its whole
  listing), or the folder whose listing lacks the next name (watched for it appearing) or holds it as a file (watched
  for it becoming a folder or going); a folder it only passed through on the way is not watched. The freshness check,
  which lists every watched folder into the call, decides which `LooseCache` subtrees a call may take as they are:
  a check that finds the build fresh marks the call's listings checked for every subtree warmed before it began (a
  warm counts once its watches are in place), as long as the whole listings the subtree resolves from are still the
  watch's baselines. Any other subtree — warmed after the check by another call, or met by a call with no check (one
  outside a call, or a read under another call's write, #1128) — is warmed again off the call's listings and replaces
  the build's. That keeps a listing and a resolve agreeing by construction, not by a refresh rule, and costs a checked
  call nothing more; a per-root record per subtree would cost about a gigabyte on a dev-size `meshes` census.
- **The walk is top down over the call's listings**: a folder's files in listing order, its folders queued after it,
  the order a recursive enumeration yields, so a capped walk keeps the same matches. A subfolder that is not found
  (gone since its parent listed it, or a junction to nowhere) is skipped, as the enumeration skipped it; the prefix
  folder, or any subfolder that refuses, ends that root's walk with "could not walk", keeping what it took before,
  as the enumeration did.
- **One folder's top level is the same walk with no descent** (`EnumerateTopLevel`). It takes the same roots, the same
  listings, the same hidden rules and the same failure naming as the walk; it queues no subfolder, and an archive entry
  below the folder is not in it. So its answer is the walk's answer restricted to that level, and its cost is one
  directory listing per loose root rather than a subtree each. A runtime-layer format that reads one folder and does not
  descend goes through this door rather than a glob over the whole tree (R40); on dev that is 44 ms and 1,886 paths
  against 1,150 ms and 326,776 for `EnumerateUnder("")`, each read with the run's listings already warm.
- **A freshness baseline is read at the warm, never off an older memo.** Every directory a warmed subtree puts under
  watch is baselined by what that warm reads — the call's listing the warm read, which is also what
  the answer came from; on the fallback path, the whole listing for a root's own copy, or for a root that has nothing
  there, two stats on the missing name (no directory, no file), taken only once the absence is proved; where it is
  not (a name listed that will not stat, or an ancestor that stats but will not list, both of which look absent to
  the two stats) the root is a named failure and nothing is watched. A memo from an earlier call (outside a call, an
  earlier `Capture()`) answers the
  absence VERDICT and nothing else, because it can predate the warm by any number of calls, and a baseline older
  than the warm makes a file that goes and comes back invisible for the life of the build.
- **A bad path fails loud.** `NormalizeQueryPath` refuses a drive-rooted or `..`-escaping path naming the input, and
  collapses `.` and empty segments so the loose walk and the archive-table match answer for one set of files. A last
  segment of only dots or spaces, which Windows opens as no name, is refused. The loose lookup spells each segment as
  Windows opens it (the last loses trailing dots and spaces, any other one trailing dot), so it finds the file a file
  open would; the archive match and the reported path use the path as asked.
  `ValidateRelPath` exposes that one validator to the place lane, whose destination is `LooseListings.OnDisk(modRoot, rel)`.
- **One join of a Data path onto a disk folder.** `LooseListings.OnDisk` is the join a Data-relative path (or a
  folder name) takes onto a disk folder in: the resolver's loose roots, paths and walks; the off-order lane and
  `source_provider`'s folder gate; the write lanes (`place`, `nif_set`, the carries, `.seq`, `bsa_extract`); output-folder
  discovery and `into=`, with their `Scripts`, `Source\Scripts`, `SEQ` and `meta.ini`; plugin locate, `mod=` included;
  archive discovery; the `Strings` tables; owner meta; `update_status`'s `meta.ini`; the SKSE `meta.ini`, loader and
  dependency probes; the Papyrus source roots and compile output. It needs no file view, so none of these builds one.
  Four joins inside those lanes still use `Path.Combine`: a DISABLED mod's folder among plugin locate's candidates
  (`Mo2LoadOrder.CandidateFolders`), the `<stem>.esp` inside a houseCARL folder on `into=`'s fast path
  (`ResolveOwnedPatchFolder`), the `Scripts` or `SEQ` subfolder of an `out_path=` folder
  (`SubfolderOutputContract`), and the Data `Strings` folder a plugin falls back to (`GameLanguage.FoldersFor`).
  Joins outside these lanes still use `Path.Combine` too, among them the instance layout, game INIs and profiles, and the
  folders and plugin paths the reshape and BSA writes make (`RecordWrites.cs`, `RecordReshape.cs`,
  `BsaTools.cs`). On Windows the join is the plain one,
  today's string; a case-folding match per segment is where a case-sensitive file system would need one, not built here.

### One build per call

- A build holds **string sets only** — each archive's table copied out and the reader dropped — plus a lazily warmed
  per-subtree set of loose filenames. **Zero archive handles at rest.**
- `RefreshIfStale` re-stats the active archives and re-lists the build's **watched directories**, and swaps one
  reference. A changed archive or mod *set* is an order change, and the service rebuilds the resolver. Warming a
  subtree puts one directory per root under watch, and the watch is made of **names**, never of a directory's
  last-write: that timestamp comes off a clock coarser than a write next to a delete, so two different listings inside
  one tick would read as no change. A root whose copy of the subtree IS on disk is watched by that directory's whole
  listing, so any file coming or going is seen. A root that has nothing there is answered by the deepest ancestor that
  lists and does not hold the next name, and only THAT name appearing counts — so a root with nothing under `meshes\`
  at all lands on its own mod folder, and an unrelated file written beside it does not throw the build away. A
  name a plain FILE holds is a real absence too, watched for the name becoming a directory. The cost is one listing per
  watched DIRECTORY: it grows with the directories that ANSWER — one per (root, answering directory) pair — and not
  with roots times subtrees. Which directory answers is what decides how far that collapses: roots answering from one
  shared ancestor, typically their own mod folder, add nothing for further subtrees, while roots whose deepest listing
  ancestor differs per subtree (two subtrees under different `meshes\` subfolders) add one each, as does every root
  that PROVIDES the subtree. Two paths are watched whole rather than by name — a subtree a root provides, and the Data-ROOT subtree, where
  the mod folder's own listing IS what resolution reads, so there a top-level file does discard the build. One thing
  this cannot see, by the same rule the failure lanes already state: a name that is listed, is no file, yet will not
  stat is a root failure named on the build, and giving the permission back moves no name, so only a rebuild clears
  it. A loose file's BYTES are never cached, so a rewrite needs no invalidation at all.
- `Capture()` pins one build as an `AssetView`, so a batch's hits and its `BsaFailures` cannot describe two builds.
  The view holds no handle, which is what lets the service enumerate, read and parse outside `_gate`.
- **Existence is the pinned build; bytes are read when used.** Which copy exists and wins, `BsaFailures` and
  `ReadIncomplete` come from the build. A view's bytes come from its archive reader (`ArchiveReader`): a provider's
  bytes (`ReadSource`), one entry of a named archive (`ReadEntry`, the raw `place` path included), and the off-order
  lane's root-archive probe. `bsa_list` and `bsa_extract` (`BsaArchive`) and the string-table listings
  (`LocalizedStrings`) open their own Mutagen reader instead; every one is `SharedRead.Archive`, whose opens share
  Delete, so a read never blocks a `bsa_repack` commit of the archive. The reader
  is the view's own, empty at `Capture()`: it opens an archive at the view's first read of it, keyed by full path,
  keeps the Mutagen reader (which holds no handle) and looks entries up by folder, or through one whole-archive table
  when the archive has no such folder, no folder names, or no folder index (first spelling of a name wins), and never
  stats that archive again for the view's life; each read takes the entry's bytes off the file as it is then. An archive that will not open
  is tried once and answers every read with the same sentence. Loose bytes are read off disk at the read.
- **The asset door's memory rule:** each archive's table is read at most once per asset view, besides the build's
  own read, and no reader, table or handle is kept between calls. Each `Capture()` makes one reader, and every lane
  that reads bytes captures its view once per call, so a warm call reads each archive once; a lane that captured
  twice would read an archive twice, which costs time and changes no answer. The build parses each archive's table
  itself (`ReadArchiveTable`), so a call that builds or rebuilds the view reads an archive it also takes bytes from
  twice. `bsa_list`, `bsa_extract`, `bsa_repack` and the record side's string-table reads keep their own
  readers.
- `Frozen()` is a member-wise copy holding the current build's snapshot: its views keep that build's roots and mod
  set whatever the resolver it was copied from refreshes to later. Loose contents are not frozen: it shares that
  snapshot's `LooseCache`, and reads every folder off the one set of call listings it holds, so a folder is listed at
  the call's first touch of it, not when the copy was made. A call's file view
  holds one.

### Naming a source

`AssetSourceSelection` is the one policy for which provider a read comes from: the sole provider (contention is a
refusal — the caller chooses), the VFS winner, or a named provider.

- **The named pole is answered first**, ahead of the empty-universe return, because a disabled mod's copy is exactly
  a path nothing enabled supplies.
- **Naming is the consent, and the only door.** `OffOrderAssetSource` reads a named mod folder's disk directly —
  loose file first, then its root archives — and is consulted only under that pole, so a mod nobody named can never
  contend silently or be reported as the winner. `PlacementSource.OffOrder`/`OwnerEnabled` carry that the copy is
  one the game is not loading, and which reason it is: an unticked folder, or an enabled one whose archive no plugin
  binds or whose folder did not list this build. `OwnerEnabled` is set for every find in an enabled mod, so an
  enabled mod is never called unticked. An ENABLED folder's loose copy and root archives are read off the call's
  listings, so the probe finds only what the call's listing holds; where the copy's folder will not list, the file is
  stat'd directly, the only evidence there is. An unticked folder itself is listed directly at each probe, never
  memoised. Either way the root archives are probed through the view's archive reader, which holds their tables
  for the view.
- **Hiding applies to a named folder whatever its tick.** The lane asks `Mo2SkipRules.Hides` before its loose probe; a
  loose file it hides (or the folder's `x.mohidden` when `x` is asked) is never read, and the lookup ends
  `OffOrderReason.Hidden` with the rule, unless one of the folder's root archives has the path, which answers as
  before.
- **Reserved names mean the layer, never a folder.** `overwrite`, `Data` and an active archive's filename are
  answered by the built universe and never reach disk, so a mod folder called `Data` cannot shadow the layer. An
  *enabled* mod folder name is deliberately not reserved: falling through reaches that folder's own root archives,
  including ones no active plugin binds. A trailing dot or space is refused, because Windows strips both and
  `mods\Data.` opens `mods\Data`.
- `OffOrderReason` is a **closed enum**, one value per exit, so a new outcome is a compiler error at the render
  rather than a false sentence. Its unreadable case carries a name and a cause as data: a folder, file or archive
  that will not read is an unknown, and calling it "this mod does not have it" is the silent-wrong-answer class.
- **Refusals name providers, never on-disk paths**, which go stale between resolve and read. `ModsPathAddress`
  covers the other direction: a raw path into MO2's mods tree reads past the VFS, so it is refused and the caller is
  handed the address form — mod folder name plus Data-relative path — that every pole takes.
- `AssetSourceSelection.Describe` is the one formatter for a provider in any list a selector is read out of: the
  name in **double quotes**, which Windows forbids inside a name, with the kind outside them. The printed token is
  the token a selector accepts.
- `*winner` selects the winner pole. `*` is illegal in a Windows name, so the pole and provider-name spaces are
  disjoint by construction and a bare `winner` always means a provider called that.
- `*all` (`AssetSourceChoice.AllToken`) is every provider's copy, read only by the texture form (`TextureAsk.Parse`);
  every other lane parses it with `AssetSourceChoice.Parse`, where it is a provider name no folder or archive can have.

### Selecting a set of paths

`AssetGlob` turns one selector into the paths it names: enumerate the literal directory prefix, keep what the
pattern matches. `*` within a segment, `?` one character, `**` across separators, case-insensitive against the whole
Data-relative path, compiled `NonBacktracking` because `**` nests quantifiers. A selector with no literal directory
prefix walks from the Data root: `**/*goldbrand*` is "where does a file with this name live", across every loose
root and archive table. `*goldbrand*` stays one segment deep, and when it matches nothing the note names the `**/`
form. A bare name with no wildcard (`0004.nif`) that matches nothing is pointed at `**/0004.nif` only when that form,
capped at one match and narrowed to `provider=`, finds a file; otherwise no glob is named. That probe has no literal
prefix, so on a miss it is one more whole-order walk. The one bound is a contract: the enumeration is **bounded by matches, not candidates** — the pattern filters
inside the walk, which stops at the cap. A whole-order walk measured 2.4 s warm loose and 0.4 s for every archive
table over 326,491 paths, so the bound, not the prefix, is what keeps a sweep affordable.

`provider=` narrows the same walk to one provider's files: a loose root by name, and every active archive whose
filename it is or whose MO2 layer it names (`AssetSourceSelection.NameMatches`, the rule `source_provider=` uses), so
a mod name covers the archives it ships, and `Data` covers the Data folder's loose files and the base-game archives
(their owning layer is `Data`). Alone it walks the provider's whole tree; with `under=` it walks only
beneath those selectors; beside `paths=` or `formids=` alone it walks nothing and only reads those rows. A name that is not in the active load order (a disabled mod, an inactive archive, a typo) is refused by name, since
it would walk nothing. Each row is
still resolved against every root, so the provider's standing is a reading of `AssetHit.Providers`, no new
resolution, matched by name as the walk is: **wins** when the winning copy's name matches the provider, **shadowed**
when the provider ships a copy and the winning copy's does not (the row names that winner; an archive's copy is
shadowed by its own mod's loose copy), **hidden** when it ships no copy but holds one MO2 hides (`AssetHit.Hidden`
names it among the holders; the text line names the provider and the rule, "holds it, hidden by MO2 (…), so provides
nothing"), **not provided** for an explicit path it does not ship. The standing rides the text row as one line, the
json row as `provider_standing` (`wins`, `shadowed`, `hidden`, `not_provided`), and the artifact as a
`provider_standing` column (null with no provider and on an error row; the json member is absent in both cases). A mod's `.bsa` files are themselves loose files in its folder, and MO2 maps them into Data, so they are
part of what the mod provides.

The selectors together (explicit paths, `under=`, `formids=` pairs, `provider=`) are one component,
`FileSelection.Select` (#1318): given the capture `AssetLayers.CaptureForSelection` took (the call's view, the
`formids=` seeds it was taken for, and their face answers read over the pin taken with it), it returns the ordered
entries, the selector notes and the provider refusal. Given a path bound, its `under=` or whole-provider enumeration
stops once its matches fill what the rows before them leave of the bound, plus one, and it returns `StoppedAt`: one
past the bound, or the selected count when that is more. Those matches count paths already selected (an overlapping
`under=` selector, or an explicit path inside an `under=` folder), so after dedup the selection can hold fewer than
`StoppedAt`, even no more than the bound. Explicit paths and `formids=` rows are never cut; they only leave that
enumeration less room. The refusal that words
the stop is the caller's: `asset_status`'s advice names its own parameters (`under=`, `paths=`, `formids=`,
`to_file=`, `counts_only=`, `limit=`, `offset=`). It captures nothing and reads only through the view it is handed,
so a tool that calls it selects the same files with the same notes and the same refusal as `asset_status`.
`decompile_script` is the second caller (`AssetLayers.SelectScripts`; papyrus-decompile.md, "Selecting the
scripts"), and words its own stop. `nif_inspect` is the third (`AssetLayers.SelectMeshes`; nif.md, "Selecting the
meshes"), with `formids=` too, and words its own stop. `paths=` is the one name for this list on all three (#1287,
#1081); the retired `asset_paths=`, `mesh_paths=` and `nif_inspect npc=` are refused in one sentence.
`asset_status` keeps the capture, the window, the declared-cost refusal and the resolve; the walk takes its seeds from
`asset_status`'s rows, so it selects through the same component.

`exclude=` is the selection's one minus term (`FileExclusion`, #1319), SPEC §2.2's exclusion under the name `check`
uses, on all three callers. Its entries are Data paths (a file, or a folder and everything beneath it, as an `under=`
plain path is) and globs (`AssetGlob.Matcher`), or one `@file`, matched ignoring case and slash direction; it removes
every row it names after the selectors ran, an explicit `paths=` row included (`SelectedFile.Given` keeps an explicit
row's place in the list given, so `nif_inspect` and `decompile_script` drop exactly that row). A row with an error is
never removed. It does not narrow the path bound: the enumeration it subtracts from is bounded first. "What a mod ships
that a walk does not reach" is two calls: the walk writes its nodes with `to_file=`, then `provider=X
exclude=["@<that file>"]`. It departs from `check`'s refusals, by Aaron's ruling (DECISIONS 2026-11-11 (20)): an entry
the selection does not hold is counted in a note ("exclude= removed N of the M selected path(s); K of its E entries
matched no selected path"), because most of a reached set is other mods' files, and an exclusion that empties the
selection answers zero rows. A blank or non-Data-path entry is refused, and the list door's own refusals hold (an
`@file` beside inline entries). A `path` artifact with no rows, a walk that reached no file, is the empty set here
(`ListKind.Exclusion`), not the door's no-rows refusal. What the file's paths cannot say leads the selection's notes,
read off its manifest: a walk note that says its rows are short of what it reaches (`WalkCut`: `walk.max_nodes`,
`walk.depth`, the path bound, a `walk.through` left-out line counting edge-kind rows, a mesh whose links or a script
whose parent was not read) makes the file a lower bound, while a left-out line counting record types only, NPC
boundaries and unfollowed form links are the walk's own definition of reached and say nothing. Two known limits
(DECISIONS 2026-11-12 (6), calls C and D): a record the walk could not read, or whose links, children or voice it
could not read, writes no note `WalkCut.Says` matches, so its file is read as whole; and a file with many cut notes
leads with one lower-bound note per cut note. The epoch is compared into a note, never refused: a file with no epoch
says it carries none, so whether it was written on this build is unknown, an order this call cannot read says it
could not compare, an epoch an older houseCARL wrote says it cannot be compared, and another build's says the file may
not hold what its call answers now; either way the rows still come (DECISIONS 2026-11-11 (20), Q3 (a)). With no load-order
selector at all (a file on disk, a walk seeded by `records=` alone) the note still says it removed nothing. An empty
`exclude=[]` is unset, as the other selectors read an empty list. The `to_file=` and spilled files of `asset_status`
(rows and walk) and `nif_inspect` record it in their query echo as `exclude`, the `@file` or the inline count; a
call without it writes no such key.

The `counts_only=` census has two layer tables: the layers that **win** paths and the layers that ship a copy another
layer wins over (**shadowed**), each layer counted once per path, so a mod's loose copy beside its own archive's copy
is one layer that wins. What a layer provides is its winning count plus its shadowed count. With `provider=` the
census adds `provides / wins / shadowed` for that provider; the tables count by MO2 layer, not by provider name.

`bsa_list` and `bsa_extract` `under=` use the same grammar through `AssetGlob.Matcher`, over one archive's own
listing. The match bound does not apply there: the listing is already finite and already read. `*` still stays within one segment, so `**/*.pex` is the form that finds an archive's scripts. A plain path
matches that file or everything beneath that folder. As in `asset_status`, each selector that matches nothing is named,
and a blank or bad selector beside a usable one is noted while the rest answer; only a call with no usable selector refuses.

`AssetLinkHarvest` is the other selector: every asset path a set of records declares, from a generic
`IAssetLinkGetter` walk over each record's property graph. Generated coverage, not a per-record-type field list. A lazy
list that throws a parse fault as it is stepped ends there: the harvest's `unread` names the first such list, and the
paths before it, and in every other part, are still answered.

### Voice paths

There is no Voice/Lip/FileName field on INFO or DialogResponse anywhere in the Mutagen corpus: a line's audio is
resolved by filesystem convention, so a byte-valid INFO with no `.fuz` on disk plays nothing. `VoicePath` is the
pure transform that says where it must live, following xEdit's `InfoFileName`:

```
Sound\Voice\<defining plugin>\<VoiceType>\<QuestEDID[..10]>_<TopicEDID[..15]>_<00+6hexLocalID>_<ResponseNum>.fuz
```

The folder is the **defining plugin** in the INFO's FormKey, with extension, never the conflict winner; the id
segment masks the load-order index byte to `00`, as FaceGen does; both EditorID segments are truncated and may
legitimately be empty (a topic with no EditorID gives the real `__` shape). One stated assumption: the on-disk voice
folder is taken to be the VoiceType's EditorID — true for vanilla and every mod checked, and the first thing to
revisit for a wrong "place audio here" path.

`VoiceCheck` resolves the rest of the graph (parent topic off the written patch, voice type through
`INFO.Speaker → Npc.Voice → VoiceType.EditorID`, quest EditorID off the topic), and every miss is a *named*
undetermined reason, never a false "fine" — including a line that borrows another INFO's `ResponseData`, which is
voiced but not computable here. It runs after a create that already succeeded, so a whole-check failure rides
`CheckError` and is never thrown.

### Archives

Reads go through **Mutagen's own in-process reader**; only repack drives **BSArch**, because Mutagen 0.53.1 exposes
no writer. Reads do not shell BSArch: its unpacker is stricter than its own lister and than the engine.

- **List and unpack cross-check the header's own declared file count**, read directly because Mutagen's public
  `IArchiveReader` exposes no count, so a mis-parse down to a short or empty list fails loud.
- **Unpack is path-traversal-guarded and content-aware:** an entry resolving outside the destination refuses loud, a
  byte-identical file is skipped, and a single entry is bounded at 2 GB so a corrupt header cannot OOM the process.
- **Unpack does not replace a file it finds there (#1437).** `out_path=` may be a mod's own folder, whose loose files differ from its
  archive's. A first pass compares every matched entry with what is already at its path (a plain join through
  `LooseListings.OnDisk`, so the volume decides whether case matters) before anything is written: a different file, or one that cannot be read, refuses the whole
  unpack, and every such file comes back as data (`BsaResult.Differing`), named in the answer and cut at its size
  with the full count. The traversal, 2 GB and header-count refusals run in that same pass, so they too write
  nothing; the header check counts those files. Each write is staged (`AtomicFile.WriteAllBytes`), so a failed one
  leaves neither a part file nor a temp at its path. The compare is a snapshot: a file that appears at a path between
  the compare and the write is replaced (`AtomicFile.Commit`).
- **Pack is non-destructive, on provenance.** BSArch writes to a houseCARL scratch cleared before the run, and a
  stuck stale one refuses up front, so a non-empty scratch after a zero-exit run is *this* run's. A non-zero exit is
  a failed pack whatever it left behind. Only then is the header count checked against the source scan and the
  target swapped.
- **An unknown format token refuses** rather than coercing to `-sse`.

### Writing into the VFS

`housecarl_place` and `housecarl_nif_set`'s default lane write into a houseCARL-owned MO2 mod folder; the source
copies are never touched, except the folder's own copy, which a `housecarl_nif_set` edit built on it overwrites. A file already at a placed path in that folder is replaced, and `housecarl_place` says so
on the row (`replaced`, `replaced_same_bytes`, `replaced_note` in json) from what `AtomicFile` found when it swapped,
not from who wins the order: a different file (no backup), the same bytes (nothing lost), or the file an earlier row of
the same call placed. Not a refusal: re-placing into your own folder is the ordinary loop. `housecarl_nif_set` alone has an in-place lane: a consent-gated opt-in keyed on the resolved file
path, declined for an off-order copy. The write is crash-atomic and the on-disk size is checked against the bytes.

`housecarl_nif_set` with `into=` and no `source_provider=` edits the destination folder's own copy when it holds one,
so a second edit builds on the first, as an editor edits the file it has open (#1439). The `into=` folder resolves
before the source pick, so its refusal comes ahead of the mesh's, and its copy is asked for through the one source
policy by the folder's real name: the order first, then the off-order lane (loose, then the folder's own archives). A
copy MO2 hides is not read, and the winner is edited: a `.mohidden` twin is left beside the write, while a copy a
skip rule hides by its own path is the write's path and is written over. A refusal over the folder's copy (it or the
folder will not read, it is not a mesh that opens, or an op refuses on it) writes nothing, and names
`source_provider='*winner'` as the way to start again from the winner only when the winner is another copy and, for a
refusal from the edit itself, one that takes the same ops. A copy `source_provider=` names is the one edited: the
folder's own (by its name, or `'*winner'` while the folder wins) is built on as above, and any other is written over
the folder's, the answer saying the folder's copy was replaced only when the `PriorFile` the write returned is a
different file (the same bytes lose nothing, and say nothing). `NifSetResult.FolderCopy` (edited, replaced or
neither) is the one fact the answer's sentences about that copy come from. `patch=` reads no folder: it cuts a fresh
one only once the edit has verified.

**"Wrote it" is not "it wins".** The response states the current winner and what the caller must still do, in five
arms, because collapsing them makes four of them wrong: nothing else provides the path; the destination folder
already wins (a re-place; whether a file was replaced is the row's own line, above); MO2's overwrite layer wins, which sits above every mod so neither enabling nor sorting
reaches it; a BSA or the game's Data folder wins, which any enabled mod's loose copy beats at any priority; or
another mod wins, which a *fresh* folder out-ranks on enable — MO2 registers an unseen folder at the highest
priority. `PlaceWire.WinnerLine` and `EnableAndSort` are the one home, because the JSON transport carries them
verbatim.

An `into=` folder owes what its `modlist.txt` standing says, read when the destination resolves
(`OutputLocations.RiderFolder.Standing`, from `Mo2ModList.StandingOf` by the folder's own name), never from the lane
(#1473). Against a loose winner in another mod:

| standing | enable | sort above the winner |
|---|---|---|
| unlisted | yes | no: MO2 registers it at the highest priority |
| disabled, slot above the winner | yes | no: enabling keeps the slot |
| disabled, slot below | yes | yes |
| enabled, slot above | no | no: it wins once MO2 picks up the new file |
| enabled, slot below | no | yes |
| `modlist.txt` absent | if not enabled | if it sits below |

Against overwrite, a BSA, Data or no winner, only the enable column applies. `ModListStanding.EnableFor` and
`SortAbove` are the table; the nif_set arms, `WinnerLine` and `EnableAndSort` compose their sentences from it.
`compile_script`, `write_seq` and `bsa_repack` drop "enable it" for an `into=` folder already enabled.

### From a link to a Data path

A path a file names is not always Data-relative: one FaceGen NIF carries `Actors\…`, `textures\…` and
`data\textures\…` in its slots. `AssetDataPath.For` is the one door from such a string to the Data path the game
opens, keyed by link kind (texture, model). A leading separator is dropped first, as `asset_status` drops it. A
relative string loses a leading `data\`, and what follows must then start with the kind's root folder; with no leading
`data\`, the root is added where it is missing, by Mutagen's root name and its test, which has no separator boundary
(`TexturesHD\…` counts as rooted). A folder named `data` deeper in a relative string is part of the path:
`textures\mymod\data\foo.dds` stays as it is. A drive-rooted string goes through Mutagen's typed asset link, which maps
it through the last `data` folder in it and needs the root folder right after that folder; one with no such folder is refused. The
record harvest still reads Mutagen's `DataRelativePath`, which also cuts at a deeper `data` folder. The door's result
then passes `NormalizeQueryPath`, so a `..` or no-name segment is refused too. A refusal is one line naming the string,
why, and to give the path from the root folder on, never a dropped link. `NormalizeQueryPath` itself is unchanged: a modder's own path is Data-relative as typed. `nif_inspect`'s
paths section and the root-prefix hint below go through the door.

### A mesh's links

`NifLinks.Read` is every file one mesh names: each texture-set slot, each effect-shader texture (source, greyscale,
env map, normal, env mask), and the root node's `HDT Skinned Mesh Physics Object` and `BODYTRI` string extra data.
Only the roots are read for the two strings, because FSMP reads only the root's own extra data. Each string goes
through the door above by kind: a texture as a texture, `BODYTRI` as a model (meshes-relative), an SMP XML as
Data-relative through `ValidateRelPath`, never typed (a typed texture door would put it under `Textures\`). A string
the door refuses is a link with its reason, never a dropped one; a null, empty or whitespace-only string is no link.
It returns one link per site; `NifLinks.FirstSites` keeps each file once, at its first site, for `links=` and the walk.
`nif_inspect`'s paths section lists every site through the same reader, resolve and line ([nif.md](nif.md)).
`asset_status links=true` reads the winning copy of every present `.nif` row and lists them, each Data path with its
winner; with `provider=` the heading says the links are the winning copy's, whatever `provider=` names (the named
mod's copy is not read). A plain row is unchanged. A `to_file=` or
ceiling-spill artifact row carries the same `links` member (and the manifest's row schema names it only then);
`counts_only=` has no rows and refuses `links=`.

### A head's slot 6

The links reader takes the mesh's Data path where the caller has one. At a FaceGen key
(`meshes\actors\character\facegendata\facegeom\<P>\<name>.nif`, `<name>` the eight-hex form with index byte `00`,
`NifLinks.Read`), the texture-set slot 6 of a FaceTint-type lighting shape carries the head's key
(`NifLink.Face`): at head attach the engine replaces that slot's texture with the `.dds` at the same folder and name
under `facetint\`, with no fallback to the string (2026-12-07, #1569; a static decompile, `FUN_1403bc400` and
`FUN_1403b8bb0`). Both path builders take the same root NPC, file name and id, so a head is drawn with its own key's
tint whichever NPC draws it, and the mapping needs no record. `NifLink.Loads` is that tint there and the string's
Data path everywhere else, and every reader takes it: `ResolveLinks` resolves it, `FirstSites` keys the site by it,
and the walk follows it, so a walk from a head reaches the keyed tint, not the string's file, and a walk from an NPC
meets the tint it already added through the face door once. The walk asks the drawn answer below for each head it
reads off its own pinned index, and a tint node it adds from a head no NPC draws carries the note
`no NPC in this order draws this head` (or why that was not read) in text and json. Each line still prints the string as stored and its Data
path, marked `not loaded`. Whether an NPC in the order draws the head is `FaceGenCheck.NpcAt`: the folder is a
plugin in the order, the FormID's winner is an NPC (or of a class the index did not see, as the sweep's file half
counts it), and that NPC takes no traits from a template (`NpcFace.DrawsFromTemplate`), since the engine draws a
templated NPC with its template root's head. The index answers the first two; only a key that could be an NPC has its
winning body read. It is read off the call's index the first time a head site is met (`AssetLayers.HeadDraws`), so a
call with no head reads no record. That first read takes the bodies of every head the call has named
(`HeadDraws.Expect`: the paths, the under= or formids= rows of the window or file, the walk's mesh nodes) in one
gather, so each plugin's NPCs are walked once per call however many heads it reads, and a head met again reads none;
a head the call did not name gathers again with any not yet read. Where no NPC draws the head, the line says so instead of a standing. Where a plugin the order
excluded as unreadable defines or overrides the key after its winner (`IndexView.ExcludedTouchers`), it may hold the
NPC, so the drawn answer is not given: the line keeps the tint's standing and says it was not read, naming the plugin.
The same holds where the head's own plugin was excluded and no list names it at the key: one that would not open, or
whose record headers could not be walked, lists no keys (one whose list lacks the key is hedged too). The line says the
same when the order's records could not be read at all. On json the link keeps `raw` and `data_path` (and `error` where the
string names none), adds `loaded: false`, and moves the standing into a `face_tint` object: the tint's `data_path`,
`drawn` (null where it was not read, with `drawn_error` saying why), `exists`, `winner` and the hidden-copy words; the
link itself carries no `exists` or `winner`, and the text prints no winner on its `data path:` line. A mesh with no Data path (a file on disk
outside the mods tree), a name off the key form or with a foreign index byte, and every other slot read as before.
Known limit: the engine replaces only the shape a Face-type head part names; the reader cannot see head parts and
treats every FaceTint slot 6 in a head as the face's.

### Walking the links

`asset_status walk=true` is SPEC §3's construct with a second edge kind, record or file → file
(`AssetLayers.AssetWalk`, `AssetWalkEdges`). It seeds from the selection (every row the selectors chose) and from
`records=`, read through the `from_source=` pole list the copy uses (`BuildSourceChain`; default `winner`, a plugin
in a disabled mod by name). From a record it follows a link only when the link sits in one of the record's **part
fields**, plus the record's **child records**, into any plugin, to `walk.depth` hops (default 16, a safety cap; past it
records are counted in a note), with no seed-plugin rule (DECISIONS 2026-11-08 (20), part fields). The part fields
are data, not code: `walk-parts.json` in housecarl-core, embedded and read by `WalkParts`, maps a record type (the name
a read reports) to the field paths whose links hold a part of it, plus `*` paths read on every type: an NPC's head
parts, hair colour, face texture, skin (`WornArmor`), outfits and far-away model; a head part's extra parts, texture
set and colour; an armour's addons, template and world model; an addon's skin texture, swap list, models and art
object; an outfit's, form list's and leveled list's items; a weapon's 1st-person model and template; a placed
reference's base; a line's shared response data; any model's alternate textures. `WalkPartsTests` checks each entry's
key is a type name a read reports and each path's fields exist on it. No generated data says whether a field holds a part or a mention (an NPC's `WornArmor` and a race's
`Skin` both target an armour), which is why the list is hand-kept; every type is still read and listed when seeded or
reached, so this is not record coverage. A path is read through `ReadEngine.CollectLinksAt`, the records walk's field
door; a field the type lacks, an absent value or a non-link field gives no links, and a path that cannot be read is a
note. A path's first field is matched by name with its index dropped, so `HeadParts[0]` reads the first head part. The child records are the generated child-bearing fields (`OwnedChildContent`, a cell's references, a topic's
lines, a worldspace's cells): the read body's own, then the union over every plugin that touches the record
(`OwnedChildUnion.ComputeMany`, each touching plugin's copies read in one pass per depth); a plugin whose copy cannot
be read is a note. Every other form link an entered record holds (a race, a quest alias, a script property, a sound,
a keyword) is not walked, and one note counts them per holding type, naming `walk.follow`. A child-bearing record's
count is its own links: the links its own child records hold, which Mutagen hands over as the parent's, are taken off
by occurrence, since the walk enters those children and counts them on their own types. `walk.follow` replaces the
default: one path or a list, read on every record from the seed on (the asset walk has no `seed_paths`), with no child
records; a named path no entered record reads, a field none has at any segment (a typo, or the wrong case: field
names are case-sensitive) or one holding no links, is a note naming it with the read engine's no-field or no-links
note, near-name included, from the first record that refused it; a path no live record refused (one with no field, such as `.`, or one
where the walk entered no record that is not deleted: every record entered deleted, or none entered) is a note saying
it names no field or met no live record, since a deleted record links to nothing and marks no path read
(`WalkParts.Links`). The default's part fields are skipped silently
where a type lacks them or they hold no links. `*` is every form link through the one link door below, which is the old reach
without the plugin rule, plus the child records, so it is a superset of the default except at a record whose links cannot be
read whole: `*` does not go past it, so it follows none of its part fields and enters none of a cell's, topic's or
worldspace's child records, where the default reads its part fields one by one and enters its children (a known limit); `*` beside named paths, and a
`*parent` climb at any segment, are refused. A
record reached past a seed that no `from_source=` arm holds is read off the load order's winner, a round per depth,
and its label, and so every row it pulls, ends "(read from the load order: no from_source plugin has it)"; a seed no
arm holds is still a note naming every arm, and a `from_source=` list holding `winner` already reads the order.
A quest's topics and scenes name the quest, not the quest them, so its dialogue and voice are a selector and a walk,
two calls the tool text names; the walk follows no link backwards.
`walk.through`'s record types and `walk.exclusions` are judged as a
record is entered, and a malformed seed is an error node; both are walk-and-reverse.md's "One walk grammar". A record
past a seed whose read body is an NPC (a placed NPC's base; under `walk.follow`, a quest alias's
actor, a location's unique actor, a race's chargen preset, a script property, a template) is a boundary: not entered, so it lists no files, follows no links and spends no
`walk.max_nodes`, and one note counts those NPCs and says to seed them, or to name `Npc` in `walk.through` beside
every other record type to keep: a set `walk.through` enters only the types it names, so `Npc` alone enters the NPCs
and leaves every other reached record out (#1371; DECISIONS 2026-11-08 (11)). The rule sits at the one entry door after `walk.exclusions` and
`walk.through` are judged, so a stop or refuse on `Npc` is unchanged, a `walk.through` without `Npc` still leaves them
out on the left-out line (one count, one place), and an edge-kind-only `walk.through` enters none. A seed's FaceGen
still reads its template chain through the face door, which needs no NPC entered. It reads a record's form links only through the one link door (`RecordLinks`,
docs/architecture/read-engine.md) under `walk.follow` `*`, and counts the default's and a named `walk.follow`'s
unfollowed links through it: a deleted record is entered and follows none of them, with no note, except a
deleted NPC past a seed, a boundary as any reached NPC since the rule tests only the read body's type; a perk whose
links read only leniently is followed under `*` on what the lenient read recovered, and counted on it otherwise, with
a note either way; a record whose links cannot be read is a note: under `*` the walk does not go past it, and
otherwise it follows only the fields it reads one by one and counts none of the rest (#1316). Each record
contributes:

- the paths it lists (`AssetLinkHarvest`); a list it cannot read is a note naming the record, and the paths it did
  read are listed;
- Mutagen's inferred links: `Scripts\<name>.pex` (the `.psc` is dropped, a `:` maps to a folder as the script checks
  do), a start-game-enabled quest's `Seq\<plugin>.seq`, and any other inferred file;
- each fragment `FileName` in its script adapter, found by reflection over the adapter, with a note that Mutagen
  infers none;
- on a seed NPC, the FaceGen pair the face door (`NpcFace`, below) names: its own when the Traits template flag is
  off, else the first NPC down the Template chain with it off, every member of a leveled-list template (nested
  lists included) marked one of N; a loop or an unresolved link is a note naming the chain, and the other members
  keep their pairs. A root Mutagen names no pair for is a note with the door's reason. The race and the template
  members are read through the record sources, then the active order. Only a seed NPC's face is listed (#1278;
  DECISIONS 2026-11-07 (26), F2): a reached NPC is a boundary (below), and one `walk.through` enters gets no FaceGen;
- on a dialogue line the walk enters (a seed, a seeded topic's line, which is its child record, or one a form link
  reaches, such as shared response data), the `.fuz` paths Mutagen resolves over the whole order (built once, when a line is reached), or
  the same-stem `.xwm` / `.wav` and `.lip` the line ships as when no `.fuz` does (shipped by the order or by
  `source_provider=`, so a disabled donor's format counts); both listed, with no claim on which
  plays, when both ship. A line Mutagen finds no voice for is a note naming why (no Speaker, a speaker that is not an
  NPC or has no voice type), and one that throws is a note. Mutagen's resolution overflows the stack, ending the
  server, on a template loop in the mods it reads; the walk does not guard it (none is on the dev order or ARR).
  No line is found off an NPC: the walk has no NPC-to-voice step and builds no reverse-reference index, so a line is
  judged by `walk.through` and `walk.exclusions`, counted by `walk.max_nodes` and bound by `walk.depth` like any record
  (#1278; DECISIONS 2026-11-07 (26), V4). To list an NPC's voice, seed its lines.

The walk reads its records in bulk (#1277). It walks breadth-first by depth, so it enters records in the order a
queue would, and reads each depth's records at once through the record sources (`SourceChain.FetchMany`; its
answers are walk-and-reverse.md's, the read door's and its faults read-engine.md's). A face's template members and race
answer from the walk's own read when the walk reached them, else from rounds read before the seeds are entered: the
seed NPCs' Traits template chains (none past the record cap), one round per hop up to the chain
cap, each round with its NPCs' races (`MemberReads.Templates`). A voice's speaker answers from the walk's read, else
is read as a set of one. Every member read is kept by key for the whole walk.

Each link the walk follows out of an entered record (a record's link to itself too, and a link out of a record at
`walk.depth`, which is not entered) is recorded, and after the walk `GraphCycles.Find` reports the loops over the records entered, capped at
`RecordReads.WalkCycleCap` (200), the records walk's per-seed cap, here once for the shared budget (#1278; DECISIONS
2026-11-08 (3), C2). A link to a record never entered closes no loop. The count is a lower bound on the loops: one per
back edge the search finds, and an edge into a record it already finished is skipped, so a loop met again through one
is not counted; a loop through a record not entered (past `walk.depth`, past `walk.max_nodes`, a reached NPC kept as a
boundary, or past a link the walk does not follow) is not seen. The text answer counts
them in one note ("recorded, not an error") and, at the cap, says so in a second; the json walk answer (not
`counts_only=`) lists each loop under `cycles` (`cycles_capped` at the cap) and a spilled or `to_file=` file carries
each as a `walk cycle:` manifest note. A walk with no loop has neither member. At `max_chars` the json `cycles` take
the room the rest of the document leaves, the nodes first: each loop whole, in order, then one entry counting the
loops held back, and a walk whose loops do not all fit spills, as one whose nodes do not. File edges are not searched: a script's parent
cannot loop and compile, and no mesh names a mesh.

Each file node then resolves: from-source when `source_provider=` ships it (`AssetSourceSelection`, so a disabled mod
answers off its own disk), elsewhere when another provider wins it (named), present with no source named, or absent;
a string that names no Data path is an error node. Every node, an error node too, enters through one door (`Admit`,
which `AddFile` and `AddError` both call): one row per path, counted against the file bound. A present `.nif` walks on through its links, read off the copy
that answers it, and a `.pex` through its parent class; a mesh whose links or a script whose parent cannot be read is
a walk note on that file, not a second row at its path. FaceGen, `.seq` and voice nodes are **keyed**: they sit at a
path named by the defining plugin and id, so a copy that keeps the FormKey places them as walked; one that changes
the FormKey leaves them at the old id. With a source, the response ends with the from-source set as the
`assets=` array `place` takes in one call. The walk is bounded by the `asset_status` path bound and `walk.max_nodes`
records entered (default 2,000, seeds included, one budget for every seed), each said when reached. A walk past `max_chars`, text or json, is written whole to a results-directory file (one row
per node, SPEC §2.1.1) that the response names; when the `assets=` array itself would not fit, the response points at
the file's `from_source` rows instead. Out, and said: reverse file edges, SKSE configs and behaviour files.

Each node's `edge` is a `WalkEdgeKind` (core): `seed` and the twelve file edge kinds (`listed`, `script`, `seq`,
`inferred`, `fragment`, `facegen`, `voice`, `lip`, `texture`, `smp`, `bodytri`, `parent`). Every emit site and the
`FileSink` take the kind, not a string, and `WalkGrammar.Parse` reads the same tokens, so no edge is emitted that
`walk.through` cannot name; a mesh link's `NifLinkKind` maps onto its kind, and `links=` writes the same token. An edge
kind in `walk.through` never prunes the walk: `Admit`, `seen`, the file loop, the file bound and `walk.max_nodes` are
as they are without it, and the record types beside it still narrow the record half. After the walk, one pass over the
nodes keeps a row when it is a seed or its edge is named, and nothing else (#1278; DECISIONS 2026-11-08 (2), (4), plain
E2): every lane (text, json, `to_file=`, `counts_only=`, paging, the place set) reads that one list, so they agree by
construction. A texture row shown without its mesh still names the mesh in `pulled_by`; adding `listed` shows the meshes
too. The rows not shown are counted per edge on the one "left out, not in walk.through:" line, after the record types
the record half left out (in that note's place, or last on a path-only walk). An edge kind works on a path-only walk
too, so it is not among the values `ReadSentences.WalkValuesWithoutRecordSeed` says unused. An edge kind that names
nothing the walk meets leaves the seed rows alone, every other row counted; not a refusal, as a type that matches none.

The walk goes through the tool's one front door: the row lane's transport checks (a negative `limit=`/`offset=`, a
bad `to_file=` path, `to_file=` with `offset=` or `counts_only=`, `counts_only=` with `links=` or `offset=`) run before
either lane, in the same words, and `links=` with `walk=true` is refused by name (the walk already follows a mesh's
links as nodes). Then:

- **`limit=`/`offset=`** window the node list only (`RowWindow.Apply` over the nodes, in `AssetWalkWire`). The walk
  runs whole; the header, notes, standing counts, place set and any spill read every node. The `max_chars` cut is
  counted against the window, so a window that fits spills nothing. A paged answer ends with the row lane's
  `[accounting]` line (json `accounting`, `next_limit`/`next_offset`, `skip_offset` in their place when no node fitted,
  `offset_note` past the end); an unpaged one has
  none, so a default walk is the answer it always was (DECISIONS 2026-11-06 (25)).
- **`to_file=`** writes every node to the named file, the spill's own rows (the answer's spill reason `to_file`), and renders
  no nodes: the header, notes, standing counts, place set and the file it wrote still print. `limit=` is ignored under it.
- **`counts_only=`** runs the walk whole and returns the header, alarms, notes, the standing line and two group-by
  tables, nodes by edge and nodes by standing (`limit=` caps their rows); the place set as its count; no nodes, no spill.
  A json one past `max_chars=` is bounded as the row census is: each list and axis says what it cut, and `truncated`,
  written after the axes, is true when the walk met its own bound (its file cap or its record cap), a list was cut,
  or an axis was stopped by `max_chars=`; an axis cut by `limit=` (`cut_by` `"limit"`) does not set it.
- **Notes, not silence.** `from_source=` without a walk (`walk=true` or a walk object), `source_provider=` without a
  walk or the texture form (`project={form:"texture"}`, where it picks the copies),
  `from_source=` on a walk with no `records=` or `formids=` seed that is a FormID, and a walk object whose depth,
  max_nodes, through's record types or exclusions differ from `walk=true`'s with no `records=` seed that is a FormID
  (`ReadSentences.WalkValuesWithoutRecordSeed`), are each one note: on the row lane under `[!] notes`, counted in
  `notes=`; on the walk first among its walk notes.

### One FaceGen answer per NPC

`NpcFace` (core) is the one door every lane asks for an NPC's FaceGen: `asset_status formids=`, the walk,
`nif_inspect formids=`, `place formid=` and `check findings=["facegen"]`. Its answer is a list of roots, each a pair or a
reason, plus the chain's errors:

- **Mutagen derives the pair.** Each root's mesh and tint are the `\facegendata\` links of Mutagen's
  `EnumerateAssetLinks(Resolved)` over a race cache the door holds, so no lane spells a FaceGen path of its own.
  The tests' face fixtures spell a key's path with `FaceGenFixturePath` (in the generator project), apart from the
  product's own check, so a test sees the two drift.
- **houseCARL adds the face root walk** (`FaceRoots`, capped at `TemplateChainCap` hops), which Mutagen lacks: the
  Traits template, and beside it the SkyPatcher visual-style lines (`copyVisualStyle`, `set/addRandomVisualStyle`),
  which write the engine's face root after the template does and so hop first. The SkyPatcher layer lives above
  core, so the host hands the door a link per NPC (`FaceLink`, from `AssetLayers.FaceLinks` in
  `SkyPatcherFaceLinks.cs`): it indexes the NPC folders' game-visible face lines once per call, the NPCs a line's
  direct list names (every NPC when a line has a finder, no direct list, or a key the SkyPatcher reference does not
  know, which the overlay skips as unresolved on every record), and replays only those NPCs
  (`SkyPatcherReplay.Replay`) to find the last line that applies (its directive) or is unresolved
  (`SkyPatcherOverlayResult.UnresolvedLines`). A donor that names no NPC, an unresolved line after the last one that
  applies, or a donor whose chain leads back gives no hop and a note. Every lane reads the link through the door;
  none looks a line up itself. And,
  where Mutagen yields no link, **one reason**: the first unmet input of Mutagen's gate, in the order no race / race
  not read / not a race, no `FaceGenHead`, `Traits` with no `Template`, `ACBS` 0x100. Mutagen's gate is named as it
  is, not coded around: a 0x100 NPC the CK baked still gets the reason, not a pair.
- **Reads are batched where a lane prefetches.** On `formids=` (`asset_status` and `nif_inspect`) and `place` (`AssetLayers.Faces`) and on
  the walk (`MemberReads.Templates`), `NpcFace.Prefetch` reads each hop's templates and the roots' races in rounds,
  and the memo (`RoundReads`, `MemberReads`) keeps each key's record or its exception, so the door reads nothing
  after the prefetch. The check does not prefetch: it reads each race the first time the door asks, a round of one
  through `RoundReads.Get`. On `formids=` (`asset_status`, `nif_inspect` and the walk's seeds, read through `Faces`) and `place` only, an
  NPC key whose plugin is in the view's excluded set says that plugin was not read rather than "no plugin defines
  it"; a template or race there, one a walk's `records=` seed reaches, and every key on the check gets the door's
  not-found sentence.

Each lane shows the answer in its own shape: a row per root path with `face_note` ("the face of template root X",
"the face of X, by SkyPatcher line …", ", one of N", and a non-hopping line's note), an error row per reason (`no FaceGen pair — …`), a walk note, a `place` refusal (several roots, or no
pair), and the check's exclusion counts by `FaceGap`.

The door reads each NPC, template and race through the lane's own record sources (`AssetLayers.Faces`, one fetch
per lane): the active order's winners, and where the lane reads plugins off the order, those too. The walk reads
`from_source=` in its order for `records=` and `formids=` seeds alike (`MemberReads.Through`); `place formid=` reads
the `into=` patch's plugins after the winners, so a clone a copy wrote there places by formid before it is enabled;
`nif_inspect formids=` reads the plugins a `source_provider=` mod folder ships, after the winners. A folder's plugins are
read by filename, first hit. Where the winners come first (`place`, `nif_inspect`, and a walk whose `from_source=`
starts with `winner`), the door opens the off-order plugins only when a read round's winners miss a key: any such
key, an NPC's template or race included, opens them, and a plugin there that will not open fails only the missed
keys, "its record sources were not opened", naming it. A walk with `records=` seeds builds its whole `from_source=`
chain before reading, whatever its first element, and a chain that will not build refuses the call.
`asset_status formids=` and the check read the winners alone. A key none of them defines gets the lane's own
sentence (`FaceSources.Unset`): "no plugin in this order defines it", or that order and the sources it also read; a
walk whose `from_source=` is all `winner` says the order's alone for both seed kinds (`AssetLayers.UnsetFor`). Any
other not-yet-enabled NPC's file is placed by `path=`.

### Suggesting a root prefix

A model path read off a record is stored relative to `meshes\`, so passing it verbatim returns a flat ABSENT that is
true for the string as given. `AssetPathHint` is **verified, never guessed**: it maps the path through the door above
once per root kind, re-resolves that candidate through the same view, and offers it only if a real provider supplies
it. A root the door adds is printed as the hint always spelt it (`textures\`, not Mutagen's `Textures\`). A candidate
that dropped a `data\` gets its own reason, which says the prefix is not part of a Data path and claims nothing about
whether the engine reads the `data\` form. The mesh lane also names the convention on a miss, stating that form is not
provided either; the generic lane does not, because it legitimately answers for `sound\`, `scripts\` and `interface\`.

## Known limits
- A compressed entry in an LE (v104) BSA cannot be read. Mutagen hands it back as a zlib stream that throws "Length is
  not supported". Each lane that reads it says so in its own way. Through `ReadSource`, an error row: texture form, NIF
  inspect and set, place, the asset walk, decompile from an archive. Through the view's `ReadEntry` directly: place's
  raw archive path gives an error; the SKSE layer's native-pex scan gives an unreadable-pex row; its packed-DLL screen
  swallows the failure and the DLL keeps its "provided only inside a BSA" blocker; the scripts check calls the script
  unreadable by Mutagen. `bsa_extract` opens its own reader and stops at that entry with "N file(s) written before the
  error", so the files before it stay extracted. The failed read also leaves that archive's file handle open until a garbage
  collection, so MO2 cannot move or replace the archive meanwhile. Stored (uncompressed) LE entries and SSE (v105)
  archives read normally; an SSE order normally ships v105 archives, so this is an un-ported LE mod. Pinned by
  `ArchiveReadOnceTests.AnLeCompressedEntryDoesNotRead`.

## Pinned by

- *The top-level door*: `AssetTopLevelListingTests` — one directory per loose root and nothing below it, the union
  across roots, an archive entry below the folder (and below the Data root) left out, the walk's hidden rules kept and
  a root that will not list named.
- *Precedence*: `AssetResolverTests` — overwrite, then mods highest-priority-first, then Data, first sighting wins
  (`OverwriteWinsAndEveryLooseProviderIsListedInPrecedenceOrder`, `WithoutOverwriteTheHigherPriorityModWins`); loose
  beats BSA-packed (`ALooseCopyBeatsTheArchiveCopyWhichStaysListed`); the higher plugin rank wins among BSAs
  (`AmongArchivesTheHigherPluginRankWins`).
- *Precedence*: `ArchiveDiscoveryTests` — `X.bsa` and `X - Textures.bsa` bind at their plugin's rank above the
  Skyrim.ini block (`APluginBindsItsCoNamedAndTexturesArchivesAtOneRank`,
  `BaseArchivesRankBelowPluginsAndALaterPluginOutranksAnEarlierOne`); an archive filename resolves to the
  higher-priority mod's copy (`ADuplicateArchiveNameResolvesToTheHigherPriorityMod`, which places no copy in overwrite
  or Data, so only the mods leg of the map is pinned); a Skyrim.ini that cannot be found is a surfaced warning
  (`AMissingSkyrimIniIsAWarningAndInventsNoBaseArchive`).
- *What an answer may claim*: `AssetResolverTests` — an archive that will not read is one named `BsaFailure` and sets
  `ReadIncomplete` (`AnUnreadableArchiveIsOneNamedFailureAndAGoodOneStillResolves`); a drive-rooted or `..` path is
  refused loud (`ADriveRootedOrEscapingPathIsRejected`; `PathFormsResolveToTheSameWinner` covers slash direction, a
  leading separator and case on loose files). No test uses a `.` or empty segment, so the collapse the sentence
  describes is not pinned.
- *What an answer may claim*: `AssetRootWalkFailureTests` — `asset_status` names a loose root it could not read, on the
  sweep and on the single-path lane; `UnreadableRootNamedTests` and `UnreadableRootNamedLanesTests` — the other lanes
  the sentence lists name it too; `UnreadableRootNamedLanesTests.AMergedSweepNamesTheRootOnceForTheWholeResponse` —
  once per response; `TheNamedRootsBlockIsChargedBeforeTheCoverageRows` and
  `TheJsonCreateDocumentChargesTheRootsToItsRows` in the same class — the block is charged before the rows;
  `ThePerPropertyReasonNamesTheRootItCouldNotRead` in the same class — the `ScriptPropertyCheck` exception.
- *What an answer may claim*: Pinned by `AssetLooseFreshnessTests` — a freshness baseline is read at the warm, never
  off an older memo (`AFileDeletedAndPutBackBetweenCallsIsSeen`, `ASubtreeDeletedAfterASweepMemoizedItsParentIsSeenComingBack`,
  `AFileAddedToASecondRootAfterAnotherFolderWarmedIsSeen`), and never off a listing an earlier call took, checked or
  not (`AFileDeletedWithNoCheckBetweenCallsReadsAbsent`); a call (outside one, a `Capture()`) lists each directory once, the next lists
  again, and the absence stays watched (`APassListsEachDirectoryOnceAndALaterCallListsItAgain`); a segment resolves as
  a file open does (`ATrailingDotOrSpaceResolvesAsAFileOpenDoes`), an archive entry as asked
  (`AssetResolverTests.ATrailingDotReachesTheLooseFileButNotTheArchiveEntry`), and one that opens as no name is refused
  (`ASegmentWindowsOpensAsNoNameIsRefused`, `PlaceOffOrderLaneTests.ADestinationEndingInADotsOnlySegmentIsRefused`);
  two interleaved captures do not list for each other (`TwoInterleavedPassesDoNotListForEachOther`); a folder that will
  not list is tried once per capture (`AFolderThatWillNotListIsTriedOncePerPass`); a file holding a name under a folder
  only passed through is still watched (`AFileHoldingANameUnderAPassedThroughFolderIsStillWatched`); on the fallback path an absence is watched only
  once it is proved (`AModFolderThatWillNotListDoesNotMakeEveryCallStale`,
  `AMemoThatWronglyProvesAnAbsenceCostsOneRebuildNotOnePerCall`); a memo never makes a failure
  (`AnAbsenceUnderAFolderGivenBackAfterItWouldNotListIsProvedAndWatched`).
- *One build per call*: **Zero archive handles at rest:** pinned by `AssetResolverTests.TheResolverHoldsNoArchiveHandleAtRest`
  (rename *and* delete while the resolver lives) and, for single-entry extraction,
  `PlaceCoreTests.TheArchiveIsNotHeldOpenAfterTheRead`.
- *One build per call*: the memory rule, by `ArchiveReadOnceTests`: a walk (meshes and scripts, and with
  `source_provider=` its off-order probes), an off-order hit and its byte read, `links=`, a `nif_inspect` batch,
  `nif_set`, native pairing (packed DLLs and scripts), the config audit, a `place` batch (resolved, named and raw-path
  entries) each read an archive's table once
  for two or more of its entries; where a test drives two lanes (the walk, the probe, native pairing), each lane reads
  its own archive, so the count is one per lane. An archive without folder names
  (`AnArchiveWithoutFolderNamesReadsThroughTheWholeArchiveTable`) and one with two folder records equal ignoring case
  (`AnArchiveWithTwoSpellingsOfOneFolderReadsBoth`) or slash (`AnArchiveWithTwoSlashSpellingsOfOneFolderReadsBoth`)
  read through the whole-archive table. An archive that will not open is tried once; a view does not stat its archive
  again, and the next view after a refresh reads the new file (R18). The read sentences are pinned whole on their
  triggers: native pairing's unreadable archive and vanished script, the scripts sweep's vanished script, the walk's
  unreadable mesh and script archive and its unparsable script (the `…AsBefore` tests), and the batch-of-one
  sentences; the off-order lane's unreadable root archive by `PlaceOffOrderLaneTests`. `ScriptsReadOnceTests` keeps
  the scripts sweep at one table per archive, read off the view. `ArchiveReadOnceTests` also holds these two lines in this note.
- *One build per call*: `AssetResolverTests.ResolveManyAndACapturedViewAnswerFromOneBuild` reads a batch and a captured
  view off one build; `ACapturedViewKeepsItsBuildAcrossARebuild` in the same class pins the `Capture()` sentence
  against a rebuild (a file added and refreshed after the view listed its folder stays absent in the view), and
  `ALooseFileAddedToAWarmedFolderIsSeenByTheNextRead` the same for the next read, which lists for itself.
- *One listing per loose folder per call*: `LooseListingsTests` — a file added or removed after an earlier call warmed
  its folder is listed and resolved alike (`AFileAddedAfterAnEarlierCallWarmedItsFolderIsListedAndResolvedPresent`,
  `AFileRemovedAfterAnEarlierCallWarmedItsFolderIsNeitherListedNorResolved`), and one added after this call listed its
  folder is neither (`AFileAddedAfterThisCallResolvedItsFolderIsNotListedEither`); root files
  (`ARootFileListedForAModIsTheOneItsResolveSees`), SkyPatcher discovery
  (`AListedSkyPatcherIniIsNeverCalledPresentOnlyInsideABsa`),
  an enabled folder's off-order probe (`AnEnabledFoldersOffOrderProbeAnswersOffTheCallsListing`,
  `AnEnabledFoldersRootArchiveAddedAfterTheCallListedItIsNotFound`), a call with no freshness check
  (`ACallThatSkippedTheFreshnessCheckStillListsAndResolvesAlike`); four Data-root globs in one call take one walk
  (`FourDataRootGlobsInOneCallTakeOneWalk`); the check lists into the call
  (`TheFreshnessCheckListsIntoTheCallSoAWarmedFolderIsNotListedTwice`); a listing alone watches nothing
  (`AListingAloneWatchesNothingAndTheNextCallSeesAChangeUnderIt`). `LooseListingsServiceTests` — the SKSE inventory
  never calls a listed DLL provided by no mod (`AListedSkseDllNeverReadsAsProvidedByNoMod`), a call's freshness check
  is its listing (`ACallsFreshnessCheckIsItsListing`), and `update_status` builds no file view
  (`UpdateStatusBuildsNoFileView`).
- *One build per call*: `AssetLooseFreshnessTests` — the watch is made of names
  (`AppearAndVanishAreSeenEvenInsideOneTimestampTick`), an unrelated file beside a root's answering ancestor does not
  discard the build (`AnUnrelatedFileAppearingInAModFolderDoesNotDiscardTheBuild`), and a loose file's bytes are never
  cached (`AFilesChangedBytesAreSeenOnTheNextRead`).
- *Naming a source*: `PlaceSourcePoleTests.EveryProviderTokenInTheAmbiguityRefusalIsAcceptedBack` round-trips a
  refusal's own tokens back through the tool, and `AssetProviderTokenTests` pins the render.
- *Naming a source*: `PlaceOffOrderLaneTests` — naming an unticked mod reads its loose copy, then its root archives,
  and no other pole widens with it; `ANameTheActiveOrderKnowsIsServedByItNotByAModsFolderOfThatName` and
  `PlaceOffOrderGuardTests.ANameTheActiveOrderKnowsNeverFallsThroughToAFolderOfThatName` — a name the built universe
  knows never reaches a mods folder of that name; `ATrailingDotNameNeverReachesDisk` — a trailing-dot spelling never
  reaches disk.
- *Naming a source*: `NifSourceLaneTokenTests` and `NifSourceLaneReachTests` — every printed provider token is one
  `source_provider=` accepts, and naming a mod reaches its loose files and its root archives.
- *Naming a source*: `RawModsPathRefusalTests` — a raw path into MO2's mods tree is refused and handed the address
  form.
- *Selecting a set of paths*: `AssetSelectTests.AnUnanchoredGlobFindsTheNameInEveryFolderLooseAndArchive` — a
  selector with no literal directory prefix walks from the Data root; `AssetProviderSelectTests.AnUnanchoredGlobStillStopsAtTheMatchBound`
  — that walk keeps the match bound; `AGlobNarrowsTheSweepToTheFilesItMatches` in the first class —
  `*` within a segment, `**` across separators; `AssetStatusSetTests.ANarrowGlobUnderAWideFolderIsNotRefusedForTheFoldersSize`
  — the enumeration is bounded by matches, not candidates.
- *Selecting a set of paths*: `AssetProviderSelectTests` — a mod, an archive filename and a mod that ships archives
  each select exactly their own files; an unknown name is refused; `under=` narrows a provider; each row's standing
  (wins, shadowed by the named winner, not provided) on the text, json and artifact lanes; the census's
  `provides / wins / shadowed` line and the shadowed-layers table, with a layer's own archive copy not shadowing it.
- *Selecting a set of paths*, `exclude=`: `FileExclusionTests` — a walk's file re-enters `paths=`
  (`AWalkFileReEntersAsAPathsList`); a provider minus its walk's file is what it ships that the walk does not reach
  (`AProviderMinusItsWalkFileIsWhatItShipsThatTheWalkDoesNotReach`); case, slash, folder and glob matching; an entry
  the selection does not hold counted in a note; an emptied selection answering zero rows; `nif_inspect` and
  `decompile_script` taking it, an explicit path it removes having no row; the note with no load-order selector; the
  cut-walk notes for `walk.max_nodes` and the path bound, and `FileExclusionDepthTests` for `walk.depth` (whose file
  has no rows, so the empty set); the other-epoch note; the mixed and blank refusals.
- *Selecting a set of paths*: `FileSelectionTests` — a second caller of `FileSelection.Select` gets `asset_status`'s
  entries, each with its error and face line, and notes for one input with every selector kind, a template root's pair
  among them (`ASecondCallerSelectsWhatAssetStatusSelects`); a capture
  and a selection take exactly the listings an `asset_status` call whose window resolves no row takes, and the selection
  takes none on a rerun over the same view
  (`TheSelectionListsNoMoreThanAssetStatusDoes`); an unticked mod on disk, its archive and a separator are refused with
  the one unknown-provider sentence, word for word (`AProviderTheOrderDoesNotLoadIsRefusedWithTheOneSentence`); without
  `provider=`, the unticked mod's folder is only a miss note (`TheUntickedModsFilesAreNotSelectedWithoutAProvider`); an
  explicit path given twice is two entries, and its folder adds only its other files
  (`AnExplicitPathGivenTwiceIsTwoEntries`); a bound stop that dedup leaves at the bound has `StoppedAt` one past it
  (`ABoundStopLeftAtTheBoundByDedupSaysOnePastIt`).
- *Selecting a set of paths*: `DecompileSelectionTests.AssetStatusTakesPaths` — `asset_status` takes `paths=`;
  `DecompileSelectionTests.TheRetiredAssetPathsParameterIsRefusedInOneSentence` — `asset_paths=` is refused in one
  sentence naming `paths=`.
- *Selecting a set of paths*: `BsaFilterTests` — `bsa_list` and `bsa_extract` `under=` keep an exact path, a `**` glob,
  a plain folder and everything beneath it but not a sibling prefix, and the union of several selectors; each selector
  that matches nothing is named, and a blank or bad one beside a usable one is noted; an extract writes only the matches
  and refuses an empty match.
- *Archives*: the reader's byte parity with BSArch, and its reading of archives BSArch rejects, are pinned by the
  manual `bsa-probe` command (`BsaProbe`; needs a local BSArch and archive, so it is not on CI).
- *Archives*: `BsaExtractTests.AnEntryResolvingOutsideTheDestinationIsRefused` — unpack refuses an entry resolving outside
  the destination; `ASecondUnpackIntoTheSameFolderWritesNothing` in the same class — it skips a byte-identical file;
  `AnEscapingEntryBehindAGoodOneRefusesWithNothingWritten` and `AnOversizedEntryBehindAGoodOneRefusesWithNothingWritten`
  — the traversal and 2 GB refusals write nothing, not even a good entry ahead of the bad one.
- *Archives*: `BsaExtractExistingFileTests` — a different, unreadable or byte-range-locked file at an entry's path
  refuses the extract with nothing written and every such file named, the list cut with its count; the header check
  counts them, and a different file outside `under=` does not refuse; an extract where every file differs says so, not that the archive was empty; a file spelled in
  another case is the same file on Windows; a failed write leaves nothing at its path, and one that fails after its
  temp is written leaves no temp.
- *Archives*: `BsaPackContractTests` locks both halves of the pack contract — a stuck stale scratch refuses up front
  and a failing pack leaves the prior archive untouched — and the unknown format token refusal.
- *Archives*: `BsaPackReadBackTests.PackRefusesAScratchFromANonZeroExit` — a non-zero exit is a failed pack whatever it
  left behind; `PackRefusesAnArchiveThatCountsShort` in the same class and
  `BsaPackCountTests.ACountMismatchRefusesNamingBothNumbers` — the header count is checked against the source scan.
- *Visibility*: `AssetVisibilityTests` — a hidden file and a `.git` folder are not listed under their folders and the
  census does not count them; a hidden file asked by name is absent; custom suffix and directory lists replace the
  defaults; `@Invalid()` skips nothing; an empty item hides nothing; an unreadable list keeps the default with a warning
  naming the key; hiding and unhiding between calls is seen; a hidden folder and `root\` stay listed;
  `LooseRootFilesTests.AModRootListsItsOwnTopLevelFilesWithoutCountingAWarmListing` — a hidden root file is not listed;
  `HiddenReasonTests` — each rule and its holders on the hit, the unhidden name, the game Data folder, the under= and
  census notes, every absent render (row, json, to_file=, pair, links, nif, walk, place), the named folder and the
  enabled-but-unread folder.
- *From a link to a Data path*: `AssetLinkDataPathTests` — a `data\textures\…` or `data\meshes\…` path gets the
  verified hint naming its Data form, with the `data\` reason, on `asset_status`, `nif_inspect` and `place`; a miss
  gets no hint on `asset_status`, and on a mesh tool the convention sentence names its Data form, unverified; each NIF slot's Data path answers as a direct `asset_status` call; a slot the door refuses is its own
  error line, saying why and what to give; a folder named `data` below the first segment stays in the path, a leading
  separator is dropped, and a leading or drive-rooted Data folder is still cut.
- *A head's slot 6*: `FaceTintSlotSixTests` — the reader gives a head's FaceTint slot 6 its keyed tint and no other
  site or mesh off the key; `paths`, `links=` (text, json, file) and the walk read it by path, `formids=`, `under=`
  and on disk; no NPC draws a head under no plugin, at a non-NPC key or at a Traits-templated NPC's key; an excluded
  plugin at the key and an unreadable order hedge the drawn answer; a string naming no Data path is still
  `not loaded`; a walk notes an undrawn head on its tint node.
- *A mesh's links* and *Walking the links*: `AssetWalkTests` — the root SMP string and a `data\` slot resolve with
  their winners, and a row without `links=` is unchanged; a disabled donor's walk marks each node from-source,
  elsewhere (named) or absent and `place` takes the set; the FaceGen pair is race-gated and keyed; a templated NPC
  pulls its root's face itself; a leveled template reaches each member one of 2 and a loop is a note; a script reaches
  its `.pex` and no `.psc`; a start-game-enabled quest reaches its keyed `.seq`; an NPC seed reaches no line
  (`AnNpcSeedReachesNoLine`), a line reached forward is judged and counted (`ALineReachedForwardIsJudgedAndCounted`)
  and an off-order line seed is voiced (`AnOffOrderLineSeedIsVoiced`); an edge kind shows its rows and counts the rest
  (`AnEdgeKindShowsItsRowsAndCountsTheRest`), reads what the whole walk reads (`AnEdgeKindLeavesTheWalkWhole`) and
  chooses a path-only walk's rows (`AnEdgeKindChoosesAPathOnlyWalksRows`); a loop of records is counted, listed in json
  and the file, and capped (`ALoopOfRecordsIsCountedAndListed`), closed at the depth cap (`ALoopClosedAtTheDepthCapIsCounted`)
  and bounded in json by `max_chars` (`AJsonWalksCyclesStayWithinMaxChars`); a reached NPC is a boundary: through an
  alias, spending no `max_nodes` (`ANpcReachedThroughAnAliasIsABoundary`), as a seed's template, the seed's face
  unchanged (`ASeedsTemplateIsABoundaryAndItsFaceIsUnchanged`), as a leveled list's entry, the list entered
  (`ALeveledNpcIsEnteredAndItsNpcsAreBoundaries`), and closing no loop (`ALoopThroughAReachedNpcIsNotReported`);
  `walk.through` naming `Npc` enters it (`ThroughNamingNpcEntersAReachedNpc`) and, alone, leaves every other reached
  type out (`ThroughNamingNpcAloneLeavesEveryOtherTypeOut`), and a `walk.through` without `Npc` or
  an exclusion on `Npc` is unchanged (`ThroughWithoutNpcAndAStopOnNpcAreUnchanged`). `AssetWalkDoorTests` — each depth
  reads each (plugin, group) once; no line is found off an NPC, with no reverse index and no topic or cell group read
  (`NoLineIsFoundOffAnNpc`); a reached NPC is a boundary (`AReachedNpcIsABoundary`), and one `walk.through` enters
  has no FaceGen and no note (`AnNpcThroughEntersHasNoFaceGen`); the nodes, edges and notes are a queue's
  (`TheAnswerIsTheOneAQueueGave`); a seed's template member and a line's speaker come from the walk's read, with no
  single-key read in the walk (`NoRecordIsReadOnItsOwn`);
  `AssetWalkTemplateDoorTests.ATemplateSharedByManyNpcsIsReadOncePerHop` — a template six NPCs share is read once
  per hop; an owner rank is not walked as a link (`AnOwnerRankIsNotWalkedAsALink`);
  the depth bound and the record cap stop where they did; `AssetWalkDoorFaultTests`
  — a broken NPC group is the arm's fault note. `AssetWalkPinTests` — the `listed`, `inferred` (a weight-variant
  model), `fragment`, `.wav` voice and in-walk `bodytri` edges, and a seed's parts followed into any plugin
  (`ASeedsPartsAreFollowedIntoAnyPlugin`); a `.pex`'s parent is `ArchiveReadOnceTests`'. `AssetWalkPartsTests` — each
  forward job's rows and noise; each `walk-parts.json` entry followed (`EachPartFieldIsFollowed`); a cell's and a
  topic's own links counted (`TheCellCountsOnlyItsOwnLinksNotFollowed`, `AssetWalkTests.ATopicSeedCountsOnlyItsOwnLinksNotFollowed`);
  `*` keeps a cell's children (`FollowEveryLinkKeepsTheCellsPlacedBases`); a `walk.follow` path no record has, one
  wrong past its first field, an indexed path, `*` beside names and a `*parent` climb (`AFollowPathNoRecordHasIsSaidByName`,
  `AFollowPathWrongPastItsFirstFieldIsSaidByName`, `AnIndexedFollowPathFollowsThatElement`,
  `FollowRefusesEveryLinkBesideNamesAndAnyParentClimb`); a path only deleted records were entered for, a path with no field,
  and a named path read past a record whose links cannot be read (`UnreadLinksWalkTests.AFollowPathOnlyADeletedRecordHoldsIsSaidAsDeleted`,
  `AFollowPathWithNoFieldIsSaidAsNamingNone`, `ANamedFollowReadsItsFieldPastARecordWhoseLinksCannotBeRead`); two cells' unions
  read in one pass (`TwoCellsReadTheirUnionsInOnePass`); a miss in every source and the order is a note
  (`AReachedRecordInNoSourceNorTheOrderIsSaid`).
- *One FaceGen answer per NPC*: `NpcFaceDoorTests` — a plain NPC is its own pair on every lane and the check
  judges it; a templated NPC is its root's pair on `formids=` (`asset_status` and `nif_inspect`), the walk and `place`, and the check excludes
  it as templated; a leveled-template NPC names each member, one of N, on `formids=` and the walk, and
  `place` refuses it; a donor-only NPC gives its pair through the walk's `from_source=` and `nif_inspect formids=`'s
  `source_provider=` (`ADonorOnlyNpcGivesItsPairThroughTheLanesOwnSources`), and a clone in an unenabled `into=`
  patch places by formid (`CopySourceFolderReadbackTests`); two plugins of one folder defining an NPC are read by
  filename, first hit (`AFoldersPluginsAreReadInFilenameOrderFirstHit`); a plugin there that will not open fails
  only the keys the order misses, on `nif_inspect formids=` and `place into=`
  (`AnUnopenablePluginInTheFolderFailsOnlyTheKeysTheOrderMisses`); a walk's `formids=` and `records=` seeds share
  one not-found sentence (`AWalksFormidsAndRecordsSeedsShareOneNotFoundSentence`); the pair is Mutagen's link
  (`ThePairIsSpelledAsMutagensLink`); each no-pair input is one reason on every lane, and Mutagen names no link for
  its fixture; no reason calls Mutagen's gate a bug; the check counts each exclusion by reason.
  `NpcFaceUnreadOrderTests` — a plugin the index could not read, and an order that cannot be read, are each row's
  reason.
- *Suggesting a root prefix*: Pinned by `AssetPrefixHintTests` — the prefixed candidate is offered only when a real
  provider supplies it. Its non-asset-root cases (`sound\`) assert the same thing as its plain-miss cases, so it
  cannot see whether the generic lane prints the convention note: that half is not pinned.

## Where

`src/housecarl-core/AssetResolver.cs` and `ArchiveDiscovery.cs` hold the build, its precedence and the archive ranks; `LooseListings.cs` is the per-call listings and the one join; `ArchiveReader.cs` is a view's archive reads;
`AssetSourceSelection.cs` and `OffOrderAssetSource.cs` decide which provider a read comes from; `AssetGlob.cs` and
`AssetLinkHarvest.cs` are the two selectors; `Mo2SkipRules.cs` is the visibility rule (its ini read is in
`Mo2Instance.cs`); `AssetDataPath.cs` is the link-to-Data-path door; `AssetPathHint.cs` is the root-prefix hint; `VoicePath.cs` and
`VoiceCheck.cs` are the voice paths; `BsaArchive.cs` lists, unpacks and
packs. `src/housecarl-mcp/AssetLayers.cs` is the service lane over all of it: the class `AssetLayers`, which the head
builds over itself and the output instance and reaches through one-line delegators, with the SkyPatcher replay in `SkyPatcherReplay.cs`
and the shared file selection in `FileSelection.cs`.
`ModsPathAddress.cs` refuses a raw mods
path, and `AssetArtifact.cs` is `asset_status`'s `to_file=` artifact. `AssetResults.cs` holds the records the lanes
return. The tool fronts here are `AssetTools.cs`, `PlaceTools.cs` and `BsaTools.cs`. The other families' fronts and
renders are in their own notes: NIF in [`nif.md`](nif.md), SKSE in [`skse-layer.md`](skse-layer.md), SkyPatcher in
[`skypatcher-layer.md`](skypatcher-layer.md). Tools:
`housecarl_asset_status`, `housecarl_place`, `housecarl_bsa_list`, `housecarl_bsa_extract`, `housecarl_bsa_repack`; the
NIF, SKSE and SkyPatcher tools are listed in their family notes.

What the area needs from outside itself is the members of `IAssetHost`, declared at the top of `AssetLayers.cs`, and
the `OutputLocations` instance its constructor takes, for the patch folders `nif_set` and `place` write into. The
members every area shares come through the door it extends, `ILoadOrderHost` in `src/housecarl-mcp/LoadOrderHost.cs`
([`load-order-service.md`](load-order-service.md)).
