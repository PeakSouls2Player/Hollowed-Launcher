#include "travel_tabs.h"

#include <algorithm>
#include <atomic>
#include <cfloat>
#include <cstdio>
#include <cstdlib>
#include <string>
#include <vector>

#include "gamegate.h"
#include "input.h"
#include "launcher_entry.h"
#include "log.h"
#include "memory.h"
#include "pipe.h"
#include "travel_tabs_draw.h"
#include "travel_tabs_model.h"

namespace autoboot {
namespace travel_tabs {

namespace {

GameId g_game = GameId::Unknown;
Session g_session;
Tabs* g_tabs = nullptr;
float g_list[4] = {0, 0, 0, 0};  // the game's travel list area, fractions of the screen
std::atomic<bool> g_showing{false};
std::wstring g_artDir;  // [overlay] bonfire_art_dir: the launcher's bonfire pictures
std::atomic<bool> g_blocking{false};  // the game's input is held back while another game's page shows (read by SwallowKey)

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
    bool lastKey[8] = {};
};
Edges g_edges;
// Page back / on (set per game by Configure: [travel] <game>_page_keys), up, down, travel, back.
int kKeys[8] = {0xDB, 0xDD, VK_UP, VK_DOWN, VK_RETURN, VK_ESCAPE, VK_LEFT, VK_RIGHT};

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
    // The keyboard's page keys: a pair the game itself leaves unbound (travel_tabs_model.h PageKeys).
    PageKeys keys = DefaultPageKeys(GameName(game));
    std::wstring keyName = std::wstring(game == GameId::Dsr ? L"dsr" : game == GameId::Ds2 ? L"ds2" : L"ds3") + L"_page_keys";
    char text[64] = {};
    GetPrivateProfileStringA("travel", std::string(keyName.begin(), keyName.end()).c_str(), "", text, sizeof(text),
                             std::string(ini.begin(), ini.end()).c_str());
    if (text[0] && !ParsePageKeys(text, keys)) Log("travel_tabs: [travel] %ls = %s not understood; [ ] kept", keyName.c_str(), text);
    kKeys[0] = keys.prev;
    kKeys[1] = keys.next;
    {
        // The launcher's bonfire pictures for the travel pages: [overlay] bonfire_art_dir (dscboot-local.ini for test boots).
        wchar_t art[MAX_PATH] = {};
        GetPrivateProfileStringW(L"overlay", L"bonfire_art_dir", L"", art, MAX_PATH, ini.c_str());
        if (!art[0]) GetPrivateProfileStringW(L"overlay", L"bonfire_art_dir", L"", art, MAX_PATH, SiblingPath(L"dscboot-local.ini").c_str());
        g_artDir = art;
    }
    delete g_tabs;
    g_tabs = new Tabs(GameName(game));
    Log("travel_tabs: cross_mode %d, shared_slot %d, list %.3f,%.3f-%.3f,%.3f, page keys %s %s", g_session.crossMode ? 1 : 0,
        g_session.sharedSlot, g_list[0], g_list[1], g_list[2], g_list[3], KeyCaption(kKeys[0]).c_str(),
        KeyCaption(kKeys[1]).c_str());
}

// Collection play: once in the world, the loaded character must be the trip's (the shared slot). Since 2026-11-06 a DSR
// Continue could load slot 1 (USER_DATA010 +0x49 had moved off the shared slot); playing on would save over another
// character. Up to 15 s for a readable slot; on a mismatch the game is terminated at once, before any autosave, with a
// fail-closed exit code as the save redirect does. Off for a session the launcher did not write (no shared slot).
static GameId g_guardGame = GameId::Unknown;
static int g_guardShared = -1;
static DWORD WINAPI GuardThread(LPVOID) {
    int slot = -1;
    for (int i = 0; i < 30 && slot < 0; i++) {
        slot = LoadedSlot(g_guardGame);
        if (slot < 0) Sleep(500);
    }
    if (WrongCharacterLoaded(true, g_guardShared, slot)) {
        Log("travel_tabs: WRONG CHARACTER: the game loaded slot %d, the trip's character is slot %d; the game is closed now, "
            "before it can save over that character (fail closed, exit 0xDC5B0005)", slot, g_guardShared);
        TerminateProcess(GetCurrentProcess(), 0xDC5B0005);
    }
    Log("travel_tabs: loaded character check: slot %d, shared slot %d: %s", slot, g_guardShared,
        slot < 0 ? "slot not readable, not checked" : "the trip's character");
    return 0;
}

void GuardLoadedCharacter(GameId game) {
    if (!g_session.crossMode || g_session.sharedSlot < 0) return;
    g_guardGame = game;
    g_guardShared = g_session.sharedSlot;
    if (HANDLE t = CreateThread(nullptr, 0, GuardThread, nullptr, 0, nullptr)) CloseHandle(t);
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

bool SwallowKey(int key) {
    if (!g_showing.load()) return false;
    if (key == kKeys[0] || key == kKeys[1]) return true;
    // Another game's page: its up / down / travel / back keys are ours, not the game's.
    if (g_blocking.load())
        for (int i = 2; i < 8; i++)
            if (key == kKeys[i]) return true;
    return false;
}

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

int SelectedBonfire() { return g_tabs ? g_tabs->Selected() : -1; }

void ForceCrossModeForTest() {
    if (g_session.crossMode) return;
    g_session.crossMode = true;
    Log("travel_tabs: Cross Mode forced for the self-test (shared_slot %d)", g_session.sharedSlot);
}

// Up / down on another game's page: one bonfire, except in DS2, whose page is a grid of areas four to a row: a row of
// areas, landing on that area's first bonfire.
static void MoveRow(int dir, const overlay::Model& model) {
    if (g_game != GameId::Ds2) {
        g_tabs->Move(dir, model);
        return;
    }
    std::vector<std::vector<int>> areas;
    int at = -1;
    for (const Row& r : g_tabs->Rows(model)) {
        if (r.header || areas.empty()) areas.emplace_back();
        if (r.header) continue;
        if (r.id == g_tabs->Selected()) at = static_cast<int>(areas.size()) - 1;
        areas.back().push_back(r.id);
    }
    areas.erase(std::remove_if(areas.begin(), areas.end(), [](const std::vector<int>& a) { return a.empty(); }), areas.end());
    if (areas.empty()) return;
    if (at < 0) at = 0;
    const int to = std::max(0, std::min(static_cast<int>(areas.size()) - 1, at + dir * 4));
    if (to == at && g_tabs->Selected() >= 0) return;
    for (int guard = 0; guard < 400 && g_tabs->Selected() != areas[to].front(); guard++) g_tabs->Move(to > at ? +1 : -1, model);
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
    if (pad.connected && pad.lx < -16000) held |= 0x0004;
    if (pad.connected && pad.lx > 16000) held |= 0x0008;
    WORD pressed = held & ~g_edges.lastPad;
    g_edges.lastPad = held;
    bool focus = keyboard::GameHasFocus();
    bool key[8] = {};
    bool anyKey = false;
    for (int i = 0; i < 8; i++) {
        bool down = focus && (GetAsyncKeyState(kKeys[i]) & 0x8000);
        key[i] = down && !g_edges.lastKey[i];
        g_edges.lastKey[i] = down;
        anyKey = anyKey || down;
    }

    if (show) {
        if ((pressed & 0x0100) || key[0]) g_tabs->Step(-1);  // LB / the page-back key
        if ((pressed & 0x0200) || key[1]) g_tabs->Step(+1);  // RB / the page-on key
        // Another game's page opens on its first bonfire, as each game's own list opens with its first entry lit.
        if (!g_tabs->NativePage() && g_tabs->Selected() < 0) g_tabs->Move(+1, model);
        if (!g_tabs->NativePage()) {
            if ((pressed & 0x0001) || key[2]) MoveRow(-1, model);
            if ((pressed & 0x0002) || key[3]) MoveRow(+1, model);
            if (g_game == GameId::Ds2) {
                // DS2's grid: left / right walk the bonfires (its own page moves the same way).
                if ((pressed & 0x0004) || key[6]) g_tabs->Move(-1, model);
                if ((pressed & 0x0008) || key[7]) g_tabs->Move(+1, model);
            }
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
    PageView v;
    v.host = g_game;
    v.page = g_tabs->PageGame();
    v.native = g_tabs->NativePage();
    if (!v.native) v.rows = g_tabs->Rows(model);
    v.selected = g_tabs->Selected();
    v.list0 = ImVec2(g_list[0] * display.x, g_list[1] * display.y);
    v.list1 = ImVec2(g_list[2] * display.x, g_list[3] * display.y);
    v.display = display;
    v.prevKey = KeyCaption(kKeys[0]);
    v.nextKey = KeyCaption(kKeys[1]);
    v.artDir = g_artDir;
    DrawTabs(ImGui::GetForegroundDrawList(), v, fonts.body ? fonts.body : ImGui::GetFont(), scale);
}

}  // namespace travel_tabs
}  // namespace autoboot
