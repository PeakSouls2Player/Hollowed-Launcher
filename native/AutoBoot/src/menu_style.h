#pragma once
// Each game's own menu art, cut from Michael's installs by the launcher into a cache (MenuStyleCache, Launcher.Model):
// [overlay] menu_style_dir = <root>, with <root>\<dsr|ds2|ds3>\style.ini and the .dds pieces it names (DXT5 or BC7, one
// mip, sampled as they are). docs/research/cross-travel-tabs.md, "Art". Nothing of the games is in the repository.
// The start menu plate (entry_plate.h) and the travel pages (travel_tabs.h) draw with it; a missing piece falls back to
// their plain look.
#include <windows.h>
#include <d3d11.h>

#include <map>
#include <string>

#include "imgui.h"

namespace autoboot {
namespace menu_style {

struct Sprite {
    ID3D11ShaderResourceView* texture = nullptr;
    int width = 0, height = 0;          // the piece, in pixels
    float uv[4] = {0, 0, 1, 1};         // the piece inside its block-aligned texture
    int slice[4] = {0, 0, 0, 0};        // 9-slice margins l, t, r, b in the piece's pixels
    bool mirrorX = false;               // the piece is the left half; the right half is it mirrored
};

struct Style {
    std::string game;
    std::map<std::string, Sprite> sprites;
    ImU32 text = 0, textDim = 0, accent = 0, header = 0, backdrop = 0;  // 0: not given
    float fontPx = 0, headerFontPx = 0, rowPx = 0, areaRowPx = 0, panelWidthPx = 0, paddingPx = 0;  // at 1080 lines
    const Sprite* Find(const char* name) const;
};

// The cache root ([overlay] menu_style_dir; empty: no art) and the device to make textures on. Once, on the render thread.
void Init(const std::wstring& root, ID3D11Device* device);

// A game's style ("dsr", "ds2", "ds3"), loaded on first use; null when the cache has none for it.
const Style* Get(const std::string& game);

// Draws a piece stretched over p0..p1: 9-sliced by its margins (scaled by scale, clamped to the rectangle), mirrored
// when mirror_x, tinted by col.
void Draw(ImDrawList* dl, const Sprite& s, ImVec2 p0, ImVec2 p1, float scale, ImU32 col = IM_COL32_WHITE);

// The cache root given to Init (empty: none), and a DDS of it as a texture with its size (null: not there or not a
// format D3D11 samples as it is). For the games' font pages (game_font.h).
const std::wstring& Root();
ID3D11ShaderResourceView* LoadTexture(const std::wstring& path, int* width, int* height);

// "#rrggbb" or "#rrggbbaa" to ImU32; 0 when not a colour.
ImU32 ParseColor(const std::string& text);

}  // namespace menu_style
}  // namespace autoboot

namespace autoboot {
namespace menu_style {
// A picture file (JPEG, PNG; WIC) as a texture, loaded once per path on the render thread; null when it is not there
// or not readable. For the bonfire pictures of the travel pages (data\bonfire-art, shipped with the launcher).
ID3D11ShaderResourceView* Picture(const std::wstring& path);
}  // namespace menu_style
}  // namespace autoboot
