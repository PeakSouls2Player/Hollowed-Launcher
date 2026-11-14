#include "inv_search.h"

#include <algorithm>
#include <cfloat>
#include <utility>
#include <atomic>
#include <cstdio>
#include <cstring>
#include <map>
#include <mutex>
#include <vector>

#include "codex_item.h"
#include "codex_npc.h"
#include "entry_plate.h"
#include "gamegate.h"
#include "imgui.h"
#include "input.h"
#include "inv_search_model.h"
#include "log.h"
#include "menu_style.h"

namespace autoboot {
namespace invsearch {
namespace {

namespace model = invsearch_model;

// ---- Settings

struct Area {
    float x0, y0, x1, y1;
};

struct Config {
    bool enabled = true;
    UINT key = VK_OEM_2;  // "/"
    WORD pad = 0x0040;    // XINPUT_GAMEPAD_LEFT_THUMB
    float plateX = 0.35f, plateY = 0.105f;
    Area area{0.047f, 0.268f, 0.347f, 0.865f};
    bool press = true;  // the jump: set next to the target and press toward it (else menu steps only)
    int ds2Columns = 10;
};

std::wstring IniRaw(const wchar_t* key, const wchar_t* fallback) {
    wchar_t buf[256];
    const wchar_t* kUnset = L"\x01";
    GetPrivateProfileStringW(L"inv_search", key, kUnset, buf, 256, SiblingPath(L"dscboot-local.ini").c_str());
    if (wcscmp(buf, kUnset) != 0) return buf;
    GetPrivateProfileStringW(L"inv_search", key, fallback, buf, 256, SiblingPath(L"dscboot.ini").c_str());
    return buf;
}

std::string IniString(const wchar_t* key, const char* fallback) {
    std::wstring wf(fallback, fallback + strlen(fallback));
    std::string out;
    for (wchar_t c : IniRaw(key, wf.c_str())) out.push_back(static_cast<char>(c));
    return out;
}

GameId g_game = GameId::Unknown;
Config g_cfg;
std::once_flag g_configOnce;

void LoadConfig(GameId game) {
    Config& c = g_cfg;
    switch (game) {
        case GameId::Dsr:
            c.plateX = 0.375f, c.plateY = 0.112f;
            c.area = {0.080f, 0.330f, 0.645f, 0.868f};
            break;
        case GameId::Ds2:
            c.plateX = 0.40f, c.plateY = 0.188f;
            c.area = {0.078f, 0.192f, 0.690f, 0.812f};
            break;
        default:
            break;
    }
    c.enabled = IniString(L"enabled", "1") != "0";
    std::string key = IniString(L"key", "/");
    if (key == "/") c.key = VK_OEM_2;
    else if (WORD vk = keyboard::ParseKey(key)) c.key = vk;
    if (WORD b = xinput::ParseButton(IniString(L"pad", "LS"))) c.pad = b;
    float x = static_cast<float>(atof(IniString(L"plate_x", "-1").c_str()));
    float y = static_cast<float>(atof(IniString(L"plate_y", "-1").c_str()));
    if (x >= 0 && x <= 1) c.plateX = x;
    if (y >= 0 && y <= 1) c.plateY = y;
    Area a{};
    if (sscanf(IniString(L"area", "").c_str(), "%f,%f,%f,%f", &a.x0, &a.y0, &a.x1, &a.y1) == 4 && a.x0 < a.x1 && a.y0 < a.y1)
        c.area = a;
    const wchar_t* jumpKey = game == GameId::Dsr ? L"jump_dsr" : game == GameId::Ds2 ? L"jump_ds2" : L"jump_ds3";
    std::string jump = IniString(jumpKey, "");
    if (jump == "press") c.press = true;
    else if (jump == "steps") c.press = false;
    int cols = atoi(IniString(L"ds2_columns", "10").c_str());
    if (cols >= 1 && cols <= 20) c.ds2Columns = cols;
    Log("inv search: %s for %s, key 0x%X, pad 0x%04X, jump %s", c.enabled ? "on" : "off", GameName(game), c.key, c.pad,
        c.press && game != GameId::Ds2 ? "press" : "steps");
}

// ---- Names

std::map<uint64_t, std::string> g_names;  // (id << 8 | level) -> name; render thread

// DS2: the served itemname.fmg (FMG version 1: groups of 12 bytes at +0x1c, i32 string offsets at [+0x14]).
std::vector<uint8_t> g_ds2Fmg;
bool g_ds2FmgTried = false;

std::wstring ExeDir() {
    wchar_t path[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, path, MAX_PATH);
    std::wstring p(path);
    size_t slash = p.find_last_of(L"\\/");
    return slash == std::wstring::npos ? L"" : p.substr(0, slash + 1);
}

bool ReadFileBytes(const std::wstring& path, std::vector<uint8_t>& out) {
    HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
                           OPEN_EXISTING, 0, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    LARGE_INTEGER size{};
    bool ok = GetFileSizeEx(h, &size) && size.QuadPart > 0x30 && size.QuadPart < 64 * 1024 * 1024;
    if (ok) {
        out.resize(static_cast<size_t>(size.QuadPart));
        DWORD got = 0;
        ok = ReadFile(h, out.data(), static_cast<DWORD>(out.size()), &got, nullptr) && got == out.size();
    }
    CloseHandle(h);
    return ok;
}

void LoadDs2Names() {
    if (g_ds2FmgTried) return;
    g_ds2FmgTried = true;
    std::wstring dir = ExeDir();
    std::vector<std::wstring> candidates;
    wchar_t pack[MAX_PATH] = {};
    GetPrivateProfileStringW(L"lordran", L"pack", L"", pack, MAX_PATH, (dir + L"lordran\\lordran.ini").c_str());
    if (pack[0]) {
        std::wstring p(pack);
        if (p.back() != L'\\' && p.back() != L'/') p += L'\\';
        candidates.push_back(p + L"gamedata\\menu\\text\\english\\itemname.fmg");
        candidates.push_back(p + L"menu\\text\\english\\itemname.fmg");
    }
    candidates.push_back(dir + L"lordran\\pack\\gamedata\\menu\\text\\english\\itemname.fmg");
    candidates.push_back(dir + L"menu\\text\\english\\itemname.fmg");
    for (const auto& c : candidates)
        if (ReadFileBytes(c, g_ds2Fmg)) {
            std::string shown(c.begin(), c.end());
            Log("inv search: ds2 names from %s (%zu bytes)", shown.c_str(), g_ds2Fmg.size());
            return;
        }
    g_ds2Fmg.clear();
    Log("inv search: ds2 itemname.fmg not found (pack %s); names fall back to ids", pack[0] ? "set" : "not set");
}

std::string Utf8(const std::wstring& w) {
    int n = WideCharToMultiByte(CP_UTF8, 0, w.c_str(), static_cast<int>(w.size()), nullptr, 0, nullptr, nullptr);
    std::string s(n > 0 ? n : 0, '\0');
    if (n > 0) WideCharToMultiByte(CP_UTF8, 0, w.c_str(), static_cast<int>(w.size()), &s[0], n, nullptr, nullptr);
    return s;
}

std::string Ds2FmgText(int32_t id) {
    const auto& d = g_ds2Fmg;
    auto i32 = [&](size_t at, int32_t& v) {
        if (at + 4 > d.size()) return false;
        memcpy(&v, d.data() + at, 4);
        return true;
    };
    int32_t groups = 0, table = 0;
    if (!i32(0xc, groups) || !i32(0x14, table) || groups <= 0 || groups > 100000) return "";
    int lo = 0, hi = groups - 1;
    while (lo <= hi) {
        int mid = (lo + hi) / 2;
        int32_t base = 0, first = 0, last = 0;
        size_t g = 0x1c + static_cast<size_t>(mid) * 12;
        if (!i32(g, base) || !i32(g + 4, first) || !i32(g + 8, last)) return "";
        if (id > last) lo = mid + 1;
        else if (id < first) hi = mid - 1;
        else {
            int32_t off = 0;
            if (!i32(static_cast<size_t>(table) + static_cast<size_t>(base + id - first) * 4, off) || off <= 0) return "";
            std::wstring w;
            for (size_t at = static_cast<size_t>(off); at + 1 < d.size() && w.size() < 96; at += 2) {
                wchar_t c = static_cast<wchar_t>(d[at] | (d[at + 1] << 8));
                if (!c) break;
                w.push_back(c == L'\n' ? L' ' : c);
            }
            return Utf8(w);
        }
    }
    return "";
}

// The name the game shows for an item (with its upgrade, "+5"), "" when none was found.
std::string LookUp(GameId game, uint32_t id, int level, ULONGLONG now) {
    char plus[8] = "";
    if (game == GameId::Ds2) {
        if (g_ds2Fmg.empty()) return "";
        std::string n = Ds2FmgText(static_cast<int32_t>(id));
        if (!n.empty() && level > 0) snprintf(plus, sizeof(plus), "+%d", level), n += plus;
        return n;
    }
    uint32_t cat = id >> 28, row = id & 0x0FFFFFFF;
    if (row == 0x0FFFFFFF) return "";
    // MsgRepositoryImp categories as the game's own getters try them (patch, base, DLC1, DLC2) / DSR's MsgMan banks.
    static const uint32_t kWeapon[] = {0x73, 0x0b, 0xd3, 0xfb}, kArmor[] = {0x75, 0x0c, 0xd4, 0xfc},
                          kRing[] = {0x71, 0x0d, 0xd5, 0xfd}, kGoods[] = {0x6f, 0x0a, 0xd2, 0xfa};
    const uint32_t* banks = cat == 0 ? kWeapon : cat == 1 ? kArmor : cat == 2 ? kRing : cat == 4 ? kGoods : nullptr;
    if (!banks) return "";
    auto text = [&](int32_t r) {
        return game == GameId::Ds3 ? codexnpc::Ds3Text(banks, 4, r, now) : codexnpc::DsrText(banks[0], banks[1], r, now);
    };
    std::string n = text(static_cast<int32_t>(row));
    if (!n.empty()) return n;
    // Weapons (and DSR's armor) carry their upgrade in the id's last two digits: the name is the level 0 row's.
    if (cat == 0 || (cat == 1 && game == GameId::Dsr)) {
        int lv = static_cast<int>(row % 100);
        n = text(static_cast<int32_t>(row - lv));
        if (n.empty() && game == GameId::Dsr && cat == 0) n = text(static_cast<int32_t>(row - row % 1000));  // infusion
        if (!n.empty() && lv > 0) snprintf(plus, sizeof(plus), "+%d", lv), n += plus;
    }
    return n;
}

std::string NameOf(GameId game, uint32_t id, int level, ULONGLONG now) {
    if (id == 0xFFFFFFFF || id == 0) return "";
    uint64_t key = (static_cast<uint64_t>(id) << 8) | static_cast<uint64_t>(level & 0xFF);
    auto it = g_names.find(key);
    if (it != g_names.end()) return it->second;
    std::string n = LookUp(game, id, level, now);
    if (!n.empty()) g_names[key] = n;  // a miss is tried again (the repository may not be found yet)
    return n;
}

// ---- State (render thread unless noted)

enum class Phase { Idle, Open, Releasing, Jumping };

struct Event {
    bool isChar;
    int value;
};

std::mutex g_mutex;  // g_events, g_test*, g_view
std::vector<Event> g_events;
std::atomic<int> g_testOpen{0};  // 1 keyboard, 2 pad
std::atomic<bool> g_testReadWanted{false}, g_testReadDone{false};
TestView g_testRead;  // under g_mutex

std::atomic<Phase> g_phase{Phase::Idle};
std::atomic<bool> g_plate{false};
std::atomic<bool> g_plateClicked{false};
std::atomic<int> g_left{0}, g_top{0}, g_right{0}, g_bottom{0};  // the plate, client pixels

codexitem::ItemList g_list;          // the open list, read in full when the page opened
std::vector<std::string> g_display;  // names as shown
std::vector<std::string> g_folded;
std::vector<int> g_results;
int g_selected = 0;      // position in g_results
int g_firstShown = 0;    // the first result row shown
std::string g_query, g_lastQuery;
bool g_replaceOnType = false;
bool g_padOrigin = false;
bool g_boardFocus = false;
int g_boardRow = 0, g_boardCol = 0;
ULONGLONG g_openedAt = 0, g_phaseAt = 0;
int g_target = -1;          // the chosen list index
uint32_t g_targetId = 0;
int g_jumpStep = 0;
WORD g_pressPad = 0;
WORD g_pressKey = 0;
bool g_pressByKey = false;
// Step mode (the jump's sure way): one menu step at a time toward the target, read back after each, until the game's
// own cursor is on it. Run 4 (2026-11-13): writing the list position moved the games' item models but not what they
// show, so a written cursor and the highlighted item disagreed; the games' own moves keep both in step.
int g_steps = 0, g_stuck = 0, g_lastStepCursor = -1;
ULONGLONG g_stepsAt = 0;
std::string g_lastJump;
int g_lastCursor = -1, g_lastCount = 0, g_lastColumns = 1;

// Pad edges with repeat (d-pad and left stick as directions).
WORD g_lastPad = 0;
WORD g_heldDir = 0;
ULONGLONG g_dirSince = 0, g_dirLast = 0;
bool g_lastOpenKey = false;

int Columns() {
    if (g_game == GameId::Ds2) return g_cfg.ds2Columns;
    return g_list.columns >= 1 ? g_list.columns : 1;
}

void Block(bool on) {
    xinput::SetBlockGame(on);
    gamegate::SetClosed(on);
}

void Rerank() {
    g_results = model::Rank(g_query, g_folded);
    // Empty cells never match a query (they have no name); with no query everything shows, empty cells left out.
    g_results.erase(std::remove_if(g_results.begin(), g_results.end(), [](int i) { return g_display[i].empty(); }),
                    g_results.end());
    g_selected = 0;
    g_firstShown = 0;
}

bool OpenPage(bool pad, ULONGLONG now) {
    codexitem::ItemList list;
    if (!codexitem::ReadList(g_game, now, list, true) || list.count <= 0) {
        Log("inv search: open refused: no item list readable");
        return false;
    }
    if (g_game == GameId::Ds2) LoadDs2Names();
    g_list = list;
    g_display.assign(list.count, "");
    g_folded.assign(list.count, "");
    int named = 0;
    ULONGLONG t0 = GetTickCount64();
    for (int i = 0; i < list.count; i++) {
        g_display[i] = NameOf(g_game, list.ids[i], i < static_cast<int>(list.levels.size()) ? list.levels[i] : 0, now);
        g_folded[i] = model::Fold(g_display[i]);
        if (!g_display[i].empty()) named++;
    }
    g_query = g_lastQuery;
    g_replaceOnType = !g_query.empty();
    g_padOrigin = pad;
    g_boardFocus = pad;
    g_boardRow = g_boardCol = 0;
    Rerank();
    Block(true);
    g_phase = Phase::Open;
    g_openedAt = now;
    Log("inv search: open (%s) on %s: %d entries, %d named in %llu ms, cursor %d, columns %d", pad ? "pad" : "keyboard",
        list.cls ? list.cls : "?", list.count, named, GetTickCount64() - t0, list.cursor, Columns());
    if (named == 0 && list.count > 0) Log("inv search: no names found (first id 0x%08X)", list.ids[0]);
    return true;
}

// Closes the page; the game gets its input back once the key or button that closed it is up (Releasing), so Esc or B
// does not close the game's menu too.
void ClosePage(const char* why) {
    g_lastQuery = g_query;
    g_target = -1;
    g_phase = Phase::Releasing;
    g_phaseAt = GetTickCount64();
    Log("inv search: closed (%s)", why);
}

void Choose(ULONGLONG now) {
    if (g_selected < 0 || g_selected >= static_cast<int>(g_results.size())) return;
    g_target = g_results[g_selected];
    g_targetId = g_list.ids[g_target];
    g_lastQuery = g_query;
    g_phase = Phase::Releasing;
    g_phaseAt = now;
    Log("inv search: chose \"%s\" (index %d, id 0x%08X) for \"%s\"", g_display[g_target].c_str(), g_target, g_targetId,
        g_query.c_str());
}

void TypeChar(char c) {
    if (g_replaceOnType) {
        g_query.clear();
        g_replaceOnType = false;
    }
    if (g_query.size() < 40) g_query.push_back(c);
    Rerank();
}

void Backspace(bool word) {
    if (g_replaceOnType) {
        g_query.clear();
        g_replaceOnType = false;
    } else if (word) {
        while (!g_query.empty() && g_query.back() == ' ') g_query.pop_back();
        while (!g_query.empty() && g_query.back() != ' ') g_query.pop_back();
    } else if (!g_query.empty()) {
        g_query.pop_back();
    }
    Rerank();
}

void MoveSelection(int delta) {
    int n = static_cast<int>(g_results.size());
    if (n == 0) return;
    g_selected = std::max(0, std::min(n - 1, g_selected + delta));
}

void HandleKey(int vk, ULONGLONG now) {
    bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
    switch (vk) {
        case VK_ESCAPE: ClosePage("Esc"); return;
        case VK_RETURN: Choose(now); return;
        case VK_UP: MoveSelection(-1); g_boardFocus = false; g_replaceOnType = false; return;
        case VK_DOWN: MoveSelection(1); g_boardFocus = false; g_replaceOnType = false; return;
        case VK_PRIOR: MoveSelection(-8); return;
        case VK_NEXT: MoveSelection(8); return;
        case VK_HOME: if (ctrl) g_selected = 0; return;
        case VK_END: if (ctrl) MoveSelection(1 << 20); return;
        case VK_BACK: Backspace(ctrl); return;
        case VK_DELETE: g_query.clear(); g_replaceOnType = false; Rerank(); return;
        default: return;
    }
}

void HandleChar(int c) {
    // Printable ASCII (the names are English); "/" is the open key and never typed.
    if (c < 0x20 || c > 0x7E || c == '/') return;
    TypeChar(static_cast<char>(c));
}

void PressBoardKey(ULONGLONG now) {
    const std::string& key = model::Board()[g_boardRow][g_boardCol];
    if (key == model::kSpaceKey) TypeChar(' ');
    else if (key == model::kDeleteKey) Backspace(false);
    else if (key == model::kDoneKey) {
        if (g_results.size() == 1) Choose(now);
        else if (!g_results.empty()) g_boardFocus = false;
    } else {
        char c = key[0];
        if (c >= 'A' && c <= 'Z') c = static_cast<char>(c - 'A' + 'a');
        TypeChar(c);
    }
}

// The real pad (before the game's reads are blocked): presses, with repeat for directions.
void HandlePad(const xinput::Pad& pad, ULONGLONG now) {
    WORD buttons = pad.connected ? pad.buttons : 0;
    WORD dir = buttons & 0x000F;
    const SHORT dz = 16000;
    if (pad.connected) {
        if (pad.ly > dz) dir |= 0x0001;
        if (pad.ly < -dz) dir |= 0x0002;
        if (pad.lx < -dz) dir |= 0x0004;
        if (pad.lx > dz) dir |= 0x0008;
    }
    WORD pressed = buttons & ~g_lastPad;
    g_lastPad = buttons;
    // Directions: the first step at once, then after 380 ms every 70 ms.
    WORD stepDir = 0;
    if (dir != g_heldDir) {
        g_heldDir = dir;
        g_dirSince = g_dirLast = now;
        stepDir = dir;
    } else if (dir && now - g_dirSince > 380 && now - g_dirLast >= 70) {
        g_dirLast = now;
        stepDir = dir;
    }
    if (stepDir) {
        int dx = (stepDir & 0x0008) ? 1 : (stepDir & 0x0004) ? -1 : 0;
        int dy = (stepDir & 0x0002) ? 1 : (stepDir & 0x0001) ? -1 : 0;
        if (g_boardFocus) model::BoardStep(g_boardRow, g_boardCol, dx, dy);
        else MoveSelection(dy);
    }
    if (pressed & 0x1000) {  // A
        if (g_boardFocus) PressBoardKey(now);
        else Choose(now);
    }
    if (g_phase != Phase::Open) return;
    if (pressed & 0x2000) {  // B
        if (!g_boardFocus && g_padOrigin) g_boardFocus = true;
        else ClosePage("B");
        return;
    }
    if (pressed & 0x4000) Backspace(false);                                // X
    if (pressed & 0x8000) g_boardFocus = g_boardFocus && !g_results.empty() ? false : true;  // Y: results <-> board
    if (pressed & 0x0010) Choose(now);                                      // START
    if (pressed & 0x0100) MoveSelection(-8);                                // LB
    if (pressed & 0x0200) MoveSelection(8);                                 // RB
}

bool OpenKeyDown(bool gameHasFocus) {
    if (!gameHasFocus) return false;
    bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0, alt = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
    bool down = (!ctrl && !alt && (GetAsyncKeyState(static_cast<int>(g_cfg.key)) & 0x8000)) ||
                (ctrl && !alt && (GetAsyncKeyState('F') & 0x8000));
    bool edge = down && !g_lastOpenKey;
    g_lastOpenKey = down;
    return edge;
}

// ---- The jump (render thread, timed steps)

void StartPress(int dx, int dy) {
    g_pressByKey = !g_padOrigin;
    if (g_game == GameId::Dsr) g_pressByKey = true;
    g_pressPad = dx > 0 ? 0x0008 : dx < 0 ? 0x0004 : dy > 0 ? 0x0002 : 0x0001;
    g_pressKey = dx > 0 ? VK_RIGHT : dx < 0 ? VK_LEFT : dy > 0 ? VK_DOWN : VK_UP;
    if (g_game == GameId::Dsr) {
        // DSR takes its menu keys as real key events (codex-links run 10); one arrow, only to its own window.
        WORD vk = g_pressKey;
        HANDLE t = CreateThread(
            nullptr, 0, [](LPVOID p) -> DWORD {
                keyboard::Tap(static_cast<WORD>(reinterpret_cast<uintptr_t>(p)), 60);
                return 0;
            },
            reinterpret_cast<LPVOID>(static_cast<uintptr_t>(vk)), 0, nullptr);
        if (t) CloseHandle(t);
    } else if (g_pressByKey) {
        gamegate::SetBootKey(0);
        gamegate::SetBootKeys(true);
    } else {
        xinput::SetFakeButtons(0);
        xinput::SetPresent(true);
    }
}

void FinishJump(int cursor) {
    Log("inv search: jump to %d (\"%s\"): %s; cursor now %d", g_target,
        g_target >= 0 && g_target < static_cast<int>(g_display.size()) ? g_display[g_target].c_str() : "", g_lastJump.c_str(),
        cursor);
    g_phase = Phase::Idle;
}

// The press devices back to the player (step mode turns them on for its presses).
void EndPress() {
    if (g_game == GameId::Dsr) return;
    gamegate::SetBootKey(0);
    gamegate::SetBootKeys(false);
    xinput::SetFakeButtons(0);
    xinput::SetPresent(false);
}

// The player is pressing something real: step mode stops at once (they have the menu back).
bool RealInputNow() {
    xinput::Pad pad = xinput::LastRealPad();
    if (pad.connected && pad.buttons) return true;
    if (g_game == GameId::Dsr) return false;  // DSR's steps are real key events themselves (keyboard::Tap)
    for (int vk : {VK_UP, VK_DOWN, VK_LEFT, VK_RIGHT, VK_RETURN, VK_ESCAPE, VK_BACK})
        if (GetAsyncKeyState(vk) & 0x8000) return true;
    return false;
}

void StepPress(int dx, int dy) {
    WORD pad = dx > 0 ? 0x0008 : dx < 0 ? 0x0004 : dy > 0 ? 0x0002 : 0x0001;
    WORD vk = dx > 0 ? VK_RIGHT : dx < 0 ? VK_LEFT : dy > 0 ? VK_DOWN : VK_UP;
    if (g_game == GameId::Dsr) {
        HANDLE th = CreateThread(
            nullptr, 0, [](LPVOID p) -> DWORD {
                keyboard::Tap(static_cast<WORD>(reinterpret_cast<uintptr_t>(p)), 40);
                return 0;
            },
            reinterpret_cast<LPVOID>(static_cast<uintptr_t>(vk)), 0, nullptr);
        if (th) CloseHandle(th);
        return;
    }
    if (g_pressByKey) {
        gamegate::SetBootKeys(true);
        gamegate::SetBootKey(vk);
    } else {
        xinput::SetPresent(true);
        xinput::SetFakeButtons(pad);
    }
}

void StartSteps(ULONGLONG now) {
    g_steps = 0;
    g_stuck = 0;
    g_lastStepCursor = -1;
    g_stepsAt = now;
    // DS2's menus read no boot keys (run 5): its steps are pad presses whoever opened the page.
    g_pressByKey = g_game == GameId::Dsr || (!g_padOrigin && g_game != GameId::Ds2);
    if (g_game != GameId::Dsr) {
        if (g_pressByKey) {
            gamegate::SetBootKey(0);
            gamegate::SetBootKeys(true);
        } else {
            xinput::SetFakeButtons(0);
            xinput::SetPresent(true);
        }
    }
    g_jumpStep = 4;
    g_phaseAt = now;
}

void JumpTick(ULONGLONG now) {
    ULONGLONG t = now - g_phaseAt;
    codexitem::ItemList list;
    switch (g_jumpStep) {
        case 0: {
            if (!codexitem::ReadList(g_game, now, list, false) || list.menu != g_list.menu || list.count != g_list.count) {
                g_lastJump = "list changed before the jump";
                Log("inv search: jump: %s", g_lastJump.c_str());
                g_phase = Phase::Idle;
                return;
            }
            g_list.cursor = list.cursor;
            g_list.top = list.top;
            g_list.cursorRow = list.cursorRow;
            if (list.cursor == g_target) {
                g_lastJump = "already there";
                FinishJump(list.cursor);
                return;
            }
            // DS2: its own steps only (its view keeps its cursor apart from the field the search reads, run 5).
            model::ViewJump plan;
            if (g_cfg.press && g_game != GameId::Ds2)
                plan = model::PlanViewJump(g_target, list.count, Columns(), list.top, list.rowsShown, list.cursor);
            if (plan.neighbor < 0) {
                g_lastJump = "steps from " + std::to_string(list.cursor);
                StartSteps(now);
                return;
            }
            bool ok = codexitem::SetCursor(g_game, list, plan.neighbor, plan.top);
            char buf[192];
            snprintf(buf, sizeof(buf), "press %d -> next to it %d (first row %d -> %d of %d shown), then %s (%s)", list.cursor,
                     plan.neighbor, list.top, plan.top >= 0 ? plan.top : list.top, list.rowsShown,
                     plan.dx > 0 ? "right" : plan.dx < 0 ? "left" : plan.dy > 0 ? "down" : "up", ok ? "set" : "set failed");
            g_lastJump = buf;
            if (!ok) {
                StartSteps(now);
                return;
            }
            StartPress(plan.dx, plan.dy);
            g_jumpStep = 1;
            g_phaseAt = now;
            return;
        }
        case 1:  // the press: neutral first (an edge), then held about 100 ms
            if (g_game == GameId::Dsr) {
                if (t > 60) g_jumpStep = 2;
                return;
            }
            if (t >= 50 && t < 160) {
                if (g_pressByKey) gamegate::SetBootKey(g_pressKey);
                else xinput::SetFakeButtons(g_pressPad);
            } else if (t >= 160) {
                if (g_pressByKey) gamegate::SetBootKey(0);
                else xinput::SetFakeButtons(0);
                g_jumpStep = 2;
                g_phaseAt = now;
            }
            return;
        case 2:
            if (t < 140) return;
            if (g_game != GameId::Dsr) {
                if (g_pressByKey) gamegate::SetBootKeys(false);
                else xinput::SetPresent(false);
            }
            g_jumpStep = 3;
            g_phaseAt = now;
            return;
        case 3: {
            if (t < 120) return;
            bool read = codexitem::ReadList(g_game, now, list, false);
            int cursor = read ? list.cursor : -1;
            if (cursor != g_target && read && list.menu == g_list.menu) {
                g_lastJump += "; the cursor read " + std::to_string(cursor) + " after it, stepping";
                StartSteps(now);
                return;
            }
            FinishJump(cursor);
            return;
        }
        case 4: {  // step mode: read, then one press toward the target
            if (t < (g_game == GameId::Dsr ? 110u : g_game == GameId::Ds2 ? 90u : 45u)) return;
            bool read = codexitem::ReadList(g_game, now, list, false);
            if (!read || list.menu != g_list.menu || list.count != g_list.count) {
                g_lastJump += "; the list changed while stepping";
                EndPress();
                FinishJump(read ? list.cursor : -1);
                return;
            }
            int cursor = list.cursor;
            if (cursor == g_target) {
                char buf[64];
                snprintf(buf, sizeof(buf), "; there after %d step(s)", g_steps);
                g_lastJump += buf;
                EndPress();
                FinishJump(cursor);
                return;
            }
            if (g_steps > 0) {
                if (cursor == g_lastStepCursor) g_stuck++;
                else g_stuck = 0;
            }
            if (g_stuck == 3 && g_pressByKey && g_game != GameId::Dsr) {
                // The game took no arrow key: the pad (its menus always read it).
                g_lastJump += "; keys not read, pad";
                EndPress();
                g_pressByKey = false;
                xinput::SetFakeButtons(0);
                xinput::SetPresent(true);
                g_stuck = 0;
            }
            if (g_stuck >= 6 || now - g_stepsAt > 30000 || g_steps > 2500 || RealInputNow()) {
                g_lastJump += g_stuck >= 6 ? "; the game took no step" : RealInputNow() ? "; stopped: real input" : "; gave up (time)";
                EndPress();
                FinishJump(cursor);
                return;
            }
            int cols = Columns() > 0 ? Columns() : 1;
            int dx = 0, dy = 0;
            if (cols > 1 && cursor / cols != g_target / cols) dy = g_target / cols > cursor / cols ? 1 : -1;
            else if (cols > 1) dx = g_target > cursor ? 1 : -1;
            else dy = g_target > cursor ? 1 : -1;
            g_lastStepCursor = cursor;
            g_steps++;
            StepPress(dx, dy);
            g_jumpStep = 5;
            g_phaseAt = now;
            return;
        }
        case 5:  // the step's press held, then released
            if (g_game == GameId::Dsr) {
                g_jumpStep = 4;
                g_phaseAt = now;
                return;
            }
            if (t >= (g_game == GameId::Ds2 ? 90u : 40u)) {
                if (g_pressByKey) gamegate::SetBootKey(0);
                else xinput::SetFakeButtons(0);
                g_jumpStep = 4;
                g_phaseAt = now;
            }
            return;
    }
}

ImU32 Col(unsigned rgb, float a = 1.0f) {
    return IM_COL32((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF, static_cast<int>(a * 255));
}

const char* StyleName(GameId g) { return g == GameId::Dsr ? "dsr" : g == GameId::Ds2 ? "ds2" : "ds3"; }

// The pad glyph in a ring (as the Codex plate draws R).
void Glyph(ImDrawList* dl, ImFont* font, float size, ImVec2 at, const char* label, ImU32 ring, ImU32 text) {
    float r = size * 0.62f;
    ImVec2 c(at.x + r, at.y + size * 0.5f);
    dl->AddCircleFilled(c, r, IM_COL32(11, 10, 9, 230), 24);
    dl->AddCircle(c, r, ring, 24, 1.5f);
    ImVec2 ls = font->CalcTextSizeA(size * 0.72f, FLT_MAX, 0, label);
    dl->AddText(font, size * 0.72f, ImVec2(c.x - ls.x * 0.5f, c.y - ls.y * 0.5f), text, label);
}

float KeyCap(ImDrawList* dl, ImFont* font, float size, ImVec2 at, const char* label, ImU32 border, ImU32 text) {
    ImVec2 ks = font->CalcTextSizeA(size, FLT_MAX, 0, label);
    float pad = size * 0.3f;
    dl->AddRect(at, ImVec2(at.x + ks.x + pad * 2, at.y + size * 1.15f), border, 2.0f);
    dl->AddText(font, size, ImVec2(at.x + pad, at.y + size * 0.06f), text, label);
    return ks.x + pad * 2;
}

void DrawPlate(ImFont* title, ImFont* body, float sx, float sy) {
    ImGuiIO& io = ImGui::GetIO();
    ImDrawList* dl = ImGui::GetForegroundDrawList();
    const float k = io.DisplaySize.y / 1080.0f;
    const float fs = 19 * k;
    ImFont* tf = title ? title : ImGui::GetFont();
    ImFont* bf = body ? body : ImGui::GetFont();
    const unsigned kGold = 0xC9A55C, kBone = 0xE8DCC4, kText = 0xD8D0C0, kDim = 0x8F8676;
    const char* label = "SEARCH";
    char key[8] = "/";
    if (g_cfg.key != VK_OEM_2) {
        UINT ch = MapVirtualKeyW(g_cfg.key, MAPVK_VK_TO_CHAR);
        if (g_cfg.key >= VK_F1 && g_cfg.key <= VK_F12) snprintf(key, sizeof(key), "F%u", g_cfg.key - VK_F1 + 1);
        else if (ch >= 0x20 && ch < 0x7F) snprintf(key, sizeof(key), "%c", static_cast<char>(ch));
    }
    ImVec2 ls = tf->CalcTextSizeA(fs, FLT_MAX, 0, label);
    ImVec2 ks = bf->CalcTextSizeA(fs, FLT_MAX, 0, key);
    float padX = 14 * k, padY = 8 * k, glyph = fs * 1.24f, gap = 10 * k;
    float w = padX * 2 + glyph + gap + ls.x + gap * 1.2f + ks.x + fs * 0.6f;
    float h = padY * 2 + fs * 1.15f;
    ImVec2 p0(io.DisplaySize.x * g_cfg.plateX, io.DisplaySize.y * g_cfg.plateY - h), p1(p0.x + w, p0.y + h);
    dl->AddRectFilled(p0, p1, IM_COL32(12, 11, 10, 224), 2.0f * k);
    dl->AddRect(p0, p1, Col(kGold, 0.45f), 2.0f * k);
    float x = p0.x + padX, y = p0.y + padY;
    Glyph(dl, bf, fs * 1.1f, ImVec2(x, y - fs * 0.02f), "L", Col(kGold), Col(kBone));
    x += glyph + gap;
    // A small magnifier before the word.
    dl->AddText(tf, fs, ImVec2(x, y + fs * 0.04f), Col(kGold), label);
    x += ls.x + gap * 1.2f;
    KeyCap(dl, bf, fs, ImVec2(x, y), key, Col(kDim), Col(kText));
    g_left = static_cast<int>(p0.x * sx);
    g_top = static_cast<int>(p0.y * sy);
    g_right = static_cast<int>(p1.x * sx);
    g_bottom = static_cast<int>(p1.y * sy);
}

void DrawPage(ImFont* title, ImFont* body) {
    ImGuiIO& io = ImGui::GetIO();
    ImDrawList* dl = ImGui::GetForegroundDrawList();
    const ImVec2 D = io.DisplaySize;
    const float k = D.y / 1080.0f;
    const GameId g = g_game;
    const menu_style::Style* st = menu_style::Get(StyleName(g));
    const ImU32 text = plate::TextColor(g), dim = plate::DimColor(g), accent = plate::AccentColor(g);
    const ImU32 headerCol = st && st->header ? st->header : text;
    ImFont* tf = title ? title : ImGui::GetFont();
    ImFont* bf = body ? body : ImGui::GetFont();
    ImVec2 l0(D.x * g_cfg.area.x0, D.y * g_cfg.area.y0), l1(D.x * g_cfg.area.x1, D.y * g_cfg.area.y1);
    if (l1.y > D.y - 12 * k) l1.y = D.y - 12 * k;

    // The game's look, as the travel pages: an opaque ground, the frame, DSR's rails.
    dl->AddRectFilled(l0, l1, st && st->backdrop ? (st->backdrop | IM_COL32_A_MASK) : IM_COL32(8, 7, 6, 255));
    plate::Panel(dl, g, l0, l1, k);
    const menu_style::Sprite* panelArt = st ? st->Find("panel") : nullptr;
    float pad = (st && st->paddingPx ? st->paddingPx : 26) * k;
    if (panelArt && panelArt->slice[0] * k + 8 * k > pad) pad = panelArt->slice[0] * k + 8 * k;
    if (const menu_style::Sprite* rail = st ? st->Find("rail") : nullptr) {
        float rw = rail->width * k * 0.5f, inset = 6 * k;
        menu_style::Sprite right = *rail;
        std::swap(right.uv[0], right.uv[2]);
        menu_style::Draw(dl, *rail, ImVec2(l0.x + inset, l0.y + inset), ImVec2(l0.x + inset + rw, l1.y - inset), k * 0.5f);
        menu_style::Draw(dl, right, ImVec2(l1.x - inset - rw, l0.y + inset), ImVec2(l1.x - inset, l1.y - inset), k * 0.5f);
        if (rw + 14 * k > pad) pad = rw + 14 * k;
    }
    const float rowFs = (st && st->fontPx ? st->fontPx : 26) * k;
    const float titleFs = (st && st->headerFontPx ? st->headerFontPx : 28) * k;
    const float rowH = (st && st->rowPx ? st->rowPx : 40) * k;
    const float smallFs = rowFs * 0.78f;
    float y = l0.y + pad * 0.8f;
    if (g == GameId::Ds2 && panelArt && panelArt->slice[1] * k > y - l0.y) y = l0.y + panelArt->slice[1] * k;
    const float x0 = l0.x + pad, x1 = l1.x - pad;

    // Title row: "Search" and the count.
    if (const menu_style::Sprite* header = st ? st->Find("header") : nullptr)
        menu_style::Draw(dl, *header, ImVec2(l0.x + pad * 0.5f, y - titleFs * 0.25f), ImVec2(l1.x - pad * 0.5f, y + titleFs * 1.35f), k);
    dl->AddText(tf, titleFs, ImVec2(x0, y), headerCol, "Search");
    char count[48];
    int named = 0;
    for (const auto& n : g_display)
        if (!n.empty()) named++;
    if (g_query.empty() || g_replaceOnType) snprintf(count, sizeof(count), "%d items", named);
    else snprintf(count, sizeof(count), "%d of %d", static_cast<int>(g_results.size()), named);
    ImVec2 cs = bf->CalcTextSizeA(smallFs, FLT_MAX, 0, count);
    dl->AddText(bf, smallFs, ImVec2(x1 - cs.x, y + (titleFs - smallFs) * 0.6f), dim, count);
    y += titleFs * 1.55f;
    if (const menu_style::Sprite* bar = st ? st->Find("bar") : nullptr) {
        float bh = bar->height * k * 0.5f;
        menu_style::Draw(dl, *bar, ImVec2(l0.x + pad * 0.6f, y - titleFs * 0.2f), ImVec2(l1.x - pad * 0.6f, y - titleFs * 0.2f + bh), k * 0.5f);
        y += bh;
    }

    // The field: a sunken box with the query (selected text when typing replaces it) and a caret.
    const float fieldH = rowFs * 1.6f;
    ImVec2 f0(x0, y), f1(x1, y + fieldH);
    dl->AddRectFilled(f0, f1, IM_COL32(0, 0, 0, 150), 2 * k);
    dl->AddRect(f0, f1, (g_boardFocus || !g_padOrigin) ? accent : dim, 2 * k, 0, 1.5f * k);
    float tx = f0.x + rowFs * 0.5f, ty = f0.y + (fieldH - rowFs) * 0.5f;
    // A magnifier: a ring and a handle.
    float mr = rowFs * 0.28f;
    ImVec2 mc(tx + mr, ty + rowFs * 0.45f);
    dl->AddCircle(mc, mr, dim, 20, 1.8f * k);
    dl->AddLine(ImVec2(mc.x + mr * 0.7f, mc.y + mr * 0.7f), ImVec2(mc.x + mr * 1.6f, mc.y + mr * 1.6f), dim, 2.2f * k);
    tx += mr * 2 + rowFs * 0.5f;
    if (g_query.empty()) {
        dl->AddText(bf, rowFs, ImVec2(tx, ty), dim, g_padOrigin ? "Type a name with the letters below" : "Type an item's name");
    } else {
        ImVec2 qs = bf->CalcTextSizeA(rowFs, FLT_MAX, 0, g_query.c_str());
        if (g_replaceOnType) dl->AddRectFilled(ImVec2(tx - 2 * k, ty), ImVec2(tx + qs.x + 2 * k, ty + rowFs * 1.1f), (accent & 0x00FFFFFF) | 0x70000000);
        dl->AddText(bf, rowFs, ImVec2(tx, ty), text, g_query.c_str());
        tx += qs.x;
    }
    if (!g_replaceOnType && ((GetTickCount64() - g_openedAt) / 530) % 2 == 0)
        dl->AddRectFilled(ImVec2(tx + 2 * k, ty + rowFs * 0.05f), ImVec2(tx + 3.5f * k, ty + rowFs * 1.05f), text);
    y = f1.y + rowFs * 0.6f;

    // The pad's letter board at the bottom, then the hints; the results fill what is between.
    const float hintFs = smallFs;
    const float hintH = hintFs * 2.0f;
    const auto& board = model::Board();
    const float keyH = rowFs * 1.45f;
    const float boardH = g_padOrigin ? keyH * board.size() + rowFs * 0.6f : 0;
    const float resultsBottom = l1.y - pad * 0.7f - hintH - boardH;

    // Results.
    const int n = static_cast<int>(g_results.size());
    int rows = std::max(1, static_cast<int>((resultsBottom - y) / rowH));
    if (g_selected < g_firstShown) g_firstShown = g_selected;
    if (g_selected >= g_firstShown + rows) g_firstShown = g_selected - rows + 1;
    if (g_firstShown > std::max(0, n - rows)) g_firstShown = std::max(0, n - rows);
    const menu_style::Sprite* select = st ? st->Find("select") : nullptr;
    const float rowsTop = y;
    if (n == 0) {
        dl->AddText(bf, rowFs, ImVec2(x0, y + rowH * 0.2f), dim, named ? "No item here by that name" : "No item names could be read");
    }
    for (int r = 0; r < rows && g_firstShown + r < n; r++) {
        int pos = g_firstShown + r;
        int idx = g_results[pos];
        ImVec2 a(l0.x + pad * 0.6f, y), b(l1.x - pad * 0.6f, y + rowH);
        bool on = pos == g_selected;
        if (on) {
            if (select && select->height > 30) {
                menu_style::Draw(dl, *select, a, b, k);
            } else {
                dl->AddRectFilled(a, b, (accent & 0x00FFFFFF) | (g_boardFocus ? 0x30000000 : 0x60000000));
                if (select) menu_style::Draw(dl, *select, ImVec2(a.x, b.y - 5 * k), ImVec2(b.x, b.y), k * 0.5f);
                else dl->AddRectFilled(ImVec2(a.x, b.y - 2 * k), ImVec2(b.x, b.y), accent);
            }
        }
        const std::string& name = g_display[idx];
        // The matched words lit: draw the name, then the part matching the query again in the accent.
        dl->AddText(bf, rowFs, ImVec2(x0, y + (rowH - rowFs) * 0.5f), on ? text : (text & 0x00FFFFFF) | 0xE0000000, name.c_str());
        // The item's place in the game's list (its cell or row), small and dim at the right.
        char where[24];
        int cols = Columns();
        if (cols > 1) snprintf(where, sizeof(where), "row %d", idx / cols + 1);
        else snprintf(where, sizeof(where), "#%d", idx + 1);
        ImVec2 ws = bf->CalcTextSizeA(hintFs, FLT_MAX, 0, where);
        dl->AddText(bf, hintFs, ImVec2(x1 - ws.x, y + (rowH - hintFs) * 0.5f), dim, where);
        y += rowH;
    }
    const float ax = x1 + pad * 0.35f, as = 6 * k;
    if (g_firstShown > 0) dl->AddTriangleFilled(ImVec2(ax - as, rowsTop + as * 1.5f), ImVec2(ax + as, rowsTop + as * 1.5f), ImVec2(ax, rowsTop), dim);
    if (g_firstShown + rows < n)
        dl->AddTriangleFilled(ImVec2(ax - as, resultsBottom - as * 1.5f), ImVec2(ax + as, resultsBottom - as * 1.5f), ImVec2(ax, resultsBottom), dim);

    // The letter board.
    if (g_padOrigin) {
        float by = resultsBottom + rowFs * 0.4f;
        dl->AddLine(ImVec2(x0, by - rowFs * 0.2f), ImVec2(x1, by - rowFs * 0.2f), (dim & 0x00FFFFFF) | 0x60000000, 1.0f * k);
        for (int r = 0; r < static_cast<int>(board.size()); r++) {
            int cols = static_cast<int>(board[r].size());
            float kw = (x1 - x0) / cols;
            for (int c = 0; c < cols; c++) {
                const std::string& key = board[r][c];
                ImVec2 a(x0 + c * kw + 2 * k, by + r * keyH + 2 * k), b(x0 + (c + 1) * kw - 2 * k, by + (r + 1) * keyH - 2 * k);
                bool on = g_boardFocus && r == g_boardRow && c == g_boardCol;
                dl->AddRectFilled(a, b, on ? (accent & 0x00FFFFFF) | 0xB0000000 : IM_COL32(0, 0, 0, 110), 2 * k);
                dl->AddRect(a, b, on ? accent : (dim & 0x00FFFFFF) | 0x50000000, 2 * k);
                const char* label = key == model::kSpaceKey ? "Space" : key == model::kDeleteKey ? "Del" : key == model::kDoneKey ? "OK" : key.c_str();
                float lf = key.size() > 1 ? hintFs : rowFs;
                ImVec2 s = bf->CalcTextSizeA(lf, FLT_MAX, 0, label);
                dl->AddText(bf, lf, ImVec2((a.x + b.x - s.x) * 0.5f, (a.y + b.y - s.y) * 0.5f), on ? text : dim, label);
            }
        }
    }

    // Hints.
    float hy = l1.y - pad * 0.7f - hintFs * 1.25f;
    const char* hints = g_padOrigin ? (g_boardFocus ? "A  Type     X  Delete     Y  Results     START  Select     B  Back"
                                                    : "A  Select     Y  Letters     X  Delete     B  Letters")
                                    : "Enter  Select     Up / Down  Choose     Esc  Back";
    dl->AddText(bf, hintFs, ImVec2(x0, hy), dim, hints);
}

}  // namespace

void Configure(GameId game) {
    std::call_once(g_configOnce, [game] {
        g_game = game;
        LoadConfig(game);
    });
}

bool Enabled() { return g_cfg.enabled && g_game != GameId::Unknown; }

bool Busy() { return g_phase != Phase::Idle; }

void Cancel() {
    Phase p = g_phase;
    if (p == Phase::Open || p == Phase::Releasing) {
        g_phase = Phase::Idle;
        Log("inv search: closed (the overlay came up)");
        // The overlay sets the gate itself now.
    }
}

bool Update(ULONGLONG now, bool busy, bool gameHasFocus) {
    if (!Enabled()) return false;
    // Events from the window thread and the self-test.
    std::vector<Event> events;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        events.swap(g_events);
    }
    int testOpen = g_testOpen.exchange(0);
    if (g_testReadWanted.exchange(false)) {
        TestView v;
        codexitem::ItemList list;
        if (codexitem::ReadList(g_game, now, list, true)) {
            if (g_game == GameId::Ds2) LoadDs2Names();
            v.count = list.count;
            v.menu = list.menu;
            v.cursor = list.cursor;
            v.columns = g_game == GameId::Ds2 ? g_cfg.ds2Columns : list.columns;
            v.ids = list.ids;
            for (int i = 0; i < list.count; i++)
                v.names.push_back(NameOf(g_game, list.ids[i], i < static_cast<int>(list.levels.size()) ? list.levels[i] : 0, now));
        }
        std::lock_guard<std::mutex> lock(g_mutex);
        g_testRead = v;
        g_testReadDone = true;
    }
    xinput::Pad pad = xinput::LastRealPad();
    WORD padPressed = pad.connected ? pad.buttons & ~g_lastPad : 0;

    Phase phase = g_phase;
    if (phase == Phase::Idle) {
        g_lastPad = pad.connected ? pad.buttons : 0;
        codexitem::ItemList list;
        bool have = !busy && codexitem::ReadList(g_game, now, list, false) && list.count > 0;
        if (have) {
            g_lastCursor = list.cursor;
            g_lastCount = list.count;
            g_lastColumns = list.columns;
        }
        bool openKey = OpenKeyDown(gameHasFocus);
        g_plate = have;
        if (!have) {
            g_plateClicked = false;
            return false;
        }
        bool byPad = (padPressed & g_cfg.pad) != 0 || testOpen == 2;
        if (openKey || byPad || g_plateClicked.exchange(false) || testOpen == 1) {
            if (OpenPage(byPad, now)) {
                g_plate = false;
                return true;
            }
        }
        return true;
    }
    g_plate = false;
    if (busy && (phase == Phase::Open || phase == Phase::Releasing)) {
        g_phase = Phase::Idle;
        Log("inv search: closed (the overlay or a trip took the screen)");
        return false;
    }
    if (phase == Phase::Open) {
        // The list must still be the one searched (a menu that closed under the page closes it).
        codexitem::ItemList list;
        if (!codexitem::ReadList(g_game, now, list, false) || list.menu != g_list.menu) {
            g_phase = Phase::Idle;
            Block(false);
            Log("inv search: closed (the item list closed)");
            return false;
        }
        for (const Event& e : events) {
            if (g_phase != Phase::Open) break;
            if (e.isChar) HandleChar(e.value);
            else HandleKey(e.value, now);
        }
        if (g_phase == Phase::Open) HandlePad(pad, now);
        else g_lastPad = pad.connected ? pad.buttons : 0;
        return g_phase == Phase::Open;
    }
    if (phase == Phase::Releasing) {
        // The game's input comes back only once the key or button that chose is up (it must not read it as its own OK).
        bool held = (pad.connected && pad.buttons != 0) || (GetAsyncKeyState(VK_RETURN) & 0x8000) ||
                    (GetAsyncKeyState(VK_ESCAPE) & 0x8000);
        g_lastPad = pad.connected ? pad.buttons : 0;
        if (held && now - g_phaseAt < 1500) return false;
        Block(false);
        if (g_target < 0) {
            g_phase = Phase::Idle;
            return false;
        }
        g_phase = Phase::Jumping;
        g_phaseAt = now;
        g_jumpStep = 0;
        return false;
    }
    if (phase == Phase::Jumping) {
        g_lastPad = pad.connected ? pad.buttons : 0;
        JumpTick(now);
        return false;
    }
    return false;
}

void Draw(ImFont* title, ImFont* body, float sx, float sy) {
    Phase p = g_phase;
    if (p == Phase::Open) DrawPage(title, body);
    else if (p == Phase::Idle && g_plate) DrawPlate(title, body, sx, sy);
}

bool OnWindowMessage(UINT msg, WPARAM wp, LPARAM lp) {
    Phase p = g_phase;
    bool page = p == Phase::Open || p == Phase::Releasing;
    if (!page) {
        if (g_plate && (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP || msg == WM_LBUTTONDBLCLK)) {
            int x = static_cast<short>(LOWORD(lp)), y = static_cast<short>(HIWORD(lp));
            if (x >= g_left && x <= g_right && y >= g_top && y <= g_bottom) {
                if (msg == WM_LBUTTONDOWN) g_plateClicked = true;
                return true;
            }
        }
        return false;
    }
    switch (msg) {
        case WM_KEYDOWN:
        case WM_SYSKEYDOWN: {
            std::lock_guard<std::mutex> lock(g_mutex);
            g_events.push_back({false, static_cast<int>(wp)});
            return true;
        }
        case WM_CHAR: {
            std::lock_guard<std::mutex> lock(g_mutex);
            g_events.push_back({true, static_cast<int>(wp)});
            return true;
        }
        case WM_KEYUP:
        case WM_SYSKEYUP:
        case WM_SYSCHAR:
        case WM_DEADCHAR:
        case WM_LBUTTONDOWN:
        case WM_LBUTTONUP:
        case WM_LBUTTONDBLCLK:
        case WM_RBUTTONDOWN:
        case WM_RBUTTONUP:
        case WM_MBUTTONDOWN:
        case WM_MBUTTONUP:
        case WM_XBUTTONDOWN:
        case WM_XBUTTONUP:
            return true;
        case WM_MOUSEWHEEL: {
            int delta = GET_WHEEL_DELTA_WPARAM(wp);
            std::lock_guard<std::mutex> lock(g_mutex);
            g_events.push_back({false, delta > 0 ? VK_UP : VK_DOWN});
            return true;
        }
        case WM_INPUT: {
            RAWINPUT raw{};
            UINT size = sizeof(raw);
            if (GetRawInputData(reinterpret_cast<HRAWINPUT>(lp), RID_INPUT, &raw, &size, sizeof(RAWINPUTHEADER)) != static_cast<UINT>(-1) &&
                raw.header.dwType == RIM_TYPEKEYBOARD)
                return true;
            return false;
        }
        default:
            return false;
    }
}

TestView TestState() {
    TestView v;
    v.plate = g_plate;
    Phase p = g_phase;
    v.open = p == Phase::Open || p == Phase::Releasing;
    v.jumping = p == Phase::Releasing || p == Phase::Jumping;
    std::lock_guard<std::mutex> lock(g_mutex);
    v.padBoard = g_padOrigin && g_boardFocus;
    v.count = g_lastCount;
    v.cursor = g_lastCursor;
    v.columns = g_lastColumns;
    if (v.open) {
        v.query = g_query;
        v.results = g_results;
        v.selected = g_selected;
    }
    v.lastJump = g_lastJump;
    return v;
}

void TestOpen(bool pad) { g_testOpen = pad ? 2 : 1; }

void TestChar(char c) {
    std::lock_guard<std::mutex> lock(g_mutex);
    g_events.push_back({true, static_cast<unsigned char>(c)});
}

void TestKey(int vk) {
    std::lock_guard<std::mutex> lock(g_mutex);
    g_events.push_back({false, vk});
}

bool TestReadList(TestView& out) {
    g_testReadDone = false;
    g_testReadWanted = true;
    ULONGLONG end = GetTickCount64() + 3000;
    while (!g_testReadDone && GetTickCount64() < end) Sleep(20);
    if (!g_testReadDone) return false;
    std::lock_guard<std::mutex> lock(g_mutex);
    out.count = g_testRead.count;
    out.cursor = g_testRead.cursor;
    out.columns = g_testRead.columns;
    out.ids = g_testRead.ids;
    out.names = g_testRead.names;
    out.menu = g_testRead.menu;
    return out.count > 0;
}

}  // namespace invsearch
}  // namespace autoboot
