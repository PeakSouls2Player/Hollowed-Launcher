# Frame rate unlock (DSR, DS2 SotFS, DS3)

Ask (Michael, 2026-10-30): uncap the frame rate in all three games, as a launcher setting, without breaking
anything. Setting: Settings > Display > Frame rate cap: 60 (as shipped) / 120 / 144 / 165 / 240, default 120.
It goes to dscboot.ini [fps] (FpsSettings) and dscboot.dll applies it at boot (src/fps.cpp).

## Why not just remove the cap

All three engines step parts of gameplay once per frame and were tuned for 60 FPS:

| Game | Known breakage when only the limiter is removed |
| --- | --- |
| DSR | Game runs fast; ladder slides overshoot / fall through, slope slides cancel, jumps short, sprint "graze" slowdown, lock-on snaps, HUD bars race, stamina tick, enemy script memory filling up and the game closing in crowded areas at 360 FPS (upstream 1.6.0 crash reports). |
| DS2 SotFS | Game speeds up above 60; hits counted again on later frames of a swing (durability drains faster), TAE events repeat (backstab effects several times), jumps do not leave the ground on downhills, guard break / jump attack input window shrinks, cloth too fast. |
| DS3 | The debug frame rate field gives real time, but sprinting slows above ~82 FPS (a stuck check tuned to 60). |

## What is used

- **DSR**: zofrea1/DS1-FPS-Unlock-PTDE-Remastered v1.9.0 (MIT). Fixes for all of the above (FixMoveDt and FixStepDown
  are the ladder ones), each on by default, plus BonfireFix. Supports only the 2022 Steam build (1.03.1); any other exe
  is refused and the game is left unchanged (log: DSR-FPS-Unlock.log next to dscboot).
- **DS2 SotFS**: zofrea1/DS2-FPS-Unlock-Vanilla-Scholar v1.2.0 (MIT): DurabilityFix, TaeEventFix, GroundSnapFix,
  ForwardAttackFix, ClothFix, PhysicsFPS = cap. Byte patterns decide; a miss logs and skips that patch. The launcher
  sets FPSLimitPoint = early (waits on the game thread, no Present wait), VSync = false, FixAspect = false.
  emoose's DS2FrameUnlimiter was ruled out: closed source, no-modification permissions, and its own page lists double
  durability hits and jump cancels at 120.
- **DS3**: 0dm/DS3DebugFPS method (Apache-2.0), re-implemented: SprjFlipper (found from its constructor
  `mov ecx,368h; call; mov [rip+slot],rax`, vtable inside the exe) +0x354 = cap (float), +0x358 = 1, re-written every
  2 s if the game resets it; the sprint stuck check `distance * 30 < 1` and its slowdown/recovery rates are redirected to
  frame-time-scaled values refreshed at the movement function's entry (MinHook). krob64/ds3fps confirms the same
  fields on 1.15.2.

The two zofrea1 DLLs are normally proxies (dinput8.dll / xinput1_3.dll) in the game folder. Here dscboot loads them
by LoadLibrary from %LOCALAPPDATA%\DSCollection\autoboot (nothing is written to the game folders). DSR's mouse
scaling needs the game's dinput8!DirectInput8Create import pointed at the unlock's export; dscboot patches that IAT
entry right after loading it (logged "DSR mouse scaling on/not hooked").

## Build

vendor/fps/build-fps.sh (llvm-mingw). MinGW clang accepts `__try/__except` but drops the handler, so
vendor/fps/seh_compat.h is force-included (setjmp + first vectored handler). Upstream sources are unchanged.

## Not covered / to check in game

- Online: these change game code in memory; zofrea1 warns of possible bans. Collection boots are offline.
- DS2 at a cap above PhysicsFPS: the launcher always sets PhysicsFPS = cap.
- Frames above 240 are not offered (upstream tests go to about 240; DS3 sprint fix clamps at 480).
- Each game's own vsync / exclusive fullscreen at 60 Hz still caps at 60: use borderless or turn vsync off in game.
