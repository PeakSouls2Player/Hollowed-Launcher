#pragma once
#include <windows.h>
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

// The boot only (dllmain.cpp), while the game may not have the foreground: its DirectInput keyboard is acquired and
// read successfully whatever has the foreground, and sees the key set by SetBootKey held (0: none). DS2 sets its
// keyboard to DISCL_FOREGROUND and drops the device on any read error, so without this it sees no key at all.
void SetBootKeys(bool on);
void SetBootKey(WORD vk);
// The game's keyboard reads during the boot: how many, how many DirectInput failed, how many carried the boot's key.
void BootStats(unsigned long& reads, unsigned long& failed, unsigned long& keyed);
// The game's DirectInput joystick reads (DIJOYSTATE / DIJOYSTATE2) and how many carried a fake pad press (input.h).
void JoystickStats(unsigned long& reads, unsigned long& faked);
// The game's buffered DirectInput reads (GetDeviceData, any device): calls, and the events they returned.
void BufferedStats(unsigned long& calls, unsigned long& events);

}  // namespace gamegate
}  // namespace autoboot
