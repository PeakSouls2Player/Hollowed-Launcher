#pragma once
#include <windows.h>
#include <string>

#include "games.h"

namespace autoboot {

// "Open launcher" next to the game's own start menu (the one Start / Menu opens), drawn by the
// overlay (overlay.cpp). Whether that menu is open is read from the game itself: the menu's class
// is found by its RTTI name in the executable, and every slot of its vtable is wrapped in a tiny
// counter thunk. Calls into those methods happen only while the menu exists and runs, so "the
// counters moved in the last few frames" means "the start menu is up".
//
// [launcher_entry] in dscboot.ini, or in dscboot-local.ini next to it (the launcher rewrites
// dscboot.ini before every start, never dscboot-local.ini; its keys win):
//   enabled = 1           the entry and its pad button
//   probe = 0             1: log each watched class's per-slot call counts once a second while they move
//   pad_button = LS       a button the start menus do not use (LS = L3, the left stick click)
//   ds3_classes / dsr_classes / ds2_classes   the start menu's RTTI names (comma separated)
//   ds3_probe / dsr_probe / ds2_probe         extra classes only logged with probe = 1
//   ds2_field = mask:<hex> DS2 only, off by default: the start menu is open while any of those child groups of
//                         FeSceneInGameMenu is active (bit i = group i's byte at +0x1E); probe = 1 logs the bits
//   ignore_slots = 0      vtable slots that do not count (0: the destructor)
//   hold_ms = 250         the menu counts as open this long after the last call
//   x, y                  where the entry sits, as fractions of the game's screen (DSR 0.655, 0.245; else 0.04, 0.30)
// Evidence and what is still to confirm: docs/research/launcher-entry.md.
namespace entry {

struct Config {
    bool enabled = true;
    bool probe = false;
    WORD padButton = 0x0040;  // XINPUT_GAMEPAD_LEFT_THUMB
    std::string classes;
    std::string probeClasses;
    std::string field;  // <game>_field: "mask:<hex>", a field signal instead of call counts (DS2; off by default)
    std::string ignoreSlots = "0";
    DWORD holdMs = 250;
    float x = 0.04f, y = 0.30f;
};

const Config& Settings(GameId game);

// Overlay thread, once the player is in the world: finds the classes and wraps their vtables.
void Install(GameId game);

// Render thread, every frame: the start menu is open now (and the signal has been seen to go
// quiet at least once, so a class that runs all the time never takes over the pad button).
bool MenuOpen(ULONGLONG now);

// Overlay thread: the probe's once-a-second log (only with probe = 1).
void ProbeTick(ULONGLONG now);

// The start menu counted as open on the last frame (any thread).
bool IsOpen();

// A start menu class is watched for this game (none: no plate, the pad entry is off; F1 still opens the launcher).
bool HasSignal();

// [selftest] launcher_entry = 1 (dscboot-local.ini or dscboot.ini): the overlay runs its launcher entry self-test
// once in the world (overlay.cpp, LauncherEntrySelfTest). Test-only, off by default.
bool SelfTestWanted();

// Test hosts only ([selftest] fake_menu = 1 in dscboot.ini, test/fakeds3_overlay.cpp): there is no game menu to
// watch, so the start menu signal is whatever the self-test sets here.
bool FakeMenu();
void SetFakeMenu(bool open);

}  // namespace entry
}  // namespace autoboot
