#include "minimap_data.h"

#include <cmath>
#include <cstdio>
#include <sstream>

namespace autoboot {
namespace minimap {

int BlockMap::PickFloor(float y) const {
    int best = -1;
    float bestDistance = 0;
    for (size_t i = 0; i < floors.size(); i++) {
        const Floor& f = floors[i];
        if (y >= f.minY - 2 && y <= f.maxY + 2) return static_cast<int>(i);
        float d = y < f.minY ? f.minY - y : y - f.maxY;
        if (best < 0 || d < bestDistance) best = static_cast<int>(i), bestDistance = d;
    }
    return best;
}

BlockMap ParseBlockMap(const std::string& text) {
    BlockMap m;
    std::istringstream lines(text);
    std::string line;
    while (std::getline(lines, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        std::istringstream f(line);
        std::string kind;
        f >> kind;
        if (kind == "map") {
            f >> m.mapId >> m.minX >> m.maxZ >> m.metresPerPixel >> m.width >> m.height;
            if (f.fail()) m.width = m.height = 0;
        } else if (kind == "floor") {
            Floor fl;
            f >> fl.index >> fl.minY >> fl.maxY;
            std::getline(f >> std::ws, fl.png);  // the rest of the line: a file name may hold spaces
            if (!f.fail() && !fl.png.empty()) m.floors.push_back(fl);
        }
    }
    // A map with one level has no floor lines; its image is <mapid>.png.
    if (m.floors.empty() && !m.mapId.empty()) {
        Floor only;
        only.minY = -1e9f;
        only.maxY = 1e9f;
        only.png = m.mapId + ".png";
        m.floors.push_back(only);
    }
    return m;
}

int PickBlock(const std::vector<BlockMap>& maps, float x, float y, float z) {
    int best = -1;
    bool bestBand = false;
    double bestArea = 0;
    for (size_t i = 0; i < maps.size(); i++) {
        const BlockMap& m = maps[i];
        if (!m.Valid()) continue;
        float px, py;
        m.ToPixel(x, z, px, py);
        if (px < 0 || py < 0 || px >= m.width || py >= m.height) continue;
        bool band = false;
        for (const Floor& f : m.floors) band = band || (y >= f.minY - 2 && y <= f.maxY + 2);
        double area = static_cast<double>(m.width) * m.height * m.metresPerPixel * m.metresPerPixel;
        if (best < 0 || (band && !bestBand) || (band == bestBand && area < bestArea)) {
            best = static_cast<int>(i);
            bestBand = band;
            bestArea = area;
        }
    }
    return best;
}

std::string MapIdFromDecimal(int id) {
    if (id <= 0) return {};
    char buf[16];
    snprintf(buf, sizeof(buf), "m%02d_%02d_%02d_%02d", id / 1000000 % 100, id / 10000 % 100, id / 100 % 100, id % 100);
    return buf;
}

std::string MapIdFromPacked(uint32_t id) {
    if (!id) return {};
    char buf[16];
    snprintf(buf, sizeof(buf), "m%02u_%02u_%02u_%02u", id >> 24, (id >> 16) & 0xFF, (id >> 8) & 0xFF, id & 0xFF);
    return buf;
}

}  // namespace minimap
}  // namespace autoboot
