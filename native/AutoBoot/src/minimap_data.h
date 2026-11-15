#pragma once
#include <cstdint>
#include <map>
#include <string>
#include <vector>

namespace autoboot {
namespace minimap {

// One map block's minimap, as the launcher's map export writes it:
// %LocalAppData%\DSCollection\maps\<game>\<mapid>.minimap.txt
//   map <mapid> <minX> <maxZ> <metresPerPixel> <width> <height>
//   floor <index> <minY> <maxY> <png>        (one per height band; each PNG is width x height;
//                                            no floor lines = one level, image <mapid>.png)
// Pixel = ((x - minX) / mpp, (maxZ - z) / mpp) from the game's x/z (y is up).
struct Floor {
    int index = 0;
    float minY = 0, maxY = 0;
    std::string png;  // file name, next to the .minimap.txt
};

struct BlockMap {
    std::string mapId;
    float minX = 0, maxZ = 0, metresPerPixel = 1;
    int width = 0, height = 0;
    std::vector<Floor> floors;

    bool Valid() const { return width > 0 && height > 0 && metresPerPixel > 0 && !floors.empty(); }
    // The floor whose [minY - 2, maxY + 2] holds y, otherwise the nearest one; -1 when none.
    int PickFloor(float y) const;
    void ToPixel(float x, float z, float& px, float& py) const {
        px = (x - minX) / metresPerPixel;
        py = (maxZ - z) / metresPerPixel;
    }
};

// Parses the text of a .minimap.txt; unknown lines are ignored. Valid() says if it is usable.
BlockMap ParseBlockMap(const std::string& text);

// DS3 and DSR blocks share one world frame, so the block can be found from the position:
// among the maps whose pixel rectangle holds (x, z), prefer one with a floor band holding
// y +-2, then the smallest rectangle. Returns the index into maps, or -1.
int PickBlock(const std::vector<BlockMap>& maps, float x, float y, float z);

// "m30_01_00_00" from the game's map id: DS3 keeps it as one int, e.g. 30010000.
std::string MapIdFromDecimal(int id);
// A map id packed as bytes 0xAABBCCDD (DS2's own form, and DSR's in PlayerIns) -> "mAA_BB_CC_DD".
std::string MapIdFromPacked(uint32_t id);

// ---------------------------------------------------------------------------------------------
// Place names under the minimap, from labels.txt next to the block maps (the launcher's
// MinimapLabels writes it at every boot from the atlas and its data files). Tab separated:
//   area <mapid> <label> <split>          split 1 = the block holds several areas
//   bonfire <mapid> <x> <y> <z> <name> <area>   game coordinates; name may be empty
struct LabelBonfire {
    std::string mapId;
    float x = 0, y = 0, z = 0;
    std::string name, area;
};

struct PlaceLabels {
    std::map<std::string, std::pair<std::string, bool>> areas;  // mapid -> (label, split)
    std::vector<LabelBonfire> bonfires;
    bool Empty() const { return areas.empty() && bonfires.empty(); }
};

PlaceLabels ParsePlaceLabels(const std::string& text);

// Within this many metres of a bonfire the label is that bonfire's name.
constexpr float kBonfireLabelRadius = 40.0f;

// What to call where the player stands in block mapId: the nearest bonfire of that block when
// it is within kBonfireLabelRadius and has a name; otherwise, in a block holding several areas,
// the nearest bonfire's area; otherwise the block's own label. "" when labels know nothing of the block.
std::string PlaceName(const PlaceLabels& labels, const std::string& mapId, float x, float y, float z);

// ---------------------------------------------------------------------------------------------
// The minimap's look, from the [minimap] keys the launcher writes (Settings, Minimap; Core's
// MinimapSettings). Defaults are the look it had before these keys existed; a missing or bad
// value falls back to its default, numbers are clamped.
//   shape = square | circle            size = small | medium | large | xlarge, or pixels at 1080p
//   size_pct = 50..200 (of medium)     opacity = 20..100 (map and background; frame and arrow >= 60)
//   frame_color / arrow_color / background_color = RRGGBB
//   corner = top_right | top_left | bottom_right | bottom_left   margin_px = 0..200 at 1080p
//   zoom = 0.5..3.0 (screen pixels per map pixel)   rotate = north_up | player
//   show_label, show_frame, show_compass_n = 0 | 1
//   clear_game_hud = 1 | 0 (1: keep clear of the game's own HUD in that corner, HudInset)
//   game = dsr | ds2 | ds3 (not an ini key: the DLL adds the game it is in)
enum class Shape { Square, Circle };
enum class Corner { TopRight, TopLeft, BottomRight, BottomLeft };

struct Style {
    Shape shape = Shape::Square;
    int size = 240;  // pixels at 1080p (medium)
    int opacity = 100;
    uint32_t frameColor = 0xC9A55C;  // RRGGBB, the launcher's gold
    uint32_t arrowColor = 0xE8BE6E;
    uint32_t backgroundColor = 0x0C0A08;
    Corner corner = Corner::TopRight;
    int margin = 24;  // pixels at 1080p
    float zoom = 1.0f;
    bool rotateWithPlayer = false;
    bool showLabel = true;
    bool showFrame = true;
    bool showCompass = false;
    // Past the margin, away from the game's own HUD: insetX along the screen's side edge,
    // insetY along its top or bottom edge, both as fractions of the display height (HudInset).
    float insetX = 0, insetY = 0;

    bool Top() const { return corner == Corner::TopRight || corner == Corner::TopLeft; }
    bool Right() const { return corner == Corner::TopRight || corner == Corner::BottomRight; }
    // The corner's offsets in pixels from the screen edges for a display this high: margin plus inset.
    float OffsetX(float displayHeight) const { return (margin / 1080.0f + insetX) * displayHeight; }
    float OffsetY(float displayHeight) const { return (margin / 1080.0f + insetY) * displayHeight; }
};

// How far a corner has to move to clear the game's own HUD, as fractions of the display height
// (x: in from the side edge, y: in from the top or bottom edge), measured at 1080p 16:9.
// DS3 top left: under the HP/FP/stamina bars and portrait (they end at y 145, 2026-11-05 shot);
// bottom left: right of the quick-slot cross and Estus label (x 460); bottom right: above the
// souls counter (y 965). DSR and DS2 measured from 2026-11-05 shots (1440p and 720p).
// Top right is clear in all three. Unknown games: no inset.
void HudInset(const std::string& game, Corner corner, float& x, float& y);

// keys: [minimap] key -> value as written in the ini (missing keys are simply absent), plus
// "game" for the inset.
Style ParseStyle(const std::map<std::string, std::string>& keys);
// "c9a55c" or "#C9A55C" -> 0xC9A55C; false for anything else.
bool ParseHexColor(const std::string& text, uint32_t& out);

// The minimap's outline on screen, clockwise from the top: a square with rounded corners
// (radius round) or a circle, as a convex polygon of x,y pairs around (cx, cy), half-size half.
std::vector<float> ShapeOutline(Shape shape, float cx, float cy, float half, float round);
// Clips a convex polygon (x,y pairs) to the rectangle [x0,x1] x [y0,y1]; empty when nothing is left.
std::vector<float> ClipToRect(const std::vector<float>& poly, float x0, float y0, float x1, float y1);

}  // namespace minimap
}  // namespace autoboot
