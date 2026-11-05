#pragma once
#include <windows.h>

#include "games.h"

namespace autoboot {

// "View in Codex" for the item highlighted in DS3's Inventory and in an Equipment list (codex_link.h, Kind::Item).
// The item menu is the live GaitemInventoryMenu@AppMenu / GaitemSelectMenu@AppMenu (or its derived
// GaitemBaseChangeDstSelectMenu@AppMenu) object launcher_entry watches as a child page, the instance called most
// recently; from it, as the game reads it to draw the item's name (codex-links run3 item-id-findings.md, 1.15.x):
//   dialog = [menu+0x2080]              ItemSelectDialog@AppMenu
//   index  = int [dialog+0x144]         the cursor; count = int [dialog+0x140]
//   list   = [dialog+0x6c8]; entries [list+0x10] .. [list+0x18], 0xB0 bytes each
//   id     = u32 [entry+0x3c]           category in the top nibble (0 weapon, 1 armor, 2 ring, 4 goods), 0x?FFFFFFF empty
// Every read is fault-free and the cursor must lie inside both the count and the entries, so a menu that is closing
// offers nothing. When an open page offers nothing, the log says which step failed.
//
// DSR (static analysis after codex-links run 10, whose ItemName hook saw no per-row lookups): the highlighted row is
// read as the game's own Equipment list reader (exe+0x635f6c) and Inventory's item menu (exe+0x6aae99) read it, from
// the live FrpgMenuDlgInventory / FrpgMenuDlgEquipList / FrpgMenuDlgEquipListCommon (NS_FRPG; Inventory derives from
// EquipList):
//   row    = int [list+0x214] + int [list+0x21c]      first row shown + cursor
//   slot   = int [[list+0x270]+8][row]; index = int [[list+0x268]+8][slot] (rows end at [[list+0x268]+0x10]; < 0 empty)
//   inv    = [[GameDataMan]+0x10]+0x280 (GameDataMan by pattern; read through exe+0x638910): count +0x130,
//            entries of 0x1c bytes at [inv+0x150] for index < [inv+0x140], else at [inv+0x158]
//   id     = [entry+0] | [entry+4]                    category in the top nibble as above
// Each change of row or id is logged, and why an open list offers nothing.
namespace codexitem {

// Render thread, every frame in the world: offers the highlighted item while an item menu runs.
void Tick(GameId game, ULONGLONG now);

}  // namespace codexitem
}  // namespace autoboot
