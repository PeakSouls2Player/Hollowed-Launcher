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
// DSR (static analysis 2026-11-05, not yet seen live): ItemName(id) (exe+0x53b200, found by its category
// dispatch and its "?ItemName? ID: %d" fallback) takes the inventory id itself (category nibble as above) and is
// hooked; while FrpgMenuDlgInventory or an Equipment list (FrpgMenuDlgEquipItemList / WepList / ProList / ArrowList,
// NS_FRPG) runs, the id it looked up last is offered (the grids show icons; the name drawn is the cursor's). Each
// caller and id is logged once per menu; [codex_link] dsr_item_callers = <rva>,... keeps only those callers,
// dsr_item_hook = 0 turns it off.
namespace codexitem {

// Render thread, every frame in the world: offers the highlighted item while an item menu runs.
void Tick(GameId game, ULONGLONG now);

}  // namespace codexitem
}  // namespace autoboot
