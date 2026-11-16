#include "inv_search.h"

#include <algorithm>
#include <utility>
#include <atomic>
#include <cstdio>
#include <cstring>
#include <map>
#include <mutex>
#include <vector>

#include "codex_item.h"
#include "codex_npc.h"
#include "gamegate.h"
#include "imgui.h"
#include "input.h"
#include "inv_search_model.h"
#include "log.h"
#include "native_ui.h"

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
    bool equip = true;  // choosing a result in an equipment slot's item list equips it (the game's own OK, pressed once)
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
    c.equip = IniString(L"equip", "1") != "0";
    // Tests: which prompts show whatever device was used last (pad | keyboard); the default follows the player.
    std::string prompts = IniString(L"prompts", "");
    if (prompts == "pad") nativeui::ForcePrompts(1);
    else if (prompts == "keyboard") nativeui::ForcePrompts(0);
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
    nativeui::Play(g_game, nativeui::Sound::Decide);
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
    nativeui::Play(g_game, nativeui::Sound::Back);
}

void Choose(ULONGLONG now) {
    if (g_selected < 0 || g_selected >= static_cast<int>(g_results.size())) return;
    g_target = g_results[g_selected];
    g_targetId = g_list.ids[g_target];
    g_lastQuery = g_query;
    g_phase = Phase::Releasing;
    g_phaseAt = now;
    nativeui::Play(g_game, nativeui::Sound::Decide);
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
    int to = std::max(0, std::min(n - 1, g_selected + delta));
    if (to != g_selected) nativeui::Play(g_game, nativeui::Sound::Move);
    g_selected = to;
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
        if (g_boardFocus) {
            int r0 = g_boardRow, c0 = g_boardCol;
            model::BoardStep(g_boardRow, g_boardCol, dx, dy);
            if (r0 != g_boardRow || c0 != g_boardCol) nativeui::Play(g_game, nativeui::Sound::Move);
        }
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

// The open list picks an item for an equipment slot (not the Inventory): choosing a search result there equips it.
bool EquipList() {
    if (!g_cfg.equip || !g_list.cls) return false;
    if (g_game == GameId::Ds3) return strstr(g_list.cls, "SelectMenu") != nullptr;
    if (g_game == GameId::Dsr) return strstr(g_list.cls, "EquipList") != nullptr;
    return false;
}

void FinishJump(int cursor) {
    Log("inv search: jump to %d (\"%s\"): %s; cursor now %d", g_target,
        g_target >= 0 && g_target < static_cast<int>(g_display.size()) ? g_display[g_target].c_str() : "", g_lastJump.c_str(),
        cursor);
    if (cursor == g_target && g_target >= 0 && EquipList() && g_jumpStep < 6) {
        // One press of the game's own OK on the item, once the list has settled: the game equips it itself.
        g_jumpStep = 6;
        g_phaseAt = GetTickCount64();
        return;
    }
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
        case 6:  // equip: the list settles, then the game's own OK goes down
            if (t < 220) return;
            if (RealInputNow()) {
                Log("inv search: equip skipped: real input");
                g_phase = Phase::Idle;
                return;
            }
            if (g_game == GameId::Dsr) {
                // DSR's menus take real key events; E is its OK.
                HANDLE th = CreateThread(
                    nullptr, 0, [](LPVOID) -> DWORD {
                        keyboard::Tap('E', 60);
                        return 0;
                    },
                    nullptr, 0, nullptr);
                if (th) CloseHandle(th);
            } else {
                xinput::SetPresent(true);
                xinput::SetFakeButtons(0x1000);  // A
            }
            Log("inv search: equip: OK pressed on \"%s\"", g_target < static_cast<int>(g_display.size()) ? g_display[g_target].c_str() : "");
            g_jumpStep = 7;
            g_phaseAt = now;
            return;
        case 7:
            if (t < 110) return;
            if (g_game != GameId::Dsr) {
                xinput::SetFakeButtons(0);
                xinput::SetPresent(false);
            }
            g_phase = Phase::Idle;
            return;
    }
}

const nativeui::Prompt kSearchPrompt{"l3", "L", "key_slash", "/", "Search"};

// The search's entry on the game's own key guide line (native_ui.h); a click on it opens the page.
void DrawPlate(ImFont* body, float sx, float sy) {
    ImGuiIO& io = ImGui::GetIO();
    const nativeui::Pen pen = nativeui::PenFor(g_game, body, io.DisplaySize.y / 1080.0f);
    nativeui::Prompt prompt = kSearchPrompt;
    static char key[8];
    if (g_cfg.key != VK_OEM_2) {
        // Another key than "/": its name on a drawn key cap.
        UINT ch = MapVirtualKeyW(g_cfg.key, MAPVK_VK_TO_CHAR);
        if (g_cfg.key >= VK_F1 && g_cfg.key <= VK_F12) snprintf(key, sizeof(key), "F%u", g_cfg.key - VK_F1 + 1);
        else if (ch >= 0x20 && ch < 0x7F) snprintf(key, sizeof(key), "%c", static_cast<char>(ch));
        else snprintf(key, sizeof(key), "?");
        prompt.keyIcon = nullptr;
        prompt.keyText = key;
    }
    ImVec4 r = nativeui::GuideEntry(ImGui::GetForegroundDrawList(), pen, prompt, io.DisplaySize);
    g_left = static_cast<int>(r.x * sx);
    g_top = static_cast<int>(r.y * sy);
    g_right = static_cast<int>(r.z * sx);
    g_bottom = static_cast<int>(r.w * sy);
}

void DrawPage(ImFont* body) {
    ImGuiIO& io = ImGui::GetIO();
    const ImVec2 D = io.DisplaySize;
    nativeui::SearchView v;
    v.game = g_game;
    v.display = D;
    v.l0 = ImVec2(D.x * g_cfg.area.x0, D.y * g_cfg.area.y0);
    v.l1 = ImVec2(D.x * g_cfg.area.x1, D.y * g_cfg.area.y1);
    v.query = g_query;
    v.replaceOnType = g_replaceOnType;
    v.padOrigin = g_padOrigin;
    v.boardFocus = g_boardFocus;
    v.boardRow = g_boardRow;
    v.boardCol = g_boardCol;
    v.names = &g_display;
    v.results = &g_results;
    v.selected = g_selected;
    v.firstShown = &g_firstShown;
    v.caret = ((GetTickCount64() - g_openedAt) / 530) % 2 == 0;
    v.equips = EquipList();
    nativeui::DrawSearchPage(ImGui::GetForegroundDrawList(), v, body);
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

bool PlateShown() { return g_plate && g_phase == Phase::Idle; }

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
            nativeui::GuideOnHelpLine(g_game == GameId::Ds3 && list.cls && strstr(list.cls, "SelectMenu") != nullptr);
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
    (void)title;
    if (p == Phase::Open) DrawPage(body);
    else if (p == Phase::Idle && g_plate) DrawPlate(body, sx, sy);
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
