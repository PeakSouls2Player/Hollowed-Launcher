#include "travel_tabs_draw.h"

#include <cfloat>
#include <utility>

#include "menu_style.h"
#include "overlay_model.h"

namespace autoboot {
namespace travel_tabs {

namespace {

GameId IdOf(const std::string& game) {
    return game == "dsr" ? GameId::Dsr : game == "ds2" ? GameId::Ds2 : GameId::Ds3;
}

void Centred(ImDrawList* dl, ImFont* font, float size, float x0, float x1, float cy, ImU32 col, const char* t) {
    ImVec2 ts = font->CalcTextSizeA(size, FLT_MAX, 0.0f, t);
    dl->AddText(font, size, ImVec2((x0 + x1 - ts.x) * 0.5f, cy - ts.y * 0.5f), col, t);
}

}  // namespace

void DrawTabs(ImDrawList* dl, const PageView& v, ImFont* font, float scale) {
    const float base = 30.0f * scale;  // the plate font's design size: 30 px at 1080 lines

    // The strip, in the host game's look: its header piece if the cache has one, else its panel.
    {
        const GameId g = v.host;
        const ImU32 text = plate::TextColor(g), dim = plate::DimColor(g), accent = plate::AccentColor(g);
        const float fs = base * 0.85f, small = base * 0.6f;
        const float stripH = fs * 1.8f, hintW = fs * 2.4f;
        // DS2's Travel list has its own header bar on the list's top edge ("The Far Fire", ds2-travel run 2026-11-05: our
        // strip covered it) and no tab row of its own, so the strip sits above the menu's frame (its bottom at 11% of the
        // screen height) with nothing drawn between. Elsewhere it sits on the list's top edge.
        const bool aboveFrame = g == GameId::Ds2 && v.display.y > 0;
        const float bottom = aboveFrame ? v.display.y * 0.110f : v.list0.y - 6 * scale;
        const ImVec2 s0(v.list0.x, bottom - stripH), s1(v.list1.x, bottom);
        const menu_style::Style* st = menu_style::Get(v.host == GameId::Dsr ? "dsr" : v.host == GameId::Ds2 ? "ds2" : "ds3");
        const menu_style::Sprite* header = st ? st->Find("header") : nullptr;
        // An opaque band from the strip down to the list: the game's own tab strip under ours (DS3's LB / RB row in its
        // Travel menu, cross-travel run 3) stays covered while the tabs show. Not over DS2's header.
        if (!aboveFrame)
            dl->AddRectFilled(s0, ImVec2(s1.x, v.list0.y), st && st->backdrop ? (st->backdrop | IM_COL32_A_MASK) : IM_COL32(0, 0, 0, 255));
        if (header) menu_style::Draw(dl, *header, s0, s1, scale);
        else plate::Panel(dl, g, s0, s1, scale);
        const float cy = (s0.y + s1.y) * 0.5f;
        Centred(dl, font, small, s0.x, s0.x + hintW, cy, dim, ("LB / " + v.prevKey).c_str());
        Centred(dl, font, small, s1.x - hintW, s1.x, cy, dim, ("RB / " + v.nextKey).c_str());
        const char* games[3] = {"dsr", "ds2", "ds3"};
        const float tabW = (s1.x - s0.x - hintW * 2) / 3;
        for (int i = 0; i < 3; i++) {
            float x0 = s0.x + hintW + tabW * i, x1 = x0 + tabW;
            bool on = v.page == games[i];
            if (on) dl->AddRectFilled(ImVec2(x0 + tabW * 0.25f, s1.y - 7 * scale), ImVec2(x1 - tabW * 0.25f, s1.y - 5 * scale), accent);
            Centred(dl, font, fs, x0, x1, cy, on ? text : dim, TabCaption(games[i]));
        }
    }
    if (v.native) return;  // the game's own list shows under the strip

    // Another game's page, in that game's look over the list area: title, areas, its lit bonfires, the hints.
    const GameId g = IdOf(v.page);
    const menu_style::Style* st = menu_style::Get(v.page);
    const ImU32 text = plate::TextColor(g), dim = plate::DimColor(g), accent = plate::AccentColor(g);
    const ImU32 headerCol = st && st->header ? st->header : text;
    const float k = scale;
    const ImVec2 l0 = v.list0;
    // Inside the screen with a margin (cross-travel run 3: at 1080p the page ran off the bottom); rows that do not fit
    // scroll with the selection.
    ImVec2 l1 = v.list1;
    if (v.display.y > 0 && l1.y > v.display.y - 24 * k) l1.y = v.display.y - 24 * k;
    if (v.display.x > 0 && l1.x > v.display.x - 24 * k) l1.x = v.display.x - 24 * k;
    // An opaque ground first: the host's own menu must not show through the page's translucent art (the style's
    // backdrop colour, made opaque, else black).
    dl->AddRectFilled(l0, l1, st && st->backdrop ? (st->backdrop | IM_COL32_A_MASK) : IM_COL32(0, 0, 0, 255));
    plate::Panel(dl, g, l0, l1, scale);
    // DSR's bronze rails down both sides of its page (the right one mirrored).
    if (const menu_style::Sprite* rail = st ? st->Find("rail") : nullptr) {
        float rw = rail->width * k * 0.5f, inset = 6 * k;
        menu_style::Sprite right = *rail;
        std::swap(right.uv[0], right.uv[2]);
        menu_style::Draw(dl, *rail, ImVec2(l0.x + inset, l0.y + inset), ImVec2(l0.x + inset + rw, l1.y - inset), k * 0.5f);
        menu_style::Draw(dl, right, ImVec2(l1.x - inset - rw, l0.y + inset), ImVec2(l1.x - inset, l1.y - inset), k * 0.5f);
    }
    // Inside the frame art's border (its 9-slice margins), at least the style's padding.
    const menu_style::Sprite* panelArt = st ? st->Find("panel") : nullptr;
    float pad = (st && st->paddingPx ? st->paddingPx : 28) * k;
    if (panelArt && panelArt->slice[0] * k + 8 * k > pad) pad = panelArt->slice[0] * k + 8 * k;
    if (const menu_style::Sprite* rail = st ? st->Find("rail") : nullptr)  // and clear of the rails
        if (rail->width * k * 0.5f + 14 * k > pad) pad = rail->width * k * 0.5f + 14 * k;
    const float rowFs = (st && st->fontPx ? st->fontPx : 26) * k, titleFs = (st && st->headerFontPx ? st->headerFontPx : 30) * k;
    const float rowH = (st && st->rowPx ? st->rowPx : 40) * k, areaH = (st && st->areaRowPx ? st->areaRowPx : 34) * k;
    const float smallFs = rowFs * 0.8f;
    float y = l0.y + pad;
    // DS2's frame carries a header band across its top margin: the title goes under it.
    if (g == GameId::Ds2 && panelArt && panelArt->slice[1] * k > y - l0.y) y = l0.y + panelArt->slice[1] * k;

    // A middle dot, not a dash: the font atlas holds Latin-1 only.
    std::string title = std::string("Travel \xC2\xB7 ") + overlay::GameShortTitle(v.page);
    if (const menu_style::Sprite* header = st ? st->Find("header") : nullptr)
        menu_style::Draw(dl, *header, ImVec2(l0.x + pad * 0.5f, y - titleFs * 0.25f), ImVec2(l1.x - pad * 0.5f, y + titleFs * 1.35f), k);
    dl->AddText(font, titleFs, ImVec2(l0.x + pad, y), headerCol, title.c_str());
    // DSR's bronze bar under the title.
    if (const menu_style::Sprite* bar = st ? st->Find("bar") : nullptr) {
        float by = y + titleFs * 1.3f, bh = bar->height * k * 0.5f;
        menu_style::Draw(dl, *bar, ImVec2(l0.x + pad * 0.6f, by), ImVec2(l1.x - pad * 0.6f, by + bh), k * 0.5f);
        y += bh;
    }
    y += titleFs * 1.8f;

    const float footH = smallFs * 2.2f;
    if (v.rows.empty()) {
        std::string none = std::string("No lit bonfires in ") + overlay::GameShortTitle(v.page) + " yet.";
        dl->AddText(font, rowFs, ImVec2(l0.x + pad, y), dim, none.c_str());
    } else {
        // Keep the selected bonfire in view.
        int sel = -1;
        for (size_t i = 0; i < v.rows.size(); i++)
            if (!v.rows[i].header && v.rows[i].id == v.selected) sel = static_cast<int>(i);
        const float bottom = l1.y - pad - footH;
        int first = 0;
        auto fits = [&](int from, int to) {
            float h = 0;
            for (int i = from; i <= to; i++) h += v.rows[i].header ? areaH : rowH;
            return y + h <= bottom;
        };
        while (sel >= 0 && first < sel && !fits(first, sel)) first++;
        const menu_style::Sprite* select = st ? st->Find("select") : nullptr;
        const float rowsTop = y;
        int last = first - 1;
        for (int i = first; i < static_cast<int>(v.rows.size()); i++) {
            const Row& r = v.rows[i];
            float h = r.header ? areaH : rowH;
            if (y + h > bottom) break;
            last = i;
            if (i == sel) {
                ImVec2 a(l0.x + pad * 0.6f, y), b(l1.x - pad * 0.6f, y + h);
                if (select && select->height > 30) {
                    menu_style::Draw(dl, *select, a, b, k);  // DS2's glowing bar behind the row
                } else {
                    dl->AddRectFilled(a, b, IM_COL32(255, 255, 255, 24));
                    if (select) menu_style::Draw(dl, *select, ImVec2(a.x, b.y - 5 * k), ImVec2(b.x, b.y), k * 0.5f);  // DS3's ember line
                    else dl->AddRectFilled(ImVec2(a.x, b.y - 2 * k), ImVec2(b.x, b.y), accent);
                }
            }
            float size = r.header ? smallFs : rowFs;
            float x = l0.x + pad + (r.header ? 0 : pad * 1.2f);
            dl->AddText(font, size, ImVec2(x, y + (h - size) * 0.5f), r.header ? dim : text, r.text.c_str());
            y += h;
        }
        // More rows above or below the ones shown: small arrows at the right edge.
        const float ax = l1.x - pad, as = 6 * k;
        if (first > 0)
            dl->AddTriangleFilled(ImVec2(ax - as, rowsTop + as * 1.5f), ImVec2(ax + as, rowsTop + as * 1.5f), ImVec2(ax, rowsTop), dim);
        if (last < static_cast<int>(v.rows.size()) - 1)
            dl->AddTriangleFilled(ImVec2(ax - as, bottom - as * 1.5f), ImVec2(ax + as, bottom - as * 1.5f), ImVec2(ax, bottom), dim);
    }
    dl->AddText(font, smallFs, ImVec2(l0.x + pad, l1.y - pad - smallFs * 1.2f), dim, "A / Enter  Travel      B / Esc  Back      LB / RB  Game");
}

}  // namespace travel_tabs
}  // namespace autoboot
