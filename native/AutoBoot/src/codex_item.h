#pragma once
#include <windows.h>

#include "games.h"

namespace autoboot {

// "View in Codex" for the item highlighted in DS3's Inventory and in an Equipment list (codex_link.h, Kind::Item).
// The item menu is the live GaitemInventoryMenu@AppMenu / GaitemSelectMenu@AppMenu object launcher_entry watches as a
// child page; from it, as the game reads it to draw the item's name (codex-links run3 item-id-findings.md, 1.15.x):
//   dialog = [menu+0x2080]              ItemSelectDialog@AppMenu
//   index  = int [dialog+0x144]         the cursor; count = int [dialog+0x140]
//   list   = [dialog+0x6c8]; entries [list+0x10] .. [list+0x18], 0xB0 bytes each
//   id     = u32 [entry+0x3c]           category in the top nibble (0 weapon, 1 armor, 2 ring, 4 goods), 0x?FFFFFFF empty
// Every read is fault-free and the count must match the entries, so a menu that is closing offers nothing.
namespace codexitem {

// Render thread, every frame in the world: offers the highlighted item while an item menu runs.
void Tick(GameId game, ULONGLONG now);

}  // namespace codexitem
}  // namespace autoboot
