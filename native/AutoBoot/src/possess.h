#pragma once
#include <windows.h>

#include "games.h"

namespace autoboot {

// Boss Mode possession ([boss] section of dscboot.ini; DS3 only; arena sessions and test kits only, never written for a
// playthrough). Uses DS3's own debug "switch control player" call (FromSoftware's NPC control: the pad drives the NPC
// through NpcParam's dbgBehavior button table, the same path their debug menu uses). Method and patterns from The Grand
// Archives' DS3 cheat table (Npc Control, Apply Effect, Targeted Entity Info).
//
//  [boss]
//  enabled = 1          ; nothing of this runs without it
//  test_keys = 1        ; PoC hotkeys: F7 possess the boss you last targeted, F8 give control back, F9 log the target
//  hp = 2000            ; the possessed boss's HP (arena sheet), 0 = leave as is
namespace possess {

bool Enabled();
// Starts the possession thread for DS3; returns at once. Does nothing for other games or when [boss] enabled is off.
void Start(GameId game);

}  // namespace possess
}  // namespace autoboot
