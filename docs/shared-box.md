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

## Each game's own box (not done yet)

`SharedBox.NativeBox(game)` is false for all three games: the writers do not fill the games' storage boxes yet.

- DS3: the storage list is located (`Ds3SlotLayout.Storage`, er-save-manager), but no stored item has been decoded
  from a real save, and the writer refuses a slot whose box is not empty.
- DSR, DS2: the box is not located in the save. None of Michael's saves holds anything in a box (checked 2026-11-18).
  The DS2 box shares the 3840-record main list with the bag (inventory-caps research), so it is probably a flag on the
  record. Needs one in-game deposit and a save diff per game.

Known gap until then: an item put in a game's own box in game is read back as gone, so it leaves the master.
