#pragma once
#include <windows.h>
#include <string>
#include <vector>

namespace autoboot {

// Fake controller presses, delivered through the game's own XInput calls. Works without
// window focus and without a real pad: when no pad is plugged in, pad 0 reads as connected.
namespace xinput {

// Hooks XInputGetState (and the undocumented ordinal 100 XInputGetStateEx) in every XInput
// DLL the game has loaded. Safe to call repeatedly; returns the number of DLLs hooked so far.
int InstallHooks(std::string& log);
void RemoveHooks();

void SetFakeButtons(WORD buttons);  // 0 releases everything
// True once a real pad reported a button the launcher did not fake: the player took over.
bool RealButtonsSeen();

WORD ParseButton(const std::string& name);  // "A", "START", ... ; 0 when unknown

}  // namespace xinput

namespace keyboard {

// Sends a key press with SendInput (scan codes, which DirectInput games read), only while
// one of this process's windows is in the foreground. Returns false when it did not send.
bool Tap(WORD virtualKey, DWORD holdMs);
WORD ParseKey(const std::string& name);  // "RETURN", "E", "SPACE", ... ; 0 when unknown
bool GameHasFocus();

}  // namespace keyboard

}  // namespace autoboot
