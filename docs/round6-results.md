# Round 6 results

Date: 2026-10-30. Integration of the round-6 work after the 06:08 incident (a test launcher run wrote the master ACHILLES
over Michael's DS3 character "MP" in `DS30000.sl2`; fixed in `291a12e`). Labels: **observed** (seen here in a file, a
build or a test run), **inferred** (follows from the code), **unknown**. Nothing is committed. No game was started, no
input was sent to the PC, and no real save, `C:\Modding\DSCollection` or real/packaged `%LocalAppData%` was written.

## Status

| What | Result |
|---|---|
| `dotnet build DSCollection.slnx` | **0 errors** (observed). Warnings: only the known NU1510 package-pruning ones (and the CA1416/CA2022 ones in Release). |
| Launcher.Model.Tests | **299 passed, 0 failed, 2 skipped** of 301 (observed, Linux). |
| Core.Tests | **488 passed, 2 failed, 3 skipped** of 493 alone, and 489 passed / 1 failed in the whole-solution `dotnet test DSCollection.slnx` run (observed, Linux). The failures are `GameCloserTests` only, see below; not skipped at the time. (Polish audit: since `064071f` they are `[WindowsFact]`, so off Windows all four are skipped, not failed; observed.) |
| `dsc` for Windows | `dotnet publish src/dsc -c Release -r win-x64 --self-contained true -o /tmp/dsc-win`: worked (the runtime pack downloaded; observed). 254 files, 96 MB. On the PC at `C:\Modding\scratch\round6\dsc\` (`dsc.exe` SHA-256 `5f767ab1…614ec`, `dsc.dll` `c16bd0b3…7ea7f`, checked on the PC after unzip). Not run on Windows (unknown). |
| `modmount-dryrun.ps1` | Updated in place (`C:\Modding\scratch\modmount\`) to find and run `C:\Modding\scratch\round6\dsc\dsc.exe` directly; the old version is kept as `C:\Modding\scratch\round6\modmount-dryrun.ps1.before-round6`. Not parsed by PowerShell here (no pwsh; unknown). |

### The two GameCloserTests failures (Linux only; skipped off Windows since `064071f`)

`SaveQuiet_is_false_for_a_save_held_open_for_writing_or_missing` and `A_game_whose_save_never_goes_quiet_is_left_running`
hold the save open with `FileAccess.ReadWrite, FileShare.ReadWrite` and expect `SaveQuiet` to see it as busy.
`SaveQuiet.Unlocked` (`Core/Launch/GameCloser.cs:110`) asks by opening the file with `FileShare.Read`. On Windows that
open fails with a sharing violation because another handle has write access; on Linux .NET does not enforce
`FileShare.Read` against an existing writer, so the open succeeds and the save looks quiet (inferred from the code and
.NET's Unix file-share emulation; observed: `SaveQuiet_is_false...` failed in every run here, before and after this
round's edits and in other agents' untouched copies; `A_game_whose_save...` failed in most runs and passed once in the
whole-solution run, where the 1 s save timeout races the grace period). Not caused by round 6. Check on Windows: `dotnet test --filter GameCloserTests` on the
PC should pass. If the save-quiet check is ever meant to work off Windows, it needs another busy signal (size/time only).

## What changed in round 6 (per piece of work)

- **DS3 save guard** (`SaveWriteStep`, `ReadBackStep`, `OneCharacterService`, `MasterOrigin`, tests `Ds3SaveGuard/`):
  in Collection the DS3 save write and read-back only ever touch the save me3 plays (`BonfireCollection.sl2`, or
  `Ds3Savefile` from `launcher.json`); `DS30000.sl2` (Classic's) is refused before it is opened, on any request, and
  `Create` refuses it too. After the incident state (master linked to `DS30000.sl2`) the refusal names the way out:
  `dsc character create "<BonfireCollection.sl2>" --slot N --replace`. The fixture patch for the four older test files
  is applied (observed: `git apply -R --check` passes).
- **Test isolation** (`AppDataPaths`, both `TestDataIsolation.cs`, the Core/dsc default paths): in a test host
  `AppDataPaths.Root` throws unless `DSC_DATA_DIR` is inside the system temp folder; the module initializers give each
  run its own temp folder (and, off Windows, move HOME and XDG_*). Details: `docs/research/packaged-appdata.md` section 8.
- **Wiring** (`LauncherWiring`, `CoreSlotProvisioner`, `Round6Wiring/`): frame gen moves into `LauncherWiring.Install`
  behind one gate and a per-launch session check; the first DSR/DS2 copy takes its starting point by itself when the
  player's save holds exactly one fresh character. Call site: "Round 6 call site" below.
- **Direct start** (`DirectStart.cs`, `GameBooter`, `GameLauncher`, `DirectStart/` tests): Collection DSR and DS2 start
  from their exe with the Steam app id in the environment (Steam must run; offline guard unchanged); GameBooter boots the
  started pid. `docs/research/direct-start.md`.
- **Bosses and deaths** (`ShowReport`, `DsrSaveReader`, `Ds3SaveReader` warning text, `Ds2BossFlagsTests`,
  `ds2-save-bosses.tsv`): DS2 boss flags read and tested on Michael's save copy (0 kills, 4 slots); docs
  `ds2-bosses.md`, `deaths.md`, `boss-images.md`.

## Integration edits (this pass)

1. **Isolation call sites (from packaged-appdata.md section 8, files owned by others):**
   - `FindSave = _ => null` added where a test built `OneCharacterService` with no `FindSave`/`SaveRoots`:
     `Round5/Round5IntegrationTests.cs:96`, `ModMount/LaunchWiringTests.cs` (start-up recovery test),
     `Round6Wiring/FrameGenWiringTests.cs:72` and `:96`, `Round4/CoreProvisionerTests.cs:48`, and the two in
     `Round6Wiring/WiringVerifyTests.cs:134/137` (found by grep). `OnlineGuardTests.cs:61` already had `FindSave` and a
     fake starter (observed).
   - `ModMount/LaunchWiringTests.A_packaged_process_refuses_a_ds2_mount_whose_junction_target_is_under_appdata` no
     longer builds its target under the real `GetFolderPath(LocalApplicationData)`. It picks a target that is both under
     `AppDataPaths.LocalAppData` (so the packaged refusal applies) and inside the run's temp folder: off Windows
     `XDG_DATA_HOME` (the run folder), on Windows the run folder under `%LocalAppData%\Temp` (inferred; Windows not run).
     If neither holds (a TEMP outside LocalAppData on Windows) the test returns without checking.
   - **The recommended next guard, applied:** `KnownFolders.Documents()` and `KnownFolders.RoamingAppData()`
     (`Core/Saves/SaveLocations.cs`), and so `SaveRoots.Current()`, `FindSaveOnDisk` and `SaveLocator`'s defaults, return
     `<DSC_DATA_DIR>\test-user\Documents` and `...\AppData\Roaming` in a test host (not created). `Root` throws when
     `DSC_DATA_DIR` is unsafe, so this fails closed. `Me3Launch.SaveRoot`'s fallback (`Core/Launch/Me3Launch.cs:63`) now
     uses `KnownFolders.RoamingAppData()` instead of `GetFolderPath(ApplicationData)` (the same Known Folder outside a test
     host, inferred). `KnownFolders.Get` (strings only) is unchanged. So on Windows no test can reach
     `%APPDATA%\DarkSoulsIII` or `Documents\NBGI` through these defaults any more (inferred; observed on Linux:
     `SaveLocationsTests.Current_user_folders_resolve`, rewritten to assert it, and `TestDataIsolation` pass).
   - `src/dsc/Program.cs` `Main`: prints `warning: <AppDataPaths.Warning>` to stderr when packaged (section 5 item 3).
   - Not applied (Godot, cannot be built): `LauncherRoot.cs:671` `AppDataPaths.Combine("mod")`, the `_Ready` warning and
     migration lines, `SettingsPage.cs:145`. They are in the UI message below.
2. **`src/dsc/CharacterCommands.cs` `Service`:** the DS3 Collection save name comes from `<--dir>\launcher.json`
   (`SaveWriteStep.CollectionSaveNameFrom(LauncherSettings.Load(...))`, evaluated once), so `dsc character` honours a
   custom `Ds3Savefile` like the launcher will (ds3save open item). Without a `launcher.json` it is the default
   `BonfireCollection.sl2`, as before (inferred).
3. **`Round4/OneCharacterLoopTests.cs`:** the whole-loop test now expects DS2's first launch to start by itself (the
   auto-confirm takes "test", DS2's only fresh character), with no question, a provisioned slot 5 and a changed DS2 save;
   the starts list stays at 5 (DSR's first ask and the online attempt never start). This was the last failing test.

## What is still unverified

- **Everything on Windows (unknown):** the test-host guard with Windows' temp under `%LocalAppData%\Temp`; the
  `KnownFolders` redirection under a Windows test host; the junction-target test's Windows branch; `GameCloserTests`;
  the published `dsc.exe` starting at all. Suggested: on the PC, read-only for the repo, `dotnet test` from a copy under
  `C:\Modding\scratch\round6\`, and `C:\Modding\scratch\round6\dsc\dsc.exe --help`.
- **The Godot call sites** (this file's call-site section, packaged-appdata.md section 5, direct-start.md section 3)
  are not compiled.
- **Michael's real DS3 sync state (unknown):** if his real `sync-ds3.json` / `character.json` link the master to
  `DS30000.sl2`, every DS3 Cross Mode launch is now refused until he runs
  `dsc character create "<...>\BonfireCollection.sl2" --slot N --replace` (or the UI equivalent). Not read.
- **Decisions still with the lead:** DSR's first launch still asks (HAVAL slot 5 and Achilles slot 2 are both fresh);
  a `launcher.json` whose DS3 `SavePath` names `DS30000.sl2` refuses every DS3 Collection launch; DS3 via Seamless Co-op
  (`.co2`) or a `LaunchProgram` in Collection is refused by the same rule (unknown whether that route is used); a direct
  start from a packaged launcher puts the game inside the package. Nothing in the launcher or dsc makes a missing
  `BonfireCollection.sl2`: since the polish audit the refusals (`Me3Launch.SavefileProblem`, `CollectionSave.Problem`)
  tell the player to copy the account folder's `DS30000.sl2` to it once by hand (Classic's file stays as it is; the copy
  starts with Classic's characters). Whether the launcher should make that copy itself, after a confirm, is open.
- **Known gaps left as they are (inferred):** auto-confirm stores a template during a dry run; exceptions from
  `TryAutoConfirm` other than the caught ones abort the launch (nothing written); `CollectionSaveNameFrom` may add a
  `Games` entry from a worker thread when `launcher.json` has no DS3 key; a DS2 relaunch through Steam ends the
  post-exit wait early when mods are not wired (direct-start.md 7b); the in-game minimap ignores `DSC_DATA_DIR`
  (`dscboot.ini` has no `[minimap] dir=`); `Ds2SaveReader` warnings (bosses open items); `RestorePoints.Restore` can put
  back a link to `DS30000.sl2` (the save write then refuses with the way-out message).

## Messages for the other threads

**Frame-gen thread.** Frame gen is now registered by `LauncherWiring.Install(..., frameGen: _frameGen)` (wrapper
`FrameGenLaunchStep` in `LauncherWiring.cs`): right after the mount, never fails a boot, one `SemaphoreSlim` around every
call to the elevated task (it has one request file), and a per-launch session so a late post-exit or recovery never
restores a newer launch's or another game's values; travel to another game first puts the earlier game's values back.
Start-up recovery is `wiring.FrameGenRecovery` (a launch waits up to 6 s for it). The PC's own lines 245-248 and the
extra `[_frameGen]` post-exit step (594-595 of `f108979`) must go in the same edit as the new `Install`, or frame gen
runs twice. `FrameGen.DefaultDirectory` deliberately still uses `GetFolderPath(LocalApplicationData)` (shared with the
AOT `dsc-framegen.exe`), so it ignores `DSC_DATA_DIR`. Unverified on Windows: the gate against the real task.

**Skip-title thread.** `GameBooter` (direct-start work) now boots the pid the start returns when that process is the game
itself (name check), and searches by name as before when the start returns a launcher (me3, ds2sc); early injection is
opt-in and the call site must set `GameBooter.EarlyInjection` from `LauncherSettings.DirectStartEarlyInjection` (the
dead `DirectStartOptions.EarlyInjection`, which nothing read, is removed: polish audit).
`GameBooter.DefaultWorkDir` is `AppDataPaths.Autoboot`, so with `DSC_DATA_DIR` set `dscboot.log` and `boot-times.tsv`
move there; the minimap still reads `%LocalAppData%\DSCollection\maps`. The three in-game checks are
`docs/research/direct-start.md` section 5. When this was written `BootCommand.cs` had no `dsc boot --start direct`; it has now
(observed in the polish audit: `--start direct` starts DSR or DS2 through `DirectStart`; DS3 is refused as a usage error).
Whether the published `dsc.exe` (`5f767ab1…`) has it is unknown. `--start "<exe path>"` starts the exe without the Steam variables.

**Loading-speed thread.** Collection DSR/DS2 now skip the `steam://` round trip (direct exe start; on by default: `GameLauncher.DirectStartOptions` is
`DirectStartOptions.Default`, `Enabled = true`, observed, so it applies even before any call-site line;
`"DirectStart": false` in `launcher.json` turns it off: `LauncherSettings.DirectStart`, read by `GameLauncher`'s
constructor through `DirectStartSettings()`, observed in the polish audit). Early injection (at most 2 s after the loader settles) is the other lever: compare
`to_dll_ms` / `to_world_ms` in `boot-times.tsv` with it on and off (check 3). No timing was measured here (unknown).

**UI thread (Godot, `LauncherRoot.cs`, not compiled here).** Apply in one edit, against `f108979`:
the "Round 6 call site" section below (the `Install` block with
`new OneCharacterService(new CharacterStore()) { CollectionSaveName = SaveWriteStep.CollectionSaveNameFrom(_settings) }`,
deleting lines 245-248, `RunAfterExitAsync` at 562 and 593-595); the `_Ready` first lines
(`AppDataPaths.Warning` and `PackagedDataMigration.RunAtStartup()`); `SettingsPage.cs:145` appends
`AppDataPaths.Warning`; `LauncherRoot.cs:671` becomes `AppDataPaths.Combine("mod")`; direct start:
`new GameBooter(dll, GameBooter.DefaultWorkDir) { EarlyInjection = _settings.DirectStartEarlyInjection }` (the
`LauncherSettings` lines are in the tree). No `_launcher.DirectStartOptions = ...` line is needed: `new GameLauncher(_settings)`
already takes `launcher.json`'s `DirectStart` (observed in the polish audit), so direct start is on by default and
`"DirectStart": false` turns it off without code. Show the DS3 way-out refusal text as it is: it names the
`dsc character create ... --replace` command. Decide the DSR auto-confirm (`TemplateAutoConfirm.YoungestFreshCharacter`
or keep asking).

## Round 6 call site

Date: 2026-10-30. Godot launcher, `src/DSCollection.Launcher/UI/LauncherRoot.cs`. This was not compiled: the Godot
project cannot be built here. Labels: **observed** (read in a file, or seen in a test run here), **inferred** (follows
from the code), **unknown**.

### Which file this replaces

- **The `new SaveWriteStep(_characters)` line is already gone (observed).** Commit `9a611c3` ("Launches go through the
  one-character flow") replaced it with `LauncherWiring.Install`. In this tree (`15f2d8e`), `LauncherRoot.cs:94-97` calls
  `Install` without mods.
- **The PC repo is further ahead (observed, read only).** `C:\Modding\DSCollection` is at `b28fa53` (re-read during
  verification); its `LauncherRoot.cs` last changed in `f108979` ("Launcher: wire round 5 mod mounting and frame gen at
  the call site"), still has SHA-256 `462f864a…`, and has these lines:

  | Line | What it does |
  |---|---|
  | 93 | `_mods = new ModMountWiring(_settings)` |
  | 96 | `PlayModeStep(..., _mods)` |
  | 101-104 | `DifficultyStep(..., files: FilesFrom(...))` |
  | 108-112 | `Install(..., mods: _mods)` |
  | 247 | registers frame gen itself, last, after `JourneyBaselineStep`: `_launcher.AddStep(_frameGen)` |
  | 248 | starts its own start-up restore: `Task.Run(() => GD.Print(... FrameGenStep.RecoverAtStartup() ...))` |
  | 594-595 | passes `[_frameGen]` as an extra post-exit step, after the read-back |
  | none | nothing calls `PackagedDataMigration.RunAtStartup` |

  The line numbers below are those of `f108979`.

Round 6 moves frame gen into `LauncherWiring.Install`. The PC's three frame-gen lines must therefore go **in the same
edit** as the new `Install` call. Otherwise frame gen would be registered twice: it would ask the elevated task twice
before the start (inferred), and the second post-exit restore would only log "nothing to restore".

### 1. `_Ready`: first lines, before `LauncherSettings.Load()` (line 78)

The migration may create `launcher.json`, so it runs first (packaged-appdata.md, "New wiring" item 1). `RunAtStartup`
never throws, and it refuses in a packaged process.

```csharp
        if (AppDataPaths.Warning is { } packagedWarning) GD.PushWarning(packagedWarning);
        foreach (var r in PackagedDataMigration.RunAtStartup()) foreach (var line in r.Summary()) GD.Print($"Packaged data: {line}");

        _settings = LauncherSettings.Load();
```

Add `using DSCollection.Core.Common;` for `AppDataPaths`.

### 2. The launch wiring (replaces lines 87-118 of `f108979`; in this tree, lines 83-99)

```csharp
        _launcher = new GameLauncher(_settings);
        // Mods mount for a Collection session only (docs/research/mod-mount.md 9): the game folders rest vanilla.
        // LauncherWiring.Install (below) recovers a crash's leftover mounts and registers the mount step.
        _mods = new ModMountWiring(_settings);
        // Classic play: the Classic side's save and game files go in place for the launch, the Collection's come back after.
        _profiles = new ProfileSwitch();
        foreach (var line in _profiles.Recover(GameInfo.All.Select(g => g.Game))) GD.Print($"Play mode: {line}");
        _launcher.AddStep(new PlayModeStep(_profiles, g => ClassicFiles.For(g, _settings, ClassicFiles.CollectionSaveOf(g, _settings)), _mods));
        _launcher.AddStep(new PendingLoadoutStep());
        // Difficulty writes the mod's source files before the mount, never the vanilla game folder.
        _launcher.AddStep(new DifficultyStep(_settings,
            () => _roster?.Home == null ? null : BonfireBrowser.TierOf(g => _roster.Of(g)).Tier,
            g => (_hub?.ModeFor(g) ?? OnlineMode.Offline) != OnlineMode.Offline,
            files: g => DifficultyStep.FilesFrom(new ModSources(_settings.ModSourceRoots(), LauncherSettings.DefaultDirectory), g)));
        // The one-character flow (round 6): the mod mount, frame gen right after it (Collection boots only, never fails a
        // boot, restored after the unmount and when a launch does not start), the offline guard, the online guard, and a
        // save write that never writes the character over a slot it did not come from. The first DSR / DS2 copy takes its
        // starting point by itself when the player's own save holds exactly one fresh character
        // (autoConfirmTemplates: TemplateAutoConfirm.Off asks instead, as before round 6).
        // The save write and the read-back take DS3's Collection save by the name me3 plays (launcher.json Ds3Savefile,
        // default BonfireCollection.sl2); without this they keep the default while me3 plays the configured one.
        _wiring = LauncherWiring.Install(_launcher,
            new OneCharacterService(new CharacterStore()) { CollectionSaveName = SaveWriteStep.CollectionSaveNameFrom(_settings) },
            steam: () => SteamOnlineState.Probe(_settings.SteamRoot),
            offServer: LauncherWiring.OffServerStarterFrom(g => _hub?.ModeFor(g) ?? OnlineMode.Offline,
                (g, ct) => _hub?.PrepareLaunchAsync(g, ct) ?? Task.FromResult<Func<Process>?>(null)),
            mods: _mods,
            frameGen: _frameGen);
        foreach (var line in _wiring.Recovered) GD.Print($"Mods: {line}");
        _ = _wiring.FrameGenRecovery!.ContinueWith(t => GD.Print($"Frame gen: {t.Result}"));
        // DS3 starts through me3 only for an Offline start without a launch program; only then are me3's prerequisites checked.
        _mods.Me3Required = g => g == Game.Ds3 && (_hub?.ModeFor(g) ?? OnlineMode.Offline) == OnlineMode.Offline
            && string.IsNullOrWhiteSpace(_settings.For(g).LaunchProgram);
        _characters = _wiring.OneCharacter.Store;
        _readBack = _wiring.ReadBack;
```

`OneCharacterService.CollectionSaveName` came with the DS3 save guard work, which is committed (`7724fac`; observed in the
polish audit), so keep the initializer. Without it, a `Ds3Savefile` set in `launcher.json`
makes me3 play that file while the save write and the read-back keep `BonfireCollection.sl2` (inferred; the mismatch is
shown in `WiringVerifyTests.The_call_site_must_pass_the_settings_ds3_savefile_...`, observed).

The fields stay as in `f108979`: `ModMountWiring _mods`, `(LaunchRequest, DateTime)? _lastRequest` and
`readonly FrameGenStep _frameGen = new();` (line 50). In this tree they must be added. `FrameGenRecovery` never faults:
`Install` turns an exception into its line.

### 3. Delete the PC's own frame-gen lines 245-248

Delete these lines:

```csharp
        // NVIDIA Smooth Motion for the games set on in Settings (Collection boots only); restored after the exit, and at
        // start-up for a session that never got there.
        _launcher.AddStep(_frameGen);
        _ = Task.Run(() => GD.Print($"Frame gen: {FrameGenStep.RecoverAtStartup()}"));
```

### 4. After the game exits (lines 593-595): no extra frame-gen step

`_wiring.PostExitSteps` is now the unmount, the frame-gen restore, then the read-back.

```csharp
            // Collection: the unmount, the frame-gen restore, the read-back; the mount and frame gen are recovered in every case.
            _ = _wiring.RunAfterExitAsync(request, outcome, launchedUtc,
                request.Mode == PlayMode.Classic ? [new SwitchBackStep(_profiles)] : null).ContinueWith(t =>
```

### 5. When the launch throws (line 562): through the wiring

Use the wiring here too, so that frame gen is put back along with the mount:

```csharp
                _ = _wiring.RunAfterExitAsync(failed.Request, new LaunchOutcome(true, [], null), failed.LaunchedUtc);
```

This is inferred to be equal to the old `_mods.RunAfterExitAsync(..., [], ...)` line, plus two things for a Collection
request. The game's values for Smooth Motion are restored. The read-back also runs, if the game is seen and exits. That is
right, because `LaunchAsync` only throws here after every step ran, including the save write.

### 6. The "starting point" question (lines 584-586): keep it

Keep the `ProvisionQuestion` fallback lines as they are. The question now comes only when there are several fresh
characters, none, a damaged stored template, or a save the launcher did not find as the player's own. In that case it is
the only text the player sees: there is still no Yes button. Since the polish audit a Yes/No question's text says why
the launcher did not answer it itself and how to answer it (`dsc character template --game <g> --save "<save>" --accept`,
or, with several fresh characters, deleting all but one in the game's load menu), so `_launchFailure = question.Text`
needs no change.

### Michael's DSR save still asks (observed)

`DRAKS0005.sl2` in `data/saves` holds **two** usable fresh characters: HAVAL (slot 5, 11 s) and Achilles (slot 2).
`DS2SOFS0000.sl2` holds one: "test" (slot 3). This is observed in `TemplateAutoConfirmTests`.

The decided rule is "exactly one, else the question". With the call site above:

- **DS2:** the first launch starts.
- **DSR:** the first launch still stops with the question. Before the polish audit its text named HAVAL only, and the
  two-slot reason was only in `rep.Problems[1]` (observed). Now the text names both fresh slots, says the launcher does
  not choose between them, and says how to answer: `dsc character template --game dsr --save "<DRAKS0005.sl2>" --accept`
  (`--slot N` for another), or delete all but one fresh DSR character in the load menu (observed in
  `TemplateAutoConfirmTests.The_first_dsr_question_names_both_fresh_characters_and_says_how_to_answer_it`).

There are two ways to let DSR start without asking. This is a decision for the lead:

- **Pass `autoConfirmTemplates: TemplateAutoConfirm.YoungestFreshCharacter`.** This takes HAVAL, the youngest. It is the
  same slot the question names and the same one Core's capture-from-save takes. The test
  `With_youngest_fresh_character_the_first_dsr_launch_starts_from_haval_...` shows that the first launch starts, the copy
  goes in slot 6, and the other slots are byte-identical (observed).
- **Delete one of the two characters in DSR's load menu.** That is a save Michael would have to manage.

### What the model side does now (observed in the tests unless marked)

- **Order of the steps:** `PlayModeStep`, `PendingLoadoutStep`, `DifficultyStep`, then from `Install`: mount, frame gen,
  `OfflineGuardStep`, `OnlineGuardStep`, `SaveWriteStep`, then `JourneyBaselineStep`.
  - The post-exit steps are unmount, frame gen, read-back. A Classic launch has none.
  - `FrameGenWiringTests.With_mods_frame_gen_comes_right_after_the_mount_...` checks this.
- **Frame gen never fails a boot.** These all leave a Done line and the game starts:
  - the elevated task throws;
  - the task refuses;
  - `framegen.json` cannot be read;
  - the start-up restore throws.
- **Frame gen never talks to the task at the same time as the start-up restore.** A launch waits up to 6 s for the
  restore to finish, then boots without frame gen.
- **Frame gen's values are put back** in each of these cases:
  - a later step refuses (`ILaunchAbortStep`);
  - the game is never seen (the restore runs at the end of `RunAfterExitAsync`);
  - after the exit (the post-exit step);
  - a launch of another game while the first game's values are still on (travel): that launch puts them back first.

  A late post-exit step or recovery never restores a newer launch's values, also when it is another game's (travel:
  the first game closes and the next one applies its values while the first one's post-exit wait is still unmounting).
  Every call to the elevated task from the step goes through one gate, so a restore and an apply never overlap (the
  task has one request file). `WiringVerifyTests` covers these three cases (observed; they failed before the fix).
- **The template auto-confirm** records what it chose in four places:
  - the save-write report notes, for example: `created a DS2 slot for 'MWP': slot 5 from ds2-fresh test 655 s, DS2SOFS0000.sl2 slot 3, 0dd8d51d4c1a (chosen automatically: slot 3 'test', the only fresh DS2 character of DS2SOFS0000.sl2)`;
  - the provisioner checks (`template: starting point chosen automatically: ...`);
  - the sync record's `TemplateId` (the provisioning record);
  - the stored template's `Notes`.

  It also checks the result:
  - every entry of the other slots is byte-identical (decrypted);
  - the shared menu entries change only in the new slot's part, plus DS2's save-wide last-slot field (`USER_DATA000+0x370`
    and `USER_DATA022+0x24`, written by `Ds2SaveWriter.ApplyLastPlayed`);
  - a stored template is used as it is, with nothing added to its id.
- **`dsc character` keeps asking.** It builds its provisioner without `Install`, so `dsc character template` still asks
  and `--accept` still answers (inferred from `CharacterCommands.cs`). Integration (round 6) changed one thing there: the
  service now takes DS3's Collection save name from `<--dir>\launcher.json` (see "Integration edits" below).

## Audit pass (round 6b)

Four audit threads (saves, online, mount, polish) each audited one area, fixed what they could in a private copy and
copied their files back. This pass integrated the four in this tree. Labels: **observed** (seen in a test or a run
here), **inferred** (read from the code, not run), **unknown** (not checked; mostly Windows and Godot). Nothing ran on
Windows, no game was started, the Godot project was not built, and nothing is committed.

### Integration result

- `dotnet build DSCollection.slnx`: 0 errors (observed).
- `dotnet test DSCollection.slnx`, with copies of `data/saves` present, on a tmpfs copy of this tree (the root disk had
  about 1 GB free; TMPDIR on tmpfs): Launcher.Model.Tests 337 passed, 0 failed, 2 skipped of 339; Core.Tests 525 passed,
  0 failed, 7 skipped of 532. Four full runs in a row after the two integration fixes below were all green (observed).
  The skips: `GameCloserTests` x4 (Windows only), the two `DifficultyWriterTests` and `ClassicRealFilesTests` /
  `StagedLayoutTests` that need real game files, and `Ds2BossFlagsTests.ThirdPartySampleIfPresent`.
- `data/saves` SHA-256 before and after: 87828fcd, 48b28c5c, 8a8ad45d, 0eb0694d, unchanged (observed).
- Integration fix 1, `ModMountBaseline.cs`: the first-run backup folder is named by a millisecond stamp. The mount
  thread's new F4 test runs two first runs back to back, and about 1 run in 6 they met the same millisecond and the
  second one refused ("The backup ... already exists", observed). A folder that already exists now gets a `-2`, `-3`
  suffix; the "already exists" check stays for a real collision. 15 runs after the fix: green (observed).
- Integration fix 2, `SaveSyncVerifyTests.cs`: its case that starts a real process named `DarkSoulsIII` (a copy of
  sleep) made DS3 tests running beside it see "Dark Souls III is running" (`Ds3SaveGuardTests`, `FrameGenWiringTests`
  failed about 1 run in 3, observed; the mount thread reported the same). The class now runs in its own
  `RealGameProcessCollection` (DisableParallelization). 8 runs of Launcher.Model.Tests alone and 4 solution runs after
  the fix: green (observed).
- Still flaky, not fixed (observed once in about 14 Launcher.Model runs, before fix 2):
  `WiringAdversarialTests.A_new_launch_during_the_exit_settle_is_not_unmounted_by_the_old_session` ("the old session's
  unmount took the new session's mount"). It is a timing test (2 s exit settle on a loaded 4-core machine). Inferred:
  the second launch took longer than the settle. Not caused by a code change that was found here.
- Also still possible (inferred): `GameBooterDirectTests.The_real_name_check_tells_the_game_from_a_launcher` in
  Core.Tests starts a process named `DarkSoulsII` for up to 60 s. Process names are machine-wide, so a DS2 test in
  Launcher.Model.Tests running at the same moment could see DS2 as running. xUnit collections cannot order two test
  assemblies; it did not fail in the runs here.

### Saves (save write, read-back, records, backups)

Fixed (each failed before the fix in the thread's copy and passes now, observed unless marked):
- **F2 (high) save write / read-back on Classic's save in place.** `SaveWriteStep` and `ReadBackStep` have a
  `ClassicInPlace` check; its default reads the same `profiles` root the UI uses. With Classic in place the write
  refuses before it opens the save, the read-back refuses and stays pending, and a state that cannot be read counts as in
  place. A catch-up of another game whose Classic files are in place refuses the launch.
- **F3 (high) a missed read-back plus a catch-up that meets a locked save.** The catch-up retries 3 x 500 ms; then the
  launch is refused with nothing written ("... is not read back yet ... try again in a moment"). Permanent problems stay
  warnings.
- **F4 (medium) a damaged sync record turned off the souls guard and the launcher-copy mark.** A record that exists but
  cannot be read is replaced by the newest kept copy in a backup's `.state` folder, used only where it still describes the
  link. A stale link that no kept copy describes is refused unless `DiscardUnsyncedChanges` is set.
- **F5 (medium) a crash between the save replace and `character.json`.** New journal `sync-<game>.writing.json`,
  written and flushed before the move, deleted after the records are saved, and resolved at the start of each run
  (undo, finish from the journal, or refuse when the save changed since).
- **F6 (medium) writes not flushed before their rename.** `SaveSyncIo.WriteAllBytesDurable` / `WriteAllTextDurable` /
  `FlushFile` (Flush to disk) for the save temp, backups, `character.json`, records and the journal. Inferred: a power cut
  leaves the old or the new file; cannot be tested here.
- **F7 (low) backup rotation deleted the pre-launcher save.** `SaveBackups.Create` and `CharacterStore.Prune` keep the
  oldest backup for good, beside the newest ones.

Refuted: none. **F1 (critical, Classic starts with the launcher's copy and nothing stopped it going online)** was
reproduced (observed) and is fixed by the online thread's F2 (below); the saves thread removed its own guard so there is
one Classic refusal, and added `A_classic_start_sees_the_launchers_copy_carried_into_classics_save` (passes).

Open:
- F1 root cause (inferred): `ClassicFiles.cs` still seeds Classic's DSR/DS2 save with `ClassicSeed.CopyOfLive`, so
  Classic starts with the modded copy and stays offline-only until Michael deletes that slot in the load menu.
  Suggestion: seed from the oldest backup in `backups\<game>\`, which F7 now keeps. **Decision for the lead.**
- Inferred: `OfflineGuardStep.ClassicWritten` compares the slot name with the record's name by Ordinal equality; a name
  the writer cut short would not match (`SaveWriteStep.SameCharacter` allows the prefix case). Not tested.
- Inferred: a record that is readable but out of date (ReadBackStep's record save failed) still skips the souls guard;
  usually the next catch-up repairs it.
- Unknown: the UI race between the post-exit read-back and `PlayModeStep` (Godot not built); the read-back's new Classic
  refusal closes the effect.

### Online (offline guard, `dsc boot`, outcome)

Fixed:
- **F1 (high) `dsc boot --classic` / `--no-mods` started DSR/DS2 online with no check.** New `BootOnlineCheck` runs for
  every boot without `--offline`, before the mount and again right before the boot. A probe that throws counts as online.
  Tests `BootOnlineCheckTests` (8, observed pass); `BootCommand.Run` itself is Windows-only and was not run (unknown).
- **F2 (high) a Classic launch skipped both guards.** `OfflineGuardStep.RunsIn` is true in both modes; in Classic the
  guard asks `ClassicWritten`: the record's save is the game's own file, the launcher wrote it, and the file in place still
  holds that slot under that name. Unreadable counts as written (fails closed). DS3 Classic (record on
  `BonfireCollection.sl2`) and a slot deleted in the load menu start online as usual. Observed on a copy of the real
  `DRAKS0005.sl2`.
- **F4 (medium) a stale ProvisionQuestion or the undo lines replaced the guard's refusal.** `LaunchOutcome` gains
  `Refusal`, `RefusedBy` and `Warning`. Godot call sites below.
- **F5 (low) a failed me3 or booted start counted as arrived.** The launcher looks for the game's process for up to 30 s
  (Windows by default); if it is not there, `Warning` says so (for me3 it names `last-launch.log`).
- **F6 (low) the steam:// fallback was silent.** `Warning` now says the exe is missing and Steam started the game.
- **F8 (low) `dsc boot ds3` through me3 skipped the Steam-offline check.** Same `BootOnlineCheck`, no me3 exemption.

Refuted: none.

Open (both outside the thread's file area, not fixed):
- **F3 (medium)** `Ds3osLauncher.cs:139-143`: a private-server start does not wait for the `Injector.dll` remote thread
  or check its exit code (observed in the code); that a failed load leaves DS3 online is inferred. Proposed: wait on the
  thread, check `GetExitCodeThread`, kill the game on 0 or timeout. Seamless Co-op has the same gap.
- **F7 (low)** `Ds3osLauncher.cs:97` writes `steam_appid.txt` into the game folder and never removes it (observed in
  the code). Proposed: set the Steam app-id variables in the process environment instead (as DirectStart does) and add
  `steam_appid.txt` to the Classic clean-folder check.
- Inferred: a refused Classic launch leaves Classic's save switched in until the next Collection launch or
  `ProfileSwitch.Recover` puts it back (same as other Classic refusals after the switch).

### Mount (mod mount, baseline, Classic files)

Fixed:
- **F1 (high) a Collection mount outlived the launcher** when recovery was Deferred. `ModMountWiring.WatchDeferred`
  keeps one watcher per game that recovers once the game has exited (back-off while a file stays locked, stops when a
  new session starts). New API: `DeferredRecovered`, `HasPendingWork`, `WhenIdleAsync()`. Observed: the before-fix
  variant failed ("still mounted 10 s after the game exited"). Closing the launcher while the game runs still needs the
  Godot close handler below.
- **F3 (high) a DS3 Classic session reverted `DS30000.sl2`.** `ClassicFiles.For(Ds3)` never lists the game's own save;
  the Collection save of DS3 is always the me3 savefile (`BonfireCollection.sl2` by default). `ClassicModeTests`
  updated.
- **F4 (medium) the baseline put the old `.before-spells` over a Steam-updated GameParam.** After a recorded first run,
  an unknown live file is refused with nothing changed; the message says to verify in Steam, then move the old
  `.before-*` files aside.
- **F5 (low)** the copy fallback now rewrites the journal once, not once per entry (at most 6 writes for a cross-volume
  DSR mount).
- **F6 (low)** a crash in the first mirror-journal write no longer leaves `_dsc-mount/journal.json.tmp` in the game
  folder.
- **F7 (low)** journal writes retry on a sharing violation and reads share ReadWrite|Delete. Observed on Linux with a
  simulated sharing violation; Windows sharing itself is inferred.

Refuted: **F2 (high) Classic DSR/DS2 runs no offline guard**: held at eec5c8e, fixed by the online thread's F2 (observed).

Open:
- F1 case (a): the Godot close handler (below). A launcher killed (not closed) while the game runs, and never started
  again, stays mounted; fixing that needs a process that outlives the launcher (inferred, not done).
- F3 residual (inferred): a `profiles\ds3\state.json` written before this fix with Classic in place switches
  `DS30000.sl2` back once.
- F4 is fail-closed by design: after a first run, an unknown GameParam blocks Classic and Collection DSR launches until a
  verify or a move. **Decision for the lead** whether that is the wanted behaviour.
- Housekeeping (observed): the thread deleted `/tmp/dsc-modmount-tests` (shared fixture root) to free disk; another
  agent's run at that moment may have failed.

### Polish (messages, `dsc` CLI, docs)

Fixed (each new or changed test failed on the baseline sources, observed):
1. **(high)** the DSR first-launch question now names the fresh characters and says how to answer it
   (`dsc character template --game dsr --save "<save>" --accept`, `--slot N`); no doubled `world.;`.
2. **(medium)** the DS3 mount line without me3 no longer also says "DS3 boots through me3".
3. **(medium)** `dsc character create` on `DS30000.sl2` refuses (exit 5) instead of listing slots it would refuse.
4. **(medium)** "Put the Collection's save there first" now says exactly which copy to make
   (`DS30000.sl2` to `BonfireCollection.sl2`, by hand). Message only.
5. **(medium)** stale claims in this file corrected (GameCloserTests Windows-only, `--start direct` DSR/DS2 only,
   DirectStart settings already applied by GameLauncher, `CollectionSaveName` committed in 7724fac).
6. **(low)** `dsc mods status` exits 5 for a mounted, not-clean or missing folder.
7. **(low)** `dsc boot` / `dsc difficulty` argument errors are one line plus the usage, exit 1; `ds3 --start direct` is
   refused before anything happens.
8. **(low)** `dsc boot` usage lists and explains every option; `DSC_DATA_DIR` is named.
9. **(low)** GameBooter names the pid that really exited after a second relaunch.
10. **(low)** dead `DirectStartOptions.EarlyInjection` removed.
11. **(low)** misplaced doc comments moved (comments only).

Refuted: none.

Open:
- **Decision for the lead:** should the launcher make `BonfireCollection.sl2` itself (after a confirm) instead of
  telling the player to copy it.
- Behaviour change (observed): `dsc mods status all` exits 5 on a PC without one of the games; no script in the repo
  reads that exit code.
- Unknown: the CLI texts and exit codes were run on Linux only.

### Godot call sites (not edited, not compiled)

- `LauncherRoot.cs:583`: `_launchFailure = outcome.Started ? outcome.Warning : outcome.Refusal ?? string.Join("\n", outcome.Log.TakeLast(3));`
- `LauncherRoot.cs:585`: `if (!outcome.Started && outcome.RefusedBy == _wiring.SaveWrite.Name && _wiring.SaveWrite.LastReport?.ProvisionQuestion is { } question)`
- `LauncherRoot.cs:586` `_launchFailure = question.Text;` stays as it is (the text now explains itself).
- `LauncherRoot.cs:581`: also `GD.Print($"Launch: warning: {outcome.Warning}")`.
- `LaunchCurtain.cs:303`: when `outcome.Started` and `outcome.Warning` is set, show the warning instead of "You have
  arrived". `LaunchCurtain.cs:309`: `Halt(outcome.Refusal ?? string.Join("\n", outcome.Log.TakeLast(4)))`.
- After `LauncherRoot.cs:93`: `_mods.DeferredRecovered += line => GD.Print($"Mods: {line}");` and
  `GetTree().AutoAcceptQuit = false;`. At the start of `_Notification` (`LauncherRoot.cs:663`), on
  `NotificationWMCloseRequest`: if `_mods.HasPendingWork`, hide the window, `await _mods.WhenIdleAsync()`, then quit;
  otherwise quit (docs/research/mod-mount.md 11.1).
- The earlier instruction to add `_launcher.DirectStartOptions = _settings.DirectStartSettings();` is withdrawn
  (redundant). `new GameBooter(dll, GameBooter.DefaultWorkDir) { EarlyInjection = _settings.DirectStartEarlyInjection }`
  is still the one line that turns early injection on.
- No call-site change is needed for the save fixes: the new `ClassicInPlace` defaults use the same profiles root as
  `LauncherRoot.cs:94`.

## Two launcher instances (after 6b)

A launcher closed while its game runs now stays alive, hidden, until the unmount is done (UI 310a156), so a second
launcher can start meanwhile. Two session-wide named mutexes keep the two (or a launcher and `dsc`) apart:

- `ModMount`: `Local\DSCollection.ModMount.<hash of the game folder>` around every mount, unmount and recovery of that
  folder. While another process holds it (up to `OtherProcessWait`, 60 s), a mount refuses with nothing changed and an
  unmount or recovery is deferred (the deferred recovery retries). Tests: `ModMount/MountLockTests.cs`.
- `CharacterStore.Exclusive()`: the in-process `Gate` plus `Local\DSCollection.Character.<hash of the launcher folder>`
  around the save write, the read-back, character creation and a restore. Another process holding it longer than 2 min
  aborts the step with nothing written. Tests: `SaveSync/CharacterLockTests.cs`.

Observed on Linux only; Windows named mutexes are session-wide under `Local\`, which covers a packaged `dsc` and the
launcher of the same user (inferred). No UI line is needed.
