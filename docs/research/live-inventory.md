# Live inventory: where each game keeps what the player carries

Michael, 2026-12-01: "Make sure the players items, Inventory, Launcher etc all update in real time." Stage 1: the
running game streams its held inventory and its own box to the launcher on every change (dscboot `inv_live.cpp`,
pipe lines `inv_begin` / `inv` / `inv_end`, launcher `Core/Saves/LiveInventory.cs`, `Overlay/LiveInventoryAssembler.cs`).

Found by read-only memory reads of the running games on copied saves whose boxes already held items
(`scratch\bbox\verify\<game>\after.sl2`), 2026-12-01; the records were matched against `dsc show` of the same saves.
In every game the memory records have the save's own record format.

## DSR (PlayerGameData = [[GameDataMan]+0x10], GameDataMan exe+0x1c8a530 on the current build)

- Held: EquipInventoryData at PGD+0x280. [+0x130] = 2048 entries in all, [+0x140] = 64 (the key-item part),
  [+0x150] / [+0x158] the entries (both the same array on the real game), 0x1c bytes each: type, id, qty, order,
  exists, durability, unk (the save's held record at P+0x35C). Empty: type = id = 0xFFFFFFFF, exists 0.
  [+0x160] = 77 and [+0x164] = 7 were the non-key and key counts, [+0x180] = 142 the high-water (as the save).
- Bottomless Box: the object at [PGD+0x560] (vtable, then) 2048 records of 0x20 from +0x10: typed id, order,
  u16 qty, u16 in use, durability, held +24 (the save's box record at P+0xE490). Empty: typed 0xFFFFFFFF. The last
  used index at +0x10010 (the save's high-water). Plato's box read Shortsword (0x00030D40) and Firebomb x2 (0x40000124).

## DS3 (PlayerGameData = [[GameDataMan]+0x10], GameDataMan exe+0x47572b8)

- Held: the inventory object at PGD+0x3D0. Storage box: the object at [PGD+0x7B0] (same class). Each: +0x10 = 0x800,
  +0x14 = 0x780, three lists of 0x10-byte records (gaitem handle, typed id, qty, index: the save's) at [+0x18]
  (0x780), [+0x28] (0x80, key items), [+0x38] (0x80); the normal list's used count at +0x20 (45 held, 1 stored).
  Empty: `00000000 FFFFFFFF 00000000 xxxxxxxx`. MWP's storage read Broadsword (0x001ED2A0) only.

## DS2 (lists = [[[GameManagerImp]+0xa8]+0x10]+0x10, GameManagerImp exe+0x16148f0)

- The bag [lists+0x10] (0xF00 entries, its +0x10 = free count) and the key items [lists+0x18] (0x100, slots
  0xF00..; gestures and keys); [lists+0x20] a third list (empty). Entries of 0x28 at list + (slot + 1) * 0x28:
  +0x14 id, +0x18 id again, +0x1c u16 slot, +0x1e kind (0 weapon, 1 shield, 2-5 head/chest/arms/legs, 7 ring,
  8 goods, 0x0a gesture), **+0x1f flags: 0x04 = in the Item box** (both boxed items of ACHILLES, Demon's Great Hammer
  and one Homeward Bone, had it; nothing else did), +0x20 goods quantity (low u16) or f32 durability, +0x24 upgrade
  (exe+0x36320 reads this byte for kinds 0-5; 0xFF on the +0 items read, taken as 0), +0x25 infusion (unverified:
  0 on every item read). Empty: id 0.

## Not covered yet

- DS2 infusion byte and a non-zero upgrade were not seen in memory (no upgraded item on the character read).
- Stage 2 (launcher edits applied in game) is not built: while a game runs, launcher box moves are refused
  ("Changes wait for <game> to close").

## Stage 2: launcher box moves inside the running game (dscboot `inv_apply.cpp`)

Pipe `box_put` / `box_take <game> <seq> <type> <id> <qty>`, answered `inv_apply <seq> ok | fail <why>`; the launcher
(OverlayHost.MoveBoxAsync) then waits for the next inventory batch. Run on the game's render thread, each through the
game's own box menu code (a direct record write showed in memory but not in the games' menus):

- DSR: Bottomless Box deposit(box, inventory, bag index, qty) exe+0x768100 / withdraw(box, inventory, box index, qty)
  exe+0x768220 (found by reading the exe next to the box's +0x10010 high-water writes).
- DS3: Move(position, src inventory, dst inventory, qty, merge) exe+0x58d7a0; position = 0x80 + place in the normal list;
  merge = the game's "stacks" check exe+0x63fa70 for a take, 0 for a store. Its return value is not the result: the
  source record is checked after the call. Found live with `[trace] box = 1` (write breakpoints on the storage list).
- DS2: Move(bag object, slot, qty) exe+0x1b3760, toggles the entry between bag and Item box (splits / merges stacks).
  Found live the same way; flipping the +0x1f flag alone was not seen by the Item box menu.

Played on copied saves 2026-12-01: DSR Alluring Skull x4 in, Shortsword out; DS3 Throwing Knife x8 in, Broadsword out and
in; DS2 Rusted Coin in, Demon's Great Hammer out. Each game's own box menu showed the move. Equipped and key items are
refused. DS3 Auto-refill (a rest) still returns boxed consumables to the bag, as in the game.
