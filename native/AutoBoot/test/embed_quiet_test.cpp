// Checks embed.cpp's quiet activation (ActivateQuietly, for DSR): the window procedure gets WM_ACTIVATE (WA_ACTIVE) and
// WM_SETFOCUS, the DefWindowProc it passes them to returns 0 without running (so its focus-setting never runs), other
// messages and later activations reach DefWindowProc as before, and a window that is not visible gets nothing.
// The window is message-only and never shown: it can take neither the keyboard focus nor the foreground.
// Build (minhook from the dscboot build):
//   x86_64-w64-mingw32-g++ -std=c++17 -O1 -static -I../vendor/minhook/include -o embed_quiet_test.exe embed_quiet_test.cpp <build>/libminhook.a -ldwmapi
#include <cstdio>
#include <string>

#include "../src/embed.cpp"

namespace autoboot {
void Log(const char* fmt, ...) {
    va_list a;
    va_start(a, fmt);
    printf("  log: ");
    vprintf(fmt, a);
    printf("\n");
    va_end(a);
}
std::wstring SiblingPath(const wchar_t* name) { return name; }
}  // namespace autoboot

using namespace autoboot::embed;

static int g_fail = 0;
static void Check(bool ok, const char* what) {
    printf("%s: %s\n", ok ? "PASS" : "FAIL", what);
    if (!ok) g_fail++;
}

static int g_activate = 0, g_setFocus = 0, g_other = 0;
static WPARAM g_activateArg = 99;
static LRESULT CALLBACK Proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (m == WM_ACTIVATE) g_activate++, g_activateArg = w;
    else if (m == WM_SETFOCUS) g_setFocus++;
    else if (m == WM_USER + 1) g_other++;
    return DefWindowProcW(h, m, w, l);  // as a game's window procedure does
}

int main() {
    WNDCLASSW wc{};
    wc.lpfnWndProc = Proc;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"dsc_quiet_test";
    RegisterClassW(&wc);
    HWND w = CreateWindowExW(0, wc.lpszClassName, L"", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, wc.hInstance, nullptr);
    Check(w != nullptr, "a message-only window");
    HWND fg0 = GetForegroundWindow();

    Check(!ActivateQuietly(w, "test, not visible") && g_activate == 0 && g_setFocus == 0,
          "ActivateQuietly: a window that is not visible gets nothing");

    unsigned long skips0 = QuietDefWindowProcSkips();
    Check(SendQuietActivation(w, "test"), "the quiet activation is handled");
    Check(g_activate == 1 && g_activateArg == WA_ACTIVE && g_setFocus == 1, "the window procedure got WM_ACTIVATE (WA_ACTIVE) and WM_SETFOCUS");
    Check(QuietDefWindowProcSkips() - skips0 == 2, "DefWindowProc returned 0 for both without running");
    Check(GetForegroundWindow() == fg0, "the foreground did not change");

    // After it, the window is not quiet any more. Checked with Quiet() itself: a real WM_ACTIVATE sent here would go
    // through DefWindowProc and take the real foreground (it did, in the first version of this test, 2026-11-05).
    Check(!Quiet(w, WM_ACTIVATE) && !Quiet(w, WM_SETFOCUS), "afterwards the window's WM_ACTIVATE / WM_SETFOCUS reach DefWindowProc again");
    SendMessageW(w, WM_USER + 1, 0, 0);
    Check(g_other == 1 && QuietDefWindowProcSkips() - skips0 == 2, "other messages go to DefWindowProc as before");

    // From another thread, as the overlay sends it: the game's thread (this one) handles it while pumping.
    HANDLE t = CreateThread(nullptr, 0, [](LPVOID p) -> DWORD { return SendQuietActivation(static_cast<HWND>(p), "test, other thread") ? 1 : 0; },
                            w, 0, nullptr);
    for (int i = 0; i < 100 && WaitForSingleObject(t, 10) == WAIT_TIMEOUT;) {
        MSG msg;
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) DispatchMessageW(&msg);
        i++;
    }
    DWORD code = 0;
    GetExitCodeThread(t, &code);
    Check(code == 1 && g_activate == 2 && g_setFocus == 2 && QuietDefWindowProcSkips() - skips0 == 4,
          "sent from another thread: handled on the window's thread, DefWindowProc skipped again");
    Check(GetForegroundWindow() == fg0, "the foreground still did not change");

    DestroyWindow(w);
    printf("%s\n", g_fail ? "RESULT FAIL" : "RESULT PASS");
    return g_fail ? 1 : 0;
}
