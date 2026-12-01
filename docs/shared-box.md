# Shared Bottomless Box

Michael, 2026-11-18: "a master bottomless box shared between all games, accessible via the launcher and the overlay".

## What it is

One box for the one character. An entry of the master character (`character.json`) with `inBox: true` is carried in
every game but is never written into a held inventory: `Migrator.Plan` leaves it out of every slot. Taking it out
(`inBox` false) puts it back in the bag of every game from the next launch. Code: `Core/Migration/SharedBox.cs`,
`Launcher.Model/Inventory/SharedBoxService.cs`, page `Launcher/UI/Inventory/InventoryBrowser.Box.cs`.

## Launcher and overlay

Character > Inventory has a `Bag | Bottomless Box` switch above the categories. A bag item has **Put in box** (a stack
can move in part), a boxed one **Take out**. Pad: Y focuses the button when the item has no Equip. The overlay shows the
same page over a running game. Hidden in Classic play (each game keeps its own character). Screenshot hook:
`DSC_INV_BOX=1` opens on the box.

**Side by side** (Michael 2026-12-01): a "Side by side" switch under Bag | Bottomless Box (kept in ui.json,
`InventorySideBySide`) puts the bag's grid on the left (the rail's categories and counts are the bag's) and the box's on
the right with its own category picker and count. Drag a tile onto the other grid to move it: the same rules as the card
(`Launcher.Model/Inventory/BoxDrag.cs`): world-bound and non-shared items are refused with a note over the grids,
nothing moves while a cut-short write is pending, an equipped item comes off, a stack asks how many on the card's
quantity row (all of it to start with; Enter or A moves), Shift+drop moves a whole stack. Over a running game (the live
Equipment view) drags are off with a note; the card's buttons still work. Pad and keys: left/right at a grid's edge cross
to the other grid, Y moves the item. If the page has too little room for two grids (about three tiles each) it keeps the
single view. Code: `UI/Inventory/InventoryBrowser.Split.cs`. Screenshot hooks: `DSC_INV_SPLIT=1`, and
`DSC_DRAGS=seconds:x1,y1>x2,y2[:shift][:hold]` drags with the mouse in a screenshot run. Tests: `BoxDragTests`.

## How a move survives the next launch

A move changes only `character.json`, without a revision bump, under the store's lock:

1. The launch first reads the played slot back. The boxed entry is still in that slot's bag and is matched there as
   usual, so nothing is lost or doubled; its `inBox` flag is kept.
2. The plan then writes the slot without it.

A partial stack move splits the entry and gives the new entry its share of every link's written snapshot (written items
first, then held-back units), so the read-back sees the slot unchanged. Stacks whose items count several standard units
in a game (Twin Humanities) only move whole.

Equipped: putting an item in the box takes it off the master's loadout. If the slot still wears it at the next
read-back, the move wins when it is newer than the slot's last sync (`BoxedUtc > link.LastSyncUtc`); otherwise the
game's choice wins and the item comes back out. Pickups of a boxed item's kind go to the bag, never into the box.
Moves are refused while a cut-short save write is pending (finishing or undoing it replaces `character.json`).

## Each game's own box is the shared box

`SharedBox.NativeBox(game)` is true for all three games. When a master is written into a slot the plan sets
`WritePlan.ReplaceStorage`, and the game's storage box becomes exactly the plan's `PlannedItem.InStorage` items: the
master's boxed entries (those that exist in that game) plus the slot's own box items that were there before the
master (kept in `GameVault.Storage` and matched back on read-back, never added to the master). `WrittenItem.InBox`
records where each item was written, so an item moved between bag and box in game reads back as a box move
(`InBox`, `BoxedUtc`) instead of a loss and a pickup. The box is capped at each game's capacity (DSR 2048, DS3 the
common cap); what does not fit stays in the master's box and is not written.

Formats (decoded from in-game deposits on copies, 2026-11-18):

- DSR: a separate array of 2048 x 32-byte records at P+0xE490: typed id, order, u16 quantity, u16 1, durability,
  the held record's last u32. Empty record `FFFFFFFF FFFFFFFF 00000000 FFFFFFFF` + 16 zero bytes. High-water u32 at
  P+0x1E490.
- DS2: the same 3840-record main list as the bag; record byte +5 == 1 means in the box. A split stack is two records.
- DS3: `Ds3SlotLayout.Storage`, same shape as the held list: count, 0x780 records (handle, typed id, quantity,
  index), last index at +0x880C = 0x80 + last position. Weapons and armour need gaitem entries. The boxed part of a
  stack that is also held shares the held record's goods handle and copies its index (as the game writes it).

In-game check on copies (2026-12-01): DSR, DS2 and DS3 show the written box items with the right icons and counts,
items move in and out in game, and the saves read back as played. DS3 caveat, game behaviour: with the storage box's
Auto-refill ON, resting at a bonfire moves boxed consumables back into the bag up to the held cap. The game's own
deposits do the same (3 Throwing Knives stored in the box menu were back in the bag at the next rest), so a boxed
DS3 stack only stays in the box with Auto-refill OFF; the next read-back then sees it in the bag.

Tests: `NativeBoxWriterTests` (every slot of the real saves written with its own bag and box, then a weapon and part
of a stack moved in and out), `NativeBoxMigrationTests` (put, take out, the slot's own box, import).
