# dscboot.dll

This DLL is loaded by `DSCollection.Core.Launch.GameBooter` into DSR, DS2 SotFS or DS3 right after the game starts. It removes the logos (DS3, and by static analysis DSR and DS2) and presses through the title screen and Continue until the character is in the world. Design and evidence: [`docs/research/autoboot.md`](../../docs/research/autoboot.md).

## Build

On Windows, with Visual Studio 2022 or the Build Tools (C++ workload):

```powershell
cmake -S native\AutoBoot -B native\AutoBoot\build -A x64
cmake --build native\AutoBoot\build --config Release
# -> native\AutoBoot\build\Release\dscboot.dll
```

On Linux, with MinGW-w64 (this is how the prebuilt DLL was made):

```bash
cmake -S native/AutoBoot -B build/dscboot -DCMAKE_TOOLCHAIN_FILE="$PWD/native/AutoBoot/mingw-x64.cmake" -DCMAKE_BUILD_TYPE=Release
cmake --build build/dscboot
```

## dscboot.ini

The launcher writes this file next to the DLL (`AutoBootSettings.ToIni`). You can edit it by hand to tune a game, and the next launch rewrites it.

| Key | Default | Meaning |
|---|---|---|
| `enabled` | 1 | 0 = do nothing |
| `skip_logos` | 1 | logo patch (`ds3-nologo`, `dsr-nologo`, `ds2-nologo`; `src/games.cpp`) |
| `autoload` | 1 | press through title and Continue |
| `input` | auto | `auto`, `xinput` (fake pad) or `keyboard` (SendInput, only while the game has focus) |
| `buttons` | `A` (DS2: `START,A`) | pad buttons pressed in turn |
| `keys` | `E` (DS2: `RETURN`) | keys pressed in turn in keyboard mode |
| `interval_ms` / `hold_ms` | 450 / 90 | press rhythm |
| `start_delay_ms` | 0 | wait before the first press |
| `timeout_ms` | 120000 | give up after this |
| `settle_ms` | 1500 | how long the player must exist before stopping |
| `no_state_ms` | 20000 | give up (pressing nothing) if the game's state is not found by then |

`[serverblock]` (`src/serverblock.h`): `mode` = `all` (default: no name but localhost resolves, no address but loopback is reached) or `fromsoftware` (only FromSoftware's names are refused; Seamless Co-op and the private server); `required` = 1 (default: the DLL closes the game when the block cannot be put in place). The launcher calls the export `DscServerBlock` right after the load and closes the game unless it returns `0x53420001`. Test: `test/serverblock_test.cpp` (build line at its top).

`[perf]` (`src/perfhud.h`, launcher Settings > Performance): a small performance readout over the game, off unless `enabled` = 1. `detail` = `fps` (the frame rate in a pill), `standard` (default: frame rate, 1% low, frame time, frame time graph) or `full` (also the game's CPU share, working set and video memory); `target` = the cap the numbers are coloured against (60); `hotkey` = F4 (hides and shows; Alt+F4 is left alone). It sits in the minimap's corner against the screen edge and the minimap moves below it (`perfhud::StackHeight`). Frame times are Present to Present. Test: `test/perfhud_stats_test.cpp` (build line at its top); `dsc boot <game> --perf full` turns it on for one boot.

`[save]` (`src/saveredirect.h`, test kits): `redirect` = a file: the game's own save (DSR `DRAKS0005.sl2`, DS2 `DS2SOFS0000.sl2`, or `match` = a file name) is opened, probed, listed, moved, copied and deleted at that file instead (kernelbase `CreateFileW/A`, `CreateFile2`, `GetFileAttributes(Ex)W/A`, `FindFirstFile(Ex)W`, `DeleteFileW`, `MoveFileExW`, `ReplaceFileW`, `CopyFileExW` hooked); a path whose file name starts with the save's name (`DRAKS0005.sl2.bak`) maps to the file plus the same suffix. Every rewrite is logged (`saveredirect:`). Off when the key is absent. Asked for and not in place = the DLL closes the game, so the real save is not played. Test: `test/fakesave.cpp` (stands in for DSR; `off` checks nothing is redirected without the key). Not yet seen in a real DSR or DS2 run: check dscboot.log for `saveredirect: CreateFileW` lines at the title before loading a character.

`[test]` (`src/dllmain.cpp`, in-world smoke tests): `after_world` = XInput buttons (`RB`; a comma list is pressed in turn), off when absent or empty: after `RESULT ok` the DLL waits `after_world_delay_ms` (3000), then presses the list `after_world_repeat` (1) times, `after_world_gap_ms` (2500) apart, each a 160 ms press through the boot driver's fake pad (`casts::PadTap`); it logs `test: tap RB #n` per press and `test: done`.

After-world extras: a button may carry its own wait (`LB,UP:600,LB`: the next press comes 600 ms after UP instead of `after_world_gap_ms`); `after_world_shot_ms` (0 = off) takes a screenshot that long after each press of a button in `after_world_shot` (default every button), through the overlay's Present hook, as `selftest\after-world-NN-BUTTON.png` next to the DLL (report `selftest\after-world.txt`; needs the overlay thread, `[overlay]`, `[minimap]` or `[perf]` on).

Hotkey checks without key presses: `toggle_keys_at = F4:8,F4:12,F3:16,F3:20` (off unless set) calls, at those seconds after `RESULT ok` (and after `after_world`), exactly what F3 (`minimap::Toggle`) and F4 (`perfhud::Toggle`) call, logs `test: toggle F4 #1: minimap shown, performance HUD hidden`, and saves `selftest	oggle-NN-KEY.png` 1 s after each (`toggle-00-before.png` 1 s before the first; report `selftest	oggle-keys.txt`).

Pad checks (2026-11-04, after a DSR kit run where every tap logged ok and the game read none: `pad=0/0`): the fake pad stays connected for the whole series, the first press waits up to `after_world_pad_wait_ms` (30000) until the game reads the pad, and each press logs how many of the game's reads carried it: `test: tap A #3 (read 5 time(s) by the game)`, `NOT READ` (hooked, never read during the press) or `FAILED` (no XInput DLL hooked, with the XInput modules loaded). An XInput DLL loaded after the DLL is hooked the moment it loads (kernelbase `LoadLibraryExW`; log `xinput: <dll> loaded; ...`); a boot with nothing hooked after 5 s says so with the modules loaded; hooks disabled by `RemoveHooks` are enabled again by the next `InstallHooks` (they were counted as hooked without it). `after_world_file = <path>`: once the `after_world` list is done, every new line of that file (same syntax) is pressed in turn, while in the world, until a line `end`; lines starting with `#` are skipped. A test can go on step by step from the screenshots, without the real foreground. `test/fakegame.cpp` covers these: `FAKE_XINPUT_LATE=<ms>` (XInput loaded after the DLL), `FAKE_WORLD_NO_POLL=1` (taps must say NOT READ), `FAKE_WORLD_MS`.

Import-table hooks (2026-11-04, DSR p3: the game read every tap 10-22 times and acted on none): besides the function hooks, the DLL puts its own detour in the game exe's import slots for XInputGetState (ordinal 2), #100 and XInputGetCapabilities (ordinal 4), so it runs outside any other layer between the game and XInput (Steam's, INFERRED) and its state is the one the game gets. Every `InstallHooks` (each boot poll, each tap) takes a slot back if something replaced it, and calls what it found there first; a layer that calls back into the slot goes to the function itself, and the function hooks pass through inside an import-slot call, so each read is faked and counted once. Logs `iat: XINPUT1_3.dll!XInputGetState now ours (it held the function, in XINPUT1_3.dll)` and `... taken back (it held another layer, in <module>)`. A function hook that fails logs the MinHook status of create and enable and the target's first 12 bytes. `test/fakegame.cpp -DFAKE_STATIC_XINPUT -lxinput1_3` imports XInputGetState as DSR does; `FAKE_FOREIGN=<ms>` has another layer take its slot that long after the DLL loads and blank the buttons (the 2026-11-04 DLL: taps read, none seen; with import-slot hooks: all seen); `FAKE_PREPATCH=1` jumps XInputGetState's prologue to another hook before the DLL loads.

Press Esc or any pad button to take over at any time.

`[photo]` (`src/photo.h`, all three games, needs the overlay thread: `[overlay]` or `[minimap]` on): photo mode. `enabled` (1), `hotkey` (`F9`), `dir` (the gallery; default `%LOCALAPPDATA%\DSCollection\photos`, the launcher writes its own). F9 in the world, or the pipe line `photo<TAB>on` from the launcher: the Collection's overlay is hidden, the game's input is held (the world keeps running, nothing is paused), a filter (Natural, Ashen, Sepia, Noir, Faded, Ember, Frost, Bleach, Abyss; strength and vignette) is drawn over the picture by a pixel shader, and Space / Enter / A saves the frame without the bar as `<dir>\<game>\<GAME>_<yyyy-MM-dd_HH-mm-ss>_<filter>.png` (written as `.part`, then moved). Esc / F9 / B leaves. C / View toggles the free camera (DSR, DS2 SotFS, DS3; `src/freecam.h`). `hide_hud` (1): the game's own HUD fades out while photo mode is on and back in after (DS2 SotFS only so far; `src/gamehud.h`). `self_test` (0): 1 = 8 s after the world comes up, photo mode turns itself on, takes four shots (Natural, Noir with vignette, Ember, Ashen at 50%) 1.5 s apart and turns off, with no key or button sent; the log ends `photo: self-test: done, N frames presented while on (the game kept running: yes)`. `self_test_poses` ("" = the filter test; `bonfire` or `f,u,r,tf,tu,tr; ...`, `abs:` for world coordinates): free camera poses shot in place of the filters. `hide_player` (0, DS2 SotFS self-test only): the character is lifted out of the picture for each pose's shot and put back after it (its physics position `[[PlayerCtrl+0xF8]+0xF0]+0x20/+0x40`, `hide_player_chain`, found again before each shot; `hide_player_lift` 25 m, or `hide_player_offset` = forward,up,right in metres to move it another way, e.g. `-4,0.3,0` out of a low room: the game moves it only as far as nothing blocks the way, so a low ceiling stops a lift); the "Rest at bonfire" prompt goes with it. It can kill the character (DS2 counts the drops as a fall: Far Fire), so it is for runs on a copied save only. Wine smoke: a shot per filter is logged as `photo: saved ...`.

`[equip_live]` (`src/equip_live.h`): `enabled` (1). Reads what the player has equipped from the game's memory every 250 ms in the world and sends `equip <game> <ids>` to the launcher on each change, so the overlay's Equipment page shows the gear on right now (Michael, 2026-11-18). DS3 `[[GameDataMan]+0x10]+0x32C` (TGA table), DS2 `[[GameManagerImp]+0xD0]+0x86C` records of 0x14 (DS2S-META), DSR found in PlayerGameData by its contents and checked against the held inventory (`equip_live_model.h`; the offset is logged). Read only, never writes. Test: `test/equip_live_model_test.cpp` (build line at its top).

`[ds3_icons]` (`src/ds3_icon_sheets.h`, DS3 only): `enabled` (1). Icon ids 20000-22339 draw from extension rows 12-24 (y >= 1920) of the 15 stock 160 px icon sheets, which GearPort makes 2048 x 4096 for ported items; every other id is the game's own spec; `stock_spec` (1) also writes the stock cats 0-7 specs into a zeroed spec (the game's values, +0x14 / +0x34 = 0, which MakeIconSpec never stores), as the extension cells get: in game the game's own stock cells on a sheet taller than 2048 drew squashed (isf1b, 2026-12-06), the hook's did not. A MinHook detour on DS3's MakeIconSpec (0x140A45CB0), placed only when its bytes and the 12-column 160 px layout check out (else `ds3_icons: ...: off` and stock icons). Evidence and the GearPort contract: [`docs/research/ds3-icon-sheets.md`](../../docs/research/ds3-icon-sheets.md). Test: `test/ds3_icon_sheets_test.cpp` (build line at its top).

`[ds3_clip_cap]` (`src/ds3_clip_cap.h`, DS3 only): `cap` (16384; 0 = off). DS3 keeps the player's hkbClipGenerators in one list of capacity 0x2000 (8192; constructor 0x140F17A21, other characters 0x800) and silently drops the rest; a dropped generator never gets an animation id and every selector skips it (first-child fallback). The ported movesets bring c0000.behbnd past 8192 (stock 7026, live 8187, the full Skull Lantern + DS2 greatbows 8248). One 4-byte write of the immediate before any character loads, only when the surrounding bytes match (else `ds3_clip_cap: ...: off` and the game's 8192); other characters keep 0x800. Test: `test/ds3_clip_cap_test.cpp` (build line at its top).

The `[overlay]` section turns on the in-game Collection overlay (DS3 for now). Its keys, the
link protocol and the evidence ledger are in [`docs/research/overlay.md`](../../docs/research/overlay.md).

The `[casts]` section (DS3 only, `src/casts.cpp`) gives DS3 casts per spell like DSR and DS2: the FP bar holds the
selected spell's casts left × its FP cost, an FP drop counts as one cast (drops less than 0.5 s after the previous one are
the same cast still draining: held and multi-hit spells), and a bonfire rest or respawn refills every
spell. It needs `dscboot-casts.tsv` next to the DLL (GearPort `ds3-spells` writes it, the launcher copies it from
`prebuilt/`). Keys: `enabled` (0), `dry_run` (0: 1 = log only, never write FP), `log_casts` (0: 1 = a line per cast).
`self_test` (0): 1 = once DS3's loading flag is off and HP has been steady for 5 s, and the attunement block is resolved (60 s, else "NOTHING TESTED: block not resolved"), close the overlay panel, select each attuned table spell in
turn (by writing the live block's selected record; if the game puts it back, `self_test_switch` (`0x26`, Up arrow, sent as
an extended key), then the same key as an E0 scan code; the report says which), cast it with `self_test_cast` (`lmb`, the
right-hand attack), then after a D-pad Right on dscboot's fake pad (the boot driver's XInput hook) up to twice, then after `self_test_weapon` (`0x27`, Right arrow: the next right-hand weapon) up to twice so the
right catalyst (Staff, Flame, Talisman) is in hand, then with `self_test_cast_left` (`rmb`); with
`self_test_weapon_write` (0, experimental) = 1 it then writes the active left weapon slot (PlayerGameData+0x2BC, The Grand
Archives table) to the next of three and casts left, twice, then the right slot (+0x2C0) and casts right, twice (each
write is confirmed only by the cast's FP drop); with `self_test_by_school` (0) = 1 (batch runs) each spell gets one
try by its school from the casts table's 5th column (Magic ezStateBehaviorType): sorcery the right hand, miracle / pyromancy
the left hand after setting the left slot to `self_test_left_talisman` (1) / `self_test_left_flame` (0), then one try with
the other hand; `selftest\casts-progress.txt` gets one line per finished spell as it goes (after a crash it shows how far
the run got; in this mode the self-test waits for a held spell to stop draining and refills every spell's casts before the
next one); each try is in the report,
and save `casts-<id>-before.png`, `casts-<id>-early.png` (0.4 s after the press), `casts-<id>-side.png` (0.6 s; with
`self_test_side_turn` = N the camera turns N mouse counts right after the early shot and back right after the side shot),
`casts-<id>-fly.png` (1.0 s),
`casts-<id>-mid.png` (2 s after
the press) and `casts-report.txt` (casts left and FP before and after, then a summary) in `selftest\` next to the DLL.
`self_test_wait_after` = `ID:ms,ID:ms` (empty: off): after one of these spells is cast, wait that long (at most 120 s) before
the next spell, so its lingering effect (a silence, a long heal) has ended; nothing is called to clear it.
Screenshots need the overlay thread (`[overlay]` or `[minimap]` enabled); nothing is pressed unless the game window is
in the foreground (checked before every press). With no spell attuned the attunement block can't be found, so nothing is tested. When two places look like the block, none is trusted until one's selected record changes (the self-test presses spell switch once to make it); see ds3-casts.md.
Addresses and what is still unverified: [`docs/research/ds3-casts.md`](../../docs/research/ds3-casts.md).

## Smoke tests

`test/fakegame.cpp` is a fake `DarkSoulsIII.exe`: it plants the DS3 patterns, polls XInput like a game, and walks title → menu → loading → world. Build it next to the DLL and run it under Wine or Windows. Exit code 0 means the DLL drove it into the world and patched exactly one logo site, the one of the game it took the host for (named `DarkSoulsRemastered.exe` or `[selftest] fake_game = dsr / ds2` for the DSR and DS2 sites; `FAKE_HIDDEN=1` keeps the window off the screen).

`test/fakeds3_casts.cpp` is a fake `DarkSoulsIII.exe` for `[casts]`: player data, PlayerGameData and an attunement
block, then a script (cast Soul Arrow until empty, switch to Heal, rest, die, raise ATN). Exit code 0 = all checks pass (the script's 10, plus 3 on the key records: arrows extended, W/F3 not, the E0 scan record). Arguments: `twocopies` adds a stale identical copy of the block (FP untouched until the live copy switches, then only it counts); `selftest` also turns on `self_test`, starts on a loading card (loading flag on) and checks the report
(4 more checks: it waits while the loading flag is on, starts once HP is steady, finds the block, and sends no input while the fake has no window); `stuck` with `twocopies selftest`: neither copy changes, so it must report "block not resolved". `inputs` (needs a desktop session: the fake opens a window that must get the foreground) plays DS3's keyboard rules on a real window: only an extended Up arrow switches spell, an extended Right arrow cycles Staff / Flame / Talisman, J casts when the weapon fits the school; the self-test must cast Soul Arrow, Heal and Fireball (8 checks); `inputs overwrite`: the game puts its selected record back, so selection must go through the extended key; `inputs padonly` / `inputs nopad`: only the fake pad / only the keyboard switches weapons; `inputs weaponwrite`: no switch reaches the fake (as in fx-test1), the left hand holds Shield / Flame / Talisman by the active slot at PlayerGameData+0x2BC, and `self_test_weapon_write=1` must cast Heal and Fireball with the left hand after writing it (8 checks). `inputs byschool`: the same game with schools in the table; one try each, the left slot set to the Talisman / the Flame, casts-progress.txt (9 checks).

The overlay has two more:

- `test/overlay_model_test.cpp` tests the overlay's state on any OS:
  `g++ -std=c++17 -Isrc test/overlay_model_test.cpp src/overlay_model.cpp -o /tmp/omt && /tmp/omt`
- `test/overlay-smoke.sh <dscboot.dll> <out dir>` builds `test/fakeds3_overlay.cpp` (a fake DS3 with a D3D11 window
  and the 1.15.2 statics, which also plays the launcher's end of the pipe) and runs it under Wine on a virtual
  display (Xvfb, xdotool, ImageMagick). It sits down, opens the panel with F1, clicks through travel and saves
  screenshots. Exit code 0 means hello, rest, quit to title and at_title all happened.

## Native menu look (`src/native_ui.h`, `src/game_font.h`)

The inventory search (`[inv_search]`) and the Codex prompt (`[codex_link]`) are drawn as parts of each game's own menu: their prompts are entries on the game's key guide line ("Search", "Open Codex"), in the game's own font with its own pad icons and key caps, and the search page is one of the game's windows. The letters and icons come from the launcher's cache of the player's install (`[overlay] menu_style_dir`, `<dir>\<game>\font.tsv` and `font-N.dds`, written by `MenuFontCache`); without a cache the same layout is drawn with EB Garamond. The prompts follow the device used last (pad or keyboard); `[inv_search] prompts = pad | keyboard` fixes them for tests. On DS3's item pages the Codex pad button is the right trigger (R3 is the game's Simple / Detailed switch there). DS3's cursor and decide sounds play on the search page when the launcher has imported them (`themes\common\ui_move.wav`, `ui_confirm.wav`). `test/native_ui_render.cpp` draws all of it over saved frames of the real menus (build line at its top).

Sounds and equip (2026-11-15, replaces the DS3-only sentence above): each game's own cursor, decide and cancel sounds play on the search page from `snd_move.wav`, `snd_decide.wav`, `snd_back.wav` in the game's cache folder, decoded from the install by the launcher's `MenuSoundCache` (a game without them stays silent). Choosing a result in an equipment slot's list (DS3, DSR) also presses the game's own OK on it, so the item is equipped in one step (`[inv_search] equip = 0`: the cursor only). DSR keeps an Equipment list's object alive under the Equipment page after a pick; `codex_item` reads its shown word (int at +0x17c) so the entries go with the list.
