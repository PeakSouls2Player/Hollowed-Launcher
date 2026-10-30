# Play inside the launcher

Ask (Michael, 2026-10-30): run the games inside the launcher so they never visibly leave it; the launcher owns the
screen so it can cover every loading screen with its own; a fullscreen launcher over a fullscreen game "keeps bugging
out". View + Menu (Select + Start) on the pad slides the launcher into frame (2026-10-30 later: the chord is gone; on a pad it is
"Open launcher", L3, beside the game's own start menu, see launcher-entry.md); backing out returns to the game. The
game must never pause (no pausing is core to the series, and multiplayer).

## Options weighed

| Approach | Input | Fullscreen | Performance | Overlay / pad | Verdict |
|---|---|---|---|---|---|
| Launcher window on top of the game (always-on-top borderless, what F1 did) | two windows trade the foreground | two fullscreen windows fight (minimise/restore, z-order, focus) | fine | works, but the hand-offs are the bugs Michael sees | replaced |
| Adopt the game window as a child of the launcher (SetParent) | the child needs an explicit SetFocus; hooks keep it "foreground" | one top-level window | **failed on the real DS3 (run 1): the game area is solid white**, its DX11 presents never reach the screen under the launcher's own swap chain | worked | dropped |
| **Adopt the game window as an owned window of the launcher (owner link)** | game keeps the keyboard focus inside the launcher's window; the DLL makes it still see itself as the foreground app | one top-level window, borderless fullscreen; the game must be windowed/borderless (no exclusive) | the game presents into its own child window; DWM composes it (no independent flip, about the same as borderless windowed) | the overlay parks the game and the launcher's pages slide in over a live picture of it | **chosen** |
| Capture the game's frames into the launcher (shared texture, input forwarded) | every input forwarded by hand | one window | an extra copy per frame, a frame of latency | full control | too costly and fragile |

## How it works

- Launcher (`UI/LauncherRoot.Embed.cs`, `Core/Launch/GameWindowHost.cs`): on Travel it goes borderless fullscreen
  and polls for the new game process's main window (50 ms). It strips the frame, makes its own window the game's
  owner (`GWLP_HWNDPARENT`) and fits the game over its client area while dscboot keeps it cloaked under the curtain.
  An owned window always sits above its owner, has no taskbar button and minimises/closes with it, so the game reads
  as part of the launcher while composing like any top-level window. At dscboot's `STAGE world` or when the launch
  finishes it gives the game the foreground, mutes itself, stops rendering (`RenderingServer.RenderLoopEnabled =
  false`) and swallows its own input. Before the launcher closes it lets the game go (an owned window dies with its
  owner).
- DLL (`native/AutoBoot/src/embed.cpp`, `[embed] enabled = 1`): hooks `GetForegroundWindow`/`GetActiveWindow` so they
  return the game window while the launcher's keyboard focus is inside it. The boot's own focus checks and the game see
  a focused game. `cloak::BringToFront` is a no-op and alpha hiding is skipped for an adopted window;
  `overlay::MakeBorderless` leaves an adopted window alone.
- With the launcher's pages up, dscboot cloaks its own window (`embed::Park`, DWM cloak as in the hidden boot) and
  uncloaks it on "closed", which the launcher sends at the end of its slide-out.
- Overlay: F1 opens anywhere in the world; on a pad, L3 while the game's start menu is up (launcher-entry.md; the
  `pad_button` chord was removed). With the launcher up over an adopted game the Present hook copies the back buffer
  about 15 times a second through a staging texture read a round later (no stall), at the game's own resolution (RGBA, 2x2 box-halved only past 3840 wide), into the
  file mapping `Local\DSCollection.GameFrame`; the launcher shows it behind its pages under a plain 55 % dark tint (no blur or pixelation). The game keeps
  running throughout.
- Travel between games: the old game closes, its window goes, the next boot's window is adopted under the curtain.

## Real runs

- Run 1 (2026-10-30, DS3 1.15.2, child window): hidden boot ok 21.7 s inside the launcher, no top-level DS3 window,
  F1 toggled; picture solid white (Desktop Duplication too), keyboard only after an explicit SetFocus, Home's 3D hub
  covered the live picture. Led to the owned window.

## Unverified (needs real runs)

- The owned window: picture, keyboard/mouse, the live picture under the cloak.
- The games' reaction to the client size change on Show (swap chain scaling or ResizeBuffers).
- NVIDIA Smooth Motion with a child-window swap chain.
