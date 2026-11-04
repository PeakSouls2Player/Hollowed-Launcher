# Mod mount: the Core engine

Date: 2026-10-30. Scope: the Core part of "mount for the session". The code is UI-free and tested on Linux.

- `src/DSCollection.Core/Launch/ModSources.cs`: the per-game manifest, the source roots, `SourceOf`, and DS2's `lordran.ini`.
- `ModMount.cs`: `Mount`, `Unmount`, `Recover`, `Status`.
- `ModMountBaseline.cs`: `EnsureBaseline`, the one-time step that brings the DSR install back to stock.
- `ModMountJournal.cs`: the journal and the result types.
- `ModMountFileSystem.cs`: hard links, junctions, file identity, and the seam the tests use.
- Tests: `tests/DSCollection.Core.Tests/ModMount/` (52 tests).

The research behind it is in [`mod-mount-ds2.md`](mod-mount-ds2.md), [`mod-mount-ds3.md`](mod-mount-ds3.md) and
[`mod-mount-wiring.md`](mod-mount-wiring.md). Nothing here was run on Windows or on Michael's PC. Labels:

- **observed**: seen in a file on `player-pc` (read-only), or in a test run here;
- **inferred**: follows from code or documentation, not seen happen;
- **unknown**.

## 1. What a mount places

| Game | Game folder (`gameFolder`) | Entry | Kind | Source (default) | Already there |
|---|---|---|---|---|---|
| DSR | install folder (`ExeDirOf(Dsr)`) | `param\GameParam\GameParam.parambnd.dcx`, `msg\ENGLISH\item.msgbnd.dcx`, `chr\c0000.anibnd.dcx`, `chr\c0000_dlc.anibnd.dcx`, and, only while the difficulty banner is on, `menu\menu.drb.dcx` and `menu\ENGLISH\menu_local.tpf.dcx` | hard link | `C:\Modding\GearPort\out\dsr\<same path>` | stock file: **parked** |
| DSR | | `parts\*.partsbnd.dcx` (top level of `parts\` only; 2174 files today, observed in the wiring research) | hard link | same | parked (none expected) |
| DS2 | `Game\` (`ExeDirOf(Ds2)`) | `dinput8.dll` | copy (SHA-256 checked) | `C:\Modding\EchoesOfLordran\game-folder-files\DS2-Game\dinput8.dll` | known Lordran build: parked. **Anything else: refused, never touched** |
| DS2 | | `lordran\` | directory junction | `<launcher data>\mods\ds2\lordran\` (launcher-owned; `lordran.ini` = `pack=<Ds2Pack>`) | a real folder (a manual-install leftover): parked whole. A link the journal does not know: refused |
| DS3 | `Game\` | nothing | | me3 serves `ds3-build\package\bonfire` then `ds3-build` (later wins) | stray `dinput8.dll` / `modengine.ini`: refused |

The DSR source is read by allowlist. Its `*.tsv` reports and `movesets\` are never mounted (observed on the PC:
`GearPort\out\dsr` holds 14 `.tsv` files and `movesets\` at the top level).

DS2's `userconfig.properties` belongs to the game, so it is not mounted (mod-mount-ds2.md 5). The 9.1 GB pack is
reached through the absolute `pack=` path and is not mounted either.

DS3's package path was checked on the PC (observed): `bonfire-ds3.me3` names
`C:/Modding/BonfireCollection/data/ds3-build/package/bonfire`. `C:\Modding\BonfireCollection\package\bonfire` does not
exist.

### 1.1 `ModSources`

- `new ModSources(ModSourceRoots? roots, string? dataDirectory)`. Each root is a setting, and the defaults are the
  paths above on Michael's PC. The roots are:
  - `DsrSource`;
  - `Ds2LoaderDir`, `Ds2Pack` and `Ds2LordranDir` (null means `<data>\mods\ds2\lordran`);
  - `Ds3Packages`, in load order;
  - `Ds2ExtraKnownLoaders`.
- `Problem(game)` says why a mount cannot run, or returns null. It reports:
  - a missing source folder, or a DSR source without its GameParam;
  - a `.building` marker in the DSR source. GearPort does not write this marker yet; that is for the GearPort owner;
  - a DS2 pack without `loader.ini` or `title\enc_regulation.bnd.dcx`;
  - a missing DS3 package. me3 skips a missing package with only a warning, so the launcher has to check.
- `Plan(game)` lists the entries in placement order.
- `SourceOf(game, relativePath)` gives the absolute source path behind a path relative to the game folder, or null.
  - DSR: allowlist paths only.
  - DS2: `dinput8.dll` and `lordran\*`.
  - DS3: the **last** package that has the file. For example, `Data0.bdt` and `msg\engus\item_dlc2.msgbnd.dcx` come
    from `ds3-build`.
  - The difficulty thread uses it for DSR GameParam and item.msgbnd, and for DS3 Data0.bdt and item_dlc2. It edits the
    source *before* the mount, in place. A hard link shows the edit in the game folder, and the mount's ownership check
    uses file identity, so an edited source never counts as "changed" (tested).
- `PrepareDs2()` writes `lordran.ini` into the launcher-owned folder, and rewrites it only when it differs. It is ASCII,
  or UTF-16LE with a BOM when the path is not ASCII (mod-mount-ds2.md 6).

## 2. The engine

### 2.1 Journal first

The journal (`MountJournal`, format `dscollection-mod-mount` v1) holds the whole plan. For each entry it records:

- the expected identity of a hard link, which is the source's `(volume, file index)` when the plan was made;
- the SHA-256 of a copy;
- the source of a junction;
- whether an original was parked, and its SHA-256.

It is written **before anything in the game folder changes**, in two copies that are always written together:

1. `<launcher data>\mount\<game>.json`, as the brief asks;
2. `<game folder>\_dsc-mount\journal.json`, the **mirror**.

The mirror is needed because tool runs started from the packaged Claude app see a different `%LocalAppData%`
(observed, mod-mount-wiring.md 3). With the mirror, a mount made by an agent's `dsc` is still recovered by the launcher
Michael starts himself (tested).

**Stale rule.** On writes, the mirror is written right after the data-folder copy. On unmount, it is deleted right before
it. So a data-folder copy with no mirror means nothing of that mount is left in the game folder: another context
unmounted it, or the mount stopped before its first change. Such a copy is dropped, not replayed. Replaying it would
report the stock files as "changed" (tested).

Journal writes are atomic: a temp file, `Flush(true)`, then a rename. The plan is written once, not once per entry,
so DSR's 2178 entries cost two writes. Recovery can still tell what each entry did, because every step is
recognisable afterwards:

- a parked original is at `_dsc-mount\parked\<rel>`;
- a placed entry has the recorded identity, hash or junction target;
- a copy is made as `<target>.dsc-mount-tmp` and then renamed, so a crash never leaves a half-copied file under the
  real name.

One case needs an extra journal write. When the copy fallback starts (see 2.2), that entry and every hard link not
placed yet become copies, and their hashes go into the journal in one write before the first copy (once per mount; before
the audit of section 11 it was once per entry).

### 2.2 `Mount(game, gameFolder)`

1. Refuse while the game runs.
2. Undo a leftover journal first. This is skipped when it is an intact `Mounted` journal of the same folder: then the
   result is `AlreadyMounted`, and mounting twice is the same as mounting once.
3. DS3: refuse a stray `dinput8.dll` or `modengine.ini`; otherwise return `NothingToMount`.
4. Refuse if `Problem` reports one.
5. DSR: `EnsureBaseline` (section 3). DS2: `PrepareDs2`.
6. Pre-scan every target. Every refusal is found **before** the journal is written:
   - a foreign `dinput8.dll`;
   - a link the journal does not know;
   - a file where a folder belongs, or a folder where a file belongs;
   - a parked copy left over from earlier.

   A target that is already a hard link or junction to the same source is *adopted*: recorded, and removed at unmount.
   This is a mount whose journal was lost. A copy is never adopted, so an identical `dinput8.dll` already in the folder
   is parked and put back, not deleted.
7. Write the journal, then create any missing parent folders. They are recorded and removed again if empty.
8. Per entry: park the original (rename into `_dsc-mount\parked\`, same volume), then place the entry:
   - **Hard link:** `CreateHardLinkW` (Windows) or `link(2)` (Linux). Then check that the link has the source's
     identity.
     - Another volume (`ERROR_NOT_SAME_DEVICE`/`EXDEV`), or a volume without hard links: fall back to a copy. The log
       gets a warning, and the entry is re-journaled with its SHA-256 before the copy.
   - **Copy:** copy to the temp name, check the SHA-256, rename.
   - **Junction:** `FSCTL_SET_REPARSE_POINT` with `IO_REPARSE_TAG_MOUNT_POINT`. This is what `mklink /J` does, without
     a shell and without admin (inferred, documented Windows behaviour). On Linux it is a symlink. Then check the target.
9. Set the phase to `Mounted`.

An exception while placing undoes everything with `Unmount`, and the result is `Failed` ("back as it was").

### 2.3 `Unmount(journal)` / `Unmount(game, gameFolder)`

1. Deferred while the game runs.
2. Set the phase to `Unmounting`. Then, in **reverse** order, for each entry:
   - remove our temp file if one is there;
   - if the original was never parked (the mount stopped before that step), leave it;
   - classify the target:
     - **ours**, judged by identity for a hard link (the recorded one, or the source's current one), by SHA-256 for a
       copy, and by link target for a junction: remove it. A junction is removed with `RemoveLink`, which refuses
       anything that is not a link and never recurses;
     - **changed**: keep it, report it in `Kept`, and record it in `<data>\mount\<game>.leftovers.json`, so `Status`
       keeps reporting it;
     - **absent**: nothing to do;
   - put the parked original back, and check its SHA-256. If something else now stands in its place, keep both. The
     outcome is then `NeedsAttention`: the journal stays and `Mount` refuses.
3. Every file operation is retried (5 times, 400 ms apart by default). A file that stays locked defers its entry. The
   journal keeps only the entries left, and the next `Recover` finishes them.
4. When everything is done:
   - delete the mirror, then the data-folder copy;
   - remove the empty folders of `_dsc-mount` and the parent folders the mount created. Only empty folders go; no file
     is ever deleted here.

### 2.4 `Recover(gameFolders)`, `Status(game, gameFolder)`

- **`Recover`** reads each game's data-folder journal and the mirror in each given game folder, then unmounts them.
  - A running game is deferred.
  - An unreadable journal is reported (`Unreadable`) and left untouched.
  - It also removes an empty `_dsc-mount` left by a crash between the two final deletes.
- **`Status`** gives the phase and checks a `Mounted` journal entry by entry. With no journal, it reports:
  - a stray `dinput8.dll`, `modengine.ini` or `lordran\` (DS2 and DS3);
  - parked files that have no journal;
  - leftovers that are still present;
  - DSR: a GameParam or item.msgbnd that is a known patched build or differs from its `*.before-*` stock copy (what
    `EnsureBaseline` would change), and any of the four stock-replacing files or a `parts\` file that is a hard link to
    the mod source (section 8.3).

  `Clean` is the check Classic wants: no journal and no notes.

## 3. `EnsureBaseline(Dsr)`: making the resting state vanilla

What Michael's install holds now is inferred (mod-mount-wiring.md 1.5): the patched GameParam (`07ecc175…`) and
item.msgbnd (`dd967435…`) are in place, the stock copies are `*.before-spells`, and `*.before-items` is the spells-only
state. The procedure:

1. Refuse while DSR runs, or while a mount journal that is not `Mounted` is open. A `Mounted` DSR is fine as it is,
   because its stock files are parked.
2. For each of GameParam and item.msgbnd:
   - The stock copy is the first of `.before-spells`, `.before-items` that exists. This is `ClassicFiles.DsrInPlace`'s
     order.
   - **Refuse** ("Verify integrity of game files in Steam…") when the candidate:
     - starts with a known patched hash (the eight prefixes of mod-mount-wiring.md 1.2, among them `e2292ae9`, which is
       `.before-items`);
     - equals the mod source;
     - fails the optional `StockCheck` delegate. Nothing in Core decodes params here; the Model or `dsc` can pass a
       decode check, for example 141 `Magic` rows and no goods 2700.
   - Refuse when the live file is a hard link to the mod source but no journal is open.
   - If there is no backup at all, the live file is taken as stock. A known patched hash is refused here too.
   - If live equals stock, it is already stock, and nothing happens.
3. Back up first. Every live patched file is copied to `<data>\mount\first-run\dsr\<stamp>\<rel>` and its SHA-256 is
   checked. Only after **all** backups pass does the stock copy go into place: copy to a temp file, check, rename over,
   re-hash.
4. Record each file in `<data>\mount\baseline-dsr.json`: `rel`, stock SHA, where the stock copy came from, the old SHA,
   and the backup path.

Nothing is deleted, and the `.before-*` files stay. The backups are in the launcher data folder, not the install, so the
install itself ends up vanilla. `Mount(Dsr)` calls `EnsureBaseline` first, and Classic should call it as well (section 6).

**Risk for GearPort (inferred, from mod-mount-wiring.md 1.6).** Once the install is stock, GearPort's next `all-dsr`
run reads the stock base and drops the item-standard changes. This is for the GearPort and items owners.

## 4. Failure table

Every row has a test with fake game folders (Linux: hard links via `link(2)`, junctions as symlinks).

| # | Failure | Behaviour | Test |
|---|---|---|---|
| 1 | Mod source folder missing / no GameParam | `Refused`, no journal, folder untouched | `A_missing_source_refuses_and_touches_nothing`, `A_source_without_GameParam_refuses` |
| 2 | Producer still building (`.building`) | `Refused` | `A_build_in_progress_refuses` |
| 3 | DS2 loader or pack missing | `Refused` | `A_missing_pack_or_loader_refuses` |
| 4 | Missing DS3 me3 package | `Problem` reports it | `A_missing_package_is_a_problem` |
| 5 | Game running at mount | `Refused`, no journal | `Mount_refuses_while_the_game_runs_and_unmount_waits_for_the_exit` |
| 6 | Game running at unmount / recovery | `Deferred`, mount stays; next recovery finishes | same |
| 7 | Foreign `dinput8.dll` in DS2 `Game\` | `Refused`, file untouched, `Status` reports it | `A_foreign_dinput8_refuses_and_is_never_touched` |
| 8 | Known Lordran `dinput8.dll` (manual install) | parked, put back after | `A_known_lordran_build_left_by_the_manual_install_is_parked_and_put_back` |
| 9 | Real `lordran\` folder left by the manual install | parked whole, put back | `A_leftover_real_lordran_folder_is_parked_whole_and_put_back` |
| 10 | Unknown junction/link at `lordran\` | `Refused`, link untouched | `An_unknown_junction_at_lordran_refuses` |
| 11 | Stray ME1 `dinput8.dll`/`modengine.ini` in DS3 `Game\` | `Refused`, untouched | `A_stray_mod_engine_file_refuses_and_is_left_alone` |
| 12 | Mount twice | `AlreadyMounted`, journal and folder unchanged | `Mount_twice_is_the_same_as_once` |
| 13 | Crash after **any** single change of a mount (journal, mkdir, park, link, copy, junction), DSR and DS2, same and other volume | recovery leaves folder, sources and status exactly as before | `A_crash_at_any_step_of_a_mount_is_undone_by_recovery` (4 cases × every step) |
| 14 | Crash after any single change of an unmount | recovery finishes it | `A_crash_at_any_step_of_an_unmount_is_finished_by_recovery` |
| 15 | Crash, then a mount instead of a recovery | the leftover is undone first | `A_crash_while_mounting_is_also_recovered_by_the_next_mount` |
| 16 | Failure while placing (a link refused) | `Failed`, everything undone, no journal | `A_failure_while_placing_undoes_what_was_placed` |
| 17 | File locked briefly | retried, succeeds | `A_transiently_locked_file_is_retried` |
| 18 | File stays locked (game holds the DLL) | `Deferred`; the rest is unmounted; next recovery finishes | `A_file_that_stays_locked_defers_and_the_next_recovery_finishes`, `The_loader_locked_by_the_running_game_defers_until_recovery` |
| 19 | Source on another volume | copy fallback with a warning; unmount by SHA-256 | `Another_volume_falls_back_to_copies_with_a_warning_and_unmounts_by_hash` |
| 20 | Difficulty edits the source in place during the session | the edit shows in game; the link is still ours (identity), removed; the source keeps the edit | `A_difficulty_edit_of_the_source_during_the_session_shows_in_the_game_and_survives_unmount` |
| 21 | Producer rebuilds a source file (new file) during the session | the old link still has the recorded identity: removed | `A_source_replaced_by_a_rebuild_leaves_the_old_link_ours` |
| 22 | Mounted file replaced by someone else | kept, reported, `Status` not clean | `A_mounted_file_replaced_during_the_session_is_kept_and_reported`, `A_loader_changed_during_the_session_is_kept_and_reported` |
| 23 | Junction replaced by a real folder | kept with its contents, never deleted | `A_junction_replaced_by_a_real_folder_is_kept_never_deleted` |
| 24 | Junction target holds files the loader wrote | they survive unmount (link removed, not recursed) | `Mount_copies_the_loader_and_junctions_lordran_…` |
| 25 | Parked original's place taken (e.g. Steam verify) | both kept, `NeedsAttention`, mount refused until resolved, then recovery finishes | `A_parked_original_whose_place_is_taken_keeps_both_and_blocks_the_next_mount` |
| 26 | Parent folder did not exist | created, removed again | `Folders_the_mount_created_are_removed_again` |
| 27 | Stray link to the source, journal lost | adopted, removed at unmount | `A_stray_link_to_the_source_is_adopted_and_removed` |
| 28 | Unreadable journal | `Refused` / `Unreadable`, left untouched, status not clean | `An_unreadable_journal_is_refused_and_left_alone` |
| 29 | Mount made from another `%LocalAppData%` (packaged app) | recovered through the mirror; the other side's stale copy is dropped, not replayed | `The_mirror_journal_in_the_game_folder_recovers_…` |
| 30 | DSR install patched in place (first run) | stock restored from `.before-spells`, patched files backed up and checked, idempotent | `First_run_restores_stock_…`, `Mount_runs_the_first_run_…` |
| 31 | Stock candidate is patched (`.before-items` only) or the mod's own file | `Refused`, nothing changed | `A_stock_candidate_that_is_a_known_patched_file_refuses`, `A_stock_candidate_equal_to_the_mod_file_refuses` |
| 32 | DSR running at first run | `Refused` | `Baseline_refuses_while_DSR_runs` |
| 33 | DS3 Collection launch | nothing written to the game folder, no journal | `Ds3_mounts_nothing_and_never_writes_the_game_folder` |
| 34 | Crash inside the Windows junction call (empty real `lordran\` left), with and without a parked real `lordran\` | the empty folder is removed, the original goes back | `A_crash_inside_the_junction_call_is_recovered` |
| 35 | Locked / access-denied install file during the first run or the pre-scan | `Refused`, no throw, no temp file, install unchanged | `A_locked_install_file_during_the_first_run_…`, `An_unreadable_file_in_the_way_…` |
| 36 | DSR patched in place, or mod links left after a lost journal | `Status` not clean | `Status_is_not_clean_while_DSR_is_patched_in_place`, `Status_is_not_clean_when_mod_links_are_left_without_a_journal` |
| 37 | Parked originals without a journal | `Mount` refuses | `Parked_files_without_a_journal_refuse_the_mount` |
| 38 | Mount of a second folder of the same game (scratch copy) | the first folder's mount is undone first | `Mounting_a_second_folder_first_undoes_the_first_folders_mount` |
| 39 | Intact mount but the plan or a source changed | unmounted and mounted afresh; DS2's `lordran.ini` rewritten | `An_intact_mount_with_an_outdated_plan_is_redone`, `An_intact_DS2_mount_gets_the_current_pack_path` |
| 40 | DS2 pack path longer than the loader's buffer | `Problem` reports it | `A_pack_path_longer_than_the_loader_buffer_is_a_problem` |
| 41 | Clean-up after the entries are back fails (folder locked) | logged, not thrown; the next recovery tidies | `A_locked_state_folder_does_not_throw_out_of_unmount` |
| 42 | A link inside the parked folder | clean-up never walks through it | `Cleaning_the_state_folder_never_follows_a_link` |
| 43 | `SourceOf` with `..`, a root or a drive | null | `SourceOf_never_leaves_the_source_folders` |

## 5. Evidence ledger

| Claim | Label | Source |
|---|---|---|
| `GearPort\out\dsr` top level holds `chr msg param parts movesets` and 14 `.tsv` files | observed | `ls` on the PC, 2026-10-30 |
| DS2 install set: `dinput8.dll` (195,584 B), `lordran\`, `userconfig.properties` | observed | `ls` on the PC |
| `lordran.ini` format: `[lordran]\r\npack=<absolute path>\r\n`, CRLF, ASCII | observed | `od -c` of Michael's `game-folder-files\DS2-Game\lordran\lordran.ini` |
| wall12 pack has `loader.ini` and `title\enc_regulation.bnd.dcx` | observed | `ls` on the PC |
| me3's package path is `…\data\ds3-build\package\bonfire` | observed | `bonfire-ds3.me3` line 13 |
| Known Lordran loader hashes; v2.9 build is stale | observed | mod-mount-ds2.md 3 |
| Patched DSR hash prefixes | observed | mod-mount-wiring.md 1.2 |
| The install's GameParam and msg are patched in place now, with stock in `.before-spells` | inferred | mod-mount-wiring.md 1.5, `ClassicFiles` |
| Stock DSR hashes | unknown | install not readable |
| Hard links on C: need no admin; `ERROR_NOT_SAME_DEVICE` = 17 | inferred | Windows documentation |
| Junction via `FSCTL_SET_REPARSE_POINT` needs no admin; `RemoveDirectoryW` on a junction removes only the link | inferred | Windows documentation; not run on Windows here |
| `FileInfo.LinkTarget` reads a junction's target on Windows | inferred | .NET documentation; `SamePath` also strips an NT `\??\` prefix to be safe |
| Steam's `common` folder is writable without elevation (needed for links, `_dsc-mount\` and the baseline) | **unknown** | mod-mount-wiring.md 4 |
| How Steam verify or update writes through a hard link | unknown | the exposure is the session only; a replaced file is kept and reported (rows 22 and 25) |
| The whole engine on Linux (hard links, identity, symlink "junctions", crashes at every step) | observed | 52 tests here; 545 of 545 run (3 skipped) in the solution |

## 6. Integration (for the wiring, Classic, difficulty and me3 threads; not done here)

Core does not reference `LauncherSettings`. The Model maps its settings into `ModSourceRoots`:

```csharp
// Launcher.Model, e.g. LauncherSettings.ModSourceRoots()
public ModSourceRoots ModSourceRoots() => new()
{
    DsrSource = ModSources?.GetValueOrDefault(Game.Dsr) ?? Core.Launch.ModSourceRoots.DefaultDsrSource,
    Ds2LoaderDir = ModSources?.GetValueOrDefault(Game.Ds2) ?? Core.Launch.ModSourceRoots.DefaultDs2LoaderDir,
    Ds2Pack = Ds2Pack ?? Core.Launch.ModSourceRoots.DefaultDs2Pack,
    Ds3Packages = Ds3Packages is { Count: > 0 } p ? p : Core.Launch.ModSourceRoots.DefaultDs3Packages,
};
var mounts = new ModMount(new ModSources(settings.ModSourceRoots(), LauncherSettings.DefaultDirectory));
var folders = new Dictionary<Game, string> { [Game.Dsr] = settings.ExeDirOf(Game.Dsr), [Game.Ds2] = settings.ExeDirOf(Game.Ds2), [Game.Ds3] = settings.ExeDirOf(Game.Ds3) };
```

- **Game folder per game:** pass `ExeDirOf(game)`:
  - DSR: the install folder;
  - DS2: `Game\`;
  - DS3: `Game\`, checked only.
- **Start-up, focus-in, and every launching `dsc` command:** `mounts.Recover(folders)` before anything else. Log each
  result's `Message`. A `Deferred` result is normal while a game runs.
- **`PlayModeStep`, first step, both modes:**
  1. `mounts.Recover(game, folder)`;
  2. `mounts.EnsureBaseline(game, folder)`;
  3. **Classic only:** abort unless `mounts.Status(game, folder).Clean`;
  4. then `ToClassic` / `ToCollection`.
- **Mount:** a `ModMountStep` runs last among the pre-launch steps, after `DifficultyStep`, in Collection mode only. It
  calls `mounts.Mount(game, folder)` and aborts on `!r.Ok` with `r.Message`.
- **Unmount:** call `mounts.Unmount(game, folder)`:
  - first after the exit (before the read-back);
  - when the launch did not start;
  - then `Recover(game, folder)` after `PostExit`, which covers a game that was never seen.
- **Difficulty:** `ModSources.SourceOf(game, rel)` in place of `DifficultyFiles.ForInstall`. For DS3 this ends today's
  silent "no modengine.ini" skip (mod-mount-ds3.md 7.1).
- **ProfileSwitch:** drop `ClassicFiles.DsrInPlace` and take `dinput8.dll`/`modengine.ini` out of `LoaderFiles` for DS2
  and DS3 (mod-mount-ds2.md 13). Classic relies on `Status.Clean` instead.
- **`dsc`:** add `dsc mount status|recover|baseline <game>` over these four calls. `dsc boot --collection` calls `Mount`,
  waits for the exit, then calls `Unmount`.
- **DS3 natives:** me3's `[[natives]]` could load `dscboot.dll` early. That needs a GameBooter mode that skips
  injection, and it is out of scope here (mod-mount-ds3.md 9). GameBooter's late injection stays the default.

## 7. Open

- Windows behaviour is not run anywhere: the junction P/Invoke, `CreateHardLinkW`, the identity read, and removing a
  junction. The first `dsc mount` on the PC should be a dry pass on a copy of a game folder under
  `C:\Modding\scratch\modmount\`.
- **The packaged-app context and DS2's junction target.** The junction target `<data>\mods\ds2\lordran` lies under
  `%LocalAppData%`. A mount made from the packaged app would point at a folder only that context sees (inferred). For
  agent runs, set `Ds2LordranDir` to a folder outside AppData.
- There is no lock between two processes mounting the same game at once (the launcher and `dsc`).
- **GearPort consistency check is not implemented:** every 3xxx model id should have its parts file. It needs a param
  decode. The process-based "GearPort is building" check is not implemented either; only the `.building` marker is.
- The DS2 `lordran.log` post-boot check (mod-mount-ds2.md 6.6) belongs in the Model's post-start step.

## 8. Adversarial review (2026-10-30)

A second pass assumed the engine was wrong and hunted for deletions of things it did not create, crashes that leave a
mod in place without a journal, Classic launches over a leftover mount, and Windows path or platform assumptions.
Each defect below got a failing test first (`tests/DSCollection.Core.Tests/ModMount/AdversarialTests.cs`); all are
fixed. Linux only, like the rest: none of the Windows code has run.

1. **Half-made junction (inferred for Windows, reproduced with a fake).** `Win.CreateJunction` makes an empty folder,
   then sets the reparse point. A crash between the two left a real empty `lordran\`, which unmount kept as "changed".
   DS2 never got back to rest, Classic stayed blocked, and with a parked real `lordran\` the result was
   `NeedsAttention`. Now an **empty** real folder at a junction target is removed. A non-empty one is still kept.
2. **Exceptions out of the launch step (observed in tests).** A locked or access-denied file threw out of `Mount`
   (pre-scan hash, `PrepareDs2`) and out of `EnsureBaseline` (temp copy, rename), instead of refusing. The likely real
   trigger is Steam's `common` folder without write access. Both now refuse, and remove their temp file. `Recover`
   reports an unreadable journal file instead of throwing. Stale-journal deletion failures are ignored.
3. **`Status.Clean` was blind to DSR (observed in tests).** Classic relies on it. An install patched in place, like
   Michael's now (inferred), or mod hard links left after a lost journal, reported `Clean`. Classic would then boot the
   patched params online. `Status` now checks the GameParam and item.msgbnd hashes against the known patched builds
   and the `*.before-*` copy. It also checks the identity of the four stock-replacing files and of every install
   `parts\` file named like a source part. A copy left by a cross-volume fallback without a journal is still not
   detectable.
4. **Parked originals without a journal.** The mount adopted the links and went on. Its unmount then removed them
   without putting the stock files back, leaving a hole in the install with the stock files orphaned in `_dsc-mount`.
   `Mount` now refuses while `_dsc-mount\parked` holds anything and no journal exists.
5. **One data-folder journal per game.** Mounting a second folder of the same game overwrote the first mount's
   data-folder journal. That second folder could be the scratch copy this doc recommends for the first Windows try.
   The first mount was then reachable only through its mirror. `Mount` now undoes a live mount of another folder
   first.
6. **Stale reuse.** An intact earlier mount was returned as `AlreadyMounted` in two cases: when GearPort had added a
   part, and when a source had been rebuilt or the loader updated. Its DS2 `lordran.ini` was also not rewritten for a
   new pack setting. Now the journal must match today's plan: the same targets and sources, the same source identity
   for links, and the same SHA-256 for copies. Otherwise the mount is redone.
7. **DS2 pack path length.** The loader reads `pack=` into a 260-character buffer and appends `\`
   (mod-mount-ds2.md 1). A longer path is cut, and DS2 boots vanilla. `Problem(Ds2)` refuses a path over 258
   characters.
8. **Clean-up throwing after the entries were back.** A locked `_dsc-mount` folder or journal threw out of
   `Unmount` after the game folder was already restored. Clean-up failures are now logged. A journal that cannot be
   deleted gives `Deferred`, and replaying it is harmless.
9. **Clean-up walked through links (observed on Linux).** `Directory.EnumerateDirectories(AllDirectories)` descends
   into symbolic links. `CleanStateFolder` would have deleted empty folders inside, for example, a pack linked from
   a parked real `lordran\`. Whether .NET follows junctions the same way on Windows is unknown. The walk is now
   explicit and never enters a link, and the parked-files check uses it too.
10. **`SourceOf` escape.** `..`, a rooted path or a drive letter could reach a file outside the mod's sources. The
    difficulty writer edits whatever `SourceOf` returns, so these now return null.

**Found, not fixed (for the project lead):**

- **`EnsureBaseline` is not one-time.** (Fixed in section 11: after a completed first run an unknown live file is refused, not overwritten.) It puts `.before-spells` back whenever the live file differs. That is safe
  against the patch tools writing into the install again. After a real Steam update of DSR, though, it would put the
  old stock file over the new one, on every launch. Accepting an unknown live hash as stock would reopen the "patched
  in place" risk, so this needs a decision. One option is to refuse and ask for "verify integrity" once
  `baseline-dsr.json` records a completed run. `Status` (8.3) follows the same rule.
- **A parked original that went missing during the session.** Unmount removes the link and logs it, but still returns
  `Unmounted` (`Ok`). For DSR that leaves no GameParam in the install. Steam's verify brings it back. It is not reported
  as `NeedsAttention`, because recovery could never finish.
- **Steam verify writing through a hard link** would change GearPort's source. This is unknown. Before the first
  verify, a mounted session needs to be unmounted, and `Status` shows whether one is.
- **Read-only files.** `File.Delete` throws on a read-only file, and a hard link shares the source's attributes. A
  read-only source would leave every unmount `Deferred`. This is not observed; GearPort's output is not read-only as
  far as is known.
- **ReFS / Dev Drive.** `GetFileInformationByHandle`'s 64-bit index is not unique on ReFS. Hard links usually fail
  there, so the copy fallback applies. If they succeed, identity checks should move to `FILE_ID_INFO`. This is
  unknown.
- **`<target>.dsc-mount-tmp`** is deleted at unmount without proof that the mount wrote it. The name is the engine's
  own, so this is accepted.
- **DS2 Classic after a manual install.** A known Lordran `dinput8.dll` or real `lordran\` is parked and put back. The
  DS2 folder therefore stays modded at rest, and `Status` stays not clean until Michael removes the manual install.
  This is by design (no auto-deletion), but the Classic thread should say so in its message.


## 9. Godot

Date: 2026-10-30. The wiring thread connected the engine to every Collection launch path in the Model and in `dsc`; this
section is the Godot side. **The Godot project was not edited or built here**: the lines below were written against
`src/DSCollection.Launcher/UI/LauncherRoot.cs` as it is today and are not compiled (inferred to fit).

### 9.1 What the Model and `dsc` now do (built and tested on Linux)

| Piece | File | What |
|---|---|---|
| `Me3Launch`, `Me3Options` | `Core/Launch/Me3Launch.cs` | Writes `<data>\me3\collection-ds3.me3` (`profileVersion="v1"`, `start_online=false`, `disable_arxan=true`, `savefile`, `[[supports]] darksouls3`, one `[[packages]]` per `ModSources` DS3 package in load order, each `load_after` the previous) and starts `me3.exe launch --profile <p> --game darksouls3 --exe <ExePathOf(Ds3)> --online=false` with no window, draining stdout/stderr into `<data>\me3\last-launch.log`. `Problem()` refuses: me3 missing, a package missing, a bad save name, **`BonfireCollection.sl2` missing** (me3 would copy `DS30000.sl2`, Classic's save), Steam not running |
| `Me3Starter` | `Model/Launch/GameLauncher.cs` | `GameLauncher.DefaultStarter(Ds3)` in Collection when no DS3 `LaunchProgram` is set. Classic DS3 stays `SteamStarter` |
| `IBeforeStartStep`, `ILaunchAbortStep` | `GameLauncher.cs` | `LaunchAsync` calls `BeforeStartAsync` of every step that ran, right before the start; when the launch does not start (a later step refused, the starter refused, the start threw, cancel) it calls `OnLaunchAbortedAsync` in reverse |
| `ModMountWiring` | `Model/Launch/ModMountStep.cs` | Settings → `ModSources`/`ModMount`/`Me3Launch`; `RecoverAll(except)`, `BeforePlayMode(game, mode)`, `MountFor`, `UnmountFor`, `RecoverGame` (this game only), `Status`, `RunAfterExitAsync`. One named mutex (`Local\DSCollection-ModMount`) serialises the launcher and `dsc` |
| `ModMountStep` | same | Collection only. DSR/DS2: `Mount`. DS3: `Mount` as a check (stray `dinput8.dll`/`modengine.ini`) plus `Me3Launch.Problem()` when `Me3Required(Ds3)`. Mounts again in `BeforeStartAsync` (a no-op unless a later step replaced a source file, as `DifficultyWriter` does with temp + rename, which an earlier hard link would not follow). Unmounts in `OnLaunchAbortedAsync`. Refuses a DS2 mount from a packaged process when the `lordran\` junction target is under AppData |
| `ModUnmountStep` | same | Post-exit, first, Collection only; independent of the read-back |
| `PlayModeStep(profiles, entries, mods)` | `Launch/Classic/PlayModeSteps.cs` | Still the first step. With `mods`: recover this game first (both modes); Classic then `EnsureBaseline` and refuses unless `Status.Clean`; only then `ToClassic` |
| `ClassicFiles.For` | `Launch/Classic/ClassicFiles.cs` | No longer lists `dinput8.dll`/`modengine.ini` or DSR's GameParam/item.msgbnd; the save rule and `ClassicExtraFiles` are unchanged |
| `LauncherWiring.Install(..., mods:)` | `OneCharacter/LauncherWiring.cs` | Start-up `RecoverAll`, registers `mods.Step` before the guard and the save write; `PostExitSteps(request)` = `[UnmountStep, ReadBack]`; `RunAfterExitAsync` |
| Settings | `LauncherSettings.cs` | `ModSources` (`{Dsr: GearPort\out\dsr, Ds2: Echoes game-folder-files\DS2-Game}`), `Ds2Pack`, `Ds2LordranDir`, `Ds3Packages`, `Me3Exe`, `Ds3Savefile`; unset = Michael's layout. `ModSourceRoots()`, `Me3Options()` |
| `dsc mods status\|mount\|unmount\|recover [game] [--install DIR] [--data DIR] [--settings FILE]` | `src/dsc/ModsCommand.cs` | Exit 0 ok, 1 usage, 5 refused / not at rest (`status`: a folder mounted, not clean or not found; before the polish audit a mounted or missing folder exited 0). `--install` points one game at a copy (e.g. under `C:\Modding\scratch\modmount\`) for the first Windows try |
| `dsc boot <game> [--classic \| --no-mods]` | `src/dsc/BootCommand.cs` | Default (Collection): `RecoverAll`, `BeforePlayMode`, `MountFor`; DS3 starts through me3 unless `--start` is given; waits for the game to exit and unmounts. `--classic`: recover, baseline, refuse unless clean, mount nothing. `--no-mods`: the old behaviour |

Tests: `tests/DSCollection.Launcher.Model.Tests/ModMount/` (fake Steam installs and sources; real `link(2)` and symlinks on
Linux). The changed Classic test is `ClassicModeTests.Classic_files_for_each_game`.

### 9.2 `LauncherRoot.cs` call sites

1. Field, next to `ProfileSwitch _profiles = null!;`:

```csharp
    ModMountWiring _mods = null!;
```

   (No `_inSession` set: the wiring tracks its sessions itself since the adversarial review, 9.4.)

2. `_Ready`, replace the three lines from `_profiles = new ProfileSwitch();` to the `PlayModeStep` registration, and register
   the mount right after `PendingLoadoutStep` (before `SaveWriteStep`):

```csharp
        // Mount for the session (docs/research/mod-mount.md 9): the game folders rest vanilla. Undo a crash's leftover
        // mounts before anything reads a game folder, then the Classic switch's own recovery.
        _mods = new ModMountWiring(_settings);
        foreach (var line in _mods.RecoverAll()) GD.Print($"Mods: {line}");
        _profiles = new ProfileSwitch();
        foreach (var line in _profiles.Recover(GameInfo.All.Select(g => g.Game))) GD.Print($"Play mode: {line}");
        _launcher.AddStep(new PlayModeStep(_profiles, g => ClassicFiles.For(g, _settings, ClassicFiles.CollectionSaveOf(g, _settings)), _mods));
        _launcher.AddStep(new PendingLoadoutStep());
        // Collection only: mounts DSR/DS2 (DS3: checks me3) before the save write, so a refused mount writes nothing.
        _launcher.AddStep(_mods.Step);
```

   If the round-4 call site (`LauncherWiring.Install`, round4-results.md 6) is in place instead, do not add `_mods.Step`
   yourself and do not call `RecoverAll` here: pass `mods: _mods` to `Install`, which does both, and keep the
   `PlayModeStep(..., _mods)` line before it.

3. `_Ready`, right after `var multiplayer = ...Instantiate<MultiplayerTab>();` and `multiplayer.Initialize(...)`: DS3 starts
   through me3 only for an Offline-mode start without a launch program, so only then are me3's prerequisites checked.

```csharp
        _mods.Me3Required = g => g == Game.Ds3 && multiplayer.Hub.ModeFor(g) == OnlineMode.Offline
            && string.IsNullOrWhiteSpace(_settings.For(g).LaunchProgram);
```

   Nothing else changes for the start: `_launcher.StarterOverride` returns null in Offline mode, and `GameLauncher` then
   uses `Me3Starter` for DS3. Seamless Co-op and ds3os start DS3 without me3 (open, multiplayer thread).

   **Round 5: the `DifficultyStep` must edit the mod sources, not the install.** Its old `FilesFor` names the install's
   GameParam, which during a session is a hard link to GearPort's file: the writer's temp + rename would put a real file
   there, the unmount would keep it as "changed", and the install would not be vanilla again (inferred from the code;
   docs/round5-results.md 1.1). Move the registration **before** `_mods.Step` (after `PendingLoadoutStep`) and pass the
   sources:

```csharp
        _launcher.AddStep(new DifficultyStep(_settings,
            () => _roster.Home == null ? null : BonfireBrowser.TierOf(g => _roster.Of(g)).Tier,
            g => multiplayer.Hub.ModeFor(g) != OnlineMode.Offline,
            files: g => DifficultyStep.FilesFrom(_mods.Sources(), g)));
```

   (`multiplayer` must then be created before this line, or the lambda reads a field set later.) `ModMountStep` still
   mounts again right before the start, so a later registration would also work for the sources.

4. `TravelAsync`: replace the `if (outcome.Started) _ = PostExit.RunAfterExitAsync(request, outcome, ..., launchedUtc)`
   statement with:

```csharp
            if (outcome.Started)
            {
                // The unmount runs first after the exit (Collection), and the game is recovered even when it was never seen.
                _ = _mods.RunAfterExitAsync(request, outcome,
                    request.Mode == PlayMode.Classic ? new IPostExitStep[] { new SwitchBackStep(_profiles) } : [_readBack], launchedUtc).ContinueWith(t =>
                    Callable.From(() =>
                    {
                        GD.Print(t.IsCompletedSuccessfully ? string.Join("\n", t.Result) : $"read-back: {t.Exception?.GetBaseException().Message}");
                        _ = _roster.RefreshAsync(a => Callable.From(a).CallDeferred());
                    }).CallDeferred());
            }
```

   and in its `catch (Exception ex)` block, after `_curtain.Fail(ex.Message);`:

```csharp
            // LaunchAsync only throws after undoing a launch that did not start, or when the boot failed after the start
            // (Steam may still be bringing the game up). Recovering now could unmount under that game; the post-exit wait
            // finds it (or gives up after 3 minutes) and then unmounts.
            _ = _mods.RunAfterExitAsync(request, new LaunchOutcome(true, [], null), [], launchedUtc);
```

   A launch that did not start needs nothing more: `GameLauncher` already unmounted it (`ILaunchAbortStep`), also when
   the starter or the boot function threw before the start function returned (9.4).

5. `_Notification` (focus-in): replace the `Task.Run(() => _profiles.Recover(...))` line with:

```csharp
            _ = Task.Run(() =>
                {
                    foreach (var line in _mods.RecoverAll()) GD.Print($"Mods: {line}");
                    return _profiles.Recover(GameInfo.All.Select(g => g.Game));
                })
                .ContinueWith(_ => _roster.RefreshAsync(a => Callable.From(a).CallDeferred()));
```

   `RecoverAll` leaves every game with a live session alone (9.4): between the start and the moment Steam has the game
   process up, a focus-in would otherwise see a mount whose game is "not running" and unmount it, and the game would boot
   vanilla. An earlier draft of these lines kept its own `_inSession` set, filled only after `LaunchAsync` returned, which
   left exactly that window open (the whole mount-to-world boot, up to 90 s and more).

6. `SettingsPage` (optional): show `_mods.Status(game)` per game (`Clean`, `Notes`) and `_mods.Me3().Problem()` for DS3,
   the same lines `dsc mods status` prints. A DS3 `LaunchProgram` bypasses me3, so the field should warn for DS3.

7. `using`s: `DSCollection.Launcher.Model.Launch` is already there (`ModMountWiring`); `OnlineMode` comes from
   `DSCollection.Core.Online` (already there).

### 9.3 Open (wiring)

- **DS2 Classic after Michael's manual install (inferred: DS2's `Game\` probably still holds a Lordran `dinput8.dll` and a
  stale `lordran\`, mod-mount-ds2.md 7).** `ClassicFiles` no longer parks them, and `Status` is not clean with them in
  place, so a DS2 Classic launch now **refuses** with the file list ("Nothing was moved; see dsc mods status ds2") until
  Michael moves them out by hand. Before this change Classic parked them. A Collection launch still works (the mount parks
  the known build and puts it back). Decision for the lead: keep the refusal, or add a one-time "move the manual install
  into `<data>\mount\first-run\ds2\`" like DSR's baseline (Core).
- `ProfileSwitch` itself was not changed. A `profiles\<game>\state.json` written by the old `ClassicFiles` (with
  `game/dinput8.dll` or DSR in-place entries) would still put those files back once at the next switch back. The real
  `%LocalAppData%\DSCollection` does not exist on the PC (observed, packaged-appdata.md), so no such state is inferred.
- The DS3 save the save sync writes is not checked against me3's `savefile`: if the sync record names `DS30000.sl2`, the
  character is written into Classic's save while me3 plays `BonfireCollection.sl2` (a test run did write `DS30000.sl2`,
  packaged-appdata.md). Owned by the save-sync thread; the mount step only refuses a missing `BonfireCollection.sl2`.
- me3 exits 0 when it fails (source), so a failed me3 start shows as GameBooter's "did not start within 90 seconds"; the
  reason is in `<data>\me3\last-launch.log` and me3's own log. Not run on Windows: the profile, the command line, the
  drain and `Process.GetProcessById` on me3.exe.
- `LauncherSettings.DefaultDirectory` still uses the (redirectable) LocalApplicationData; the appdata thread's one-line
  switch to `AppDataPaths.Root` is for the integrator, and the mount journals, me3 profile and DS2 junction target follow it.

### 9.4 Adversarial review of the wiring (2026-10-30)

Tests: `tests/DSCollection.Launcher.Model.Tests/ModMount/WiringAdversarialTests.cs` (each failed before its fix, observed
on Linux; none ran on Windows).

| Attack | Before | Now |
|---|---|---|
| Focus-in recovery while Steam is still starting the game (Godot's `_inSession` was filled only after `LaunchAsync` returned) | `RecoverAll` unmounted the session: the game booted vanilla | `ModMountStep` begins a **session** before it mounts; `RecoverAll` skips games in a session; it ends with the post-exit unmount, the recovery after `RunAfterExitAsync`, `RecoverGame`, or the abort undo |
| `dsc boot` / `dsc mods recover` in another process during a launcher session (or the launcher's start-up during `dsc boot`) | unmounted the other process's live mount | the session holds `<data>\mount\<game>.session` open with no sharing; another process's `RecoverAll` / `RecoverGame` leaves the game alone ("another DSCollection process ... has a session of it going") and its `BeforePlayMode` refuses. A crashed process's handle is closed by the OS, so a leftover file is ignored (inferred for Windows sharing violations; observed with .NET's flock emulation on Linux) |
| A starter or boot function throwing a type `GameLauncher` did not list (`UnauthorizedAccessException`, `IOException` from GameBooter staging its DLL) | the exception propagated with the mod mounted | anything thrown before the start function returned is undone first (then rethrown when it is not one of the listed types). A known exception **after** the start returned is now `Started=true` ("Started, but the boot failed"), so the post-exit wait unmounts after the exit instead of unmounting under a game Steam is bringing up |
| Steam relaunching the game with a new pid (a start outside Steam) | the post-exit unmount ran in the gap between the two processes: the second booted vanilla | `ModUnmountStep` waits until the game has stayed gone for `ExitSettle` (8 s; tests 0) |
| The player starts the same game again during that wait | (new) | the old unmount step and `RunAfterExitAsync`'s recovery see a newer session token and leave its mount alone |
| `dsc boot` throwing anywhere after the mount (DLL missing, `steam://` not registered, overlay host) | left the game mounted | `try/finally`: settle, unmount, end the session. Ctrl+C still leaves it mounted (documented; the lock file dies with the process) |

Still open after the review (not fixed here):

- **Guard passes a mounted mod online.** `OfflineGuardStep` refuses an online retail start only for a launcher-written
  character. With no `character.json`, no loadout and no sync record, a DSR / DS2 Collection launch with Steam online
  mounts GearPort's params / Echoes' loader and starts on FromSoftware's servers (inferred from the code; Michael's PC has a
  character, so it does not apply to him today). Lead decision: count "the Collection mod is mounted for this launch" as
  launcher-written (a one-line wrapper of `LauncherWrittenFrom` in `LauncherWiring.Install`).
- **`dsc boot` has no offline guard at all** and now mounts by default (DSR params, DS2 loader). Before, it booted the folder
  as it was. `--offline` only tells the DLL. Lead decision: refuse the default mount unless Steam is offline or `--offline`.
- A game Steam takes longer than `GameBooter`'s 90 s plus the post-exit find timeout (3 min) to start (an update, a cloud
  conflict dialog) is recovered before it appears and boots vanilla. Inherent to "never seen = not running".
- `dsc mods unmount` and `UnmountFor` stay explicit: they do not check for another process's session (the engine still
  defers while the game runs).

## 10. Round 5 integration (2026-10-30)

Changes made by the integration run (docs/round5-results.md has the whole account):

| Change | File | Why |
|---|---|---|
| `Unmount(game, folder)` with no journal now removes an empty `_dsc-mount` tree | `Core/Launch/ModMount.cs` | Observed: a kill -9 of `dsc mods unmount dsr` after both journal deletes left `_dsc-mount\parked\...` empty folders that `dsc mods recover dsr` (the Model's per-game path) never removed. Only `Recover(folders)` tidied. Test: `Round5TidyTests` (failed before the fix) |
| `DifficultyStep(..., files:)` and `DifficultyStep.FilesFrom(sources, game)` | `Model/Launch/DifficultyStep.cs` | The difficulty writer edits `SourceOf` files (GearPort's GameParam/item.msgbnd, the DS3 me3 package that serves Data0.bdt/item_dlc2), never the install. Default unchanged |
| `LauncherWiring.WrittenOrModded` | `Model/OneCharacter/LauncherWiring.cs` | 9.4 "guard passes a mounted mod online": with mods wired, every Collection launch counts as launcher-written, so it is refused unless Steam is offline or the start is off-server |
| `dsc boot` refuses a Collection boot of DSR/DS2 (or DS3 with `--start`) unless Steam is offline or `--offline` | `src/dsc/BootCommand.cs` | 9.4 "dsc boot has no offline guard" |
| `LauncherSettings.DefaultDirectory` = `AppDataPaths.Root` | `Model/LauncherSettings.cs` | packaged-appdata.md 5; journals, the me3 profile and the DS2 junction target follow it, and `DSC_DATA_DIR` moves them (the PC script uses that) |

Failure-table row 44: crash after both journal deletes, before the empty folders go -> the per-game recovery removes them
(`Round5TidyTests`, and the end-to-end run's kill -9 sweep).

## 11. Mount audit fixes (2026-10-30)

Each fix has a test that failed before it (observed, Linux; nothing ran on Windows or on the PC):
`tests/DSCollection.Core.Tests/ModMount/MountAuditFixTests.cs`,
`tests/DSCollection.Launcher.Model.Tests/ModMount/DeferredRecoveryTests.cs`,
`tests/DSCollection.Launcher.Model.Tests/ClassicDs3SaveTests.cs`.

| Finding | Before | Now |
|---|---|---|
| A recovery that came back `Deferred` (the game outlived the launcher and the launcher was started again; a hard-linked file still locked after the exit) | printed only; nothing retried until the next start-up or focus-in, so a Steam start ran the mod (online) | `ModMountWiring` watches the game (`DeferredPoll` 5 s, back-off to 1 min while a file stays locked) and recovers it once it has exited, unless a session of it is going here or in another process. `DeferredRecovered` gives the lines. `HasPendingWork` / `WhenIdleAsync()` say whether a session or a watch is still going |
| The launcher closed while the game runs | the post-exit unmount died with the process | Model side done (above); **the Godot close handler is still to do** (call site below). A launcher killed while the game runs and never started again is still left mounted (inferred; it needs a process that outlives the launcher) |
| DS3 Classic with `DS30000.sl2` newer than `BonfireCollection.sl2`, or a record / `SavePath` naming it | `ClassicFiles.For(Ds3)` switched `DS30000.sl2`: after the session the pre-session copy went back and that night's progress went into `profiles\ds3\classic` | DS3's own save is never a Classic entry, and `CollectionSaveOf(Ds3)` gives the account folder's me3 save (`Ds3Savefile`, default `BonfireCollection.sl2`). A `profiles\ds3\state.json` written before this fix with Classic in place still switches back once (inferred; not handled) |
| `EnsureBaseline` after a Steam update of DSR | the old `.before-spells` went over the new official file on every launch | once `baseline-dsr.json` records a first run of the file (now with its `GameFolder`), a live file that is neither stock, nor a known patched build, nor a patched file that run backed up is **refused**, nothing changed; the message says to verify in Steam and, if it comes back after the verify, to move the old `.before-*` copies out of the folder. A patch tool writing the same or a known build again is still brought to stock |
| Copy fallback (another volume) | the whole journal (both copies, flushed) rewritten once per entry: about 4,356 writes for DSR | one extra journal write per mount (6 in all for a cross-volume DSR mount); a crash at any step of a half-linked, half-copied mount is recovered byte-identical |
| A crash inside the mirror's first atomic write | `_dsc-mount\journal.json.tmp` stayed in the game folder for good; `Status` said `Clean` | the clean-up of an un-journaled `_dsc-mount` removes the engine's own `journal.json.tmp` (start-up and per-game recovery both) |
| A reader holding a journal while it is replaced (Windows: `File.ReadAllText` shares Read only, `MoveFileEx` needs DELETE) | the Mounted write failed and the whole mount was undone | every journal / record read shares Read, Write and Delete (`ModMountFileSystem.ReadAllTextShared`), and each journal write is retried like the other file operations. The Windows sharing itself is inferred, not run |

Not changed here: the Classic offline guard for a Classic DSR / DS2 save that still holds the launcher-written copy is in
the working tree already (`OfflineGuardStep.RunsIn` is true for both modes and `ClassicWritten` reads the save in place;
another thread's uncommitted work, `OnlineAuditFixTests`).

### 11.1 Godot call site (`src/DSCollection.Launcher/UI/LauncherRoot.cs`, not edited, not compiled)

- After line 93 (`_mods = new ModMountWiring(_settings);`), before `LauncherWiring.Install` (its start-up recovery may
  start a watch): `_mods.DeferredRecovered += line => GD.Print($"Mods: {line}");` and `GetTree().AutoAcceptQuit = false;`
- In `_Notification` (line 663), first:

```csharp
        if (what == NotificationWMCloseRequest)
        {
            // A Collection session or a deferred recovery is still going: the game folder must go back to vanilla after the
            // game exits, so the launcher stays alive (hidden) until then instead of leaving the mod mounted.
            if (_mods is { HasPendingWork: true })
            {
                GetWindow().Hide();
                _ = _mods.WhenIdleAsync().ContinueWith(_ => Callable.From(() => GetTree().Quit()).CallDeferred());
            }
            else GetTree().Quit();
            return;
        }
```

  `EmbedWatcher` (`LauncherRoot.Embed.cs:230`) still releases the game window on the same notification.

