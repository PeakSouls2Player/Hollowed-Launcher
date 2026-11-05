#include "realinput.h"

#include <atomic>
#include <mutex>

#include "log.h"

namespace autoboot {
namespace realinput {

namespace {

std::mutex g_mutex;
Tracker g_tracker;
std::atomic<int> g_state{0};  // 0 not started, 1 starting, 2 running, 3 failed

void Feed(bool injected, DWORD tick) {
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
