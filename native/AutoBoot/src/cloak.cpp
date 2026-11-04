#include "cloak.h"
#include "embed.h"
#include "log.h"
#include "shutdown.h"

#include <windows.h>
#include <audiopolicy.h>
#include <dwmapi.h>
#include <mmdeviceapi.h>
#include <shobjidl.h>

#include <atomic>
#include <cstring>
#include <mutex>
#include <utility>
#include <vector>

namespace autoboot::cloak {

namespace {

constexpr DWORD kCloakAttribute = 13;  // DWMWA_CLOAK

std::mutex g_mutex;
std::atomic<bool> g_active{false};
Mode g_mode = Mode::Off;
HANDLE g_thread = nullptr;

struct Hidden {
    HWND hwnd;
    LONG_PTR exStyle;  // original extended style, for Alpha
};
std::vector<Hidden> g_hidden;

ISimpleAudioVolume* g_volume = nullptr;
BOOL g_wasMuted = FALSE;

// The taskbar button of a hidden top-level window: DWM cloaking hides the window but not its
// button, so the player saw "DARK SOULS III" on the taskbar during a hidden boot (2026-10-30).
// Removed while hidden, put back when shown. A window the launcher adopted has no button.
void Taskbar(HWND hwnd, bool show) {
    if (!IsWindow(hwnd) || embed::IsEmbedded(hwnd) || (GetWindowLongW(hwnd, GWL_STYLE) & WS_CHILD)) return;
    HRESULT init = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    ITaskbarList* list = nullptr;
    if (SUCCEEDED(CoCreateInstance(CLSID_TaskbarList, nullptr, CLSCTX_INPROC_SERVER, IID_ITaskbarList,
                                   reinterpret_cast<void**>(&list))) &&
        SUCCEEDED(list->HrInit())) {
        if (show) list->AddTab(hwnd);
        else list->DeleteTab(hwnd);
    }
    if (list) list->Release();
    if (SUCCEEDED(init)) CoUninitialize();
}

bool AlreadyHidden(HWND hwnd) {
    for (auto& h : g_hidden)
        if (h.hwnd == hwnd) return true;
    return false;
}

bool Apply(const Hidden& h, Mode mode) {
    if (mode == Mode::Cloak) {
        BOOL on = TRUE;
        if (FAILED(DwmSetWindowAttribute(h.hwnd, kCloakAttribute, &on, sizeof(on)))) {
            Log("cloak: DWM cloak refused for hwnd %p", h.hwnd);
            return false;
        }
    } else if (mode == Mode::Alpha) {
        // A layered child window needs Windows 8 and a manifest; inside the launcher the
        // launcher keeps the window out of sight itself.
        if (embed::IsEmbedded(h.hwnd)) return true;
        SetWindowLongPtrW(h.hwnd, GWL_EXSTYLE, h.exStyle | WS_EX_LAYERED);
        SetLayeredWindowAttributes(h.hwnd, 0, 0, LWA_ALPHA);
    }
    return true;
}

void Undo(const Hidden& h, Mode mode) {
    if (!IsWindow(h.hwnd)) return;
    if (mode == Mode::Cloak) {
        BOOL off = FALSE;
        DwmSetWindowAttribute(h.hwnd, kCloakAttribute, &off, sizeof(off));
    } else if (mode == Mode::Alpha) {
        SetLayeredWindowAttributes(h.hwnd, 0, 255, LWA_ALPHA);
        SetWindowLongPtrW(h.hwnd, GWL_EXSTYLE, h.exStyle);
    }
}

void HideWindow(HWND hwnd) {
    Hidden h{hwnd, GetWindowLongPtrW(hwnd, GWL_EXSTYLE)};
    if (!Apply(h, g_mode)) return;
    Taskbar(hwnd, false);
    g_hidden.push_back(h);
    Log("cloak: hid window %p", hwnd);
}

BOOL CALLBACK HideEach(HWND hwnd, LPARAM) {
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    // Windows owned by another process's window are still the game's main window: the launcher
    // adopts it that way (embed.h).
    if (pid != GetCurrentProcessId() || embed::OwnedHere(hwnd)) return TRUE;
    wchar_t cls[16] = {};
    GetClassNameW(hwnd, cls, 16);
    if (wcscmp(cls, L"#32770") == 0) return TRUE;  // never hide a dialog box
    if (!AlreadyHidden(hwnd)) HideWindow(hwnd);
    return TRUE;
}

// The game creates its window a moment after start, so poll fast until boot ends.
DWORD WINAPI Watch(LPVOID) {
    unsigned tick = 0;
    while (g_active.load() && !ShuttingDown()) {
        {
            std::lock_guard<std::mutex> lock(g_mutex);
            if (g_active.load()) EnumWindows(HideEach, 0);
            // The shell adds a button again when the game re-shows its window (mode changes).
            if (g_active.load() && ++tick % 100 == 0)
                for (auto& h : g_hidden) Taskbar(h.hwnd, false);
        }
        Sleep(5);
    }
    return 0;
}

void Mute() {
    if (FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED))) return;
    IMMDeviceEnumerator* devices = nullptr;
    IMMDevice* device = nullptr;
    IAudioSessionManager* sessions = nullptr;
    if (SUCCEEDED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, __uuidof(IMMDeviceEnumerator),
                                   reinterpret_cast<void**>(&devices))) &&
        SUCCEEDED(devices->GetDefaultAudioEndpoint(eRender, eConsole, &device)) &&
        SUCCEEDED(device->Activate(__uuidof(IAudioSessionManager), CLSCTX_ALL, nullptr,
                                   reinterpret_cast<void**>(&sessions))) &&
        SUCCEEDED(sessions->GetSimpleAudioVolume(nullptr, FALSE, &g_volume))) {
        // The process's default session, which the game's streams join when they open.
        g_volume->GetMute(&g_wasMuted);
        g_volume->SetMute(TRUE, nullptr);
        Log("cloak: audio muted");
    } else {
        Log("cloak: could not mute audio");
    }
    if (sessions) sessions->Release();
    if (device) device->Release();
    if (devices) devices->Release();
}

void Unmute() {
    if (!g_volume) return;
    g_volume->SetMute(g_wasMuted, nullptr);
    g_volume->Release();
    g_volume = nullptr;
    Log("cloak: audio restored");
}

}  // namespace

Mode ParseMode(const char* text) {
    if (_stricmp(text, "off") == 0 || strcmp(text, "0") == 0) return Mode::Off;
    if (_stricmp(text, "alpha") == 0) return Mode::Alpha;
    return Mode::Cloak;
}

namespace {

BOOL CALLBACK LargestWindow(HWND hwnd, LPARAM param) {
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid != GetCurrentProcessId() || embed::OwnedHere(hwnd) || !IsWindowVisible(hwnd)) return TRUE;
    wchar_t cls[16] = {};
    GetClassNameW(hwnd, cls, 16);
    if (wcscmp(cls, L"#32770") == 0) return TRUE;
    RECT r{};
    GetWindowRect(hwnd, &r);
    auto* best = reinterpret_cast<std::pair<HWND, long long>*>(param);
    long long area = (long long)(r.right - r.left) * (r.bottom - r.top);
    if (area > best->second) *best = {hwnd, area};
    return TRUE;
}

bool OwnsForeground() {
    // The real foreground: the boot's focus hold (embed.h) makes the hooked call answer "ours".
    HWND fg = embed::RealForegroundWindow();
    DWORD pid = 0;
    if (fg) GetWindowThreadProcessId(fg, &pid);
    return pid == GetCurrentProcessId();
}

}  // namespace

bool BringToFront() {
    // Inside the launcher there is no top-level window of ours to bring up: the launcher gives
    // the game window the keyboard itself.
    if (embed::Embedded()) return embed::FocusInGame();
    if (OwnsForeground()) return true;
    std::pair<HWND, long long> best{nullptr, 0};
    EnumWindows(LargestWindow, reinterpret_cast<LPARAM>(&best));
    HWND hwnd = best.first;
    if (!hwnd) return false;
    HWND fg = GetForegroundWindow();
    DWORD me = GetCurrentThreadId();
    DWORD fgThread = fg ? GetWindowThreadProcessId(fg, nullptr) : 0;
    bool attached = fgThread && fgThread != me && AttachThreadInput(me, fgThread, TRUE);
    BringWindowToTop(hwnd);
    SetForegroundWindow(hwnd);
    if (attached) AttachThreadInput(me, fgThread, FALSE);
    bool ok = OwnsForeground();
    Log("focus: game window %p %s", hwnd, ok ? "brought to the front" : "could not take the foreground");
    return ok;
}

Mode CurrentMode() { return g_active.load() ? g_mode : Mode::Off; }

void SetMode(Mode mode) {
    if (!g_active.load() || mode == g_mode) return;
    if (mode == Mode::Off) {
        End();
        return;
    }
    std::lock_guard<std::mutex> lock(g_mutex);
    for (auto& h : g_hidden) {
        Undo(h, g_mode);
        Apply(h, mode);
    }
    g_mode = mode;
    Log("cloak: switched to %s", mode == Mode::Alpha ? "alpha" : "cloak");
}

void Begin(Mode mode, bool mute) {
    if (mute) Mute();
    if (mode == Mode::Off || g_active.load()) return;
    g_mode = mode;
    g_active = true;
    g_thread = CreateThread(nullptr, 0, Watch, nullptr, 0, nullptr);
}

void End() {
    if (g_active.exchange(false)) {
        if (g_thread) {
            WaitForSingleObject(g_thread, 2000);
            CloseHandle(g_thread);
            g_thread = nullptr;
        }
        std::lock_guard<std::mutex> lock(g_mutex);
        for (auto& h : g_hidden) {
            if (!IsWindow(h.hwnd)) continue;
            Undo(h, g_mode);
            Taskbar(h.hwnd, true);
        }
        if (!g_hidden.empty()) Log("cloak: showed %zu window(s)", g_hidden.size());
        g_hidden.clear();
        BringToFront();
    }
    Unmute();
}

}  // namespace autoboot::cloak
