#pragma once
// Each game's own menu font and button icons, from the launcher's cache next to the menu art (menu_style.h):
// <menu_style_dir>\<dsr|ds2|ds3>\font.tsv and the font-N.dds pages it names (MenuFontCache, Launcher.Model). DSR's and
// DS2's pages are the games' own bitmap font pages (pad buttons and DSR's key caps are glyphs of them); DS3's page is its
// menu font's Latin glyphs rasterised by the launcher. Nothing of the games is in the repository.
// What dscboot draws over the games' menus (the search and Codex prompts, the search page: native_ui.h) uses it, so
// the text is the game's own letters; without a cache the callers fall back to the launcher's EB Garamond.
#include <windows.h>
#include <d3d11.h>

#include <map>
#include <string>
#include <unordered_map>
#include <vector>

#include "imgui.h"

namespace autoboot {
namespace gamefont {

struct Glyph {
    int page = 0;
    float u0 = 0, v0 = 0, u1 = 0, v1 = 0;
    float w = 0, h = 0;    // the cell, in page pixels
    float pre = 0, adv = 0;  // space before the cell and the pen's advance, in page pixels
};

struct Font {
    float line = 1;  // the line (cell) height in page pixels: a text drawn at size px is scaled by px / line
    std::vector<ID3D11ShaderResourceView*> pages;
    std::unordered_map<int, Glyph> glyphs;
    std::map<std::string, int> icons;  // l3, r3, ok, cancel, x, y, key_slash, key_f4, ...
    const Glyph* Find(int code) const;
    const Glyph* Icon(const char* name) const;
};

// A game's font ("dsr", "ds2", "ds3"), loaded on first use on the render thread; null when the cache has none.
const Font* Get(const std::string& game);

// The width of a text at size px (the line height on screen); spacing is added after every glyph (screen pixels).
float Width(const Font& font, float px, const char* text, float spacing = 0);
// Draws the text with its line's top left at pos; returns its width. Glyphs the font lacks are skipped.
float Draw(ImDrawList* dl, const Font& font, float px, ImVec2 pos, ImU32 col, const char* text, float spacing = 0);
// One glyph (an icon) scaled so its cell is height tall, top left at pos, untinted; returns its width.
float DrawGlyph(ImDrawList* dl, const Font& font, const Glyph& g, ImVec2 pos, float height, ImU32 col = IM_COL32_WHITE);

}  // namespace gamefont
}  // namespace autoboot
