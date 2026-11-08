#include "entry_plate.h"

#include <cfloat>
#include <cstring>

#include "entry_sun.h"
#include "menu_style.h"

namespace autoboot {
namespace plate {

namespace {

ImU32 Rgba(int r, int g, int b, float a = 1.0f) { return IM_COL32(r, g, b, static_cast<int>(a * 255.0f + 0.5f)); }

// One look per game, read off the real menus (frames in scratch\launcher-open\real\final, 2026-11-03/04).
struct Look {
    // DS3: the top menu's dark translucent panel with a thin double frame in dull bronze, an ember line under the
    //      selection, off-white serif. DSR: the start tab's flat dark-brown box, no frame, bright serif, outlined
    //      button letters. DS2: the menu's bronze-rimmed medallions on a dark ground, serif with a drop shadow.
    enum Kind { Ds3, Dsr, Ds2 } kind;
    ImU32 fill, frameOuter, frameInner, text, glyphRim, glyphText, keyRim;
    float rounding;  // 0: square; < 0: a capsule (half the height)
};

Look LookFor(GameId game) {
    switch (game) {
        case GameId::Dsr:
            return {Look::Dsr, Rgba(22, 18, 12, 0.84f), 0, 0, Rgba(238, 232, 218), Rgba(214, 208, 196),
                    Rgba(238, 232, 218), Rgba(170, 162, 148), 0.0f};
        case GameId::Ds2:
            return {Look::Ds2, Rgba(16, 13, 10, 0.86f), Rgba(132, 106, 70), Rgba(58, 46, 32), Rgba(236, 228, 214),
                    Rgba(196, 184, 160), Rgba(232, 222, 204), Rgba(150, 132, 104), -1.0f};
        default:
            return {Look::Ds3, Rgba(14, 12, 10, 0.80f), Rgba(124, 106, 80, 0.95f), Rgba(70, 58, 44, 0.95f),
                    Rgba(224, 216, 200), Rgba(150, 140, 120), Rgba(230, 222, 206), Rgba(150, 140, 120), 0.0f};
    }
}

// The ground and frame of a plate or panel.
void Ground(ImDrawList* dl, const Look& look, ImVec2 p0, ImVec2 p1, float rounding, float scale) {
    if (look.kind == Look::Dsr) {
        dl->AddRectFilled(ImVec2(p0.x - 1, p0.y - 1), ImVec2(p1.x + 1, p1.y + 1), Rgba(22, 18, 12, 0.35f));  // soft edge
        dl->AddRectFilled(p0, p1, look.fill);
        return;
    }
    dl->AddRectFilled(p0, p1, look.fill, rounding);
    float t = look.kind == Look::Ds2 ? 2.0f * scale : 1.0f;
    dl->AddRect(p0, p1, look.frameOuter, rounding, 0, t);
    float in = 3.0f * scale;
    dl->AddRect(ImVec2(p0.x + in, p0.y + in), ImVec2(p1.x - in, p1.y - in), look.frameInner, rounding > 0 ? rounding - in : 0.0f,
                0, 1.0f);
}

const char* Key(GameId game) { return game == GameId::Dsr ? "dsr" : game == GameId::Ds2 ? "ds2" : "ds3"; }

// The game's own menu art for a plate or panel, when the cache has it: the frame over p0..p1, and the game's rule along
// the bottom (DS3 the ember line under its selection, DSR its bronze rule, DS2 its small trim). False: no frame art.
bool ArtGround(ImDrawList* dl, GameId game, ImVec2 p0, ImVec2 p1, float scale, bool rule) {
    const menu_style::Style* st = menu_style::Get(Key(game));
    const menu_style::Sprite* panel = st ? st->Find("panel") : nullptr;
    if (!panel) return false;
    menu_style::Draw(dl, *panel, p0, p1, scale);
    if (!rule) return true;
    float w = p1.x - p0.x;
    if (game == GameId::Ds2) {
        if (const auto* trim = st->Find("trim")) {
            float tw = trim->width * scale * 0.8f, th = trim->height * scale * 0.8f, cx = (p0.x + p1.x) * 0.5f;
            menu_style::Draw(dl, *trim, ImVec2(cx - tw * 0.5f, p1.y - th * 0.55f), ImVec2(cx + tw * 0.5f, p1.y + th * 0.45f), scale);
        }
    } else if (const auto* line = st->Find(game == GameId::Dsr ? "bar" : "select")) {
        float th = (game == GameId::Dsr ? 5.0f : 4.0f) * scale;
        menu_style::Draw(dl, *line, ImVec2(p0.x + w * 0.04f, p1.y - th - 2 * scale), ImVec2(p1.x - w * 0.04f, p1.y - 2 * scale), scale * 0.5f);
    }
    return true;
}

ImU32 ArtText(GameId game, ImU32 fallback) {
    const menu_style::Style* st = menu_style::Get(Key(game));
    return st && st->text ? st->text : fallback;
}

}  // namespace

Anchor DefaultAnchor(GameId game) {
    switch (game) {
        case GameId::Dsr: return {0.654f, 0.245f, 0.0f, 0.0f};
        // DS2: to the right of the start menu's icon row (LB ... RB, top left), centred on the row: Michael, 2026-11-08
        // ("i want it to the right of the start menu now below"). The row ends at 0.404 of the width, its centre at
        // 0.101 of the height (16:9 frames, 2562x1440).
        case GameId::Ds2: return {0.415f, 0.101f, 0.0f, 0.5f};
        default: return {0.159f, 0.428f, 0.0f, 1.0f};
    }
}

void Panel(ImDrawList* dl, GameId game, ImVec2 p0, ImVec2 p1, float scale) {
    if (ArtGround(dl, game, p0, p1, scale, false)) return;
    const Look look = LookFor(game);
    Ground(dl, look, p0, p1, look.kind == Look::Ds2 ? 8.0f * scale : 0.0f, scale);
}

ImU32 TextColor(GameId game) { return ArtText(game, LookFor(game).text); }
ImU32 DimColor(GameId game) {
    const menu_style::Style* st = menu_style::Get(Key(game));
    return st && st->textDim ? st->textDim : LookFor(game).glyphRim;
}

ImU32 AccentColor(GameId game) {
    if (const menu_style::Style* st = menu_style::Get(Key(game)))
        if (st->accent) return st->accent;
    switch (game) {
        case GameId::Dsr: return Rgba(214, 196, 150);  // DSR's pale gold selection
        case GameId::Ds2: return Rgba(226, 168, 78);   // DS2's lit medallion amber
        default: return Rgba(200, 100, 42);            // DS3's ember
    }
}

const uint32_t* SunPixels(int& size) {
    size = kSunSize;
    return kSunPixels;
}

ImVec4 Draw(ImDrawList* dl, GameId game, ImVec2 at, ImVec2 pivot, float scale, WORD padButton, const Fonts& fonts,
            ImTextureID sun) {
    const Look look = LookFor(game);
    ImFont* font = fonts.body ? fonts.body : ImGui::GetFont();
    const float fs = 30.0f * scale;  // the design size, whatever size the font was rasterised at
    const float small = fs * 0.66f;
    const char* label = "Open Launcher";
    const char* letter = padButton == 0x0080 ? "R" : "L";
    const char* key = "F1";

    // Layout, left to right: [sun] label  (L)  [F1]
    // The game's own frame (menu_style.h) has a border of its own: a little more room inside it.
    // DS2 keeps its own drawn capsule: its frame art (the bonfire menu's frame strip) squeezed to a plate's height read as
    // a ragged dark bar behind the button (Michael, 2026-11-08: "a weird status bar behind it").
    const menu_style::Style* artStyle = game == GameId::Ds2 ? nullptr : menu_style::Get(Key(game));
    const bool artFrame = artStyle && artStyle->Find("panel");
    const float padX = (artFrame ? 18.0f : 12.0f) * scale, padY = (artFrame ? 8.0f : 6.0f) * scale, gap = 9.0f * scale;
    const float sunSize = fs * 1.35f;
    const ImVec2 labelSize = font->CalcTextSizeA(fs, FLT_MAX, 0.0f, label);
    const float glyphR = fs * 0.40f;
    const ImVec2 keyText = font->CalcTextSizeA(small, FLT_MAX, 0.0f, key);
    const float keyW = keyText.x + 10.0f * scale, keyH = small + 4.0f * scale;
    const bool capsule = look.rounding < 0;
    const float medallion = capsule ? sunSize * 0.62f : 0.0f;  // DS2: the sun sits in a medallion at the left end
    const float h = (sunSize > fs ? sunSize : fs) + padY * 2;
    const float w = padX + (capsule ? medallion * 2 : sunSize) + gap + labelSize.x + gap * 1.6f + glyphR * 2 +
                    gap * 0.8f + keyW + padX;
    const ImVec2 p0(at.x - w * pivot.x, at.y - h * pivot.y);
    const ImVec2 p1(p0.x + w, p0.y + h);
    const float cy = p0.y + h * 0.5f;
    const float rounding = capsule ? h * 0.5f : look.rounding;

    const bool art = artFrame && ArtGround(dl, game, p0, p1, scale, true);
    if (!art) Ground(dl, look, p0, p1, rounding, scale);
    const ImU32 textCol = ArtText(game, look.text);
    if (!art && look.kind == Look::Ds3) {
        // The ember line DS3 draws under its selected entry, fading to the right.
        float y = p1.y - 4.0f * scale;
        dl->AddRectFilledMultiColor(ImVec2(p0.x + 4 * scale, y), ImVec2(p0.x + w * 0.75f, y + 1.5f * scale),
                                    Rgba(200, 100, 42, 0.95f), Rgba(200, 100, 42, 0.0f), Rgba(200, 100, 42, 0.0f),
                                    Rgba(200, 100, 42, 0.95f));
    }

    // The sun (in a bronze medallion on DS2).
    float x = p0.x + padX;
    if (capsule) {
        ImVec2 c(x + medallion - padX * 0.5f, cy);
        dl->AddCircleFilled(c, medallion, Rgba(30, 24, 18), 32);
        dl->AddCircle(c, medallion, Rgba(150, 120, 80), 32, 2.0f * scale);
        dl->AddCircle(c, medallion - 3.0f * scale, Rgba(70, 56, 38), 32, 1.0f);
        float s = medallion * 1.5f;
        if (sun) dl->AddImage(sun, ImVec2(c.x - s * 0.5f, c.y - s * 0.5f), ImVec2(c.x + s * 0.5f, c.y + s * 0.5f));
        x += medallion * 2 - padX * 0.5f;
    } else {
        if (sun) dl->AddImage(sun, ImVec2(x, cy - sunSize * 0.5f), ImVec2(x + sunSize, cy + sunSize * 0.5f));
        x += sunSize;
    }
    x += gap;

    // The label, in the game's serif.
    ImVec2 lp(x, cy - labelSize.y * 0.5f);
    if (look.kind == Look::Ds2) dl->AddText(font, fs, ImVec2(lp.x + 1.5f * scale, lp.y + 1.5f * scale), Rgba(0, 0, 0, 0.8f), label);
    dl->AddText(font, fs, lp, textCol, label);
    x += labelSize.x + gap * 1.6f;

    // The pad button: a ring with its letter, as the games draw their button prompts.
    ImVec2 gc(x + glyphR, cy);
    if (look.kind != Look::Dsr) dl->AddCircleFilled(gc, glyphR, Rgba(10, 9, 8, 0.9f), 24);
    dl->AddCircle(gc, glyphR, look.glyphRim, 24, 1.3f * scale);
    ImVec2 ls = font->CalcTextSizeA(small, FLT_MAX, 0.0f, letter);
    dl->AddText(font, small, ImVec2(gc.x - ls.x * 0.5f, gc.y - ls.y * 0.5f), look.glyphText, letter);
    x += glyphR * 2 + gap * 0.8f;

    // The keyboard hint: a small key cap.
    ImVec2 k0(x, cy - keyH * 0.5f), k1(x + keyW, cy + keyH * 0.5f);
    dl->AddRect(k0, k1, look.keyRim, 2.0f * scale, 0, 1.0f);
    dl->AddText(font, small, ImVec2(k0.x + (keyW - keyText.x) * 0.5f, k0.y + (keyH - keyText.y) * 0.5f), textCol, key);
    return ImVec4(p0.x, p0.y, p1.x, p1.y);
}

}  // namespace plate
}  // namespace autoboot
