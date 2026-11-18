# In-game Collection overlay

Michael's ask (2026-10-30): when the player rests at a bonfire in any of the three games, an overlay like the Steam, Discord or Xbox ones pops up. From it the player can travel to any discovered bonfire, in this game or another, and open the Collection launcher without quitting.

Plan and feasibility (Claude Doc): https://claude.ai/artifact/KonJuRHV2y2wMPdQCyuCb2

## What is built (DS3 prototype)

- `native/AutoBoot/src/overlay.cpp`: Present and ResizeBuffers hooks (MinHook, addresses from a probe swap chain), Dear ImGui 1.91.9 (vendored, MIT) with its Win32 and DX11 backends. A toast while seated, a panel with Travel, Character and Collection tabs, a cross-game confirm and a "Travelling" screen. Input: the game's XInput is handed a neutral pad while the panel is open (`xinput::SetBlockGame`), keys and mouse messages are swallowed in a subclassed window procedure, and ImGui gets the real pad from `xinput::LastRealPad`.
- `overlay_model.cpp`: state with no Windows or ImGui in it (rest tracker, destination grouping, launcher messages). Tested by `test/overlay_model_test.cpp`, which builds and runs on Linux.
- `gamecalls.cpp`: per-build call layer. An anchor check (WorldChrMan found by AOB must sit at the build's address) gates every call. `CurrentAnimation`, `OpenTravelMenu`, `QuitToTitle`; `WarpToBonfire` and `ApplySpEffect` are stubs for the bonfire boot and balance threads.
- `pipe.cpp`: overlapped named-pipe client to the launcher, reconnecting.
- `src/DSCollection.Core/Overlay`: `OverlayProtocol`, `OverlayHost` (pipe server), `OverlayTravel` (cross-game trip orchestrator over `ITravelSteps`), `OverlaySettings` (the `[overlay]` ini section, carried by `AutoBootSettings.Overlay`).
- `dsc boot ds3 --overlay`: test command with a sample character and bonfire list. A cross-game pick only tests quit to title.

The boot thread starts the overlay thread only when `[overlay] enabled = 1` (default 0), so a plain boot hooks nothing of D3D11. The DLL has no D3D imports: the overlay loads d3d11.dll and d3dcompiler_47.dll at run time (`d3d_runtime.cpp` stands in for `D3DCompile`), so a plain boot does not depend on them. When it is on, the boot thread leaves the XInput hooks in place after its RESULT.

## Evidence ledger (REA method)

| # | Claim | Status | Evidence |
|---|---|---|---|
| 1 | A late-injected D3D11 Present hook with ImGui draws over DS3 | **Observed by others** | veeenu's DS3 practice tool (hudhook + imgui), attached to a running game |
| 2 | The hook, ImGui rendering, window-procedure input and the pipe work end to end | **Observed (simulated)** | `test/overlay-smoke.sh` under Wine + Xvfb: fake DS3 with a D3D11 swap chain and the 1.15.2 statics. Toast on rest, panel on F1, a mouse click opens the fake Travel menu, a cross-game pick sends `travel`, `quitout` sets the flag, `at_title` comes back. Screenshots kept with the hand-off |
| 3 | DS3 current animation id at `[[[[WorldChrMan]+0x80]+0x1F90]+0x80]+0xC8` (1.13 to 1.15.2) | **Observed by others** | practice tool `cur_anim` chain (`lib/libds3/src/pointers.rs`) |
| 4 | The bonfire sit, idle and stand animation ids are in 68000-68999 | **Observed** 2026-10-30 on 1.15.2: 68010 and 68011 while seated, 68100 during a bonfire warp; standing 0 / 63000 | Not found in any source read. `log_anims = 1` writes every id change to dscboot.log; one rest settles it, then set `rest_anims` |
| 5 | DS3 1.15.2: Travel menu opener at `exe+0xBECFF0`, called with a pointer to a zeroed 0x48-byte block | **Observed by others** | practice tool `open_menu = travel` (`codegen/base_addresses.rs` `menu_travel`, `widgets/open_menu.rs`) |
| 6 | DS3 1.15.2: writing 1 to `[MenuMan]+0x250` (MenuMan static `exe+0x4763258`) quits to title, the game saving as it does from the system menu | **Observed by others** | practice tool `quitout` |
| 7 | WorldChrMan static is `exe+0x477FDB8` on 1.15.2, so the AOB result can anchor the build | **Observed by others** | practice tool base addresses; the AOB is SoulMemory's |
| 8 | Calling the Travel opener from the Present hook is safe | **Inferred** | the practice tool calls it from its hudhook render callback |
| 9 | While the panel is open the game must get no input | **Observed** 2026-10-30 on Michael's PC: without a gate, clicks became attacks, Space dodged, and DS3 re-centred the cursor every frame so the panel could not be clicked in the world. Fixed by `gamegate.cpp` (DirectInput 8 GetDeviceState/GetDeviceData zeroed, SetCursorPos/ClipCursor and GetAsyncKeyState/GetKeyState ignored for callers outside dscboot.dll). The Wine smoke test reproduces both faults with the gate off and passes with it on. **Observed** later by Michael: moving the mouse over the panel still turned the camera, so the game also reads mouse motion another way (raw input or cursor deltas, **inferred**). The gate now also neutralises GetRawInputData (mouse deltas and buttons, keyboard keys), empties GetRawInputBuffer and freezes GetCursorPos for the game; the fake reads raw mouse in its message loop and sees 0 motion while open. Real-game re-test pending |
| 10 | DS3 player position at `[[PlayerIns+0x1F90]+0x68]+0x80` (x, y, z floats) and the current map block id | **Inferred** (cheat-table layout: ChrModules, then the physics module); the map block field is **unknown**. `[minimap] probe=1` logs four position chains and every map-id-shaped int (e.g. 40000000) in PlayerIns every 2 s, so one walk in the real game settles both. Until then `map_chain` is empty and the minimap shows "Map unavailable" |
| 10 | dscboot's hooks coexist with ModEngine 0.1.13 (BonfireCollection), Steam's overlay and Seamless Co-op | **Inferred** | MinHook chains on an existing hook; Steam hooks Present too |
| 11 | d3dcompiler_47.dll is present when the overlay is on (ImGui compiles its shaders at start-up) | **Observed by others** | ships with Windows 10 and 11; loaded at run time, and the overlay logs ImGui init failed if it is missing |
| 12 | DSR and DS2 have equivalent rest, Travel and quit hooks | **Unknown** | after DS3. Both render with D3D11, so the drawing code carries over |

## Look

Matches the launcher (tokens from the launcher UI thread, LauncherTheme.cs and WorldStyle.cs): panels rgba(18,16,13) with a faint gold border, text d8d0c0, dim 8f8676, bone e8dcc4, gold c9a55c / 6e5a33, per-world ember (DS3 ff8a3c, DS2 ffad55, DSR ff7a30), corners 1-2 px, a fading gold rule with a diamond under the title.

## Link protocol (`\\.\pipe\DSCollection.Overlay`)

One message per line, fields separated by tabs, UTF-8. Tabs and line breaks inside a field become spaces.

Game to launcher:

| Message | Meaning |
|---|---|
| `hello <game> <pid> <calls>` | connected; `calls` = `travel,quit` when the build matched, empty otherwise |
| `rest <0/1> [anim]` | seated state changed |
| `equip <game> <ids>` | what is equipped now, on every change and on connect (`src/equip_live.h`): comma separated u32 in the save's slot order (DSR 20, DS3 22, DS2 14); the launcher reads them with `LiveEquipment` and shows that game's character live on Equipment |
| `overlay <open/closed>` | the panel opened or closed |
| `travel <game> <bonfire id>` | the player picked a bonfire in another game |
| `open_launcher` | raise the launcher window |
| `open_codex [search]` | raise the launcher on its Codex (wiki and lore) page; empty search = Codex home |
| `at_title` | after `quitout`: the game is at its title screen (player pointer null) |
| `quit_failed` | `quitout` could not be done on this build |

Launcher to game:

| Message | Meaning |
|---|---|
| `character <name> <level> <tier> <line>...` | the character card |
| `dest_begin`, `dest <game> <id> <name> <area> <tier>`..., `dest_end` | lit bonfires in all three games, replaced as a batch |
| `quitout` | quit to title (first step of a cross-game trip) |
| `toast <text>` | a line on the toast; while a trip waits, it also cancels the trip in the overlay |

Bonfire ids are the ones bonfire boot uses for `warp_bonfire`: DS3 BonfireWarpParam row id, DS2 and DSR bonfire ids.

## dscboot.ini `[overlay]`

| Key | Default | Meaning |
|---|---|---|
| `enabled` | 0 | the launcher writes 1 for games it started |
| `toast` | 1 | the Collection card while seated |
| `hotkey` | F1 | opens and closes the panel anywhere in the world |
| `rest_anims` | 68000-68999 | animation ids that mean seated (ledger row 4) |
| `learn_hotkey` | F2 | press while seated at a bonfire: the current animation id counts as seated from now on (saved in `dscboot-learned.ini` next to the DLL, which the launcher never rewrites) |
| `rest_leave_ms` | 750 | how long without a seated id before "stood up" |
| `log_anims` | 1 | log every animation id change (at most 4 lines a second) |
| `pipe` | `\\.\pipe\DSCollection.Overlay` | the launcher's pipe |
| `font_dir` | (none) | the launcher's `Assets\Fonts`: EB Garamond for text, Cinzel for titles; otherwise Segoe UI |

## Online safety

The overlay runs only when the launcher wrote `enabled = 1`, which it does only for games it started, and the launcher never puts a modded character on FromSoftware's servers. The overlay writes no game memory except the quit-to-title flag, and calls game code only on an anchored build.

## Sources

- veeenu, darksoulsiii-practice-tool (AGPL-3.0, offsets used as facts, no code copied): https://github.com/veeenu/darksoulsiii-practice-tool
- FrankvdStam, SoulSplitter / SoulMemory (GPL-3.0, patterns used as facts): https://github.com/FrankvdStam/SoulSplitter
- Dear ImGui (MIT), vendored at `native/AutoBoot/vendor/imgui`: https://github.com/ocornut/imgui
- MinHook (BSD-2): https://github.com/TsudaKageyu/minhook


## Minimap HUD (2026-10-30)

Michael asked for a permanent minimap in the top-right corner of all three games. It lives in
dscboot.dll (minimap.cpp, minimap_data.cpp), is drawn by the same ImGui layer as the panel,
and is on by default; F3 hides and shows it, `[minimap] enabled=0` turns it off. Maps come
from the launcher's map export (map thread):
`%LocalAppData%\DSCollection\maps\<game>\<mapid>.minimap.txt` with
`map <mapid> <minX> <maxZ> <metresPerPixel> <width> <height>` and one
`floor <index> <minY> <maxY> <png>` per height band; pixel = ((x - minX)/mpp, (maxZ - z)/mpp);
the floor is the one whose [minY-2, maxY+2] holds the player's y, else the nearest. PNGs are
decoded with Windows' own WIC on the overlay thread and uploaded on the render thread. The
arrow points where the player last moved (no heading offset needed). DS3 only for now, like
the rest of the overlay; position and block chains are ini settings (`pos_chain`,
`map_chain`) until row 10 is observed.

## Launcher over the game (2026-10-30)

Michael chose the launcher window itself as the rich overlay. With the launcher linked and
advertising `launcher <pid> travel,overlay`, F1 blocks the game's input, allows the
launcher to take the foreground and sends `overlay open launcher <x> <y> <w> <h> <hwnd>`;
the launcher covers the game's window and comes to the front. `overlay_close` (Back to
game), the game regaining the foreground, or the launcher going away return to the game.
A windowed game is made borderless at its monitor's size (`borderless=1`); exclusive
fullscreen keeps the built-in panel. `mode=panel` turns launcher mode off.

### Minimap in DSR and DS2 (2026-10-30)
The overlay runs in minimap-only mode in DSR and DS2: the panel's game calls are DS3-only, so `[overlay] enabled` is ignored there. The player object comes from `GameState::PlayerPtr()` (DS3 `[[WorldChrMan]+0x80]`, DSR `[[WorldChrMan]+0x68]`, DS2 `[[GameManagerImp]+0xD0]`, all already used for "player loaded"). Default position chains: DS2 PlayerCtrl+0x90 (**inferred**: Michael's Ghidra notes, data/ref/michael-code/ds2-re-notes.md), DSR `[[PlayerIns+0x68]+0x28]+0x10` (**unknown**: cheat-table layout from memory, probe=1 lists candidates). The block is picked from the position in all three games. DS2's Drangleic shares one world frame; its Memories and DLC maps sit near the origin and can be mis-picked until a map-id field is found (probe scans the player and GameManagerImp objects for packed `AABBCCDD` ids).

Real runs 2026-10-30 06:25Z (prebuilt 9d64045): DS2 position PlayerCtrl+0x90 **observed** tracking a walk (+0xA0 identical); DSR `[[PlayerIns+0x68]+0x28]+0x10` **observed** tracking a walk. Packed map ids **observed** once each: DS2 `[GameManagerImp]+0x24D0` (and +0x2500) = 0x0A020000 in m10_02; DSR PlayerIns+0x5D0 = 0x12010000 in m18_01 (+0x208 and +0x968 held other ids). The minimap uses these ids when that block has a map, else the position.
