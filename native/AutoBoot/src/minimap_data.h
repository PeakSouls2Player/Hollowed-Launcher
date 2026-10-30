#pragma once
#include <cstdint>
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

}  // namespace minimap
}  // namespace autoboot
