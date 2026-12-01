#include "travel_tabs_draw.h"

#include <windows.h>

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <map>
#include <cfloat>
#include <string>
#include <utility>
#include <vector>

#include "menu_style.h"
#include "native_ui.h"
#include "overlay_model.h"

namespace autoboot {
namespace travel_tabs {

namespace {

ImU32 Fade(ImU32 c, float a) {
    unsigned alpha = static_cast<unsigned>(((c >> IM_COL32_A_SHIFT) & 0xFF) * a + 0.5f);
    return (c & ~IM_COL32_A_MASK) | (alpha << IM_COL32_A_SHIFT);
}

// Where the pages go inside each game's own travel menu, as fractions of the screen, read off real frames of the three
// menus (DS3 1920x1080, DSR 2560x1440, DS2 2562x1440; scratch\launcher-open\real\final2, 2026-11-05 to 11-08). Another
// game's bonfires are written into the host's own list: the host's frame, title line and key guide stay as they are,
// and only what the list holds is replaced, in the host's own letters, row pitch and selection.
struct Layout {
    // The game tabs (Dark Souls | Dark Souls II | Dark Souls III between the menu's LB and RB), inside the menu's own
    // frame: the line they sit on, the span they are set in, how (0 from the left, 1 centred, 2 to the right) and their size.
    float pickY, pickX0, pickX1;
    int pickAlign;
    float pickSize;
    // What the list covers: the rectangle repainted in the menu's own ground colour.
    float x0, y0, x1, y1;
    unsigned ground;
    // The rows: the text's left end, the first row's top, the pitch, how many fit, the selection band's ends.
    float rowText, rowTop, rowPitch;
    int rows;
    float bandX0, bandX1;
    float rowSize;
    // The title line (the selected bonfire's area, DS3 / DS2; DSR's list has none): its left end and centre; < 0: none.
    float titleX, titleY, titleSize;
};

const Layout& LayoutOf(GameId g) {
    // DS3: "Travel" header at the top (the tabs go on it, after the title); the area's name with a rule under it, the game's own LB / RB area row, then the
    // list of bonfire names; the picture panel to the right.
    static const Layout ds3{0.0806f, 0.335f, 0.90f, 0, 0.92f, 0.1328f, 0.1296f, 0.5323f, 0.8720f, 0x181617,
                            0.2432f, 0.3222f, 0.0463f, 11, 0.2290f, 0.5220f, 1.0f, 0.2276f, 0.1556f, 1.0f};
    // DSR: a framed list of names, ruled between the rows; no title line. The tabs go in the frame's empty top band.
    static const Layout dsr{0.2090f, 0.1085f, 0.3760f, 1, 0.74f, 0.1035f, 0.2430f, 0.3795f, 0.7275f, 0x070605,
                            0.1100f, 0.2609f, 0.04232f, 11, 0.1085f, 0.3760f, 1.0f, -1, -1, 1.0f};
    // DS2: the blue title bar (the bonfire's name; the tabs go at its right end), the area bar under it, then the grid,
    // which the list replaces.
    static const Layout ds2{0.1735f, 0.40f, 0.7760f, 2, 0.80f, 0.1680f, 0.2420f, 0.7850f, 0.8170f, 0x0F0E0D,
                            0.1850f, 0.2520f, 0.0500f, 11, 0.1720f, 0.7810f, 1.05f, 0.1850f, 0.2224f, 1.05f};
    return g == GameId::Dsr ? dsr : g == GameId::Ds2 ? ds2 : ds3;
}

// The games by the names their own menus would use.
const char* Caption(const std::string& game) { return game == "dsr" ? "Dark Souls" : game == "ds2" ? "Dark Souls II" : "Dark Souls III"; }

// A game's Codex pictures by bonfire id: (the bonfire's picture, its area's), read once from the menu style cache's
// <game>/travel-pictures.tsv (UTF-8, tab separated; the launcher writes it from the Codex's cached wiki pictures).
using CodexPictures = std::map<int, std::pair<std::wstring, std::wstring>>;
const CodexPictures* CodexPicturesOf(const std::string& game) {
    static std::map<std::string, CodexPictures> loaded;
    static std::map<std::string, bool> tried;
    if (!tried[game]) {
        tried[game] = true;
        const std::wstring& root = menu_style::Root();
        if (!root.empty()) {
            std::wstring path = root + L"/" + std::wstring(game.begin(), game.end()) + L"/travel-pictures.tsv";
            if (FILE* f = _wfopen(path.c_str(), L"rb")) {
                auto wide = [](const std::string& s) {
                    int n = MultiByteToWideChar(CP_UTF8, 0, s.c_str(), static_cast<int>(s.size()), nullptr, 0);
                    std::wstring w(n > 0 ? n : 0, L'\0');
                    if (n > 0) MultiByteToWideChar(CP_UTF8, 0, s.c_str(), static_cast<int>(s.size()), &w[0], n);
                    return w;
                };
                char line[2048];
                CodexPictures map;
                while (fgets(line, sizeof(line), f)) {
                    std::string s(line);
                    while (!s.empty() && (s.back() == '\n' || s.back() == '\r')) s.pop_back();
                    size_t t1 = s.find('\t'), t2 = t1 == std::string::npos ? t1 : s.find('\t', t1 + 1);
                    if (t2 == std::string::npos) continue;
                    map[atoi(s.substr(0, t1).c_str())] = {wide(s.substr(t1 + 1, t2 - t1 - 1)), wide(s.substr(t2 + 1))};
                }
                fclose(f);
                loaded[game] = std::move(map);
            }
        }
    }
    auto it = loaded.find(game);
    return it == loaded.end() ? nullptr : &it->second;
}

ImU32 Rgb(unsigned rgb, float a = 1.0f) {
    return IM_COL32((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF, static_cast<int>(a * 255.0f + 0.5f));
}

}  // namespace

void DrawTabs(ImDrawList* dl, const PageView& v, ImFont* font, float scale) {
    const GameId g = v.host;
    const Layout& L = LayoutOf(g);
    const ImVec2 D = v.display.x > 0 ? v.display : ImGui::GetIO().DisplaySize;
    const nativeui::Pen pen = nativeui::PenFor(g, font, scale);
    const ImU32 text = nativeui::GuideColor(g);
    const float lh = nativeui::LineHeight(pen);
    const bool pad = nativeui::PadPrompts();
    const float k = scale;

    // ---- The game tabs, in the host's own letters with its own LB / RB (or the page keys' caps). Drawn last, over what
    // the page repaints of the menu's title lines.
    auto drawTabs = [&] {
        const float size = L.pickSize;
        const nativeui::Prompt prev{"lb", "LB", nullptr, v.prevKey.c_str(), ""}, next{"rb", "RB", nullptr, v.nextKey.c_str(), ""};
        const char* games[3] = {"dsr", "ds2", "ds3"};
        const float gap = lh * 0.55f;
        float w = nativeui::DrawButton(dl, pen, prev, pad, ImVec2(0, 0), size, 1, false) + gap;
        for (const char* game : games) w += nativeui::TextWidth(pen, size, Caption(game)) + gap;
        w += nativeui::DrawButton(dl, pen, next, pad, ImVec2(0, 0), size, 1, false);
        const float span0 = D.x * L.pickX0, span1 = D.x * L.pickX1;
        float x = L.pickAlign == 1 ? (span0 + span1 - w) * 0.5f : L.pickAlign == 2 ? span1 - w : span0;
        const float y = D.y * L.pickY;
        x += nativeui::DrawButton(dl, pen, prev, pad, ImVec2(x, y), size) + gap;
        for (const char* game : games) {
            const bool on = v.page == game;
            const char* title = Caption(game);
            const float tw = nativeui::Text(dl, pen, size, ImVec2(x, y), on ? text : Fade(text, 0.42f), title);
            // The open tab is marked as the games mark theirs: a short rule under it in the menu's own accent.
            if (on) dl->AddRectFilled(ImVec2(x, y + lh * size * 0.52f), ImVec2(x + tw, y + lh * size * 0.52f + std::max(1.5f, 2.0f * k)), plate::AccentColor(g));
            x += tw + gap;
        }
        nativeui::DrawButton(dl, pen, next, pad, ImVec2(x, y), size);
    };
    if (v.native) {  // the game's own list shows
        drawTabs();
        return;
    }

    // ---- Another game's bonfires, written into the host's own list.
    const ImVec2 c0(D.x * L.x0, D.y * L.y0), c1(D.x * L.x1, D.y * L.y1);
    dl->AddRectFilled(c0, c1, Rgb(L.ground));

    // The bonfires in order, each with its area (the header row before it).
    struct Fire {
        const Row* row;
        const std::string* area;
    };
    std::vector<Fire> fires;
    static const std::string kNoArea;
    const std::string* area = &kNoArea;
    int sel = -1;
    for (const Row& r : v.rows) {
        if (r.header) {
            area = &r.text;
            continue;
        }
        if (r.id == v.selected) sel = static_cast<int>(fires.size());
        fires.push_back({&r, area});
    }
    const std::string pageTitle = Caption(v.page);
    const std::string& selArea = sel >= 0 ? *fires[sel].area : pageTitle;
    const std::string selName = sel >= 0 ? fires[sel].row->text : pageTitle;

    if (g == GameId::Ds2) {
        // DS2's own travel page: the bonfire's name on the blue title bar, the area on the bar under it, a grid of area
        // pictures (4 x 3), and along the bottom the bonfires of the selected area, each with its picture. Another
        // game's areas and bonfires go into the same places, with that game's pictures (the launcher's bonfire art).
        struct Area {
            const std::string* name;
            std::vector<int> fires;  // indexes into fires
        };
        std::vector<Area> areas;
        for (int i = 0; i < static_cast<int>(fires.size()); i++) {
            if (areas.empty() || *areas.back().name != *fires[i].area) areas.push_back({fires[i].area, {}});
            areas.back().fires.push_back(i);
        }
        int selAreaIx = 0;
        for (int a = 0; a < static_cast<int>(areas.size()); a++)
            for (int f : areas[a].fires)
                if (f == sel) selAreaIx = a;
        // The Codex's pictures (travel-pictures.tsv, MenuPictureCache): the area's on the area tiles, the bonfire's along the
        // bottom; the launcher's bonfire art where the Codex has none cached.
        auto picture = [&](int fire, bool areaPicture) -> ID3D11ShaderResourceView* {
            if (fire < 0) return nullptr;
            const int id = fires[fire].row->id;
            if (const CodexPictures* codex = CodexPicturesOf(v.page)) {
                auto it = codex->find(id);
                if (it != codex->end()) {
                    const std::wstring& path = areaPicture && !it->second.second.empty() ? it->second.second : it->second.first;
                    if (!path.empty())
                        if (ID3D11ShaderResourceView* pic = menu_style::Picture(path)) return pic;
                }
            }
            if (v.artDir.empty()) return nullptr;
            std::wstring game(v.page.begin(), v.page.end());
            return menu_style::Picture(v.artDir + L"/" + game + L"/" + std::to_wstring(id) + L".jpg");
        };
        auto tile = [&](ImVec2 a, ImVec2 b, ID3D11ShaderResourceView* pic, bool on, const char* label) {
            dl->AddRectFilled(a, b, Rgb(0x1B1A19));
            if (pic) {
                // Cropped to the tile's shape from the picture's middle (the pictures are wider than the tiles).
                const float tileAspect = (b.x - a.x) / (b.y - a.y), picAspect = 16.0f / 9.0f;
                float u0 = 0, u1 = 1, v0 = 0, v1 = 1;
                if (tileAspect < picAspect) { float keep = tileAspect / picAspect; u0 = (1 - keep) * 0.5f; u1 = 1 - u0; }
                else { float keep = picAspect / tileAspect; v0 = (1 - keep) * 0.5f; v1 = 1 - v0; }
                dl->AddImage(reinterpret_cast<ImTextureID>(pic), a, b, ImVec2(u0, v0), ImVec2(u1, v1), on ? IM_COL32_WHITE : IM_COL32(150, 150, 150, 255));
            } else if (label) {
                nativeui::Text(dl, pen, 0.8f, ImVec2(a.x + lh * 0.3f, (a.y + b.y) * 0.5f), Fade(text, on ? 1.0f : 0.6f), label);
            }
            // DS2's frame on every tile; the selected one in its pale gold, as the game marks it.
            dl->AddRect(a, b, on ? Rgb(0xE9D7A6) : Rgb(0x3A3734), 0, 0, on ? std::max(2.0f, 2.5f * k) : std::max(1.0f, k));
        };
        // The title and area bars.
        const ImVec2 t0(D.x * 0.1722f, D.y * 0.1575f), t1(D.x * 0.7805f, D.y * 0.1895f);
        dl->AddRectFilledMultiColor(t0, t1, Rgb(0x25404F), Rgb(0x25404F), Rgb(0x101D27), Rgb(0x101D27));
        nativeui::Text(dl, pen, 1.25f, ImVec2(D.x * 0.1775f, (t0.y + t1.y) * 0.5f), Rgb(0xECE9E0), selName.c_str());
        const ImVec2 a0(D.x * 0.1735f, D.y * 0.2075f), a1(D.x * 0.7795f, D.y * 0.2375f);
        dl->AddRectFilled(a0, a1, Rgb(0x0C1014));
        nativeui::Text(dl, pen, 1.05f, ImVec2(D.x * 0.1850f, D.y * 0.2224f), Rgb(0xDAD7CE), selArea.c_str());
        // The area grid: 4 x 3 tiles, paged by threes of rows as the selection moves.
        const float gx = D.x * 0.1825f, gy = D.y * 0.2470f, tw = D.x * 0.1400f, th = D.y * 0.1370f, px = D.x * 0.1490f, py = D.y * 0.1510f;
        const int firstArea = (selAreaIx / 12) * 12;
        if (fires.empty()) {
            std::string none = std::string("No lit bonfires in ") + pageTitle + " yet";
            nativeui::Text(dl, pen, 1.0f, ImVec2(gx, gy + th * 0.5f), Fade(text, 0.6f), none.c_str());
        }
        for (int i = 0; i < 12; i++) {
            const int a = firstArea + i;
            ImVec2 p0(gx + (i % 4) * px, gy + (i / 4) * py), p1(p0.x + tw, p0.y + th);
            if (a >= static_cast<int>(areas.size())) {
                dl->AddRectFilled(p0, p1, Rgb(0x1B1A19));
                dl->AddRect(p0, p1, Rgb(0x2E2C2A), 0, 0, std::max(1.0f, k));
                continue;
            }
            tile(p0, p1, picture(areas[a].fires.front(), true), a == selAreaIx, areas[a].name->c_str());
        }
        // The bottom row: the selected area's bonfires, with their pictures and the selected one framed.
        const float bx = D.x * 0.1810f, by = D.y * 0.6980f, bw = D.x * 0.1130f, bh = D.y * 0.1120f, bp = D.x * 0.1185f;
        if (!areas.empty()) {
            const auto& list = areas[selAreaIx].fires;
            int firstFire = 0;
            for (int j = 0; j < static_cast<int>(list.size()); j++)
                if (list[j] == sel && j >= 5) firstFire = j - 4;
            for (int j = 0; j < 5; j++) {
                ImVec2 p0(bx + j * bp, by), p1(p0.x + bw, by + bh);
                const int at = firstFire + j;
                if (at >= static_cast<int>(list.size())) {
                    dl->AddRectFilled(p0, p1, Rgb(0x1B1A19));
                    dl->AddRect(p0, p1, Rgb(0x2E2C2A), 0, 0, std::max(1.0f, k));
                    continue;
                }
                tile(p0, p1, picture(list[at], false), list[at] == sel, fires[list[at]].row->text.c_str());
            }
        }
        drawTabs();
        return;
    }
    if (g == GameId::Ds3) {
        // The area's name with the game's rule under it, where DS3 writes its own area.
        const float ty = D.y * L.titleY;
        nativeui::Text(dl, pen, L.titleSize, ImVec2(D.x * L.titleX, ty), Rgb(0xC8BE9E), selArea.c_str());
        dl->AddLine(ImVec2(D.x * L.titleX, ty + lh * 0.55f), ImVec2(c1.x - 8 * k, ty + lh * 0.55f), Rgb(0x6E5F41), std::max(1.0f, k));
        // DS3 shows the selected bonfire's picture to the right of its list: the selected bonfire's Codex picture here
        // (the launcher's bonfire art where the Codex has none), else the page's game.
        const ImVec2 p0(D.x * 0.5333f, D.y * 0.3287f), p1(D.x * 0.7568f, D.y * 0.5741f);
        dl->AddRectFilled(p0, p1, Rgb(0x0B0A09));
        ID3D11ShaderResourceView* pic = nullptr;
        if (sel >= 0) {
            const int id = fires[sel].row->id;
            if (const CodexPictures* codex = CodexPicturesOf(v.page)) {
                auto it = codex->find(id);
                if (it != codex->end() && !it->second.first.empty()) pic = menu_style::Picture(it->second.first);
            }
            if (!pic && !v.artDir.empty())
                pic = menu_style::Picture(v.artDir + L"/" + std::wstring(v.page.begin(), v.page.end()) + L"/" + std::to_wstring(id) + L".jpg");
        }
        if (pic) {
            const float boxAspect = (p1.x - p0.x) / (p1.y - p0.y), picAspect = 16.0f / 9.0f;
            float u0 = 0, u1 = 1, v0 = 0, v1 = 1;
            if (boxAspect < picAspect) { float keep = boxAspect / picAspect; u0 = (1 - keep) * 0.5f; u1 = 1 - u0; }
            else { float keep = picAspect / boxAspect; v0 = (1 - keep) * 0.5f; v1 = 1 - v0; }
            dl->AddImage(reinterpret_cast<ImTextureID>(pic), p0, p1, ImVec2(u0, v0), ImVec2(u1, v1));
        } else {
            const float tw = nativeui::TextWidth(pen, 1.25f, pageTitle.c_str());
            nativeui::Text(dl, pen, 1.25f, ImVec2((p0.x + p1.x - tw) * 0.5f, (p0.y + p1.y) * 0.5f), Rgb(0xC8BE9E), pageTitle.c_str());
        }
        dl->AddRect(p0, p1, Rgb(0x6E5F41, 0.8f), 0, 0, std::max(1.0f, k));
    } else if (g == GameId::Ds2) {
        // DS2's blue title bar carries the bonfire's name and the bar under it the area: both repainted with ours.
        const ImVec2 t0(D.x * 0.1722f, D.y * 0.1575f), t1(D.x * 0.7805f, D.y * 0.1895f);
        dl->AddRectFilledMultiColor(t0, t1, Rgb(0x25404F), Rgb(0x25404F), Rgb(0x101D27), Rgb(0x101D27));
        nativeui::Text(dl, pen, 1.25f, ImVec2(D.x * 0.1775f, (t0.y + t1.y) * 0.5f), Rgb(0xECE9E0), selName.c_str());
        const ImVec2 a0(D.x * 0.1735f, D.y * 0.2075f), a1(D.x * 0.7795f, D.y * 0.2375f);
        dl->AddRectFilled(a0, a1, Rgb(0x0C1014));
        nativeui::Text(dl, pen, L.titleSize, ImVec2(D.x * L.titleX, D.y * L.titleY), Rgb(0xDAD7CE), selArea.c_str());
    }

    drawTabs();

    const float pitch = D.y * L.rowPitch, top = D.y * L.rowTop;
    const float bx0 = D.x * L.bandX0, bx1 = D.x * L.bandX1, tx = D.x * L.rowText;
    if (g == GameId::Dsr) {
        // DSR rules its list between the rows.
        for (int i = 0; i <= L.rows; i++) {
            float y = top + pitch * i;
            if (y > c1.y) break;
            dl->AddLine(ImVec2(bx0, y), ImVec2(bx1, y), Rgb(0x3A220E), std::max(1.0f, 1.3f * k));
        }
    }
    if (fires.empty()) {
        std::string none = std::string("No lit bonfires in ") + pageTitle + " yet";
        nativeui::Text(dl, pen, L.rowSize, ImVec2(tx, top + pitch * 0.5f), Fade(text, 0.6f), none.c_str());
        return;
    }
    // The selected bonfire stays in view.
    int first = 0;
    if (sel >= L.rows) first = sel - L.rows + 1;
    const menu_style::Style* st = menu_style::Get(g == GameId::Dsr ? "dsr" : g == GameId::Ds2 ? "ds2" : "ds3");
    const menu_style::Sprite* select = st ? st->Find("select") : nullptr;
    for (int i = 0; i < L.rows && first + i < static_cast<int>(fires.size()); i++) {
        const int at = first + i;
        const float y0 = top + pitch * i, y1 = y0 + pitch;
        if (at == sel) {
            ImVec2 a(bx0, y0 + 1 * k), b(bx1, y1 - 1 * k);
            if (g == GameId::Dsr) {
                dl->AddRectFilled(a, b, IM_COL32(112, 48, 16, 240));  // DSR's burnt orange, edge to edge
            } else if (g == GameId::Ds2 && select) {
                menu_style::Draw(dl, *select, a, b, k);                // DS2's glowing bar
            } else {
                // DS3: a warm glow that fades to the right, its ember line under the row.
                const ImU32 warm = IM_COL32(232, 118, 42, 96), none = IM_COL32(232, 118, 42, 0);
                dl->AddRectFilledMultiColor(a, b, warm, none, none, warm);
                if (select) menu_style::Draw(dl, *select, ImVec2(a.x, b.y - 5 * k), ImVec2(b.x, b.y), k * 0.5f);
            }
        }
        nativeui::Text(dl, pen, L.rowSize, ImVec2(tx, (y0 + y1) * 0.5f), at == sel ? text : Fade(text, 0.88f),
                       fires[at].row->text.c_str());
        // DSR's list has no title line: the area sits at the row's right end, small.
        if (g == GameId::Dsr && !fires[at].area->empty() && *fires[at].area != fires[at].row->text) {
            const float aw = nativeui::TextWidth(pen, 0.72f, fires[at].area->c_str());
            if (tx + nativeui::TextWidth(pen, L.rowSize, fires[at].row->text.c_str()) + lh * 0.8f > bx1 - aw - lh * 0.25f) continue;
            nativeui::Text(dl, pen, 0.72f, ImVec2(bx1 - aw - lh * 0.25f, (y0 + y1) * 0.5f), Fade(text, 0.5f), fires[at].area->c_str());
        }
    }
    // More above or below: the small arrows DSR and DS2 put at their lists' edge.
    const float ax = bx1 + 10 * k, as = 6 * k;
    if (first > 0) dl->AddTriangleFilled(ImVec2(ax - as, top + as * 1.5f), ImVec2(ax + as, top + as * 1.5f), ImVec2(ax, top), Fade(text, 0.7f));
    if (first + L.rows < static_cast<int>(fires.size())) {
        const float by = top + pitch * L.rows;
        dl->AddTriangleFilled(ImVec2(ax - as, by - as * 1.5f), ImVec2(ax + as, by - as * 1.5f), ImVec2(ax, by), Fade(text, 0.7f));
    }
}

}  // namespace travel_tabs
}  // namespace autoboot
