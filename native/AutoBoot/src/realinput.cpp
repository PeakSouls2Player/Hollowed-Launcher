#include "realinput.h"

#include <tlhelp32.h>

#include <atomic>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <string>

#include "log.h"

namespace autoboot {
namespace realinput {

namespace {

std::mutex g_mutex;
Tracker g_tracker;
std::atomic<int> g_state{0};  // 0 not started, 1 starting, 2 running, 3 failed
std::atomic<DWORD> g_hookReal{0}, g_hookInjected{0};  // the hook's last events, for the watch log

void Feed(bool injected, DWORD tick) {
    (injected ? g_hookInjected : g_hookReal) = tick;
    std::lock_guard<std::mutex> lock(g_mutex);
    g_tracker.OnEvent(injected, tick);
}

LRESULT CALLBACK KeyboardHook(int code, WPARAM wp, LPARAM lp) {
    if (code == HC_ACTION) {
        auto* k = reinterpret_cast<KBDLLHOOKSTRUCT*>(lp);
        Feed((k->flags & LLKHF_INJECTED) != 0, k->time);
    }
    return CallNextHookEx(nullptr, code, wp, lp);
}

LRESULT CALLBACK MouseHook(int code, WPARAM wp, LPARAM lp) {
    if (code == HC_ACTION) {
        auto* m = reinterpret_cast<MSLLHOOKSTRUCT*>(lp);
        Feed((m->flags & LLMHF_INJECTED) != 0, m->time);
    }
    return CallNextHookEx(nullptr, code, wp, lp);
}

DWORD WINAPI HookThread(LPVOID) {
    HMODULE self = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                       reinterpret_cast<LPCWSTR>(&HookThread), &self);
    HHOOK kb = SetWindowsHookExW(WH_KEYBOARD_LL, KeyboardHook, self, 0);
    HHOOK ms = SetWindowsHookExW(WH_MOUSE_LL, MouseHook, self, 0);
    if (!kb || !ms) {
        Log("realinput: low-level hooks not installed (keyboard %p, mouse %p, error %lu): the PC never reads as quiet", kb, ms,
            GetLastError());
        if (kb) UnhookWindowsHookEx(kb);
        if (ms) UnhookWindowsHookEx(ms);
        g_state = 3;
        return 0;
    }
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        g_tracker.SetActive(true, GetTickCount());
    }
    g_state = 2;
    Log("realinput: low-level keyboard and mouse hooks on (injected events are not counted as someone at the PC)");
    MSG msg;
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) DispatchMessageW(&msg);
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        g_tracker.SetActive(false, GetTickCount());
    }
    UnhookWindowsHookEx(kb);
    UnhookWindowsHookEx(ms);
    return 0;
}

// Diagnostics (self-test only, logging only): every change of GetLastInputInfo's tick for 10 minutes, with what could
// have moved it: the cursor position, the real foreground window and its process, and the hook's last real / injected
// event. DSR travel runs 2026-11-05: an update 0.5-1.5 s after our key that the hook heard neither as real nor as
// injected, and not the game's SetCursorPos. Also HID gamepads and joysticks (raw input, usage page 1, usages 4 / 5,
// RIDEV_INPUTSINK on a message-only window of its own): a pad, or Steam Input's virtual controller, moves
// GetLastInputInfo too, and the low-level hooks never hear it. Note: a raw input registration is per process; DSR reads
// its pads through XInput / DirectInput, not raw input, so this takes nothing from the game.
DWORD g_hidTick = 0;
wchar_t g_hidName[160] = L"";

// "<hwnd> (pid N, exe, class 'C', title 'T')", or "the game" for this process's windows.
std::string Describe(HWND w) {
    DWORD pid = 0;
    GetWindowThreadProcessId(w, &pid);
    char cls[64] = "", title[96] = "", exe[MAX_PATH] = "?";
    GetClassNameA(w, cls, sizeof(cls));
    GetWindowTextA(w, title, sizeof(title));
    if (HANDLE p = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid)) {
        DWORD n = sizeof(exe);
        if (!QueryFullProcessImageNameA(p, 0, exe, &n)) strcpy(exe, "?");
        CloseHandle(p);
    }
    char out[512];
    snprintf(out, sizeof(out), "%p (pid %lu%s, %s, class '%s', title '%s')", static_cast<void*>(w), pid,
             pid == GetCurrentProcessId() ? ", the game" : "", exe, cls, title);
    return out;
}

// Every process (name, pid, parent pid, start time) into selftest\procs-<n>-<why>.txt, so a window's owner can be
// named after it has exited.
void SnapshotProcesses(const char* why) {
    static int n = 0;
    wchar_t name[64];
    swprintf(name, 64, L"selftest\\procs-%02d-%hs.txt", ++n, why);
    FILE* f = _wfopen(SiblingPath(name).c_str(), L"w");
    if (!f) return;
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    PROCESSENTRY32W pe{sizeof(pe)};
    for (BOOL ok = Process32FirstW(snap, &pe); ok; ok = Process32NextW(snap, &pe)) {
        char start[32] = "?";
        if (HANDLE p = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pe.th32ProcessID)) {
            FILETIME c, e, k, u;
            SYSTEMTIME st;
            if (GetProcessTimes(p, &c, &e, &k, &u) && FileTimeToSystemTime(&c, &st))
                snprintf(start, sizeof(start), "%02d:%02d:%02d.%03d UTC", st.wHour, st.wMinute, st.wSecond, st.wMilliseconds);
            CloseHandle(p);
        }
        fprintf(f, "%lu\t%lu\t%s\t%ls\n", pe.th32ProcessID, pe.th32ParentProcessID, start, pe.szExeFile);
    }
    CloseHandle(snap);
    fclose(f);
    Log("realinput: watch: process list saved (%ls)", name);
}

// Every foreground change, with who got it (WINEVENT_OUTOFCONTEXT: delivered to the watch thread's message loop).
void CALLBACK ForegroundEvent(HWINEVENTHOOK, DWORD, HWND w, LONG, LONG, DWORD, DWORD) {
    Log("realinput: watch: foreground -> %s", Describe(w).c_str());
    DWORD pid = 0;
    GetWindowThreadProcessId(w, &pid);
    if (pid != GetCurrentProcessId()) SnapshotProcesses("foreground");
}

LRESULT CALLBACK WatchProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    if (msg == WM_INPUT) {
        RAWINPUTHEADER h{};
        UINT size = sizeof(h);
        if (GetRawInputData(reinterpret_cast<HRAWINPUT>(lp), RID_HEADER, &h, &size, sizeof(RAWINPUTHEADER)) != static_cast<UINT>(-1) &&
            h.dwType == RIM_TYPEHID) {
            g_hidTick = GetTickCount();
            UINT n = sizeof(g_hidName) / sizeof(g_hidName[0]);
            if (GetRawInputDeviceInfoW(h.hDevice, RIDI_DEVICENAME, g_hidName, &n) == static_cast<UINT>(-1)) g_hidName[0] = 0;
        }
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}

DWORD WINAPI WatchThread(LPVOID) {
    WNDCLASSW wc{};
    wc.lpfnWndProc = WatchProc;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"dscboot_realinput_watch";
    RegisterClassW(&wc);
    HWND sink = CreateWindowExW(0, wc.lpszClassName, L"", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, wc.hInstance, nullptr);
    RAWINPUTDEVICE rid[2] = {{0x01, 0x04, RIDEV_INPUTSINK, sink}, {0x01, 0x05, RIDEV_INPUTSINK, sink}};
    bool hid = sink && RegisterRawInputDevices(rid, 2, sizeof(RAWINPUTDEVICE));
    HWINEVENTHOOK fgHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, nullptr, ForegroundEvent, 0, 0,
                                           WINEVENT_OUTOFCONTEXT);
    SnapshotProcesses("start");
    Log("realinput: watch on (GetLastInputInfo changes, 10 min); HID gamepad / joystick raw input %s",
        hid ? "registered" : "not registered");
    DWORD last = 0, start = GetTickCount();
    POINT lastCursor{};
    GetCursorPos(&lastCursor);
    int lines = 0;
    while (GetTickCount() - start < 600000 && lines < 200) {
        MSG msg;
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) DispatchMessageW(&msg);
        LASTINPUTINFO li{sizeof(li)};
        if (GetLastInputInfo(&li) && li.dwTime != last) {
            DWORD nowHid = GetTickCount();
            if (g_hidTick && nowHid - g_hidTick < 2000)
                Log("realinput: watch: HID event %lu ms ago from %ls", nowHid - g_hidTick, g_hidName[0] ? g_hidName : L"(unnamed)");
            last = li.dwTime;
            POINT p{};
            GetCursorPos(&p);
            HWND fg = GetForegroundWindow();
            DWORD now = GetTickCount();
            Log("realinput: watch: input tick %lu (%lu ms ago), cursor %ld,%ld%s, foreground %s, hook last real %ld ms ago, "
                "last injected %ld ms ago",
                li.dwTime, now - li.dwTime, p.x, p.y, (p.x != lastCursor.x || p.y != lastCursor.y) ? " (moved)" : "",
                Describe(fg).c_str(), g_hookReal ? static_cast<long>(now - g_hookReal) : -1L,
                g_hookInjected ? static_cast<long>(now - g_hookInjected) : -1L);
            lastCursor = p;
            lines++;
        }
        Sleep(5);
    }
    if (hid) {
        RAWINPUTDEVICE off[2] = {{0x01, 0x04, RIDEV_REMOVE, nullptr}, {0x01, 0x05, RIDEV_REMOVE, nullptr}};
        RegisterRawInputDevices(off, 2, sizeof(RAWINPUTDEVICE));
    }
    if (fgHook) UnhookWinEvent(fgHook);
    if (sink) DestroyWindow(sink);
    Log("realinput: watch off");
    return 0;
}

}  // namespace

bool Start() {
    int expected = 0;
    if (g_state.compare_exchange_strong(expected, 1)) {
        HANDLE t = CreateThread(nullptr, 0, HookThread, nullptr, 0, nullptr);
        if (!t) {
            g_state = 3;
            return false;
        }
        CloseHandle(t);
        HANDLE w = CreateThread(nullptr, 0, WatchThread, nullptr, 0, nullptr);
        if (w) CloseHandle(w);
    }
    for (int i = 0; i < 100 && g_state.load() == 1; i++) Sleep(10);
    return g_state.load() == 2;
}

void OwnSend() {
    std::lock_guard<std::mutex> lock(g_mutex);
    g_tracker.OnOwnSend(GetTickCount());
}

void OnGameCursor() {
    std::lock_guard<std::mutex> lock(g_mutex);
    g_tracker.OnGameCursor(GetTickCount());
}

bool Quiet(DWORD quietMs) {
    LASTINPUTINFO li{sizeof(li)};
    if (!GetLastInputInfo(&li)) return false;
    bool silent = false, quiet = false, injected = false, byCursor = false;
    bool hadCursor = false;
    DWORD cursorTick = 0;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        quiet = g_tracker.Quiet(GetTickCount(), quietMs, li.dwTime, &silent, &byCursor);
        injected = silent && g_tracker.InjectedNear(li.dwTime, 100);
        hadCursor = g_tracker.LastCursor(cursorTick);
    }
    static DWORD lastExplained = 0;
    if (byCursor && li.dwTime != lastExplained) {
        lastExplained = li.dwTime;
        Log("realinput: explained by game SetCursorPos (system input %lu ms ago, the game moved its own cursor then)",
            GetTickCount() - li.dwTime);
    }
    static DWORD lastSaid = 0;
    if (silent && GetTickCount() - lastSaid > 5000) {
        lastSaid = GetTickCount();
        // Both refuse. The hook heard an injected event at that time: another program's SendInput (the hook is alive);
        // otherwise it heard nothing at all: it may have been dropped.
        if (injected)
            Log("realinput: injected input from another program %lu ms ago (not ours); refused", GetTickCount() - li.dwTime);
        else
            Log("realinput: hook silent but system input seen (last input %lu ms ago, not ours; the game's last SetCursorPos %ld ms ago); refused",
                GetTickCount() - li.dwTime, hadCursor ? static_cast<long>(GetTickCount() - cursorTick) : -1L);
    }
    return quiet;
}

}  // namespace realinput
}  // namespace autoboot
