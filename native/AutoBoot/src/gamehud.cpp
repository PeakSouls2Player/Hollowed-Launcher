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

std::atomic<bool> g_hidden{false};
bool g_ready = false;
bool g_tried = false;

bool HookAt(uint8_t* at, void* detour, void** original, const char* what) {
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
        Log("gamehud: MH_Initialize failed (%d)", st);
        return false;
    }
    if (MH_CreateHook(at, detour, original) != MH_OK || MH_EnableHook(at) != MH_OK) {
        Log("gamehud: could not hook the %s", what);
        return false;
    }
    return true;
}

unsigned Rva(const void* p) {
    return static_cast<unsigned>(reinterpret_cast<const uint8_t*>(p) -
                                 reinterpret_cast<const uint8_t*>(GetModuleHandleW(nullptr)));
}

namespace ds2 {

// DS2 SotFS FeOperatorFrontend update (rcx = frontend, xmm1 = step).
const char* kDs2Update =
    "48 89 5C 24 20 55 56 57 48 83 EC 50 0F 29 74 24 40 48 8B D9 0F 28 F1 E8 ?? ?? ?? ?? 33 ED 39 AB 68 04 00 00";

// FeSceneGuide's show/hide (rcx = the scene, dl = shown): calls vfunc +0xC8 with dl on its three parts (0x107AC1,
// 0x107AC4, 0x107AC3: the button, the text, the plate) and keeps dl at [scene+0x28]; the scene's own update
// (exe+0x509690) calls it again with [scene+0x28] every frame, so a 0 there keeps the prompt hidden. The prompt
// ("Rest at bonfire", "Light bonfire", "Talk") is not in the fading list (photo-freecam.md F18).
const char* kGuideShow =
    "48 8B C4 48 89 58 08 48 89 68 10 48 89 70 18 57 48 83 EC 60 48 8B 71 08 33 ED 0F B6 DA 89 68 E8 89 68 E0 89 68 D8 "
    "89 68 D0 89 68 C8 48 8B F9 89 68 C0 45 33 C9 45 33 C0 BA C1 7A 10 00 48 8B CE";

using UpdateFn = void (*)(void*, float);
using GuideShowFn = void (*)(void*, uint8_t);
UpdateFn g_original = nullptr;
GuideShowFn g_guideShow = nullptr;
uintptr_t g_guide = 0;       // the FeSceneGuide hidden by us (0 = none)
uint8_t g_guideBefore = 0;   // its [scene+0x28] before
std::atomic<bool> g_guideRestore{false};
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

uintptr_t FindGuide(uintptr_t fe) {
    for (int i = 0; i < 25; ++i) {
        uintptr_t scene = 0;
        if (ReadPtr(fe + 0x10 + 8 * i, scene) && scene && std::strstr(ClassName(scene), "FeSceneGuide@@")) return scene;
    }
    return 0;
}

// Game thread, after the frontend update: the prompt off while the HUD is hidden, back as it was after.
void Guide(uintptr_t fe, bool hide) {
    if (!g_guideShow) return;
    if (!hide) {
        if (g_guideRestore.exchange(false) && g_guide) {
            uintptr_t now = FindGuide(fe);
            if (now == g_guide) g_guideShow(reinterpret_cast<void*>(g_guide), g_guideBefore);
            Log("gamehud: ds2 prompt (FeSceneGuide) %s", now == g_guide ? "restored" : "gone (not restored)");
        }
        g_guide = 0;
        return;
    }
    uintptr_t scene = FindGuide(fe);
    if (!scene) return;
    uint8_t shown = 0;
    if (!SafeRead(reinterpret_cast<void*>(scene + 0x28), &shown, 1)) return;
    if (scene != g_guide) {
        g_guide = scene;
        g_guideBefore = shown;
        Log("gamehud: ds2 prompt (FeSceneGuide %p) hidden, was %u", reinterpret_cast<void*>(scene), shown);
    }
    if (shown) g_guideShow(reinterpret_cast<void*>(scene), 0);
}

void Detour(void* fePtr, float step) {
    auto fe = reinterpret_cast<uintptr_t>(fePtr);
    auto* flag = reinterpret_cast<volatile uint8_t*>(fe + 8);
    if (!g_hidden) {
        Guide(fe, false);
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
    Guide(fe, true);
}

bool Install() {
    auto hits = FindAll(MainModule(), ParsePattern(kDs2Update), 2);
    if (hits.size() != 1) {
        Log("gamehud: ds2 frontend update not found (%zu matches); HUD stays", hits.size());
        return false;
    }
    if (!HookAt(hits[0], reinterpret_cast<void*>(&Detour), reinterpret_cast<void**>(&g_original), "ds2 frontend update"))
        return false;
    auto guide = FindAll(MainModule(), ParsePattern(kGuideShow), 2);
    if (guide.size() == 1) g_guideShow = reinterpret_cast<GuideShowFn>(guide[0]);
    Log("gamehud: ready (ds2, frontend update exe+0x%X, prompt %s)", Rva(hits[0]),
        g_guideShow ? "hidden too" : "not found (stays)");
    return true;
}

void OnShow() {
    g_afterShow = 150;
    g_guideRestore = true;
}

}  // namespace ds2

// DSR: the player gauge dialog's update (FrpgMenuDlgPCGauge, vtable +0x80) copies the HUD option, byte +0x11 of the
// game options ([GameDataMan]+0x58), into the dialog's visible flag every frame. While hidden the hook clears that byte
// for the call and puts the player's value back after it, so the option itself (and the save) never changes.
// docs/research/photo-freecam.md, H1, H2, H5.
namespace dsr {

// In the update's body: mov r14, rcx ... call <options getter>; movzx edx, byte [rax+0x11]; mov rcx, r14;
// call <dialog SetVisible>. The function starts 0x7A before the match, with this prologue.
const char* kGaugeBody =
    "4C 8B F1 48 89 4C 24 68 E8 ?? ?? ?? ?? 33 FF 84 C0 0F 85 ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F B6 50 11 49 8B CE E8";
const char* kGaugePrologue = "48 8B C4 55 56 57 41 54 41 55 41 56 41 57 48 8D A8 38 FE FF FF";
constexpr int kBodyOffset = 0x7A;
constexpr int kHudByte = 0x11;

using UpdateFn = void (*)(void*, float);
using OptionsFn = uint8_t* (*)();
UpdateFn g_original = nullptr;
OptionsFn g_options = nullptr;
int g_logged = 0;

void Detour(void* dlg, float step) {
    uint8_t* opt = g_hidden ? g_options() : nullptr;
    if (!opt) {
        g_original(dlg, step);
        return;
    }
    uint8_t before = opt[kHudByte];
    if (g_logged < 1) {
        g_logged++;
        Log("gamehud: dsr gauge dialog %p, options %p, hud %u", dlg, opt, before);
    }
    opt[kHudByte] = 0;
    g_original(dlg, step);
    opt[kHudByte] = before;
}

bool Install() {
    auto hits = FindAll(MainModule(), ParsePattern(kGaugeBody), 2);
    if (hits.size() != 1) {
        Log("gamehud: dsr gauge update not found (%zu matches); HUD stays", hits.size());
        return false;
    }
    uint8_t* fn = hits[0] - kBodyOffset;
    auto prologue = ParsePattern(kGaugePrologue);
    for (size_t i = 0; i < prologue.size(); ++i)
        if (fn[i] != prologue[i].value) {
            Log("gamehud: dsr gauge update prologue differs at +%zu; HUD stays", i);
            return false;
        }
    g_options = reinterpret_cast<OptionsFn>(ResolveRelative(hits[0] + 23, 1, 5));
    if (!HookAt(fn, reinterpret_cast<void*>(&Detour), reinterpret_cast<void**>(&g_original), "dsr gauge update"))
        return false;
    Log("gamehud: ready (dsr, gauge update exe+0x%X, options getter exe+0x%X)", Rva(fn),
        Rva(reinterpret_cast<void*>(g_options)));
    return true;
}

}  // namespace dsr

// DS3: the HUD option is byte +0x11 of the game options ([GameDataMan]+0x58; 0 = off, 1 = on, 2 = a third mode), read by
// the HUD layout each frame (0 clears every element's visible flag), partly from code that is still encrypted on disk. While hidden the byte is 0 and the player's value is put back when
// photo mode closes. docs/research/photo-freecam.md, H3, H4, H6.
namespace ds3 {

// The game's options getter: mov rax, [GameDataMan]; test rax, rax; je; mov rax, [rax+0x58]; ret.
const char* kOptionsGetter = "48 8B 05 ?? ?? ?? ?? 48 85 C0 74 ?? 48 8B 40 58 C3";
constexpr int kHudByte = 0x11;

using OptionsFn = uint8_t* (*)();
OptionsFn g_options = nullptr;
uint8_t* g_hiddenAt = nullptr;  // the options the byte was cleared in
uint8_t g_saved = 1;

bool Install() {
    auto hits = FindAll(MainModule(), ParsePattern(kOptionsGetter), 2);
    if (hits.size() != 1) {
        Log("gamehud: ds3 options getter not found (%zu matches); HUD stays", hits.size());
        return false;
    }
    g_options = reinterpret_cast<OptionsFn>(hits[0]);
    Log("gamehud: ready (ds3, options getter exe+0x%X)", Rva(hits[0]));
    return true;
}

void Apply(bool hidden) {
    if (hidden) {
        uint8_t* opt = g_options();
        if (!opt) {
            Log("gamehud: ds3 options not there yet; HUD stays");
            return;
        }
        g_hiddenAt = opt;
        g_saved = opt[kHudByte];
        opt[kHudByte] = 0;
        Log("gamehud: ds3 options %p, hud %u -> 0", opt, g_saved);
        return;
    }
    if (!g_hiddenAt) return;
    // Only if these are still the game's options and nobody changed the byte meanwhile.
    if (g_options() == g_hiddenAt && g_hiddenAt[kHudByte] == 0) g_hiddenAt[kHudByte] = g_saved;
    Log("gamehud: ds3 hud %u", g_options() == g_hiddenAt ? g_hiddenAt[kHudByte] : 255);
    g_hiddenAt = nullptr;
}

}  // namespace ds3

GameId g_game = GameId::Unknown;

}  // namespace

bool Install(GameId game) {
    if (g_ready) return true;
    if (g_tried) return false;
    g_tried = true;
    g_game = game;
    switch (game) {
        case GameId::Ds2: g_ready = ds2::Install(); break;
        case GameId::Dsr: g_ready = dsr::Install(); break;
        case GameId::Ds3: g_ready = ds3::Install(); break;
        default: Log("gamehud: hiding the HUD is not available in %s", GameName(game)); break;
    }
    return g_ready;
}

bool Available() { return g_ready; }

void SetHidden(bool hidden) {
    if (g_hidden.exchange(hidden) == hidden) return;
    if (g_game == GameId::Ds2 && !hidden) ds2::OnShow();
    if (g_game == GameId::Ds3 && g_ready) ds3::Apply(hidden);
    Log("gamehud: %s", hidden ? "hidden" : "shown");
}

}  // namespace gamehud
}  // namespace autoboot
