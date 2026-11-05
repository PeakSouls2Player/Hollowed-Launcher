#include "codex_link.h"

#include <atomic>
#include <cstdio>
#include <cstring>
#include <mutex>

#include "games.h"
#include "imgui.h"
#include "input.h"
#include "log.h"

namespace autoboot {
namespace codexlink {
namespace {

struct Offered {
    std::string query;
    ULONGLONG until = 0;
};

std::mutex g_mutex;
Offered g_offers[4];  // by Kind

struct Config {
    bool enabled = true;
    UINT key = VK_F4;
    float x = 0.035f, y = 0.885f;
    float itemX = 0.19f, itemY = 0.105f;  // DS3 Inventory / Equipment: the empty header strip right of the page title
    float npcX = 0.09f, npcY = 0.108f;    // DS3 talk: just above the talk menu's name header, clear of long names
};

std::wstring IniRaw(const wchar_t* key, const wchar_t* fallback) {
    wchar_t buf[256];
    const wchar_t* kUnset = L"\x01";
    GetPrivateProfileStringW(L"codex_link", key, kUnset, buf, 256, SiblingPath(L"dscboot-local.ini").c_str());
    if (wcscmp(buf, kUnset) != 0) return buf;
    GetPrivateProfileStringW(L"codex_link", key, fallback, buf, 256, SiblingPath(L"dscboot.ini").c_str());
    return buf;
}

std::string IniString(const wchar_t* key, const char* fallback) {
    std::wstring wf(fallback, fallback + strlen(fallback));
    std::string out;
    for (wchar_t c : IniRaw(key, wf.c_str())) out.push_back(static_cast<char>(c));
    return out;
}

const Config& Settings() {
    static Config c;
    static std::once_flag once;
    std::call_once(once, [] {
        c.enabled = IniString(L"enabled", "1") != "0";
        std::string key = IniString(L"key", "F4");
        if (key.size() >= 2 && (key[0] == 'F' || key[0] == 'f') && atoi(key.c_str() + 1) >= 1 && atoi(key.c_str() + 1) <= 12)
            c.key = VK_F1 + atoi(key.c_str() + 1) - 1;
        else if (WORD vk = keyboard::ParseKey(key))
            c.key = vk;
        // DSR (codex-links run 11): DS3's places put the NPC plate on DSR's HP bar and the item plate over the page
        // title. Item: right of "Inventory" / "Equipment" (titles end at x 0.235). NPC: centred just above the talk's
        // line of text, clear of the HUD slots, the bars and the soul counter.
        if (DetectGame() == GameId::Dsr) {
            c.itemX = 0.26f;
            c.itemY = 0.112f;
            c.npcX = 0.435f;
            c.npcY = 0.855f;
        }
        // DS2 (codex-links run 13): DS3's place is on the Inventory's top tab row; right of the "Inventory" title bar text.
        if (DetectGame() == GameId::Ds2) {
            c.itemX = 0.22f;
            c.itemY = 0.188f;
        }
        float x =static_cast<float>(atof(IniString(L"x", "-1").c_str()));
        float y = static_cast<float>(atof(IniString(L"y", "-1").c_str()));
        if (x >= 0 && x <= 1) c.x = x;
        if (y >= 0 && y <= 1) c.y = y;
        x = static_cast<float>(atof(IniString(L"item_x", "-1").c_str()));
        y = static_cast<float>(atof(IniString(L"item_y", "-1").c_str()));
        if (x >= 0 && x <= 1) c.itemX = x;
        if (y >= 0 && y <= 1) c.itemY = y;
        x = static_cast<float>(atof(IniString(L"npc_x", "-1").c_str()));
        y = static_cast<float>(atof(IniString(L"npc_y", "-1").c_str()));
        if (x >= 0 && x <= 1) c.npcX = x;
        if (y >= 0 && y <= 1) c.npcY = y;
        Log("codex link: %s, key 0x%X, plate at %.3f, %.3f", c.enabled ? "on" : "off", c.key, c.x, c.y);
    });
    return c;
}

std::atomic<bool> g_lastKey{false};
std::atomic<bool> g_clicked{false};
std::atomic<bool> g_shown{false};
std::atomic<int> g_left{0}, g_top{0}, g_right{0}, g_bottom{0};  // client pixels

// The text after the game prefix may hold anything but a tab or line break (the pipe's separators).
std::string Clean(const std::string& s) {
    std::string out;
    for (char ch : s) out.push_back(ch == '\t' || ch == '\r' || ch == '\n' ? ' ' : ch);
    return out;
}

const char* Prefix(GameId game) {
    switch (game) {
        case GameId::Dsr: return "dsr";
        case GameId::Ds2: return "ds2";
        default: return "ds3";
    }
}

}  // namespace

void Offer(Kind kind, const std::string& query, DWORD ttlMs) {
    if (kind == Kind::None || query.empty()) return;
    std::lock_guard<std::mutex> lock(g_mutex);
    auto& o = g_offers[static_cast<int>(kind)];
    if (o.query != query) Log("codex link: offer %s %s", Label(kind), query.c_str());
    o.query = query;
    o.until = GetTickCount64() + ttlMs;
}

void Withdraw(Kind kind) {
    std::lock_guard<std::mutex> lock(g_mutex);
    g_offers[static_cast<int>(kind)] = {};
}

Current Active(ULONGLONG now) {
    std::lock_guard<std::mutex> lock(g_mutex);
    for (Kind k : {Kind::Item, Kind::Npc, Kind::Area}) {
        const auto& o = g_offers[static_cast<int>(k)];
        if (!o.query.empty() && now < o.until) return {k, o.query};
    }
    return {};
}

const char* Label(Kind kind) {
    switch (kind) {
        case Kind::Item: return "VIEW IN CODEX";
        case Kind::Npc: return "OPEN IN CODEX";
        case Kind::Area: return "VIEW AREA IN CODEX";
        default: return "";
    }
}

std::string ItemQuery(GameId game, const char* category, int id) {
    return std::string("item:") + Prefix(game) + ":" + category + ":" + std::to_string(id);
}

std::string NpcQuery(GameId game, const std::string& name) { return std::string("npc:") + Prefix(game) + ":" + Clean(name); }

std::string AreaQuery(GameId game, const std::string& mapId, const float* pos) {
    std::string q = std::string("area:") + Prefix(game) + ":" + Clean(mapId);
    if (pos) {
        char buf[96];
        snprintf(buf, sizeof(buf), ":%.1f,%.1f,%.1f", pos[0], pos[1], pos[2]);
        q += buf;
    }
    return q;
}

bool Enabled() { return Settings().enabled; }
UINT Key() { return Settings().key; }

bool Pressed(WORD padPressed, bool gameHasFocus) {
    bool key = gameHasFocus && (GetAsyncKeyState(static_cast<int>(Settings().key)) & 0x8000);
    bool keyEdge = key && !g_lastKey.exchange(key);
    if (!key) g_lastKey = false;
    bool clicked = g_clicked.exchange(false);
    return keyEdge || (padPressed & 0x0080 /* XINPUT_GAMEPAD_RIGHT_THUMB */) != 0 || clicked;
}

bool Click(int x, int y, bool down) {
    if (!g_shown) return false;
    if (x < g_left || x > g_right || y < g_top || y > g_bottom) return false;
    if (down) g_clicked = true;
    return true;
}

void Hidden() { g_shown = false; }

static ImVec4 Rgb(unsigned rgb, float a = 1.0f) {
    return ImVec4(((rgb >> 16) & 0xFF) / 255.0f, ((rgb >> 8) & 0xFF) / 255.0f, (rgb & 0xFF) / 255.0f, a);
}

void Draw(const Current& current, ImFont* title, float sx, float sy) {
    if (current.kind == Kind::None) {
        Hidden();
        return;
    }
    const unsigned kGold = 0xC9A55C, kBone = 0xE8DCC4, kText = 0xD8D0C0, kDim = 0x8F8676;
    ImGuiIO& io = ImGui::GetIO();
    const auto& cfg = Settings();
    // The item plate sits over the item pages' header; the bottom-left place would cover the grid's frame and help bar.
    // The NPC plate sits above the talk menu's name header, clear of the menu and of the subtitles along the bottom.
    float px = cfg.x, py = cfg.y;
    if (current.kind == Kind::Item) px = cfg.itemX, py = cfg.itemY;
    else if (current.kind == Kind::Npc) px = cfg.npcX, py = cfg.npcY;
    ImGui::SetNextWindowPos(ImVec2(io.DisplaySize.x * px, io.DisplaySize.y * py), ImGuiCond_Always, ImVec2(0, 1));
    ImGui::SetNextWindowBgAlpha(0.88f);
    ImGuiWindowFlags flags = ImGuiWindowFlags_NoDecoration | ImGuiWindowFlags_AlwaysAutoResize | ImGuiWindowFlags_NoInputs |
                             ImGuiWindowFlags_NoNav | ImGuiWindowFlags_NoFocusOnAppearing | ImGuiWindowFlags_NoSavedSettings;
    ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(14, 8));
    ImGui::PushStyleColor(ImGuiCol_Border, Rgb(kGold, 0.45f));
    if (ImGui::Begin("##codex-link", nullptr, flags)) {
        ImDrawList* dl = ImGui::GetWindowDrawList();
        float h = ImGui::GetTextLineHeight();
        // R3, drawn as the launcher draws a stick click (PadGlyph.cs): a ring with its letter.
        ImVec2 p = ImGui::GetCursorScreenPos();
        float r = h * 0.62f;
        ImVec2 c(p.x + r, p.y + h * 0.5f);
        ImU32 gold = ImGui::ColorConvertFloat4ToU32(Rgb(kGold));
        dl->AddCircleFilled(c, r, ImGui::ColorConvertFloat4ToU32(Rgb(0x0B0A09, 0.9f)), 24);
        dl->AddCircle(c, r, gold, 24, 1.6f);
        dl->AddCircle(c, r * 0.62f, ImGui::ColorConvertFloat4ToU32(Rgb(kGold, 0.35f)), 20, 1.0f);
        ImVec2 ls = ImGui::CalcTextSize("R");
        dl->AddText(ImVec2(c.x - ls.x * 0.5f, c.y - ls.y * 0.5f), ImGui::ColorConvertFloat4ToU32(Rgb(kBone)), "R");
        ImGui::Dummy(ImVec2(r * 2, h));
        ImGui::SameLine(0, 10);
        if (title) ImGui::PushFont(title);
        ImGui::TextColored(Rgb(kGold), "%s", Label(current.kind));
        if (title) ImGui::PopFont();
        ImGui::SameLine(0, 12);
        char key[16] = "F4";
        UINT vk = cfg.key;
        if (vk >= VK_F1 && vk <= VK_F12) snprintf(key, sizeof(key), "F%u", vk - VK_F1 + 1);
        ImVec2 ks = ImGui::CalcTextSize(key);
        ImVec2 kp = ImGui::GetCursorScreenPos();
        float pad = 5;
        dl->AddRect(kp, ImVec2(kp.x + ks.x + pad * 2, kp.y + h), ImGui::ColorConvertFloat4ToU32(Rgb(kDim)), 2.0f);
        dl->AddText(ImVec2(kp.x + pad, kp.y), ImGui::ColorConvertFloat4ToU32(Rgb(kText)), key);
        ImGui::Dummy(ImVec2(ks.x + pad * 2, h));
        ImVec2 wp = ImGui::GetWindowPos(), ws = ImGui::GetWindowSize();
        g_left = static_cast<int>(wp.x * sx);
        g_top = static_cast<int>(wp.y * sy);
        g_right = static_cast<int>((wp.x + ws.x) * sx);
        g_bottom = static_cast<int>((wp.y + ws.y) * sy);
        g_shown = true;
    }
    ImGui::End();
    ImGui::PopStyleColor();
    ImGui::PopStyleVar();
}

}  // namespace codexlink
}  // namespace autoboot
