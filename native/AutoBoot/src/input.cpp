#include "input.h"
#include "embed.h"
#include "log.h"

#include <MinHook.h>
#include <psapi.h>
#include <atomic>
#include <cctype>
#include <cstdio>
#include <cstring>
#include <mutex>

namespace autoboot {

namespace xinput {

// Layout of XINPUT_STATE, declared here so we do not link xinput.lib.
struct Gamepad {
    WORD wButtons;
    BYTE bLeftTrigger;
    BYTE bRightTrigger;
    SHORT sThumbLX, sThumbLY, sThumbRX, sThumbRY;
};
struct State {
    DWORD dwPacketNumber;
    Gamepad Gamepad;
};

using GetStateFn = DWORD(WINAPI*)(DWORD, State*);

static std::atomic<WORD> g_fake{0};
static std::atomic<DWORD> g_fakeSeq{0};
static std::atomic<bool> g_realSeen{false};
static std::atomic<bool> g_block{false};
static std::atomic<bool> g_present{false};
static std::mutex g_padMutex;
static Pad g_lastPad;

struct Hooked {
    const wchar_t* dll;
    LPCSTR proc;
    void* target = nullptr;
    GetStateFn original = nullptr;
};

// One slot per (dll, proc); the detours index into it.
static Hooked g_hooks[] = {
    {L"xinput1_4.dll", "XInputGetState"},     {L"xinput1_4.dll", MAKEINTRESOURCEA(100)},
    {L"xinput1_3.dll", "XInputGetState"},     {L"xinput1_3.dll", MAKEINTRESOURCEA(100)},
    {L"xinput9_1_0.dll", "XInputGetState"},   {L"xinput1_2.dll", "XInputGetState"},
    {L"xinput1_1.dll", "XInputGetState"},
};
static std::mutex g_mutex;
static bool g_mhReady = false;

static std::atomic<unsigned long> g_reads{0}, g_fakeReads{0};

static DWORD Filter(GetStateFn original, DWORD index, State* state) {
    DWORD result = original(index, state);
    if (index != 0 || !state) return result;
    WORD fake = g_fake.load();
    g_reads++;
    if (fake && !g_block.load()) g_fakeReads++;
    if (result == ERROR_SUCCESS) {
        if ((state->Gamepad.wButtons & ~fake) != 0) g_realSeen = true;
    }
    {
        std::lock_guard<std::mutex> lock(g_padMutex);
        g_lastPad.connected = result == ERROR_SUCCESS;
        if (g_lastPad.connected) {
            const auto& g = state->Gamepad;
            g_lastPad.buttons = g.wButtons;
            g_lastPad.leftTrigger = g.bLeftTrigger;
            g_lastPad.rightTrigger = g.bRightTrigger;
            g_lastPad.lx = g.sThumbLX; g_lastPad.ly = g.sThumbLY;
            g_lastPad.rx = g.sThumbRX; g_lastPad.ry = g.sThumbRY;
        } else {
            g_lastPad = Pad{};
        }
    }
    if (g_block.load()) {
        // Keep the packet number moving so the game sees the release, then nothing.
        DWORD packet = result == ERROR_SUCCESS ? state->dwPacketNumber : 0;
        memset(state, 0, sizeof(*state));
        state->dwPacketNumber = packet ^ 0x80000000u;
        return ERROR_SUCCESS;
    }
    if (fake == 0 && g_fakeSeq.load() == 0 && !g_present.load()) return result;
    if (result != ERROR_SUCCESS) {
        // No real pad: present a neutral one so the faked buttons reach the game.
        memset(state, 0, sizeof(*state));
        result = ERROR_SUCCESS;
    }
    state->Gamepad.wButtons |= fake;
    // A game skips a state whose packet number did not change, so bump it with every edge.
    state->dwPacketNumber += g_fakeSeq.load() << 20;
    return result;
}

#define DETOUR(n) \
    static DWORD WINAPI Detour##n(DWORD i, State* s) { return Filter(g_hooks[n].original, i, s); }
DETOUR(0) DETOUR(1) DETOUR(2) DETOUR(3) DETOUR(4) DETOUR(5) DETOUR(6)
static void* const g_detours[] = {(void*)Detour0, (void*)Detour1, (void*)Detour2, (void*)Detour3,
                                  (void*)Detour4, (void*)Detour5, (void*)Detour6};
static_assert(sizeof(g_detours) / sizeof(g_detours[0]) == sizeof(g_hooks) / sizeof(g_hooks[0]), "one detour per hook");

// XINPUT_CAPABILITIES. A game may ask for a pad's capabilities before it reads its state, and
// skip a slot that reports "not connected", so while the boot presents its pad this says yes.
struct Capabilities {
    BYTE Type;
    BYTE SubType;
    WORD Flags;
    Gamepad Gamepad;
    WORD LeftMotor, RightMotor;
};
using GetCapsFn = DWORD(WINAPI*)(DWORD, DWORD, Capabilities*);

struct HookedCaps {
    const wchar_t* dll;
    void* target = nullptr;
    GetCapsFn original = nullptr;
};
static HookedCaps g_caps[] = {{L"xinput1_4.dll"}, {L"xinput1_3.dll"}, {L"xinput9_1_0.dll"}};

static DWORD FilterCaps(GetCapsFn original, DWORD index, DWORD flags, Capabilities* caps) {
    DWORD result = original(index, flags, caps);
    if (index != 0 || !caps || result == ERROR_SUCCESS || !g_present.load()) return result;
    memset(caps, 0, sizeof(*caps));
    caps->Type = 1;     // XINPUT_DEVTYPE_GAMEPAD
    caps->SubType = 1;  // XINPUT_DEVSUBTYPE_GAMEPAD
    caps->Gamepad.wButtons = 0xF3FF;
    caps->Gamepad.bLeftTrigger = caps->Gamepad.bRightTrigger = 0xFF;
    caps->Gamepad.sThumbLX = caps->Gamepad.sThumbLY = caps->Gamepad.sThumbRX = caps->Gamepad.sThumbRY = -64;
    return ERROR_SUCCESS;
}

#define CAPS_DETOUR(n) \
    static DWORD WINAPI CapsDetour##n(DWORD i, DWORD f, Capabilities* c) { return FilterCaps(g_caps[n].original, i, f, c); }
CAPS_DETOUR(0) CAPS_DETOUR(1) CAPS_DETOUR(2)
static void* const g_capsDetours[] = {(void*)CapsDetour0, (void*)CapsDetour1, (void*)CapsDetour2};

static void InstallCapsHooks(std::string& log) {
    for (size_t i = 0; i < sizeof(g_caps) / sizeof(g_caps[0]); i++) {
        auto& h = g_caps[i];
        if (h.target) continue;
        HMODULE mod = GetModuleHandleW(h.dll);
        if (!mod) continue;
        void* target = reinterpret_cast<void*>(GetProcAddress(mod, "XInputGetCapabilities"));
        if (!target) continue;
        if (MH_CreateHook(target, g_capsDetours[i], reinterpret_cast<void**>(&h.original)) != MH_OK ||
            MH_EnableHook(target) != MH_OK)
            continue;
        h.target = target;
        char line[96];
        snprintf(line, sizeof(line), "hooked %ls!XInputGetCapabilities; ", h.dll);
        log += line;
    }
}

// RemoveHooks only disables (MinHook keeps the trampolines); the next InstallHooks enables them again. Before
// 2026-11-04 it counted a disabled hook as hooked, so a tap after RemoveHooks reported success and reached nothing.
static bool g_disabled = false;

// The XInput modules loaded in this process, for the log when none could be hooked (DSR 2026-11-04: no hook for the
// whole boot, and nothing said why).
static std::string LoadedXInputModules() {
    HMODULE mods[1024];
    DWORD bytes = 0;
    if (!K32EnumProcessModules(GetCurrentProcess(), mods, sizeof(mods), &bytes)) return "module list failed";
    std::string out;
    for (DWORD i = 0; i < bytes / sizeof(HMODULE) && i < 1024; i++) {
        wchar_t path[MAX_PATH] = {};
        if (!GetModuleFileNameW(mods[i], path, MAX_PATH)) continue;
        const wchar_t* name = wcsrchr(path, L'\\');
        name = name ? name + 1 : path;
        if (_wcsnicmp(name, L"xinput", 6) != 0) continue;
        char line[MAX_PATH + 8];
        snprintf(line, sizeof(line), "%s%ls", out.empty() ? "" : ", ", path);
        out += line;
    }
    return out.empty() ? "none" : out;
}

int InstallHooks(std::string& log) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_mhReady) {
        MH_STATUS st = MH_Initialize();
        if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
            log += "MH_Initialize failed; ";
            return 0;
        }
        g_mhReady = true;
    }
    if (g_disabled) {
        for (auto& h : g_hooks)
            if (h.target) MH_EnableHook(h.target);
        for (auto& h : g_caps)
            if (h.target) MH_EnableHook(h.target);
        g_disabled = false;
        log += "enabled again; ";
    }
    InstallCapsHooks(log);
    int hooked = 0;
    for (size_t i = 0; i < sizeof(g_hooks) / sizeof(g_hooks[0]); i++) {
        auto& h = g_hooks[i];
        if (h.target) {
            hooked++;
            continue;
        }
        HMODULE mod = GetModuleHandleW(h.dll);
        if (!mod) continue;
        void* target = reinterpret_cast<void*>(GetProcAddress(mod, h.proc));
        if (!target) continue;
        // Ordinal 100 and the named export can be the same function in some builds.
        bool duplicate = false;
        for (auto& other : g_hooks)
            if (&other != &h && other.target == target) duplicate = true;
        if (duplicate) continue;
        if (MH_CreateHook(target, g_detours[i], reinterpret_cast<void**>(&h.original)) != MH_OK ||
            MH_EnableHook(target) != MH_OK) {
            char line[96];
            snprintf(line, sizeof(line), "hook failed on %ls; ", h.dll);
            log += line;
            continue;
        }
        h.target = target;
        hooked++;
        char line[96];
        snprintf(line, sizeof(line), "hooked %ls!%s; ", h.dll,
                 IS_INTRESOURCE(h.proc) ? "#100" : h.proc);
        log += line;
    }
    if (hooked == 0) log += "no XInput DLL hooked; xinput modules loaded: " + LoadedXInputModules() + "; ";
    return hooked;
}

void RemoveHooks() {
    std::lock_guard<std::mutex> lock(g_mutex);
    g_fake = 0;
    g_present = false;
    for (auto& h : g_hooks) {
        if (h.target) MH_DisableHook(h.target);
    }
    for (auto& h : g_caps) {
        if (h.target) MH_DisableHook(h.target);
    }
    g_disabled = true;
}

// Hooks an XInput DLL the moment the game loads it (kernelbase LoadLibraryExW, which LoadLibraryA/W/ExA end in), not
// at the next one-second poll of the boot or the next tap: a game can load XInput late, after the boot has its result.
using LoadLibraryExWFn = HMODULE(WINAPI*)(LPCWSTR, HANDLE, DWORD);
static LoadLibraryExWFn g_loadLibraryExW = nullptr;

static HMODULE WINAPI LoadLibraryExWDetour(LPCWSTR name, HANDLE file, DWORD flags) {
    HMODULE mod = g_loadLibraryExW(name, file, flags);
    if (mod && name && !(flags & (LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE | LOAD_LIBRARY_AS_DATAFILE_EXCLUSIVE))) {
        const wchar_t* base = wcsrchr(name, L'\\');
        base = base ? base + 1 : name;
        if (_wcsnicmp(base, L"xinput", 6) == 0) {
            std::string log;
            int n = InstallHooks(log);
            Log("xinput: %ls loaded; %d hook(s): %s", name, n, log.c_str());
        }
    }
    return mod;
}

void HookOnLoad() {
    static std::atomic<bool> done{false};
    if (done.exchange(true)) return;
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) { Log("xinput: MH_Initialize failed (%d); no load hook", st); return; }
    HMODULE kb = GetModuleHandleW(L"kernelbase.dll");
    void* target = kb ? reinterpret_cast<void*>(GetProcAddress(kb, "LoadLibraryExW")) : nullptr;
    if (!target || MH_CreateHook(target, reinterpret_cast<void*>(LoadLibraryExWDetour), reinterpret_cast<void**>(&g_loadLibraryExW)) != MH_OK ||
        MH_EnableHook(target) != MH_OK) {
        Log("xinput: LoadLibraryExW hook failed; XInput loaded later is hooked at the next poll or tap");
        return;
    }
    Log("xinput: load hook on (an XInput DLL loaded later is hooked at once)");
}

void SetFakeButtons(WORD buttons) {
    if (g_fake.exchange(buttons) != buttons) g_fakeSeq++;
}

bool RealButtonsSeen() { return g_realSeen.load(); }

void SetPresent(bool present) { g_present = present; }

static std::atomic<WORD> g_testReal{0};

Pad LastRealPad() {
    std::lock_guard<std::mutex> lock(g_padMutex);
    Pad pad = g_lastPad;
    if (WORD test = g_testReal.load()) {
        pad.connected = true;
        pad.buttons |= test;
    }
    return pad;
}

void SetTestRealButtons(WORD buttons) { g_testReal = buttons; }

void SetBlockGame(bool block) { g_block = block; }

WORD FakeButtons() { return g_fake.load(); }

void ReadStats(unsigned long& reads, unsigned long& fakeReads) {
    reads = g_reads.load();
    fakeReads = g_fakeReads.load();
}

bool GameBlocked() { return g_block.load(); }

WORD ParseButton(const std::string& name) {
    struct { const char* name; WORD bit; } table[] = {
        {"UP", 0x0001},    {"DOWN", 0x0002}, {"LEFT", 0x0004}, {"RIGHT", 0x0008},
        {"START", 0x0010}, {"BACK", 0x0020}, {"LS", 0x0040},   {"RS", 0x0080},
        {"LB", 0x0100},    {"RB", 0x0200},   {"A", 0x1000},    {"B", 0x2000},
        {"X", 0x4000},     {"Y", 0x8000},
    };
    for (auto& e : table)
        if (_stricmp(e.name, name.c_str()) == 0) return e.bit;
    return 0;
}

}  // namespace xinput

namespace keyboard {

bool GameHasFocus() {
    // The real foreground, not what the hooks tell the game (embed.h): a key typed now must reach us.
    HWND fg = embed::RealForegroundWindow();
    if (!fg) return false;
    DWORD pid = 0;
    GetWindowThreadProcessId(fg, &pid);
    return pid == GetCurrentProcessId() || embed::FocusInGame();
}

bool Tap(WORD vk, DWORD holdMs) {
    if (!GameHasFocus()) return false;  // never type into another program
    // Both the virtual key and the scan code: Michael's keys.ps1 found that DS3 ignores
    // KEYEVENTF_SCANCODE-only input.
    WORD scan = static_cast<WORD>(MapVirtualKeyW(vk, MAPVK_VK_TO_VSC));
    bool extended = vk == VK_UP || vk == VK_DOWN || vk == VK_LEFT || vk == VK_RIGHT;
    INPUT in[1] = {};
    in[0].type = INPUT_KEYBOARD;
    in[0].ki.wVk = vk;
    in[0].ki.wScan = scan;
    in[0].ki.dwFlags = extended ? KEYEVENTF_EXTENDEDKEY : 0;
    SendInput(1, in, sizeof(INPUT));
    Sleep(holdMs);
    in[0].ki.dwFlags |= KEYEVENTF_KEYUP;
    SendInput(1, in, sizeof(INPUT));
    return true;
}

WORD ParseKey(const std::string& name) {
    if (name.size() == 1) {
        char c = static_cast<char>(toupper(name[0]));
        if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return static_cast<WORD>(c);
    }
    struct { const char* name; WORD vk; } table[] = {
        {"RETURN", VK_RETURN}, {"ENTER", VK_RETURN}, {"SPACE", VK_SPACE}, {"ESCAPE", VK_ESCAPE},
        {"UP", VK_UP},         {"DOWN", VK_DOWN},    {"LEFT", VK_LEFT},   {"RIGHT", VK_RIGHT},
        {"TAB", VK_TAB},
    };
    for (auto& e : table)
        if (_stricmp(e.name, name.c_str()) == 0) return e.vk;
    return 0;
}

}  // namespace keyboard

}  // namespace autoboot
