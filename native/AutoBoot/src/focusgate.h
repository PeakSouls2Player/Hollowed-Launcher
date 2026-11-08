#pragma once
// The self-tests' press gate (casts.cpp, selftest.cpp). SendInput goes to whatever window is REALLY in front, so a
// self-test press is sent only when the game's window is the real foreground. GetForegroundWindow can't say so during the
// boot: embed.cpp hooks it so the game sees itself in front while the real foreground is elsewhere. In b2o
// (2026-11-08) the game never took the foreground, and the casts self-test's first press (a right click) went to
// another app. Header-only, so test/focusgate_test.cpp checks it without a game.
#include <windows.h>

namespace autoboot {
namespace focusgate {

// Calls press() only when realForeground() is the game window. If it isn't, raise(game) is tried once and the
// foreground read again. Returns whether press() was called. A null game window never gets a press.
template <class RealForeground, class Raise, class Press>
bool PressInFront(HWND game, RealForeground realForeground, Raise raise, Press press) {
    if (!game) return false;
    if (realForeground() != game) {
        raise(game);
        if (realForeground() != game) return false;
    }
    press();
    return true;
}

}  // namespace focusgate
}  // namespace autoboot
