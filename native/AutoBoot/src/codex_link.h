#pragma once
#include <windows.h>

#include <string>

#include "games.h"

struct ImFont;

namespace autoboot {

// "View in Codex": a small gold plate over the game's own menus that opens the launcher's Codex on what the player
// is looking at. Three things can offer a page (any thread, refreshed while they hold):
//   Item  the item highlighted in the inventory            "VIEW IN CODEX"       item:<game>:<category>:<id>
//   Npc   the NPC being talked to                           "OPEN IN CODEX"       npc:<game>:<name>
//   Area  the area of the bonfire being rested at          "VIEW AREA IN CODEX"  area:<game>:<map id>:<x,y,z>
// The launcher resolves the query (DSCollection.Core.Wiki.CodexLink). The plate's pad button is R3 (a button the
// games' menus leave alone; the start menu's Open launcher plate has L3) and its key F4; both, or a click on the
// plate, send open_codex and open the overlay the way F1 does. Never pauses the game.
//
// [codex_link] in dscboot.ini or dscboot-local.ini:
//   enabled = 1
//   key = F4
//   x = 0.035, y = 0.885   where the plate's bottom-left corner sits, as fractions of the screen (clear of the
//                          start menu plate and of the cross-game Travel tabs along the Travel list's top edge)
//   item_x = 0.19, item_y = 0.105   the same for the item plate (DS3's Inventory / Equipment header strip;
//                                   DSR 0.26, 0.112: right of the page title)
//   npc_x = 0.09, npc_y = 0.108     the same for the NPC plate (just above DS3's talk menu name header; DSR 0.435,
//                                   0.855: just above the talk's line of text)
namespace codexlink {

enum class Kind { None = 0, Item, Npc, Area };

// Any thread: offer a page for ttlMs (an offer that is not refreshed lapses, so a closed menu clears it).
void Offer(Kind kind, const std::string& query, DWORD ttlMs = 1500);
void Withdraw(Kind kind);

struct Current {
    Kind kind = Kind::None;
    std::string query;
};
// The live offer, the most specific first (Item, then Npc, then Area).
Current Active(ULONGLONG now);

const char* Label(Kind kind);

// Queries, as CodexLink.Parse reads them.
std::string ItemQuery(GameId game, const char* category, int id);  // category: weapon|armor|ring|goods|spell|any
std::string NpcQuery(GameId game, const std::string& name);
std::string AreaQuery(GameId game, const std::string& mapId, const float* pos /* x,y,z or null */);

bool Enabled();
UINT Key();

// Render thread: R3 or the key went down this frame, or the plate was clicked (see Click).
bool Pressed(WORD padPressed, bool gameHasFocus);

// Render thread, inside an ImGui frame. title = Cinzel, the launcher's title face. clientScale converts the
// back buffer's pixels to the window's client pixels, for clicks.
void Draw(const Current& current, ImFont* title, float clientScaleX, float clientScaleY);

// Window thread: a left button message at client pixels (x, y). True when it is on the plate (the game must not see
// it); a press there counts as a click.
bool Click(int x, int y, bool down);
void Hidden();  // no plate this frame: clicks pass to the game

}  // namespace codexlink
}  // namespace autoboot
