# Direct start: Collection DSR and DS2 from their exe, not through Steam

Date: 2026-10-30. Code: this working tree (not committed). Labels: **observed** (seen in a file, a disassembly, a test or
a run here, or read on `player-pc`), **observed by others** (a published source says it or relies on it), **inferred**
(follows from code or documentation, not seen happen), **unknown**. No game was started, no input was sent to the PC.
On the PC this work only read files under `C:\Modding` and one boot-times file. It wrote nothing there.

## The ask and the decision

Michael (2026-10-30): "we don't need to launch the games through Steam, you could just run the games exe files in offline
mode ... our online is custom".

**The decision.** A Collection (Cross Mode) launch of **DSR** or **DS2** now starts the game's own exe. If nothing else
claims the start, these run first and win:

1. `StarterOverride`: Seamless Co-op or the private server, through the offline guard.
2. A configured `LaunchProgram`.

The direct start is:

- **exe:** `LauncherSettings.ExePathOf(game)`, which is `DarkSoulsRemastered.exe` or `Game\DarkSoulsII.exe`;
- **working directory:** the exe's own folder;
- **environment:** `SteamAppId`, `SteamGameId` and `SteamOverlayGameId` set to the app id (570940 or 335300);
- **no shell** (`UseShellExecute = false`), never suspended, **nothing written into the game folder** (no
  `steam_appid.txt`).

Other cases:

- **Steam not running:** the start is refused and the launch aborts. Any mount is undone.
- **Exe missing:** the launch goes through Steam, with a note in the launch log.
- **DS3:** stays on me3. me3 already starts `DarkSoulsIII.exe` itself, with the same three variables.
- **Classic:** stays on `steam://rungameid`.

**What a direct start does not do: it does not make a run offline.** The games still call `SteamAPI_Init`, and with Steam
online, FromSoftware's servers can be reached (inferred). The offline guard therefore treats a direct start like a Steam
start: a launcher-written or modded character needs Steam in offline mode. "Our online is custom" is the
`StarterOverride` route (Seamless Co-op, the private server), and that route still comes first.

## Summary

| What | Result |
|---|---|
| Does DSR start directly with Steam running and `SteamAppId` in the environment? | **Inferred yes, needs an in-game check (check 1).** DSR has no SteamStub section and does not import `SteamAPI_RestartAppIfNecessary` (observed on the workspace copy, E5). It does need `SteamAPI_Init`, which takes its app id from the environment (E3). |
| Does DS2 start directly? | **Observed by others with `steam_appid.txt`** (the ds3os loader, E6). With the environment variable instead of the file: **inferred** (E3, E4), check 2. DS2 is SteamStub-wrapped and calls `SteamAPI_RestartAppIfNecessary` (observed, E4). |
| Does either relaunch through Steam? | DSR: no API for it (inferred, E5). DS2: only if `RestartAppIfNecessary` does not see the variable. Then Steam starts it again with a new pid, which GameBooter still accepts (observed in tests, E3). |
| Steam not running | `SteamAPI_Init` fails (Steamworks docs, E1). What each game then shows is **unknown**. The launcher never gets that far: it refuses first (observed in tests). |
| Steam in offline mode | `SteamAPI_Init` is **inferred** to work (E8). Checks 1 and 2 run in offline mode. |
| Build | `dotnet build DSCollection.slnx` (`--no-incremental` once, with the source changes): 0 errors. There are no new warnings: outside `vendor/` only the 4 known ones remain (observed). |
| Tests | **28 new**, all pass: Core 20, Launcher.Model 8 (observed). The full run has 26 failures, and the same 26 fail with my three source files reverted (observed, section 6). They come from other in-progress work, not from this change. |
| Game folders, saves, `C:\Modding\DSCollection`, real `%LocalAppData%` | Not written. |

## 1. Evidence ledger

| # | Claim | Label | Evidence |
|---|---|---|---|
| E1 | `SteamAPI_Init` needs a running Steam client. Launched directly, without Steam's context, the app id must come from somewhere else. | observed by others | Steamworks `steam_api` and SDK pages: "A running Steam client is required to provide implementations of the various Steamworks interfaces"; launched directly, "you need a `steam_appid.txt` file next to the executable" ([steam_api](https://partner.steamgames.com/doc/api/steam_api), [SDK](https://partner.steamgames.com/doc/sdk/api)) |
| E2 | `SteamAPI_RestartAppIfNecessary` relaunches through `steam://run/<AppID>` when the game was not started by Steam. A `steam_appid.txt` makes it return false. | observed by others | Same pages: "checks if your executable was launched through Steam and relaunches it through Steam if it wasn't"; "if a `steam_appid.txt` file is present then this will return **false** regardless"; "If you use the Steam DRM wrapper on your primary executable file, this check is unnecessary" |
| E3 | `steam_api64.dll`'s `RestartAppIfNecessary` reads the **`SteamAppId` environment variable first** and returns false (no relaunch) when it holds a non-zero id. Only then does it try `steam_appid.txt` in the working directory, and only then does it build `steam://run/%u`. | **observed** for one build; **inferred** for the games' own copies | Disassembly of `C:\Modding\DSCollectionHost\ds3os-ds2\steam_api64.dll` (265,504 bytes, SHA-256 `ca1fa9a7609ab10b…`, read only). The export is at `+0x7000`. In order, it does: `GetEnvironmentVariableA("SteamAppId", buf, 0x20)`; length 1-31 and the parse is non-zero, so return; `fopen("steam_appid.txt","rb")`, same check; then `steam://run/%u`. Its strings also have `SteamGameId`, `SteamOverlayGameId` and `Software\Valve\Steam\ActiveProcess`. The games' own `steam_api64.dll` (in the Steam folders, which are not connected here) is older, and that it behaves the same is not checked |
| E4 | `DarkSoulsII.exe` (SotFS 1.0.3.0) is wrapped in SteamStub and imports `SteamAPI_Init` and `SteamAPI_RestartAppIfNecessary`. | **observed** (copy) | `C:\Modding\EchoesOfLordran\workspace\bin\ds2s\DarkSoulsII.exe`: 28,200,992 bytes, SHA-256 `0045931b89145045…`. The size is the one ds3os lists as "Dark Souls II - 1.0.3.0 (Steam)", so it is the current Steam build (inferred). Sections: `… .idata .text .bind`; a `.bind` section is SteamStub's. The Steamless copy next to it (`DarkSoulsII.unpacked.exe`, `b0ad433a…`) has no `.bind`. The import table lists `SteamAPI_RestartAppIfNecessary`. dearxan: "SteamStub is used in DS2, DS3 and SDT" ([steamstub.rs](https://docs.rs/crate/dearxan/latest/source/src/disabler/steamstub.rs)) |
| E5 | `DarkSoulsRemastered.exe` has **no SteamStub** and **does not import `SteamAPI_RestartAppIfNecessary`**. It imports `SteamAPI_Init`, `_Shutdown`, `_RunCallbacks`, `_GetHSteamUser`/`Pipe` and the callback registration. | **observed** (copy); that this copy equals the installed exe is **inferred** | `C:\Modding\EchoesOfLordran\workspace\bin\dsr\DarkSoulsRemastered.exe`: 50,286,344 bytes, SHA-256 `a45aaa36dd2f6cc1…`, dated May 20. No `.bind` section. The string `RestartApp` does not occur in the file. The second `.text` section is Arxan's (inferred). So DSR cannot ask Steam to relaunch it through that API, and its only Steam need is `SteamAPI_Init` with a known app id |
| E6 | **DS2 SotFS 1.0.3.0 starts directly** with `CreateProcess` (not suspended, working directory = exe folder) when a `steam_appid.txt` names 335300. The comment says the file is there "to prevent steam starting on game launch". | observed (source); **observed by others** (it works) | ds3os loader source on the PC, read only: `ds3os-src\Source\Loader\Forms\MainForm.cs:633-650` (writes the file, then `CreateProcess(..., ZERO_FLAG, ..., ExeDirectory, ...)`, then injects at once) and `Config\BuildConfig.cs:39,103-116`. This is the public ds3os route for DS2. The repo's own `Core/Online/Ds3osLauncher.cs:97` does the same, and **writes `steam_appid.txt` into DS2's `Game\`**. That breaks this round's "never write into the game folder" rule; it belongs to the multiplayer owner (section 7) |
| E7 | me3 starts DS3 directly with the three variables set and the game is not relaunched. | observed (source); observed on the PC (mod-mount-ds3.md 2.4) | me3 `crates/cli/src/commands/launch.rs:508-510` sets `SteamAppId`, `SteamGameId` and `SteamOverlayGameId`. `crates/launcher/src/steam.rs` calls the game's `SteamAPI_Init` ("Steam is required to run this game"). `crates/launcher/src/game.rs` uses `CREATE_SUSPENDED` with the Game folder as the working directory. In casts3 the pid me3 attached is the pid GameBooter injected. **Caveat:** me3's host runs dearxan, which clears SteamStub's ownership and debugger checks before the entry point (steamstub.rs). So DS3-through-me3 does not prove that an untouched SteamStub accepts a direct start (inferred). E6 is the better DS2 evidence |
| E8 | With Steam in **offline mode**, `SteamAPI_Init` succeeds and the games run offline. | **inferred** | Usual Steamworks behaviour; the same assumption as mod-mount-ds3.md 2.4. Not checked on the PC. Checks 1 and 2 settle it |
| E9 | With **Steam not running**, `SteamAPI_Init` fails. What DSR shows then, and whether DS2's SteamStub starts Steam and relaunches, is **unknown**. | observed by others (Init); unknown (game) | E1. The launcher refuses before the start (`DirectStart.Problem`), so neither case is reached |
| E10 | A direct start may miss the **Steam overlay** and **Steam Input** (a controller configured in Steam), because Steam sets those up for processes it starts itself. | **unknown** (risk) | Not checked. The variables (including `SteamOverlayGameId`, as me3 sets it) tell Steam which game it is. Checks 1 and 2 look at the pad and Shift+Tab. If a pad only works through Steam Input, turn the direct start off (section 4) |
| E11 | Through Steam, the boot DLL lands **28 to 113 ms after the OS start time** of the game's process (12 of 14 rows). | **observed** | `C:\Users\player\AppData\Local\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local\DSCollection\autoboot\boot-times.tsv` (read only), 14 rows of 2026-10-30, `to_dll_ms - to_process_ms`: DS3 32-105 except 2 rows at about 2300 (why is **unknown**; inferred: the wait on me3); DS2 28 and 113; DSR 47 and 65. Hence the default `DirectInjectDelay` of 100 ms (section 2) |
| E12 | Injecting right after a non-suspended `CreateProcess` works on DS2. | observed by others | ds3os injects `Injector.dll` straight after `CreateProcess` (E6). The early-injection gate here is more conservative |
| E13 | Michael's own DS2 scripts start the game through `steam://rungameid/335300` or `ds2sc_launcher.exe`. A plain direct start has **not been tried** on this PC. | observed | `C:\Modding\EchoesOfLordran\repo\src\run-ds2.ps1:68-69` |
| E14 | A direct start passes the variables and the working directory, sees the mounted loader, and leaves the game folder byte-identical. | **observed** (Linux) | `DirectStartTests.A_real_start_passes_the_environment_and_folder_and_writes_nothing_into_the_game_folder` and `DirectStartLaunchTests.A_direct_ds2_start_sees_the_mount_and_the_app_id_and_the_folder_rests_vanilla`. A POSIX script stands in for the exe |

## 2. What was built

### `Core/Launch/DirectStart.cs` (new)

| Member | What |
|---|---|
| `DirectStartOptions { Enabled = true }`, `.Default`, `.Off` | The switch. (Its `EarlyInjection` property, which nothing read, was removed in the polish audit: early injection is `GameBooter.EarlyInjection` alone.) |
| `new DirectStart(game, exePath, isSteamRunning = null)` | DSR or DS2 only. DS3 is refused because me3 starts it |
| `StartInfo()` | `ProcessStartInfo(fullExe) { UseShellExecute = false, WorkingDirectory = exe folder }`, plus the `SteamAppId`, `SteamGameId` and `SteamOverlayGameId` variables. No arguments |
| `Problem()` | Null, or one of these: DS3; the exe is missing; **"Steam is not running. … start Steam (in offline mode) first."**; a `steam_appid.txt` next to the exe that names **another** app (Steamworks: the file "overrides the value that Steam provides"). A probe that throws counts as not running. It only reads the game folder |
| `Note()` | A line when a `steam_appid.txt` with the **same** id is already there (ds3os leaves one). The start does not need it and leaves it alone |
| `Start()` | Throws `InvalidOperationException(Problem())` when there is a problem; otherwise `Process.Start(StartInfo())`. Never suspended (.NET's `Process.Start` cannot suspend) |
| `SteamClientRunning()` | A `steam` process exists. This is the check `Me3Launch` uses |
| `WaitUntilInjectableAsync(process, cap)` | The early-injection gate. It opens when kernel32 and user32 are in the module list ("loader") or `WaitForInputIdle(0)` returns true ("input idle"). Otherwise it opens at "cap", or at "exited". A module list that fails early (partial copy) counts as not yet |

### `Core/Launch/GameBooter.cs`

- **`Begin(game, settings)` → `BootStart`.** Stages the DLL and its ini, then takes `Requested` and the **dscboot.log
  offset**. Everything it does happens **before** the start.
- **`BootAsync(BootStart, Process started, DateTime createdAt, ct)`.** The overload for a process the caller already
  started. The timeline's `ProcessSeen` is `createdAt`, the moment the start returned, and `ProcessStarted` is the OS
  start time. `boot-times.tsv` keeps reading `ProcessStarted ?? ProcessSeen`, so its `to_process_ms` is comparable with
  Steam rows. The caller keeps ownership of `started`.
- **`BootAsync(DirectStart, settings, ct)`.** Shorthand for `Begin`, then `Start`, then boot.
- **`BootAsync(game, Func<Process?> start, …)` (existing).** Now runs `Begin` first. If `start()` returns **the game's
  own process** (its name is `DarkSoulsRemastered` or `DarkSoulsII`), that pid is booted. Otherwise the result (me3.exe,
  a co-op launcher) is disposed and the game is found by name, as before. **The Godot call site needs no change for
  this.**
- **Relaunch.** If the started pid exits before the DLL reports, the next attempt finds a new pid by name and boots it,
  ignoring the old one. The log says `pid N exited before the boot DLL reported; booting the new pid M (Steam may have
  restarted the game)`.
- **When the DLL goes into a directly started process.** With `EarlyInjection = false` (the default), it goes in
  `DirectInjectDelay` (100 ms) after the start. That is one name-poll interval, so it is never earlier than through Steam
  (E11). With `EarlyInjection = true`, the booter waits for the gate, capped at `EarlyInjectionCap` (2 s), then injects.
  It never injects while the process is suspended at creation: a direct start never is.
- **`DefaultWorkDir` is `AppDataPaths.Autoboot`.** This is the open line of packaged-appdata.md 5: DSC_DATA_DIR,
  never the package's copy, never the real folder from a test host.
- **Test seams** (internal): `FindProcess`, `Inject`, `Gate`, `IsGameProcess`, `HasExited`. Their defaults are the real
  calls. `DirectStart.cs` carries `[assembly: InternalsVisibleTo("DSCollection.Core.Tests")]`.

### `Launcher.Model/Launch/GameLauncher.cs`

- `GameLauncher.DirectStartOptions` (default `DirectStartOptions.Default`, which is on) and `GameLauncher.IsSteamRunning`
  (a test seam).
- `DefaultStarter`: DS3 stays on me3. Otherwise it returns `new SettingsStarter(settings, DirectStartOptions,
  IsSteamRunning)`. `StarterForAsync` still asks `StarterOverride` first.
- `SettingsStarter` gains `Route(game)`, which is `Program`, `Direct` or `Steam`:

  | Situation | Route |
  |---|---|
  | `LaunchProgram` set | `Program` |
  | else enabled, DSR or DS2, and the exe exists | `Direct` |
  | else | `Steam` |

  - With the direct start wanted but the exe missing, `Describe` says `steam://rungameid/570940 (not started directly:
    <exe> does not exist, so through Steam)`. That shows in the log's `Starting …:` line.
  - `Start` on the `Direct` route calls `DirectStart.Start()`. When Steam is not running it throws, `GameLauncher` logs
    `Could not start: Steam is not running. …` and undoes the steps (the mount). **It never falls back to an online
    Steam start.**
  - The one-argument `new SettingsStarter(settings)` never starts an exe directly, which keeps the old callers and tests
    as they were.
- The Classic start (`SteamStarter`) is unchanged.

## 3. Call sites (not edited: the files belong to others; the Godot project cannot be built here)

**`src/DSCollection.Launcher.Model/LauncherSettings.cs`.** Add next to `Me3Options()`:

```csharp
    /// <summary>Collection DSR / DS2 start from their exe (app id in the environment; Steam must run) instead of steam://.
    /// Default on; off = through Steam as before. docs/research/direct-start.md.</summary>
    public bool DirectStart { get; set; } = true;

    /// <summary>The boot DLL goes into a directly started game as soon as its loader is done (at most 2 s). Off by default.</summary>
    public bool DirectStartEarlyInjection { get; set; }

    /// <summary>The direct start's options from these settings (early injection is the booter's).</summary>
    public Core.Launch.DirectStartOptions DirectStartSettings() => new() { Enabled = DirectStart };
```

These lines are in the tree now (observed), and `GameLauncher`'s constructor already does
`DirectStartOptions = settings.DirectStartSettings()`, so the first `LauncherRoot.cs` line below is redundant (inferred:
it sets the same value again). `DirectStartEarlyInjection` is read only by the `GameBooter` line.

**`src/DSCollection.Launcher/UI/LauncherRoot.cs`.** Two lines, using the local line numbers (PC `f108979`: 87 and 258).

- After `_launcher = new GameLauncher(_settings);` (line 83):

  ```csharp
          _launcher.DirectStartOptions = _settings.DirectStartSettings();
  ```

- Line 240, replace `var booter = new GameBooter(dll, GameBooter.DefaultWorkDir);` with:

  ```csharp
              var booter = new GameBooter(dll, GameBooter.DefaultWorkDir) { EarlyInjection = _settings.DirectStartEarlyInjection };
  ```

- `booter.BootAsync(game, start, …)` stays as it is. The `start` it gets from `GameLauncher` returns the game's process,
  and the booter boots that pid. With "skip-title boot" off, `start();` also stays: the started process is just not
  awaited.

**`src/dsc/BootCommand.cs`** (optional; the skip-title thread can use it for the checks without the Godot launcher).
After line 161 (`? () => mods.Me3().Start()`), add a `--start direct` case in front of the steam case. `launcherSettings` is the local from line 118:

```csharp
            : start == "direct"
            ? () => new DirectStart(game, launcherSettings.ExePathOf(game)).Start()
```

Also add `direct` to the usage text of `--start`. Until then, `dsc boot dsr --start "<…>\DarkSoulsRemastered.exe"`
already starts the exe without a shell, though without the variables. The booter then boots that pid.

## 4. Turning it off

- In the launcher: `"DirectStart": false` in `launcher.json`, once the settings lines above are in.
- Until then, in code: `launcher.DirectStartOptions = DirectStartOptions.Off`.
- Setting a `LaunchProgram` for the game also bypasses it.

## 5. The three in-game checks for the skip-title thread

Run them on Michael's PC with the Godot launcher wired as in section 3, or with `dsc boot … --start direct`. Use a
character that is fine to play. **Steam must be running in offline mode** for all three. Watch these:

- `%LocalAppData%\DSCollection\autoboot\dscboot.log`;
- `boot-times.tsv` next to it;
- the launcher's log lines `Starting …:`, `Started …exe directly (pid N)` and `Boot DLL loaded into pid N`.

### Check 1: DSR direct start (Collection, mods mounted)

- Expect the log to say `Starting Dark Souls Remastered: <…>\DarkSoulsRemastered.exe directly (SteamAppId=570940; …)`.
- Pass if all of these hold:
  - the pid in `Started … directly (pid N)` is the pid of `Boot DLL loaded into pid N` and of the `RESULT` line, with no
    "exited before the boot DLL reported" line;
  - the character reaches the world (`RESULT ok`);
  - GearPort's items are there, which proves the mount loaded;
  - a pad works in the menus;
  - Steam shows DSR as running.
- Note whether Shift+Tab opens the Steam overlay (E10).
- Also, before the boot: with Steam **closed**, a launch must stop with `Could not start: Steam is not running. …` and
  `Mods: launch did not start, unmounted …`, and nothing may start.
- If DSR exits at once or shows an error: note what it showed. Settle E5/E8 (Init without Steam's context), set
  `"DirectStart": false`, and go back to Steam.

### Check 2: DS2 direct start (Collection, Echoes mounted)

Same as check 1, for DS2 (SteamAppId=335300). It also settles E3 for DS2's own `steam_api64.dll`.

- If the first pid exits within a second and a second `DarkSoulsII.exe` boots, Steam relaunched it: the
  `RestartAppIfNecessary` path. The log then shows the "exited before … new pid" line. The boot still works, but the
  start went through Steam after all. Report it. The fix would be a `steam_appid.txt`, which this design refuses to write
  into the game folder, so the decision goes to Michael.
- Pass if all of these hold:
  - one pid;
  - Echoes' loader log shows `regulation: … (accepted)` and the loose-file redirect enabled;
  - `RESULT ok` in the world;
  - a pad works.

### Check 3: early injection A/B (DSR and DS2)

Boot each game twice with `dsc boot dsr|ds2 --start direct --early-inject on`, then twice with `--early-inject off`
(without the switch dsc follows launcher.json `"DirectStartEarlyInjection"`, as the launcher does). A game that crashes
before the world now ends the boot at once with its exit status (`crashed with 0xc0000005`), so a crashing mod build
costs seconds, not the old 90 s wait.

- Pass if all of these hold:
  - every boot reaches `RESULT ok`;
  - the log has `Early injection into pid N: injection gate: loader|input idle after X ms`, with X under 2000 ("cap"
    means the gate never saw the loader finish; note it);
  - no crash at start (Windows Application log, event 1000).
- Compare `to_dll_ms` and `to_world_ms` in `boot-times.tsv` between on and off.
- Keep early injection off unless it is clearly faster and clean.

## 6. Tests (observed, Linux)

Core, `tests/DSCollection.Core.Tests/DirectStart/` (20 tests):

- **`DirectStartTests` (13).** The start info, per game. DS2's working directory is `Game\`. DS3 and a missing exe are
  refused. With Steam not running, the start is refused, nothing starts and the folder is byte-identical; a throwing probe
  is refused too. `steam_appid.txt`: another id is refused, the same id is only noted and never rewritten. `Describe`. A
  **real start** of a stand-in script: it sees `335300 335300 335300` and its own folder, the folder is byte-identical,
  and there is no `steam_appid.txt`. The gate opens on "loader", on "input idle", on "cap" and on "exited", and on a real
  process. The defaults (on, early off).
- **`GameBooterDirectTests` (7).** The started pid is injected without a search by name. The timeline has
  `ProcessSeen = createdAt` and `Requested = Begin`'s time, and `boot-times.tsv` is written. Default timing: at least
  `DirectInjectDelay`, and the gate is not used. Early injection uses the gate with a 2000 ms cap. **The log offset is
  taken before the start**: an older `RESULT dialog` line for the same pid is ignored. **A relaunch with a new pid is
  booted**, and the search ignores the old pid. A `start` returning the game boots that pid. A `start` returning a
  launcher has that process disposed but not killed, and the game is searched by name. `DefaultWorkDir` is under
  `AppDataPaths.Root`, which is the temp folder in tests.

Launcher.Model, `tests/DSCollection.Launcher.Model.Tests/DirectStart/DirectStartLaunchTests.cs` (8 tests):

- With the exe in place, the default for DSR and DS2 is `Direct`, with the variables and no shell.
- A missing exe goes to Steam with the note. `Off` is plain Steam.
- `LaunchProgram` wins. DS3 stays on me3. The one-argument `SettingsStarter` never goes direct.
- `StarterOverride` comes first.
- **Without Steam** (DSR, DS2): the launch is refused, the mount is undone, the folder is byte-identical and `Clean`,
  and there is no `steam_appid.txt`.
- **A real DS2 Collection launch** of a stand-in exe: the mount is in place at the start (`dinput8.dll` next to it), the
  start has the variables and the `Game\` folder, and after the exit and the unmount the folder is byte-identical and
  `Clean`.

Full run (`dotnet test DSCollection.slnx`, in a copy of this tree):

| Assembly | Passed | Failed | Skipped |
|---|---|---|---|
| Core | 473 | 2 | 2 |
| Launcher.Model | 269 | 24 | 2 |

**The same 26 tests fail with `GameBooter.cs` and `GameLauncher.cs` restored to HEAD and `DirectStart.cs` and the new
tests removed** (observed). They are:

- `OneCharacterTests`, `OneCharacterVerifyTests`, `CoreProvisionerTests` and `OneCharacterLoopTests`, which are in-progress
  edits to `OneCharacterService` and `CoreSlotProvisioner` by another thread;
- `GameCloserTests` ×2.

`FrameGenWiringTests.A_late_recovery_never_restores_a_newer_launchs_values` failed once in a filtered run under load. It
passed 3 of 3 times on its own. It is a DS3 timing test that does not use these files.

## 7. Open points

- **E3 for the games' own `steam_api64.dll`** (checks 1 and 2), and **E10**, the overlay and Steam Input.
- **`Ds3osLauncher.Launch` writes `steam_appid.txt` into DS2's and DS3's exe folder** (`Core/Online/Ds3osLauncher.cs:97`).
  That breaks "never write into the game folder". It could set `SteamAppId` in its `ProcessStartInfo.Environment`
  instead, if E3 holds for the game's DLL. Owner: the multiplayer thread. Not changed here.
- A `steam_appid.txt` left in `Game\` by ds3os (335300) is harmless for the direct start, which only notes it. A wrong id
  is refused.
- `dsc boot --start direct` (section 3) is not in yet.

## 7b. Adversarial pass (2026-10-30, Linux, a copy of this tree)

Each claim is labelled. Nothing was started on the PC and nothing was written there; no real save or launcher data was touched.

**Fixed (a failing test first, then the fix):**

- `DirectStart.Note()` / `AppIdFileId()` threw `ArgumentException` for an empty exe path, because `Path.GetFullPath("")`
  throws (observed: `DirectStartTests.An_empty_exe_path_is_refused_and_nothing_throws` failed, then passed). `Problem()`
  already refused it. The launcher never builds one (it only goes direct when the exe exists), so this was a robustness gap,
  not a launch path.
- `DirectStartOptions.EarlyInjection` said it was "read by GameBooter". Nothing reads it (observed: no reference outside
  its declaration). The comment now says so: the call site must set `GameBooter.EarlyInjection` itself, as section 3 does.
  (Polish audit: the property is removed, and `LauncherSettings.DirectStartSettings()` no longer fills it.)

**Tests tightened (they passed, but not for the reason they claimed):**

- Every `GameBooterDirectTests` test replaced the "is it the game itself" check with a constant, so the real name check
  never ran. New: `The_real_name_check_tells_the_game_from_a_launcher` (a copy of `sleep` named `DarkSoulsII` is booted
  by pid without a search; one named `me3` is searched by name, never injected). Observed passing on Linux.
- `A_direct_ds2_start_sees_the_mount_and_the_app_id_and_the_folder_rests_vanilla`: the folder came back through
  `ModMountWiring`'s recovery (`Mod mount recovery: Unmounted`), not through the post-exit unmount step, because the
  stand-in had exited and the booter path's outcome carries no process (observed). It now asserts exactly that.
- Tests that `return` on Windows (the POSIX stand-ins) pass without checking anything on Michael's PC. Known, left.

**Checked and refuted (no defect found):**

- The direct start writes nothing into the game folder, the save folders or `%LocalAppData%`: it only reads
  `steam_appid.txt` (observed in code and in the byte-identical folder tests).
- A Steam-not-running refusal throws before `startReturned`, so `GameLauncher` undoes the mount and never falls back to
  Steam (observed in the test). A missing exe goes through Steam, but only after the offline guard ran, as on HEAD.
- The offline guard does not depend on the route: for a retail start `StarterOverride` returns null and the default
  starter (now direct) is checked the same way (observed in `OfflineGuardStep.StarterOverride`).
- A DS2 relaunch through Steam would not unmount early on the mod-mount path: the unmount step waits until the game has
  stayed gone for `ExitSettle` (8 s) and the engine defers while the game runs (observed in `ModMountStep.cs`; not run
  with a real relaunch).

**Open (not in these files, or a design call):**

- **Relaunch and the post-exit wait without mods.** Without a booter (no `dscboot.dll`), `LaunchOutcome.Process` is now
  the started pid; with "skip-title boot" off the post-exit wait finds that pid by name. If DS2 relaunches through Steam
  (check 2), `PostExit.RunAfterExitAsync` returns when the first pid exits, and the read-back (and frame-gen restore) runs
  while the relaunched game plays (inferred from `ReadBackStep.cs` `PostExit`). The mod unmount is protected (above). The
  read-back then sees the save before play, and the next launch's pre-launch read-back catches up (inferred). The fix
  belongs in `PostExit` (after the exit, look once more for a game process started after the launch, ignoring the
  exited pid). Owner: the read-back thread.
- **Packaged parent.** A directly started game is a child of the launcher, so a launcher run inside the Claude package
  puts the game inside the package too (packaged-appdata.md row 7, inferred). A Steam start does not (the game is
  Steam's child). New files the game writes under `%AppData%` would then be private to the package. me3's DS3 start has
  the same property already. Whether to refuse a direct start when `AppDataPaths.IsPackaged` (and go through Steam) is a
  design call: through Steam a packaged run's mount and boot DLL are invisible to the game. Not changed.
- **Elevation.** An exe set to "Run as administrator" fails `CreateProcess` with error 740 and the launch aborts, where
  Steam would have started it (unknown whether Michael's are set so).
- **Steam Cloud.** Whether Steam syncs cloud saves for a game it did not start is unknown. In offline mode it does not
  sync at all, so the guard's rule covers the play itself.

## 8. Files

- `src/DSCollection.Core/Launch/DirectStart.cs` (new)
- `src/DSCollection.Core/Launch/GameBooter.cs`
- `src/DSCollection.Launcher.Model/Launch/GameLauncher.cs`
- `tests/DSCollection.Core.Tests/DirectStart/{DirectStartTests,GameBooterDirectTests}.cs` (new)
- `tests/DSCollection.Launcher.Model.Tests/DirectStart/DirectStartLaunchTests.cs` (new)
- `docs/research/direct-start.md` (this file)

Tests after the adversarial pass: Core 24 in `DirectStart/` (two new: the empty path, the real name check, each a
theory of two), Launcher.Model 8, all passing on Linux (observed).

## Sources

- Steamworks: [steam_api](https://partner.steamgames.com/doc/api/steam_api), [Steamworks API overview](https://partner.steamgames.com/doc/sdk/api)
- me3: `crates/cli/src/commands/launch.rs`, `crates/launcher/src/{steam.rs,game.rs}` (github.com/garyttierney/me3, main); [discussion #213](https://github.com/garyttierney/me3/discussions/213) (`--skip-steam-init`)
- dearxan: [src/disabler/steamstub.rs](https://docs.rs/crate/dearxan/latest/source/src/disabler/steamstub.rs)
- Steamless: [atom0s/Steamless](https://github.com/atom0s/Steamless) (SteamStub variants)
- ds3os loader source on the PC: `C:\Modding\DSCollectionHost\ds3os-src\Source\Loader\{Forms\MainForm.cs,Config\BuildConfig.cs}`
- Repo: `docs/research/mod-mount-ds3.md` 2.4 and 6, `docs/research/mod-mount-ds2.md` 5, `docs/research/autoboot.md`
