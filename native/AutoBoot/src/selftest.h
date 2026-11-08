#pragma once
#include <windows.h>
#include <cstdint>
#include <mutex>

#include "focusgate.h"
#include <string>
#include <vector>

namespace autoboot {

// Shared pieces of the in-game self-tests ([overlay] selftest=1, [casts] self_test=1): real
// input through SendInput, in-game screenshots from the overlay's Present hook, and a report.
// Everything lands next to the DLL in selftest\.
namespace selftest {

struct Shot {
    int w = 0, h = 0;
    std::vector<uint8_t> bgra;
};

// The Present hook's side of a screenshot: ShotWanted() is cheap and checked every frame;
// DeliverShot() hands over the back buffer (empty when it could not be read).
bool ShotWanted();
void DeliverShot(std::vector<uint8_t>& bgra, int w, int h);

bool SavePng(const std::wstring& path, int w, int h, const std::vector<uint8_t>& bgra);

void Mouse(int dx, int dy, DWORD flags = MOUSEEVENTF_MOVE);
void Sweep(int dx, int dy, int ms);
// Keys DirectInput reads with the E0 prefix (arrows, Insert/Delete/Home/End/Page Up/Down, right Ctrl/Alt,
// numpad Divide): without KEYEVENTF_EXTENDEDKEY an injected Up arrow reads as numpad 8 (casts-test6, 2026-11-03).
inline bool IsExtendedVk(WORD vk) {
    switch (vk) {
        case VK_UP: case VK_DOWN: case VK_LEFT: case VK_RIGHT: case VK_INSERT: case VK_DELETE: case VK_HOME: case VK_END:
        case VK_PRIOR: case VK_NEXT: case VK_RCONTROL: case VK_RMENU: case VK_DIVIDE: case VK_NUMLOCK:
            return true;
        default:
            return false;
    }
}

// The SendInput record for a key press or release (virtual key and its scan code, extended when the key is).
inline INPUT KeyInput(WORD vk, bool down) {
    INPUT in{};
    in.type = INPUT_KEYBOARD;
    in.ki.wVk = vk;
    in.ki.wScan = static_cast<WORD>(MapVirtualKeyW(vk, MAPVK_VK_TO_VSC));
    in.ki.dwFlags = (down ? 0 : KEYEVENTF_KEYUP) | (IsExtendedVk(vk) ? KEYEVENTF_EXTENDEDKEY : 0);
    return in;
}

// The same press as a scan code only (KEYEVENTF_SCANCODE; extended = the E0 prefix).
inline INPUT ScanInput(WORD scan, bool extended, bool down) {
    INPUT in{};
    in.type = INPUT_KEYBOARD;
    in.ki.wScan = scan;
    in.ki.dwFlags = KEYEVENTF_SCANCODE | (down ? 0 : KEYEVENTF_KEYUP) | (extended ? KEYEVENTF_EXTENDEDKEY : 0);
    return in;
}

void Key(WORD vk, bool down);
void Tap(WORD vk, int holdMs = 120);
void TapScan(WORD scan, bool extended, int holdMs = 120);
// Brings the game window to the front; true when it is the REAL foreground window afterwards (embed's
// RealForegroundWindow: the hooked GetForegroundWindow says "in front" during the boot when it is not; focusgate.h).
bool Foreground(HWND hwnd, int waitMs = 1500);
// One try to raise the game window (attach to the foreground thread, BringWindowToTop, SetForegroundWindow), then a
// short settle. Never sends input.
void Raise(HWND hwnd);
// The game window is the real foreground (embed::RealForegroundWindow).
bool RealInFront(HWND hwnd);
// A press for the self-tests: run only while the game window is really in front, after one Raise if it isn't
// (focusgate::PressInFront). False when nothing was pressed.
template <class Press>
bool PressIfInFront(HWND hwnd, Press press) {
    return focusgate::PressInFront(
        hwnd, [hwnd]() -> HWND { return RealInFront(hwnd) ? hwnd : nullptr; }, Raise, press);
}

// One self-test run. Runs are one at a time (a second waits for the first), since both drive
// the same keyboard and mouse. logPrefix starts every log line ("overlay: selftest").
class Session {
public:
    Session(const char* logPrefix, const wchar_t* reportFile);
    Session(const Session&) = delete;
    Session& operator=(const Session&) = delete;
    // A screenshot of the next frame, saved as selftest\<name>.png. Empty after 3 s without a frame.
    Shot TakeShot(const char* name);
    void Report(const char* fmt, ...);
    // Writes the report file.
    void Finish();

private:
    std::lock_guard<std::mutex> m_run;
    std::string m_prefix;
    std::wstring m_reportFile;
    std::string m_report;
};

// selftest\ next to the DLL.
std::wstring Dir();

}  // namespace selftest
}  // namespace autoboot
