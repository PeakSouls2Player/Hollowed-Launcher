// Tests the minimap file format without Windows: g++ -std=c++17 -Isrc test/minimap_data_test.cpp
// src/minimap_data.cpp -o /tmp/mdt && /tmp/mdt  (exit code 0 = pass)
#include <cmath>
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
    if (g_failed) return 1;
    printf("minimap data: all checks passed\n");
    return 0;
}
