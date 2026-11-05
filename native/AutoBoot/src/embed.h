#pragma once
#include <windows.h>

#include <cstdint>

namespace autoboot {

// "Play inside the launcher" ([embed] enabled = 1): the launcher adopts the game's window as a
// child of its own fullscreen window (SetParent), so the game never shows as a window of its
// own and the launcher can cover every boot and loading screen. The game itself is not told: it
// keeps its swap chain and message loop. What this module does on the game's side:
//  - GetForegroundWindow / GetActiveWindow answer with the game's window while the keyboard
//    focus is inside it, so the game (and the boot's own focus checks) still see themselves as
//    the foreground app. With the launcher's pages up they answer as usual.
//  - Publishes a live picture of the game (LiveFrame) while the launcher is up over it,
//    so the launcher can show the running game behind its pages. The game never pauses.
namespace embed {

bool Enabled();

// Installs the focus hooks. Safe to call once from the boot thread; does nothing when off.
void Start();

// The boot's hold (any boot, embed or not): while on, GetForegroundWindow and GetActiveWindow answer
// with the game's main window whenever the real one is not ours, so the game reads the boot's pad
// presses without the real foreground (real DS3 run 2026-11-02: the launcher or another app kept
// it, "could not take the foreground" for 2 minutes, the boot timed out). Off at the boot's end.
void HoldFocusForBoot(bool on);

// The real foreground window, past the hooks: whether keys typed now would reach us.
HWND RealForegroundWindow();

// The boot, while the real foreground is another program's: tells the game's own main window it is the active app
// (WM_ACTIVATEAPP), which is what DS3 reads the pad by (real run 2026-11-03: the focus hold alone left
// 116 presses unread for 51 s until Windows let the window come to the front). Nothing is sent to other programs.
// Never WM_ACTIVATE: the game passes it to DefWindowProc, which sets the keyboard focus, and a process allowed to takes
// the real foreground that way (2026-11-04: test hosts took it from Chrome twice). DS2, the one game that reads
// WM_ACTIVATE, has its active byte held directly instead (dllmain.cpp).
void NudgeActiveForBoot();
// DSR's way in (it reads WM_ACTIVATE, as DS2 does, and acts on no pad or key in the world until it has had one):
// sends `game` WM_ACTIVATE (WA_ACTIVE) and WM_SETFOCUS, and while they are handled DefWindowProc returns 0 for them on
// that window, so its focus-setting never runs and nothing can take the real foreground (the 2026-11-04 test hosts took
// it through DefWindowProc). Only a visible window of this process; logs `why` the first few times. DSR 2026-11-05:
// START and Esc read 30 and 10 times a press and not acted on, every time after adoption; the title screen took the
// boot's presses. 11-03, when the boot still sent WM_ACTIVATE (before 0911324): 31/31.
bool ActivateQuietly(HWND game, const char* why);
// What the last quiet activation saw: messages the game's DefWindowProc got and returned 0 for (0: it handled them
// without DefWindowProc).
unsigned long QuietDefWindowProcSkips();
// The game's main window as the boot sees it: the largest top-level window of this process.
HWND GameWindow();

// The game's window when the launcher has adopted it (its parent belongs to another process),
// else null. IsEmbedded(hwnd): that window is one of ours and adopted.
HWND Embedded();
bool IsEmbedded(HWND hwnd);

// The keyboard focus of the launcher's window is the adopted game window (or inside it).
bool FocusInGame();

// The launcher's way since 2026-10-30 run 1 (a child window showed white: its DX11 presents never
// reached the screen under the launcher's own swap chain): the game window stays top-level but is
// OWNED by the launcher's window. Owned windows sit above their owner, have no taskbar button of
// their own and go with it; the game composes as any top-level window.
// OwnedHere: hwnd has an owner in this process (a game dialog or tool window, not the main window).
bool OwnedHere(HWND hwnd);
// Adopted: owned by, or a child of, a window of another process (the launcher).
bool Adopted(HWND hwnd);
// While the launcher's pages are up over the game: the game's window is cloaked (it keeps
// running and rendering, as in the hidden boot), so the launcher underneath shows.
void Park(HWND hwnd, bool parked);

// At the end of the hidden boot, before the game is shown: the launcher adopts the window only
// now (adopting it earlier undid DS2's transparent hiding), so wait for that, at most timeoutMs.
// Logs "embed: waiting for the launcher" first, which the launcher's attach test also reads.
void WaitForLauncher(DWORD timeoutMs);

// The live picture for the launcher, written to the file mapping Local\DSCollection.GameFrame:
// a 32-byte header {uint32 magic 'DSCF', uint32 seq, uint32 width, uint32 height, uint32 stride,
// uint32 pid, uint32 format, reserved} then rows of pixels. format 1: RGBA (the launcher uploads
// it as is), 0: BGRA (older DLLs). Full resolution up to kLiveMaxWidth wide; a wider picture is
// halved with a 2x2 box filter, never point-sampled.
constexpr int kLiveMaxWidth = 3840;
constexpr int kLiveMaxHeight = 2400;
// The overlay's Present hook asks this at most every frame; true about 15 times a second while
// the launcher is up over an adopted game.
bool LiveFrameWanted();
void SetLiveFrameWanted(bool on);
// Full-size rows from the back buffer (stride in bytes): BGRA, or RGBA with rgba set.
void PublishLiveFrame(const uint8_t* pixels, int width, int height, int stride, bool rgba);

}  // namespace embed
}  // namespace autoboot
