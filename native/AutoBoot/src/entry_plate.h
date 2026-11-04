#pragma once
#include <windows.h>

#include "games.h"
#include "imgui.h"

namespace autoboot {

// The start menu's "Open Launcher" entry, drawn in the look of each game's own menu (launcher_entry.h decides
// when). Shared by the overlay and test/plate_render.cpp, which draws it over saved frames of the real menus.
// Every plate carries the launcher's sun, the pad button's glyph and the F1 key cap.
// With the launcher's menu art cache (menu_style.h) the plate is the game's own menu frame, rule and colours; without it,
// a drawn look per game.
namespace plate {

struct Fonts {
    ImFont* body = nullptr;   // EB Garamond at 30 px on a 1080 screen: the games' menus use a serif of this kind and size

};

// Where the plate goes for a game, as fractions of the screen, and which corner of the plate sits there
// (pivot 0,0 = top left, 0,1 = bottom left). From real 2560x1440 menu frames (2026-11-03/04):
//   DS3: the top menu's panel starts at 0.159, 0.435: the plate sits on top of it, left-aligned.
//   DSR: the start tab ends at 0.654, 0.233: the plate goes right under it, left-aligned.
//   DS2: the ring of menu icons starts at 0.074 with "Equipment" under it down to 0.178: the plate goes under that.
struct Anchor {
    float x, y, pivotX, pivotY;
};
Anchor DefaultAnchor(GameId game);

// Draws the plate into dl with its anchor point at (x, y) in pixels; scale is the screen height / 1080.
// Returns its rectangle (for clicks).
ImVec4 Draw(ImDrawList* dl, GameId game, ImVec2 at, ImVec2 pivot, float scale, WORD padButton, const Fonts& fonts,
            ImTextureID sun);

// A panel in the game's look (the plate's ground and frame), for larger pages over the game's menus (travel_tabs.h).
void Panel(ImDrawList* dl, GameId game, ImVec2 p0, ImVec2 p1, float scale);
// The game look's colours: body text, dimmed text (headers, hints), and the selection accent.
ImU32 TextColor(GameId game);
ImU32 DimColor(GameId game);
ImU32 AccentColor(GameId game);

// The sun as straight-alpha RGBA (kSunSize x kSunSize), for the caller to make a texture of.
const uint32_t* SunPixels(int& size);

}  // namespace plate
}  // namespace autoboot
