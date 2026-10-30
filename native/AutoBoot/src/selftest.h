#pragma once
#include <windows.h>
#include <cstdint>
#include <mutex>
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
void Key(WORD vk, bool down);
void Tap(WORD vk, int holdMs = 120);
// Brings the game window to the front; true when it is the foreground window afterwards.
bool Foreground(HWND hwnd, int waitMs = 1500);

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
