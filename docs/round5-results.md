# Round 5: mount for the session, integrated

Date: 2026-10-30. Code: this working tree (not committed). Labels: **observed** (seen in a file, a test or a run here, or
read on `player-pc`), **inferred** (follows from code or documentation, not seen happen), **unknown**. No game was started,
nothing was sent to the PC, and on the PC only `C:\Modding\scratch\modmount\` was written.

**The gap (in-game tests, 2026-10-30).** Neither mod was in the game folders, so a Collection (Cross Mode) launch booted
vanilla. **The decision.** The vanilla game folder is the resting state. A Collection launch mounts that game's mod right
before the start and unmounts it after the exit:

- **DSR**: hard links to GearPort's output, with the stock files parked;
- **DS2**: Echoes' `dinput8.dll` as a copy, and a `lordran\` junction;
- **DS3**: nothing in the folder; me3 starts the game from a generated profile.

Start-up and every launching `dsc` command recover a crash's leftovers first. A Classic launch first makes sure nothing is
mounted.

This round merged three verified threads:

- **core**: the engine, `docs/research/mod-mount.md` sections 1-8;
- **appdata**: `docs/research/packaged-appdata.md`;
- **wiring**: the Model, `dsc` and the Godot lines, mod-mount.md section 9.

It then ran the whole thing end to end on fake Steam folders, using the PC's real mod layouts.

## Summary

| What | Result |
|---|---|
| Build | `dotnet build DSCollection.slnx --no-incremental`: **0 errors**. The warnings outside `vendor/` are the 4 known ones: CA1416 `dsc/Program.cs:20`, xUnit2029, xUnit2009, CS8619. None is new (observed). |
| Tests | `dotnet test DSCollection.slnx`: **632 passed, 0 failed, 4 skipped**. Core 391 + 2 skipped; Launcher.Model 241 + 2 skipped. 3 skips are the same as before this run (data-dependent tests). The 4th is the opt-in `StagedLayoutTests`, which passes inside `run.sh` (observed). Before this run: 625 passed, 3 skipped. There are 8 new test cases: 7 that always run and 1 opt-in. |
| End to end, per game, real `dsc` on the PC's mod layouts | **74 of 74 checks pass** (`scratch/round5/e2e/run.sh`, `transcript.txt`). Every unmount and every recovery after a `kill -9` gave a folder **byte-identical to vanilla** (SHA-256 of every file, links not followed). There were **40 hard kills**, at points chosen by a trigger: during the mount (0, 147, 647, 1619 and 2178 of 2178 DSR links placed), during the unmount (2178 down to 3 left), and in the window after the journal deletes. Observed on Linux. |
| Defect found by the end-to-end run, fixed | A kill during `dsc mods unmount`, after both journal copies were deleted, left an empty `_dsc-mount\parked\...` tree. The per-game recovery (`dsc mods recover dsr`, the Model's `RecoverGame`) never removed it, so the folder was not byte-identical (observed). Now `ModMount.Unmount(game, folder)` tidies it. `Round5TidyTests` failed before the fix and passes after (observed). |
| Integration gaps closed | (1) The difficulty writer could edit the vanilla install through the mount. (2) The guard let a mounted mod go online without a character. (3) `dsc boot` had no offline check. (4) `LauncherSettings.DefaultDirectory` now uses `AppDataPaths.Root`. Details in section 1. |
| PC script | `C:\Modding\scratch\modmount\modmount-dryrun.ps1` (SHA-256 `b6200908…`; also at `scratch/modmount/modmount-dryrun.ps1`). It asks for confirmation before each step and runs on a copy unless `-Mode Real`. **Not run.** It passes the PowerShell 7.6 parser (observed). Section 3. |
| Michael's saves, game folders, `C:\Modding\DSCollection`, real `%LocalAppData%\DSCollection` | Not written. On the PC this run read only the mod folders. It wrote only `C:\Modding\scratch\modmount\{inventory\*.tsv, modmount-dryrun.ps1}`. |

## 1. What the integration changed

### 1.1 The difficulty writer edits the mod sources, never the install

`DifficultyStep.FilesFor` still named the install: DSR's `param\GameParam\GameParam.parambnd.dcx`, and DS3's Mod Engine 1
override folder. During a session, DSR's GameParam is a hard link to GearPort's file. `DifficultyWriter.Save` writes a
temp file and renames it over that path. The result would have been:

- a real file replaces the link;
- the unmount keeps it as "changed";
- the parked stock file cannot go back, so the result is `NeedsAttention`;
- Classic refuses until someone fixes it by hand.

This is inferred from the code. With the old Godot order, where difficulty runs before the mount, the writer edited the
vanilla install in place instead.

- **New:** `DifficultyStep(..., files:)` and `DifficultyStep.FilesFrom(ModSources, game)`.
  - DSR: `SourceOf(Dsr, GameParam / item.msgbnd)`, which is GearPort's `out\dsr`.
  - DS3: `SourceOf(Ds3, Data0.bdt / msg\engus\item_dlc2.msgbnd.dcx)`, the last me3 package that has the file, which is
    `ds3-build`. This also ends the old silent "no modengine.ini, skipped".
  - DS2: none.
  - The default is unchanged when `files` is not passed.
- **Godot:** register it before `_mods.Step` with `files: g => DifficultyStep.FilesFrom(_mods.Sources(), g)`. The exact
  lines are in mod-mount.md 9.2 item 3.
- **Tests:**
  - `Round5IntegrationTests.Difficulty_files_from_the_mount_are_the_mod_sources_never_the_install`;
  - `A_difficulty_edit_of_the_source_before_the_mount_reaches_the_game_and_the_install_rests_vanilla`. In this test a
    temp + rename of the source before the mount is what the game sees, and the install is byte-identical afterwards.

### 1.2 A mounted mod never starts online

This was the HIGH item from wiring verification 9.4. `OfflineGuardStep` refused an online retail start only for a
launcher-written character. With no `character.json`, no loadout and no sync record, a DSR or DS2 Collection launch with
Steam online would mount the mod and start on FromSoftware's servers (inferred).

- **New:** `LauncherWiring.WrittenOrModded(written, mods)`. With mods wired, every Collection launch answers "the
  Collection's mod for X is mounted for this launch". Classic keeps the plain rule.
- **Test:** `A_collection_launch_without_a_character_is_refused_online_and_leaves_the_folder_vanilla`. DSR and DS2 are
  refused, and both folders are byte-identical and `Clean` afterwards. The mount step runs before the guard, and the
  refusal undoes the mount through `ILaunchAbortStep` (observed).

### 1.3 `dsc boot`

A Collection boot of DSR or DS2, or of DS3 with `--start` (which bypasses me3), is now **refused** unless one of these
holds:

- `SteamOnlineState.Probe` says Steam is offline;
- `--offline` is given;
- `--no-mods` is given, which boots the folder as it is.

me3 starts DS3 with `--online=false` itself. The usage text says this. It is Windows-only and was built but not run.

### 1.4 `LauncherSettings.DefaultDirectory` is `AppDataPaths.Root`

This was the one-line integrator edit from packaged-appdata.md 5. The path is `DSC_DATA_DIR` when that is set. Otherwise it
is the real `%LocalAppData%\DSCollection`, never a package's private copy. The mount journals, the me3 profile and DS2's
`lordran\` junction target follow it.

On Linux it is the same path as before (observed: all tests unchanged). The other lines in that table (GameBooter,
DifficultyWriter ledger, plans, wiki, templates) are not switched yet.

### 1.5 Core: tidy on the per-game unmount

See the Summary row "Defect found by the end-to-end run". This is mod-mount.md section 10, failure-table row 44.

### 1.6 Files changed in this run

- `src/DSCollection.Core/Launch/ModMount.cs`
- `src/DSCollection.Launcher.Model/Launch/DifficultyStep.cs`
- `src/DSCollection.Launcher.Model/OneCharacter/LauncherWiring.cs`
- `src/DSCollection.Launcher.Model/LauncherSettings.cs`
- `src/dsc/BootCommand.cs`
- new tests:
  - `tests/DSCollection.Core.Tests/ModMount/Round5TidyTests.cs`;
  - `tests/DSCollection.Launcher.Model.Tests/Round5/{Round5IntegrationTests,StagedLayoutTests}.cs`;
- `docs/research/mod-mount.md` (9.2 item 3, section 10)
- `scratch/round5/e2e/*`
- `scratch/modmount/modmount-dryrun.ps1`

The Godot project was not edited (it cannot be built here).

## 2. End to end on fake Steam folders (observed, Linux)

`scratch/round5/e2e/run.sh` rebuilds the layout from scratch each time with `make_layout.py`, runs the steps below, and
prints PASS/FAIL. The output is in `transcript.txt` and the manifests in `manifests/`. It takes about 1 minute.

### 2.1 The layout

- **Mod sources, at `C:\Modding`'s layout.** These are listed on the PC into `C:\Modding\scratch\modmount\inventory\`
  (observed): 3318 files under `GearPort\out\dsr`, including the **2174** `parts\*.partsbnd.dcx`; 12,593 under `ds3-build`
  (without `package\`); and the DS2 `game-folder-files`.
  - **Real files staged from the PC:**

    | File | SHA-256 / size |
    |---|---|
    | DSR GameParam | `d8d36bbd` |
    | DSR item.msgbnd | `0d345219` |
    | `c0000.anibnd.dcx` | real |
    | `c0000_dlc.anibnd.dcx` | real |
    | 2 parts | real |
    | DS2 `dinput8.dll` | `fd02b4ae` = Lordran v2.11-seam13 |
    | `userconfig.properties` | real |
    | `lordran\lordran.ini` | `040b2fc6` |
    | `control.txt` | real |
    | wall12 `loader.ini` | real |
    | `title\enc_regulation.bnd.dcx` | real |
    | DS3 `Data0.bdt` | real |
    | `item_dlc1/2.msgbnd.dcx` | real |
    | `bonfire-ds3.me3` | real |
    | `launch-bonfire-ds3.bat` | real |

  - **Every other file** is a sparse placeholder of its real size, about 13 GB apparent and 125 MB on disk. The mount
    never reads a linked file's content. It checks identity, so placeholders exercise the same code.
- **Steam installs.** The folder names are `GameInfo`'s, and the files are those the mount and `Status` read, plus typical
  neighbours: exes, `steam_api`, other languages, stock parts, `.bdt`/`.bhd`. **The real Steam folders are not readable
  from here**, so the neighbour files, their sizes and the stock content are stand-ins (inferred layout). DSR is set up as
  Michael's is now (inferred, mod-mount-wiring.md 1.5):
  - GameParam and item.msgbnd patched in place;
  - stock copies in `*.before-spells`;
  - spells-only copies in `*.before-items`.
- **Big folders.** DS2's `lordran\` is a junction (a symlink on Linux) to the launcher-owned folder, whose `lordran.ini`
  names the staged wall12 pack. DSR's 2178 entries are hard links to the staged GearPort copy.

### 2.2 What was checked

| Game | Check | Result |
|---|---|---|
| DSR | `status` before | NOT clean ("differs from its stock copy"), exit 5 |
| | `mount` | 2178 entries, 4 originals parked. **2178/2178** install files share the GearPort file's identity. The mirror journal is in the install. The first-run backup of the patched in-place files is in `<data>\mount\first-run\dsr\` and equals the old in-place GameParam |
| | `unmount` | **byte-identical to vanilla.** That is the starting manifest, except that GameParam and item.msgbnd now hold their `.before-spells` content. `status` is clean |
| | 10 kills during mount, then `recover dsr` | byte-identical each time (left states: journal `Mounting` with 0/147/647/1619 links; `Mounted` with 2178) |
| | 8 kills during unmount, then `recover dsr` | byte-identical each time (`Unmounting` with 2178 to 3 links left; done) |
| | empty `_dsc-mount` tree after the journal deletes | removed by `recover dsr` (the fixed defect) |
| | full mount, launcher "dies", `recover all` | byte-identical |
| DS2 (vanilla `Game\`) | `status` before | clean |
| | `mount` | `dinput8.dll` is `fd02b4ae…` (copy). `lordran\` is a link to `owned\mods\ds2\lordran`. `lordran.ini`, read through the link, says `pack=<staged wall12 pack>` |
| | `unmount` | byte-identical. A log the "loader" wrote through the junction survives in the target (the link is removed, never recursed) |
| | 7 kills during mount, 4 during unmount, start-up recovery | byte-identical each time |
| DS2 (manual Echoes install in `Game\`: known loader + real `lordran\`) | `status` before | **NOT clean**: Classic refuses until the manual install is moved (section 5) |
| | mount / unmount / 11 kills / recovery | 2 originals parked and put back. Byte-identical to the manual state each time |
| DS3 | `mount ds3` | "nothing goes in the DS3 folder; me3 serves `package\bonfire` + `ds3-build`". `Game\` byte-identical, no journal. A stray `modengine.ini` refuses |
| Sources | inode, size and mtime of all 15,900 source files, and SHA-256 of the real ones | unchanged. Nothing was deleted or rewritten |
| Launcher pipeline (`StagedLayoutTests`, real `GameLauncher` + `PlayModeStep` + `ModMountStep`, fake starter) | Collection launch per game | At the start, DSR has 2177 parts (3 stock + 2174) and the mod GameParam, and DS2's `lordran.ini` names the pack. After `RunAfterExitAsync` each folder is byte-identical and `Clean`, and Classic's guard (`BeforePlayMode(Classic)`) passes |
| | DS3 me3 profile | Has `profileVersion = "v1"`, `start_online = false`, `disable_arxan = true`, `savefile = "BonfireCollection.sl2"` and `game = "darksouls3"`, which are the fields of Michael's working `bonfire-ds3.me3` (observed on the PC). `package\bonfire` comes first and `ds3-build` last |

Linux stands in for Windows here. `link(2)` stands in for `CreateHardLinkW`, a symlink for the junction, `samefile` and
the inode for `GetFileInformationByHandle`, and `SIGKILL` for `TerminateProcess`.

## 3. The PC-side dry run: `C:\Modding\scratch\modmount\modmount-dryrun.ps1`

The script was written and parse-checked. **It has not been run.** It needs this round's `dsc`, which has `dsc mods`, built
on the PC. Pass it with `-Dsc`. The script never builds anything and never writes `C:\Modding\DSCollection`.

```powershell
# 1. on a copy (default): copies the files the mount touches to C:\Modding\scratch\modmount\copy\<stamp>\
powershell -ExecutionPolicy Bypass -File C:\Modding\scratch\modmount\modmount-dryrun.ps1 -Game dsr -Dsc <path>\dsc.dll
powershell -ExecutionPolicy Bypass -File C:\Modding\scratch\modmount\modmount-dryrun.ps1 -Game ds2 -Dsc <path>\dsc.dll -CrashTest
powershell -ExecutionPolicy Bypass -File C:\Modding\scratch\modmount\modmount-dryrun.ps1 -Game ds3 -Dsc <path>\dsc.dll
# 2. only after clean copy runs, on the real Steam folder (game closed, no Steam update or verify running)
powershell -ExecutionPolicy Bypass -File C:\Modding\scratch\modmount\modmount-dryrun.ps1 -Game dsr -Mode Real -Dsc <path>\dsc.dll
```

What it does:

1. **Preflight (read only).**
   - Refuses while the game runs.
   - Sets `DSC_DATA_DIR=C:\Modding\scratch\modmount\data`, so journals, the DSR first-run backup and the DS2 junction
     target stay outside AppData and the real `%LocalAppData%\DSCollection`.
   - Prints `dsc mods status`.
   - Writes a manifest of the folder. It never enters a junction. It hashes the touchable files, or every file with
     `-FullHash`.
   - `-PlanOnly` stops here.
2. **Type `MOUNT`.** It runs `dsc mods mount <game>`. Then it shows what Windows shows:
   - DSR: `fsutil hardlink list` for GameParam, item.msgbnd and `c0000`, and the count of `parts\*_3*` files;
   - DS2: the `dinput8.dll` hash, plus `LinkType`/`Target` of `lordran\` and the `lordran.ini` it reads through the
     junction.
3. **Type `UNMOUNT`.** It runs `dsc mods unmount <game>` and compares against the manifest from step 1. On DSR's first run,
   exactly GameParam and item.msgbnd are expected to differ, now equal to their `.before-spells`. The script checks this
   and points to the backup.
4. **`-CrashTest`, copy only. Type `CRASH`.** It mounts again, runs `Stop-Process -Force` on dsc right after the journal
   appears, runs `dsc mods recover`, and compares again.

The transcript and manifests go to `C:\Modding\scratch\modmount\runs\<stamp>-<game>-<mode>\`.

What the copy mode proves and what it does not (inferred):

- **Proves** on Windows: `CreateHardLinkW` on C:, the junction `FSCTL`, the identity read, `RemoveDirectoryW` on a
  junction, the mirror journal, and recovery after `TerminateProcess`.
- **Does not prove:** whether Steam's `common` folder is writable without elevation (unknown). Only `-Mode Real` answers
  that. `dsc` refuses cleanly if it is not writable.

## 4. Unverified until a real launch

| Item | Label | How it gets verified |
|---|---|---|
| The Windows file-system calls: hard link, junction, identity, non-recursive junction removal | inferred (code read against the docs; Linux equivalents observed) | script copy mode |
| Steam `common` writable without admin (links, `_dsc-mount\`, the DSR baseline) | **unknown** | script `-Mode Real` |
| Real stock DSR hashes. The e2e stock content is synthetic; `EnsureBaseline` trusts `.before-spells` unless it is a known patched hash | unknown | script `-Mode Real` prints both hashes |
| DSR loads hard-linked params, msg and parts as ordinary files | inferred (a hard link is the same file) | DSR Collection launch: ported gear in the shop/inventory |
| The DS2 loader resolves `lordran\` next to its module through a junction and reads `pack=` | inferred (a junction is transparent to CreateFileW; `main.c` uses the module path) | DS2 Collection launch; `lordran\lordran.log` in the junction target |
| The me3 profile: `[[packages]]` (Michael's file uses the alias `[[package]]`), two packages with `load_after`, `--game darksouls3 --exe … --online=false` | inferred from me3 v0.13.0 source (mod-mount-ds3.md 3) | DS3 Collection launch; `<data>\me3\last-launch.log` |
| GameBooter finds and injects `darksoulsiii.exe` started by me3 rather than Steam | inferred | DS3 Collection launch with auto-boot |
| me3 exits 0 on failure, so a failed start shows as the 90 s boot timeout | observed in source | the log |
| The running game locks a hard-linked file, so the unmount is `Deferred` until exit | inferred (tested with a fake lock) | quit to desktop, then `dsc mods status` |
| Steam verify or update writing through a hard link would change GearPort's source | unknown | never verify while mounted; `Status` shows a live mount |
| The session lock (`FileShare.None`) and the named mutex in a packaged process | inferred | a launcher plus `dsc boot` at the same time |
| The Godot call sites (mod-mount.md 9.2, now with the difficulty order) | not compiled | Godot build on the PC |
| A game that Steam takes longer than 90 s + 3 min to start (an update, a cloud-conflict dialog) is recovered before it appears, so it boots vanilla | inferred, by design | none; documented |

## 5. Decisions still open for the lead

1. **DS2 Classic with Michael's manual Echoes install still in `Game\`** (inferred present). `Status` is not clean, so
   **DS2 Classic refuses** until it is moved. The e2e shows Collection works and restores it. Options:
   - keep the refusal; the message lists the files and `dsc mods status ds2`;
   - or add a one-time Core move into `<data>\mount\first-run\ds2\`, like DSR's baseline.
2. **`EnsureBaseline` is not one-time.** After a real Steam update of DSR, it would put the old `.before-spells` over the
   new stock on every launch (core verify). Suggestion: once `baseline-dsr.json` records a finished run, refuse and ask
   for a Steam verify instead.
3. **The me3 package order** puts the stale `ds3-build\package\bonfire` first and the live `ds3-build` last (later wins).
   This is deliberate in mod-mount-ds3.md 2: ds3-build is missing 250 loadable files. It deviates from the brief's "the
   package path is the live build". It is confirmed by no logged run.
4. **The DS3 save-sync target** is not checked against me3's `savefile` (`BonfireCollection.sl2`). A sync record naming
   `DS30000.sl2` would write Classic's save. This is for the save-sync owner.
5. **Seamless Co-op and ds3os** still start DS3 without me3 (multiplayer thread).
6. **Ctrl+C during `dsc boot`** leaves the game mounted until the next recovery (documented in its usage text).

## 6. Messages for the other threads

**Classic thread.**

- `PlayModeStep` is still the first step. With `mods` it does three things before `ToClassic`, in both modes:
  - undoes this game's leftover mount;
  - in Classic, brings DSR to stock (`EnsureBaseline`);
  - refuses unless `Status.Clean`.
- `ClassicFiles.For` no longer lists `dinput8.dll`, `modengine.ini` or DSR's in-place GameParam/item.msgbnd. Classic
  relies on `Status.Clean`. The save rule is unchanged: the game's own save is parked only when it is the Collection's
  save, and with Bonfire's `savefile` redirect, `DS30000.sl2` belongs to Classic alone.
- DS2 Classic now refuses while the manual Echoes install is in `Game\` (section 5.1). Your refusal message should say:
  "move `dinput8.dll` and `lordran\` out of the DS2 `Game\` folder (they are Echoes' manual install), or launch in
  Collection".
- An old `profiles\<game>\state.json` that lists `game/dinput8.dll` or DSR in-place entries would restore them once. None
  is inferred to exist, because the real `%LocalAppData%\DSCollection` does not exist.
- `GameLauncher` starts Classic through Steam and does not use `StarterOverride`. This was observed in the opt-in test,
  which was then changed to call only the guard.

**Auto-boot thread.**

- Nothing goes in a game folder for auto-boot. `dscboot.dll` stays in `%LOCALAPPDATA%\DSCollection\autoboot`.
  `GameBooter.DefaultWorkDir` is not switched to `AppDataPaths.Autoboot` yet (packaged-appdata.md 5).
- A DS3 Collection start is now `me3.exe launch --profile <data>\me3\collection-ds3.me3 --game darksouls3 --exe
  <ExePathOf(Ds3)> --online=false`. The process the starter returns is **me3.exe, not the game**. GameBooter must keep
  finding `darksoulsiii.exe` by name and injecting late (inferred; not run).
- me3 also applies its own `skip_logos`. Both skips applied together without a problem (observed, mod-mount-ds3.md).
- An me3 `[[natives]]` entry could load `dscboot.dll` early. That needs a GameBooter "skip injection" mode; GameBooter
  stays the default.
- me3 exits 0 even on failure. Read `<data>\me3\last-launch.log` when the boot times out.
- `dsc boot`'s Collection default now refuses DSR/DS2 unless Steam is offline or `--offline` is given.

**GearPort thread.**

- `C:\Modding\GearPort\out\dsr` is now the **live source**. During a DSR session, its GameParam, item.msgbnd, the two
  `c0000` anibnds and all 2174 parts are hard links in the install.
  - Write new outputs as temp file + rename. A rename leaves the session's link on the old file, which is safe. Writing
    into an existing file in place changes the running game's file.
  - Never delete `out\dsr` while DSR is mounted.
- Write a `.building` marker in `out\dsr` for the length of a build. The mount refuses while it is there. The engine checks
  for the marker but does not detect a running GearPort process.
- **Risk (inferred).** After the first Collection launch, the DSR install is stock again: GameParam and item.msgbnd come
  from `.before-spells`. An `all-dsr` run that reads the *install* as its base would drop the spells and item-standard
  changes. Build from the stock copy plus your own patches, never from the install.
- Not implemented: the check that every DSR 3xxx model id has its parts file. It needs a param decode.
- The difficulty writer now edits `out\dsr\param\GameParam\GameParam.parambnd.dcx` and `out\dsr\msg\ENGLISH\
  item.msgbnd.dcx` in place, and leaves `*.before-difficulty` next to them. A rebuild resets its values, and its ledger
  treats the rebuilt values as the new originals.

**Spells thread.**

- The spells patch must go into GearPort's output (the mod source), **not** into the DSR install.
- The install's `*.before-spells` files are the stock reference that `EnsureBaseline` and `Status` use. Never delete,
  rename or overwrite them.
- If a patch tool writes into the install again, `Status` turns not-clean and Classic refuses. The next Collection launch
  or Classic preparation backs up the patched file under `<data>\mount\first-run\dsr\<stamp>\` and puts stock back.
- `KnownPatchedDsr` lists the patched hash prefixes (mod-mount-wiring.md 1.2). Add any new in-place build there, or
  `.before-items` (spells-only, `e2292ae9`) could be mistaken for stock.

**Balance (difficulty) thread.**

- Use `DifficultyStep(..., files: g => DifficultyStep.FilesFrom(mods.Sources(), g))` and register it before the mount step
  (mod-mount.md 9.2 item 3).
- The files are now:
  - DSR: GearPort's `out\dsr` GameParam and item.msgbnd;
  - DS3: `ds3-build\Data0.bdt` and `ds3-build\msg\engus\item_dlc2.msgbnd.dcx`, the files me3 serves last.
- The default `FilesFor` (the install / Mod Engine 1) is kept only for compatibility, and should go.
- **HIGH:** `dsc difficulty` (`src/dsc/DifficultyCommand.cs:50`) still calls `DifficultyFiles.ForInstall`. Run against
  DSR, it edits the **vanilla install** in place: the scaled params would then be live in Classic and online, and `Status`
  would be not clean. Switch it to `FilesFrom(new ModSources(settings.ModSourceRoots(), data), game)` before anyone runs it
  again. This run did not change it.
- The ledgers (`DifficultyWriter.DefaultLedgerDirectory`) are not yet under `AppDataPaths.Difficulty`.

## 7. Reproduce

```bash
dotnet build DSCollection.slnx --no-incremental                # 0 errors
dotnet test DSCollection.slnx                                  # 632 passed, 4 skipped
scratch/round5/e2e/run.sh /mnt/user-data/uploads               # 74 checks; needs the staged PC files (section 2.1)
```

`run.sh` rebuilds `scratch/round5/e2e/root` (about 125 MB on disk) and deletes it at its next start. It sets
`DSC_DATA_DIR` and `XDG_CONFIG_HOME` to the fake layout, so nothing outside it is written.

## Sources

- `docs/research/mod-mount.md` (sections 1-10), `mod-mount-ds2.md`, `mod-mount-ds3.md`, `mod-mount-wiring.md` and
  `packaged-appdata.md`; the verify reports of the core, appdata and wiring threads, as given to this run.
- Read on `player-pc`, read-only:
  - `GearPort\out\dsr`, `BonfireCollection\data\ds3-build`, `EchoesOfLordran\game-folder-files` and the wall12 pack
    (listings in `C:\Modding\scratch\modmount\inventory\`);
  - `tools\me3\bonfire-ds3.me3` and `launch-bonfire-ds3.bat`;
  - SHA-256 of the staged files.
- This run: `scratch/round5/e2e/transcript.txt` and `manifests/`, plus the test logs.
