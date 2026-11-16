#include "native_ui.h"

#include <algorithm>
#include <atomic>
#include <cfloat>
#include <cstdio>
#include <cstring>

#include "entry_plate.h"
#include "game_font.h"
#include "inv_search_model.h"
#include "log.h"
#include "menu_style.h"

namespace autoboot {
namespace nativeui {
namespace {

namespace model = invsearch_model;

const char* Key(GameId g) { return g == GameId::Dsr ? "dsr" : g == GameId::Ds2 ? "ds2" : "ds3"; }

// Each game's key guide, measured on real frames (DS3 1920x1080, DSR 2560x1440, DS2 1276x716; 2026-11-13 runs):
//   line     the game font's line (cell) height of the guide's text on a 1080-line screen
//   fallback the EB Garamond size that comes closest to it
//   spacing  extra space after each letter (DS3 sets its text loose)
//   icon     a pad icon's height as a part of the line; key the same for a key cap
//   gap      the space between two entries, in line heights
struct Look {
    float line, fallback, spacing, icon, key, gap;
    float guideY, guideRight;
    unsigned text;
};

const Look& LookOf(GameId g) {
    static const Look ds3{36.5f, 29.0f, 0.6f, 0.80f, 0.80f, 0.42f, 0.9335f, 0.947f, 0xD2CCBE};
    static const Look dsr{38.5f, 30.0f, 0.0f, 0.90f, 0.98f, 0.28f, 0.9160f, 0.9215f, 0xEDE9E0};
    static const Look ds2{35.0f, 29.0f, 0.6f, 0.93f, 0.93f, 0.30f, 0.9080f, 0.700f, 0xE4E1D8};
    return g == GameId::Dsr ? dsr : g == GameId::Ds2 ? ds2 : ds3;
}

ImU32 Rgb(unsigned rgb, float a = 1.0f) {
    return IM_COL32((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF, static_cast<int>(a * 255.0f + 0.5f));
}
ImU32 Fade(ImU32 c, float a) {
    unsigned alpha = static_cast<unsigned>(((c >> IM_COL32_A_SHIFT) & 0xFF) * a + 0.5f);
    return (c & ~IM_COL32_A_MASK) | (alpha << IM_COL32_A_SHIFT);
}

std::atomic<bool> g_pad{false};
std::atomic<int> g_force{-1};
float g_entryAlpha = 1.0f;  // this frame's entries (SetEntryAlpha)
float g_rowRight = -1;  // the next guide entry's right end this frame (display pixels); < 0: not started
std::atomic<bool> g_helpLine{false};

const gamefont::Font* F(const Pen& pen) { return static_cast<const gamefont::Font*>(pen.font); }

// A key cap drawn in the game's colours, for games whose font has none: a dark box with a thin rim and the key's name.
float DrawnKey(ImDrawList* dl, const Pen& pen, float size, ImVec2 at, const char* text, float alpha, bool draw) {
    const float lh = LineHeight(pen, size), h = lh * 0.74f;
    const float ts = size * 0.72f;
    const float tw = TextWidth(pen, ts, text);
    const float w = std::max(h, tw + h * 0.5f);
    if (draw) {
        ImVec2 a(at.x, at.y - h * 0.5f), b(at.x + w, at.y + h * 0.5f);
        const ImU32 rim = Fade(Rgb(LookOf(pen.game).text, 0.75f), alpha);
        dl->AddRectFilled(a, b, IM_COL32(8, 7, 6, static_cast<int>(200 * alpha)), h * 0.12f);
        dl->AddRect(a, b, rim, h * 0.12f, 0, std::max(1.0f, pen.scale * 1.3f));
        Text(dl, pen, ts, ImVec2(at.x + (w - tw) * 0.5f, at.y), Fade(Rgb(LookOf(pen.game).text), alpha), text);
    }
    return w;
}

// A pad button drawn plainly (no cache): a ring with its letter.
float DrawnPad(ImDrawList* dl, const Pen& pen, float size, ImVec2 at, const char* letter, float alpha, bool draw) {
    const float d = LineHeight(pen, size) * 0.78f;
    if (draw) {
        ImVec2 c(at.x + d * 0.5f, at.y);
        dl->AddCircleFilled(c, d * 0.5f, IM_COL32(10, 9, 8, static_cast<int>(230 * alpha)), 24);
        dl->AddCircle(c, d * 0.5f, Fade(Rgb(LookOf(pen.game).text, 0.8f), alpha), 24, std::max(1.0f, pen.scale * 1.4f));
        const float ts = size * 0.66f, tw = TextWidth(pen, ts, letter);
        Text(dl, pen, ts, ImVec2(c.x - tw * 0.5f, c.y), Fade(Rgb(LookOf(pen.game).text), alpha), letter);
    }
    return d;
}

// The button or key of a prompt; returns its width. draw false: measure only.
float Button(ImDrawList* dl, const Pen& pen, const Prompt& p, bool pad, ImVec2 at, float size, float alpha, bool draw) {
    const Look& look = LookOf(pen.game);
    const float lh = LineHeight(pen, size);
    const ImU32 white = Fade(IM_COL32_WHITE, alpha);
    const char* name = pad ? p.padIcon : p.keyIcon;
    if (const gamefont::Font* f = F(pen)) {
        if (const gamefont::Glyph* g = name ? f->Icon(name) : nullptr) {
            const float h = lh * (pad ? look.icon : look.key);
            const float w = g->w * h / g->h;
            if (draw) gamefont::DrawGlyph(dl, *f, *g, ImVec2(at.x, at.y - h * 0.5f), h, white);
            return w;
        }
    }
    if (pad && name) {
        // DS3 keeps its guide icons as textures of their own (menu_style: kg_l3, kg_r3, kg_ok, kg_cancel).
        const menu_style::Style* st = menu_style::Get(Key(pen.game));
        char sprite[32];
        snprintf(sprite, sizeof(sprite), "kg_%s", name);
        if (const menu_style::Sprite* s = st ? st->Find(sprite) : nullptr) {
            const float h = lh * look.icon, w = h * s->width / s->height;
            if (draw) menu_style::Draw(dl, *s, ImVec2(at.x, at.y - h * 0.5f), ImVec2(at.x + w, at.y + h * 0.5f), 1.0f, white);
            return w;
        }
    }
    return pad ? DrawnPad(dl, pen, size, at, p.padText, alpha, draw) : DrawnKey(dl, pen, size, at, p.keyText, alpha, draw);
}

float PromptImpl(ImDrawList* dl, const Pen& pen, const Prompt& p, bool pad, ImVec2 at, float size, float alpha, bool draw) {
    float x = at.x;
    x += Button(dl, pen, p, pad, ImVec2(x, at.y), size, alpha, draw);
    if (pen.game == GameId::Ds3) x += LineHeight(pen, size) * 0.10f;  // DS3 sets its colon a little off the icon
    char label[96];
    snprintf(label, sizeof(label), ":%s", p.label);
    if (draw) Text(dl, pen, size, ImVec2(x, at.y), Fade(Rgb(LookOf(pen.game).text), alpha), label);
    x += TextWidth(pen, size, label);
    return x - at.x;
}

}  // namespace

void NotePad(bool connected, WORD buttons, SHORT lx, SHORT ly, SHORT rx, SHORT ry) {
    const int dz = 14000;
    if (connected && (buttons || lx > dz || lx < -dz || ly > dz || ly < -dz || rx > dz || rx < -dz || ry > dz || ry < -dz)) g_pad = true;
}
void NoteKeyboard() { g_pad = false; }
bool PadPrompts() {
    int f = g_force;
    return f >= 0 ? f == 1 : g_pad.load();
}
void ForcePrompts(int pad) { g_force = pad; }

Pen PenFor(GameId game, ImFont* fallback, float scale) {
    Pen p;
    p.game = game;
    p.font = gamefont::Get(Key(game));
    p.fallback = fallback ? fallback : ImGui::GetFont();
    p.scale = scale;
    return p;
}

float LineHeight(const Pen& pen, float size) { return LookOf(pen.game).line * size * pen.scale; }

float TextWidth(const Pen& pen, float size, const char* text) {
    const Look& look = LookOf(pen.game);
    if (const gamefont::Font* f = F(pen)) return gamefont::Width(*f, look.line * size * pen.scale, text, look.spacing * size * pen.scale);
    return pen.fallback->CalcTextSizeA(look.fallback * size * pen.scale, FLT_MAX, 0, text).x;
}

float Text(ImDrawList* dl, const Pen& pen, float size, ImVec2 at, ImU32 col, const char* text) {
    const Look& look = LookOf(pen.game);
    if (const gamefont::Font* f = F(pen)) {
        const float px = look.line * size * pen.scale;
        return gamefont::Draw(dl, *f, px, ImVec2(at.x, at.y - px * 0.5f), col, text, look.spacing * size * pen.scale);
    }
    const float px = look.fallback * size * pen.scale;
    ImVec2 s = pen.fallback->CalcTextSizeA(px, FLT_MAX, 0, text);
    dl->AddText(pen.fallback, px, ImVec2(at.x, at.y - s.y * 0.5f), col, text);
    return s.x;
}

ImU32 GuideColor(GameId game) { return Rgb(LookOf(game).text); }

float DrawButton(ImDrawList* dl, const Pen& pen, const Prompt& p, bool pad, ImVec2 at, float size, float alpha, bool draw) {
    return Button(dl, pen, p, pad, at, size, alpha, draw);
}

float PromptWidth(const Pen& pen, const Prompt& p, bool pad, float size) {
    return PromptImpl(nullptr, pen, p, pad, ImVec2(0, 0), size, 1, false);
}

float DrawPrompt(ImDrawList* dl, const Pen& pen, const Prompt& p, bool pad, ImVec2 at, float size, float alpha) {
    return PromptImpl(dl, pen, p, pad, at, size, alpha, true);
}

GuideLine ItemGuide(GameId game) { return {LookOf(game).guideY, LookOf(game).guideRight}; }

void BeginFrame() {
    g_rowRight = -1;
    g_entryAlpha = 1.0f;
}
void SetEntryAlpha(float alpha) { g_entryAlpha = alpha < 0 ? 0 : alpha > 1 ? 1 : alpha; }
void GuideOnHelpLine(bool on) { g_helpLine = on; }

ImVec4 GuideEntry(ImDrawList* dl, const Pen& pen, const Prompt& p, ImVec2 display) {
    const Look& look = LookOf(pen.game);
    const bool pad = PadPrompts();
    if (g_rowRight < 0) g_rowRight = display.x * look.guideRight;
    const float w = PromptWidth(pen, p, pad), lh = LineHeight(pen);
    // A long guide of the game's own (DS3's equipment lists) leaves no room on its line: the help line above it then.
    const float y = display.y * (g_helpLine && pen.game == GameId::Ds3 ? 0.9005f : look.guideY);
    const float x = g_rowRight - w;
    DrawPrompt(dl, pen, p, pad, ImVec2(x, y), 1.0f, g_entryAlpha);
    g_rowRight = x - lh * look.gap;
    return ImVec4(x, y - lh * 0.5f, x + w, y + lh * 0.5f);
}

ImVec4 LooseEntry(ImDrawList* dl, const Pen& pen, const Prompt& p, ImVec2 display, ImVec2 pos) {
    const bool pad = PadPrompts();
    const float w = PromptWidth(pen, p, pad), lh = LineHeight(pen);
    const float x = display.x * pos.x, y = display.y * pos.y;
    // A shade that fades out at both ends, as the games put under text that sits over the world.
    const float m = lh * 0.9f;
    const ImU32 dark = IM_COL32(0, 0, 0, static_cast<int>(150 * g_entryAlpha)), clear = IM_COL32(0, 0, 0, 0);
    ImVec2 a(x - m, y - lh * 0.62f), b(x + w + m, y + lh * 0.62f);
    dl->AddRectFilledMultiColor(a, ImVec2(x, b.y), clear, dark, dark, clear);
    dl->AddRectFilled(ImVec2(x, a.y), ImVec2(x + w, b.y), dark);
    dl->AddRectFilledMultiColor(ImVec2(x + w, a.y), b, dark, clear, clear, dark);
    DrawPrompt(dl, pen, p, pad, ImVec2(x, y), 1.0f, g_entryAlpha);
    return ImVec4(x, y - lh * 0.5f, x + w, y + lh * 0.5f);
}

void DrawSearchPage(ImDrawList* dl, const SearchView& v, ImFont* fallback) {
    const ImVec2 D = v.display;
    const float k = D.y / 1080.0f;
    const GameId g = v.game;
    const Look& look = LookOf(g);
    const Pen pen = PenFor(g, fallback, k);
    const menu_style::Style* st = menu_style::Get(Key(g));
    const ImU32 text = plate::TextColor(g), dim = plate::DimColor(g), accent = plate::AccentColor(g);
    const ImU32 headerCol = st && st->header ? st->header : text;
    const bool pad = v.padOrigin;
    ImVec2 l0 = v.l0, l1 = v.l1;
    if (l1.y > D.y - 12 * k) l1.y = D.y - 12 * k;

    // The game's own window: an opaque ground, its frame, DSR's rails.
    dl->AddRectFilled(l0, l1, st && st->backdrop ? (st->backdrop | IM_COL32_A_MASK) : IM_COL32(8, 7, 6, 255));
    plate::Panel(dl, g, l0, l1, k);
    const menu_style::Sprite* panelArt = st ? st->Find("panel") : nullptr;
    float padding = (st && st->paddingPx ? st->paddingPx : 26) * k;
    if (panelArt && panelArt->slice[0] * k + 8 * k > padding) padding = panelArt->slice[0] * k + 8 * k;
    if (const menu_style::Sprite* rail = st ? st->Find("rail") : nullptr) {
        float rw = rail->width * k * 0.5f, inset = 6 * k;
        menu_style::Sprite right = *rail;
        std::swap(right.uv[0], right.uv[2]);
        menu_style::Draw(dl, *rail, ImVec2(l0.x + inset, l0.y + inset), ImVec2(l0.x + inset + rw, l1.y - inset), k * 0.5f);
        menu_style::Draw(dl, right, ImVec2(l1.x - inset - rw, l0.y + inset), ImVec2(l1.x - inset, l1.y - inset), k * 0.5f);
        if (rw + 14 * k > padding) padding = rw + 14 * k;
    }
    // Sizes in the game's own terms: 1 is its key guide's text; its list rows and titles are a little larger.
    const float rowSize = g == GameId::Ds2 ? 1.0f : 1.0f, titleSize = g == GameId::Ds2 ? 1.12f : 1.1f, smallSize = 0.8f;
    const float lh = LineHeight(pen, rowSize);
    const float rowH = std::max((st && st->rowPx ? st->rowPx : 40) * k, lh * 1.12f);
    float y = l0.y + padding * 0.8f;
    if (g == GameId::Ds2 && panelArt && panelArt->slice[1] * k > y - l0.y) y = l0.y + panelArt->slice[1] * k;
    const float x0 = l0.x + padding, x1 = l1.x - padding;

    // Title row, as the games title a list: the name, the count at the right, a rule under it.
    const float titleH = LineHeight(pen, titleSize);
    if (const menu_style::Sprite* header = st ? st->Find("header") : nullptr)
        menu_style::Draw(dl, *header, ImVec2(l0.x + padding * 0.5f, y - titleH * 0.1f), ImVec2(l1.x - padding * 0.5f, y + titleH * 1.1f), k);
    Text(dl, pen, titleSize, ImVec2(x0, y + titleH * 0.5f), headerCol, "Search");
    char count[48];
    int named = 0;
    for (const auto& n : *v.names)
        if (!n.empty()) named++;
    if (v.query.empty() || v.replaceOnType) snprintf(count, sizeof(count), "%d", named);
    else snprintf(count, sizeof(count), "%d / %d", static_cast<int>(v.results->size()), named);
    Text(dl, pen, smallSize, ImVec2(x1 - TextWidth(pen, smallSize, count), y + titleH * 0.55f), dim, count);
    y += titleH * 1.2f;
    if (const menu_style::Sprite* bar = st ? st->Find("bar") : nullptr) {
        float bh = bar->height * k * 0.5f;
        menu_style::Draw(dl, *bar, ImVec2(l0.x + padding * 0.6f, y), ImVec2(l1.x - padding * 0.6f, y + bh), k * 0.5f);
        y += bh;
    } else if (g != GameId::Ds3 || !st || !st->Find("header")) {
        dl->AddLine(ImVec2(x0, y), ImVec2(x1, y), Fade(dim, 0.55f), std::max(1.0f, k));
    }
    y += lh * 0.35f;

    // The field: a sunken line of the list with the query (shown selected when typing replaces it) and a caret.
    const float fieldH = lh * 1.25f;
    ImVec2 f0(x0, y), f1(x1, y + fieldH);
    dl->AddRectFilled(f0, f1, IM_COL32(0, 0, 0, 150));
    dl->AddRect(f0, f1, Fade((v.boardFocus || !pad) ? accent : dim, 0.9f), 0, 0, std::max(1.0f, 1.2f * k));
    float tx = f0.x + lh * 0.4f;
    const float ty = (f0.y + f1.y) * 0.5f;
    if (v.query.empty()) {
        Text(dl, pen, rowSize, ImVec2(tx, ty), Fade(dim, 0.85f), pad ? "Enter a name with the letters below" : v.equips ? "Enter the name of an item to equip" : "Enter an item's name");
    } else {
        float qw = TextWidth(pen, rowSize, v.query.c_str());
        if (v.replaceOnType) dl->AddRectFilled(ImVec2(tx - 2 * k, ty - lh * 0.42f), ImVec2(tx + qw + 2 * k, ty + lh * 0.42f), Fade(accent, 0.45f));
        Text(dl, pen, rowSize, ImVec2(tx, ty), text, v.query.c_str());
        tx += qw;
    }
    if (!v.replaceOnType && v.caret) dl->AddRectFilled(ImVec2(tx + 2 * k, ty - lh * 0.36f), ImVec2(tx + 2 * k + std::max(1.5f, 1.5f * k), ty + lh * 0.36f), text);
    y = f1.y + lh * 0.3f;

    // The pad's letter board at the bottom, then the guide; the results fill what is between.
    const float guideH = LineHeight(pen, smallSize) * 1.5f;
    const auto& board = model::Board();
    const float keyH = lh * 1.12f;
    const float boardH = pad ? keyH * board.size() + lh * 0.5f : 0;
    const float resultsBottom = l1.y - padding * 0.7f - guideH - boardH;

    // Results: rows as the game's own list rows.
    const int n = static_cast<int>(v.results->size());
    int rows = std::max(1, static_cast<int>((resultsBottom - y) / rowH));
    int first = v.firstShown ? *v.firstShown : 0;
    if (v.selected < first) first = v.selected;
    if (v.selected >= first + rows) first = v.selected - rows + 1;
    if (first > std::max(0, n - rows)) first = std::max(0, n - rows);
    if (v.firstShown) *v.firstShown = first;
    const menu_style::Sprite* select = st ? st->Find("select") : nullptr;
    const float rowsTop = y;
    if (n == 0) Text(dl, pen, rowSize, ImVec2(x0, y + rowH * 0.5f), dim, named ? "No item by that name" : "No item names could be read");
    for (int r = 0; r < rows && first + r < n; r++) {
        int pos = first + r;
        int idx = (*v.results)[pos];
        ImVec2 a(l0.x + padding * 0.6f, y), b(l1.x - padding * 0.6f, y + rowH);
        bool on = pos == v.selected;
        if (on) {
            const float dimmed = v.boardFocus ? 0.5f : 1.0f;
            if (select && select->height > 30) {
                menu_style::Draw(dl, *select, a, b, k, Fade(IM_COL32_WHITE, dimmed));
            } else if (g == GameId::Dsr) {
                // DSR lights the selected row in burnt orange, edge to edge.
                dl->AddRectFilled(a, b, IM_COL32(112, 48, 16, static_cast<int>(235 * dimmed)));
            } else {
                // DS3: a warm glow that fades to the right, with its ember line under the row.
                const ImU32 warm = Fade(accent, 0.42f * dimmed), none = Fade(accent, 0.0f);
                dl->AddRectFilledMultiColor(a, b, warm, none, none, warm);
                if (select) menu_style::Draw(dl, *select, ImVec2(a.x, b.y - 5 * k), ImVec2(b.x, b.y), k * 0.5f);
                else dl->AddRectFilled(ImVec2(a.x, b.y - 2 * k), ImVec2(b.x, b.y), accent);
            }
        }
        Text(dl, pen, rowSize, ImVec2(x0, y + rowH * 0.5f), on ? text : Fade(text, 0.9f), (*v.names)[idx].c_str());
        y += rowH;
    }
    const float ax = x1 + padding * 0.35f, as = 6 * k;
    if (first > 0) dl->AddTriangleFilled(ImVec2(ax - as, rowsTop + as * 1.5f), ImVec2(ax + as, rowsTop + as * 1.5f), ImVec2(ax, rowsTop), dim);
    if (first + rows < n)
        dl->AddTriangleFilled(ImVec2(ax - as, resultsBottom - as * 1.5f), ImVec2(ax + as, resultsBottom - as * 1.5f), ImVec2(ax, resultsBottom), dim);

    // The letter board.
    if (pad) {
        float by = resultsBottom + lh * 0.35f;
        dl->AddLine(ImVec2(x0, by - lh * 0.18f), ImVec2(x1, by - lh * 0.18f), Fade(dim, 0.4f), 1.0f * k);
        for (int r = 0; r < static_cast<int>(board.size()); r++) {
            int cols = static_cast<int>(board[r].size());
            float kw = (x1 - x0) / cols;
            for (int c = 0; c < cols; c++) {
                const std::string& key = board[r][c];
                ImVec2 a(x0 + c * kw + 2 * k, by + r * keyH + 2 * k), b(x0 + (c + 1) * kw - 2 * k, by + (r + 1) * keyH - 2 * k);
                bool on = v.boardFocus && r == v.boardRow && c == v.boardCol;
                if (on && g == GameId::Dsr) dl->AddRectFilled(a, b, IM_COL32(112, 48, 16, 235));
                else if (on) dl->AddRectFilled(a, b, Fade(accent, 0.55f));
                else dl->AddRectFilled(a, b, IM_COL32(0, 0, 0, 110));
                dl->AddRect(a, b, on ? accent : Fade(dim, 0.35f));
                const char* label = key == model::kSpaceKey ? "Space" : key == model::kDeleteKey ? "Del" : key == model::kDoneKey ? "OK" : key.c_str();
                float ls = key.size() > 1 ? smallSize : rowSize;
                float lw = TextWidth(pen, ls, label);
                Text(dl, pen, ls, ImVec2((a.x + b.x - lw) * 0.5f, (a.y + b.y) * 0.5f), on ? text : Fade(text, 0.75f), label);
            }
        }
    }

    // The page's own key guide, as the games write theirs.
    static const Prompt kSelect{"ok", "A", "key_enter", "Enter", "Select"}, kBack{"cancel", "B", "key_esc", "Esc", "Back"},
        kType{"ok", "A", nullptr, "", "Enter letter"}, kDelete{"x", "X", nullptr, "", "Delete"}, kResults{"y", "Y", nullptr, "", "Results"},
        kLetters{"y", "Y", nullptr, "", "Letters"};
    static const Prompt kEquip{"ok", "A", "key_enter", "Enter", "Equip"};
    const Prompt* choose = v.equips ? &kEquip : &kSelect;
    const Prompt* guide[4];
    int guides = 0;
    if (!pad) {
        guide[guides++] = choose;
        guide[guides++] = &kBack;
    } else if (v.boardFocus) {
        guide[guides++] = &kType;
        guide[guides++] = &kDelete;
        guide[guides++] = &kResults;
        guide[guides++] = &kBack;
    } else {
        guide[guides++] = choose;
        guide[guides++] = &kLetters;
        guide[guides++] = &kDelete;
    }
    float gx = x0;
    const float gy = l1.y - padding * 0.7f - guideH * 0.7f;
    for (int i = 0; i < guides; i++) gx += DrawPrompt(dl, pen, *guide[i], pad, ImVec2(gx, gy), smallSize, 0.92f) + LineHeight(pen, smallSize) * look.gap;
}

}  // namespace nativeui
}  // namespace autoboot

#include <mmsystem.h>

namespace autoboot {
namespace nativeui {

void Play(GameId game, Sound sound) {
    // <menu_style_dir>/<game>/snd_move.wav, snd_decide.wav, snd_back.wav (MenuSoundCache); looked up once per sound.
    static std::wstring files[3][3];
    static bool looked[3][3] = {};
    const int g = game == GameId::Dsr ? 0 : game == GameId::Ds2 ? 1 : game == GameId::Ds3 ? 2 : -1;
    const int s = sound == Sound::Move ? 0 : sound == Sound::Decide ? 1 : 2;
    if (g < 0) return;
    if (!looked[g][s]) {
        looked[g][s] = true;
        const std::wstring& root = menu_style::Root();
        if (!root.empty()) {
            static const wchar_t* kNames[3] = {L"snd_move.wav", L"snd_decide.wav", L"snd_back.wav"};
            std::wstring file = root + L"/" + (g == 0 ? L"dsr" : g == 1 ? L"ds2" : L"ds3") + L"/" + kNames[s];
            if (GetFileAttributesW(file.c_str()) != INVALID_FILE_ATTRIBUTES) files[g][s] = file;
            Log("native_ui: sound %ls: %s", kNames[s], files[g][s].empty() ? "not in the cache (silent)" : "from the cache");
        }
    }
    if (files[g][s].empty()) return;
    PlaySoundW(files[g][s].c_str(), nullptr, SND_FILENAME | SND_ASYNC | SND_NODEFAULT);
}

}  // namespace nativeui
}  // namespace autoboot

namespace autoboot {
namespace nativeui {

float PresenceAlpha(Presence& p, bool present, bool closeInput, ULONGLONG now) {
    const ULONGLONG kIn = 90, kOut = 70, kBack = 420;
    if (!present) {
        p = Presence{};
        return 0.0f;
    }
    if (!p.was) {
        p.was = true;
        p.since = now;
        p.leaveAt = 0;
    }
    if (closeInput && !p.leaveAt) p.leaveAt = now;
    if (p.leaveAt) {
        ULONGLONG t = now - p.leaveAt;
        if (t < kOut) return 1.0f - static_cast<float>(t) / kOut;
        if (t < kBack) return 0.0f;
        // Still there well after the press: it did not close the menu (it closed a box over it). Back in.
        p.leaveAt = 0;
        p.since = now;
    }
    ULONGLONG t = now - p.since;
    return t >= kIn ? 1.0f : static_cast<float>(t) / kIn;
}

bool CloseInput(ULONGLONG now, bool gameHasFocus, WORD padButtons) {
    // One answer per frame for every caller: the edge is taken once.
    static ULONGLONG frame = 0;
    static bool edge = false, lastDown = false;
    if (frame == now && now) return edge;
    frame = now;
    bool down = (padButtons & 0x2010) != 0;  // B, START
    if (gameHasFocus)
        for (int vk : {static_cast<int>(VK_ESCAPE), static_cast<int>('Q'), static_cast<int>(VK_BACK)}) down = down || (GetAsyncKeyState(vk) & 0x8000) != 0;
    edge = down && !lastDown;
    lastDown = down;
    return edge;
}

}  // namespace nativeui
}  // namespace autoboot
