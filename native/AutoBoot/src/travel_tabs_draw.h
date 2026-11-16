#pragma once
// Drawing the cross-game travel tabs and pages (travel_tabs.h), apart from the game and its input so the offline
// renderer (test/plate_render.cpp) can draw them over saved frames too.
#include <string>
#include <vector>

#include "entry_plate.h"
#include "games.h"
#include "imgui.h"
#include "travel_tabs_model.h"

namespace autoboot {
namespace travel_tabs {

struct PageView {
    GameId host = GameId::Ds3;    // the game the menu is in: the tab strip is in its look
    std::string page;             // the page shown ("dsr", "ds2", "ds3"): its page is in that game's look
    bool native = true;           // the host's own page: only the strip, over the game's list
    std::vector<Row> rows;        // another game's page: its lit bonfires by area
    int selected = -1;            // a bonfire id
    ImVec2 list0, list1;          // the game's travel list area, in pixels
    ImVec2 display{0, 0};         // the screen: the page stays inside it (0: no clamp)
    std::string prevKey = "[", nextKey = "]";  // the keyboard's page keys, for the strip's hints
    std::wstring artDir;          // the launcher's bonfire pictures (data/bonfire-art; [overlay] bonfire_art_dir), empty: none
};

// The strip (DS1 | DS2 | DS3 on the list's top edge) and, off the native page, the page over the list area: the game's
// menu art from the cache (menu_style.h) where it has the piece, else the plate look (entry_plate.h).
void DrawTabs(ImDrawList* dl, const PageView& v, ImFont* font, float scale);

}  // namespace travel_tabs
}  // namespace autoboot
