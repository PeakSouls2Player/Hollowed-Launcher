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

HWND WINAPI ForegroundHook() { return AsGame(g_getForeground()); }

HWND WINAPI ActiveHook() {
    HWND active = g_getActive();
    if (!active || Ours(active)) return active;
    return GetAncestor(active, GA_ROOT) == RealForeground() ? AsGame(active) : active;
}

bool Hook(LPCSTR name, LPVOID detour, LPVOID* original) {
    HMODULE user32 = GetModuleHandleW(L"user32.dll");
    void* target = user32 ? reinterpret_cast<void*>(GetProcAddress(user32, name)) : nullptr;
    return target && MH_CreateHook(target, detour, original) == MH_OK && MH_EnableHook(target) == MH_OK;
}

}  // namespace

bool Enabled() {
    static int enabled = -1;
    if (enabled < 0) enabled = GetPrivateProfileIntW(L"embed", L"enabled", 0, SiblingPath(L"dscboot.ini").c_str()) != 0;
    return enabled == 1;
}

void Start() {
    static bool started = false;
    if (!Enabled() || started) return;
    started = true;
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
        Log("embed: MH_Initialize failed (%d); focus hooks off", st);
        return;
    }
    bool fg = Hook("GetForegroundWindow", reinterpret_cast<LPVOID>(ForegroundHook), reinterpret_cast<LPVOID*>(&g_getForeground));
    bool active = Hook("GetActiveWindow", reinterpret_cast<LPVOID>(ActiveHook), reinterpret_cast<LPVOID*>(&g_getActive));
    Log("embed: on (GetForegroundWindow hook %s, GetActiveWindow hook %s)", fg ? "ok" : "failed", active ? "ok" : "failed");
}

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

void PublishLiveFrame(const uint8_t* bgra, int width, int height, int stride) {
    if (!bgra || width <= 0 || height <= 0) return;
    int step = std::max(1, (width + kLiveWidth - 1) / kLiveWidth);
    int w = width / step, h = height / step;
    size_t need = 32 + static_cast<size_t>(w) * h * 4;
    if (!g_view) {
        // Room for the largest picture: kLiveWidth x (kLiveWidth * 2) covers any monitor shape.
        g_viewSize = 32 + static_cast<size_t>(kLiveWidth) * kLiveWidth * 2 * 4;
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
    uint8_t* dst = g_view + 32;
    for (int y = 0; y < h; y++) {
        const uint8_t* src = bgra + static_cast<size_t>(y) * step * stride;
        for (int x = 0; x < w; x++, src += 4 * step, dst += 4) {
            dst[0] = src[0];
            dst[1] = src[1];
            dst[2] = src[2];
            dst[3] = 255;
        }
    }
    header[0] = 0x46435344;  // 'DSCF'
    header[2] = static_cast<uint32_t>(w);
    header[3] = static_cast<uint32_t>(h);
    header[4] = static_cast<uint32_t>(w * 4);
    header[5] = GetCurrentProcessId();
    MemoryBarrier();
    header[1] = ++g_seq;
}

}  // namespace autoboot::embed
