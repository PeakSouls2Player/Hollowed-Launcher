#include "attune_range.h"

#include <windows.h>

#include <atomic>

#include "MinHook.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace attune_range {
namespace {

using SetterFn = void (*)(int32_t, int32_t);
using GetterFn = void* (*)(void*, int32_t);
struct GetterOut { int32_t id; int32_t pad; void* row; };

SetterFn g_setter = nullptr;
std::atomic<bool> g_on{false};
std::atomic<int> g_widened{0}, g_passed{0};
int g_ini = -1;

void SetterDetour(int32_t first, int32_t last) {
    int32_t to = Widened(first, last, g_on.load());
    if (to != last) {
        if (g_widened.fetch_add(1) < 8) Log("attune_range: Attune Magic range (%d, %d) -> (%d, %d)", first, last, first, to);
    } else if (g_passed.fetch_add(1) < 8) {
        Log("attune_range: range (%d, %d) passed unchanged", first, last);
    }
    g_setter(first, to);
}

DWORD WINAPI HookThread(LPVOID) {
    auto img = MainModule();
    uint8_t* setter = nullptr;
    GetterFn shop = nullptr;
    // up to 2 min after the world: Arxan decrypts code late (attune_page waits the same way)
    for (int tries = 0; tries < 600 && (!setter || !shop); ++tries) {
        if (!setter) { auto h = FindAll(img, ParsePattern(kSetter), 2); if (h.size() == 1) setter = h[0]; }
        if (!shop) { auto h = FindAll(img, ParsePattern(kShopGetter), 2); if (h.size() == 1) shop = reinterpret_cast<GetterFn>(h[0]); }
        if (!setter || !shop) Sleep(200);
    }
    if (!setter) { Log("attune_range: range setter not found (exactly 1 match needed): off"); return 0; }
    bool probe = false;
    if (shop) {
        GetterOut out{-1, 0, nullptr};
        shop(&out, kProbeRow);
        probe = out.row != nullptr;
    }
    bool on = Decide(g_ini, probe);
    Log("attune_range: ini %d, ShopLineupParam %d %s -> %s", g_ini, kProbeRow, shop ? (probe ? "present" : "absent") : "getter not found", on ? "on" : "off");
    if (!on) return 0;
    MH_STATUS st = MH_Initialize();
    if ((st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) ||
        MH_CreateHook(setter, reinterpret_cast<void*>(&SetterDetour), reinterpret_cast<void**>(&g_setter)) != MH_OK ||
        MH_EnableHook(setter) != MH_OK) {
        Log("attune_range: could not hook the range setter: off");
        return 0;
    }
    g_on = true;
    Log("attune_range: on (bonfire range %d-%d -> %d-%d)", kVanillaFirst, kVanillaLast, kVanillaFirst, kWidenedLast);
    return 0;
}

}  // namespace

void Configure(GameId game) {
    if (game != GameId::Dsr) return;
    g_ini = static_cast<int>(GetPrivateProfileIntW(L"attune", L"menu_range", -1, SiblingPath(L"dscboot.ini").c_str()));
    if (g_ini == 0) { Log("attune_range: off (menu_range = 0)"); return; }
    if (HANDLE t = CreateThread(nullptr, 0, HookThread, nullptr, 0, nullptr)) CloseHandle(t);
}

}  // namespace attune_range
}  // namespace autoboot
