#include "travel_tabs.h"

#include <atomic>
#include <cfloat>
#include <cstdio>
#include <cstdlib>
#include <string>

#include "gamegate.h"
#include "input.h"
#include "launcher_entry.h"
#include "log.h"
#include "memory.h"
#include "pipe.h"
#include "travel_tabs_model.h"

namespace autoboot {
namespace travel_tabs {

namespace {

GameId g_game = GameId::Unknown;
Session g_session;
Tabs* g_tabs = nullptr;
float g_list[4] = {0, 0, 0, 0};  // the game's travel list area, fractions of the screen
std::atomic<bool> g_showing{false};
bool g_blocking = false;  // the game's input is held back while another game's page shows

// The game's own travel list, read off its menu (estimates until a slot screenshot: [travel] list overrides).
void DefaultList(GameId game, float* r) {
    const float ds3[4] = {0.06f, 0.17f, 0.40f, 0.86f}, dsr[4] = {0.05f, 0.15f, 0.42f, 0.82f},
                ds2[4] = {0.04f, 0.20f, 0.37f, 0.88f};
    const float* d = game == GameId::Dsr ? dsr : game == GameId::Ds2 ? ds2 : ds3;
    for (int i = 0; i < 4; i++) r[i] = d[i];
}

// The statics behind LoadedSlot, found once on the first read (an image scan).
uintptr_t g_gameMan = 0;
bool g_scanned = false;

uintptr_t Static(const char* pattern, int relOffset, int instrLength) {
    auto image = MainModule();
    auto matches = FindAll(image, ParsePattern(pattern), 2);
    return matches.empty() ? 0 : reinterpret_cast<uintptr_t>(ResolveRelative(matches[0], relOffset, instrLength));
}

// Pad and key edges, read through dscboot (the game's own reads may be held back).
struct Edges {
    WORD lastPad = 0;
    bool lastKey[6] = {};
};
Edges g_edges;
const int kKeys[6] = {'Q', 'E', VK_UP, VK_DOWN, VK_RETURN, VK_ESCAPE};

}  // namespace

void Configure(GameId game) {
    g_game = game;
    std::wstring ini = SiblingPath(L"dscboot.ini");
    g_session.crossMode = GetPrivateProfileIntW(L"overlay", L"cross_mode", 0, ini.c_str()) == 1;
    g_session.sharedSlot = static_cast<int>(GetPrivateProfileIntW(L"overlay", L"shared_slot", -1, ini.c_str()));
    DefaultList(game, g_list);
    wchar_t buf[128] = {};
    GetPrivateProfileStringW(L"travel", L"list", L"", buf, 128, ini.c_str());
    float r[4];
    if (buf[0] && swscanf(buf, L"%f,%f,%f,%f", &r[0], &r[1], &r[2], &r[3]) == 4)
        for (int i = 0; i < 4; i++) g_list[i] = r[i];
    delete g_tabs;
    g_tabs = new Tabs(GameName(game));
    Log("travel_tabs: cross_mode %d, shared_slot %d, list %.3f,%.3f-%.3f,%.3f", g_session.crossMode ? 1 : 0,
        g_session.sharedSlot, g_list[0], g_list[1], g_list[2], g_list[3]);
}

int LoadedSlot(GameId game) {
    if (!g_scanned) {
        g_scanned = true;
        if (game == GameId::Ds3) g_gameMan = Static("48 8b ? ? ? ? 04 89 48 28 c3", 3, 7);
        else if (game == GameId::Dsr) g_gameMan = Static("48 8b 05 ? ? ? ? c6 40 18 00", 3, 7);
        else if (game == GameId::Ds2) g_gameMan = Static("48 8b 35 ? ? ? ? 48 8b e9 48 85 f6", 3, 7);  // GameManagerImp
        Log("travel_tabs: the loaded slot's static %s", g_gameMan ? "found" : "not found (the launcher's word is used)");
    }
    uintptr_t base = 0;
    if (!g_gameMan || !ReadPtr(g_gameMan, base) || !base) return -1;
    int32_t slot = -1;
    switch (game) {
        case GameId::Ds3: {
            uint8_t b = 0;
            if (!SafeRead(reinterpret_cast<void*>(base + 0xA60), &b, 1)) return -1;
            slot = b;
            break;
        }
        case GameId::Dsr:
            if (!ReadI32(base + 0xAA0, slot)) return -1;
            break;
        case GameId::Ds2: {
            uintptr_t misc = 0;
            if (!FollowChain(base, {0xA8, 0xC0}, misc) || !ReadPtr(misc, misc) || !misc || !ReadI32(misc + 0x18A8, slot))
                return -1;
            break;
        }
        default:
            return -1;
    }
    return slot >= 0 && slot <= 9 ? slot : -1;
}

bool Showing() { return g_showing.load(); }

std::string PageGame() {
    static std::string page;
    // The render thread steps the tabs; a copy of the name is enough for the self-test's checks.
    if (g_tabs) page = g_tabs->PageGame();
    return page;
}

bool SelfTestWanted() {
    for (const wchar_t* file : {L"dscboot-local.ini", L"dscboot.ini"}) {
        int v = static_cast<int>(GetPrivateProfileIntW(L"selftest", L"travel", -1, SiblingPath(file).c_str()));
        if (v >= 0) return v == 1;
    }
    return false;
}

void ForceCrossModeForTest() {
    if (g_session.crossMode) return;
    g_session.crossMode = true;
    Log("travel_tabs: Cross Mode forced for the self-test (shared_slot %d)", g_session.sharedSlot);
}

bool Update(ULONGLONG now, const overlay::Model& model, bool pipeConnected, bool overlayBusy) {
    entry::TravelTick(now);
    if (!g_tabs) return false;
    bool menu = entry::TravelMenuOpen();
    int slot = menu ? LoadedSlot(g_game) : -1;
    bool show = !overlayBusy && ShouldShow(g_session, pipeConnected, menu, slot);
    // The panel or the launcher took over the game's input: theirs to give back, not ours.
    if (overlayBusy) g_blocking = false;
    if (show != g_showing.exchange(show)) {
        Log("travel_tabs: %s (travel menu %d, cross_mode %d, pipe %d, slot %d of shared %d)", show ? "shown" : "hidden",
            menu ? 1 : 0, g_session.crossMode ? 1 : 0, pipeConnected ? 1 : 0, slot, g_session.sharedSlot);
        if (show) g_tabs->Reset();
    }

    xinput::Pad pad = xinput::LastRealPad();
    WORD held = pad.connected ? pad.buttons : 0;
    if (pad.connected && pad.ly > 16000) held |= 0x0001;   // the stick as the d-pad
    if (pad.connected && pad.ly < -16000) held |= 0x0002;
    WORD pressed = held & ~g_edges.lastPad;
    g_edges.lastPad = held;
    bool focus = keyboard::GameHasFocus();
    bool key[6] = {};
    bool anyKey = false;
    for (int i = 0; i < 6; i++) {
        bool down = focus && (GetAsyncKeyState(kKeys[i]) & 0x8000);
        key[i] = down && !g_edges.lastKey[i];
        g_edges.lastKey[i] = down;
        anyKey = anyKey || down;
    }

    if (show) {
        if ((pressed & 0x0100) || key[0]) g_tabs->Step(-1);  // LB / Q
        if ((pressed & 0x0200) || key[1]) g_tabs->Step(+1);  // RB / E
        if (!g_tabs->NativePage()) {
            if ((pressed & 0x0001) || key[2]) g_tabs->Move(-1, model);
            if ((pressed & 0x0002) || key[3]) g_tabs->Move(+1, model);
            if ((pressed & 0x1000) || key[4]) {
                auto travel = g_tabs->Pick(model);
                if (!travel.empty()) {
                    Log("travel_tabs: travel %s %s", travel[1].c_str(), travel[2].c_str());
                    pipe::Send(travel);
                }
            }
            if ((pressed & 0x2000) || key[5]) g_tabs->Reset();  // back to the game's own page
        }
    }

    // Another game's page takes the menu input: the game's reads see nothing until every button and key is up again
    // after it closes (a B held from it must not also close the game's menu).
    bool want = show && !g_tabs->NativePage();
    if (want && !g_blocking) {
        g_blocking = true;
        xinput::SetBlockGame(true);
        gamegate::SetClosed(true);
    } else if (!want && g_blocking && !held && !anyKey) {
        g_blocking = false;
        xinput::SetBlockGame(false);
        gamegate::SetClosed(false);
    }
    return show;
}

void Draw(const overlay::Model& model, const plate::Fonts& fonts, float scale, ImVec2 display) {
    if (!g_tabs) return;
    ImDrawList* dl = ImGui::GetForegroundDrawList();
    ImFont* font = fonts.body ? fonts.body : ImGui::GetFont();
    const float fs = font->FontSize * 0.8f, small = font->FontSize * 0.6f;
    const ImVec2 l0(g_list[0] * display.x, g_list[1] * display.y), l1(g_list[2] * display.x, g_list[3] * display.y);
    const ImU32 text = plate::TextColor(g_game), dim = plate::DimColor(g_game), accent = plate::AccentColor(g_game);

    // The tab strip on the list's top edge: DS1 | DS2 | DS3, the shown page marked, with the paging buttons.
    const char* games[3] = {"dsr", "ds2", "ds3"};
    const float stripH = fs * 1.6f, hintW = fs * 2.2f;
    const ImVec2 s0(l0.x, l0.y - stripH - 4 * scale), s1(l1.x, l0.y - 4 * scale);
    plate::Panel(dl, g_game, s0, s1, scale);
    auto centred = [&](float size, float x0, float x1, float cy, ImU32 col, const char* t) {
        ImVec2 ts = font->CalcTextSizeA(size, FLT_MAX, 0.0f, t);
        dl->AddText(font, size, ImVec2((x0 + x1 - ts.x) * 0.5f, cy - ts.y * 0.5f), col, t);
    };
    const float cy = (s0.y + s1.y) * 0.5f;
    centred(small, s0.x, s0.x + hintW, cy, dim, "LB / Q");
    centred(small, s1.x - hintW, s1.x, cy, dim, "RB / E");
    const float tabW = (s1.x - s0.x - hintW * 2) / 3;
    for (int i = 0; i < 3; i++) {
        float x0 = s0.x + hintW + tabW * i, x1 = x0 + tabW;
        bool on = g_tabs->PageGame() == games[i];
        if (on) dl->AddRectFilled(ImVec2(x0 + 6 * scale, s1.y - 4 * scale), ImVec2(x1 - 6 * scale, s1.y - 2 * scale), accent);
        centred(fs, x0, x1, cy, on ? text : dim, TabCaption(games[i]));
    }
    if (g_tabs->NativePage()) return;  // the game's own list shows under the strip

    // Another game's page: its lit bonfires by area over the list area.
    plate::Panel(dl, g_game, l0, l1, scale);
    const float pad = 16 * scale, rowH = fs * 1.35f, footH = small * 2.0f;
    std::vector<Row> rows = g_tabs->Rows(model);
    std::string game = g_tabs->PageGame();
    if (rows.empty()) {
        std::string none = std::string("No lit bonfires in ") + overlay::GameShortTitle(game) + " yet.";
        dl->AddText(font, fs, ImVec2(l0.x + pad, l0.y + pad), dim, none.c_str());
    } else {
        int visible = static_cast<int>((l1.y - l0.y - pad * 2 - footH) / rowH);
        int sel = -1;
        for (size_t i = 0; i < rows.size(); i++)
            if (!rows[i].header && rows[i].id == g_tabs->Selected()) sel = static_cast<int>(i);
        int first = 0;
        if (sel >= visible) first = sel - visible + 1;
        for (int i = first; i < static_cast<int>(rows.size()) && i < first + visible; i++) {
            float y = l0.y + pad + (i - first) * rowH;
            const Row& r = rows[i];
            if (i == sel) {
                dl->AddRectFilled(ImVec2(l0.x + pad * 0.5f, y), ImVec2(l1.x - pad * 0.5f, y + rowH), (accent & 0x00FFFFFF) | 0x50000000);
                dl->AddRectFilled(ImVec2(l0.x + pad * 0.5f, y), ImVec2(l0.x + pad * 0.5f + 3 * scale, y + rowH), accent);
            }
            float size = r.header ? small : fs;
            float x = l0.x + pad + (r.header ? 0 : pad);
            dl->AddText(font, size, ImVec2(x, y + (rowH - size) * 0.5f), r.header ? dim : text, r.text.c_str());
        }
    }
    dl->AddText(font, small, ImVec2(l0.x + pad, l1.y - footH), dim, "A / Enter: travel      B / Esc: back");
}

}  // namespace travel_tabs
}  // namespace autoboot
