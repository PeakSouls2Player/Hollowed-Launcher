# Offline guard: a launcher-written character never reaches FromSoftware's servers

Status 2026-10-30. Owner: the guard thread. Code: `src/DSCollection.Launcher.Model/Launch/OfflineGuardStep.cs`,
`src/DSCollection.Launcher.Model/Launch/SteamOnlineState.cs`. Tests: `tests/DSCollection.Launcher.Model.Tests/OfflineGuard/`
(36 tests, all pass, observed; 6 added by the verify pass, section 8). Labels: **observed** (seen here: code, tests, files), **inferred** (from community sources or
reasoning, not checked on Michael's PC), **unknown**.

## 0. Update 2026-10-30: the in-game server block (Steam's state no longer matters)

Michael's rule after a DSR Travel was refused with Steam running but signed out: Steam only checks the game files; a
Collection character must never reach FromSoftware's servers whatever Steam's state is, and he must never have to touch
Steam. So the guarantee moved into the game process (observed in code and tests; not yet watched in a real game boot):

- **dscboot.dll blocks the servers** (`native/AutoBoot/src/serverblock.cpp`). It hooks Winsock's name lookups
  (getaddrinfo, GetAddrInfoW, GetAddrInfoExA/W, gethostbyname, WSAAsyncGetHostByName, WSAConnectByNameA/W), the DNS API
  (DnsQuery_A/W/UTF8, DnsQueryEx) and, in mode `all`, every connect and datagram (connect, WSAConnect, ConnectEx through
  WSAIoctl, sendto, WSASendTo, WSASendMsg). Mode `all` (a normal Collection start) refuses every name but localhost and
  every address but loopback: nothing leaves the game. Mode `fromsoftware` (Seamless Co-op, the private server, which
  carry their own traffic) refuses only names containing "fromsoft". The DS3 exe imports getaddrinfo and gethostbyname
  (observed in an unpacked dump); its server name is not in the image as text (encrypted, inferred), which is why the
  block works on whatever name reaches the resolver instead of a list of names.
- **Proven before the game plays.** `GameBooter` calls the export `DscServerBlock` on a remote thread right after the DLL
  loads. It hooks, then self-tests through the real exports (a FromSoftware lookup must be refused; in `all`, a UDP connect
  to 192.0.2.1 too; none of it touches the network) and returns 0x53420001. Any other answer, a DLL that will not load, or a
  boot that never proves a pid closes the game (`BootOutcome.ServerBlockFailed`; a sweep closes any copy that came up late).
  The DLL also closes the game itself when its block fails (`[serverblock] required = 1`), and a watchdog repeats the
  self-test every 2 s and closes the game after two failures in a row.
- **The guard** (`OfflineGuardStep.ServerBlock`, basis `OfflineBasis.ServerBlock`) passes a retail Collection start
  without asking Steam when the launcher boots through `LauncherWiring.UseBooter(..., blocksServers: true)`. The launcher
  now always boots through the booter (the skip-title switch only turns the presses off). Classic is not booted, so a
  Classic start of a save that still holds the launcher-written slot keeps the Steam-offline rule below.
- Test: `native/AutoBoot/test/serverblock_test.cpp` (both modes pass on Michael's PC, observed);
  `GameBooterDirectTests` (confirm, refuse, throw, DLL not loaded, sweep); `OfflineGuardStepTests` (Steam online or
  unknown passes with the block; Classic does not).
- Window left: the game runs for the injection delay (about 100 ms after a direct start, observed in boot-times.tsv)
  before the block is in. The login happens after the title screen, seconds later (inferred, not measured).

The sections below describe the Steam-offline rule, which still applies where the block does not (Classic, a launcher
without dscboot.dll).

## 1. The rule

Michael's decision (2026-10-30): there is one character. The launcher writes it into DSR, DS2 and DS3 saves, so every copy
is "modded" as far as FromSoftware's anti-cheat could tell. A launcher-written character starts only:

- with **Steam in offline mode** (the game cannot sign in to FromSoftware's servers without Steam online: inferred, the
  games sign in with a Steam session ticket; not checked on Michael's PC), or
- through **Seamless Co-op** (its own lobbies and its own `.dscol` save, `Core/Online/SeamlessCoopSession.cs`), or
- through the **ds3os private server** (the game is redirected to the Collection's server and uses `.ds3os` saves,
  `Core/Online/Ds3osLauncher.cs`).

Anything the launcher cannot confirm counts as online, and the launch is refused (fail closed).

## 2. What the guard does (observed in tests)

`OfflineGuardStep : IPreLaunchStep`, name "Offline guard". Per launch:

1. **Launcher-written?** `launcherWritten(request)` returns why, or null. The default, `OfflineGuardStep.LauncherWrittenFrom(store)`,
   says written when any of these holds:
   - `character.json` exists (`CharacterStore.Exists`): in the one-character flow every launch writes it into the save;
   - a loadout from the inventory screen is in the request (`SaveWriteStep` will write it; with or without a save path in
     the request, since the write falls back to the sync record's save);
   - `sync-<game>.json` exists with a `WrittenSha256`, or exists but cannot be read (a broken record may mean "written").
   A throwing check counts as written.
2. **Starter.** The step calls the launcher's co-op/private-server override itself (`GameLauncher` only asks for the starter
   after the steps ran, see `GameLauncher.LaunchAsync`). A result of type `IOffServerStarter` (`OffServerStarter` with
   `OffServerRoute.SeamlessCoop` or `.PrivateServer`) passes, and offline is confirmed. Every other starter counts as retail:
   null (the default `steam://rungameid/...` start), a "Launch program" from Settings, and any unmarked `FuncStarter`.
   An override that throws aborts the launch with its message (private server: "Sign in with Steam ...").
3. **Retail start:** `SteamOnlineState` (section 3). `Offline` passes and confirms offline. `Online` or `Unknown`:
   - not launcher-written: passes (a vanilla character may play online), offline **not** confirmed;
   - launcher-written: **aborts**. Message (observed, `A_launcher_written_character_with_Steam_online_is_refused...`):
     "<Game> would start on FromSoftware's servers with a launcher-written character (<why>). <Steam summary>. A modded
     character must never go online there (ban risk). To go offline: in the Steam window choose Steam > Go Offline..., then
     Restart in Offline Mode, and launch again. Steam must have signed in online on this PC once with "Remember me" ticked,
     or it cannot start offline. Or set <GAME> to Seamless Co-op or Private server in the Multiplayer tab. The game was not
     started."
4. The decision is kept as `OfflineGuardResult` (`LastResult(game)`): `OfflineConfirmed`, `Basis` (`SteamOffline`,
   `SeamlessCoop`, `PrivateServer`, `None`), `LauncherWritten`, `Allowed`, `Message`, `Steam`, `CheckedUtc`.

Exposed for the call sites:

- `guard.StarterOverride` (set `GameLauncher.StarterOverride` to it): returns the very starter the step checked, once, so
  the checked start is the start that runs and the private-server admission (`JoinDs3osAsync`) is asked for once. Asked
  without a kept starter (the step did not run, or its decision is older than `MaxAge`), it asks the inner override and
  **throws** when the last decision relied on Seamless/private and the start is no longer off-server, so it never falls
  back to a retail start silently (test `A_co_op_start_that_disappears_after_the_check_is_refused_not_started_retail`).
- **The start is checked again.** For every retail start (kept or not), `StarterOverride` runs the launcher-written test
  and, when it says written, probes Steam again right before the start; Steam not offline **throws**, and `GameLauncher`
  logs "Online launch refused: ..." and starts nothing. Why: the steps after the guard ran in between. The save write may
  have just written the save (the guard ran before it and could only see the state before), and Steam may have gone online
  (verify pass, section 8: before this a launcher-written save could start online in both cases; tests
  `Real_ds2_copy_written_in_this_launch_is_not_started_online`, `Steam_going_online_after_the_check_stops_the_start_of_a_launcher_written_character`,
  `A_start_without_a_fresh_check_is_checked_then_and_there`). Such a refusal comes **after** the save write: the save is
  then fully written and verified by `SaveWriteStep` (never half-written), and the next launch is refused by the step itself.
- `guard.OfflineConfirmedFor(game)`: for `AutoBootSettings.OfflineConfirmed`. True only for a fresh (`MaxAge`, 5 min)
  confirmed decision; a Steam-offline decision is probed again at that moment (test
  `Steam_offline_lets_it_through_and_confirms_offline_for_the_boot_dll`). `AutoBootSettings.PatchLogos` then lets dscboot.dll
  patch the DS3 logos only on runs that cannot reach the servers (`Core/Launch/AutoBootSettings.cs`, read only).

## 3. Detecting Steam offline mode on Windows

`SteamOnlineState.Probe(steamRootSetting)` reads the inputs once (`SteamSources.Read`, never throws) and
`SteamOnlineState.Evaluate(inputs)` decides. The split is so tests feed fake files and registry values.

### 3.1 The signals

| Signal | What it is | What it means for the guard | Failure modes |
|---|---|---|---|
| `Steam\config\loginusers.vdf`, per account `"WantsOfflineMode"` | Valve KeyValues text, one block per SteamID64 under `"users"` | `"1"`: this account starts (and, once started, stays) in offline mode. **The only signal that says offline.** It is a stored preference, not a live connection state (see the risk in section 6, item 6). Inferred: community tools force offline mode by setting it to 1 ([Devostated/SteamOffline](https://github.com/Devostated/SteamOffline), [qguv gist](https://gist.github.com/qguv/fa7fb937173e2e05181e4bbbe194f843), [ttrei gist](https://gist.github.com/ttrei/e4d42c393268622c0bf873e30fcc80f4), [Steam forum](https://steamcommunity.com/discussions/forum/1/2989789048611042831)). Steam writes it when "Go Offline..." is chosen (forum, inferred) | Says how the account starts, not that Steam is connected now. Missing until offline mode was used once (Devostated README). Several accounts: only one is live. Older clients wrote lower-case keys (`mostrecent`), handled. Steam needs cached credentials ("Remember me") to start offline; a forum user claims Steam wipes offline credentials when it fails to reach a server (forum, unverified), after which an offline start may fall back to a sign-in window |
| same file, `"SkipOfflineModeWarning"` | Suppresses the "Steam will start in offline mode" prompt (gists set it with WantsOfflineMode; the ttrei gist says Steam resets it on each start) | **Ignored for the decision** (reported only). It says nothing about the mode; alone it is not offline (test `A_missing_WantsOfflineMode_is_online_and_SkipOfflineModeWarning_alone_is_not_offline`) | Being 1 with WantsOfflineMode 0 is normal |
| same file, `"MostRecent"`, `"AccountName"` | Last signed-in account; account name | Picks the account only when Steam is not running (settings preview) | MostRecent can name another account than the one signed in now; the live account wins (test `The_signed_in_account_decides_not_MostRecent`) |
| `HKCU\Software\Valve\Steam\ActiveProcess` `pid` (DWORD) | The running client's process id; 0 when Steam is not running (inferred, common knowledge of Steam's registry) | Steam runs, when the pid is a live `steam.exe` | Stale after a crash (pid dead or reused by another process): the probe checks the process is alive and named `steam`. A recorded pid that fails that check is "not running" (its `ActiveUser` is stale too); the probe does not then accept some other `steam.exe` (verify pass: e.g. another Windows user's Steam). A `steam.exe` with no pid in this user's key does not count as this user's client |
| same key, `ActiveUser` (DWORD) | Account id (32-bit) of the signed-in user; 0 = nobody signed in ([BuongiornoTexas gist](https://gist.github.com/BuongiornoTexas/53882852369a1fa4e80e031209e32f46): "0 for no active user") | Picks the live loginusers.vdf block: SteamID64 = 76561197960265728 + ActiveUser. It does **not** say online/offline | 0 while Steam sits at its sign-in window: unknown (fail closed). **Unknown**: whether it is set while Steam runs in offline mode. Inferred yes (offline mode is a signed-in session); if not, the guard refuses every offline launch, which is safe but must be checked (section 6, item 1) |
| `HKCU\Software\Valve\Steam` `SteamPath`, `AutoLoginUser` | Steam folder (with `/` separators); the account Steam signs in with | `SteamPath` locates loginusers.vdf (falls back to `LauncherSettings.SteamRoot`); `AutoLoginUser` picks the account when Steam is not running | Missing for a Windows user who never ran Steam: unknown |
| Running Steam client | `steam.exe` in the process list | Required (see 3.2) | Not readable: unknown |

Not used (and why):

- `HKCU\Software\Valve\Steam` "Offline" value: **unknown** whether current clients write one; not relied on.
- `Steam\logs\connection_log.txt`: has connection events, but the line format is **unknown** here and changes between clients.
- Steamworks `ISteamUser::BLoggedOn()` from our own process: the one live "is this session online" answer, but it needs
  `steam_api64.dll` and an app id, and Steam would show Michael as playing the game. Possible later; not done.
- Watching `steam.exe`'s TCP connections to Steam's servers: possible (GetExtendedTcpTable), brittle; not done.
- The games' own "Launch setting: Start offline" (DSR and DS3 network settings): stored in the save's settings, location
  **unknown** here; not relied on.

### 3.2 Decision (`Evaluate`, observed in tests)

1. loginusers.vdf missing, unreadable, unparsable, no `"users"` or no accounts: **Unknown**.
2. Steam running (live `steam.exe`) and the registry readable:
   - `ActiveUser` 0: **Unknown** ("Steam is running but nobody is signed in").
   - the account `76561197960265728 + ActiveUser` not in the file: **Unknown**.
   - that account's `WantsOfflineMode`: `"1"` **Offline**, `"0"`/missing **Online**, anything else **Unknown**.
3. Steam not running, or the registry unreadable (also: not Windows): **Unknown** with `RequireRunningClient` (the default,
   and what the guard uses). When the account Steam would start with has WantsOfflineMode 1, the summary says "start Steam
   first and launch again". Why: a cold start from `steam://rungameid` with WantsOfflineMode 1 normally comes up offline, but
   if the offline sign-in fails Steam may show its sign-in window and come up online (inferred from the forum thread), and
   the game would start online. With `RequireRunningClient = false` (settings screen only, never the guard) the startup account
   (AutoLoginUser, else MostRecent, else the only one) decides.
4. `Unknown` counts as online in `OfflineGuardStep` and in `OfflineConfirmedFor`.

Remaining window (inferred): Steam can be switched from offline to online between the check and the game's sign-in. Going
online restarts the Steam client (forum: offline Steam does not go online until restarted). `StarterOverride` probes again
right before the start and refuses it (section 2); `OfflineConfirmedFor` probes again when the Booter runs, but that only
decides the logo patch, not whether the game starts. Left open: the moments between that last probe and the game's own
sign-in, and what a game that is already running does when Steam goes online under it (unknown); the guard cannot see
past the start.

## 4. Seamless Co-op and the private server

- Seamless Co-op: `SeamlessCoopSession.Launch` writes the Collection password and the `dscol` save extension into the mod's
  ini, refuses when they did not save or the mod files are gone, then starts Yui's launcher (observed in code). It uses its own
  lobbies, not FromSoftware's matchmaking (inferred: the mod's own documentation). Failure mode (inferred): if the mod's DLL were
  not loaded the game would run vanilla and online; the session checks the files exist but cannot check the DLL loaded.
- Private server: `Ds3osLauncher.Launch` checks the exe build, starts the game exe and injects ds3os's Injector.dll, killing the
  game when the injection fails (observed in code). The game runs for a moment before the DLL is in (observed in code; the
  game takes seconds to reach its network login, so inferred harmless; ds3os's own loader works the same way).
- The guard trusts only the **starter type**: the Multiplayer tab's mode is what the user asked for, the `OffServerStarter` is
  what will actually run. `MultiplayerHub.PrepareLaunchAsync` returns null for a co-op mode whose install is missing, and today
  `LauncherRoot` then starts the retail way (observed, `LauncherRoot.cs` line 114-115): with the guard that null is a retail start
  and needs Steam offline.

## 5. Call sites (for the inventory / launcher thread; `src/DSCollection.Launcher` is not built here)

**Round 4:** a through d are in Launcher.Model now as `OneCharacter/LauncherWiring.cs`:

- `LauncherWiring.Install` does a, b and c;
- `LauncherWiring.OffServerStarterFrom(hub.ModeFor, hub.PrepareLaunchAsync)` is the 5a mapping;
- `LauncherWiring.UseBooter` / `BootSettingsFor` is d.

It is tested in `tests/DSCollection.Launcher.Model.Tests/Round4/OneCharacterLoopTests.cs`. The Godot lines that call it are
in [`../round4-results.md`](../round4-results.md), "Call site". The snippets below remain the reference for what it does.

All in `src/DSCollection.Launcher/UI/LauncherRoot.cs` `_Ready`. Add `using DSCollection.Core.Launch;` if missing (for
`AutoBootSettings`).

**a. Register the guard right after `PendingLoadoutStep`** and before any save write. It needs the Multiplayer hub, so it goes
after `multiplayer.Initialize(MultiplayerOptions(_settings));`, but steps run in the order added, so the save-write step must be
added after it (the one-character call site in docs/research/one-character.md section "LauncherRoot" already adds its steps
there):

```csharp
        _characters ??= new CharacterStore();
        _offline = new OfflineGuardStep(
            steam: () => SteamOnlineState.Probe(_settings.SteamRoot),
            launcherWritten: OfflineGuardStep.LauncherWrittenFrom(_characters),
            starterOverride: async (game, ct) =>
            {
                var mode = multiplayer.Hub.ModeFor(game);
                if (mode == OnlineMode.Offline) return null;                       // retail: Steam must be offline
                var start = await multiplayer.Hub.PrepareLaunchAsync(game, ct);
                if (start == null) return null;                                    // co-op not available: retail, guarded
                return mode switch
                {
                    OnlineMode.SeamlessCoop => new OffServerStarter(OffServerRoute.SeamlessCoop, "Seamless Co-op launch", () => start()),
                    OnlineMode.PrivateServer => new OffServerStarter(OffServerRoute.PrivateServer, "private server launch", () => start()),
                    _ => new FuncStarter($"{mode} launch", () => start()),          // a mode added later: retail until marked
                };
            });
        _launcher.AddStep(_offline);
        // then the save write, e.g. _oneChar.AddLaunchSteps(...), see c.
```

Field next to `GameLauncher _launcher = null!;`: `OfflineGuardStep _offline = null!;`.

**b. Replace the `StarterOverride` assignment (lines 113-115)** with:

```csharp
        _launcher.StarterOverride = _offline.StarterOverride;
```

The `FuncStarter` class can stay for other uses; an unmarked `FuncStarter` counts as retail.

**c. With the one-character flow's `OnlineGuardStep`** (`OneCharacter/OnlineGuardStep.cs`, the one-character thread's): keep one
source of truth. Feed it from this guard so both agree, and drop the self-declared `_ui.PlayOffline` checkbox as a way past the
guard (a checkbox is not a detection; if Michael wants it, it should only make the message friendlier):

```csharp
        _saveWrite = _oneChar.AddLaunchSteps(_launcher,
            route: g => _offline.LastResult(g)?.Basis switch
            {
                OfflineBasis.SeamlessCoop => LaunchRoute.SeamlessCoop,
                OfflineBasis.PrivateServer => LaunchRoute.PrivateServer,
                _ => LaunchRoute.Retail,
            },
            offlineConfirmed: g => _offline.OfflineConfirmedFor(g));
```

`OnlineGuardStep`'s `SteamOfflineMode.IsOffline` reads only MostRecent's WantsOfflineMode and does not check that Steam runs
or who is signed in; `SteamOnlineState` covers those failure modes (section 3).

**d. In the `Booter` lambda (lines 124-134)**, replace `var result = await booter.BootAsync(game, start, ct: ct);` with:

```csharp
                var boot = AutoBootSettings.DefaultFor(game) with { OfflineConfirmed = _offline.OfflineConfirmedFor(game) };
                var result = await booter.BootAsync(game, start, boot, ct);
```

(`GameBooter.BootAsync(Game, Func<Process?>, AutoBootSettings?, CancellationToken)`, observed.) Exercised end to end with a
fake booter in `In_the_launcher_the_booter_gets_OfflineConfirmed_from_the_guard`.

**e. Settings page (optional):** show `SteamOnlineState.Probe(_settings.SteamRoot).Summary` next to the Steam folder, e.g.
"Steam runs in offline mode for player". `Signals` lists every input for a "details" view.

**f. Other start paths** (overlay travel, `dsc` commands that start a game): every path that starts a game with a
launcher-written save must go through `GameLauncher.LaunchAsync` with this step registered and `StarterOverride` set to
`_offline.StarterOverride`, or call the step itself first. Observed today: `dsc boot` (`src/dsc/BootCommand.cs`) starts
`steam://rungameid/...` with no guard, and its `--offline` flag sets `OfflineConfirmed` on the user's word (not detection).

**g. Starts outside the launcher: not covered.** The guard only sees starts the launcher makes. A save the launcher wrote
stays in the game's save folder; started from the Steam library (or by `dsc boot`) with Steam online, that character goes
onto FromSoftware's servers and nothing here can stop it. This matters more with the one-character decision: the DSR and DS2
copies are written "behind the scenes" (`OneCharacterService.SyncAsync`, a "sync now" button, `dsc character sync`), so a
written save can sit there before any launcher start. Options for the one-character / launcher thread (not done here,
design decisions): keep the written DSR/DS2 saves only while the launcher starts them (restore the player's own save after
the read-back), or tell Michael plainly in the UI that DSR/DS2/DS3 must only be started from the launcher.

## 6. To check on Michael's PC (Windows)

1. Steam > Go Offline..., restart in offline mode. Then check: `loginusers.vdf` has `"WantsOfflineMode" "1"` for his account;
   `HKCU\Software\Valve\Steam\ActiveProcess` `ActiveUser` is non-zero and equals his account id; the Settings line says
   "Steam runs in offline mode". If ActiveUser is 0 in offline mode, the guard refuses every offline launch (safe, but section
   3.2 rule 2 needs another way to pick the account).
2. Steam > Go Online. Check `WantsOfflineMode` goes back to `"0"` and the guard refuses a launcher-written DSR start with the
   message above.
3. Quit Steam with offline mode set; launch: the guard says "Steam is not running ... start Steam first".
4. Seamless Co-op mode in the Multiplayer tab with Steam online: the launch passes, the log says "starts through Seamless
   Co-op", and dscboot.ini has `skip_logos = 1` (DS3).
5. Remove the Seamless Co-op install, keep the mode: the launch is refused unless Steam is offline.
6. **Unknown, the main fail-open risk of the Steam signal:** whether `WantsOfflineMode` can stay `"1"` while Steam is in
   fact online. Case to try: set offline mode, then make the offline start fail (e.g. sign out with "Remember me" off, or let
   the cached credentials lapse), sign in online at the window that appears, and read `loginusers.vdf` while Steam runs. If
   it still says `"1"`, the guard would call that online session offline; another signal would then be needed (the
   Steamworks `BLoggedOn()` route in section 3.1, or `connection_log.txt` once its format is known).
7. Two Windows users with Steam: sign in Steam on the other user, then run the launcher on Michael's user with his Steam
   not running: the guard must say Steam is not running (observed only with fake inputs, test
   `A_steam_exe_this_user_has_no_pid_for_does_not_vouch_for_a_stale_ActiveUser`).

## 7. Sources

- Code (observed): `src/DSCollection.Launcher.Model/Launch/GameLauncher.cs` (steps run before `StarterForAsync`),
  `src/DSCollection.Core/Launch/AutoBootSettings.cs` (`OfflineConfirmed`, `PatchLogos`), `src/DSCollection.Core/Launch/GameBooter.cs`,
  `src/DSCollection.Core/Online/MultiplayerHub.cs` (`PrepareLaunchAsync`, `ModeFor`), `SeamlessCoopSession.cs`, `Ds3osLauncher.cs`,
  `src/DSCollection.Launcher/UI/LauncherRoot.cs` (current `StarterOverride` and `Booter`),
  `src/DSCollection.Launcher.Model/OneCharacter/OnlineGuardStep.cs` (the one-character thread's guard).
- Steam (inferred, community): [Devostated/SteamOffline](https://github.com/Devostated/SteamOffline),
  [qguv: start Steam offline without a prompt](https://gist.github.com/qguv/fa7fb937173e2e05181e4bbbe194f843),
  [ttrei: Steam offline launcher script](https://gist.github.com/ttrei/e4d42c393268622c0bf873e30fcc80f4),
  [Steam Community: forcing offline mode via loginusers.vdf](https://steamcommunity.com/discussions/forum/1/2989789048611042831),
  [BuongiornoTexas: reading ActiveProcess ActiveUser](https://gist.github.com/BuongiornoTexas/53882852369a1fa4e80e031209e32f46).
  None of these is Valve documentation.

## 8. Verify pass (2026-10-30)

Reproduced in a copy of the repo (`/tmp/work-guard`), on copies of the real saves (`SaveSyncFixture`; the real saves'
SHA-256 checked unchanged before and after, observed). Tests: `OfflineGuard/OfflineGuardAdversarialTests.cs` and one in
`SteamOnlineStateTests.cs`. Launcher.Model.Tests 119/119 pass (observed, with the other threads' current files).

Fixed (observed failing before the fix, passing after):

1. **A save written in the same launch was started online.** On a copy of `DS2SOFS0000.sl2` with no `character.json`, no
   loadout and no sync record, the earlier (not one-character) `SaveWriteStep` imported slot 3 ('test') and wrote the save
   (SHA-256 changed), after the guard had passed the launch as "no launcher-written character" with Steam online; the fake
   Steam start then ran (observed). The guard ran before the write and could only see the state before it. Fix: the start
   is checked again (section 2). In the one-character flow this path does not arise (no master: nothing is written; a
   master: `character.json` exists), observed in `SaveWriteStep.Run`.
2. **Steam going online after the check did not stop the start.** The kept starter was handed back without a second look;
   only the logo patch saw the second probe. Fix: same re-check.
3. **A start with no fresh decision was not checked** (step not registered, other start path through the launcher, or a
   decision older than `MaxAge`): the inner override's retail start was returned as is. Fix: same re-check.
4. **Stale Steam registry vouched for by another `steam.exe`.** A dead recorded pid made the probe look for any
   `steam.exe` by name, and a `steam.exe` with pid 0 recorded counted as this user's client, so a stale `ActiveUser` could
   pick an account whose `WantsOfflineMode` is 1 (inferred scenario: another Windows user's Steam). Fix: section 3.1 row.
5. `LauncherWrittenFrom` counted a loadout only with a save path in the request; the save write also uses the sync record's
   save. Now any loadout counts.
6. Doc: the call-site snippet mapped every non-Seamless mode to `PrivateServer` (a mode added later would have passed as
   off-server); now an explicit switch. Section 3.2 claimed the Booter's re-probe covered the switch-online window; it
   only decides the logo patch.

Open (not in the guard's files):

- Starts outside the launcher (section 5g) and `dsc boot` (section 5f): a written save can reach the servers that way.
- The private-server admission (`JoinDs3osAsync`) and the Seamless session are now prepared before the save write, not
  after it (behaviour change vs HEAD, where `StarterOverride` ran after the steps): a launch that the save write then refuses
  has already joined the ds3os server. Inferred harmless; the launcher thread may prefer to ask for the join after the steps
  and keep only the mode check in the step.
- Section 6 items 1 and 6 need Michael's PC (Windows). Both decide whether the Steam signal is usable and safe.

