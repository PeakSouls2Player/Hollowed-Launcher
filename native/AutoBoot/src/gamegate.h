#pragma once
#include <string>

namespace autoboot {

// Takes keyboard, mouse and cursor away from the game while the overlay panel is open, the way
// the Steam and Discord overlays do. The game reads keys and the mouse through DirectInput 8
// (keyboard) and raw input (mouse), and re-centres the cursor every frame; all are hooked here and pass through untouched
// while the gate is open. Calls made from dscboot.dll itself always see the real state.
namespace gamegate {

// Hooks DirectInput 8 device reads and user32's cursor and key-state calls. Safe to call
// again; returns false when nothing could be hooked. log gets one line per hook.
bool Install(std::string& log);

// true = the game sees no keys, no mouse buttons or movement (DirectInput, raw input or a
// frozen GetCursorPos), and cannot move or clip the cursor.
void SetClosed(bool closed);
bool Closed();

}  // namespace gamegate
}  // namespace autoboot
