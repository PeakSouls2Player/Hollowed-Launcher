#pragma once
#include <windows.h>

#include <string>
#include <vector>

#include "games.h"

namespace autoboot {

// What the player carries right now, read from the game's memory and sent to the launcher whenever it changes
// (Michael, 2026-12-01: "Make sure the players items, Inventory, Launcher etc all update in real time"). Held items and
// the game's own box (DSR Bottomless Box, DS2 Item box, DS3 Storage box), as records "list:type:id:qty:extra"
// (inv_live_model.h), in chunked lines: inv_begin / inv ... / inv_end. The launcher reads them with the save readers'
// rules (Core Saves/LiveInventory.cs). Where each game keeps them: docs/research/live-inventory.md.
// [inv_live] enabled = 1 (default) in dscboot.ini.
namespace inv_live {

// Called from the overlay thread's loop. Reads at most every 500 ms while the player is in the world and returns true
// with the lines to send when the inventory differs from the last one sent (or after Resend()).
bool Poll(GameId game, ULONGLONG now, bool playerLoaded, std::vector<std::vector<std::string>>& lines);

// The next Poll sends what it reads even when unchanged (a new launcher connection).
void Resend();

}  // namespace inv_live
}  // namespace autoboot
