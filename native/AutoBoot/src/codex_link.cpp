#include "codex_link.h"

#include <atomic>
#include <cstdio>
#include <cstring>
#include <mutex>

#include "games.h"
#include "imgui.h"
#include "input.h"
#include "log.h"
#include "native_ui.h"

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

static bool TriggerPrompt(Kind kind);

bool Pressed(WORD padPressed, bool gameHasFocus, Kind kind) {
    bool key = gameHasFocus && (GetAsyncKeyState(static_cast<int>(Settings().key)) & 0x8000);
    bool keyEdge = key && !g_lastKey.exchange(key);
    if (!key) g_lastKey = false;
    bool clicked = g_clicked.exchange(false);
    // The right trigger's pull as an edge (render thread only).
    static bool lastTrigger = false;
    xinput::Pad pad = xinput::LastRealPad();
    bool trigger = pad.connected && pad.rightTrigger > 140;
    bool triggerEdge = trigger && !lastTrigger;
    lastTrigger = trigger;
    bool padHit = TriggerPrompt(kind) ? triggerEdge : (padPressed & 0x0080 /* XINPUT_GAMEPAD_RIGHT_THUMB */) != 0;
    return keyEdge || padHit || clicked;
}

bool Click(int x, int y, bool down) {
    if (!g_shown) return false;
    if (x < g_left || x > g_right || y < g_top || y > g_bottom) return false;
    if (down) g_clicked = true;
    return true;
}

void Hidden() { g_shown = false; }

// DS3's item pages use the right stick's click themselves (Simple / Detailed), so the item prompt there is the right
// trigger; everywhere else it is R3, which those menus leave alone.
static bool TriggerPrompt(Kind kind) { return kind == Kind::Item && DetectGame() == GameId::Ds3; }

void Draw(const Current& current, ImFont* body, float sx, float sy) {
    if (current.kind == Kind::None) {
        Hidden();
        return;
    }
    ImGuiIO& io = ImGui::GetIO();
    const auto& cfg = Settings();
    const GameId game = DetectGame();
    const nativeui::Pen pen = nativeui::PenFor(game, body, io.DisplaySize.y / 1080.0f);
    static char key[16];
    nativeui::Prompt prompt{"r3", "R", "key_f4", "F4", "Open Codex"};
    if (TriggerPrompt(current.kind)) prompt.padIcon = "r2", prompt.padText = "RT";
    if (cfg.key != VK_F4) {
        if (cfg.key >= VK_F1 && cfg.key <= VK_F12) snprintf(key, sizeof(key), "F%u", cfg.key - VK_F1 + 1);
        else snprintf(key, sizeof(key), "%c", static_cast<char>(MapVirtualKeyW(cfg.key, MAPVK_VK_TO_CHAR)));
        prompt.keyIcon = nullptr;
        prompt.keyText = key;
    }
    ImDrawList* dl = ImGui::GetForegroundDrawList();
    ImVec4 r;
    if (current.kind == Kind::Item) {
        // Over an item list: an entry of the game's own key guide line (native_ui.h), next to the search's.
        r = nativeui::GuideEntry(dl, pen, prompt, io.DisplaySize);
    } else {
        // Over a talk or a bonfire: the same entry on its own, where the old plate sat (its bottom-left corner).
        float px = current.kind == Kind::Npc ? cfg.npcX : cfg.x, py = current.kind == Kind::Npc ? cfg.npcY : cfg.y;
        py -= nativeui::LineHeight(pen) * 0.62f / io.DisplaySize.y;
        r = nativeui::LooseEntry(dl, pen, prompt, io.DisplaySize, ImVec2(px, py));
    }
    g_left = static_cast<int>(r.x * sx);
    g_top = static_cast<int>(r.y * sy);
    g_right = static_cast<int>(r.z * sx);
    g_bottom = static_cast<int>(r.w * sy);
    g_shown = true;
}

}  // namespace codexlink
}  // namespace autoboot
