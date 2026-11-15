// Tests the minimap file format and look keys without Windows: g++ -std=c++17 -Isrc test/minimap_data_test.cpp
// src/minimap_data.cpp -o /tmp/mdt && /tmp/mdt  (exit code 0 = pass)
#include <algorithm>
#include <cmath>
#include <map>
#include <string>
#include <vector>
#include <cstdio>

#include "minimap_data.h"

using namespace autoboot::minimap;

static int g_failed = 0;
#define CHECK(x) do { if (!(x)) { printf("FAIL line %d: %s\n", __LINE__, #x); g_failed++; } } while (0)

int main() {
    BlockMap m = ParseBlockMap(
        "map m40_00_00_00 -120.5 300 0.5 800 600\r\n"
        "floor 0 -20 4 m40_00_00_00.f0.png\r\n"
        "floor 1 4.5 18 m40 upper.png\n"
        "comment ignored\n");
    CHECK(m.Valid());
    CHECK(m.mapId == "m40_00_00_00" && m.width == 800 && m.height == 600);
    CHECK(m.floors.size() == 2 && m.floors[1].png == "m40 upper.png");
    float px, py;
    m.ToPixel(-120.5f, 300, px, py);
    CHECK(px == 0 && py == 0);
    m.ToPixel(-20.5f, 250, px, py);
    CHECK(std::fabs(px - 200) < 1e-3 && std::fabs(py - 100) < 1e-3);
    CHECK(m.PickFloor(0) == 0);
    CHECK(m.PickFloor(5.5f) == 0);   // inside floor 0's +2 margin, which comes first
    CHECK(m.PickFloor(10) == 1);
    CHECK(m.PickFloor(100) == 1);    // above everything: nearest
    CHECK(m.PickFloor(-50) == 0);
    CHECK(!ParseBlockMap("map x 0 0 0 10 10\nfloor 0 0 1 a.png").Valid());  // 0 m per pixel
    BlockMap single = ParseBlockMap("map m31_00_00_00 0 0 1 10 10");      // one level: <mapid>.png
    CHECK(single.Valid() && single.floors.size() == 1 && single.floors[0].png == "m31_00_00_00.png");
    CHECK(single.PickFloor(-500) == 0 && single.PickFloor(500) == 0);
    CHECK(!ParseBlockMap("floor 0 0 1 a.png").Valid());                      // no map line
    // Picking the block from the position (DS3/DSR share one world frame).
    std::vector<BlockMap> maps = {
        ParseBlockMap("map big 0 1000 1 1000 1000\nfloor 0 -100 100 big.png"),
        ParseBlockMap("map small 100 900 1 200 200\nfloor 0 -100 100 small.png"),
        ParseBlockMap("map high 100 900 1 200 200\nfloor 0 200 300 high.png"),
    };
    CHECK(PickBlock(maps, 150, 0, 850) == 1);     // inside all three: band first, then smallest
    CHECK(PickBlock(maps, 150, 250, 850) == 2);   // only "high" has the band
    CHECK(PickBlock(maps, 500, 0, 100) == 0);     // only the big one holds it
    CHECK(PickBlock(maps, -5, 0, 100) == -1);     // outside everything
    CHECK(MapIdFromDecimal(30010000) == "m30_01_00_00");
    CHECK(MapIdFromDecimal(40000000) == "m40_00_00_00");
    CHECK(MapIdFromDecimal(0).empty());
    CHECK(MapIdFromPacked(0x0A020000) == "m10_02_00_00");
    CHECK(MapIdFromPacked(0x12010000) == "m18_01_00_00");
    CHECK(MapIdFromPacked(0).empty());

    // The look ([minimap] keys). No keys: the look it always had.
    Style d = ParseStyle({});
    CHECK(d.shape == Shape::Square && d.size == 240 && d.opacity == 100 && d.corner == Corner::TopRight);
    CHECK(d.frameColor == 0xC9A55C && d.arrowColor == 0xE8BE6E && d.backgroundColor == 0x0C0A08);
    CHECK(d.margin == 24 && d.zoom == 1.0f && !d.rotateWithPlayer && d.showLabel && d.showFrame && !d.showCompass);
    // What the launcher writes (Core's MinimapSettingsTests has the same text), read the way
    // GetPrivateProfileString would: spaces round the '=' trimmed.
    const char* written =
        "[minimap]\r\nenabled = 1\r\nshape = circle\r\nsize = large\r\nopacity = 70\r\nframe_color = 8fb8d8\r\n"
        "arrow_color = e8be6e\r\nbackground_color = 0c0a08\r\ncorner = bottom_left\r\nmargin_px = 24\r\nzoom = 1.5\r\n"
        "rotate = player\r\nshow_label = 0\r\nshow_frame = 1\r\nshow_compass_n = 1\r\nclear_game_hud = 0\r\n";
    std::map<std::string, std::string> keys;
    {
        std::string text = written, line;
        size_t at = 0;
        while (at < text.size()) {
            size_t end = text.find('\n', at);
            line = text.substr(at, end == std::string::npos ? std::string::npos : end - at);
            at = end == std::string::npos ? text.size() : end + 1;
            if (!line.empty() && line.back() == '\r') line.pop_back();
            size_t eq = line.find('=');
            if (eq == std::string::npos) continue;
            std::string k = line.substr(0, eq), v = line.substr(eq + 1);
            while (!k.empty() && k.back() == ' ') k.pop_back();
            while (!v.empty() && v.front() == ' ') v.erase(0, 1);
            keys[k] = v;
        }
    }
    Style w = ParseStyle(keys);
    CHECK(w.shape == Shape::Circle && w.size == 320 && w.opacity == 70 && w.frameColor == 0x8FB8D8);
    CHECK(w.corner == Corner::BottomLeft && !w.Top() && !w.Right() && w.zoom == 1.5f && w.rotateWithPlayer);
    CHECK(!w.showLabel && w.showFrame && w.showCompass);
    // Sizes by name, by percent of medium, and the older pixel form.
    CHECK(ParseStyle({{"size", "small"}}).size == 180 && ParseStyle({{"size", "XLarge"}}).size == 420);
    CHECK(ParseStyle({{"size", "300"}}).size == 300 && ParseStyle({{"size", "9000"}}).size == 240);
    CHECK(ParseStyle({{"size_pct", "150"}}).size == 360 && ParseStyle({{"size_pct", "500"}}).size == 480);
    CHECK(ParseStyle({{"size_pct", "10"}}).size == 120);
    // Clamped numbers, and bad values back to the default.
    CHECK(ParseStyle({{"opacity", "5"}}).opacity == 20 && ParseStyle({{"opacity", "250"}}).opacity == 100);
    CHECK(ParseStyle({{"opacity", "lots"}}).opacity == 100);
    CHECK(ParseStyle({{"zoom", "0.1"}}).zoom == 0.5f && ParseStyle({{"zoom", "9"}}).zoom == 3.0f);
    CHECK(ParseStyle({{"zoom", "-1"}}).zoom == 1.0f && ParseStyle({{"zoom", "2x"}}).zoom == 1.0f);
    CHECK(ParseStyle({{"margin_px", "-4"}}).margin == 0 && ParseStyle({{"margin_px", "999"}}).margin == 200);
    CHECK(ParseStyle({{"corner", "middle"}}).corner == Corner::TopRight);
    CHECK(ParseStyle({{"shape", "hexagon"}}).shape == Shape::Square);
    CHECK(ParseStyle({{"rotate", "north_up"}}).rotateWithPlayer == false);
    CHECK(ParseStyle({{"show_frame", "maybe"}}).showFrame && !ParseStyle({{"show_frame", "off"}}).showFrame);
    CHECK(ParseStyle({{"frame_color", "#AABBCC"}}).frameColor == 0xAABBCC);
    CHECK(ParseStyle({{"frame_color", "gold"}}).frameColor == 0xC9A55C);
    CHECK(ParseStyle({{"arrow_color", "12345"}}).arrowColor == 0xE8BE6E);
    uint32_t col = 0;
    CHECK(!ParseHexColor("", col) && !ParseHexColor("ggg000", col) && ParseHexColor(" 00ff00 ", col) && col == 0x00FF00);

    // The outline: a circle stays inside its radius, a square reaches its corners minus the rounding.
    std::vector<float> circle = ShapeOutline(Shape::Circle, 100, 100, 50, 50);
    CHECK(circle.size() == 128);
    bool onRim = true;
    for (size_t i = 0; i < circle.size(); i += 2)
        onRim = onRim && std::fabs(std::hypot(circle[i] - 100, circle[i + 1] - 100) - 50) < 1e-3f;
    CHECK(onRim && std::fabs(circle[1] - 50) < 1e-3f);  // starts at the top
    std::vector<float> square = ShapeOutline(Shape::Square, 0, 0, 10, 0);
    CHECK(square.size() == 8 && square[0] == 10 && square[1] == -10);
    // Clipping to the image: half the square off the left edge.
    std::vector<float> clipped = ClipToRect(square, 0, -100, 100, 100);
    float minX = 1e9f, maxX = -1e9f;
    for (size_t i = 0; i < clipped.size(); i += 2) minX = std::min(minX, clipped[i]), maxX = std::max(maxX, clipped[i]);
    CHECK(clipped.size() >= 8 && minX == 0 && maxX == 10);
    CHECK(ClipToRect(square, 50, 50, 60, 60).empty());  // wholly outside

    // Keeping clear of the game's own HUD. Top right: as it always was, in every game.
    for (const char* g : {"ds3", "dsr", "ds2"}) {
        Style tr = ParseStyle({{"game", g}});
        CHECK(tr.insetX == 0 && tr.insetY == 0 && tr.OffsetX(1080) == 24 && tr.OffsetY(1080) == 24);
    }
    // DS3 at 1080p (measured from the 2026-11-05 shot): top left starts under the HP/FP/stamina
    // bars (y 145), bottom left right of the quick-slot cross (x 460), bottom right ends above
    // the souls counter (y 965); the margin is added on top.
    Style tl = ParseStyle({{"game", "ds3"}, {"corner", "top_left"}});
    CHECK(tl.insetX == 0 && tl.OffsetY(1080) > 145 && tl.OffsetY(1080) < 175 && tl.OffsetX(1080) == 24);
    Style bl = ParseStyle({{"game", "ds3"}, {"corner", "bottom_left"}, {"size", "xlarge"}});
    CHECK(bl.insetY == 0 && bl.OffsetX(1080) > 460 && bl.OffsetX(1080) < 500);
    Style br = ParseStyle({{"game", "ds3"}, {"corner", "bottom_right"}, {"size", "xlarge"}});
    CHECK(br.insetX == 0 && 1080 - br.OffsetY(1080) < 965 && 1080 - br.OffsetY(1080) > 930);
    // It scales with the display height, and margin_px still adds on top.
    CHECK(std::fabs(tl.OffsetY(2160) - 2 * tl.OffsetY(1080)) < 1e-3f);
    Style tl40 = ParseStyle({{"game", "ds3"}, {"corner", "top_left"}, {"margin_px", "40"}});
    CHECK(std::fabs(tl40.OffsetY(1080) - tl.OffsetY(1080) - 16) < 1e-3f);
    // DSR and DS2 (measured from 2026-11-05 shots, as fractions of the height): the margin plus
    // the inset clears DSR's humanity counter (0.158), equipment cross (x 0.516) and souls counter
    // (0.120 from the bottom), and DS2's portrait (0.143), equipment slots (x 0.486) and souls (0.122).
    auto frac = [](const char* g, const char* c, bool x) {
        Style s = ParseStyle({{"game", g}, {"corner", c}});
        return (x ? s.OffsetX(1000) : s.OffsetY(1000)) / 1000;
    };
    CHECK(frac("dsr", "top_left", false) > 0.158f && frac("dsr", "bottom_left", true) > 0.516f);
    CHECK(frac("dsr", "bottom_right", false) > 0.120f);
    CHECK(frac("ds2", "top_left", false) > 0.143f && frac("ds2", "bottom_left", true) > 0.486f);
    CHECK(frac("ds2", "bottom_right", false) > 0.122f);
    // Every corner moves only one way; clear_game_hud = 0 and unknown games keep the plain margin.
    for (const char* g : {"dsr", "ds2"})
        for (const char* c : {"top_left", "bottom_left", "bottom_right"}) {
            Style s = ParseStyle({{"game", g}, {"corner", c}});
            CHECK((s.insetX == 0) != (s.insetY == 0) && s.insetX + s.insetY < 0.6f);
        }
    Style off = ParseStyle({{"game", "ds3"}, {"corner", "top_left"}, {"clear_game_hud", "0"}});
    CHECK(off.insetX == 0 && off.insetY == 0 && off.OffsetY(1080) == 24);
    CHECK(ParseStyle({{"game", "unknown"}, {"corner", "bottom_left"}}).insetX == 0);
    CHECK(ParseStyle({{"corner", "top_left"}}).insetY == 0);  // no game given

    // Place names (labels.txt, the launcher's MinimapLabels).
    PlaceLabels pl = ParsePlaceLabels(
        "# comment\r\n"
        "area\tm40_00_00_00\tFirelink Shrine & Cemetery of Ash\t1\r\n"
        "area\tm18_01_00_00\tUndead Asylum\t0\n"
        "area\tm30_00_00_00\tHigh Wall of Lothric\t0\n"
        "bonfire\tm40_00_00_00\t104.78\t-49.67\t507.24\tCemetery of Ash\tCemetery of Ash\n"
        "bonfire\tm40_00_00_00\t142.66\t-68.9\t594.84\t\tCemetery of Ash\n"
        "bonfire\tm40_00_00_00\t271.15\t-56.33\t605.75\tFirelink Shrine\tFirelink Shrine\n"
        "bonfire\tm30_00_00_00\t-88.9\t-48.58\t428.88\t\tConsumed King's Garden\n"
        "bonfire\tm30_00_00_00\t-19.24\t41.21\t-14.78\tHigh Wall of Lothric\tHigh Wall of Lothric\n"
        "bonfire\tm18_01_00_00\tbad\t1\t2\tX\tY\n");
    CHECK(pl.areas.size() == 3 && pl.bonfires.size() == 5);
    CHECK(PlaceName(pl, "m40_00_00_00", 270, -56, 600) == "Firelink Shrine");        // at a named bonfire
    CHECK(PlaceName(pl, "m40_00_00_00", 140, -68, 590) == "Cemetery of Ash");        // a boss bonfire: its area
    CHECK(PlaceName(pl, "m40_00_00_00", 250, -56, 700) == "Firelink Shrine");        // far, split block: nearest's area
    CHECK(PlaceName(pl, "m30_00_00_00", -80, -48, 300) == "High Wall of Lothric");   // far, one-area block: the block
    CHECK(PlaceName(pl, "m30_00_00_00", -85, -48, 420) == "Consumed King's Garden"); // near an area-only bonfire
    CHECK(PlaceName(pl, "m18_01_00_00", 0, 0, 0) == "Undead Asylum");                // no usable bonfire
    CHECK(PlaceName(pl, "m99_00_00_00", 0, 0, 0).empty());
    CHECK(PlaceName(pl, "", 0, 0, 0).empty());
    if (g_failed) return 1;
    printf("minimap data: all checks passed\n");
    return 0;
}
