#include "game_font.h"

#include <cstdio>
#include <cstdlib>
#include <cstring>

#include "log.h"
#include "menu_style.h"

namespace autoboot {
namespace gamefont {
namespace {

std::map<std::string, Font*> g_fonts;  // nullptr: looked for, none

std::wstring Widen(const std::string& s) { return std::wstring(s.begin(), s.end()); }

Font* Load(const std::string& game) {
    const std::wstring& root = menu_style::Root();
    if (root.empty()) return nullptr;
    std::wstring dir = root + L"\\" + Widen(game);
    FILE* f = _wfopen((dir + L"\\font.tsv").c_str(), L"rb");
    if (!f) {
        Log("game_font: %s: no font.tsv (the launcher's font instead)", game.c_str());
        return nullptr;
    }
    auto* font = new Font;
    std::vector<std::pair<int, int>> sizes;  // per page
    char line[512];
    bool header = false, ok = true;
    while (ok && fgets(line, sizeof(line), f)) {
        std::vector<std::string> cols;
        for (char* p = line; ; ) {
            char* tab = strpbrk(p, "\t\r\n");
            cols.emplace_back(p, tab ? static_cast<size_t>(tab - p) : strlen(p));
            if (!tab || *tab != '\t') break;
            p = tab + 1;
        }
        if (!header) {
            header = true;
            ok = cols.size() >= 2 && cols[0] == "dscollection-menu-font" && cols[1] == "1";
            continue;
        }
        if (cols[0] == "font" && cols.size() >= 3) {
            font->line = static_cast<float>(atof(cols[1].c_str()));
            size_t at = 0;
            while (at <= cols[2].size()) {
                size_t comma = cols[2].find(',', at);
                std::string name = cols[2].substr(at, comma == std::string::npos ? std::string::npos : comma - at);
                at = comma == std::string::npos ? cols[2].size() + 1 : comma + 1;
                int w = 0, h = 0;
                ID3D11ShaderResourceView* page = name.empty() ? nullptr : menu_style::LoadTexture(dir + L"\\" + Widen(name), &w, &h);
                if (!page) {
                    Log("game_font: %s: page %s not usable", game.c_str(), name.c_str());
                    ok = false;
                    break;
                }
                font->pages.push_back(page);
                sizes.emplace_back(w, h);
            }
        } else if (cols[0] == "g" && cols.size() >= 9) {
            Glyph g;
            int code = atoi(cols[1].c_str());
            g.page = atoi(cols[2].c_str());
            if (g.page < 0 || g.page >= static_cast<int>(sizes.size())) continue;
            float x = static_cast<float>(atof(cols[3].c_str())), y = static_cast<float>(atof(cols[4].c_str()));
            g.w = static_cast<float>(atof(cols[5].c_str()));
            g.h = static_cast<float>(atof(cols[6].c_str()));
            g.pre = static_cast<float>(atof(cols[7].c_str()));
            g.adv = static_cast<float>(atof(cols[8].c_str()));
            float pw = static_cast<float>(sizes[g.page].first), ph = static_cast<float>(sizes[g.page].second);
            g.u0 = x / pw;
            g.v0 = y / ph;
            g.u1 = (x + g.w) / pw;
            g.v1 = (y + g.h) / ph;
            font->glyphs[code] = g;
        } else if (cols[0] == "icon" && cols.size() >= 3) {
            font->icons[cols[1]] = atoi(cols[2].c_str());
        }
    }
    fclose(f);
    if (!ok || font->line < 4 || font->pages.empty() || !font->Find('A')) {
        Log("game_font: %s: font.tsv not usable (the launcher's font instead)", game.c_str());
        delete font;
        return nullptr;
    }
    Log("game_font: %s: %zu glyphs on %zu page(s), line %.0f, %zu icons", game.c_str(), font->glyphs.size(), font->pages.size(),
        font->line, font->icons.size());
    return font;
}

}  // namespace

const Glyph* Font::Find(int code) const {
    auto it = glyphs.find(code);
    return it == glyphs.end() ? nullptr : &it->second;
}

const Glyph* Font::Icon(const char* name) const {
    auto it = icons.find(name);
    return it == icons.end() ? nullptr : Find(it->second);
}

const Font* Get(const std::string& game) {
    auto it = g_fonts.find(game);
    if (it != g_fonts.end()) return it->second;
    Font* f = Load(game);
    g_fonts[game] = f;
    return f;
}

float Width(const Font& font, float px, const char* text, float spacing) {
    const float s = px / font.line;
    float w = 0;
    for (const unsigned char* p = reinterpret_cast<const unsigned char*>(text); *p; p++)
        if (const Glyph* g = font.Find(*p)) w += g->adv * s + spacing;
    return w;
}

float Draw(ImDrawList* dl, const Font& font, float px, ImVec2 pos, ImU32 col, const char* text, float spacing) {
    const float s = px / font.line;
    float x = pos.x;
    for (const unsigned char* p = reinterpret_cast<const unsigned char*>(text); *p; p++) {
        const Glyph* g = font.Find(*p);
        if (!g) continue;
        if (*p != ' ') {
            ImVec2 a(x + g->pre * s, pos.y), b(a.x + g->w * s, pos.y + g->h * s);
            dl->AddImage(reinterpret_cast<ImTextureID>(font.pages[g->page]), a, b, ImVec2(g->u0, g->v0), ImVec2(g->u1, g->v1), col);
        }
        x += g->adv * s + spacing;
    }
    return x - pos.x;
}

float DrawGlyph(ImDrawList* dl, const Font& font, const Glyph& g, ImVec2 pos, float height, ImU32 col) {
    const float s = height / g.h;
    dl->AddImage(reinterpret_cast<ImTextureID>(font.pages[g.page]), pos, ImVec2(pos.x + g.w * s, pos.y + height), ImVec2(g.u0, g.v0),
                 ImVec2(g.u1, g.v1), col);
    return g.w * s;
}

}  // namespace gamefont
}  // namespace autoboot
