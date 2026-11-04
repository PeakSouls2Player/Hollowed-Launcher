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
        "rotate = player\r\nshow_label = 0\r\nshow_frame = 1\r\nshow_compass_n = 1\r\n";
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
    if (g_failed) return 1;
    printf("minimap data: all checks passed\n");
    return 0;
}
