#pragma once
#include "games.h"

namespace autoboot {

// The game's own HUD (health bars, soul counter, equipment panel), hidden while photo mode is on.
//
// DS2 SotFS: the in-game frontend (FeOperatorFrontend, vtable +0x20 the per-frame update, found by AOB) fades its HUD
// scenes out with their own hide animation while the byte at +0x08 is set, the path the game's HUD auto-hide takes;
// the hook sets it for the update and puts the game's value back after it. docs/research/photo-freecam.md, F16..F18.
// DSR: the player gauge dialog's update reads the game's HUD option into the dialog's visible flag; the hook hides it
// for that read only. DS3: the HUD option byte itself is off while photo mode is on and put back after. H1..H6.
namespace gamehud {

// Checks the build and hooks what the game needs. Safe to call again; false (and logged) where it is not found.
bool Install(GameId game);
bool Available();

void SetHidden(bool hidden);

}  // namespace gamehud
}  // namespace autoboot
