#include "shutdown.h"
#include "embed.h"
#include "log.h"

#include <windows.h>
#include <MinHook.h>

#include <atomic>
#include <cwchar>
#include <utility>

namespace autoboot {

namespace {

std::atomic<bool> g_down{false};
std::atomic<bool> g_logged{false};

HWND g_window = nullptr;
WNDPROC g_next = nullptr;

using ExitFn = void(NTAPI*)(LONG);
ExitFn g_exit = nullptr;
void* g_exitTarget = nullptr;

LRESULT CALLBACK WindowProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    if (msg == WM_CLOSE) BeginShutdown("WM_CLOSE on the game window");
    else if (msg == WM_DESTROY) BeginShutdown("WM_DESTROY on the game window");
    else if (msg == WM_ENDSESSION && wp) BeginShutdown("WM_ENDSESSION");
    return CallWindowProcW(g_next, hwnd, msg, wp, lp);
}

// ExitProcess ends in ntdll!RtlExitUserProcess, and so does a CRT exit(); TerminateProcess does not
// come here (nothing runs then anyway).
void NTAPI ExitDetour(LONG code) {
    BeginShutdown("the game is exiting (RtlExitUserProcess)");
    Sleep(150);  // every loop checks the flag first; one in the middle of a read or write finishes it
    g_exit(code);
}

void HookExit() {
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
        Log("shutdown: MH_Initialize failed (%d); exit hook off", st);
        return;
    }
    g_exitTarget = reinterpret_cast<void*>(GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "RtlExitUserProcess"));
    if (!g_exitTarget || MH_CreateHook(g_exitTarget, reinterpret_cast<void*>(&ExitDetour), reinterpret_cast<void**>(&g_exit)) != MH_OK ||
        MH_EnableHook(g_exitTarget) != MH_OK) {
        Log("shutdown: RtlExitUserProcess hook failed; the window messages still stop the threads");
        g_exitTarget = nullptr;
    }
}

// The game's main window: the largest visible top-level window of this process that is not a dialog
// box or a window of the launcher's (embed.h).
BOOL CALLBACK LargestGameWindow(HWND hwnd, LPARAM param) {
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid != GetCurrentProcessId() || !IsWindowVisible(hwnd) || embed::OwnedHere(hwnd)) return TRUE;
    wchar_t cls[16] = {};
    GetClassNameW(hwnd, cls, 16);
    if (wcscmp(cls, L"#32770") == 0) return TRUE;
    RECT r{};
    GetWindowRect(hwnd, &r);
    auto& best = *reinterpret_cast<std::pair<HWND, LONG>*>(param);
    LONG area = (r.right - r.left) * (r.bottom - r.top);
    if (area > best.second) best = {hwnd, area};
    return TRUE;
}

// The game makes its window a moment after start: look every 250 ms for up to 5 minutes, subclass it,
// and end. The overlay's own subclass (overlay.cpp), installed before or after this one, chains with it.
DWORD WINAPI WatchWindow(LPVOID) {
    for (int i = 0; i < 1200 && !ShuttingDown(); i++) {
        std::pair<HWND, LONG> best{nullptr, 0};
        EnumWindows(LargestGameWindow, reinterpret_cast<LPARAM>(&best));
        if (best.first) {
            g_window = best.first;
            g_next = reinterpret_cast<WNDPROC>(SetWindowLongPtrW(g_window, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(WindowProc)));
            if (g_next) Log("shutdown: watching hwnd=%p for WM_CLOSE/WM_DESTROY", g_window);
            else Log("shutdown: could not subclass hwnd=%p (error %lu)", g_window, GetLastError());
            return 0;
        }
        Sleep(250);
    }
    return 0;
}

}  // namespace

bool ShuttingDown() { return g_down.load(std::memory_order_acquire); }

void BeginShutdown(const char* why) {
    g_down.store(true, std::memory_order_release);
    if (!g_logged.exchange(true)) Log("shutdown: %s; threads stop touching the game", why);
}

namespace shutdown {

void Start() {
    HookExit();
    HANDLE t = CreateThread(nullptr, 0, WatchWindow, nullptr, 0, nullptr);
    if (t) CloseHandle(t);
}

void OnDetach(bool processExit) {
    g_down.store(true, std::memory_order_release);
    if (processExit) return;  // the loader lock is held and every other thread is gone: nothing else
    MH_DisableHook(MH_ALL_HOOKS);
    if (g_window && g_next && GetWindowLongPtrW(g_window, GWLP_WNDPROC) == reinterpret_cast<LONG_PTR>(WindowProc))
        SetWindowLongPtrW(g_window, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(g_next));
}

}  // namespace shutdown
}  // namespace autoboot
