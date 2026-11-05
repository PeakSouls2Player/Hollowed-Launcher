#include "gamehud.h"

#include <windows.h>
#include <atomic>
#include <climits>
#include <cstring>

#include "MinHook.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace gamehud {

namespace {

// DS2 SotFS FeOperatorFrontend update (rcx = frontend, xmm1 = step).
const char* kDs2Update =
    "48 89 5C 24 20 55 56 57 48 83 EC 50 0F 29 74 24 40 48 8B D9 0F 28 F1 E8 ?? ?? ?? ?? 33 ED 39 AB 68 04 00 00";

using UpdateFn = void (*)(void*, float);
UpdateFn g_original = nullptr;
bool g_ready = false;
bool g_tried = false;
std::atomic<bool> g_hidden{false};
int g_logged = 0;
int g_afterShow = 0;  // frames to log the HUD state for after it is shown again

// The class name from the object's RTTI (x64 complete object locator: +0x0C the type descriptor's image offset).
const char* ClassName(uintptr_t obj) {
    static char buf[96];
    uintptr_t vt = 0, col = 0;
    int32_t td = 0;
    auto base = reinterpret_cast<uintptr_t>(GetModuleHandleW(nullptr));
    if (!ReadPtr(obj, vt) || !ReadPtr(vt - 8, col) || !ReadI32(col + 0x0C, td) ||
        !SafeRead(reinterpret_cast<void*>(base + td + 0x10), buf, sizeof(buf) - 1))
        return "?";
    buf[sizeof(buf) - 1] = 0;
    return buf;
}

int32_t State(uintptr_t fe) {
    int32_t s = 0;
    ReadI32(fe + 0x340, s);
    return s;
}

void LogScenes(uintptr_t fe) {
    for (int i = 0; i < 25; ++i) {
        uintptr_t scene = 0;
        if (ReadPtr(fe + 0x10 + 8 * i, scene) && scene) Log("gamehud: ds2 slot %d %s", i, ClassName(scene));
    }
    int64_t n = 0;
    SafeRead(reinterpret_cast<void*>(fe + 0x338), &n, sizeof(n));
    Log("gamehud: ds2 fading list %lld, state 0x%X", static_cast<long long>(n), State(fe));
}

void Detour(void* fePtr, float step) {
    auto fe = reinterpret_cast<uintptr_t>(fePtr);
    auto* flag = reinterpret_cast<volatile uint8_t*>(fe + 8);
    if (!g_hidden) {
        if (g_afterShow == 150) {
            // The game shows its HUD again when the player's numbers change ([fe+0x458] against the player's own):
            // a value no player has makes the next update fade it in.
            int32_t none = INT32_MIN;
            std::memcpy(reinterpret_cast<void*>(fe + 0x458), &none, sizeof(none));
        }
        g_original(fePtr, step);
        if (g_afterShow > 0 && (--g_afterShow % 30) == 0) Log("gamehud: ds2 shown, state 0x%X", State(fe));
        return;
    }
    if (g_logged < 1) {
        g_logged++;
        Log("gamehud: ds2 frontend %p, flag %u", fePtr, *flag);
        LogScenes(fe);
    }
    uint8_t before = *flag;
    *flag = 1;
    g_original(fePtr, step);
    *flag = before;
}

}  // namespace

bool Install(GameId game) {
    if (g_ready) return true;
    if (g_tried) return false;
    g_tried = true;
    if (game != GameId::Ds2) {
        Log("gamehud: hiding the HUD is not available in %s", GameName(game));
        return false;
    }
    auto hits = FindAll(MainModule(), ParsePattern(kDs2Update), 2);
    if (hits.size() != 1) {
        Log("gamehud: ds2 frontend update not found (%zu matches); HUD stays", hits.size());
        return false;
    }
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
        Log("gamehud: MH_Initialize failed (%d)", st);
        return false;
    }
    if (MH_CreateHook(hits[0], reinterpret_cast<void*>(&Detour), reinterpret_cast<void**>(&g_original)) != MH_OK ||
        MH_EnableHook(hits[0]) != MH_OK) {
        Log("gamehud: could not hook the ds2 frontend update");
        return false;
    }
    g_ready = true;
    Log("gamehud: ready (ds2, frontend update exe+0x%X)",
        static_cast<unsigned>(hits[0] - reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr))));
    return true;
}

bool Available() { return g_ready; }

void SetHidden(bool hidden) {
    if (g_hidden.exchange(hidden) == hidden) return;
    if (!hidden) g_afterShow = 150;
    Log("gamehud: %s", hidden ? "hidden" : "shown");
}

}  // namespace gamehud
}  // namespace autoboot
