#pragma once
#include <windows.h>

#include <cstdint>
#include <vector>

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

// The whole item list of the open item menu, read the same way (the inventory search, inv_search.h). Render thread.
//   DS3   every entry of the dialog's list; cursor = the grid's index; columns = int [dialog+0x148] (5)
//   DSR   every row in the list's order; cursor = top + cursor row; columns 1
//   DS2   every cell of the Inventory grid; cursor = int [inv+0x20d8]; columns 0 (unknown: inv_search's setting)
// ids are the game's item ids (DS3 / DSR with the category in the top nibble; DS2 the ItemParam id), 0xFFFFFFFF for an
// empty cell; levels = the upgrade where the id does not carry it (DS2), else 0.
struct ItemList {
    uintptr_t menu = 0;          // the live menu object (a new one = a new list)
    const char* cls = nullptr;   // its class
    int cursor = -1;
    int columns = 1;
    int top = 0, cursorRow = 0;  // the first row shown (DS3, DSR) and the cursor's row on screen (DSR)
    int rowsShown = 0;           // rows shown at once (DS3, DSR)
    int count = 0;               // entries (rows / cells) in the list
    std::vector<uint32_t> ids;   // full reads only
    std::vector<int> levels;
};
// full = false: the menu, cursor, count and columns only (cheap enough for every frame).
bool ReadList(GameId game, ULONGLONG now, ItemList& out, bool full);

// Sets the open list's cursor on index, with the list's first row shown at top (-1: as it is; DSR: the index must then
// be on screen). A plain write of the game's own fields: the game redraws its cells only when it moves itself, so the
// search sets the cursor next to its target with the target one row off screen and lets one game step bring it in
// (inv_search.cpp JumpTick). Render thread, with the list just read. False when the list moved on or the write is
// outside it.
bool SetCursor(GameId game, const ItemList& list, int index, int top);

}  // namespace codexitem
}  // namespace autoboot
