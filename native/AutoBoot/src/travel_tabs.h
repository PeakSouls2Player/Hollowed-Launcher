#pragma once
// The DS1 / DS2 / DS3 pages over a game's own bonfire travel menu, in the overlay's frame: the gate, the input and the
// drawing around travel_tabs_model.h (the tested model). Cross-game travel: docs/research/cross-travel-tabs.md.
//
// The tab strip sits on the top edge of the game's travel list; another game's page covers the list area and takes the
// menu input (LB/RB or the page keys, [ and ] by default and never a key the game uses: pages; up/down; A or Enter:
// travel; B or Esc: back to the game's own page). The game is never paused: while another game's page shows, its pad and
// keyboard reads see nothing (xinput / gamegate) and its window gets none of our keys (SwallowKey).
#include <windows.h>

#include "entry_plate.h"
#include "games.h"
#include "overlay_model.h"

namespace autoboot {
namespace travel_tabs {

// Overlay thread, once: [overlay] cross_mode / shared_slot (written by the launcher for Collection play) and
// [travel] list = x0,y0,x1,y1 (the game's travel list area as fractions of the screen; each game has a default).
void Configure(GameId game);

// Render thread, every frame in the world: the gate
// (travel_tabs_model.h ShouldShow), the input, and the travel message. True when the tabs are to be drawn.
// overlayBusy: the panel or the launcher is up and owns the game's input; no tabs then.
bool Update(ULONGLONG now, const overlay::Model& model, bool pipeConnected, bool overlayBusy);

// Render thread, after Update returned true, inside the ImGui frame.
void Draw(const overlay::Model& model, const plate::Fonts& fonts, float scale, ImVec2 display);

// The tabs are up (the gate passed this frame). Any thread.
bool Showing();
// The game's window thread (overlay.cpp WndProc), for every key message and raw keyboard input: true when the game
// must not see this key now. While the tabs show: the page keys; while another game's page has the menu input: also
// up, down, Enter and Esc. Real key events reach DSR through its window, not only through the reads gamegate holds back.
bool SwallowKey(int vk);
// The page shown ("dsr", "ds2", "ds3"). Any thread (for the self-test).
std::string PageGame();
// The bonfire id selected on another game's page, -1 when none. Read only, any thread (for the self-test's pick).
int SelectedBonfire();

// The travel self-test ([selftest] travel = 1 in dscboot-local.ini or dscboot.ini; overlay.cpp TravelTabsSelfTest).
bool SelfTestWanted();
// Test only: a Cross Mode session for this run, when the launcher did not write one (a test boot is not Collection play).
void ForceCrossModeForTest();

// The save slot the game has loaded (0-based, the load screen's place), -1 when it cannot be read. Sources:
//   DS3: [GameMan] + 0xA60, byte ("Save Slot (Profile Index)", The Grand Archives' DS3 table; GameMan by its AOB
//        48 8B ?? ?? ?? ?? 04 89 48 28 C3).
//   DSR: [GameMan] + 0xAA0, int32 (SoulSplitter Remastered.cs, current versions; 0xA90 on 1.01; GameMan by
//        48 8b 05 ?? ?? ?? ?? c6 40 18 00).
//   DS2 SotFS: [[[GameManagerImp] + 0xA8] + 0xC0] + 0x18A8, int32 (DS2S META's PlayerBaseMisc.SaveSlot).
// None is confirmed in game yet; a value outside 0..9 reads as -1.
int LoadedSlot(GameId game);
// Collection play, once in the world: closes the game at once (exit 0xDC5B0005) when it loaded another character than the
// trip's shared slot (travel_tabs_model.h WrongCharacterLoaded). Nothing for a session without a launcher-written shared slot.
void GuardLoadedCharacter(GameId game);

}  // namespace travel_tabs
}  // namespace autoboot
