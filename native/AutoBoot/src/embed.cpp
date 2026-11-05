#include "embed.h"
#include "log.h"

#include <MinHook.h>
#include <dwmapi.h>

#include <algorithm>
#include <atomic>
#include <cstring>

namespace autoboot::embed {

namespace {

using GetWindowFn = HWND(WINAPI*)();
GetWindowFn g_getForeground = nullptr;
GetWindowFn g_getActive = nullptr;

std::atomic<HWND> g_embedded{nullptr};
std::atomic<bool> g_live{false};
ULONGLONG g_lastLive = 0;
HANDLE g_mapping = nullptr;
uint8_t* g_view = nullptr;
size_t g_viewSize = 0;
uint32_t g_seq = 0;

bool Ours(HWND hwnd) {
    DWORD pid = 0;
    if (hwnd) GetWindowThreadProcessId(hwnd, &pid);
    return pid == GetCurrentProcessId();
}

HWND RealForeground() { return g_getForeground ? g_getForeground() : GetForegroundWindow(); }

BOOL CALLBACK FindOurChild(HWND hwnd, LPARAM param) {
    if (!Ours(hwnd) || !IsWindowVisible(hwnd)) return TRUE;
    *reinterpret_cast<HWND*>(param) = hwnd;
    return FALSE;
}

// Our window inside a top-level window of another process (the launcher), if any.
HWND FindEmbedded(HWND root) {
    HWND cached = g_embedded.load();
    if (cached && IsWindow(cached) && GetAncestor(cached, GA_ROOT) == root && !Ours(GetParent(cached))) return cached;
    HWND found = nullptr;
    if (root && !Ours(root)) EnumChildWindows(root, FindOurChild, reinterpret_cast<LPARAM>(&found));
    // The topmost window of ours under the launcher (the game's own children have our parent).
    while (found && GetParent(found) && Ours(GetParent(found))) found = GetParent(found);
    if (found != cached) {
        g_embedded = found;
        if (found) Log("embed: game window %p is inside the launcher window %p", found, root);
    }
    return found;
}

bool FocusInside(HWND root, HWND game) {
    GUITHREADINFO info{sizeof(info)};
    if (!GetGUIThreadInfo(GetWindowThreadProcessId(root, nullptr), &info) || !info.hwndFocus) return false;
    return info.hwndFocus == game || IsChild(game, info.hwndFocus);
}

// While the keyboard is in the adopted game window, its root (the launcher) is the real
// foreground window; the game should see itself instead.
HWND AsGame(HWND real) {
    if (!real || Ours(real)) return real;
    HWND game = FindEmbedded(real);
    return game && FocusInside(real, game) ? game : real;
}

// The boot's hold (HoldFocusForBoot): the game's main window, the largest top-level window of ours.
std::atomic<bool> g_bootHold{false};
std::atomic<HWND> g_bootWindow{nullptr};

BOOL CALLBACK LargestOurs(HWND hwnd, LPARAM param) {
    if (!Ours(hwnd) || GetWindow(hwnd, GW_OWNER)) return TRUE;
    RECT r{};
    GetWindowRect(hwnd, &r);
    auto* best = reinterpret_cast<std::pair<HWND, long long>*>(param);
    long long area = static_cast<long long>(r.right - r.left) * (r.bottom - r.top);
    if (area > best->second) *best = {hwnd, area};
    return TRUE;
}

HWND BootWindow() {
    HWND cached = g_bootWindow.load();
    if (cached && IsWindow(cached)) return cached;
    std::pair<HWND, long long> best{nullptr, 0};
    EnumWindows(LargestOurs, reinterpret_cast<LPARAM>(&best));
    g_bootWindow = best.first;
    return best.first;
}

HWND WINAPI ForegroundHook() {
    HWND real = g_getForeground();
    if (g_bootHold && !Ours(real))
        if (HWND game = BootWindow()) return game;
    return Enabled() ? AsGame(real) : real;
}

HWND WINAPI ActiveHook() {
    HWND active = g_getActive();
    if (g_bootHold && (!active || !Ours(active)))
        if (HWND game = BootWindow()) return game;
    if (!Enabled() || !active || Ours(active)) return active;
    return GetAncestor(active, GA_ROOT) == RealForeground() ? AsGame(active) : active;
}

bool g_hooked = false;

bool Hook(LPCSTR name, LPVOID detour, LPVOID* original) {
    HMODULE user32 = GetModuleHandleW(L"user32.dll");
    void* target = user32 ? reinterpret_cast<void*>(GetProcAddress(user32, name)) : nullptr;
    return target && MH_CreateHook(target, detour, original) == MH_OK && MH_EnableHook(target) == MH_OK;
}

}  // namespace

HWND GameWindow() { return BootWindow(); }

bool Enabled() {
    static int enabled = -1;
    if (enabled < 0) enabled = GetPrivateProfileIntW(L"embed", L"enabled", 0, SiblingPath(L"dscboot.ini").c_str()) != 0;
    return enabled == 1;
}

// The GetForegroundWindow / GetActiveWindow hooks, once: for Play inside the launcher and for the boot's hold.
static void InstallFocusHooks(const char* why) {
    if (g_hooked) return;
    g_hooked = true;
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
        Log("embed: MH_Initialize failed (%d); focus hooks off", st);
        return;
    }
    bool fg = Hook("GetForegroundWindow", reinterpret_cast<LPVOID>(ForegroundHook), reinterpret_cast<LPVOID*>(&g_getForeground));
    bool active = Hook("GetActiveWindow", reinterpret_cast<LPVOID>(ActiveHook), reinterpret_cast<LPVOID*>(&g_getActive));
    Log("embed: %s (GetForegroundWindow hook %s, GetActiveWindow hook %s)", why, fg ? "ok" : "failed", active ? "ok" : "failed");
}

void Start() {
    if (Enabled()) InstallFocusHooks("on");
}

void HoldFocusForBoot(bool on) {
    if (on) InstallFocusHooks("focus hooks for the boot");
    if (g_bootHold.exchange(on) != on) Log("embed: boot focus hold %s", on ? "on (the game sees itself in front)" : "off");
}

HWND RealForegroundWindow() { return RealForeground(); }

void NudgeActiveForBoot() {
    HWND game = BootWindow();
    if (!game) return;
    DWORD_PTR ignored = 0;
    // Only our own window, with a timeout: a game busy loading is not waited on.
    SendMessageTimeoutW(game, WM_ACTIVATEAPP, TRUE, 0, SMTO_ABORTIFHUNG, 200, &ignored);
    static bool said = false;
    if (!said) {
        said = true;
        Log("embed: boot: told the game window %p it is the active app (WM_ACTIVATEAPP; the real foreground is elsewhere)", game);
    }
}

// ActivateQuietly: DefWindowProcW/A pass through except for the one window, and only WM_ACTIVATE / WM_SETFOCUS, while a
// quiet activation is being handled. SendMessageTimeout runs the game's window procedure on the game's thread, so the
// window and not the thread marks it.
namespace {
using DefWindowProcFn = LRESULT(WINAPI*)(HWND, UINT, WPARAM, LPARAM);
DefWindowProcFn g_defW = nullptr, g_defA = nullptr;
std::atomic<HWND> g_quietWindow{nullptr};
std::atomic<unsigned long> g_quietSkips{0};
// Until when the window stays quiet: a message that timed out is still handled later, and must not reach DefWindowProc
// then either.
std::atomic<ULONGLONG> g_quietUntil{0};
bool Quiet(HWND hwnd, UINT msg) {
    return hwnd && hwnd == g_quietWindow.load() && (msg == WM_ACTIVATE || msg == WM_SETFOCUS) && GetTickCount64() < g_quietUntil.load();
}
LRESULT WINAPI DefWindowProcWHook(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (Quiet(h, m)) { g_quietSkips++; return 0; }
    return g_defW(h, m, w, l);
}
LRESULT WINAPI DefWindowProcAHook(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (Quiet(h, m)) { g_quietSkips++; return 0; }
    return g_defA(h, m, w, l);
}
}  // namespace

static std::atomic<int> g_quietSaid{0};  // log lines so far (the first 8)

// The messages themselves, for any window of ours (the test host uses a message-only window; ActivateQuietly checks).
static bool SendQuietActivation(HWND game, const char* why) {
    std::atomic<int>& said = g_quietSaid;
    static std::atomic<int> hooked{-1};
    if (hooked.load() < 0) {
        MH_STATUS st = MH_Initialize();
        bool ok = (st == MH_OK || st == MH_ERROR_ALREADY_INITIALIZED) &&
                  Hook("DefWindowProcW", reinterpret_cast<LPVOID>(DefWindowProcWHook), reinterpret_cast<LPVOID*>(&g_defW)) &&
                  Hook("DefWindowProcA", reinterpret_cast<LPVOID>(DefWindowProcAHook), reinterpret_cast<LPVOID*>(&g_defA));
        hooked = ok ? 1 : 0;
        Log("embed: DefWindowProc hooks for the quiet activation %s", ok ? "on" : "failed: no activation sent");
    }
    if (hooked.load() != 1) return false;
    unsigned long skips0 = g_quietSkips.load();
    g_quietUntil = GetTickCount64() + 5000;
    g_quietWindow = game;
    DWORD_PTR ignored = 0;
    BOOL a = SendMessageTimeoutW(game, WM_ACTIVATE, WA_ACTIVE, 0, SMTO_ABORTIFHUNG, 300, &ignored) != 0;
    BOOL f = SendMessageTimeoutW(game, WM_SETFOCUS, 0, 0, SMTO_ABORTIFHUNG, 300, &ignored) != 0;
    if (a && f) g_quietWindow = nullptr;  // else it stays quiet until g_quietUntil: the late message too
    if (said++ < 8)
        Log("embed: quiet activation (%s): WM_ACTIVATE %s, WM_SETFOCUS %s to %p; DefWindowProc skipped %lu; real foreground %p",
            why, a ? "handled" : "timed out", f ? "handled" : "timed out", game, g_quietSkips.load() - skips0, RealForeground());
    return a && f;
}

bool ActivateQuietly(HWND game, const char* why) {
    if (!game || !IsWindow(game) || !Ours(game) || !IsWindowVisible(game)) {
        if (g_quietSaid++ < 8) Log("embed: quiet activation (%s) skipped: window %p is not a visible window of the game", why, game);
        return false;
    }
    return SendQuietActivation(game, why);
}

unsigned long QuietDefWindowProcSkips() { return g_quietSkips.load(); }

HWND Embedded() {
    if (!Enabled()) return nullptr;
    HWND cached = g_embedded.load();
    if (cached && IsEmbedded(cached)) return cached;
    return FindEmbedded(RealForeground());
}

// A real child window: GetParent also answers with the OWNER of a popup (real run 2), so the
// child style decides.
static bool IsChildWindow(HWND hwnd) { return (GetWindowLongPtrW(hwnd, GWL_STYLE) & WS_CHILD) != 0; }

bool IsEmbedded(HWND hwnd) {
    if (!Enabled() || !hwnd || !Ours(hwnd) || !IsChildWindow(hwnd)) return false;
    HWND parent = GetParent(hwnd);
    return parent && !Ours(parent);
}

bool OwnedHere(HWND hwnd) {
    HWND owner = hwnd ? GetWindow(hwnd, GW_OWNER) : nullptr;
    return owner && Ours(owner);
}

bool Adopted(HWND hwnd) {
    if (!Enabled() || !hwnd || !Ours(hwnd)) return false;
    HWND owner = GetWindow(hwnd, GW_OWNER);
    return (owner && !Ours(owner)) || IsEmbedded(hwnd);
}

void Park(HWND hwnd, bool parked) {
    BOOL on = parked ? TRUE : FALSE;
    HRESULT hr = DwmSetWindowAttribute(hwnd, 13 /* DWMWA_CLOAK */, &on, sizeof(on));
    Log("embed: game window %s (%s)", parked ? "cloaked under the launcher" : "shown again", SUCCEEDED(hr) ? "ok" : "refused");
}

static BOOL CALLBACK AnyAdopted(HWND hwnd, LPARAM found) {
    if (Ours(hwnd) && IsWindowVisible(hwnd) && Adopted(hwnd)) {
        *reinterpret_cast<bool*>(found) = true;
        return FALSE;
    }
    return TRUE;
}

void WaitForLauncher(DWORD timeoutMs) {
    if (!Enabled()) return;
    Log("embed: waiting for the launcher to adopt the game window");
    ULONGLONG start = GetTickCount64();
    bool found = false;
    while (true) {
        EnumWindows(AnyAdopted, reinterpret_cast<LPARAM>(&found));
        if (found || GetTickCount64() - start >= timeoutMs) break;
        Sleep(20);
    }
    Log("embed: %s after %llums", found ? "adopted by the launcher" : "not adopted; showing the game anyway", GetTickCount64() - start);
}

bool FocusInGame() {
    HWND game = Embedded();
    return game && FocusInside(GetAncestor(game, GA_ROOT), game);
}

void SetLiveFrameWanted(bool on) {
    if (g_live.exchange(on) != on) Log("embed: live picture for the launcher %s", on ? "on" : "off");
}

bool LiveFrameWanted() {
    if (!g_live.load()) return false;
    ULONGLONG now = GetTickCount64();
    if (now - g_lastLive < 66) return false;
    g_lastLive = now;
    return true;
}

// One pixel to RGBA with full alpha (the back buffer's alpha is whatever the game left there).
static inline uint32_t ToRgba(uint32_t v, bool rgba) {
    if (rgba) return v | 0xFF000000u;
    return (v & 0x0000FF00u) | ((v & 0xFFu) << 16) | ((v >> 16) & 0xFFu) | 0xFF000000u;
}

void PublishLiveFrame(const uint8_t* pixels, int width, int height, int stride, bool rgba) {
    if (!pixels || width <= 0 || height <= 0) return;
    // Native size; past kLiveMaxWidth (a 5K or 8K screen) halved, each pixel the mean of four.
    int step = width > kLiveMaxWidth ? 2 : 1;
    int w = width / step, h = height / step;
    if (w > kLiveMaxWidth || h > kLiveMaxHeight) return;
    size_t need = 32 + static_cast<size_t>(w) * h * 4;
    if (!g_view) {
        // Room for the largest picture; pages the picture never reaches are never touched.
        g_viewSize = 32 + static_cast<size_t>(kLiveMaxWidth) * kLiveMaxHeight * 4;
        g_mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, static_cast<DWORD>(g_viewSize),
                                       L"Local\\DSCollection.GameFrame");
        if (g_mapping) g_view = static_cast<uint8_t*>(MapViewOfFile(g_mapping, FILE_MAP_WRITE, 0, 0, g_viewSize));
        if (!g_view) {
            Log("embed: live picture mapping failed (%lu)", GetLastError());
            g_live = false;
            return;
        }
    }
    if (need > g_viewSize) return;
    auto* header = reinterpret_cast<uint32_t*>(g_view);
    // Odd seq = being written; the launcher skips a picture whose seq changed or is odd.
    header[1] = ++g_seq;
    MemoryBarrier();
    auto* dst = reinterpret_cast<uint32_t*>(g_view + 32);
    if (step == 1) {
        for (int y = 0; y < h; y++) {
            const auto* src = reinterpret_cast<const uint32_t*>(pixels + static_cast<size_t>(y) * stride);
            for (int x = 0; x < w; x++) *dst++ = ToRgba(src[x], rgba);
        }
    } else {
        for (int y = 0; y < h; y++) {
            const uint8_t* a = pixels + static_cast<size_t>(y) * 2 * stride;
            const uint8_t* b = a + stride;
            for (int x = 0; x < w; x++, a += 8, b += 8) {
                uint32_t mean = 0;
                for (int c = 0; c < 3; c++)
                    mean |= static_cast<uint32_t>((a[c] + a[4 + c] + b[c] + b[4 + c] + 2) / 4) << (8 * c);
                *dst++ = ToRgba(mean, rgba);
            }
        }
    }
    header[0] = 0x46435344;  // 'DSCF'
    header[2] = static_cast<uint32_t>(w);
    header[3] = static_cast<uint32_t>(h);
    header[4] = static_cast<uint32_t>(w * 4);
    header[5] = GetCurrentProcessId();
    header[6] = 1;  // RGBA
    MemoryBarrier();
    header[1] = ++g_seq;
}

}  // namespace autoboot::embed
