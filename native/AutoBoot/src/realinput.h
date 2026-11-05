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
        if (injected) {
            lastInjected_ = tick;
            injectedSeen_ = true;
            return;
        }
        lastReal_ = tick;
        seen_ = true;
    }
    // The hook heard an injected event (anyone's SendInput) within tolMs of `tick`: input GetLastInputInfo shows then
    // came from a program, the hook is alive. Only for the log; Quiet refuses either way.
    bool InjectedNear(DWORD tick, DWORD tolMs) const {
        if (!injectedSeen_) return false;
        int d = static_cast<int>(tick - lastInjected_);
        return d <= static_cast<int>(tolMs) && -d <= static_cast<int>(tolMs);
    }
    // The hook started (or stopped) at `tick`: input before it is unknown, so the first quietMs after it never read quiet.
    void SetActive(bool active, DWORD tick) {
        active_ = active;
        since_ = tick;
    }
    // The self-test sent a key (SendInput) and its release was done at `tick`.
    void OnOwnSend(DWORD tick) {
        lastOwn_ = tick;
        ownSeen_ = true;
    }
    // No real input in the last quietMs before `now`, and the hook has been running at least that long. Also the
    // cross-check for a hook Windows dropped without a word (LowLevelHooksTimeout): systemLast is GetLastInputInfo's
    // tick, which counts every input, ours too. Input there within quietMs that our own last send does not explain
    // (more than kOwnSlackMs after it), while the hook saw no real input, means the hook is not hearing: refused, with
    // *hookSilent set.
    // For the log: when the game last moved its cursor (false: never seen).
    bool LastCursor(DWORD& tick) const {
        tick = lastCursor_;
        return cursorSeen_;
    }
    // The game moved its own cursor (SetCursorPos, seen by gamegate's hook in the game process) at `tick`: input that
    // GetLastInputInfo counts and the low-level hook never hears.
    void OnGameCursor(DWORD tick) {
        lastCursor_ = tick;
        cursorSeen_ = true;
    }
    static constexpr DWORD kOwnSlackMs = 250;
    // *byCursor: the system input was explained only by the game's own SetCursorPos (for the log).
    bool Quiet(DWORD now, DWORD quietMs, DWORD systemLast, bool* hookSilent = nullptr, bool* byCursor = nullptr) const {
        if (hookSilent) *hookSilent = false;
        if (byCursor) *byCursor = false;
        if (!active_ || now - since_ < quietMs) return false;
        // A real (not injected) event the hook heard always refuses, whatever else explains the time.
        if (seen_ && now - lastReal_ < quietMs) return false;
        if (now - systemLast < quietMs) {
            // Not newer than our last send (plus slack). Input older than it is hidden behind it here: the hook's to see.
            bool ours = ownSeen_ && static_cast<int>(systemLast - lastOwn_) <= static_cast<int>(kOwnSlackMs);
            // Or the game's own cursor move at that time (within the slack either way).
            int d = static_cast<int>(systemLast - lastCursor_);
            bool cursor = !ours && cursorSeen_ && d <= static_cast<int>(kOwnSlackMs) && -d <= static_cast<int>(kOwnSlackMs);
            if (!ours && !cursor) {
                if (hookSilent) *hookSilent = true;
                return false;
            }
            if (cursor && byCursor) *byCursor = true;
        }
        return true;
    }

private:
    bool active_ = false;
    bool seen_ = false;
    bool ownSeen_ = false;
    bool injectedSeen_ = false;
    bool cursorSeen_ = false;
    DWORD lastInjected_ = 0;
    DWORD lastCursor_ = 0;
    DWORD since_ = 0;
    DWORD lastReal_ = 0;
    DWORD lastOwn_ = 0;
};

// Starts the hooks on their own thread (once; later calls only report). False when they could not be installed.
bool Start();
// The self-test's key went out (call right after the key's release).
void OwnSend();
// The game called SetCursorPos (gamegate's hook, the game's own calls only).
void OnGameCursor();
// No real keyboard or mouse input for quietMs (the hooks, cross-checked with GetLastInputInfo), and the hooks are
// running. Logs "realinput: hook silent but system input seen" when the cross-check refuses. Any thread.
bool Quiet(DWORD quietMs);

}  // namespace realinput
}  // namespace autoboot
