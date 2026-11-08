// Smoke test host for dscboot.dll, built as DarkSoulsIII.exe and run under Wine or Windows.
// It plants the DS3 patterns dscboot scans for, polls XInput like a game, and walks a tiny
// title -> main menu -> loading -> in world flow when it sees the A button go down.
#include <windows.h>
#define DIRECTINPUT_VERSION 0x0800
#include <dinput.h>
#include <cstdint>
#include <cstdlib>
#include <cstdio>
#include <cstring>

struct Gamepad { WORD wButtons; BYTE lt, rt; SHORT lx, ly, rx, ry; };
struct State { DWORD packet; Gamepad pad; };
using GetStateFn = DWORD(WINAPI*)(DWORD, State*);

#ifdef FAKE_STATIC_XINPUT
// Built with -DFAKE_STATIC_XINPUT -lxinput1_3: XInputGetState is imported, as DarkSoulsRemastered.exe imports it
// (XINPUT1_3 ordinal 2), and every read goes through this exe's import table slot (__imp_XInputGetState).
extern "C" void* __imp_XInputGetState;  // the import slot itself (libxinput1_3.a)
static DWORD WINAPI ImportedGetState(DWORD i, State* s) { return reinterpret_cast<GetStateFn>(__imp_XInputGetState)(i, s); }

// FAKE_FOREIGN=ms: that long after dscboot loads, another layer takes this exe's slot, as Steam's did on DSR
// (INFERRED, 2026-11-04): it calls what the slot held and hands the game a pad with no buttons. Taps then reach the hooked
// function and are read, but the game sees none, unless dscboot's own slot detour is outside this layer again.
static GetStateFn g_foreignPrev = nullptr;
static volatile LONG g_foreignCalls = 0;
static DWORD WINAPI ForeignGetState(DWORD i, State* s) {
    InterlockedIncrement(&g_foreignCalls);
    DWORD r = g_foreignPrev(i, s);
    if (r == ERROR_SUCCESS && s) s->pad.wButtons = 0;
    return r;
}
static DWORD WINAPI ForeignThread(LPVOID ms) {
    Sleep(static_cast<DWORD>(reinterpret_cast<uintptr_t>(ms)));
    void** slot = reinterpret_cast<void**>(&__imp_XInputGetState);
    DWORD old = 0;
    VirtualProtect(slot, sizeof(void*), PAGE_READWRITE, &old);
    g_foreignPrev = reinterpret_cast<GetStateFn>(*slot);
    *slot = reinterpret_cast<void*>(ForeignGetState);
    VirtualProtect(slot, sizeof(void*), old, &old);
    printf("FAKEGAME foreign layer took the XInputGetState slot\n");
    return 0;
}
#endif

// FAKE_PREPATCH=1: before dscboot loads, XInputGetState's prologue already jumps elsewhere (another program's hook: a
// 14-byte absolute jmp to a detour that runs the first 21 bytes, as copied, and jumps back). Only for xinput1_3 builds
// whose prologue is 48 89 54 24 10 89 4c 24 08 48 83 ec 58 c7 44 24 34 00 00 00 00 (DSR's copy, June 2010).
static GetStateFn g_prepatchTramp = nullptr;
static volatile LONG g_prepatchCalls = 0;
static DWORD WINAPI PrepatchDetour(DWORD i, State* s) { InterlockedIncrement(&g_prepatchCalls); return g_prepatchTramp(i, s); }
static bool Prepatch(void* target) {
    static const BYTE expect[21] = {0x48, 0x89, 0x54, 0x24, 0x10, 0x89, 0x4c, 0x24, 0x08, 0x48, 0x83,
                                    0xec, 0x58, 0xc7, 0x44, 0x24, 0x34, 0x00, 0x00, 0x00, 0x00};
    if (memcmp(target, expect, sizeof(expect)) != 0) return false;
    auto* tramp = static_cast<BYTE*>(VirtualAlloc(nullptr, 64, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE));
    memcpy(tramp, target, 21);
    BYTE back[14] = {0xFF, 0x25, 0, 0, 0, 0};
    uintptr_t to = reinterpret_cast<uintptr_t>(target) + 21;
    memcpy(back + 6, &to, 8);
    memcpy(tramp + 21, back, 14);
    g_prepatchTramp = reinterpret_cast<GetStateFn>(tramp);
    BYTE jmp[14] = {0xFF, 0x25, 0, 0, 0, 0};
    uintptr_t det = reinterpret_cast<uintptr_t>(PrepatchDetour);
    memcpy(jmp + 6, &det, 8);
    DWORD old = 0;
    VirtualProtect(target, 14, PAGE_EXECUTE_READWRITE, &old);
    memcpy(target, jmp, 14);
    VirtualProtect(target, 14, old, &old);
    FlushInstructionCache(GetCurrentProcess(), target, 14);
    return true;
}

// The fake engine statics.
static uintptr_t g_worldChrMan = 0;        // -> WorldChrMan object
static uint8_t g_worldChrManObj[0x100];    // +0x80 = PlayerIns
static int32_t g_loadingFlag[2] = {0, 0};  // dscboot reads the int32 one byte before the resolved address
static uintptr_t g_playerIns = 0x1234;

static uint8_t g_code[256] = {
    // WorldChrMan: 48 8b 0d rel32 | 45 33 c0 48 8d 55 e7 e8 rel32 0f 2f 73 70 72 0d f3 x8 0f 11 43 70
    0x48, 0x8b, 0x0d, 0, 0, 0, 0, 0x45, 0x33, 0xc0, 0x48, 0x8d, 0x55, 0xe7, 0xe8, 1, 2, 3, 4,
    0x0f, 0x2f, 0x73, 0x70, 0x72, 0x0d, 0xf3, 9, 9, 9, 9, 9, 9, 9, 9, 0x0f, 0x11, 0x43, 0x70,
    0xcc, 0xcc,
    // Loading (offset 40): c6 05 rel32 imm8 | e8 rel32 84 c0 0f 94 c0 e9
    0xc6, 0x05, 0, 0, 0, 0, 0x01, 0xe8, 1, 2, 3, 4, 0x84, 0xc0, 0x0f, 0x94, 0xc0, 0xe9,
    0xcc, 0xcc,
    // Logo site (offset 60): e8 rel32 90 4d 8b c7 49 8b d4 48 8b c8 e8 rel32
    0xe8, 5, 6, 7, 8, 0x90, 0x4d, 0x8b, 0xc7, 0x49, 0x8b, 0xd4, 0x48, 0x8b, 0xc8, 0xe8, 5, 6, 7, 8,
    0xc7, 0x44, 0x24, 0x50, 0x01, 0x00, 0x00, 0x00,
    // Look-alike site (as on 1.15.2) that must stay untouched: same 20 bytes, then [rsp+20h]
    0xe8, 5, 6, 7, 8, 0x90, 0x4d, 0x8b, 0xc7, 0x49, 0x8b, 0xd4, 0x48, 0x8b, 0xc8, 0xe8, 5, 6, 7, 8,
    0xc7, 0x44, 0x24, 0x20, 0x01, 0x00, 0x00, 0x00,
    0xcc, 0xcc, 0xcc, 0xcc,
    // DSR WorldChrManImp (offset 120): 48 8b 0d rel32 0f 28 f1 48 85 c9 74 xx 48 89 7c; PlayerIns at +0x68.
    // Copy the exe to DarkSoulsRemastered.exe to test the DSR flow (no loading flag; the DSR logo site below).
    0x48, 0x8b, 0x0d, 0, 0, 0, 0, 0x0f, 0x28, 0xf1, 0x48, 0x85, 0xc9, 0x74, 0x05, 0x48, 0x89, 0x7c,
    0xcc, 0xcc,
    // DS2 GameManagerImp (offset 140, [selftest] fake_game = ds2): 48 8b 35 rel32 48 8b e9 48 85 f6; the player at +0xD0.
    0x48, 0x8b, 0x35, 0, 0, 0, 0, 0x48, 0x8b, 0xe9, 0x48, 0x85, 0xf6, 0xcc, 0xcc, 0xcc, 0xcc, 0xcc, 0xcc, 0xcc,
    // DS2 LoadState (offset 160): 48 89 05 rel32 b0 01 48 83 c4 28; + 0x11C = 1 while loading.
    0x48, 0x89, 0x05, 0, 0, 0, 0, 0xb0, 0x01, 0x48, 0x83, 0xc4, 0x28,
    0xcc, 0xcc, 0xcc,
    // DSR logo site (offset 176, dsr-nologo): test al,al; je; mov edx,1 (offset 180); lea ecx,[rdx+3Bh]; call; mov [rbx+10h],4
    0x84, 0xc0, 0x74, 0x14, 0xba, 0x01, 0x00, 0x00, 0x00, 0x8d, 0x4a, 0x3b, 0xe8, 5, 6, 7, 8,
    0xc7, 0x43, 0x10, 0x04, 0x00, 0x00, 0x00,
    0xcc, 0xcc, 0xcc, 0xcc,
    // DS2 logo site (offset 204, ds2-nologo): xor eax,eax; cmp [rip],al; mov byte [rip],1; setne al (offset 219); mov [rcx+10h],eax
    0x33, 0xc0, 0x38, 0x05, 1, 2, 3, 4, 0xc6, 0x05, 1, 2, 3, 4, 0x01, 0x0f, 0x95, 0xc0, 0x89, 0x41, 0x10,
};
static uint8_t g_ds2GameObj[0x100];   // + 0xD0 = the player
static uint8_t g_ds2LoadObj[0x200];   // + 0x11C = 1 while loading
static uintptr_t g_ds2GameMan = 0, g_ds2LoadState = 0;

static void SetRel(int at, int instrLen, const void* target) {
    int32_t rel = (int32_t)((intptr_t)target - (intptr_t)(g_code + at + instrLen));
    memcpy(g_code + at + (at == 40 ? 2 : 3), &rel, 4);
}

// FAKE_ACTIVE_GATE: the pad counts only while the window was told it is active, not merely while GetForegroundWindow
// says so: "app" (or 1) by WM_ACTIVATEAPP, as DS3 (real run 2026-11-03); "activate" by WM_ACTIVATE's LOWORD(wParam),
// as DS2 (DarkSoulsII.exe 0x140F05F44: msg 6 -> its active byte at + 0x16D, which its input checks).
// "ds2": as DarkSoulsII.exe. The pad is read only while the input object's active byte (+0x16D) is on, as long as its
// "pad in the foreground" byte (+0x16E) is; WM_ACTIVATE sets the byte (FAKE_DS2_NO_LISTENER=1: it does not, as in handoff
// run 7 where the nudge left the pad unread) and the setup clears it when GetActiveWindow is not the game. The keyboard
// is DirectInput with DISCL_FOREGROUND, dropped and made again on any read error. The object's pointer is exported for
// dscboot (dsc_fake_ds2_input), with the game window at +0x80.
extern "C" __declspec(dllexport) uintptr_t dsc_fake_ds2_input = 0;
static uint8_t g_ds2Input[0x200];
static bool g_gateDs2 = false, g_ds2Listener = true;
static bool g_activeGate = false, g_gateActivate = false;
static volatile bool g_active = false;
static WNDPROC g_staticProc = nullptr;
static LRESULT CALLBACK GateProc(HWND h, UINT msg, WPARAM wp, LPARAM lp) {
    if (g_gateDs2 && msg == WM_ACTIVATE && g_ds2Listener) {
        g_ds2Input[0x16D] = LOWORD(wp) != WA_INACTIVE;
        printf("FAKEGAME ds2 WM_ACTIVATE %d\n", (int)g_ds2Input[0x16D]);
    }
    if (!g_gateDs2 && msg == (g_gateActivate ? WM_ACTIVATE : WM_ACTIVATEAPP)) {
        g_active = g_gateActivate ? LOWORD(wp) != WA_INACTIVE : wp != 0;
        printf("FAKEGAME %s %d\n", g_gateActivate ? "WM_ACTIVATE" : "WM_ACTIVATEAPP", (int)g_active);
    }
    // FAKE_HIDDEN: a WM_ACTIVATE that reaches DefWindowProc sets the keyboard focus, and a test host the shell started
    // may take the real foreground that way (2026-11-04: from Chrome, with the window never shown). Not passed on.
    if (getenv("FAKE_HIDDEN") && (msg == WM_ACTIVATE || msg == WM_ACTIVATEAPP)) return 0;
    return CallWindowProcW(g_staticProc, h, msg, wp, lp);
}

int main() {
    // FAKE_OUT: the report goes to this file (started with no console at all).
    if (const char* out = getenv("FAKE_OUT")) {
        freopen(out, "w", stdout);
        setvbuf(stdout, nullptr, _IONBF, 0);
    }
    g_worldChrMan = (uintptr_t)g_worldChrManObj;
    SetRel(0, 7, &g_worldChrMan);
    SetRel(40, 7, (uint8_t*)g_loadingFlag + 1);
    SetRel(120, 7, &g_worldChrMan);
    g_ds2GameMan = (uintptr_t)g_ds2GameObj;
    g_ds2LoadState = (uintptr_t)g_ds2LoadObj;
    SetRel(140, 7, &g_ds2GameMan);
    SetRel(160, 7, &g_ds2LoadState);

    // FAKE_XINPUT_LATE=ms: XInput is loaded only after dscboot, that long later (1 = 1500), so only dscboot's load hook (or
    // a later poll) can hook it. FAKE_WORLD_NO_POLL=1: the pad is not read any more once in the world (taps must say NOT READ).
    // FAKE_WORLD_MS: how long to stay in the world (6000).
    const bool xinputLate = getenv("FAKE_XINPUT_LATE") != nullptr;
    const bool worldNoPoll = getenv("FAKE_WORLD_NO_POLL") != nullptr;
    const ULONGLONG worldMs = getenv("FAKE_WORLD_MS") ? strtoull(getenv("FAKE_WORLD_MS"), nullptr, 10) : 6000;
    GetStateFn getState = nullptr;
    auto loadXInput = [&]() {
        HMODULE xi = LoadLibraryW(L"xinput1_3.dll");
        getState = xi ? (GetStateFn)GetProcAddress(xi, "XInputGetState") : nullptr;
        return getState != nullptr;
    };
    if (!xinputLate && !loadXInput()) { printf("FAKEGAME no xinput\n"); return 2; }
    if (getenv("FAKE_PREPATCH") && getState)
        printf("FAKEGAME prologue pre-patched: %d\n", Prepatch(reinterpret_cast<void*>(getState)) ? 1 : 0);
#ifdef FAKE_STATIC_XINPUT
    getState = ImportedGetState;  // every read through this exe's import slot
#endif
    // A game window, so the boot's hide-until-loaded can be checked (hide = alpha under Wine).
    // FAKE_NO_ACTIVATE=1: shown without being activated, as a game started while another app keeps the foreground.
    const bool noActivate = getenv("FAKE_NO_ACTIVATE") != nullptr;
    // FAKE_HIDDEN=1: never shown at all (a test that must not put anything on the screen).
    const bool hidden = getenv("FAKE_HIDDEN") != nullptr;
    HWND wnd = CreateWindowExW(0, L"STATIC", L"fake game", WS_OVERLAPPEDWINDOW | (noActivate || hidden ? 0 : WS_VISIBLE), 0, 0, 320, 200,
                               nullptr, nullptr, nullptr, nullptr);
    if (noActivate && !hidden) ShowWindow(wnd, SW_SHOWNOACTIVATE);
    g_activeGate = getenv("FAKE_ACTIVE_GATE") != nullptr;
    g_gateActivate = g_activeGate && strcmp(getenv("FAKE_ACTIVE_GATE"), "activate") == 0;
    g_gateDs2 = g_activeGate && strcmp(getenv("FAKE_ACTIVE_GATE"), "ds2") == 0;
    g_ds2Listener = !getenv("FAKE_DS2_NO_LISTENER");
    // FAKE_DS2_ACCEPT: what advances the menus, "pad", "kb" or both (default).
    const char* accept = getenv("FAKE_DS2_ACCEPT") ? getenv("FAKE_DS2_ACCEPT") : "both";
    const bool acceptPad = strcmp(accept, "kb") != 0, acceptKb = strcmp(accept, "pad") != 0;
    IDirectInput8W* di = nullptr;
    IDirectInputDevice8W* kb = nullptr;
    int kbRecreated = 0, kbFailed = 0, padSkipped = 0;
    if (g_gateDs2) {
        *(HWND*)(g_ds2Input + 0x80) = wnd;
        g_ds2Input[0x16D] = GetActiveWindow() == wnd;  // the setup (0x140EF6640)
        g_ds2Input[0x16E] = 1;                          // SetForeGround.Pad
        g_ds2Input[0x16F] = 1;                          // SetForeGround.Keyboard
        dsc_fake_ds2_input = (uintptr_t)g_ds2Input;
        DirectInput8Create(GetModuleHandleW(nullptr), DIRECTINPUT_VERSION, IID_IDirectInput8W, (void**)&di, nullptr);
        printf("FAKEGAME ds2 gates: active %d, accept %s\n", g_ds2Input[0x16D], accept);
    }
    g_active = GetForegroundWindow() == wnd;
    g_staticProc = (WNDPROC)SetWindowLongPtrW(wnd, GWLP_WNDPROC, (LONG_PTR)GateProc);
    int ignoredPresses = 0;
    auto alphaOf = [&]() -> int {
        if (!(GetWindowLongPtrW(wnd, GWL_EXSTYLE) & WS_EX_LAYERED)) return 255;
        BYTE a = 255; DWORD flags = 0;
        GetLayeredWindowAttributes(wnd, nullptr, &a, &flags);
        return (flags & LWA_ALPHA) ? a : 255;
    };
    int alphaInMenu = -1;
    if (!LoadLibraryW(L"dscboot.dll")) { printf("FAKEGAME LoadLibrary(dscboot) failed %lu\n", GetLastError()); return 2; }
#ifdef FAKE_STATIC_XINPUT
    if (const char* ms = getenv("FAKE_FOREIGN"))
        CloseHandle(CreateThread(nullptr, 0, ForeignThread, reinterpret_cast<LPVOID>(static_cast<uintptr_t>(strtoul(ms, nullptr, 10))), 0, nullptr));
#endif
    if (xinputLate) {
        DWORD lateMs = strtoul(getenv("FAKE_XINPUT_LATE"), nullptr, 10);
        Sleep(lateMs > 1 ? lateMs : 1500);
        if (!loadXInput()) { printf("FAKEGAME no xinput\n"); return 2; }
        printf("FAKEGAME xinput loaded late\n");
    }
    int worldReads = 0, worldA = 0;

    enum { Title, Menu, Loading, World } phase = Title;
    const char* names[] = {"title", "menu", "loading", "world"};
    bool wasDown = false;
    ULONGLONG start = GetTickCount64(), loadStart = 0;
    while (GetTickCount64() - start < 30000 + worldMs) {
        MSG m;
        while (PeekMessageW(&m, nullptr, 0, 0, PM_REMOVE)) DispatchMessageW(&m);
        State s{};
        bool down = false;
        if (g_gateDs2) {
            // The pad (0x140F05574): skipped while the window is not active.
            if (g_ds2Input[0x16E] && !g_ds2Input[0x16D]) padSkipped++;
            else if (acceptPad) down = getState(0, &s) == ERROR_SUCCESS && (s.pad.wButtons & 0x1010);
            // The keyboard (0x140F06DD0): made, set to the foreground, acquired; any error drops it.
            if (acceptKb && di) {
                if (!kb && SUCCEEDED(di->CreateDevice(GUID_SysKeyboard, &kb, nullptr))) {
                    kb->SetDataFormat(&c_dfDIKeyboard);
                    kb->SetCooperativeLevel(wnd, DISCL_FOREGROUND | DISCL_NONEXCLUSIVE);
                    if (FAILED(kb->Acquire())) { kb->Release(); kb = nullptr; }
                    kbRecreated++;
                }
                BYTE keys[256] = {};
                if (kb && FAILED(kb->GetDeviceState(sizeof(keys), keys))) { kbFailed++; kb->Release(); kb = nullptr; }
                else if (kb && (keys[DIK_RETURN] & 0x80)) down = true;
            }
        } else {
            if (phase != World || !worldNoPoll) down = getState(0, &s) == ERROR_SUCCESS && (s.pad.wButtons & 0x1000);
            if (phase == World && !worldNoPoll) { worldReads++; if (down && !wasDown) worldA++; }
        }
        if (down && g_activeGate && !g_gateDs2 && !g_active) {
            if (!wasDown) ignoredPresses++;
            wasDown = true;
            down = false;
            Sleep(16);
            continue;
        }
        bool edge = down && !wasDown;
        wasDown = down;
        auto before = phase;
        if (phase == Title && edge) phase = Menu;
        else if (phase == Menu && edge) { phase = Loading; loadStart = GetTickCount64(); g_loadingFlag[0] = 0x100; *(int32_t*)(g_ds2LoadObj + 0x11C) = 1; }
        else if (phase == Loading && GetTickCount64() - loadStart > 2000) {
            phase = World; g_loadingFlag[0] = 0;
            memcpy(g_worldChrManObj + 0x80, &g_playerIns, sizeof(g_playerIns));
            memcpy(g_worldChrManObj + 0x68, &g_playerIns, sizeof(g_playerIns));  // DSR
            memcpy(g_ds2GameObj + 0xD0, &g_playerIns, sizeof(g_playerIns));      // DS2
            *(int32_t*)(g_ds2LoadObj + 0x11C) = 0;
        }
        if (phase != before) printf("FAKEGAME t=%llu %s\n", GetTickCount64() - start, names[phase]);
        if (phase == Menu && alphaInMenu < 0) alphaInMenu = alphaOf();
        if (phase == World && GetTickCount64() - loadStart > worldMs) break;
        Sleep(16);
    }
    // Only the real site of the game the DLL takes this host for is patched; the DS3 look-alike at 88 keeps its call.
    bool ds3Patched = g_code[60] == 0x48 && g_code[61] == 0x31 && g_code[62] == 0xC0;
    bool dsrPatched = g_code[180] == 0xba && g_code[181] == 0x00 && g_code[176] == 0x84 && g_code[188] == 0xe8;
    bool ds2Patched = g_code[219] == 0xb0 && g_code[220] == 0x01 && g_code[221] == 0x90 && g_code[222] == 0x89;
    int sitesPatched = (ds3Patched ? 1 : 0) + (dsrPatched ? 1 : 0) + (ds2Patched ? 1 : 0);
    bool patched = sitesPatched == 1 && g_code[88] == 0xe8;
    printf("FAKEGAME logo sites patched: ds3=%d dsr=%d ds2=%d\n", ds3Patched, dsrPatched, ds2Patched);
    printf("FAKEGAME world pad reads %d, A presses seen in the world %d\n", worldReads, worldA);
    if (getenv("FAKE_PREPATCH")) printf("FAKEGAME calls through the pre-patched prologue %ld\n", g_prepatchCalls);
#ifdef FAKE_STATIC_XINPUT
    if (getenv("FAKE_FOREIGN")) printf("FAKEGAME calls through the foreign layer %ld\n", g_foreignCalls);
#endif
    printf("FAKEGAME end phase=%s logo_patched=%d alpha_in_menu=%d alpha_at_end=%d\n", names[phase], patched,
           alphaInMenu, alphaOf());
    if (g_activeGate) printf("FAKEGAME presses ignored while not active: %d\n", ignoredPresses);
    if (g_gateDs2)
        printf("FAKEGAME ds2 pad reads skipped (inactive) %d, keyboard made %d times, reads failed %d, active at end %d\n",
               padSkipped, kbRecreated, kbFailed, g_ds2Input[0x16D]);
    return phase == World && patched ? 0 : 1;
}
