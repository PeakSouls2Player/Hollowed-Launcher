# Cross-game bonfire travel from inside a game

Michael, 2026-11-04: "I'm in DS1, I want to teleport to Majula: the game saves and exits, our load screen, DS2 boots,
the player arrives in Majula", and "in game the bonfire travel menus need to have pages for ds1 ds2 and ds3".

## The flow

1. In the game's own Travel menu (shared character only, see *Gate*), LB/RB (Q/E) switches between the DS1, DS2 and
   DS3 pages. The current game's page is the game's own list, left alone.
2. On another game's page the overlay draws that game's lit bonfires by area over the native list area and takes the
   menu input (the game is never paused). Confirm sends `travel <game> <id>` over the pipe.
3. The launcher (`LauncherRoot.CrossTravel.cs`) checks the pick (`CrossGameDestinations.Resolve`): known, lit for this
   character (in the slot the trip boots: the sync record's shared slot, `LitForTravel`), and warpable by the boot. If
   any check fails, the overlay toasts why and nothing else happens: the current game neither saves nor quits.
4. The trip (`OverlayTravel`): quiet save, then quit to title (DS3/DS2) or a graceful close; the launcher's curtain
   ("Travelling to <bonfire>") goes up, music stays silent, the save is read back and synced, and the target game boots
   with `warp_bonfire` set (DS2 MapObjectBonfireParam id, DSR entity id, DS3 entity from the lit flag) and is revealed
   at the bonfire.
5. A bonfire of the same game picked on the launcher's Bonfires page over the game uses the same route
   (`allowSameGame`). From inside the game, its own Travel menu does the same-game warp.

## What is built

| Piece | Where | State |
| --- | --- | --- |
| Lit bonfires of all three games sent as `dest` lines | `CrossGameDestinations.From`, `WireDestinations` | done, tested |
| The travel id is kept through to `warp_bonfire` | `CrossGameDestinations.Resolve`, `OnTravelRequested` | done, tested |
| Unlit or unknown targets are refused with a message; the player stays put | `Resolve` → `Pick.Refused` → toast | done, tested |
| Same-game trip from the Bonfires page | `OverlayTravel.TravelAsync(allowSameGame)` | done, tested |
| Gate, launcher side: `[overlay] cross_mode = 1`, `shared_slot = N` | `OverlaySettings`, `CrossGameDestinations.Session` | done, tested |
| Tab model: pages, LB/RB, area-grouped rows, selection, the travel line, the gate | `native/AutoBoot/src/travel_tabs_model.{h,cpp}` | done, tested (`test/travel_tabs_test.cpp`) |
| Drawing the pages, detecting the native menu, reading the loaded slot | `native/AutoBoot/src/travel_tabs.{h,cpp}`, `launcher_entry` (`TravelMenuOpen`) | built; DS3/DSR menu classes and all three slot reads unconfirmed in game; DS2 class pending a probe slot |

Build the native tests (offline, no game):
`clang++ -std=c++17 -static -Isrc test/travel_tabs_test.cpp src/travel_tabs_model.cpp src/overlay_model.cpp -o tt && ./tt`

## Gate

The pages show only if all of these hold: the native Travel menu is open, `cross_mode = 1` (the launcher writes it only
for Collection play), the launcher pipe is connected, and the loaded slot is `shared_slot`. If the slot cannot be read,
the flag is enough. With no launcher there are never pages. `shared_slot` is the 0-based load-screen place (DS3 slot 0
= 0, DSR/DS2 slot 1 = 0). It is left out when there is no sync record yet.

## Feasibility per game

The menu classes come from a read-only static RTTI scan (`.?AV<name>@@`) of Michael's executables. None is confirmed
in game yet. The plan reuses `launcher_entry`'s method: RTTI → complete object locator → vtable, with thunks that count
calls (no absolute addresses), plus a `[launcher_entry] probe=1`-style run to see which class is live while the Travel
menu is open.

| Game | Candidates | Note |
| --- | --- | --- |
| DS3 | `WarpSelectDialog@AppMenu`, `FrpgMenuDlgWarp@NS_SPRJ`, `CSMenuBonfireWarpTarget@AppMenu` | Same scheme as the start-menu plate; most likely to work first. |
| DSR | `FrpgMenuDlgWarp@NS_FRPG`, `FrpgMenuDlgWarpPlate@NS_FRPG` | The plate class may give per-row positions for the list area. |
| DS2 | `FeGroupTestBonfireTransitionList`, `FeGroupTestBonfireTransitionTop` | DS2's Fe UI differs. Fallback: open our page when the bonfire menu's Travel item is chosen. |

Fallback for all three games, if a hook can't be confirmed: dscboot opens our travel page on its own (the overlay's
destination list) while seated at a bonfire, with the same tabs, and leaves the native menu alone.

## Art

Each page uses its own game's menu art, cut from Michael's installs at run time into
`%LocalAppData%\DSCollection\cache\menu-style\<dsr|ds2|ds3>\` (`MenuStyleCache`, Launcher.Model). The launcher builds it
in the background when the overlay starts, rebuilds it when a source file changes, and names the root in the boot ini
(`[overlay] menu_style_dir`, Collection play only). Nothing of the games is committed: the repository holds only where
each piece sits in which texture (`GameStyle.For`).

| Game | Source (menu folder) | Pieces |
| --- | --- | --- |
| DSR | install `menu\menu_0.tpf.dcx`, `Menu01` (DXT5 2048x1024) | `panel` (black leather), `rail` (bronze side rail), `bar` (bronze rule) |
| DS2 | unpacked `menu\03.febnd.dcx` > `BonFire_01.tpf` (DXT5 1024x1024) | `panel` (the bonfire menu's frame, left part, `mirror_x`), `select` (glowing bar), `trim` |
| DS3 | unpacked `menu\01_common.tpf.dcx` (BC7) | `panel` (`MENU_SortList_Base`), `header` (`MENU_L_Title`), `select` (the ember line in `MENU_Top`) |

Pieces are cut from the top mip on whole 4x4 blocks without decoding, so they stay DXT5/BC7 DDS that D3D11 samples as
they are. Each game folder holds the `.dds` pieces, `style.json` (launcher and tools) and `style.ini` (dscboot:
`[style] sprites`, `[sprite.<name>] file, width, height, uv, slice, mirror_x`, `[colors]`, `[metrics]` at 1080 lines).
`uv` is the piece's exact place inside its block-aligned cut; `slice` holds the 9-slice margins (l, t, r, b) in the piece's
pixels. A piece whose texture is missing or not the expected size is left out, and dscboot draws that piece in its plain
plate look. Fonts stay the launcher's OFL EB Garamond / Cinzel, since the games' fonts are bitmap fonts inside their archives.

Mockups drawn only from the cache: `scratch\handoff\xwarp\mockups\<host>-host_<page>-page.png` (scratch tool
`scratch\handoff\xwarp\mockup.py`; the backdrop is a stand-in, not a game frame).

Touch point 7 (dscboot owner): read `menu_style_dir` and each game's `style.ini`, make D3D11 textures from the `.dds`
pieces (DDS header, plus the DX10 header for BC7; one mip), and draw the page's panel, header and select with them in
`travel_tabs.cpp`, keeping the plate look for any piece that is missing.

## Touch points for the dscboot owner

Status (launcher-open thread, 2026-11-04): 1 (the dscboot half), 2, 3 (DS3 `WarpSelectDialog@AppMenu`, DSR `FrpgMenuDlgWarp@NS_FRPG`;
DS2's `FeGroupTestBonfireTransition*` in the probe), 4 (sources in `travel_tabs.h`), 5 and 6 are in. "Travel menu open"
for other code: `entry::TravelMenuOpen()` (`launcher_entry.h`, any thread); `travel_tabs::Showing()` says the pages are up.
The native list area per game is an estimate until a slot screenshot (`[travel] list = x0,y0,x1,y1` overrides).

1. `overlay_model.cpp:81` drops `dest` lines with id 0 (`d.id` → `d.id >= 0`), and `OverlayProtocol.cs:95` refuses
   `travel` with id 0. DS3's Firelink Shrine is BonfireWarpParam row 0, so it can't be picked today (pinned in
   `travel_tabs_test.cpp`, `CrossGameDestinationsTests`).
2. Config: read `[overlay] cross_mode` and `shared_slot` into `travel_tabs::Session`.
3. Menu detection: add the travel-menu classes above to the `launcher_entry` RTTI scan (or a sibling `travel_tabs.cpp`
   that reuses its thunk helper), giving `travelMenuOpen`.
4. The loaded slot per game (DS3 GameDataMan, DSR/DS2 equivalents) for `loadedSlot`; -1 until found.
5. Rendering and input: a `travel_tabs.cpp` that draws `Tabs::Rows` in the overlay's ImGui frame, takes LB/RB/Q/E and
   up/down/confirm/back while a non-native page shows (the overlay's existing input capture; no pause), and sends
   `Tabs::Pick` with the pipe's existing send.
6. `CMakeLists.txt`: add `src/travel_tabs_model.cpp` (and `travel_tabs.cpp`) to `dscboot`.

## Real-game test plan (needs a GO; Collection boots only, Steam left alone, the game never paused)

| # | Case | Expect |
| --- | --- | --- |
| 1 | DS1 → Majula (DS2 Far Fire 4650) | Quiet save, DSR closes, curtain "Travelling to Far Fire", DS2 boots at Majula, music silent throughout |
| 2 | DS2 → Firelink Shrine (DS3) | Until touch point 1 lands: pick Cemetery of Ash (row 2), which arrives there. After it: Firelink (entity 4002950) |
| 3 | DS3 → DS3 bonfire from the launcher's Bonfires page | Same-game trip: quit to title, curtain, reboot at the bonfire |
| 4 | An unlit target (DSR bonfire not lit) | Toast "… is not lit for this character; you stay where you are", no trip |
| 5 | Classic boot / a non-shared slot | No pages, the native menu untouched |
| 6 | Launcher closed mid-session | No pages, the native menu untouched |

dscboot.log and the launcher's `Cross travel:` / `Travel:` lines go into `scratch\handoff\report.md` for each row.

Every real run plays copied saves: the launcher's data is a copy whose save paths name copies of the games' saves, each
boot gets dscboot's `[save] redirect` to its copy with `required = 1`, and a watchdog kills the game when the redirect
is not seen in time or a live save changes (scratch run scripts `prep-copies.ps1`, `LauncherRoot.RunSaves.cs`).

First run, 2026-11-04 15:11 (dll a95e801): stopped at row 1, on purpose. DS3's redirect was on (to the copy), but the
rule then in force wanted a rewritten save open before `STAGE menus`. With the logos patched out that stage comes about
1 s after the DLL loads, before DS3 reads its save at the title, so the watchdog closed DS3. Michael's live saves were
unchanged. The DS3 deadline needs to move to `STAGE loading` (with the live-file guard), or dscboot needs to log every
`.sl2` open, rewritten or not, so the watchdog can act on a missed one.

Second run, 2026-11-04 20:12 (dll 5f1d749, which logs every `.sl2` open it does not redirect): also stopped at row 1.
The rule had moved to "a rewritten save open before `STAGE loading`", but DS3 raises its loading flag at the title
about 2.5 s after the first press, before it opens its save. dscboot logged no save open at all, so the watchdog
closed DS3. Live saves were unchanged. The deadline that fits DS3 is `STAGE world`. The protection then rests on
`required = 1`, the kill on any un-redirected write, and the live-file guard.

Third run, 2026-11-04 21:52 (dll 5f1d749, deadline `STAGE world`): every row ran, every boot opened only its copy, and
live saves were unchanged. The tabs work in a real DS3: they draw over `WarpSelectDialog@AppMenu`, each page in its
game's art, and the self-test passed 11/11 twice. Trips DS3 → DS2 → DSR → DS3, the unlit fallback and the quit all
went through, with the curtain and silent music. DS3's warp landed (`WARP ok 4002950`, Firelink by id 0 included).
The DS2 and DSR warps did not: the launcher writes `warp_flag` only for DS3, and dscboot's DS2/DSR warp reads flag 0
and refuses it as not lit ("WARP not-lit: bonfire 4650, flag 0"), so those trips arrive where the save left the
player. Open items: the lit flag for DS2/DSR (or no lit check when `warp_flag` is 0); the page panel runs below the
screen; DS3's own LB/RB strip shows under the tabs. An earlier try showed that `TravelAsync`'s embedded-game guard
dropped the in-game pick; a73877b lets overlay picks through.

## Real-game runs 3 to 7x (2026-11-04/05): summary

All on copies of Michael's saves (dscboot `[save]` redirect, `required = 1`, live-save hashes checked before and
after; unchanged every time), through the shared game slot (`scratch\gameslot.ps1` from run 5 on).

| Run | dscboot | What it showed |
| --- | --- | --- |
| 3 | 5f1d749 | Every row ran: the tabs draw over DS3's `WarpSelectDialog@AppMenu` in each game's art (self-test 11/11), trips DS3 → DS2 → DSR → DS3 and the quit work. DS3 warps landed; DS2 and DSR did not. a73877b: the embedded-game guard dropped in-game picks. |
| 4 | 5c926ed | DSR warps: the launcher sent the save's id (entity + 1000); 782d64b sends the entity (Firelink 1021960), and DSR lands (`WARP ok 1021960`, the first DSR warp in game). DS2 still "not lit". |
| 5 | 4b44e53 | DS2's lit read gives `level 0` for Far Fire for 5 s; with `warp_raw` the DS2 warp itself lands (`WARP ok 4650`). |
| 6 | 4b44e53 | DS2 lands at Majula, but the game shows "Light bonfire" there: the read was right. The launcher had read the lit list of the roster's slot (DS2 slot 1, Michael's own) while trips boot the shared slot (slot 5). 207c25b: `LitForTravel` reads the slot the trip boots; every game keeps its own lit check (`DSC_XTRAVEL_RAW=1` only in tests). DS2 → DS3 handoff OK. |
| 7x | 79ed91a | The fail-closed redirect (any save file the boot was not given is refused and the game closed) in the real games: 0 refusals, every open redirected. The DS2 page lists only MP's lit bonfire; a forced unlit pick is refused; DS2 → DSR Firelink lands. The panel stays on screen and DS3's own tab row is covered. |

After 7x: 603ceab makes a refused pick cancel the trip (no save, no quit). c1b7cec builds every boot's `[save] match`
from the names the boot configures (`SaveRedirectIni`), so it cannot drift from me3's savefile again.

Remaining gaps:
- DS2's native Travel menu hook (`FeGroupTestBonfireTransition*`) is still probe-only: the tabs have been seen over
  DS3's menu only. DS2 and DSR got the trips, not the menu self-test.
- DSR's menu tabs (`FrpgMenuDlgWarp@NS_FRPG` is found and watched) are untested in the real game.
- Whether a bonfire lit in one game counts as lit in the others ("shared lighting") is Michael's call; today each game
  uses its own save.
- The refused-pick change (603ceab) is covered by unit tests only; no game run since.
