// Smoke test host for the overlay in dscboot.dll, built as DarkSoulsIII.exe and run under Wine
// (with a virtual X display) or Windows. It plays both sides of the overlay:
//   - a fake DS3: a D3D11 window that presents every frame, the DS3 statics at the 1.15.2
//     addresses the overlay's build table expects, a player that sits at a bonfire after 3 s,
//     and a fake Travel menu function and quit-to-title flag;
//   - a fake launcher: the \\.\pipe\DSCollection.Overlay server, which sends the character and
//     destinations, then asks for a quit to title.
// Exit code 0 = hello, rest, quit and at_title all happened. Screenshots are taken from outside
// (test/overlay-smoke.sh) while the toast and the panel are up.
#include <windows.h>
#include <d3d11.h>
#include <cmath>
#include <cstdint>
#include <cstdlib>
#include <cstdio>
#include <cstring>
#include <string>
#define DIRECTINPUT_VERSION 0x0800
#include <dinput.h>

// DS3 1.15.2 addresses (exe-relative) the overlay checks and uses: gamecalls.cpp.
static const uintptr_t kWorldChrMan = 0x477fdb8, kMenuMan = 0x4763258, kTravelMenu = 0xbecff0;

// One big zeroed block in the image, so those addresses land inside our own module.
static uint8_t g_image[0x4800000];

static uint8_t g_code[128] = {
    // WorldChrMan: 48 8b 0d rel32 | 45 33 c0 48 8d 55 e7 e8 rel32 0f 2f 73 70 72 0d f3 x8 0f 11 43 70
    0x48, 0x8b, 0x0d, 0, 0, 0, 0, 0x45, 0x33, 0xc0, 0x48, 0x8d, 0x55, 0xe7, 0xe8, 1, 2, 3, 4,
    0x0f, 0x2f, 0x73, 0x70, 0x72, 0x0d, 0xf3, 9, 9, 9, 9, 9, 9, 9, 9, 0x0f, 0x11, 0x43, 0x70,
    0xcc, 0xcc,
    // Loading (offset 40): c6 05 rel32 imm8 | e8 rel32 84 c0 0f 94 c0 e9
    0xc6, 0x05, 0, 0, 0, 0, 0x01, 0xe8, 1, 2, 3, 4, 0x84, 0xc0, 0x0f, 0x94, 0xc0, 0xe9,
    0xcc, 0xcc, 0xcc, 0xcc, 0xcc, 0xcc,
    // DS2 GameManagerImp (offset 64, fake_game = ds2): 48 8b 35 rel32 48 8b e9 48 85 f6; the player at +0xD0.
    0x48, 0x8b, 0x35, 0, 0, 0, 0, 0x48, 0x8b, 0xe9, 0x48, 0x85, 0xf6, 0xcc, 0xcc, 0xcc,
    // DS2 LoadState (offset 80): 48 89 05 rel32 b0 01 48 83 c4 28; +0x11C = 1 while loading.
    0x48, 0x89, 0x05, 0, 0, 0, 0, 0xb0, 0x01, 0x48, 0x83, 0xc4, 0x28,
};
static int32_t g_loadingFlag[2] = {0, 0};
static uintptr_t g_ds2GameMan = 0, g_ds2LoadState = 0;  // DS2 statics: -> objects
static uint8_t* g_ds2Obj = nullptr;  // the DS2 game manager object (fake_game = ds2)
static volatile uint8_t g_travelOpened = 0;
// [selftest] fake_scene = 1 (dscboot reads it with ds2_field = ctx): the DS2 start menu scene, [scene + 0x18] -> a
// context whose +0x1C is 0 and +0x20..+0x2C hold the screen size while the menu is open. As the real game read in the
// DS2 slot of 2026-11-04: open about 0.5 s after START, closed about 3.5 s after B (or START) while open.
extern "C" __declspec(dllexport) uintptr_t dsc_fake_ds2_scene = 0;
static uint8_t* g_ds2Ctx = nullptr;

static void SetFakeMenuCtx(bool open) {
    *(uint32_t*)(g_ds2Ctx + 0x1C) = open ? 0 : 0x20000;
    const uint32_t size[4] = {0x44A04000, 0x44340000, 0x44A04000, 0x44340000};  // 1282.0, 720.0
    for (int i = 0; i < 4; i++) *(uint32_t*)(g_ds2Ctx + 0x20 + 4 * i) = open ? size[i] : 0;
    printf("FAKEDS3 ds2 start menu %s\n", open ? "open" : "closed");
}

static uint8_t* Exe(uintptr_t rva) { return reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr)) + rva; }

static void SetRel(int at, int relAt, int instrLen, const void* target) {
    int32_t rel = (int32_t)((intptr_t)target - (intptr_t)(g_code + at + instrLen));
    memcpy(g_code + at + relAt, &rel, 4);
}

static void* Alloc(size_t n) { return VirtualAlloc(nullptr, n, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE); }

// The fake engine objects.
static uint8_t* g_playerIns;
static uint8_t* g_worldChrManObj;
static int32_t* g_anim;
static uint8_t* g_menuManObj;

static float* g_pos = nullptr;

static bool PlantStatics() {
    uintptr_t lo = (uintptr_t)g_image, hi = lo + sizeof(g_image);
    uintptr_t base = (uintptr_t)GetModuleHandleW(nullptr);
    for (uintptr_t rva : {kWorldChrMan, kMenuMan, kTravelMenu + 16}) {
        if (base + rva < lo || base + rva >= hi) {
            printf("FAKEDS3 rva 0x%llx not inside the image block\n", (unsigned long long)rva);
            return false;
        }
    }
    g_worldChrManObj = (uint8_t*)Alloc(0x1000);
    g_playerIns = (uint8_t*)Alloc(0x4000);
    uint8_t* animModule = (uint8_t*)Alloc(0x1000);
    uint8_t* animState = (uint8_t*)Alloc(0x1000);
    g_menuManObj = (uint8_t*)Alloc(0x1000);
    // [[[[WorldChrMan] + 0x80] + 0x1F90] + 0x80] + 0xC8 = animation id
    *(uint8_t**)(g_playerIns + 0x1f90) = animModule;
    *(uint8_t**)(animModule + 0x80) = animState;
    g_anim = (int32_t*)(animState + 0xC8);
    // Minimap: position at [[PlayerIns + 0x1F90] + 0x68] + 0x80 (the overlay's default chain)
    // and a map id at PlayerIns + 0x1E00 (the smoke test's ini points map_chain there).
    uint8_t* physics = (uint8_t*)Alloc(0x1000);
    *(uint8_t**)(animModule + 0x68) = physics;
    g_pos = (float*)(physics + 0x80);
    *(int32_t*)(g_playerIns + 0x1E00) = 40000000;
    *(uint8_t**)Exe(kWorldChrMan) = g_worldChrManObj;
    *(uint8_t**)Exe(kMenuMan) = g_menuManObj;

    SetRel(0, 3, 7, Exe(kWorldChrMan));
    SetRel(40, 2, 7, (uint8_t*)g_loadingFlag + 1);
    // DS2 (fake_game = ds2 in dscboot.ini): GameManagerImp -> object with the player at +0xD0; LoadState -> +0x11C = 0.
    uint8_t* ds2Game = (uint8_t*)Alloc(0x3000);
    g_ds2Obj = ds2Game;
    *(uint8_t**)(ds2Game + 0xD0) = g_playerIns;
    *(int32_t*)(ds2Game + 0x24AC) = 0x1E;  // game state: in the world (0x0A: main menu); + 0x24B1 = 6 quits
    // FAKE_DS2_STATE_SEQ=1: a loading state first (0x13, as read at pipe connect in a real run), the world 6 s in.
    if (getenv("FAKE_DS2_STATE_SEQ")) *(int32_t*)(ds2Game + 0x24AC) = 0x13;
    g_ds2GameMan = (uintptr_t)ds2Game;
    g_ds2LoadState = (uintptr_t)Alloc(0x1000);
    SetRel(64, 3, 7, &g_ds2GameMan);
    SetRel(80, 3, 7, &g_ds2LoadState);

    // Travel menu opener: mov byte [rip + rel32], 1 ; ret
    uint8_t* fn = Exe(kTravelMenu);
    DWORD old;
    VirtualProtect(fn, 16, PAGE_EXECUTE_READWRITE, &old);
    int32_t rel = (int32_t)((intptr_t)&g_travelOpened - (intptr_t)(fn + 7));
    uint8_t stub[8] = {0xC6, 0x05, 0, 0, 0, 0, 0x01, 0xC3};
    memcpy(stub + 2, &rel, 4);
    memcpy(fn, stub, sizeof(stub));
    FlushInstructionCache(GetCurrentProcess(), fn, 16);
    return true;
}

static void SetPlayer(bool loaded) { *(uint8_t**)(g_worldChrManObj + 0x80) = loaded ? g_playerIns : nullptr; }

// ---- fake launcher -------------------------------------------------------------------------

static volatile bool g_hello = false, g_rest = false, g_atTitle = false, g_quitSent = false;
static volatile bool g_overlayOpened = false, g_travel = false;
static volatile bool g_panelOpen = false;  // as the overlay reports it
// FAKE_LAUNCHER_OVERLAY=1: the launcher says it can be the overlay, and F1 must bring its
// window over the game instead of the built-in panel.
static bool g_launcherMode = false;
static volatile int g_launcherShows = 0, g_backToGame = 0;
static HWND g_gameHwnd = nullptr;
static volatile ULONGLONG g_start = 0;

static void Send(HANDLE pipe, const std::string& line) {
    DWORD w = 0;
    std::string l = line + "\n";
    WriteFile(pipe, l.data(), (DWORD)l.size(), &w, nullptr);
}

static DWORD WINAPI Launcher(LPVOID) {
    // FAKE_PIPE: its own pipe name (the real launcher may hold DSCollection.Overlay).
    wchar_t pipeName[128] = L"\\\\.\\pipe\\DSCollection.Overlay";
    if (const char* p = getenv("FAKE_PIPE")) swprintf(pipeName, 128, L"\\\\.\\pipe\\%hs", p);
    HANDLE pipe = CreateNamedPipeW(pipeName, PIPE_ACCESS_DUPLEX,
                                   PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT, 1, 4096, 4096, 0, nullptr);
    if (pipe == INVALID_HANDLE_VALUE) { printf("FAKEDS3 pipe create failed\n"); return 1; }
    if (!ConnectNamedPipe(pipe, nullptr) && GetLastError() != ERROR_PIPE_CONNECTED) { printf("FAKEDS3 connect failed\n"); return 1; }
    printf("FAKEDS3 launcher: overlay connected\n");
    std::string pending;
    HWND launcherWnd = nullptr;
    ULONGLONG shownAt = 0, closedAt = 0;
    WNDCLASSEXW lc{sizeof(lc)};
    lc.lpfnWndProc = DefWindowProcW;
    lc.hInstance = GetModuleHandleW(nullptr);
    lc.hbrBackground = CreateSolidBrush(RGB(24, 20, 16));
    lc.lpszClassName = L"FakeLauncher";
    RegisterClassExW(&lc);
    while (true) {
        DWORD avail = 0;
        if (!PeekNamedPipe(pipe, nullptr, 0, nullptr, &avail, nullptr)) break;
        if (avail) {
            char buf[1024];
            DWORD r = 0;
            if (!ReadFile(pipe, buf, sizeof(buf) < avail ? sizeof(buf) : avail, &r, nullptr)) break;
            pending.append(buf, r);
            size_t nl;
            while ((nl = pending.find('\n')) != std::string::npos) {
                std::string line = pending.substr(0, nl);
                pending.erase(0, nl + 1);
                std::string shown = line;
                for (auto& c : shown) if (c == '\t') c = '|';
                printf("FAKEDS3 launcher <- %s\n", shown.c_str());
                if (line.rfind("hello\t", 0) == 0) {
                    g_hello = true;
                    if (g_launcherMode)
                        Send(pipe, "launcher\t" + std::to_string(GetCurrentProcessId()) + "\ttravel,overlay");
                    Send(pipe, "character\tAshen One\t42\t3\tVigor 27  Endurance 20  Strength 18\tLothric Knight Sword +5");
                    Send(pipe, "dest_begin");
                    Send(pipe, "dest\tds3\t14000000\tFirelink Shrine\tFirelink Shrine\t1");
                    Send(pipe, "dest\tds3\t14000001\tCemetery of Ash\tCemetery of Ash\t1");
                    Send(pipe, "dest\tds3\t13000009\tHigh Wall of Lothric\tHigh Wall of Lothric\t2");
                    Send(pipe, "dest\tds2\t10670000\tThe Far Fire\tMajula\t1");
                    Send(pipe, "dest\tds2\t10100000\tCrestfallen's Retreat\tForest of Fallen Giants\t2");
                    Send(pipe, "dest\tdsr\t1012960\tFirelink Shrine\tFirelink Shrine\t1");
                    Send(pipe, "dest\tdsr\t1012961\tAnor Londo\tAnor Londo\t6");
                    Send(pipe, "dest_end");
                } else if (line.rfind("rest\t1", 0) == 0) {
                    g_rest = true;
                } else if (line == "overlay\topen") {
                    g_overlayOpened = true;
                    g_panelOpen = true;
                } else if (line.rfind("overlay\topen\tlauncher\t", 0) == 0) {
                    // Like the real launcher: borderless, on top, over the game's rect.
                    g_overlayOpened = true;
                    g_panelOpen = true;
                    int x = 0, y = 0, w = 0, h = 0;
                    sscanf(line.c_str() + 22, "%d\t%d\t%d\t%d", &x, &y, &w, &h);
                    launcherWnd = CreateWindowExW(WS_EX_TOPMOST, lc.lpszClassName, L"Collection Launcher", WS_POPUP | WS_VISIBLE,
                                            x + 40, y + 40, w - 80, h - 80, nullptr, nullptr, lc.hInstance, nullptr);
                    SetForegroundWindow(launcherWnd);
                    g_launcherShows++;
                    shownAt = GetTickCount64();
                } else if (line == "overlay\tclosed") {
                    g_panelOpen = false;
                    if (launcherWnd) {
                        DestroyWindow(launcherWnd);
                        launcherWnd = nullptr;
                        closedAt = GetTickCount64();
                    }
                } else if (line == "at_title") {
                    g_atTitle = true;
                } else if (line.rfind("travel\t", 0) == 0 && !g_quitSent) {
                    g_travel = true;
                    Send(pipe, "quitout");  // what the launcher does first for a cross-game trip
                    g_quitSent = true;
                }
            }
        }
        MSG lm;
        while (PeekMessageW(&lm, nullptr, 0, 0, PM_REMOVE)) DispatchMessageW(&lm);
        // First show: "Back to game" after 4 s. Second show: a cross-game trip (quit to title).
        if (launcherWnd && g_launcherShows == 1 && GetTickCount64() - shownAt > 4000) {
            AllowSetForegroundWindow(ASFW_ANY);
            Send(pipe, "overlay_close");
            shownAt = ~0ull / 2;
        }
        if (launcherWnd && g_launcherShows == 2 && !g_quitSent && GetTickCount64() - shownAt > 3000) {
            g_travel = true;
            Send(pipe, "quitout");
            g_quitSent = true;
        }
        if (closedAt && GetTickCount64() - closedAt > 600) {
            if (GetForegroundWindow() == g_gameHwnd) g_backToGame++;
            printf("FAKEDS3 launcher hidden; game has the foreground: %s\n", GetForegroundWindow() == g_gameHwnd ? "yes" : "no");
            closedAt = 0;
        }
        // FAKE_EARLY_QUIT_MS: one quitout that early too (DS2: before the game state reaches the world, so quit_failed).
        static bool earlySent = false;
        if (!earlySent && getenv("FAKE_EARLY_QUIT_MS") && GetTickCount64() - g_start > strtoull(getenv("FAKE_EARLY_QUIT_MS"), nullptr, 10)) {
            Send(pipe, "quitout");
            earlySent = true;
            printf("FAKEDS3 launcher -> quitout (early)\n");
        }
        if (!g_quitSent && GetTickCount64() - g_start > 32000) {
            Send(pipe, "quitout");
            g_quitSent = true;
        }
        Sleep(20);
    }
    return 0;
}

// ---- fake game -----------------------------------------------------------------------------

int main() {
    g_start = GetTickCount64();
    if (!PlantStatics()) return 2;
    g_launcherMode = getenv("FAKE_LAUNCHER_OVERLAY") != nullptr;
    // FAKE_NO_LAUNCHER=1: a real launcher serves the overlay (the launcher entry self-test, with its own pipe).
    if (!getenv("FAKE_NO_LAUNCHER")) {
        HANDLE lt = CreateThread(nullptr, 0, Launcher, nullptr, 0, nullptr);
        if (lt) CloseHandle(lt);
    }
    // FAKE_RUN_SECONDS: how long the fake game runs (45 s by default).
    const ULONGLONG runMs = getenv("FAKE_RUN_SECONDS") ? strtoull(getenv("FAKE_RUN_SECONDS"), nullptr, 10) * 1000 : 45000;

    WNDCLASSEXW wc{sizeof(wc)};
    wc.lpfnWndProc = DefWindowProcW;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"FDPclass";
    RegisterClassExW(&wc);
    HWND hwnd = CreateWindowExW(0, wc.lpszClassName, L"DARK SOULS III", WS_OVERLAPPEDWINDOW | WS_VISIBLE, 0, 0, 1280,
                                720, nullptr, nullptr, wc.hInstance, nullptr);
    g_gameHwnd = hwnd;
    // Started from a minimized console (explorer, cmd) the first show would inherit that: a 0x0 client area, nothing
    // for the overlay to draw on. A game window is restored.
    ShowWindow(hwnd, SW_RESTORE);
    SetForegroundWindow(hwnd);
    RECT rc;
    GetClientRect(hwnd, &rc);
    DXGI_SWAP_CHAIN_DESC sd{};
    sd.BufferCount = 2;
    sd.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    sd.BufferDesc.Width = rc.right;
    sd.BufferDesc.Height = rc.bottom;
    sd.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    sd.OutputWindow = hwnd;
    sd.SampleDesc.Count = 1;
    sd.Windowed = TRUE;
    sd.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;
    IDXGISwapChain* chain = nullptr;
    ID3D11Device* dev = nullptr;
    ID3D11DeviceContext* ctx = nullptr;
    if (FAILED(D3D11CreateDeviceAndSwapChain(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0,
                                             D3D11_SDK_VERSION, &sd, &chain, &dev, nullptr, &ctx))) {
        printf("FAKEDS3 no D3D11\n");
        return 2;
    }
    ID3D11Texture2D* back = nullptr;
    chain->GetBuffer(0, __uuidof(ID3D11Texture2D), (void**)&back);
    ID3D11RenderTargetView* rtv = nullptr;
    dev->CreateRenderTargetView(back, nullptr, &rtv);
    back->Release();

    // The game is already in the world (auto boot is off in this test's ini).
    // Like DS3: keyboard through DirectInput 8, read every frame.
    IDirectInput8W* di = nullptr;
    IDirectInputDevice8W* kb = nullptr;
    if (SUCCEEDED(DirectInput8Create(GetModuleHandleW(nullptr), DIRECTINPUT_VERSION, IID_IDirectInput8W, (void**)&di, nullptr)) &&
        SUCCEEDED(di->CreateDevice(GUID_SysKeyboard, &kb, nullptr))) {
        kb->SetDataFormat(&c_dfDIKeyboard);
        kb->SetCooperativeLevel(hwnd, DISCL_FOREGROUND | DISCL_NONEXCLUSIVE);
        kb->Acquire();
    } else {
        printf("FAKEDS3 no DirectInput keyboard\n");
    }
    int spaceWhileClosed = 0, spaceWhileOpen = 0;
    bool lastSpace = false;
    // Like DS3: the camera turns from raw mouse motion, read in the message loop.
    RAWINPUTDEVICE rid{0x01, 0x02, 0, hwnd};  // generic desktop, mouse
    if (!RegisterRawInputDevices(&rid, 1, sizeof(rid))) printf("FAKEDS3 no raw mouse\n");
    long rawWhileClosed = 0, rawWhileOpen = 0;
    int cursorMovesWhileOpen = 0;
    POINT lastSeen{};
    bool wasOpen = false;
    SetPlayer(true);
    *g_anim = 0;
    // The pad, polled every frame as the games do (dscboot hooks it: the self-test's START / B reach the fake menu).
    struct PadState { DWORD packet; WORD buttons; BYTE lt, rt; SHORT lx, ly, rx, ry; };
    typedef DWORD(WINAPI * GetStateFn)(DWORD, PadState*);
    HMODULE xi = LoadLibraryW(L"xinput1_4.dll");
    if (!xi) xi = LoadLibraryW(L"xinput1_3.dll");
    auto getState = xi ? (GetStateFn)GetProcAddress(xi, "XInputGetState") : nullptr;
    WORD lastPad = 0;
    ULONGLONG menuOpenAt = 0, menuCloseAt = 0, bounceAt = 0;
    bool menuOpen = false;
    {
        uint8_t* scene = (uint8_t*)Alloc(0x100);
        g_ds2Ctx = (uint8_t*)Alloc(0x7400);
        *(uint8_t**)(scene + 0x18) = g_ds2Ctx;
        *(uint32_t*)(g_ds2Ctx + 0x1C) = 0x1000;  // as at boot
        dsc_fake_ds2_scene = (uintptr_t)scene;
    }
    if (!LoadLibraryW(L"dscboot.dll")) { printf("FAKEDS3 LoadLibrary(dscboot) failed %lu\n", GetLastError()); return 2; }
    printf("FAKEDS3 in world\n");

    bool quitSeen = false;
    ULONGLONG quitAt = 0;
    while (GetTickCount64() - g_start < runMs) {
        if (getState) {
            PadState ps{};
            WORD held = getState(0, &ps) == 0 ? ps.buttons : 0;
            WORD pressed = held & ~lastPad;
            lastPad = held;
            ULONGLONG now = GetTickCount64();
            if (!menuOpen && !menuOpenAt && (pressed & 0x0010)) menuOpenAt = now + 500;
            if (menuOpen && !menuCloseAt && (pressed & 0x2010)) {
                menuCloseAt = now + 3500;
                // The real menu's close (DS2 slot 2026-11-04 00:32): +0x1C 0x200 for ~60 ms with the size still set,
                // then back to 0 until the close lands.
                *(uint32_t*)(g_ds2Ctx + 0x1C) = 0x200;
                bounceAt = now + 60;
            }
            if (bounceAt && now >= bounceAt) { bounceAt = 0; *(uint32_t*)(g_ds2Ctx + 0x1C) = 0; }
            if (menuOpenAt && now >= menuOpenAt) { menuOpenAt = 0; menuOpen = true; SetFakeMenuCtx(true); }
            if (menuCloseAt && now >= menuCloseAt) { menuCloseAt = 0; menuOpen = false; SetFakeMenuCtx(false); }
        }
        if (g_ds2Obj) {
            static bool inWorld = false;
            if (!inWorld && *(int32_t*)(g_ds2Obj + 0x24AC) == 0x13 && GetTickCount64() - g_start > 6000) {
                *(int32_t*)(g_ds2Obj + 0x24AC) = 0x1E;
                inWorld = true;
                printf("FAKEDS3 ds2 game state 0x1e (in the world)\n");
            }
            if (g_ds2Obj[0x24B1] == 6) {  // the quit: to the title, as the game does
                g_ds2Obj[0x24B1] = 0;
                *(uint8_t**)(g_ds2Obj + 0xD0) = nullptr;
                *(int32_t*)(g_ds2Obj + 0x24AC) = 0x0A;
                printf("FAKEDS3 ds2 quit to title\n");
            }
        }
        MSG msg;
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
            if (msg.message == WM_INPUT) {
                RAWINPUT ri{};
                UINT size = sizeof(ri);
                if (GetRawInputData((HRAWINPUT)msg.lParam, RID_INPUT, &ri, &size, sizeof(RAWINPUTHEADER)) != UINT(-1) &&
                    ri.header.dwType == RIM_TYPEMOUSE) {
                    long d = labs(ri.data.mouse.lLastX) + labs(ri.data.mouse.lLastY);
                    (g_panelOpen ? rawWhileOpen : rawWhileClosed) += d;
                }
            }
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
        ULONGLONG t = GetTickCount64() - g_start;
        // Sit down at 3 s: sit animation, then the seated loop.
        if (t > 3000 && *g_anim == 0) *g_anim = 68000;
        if (t > 3500 && *g_anim == 68000) *g_anim = 68010;
        if (!quitSeen && g_menuManObj[0x250] == 1) {
            quitSeen = true;
            quitAt = GetTickCount64();
            printf("FAKEDS3 quit to title requested at t=%llu\n", t);
        }
        if (quitSeen && quitAt && GetTickCount64() - quitAt > 1500) {
            SetPlayer(false);  // the title screen
            quitAt = 0;
        }
        // Walk a slow circle around (0, 0, 0) of m40_00_00_00, so the minimap scrolls.
        float angle = (float)t / 4000.0f;
        g_pos[0] = 30.0f * cosf(angle);
        g_pos[1] = 1.0f;
        g_pos[2] = 30.0f * sinf(angle);
        // Background shifts colour slowly, like a scene.
        float shade = 0.08f + 0.04f * (float)((t / 40) % 100) / 100.0f;
        float color[4] = {shade * 1.6f, shade * 1.1f, shade * 0.8f, 1.0f};
        ctx->OMSetRenderTargets(1, &rtv, nullptr);
        ctx->ClearRenderTargetView(rtv, color);
        chain->Present(1, 0);
        // Like DS3 in the world: re-centre the cursor every frame (the overlay must stop this).
        if (GetForegroundWindow() == hwnd) {
            POINT mid{rc.right / 2, rc.bottom / 2};
            ClientToScreen(hwnd, &mid);
            SetCursorPos(mid.x, mid.y);
        }
        // Cursor-delta camera: while the panel is open the game must see the cursor stand still.
        POINT seen{};
        GetCursorPos(&seen);
        bool open = g_panelOpen;
        if (open && wasOpen && (seen.x != lastSeen.x || seen.y != lastSeen.y)) cursorMovesWhileOpen++;
        lastSeen = seen;
        wasOpen = open;
        if (kb) {
            BYTE keys[256] = {};
            if (FAILED(kb->GetDeviceState(sizeof(keys), keys))) kb->Acquire();
            bool space = keys[DIK_SPACE] & 0x80;
            if (space && !lastSpace) (g_panelOpen ? spaceWhileOpen : spaceWhileClosed)++;
            lastSpace = space;
        }
        if (g_atTitle && quitSeen && !quitAt) break;
        Sleep(10);
    }
    printf("FAKEDS3 dinput space presses: %d with the panel closed, %d leaked while open\n", spaceWhileClosed, spaceWhileOpen);
    printf("FAKEDS3 raw mouse motion: %ld with the panel closed, %ld leaked while open; cursor moves seen while open: %d\n",
           rawWhileClosed, rawWhileOpen, cursorMovesWhileOpen);
    printf("FAKEDS3 end hello=%d rest=%d overlay_opened=%d travel_menu=%d travel_request=%d quit=%d at_title=%d\n",
           g_hello, g_rest, g_overlayOpened, g_travelOpened, g_travel, quitSeen, g_atTitle);
    bool launcherOk = !g_launcherMode || (g_launcherShows == 2 && g_backToGame == 1);
    if (g_launcherMode) printf("FAKEDS3 launcher overlay: shown %d times, back to game %d\n", g_launcherShows, g_backToGame);
    return g_hello && g_rest && quitSeen && g_atTitle && g_travel && spaceWhileOpen == 0 && rawWhileOpen == 0 &&
                   cursorMovesWhileOpen <= 1 && launcherOk ? 0 : 1;
}
