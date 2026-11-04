// See fps.h. The DS3 part re-implements 0dm/DS3DebugFPS (Apache-2.0) in this DLL's own style:
// the same SprjFlipper fields and the same sprint-check constants, found by pattern.

#include "fps.h"

#include <MinHook.h>

#include <cmath>
#include <cstdint>
#include <cstring>
#include <string>

#include "log.h"
#include "memory.h"
#include "shutdown.h"

namespace autoboot {
namespace fps {
namespace {

std::wstring IniPath() { return SiblingPath(L"dscboot.ini"); }

DWORD IniInt(const wchar_t* key, DWORD fallback) {
    return GetPrivateProfileIntW(L"fps", key, static_cast<INT>(fallback), IniPath().c_str());
}

std::wstring IniText(const wchar_t* key) {
    wchar_t buf[MAX_PATH] = {};
    GetPrivateProfileStringW(L"fps", key, L"", buf, MAX_PATH, IniPath().c_str());
    return buf;
}

// The cap: 0 = no cap of ours (DS3 then uses 1000, its debug field needs a number).
int Cap() { return static_cast<int>(IniInt(L"cap", 60)); }

// ---- DSR and DS2: the vendored unlocks ----

// DSR reads the mouse through dinput8, and its unlock scales mouse movement per frame only for
// devices made through its own DirectInput8Create (it is normally loaded as dinput8.dll). Loaded
// under another name, the game's import is pointed at that export instead. If the game already
// made its devices, the mouse keeps the game's own per-frame speed (the log says so).
bool RedirectImport(const char* dll, const char* function, void* target) {
    auto* base = reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr));
    auto* dos = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
    auto* nt = reinterpret_cast<IMAGE_NT_HEADERS*>(base + dos->e_lfanew);
    const auto& dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!dir.VirtualAddress) return false;
    for (auto* imp = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + dir.VirtualAddress); imp->Name; imp++) {
        if (_stricmp(reinterpret_cast<char*>(base + imp->Name), dll) != 0 || !imp->OriginalFirstThunk) continue;
        auto* names = reinterpret_cast<IMAGE_THUNK_DATA*>(base + imp->OriginalFirstThunk);
        auto* iat = reinterpret_cast<IMAGE_THUNK_DATA*>(base + imp->FirstThunk);
        for (; names->u1.AddressOfData; names++, iat++) {
            if (IMAGE_SNAP_BY_ORDINAL(names->u1.Ordinal)) continue;
            auto* byName = reinterpret_cast<IMAGE_IMPORT_BY_NAME*>(base + names->u1.AddressOfData);
            if (strcmp(reinterpret_cast<char*>(byName->Name), function) != 0) continue;
            DWORD old = 0;
            if (!VirtualProtect(&iat->u1.Function, sizeof(void*), PAGE_READWRITE, &old)) return false;
            iat->u1.Function = reinterpret_cast<ULONG_PTR>(target);
            VirtualProtect(&iat->u1.Function, sizeof(void*), old, &old);
            return true;
        }
    }
    return false;
}

void LoadVendored(GameId game) {
    std::wstring name = IniText(L"dll");
    if (name.empty() || name.find_first_of(L"\\/:") != std::wstring::npos) {
        Log("fps: no unlock DLL named in [fps] dll; the frame rate stays the game's");
        return;
    }
    HMODULE mod = LoadLibraryW(SiblingPath(name.c_str()).c_str());
    if (!mod) {
        Log("fps: could not load %ls (Win32 %lu); the frame rate stays the game's", name.c_str(), GetLastError());
        return;
    }
    Log("fps: loaded %ls, cap %d; its own log is %s next to it", name.c_str(), Cap(),
        game == GameId::Dsr ? "DSR-FPS-Unlock.log" : "DS2-FPS-Unlock.log");
    if (game == GameId::Dsr) {
        void* create = reinterpret_cast<void*>(GetProcAddress(mod, "DirectInput8Create"));
        bool ok = create && RedirectImport("dinput8.dll", "DirectInput8Create", create);
        Log("fps: DSR mouse scaling %s", ok ? "on (dinput8 import points at the unlock)"
                                            : "not hooked; the mouse keeps the game's per-frame speed");
    }
}

// ---- DS3 ----

uintptr_t g_flipper = 0;
uintptr_t g_flipperSlot = 0;  // the game's static that points at the flipper: read again on every tick
float g_cap = 120.0f;
float* g_factors = nullptr;  // [0] stuck-check scale, [1] slowdown rate, [2] recovery rate; near the exe
void* g_moveOriginal = nullptr;

bool InModule(uintptr_t p, const ModuleImage& image) {
    return p >= reinterpret_cast<uintptr_t>(image.base) && p < reinterpret_cast<uintptr_t>(image.base) + image.size;
}

// The flipper is made by `mov ecx, 368h; call alloc; ... mov [rip+slot], rax`.
uintptr_t FindFlipper(const ModuleImage& image) {
    for (uint8_t* hit : FindAll(image, ParsePattern("b9 68 03 00 00 e8"), 64)) {
        for (int i = 0; i < 64 - 7; i++) {
            if (hit[i] != 0x48 || hit[i + 1] != 0x89 || hit[i + 2] != 0x05) continue;
            uintptr_t slot = reinterpret_cast<uintptr_t>(ResolveRelative(hit + i, 3, 7));
            uintptr_t object = 0, vtable = 0;
            if (ReadPtr(slot, object) && object && !(object & 7) && ReadPtr(object, vtable) && InModule(vtable, image)) {
                g_flipperSlot = slot;
                return object;
            }
            break;
        }
    }
    return 0;
}

// Same tuning as DS3DebugFPS: the stuck check (distance * 30 < 1) scaled to the frame time, and
// the per-frame slowdown/recovery rates turned into per-second ones.
extern "C" void dsc_fps_update_factors() {
    float frame = 1.0f / g_cap;
    float measured = 0;
    if (g_flipper && SafeRead(reinterpret_cast<void*>(g_flipper + 0x26C), &measured, sizeof(measured)) &&
        measured >= 1.0f / 480.0f && measured <= 0.05f)
        frame = measured;
    if (frame < 1.0f / 480.0f) frame = 1.0f / 480.0f;
    if (frame > 0.05f) frame = 0.05f;
    const float slack = g_cap >= 90.0f ? 1.2f : 1.0f;
    const float recovery = g_cap >= 90.0f ? 1.5f : 1.2f;
    g_factors[0] = 0.5f / frame * slack;
    g_factors[1] = std::exp(std::log(0.8f) * frame * 60.0f);
    g_factors[2] = std::exp(std::log(recovery) * frame * 60.0f);
}

extern "C" void* dsc_fps_move_original;
void* dsc_fps_move_original = nullptr;
extern "C" void dsc_fps_move_hook();
// Runs at the movement function's entry: keep its argument registers, refresh the factors,
// then continue into the original (MinHook's trampoline). rsp is 8 mod 16 on entry.
__asm__(
    ".text\n"
    ".globl dsc_fps_move_hook\n"
    "dsc_fps_move_hook:\n"
    "  pushq %r9\n  pushq %r8\n  pushq %rdx\n  pushq %rcx\n"
    "  subq $0x68, %rsp\n"
    "  movdqu %xmm0, 0x20(%rsp)\n  movdqu %xmm1, 0x30(%rsp)\n"
    "  movdqu %xmm2, 0x40(%rsp)\n  movdqu %xmm3, 0x50(%rsp)\n"
    "  call dsc_fps_update_factors\n"
    "  movdqu 0x20(%rsp), %xmm0\n  movdqu 0x30(%rsp), %xmm1\n"
    "  movdqu 0x40(%rsp), %xmm2\n  movdqu 0x50(%rsp), %xmm3\n"
    "  addq $0x68, %rsp\n"
    "  popq %rcx\n  popq %rdx\n  popq %r8\n  popq %r9\n"
    "  jmp *dsc_fps_move_original(%rip)\n");

// A page within rel32 reach after the image, for the redirected `mulss xmm, [rip+x]` operands.
float* AllocNearImage(const ModuleImage& image) {
    uintptr_t start = (reinterpret_cast<uintptr_t>(image.base) + image.size + 0xFFFF) & ~uintptr_t(0xFFFF);
    for (uintptr_t hint = start; hint < reinterpret_cast<uintptr_t>(image.base) + 0x70000000; hint += 0x10000) {
        void* page = VirtualAlloc(reinterpret_cast<void*>(hint), 0x1000, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
        if (page) return static_cast<float*>(page);
    }
    return nullptr;
}

bool Redirect(uint8_t* disp, void* target) {
    int64_t rel = reinterpret_cast<intptr_t>(target) - reinterpret_cast<intptr_t>(disp + 4);
    if (rel > INT32_MAX || rel < INT32_MIN) return false;
    int32_t r = static_cast<int32_t>(rel);
    std::string error;
    return PatchCode(disp, reinterpret_cast<uint8_t*>(&r), sizeof(r), error);
}

void FixSprint(const ModuleImage& image) {
    auto hits = FindAll(image, ParsePattern("f3 0f 58 ? 0f c6 ? ? 0f 51 ? f3 0f 59 05 ? ? ? ? 0f 2f"), 2);
    if (hits.size() != 1) {
        Log("fps: ds3 sprint check %s; sprinting above ~82 FPS stays slow", hits.empty() ? "not found" : "ambiguous");
        return;
    }
    uint8_t* hit = hits[0];
    uint8_t* function = nullptr;
    static const uint8_t prologue[] = {0x4C, 0x8B, 0xDC, 0x57, 0x48, 0x83, 0xEC, 0x70};
    for (int i = 8; i <= 0x180 && !function; i++)
        if (memcmp(hit - i, prologue, sizeof(prologue)) == 0) function = hit - i;
    g_factors = AllocNearImage(image);
    if (!function || !g_factors) {
        Log("fps: ds3 sprint fix skipped (%s)", function ? "no memory near the game" : "movement function not found");
        return;
    }
    dsc_fps_update_factors();
    // Hook first, so the factors are kept current before any operand reads them.
    MH_STATUS st = MH_Initialize();
    if ((st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) ||
        MH_CreateHook(function, reinterpret_cast<void*>(&dsc_fps_move_hook), &dsc_fps_move_original) != MH_OK ||
        MH_EnableHook(function) != MH_OK) {
        Log("fps: ds3 sprint fix skipped (could not hook the movement function)");
        return;
    }
    bool ok = Redirect(hit + 15, &g_factors[0]);
    bool rates = memcmp(hit + 0x29, "\xF3\x0F\x59\x05", 4) == 0 && memcmp(hit + 0x54, "\xF3\x0F\x59\x05", 4) == 0;
    if (ok && rates) ok = Redirect(hit + 0x2D, &g_factors[1]) && Redirect(hit + 0x58, &g_factors[2]);
    Log("fps: ds3 sprint fix %s at exe+0x%llx", ok ? (rates ? "applied" : "applied (stuck check only)") : "failed",
        static_cast<unsigned long long>(hit - image.base));
}

DWORD WINAPI RunDs3(LPVOID) {
    const int cap = Cap();
    g_cap = cap > 0 ? static_cast<float>(cap) : 1000.0f;
    auto image = MainModule();
    // DS3's code is decrypted at start-up and the flipper made a little later.
    for (int i = 0; i < 240 && !g_flipper && !ShuttingDown(); i++) {
        g_flipper = FindFlipper(image);
        if (!g_flipper) Sleep(250);
    }
    if (!g_flipper) {
        Log("fps: ds3 SprjFlipper not found in 60 s; the frame rate stays 60");
        return 0;
    }
    Log("fps: ds3 SprjFlipper at %p, cap %.0f", reinterpret_cast<void*>(g_flipper), g_cap);
    if (IniInt(L"ds3_sprint_fix", 1)) FixSprint(image);
    // Write the cap and keep it: the game may reset its debug fields (e.g. on a quit to title).
    for (;;) {
        // Never into a flipper the game freed while it closes (heap corruption at exit, shutdown.h).
        if (ShuttingDown()) return 0;
        // Only the flipper the game's static points at now; none (or not a flipper): skip this tick.
        uintptr_t current = 0, vtable = 0;
        if (!ReadPtr(g_flipperSlot, current) || !current || !ReadPtr(current, vtable) || !InModule(vtable, image)) {
            Sleep(2000);
            continue;
        }
        if (current != g_flipper) {
            Log("fps: ds3 SprjFlipper is now at %p", reinterpret_cast<void*>(current));
            g_flipper = current;
        }
        float now = 0;
        uint8_t use = 0;
        SafeRead(reinterpret_cast<void*>(g_flipper + 0x354), &now, sizeof(now));
        SafeRead(reinterpret_cast<void*>(g_flipper + 0x358), &use, sizeof(use));
        if (now != g_cap || use != 1) {
            const uint8_t on = 1;
            if (ShuttingDown()) return 0;
            // WriteProcessMemory on ourselves fails instead of faulting if the object went away.
            if (!WriteProcessMemory(GetCurrentProcess(), reinterpret_cast<void*>(g_flipper + 0x354), &g_cap, sizeof(g_cap), nullptr) ||
                !WriteProcessMemory(GetCurrentProcess(), reinterpret_cast<void*>(g_flipper + 0x358), &on, 1, nullptr)) {
                Log("fps: ds3 SprjFlipper no longer writable; stopping");
                return 0;
            }
            static int writes = 0;
            if (writes++ < 5) Log("fps: ds3 debug frame rate set to %.0f (was %.1f, use=%u)", g_cap, now, use);
        }
        Sleep(2000);
    }
}

}  // namespace

bool Enabled() { return IniInt(L"enabled", 0) != 0 && Cap() != 60; }

void Start(GameId game) {
    if (!Enabled()) return;
    if (game == GameId::Ds3) {
        HANDLE t = CreateThread(nullptr, 0, RunDs3, nullptr, 0, nullptr);
        if (t) CloseHandle(t);
    } else if (game == GameId::Dsr || game == GameId::Ds2) {
        LoadVendored(game);
    }
}

}  // namespace fps
}  // namespace autoboot
