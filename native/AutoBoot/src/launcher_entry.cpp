#include "launcher_entry.h"

#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <set>
#include <vector>

#include "input.h"
#include "log.h"
#include "memory.h"

// The class names below are read from the games' own RTTI (the executables on disk list them as
// ".?AV<name>@@" type descriptor names); no table or tool's code is used. MSVC x64 RTTI layout:
// vtable[-1] -> CompleteObjectLocator {signature 1, offset, cdOffset, RVA type descriptor,
// RVA class descriptor, RVA self}; the type descriptor's name starts at +0x10.

namespace autoboot {
namespace entry {

namespace {

const wchar_t* GameKey(GameId game) {
    switch (game) {
        case GameId::Ds3: return L"ds3";
        case GameId::Dsr: return L"dsr";
        case GameId::Ds2: return L"ds2";
        default: return L"unknown";
    }
}

// The start menu's top window in each game, and neighbours worth watching in a probe run.
const char* DefaultClasses(GameId game) {
    switch (game) {
        case GameId::Ds3: return "NewIngameTopMenuWindow@AppMenu";
        case GameId::Dsr: return "FrpgMenuDlgStartTab@NS_FRPG";
        // DS2: the start menu's top list. Its slot 34 runs only while the menu is up (slot probe 2026-11-05: 1071 and
        // 1551 calls in the two open windows, none while closed), counted alone (ds2_slots) and behind the input latch
        // (ds2_latch), since FeSceneInGameMenu and its context also run in the world.
        case GameId::Ds2: return "FeGroupInGameTopSelect";
        default: return "";
    }
}

const char* DefaultTravel(GameId game) {
    switch (game) {
        case GameId::Ds3: return "WarpSelectDialog@AppMenu";
        case GameId::Dsr: return "FrpgMenuDlgWarp@NS_FRPG";
        // DS2: the Travel list of areas. Its calls ran only while that list was up (travel probe 2026-11-05 02:10, seven
        // 4 s windows: 236 a window on slot 2, 944 on 33 and 34, none in the world or the bonfire menu).
        // FeGroupTestBonfireTransitionList (an area's bonfires) by name: not reached in that run.
        case GameId::Ds2: return "FeGroupTestBonfireTransitionTop,FeGroupTestBonfireTransitionList";
        default: return "";
    }
}

// The start menu's child pages: while one of them runs, the top window still ticks under it but is not the active
// page, so the plate hides (codex-links run 1, 2026-11-05: the plate stayed over DS3's Inventory and Equipment). DS3:
// none of them ran while only NewIngameTopMenuWindow was up (probe 2026-11-04, EquipTopMenuWindow and
// PlayerStatusMenu). DS2: FeGroupInGameMenuEquipTop called once as the menu opened, then nothing (slot probe
// 2026-11-04). DSR: by name only (its start menu has not opened in a test yet).
const char* DefaultCover(GameId game) {
    switch (game) {
        case GameId::Ds3:
            return "EquipTopMenuWindow@AppMenu,GaitemInventoryMenu@AppMenu,PlayerStatusMenu@AppMenu,MagicEquipMenu@AppMenu,"
                   "GestureMenu@AppMenu,OptionSettingTopDialog@AppMenu,GaitemSelectMenu@AppMenu,"
                   "GaitemBaseChangeDstSelectMenu@AppMenu";
        case GameId::Dsr:
            return "FrpgMenuDlgEquipment@NS_FRPG,FrpgMenuDlgInventory@NS_FRPG,FrpgMenuDlgIngameStatus@NS_FRPG,"
                   "FrpgMenuDlgGesture@NS_FRPG,FrpgMenuDlgSystem@NS_FRPG";
        // DS2: the page groups behind the start menu's icon row (RTTI, DarkSoulsII.exe): Equipment, Inventory, Status,
        // messages, Gestures, System settings, and the item lists those pages open. Seen covering in the real game
        // (2026-11-08 19:44): Equipment = FeGroupInGameMenuEquipTop + FeGroupInGameMenuEquipInfomationStatus, Inventory =
        // FeGroupInGameMenuInventory2, Status = FeGroupInGameMenuStatusStatus. The rest are by name, for the pages those
        // open further in (the icon row's other three icons only open a short list under the row).
        case GameId::Ds2:
            return "FeGroupInGameMenuEquipTop,FeGroupItemEquip,FeGroupInGameMenuEquipInfomationStatus,FeGroupInGameMenuInventory2,"
                   "FeIngameItemSelectMenu,FeGroupInGameMenuStatusBase,FeGroupInGameMenuStatusInfo,FeGroupInGameMenuStatusStatus,"
                   "FeGroupIngameMessageHistory,FeGroupIngameMessageWrite,FeGroupInGameMenuGestureTop,FeGroupInGameMenuGestureSelect,"
                   "FeGroupInGameSystemSettingBase,FeGroupIngameSystemSettingBase,FeGroupInGameSystemSettingCategoryBase";
        default: return "";
    }
}

// Classes watched only for their live objects (ActiveObjects; no menu signal). DS3: the candidates for the talk menu's
// name header (codex_npc.cpp). FrpgMenuDlgCommonTab was the first guess, but statically its request (exe+0x7649b0,
// [[exe+0x4763258]+0x1d1c]) is only ever posted by exe+0x75df30 with category 0x4d (menu texts), and codex-links run 6
// saw no NpcName in it during a talk. Run 7 saw no live object of the talk menu's base dialogs either (their vtables
// run only in the base constructor). The talk list is EventListDialog (a CommandSelectDialog; its only constructor,
// called from exe+0xb4aec8, sets the dialog's "MenuTitle/Text_0" header): codex_npc shows the NPC plate while it lives.
const char* DefaultObjects(GameId game) {
    switch (game) {
        case GameId::Ds3:
            return "EventListDialog,FrpgMenuDlgCommonTab@NS_SPRJ,CommandSelectDialog@AppMenu,"
                   "GenericListSelectDialog@AppMenu,FrpgMenuDlgTalk@NS_SPRJ";
        // DSR (codex_npc.h, codex_item.h): the talk line box, the talk list and the Equipment lists (FrpgMenuDlgEquipList
        // and its EquipListCommon; run 10 saw no live CommonTab at a talk or a bonfire, and EquipItemList is not a list
        // of that kind). Inventory and Warp are already watched (cover and travel classes).
        case GameId::Dsr:
            return "FrpgMenuDlgTalk@NS_FRPG,FrpgMenuDlgTalkMsgbox@NS_FRPG,FrpgMenuDlgEquipList@NS_FRPG,"
                   "FrpgMenuDlgEquipListCommon@NS_FRPG";
        // DS2 (codex_item.h, codex_npc.h): the Inventory grid and the bonfire's own menu.
        case GameId::Ds2: return "FeGroupInGameMenuInventory2,FeGroupTestBonfireTop";
        default: return "";
    }
}

const char* DefaultProbe(GameId game) {
    switch (game) {
        case GameId::Ds3: return "FrpgMenuDlgStartTab@NS_SPRJ,EquipTopMenuWindow@AppMenu,PlayerStatusMenu@AppMenu,FrpgMenuDlgWarp@NS_SPRJ,FrpgMenuDlgWarpPlate@NS_SPRJ";
        case GameId::Dsr: return "FrpgMenuDlgTab@NS_FRPG,FrpgMenuDlgSystem@NS_FRPG,FrpgMenuDlgEquipment@NS_FRPG,FrpgMenuDlgInventory@NS_FRPG,FrpgMenuDlgWarpPlate@NS_FRPG,"
                                   // The bonfire menu is a talk list (the travel self-test sits down and finds Warp).
                                   "FrpgMenuDlgTalk@NS_FRPG,FrpgMenuDlgYesNoMsgbox@NS_FRPG";
        // DS2: the in-game menu's scenes and groups (RTTI, DarkSoulsII.exe 2026-11-04). FeGroupInGameTopSelect is the
        // start menu's top list; the Bg scenes draw behind it; the cursor scene follows the selection.
        case GameId::Ds2:
            return "FeSceneInGameMenu,FeGroupInGameMenuEquipTop,FeGroupInGameTopSelect,FeSceneInGameMenuBg,"
                   "FeGroupInGameMenuOnBg,FeSceneCommonCursor,FeSceneInGameMenuBase,FeSceneInGame,"
                   // The bonfire menu and its travel list, for the cross-game travel pages.
                   "FeGroupTestBonfireTransitionList,FeGroupTestBonfireTransitionTop,FeSceneTestBonfire,FeGroupTestBonfireTop,"
                   "FeGroupTestBonfireTransitionBase,FeOperatorTestBonfire";
        default: return "";
    }
}

// dscboot-local.ini first (kept across launches), then dscboot.ini.
std::wstring IniRaw(const wchar_t* key, const wchar_t* fallback) {
    wchar_t buf[1024];
    const wchar_t* kUnset = L"\x01";
    GetPrivateProfileStringW(L"launcher_entry", key, kUnset, buf, 1024, SiblingPath(L"dscboot-local.ini").c_str());
    if (wcscmp(buf, kUnset) != 0) return buf;
    GetPrivateProfileStringW(L"launcher_entry", key, fallback, buf, 1024, SiblingPath(L"dscboot.ini").c_str());
    return buf;
}

std::string Narrow(const std::wstring& w) {
    std::string out;
    for (wchar_t c : w) out.push_back(static_cast<char>(c));
    return out;
}

std::string IniString(const wchar_t* key, const char* fallback) {
    std::wstring wf(fallback, fallback + strlen(fallback));
    return Narrow(IniRaw(key, wf.c_str()));
}

std::vector<std::string> Split(const std::string& list) {
    std::vector<std::string> out;
    size_t at = 0;
    while (at <= list.size()) {
        size_t comma = list.find(',', at);
        if (comma == std::string::npos) comma = list.size();
        std::string item = list.substr(at, comma - at);
        while (!item.empty() && item.front() == ' ') item.erase(item.begin());
        while (!item.empty() && item.back() == ' ') item.pop_back();
        if (!item.empty()) out.push_back(item);
        at = comma + 1;
    }
    return out;
}

Config g_config;
bool g_loaded = false;

constexpr int kMaxSlots = 96;

struct Watched {
    std::string name;
    bool counts = false;  // a start menu class (false: logged by the probe only)
    bool travel = false;  // a travel menu class (TravelMenuOpen)
    bool cover = false;   // a start menu child page (Covered)
    // Covered's state, render thread only.
    uint64_t coverTotal = 0;
    ULONGLONG coverLast = 0, coverSince = 0;
    bool coverQuiet = false;
    uintptr_t vtable = 0;
    int slots = 0;
    std::atomic<uint64_t>* counters = nullptr;  // one per slot, bumped by the thunks
    std::vector<uint64_t> lastLogged;
    std::atomic<uintptr_t>* lastThis = nullptr;  // per slot: the object (rcx) of the latest call
    uintptr_t snapObject = 0;                    // the probe's last field snapshot, and of which object
    std::vector<uint8_t> snap;
    // ActiveObject's state, render thread only.
    uint64_t activeTotal = 0;
    ULONGLONG activeLast = 0;
    std::vector<uint64_t> activeSeen;  // per slot: the counter at the last ActiveObject
    uintptr_t activeObject = 0;        // the object it returned last
    std::vector<uintptr_t> activeFresh;  // the objects called since the last look
    // Object classes only: the objects (rcx) of the last kRing calls on any slot, filled by MakeRingThunk.
    bool objects = false;
    std::atomic<uint64_t>* ringNext = nullptr;
    std::atomic<uintptr_t>* ring = nullptr;
};
constexpr uint64_t kRing = 64;

std::vector<Watched*> g_watched;
std::set<int> g_ignore;
std::set<int> g_only;  // <game>_slots (empty: every slot but g_ignore)
std::set<int> g_travelOnly;  // <game>_travel_slots (empty: every slot but g_ignore)
std::atomic<bool> g_installed{false};  // Install ran (guard)
std::atomic<bool> g_ready{false};      // g_watched is complete: the render thread may read it

// Render thread state.
uint64_t g_lastTotal = 0;
ULONGLONG g_lastActive = 0, g_activeSince = 0;
bool g_silentSeen = false, g_saidStuck = false;
std::atomic<bool> g_wasOpen{false};  // read by the self-test thread
// Test hosts ([selftest] fake_menu = 1): no game menu to watch; the self-test opens and closes this one.
std::atomic<bool> g_fakeOpen{false};

// DS2 field signal ([launcher_entry] ds2_field = mask:<hex>): FeSceneInGameMenu's update (vtable slot 4, DarkSoulsII.exe
// rva 0x9B940) walks 27 child groups at [[scene + 0x18] + 0x7270 + 8 * i] and runs a child only while its byte at
// + 0x1E is set. The bits of those bytes, read by FieldTick on the overlay thread, are the candidate "menu showing".
const char* const kDs2Scene = "FeSceneInGameMenu";
GameId g_game = GameId::Unknown;
uint32_t g_fieldMask = 0;                 // the children that mean "start menu open" (0: no field signal)
std::atomic<uint32_t> g_fieldBits{0};    // the children active at the last read
std::atomic<bool> g_fieldRead{false};    // a read has succeeded at least once
bool g_fieldCtx = false;                  // ds2_field = ctx: the context's +0x1C / +0x20 (FieldTick)
std::atomic<bool> g_ctxOpen{false};       // the ctx candidate reads open
std::atomic<bool> g_ctxClosed{true};      // the ctx candidate reads closed (+0x20 cleared; not mid-close)
std::atomic<bool> g_latched{false};       // a close (input, the launcher) seen: off until the field reads closed
std::atomic<bool> g_launcherUp{false};    // the launcher is over the game (SetLauncherShown)
ULONGLONG g_installedAt = 0;

struct Region {
    uint8_t* start;
    uint8_t* end;
    bool exec;
};

std::vector<Region> ImageRegions(const ModuleImage& image) {
    std::vector<Region> out;
    uint8_t* cursor = image.base;
    uint8_t* end = image.base + image.size;
    while (cursor < end) {
        MEMORY_BASIC_INFORMATION mbi{};
        if (!VirtualQuery(cursor, &mbi, sizeof(mbi))) break;
        auto start = static_cast<uint8_t*>(mbi.BaseAddress);
        auto stop = start + mbi.RegionSize;
        if (stop > end) stop = end;
        DWORD p = mbi.Protect & 0xFF;
        bool readable = mbi.State == MEM_COMMIT && !(mbi.Protect & PAGE_GUARD) && p != PAGE_NOACCESS && p != 0;
        bool exec = p == PAGE_EXECUTE || p == PAGE_EXECUTE_READ || p == PAGE_EXECUTE_READWRITE || p == PAGE_EXECUTE_WRITECOPY;
        if (readable && (p != PAGE_EXECUTE)) out.push_back({start, stop, exec});
        cursor = stop;
    }
    return out;
}

bool InExec(const std::vector<Region>& regions, uintptr_t at) {
    for (const auto& r : regions)
        if (r.exec && at >= reinterpret_cast<uintptr_t>(r.start) && at < reinterpret_cast<uintptr_t>(r.end)) return true;
    return false;
}

uint8_t* FindBytes(const std::vector<Region>& regions, const char* bytes, size_t n) {
    for (const auto& r : regions) {
        if (static_cast<size_t>(r.end - r.start) < n) continue;
        for (uint8_t* p = r.start; p + n <= r.end; p++) {
            p = static_cast<uint8_t*>(memchr(p, bytes[0], static_cast<size_t>(r.end - p) - n + 1));
            if (!p) break;
            if (memcmp(p, bytes, n) == 0) return p;
        }
    }
    return nullptr;
}

// The class's primary vtable (complete object locator with offset 0), or 0. Every readable
// region is searched, executable ones too: in the running, unpacked DS3 the RTTI data lies in
// pages marked executable (real run 2026-10-30: nothing was found while those were skipped).
uintptr_t FindVtable(const std::vector<Region>& regions, uintptr_t base, const std::string& name) {
    std::string mangled = ".?AV" + name + "@@";
    uint8_t* text = FindBytes(regions, mangled.c_str(), mangled.size() + 1);  // with its NUL
    if (!text) return 0;
    uint32_t tdRva = static_cast<uint32_t>(reinterpret_cast<uintptr_t>(text) - 0x10 - base);
    uintptr_t col = 0;
    for (const auto& r : regions) {
        if (col) continue;
        auto* p = reinterpret_cast<uint32_t*>((reinterpret_cast<uintptr_t>(r.start) + 3) & ~uintptr_t(3));
        for (; reinterpret_cast<uint8_t*>(p + 6) <= r.end; p++) {
            if (p[3] != tdRva || p[0] != 1 || p[1] != 0) continue;
            uint32_t self = static_cast<uint32_t>(reinterpret_cast<uintptr_t>(p) - base);
            if (p[5] != self) continue;
            col = reinterpret_cast<uintptr_t>(p);
            break;
        }
    }
    if (!col) return 0;
    for (const auto& r : regions) {
        auto* q = reinterpret_cast<uintptr_t*>((reinterpret_cast<uintptr_t>(r.start) + 7) & ~uintptr_t(7));
        for (; reinterpret_cast<uint8_t*>(q + 2) <= r.end; q++)
            if (*q == col) return reinterpret_cast<uintptr_t>(q + 1);
    }
    return 0;
}

// mov rax, &lastThis; mov [rax], rcx; mov rax, &counter; lock inc qword [rax]; mov rax, original; jmp rax.
// Only rax and the flags change, both free at a function's entry in the x64 calling convention; rcx (the
// object, for a method) is only read, for the probe's field diffs.
constexpr size_t kThunkSize = 48;

uint8_t* g_thunks = nullptr;
size_t g_thunkUsed = 0, g_thunkCap = 0;

void* MakeThunk(std::atomic<uint64_t>* counter, std::atomic<uintptr_t>* lastThis, uintptr_t original) {
    if (!g_thunks) {
        g_thunkCap = 64 * 1024;
        g_thunks = static_cast<uint8_t*>(VirtualAlloc(nullptr, g_thunkCap, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE));
        if (!g_thunks) return nullptr;
    }
    if (g_thunkUsed + kThunkSize > g_thunkCap) return nullptr;
    uint8_t* t = g_thunks + g_thunkUsed;
    g_thunkUsed += kThunkSize;
    uint64_t c = reinterpret_cast<uint64_t>(counter), self = reinterpret_cast<uint64_t>(lastThis);
    t[0] = 0x48; t[1] = 0xB8; memcpy(t + 2, &self, 8);  // mov rax, imm64
    t[10] = 0x48; t[11] = 0x89; t[12] = 0x08;           // mov [rax], rcx
    t[13] = 0x48; t[14] = 0xB8; memcpy(t + 15, &c, 8);  // mov rax, imm64
    t[23] = 0xF0; t[24] = 0x48; t[25] = 0xFF; t[26] = 0x00;  // lock inc qword [rax]
    t[27] = 0x48; t[28] = 0xB8; memcpy(t + 29, &original, 8);
    t[37] = 0xFF; t[38] = 0xE0;  // jmp rax
    for (size_t i = 39; i < kThunkSize; i++) t[i] = 0xCC;
    FlushInstructionCache(GetCurrentProcess(), t, kThunkSize);
    return t;
}

// Put in front of a counter thunk for the object classes: stores the object (rcx) in a ring of kRing entries, then
// jumps on. mov r10, &next; mov r11d, 1; lock xadd [r10], r11; and r11d, kRing - 1; mov r10, ring;
// mov [r10 + r11 * 8], rcx; mov rax, next thunk; jmp rax. Only r10, r11, rax and the flags change (free at a call).
constexpr size_t kRingThunkSize = 64;

void* MakeRingThunk(std::atomic<uint64_t>* next, std::atomic<uintptr_t>* ring, void* then) {
    if (!g_thunks || g_thunkUsed + kRingThunkSize > g_thunkCap) return nullptr;
    uint8_t* t = g_thunks + g_thunkUsed;
    g_thunkUsed += kRingThunkSize;
    size_t i = 0;
    auto b = [&](std::initializer_list<int> bytes) { for (int x : bytes) t[i++] = static_cast<uint8_t>(x); };
    auto q = [&](uint64_t v) { memcpy(t + i, &v, 8); i += 8; };
    b({0x49, 0xBA}); q(reinterpret_cast<uint64_t>(next));        // mov r10, &next
    b({0x41, 0xBB, 0x01, 0x00, 0x00, 0x00});                     // mov r11d, 1
    b({0xF0, 0x4D, 0x0F, 0xC1, 0x1A});                           // lock xadd [r10], r11
    b({0x41, 0x83, 0xE3, static_cast<int>(kRing - 1)});          // and r11d, kRing - 1
    b({0x49, 0xBA}); q(reinterpret_cast<uint64_t>(ring));        // mov r10, ring
    b({0x4B, 0x89, 0x0C, 0xDA});                                 // mov [r10 + r11 * 8], rcx
    b({0x48, 0xB8}); q(reinterpret_cast<uint64_t>(then));        // mov rax, then
    b({0xFF, 0xE0});                                             // jmp rax
    while (i < kRingThunkSize) t[i++] = 0xCC;
    FlushInstructionCache(GetCurrentProcess(), t, kRingThunkSize);
    return t;
}

bool Wrap(Watched& w, const std::vector<Region>& regions) {
    std::vector<uintptr_t> originals;
    for (int i = 0; i < kMaxSlots; i++) {
        uintptr_t fn = 0;
        if (!ReadPtr(w.vtable + i * 8, fn) || !InExec(regions, fn)) break;
        originals.push_back(fn);
    }
    if (originals.empty()) return false;
    w.slots = static_cast<int>(originals.size());
    w.counters = new std::atomic<uint64_t>[w.slots];
    for (int i = 0; i < w.slots; i++) w.counters[i] = 0;
    w.lastThis = new std::atomic<uintptr_t>[w.slots];
    for (int i = 0; i < w.slots; i++) w.lastThis[i] = 0;
    w.lastLogged.assign(w.slots, 0);
    std::vector<void*> thunks;
    for (int i = 0; i < w.slots; i++) {
        void* t = MakeThunk(&w.counters[i], &w.lastThis[i], originals[i]);
        if (t && w.objects) {
            if (!w.ring) {
                w.ringNext = new std::atomic<uint64_t>(0);
                w.ring = new std::atomic<uintptr_t>[kRing];
                for (uint64_t k = 0; k < kRing; k++) w.ring[k] = 0;
            }
            t = MakeRingThunk(w.ringNext, w.ring, t);
        }
        if (!t) return false;
        thunks.push_back(t);
    }
    DWORD old = 0;
    auto* table = reinterpret_cast<void**>(w.vtable);
    if (!VirtualProtect(table, w.slots * 8, PAGE_READWRITE, &old)) return false;
    // One aligned 8-byte store each: a call running meanwhile sees the old or the new entry.
    for (int i = 0; i < w.slots; i++)
        reinterpret_cast<std::atomic<void*>*>(&table[i])->store(thunks[i]);
    DWORD ignored = 0;
    VirtualProtect(table, w.slots * 8, old, &ignored);
    return true;
}

}  // namespace

const Config& Settings(GameId game) {
    if (g_loaded) return g_config;
    g_loaded = true;
    Config& c = g_config;
    c.enabled = IniString(L"enabled", "1") != "0";
    c.probe = IniString(L"probe", "0") == "1";
    WORD pad = 0;
    for (const auto& b : Split(IniString(L"pad_button", "LS"))) pad |= xinput::ParseButton(b);
    if (pad) c.padButton = pad;
    std::wstring key = GameKey(game);
    c.classes = IniString((key + L"_classes").c_str(), DefaultClasses(game));
    c.probeClasses = IniString((key + L"_probe").c_str(), DefaultProbe(game));
    c.travelClasses = IniString((key + L"_travel_classes").c_str(), DefaultTravel(game));
    c.coverClasses = IniString((key + L"_cover_classes").c_str(), DefaultCover(game));
    c.objectClasses = IniString((key + L"_object_classes").c_str(), DefaultObjects(game));
    c.field = IniString((key + L"_field").c_str(), "");
    c.ignoreSlots = IniString(L"ignore_slots", "0");
    const bool ds2 = game == GameId::Ds2;
    c.onlySlots = IniString((key + L"_slots").c_str(), ds2 ? "34" : "");
    c.latch = IniString((key + L"_latch").c_str(), ds2 ? "1" : "0") == "1";
    c.travelSlots = IniString((key + L"_travel_slots").c_str(), "");
    c.travelLatch = IniString((key + L"_travel_latch").c_str(), "0") == "1";
    c.holdMs = static_cast<DWORD>(strtoul(IniString(L"hold_ms", "250").c_str(), nullptr, 10));
    if (c.holdMs < 50) c.holdMs = 250;
    // Where the plate goes: each game's own place next to its menu (entry_plate.h) unless x / y say otherwise.
    c.x = static_cast<float>(atof(IniString(L"x", "-1").c_str()));
    c.y = static_cast<float>(atof(IniString(L"y", "-1").c_str()));
    return c;
}

bool FakeMenu() {
    static const bool fake = GetPrivateProfileIntW(L"selftest", L"fake_menu", 0, SiblingPath(L"dscboot.ini").c_str()) == 1;
    return fake;
}

// DSR: where the game makes its start menu. FrpgMenuDlgStartTab is built only through
// DLConcreteConstructor<FrpgMenuDlgStartTab> (vtable exe+0x13adc90): its slot 0 (exe+0x66e110) returns no dialog when
// its owner's byte +0x458 is set, before the factory (exe+0x66fb50, 0x268 bytes, constructor exe+0x66e5f0) runs. DSR
// 2026-11-05 (4 runs, incl. the 11-03 build and the 11-03 save): START and Esc read 30 and 10 times a press in the
// world, real foreground, and no start menu; whether the game even asked for one, or this gate refused it, was unseen.
// Logged here for every call (the first 40): the owner, its +0x458 gate, +0x460 and +0x468 (the factory's), and the
// dialog it got. [selftest] dsr_open_gate = 1 (self-test boots only): the gate reads 0 for that one call (put back
// right after), so the self-test can run its plate, click, L3 and way back in the real menu if the gate is what stops
// it. This build only: slot 0 must point at exe+0x66e110, else nothing is touched.
using StartTabCreateFn = void*(*)(void*, void*, void*, void*, uint64_t);
static StartTabCreateFn g_startTabCreate = nullptr;
static std::atomic<unsigned long> g_startTabCreates{0}, g_startTabRefused{0};
static std::atomic<bool> g_openGate{false};  // on: the gate reads 0 for each call (SetOpenGate)
static bool g_openGateWanted = false;         // [selftest] dsr_open_gate = 1 with the self-test on
static uintptr_t g_dsrBase = 0;
static std::atomic<uintptr_t> g_gateOwner{0};  // the owner of the first call, read twice a second (GateTick)

// The class of an object of the game, from its vtable's RTTI (MSVC x64: [vtable - 8] -> COL, COL + 0xC -> type descriptor
// RVA, name at + 0x10). "?" when any read fails.
static std::string ClassOf(uintptr_t object) {
    uintptr_t vt = 0, col = 0;
    uint32_t td = 0;
    char name[96] = {};
    if (!g_dsrBase || !ReadPtr(object, vt) || vt < 8 || !ReadPtr(vt - 8, col) || !col || !SafeRead(reinterpret_cast<void*>(col + 12), &td, 4) ||
        !SafeRead(reinterpret_cast<void*>(g_dsrBase + td + 16), name, sizeof(name) - 1))
        return "?";
    char out[160];
    snprintf(out, sizeof(out), "%s (vtable exe+0x%llx)", name, (unsigned long long)(vt - g_dsrBase));
    return out;
}

static void* StartTabCreateHook(void* self, void* out, void* owner, void* r9, uint64_t stack5) {
    unsigned long n = ++g_startTabCreates;
    auto o = reinterpret_cast<uintptr_t>(owner);
    uintptr_t none = 0;
    if (o && g_gateOwner.compare_exchange_strong(none, o)) Log("launcher_entry: dsr start menu owner %p is %s", owner, ClassOf(o).c_str());
    uint8_t gate = 0xFF, b468 = 0xFF;
    uintptr_t p460 = 0;
    bool readable = o && SafeRead(reinterpret_cast<void*>(o + 0x458), &gate, 1);
    if (o) {
        SafeRead(reinterpret_cast<void*>(o + 0x468), &b468, 1);
        ReadPtr(o + 0x460, p460);
    }
    bool cleared = false;
    if (g_openGate && readable && gate) {
        *reinterpret_cast<volatile uint8_t*>(o + 0x458) = 0;
        cleared = true;
    }
    void* r = g_startTabCreate(self, out, owner, r9, stack5);
    if (cleared) *reinterpret_cast<volatile uint8_t*>(o + 0x458) = gate;
    uintptr_t dialog = 0;
    if (out) ReadPtr(reinterpret_cast<uintptr_t>(out) + 8, dialog);
    if (!dialog) g_startTabRefused++;
    if (n <= 40)
        Log("launcher_entry: dsr start menu create #%lu: owner %p, gate +0x458 = %d%s, +0x460 %p, +0x468 = %d -> dialog %p", n,
            owner, readable ? gate : -1, cleared ? " (read as 0 for this call: [selftest] dsr_open_gate)" : "",
            reinterpret_cast<void*>(p460), b468 == 0xFF ? -1 : b468, reinterpret_cast<void*>(dialog));
    return r;
}

static void WatchDsrStartTabCreate(uintptr_t base) {
    auto** slot = reinterpret_cast<void**>(base + 0x13adc90);
    uintptr_t current = 0;
    if (!ReadPtr(reinterpret_cast<uintptr_t>(slot), current) || current != base + 0x66e110) {
        Log("launcher_entry: dsr start menu constructor not at exe+0x13adc90 -> exe+0x66e110 (another build?); not watched");
        return;
    }
    for (const wchar_t* file : {L"dscboot-local.ini", L"dscboot.ini"})
        g_openGateWanted = g_openGateWanted || GetPrivateProfileIntW(L"selftest", L"dsr_open_gate", 0, SiblingPath(file).c_str()) == 1;
    g_openGateWanted = g_openGateWanted && SelfTestWanted();
    DWORD old = 0;
    if (!VirtualProtect(slot, sizeof(void*), PAGE_READWRITE, &old)) {
        Log("launcher_entry: dsr start menu constructor slot not writable (%lu); not watched", GetLastError());
        return;
    }
    g_dsrBase = base;
    g_startTabCreate = reinterpret_cast<StartTabCreateFn>(current);
    InterlockedExchangePointer(slot, reinterpret_cast<void*>(StartTabCreateHook));
    VirtualProtect(slot, sizeof(void*), old, &old);
    Log("launcher_entry: dsr start menu constructor watched (DLConcreteConstructor<FrpgMenuDlgStartTab> slot 0)%s",
        g_openGateWanted ? "; [selftest] dsr_open_gate: the self-test may let its +0x458 gate read 0" : "");
}

bool OpenGateWanted() { return g_openGateWanted; }

void SetOpenGate(bool on) {
    if (!g_openGateWanted || g_openGate.exchange(on) == on) return;
    Log("launcher_entry: dsr start menu gate %s ([selftest] dsr_open_gate)", on ? "reads 0 from now on" : "as the game has it again");
}

// The owner's +0x458 twice a second once the game has asked for its start menu: each change logged (the first 30), to
// see when it flips, without touching it.
static void GateTick(ULONGLONG now) {
    static ULONGLONG last = 0;
    static int lastValue = -2, logged = 0;
    uintptr_t o = g_gateOwner.load();
    if (!o || now - last < 500) return;
    last = now;
    uint8_t v = 0;
    int value = SafeRead(reinterpret_cast<void*>(o + 0x458), &v, 1) ? v : -1;
    if (value != lastValue && logged < 30) {
        logged++;
        Log("launcher_entry: dsr start menu gate +0x458 = %d (was %d)", value, lastValue);
    }
    lastValue = value;
}

void StartTabCreates(unsigned long& calls, unsigned long& refused) {
    calls = g_startTabCreates.load();
    refused = g_startTabRefused.load();
}

void Install(GameId game) {
    const Config& c = Settings(game);
    if (!c.enabled || g_installed.exchange(true)) return;
    if (FakeMenu()) {
        g_installedAt = GetTickCount64();
        g_ready = true;
        Log("launcher_entry: test host: the start menu signal is set by the self-test ([selftest] fake_menu)");
        return;
    }
    for (const auto& s : Split(c.ignoreSlots)) g_ignore.insert(atoi(s.c_str()));
    for (const auto& s : Split(c.onlySlots)) g_only.insert(atoi(s.c_str()));
    for (const auto& s : Split(c.travelSlots)) g_travelOnly.insert(atoi(s.c_str()));
    auto image = MainModule();
    if (!image.base) return;
    auto regions = ImageRegions(image);
    auto base = reinterpret_cast<uintptr_t>(image.base);
    // role: 0 probe only, 1 start menu, 2 travel menu, 3 start menu child page, 4 objects only (ActiveObjects). A class
    // is wrapped once (a second thunk would count twice).
    auto add = [&](const std::string& name, int role) {
        for (auto* seen : g_watched)
            if (seen->name == name) return;
        bool counts = role == 1;
        auto* w = new Watched;
        w->name = name;
        w->counts = counts;
        w->travel = role == 2;
        w->cover = role == 3;
        w->objects = role == 4;
        w->vtable = FindVtable(regions, base, name);
        if (!w->vtable) {
            // Child pages and object classes are optional extras (DS3's GaitemBaseChangeDstSelectMenu is not found in
            // the running 1.15.2): said only with the probe on.
            if ((role != 3 && role != 4) || c.probe)
                Log("launcher_entry: %s: no vtable found (RTTI name not in the image)", name.c_str());
            delete w;
            return;
        }
        bool ok = Wrap(*w, regions);
        Log("launcher_entry: %s: vtable exe+0x%llx, %d slots, %s%s", name.c_str(),
            (unsigned long long)(w->vtable - base), w->slots, ok ? "watched" : "NOT wrapped",
            counts ? " (start menu)" : role == 2 ? " (travel menu)" : role == 3 ? " (start menu child page)"
                   : role == 4 ? " (objects)" : " (probe only)");
        if (ok) g_watched.push_back(w);
    };
    ULONGLONG t0 = GetTickCount64();
    for (const auto& n : Split(c.classes)) add(n, 1);
    for (const auto& n : Split(c.travelClasses)) add(n, 2);
    for (const auto& n : Split(c.coverClasses)) add(n, 3);  // before the probe's: a class is wrapped once
    for (const auto& n : Split(c.objectClasses)) add(n, 4);
    if (c.probe)
        for (const auto& n : Split(c.probeClasses)) add(n, 0);
    // DS2: the menu scene is watched for its object (the child groups' active bytes, FieldTick) whenever the probe or
    // a field signal ([launcher_entry] ds2_field) wants it, even when it is not a probe class this run.
    g_game = game;
    if (game == GameId::Ds2 && (c.probe || !c.field.empty())) {
        bool have = false;
        for (auto* w : g_watched) have = have || w->name == kDs2Scene;
        if (!have) add(kDs2Scene, 0);
    }
    if (!c.field.empty()) {
        unsigned long mask = 0;
        if (c.field == "ctx") g_fieldCtx = true;
        else if (sscanf(c.field.c_str(), "mask:%lx", &mask) == 1 && mask) g_fieldMask = static_cast<uint32_t>(mask);
        Log("launcher_entry: field signal %s", g_fieldCtx || g_fieldMask ? c.field.c_str() : "not understood (want ctx or mask:<hex>); off");
    }
    if (game == GameId::Dsr) WatchDsrStartTabCreate(base);
    g_installedAt = GetTickCount64();
    g_ready = true;
    Log("launcher_entry: ready in %llums (pad 0x%04x, probe %d, hold %lums)", g_installedAt - t0, c.padButton,
        c.probe, c.holdMs);
}

// <game>_latch = 1: the signal counts only from a START (or Esc) our hooks saw while it was closed, until the next one
// or until the signal itself closes. The menu opens a moment after the press, so a press arms the latch for 3 s.
bool Latched(bool raw, ULONGLONG now) {
    if (!g_config.latch) return raw;
    static WORD lastPad = 0;
    static bool lastEsc = false, open = false;
    static ULONGLONG armedAt = 0;
    xinput::Pad pad = xinput::LastRealPad();
    WORD held = (pad.connected ? pad.buttons : 0) | xinput::FakeButtons();
    bool esc = keyboard::GameHasFocus() && (GetAsyncKeyState(VK_ESCAPE) & 0x8000);
    bool press = ((held & ~lastPad) & 0x0010) || (esc && !lastEsc);
    lastPad = held;
    lastEsc = esc;
    if (open && (press || !raw)) {
        open = false;
        Log("launcher_entry: latch closed (%s)", press ? "START / Esc" : "the signal closed");
    } else if (!open && press) {
        armedAt = now;
    }
    if (!open && raw && armedAt && now - armedAt < 3000) {
        open = true;
        armedAt = 0;
        Log("launcher_entry: latch open (the signal followed a START / Esc)");
    }
    if (armedAt && now - armedAt >= 3000) armedAt = 0;
    return open;
}

std::atomic<bool> g_covered{false};

// A child page of the start menu is up: a cover class's calls ran in the last hold_ms, for at least 400 ms in a row
// (a single call as the start menu opens is not a page: DS2's FeGroupInGameMenuEquipTop runs ~230 ms as its menu opens,
// 2026-11-08 18:40, and at 150 ms the plate blinked once), and the class has been quiet once since install (one that
// runs in the world is never trusted).
bool CoverTick(ULONGLONG now) {
    bool covered = false;
    std::string which;  // the classes that cover now, for the log
    for (auto* w : g_watched) {
        if (!w->cover) continue;
        uint64_t total = 0;
        for (int i = 0; i < w->slots; i++)
            if (!g_ignore.count(i)) total += w->counters[i].load(std::memory_order_relaxed);
        if (total != w->coverTotal) {
            if (now - w->coverLast >= g_config.holdMs) w->coverSince = now;
            w->coverTotal = total;
            w->coverLast = now;
        }
        bool active = w->coverLast && now - w->coverLast < g_config.holdMs;
        if (!w->coverQuiet && now - (w->coverLast ? w->coverLast : g_installedAt) >= 1500) w->coverQuiet = true;
        if (w->coverQuiet && active && now - w->coverSince >= 400) {
            covered = true;
            which += (which.empty() ? "" : ", ") + w->name;
        }
    }
    if (covered != g_covered.exchange(covered))
        Log("launcher_entry: start menu child page %s%s", covered ? "open (plate hidden): " : "closed", which.c_str());
    return covered;
}

bool MenuSignal(ULONGLONG now);

// The plate's signal: the start menu is open and it is the active page.
bool MenuOpen(ULONGLONG now) {
    bool open = MenuSignal(now);
    bool covered = CoverTick(now);
    return open && !covered;
}

bool Covered() { return g_covered.load(); }

bool HasCover() {
    if (!g_ready) return false;
    for (auto* w : g_watched)
        if (w->cover) return true;
    return false;
}

// The start menu is open (IsOpen), whatever page of it is active.
bool MenuSignal(ULONGLONG now) {
    if (!g_ready) return false;
    if (FakeMenu()) {
        bool fake = g_fakeOpen.load();
        if (fake != g_wasOpen.exchange(fake)) Log("launcher_entry: start menu %s (test host)", fake ? "open" : "closed");
        return fake;
    }
    if (g_fieldCtx) {
        // The game's own close input ends the signal at once (the field lags a close by ~3.5 s): pad B or START, real or
        // the boot's fake pad, or Esc while the game has the keyboard. It stays off until the field reads closed.
        static WORD lastPad = 0;
        xinput::Pad pad = xinput::LastRealPad();
        WORD held = (pad.connected ? pad.buttons : 0) | xinput::FakeButtons();
        WORD pressed = held & ~lastPad;
        lastPad = held;
        bool esc = keyboard::GameHasFocus() && (GetAsyncKeyState(VK_ESCAPE) & 0x8000);
        bool open = g_fieldRead.load() && g_ctxOpen.load() && !g_latched.load() && !g_launcherUp.load();
        if (open && ((pressed & 0x2010) || esc)) {
            g_latched = true;
            open = false;
            Log("launcher_entry: the start menu's close input (%s): signal off until the menu reads closed", esc ? "Esc" : "pad");
        }
        if (open != g_wasOpen.exchange(open)) Log("launcher_entry: start menu %s (ds2 ctx)", open ? "open" : "closed");
        return open;
    }
    if (g_fieldMask) {
        bool open = Latched(g_fieldRead.load() && (g_fieldBits.load() & g_fieldMask) != 0, now);
        if (open != g_wasOpen.exchange(open)) Log("launcher_entry: start menu %s (ds2 field)", open ? "open" : "closed");
        return open;
    }
    uint64_t total = 0;
    bool any = false;
    for (auto* w : g_watched) {
        if (!w->counts) continue;
        any = true;
        for (int i = 0; i < w->slots; i++)
            if (g_only.empty() ? !g_ignore.count(i) : g_only.count(i) != 0)
                total += w->counters[i].load(std::memory_order_relaxed);
    }
    if (!any) return false;
    if (total != g_lastTotal) {
        if (now - g_lastActive >= g_config.holdMs) g_activeSince = now;
        g_lastTotal = total;
        g_lastActive = now;
    }
    bool active = g_lastActive && now - g_lastActive < g_config.holdMs;
    // Quiet once (1.5 s without a call) before it is trusted: a class that runs every frame
    // whether or not its menu is up would otherwise steal the pad button in the world.
    if (!g_silentSeen && now - (g_lastActive ? g_lastActive : g_installedAt) >= 1500) {
        g_silentSeen = true;
        Log("launcher_entry: signal quiet in the world; trusted");
    }
    bool stuck = active && now - g_activeSince > 600000;  // ten minutes without a break: not a menu
    if (stuck && !g_saidStuck) {
        g_saidStuck = true;
        Log("launcher_entry: the start menu signal has not paused for ten minutes; ignored until it does");
    }
    if (!active) g_saidStuck = false;
    bool open = Latched(g_silentSeen && active && !stuck, now);
    if (open != g_wasOpen) {
        g_wasOpen = open;
        Log("launcher_entry: start menu %s", open ? "open" : "closed");
    }
    return open;
}

bool IsOpen() { return g_wasOpen.load(); }

// The travel menu: the same activity rule as the start menu's counters (MenuOpen), with its own state.
std::atomic<bool> g_travelOpen{false};
// PickTravelSignal: one slot of one class, set by the self-test thread, read by the render thread.
std::atomic<Watched*> g_travelPick{nullptr};
std::atomic<int> g_travelPickSlot{-1};

// <game>_travel_latch = 1: the travel signal counts only from a confirm (pad A, Enter or E) our hooks saw while it was
// closed, within 3 s (the game's list opens a moment after the press that chose Travel), until the signal closes.
bool TravelLatched(bool raw, ULONGLONG now) {
    if (!g_config.travelLatch && !g_travelPick.load()) return raw;
    static WORD lastPad = 0;
    static bool lastKey = false, open = false;
    static ULONGLONG armedAt = 0;
    xinput::Pad pad = xinput::LastRealPad();
    WORD held = (pad.connected ? pad.buttons : 0) | xinput::FakeButtons();
    bool key = keyboard::GameHasFocus() && ((GetAsyncKeyState(VK_RETURN) & 0x8000) || (GetAsyncKeyState('E') & 0x8000));
    bool press = ((held & ~lastPad) & 0x1000) || (key && !lastKey);
    lastPad = held;
    lastKey = key;
    if (open && !raw) {
        open = false;
        Log("launcher_entry: travel latch closed (the signal closed)");
    } else if (!open && press) {
        armedAt = now;
    }
    if (!open && raw && armedAt && now - armedAt < 3000) {
        open = true;
        armedAt = 0;
        Log("launcher_entry: travel latch open (the signal followed a confirm)");
    }
    if (armedAt && now - armedAt >= 3000) armedAt = 0;
    return open;
}

void TravelTick(ULONGLONG now) {
    if (!g_ready) return;
    static uint64_t lastTotal = 0;
    static ULONGLONG lastActive = 0, activeSince = 0;
    static bool quietSeen = false, any = false, checked = false;
    if (!checked) {
        checked = true;
        for (auto* w : g_watched) any = any || w->travel;
    }
    Watched* pick = g_travelPick.load();
    if (!any && !pick) return;
    uint64_t total = 0;
    if (pick) {
        int slot = g_travelPickSlot.load();
        if (slot >= 0 && slot < pick->slots) total = pick->counters[slot].load(std::memory_order_relaxed);
    } else {
        for (auto* w : g_watched)
            if (w->travel)
                for (int i = 0; i < w->slots; i++)
                    if (g_travelOnly.empty() ? !g_ignore.count(i) : g_travelOnly.count(i) != 0)
                        total += w->counters[i].load(std::memory_order_relaxed);
    }
    if (total != lastTotal) {
        if (now - lastActive >= g_config.holdMs) activeSince = now;
        lastTotal = total;
        lastActive = now;
    }
    bool active = lastActive && now - lastActive < g_config.holdMs;
    if (!quietSeen && now - (lastActive ? lastActive : g_installedAt) >= 1500) {
        quietSeen = true;
        Log("launcher_entry: travel menu signal quiet in the world; trusted");
    }
    bool stuck = active && now - activeSince > 600000;
    bool open = TravelLatched(quietSeen && active && !stuck, now);
    if (open != g_travelOpen.exchange(open)) Log("launcher_entry: travel menu %s", open ? "open" : "closed");
}

bool TravelMenuOpen() { return g_travelOpen.load(); }

// The watched class's state for ActiveObject(s): null when it is not watched or its calls stopped hold_ms ago.
static Watched* Look(const std::string& name, ULONGLONG now) {
    if (!g_ready) return nullptr;
    for (auto* w : g_watched) {
        if (w->name != name) continue;
        uint64_t total = 0;
        for (int i = 0; i < w->slots; i++)
            if (!g_ignore.count(i)) total += w->counters[i].load(std::memory_order_relaxed);
        if (total != w->activeTotal) {
            w->activeTotal = total;
            w->activeLast = now;
        }
        // The objects of calls since the last look: a class can have several instances over time, and a slot the
        // newest one never calls still holds an old one (the suspected reason DS3's armor lists offered nothing in
        // codex-links run 4, after a weapon list had opened first).
        w->activeSeen.resize(w->slots, 0);
        w->activeFresh.clear();
        uintptr_t vtable = 0;
        for (int i = 1; i < w->slots; i++) {
            uint64_t c = w->counters[i].load(std::memory_order_relaxed);
            if (c == w->activeSeen[i]) continue;
            w->activeSeen[i] = c;
            uintptr_t object = w->lastThis[i].load(std::memory_order_relaxed);
            bool known = false;
            for (uintptr_t o : w->activeFresh) known = known || o == object;
            if (!known && object && ReadPtr(object, vtable) && vtable == w->vtable) w->activeFresh.push_back(object);
        }
        if (!w->activeFresh.empty()) w->activeObject = w->activeFresh.front();
        if (!w->activeLast || now - w->activeLast >= g_config.holdMs) return nullptr;
        return w;
    }
    return nullptr;
}

uintptr_t ActiveObject(const std::string& name, ULONGLONG now) {
    Watched* w = Look(name, now);
    uintptr_t object = w ? w->activeObject : 0, vtable = 0;
    return object && ReadPtr(object, vtable) && vtable == w->vtable ? object : 0;
}

std::vector<uintptr_t> ActiveObjects(const std::string& name, ULONGLONG now) {
    std::vector<uintptr_t> out;
    Watched* w = Look(name, now);
    if (!w) return out;
    uintptr_t vtable = 0;
    if (w->activeFresh.empty() && w->activeObject && ReadPtr(w->activeObject, vtable) && vtable == w->vtable)
        out.push_back(w->activeObject);
    else
        out = w->activeFresh;
    return out;
}

std::vector<std::string> ObjectClasses() {
    std::vector<std::string> out;
    if (!g_ready) return out;
    for (auto* w : g_watched)
        if (w->objects) out.push_back(w->name);
    return out;
}

std::vector<SeenObject> RecentObjects(const std::string& name) {
    std::vector<SeenObject> out;
    if (!g_ready) return out;
    for (auto* w : g_watched) {
        if (w->name != name || !w->objects || !w->ring) continue;
        auto add = [&](uintptr_t object) {
            uintptr_t vtable = 0;
            if (!object) return;
            for (const auto& s : out)
                if (s.object == object) return;
            SeenObject s;
            s.object = object;
            s.vtable = ReadPtr(object, vtable) ? vtable : 0;
            s.own = s.vtable && s.vtable == w->vtable;
            for (int i = 0; i < w->slots && s.slot < 0; i++)
                if (w->lastThis[i].load(std::memory_order_relaxed) == object) s.slot = i;
            out.push_back(s);
        };
        for (int i = 0; i < w->slots; i++) add(w->lastThis[i].load(std::memory_order_relaxed));
        for (uint64_t i = 0; i < kRing; i++) add(w->ring[i].load(std::memory_order_relaxed));
    }
    return out;
}

uintptr_t LastObject(const std::string& name, int slot) {
    if (!g_ready) return 0;
    for (auto* w : g_watched)
        if (w->name == name && slot >= 0 && slot < w->slots) return w->lastThis[slot].load(std::memory_order_relaxed);
    return 0;
}

std::string ClassNameOf(uintptr_t vtable) {
    static const ModuleImage image = MainModule();
    uintptr_t base = reinterpret_cast<uintptr_t>(image.base), col = 0;
    uint32_t locator[6] = {};
    if (!vtable || !ReadPtr(vtable - 8, col) || col < base || col >= base + image.size) return "";
    if (!SafeRead(reinterpret_cast<void*>(col), locator, sizeof(locator)) || locator[0] != 1 ||
        locator[5] != static_cast<uint32_t>(col - base))
        return "";
    char name[128] = {};
    if (!SafeRead(reinterpret_cast<void*>(base + locator[3] + 0x10), name, sizeof(name) - 1)) return "";
    std::string out(name);
    // ".?AVEventListDialog@@" -> "EventListDialog"
    if (out.rfind(".?AV", 0) == 0 || out.rfind(".?AU", 0) == 0) out = out.substr(4);
    if (out.size() > 2 && out.compare(out.size() - 2, 2, "@@") == 0) out.resize(out.size() - 2);
    return out;
}

std::vector<ClassCounts> Counters() {
    std::vector<ClassCounts> out;
    if (!g_ready) return out;
    for (auto* w : g_watched) {
        ClassCounts c;
        c.name = w->name;
        for (int i = 0; i < w->slots; i++) c.calls.push_back(w->counters[i].load(std::memory_order_relaxed));
        out.push_back(std::move(c));
    }
    return out;
}

bool PickTravelSignal(const std::string& name, int slot) {
    if (!g_ready) return false;
    for (auto* w : g_watched) {
        if (w->name != name || slot < 0 || slot >= w->slots) continue;
        g_travelPickSlot = slot;
        g_travelPick = w;
        Log("launcher_entry: travel menu signal picked: %s slot %d, behind the travel latch", name.c_str(), slot);
        return true;
    }
    return false;
}

uint64_t ClassCalls(const std::string& prefix) {
    uint64_t total = 0;
    for (const auto& c : Counters())
        if (c.name.compare(0, prefix.size(), prefix) == 0)
            for (auto n : c.calls) total += n;
    return total;
}

bool HasSignal() {
    if (FakeMenu()) return true;
    if (g_fieldMask || g_fieldCtx) return true;
    if (!g_ready) return false;
    for (auto* w : g_watched)
        if (w->counts) return true;
    return false;
}

void SetFakeMenu(bool open) { g_fakeOpen = open; }

bool MenuReadsOpen() { return g_fieldCtx ? g_fieldRead.load() && !g_ctxClosed.load() : IsOpen(); }

bool FakeScene() {
    static const bool fake = GetPrivateProfileIntW(L"selftest", L"fake_scene", 0, SiblingPath(L"dscboot.ini").c_str()) == 1;
    return fake;
}

void SetLauncherShown(bool shown) {
    if (g_launcherUp.exchange(shown) == shown || !shown || !g_fieldCtx) return;
    if (!g_latched.exchange(true))
        Log("launcher_entry: start menu signal off while the launcher is up; on again after the menu reads closed");
}

bool SelfTestWanted() {
    // [selftest] launcher_entry = 1, in dscboot-local.ini (kept across launches) or dscboot.ini.
    for (const wchar_t* file : {L"dscboot-local.ini", L"dscboot.ini"}) {
        int v = static_cast<int>(GetPrivateProfileIntW(L"selftest", L"launcher_entry", -1, SiblingPath(file).c_str()));
        if (v >= 0) return v == 1;
    }
    return false;
}

// The probe's field diff: the object the class's methods were last called on, its first kSnapBytes compared with
// the previous second's, changed dwords logged (old -> new). A start menu "visible" flag shows up as a field that
// flips exactly when the menu opens and closes, which the call counts cannot show for a scene that is updated
// every frame (DS2's FeSceneInGameMenu).
constexpr size_t kSnapBytes = 0x300;

void ProbeFields(Watched& w) {
    uintptr_t object = 0;
    for (int i = 1; i < w.slots && !object; i++) object = w.lastThis[i].load(std::memory_order_relaxed);
    if (!object) return;
    std::vector<uint8_t> now(kSnapBytes);
    if (!SafeRead(reinterpret_cast<void*>(object), now.data(), now.size())) return;
    if (object != w.snapObject || w.snap.size() != now.size()) {
        Log("launcher_entry: probe %s object %p (first snapshot)", w.name.c_str(), reinterpret_cast<void*>(object));
        w.snapObject = object;
        w.snap = now;
        return;
    }
    std::string line;
    int shown = 0, changed = 0;
    for (size_t at = 0; at + 4 <= now.size(); at += 4) {
        uint32_t a, b;
        memcpy(&a, &w.snap[at], 4);
        memcpy(&b, &now[at], 4);
        if (a == b) continue;
        changed++;
        if (shown++ < 24) {
            char part[48];
            snprintf(part, sizeof(part), " +0x%zx %x->%x", at, a, b);
            line += part;
        }
    }
    w.snap = now;
    if (changed) Log("launcher_entry: probe %s fields:%s%s", w.name.c_str(), line.c_str(), changed > 24 ? " ..." : "");
}

// DS2: reads the menu scene's child groups (see kDs2Scene), every overlay tick; with the probe on, logs each change.
void FieldTick() {
    if (!g_ready) return;
    if (g_game != GameId::Ds2 || (!g_config.probe && !g_fieldMask && !g_fieldCtx)) return;
    Watched* scene = nullptr;
    for (auto* w : g_watched)
        if (w->name == kDs2Scene) scene = w;
    // Why a read could not be made, logged once per reason (the 2026-11-04 slot logged nothing at all).
    static const char* lastWhy = nullptr;
    auto why = [&](const char* reason) {
        if (reason != lastWhy && g_config.probe) Log("launcher_entry: probe ds2 groups not read: %s", reason);
        lastWhy = reason;
    };
    uintptr_t self = 0, ctx = 0;
    if (FakeScene()) {
        // Test hosts ([selftest] fake_scene = 1, test/fakeds3_overlay.cpp): the scene comes from the host's export.
        auto* exported = reinterpret_cast<uintptr_t*>(GetProcAddress(GetModuleHandleW(nullptr), "dsc_fake_ds2_scene"));
        if (!exported || !*exported) return why("test host: no dsc_fake_ds2_scene");
        self = *exported;
    } else {
        if (!scene) return why("FeSceneInGameMenu is not watched (no vtable found)");
        if (scene->slots <= 4) return why("FeSceneInGameMenu has no slot 4 (update)");
        self = scene->lastThis[4].load(std::memory_order_relaxed);
    }
    if (!self) return why("no scene object yet (slot 4 not called: the start menu not opened since the game started)");
    if (!ReadPtr(self + 0x18, ctx)) return why("scene + 0x18 unreadable");
    if (!ctx) return why("scene + 0x18 is null");
    lastWhy = nullptr;
    // The ctx candidate (ds2_field = ctx; DS2 slot 2026-11-04): open while [scene + 0x18] + 0x1C == 0 and + 0x20 is set
    // (+0x1C read 0x1000 at boot and 0x20000 after a close; +0x20..+0x2C hold 1282.0 / 720.0 while open). A closed read
    // also ends the latch (MenuOpen), so the signal can come on again only through a fresh open.
    uint32_t ctxFlag = 0, ctxSize = 0;
    if (SafeRead(reinterpret_cast<void*>(ctx + 0x1C), &ctxFlag, 4) && SafeRead(reinterpret_cast<void*>(ctx + 0x20), &ctxSize, 4)) {
        // Only a cleared +0x20 is closed: right after B the real menu passes through +0x1C 0x200 with +0x20 still set and
        // then back to 0 for ~200 ms (DS2 slot 2026-11-04 00:32), which must neither count as open nor end the latch.
        bool open = ctxFlag == 0 && ctxSize != 0;
        bool closed = ctxSize == 0;
        g_ctxClosed = closed;
        if (open != g_ctxOpen.exchange(open) && g_config.probe)
            Log("launcher_entry: probe ds2 ctx %s (+0x1C 0x%x, +0x20 0x%x)", open ? "open" : closed ? "closed" : "closing",
                ctxFlag, ctxSize);
        if (closed && !g_launcherUp.load()) g_latched = false;  // reads under the launcher do not count
        g_fieldRead = true;
    }
    uint32_t bits = 0;
    for (int i = 0; i < 27; i++) {
        uintptr_t child = 0;
        uint8_t active = 0;
        if (ReadPtr(ctx + 0x7270 + 8 * i, child) && child && SafeRead(reinterpret_cast<void*>(child + 0x1E), &active, 1) && active)
            bits |= 1u << i;
    }
    uint8_t flag20 = 0;
    SafeRead(reinterpret_cast<void*>(self + 0x20), &flag20, 1);
    static uint32_t lastBits = 0xFFFFFFFF;
    static int lastFlag = -1;
    // The context's own fields, with the probe: every 500 ms the dwords of [scene + 0x18] (0x7400 bytes, the group
    // table included) that changed. A dword that changes on most samples (a timer, a counter) is dropped from the log
    // after a while, so what is left lines up with the self-test's START and B times (DS2 slot 2026-11-04: the groups'
    // +0x1E bytes and the scene's own fields did not move with the menu).
    if (g_config.probe) {
        static std::vector<uint8_t> was;
        static std::vector<uint16_t> changes;
        static int samples = 0;
        static ULONGLONG lastSnap = 0;
        ULONGLONG t = GetTickCount64();
        std::vector<uint8_t> now(0x7400);
        if (t - lastSnap >= 500 && SafeRead(reinterpret_cast<void*>(ctx), now.data(), now.size())) {
            lastSnap = t;
            if (was.size() == now.size()) {
                samples++;
                std::string line;
                int shown = 0;
                for (size_t at = 0; at + 4 <= now.size(); at += 4) {
                    uint32_t a, b;
                    memcpy(&a, &was[at], 4);
                    memcpy(&b, &now[at], 4);
                    if (a == b) continue;
                    uint16_t& n = changes[at / 4];
                    if (n < 0xFFFF) n++;
                    if (samples >= 10 && n * 2 > samples) continue;  // changes most of the time: not a menu flag
                    if (shown++ < 24) {
                        char part[48];
                        snprintf(part, sizeof(part), " +0x%zx %x->%x", at, a, b);
                        line += part;
                    }
                }
                if (!line.empty()) Log("launcher_entry: probe ds2 context:%s%s", line.c_str(), shown > 24 ? " ..." : "");
            } else {
                changes.assign(now.size() / 4, 0);
                Log("launcher_entry: probe ds2 context %p (first snapshot)", reinterpret_cast<void*>(ctx));
            }
            was = now;
        }
    }
    g_fieldBits = bits;
    g_fieldRead = true;
    if (g_config.probe && (bits != lastBits || flag20 != lastFlag))
        Log("launcher_entry: probe ds2 groups 0x%07x (was 0x%07x), scene+0x20 = %u", bits, lastBits == 0xFFFFFFFF ? 0 : lastBits, flag20);
    lastBits = bits;
    lastFlag = flag20;
}

void ProbeTick(ULONGLONG now) {
    static ULONGLONG last = 0;
    FieldTick();
    GateTick(now);
    if (!g_config.probe || !g_ready || now - last < 1000) return;
    last = now;
    for (auto* w : g_watched) {
        std::string line;
        for (int i = 0; i < w->slots; i++) {
            uint64_t v = w->counters[i].load(std::memory_order_relaxed);
            if (v != w->lastLogged[i]) {
                char part[32];
                snprintf(part, sizeof(part), " %d:+%llu", i, (unsigned long long)(v - w->lastLogged[i]));
                line += part;
                w->lastLogged[i] = v;
            }
        }
        if (!line.empty()) Log("launcher_entry: probe %s%s", w->name.c_str(), line.c_str());
        ProbeFields(*w);
    }
}

}  // namespace entry
}  // namespace autoboot
