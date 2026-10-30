#pragma once

namespace autoboot::cloak {

enum class Mode { Off, Cloak, Alpha };

// Hides the game's windows while the boot drives the title screen and Continue, so the player
// sees the launcher's own loading screen instead. Cloak uses DWM cloaking (the window keeps
// rendering and keeps focus, it just is not composed); Alpha makes it fully transparent. Neither
// works in exclusive fullscreen, where the game bypasses DWM. Optionally mutes the game's audio
// session for the same time. Safe to call from the boot thread only.
void Begin(Mode mode, bool mute);

// Switches the windows already hidden (and any later ones) to another way of hiding, or shows
// them for Off. Used when the game seems to stall while cloaked: DXGI reports a cloaked window
// as occluded, and a game may stop advancing its screens then.
void SetMode(Mode mode);
Mode CurrentMode();

// Makes the game's main window (its largest visible top-level window) the foreground window, so
// it keeps reading the pad while hidden. Windows only lets the foreground process hand focus on,
// so this joins the foreground thread's input state first. Returns whether the game has focus.
bool BringToFront();

// Shows the windows again, unmutes, and brings the game to the front. Idempotent.
void End();

Mode ParseMode(const char* text);

}  // namespace autoboot::cloak
