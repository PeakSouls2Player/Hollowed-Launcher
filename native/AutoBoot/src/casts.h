#pragma once
#include <windows.h>
#include <cstdint>
#include <string>

namespace autoboot {

// DS3 casts per spell (DSCollection spell standard). DS3 spends a shared FP pool; this module
// turns the FP bar into the selected spell's casts so DS3 plays like DSR and DS2:
//
//  - every attuned spell has its own casts left (table dscboot-casts.tsv next to the DLL,
//    written by GearPort `ds3-casts`; times an attunement factor, as in DS2);
//  - FP is held at casts left x the spell's FP cost, so the game's own "not enough FP" check
//    stops a spell with no casts left, and every FP drop is counted as casts used;
//  - FP is held one below max FP, so a bonfire rest or respawn (the game refills FP to max with
//    full HP) refills every spell.
//
// Off unless dscboot.ini has [casts] enabled = 1. Every address is checked before it is
// written; anything that does not validate leaves FP alone and is logged once.
namespace casts {

bool Enabled();
DWORD WINAPI Run(LPVOID);

// One XInput button press (160 ms) through the boot driver's fake pad, wherever the real foreground is; false when no
// XInput DLL could be hooked. Also used by dscboot.ini [test] after_world (dllmain.cpp).
bool PadTap(WORD button);
// The same press; -1 when no XInput DLL could be hooked (why in *why), else how many of the game's pad reads carried
// it. 0 = hooked but the game never read the pad during the press (DSR 2026-11-04: every tap "ok", none seen).
// keepPresent: the pad stays connected after the press (a series of taps: the game does not see it come and go).
int PadTapReads(WORD button, std::string* why = nullptr, bool keepPresent = false, unsigned holdMs = 160);

// Pure logic, shared with the offline test.
double AttunementFactor(int attunement);
int MaxCasts(int standardCasts, int attunement);

}  // namespace casts
}  // namespace autoboot
