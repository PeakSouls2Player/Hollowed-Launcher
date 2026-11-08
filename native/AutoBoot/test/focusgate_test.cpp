// No self-test press reaches another program (src/focusgate.h, src/selftest.cpp). b2o (2026-11-08): the game never took
// the real foreground, the hooked GetForegroundWindow said it had, and the casts self-test's first press went elsewhere.
//  1. focusgate::PressInFront with fake getters: a press only when the game window is the real foreground (after one
//     raise at most); never for a null window.
//  2. selftest.cpp's input primitives (Mouse, Key, Tap, TapScan) against stubbed embed: with another process's window as
//     the real foreground nothing is sent; releases still are; with our own window in front the press is sent. A
//     low-level keyboard / mouse hook counts this process's injected events and SWALLOWS them all, so nothing this test
//     sends reaches any program even if the gate were broken (F24 and a 1-pixel move are used anyway).
// Build (from native/AutoBoot), then run; exit code 0 = pass:
//   x86_64-w64-mingw32-g++ -std=c++17 -O1 -static -Isrc -o focusgate_test.exe test/focusgate_test.cpp src/selftest.cpp
//     -lole32 -lwindowscodecs -luuid
#include <windows.h>

#include <atomic>
#include <cstdarg>
#include <cstdio>
#include <string>

#include "embed.h"
#include "focusgate.h"
#include "log.h"
#include "selftest.h"
#include "shutdown.h"

// ---- stubs for what selftest.cpp links against ----------------------------------------------------------------------
static HWND g_fakeForeground = nullptr;
static bool g_fakeFocusInGame = false;
namespace autoboot {
void Log(const char* fmt, ...) {
    va_list a;
    va_start(a, fmt);
    std::printf("  log: ");
    std::vprintf(fmt, a);
    std::printf("\n");
    va_end(a);
}
bool ShuttingDown() { return false; }
std::wstring SiblingPath(const wchar_t* name) { return std::wstring(L".\\") + name; }
namespace embed {
HWND RealForegroundWindow() { return g_fakeForeground; }
bool FocusInGame() { return g_fakeFocusInGame; }
bool IsEmbedded(HWND) { return false; }
}  // namespace embed
}  // namespace autoboot

using namespace autoboot;

static int g_failed = 0, g_passed = 0;
static void Check(bool ok, const char* what) {
    if (ok) ++g_passed;
    else ++g_failed;
    std::printf("%s %s\n", ok ? "PASS" : "FAIL", what);
}

// ---- the hook: counts and swallows injected keyboard / mouse events ---------------------------------------------------
static std::atomic<int> g_keys{0}, g_keyUps{0}, g_mouse{0};
static LRESULT CALLBACK KeyHook(int code, WPARAM w, LPARAM l) {
    if (code == HC_ACTION) {
        auto* k = reinterpret_cast<KBDLLHOOKSTRUCT*>(l);
        if (k->flags & LLKHF_INJECTED) {
            if (k->flags & LLKHF_UP) g_keyUps++;
            else g_keys++;
            return 1;  // swallowed
        }
    }
    return CallNextHookEx(nullptr, code, w, l);
}
static LRESULT CALLBACK MouseHook(int code, WPARAM w, LPARAM l) {
    if (code == HC_ACTION && (reinterpret_cast<MSLLHOOKSTRUCT*>(l)->flags & LLMHF_INJECTED)) {
        g_mouse++;
        return 1;  // swallowed
    }
    return CallNextHookEx(nullptr, code, w, l);
}
static std::atomic<bool> g_hooked{false};
static DWORD WINAPI HookThread(LPVOID) {
    HHOOK k = SetWindowsHookExW(WH_KEYBOARD_LL, KeyHook, GetModuleHandleW(nullptr), 0);
    HHOOK m = SetWindowsHookExW(WH_MOUSE_LL, MouseHook, GetModuleHandleW(nullptr), 0);
    g_hooked = k && m;
    MSG msg;
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) {}
    if (k) UnhookWindowsHookEx(k);
    if (m) UnhookWindowsHookEx(m);
    return 0;
}
// Lets the hook thread see what was sent (its callbacks run on its own message loop).
static void Settle() { Sleep(150); }
static void Reset() { g_keys = 0; g_keyUps = 0; g_mouse = 0; }

int main() {
    // 1. the gate itself
    {
        HWND game = reinterpret_cast<HWND>(0x1000), other = reinterpret_cast<HWND>(0x2000);
        int presses = 0, raises = 0;
        HWND fg = other;
        auto realFg = [&] { return fg; };
        auto press = [&] { presses++; };
        bool r = focusgate::PressInFront(game, realFg, [&](HWND) { raises++; }, press);
        Check(!r && presses == 0 && raises == 1, "gate: another window in front and the raise fails -> no press, one raise");
        presses = raises = 0;
        r = focusgate::PressInFront(game, realFg, [&](HWND h) { raises++; fg = h; }, press);
        Check(r && presses == 1 && raises == 1, "gate: the raise works -> one press");
        presses = raises = 0;
        r = focusgate::PressInFront(game, realFg, [&](HWND) { raises++; }, press);
        Check(r && presses == 1 && raises == 0, "gate: already in front -> one press, no raise");
        presses = raises = 0;
        fg = nullptr;
        r = focusgate::PressInFront(nullptr, realFg, [&](HWND) { raises++; }, press);
        Check(!r && presses == 0, "gate: no game window -> no press");
    }

    // 2. selftest.cpp's primitives with real SendInput, behind the swallowing hook
    CloseHandle(CreateThread(nullptr, 0, HookThread, nullptr, 0, nullptr));
    for (int i = 0; i < 40 && !g_hooked; i++) Sleep(50);
    Check(g_hooked.load(), "hooks: low-level keyboard and mouse hooks installed (they swallow every injected event)");
    if (!g_hooked) { std::printf("focusgate_test: %d passed, %d failed\n", g_passed, g_failed); return 1; }
    Sleep(200);

    // A window of ours, never shown: "our window in front" is what the stubbed embed reports.
    WNDCLASSW wc{};
    wc.lpfnWndProc = DefWindowProcW;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"focusgate-test";
    RegisterClassW(&wc);
    HWND ours = CreateWindowW(L"focusgate-test", L"focusgate-test", WS_OVERLAPPED, 0, 0, 10, 10, nullptr, nullptr, wc.hInstance, nullptr);
    HWND shell = GetShellWindow();  // explorer's desktop window: another process
    DWORD shellPid = 0;
    if (shell) GetWindowThreadProcessId(shell, &shellPid);
    Check(ours && shell && shellPid != GetCurrentProcessId(), "setup: our own window and another process's window");

    // another process in front: nothing goes out
    g_fakeForeground = shell;
    Reset();
    selftest::Key(VK_F24, true);
    selftest::Tap(VK_F24);
    selftest::TapScan(0x76, false);  // F24's scan code
    selftest::Mouse(1, 0);
    selftest::Mouse(0, 0, MOUSEEVENTF_RIGHTDOWN);
    Settle();
    Check(g_keys == 0, "another process in front: no key down sent (Key, Tap, TapScan)");
    Check(g_mouse == 0, "another process in front: no mouse move or button down sent");
    // releases still go out (a press cut short must not stay held): Tap's key up, the explicit up
    Check(g_keyUps >= 1, "another process in front: key releases are still sent");
    selftest::Mouse(0, 0, MOUSEEVENTF_RIGHTUP);
    Settle();
    Check(g_mouse == 1, "another process in front: a button release is still sent");

    // the casts self-test's way: PressIfInFront refuses, and its one raise can't make the stub's foreground ours
    Reset();
    int casts = 0;
    bool pressed = selftest::PressIfInFront(ours, [&] { casts++; selftest::Mouse(0, 0, MOUSEEVENTF_RIGHTDOWN); });
    Settle();
    Check(!pressed && casts == 0 && g_mouse == 0, "PressIfInFront: game not really in front -> the press is not even tried");
    Check(!selftest::RealInFront(ours), "RealInFront: false while another window is the real foreground");

    // positive control: our window in front -> the press goes out (and the hook sees it, so the zeros above mean something)
    g_fakeForeground = ours;
    Reset();
    pressed = selftest::PressIfInFront(ours, [&] { casts++; selftest::Tap(VK_F24); });
    selftest::Mouse(1, 0);
    Settle();
    Check(pressed && casts == 1 && g_keys == 1 && g_keyUps == 1, "our window in front: the press is sent (key down and up)");
    Check(g_mouse == 1, "our window in front: the mouse move is sent");
    // a click goes to the window under the cursor (b2p 2026-11-08: the cast's right click hit the Claude app beside the
    // game): with our window in front but the cursor not over it (our test window is never shown, so the cursor can't be
    // put on it either), no button down goes out, and the cursor is not moved
    POINT before{}, after{};
    GetCursorPos(&before);
    Reset();
    selftest::Mouse(0, 0, MOUSEEVENTF_RIGHTDOWN);
    selftest::Mouse(0, 0, MOUSEEVENTF_LEFTDOWN);
    Settle();
    GetCursorPos(&after);
    Check(g_mouse == 0, "game in front, cursor not over it: no button down sent");
    Check(before.x == after.x && before.y == after.y, "game window hidden: the cursor is not moved");
    selftest::Mouse(0, 0, MOUSEEVENTF_RIGHTUP);
    Settle();
    Check(g_mouse == 1, "the matching button release still goes out");

    // played inside the launcher: the launcher is the real foreground, the adopted game has the keyboard
    g_fakeForeground = shell;
    g_fakeFocusInGame = true;
    Reset();
    selftest::Tap(VK_F24);
    Settle();
    Check(g_keys == 1, "embedded with the keyboard in the game: the press is sent");
    g_fakeFocusInGame = false;

    DestroyWindow(ours);
    std::printf("focusgate_test: %d passed, %d failed\n", g_passed, g_failed);
    return g_failed ? 1 : 0;
}
