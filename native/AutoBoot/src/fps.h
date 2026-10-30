#pragma once
#include <windows.h>

#include "games.h"

namespace autoboot {

// Frame rate unlock ([fps] section of dscboot.ini, written by the launcher's frame rate cap
// setting). Off, or cap = 60, leaves every game exactly as shipped.
//
//  - DSR and DS2 SotFS: loads zofrea1's MIT unlocks (DS1-FPS-Unlock-PTDE-Remastered v1.9.0,
//    DS2-FPS-Unlock-Vanilla-Scholar v1.2.0), built from source as dsc-fps-dsr/ds2-<hash>.dll
//    next to this DLL with their INI (DSR-FPS-Unlock.ini / DS2-FPS-Unlock.ini) beside them.
//    They carry the physics, ladder, jump, durability, cloth and timer fixes for those games.
//  - DS3: writes the cap into SprjFlipper's debug frame rate (SprjFlipper +0x354 float, +0x358
//    use flag) and scales the sprint "stuck" check that slows running above ~82 FPS. Method
//    from 0dm/DS3DebugFPS (Apache-2.0, see native/AutoBoot/vendor/fps/NOTICE).
namespace fps {

bool Enabled();
// Starts the unlock for the game; returns at once (DS3 work runs on its own thread).
void Start(GameId game);

}  // namespace fps
}  // namespace autoboot
