// [trace] attune, the hook version (attunetrace.h): no debug registers (Arxan crashed DSR right after DR0-DR3 were armed,
// kit boot p15). MinHook detours, the way gamehud / freecam already hook DSR code:
//   - InventoryFind(inventory, type, id) -> record index or -1 (DSR 1.03.1 0x140749950: a linear search of the inventory's
//     28-byte records by type and id; for goods it first reads the EquipParamGoods row for the key-item flag);
//   - the uniform param getters getter(out, id) (24 in DSR 1.03.1, e.g. EquipParamGoods 0x14052BC30): each calls the param
//     resource getter with a constant index (lea ecx,[rdx+N]) and binary-searches the row by id. The index is logged.
// Logged: every distinct (hook, param index, id, caller) for spell-range ids (3000-5999, or attune_listed / attune_hidden),
// rate-limited (attune_max_lines), and every attune_summary_ms the call counts of the listed and the hidden id per hook.
// Stage 1 (after attune_delay_ms): InventoryFind and the goods getter. Stage 2 (attune_getters = 1, after
// attune_getters_delay_ms): every other uniform getter. Each stage is logged before it is applied.
#include <windows.h>

#include <array>
#include <atomic>
#include <map>
#include <mutex>
#include <set>
#include <string>
#include <tuple>
#include <utility>
#include <vector>

#include "MinHook.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace attunetrace {

namespace {

constexpr int kMaxGetters = 32;
const char* kInventoryFind =
    "48 8B C4 48 89 58 08 48 89 68 10 48 89 70 18 48 89 78 20 41 56 48 83 EC 30 8B B1 80 01 00 00 41 8B E8 8B 99 40 01 00 00 FF C6 44 8B F2 48 8B F9";
// the index byte follows the pattern (lea ecx,[rdx+N])
const char* kGetter = "48 89 5C 24 08 57 48 83 EC 20 8B DA 48 8B F9 85 D2 0F 88 ?? ?? ?? ?? 33 D2 8D 4A";
constexpr int kGetterIndexAt = 27;  // the byte after the 27-byte pattern (attunehook_test)

uint32_t g_listed = 3000, g_hidden = 3005, g_maxLines = 3000;
uint64_t g_base = 0, g_size = 0;
std::mutex g_mutex;
std::set<std::tuple<int, uint32_t, uint64_t>> g_seen;     // (hook, id, caller)
std::map<std::pair<int, uint32_t>, long> g_counts;          // (hook, id) for listed / hidden
std::atomic<bool> g_on{false};
int g_index[kMaxGetters];                                   // param index per getter slot; slot kMaxGetters-1 unused

uint64_t Static(uint64_t a) { return a >= g_base && a < g_base + g_size ? a - g_base + 0x140000000ull : 0; }

bool Interesting(uint32_t id) { return (id >= 3000 && id < 6000) || id == g_listed || id == g_hidden; }

// hook -1 = InventoryFind, 0.. = getter slot
void Note(int hook, int param, uint32_t id, uint64_t ret, int extra) {
    if (!g_on.load() || !Interesting(id)) return;
    bool log = false;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        if (id == g_listed || id == g_hidden) g_counts[{hook, id}]++;
        if (g_seen.size() < g_maxLines && g_seen.insert({hook, id, ret}).second) log = true;
    }
    if (!log) return;
    if (hook < 0) Log("trace: find goods %u -> %d from 0x%llx", id, extra, (unsigned long long)Static(ret));
    else Log("trace: getter param %d id %u from 0x%llx", param, id, (unsigned long long)Static(ret));
}

using FindFn = int (*)(void*, uint32_t, uint32_t);
FindFn g_find = nullptr;
int FindDetour(void* inv, uint32_t type, uint32_t id) {
    int r = g_find(inv, type, id);
    if (type == 0x40000000u) Note(-1, -1, id, reinterpret_cast<uint64_t>(__builtin_return_address(0)), r);
    return r;
}

using GetterFn = uint64_t (*)(void*, uint32_t, uint64_t, uint64_t);
GetterFn g_orig[kMaxGetters] = {};
uint8_t* g_target[kMaxGetters] = {};

template <int I>
uint64_t GetterDetour(void* out, uint32_t id, uint64_t r8, uint64_t r9) {
    uint64_t r = g_orig[I](out, id, r8, r9);
    Note(I, g_index[I], id, reinterpret_cast<uint64_t>(__builtin_return_address(0)), 0);
    return r;
}

template <int... I>
constexpr std::array<void*, sizeof...(I)> MakeDetours(std::integer_sequence<int, I...>) {
    return {reinterpret_cast<void*>(&GetterDetour<I>)...};
}

bool Hook(uint8_t* at, void* detour, void** original, const char* what) {
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) { Log("trace: MH_Initialize failed (%d)", st); return false; }
    if (MH_CreateHook(at, detour, original) != MH_OK || MH_EnableHook(at) != MH_OK) {
        Log("trace: could not hook %s at 0x%llx", what, (unsigned long long)Static(reinterpret_cast<uint64_t>(at)));
        return false;
    }
    return true;
}

DWORD IniInt(const wchar_t* key, DWORD fallback) {
    return GetPrivateProfileIntW(L"trace", key, static_cast<INT>(fallback), SiblingPath(L"dscboot.ini").c_str());
}

void Summary() {
    std::lock_guard<std::mutex> lock(g_mutex);
    std::string s;
    for (auto& [k, n] : g_counts) {
        char b[96];
        snprintf(b, sizeof(b), " %s%d/%u=%ld", k.first < 0 ? "find" : "p", k.first < 0 ? 0 : g_index[k.first], k.second, n);
        s += b;
    }
    Log("trace: counts (hook/id=calls):%s", s.empty() ? " none" : s.c_str());
}

DWORD WINAPI Run(LPVOID) {
    g_listed = IniInt(L"attune_listed", 3000);
    g_hidden = IniInt(L"attune_hidden", 3005);
    g_maxLines = IniInt(L"attune_max_lines", 3000);
    DWORD delay = IniInt(L"attune_delay_ms", 5000), seconds = IniInt(L"attune_seconds", 900);
    DWORD getters = IniInt(L"attune_getters", 0), gettersDelay = IniInt(L"attune_getters_delay_ms", 60000);
    DWORD summaryMs = IniInt(L"attune_summary_ms", 15000);
    Sleep(delay);
    auto img = MainModule();
    g_base = reinterpret_cast<uint64_t>(img.base);
    g_size = img.size;

    auto finds = FindAll(img, ParsePattern(kInventoryFind), 2);
    auto gets = FindAll(img, ParsePattern(kGetter), kMaxGetters - 1);
    Log("trace: hooks mode: InventoryFind %zu match(es), uniform param getters %zu", finds.size(), gets.size());
    static const auto detours = MakeDetours(std::make_integer_sequence<int, kMaxGetters>{});
    int goodsSlot = -1;
    for (size_t i = 0; i < gets.size(); ++i) {
        g_target[i] = gets[i];
        g_index[i] = gets[i][kGetterIndexAt];
        if (g_index[i] == 3) goodsSlot = static_cast<int>(i);
    }
    // stage 1
    Log("trace: stage 1: hooking InventoryFind%s", goodsSlot >= 0 ? " and the goods getter (param 3)" : "");
    g_on = true;
    if (finds.size() == 1) Hook(finds[0], reinterpret_cast<void*>(&FindDetour), reinterpret_cast<void**>(&g_find), "InventoryFind");
    else Log("trace: InventoryFind not hooked (%zu matches)", finds.size());
    if (goodsSlot >= 0) Hook(g_target[goodsSlot], detours[goodsSlot], reinterpret_cast<void**>(&g_orig[goodsSlot]), "goods getter");
    Log("trace: stage 1 in place");

    ULONGLONG start = GetTickCount64(), lastSummary = start;
    bool stage2 = false;
    while (GetTickCount64() - start < seconds * 1000ull) {
        Sleep(250);
        if (getters && !stage2 && GetTickCount64() - start >= gettersDelay) {
            stage2 = true;
            Log("trace: stage 2: hooking %zu more param getters", gets.size() - (goodsSlot >= 0 ? 1 : 0));
            int n = 0;
            for (size_t i = 0; i < gets.size(); ++i) {
                if (static_cast<int>(i) == goodsSlot) continue;
                char what[48];
                snprintf(what, sizeof(what), "param getter %d", g_index[i]);
                if (Hook(g_target[i], detours[i], reinterpret_cast<void**>(&g_orig[i]), what)) ++n;
            }
            Log("trace: stage 2 in place (%d hooked)", n);
        }
        if (GetTickCount64() - lastSummary >= summaryMs) { Summary(); lastSummary = GetTickCount64(); }
    }
    g_on = false;  // detours stay (unhooking while a game thread is inside one is not worth the risk); they only pass through
    Summary();
    Log("trace: done after %lus", seconds);
    return 0;
}

}  // namespace

void StartHooks() {
    Log("trace: attune on (hooks; no debug registers)");
    HANDLE t = CreateThread(nullptr, 0, Run, nullptr, 0, nullptr);
    if (t) CloseHandle(t);
}

}  // namespace attunetrace
}  // namespace autoboot
