# Cross-game bonfire travel from inside a game

Michael, 2026-11-04: "I'm in DS1, I want to teleport to Majula: the game saves and exits, our load screen, DS2 boots,
the player arrives in Majula", and "in game the bonfire travel menus need to have pages for ds1 ds2 and ds3".

## The flow

1. In the game's own Travel menu (shared character only, see *Gate*), LB/RB (Q/E) switches between the DS1, DS2 and
   DS3 pages. The current game's page is the game's own list, left alone.
2. On another game's page the overlay draws that game's lit bonfires by area over the native list area and takes the
   menu input (the game is never paused). Confirm sends `travel <game> <id>` over the pipe.
3. The launcher (`LauncherRoot.CrossTravel.cs`) checks the pick (`CrossGameDestinations.Resolve`): known, lit for this
   character, and warpable by the boot. If any check fails, it toasts why and the trip still runs to that game's last
   bonfire.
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
| Unlit or unknown targets fall back to the last bonfire with a message | `Resolve` → toast | done, tested |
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

Each page should use its own game's style (fonts, frames, colours, layout), taken at run time from Michael's installs
into a launcher-built cache (for example `%LocalAppData%\DSCollection\cache\menu-art\<game>\`) that dscboot reads. No
game asset is ever committed. Which archives hold the menu textures (DS3 menu tpf, DS2 `ic_list`, DSR menu tpf) is to
be confirmed on the installs. Until the cache exists, each page draws in a clean fallback: the launcher's fonts (`font_dir`,
EB Garamond / Cinzel) with a dark panel and each game's accent colour.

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
| 4 | An unlit target (DSR bonfire not lit) | Toast "… is not lit for this character", the trip lands at the last bonfire |
| 5 | Classic boot / a non-shared slot | No pages, the native menu untouched |
| 6 | Launcher closed mid-session | No pages, the native menu untouched |

dscboot.log and the launcher's `Cross travel:` / `Travel:` lines go into `scratch\handoff\report.md` for each row.
