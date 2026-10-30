# Packaged %LocalAppData%: one data folder, a warning, and a one-time migration

Date: 2026-10-30. Code: `src/DSCollection.Core/Common/AppDataPaths.cs` and
`src/DSCollection.Launcher.Model/Launch/PackagedDataMigration.cs` (both new). Tests:
`tests/DSCollection.Launcher.Model.Tests/PackagedData/` (28 tests, fake folders; 9 of them added by the adversarial
check in section 7). No existing file was changed. The
call-site edits are listed in section 5 for the integrator.

Labels:

- **observed**: read on `player-pc` (read-only `ls`, `stat`, `sha256sum`, `cat` through `device_bash`), or quoted
  from Microsoft's documentation;
- **inferred**: follows from the code, the documentation or the files, but was not seen happen;
- **unknown**.

Nothing was written on the PC. The real `%LocalAppData%\DSCollection` and the packaged folder were only read.

## 1. The problem

| # | Finding | Label |
|---|---|---|
| 1 | `C:\Users\player\AppData\Local\DSCollection` does not exist. | observed |
| 2 | `C:\Users\player\AppData\Local\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local\DSCollection` exists: 4977 files at 06:18. In section 3 of `mod-mount-wiring.md` it had 4968. | observed |
| 3 | Its `sync-*.json` files name `C:\Users\player\AppData\Local\DSCollection\backups\…` as their backup path, and the backups are in the package folder. So the runs wrote to what they thought was the real path. | observed |
| 4 | The packaged app also has `LocalCache\Roaming\Godot\app_userdata\DSCollection\` (Godot logs and shader cache) from the launcher runs. There is no `LocalCache\Roaming\DarkSoulsII` or `…\DarkSoulsIII`. | observed |
| 5 | The real saves were changed in place: `Roaming\DarkSoulsIII\0110000100bc614e\DS30000.sl2` is from 06:08:40 with hash `2d63272e…`, which is the `lastReadSha256` in the packaged `sync-ds3.json`. `DS2SOFS0000.sl2` is from 05:07 with hash `ef7a5e8b…`. | observed |
| 6 | Microsoft documents this (Windows 10 1903 and later, for virtualized packaged apps): "All newly created files and folders in the user's AppData folder … are written to a private per-user, per-app location; but merged at runtime to appear in the real AppData location", and "Modifications to existing files under the user's AppData folder is allowed". Also: "In response to a file open command, the OS will open the file from the per-user, per-package location first." | observed (docs) |
| 7 | Programs that tool runs start (`dsc`, the Godot launcher, and the games they start directly) run inside the Claude package and inherit this redirection. Rows 2 to 5 show it for `dsc` and the launcher. | inferred |

What follows from that:

- **A tool run's new files are invisible to Michael's launcher.** This covers settings, sync records, ledgers,
  `profiles\`, backups and any journal written under `%LocalAppData%`. A mount journal kept there would never be
  recovered. That is why `mod-mount-wiring.md` puts the journal in `<install>\_dsc-mount\`, and that rule stands.
- **A tool run's changes to existing files reach the real file** (rows 5 and 6). Once Michael's launcher has made
  `launcher.json` or `sync-ds3.json`, a tool run changes the real file in place. Files it creates next to them stay
  private, so the state is split half and half (inferred from row 6).
- **A packaged run reads its own copy first** (row 6). After the migration below, tool runs still see the package's old
  test files rather than Michael's. Agents should not rely on reading his state through `%LocalAppData%`.
- **The package's copy goes away when the Claude app is uninstalled.** Microsoft: "When a package is uninstalled …
  any redirected writes to AppData … are removed". The only copies of Michael's DS2 and DS3 saves from before the test
  writes are in that folder (section 4), so they should be archived soon.
- **New save files are a related risk** (inferred, not seen). If a game or me3 started from a tool run creates a new
  file under `%APPDATA%`, such as `BonfireCollection.sl2` (me3 creates it when it is missing, `mod-mount-ds3.md` item 7),
  that file goes to `LocalCache\Roaming\DarkSoulsIII\…` and the real game never sees it. The launcher should create
  that file itself, and an agent must never make it.
- **Unknown:** `dscboot.log` (06:19) is in the package's `autoboot\`, and dscboot.dll writes it next to its own module
  (`native/AutoBoot/src/log.h`). The DLL was loaded from `…\AppData\Local\DSCollection\autoboot\dscboot-*.dll`, which
  exists only inside the package view. So the game processes of those test boots apparently ran inside the package
  too, which means they were started as children of `dsc`, not by an independent Steam. This was not checked. An
  unpackaged game started by Steam could not load that DLL from a packaged run's work folder.

## 2. `AppDataPaths` (Core, `DSCollection.Core.Common`)

The one place that resolves the launcher data folder.

| Member | What it gives |
|---|---|
| `LocalAppData` | The **real** `%LocalAppData%`: `SHGetKnownFolderPath(FOLDERID_LocalAppData, KF_FLAG_NO_PACKAGE_REDIRECTION)`, falling back to `Environment.GetFolderPath`. Microsoft on that flag: "returns the path that would be returned were it not running inside a packaged process" (observed, docs). |
| `Root` | `DSC_DATA_DIR` if it is set to a fully qualified path (surrounding spaces and quotes trimmed, so cmd's `set DSC_DATA_DIR="C:\x"` works; a drive-relative `C:x` or rooted `\x` is ignored), else `<LocalAppData>\DSCollection`. `RootFor(local, override)` is the testable form. In a test host it throws unless `DSC_DATA_DIR` is a safe temp folder (section 8; `ResolveRoot` is the testable form). |
| `Combine(...)`, `Autoboot`, `Difficulty`, `Wiki`, `Plans`, `Templates`, `Maps`, `Hubs`, `Archive` | Paths under `Root`. |
| `Package`, `IsPackaged`, `Detect()` | `GetCurrentPackageFullName`. `APPMODEL_ERROR_NO_PACKAGE` (15700) means not packaged, and `ERROR_INSUFFICIENT_BUFFER` (122) means packaged. A missing API (Windows 7) counts as unpackaged. It never throws. The family name comes from the full name (`Name_Version_Arch_Resource_Publisher` → `Name_Publisher`). The redirection target comes from `KF_FLAG_RETURN_FILTER_REDIRECTION_TARGET` ("This flag causes the target of the direction to be returned", observed, docs), or else `Packages\<family>\LocalCache\Local`. |
| `Warning`, `WarningFor(ctx, root, localAppData?)` | Null when not packaged, or when `Root` is outside any `AppData` folder, the real LocalAppData and the real roaming AppData (a `DSC_DATA_DIR` elsewhere is not redirected; a LocalAppData moved by folder redirection, with no `\AppData\` in its path, still warns). Otherwise it is one paragraph that says the package's name, where new files really go, and that the launcher Michael starts himself will not see them. It also says how to avoid this: start from Explorer or a normal terminal, or set `DSC_DATA_DIR`. |
| `FindPackagedCopies(local, "Claude_*")`, `PackagedCopyOf`, `FamilyOfPackagedCopy` | The `Packages\Claude_*\LocalCache\Local\DSCollection` folders. The package suffix varies by install, so the name is globbed. |

`DSC_DATA_DIR` is opt-in and is not set anywhere. It is meant for a tool run that has to hand files to Michael's
launcher through a folder outside AppData (for example `C:\Modding\scratch\…`), and for runs that must not touch the
real folder at all. Do not point it at the real `%LocalAppData%\DSCollection` from a packaged process: new files would
still be redirected.

`GetCurrentPackageFullName` in a child process of the Claude app is expected to return the Claude package, because
that process is redirected (row 7). This was **not run** here, since that needs Windows. The first `dsc` run from a
tool will show it: print `AppDataPaths.Package.Detail`.

## 3. `PackagedDataMigration` (Launcher.Model, `DSCollection.Launcher.Model.Launch`)

`PackagedDataMigration.RunAtStartup()` returns one `PackagedMigrationReport` per packaged folder it finds. It follows
`mod-mount-wiring.md` 3.3, with the deviations noted below.

**When it runs.** Only in an unpackaged process: a packaged process gets `Ran=false` and nothing is written. It skips a
source whose fingerprint matches the one in `migrated-from-packaged.json`. The fingerprint is a SHA-256 over path,
size and time of the files it would read, so test churn in `autoboot\` does not trigger a rerun. A run that ended with
warnings is tried again at the next start. `Force` and `DryRun` are options.

**Links.** The packaged folder is walked by hand: a symbolic link, junction or other reparse point is never entered
or read, and is reported as left behind. (`Directory.EnumerateFiles` follows directory symlinks on Unix, observed in a
probe here, and loops on one that points up.)

**Copy rule.** It copies only. The source is never changed (a test hashes the whole source tree before and after).
Every copy goes to `<target>.dsc-migrate.tmp`, is checked against the source's SHA-256 and gets the source's
modification time. Right before the move it checks again that no newer file has appeared under the target name.

| Class | Packaged path | Rule |
|---|---|---|
| wiki | `wiki\<source>\**` | All or nothing per source. It is taken only when the packaged `pages.jsonl.gz` exists and the real one is missing, empty or older. Then each file is copied if it is missing or older and different. `pending.jsonl` (an unfinished import) is never copied. |
| cache | `maps\**`, `icons\**`, `themes\**`, `hubs\bounds.tsv` | Per file: copied when the real file is missing, or older **and** different. A newer or equal real file is never replaced. |
| ds3os | `ds3os\Injector.dll` | Only when its SHA-256 is in `Options.KnownDs3osInjectors`, which is **empty**. So today it is reported with its hash and left behind. Its origin is unknown (wiring 3.1). |
| settings | `launcher.json` | Only machine settings, and only where the real file leaves them unset (missing or null). Every absolute path must exist on the PC, and list entries that do not exist are dropped. A value equal to the built-in default is not copied. Nothing is copied when the real file is newer. Before an existing real file is changed, it is copied to `archive\packaged-app\<family>\launcher.json.before-migration-<stamp>`. Unknown fields in the real file are kept. |
| archive | `backups\**` (including `*.bak` names inside it) | Copied as evidence to `archive\packaged-app\<family>\backups\…`, checked, and never placed under `backups\` (so `RestorePoints` and `SaveBackups.List` do not see it; there is a test). Each archived save backup produces a notice. |
| left behind | everything else | Grouped by entry, each with a reason. |

**Machine settings that are copied:** `SteamRoot`, `Ds3DataDirs`, `Ds3Regulation`, `Ds2ModelDirs`, `GearPortOut`,
`ModRoot`, `DsrDataDirs`. Per game: `InstallDir`. These only say where things are on this PC (previews, tables, the co-op
hash).

**Launch settings stay behind** (changed by the adversarial check, section 7): per game `LaunchProgram`,
`LaunchArguments`, `ClassicExtraFiles`, and `BootDll`, `ModSources`, `Ds3Packages`, `Me3Exe`. Each one changes what a
launch does to a game: `LaunchProgram` starts Classic launches too (`SettingsStarter`), `ClassicExtraFiles` makes every
Classic launch move files out of the game folder, `BootDll` is injected into every game, and `ModSources` /
`Ds3Packages` decide what a Collection launch mounts or serves. A test run may point them at a scratch build, a fake
launcher or a test package, so carrying them would let a test run's choice reach Michael's real launches. He sets them
himself; the defaults need none of them.

**Three deviations from wiring 3.3.2,** both following that section's own rule that "anything that names a save, a slot, a
character or a ledger of written values stays behind":

- `Games.*.SavePath` stays behind: it names a save, and the launcher finds the newest save itself.
- `Difficulty` and `PlayMode` stay behind: they are Michael's choices, and a test run can set them to Hard or Classic.
  `Slot`, `ShownGame` and `Ds3Savefile` stay behind as well.
- The launch settings above (`LaunchProgram`, `LaunchArguments`, `ClassicExtraFiles`, `BootDll`) stay behind, although
  3.3 listed them.

**Left behind with a reason:**

- `character.json`, `one-character.json`, `characters\`;
- `sync-*.json`: these are still read, for a notice only;
- `pending-loadout-*.json`, `journey.json`;
- `templates\`, `profiles\`, `difficulty\`, `autoboot\`;
- `ui.json*`, `planner-draft.json`, `plans\`, `npc-quests.json`, `multiplayer.token`, `rejected\`;
- `archive\`, the marker, any mount journal;
- `*.tmp`, `*.partial`, `*.bak*`;
- anything unknown ("not on the migration allowlist"), for example a `me3\` or `mods\` folder a packaged run made;
- links and junctions (never followed).

**The report** has `Copied`, `Archived`, `SettingsFilled`, `SettingsLeft`, `Skipped`, `Notices` and `Warnings`, plus
`Summary()` lines for the log. Each run's report is stored in `migrated-from-packaged.json`, one record per source.
Copied files are stored one line each: `sha256 bytes new|replaced class path`.

**Notices.** There is one per archived save backup:

> A copy of your Dark Souls II: Scholar of the First Sin save DS2SOFS0000.sl2 from 2026-10-30 03:34 UTC, taken by a
> launcher run started from the Claude app ("Before launching Dark Souls II"), is kept in …\archive\packaged-app\Claude_pzs8sxrjxfjjc\backups\ds2\…. It is not a restore point.

And one per packaged sync record that says a test run wrote a real save:

> A launcher run started from the Claude app wrote ACHILLES into slot 2 of …\DS30000.sl2 on 2026-10-30 06:08 UTC. The
> launcher here has no record of that write. The save from before it is kept in ….

**Dry run on the observed layout.** The file names and sizes come from the PC listing at 06:18. Bodies were empty
sparse files, except `launcher.json`, `sync-*.json` and `reason.txt`, which used the real text. The result:

- copy 4914 files, 193 MB (wiki 4529, cache 385);
- archive 9 files, 16.8 MB;
- fill no settings: the packaged `launcher.json` has only `SavePath`, `Slot`, `PlayMode`, `ShownGame` and the default
  `Difficulty`/`SteamRoot`, all of them left behind;
- leave behind `autoboot\` (59 files, 205 MB), `character.json`, `difficulty\`, `ds3os\`, `journey.json`,
  `pending-loadout-*.json` ×3, `planner-draft.json`, `sync-*.json` ×2 and `ui.json*` ×5;
- produce 4 notices.

A real run took about 10 s here, with hashing included. The marker was 0.6 MB. The hash shown for `Injector.dll` in that
run is the hash of an empty sparse file, not of the real DLL.

## 4. New on the PC since the wiring audit (observed, for Michael)

- **A second real save was written by a test run.** At 06:08 a launcher run from the Claude app wrote ACHILLES
  (masterRevision 1) into **slot 2 of `Roaming\DarkSoulsIII\0110000100bc614e\DS30000.sl2`**:
  - `sync-ds3.json`: `originalSha256` `d5042397…`, `writtenSha256` `29b0aeef…`;
  - the file then changed again at 06:08:40 and was read back at 06:09 as `2d63272e…`, which is its hash now.

  `DS30000.sl2` is **Classic's** save. With Bonfire's save redirect, the Collection's DS3 save is
  `BonfireCollection.sl2` (`mod-mount-ds3.md` item 7). The copy from before the write is
  `backups\ds3\20261030-060817-3874594_DS30000.sl2` in the package folder. Its hash is `d5042397…`, which equals
  `originalSha256`. Together with the DS2 save (wiring 3.2, `21cf6105…`), these two package files are the only
  pre-test copies. They disappear if the Claude app is uninstalled.
- New since that audit: `sync-ds3.json`, `pending-loadout-dsr.json` (DSR slot 4 loadout), `backups\ds3\…` and two more
  `backups\character\` files. `character.json` is now 23 KB (06:09).
- The packaged `launcher.json` is unchanged in content (587 B, 06:17).

The migration archives both save backups and names them in notices. Putting either save back is Michael's decision.

## 5. Call sites that should switch to `AppDataPaths` (for the integrator)

Status 2026-10-30 (round 6, test isolation): every row marked **done** is applied. Each edit replaced one expression
and, in Core, added `using DSCollection.Core.Common;`. The rows marked **open** belong to files other agents own this
round, or to the Godot project (not compiled here); their exact lines are given.

**The edit that matters most** is `LauncherSettings.DefaultDirectory` (done in round 5). Most of the launcher derives from it:

- `ThemeAssets.Root`, `UiSettings.DefaultPath`, `MapPage.AtlasDir`, `ItemIcons.CacheDir`;
- `SettingsPage`, and `LauncherRoot.MultiplayerOptions` (lines 668-673);
- `ProfileSwitch.DefaultRoot`, `CharacterStore`, `PendingLoadout.PathFor`, `JourneyBook`, `JourneySource`, `ClassicFiles`,
  `FrameGenSettings.DefaultPath`, `ModMountStep`, `GameLauncher` (Me3 data directory).

| File:line | Was | Now | Status |
|---|---|---|---|
| `src/DSCollection.Launcher.Model/LauncherSettings.cs:151` | `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSCollection");` | `DSCollection.Core.Common.AppDataPaths.Root;` | done (round 5) |
| `src/DSCollection.Core/Difficulty/AreaScaling.cs:134` (`DifficultyWriter.DefaultLedgerDirectory`) | `… "DSCollection", "difficulty");` | `AppDataPaths.Difficulty;` | done |
| `src/DSCollection.Core/Planner/BuildPlan.cs:63` | `… "DSCollection", "plans");` | `AppDataPaths.Plans;` (line 77, `planner-draft.json` in the parent folder, follows) | done |
| `src/DSCollection.Core/Lore/NpcQuests.cs:41` | `Path.Combine(Environment.GetFolderPath(…LocalApplicationData), "DSCollection", "npc-quests.json");` | `AppDataPaths.Combine("npc-quests.json");` | done |
| `src/DSCollection.Core/Games/SlotProvisioner.cs:143` (`SlotTemplate.DefaultDirectory`) | `Path.Combine(Environment.GetFolderPath(…), "DSCollection", "templates", game.ToString().ToLowerInvariant());` | `Path.Combine(AppDataPaths.Templates, game.ToString().ToLowerInvariant());` | done |
| `src/DSCollection.Core/Wiki/WikiStore.cs:27` | `Path.Combine(Environment.GetFolderPath(…), "DSCollection", "wiki");` | `AppDataPaths.Wiki;` | done |
| `src/DSCollection.Core/Wiki/WikiStore.cs:38` | `localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);` | `localAppData ??= AppDataPaths.LocalAppData;` | done |
| `src/DSCollection.Core/Launch/ModMount.cs:29` (`ModMount.DefaultDataDirectory`, new row) | `Path.Combine(Environment.GetFolderPath(…LocalApplicationData), "DSCollection");` | `AppDataPaths.Root;` | done. `ModSources`' default data folder now agrees with `LauncherSettings.DefaultDirectory` when `DSC_DATA_DIR` is set (before, Core's default ignored it) |
| `src/DSCollection.Launcher.Model/Hubs/HubMap.cs:467` | `Path.Combine(System.Environment.GetFolderPath(…), "DSCollection", "hubs", "bounds.tsv");` | `Path.Combine(DSCollection.Core.Common.AppDataPaths.Hubs, "bounds.tsv");` | done |
| `src/dsc/MapCommand.cs:37` | `outDir ??= Path.Combine(Environment.GetFolderPath(…), "DSCollection", "maps", game);` | `outDir ??= Path.Combine(DSCollection.Core.Common.AppDataPaths.Maps, game);` | done. Now agrees with the launcher's `MapPage.AtlasDir` (`LauncherSettings.DefaultDirectory\maps`) when `DSC_DATA_DIR` is set. The in-game minimap (`native/AutoBoot/src/minimap.cpp:86-91`) still reads `FOLDERID_LocalAppData\DSCollection\maps` unless `dscboot.ini` has `[minimap] dir=`, which the launcher does not write (observed by grep), so with `DSC_DATA_DIR` set the minimap does not see these atlases (before: the launcher's Map page did not). Open: write `[minimap] dir=<AppDataPaths.Maps>` into `dscboot.ini` (GameBooter's owner) |
| `src/DSCollection.Core/Launch/GameBooter.cs:31` (`GameBooter.DefaultWorkDir`) | `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSCollection", "autoboot");` | `AppDataPaths.Autoboot;` plus `using DSCollection.Core.Common;` | done by GameBooter.cs's owner this round (observed in the working tree, line 36, adversarial pass 2026-10-30) |
| `src/DSCollection.Launcher/UI/LauncherRoot.cs:671` (Godot) | `: Path.Combine(OS.GetUserDataDir(), "mod");` | `: AppDataPaths.Combine("mod");` (needs `using DSCollection.Core.Common;`). Optional: an empty fallback for the co-op hash; `OS.GetUserDataDir()` is `%APPDATA%\Godot\app_userdata\DSCollection`, a second folder that is also redirected when packaged, row 4 | **open** (Godot, not compiled here) |

**Deliberately not switched:**

- `src/DSCollection.Core/Graphics/FrameGen.cs:26` (`FrameGen.DefaultDirectory`, `framegen-restore.json`,
  `framegen-request.json`). That file is also compiled into `dsc-framegen.exe` (`DSCollection.FrameGenHelper.csproj`
  links `Core/Graphics/*.cs` only), the Native AOT program the elevated scheduled task runs. `AppDataPaths` is not in
  that project (observed: the build fails with CS0234), and making the elevated helper honour `DSC_DATA_DIR`, a
  variable any user process can set, would widen what it trusts. The launcher (unpackaged) and the helper agree on
  `GetFolderPath(LocalApplicationData)` today (inferred). Tests pass their own restore path (observed:
  `FrameGenTests.RestorePath`). If it is ever switched, link `Common/AppDataPaths.cs` into the helper and decide
  whether the helper may read `DSC_DATA_DIR`.
- `src/DSCollection.Launcher.Model/Launch/ModMountStep.cs:454-455` (`UnderAppData`): it asks whether a mount target is
  inside any AppData folder (the packaged-refusal check), not where launcher data lives. It already lists
  `AppDataPaths.LocalAppData` first.
- `src/DSCollection.Core/Graphics/FrameGenTask.cs:22` (`ProgramFiles\DSCollection\FrameGen`, the helper's install
  folder) and `src/dsc/DifficultyCommand.cs:45` (`ProgramFilesX86\Steam`, the game install): not launcher data.
- `src/DSCollection.Core/Launch/Me3Launch.cs:63` and `SaveLocations.KnownFolders` (`%APPDATA%\DarkSoulsIII`, Documents):
  the games' saves, not the launcher folder (see section 8 for what that means for tests).

These also stay as they are:

- `MultiplayerTab.cs:395-396`: the F6 standalone test, which is meant to use Godot's own folder.
- `SaveLocations.KnownFolders.RoamingAppData()`: the games' saves, not the launcher folder.
- The help and doc-comment strings that say `%LocalAppData%\DSCollection`: still correct.

`WikiStore.AdoptPackagedCopies` (`CodexData.cs:25`) overlaps with the migration. It scans every `Packages\*` (not only
`Claude_*`), copies `pending.jsonl`, and replaces text files without comparing times. Once the migration runs at
start-up it has nothing left to do, so the `CodexData.cs:24-28` block can be removed. Keeping it is harmless.

**New wiring (also not done; the Godot edits are not compiled here):**

1. `LauncherRoot._Ready`, as the first line before `_settings = LauncherSettings.Load();` (line 74), because the
   migration may create `launcher.json`:
   `RunAtStartup` never throws (any exception becomes a warning and the run is retried at the next start), and `RunOne`
   refuses in a packaged process just as `Run` does.
   ```csharp
   if (AppDataPaths.Warning is { } packagedWarning) GD.PushWarning(packagedWarning);
   foreach (var r in PackagedDataMigration.RunAtStartup()) foreach (var line in r.Summary()) GD.Print($"Packaged data: {line}");
   ```
   Show each report's `Notices` once to Michael, for example as a status line. They are kept in the marker, so the
   Settings page can list them again with `PackagedDataMigration.History()`. The first run copies about 210 MB, about
   10 s here. If that is too slow on the UI thread, run it before the window shows.
2. `SettingsPage.cs:145`: append `AppDataPaths.Warning` to the `Settings: …` label when it is not null.
3. `src/dsc/Program.cs` `Main`, after the encoding line:
   `if (DSCollection.Core.Common.AppDataPaths.Warning is { } w) Console.Error.WriteLine("warning: " + w);`
4. Optional `dsc appdata status|import [--dry-run] [--force]`. `status` prints `AppDataPaths.Root`, `Package.Detail`,
   `FindPackagedCopies()` and `History()`. `import` runs the migration and prints `Summary()`. It refuses when packaged,
   as the class already does.

## 6. Unknown / open

| # | Item | Status |
|---|---|---|
| 1 | What `GetCurrentPackageFullName` returns in `dsc.exe` started from the Claude app | inferred (packaged); one run of `dsc appdata status` shows it |
| 2 | Whether the test boots' game processes ran inside the package (the `dscboot.log` location suggests so) | unknown |
| 3 | The SHA-256 of a released ds3os `Injector.dll`, to allow its copy | unknown |
| 4 | Whether Michael wants the pre-test DS2 and DS3 saves back | his decision |
| 5 | Whether Windows on `player-pc` is 1903 or later (the merge behaviour above) | inferred: the observed split matches 1903+, and copy-on-write would have left the real saves untouched |

## 7. Adversarial check (2026-10-30)

Each defect got a failing test first (`PackagedData/PackagedDataMigrationVerifyTests.cs` and `AppDataPathsVerifyTests`
in `AppDataPathsTests.cs`); all 9 failed on the code as first written and pass now.

**Fixed:**

| # | Defect | Effect before the fix |
|---|---|---|
| 1 | `AddNotices` used `DateTime.ParseExact` outside any catch, and `Run` caught only IO/JSON errors. | A file such as `backups\ds2\20261399-996060-…_x.sl2` threw `FormatException` out of `RunAtStartup`, which is meant to run first in `_Ready`: the launcher would not start. Now `TryParseExact`, and `Run` turns any exception into a warning. |
| 2 | `RunOne` is public but only `Run` checked for a packaged process. | `dsc appdata import --from` calling `RunOne` from the Claude app would write into the package's copy. |
| 3 | `LaunchProgram`, `LaunchArguments`, `ClassicExtraFiles`, `BootDll`, `ModSources`, `Ds3Packages`, `Me3Exe` were carried; `LaunchArguments` and `ClassicExtraFiles` with no check at all, `LaunchArguments` even without its `LaunchProgram`. | A test run's fake launcher, test package, self-test boot DLL or `..\..\` extra file would reach Michael's real launches, Classic included. Now left behind with a reason (section 3). |
| 4 | The `*.bak` rule came before the `backups\` rule. | A save backup named `…DS30000.sl2.bak` was left behind instead of archived: lost evidence. |
| 5 | `Directory.EnumerateFiles(…, AllDirectories)` follows directory symlinks on Unix (probe: a link to `..` was walked until the path got too long). | A link in the packaged folder made it copy `maps\loop\loop\…` into the real folder, or read files outside the package through it. On Windows a junction would be listed as an unreadable file, stopping the run every start. Now links are never entered. |
| 6 | Known ds3os hashes were compared case-sensitively. | An upper-case hash in the list never matched. |
| 7 | `RootFor` took any `Path.IsPathRooted` override. | `DSC_DATA_DIR="C:\x"` with cmd's quotes silently fell back to the real folder (the run that should not touch it did); `C:x` resolved against the current folder. |
| 8 | `WarningFor` only looked for `\AppData\` in the path. | With LocalAppData moved by folder redirection (e.g. `D:\Profiles\player\Local`) a packaged process got no warning. |
| 9 | A carried game setting created empty `Games.<game>` objects even when nothing was filled. | Cosmetic; a new `launcher.json` held `"Ds3": {}`. |

**Not fixed (outside these files, or a design call):**

- **Mount targets under AppData break when a packaged run mounts** (inferred from rows 6 and 7 and `mod-mount-ds2.md`
  10). The DS2 plan points the `lordran\` junction at `%LOCALAPPDATA%\DSCollection\mods\ds2\lordran\`. A mount made by
  `dsc` from the Claude app creates that folder inside the package, but the junction in the game folder is not
  redirected, so for a game Steam starts (unpackaged) it dangles: `lordran.ini` is missing and DS2 boots vanilla. The
  same holds for me3's `%LocalAppData%\DSCollection\me3\session\ds3\` package if the game ends up unpackaged. The mount
  code should take its folder from `AppDataPaths` and refuse to mount from a packaged process (or keep its owned folder
  in `<install>\_dsc-mount\`, which is never redirected). For the mount thread.
- **`Detect()` fails open:** a return code other than 15700 or 122 counts as unpackaged, so the migration would run.
  Inside a package its writes land in the package copy, which is harmless but wasted. Not seen; no fix.
- **Mixed caches:** within a wiki source or one map folder, files are compared one by one, so a real folder with some
  newer files and some older ones ends up mixed (for example a newer real tile next to a packaged `atlas.json`). The
  caches are rebuilt by the launcher, so this was left as designed.
- **A corrupt marker** is replaced by a new one, losing the record of earlier runs (the copies are idempotent).
- **The first run is about 10 s** (section 5, item 1); if it runs on the UI thread the window waits.
- **Windows behaviour not run here:** junction and reparse-point attributes, `KF_FLAG_*`, the quoted override from cmd,
  `GetCurrentPackageFullName`. A packaged app's own `LocalCache` files are expected to be ordinary files (not reparse
  points); if they were, the walk would skip them and report every one as a link, which the summary would show.

## 8. Test isolation (round 6, 2026-10-30)

Why: on 2026-10-30 06:08 a test launcher run wrote the master over Michael's DS3 character (fixed in `291a12e`). The
rule since: a test can never resolve the real `%LocalAppData%\DSCollection`, and every default that would is a bug.

**The guard (`AppDataPaths`, Core).** `Root`, and so every folder under it (`Combine`, `Autoboot`, `Difficulty`,
`Wiki`, `Plans`, `Templates`, `Maps`, `Hubs`, `Archive`, `Warning`) and everything that derives from it
(`LauncherSettings.DefaultDirectory`, `DefaultPath`, `Load()`, `new CharacterStore()`, `ProfileSwitch.DefaultRoot`,
...), throws `TestHostDataException` (an `InvalidOperationException`) when the process is a test host and
`DSC_DATA_DIR` is not a safe folder.

| Member | What |
|---|---|
| `TestHost`, `IsTestHost` | Why this process counts as a test host, decided once: `DSC_TEST_HOST` or `DOTNET_RUNNING_IN_TEST` set (anything but empty, `0`, `false`); the entry assembly or the process (`Environment.ProcessPath`) named with `testhost`, `xunit`, `vstest`, or ending in `.Tests` (Microsoft.Testing.Platform runs the test project's own exe); or a loaded `xunit.*`, `Microsoft.TestPlatform.*`, `Microsoft.VisualStudio.TestPlatform.*` or `testhost` assembly. `DetectTestHost(entry, process, assemblies, env)` is the testable form. Observed here: `dotnet test` gives entry assembly `testhost`, process `dotnet`. |
| `ResolveRoot(local, override, testHost, temp?)` | `RootFor` when `testHost` is null. In a test host it throws unless the override is fully qualified, **inside the system temp folder** (`temp`, default `Path.GetTempPath()`), not inside `<LocalAppData>\DSCollection` or `<LocalAppData>\Packages`, and does not contain LocalAppData. Both the real LocalAppData (`KF_FLAG_NO_PACKAGE_REDIRECTION`) and this process's `GetFolderPath(LocalApplicationData)` are checked. |

Inside temp, not just outside LocalAppData (adversarial pass, 2026-10-30): the first version accepted any absolute
folder outside LocalAppData, so `%APPDATA%\DarkSoulsIII` (the DS3 and DS2 saves), `Documents\NBGI` (DSR's),
`C:\Modding\DSCollection` or a Steam game folder passed the guard; off Windows it also accepted the real
`~/.local/share/DSCollection`, because the initializer has already moved `XDG_DATA_HOME`, so the "real LocalAppData"
the guard compared with was the moved copy (observed: the proof test, extended with the folders as they were before
the initializer, failed on Linux before the fix). A string under temp is also the only form that passes, so a
`\\?\C:\...`, UNC or 8.3 spelling of a real folder is refused too (inferred; Windows paths cannot be built on Linux).
Windows puts temp at `%LocalAppData%\Temp\` (inferred: the default `TMP`), which is why temp, not "outside
LocalAppData", is the rule. The launcher folder and `Packages\` are refused even under temp. Not covered: a symbolic
link or junction under temp that points at a real folder (the check compares strings; no test makes one). There is no opt-out other than `DSC_DATA_DIR`. Outside a test host nothing
changed (`RootFor` is the same; tests prove the default is still `<LocalAppData>\DSCollection`).

**The module initializers (`tests/*/TestDataIsolation.cs`, one per test project).** Before any test of the assembly
runs, `[ModuleInitializer] TestDataIsolation.Initialize` makes `<temp>/dsc-tests/<core|model>-<pid>-<random>/`, sets
`DSC_DATA_DIR` to its `data/` (always, overriding any inherited value, so two runs never share), sets `DSC_TEST_HOST=1`
(child processes inherit both), and deletes the folder at process exit. vstest sometimes ends the test host before
`ProcessExit` runs (observed: two run folders left behind once), so each start also removes earlier run folders whose
process is gone and that are older than ten minutes (observed: both were removed by the next run). Off Windows it also points `XDG_DATA_HOME`
(`SpecialFolder.LocalApplicationData`), `XDG_CONFIG_HOME` (`ApplicationData`, the saves' `%APPDATA%` and the
`user-dirs.dirs` that `MyDocuments` reads), `XDG_CACHE_HOME`, `XDG_STATE_HOME` and `HOME` (`UserProfile`,
`MyDocuments` = `HOME/Documents`) into the run folder, creating each (`GetFolderPath` returns "" for a missing
folder). No code in `src/` reads `LOCALAPPDATA`, `APPDATA`, `HOME` or `XDG_*` itself (observed by grep), so on Windows
only `DSC_DATA_DIR` matters: Windows Known Folders are not environment variables and cannot be moved in-process.

**Proof (tests in the same files).** `TestDataIsolationRealRootTests.The_real_launcher_folder_throws_in_the_test_host`
runs alone (a `DisableParallelization` collection, after the parallel tests), clears `DSC_DATA_DIR`, then sets it to
`""`, a relative path, `<LocalAppData>\DSCollection` and, for each user folder as it was before the initializer
(`TestDataIsolation.OriginalUserFolders`: LocalAppData, ApplicationData, Documents, the profile), the folder itself and
its `DSCollection`, `DarkSoulsIII` and `NBGI`, and asserts that `AppDataPaths.Root`, `Autoboot`,
`Combine`, `Warning`, the Core defaults (`DifficultyWriter.DefaultLedgerDirectory`, `BuildPlan.DefaultDirectory`,
`NpcQuests.DefaultProgressPath`, `SlotTemplate.DefaultDirectory`, `WikiStore.DefaultRoot`, `ModMount.DefaultDataDirectory`)
and the launcher defaults (`LauncherSettings.DefaultDirectory`, `DefaultPath`, `Load()`, `new CharacterStore()`,
`ProfileSwitch.DefaultRoot`, `FrameGenSettings.DefaultPath`, `PendingLoadout.PathFor`, `DifficultyStep.LedgerDirectory`)
all throw. Other tests check that each default lands under the run's temp root, that this process is detected as a
test host, the detection rule, and the `ResolveRoot` cases above (observed: all pass on Linux).

**What the suite wrote before (observed, Linux).** A run with `HOME` pointed at an empty sentinel folder, before the
initializers existed, left nothing there but .NET's own `.dotnet/corefx` shared memory; an instrumented run with the
initializers, keeping the run folders, left `data/` and the XDG folders empty. So no current test writes the default
launcher folder or the user folders; the guard is the backstop that makes a future one fail instead of writing.

**Test audit: paths that can still reach real user folders (grep of `tests/` for `SpecialFolder`, `%LOCALAPPDATA%`,
`%APPDATA%`, `Documents`, `C:\Users`, `C:\Modding`, and of the APIs that default to real folders).**

| Test | What | Risk | Status |
|---|---|---|---|
| `Launcher.Model.Tests/OneCharacter/OnlineGuardTests.cs:61` `The_guard_runs_before_the_save_write_so_a_refused_launch_writes_nothing` | `new OneCharacterService(Store, NoSlotProvisioner.Instance)` with no `FindSave` and no `SaveRoots`, a saved master and a DS3 launch with no save path, on `new GameLauncher(new LauncherSettings())` with no starter override. | **High (inferred).** If the online guard ever let it through, `SaveWriteStep` asks `FindSave`, which is `FindSaveOnDisk` over `SaveRoots.Current()`: on Windows Michael's real `%APPDATA%\DarkSoulsIII\<id>\DS30000.sl2`, the incident's file. Then the default starter runs: for DS3 `Me3Starter` with the default settings' me3 path (`C:\Modding\BonfireCollection\tools\me3\...`), so the test would also start DS3 on the PC. Off Windows it now scans the run folder. | done (observed in the working tree, round-6 integration): `FindSave = _ => null` and a fake starter. |
| `Launcher.Model.Tests/Round5/Round5IntegrationTests.cs:96` | Same construction for a Collection launch of DSR and DS2 with no character. | Medium (inferred): no master, so nothing to write today; a fixture change that adds one would scan the real saves. | done (round-6 integration). |
| `Launcher.Model.Tests/ModMount/LaunchWiringTests.cs:266` | Same construction; no launch runs. | Low. | done (round-6 integration). |
| `Launcher.Model.Tests/Round6Wiring/FrameGenWiringTests.cs:72` and `:96`, `Round4/CoreProvisionerTests.cs:48` | Same construction (no `FindSave`, no `SaveRoots`); no launch runs (missed by the first audit, found in the adversarial pass). | Low. | done (round-6 integration; also `WiringVerifyTests.cs:134/137`). |
| `Launcher.Model.Tests/ModMount/LaunchWiringTests.cs:250` `A_packaged_process_refuses_a_ds2_mount_whose_junction_target_is_under_appdata` | Builds `Ds2LordranDir` under the real `GetFolderPath(LocalApplicationData)` (`DSCollection-test-never-created\lordran`) and asserts the packaged refusal does not create it. | Medium (inferred): if the refusal regressed, a junction target would be created under Michael's real `%LocalAppData%` on Windows (a sibling of `DSCollection`, not inside it). Off Windows it is now the run folder. | done (round-6 integration): the target is under both `AppDataPaths.LocalAppData` and the run folder, else the test returns. |
| `Launcher.Model.Tests/ClassicRealFilesTests.cs:28` | `LauncherSettings.Load()` with no path, opt-in (`DSC_REAL_FILES=1`). | None now: it used to read Michael's real `launcher.json`; it now reads the run folder's (absent), so it gets the default settings. | Behaviour change to note: to read the real settings again, copy `launcher.json` somewhere and pass that path (e.g. from a `DSC_REAL_LAUNCHER_JSON` variable). |
| `Core.Tests/Wiki/WikiTests.cs:501` | `NpcQuests.Load()`: progress from `DefaultProgressPath`. | None now: read-only, and now the run folder (before: the real `npc-quests.json` on Windows, so the result depended on Michael's progress). | fixed by the guard and initializer. |
| `Core.Tests/Saves/SaveLocationsTests.cs:136` `Current_user_folders_resolve` | `SaveRoots.Current()` and `GetFolderPath(ApplicationData)`. | None: strings only, no file is opened. On Windows they are the real folders by design. | keep. |
| `Core.Tests/Graphics/FrameGenTests.cs:182` | `GetFolderPath(ProgramFiles)` compared with `FrameGenTask.InstalledHelper`. | None: strings only. | keep. |
| `C:\Users\player\…`, `C:\Modding\…`, `C:\Program Files (x86)\Steam` literals in `PackagedDataMigration*Tests`, `AppDataPathsTests`, `BaselineAndSourcesTests`, `LaunchTests`, `LaunchWiringTests:323`, `Me3LaunchTests`, `SteamOnlineStateTests`, `SaveLocationsTests:52` | JSON or expected strings; the migration tests check existence through an injected set (`_existing`). | None found (inferred from reading each use): no file is opened at those paths. | keep. |

**Recommended next guard (applied in the round-6 integration: `KnownFolders.Documents()`/`RoamingAppData()` return `<DSC_DATA_DIR>\test-user\...` in a test host, and `Me3Launch.SaveRoot` falls back through `KnownFolders.RoamingAppData()`; see docs/round6-results.md).** `SaveRoots.Current()` / `KnownFolders.Documents()` /
`KnownFolders.RoamingAppData()` (`Core/Saves/SaveLocations.cs`) and `Me3Launch.SaveRoot`'s fallback
(`Core/Launch/Me3Launch.cs:63`) resolve the real save folders in a test host on Windows. Making them throw under
`AppDataPaths.IsTestHost` (as `Root` does), unless a `DSC_SAVE_ROOTS`-style override is set, would turn the first row
above from "inferred high" into "cannot happen". `SaveLocationsTests.Current_user_folders_resolve` would then assert
the throw instead.

**Pre-existing failures seen while doing this (observed, not caused by it).** `GameCloserTests.A_game_whose_save_never_goes_quiet_is_left_running`
and `SaveQuiet_is_false_for_a_save_held_open_for_writing_or_missing` failed in an unmodified copy of the repo on this
Linux box, before any edit, and once passed in a later run (timing). Some Core writer and provisioning tests failed
once with `No space left on device` while other agents shared the disk; they pass when rerun.
In the adversarial pass (a copy of the working tree at 09:30) Launcher.Model had 24 failures in `OneCharacterTests`,
`OneCharacterVerifyTests`, `CoreProvisionerTests`, `OneCharacterLoopTests` and `Ds3SaveGuardTests` (the DS3
Collection-save rule other agents were changing at the time). They fail the same with this section's `AppDataPaths`
change reverted (observed), and none mentions `TestHostDataException`.

## Sources

- **PC, read-only:**
  - `C:\Users\player\AppData\Local\DSCollection` (absent);
  - `…\Packages\Claude_pzs8sxrjxfjjc\LocalCache\{Local,Roaming}` listings;
  - the full file list of `LocalCache\Local\DSCollection` (name, size, time);
  - its `launcher.json`, `sync-ds2.json`, `sync-ds3.json`, `pending-loadout-dsr.json` and `backups\ds3\…\reason.txt`;
  - `sha256sum` of `backups\ds3\…DS30000.sl2`, of `Roaming\DarkSoulsIII\0110000100bc614e\DS30000.sl2` and of `Roaming\DarkSoulsII\0110000100bc614e\DS2SOFS0000.sl2`.
- **Microsoft Learn:**
  - "Understanding how packaged desktop apps run on Windows"
    (`learn.microsoft.com/windows/msix/desktop/desktop-to-uwp-behind-the-scenes`): AppData on 1903 and later, file
    system operations table, uninstall;
  - `KNOWN_FOLDER_FLAG` (`learn.microsoft.com/windows/win32/api/shlobj_core/ne-shlobj_core-known_folder_flag`):
    `KF_FLAG_NO_PACKAGE_REDIRECTION` 0x10000, `KF_FLAG_RETURN_FILTER_REDIRECTION_TARGET` 0x40000;
  - `GetCurrentPackageFullName` return codes (`APPMODEL_ERROR_NO_PACKAGE` 15700, `ERROR_INSUFFICIENT_BUFFER` 122):
    from the Win32 API as known, not fetched this session.
- **Round 6 (section 8):** `dotnet test DSCollection.slnx` on Linux with `HOME` at an empty sentinel folder (before the
  initializers), and an instrumented run that kept the run folders; `DSCollection.FrameGenHelper.csproj` (what it
  compiles); grep of `tests/` for the paths and APIs in the audit table.
- **Repo:**
  - `docs/research/mod-mount-wiring.md` section 3, `mod-mount-ds3.md` item 7;
  - grep of `LocalApplicationData`, `GetUserDataDir` and `LauncherSettings.DefaultDirectory` over `src/` and `tests/`;
  - `Core/Saves/SaveLocations.cs` (`KnownFolders`), `Core/Wiki/WikiStore.cs`, `Launcher.Model/Launch/SaveWriteStep.cs`
    (`SaveBackups`), `RestorePoints.cs`, `GameBooter.cs`, `DllInjector.cs`, `native/AutoBoot/src/log.h`;
  - `src/DSCollection.Launcher/UI/{LauncherRoot,Codex/CodexData,Shell/SettingsPage}.cs`, `src/dsc/Program.cs`.
