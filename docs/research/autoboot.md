# Auto boot: skip logos and title, load straight into the world

Michael's ask (2026-10-29): clicking a game in the launcher skips the logos and the title screen and loads the shared character straight into the world. It should use a loader DLL hook, with scripted input as the fallback, and work with Seamless Co-op and Michael's mods.

## How it works

1. The launcher writes the character into the save. The launch thread marks that slot as last played (`WritePlan.MakeLastPlayed`), so the game's own **Continue** loads it.
2. `GameBooter.BootAsync(game, start)` runs whatever launch path the caller picked: Seamless Co-op (`SeamlessCoopSession.Launch`), a mod launcher, or Steam. It then waits for `DarkSoulsRemastered.exe`, `DarkSoulsII.exe` or `DarkSoulsIII.exe` to appear and loads `dscboot.dll` into it with `CreateRemoteThread(LoadLibraryW)`. Because the launcher attaches after the game starts, it never takes the `dinput8.dll` slot and never touches how Yui's launcher or a mod loader injects its own DLL.
3. `dscboot.dll` (native/AutoBoot) runs on its own thread:
   - **DS3 logos:** it scans for the code that creates the logo step and applies bladecoding's No-Logo patch, but only when the pattern matches exactly once, with the game's other threads suspended. DSR and DS2 get their own one-instruction patches (rows 27 and 28): DSR never asks for its logo dialog, and DS2 takes the branch it uses when coming back to the title. If a pattern is not found within `logo_window_ms`, the logos are pressed through as before.
   - **Title and Continue:** it hooks `XInputGetState` and fakes pad presses (A for DSR and DS3; START then A for DS2) at a steady interval. When no pad is plugged in, pad 0 reads as connected. Keyboard players are covered too.
   - **Stopping:** it reads the game's player pointer. It presses only while it can see that no player exists. It stops once the player has existed for 1.5 s outside a loading screen. If it cannot find the game's state, it presses nothing, because a confirm press in the world talks to NPCs or sits at bonfires.
   - **Hidden while it works:** from the moment the DLL loads until the result, the game's windows are DWM-cloaked (`hide = cloak`; `alpha` makes them transparent instead) and its audio session is muted. The player sees the launcher's own loading screen, and the game appears already in the world. This does not work in exclusive fullscreen, where the game bypasses DWM; there the menus stay visible.
   - **Takeover:** any real pad button, or Esc, stops it at once. So does a Windows dialog box in the game's process, such as a Seamless Co-op version error: the player should read it, and a press could dismiss it unseen.
   - Every step goes to `dscboot.log`. The launcher reads the final `RESULT` line.
4. If the DLL could not load, or reports `no-state`, the launcher plays a short timed key script with `SendInput`, keys.ps1 style. The script only sends keys while the game window has focus.

Files: `%LOCALAPPDATA%\DSCollection\autoboot\` holds `dscboot-<hash>.dll` (hashed, because a running game keeps its copy locked), `dscboot.ini` and `dscboot.log`.

## Evidence ledger (REA method)

| # | Claim | Status | Evidence |
|---|---|---|---|
| 1 | DS3 logo step can be removed with a 20-byte patch at `E8 ?? ?? ?? ?? 90 4D 8B C7 49 8B D4 48 8B C8 E8 ?? ?? ?? ??` | **Observed by others** for 1.04 and 1.08 to 1.15 | bladecoding/DarkSouls3RemoveIntroScreens (MIT), `dllmain.cpp`. The same original bytes (minus the call targets) appear in every version listed there |
| 2 | That pattern is unique in DS3 1.15.x once Arxan has unpacked the code | **Observed false** on 1.15.2 (2026-10-30) | The unpacked image (dumped by the DLL on a real boot) has two matches, exe+0xba7fd8 and exe+0xbf43ef, so the patch was skipped. The second has the same call rel32s as bladecoding's 1.13 to 1.15 bytes (`1C BA FB FF`, `0D BA FB FF`) and is followed by `mov dword [rsp+50h],1`; the pattern now includes those 8 bytes and matches only it. Whether patching it in time removes the logos on the real game is **unknown** until the next boot log says `logo patch ds3-nologo applied` |
| 3 | DS3 `[[WorldChrMan]+0x80]` (PlayerIns) is null on the title and menu, set in the world | **Observed by others** | SoulMemory `DarkSouls3.cs` (`playerIns` scan, `IsPlayerLoaded`) |
| 4 | DSR `[[WorldChrManImp]+0x68]` behaves the same | **Observed**, see 20 | SoulMemory `Remastered.cs` |
| 5 | DS2 SotFS `[[GameManagerImp]+0xD0]` is null outside the world | **Observed**, see 19 | SoulMemory reads position and attributes through it, but has no `IsPlayerLoaded` for DS2. Needs one boot log |
| 6 | DS2 `[[LoadState]+0x11C] == 1` while loading; DS3 loading flag at the `c6 05` scan | **Observed by others** | SoulMemory `scholar.cs`, `DarkSouls3.cs` |
| 7 | All three games poll `XInputGetState` every frame, even with no pad plugged in at startup | **Inferred** | Common for these engines, not checked. The log line `xinput: hooked ...` shows which DLL each game loads. `input = keyboard` is the switch if a game ignores the fake pad |
| 8 | Main-menu cursor starts on Continue when a save exists (DSR, DS3) | **Inferred** from play memory | Check on first boot |
| 9 | DS2 SotFS title wants Start, and its menu reaches the last character with A presses | **Unknown** | The DS2 default alternates START and A. Tune `buttons` from the log |
| 10 | Pressing a button skips the logos in DSR and DS2 | **Unknown** | If it does not, the logos just play, and boot is slower but still works |
| 11 | Late injection with `CreateRemoteThread` works on Arxan-protected DSR and DS3 | **Observed by others** | Practice tools and SoulMemory-style tools attach to running games the same way |
| 12 | Seamless Co-op does not hook XInput | **Inferred** for DSR and DS3, **unknown** for DS2 | Multiplayer thread's static check: ds1sc.dll and ds3sc.dll neither import nor name XInput or DirectInput, and they show no blocking boot screen (in-game toasts only; MessageBoxA on errors). ds2sc.dll is WinLicense-packed, so it can't be checked statically. MinHook chains onto an existing hook either way |
| 14 | dscboot.dll and the ds3os Injector.dll coexist in DS3 (ds3os injects at process start, dscboot later) | **Unknown** | The multiplayer thread's `Hub.PrepareLaunchAsync(game)` returns the start delegate for Seamless Co-op or ds3os (null = offline). Test that order on DS3 |
| 15 | DS3 raises its loading flag (`c6 05` scan) under its own boot notices ("Quit Game might not have been selected", "Checking save data") | **Observed** 2026-10-30 on DS3 1.15.2 | First real run: the DLL held its presses and timed out. It now presses whenever no player exists; the loading flag only delays "done" |
| 16 | A DWM-cloaked DS window keeps rendering and running its menus | **Unknown** | The fake-game test under Wine passes with `hide = alpha` (alpha 0 in the menus, 255 after). Wine cannot show real cloaking. First real launch answers it: if the boot stalls only with cloak, use `hide = alpha` |
| 17 | Boots hang on the title when the hidden game loses the foreground (DS2 and DS3 ignore the pad without focus) | **Observed** 2026-10-30 | Hung runs log focus=0; with f19ea07 (refocus after 3 s) DS2 and DS3 both reached the world on the first try |
| 18 | DS3 1.15.2 logo patch at exe+0xbf43ef removes the logos | **Observed** 2026-10-30 | `logo patch ds3-nologo applied`, no logo frames, RESULT ok in 17.5 s hidden |
| 19 | DS2 SotFS [[GameManagerImp]+0xD0] is null in menus and set in the world; LoadState +0x11C reads 1 while loading | **Observed** 2026-10-30 | DS2 run: loading=yes at 22.8 s, player=yes at 23.5 s, world frames after |
| 20 | DSR [[WorldChrManImp]+0x68] is null in menus and set in the world; pressing A gets from the logos to the world | **Observed** 2026-10-30 | `dsc boot dsr --offline`: RESULT ok in 17.2 s, 28 presses, hidden throughout (frames show only Steam's popup, then the Asylum cell) |
| 13 | The DLL logic works end to end | **Observed (simulated)** | `native/AutoBoot/test/fakegame.cpp` under Wine: logo patch applied, title → menu → loading → world, `RESULT ok after 4025ms, 2 presses`. A host with no known patterns gives `RESULT no-state` and 0 presses |
| 21 | DS3 1.15.2 Lua_Warp caller exe+0x475F00(mgr=[exe+0x4751B08], id-1000, id-1000, -1) warps the loaded player to a bonfire | **Observed** 2026-10-30 | `dsc boot ds3 --bonfire 14000000`: `WARP ok: bonfire 4002950 after 8406ms`, first visible frame at the Firelink Shrine bonfire, 28.6 s in all, hidden throughout, save hash unchanged |
| 22 | DS2 SetWarpTarget + WarpFunc (DS2S META patterns) warp to a bonfire by its id | **Observed** 2026-11-03 | `dsc boot ds2 --bonfire 4650` on the clean Collection pack: `WARP ok: bonfire 4650 after 7000ms`, first frame at the Far Fire with the rest prompt, 30.5 s in all |
| 23 | DSR NetBonfireDb ([[FrpgNetManImp]+0xB68], state >= 10 = lit) answers the lit check | **Observed (negative)** 2026-11-03 | An Asylum-cell character: `WARP not-lit: bonfire 1021960 ... reads 0`, stayed in the cell. A positive DSR warp (BonfireWarp fn) is still untested: needs a save past the Asylum |
| 24 | DS3 needs about 1.5 s more hidden after the player check (`reveal_delay_ms`), or its loading card shows | **Observed** 2026-10-30 | Loading-speed thread's frames; with 1500 the first visible DS3 frame is the world |
| 25 | Early injection (`--early-inject on`) speeds up a DSR direct start | **Observed false** 2026-11-03 | One run each, --skip-mods: on 18.6 s, off 17.0 s to done. Keep it off |
| 26 | A raw spawn entity (warp_raw, DS3: passed to Lua_Warp as is) warps without a bonfire | **Unknown** | Added for the PvP arena (14ec7df); not tried in game |
| 27 | DSR: writing 0 instead of 1 to menu flag 0x3C in TitleStep_forWin32 step 3 (`STEP_NO_Logo`) skips the logo dialog | **Inferred** (static analysis, 2026-11-07), **unknown** in game | Steam exe built 2022-10-11: step 3 (exe+0x803330) sets flag 0x3C = 1 and step = 4; step 4 (exe+0x803370, `STEP_NO_LogoWait`) sets step = 5 once flag 0x3C reads 0; the only writer of 0 to that flag is FrpgMenuDlgLogo's update (exe+0x70f1ad) after its last logo. Patch `dsr-nologo`: `mov edx,1` at exe+0x803342 becomes `mov edx,0`. Pattern unique in the mapped exe. Expect `logo patch dsr-nologo applied` and no logo frames |
| 28 | DS2: forcing FeSubStateTitleInitBranch's branch to 1 skips the copy warning and the four logos | **Inferred** (static analysis, 2026-11-07), **unknown** in game | Steam exe 1.0.3.0 built 2022-09-15: Enter (exe+0xfd930) sets branch = (title-seen byte != 0) and then sets the byte; its transitions (exe+0xfdfc0) go to state 1 (FeSubStateWarningNoCopy -> FeSubStateTitleLogo 0x13..0x16) on 0 and to 0x17 (FeSubStateTitleMain) on 1. The logo and warning states only play their menu animations and wait on a timer or a button. Patch `ds2-nologo`: `setne al` at exe+0xfd93f becomes `mov al,1; nop`. Pattern unique in the mapped exe. Expect `logo patch ds2-nologo applied` and the title as the first menu frame |

Still open (2026-11-03): a positive DSR bonfire warp (23, needs a DSR save past the Asylum), the raw arena warp (26), and dscboot beside ds3os (14). Rows 2, 5, 9 and 20 were settled by real boots.

## Online safety

The logo patch changes game code. Use it only offline or on Seamless Co-op and Collection servers, never on FromSoftware's servers. So `AutoBootSettings.OfflineConfirmed` defaults to false, and without it the ini says `skip_logos = 0`: input only, and the logos are pressed through instead (all three games). The launcher's offline guard step sets the flag; `dsc boot` takes `--offline`. The launcher never launches modded characters on retail online anyway (private-multiplayer plan). Faked input does not change game code.

## Sources

- bladecoding, DarkSouls3RemoveIntroScreens (MIT): https://github.com/bladecoding/DarkSouls3RemoveIntroScreens
- FrankvdStam, SoulSplitter / SoulMemory (GPL-3.0, patterns used as facts, no code copied): https://github.com/FrankvdStam/SoulSplitter
- TsudaKageyu, MinHook (BSD-2), vendored at `native/AutoBoot/vendor/minhook`: https://github.com/TsudaKageyu/minhook
