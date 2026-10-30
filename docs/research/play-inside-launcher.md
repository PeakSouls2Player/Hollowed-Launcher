# Play inside the launcher

Ask (Michael, 2026-10-30): run the games inside the launcher so they never visibly leave it; the launcher owns the
screen so it can cover every loading screen with its own; a fullscreen launcher over a fullscreen game "keeps bugging
out". View + Menu (Select + Start) on the pad slides the launcher into frame; backing out returns to the game. The
game must never pause (no pausing is core to the series, and multiplayer).

## Options weighed

| Approach | Input | Fullscreen | Performance | Overlay / pad | Verdict |
|---|---|---|---|---|---|
| Launcher window on top of the game (always-on-top borderless, what F1 did) | two windows trade the foreground | two fullscreen windows fight (minimise/restore, z-order, focus) | fine | works, but the hand-offs are the bugs Michael sees | replaced |
| **Adopt the game window as a child of the launcher (SetParent)** | game keeps the keyboard focus inside the launcher's window; the DLL makes it still see itself as the foreground app | one top-level window, borderless fullscreen; the game must be windowed/borderless (no exclusive) | the game presents into its own child window; DWM composes it (no independent flip, about the same as borderless windowed) | the overlay parks the game and the launcher's pages slide in over a live picture of it | **chosen** |
| Capture the game's frames into the launcher (shared texture, input forwarded) | every input forwarded by hand | one window | an extra copy per frame, a frame of latency | full control | too costly and fragile |

## How it works

- Launcher (`UI/LauncherRoot.Embed.cs`, `Core/Launch/GameWindowHost.cs`): on Travel it goes borderless fullscreen
  and polls for the new game process's main window (50 ms). It strips the frame, sets `WS_CHILD`, `SetParent`s it into
  its own window (which gets `WS_CLIPCHILDREN`) and parks it outside its client area, under the curtain. At dscboot's
  `STAGE world` (just before the cloak ends) or when the launch finishes, it fits the game into the window, gives it the
  keyboard (`SetFocus` with attached input, plus `WM_ACTIVATEAPP`/`WM_ACTIVATE`), mutes itself and stops rendering
  (`RenderingServer.RenderLoopEnabled = false`), and swallows all its own input.
- DLL (`native/AutoBoot/src/embed.cpp`, `[embed] enabled = 1`): hooks `GetForegroundWindow`/`GetActiveWindow` so they
  return the game window while the launcher's keyboard focus is inside it. The boot's own focus checks and the game see
  a focused game. `cloak::BringToFront` is a no-op and alpha hiding is skipped for an adopted window;
  `overlay::MakeBorderless` leaves an adopted window alone.
- Overlay: `pad_button` takes a chord (`BACK+START`, the new default) that opens anywhere in the world; a single
  button keeps the seated-only rule. With the launcher up over an adopted game the Present hook copies the back buffer
  about 15 times a second through a staging texture read a round later (no stall), downscaled to 640 wide, into the
  file mapping `Local\DSCollection.GameFrame`; the launcher shows it behind its pages under a 55 % veil. The game keeps
  running throughout.
- Travel between games: the old game closes, its window goes, the next boot's window is adopted under the curtain.

## Unverified (needs real runs)

- Whether DS3/DS2/DSR keep advancing while parked off the client area (DXGI may call it occluded, as with the cloak).
- Whether the games read the keyboard/mouse (raw input, dinput) correctly as a child window; XInput is unaffected.
- The games' reaction to the client size change on Show (swap chain scaling or ResizeBuffers).
- NVIDIA Smooth Motion with a child-window swap chain.
