#pragma once
#include <windows.h>

namespace autoboot {

// The in-game Collection overlay: a toast when the player rests at a bonfire, and a panel
// (F1, or "Open launcher" in the game's start menu on a pad) to travel to any discovered bonfire in the three games
// or open the launcher. Drawn with Dear ImGui from a D3D11 Present hook. Design and evidence:
// docs/research/overlay.md.
namespace overlay {

// [overlay] enabled = 1 in dscboot.ini. The launcher writes it only for games it started.
bool Enabled();

// Thread entry, started from DllMain. Returns at once when the overlay is disabled.
DWORD WINAPI Run(LPVOID);

// For the casts self-test: the player reached the world once, the game window (null until the
// Present hook ran), and closing the panel.
bool InWorld();
HWND GameWindow();
void ClosePanel();
// [test] after_world taps' REAL_<key> (dllmain.cpp), DSR only: one real key event (SendInput with the scan code), sent
// only while DSR's window is the real foreground and nobody is at the PC (keyboard, mouse or controller), waiting up to
// 40 s for that. False: not sent (another game, or the gate stayed shut).
bool RealKeyForTest(WORD vk, DWORD holdMs);

}  // namespace overlay
}  // namespace autoboot
