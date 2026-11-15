#include "minimap_data.h"

#include <algorithm>
#include <cctype>
#include <cmath>
#include <cstdio>
#include <cstdlib>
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

static std::vector<std::string> SplitTabs(const std::string& line) {
    std::vector<std::string> out;
    size_t start = 0;
    for (;;) {
        size_t tab = line.find('\t', start);
        out.push_back(line.substr(start, tab == std::string::npos ? std::string::npos : tab - start));
        if (tab == std::string::npos) return out;
        start = tab + 1;
    }
}

static bool ParseFloat(const std::string& s, float& out) {
    if (s.empty()) return false;
    char* end = nullptr;
    out = std::strtof(s.c_str(), &end);
    return end && *end == 0 && std::isfinite(out);
}

PlaceLabels ParsePlaceLabels(const std::string& text) {
    PlaceLabels labels;
    std::istringstream lines(text);
    std::string line;
    while (std::getline(lines, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line.empty() || line[0] == '#') continue;
        auto f = SplitTabs(line);
        if (f[0] == "area" && f.size() >= 3 && !f[1].empty() && !f[2].empty()) {
            labels.areas[f[1]] = {f[2], f.size() >= 4 && f[3] == "1"};
        } else if (f[0] == "bonfire" && f.size() >= 7 && !f[1].empty()) {
            LabelBonfire b;
            b.mapId = f[1];
            if (!ParseFloat(f[2], b.x) || !ParseFloat(f[3], b.y) || !ParseFloat(f[4], b.z)) continue;
            b.name = f[5];
            b.area = f[6];
            if (!b.name.empty() || !b.area.empty()) labels.bonfires.push_back(b);
        }
    }
    return labels;
}

std::string PlaceName(const PlaceLabels& labels, const std::string& mapId, float x, float y, float z) {
    if (mapId.empty()) return {};
    const LabelBonfire* nearest = nullptr;
    float best = 0;
    for (const LabelBonfire& b : labels.bonfires) {
        if (b.mapId != mapId) continue;
        float dx = b.x - x, dy = b.y - y, dz = b.z - z;
        float d = std::sqrt(dx * dx + dy * dy + dz * dz);
        if (!nearest || d < best) nearest = &b, best = d;
    }
    auto area = labels.areas.find(mapId);
    bool split = area != labels.areas.end() && area->second.second;
    if (nearest && best <= kBonfireLabelRadius) {
        if (!nearest->name.empty()) return nearest->name;
        if (!nearest->area.empty()) return nearest->area;
    }
    if (nearest && (split || area == labels.areas.end()) && !nearest->area.empty()) return nearest->area;
    return area != labels.areas.end() ? area->second.first : std::string();
}

static std::string Trimmed(const std::string& text) {
    size_t a = text.find_first_not_of(" \t"), b = text.find_last_not_of(" \t");
    std::string s = a == std::string::npos ? std::string() : text.substr(a, b - a + 1);
    for (char& c : s) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    return s;
}

// A whole number or decimal; false for empty text or trailing junk.
static bool ParseNumber(const std::string& text, double& out) {
    std::string t = Trimmed(text);
    if (t.empty()) return false;
    char* end = nullptr;
    out = strtod(t.c_str(), &end);
    return end && *end == 0 && std::isfinite(out);
}

bool ParseHexColor(const std::string& text, uint32_t& out) {
    std::string t = Trimmed(text);
    if (!t.empty() && t[0] == '#') t.erase(0, 1);
    if (t.size() != 6) return false;
    for (char c : t)
        if (!std::isxdigit(static_cast<unsigned char>(c))) return false;
    out = static_cast<uint32_t>(strtoul(t.c_str(), nullptr, 16));
    return true;
}

Style ParseStyle(const std::map<std::string, std::string>& keys) {
    Style s;
    auto get = [&](const char* key, std::string& out) {
        auto it = keys.find(key);
        if (it == keys.end()) return false;
        out = Trimmed(it->second);
        return !out.empty();
    };
    auto flag = [&](const char* key, bool& out) {
        std::string v;
        if (!get(key, v)) return;
        if (v == "1" || v == "true" || v == "yes" || v == "on") out = true;
        else if (v == "0" || v == "false" || v == "no" || v == "off") out = false;
    };
    std::string v;
    double n = 0;
    uint32_t c = 0;
    if (get("shape", v)) s.shape = v == "circle" ? Shape::Circle : Shape::Square;
    if (get("size", v)) {
        if (v == "small") s.size = 180;
        else if (v == "medium") s.size = 240;
        else if (v == "large") s.size = 320;
        else if (v == "xlarge") s.size = 420;
        else if (ParseNumber(v, n) && n >= 80 && n <= 600) s.size = static_cast<int>(n);  // pixels, the older form
    }
    if (get("size_pct", v) && ParseNumber(v, n) && n > 0)
        s.size = static_cast<int>(std::lround(240 * std::min(200.0, std::max(50.0, n)) / 100));
    if (get("opacity", v) && ParseNumber(v, n)) s.opacity = static_cast<int>(std::min(100.0, std::max(20.0, n)));
    if (get("frame_color", v) && ParseHexColor(v, c)) s.frameColor = c;
    if (get("arrow_color", v) && ParseHexColor(v, c)) s.arrowColor = c;
    if (get("background_color", v) && ParseHexColor(v, c)) s.backgroundColor = c;
    if (get("corner", v)) {
        if (v == "top_left") s.corner = Corner::TopLeft;
        else if (v == "bottom_right") s.corner = Corner::BottomRight;
        else if (v == "bottom_left") s.corner = Corner::BottomLeft;
        else s.corner = Corner::TopRight;
    }
    if (get("margin_px", v) && ParseNumber(v, n)) s.margin = static_cast<int>(std::min(200.0, std::max(0.0, n)));
    if (get("zoom", v) && ParseNumber(v, n) && n > 0) s.zoom = static_cast<float>(std::min(3.0, std::max(0.5, n)));
    if (get("rotate", v)) s.rotateWithPlayer = v == "player";
    flag("show_label", s.showLabel);
    flag("show_frame", s.showFrame);
    flag("show_compass_n", s.showCompass);
    bool clear = true;
    flag("clear_game_hud", clear);
    std::string game;
    if (clear && get("game", game)) HudInset(game, s.corner, s.insetX, s.insetY);
    return s;
}

void HudInset(const std::string& game, Corner corner, float& x, float& y) {
    x = y = 0;
    if (corner == Corner::TopRight) return;
    if (game == "ds3") {
        if (corner == Corner::TopLeft) y = 0.125f;          // under the bars: 24 + 135 = 159 px at 1080p
        else if (corner == Corner::BottomLeft) x = 0.42f;   // right of the quick-slot cross: 24 + 454 = 478 px
        else y = 0.095f;                                     // above the souls counter: 1080 - 24 - 103 = 953 px
    } else if (game == "dsr") {  // measured from a 2560x1440 shot (2026-11-05), as fractions of the height
        if (corner == Corner::TopLeft) y = 0.15f;          // under the humanity counter (ends at 0.158)
        else if (corner == Corner::BottomLeft) x = 0.505f; // right of the equipment cross (ends at 0.516)
        else y = 0.11f;                                     // above the souls counter (0.120 from the bottom)
    } else if (game == "ds2") {  // measured from a 1280x720 shot (2026-11-05)
        if (corner == Corner::TopLeft) y = 0.135f;         // under the portrait (ends at 0.143)
        else if (corner == Corner::BottomLeft) x = 0.475f; // right of the equipment slots (end at 0.486)
        else y = 0.11f;                                     // above the souls counter (0.122 from the bottom)
    }
}

std::vector<float> ShapeOutline(Shape shape, float cx, float cy, float half, float round) {
    const float pi = 3.14159265f;
    std::vector<float> out;
    if (shape == Shape::Circle) {
        const int n = 64;
        for (int i = 0; i < n; i++) {
            float a = -pi / 2 + 2 * pi * i / n;
            out.push_back(cx + std::cos(a) * half);
            out.push_back(cy + std::sin(a) * half);
        }
        return out;
    }
    float r = std::max(0.0f, std::min(round, half));
    // Corner centres clockwise from the top right, each arc a quarter turn.
    const float corners[4][2] = {{cx + half - r, cy - half + r}, {cx + half - r, cy + half - r},
                                 {cx - half + r, cy + half - r}, {cx - half + r, cy - half + r}};
    const int steps = r > 0 ? 6 : 0;
    for (int k = 0; k < 4; k++) {
        float start = -pi / 2 + k * pi / 2;
        for (int i = 0; i <= steps; i++) {
            float a = start + (steps ? pi / 2 * i / steps : 0);
            out.push_back(corners[k][0] + std::cos(a) * r);
            out.push_back(corners[k][1] + std::sin(a) * r);
        }
    }
    return out;
}

std::vector<float> ClipToRect(const std::vector<float>& poly, float x0, float y0, float x1, float y1) {
    std::vector<float> cur = poly;
    // Sutherland-Hodgman, one rectangle edge at a time: left, right, top, bottom.
    for (int edge = 0; edge < 4 && !cur.empty(); edge++) {
        auto inside = [&](float x, float y) {
            return edge == 0 ? x >= x0 : edge == 1 ? x <= x1 : edge == 2 ? y >= y0 : y <= y1;
        };
        std::vector<float> next;
        size_t n = cur.size() / 2;
        for (size_t i = 0; i < n; i++) {
            float ax = cur[2 * i], ay = cur[2 * i + 1];
            float bx = cur[2 * ((i + 1) % n)], by = cur[2 * ((i + 1) % n) + 1];
            bool ain = inside(ax, ay), bin = inside(bx, by);
            if (ain) next.push_back(ax), next.push_back(ay);
            if (ain != bin) {
                float t = edge == 0   ? (x0 - ax) / (bx - ax)
                          : edge == 1 ? (x1 - ax) / (bx - ax)
                          : edge == 2 ? (y0 - ay) / (by - ay)
                                      : (y1 - ay) / (by - ay);
                next.push_back(ax + (bx - ax) * t);
                next.push_back(ay + (by - ay) * t);
            }
        }
        cur.swap(next);
    }
    if (cur.size() < 6) cur.clear();
    return cur;
}

}  // namespace minimap
}  // namespace autoboot
