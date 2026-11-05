#pragma once
// Whether a person is at the PC, told apart from the keys the self-tests send themselves. A low-level keyboard and
// mouse hook (its own thread) notes the time of every event Windows did NOT flag as injected (LLKHF_INJECTED /
// LLMHF_INJECTED): SendInput from any program, ours included, is flagged; a real key, click or mouse move is not.
// GetLastInputInfo cannot tell them apart (2026-11-05 07:42: the release of our own key read as someone at the PC).
// When in doubt it refuses: no hook running = not quiet.
#include <windows.h>

namespace autoboot {
namespace realinput {

// The tested core (test/realinput_test.cpp): the hook feeds events, the self-test asks.
class Tracker {
public:
    // A low-level event at `tick` (the hook's event time, GetTickCount's clock).
    void OnEvent(bool injected, DWORD tick) {
        if (injected) return;
        lastReal_ = tick;
        seen_ = true;
    }
    // The hook started (or stopped) at `tick`: input before it is unknown, so the first quietMs after it never read quiet.
    void SetActive(bool active, DWORD tick) {
        active_ = active;
        since_ = tick;
    }
    // No real input in the last quietMs before `now`, and the hook has been running at least that long.
    bool Quiet(DWORD now, DWORD quietMs) const {
        if (!active_ || now - since_ < quietMs) return false;
        return !seen_ || now - lastReal_ >= quietMs;
    }

private:
    bool active_ = false;
    bool seen_ = false;
    DWORD since_ = 0;
    DWORD lastReal_ = 0;
};

// Starts the hooks on their own thread (once; later calls only report). False when they could not be installed.
bool Start();
// No real keyboard or mouse input for quietMs, and the hooks are running. Any thread.
bool Quiet(DWORD quietMs);

}  // namespace realinput
}  // namespace autoboot
