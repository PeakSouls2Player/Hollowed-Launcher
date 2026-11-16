#pragma once
// Inventory search: a search box over the games' own item lists (DS3 Inventory and Equipment lists, DSR Inventory and
// Equipment lists, DS2 Inventory), for the hundreds of items the Collection's cross-game ports add.
//
// While an item list is open, a small "SEARCH" plate sits in the menu's header strip next to the Codex plate. "/" or
// Ctrl+F on the keyboard, L3 on the pad, or a click on the plate opens the search page over the list area, drawn in
// that game's own menu look (plate::Panel, the menu art cache). Typing narrows the list to the items whose names match
// (inv_search_model.h: word starts in any order, inside a word, one typing slip when nothing else matches); the pad
// gets a letter board. Choosing a match closes the page and the game's own cursor goes to that item: DS3 and DSR get the
// cursor set next to it with the list scrolled so the item is one row off screen, then one menu step pressed toward it,
// so the game scrolls, redraws its cells, plays its sound and shows the item's text itself; DS2 (whose cells follow
// only its own moves) and any jump whose press did not land are walked there one menu step at a time, read back after
// each (stopping at once if the player presses anything).
// The game is never paused: while the page is up its pad and keyboard reads see nothing (xinput / gamegate) and its
// window gets none of the keys, as with the travel pages.
//
// Names come from the game's own loaded text (DS3 MsgRepositoryImp, DSR MsgMan; codex_npc.h) and, for DS2, from the
// served itemname.fmg (the Collection pack's, found through lordran\lordran.ini, else the game folder's).
//
// [inv_search] in dscboot.ini / dscboot-local.ini:
//   enabled = 1
//   key = /            the open key (a key name, input.h ParseKey, or "/"); Ctrl+F always opens too
//   pad = LS           the open pad button (XInput name)
//   plate_x, plate_y   the plate's bottom-left corner as fractions of the screen (per game defaults)
//   area = x0,y0,x1,y1 the page's rectangle as fractions of the screen (per game defaults: the game's list area)
//   jump_ds3 / jump_ds2 / jump_dsr = press | steps   (steps: menu steps only)
//   ds2_columns = 10   DS2's Inventory grid width
//   equip = 1          choosing a result in an equipment slot's item list (DS3, DSR) also presses the game's own OK on it
//                      once the cursor is there, so the item is equipped in one step; 0: the cursor only
#include <windows.h>

#include <string>
#include <vector>

#include "games.h"

struct ImFont;

namespace autoboot {
namespace invsearch {

// Overlay thread, once in the world.
void Configure(GameId game);
bool Enabled();

// Render thread, every frame in the world. busy: the overlay's panel, the launcher, the travel pages, photo mode or a
// trip own the screen (no plate, and an open search closes). True when something is to be drawn (Draw).
bool Update(ULONGLONG now, bool busy, bool gameHasFocus);
// Render thread, inside the ImGui frame. title = Cinzel, body = the menu serif (EB Garamond). clientScale converts the
// back buffer's pixels to the window's client pixels, for clicks.
void Draw(ImFont* title, ImFont* body, float clientScaleX, float clientScaleY);

// The search page is up or its choice is being carried out: other plates stay hidden. Any thread.
bool Busy();
// The search's guide entry is up this frame (an item list is open and the page is not).
bool PlateShown();
// The window thread (overlay.cpp WndProc), for every message: true when the game must not see it (the page has the
// keyboard and mouse, or a click on the plate).
bool OnWindowMessage(UINT msg, WPARAM wp, LPARAM lp);
// The overlay's panel or the launcher is coming up: the page closes at once, nothing chosen.
void Cancel();

// ---- Self-test (overlay.cpp InvSearchSelfTest). Any thread.
struct TestView {
    bool plate = false, open = false, jumping = false, padBoard = false;
    int count = 0, cursor = -1, columns = 1;
    std::string query;
    std::vector<int> results;          // list indexes, best first
    int selected = -1;                 // position in results
    std::vector<uint32_t> ids;         // the open list (as last read in full)
    std::vector<std::string> names;
    std::string lastJump;              // the last jump's log line
    uintptr_t menu = 0;                // the list's menu object (TestReadList)
};
TestView TestState();
void TestOpen(bool pad);               // as the open key (pad = false) or L3 (pad = true)
void TestChar(char c);                 // as WM_CHAR
void TestKey(int vk);                  // as WM_KEYDOWN
// Reads the open list in full now (names too) for the self-test's picks; false when no item list is open.
bool TestReadList(TestView& out);

}  // namespace invsearch
}  // namespace autoboot
