# Dark Souls III save layout (DS30000.sl2)

How `DSCollection.Core.Games.Ds3.Ds3SaveReader` reads a DS3 PC save (game version 1.15.x, slot version 0x62).
The reader only reads. It never writes a save.

The layout was taken from open-source tools (listed under Sources) and then checked against Michael's two real saves,
`data/saves/DS30000.sl2` and `data/saves/BonfireCollection.sl2`. They were opened read-only and decrypted in a scratch
directory. Both files hold the same three characters at different times, so each check ran on 6 slots.
The saves were only ever opened for reading.

A 7th real slot was used as a control: er-save-manager's test fixture `tests/fixtures/DS3_slot0_sanitized.bin.zip`
(a fresh level-9 Knight "invtest" written by the game, Iudex Gundyr still alive). Every anchor resolves on it, and
`BossesDefeated` logic reads Iudex (14000800) as **clear** there, so the flag reader is not "set everywhere".

**Adversarial review (second agent, 2026-10-29).** Every verified row below was re-derived with an independent
Python walk that follows alfizari's offset chain (not this reader's), and all offsets agreed on all 6 slots. Changes made
by that review: NG+ is now read from both published locations and arbitrated with the cycle flags; `Deaths` is filled
from an **unverified candidate** field (see "NG+, play time, deaths"); an Estus warning was added; bounds checks were
added before the table/FACE reads; the boss-flag and upgrade warnings now cite the extra corroborating sources.

## How much to trust each row

| Label | Meaning |
|---|---|
| **verified** | The value read from Michael's saves agrees with an independent copy or with game facts. The "verified how" column says what was compared. |
| **consistent** | It agrees with the saves, but the saves only show a trivial value (for example NG+ = 0, or an empty storage box). |
| **source** | Comes from a source and was not tested on a real save, because the saves hold no such data. Code that uses it adds a `GameCharacter.Warnings` entry. |
| **unknown** | Not located. |

## Container

| Item | Value | Verified how |
|---|---|---|
| File | BND4 with 12 entries, `USER_DATA000`-`USER_DATA011` (names are UTF-16) | verified: SoulsFormats `BND4.Read` reads both files |
| Entry | `MD5(IV+ciphertext)[16]` + `IV[16]` + AES-128-CBC ciphertext, with the key from `SL2Decryptor.GetDS3SaveKey()` | verified: the MD5 matches on all 24 entries |
| Plaintext | Starts with a u32 length prefix (0xC0000 for a slot, 0x60000 for USER_DATA010). **Every offset below counts from the first byte of the plaintext, prefix included.** | verified |
| `USER_DATA000-009` | Character slots 0-9. Slot N is load-screen position N+1. `GameCharacter.Slot` = N. | verified: the names match the load screen directory |
| `USER_DATA010` | Load-screen directory | see below |
| `USER_DATA011` | Not used by the reader | - |

A never-used slot holds the length prefix and zeros (its bytes 0x04-0x5F are all zero).

## USER_DATA010: load-screen directory and slot occupancy

| Offset | Type | Meaning | Verified how |
|---|---|---|---|
| 0x0FE8 | i32 | Index of the slot loaded last, -1 for none | consistent (2 in DS30000, 0 in BonfireCollection); source: er-save-manager |
| 0x1098 | u8[10] | 1 = slot in use. A slot deleted on the load screen keeps its data but reads 0 here, so the reader uses this byte for occupancy. | verified: `01 01 01 00...` and slots 0-2 are the only non-blank slots |
| 0x10A2 + 0x22A*N | entry | Summary for slot N (554 bytes) | verified |
| entry+0x000 | UTF-16LE[17] | Name | verified: equals the slot name |
| entry+0x022 | u32 | Soul level | verified: equals the slot SL (9, 17, 9) |
| entry+0x026 | u32 | Play time in whole seconds | verified: equals the slot's ms/1000 (496877 ms -> 496). One BonfireCollection slot is 6 s behind its slot. |
| entry+0x02A | u32 | Soul memory | verified: equals the slot value (3288, 15380, 3152) |
| entry+0x03A | FACE block | Copy of the appearance block | source |
| entry+0x1AA | u32[22] | Copy of the 22 equipped item ids | verified: equal to the slot's id block in all 6 slots |
| entry+0x21E | u8 | Body type | source |
| entry+0x21F | u8 | Starting class, 0 Knight ... 9 Deprived | verified: 0 for both Knights and 2 for the Warrior, which matches their stats (see stats-ds3.md) |

## Character slot: header and section directory

| Offset | Type | Meaning | Verified how |
|---|---|---|---|
| 0x00 | u32 | Length prefix, 0xC0000 | verified |
| 0x04 | u32 | Slot version, 0x62 | verified (every slot); the reader notes any other value |
| 0x0B | u8 | Looks like the current map area (0x28 = m40 Cemetery, 0x1E = m30 High Wall) | unknown: not used. BonfireCollection shows 0x35 and 0x2F, which are not vanilla maps. |
| 0x0C | u32 | Play time in milliseconds | verified: `/1000` equals the directory seconds |
| 0x10-0x5F | (u32 offset, u32 size) pairs at 0x10, 0x18, 0x28, 0x30, 0x38, 0x40, 0x48, 0x50, 0x58 | Section directory. The pair at 0x20 is not a section. | verified: the pairs chain exactly as described in all 6 slots |

The directory chains as follows. 0x10 = player data (gaitem table through the end of the player game data). 0x18 starts at
the same offset. 0x18 is followed by 0x28 (0x8E bytes: position and map state), then 0x30 (8 bytes: `[u32 0][u32 NG+]`).
The 0x38 section starts where 0x10 ends, and 0x40, 0x48, 0x50 and 0x58 follow back to back.
`Ds3SlotLayout.Parse` rejects a slot whose directory does not chain.

## Character slot: anchors (variable-length data)

Nothing after the header sits at a fixed offset. The gaitem table grows by 52 bytes for each weapon or armour piece the
character owns, and a count-prefixed table sits between the held inventory and the storage box. Michael's three
characters put the player block at 0x10448, 0xD14C and 0x11558. The reader finds each part from the previous one and
checks every step:

1. **Section directory** (above): the pairs must chain.
2. **Gaitem table** starts at `dir[0x10].offset + 4` (0x70) and has 6144 entries. An unused, goods or ring entry is
   8 bytes, `[u32 handle][u32 item id]`. A weapon entry (handle 0x8xxxxxxx) or armour entry (0x9xxxxxxx) is 60 bytes:
   +8 durability, +0x10 u32 1, then 5 empty gem slots. Check: a used entry k has k in the low 16 bits of its handle.
   This held in all 6 slots, so a walk that drifts is caught at once.
3. **Player block** = the gaitem end (`G`). It is followed by the fixed-size held inventory at `G+0x318`.
4. **Storage box** count field = `table1 + 4 + 8*table1Count + 0x18C`, where `table1 = G + 0x318 + 0x8810 + 0x118`.
   Check: the "FACE" appearance block (`"FACE"`, u32 3, u32 size 0xF4) must end exactly at the storage count field.
   It does in all 6 slots, where table1Count is 0, 2 or 21. This anchor is my own; er-save-manager and alfizari do not use it.
5. **Gesture list** = storage count field + 0x8810. Check: 41 entries of `(u16 2*(k+1)+unlocked, u16 k)`. This
   self-describing pattern confirms the whole chain from the gaitem table onward (er-save-manager uses the same check).
6. **NG+**: the last u32 of directory section 0x30 (er-save-manager) **and** the u16 right after that section
   (alfizari, sl2-analyzer). See "NG+, play time, deaths". **Event flags** = directory section 0x38 + 4.
   Cross-check: alfizari's chain (region-id list after the gestures, `+0x92`, `+0xBCC`, `-0x12`) lands exactly
   111 bytes before `section 0x38 + 4` on all 6 slots, which is the constant its boss table assumes.
7. **Death-count candidate** = u32 at `section 0x38 offset - 0x11`, followed by u32 0xFFFFFFFF. **Unverified**.

## Player block (offsets from the gaitem end `G`)

The in-memory PlayerGameData starts at `G - 0x10`. SoulSplitter's `Attribute` enum gives Vigor at +0x44 and soul level at
+0x70, which is `G+0x34` and `G+0x60` in the save.

| Offset | Type | Meaning | Verified how |
|---|---|---|---|
| G+0x08 / 0x0C / 0x10 | u32 | HP, max HP, base max HP | verified: base 454 at VGR 12 and 681 at VGR 18 match the HP table in stats-ds3.md |
| G+0x14 / 0x18 / 0x1C | u32 | FP, max FP, base max FP | verified (stats-ds3.md) |
| G+0x24 / 0x28 / 0x2C | u32 | Stamina, max, base max | verified (stats-ds3.md) |
| G+0x34 | u32 x8 | Vigor, Attunement, Endurance, Strength, Dexterity, Intelligence, Faith, Luck | verified: the Knight equals the class table exactly; SL = sum - 89 |
| G+0x5C | u32 | Vitality | verified (Knight 15) |
| G+0x60 | u32 | Soul level | verified: equals the directory; equals sum - 89 |
| G+0x64 | u32 | Souls held | verified: Knight 3184 = 3000 (Iudex Gundyr) + 184 |
| G+0x68 | u32 | Soul memory | verified: equals the directory |
| G+0x78 | UTF-16LE[16] + nul | Name | verified: "MP", "MWP" equal the directory |
| G+0x9A | u8 | Body type | source (er-save-manager) |
| G+0x9E | u8 | Starting class | verified: equals directory +0x21F (0 / 2) |
| G+0x1F0 | u32[22] | Equip slots: inventory index (low 12 bits of the entry's index field), 0xFFFFFFFF = empty | verified: every used slot points at the held entry with the same id and handle (6 slots) |
| G+0x264 | u32[22] | Equipped item ids, type nibble cleared | verified: equal to the directory copy (6 slots) |
| G+0x2BC | u32[22] | Equipped handles | verified: equal to the handle of the referenced entry |
| G+0x318 | inventory | Held inventory, see below | verified |

Equip slot order: 0 L1, 1 R1, 2 L2, 3 R2, 4 L3, 5 R3, 6 arrow 1, 7 bolt 1, 8 arrow 2, 9 bolt 2, 10-11 unknown,
12 head, 13 chest, 14 hands, 15 legs, 16 unknown, 17-20 rings 1-4, 21 covenant.
Sources: er-save-manager (slot.py) and the TGA cheat table (in memory: Left Hand 1 +0x32C, Right Hand 1 +0x330 ...
Helmet +0x35C ... Ring 1-4 +0x370-0x37C, Covenant +0x380, the same order). sl2-analyzer (`sl2/ds3.py`
`DS3_EQUIP_D` = Vigor + 664 = `G+0x2CC`, head +0x20, rings +0x34, ammo +0x08, LH1 -0x10 / RH1 -0x0C, pinned by its
author's weapon-swap differential) gives exactly the same handle slots, so the order has three sources.
Verified on the Warrior: L1 Silver Eagle Kite Shield, R1 Battle Axe, slot 7 Standard Bolt (404000, a bolt in a bolt slot),
head Lothric Knight Helm, chest bare (901000), hands Lothric Knight Gauntlets, legs Northern Trousers, ring 1 Life Ring.
An empty hand holds Fists (110000). An empty armour slot holds bare armour (900000 + 1000*piece). The reader turns both
into `null` in `Loadout`.

## Item lists (held inventory and storage box)

Both lists use the same layout. Offsets are relative to the list's first count field (held: `G+0x318`).

| Offset | Type | Meaning | Verified how |
|---|---|---|---|
| +0x0000 | u32 | Common-item count (for the held list: real items + 2) | consistent |
| +0x0004 | entry[0x780] | Common items | verified (held list): all 6 slots decode to sensible starting gear and pickups |
| +0x7804 | u32 + entry[0x80] | Key items (held list only) | verified: Coiled Sword sits here in the Knight slot that has not placed it yet |
| +0x8008 | u32 + entry[0x80] | Third list, purpose unknown | consistent: empty everywhere. The reader reads it and warns if it is ever non-empty. |
| +0x880C | u32 | Last index used | verified: equals the highest index (0xAC on the Warrior) |
| size | 0x8810 | | verified (the gesture anchor depends on it) |

An entry is `[u32 handle][u32 item id][u32 quantity][u32 index]`. An empty entry is handle 0 and id 0xFFFFFFFF.
The handle's top nibble gives the type: 0x8 weapon, 0x9 armour, 0xA ring, 0xB goods. A goods or ring handle is the item
id with its type nibble replaced, and has no gaitem entry. The item id carries its own type nibble: 0 weapon, 1 armour,
2 ring, 4 goods. The index field holds 0x80 + position in its low 12 bits (equip and quick slots refer to this) and a
sort key above that. The reader checks every weapon and armour entry's id against its gaitem entry.

**Storage box**: the count field is found through anchor 4 and the entries use the same layout. **consistent / source**:
every storage box in Michael's saves is empty (all 0x780 entries are empty-pattern, and the gesture list follows exactly
0x8810 bytes later), so no stored item has been decoded. The reader warns when a box holds anything.

**Spells** are goods. A goods id that is a row in `Magic.json` (for example 1300000 Soul Arrow) is reported as
`ItemCategory.Spell`. Attuned spells come right after the held inventory (`G+0x318+0x8810`): 14 records of
`(u32 spell id, u32 0xFFFFFFFF)`, empty `(0xFFFFFFFF, 0)`, then an s32 selected record and 10 quick-item records
`(handle, index)`. **source** (er-save-manager; location since observed, see [ds3-attunement.md](ds3-attunement.md)): none of Michael's characters owns a spell. The empty records match the
pattern, and the quick items (Estus, Firebomb) are where er-save-manager says. `Loadout.Spells` = the attuned spell ids.

Items the reader leaves out of `Inventory`: Fists 110000 and bare armour 900000-903000 (equip placeholders), goods 94
("Dummy for PC animation reproduction ...", a hidden item every character carries), and handle 0xB0FFFFFF placeholders.

## Item ids and names

- Names come from the Smithbox row names in `data/ref/rownames/DS3` (EquipParamWeapon, EquipParamProtector,
  EquipParamAccessory, EquipParamGoods, Magic).
- **Weapon id = base row + infusion*100 + upgrade level.** The infusion index is the hundreds digit. The infused rows
  exist in EquipParamWeapon (2010000 Long Sword, 2010100 Heavy Longsword ... 2011500 Hollow Longsword), which gives the
  infusion order: 0 none, 1 Heavy, 2 Sharp, 3 Refined, 4 Simple, 5 Crystal, 6 Fire, 7 Chaos, 8 Lightning, 9 Deep,
  10 Dark, 11 Poison, 12 Blood, 13 Raw, 14 Blessed, 15 Hollow. The level is not a row (no ids ending in 01-15).
  The rule is checked against the param rows, **but no weapon in Michael's saves is upgraded or infused**, so it has not
  been checked on one of his saves. sl2-analyzer reports a real-save reading of a Deep Battle Axe +0/+1 as
  7010900/7010901 (Deep = 9, as above), and er-save-manager's upgrade test writes Dagger + 7 into both the inventory and
  the gaitem id. The reader still warns when it meets such a weapon.
- **Estus**: each flask level has two goods ids (Estus 150/151 = +0 ... 170/171 = +10, Ashen 190/191 ... 210/211).
  Odd = the flask holds charges and the quantity is the charges **left until the next rest**; even = the flask is empty
  (er-save-manager `catalog.py`). Consistent with the saves: the fresh fixture Knight holds 151 x3 and 191 x1, the
  DS30000 slot-0 Knight that drank all three holds 150 x1, the Warrior holds 190 x1. So the quantity is **not** the
  flask's capacity, and for an empty flask it is not a charge count at all. The reader keeps the stored values and
  adds a warning. Where the capacity (Estus/Ashen split) is stored is **unknown**.
  `InventoryItem.Id` is the full id as stored (minus the type nibble). `Name` is the base weapon name, and `Infusion` /
  `Upgrade` are split out.
- Ammo (weapon ids 400000-499999: arrows 400000-402400, bolts 404000-404600) has no infusion or level.
  It is `ItemCategory.Ammo`.
- An accessory id below 20000 is a covenant (`ItemCategory.Other`). Every other accessory id is a ring.
- **DS2-in-DS3 mod ids (BonfireCollection.sl2)**: weapons use ds3Row 40000000-42xxxxxx and shields 56xxxxxx
  (`data/ref/ds2-weapon-rows.tsv`). Vanilla DS3 has no weapon rows there. Armour uses 120000000-120444000
  (`ds2-armor-rows.tsv`). Until 2026-10-30 Bonfire Collection used 80000000-80444000, which **collided** with vanilla Alva
  Helm/Armor/Gauntlets/Leggings (80000000-80003000); the mod moved the rows (approved by Michael) and no row collides now.
  Without the `modded` option, the reader switches to the mod tables only when a slot holds an id that exists only as a
  mod row. For an Alva id that collides, it uses the mod name and adds a warning. **source / unverified**: Michael's
  BonfireCollection.sl2 holds only vanilla ids (the same characters as DS30000.sl2), so no mod id has been seen in a real save.

## Event flags (boss defeats)

`Ds3EventFlags.IsFlagSet(byte[] slotData, int flagId)` (also on `Ds3SaveReader`), and `TryIsFlagSet`, which returns null
instead of throwing for an id outside the mapped blocks.

- **Where the flags are stored**: directory section 0x38 (u32 offset at slot+0x38, u32 size at slot+0x3C, size 0x33E01 in
  every slot). The first 4 bytes are a prefix, and the flag area starts at offset + 4.
- The flag area is a run of **1280-byte blocks**. Each block has 10 groups of 128 bytes, and each group holds 1000 flags
  as 32 little-endian u32 words, with the lowest flag in the most significant bit. This is the save image of
  SprjEventFlagMan's pages. SoulSplitter's `DarkSouls3.ReadEventFlag` reads, in memory, word `(id%1000)>>5` with mask
  `1<<(31-(id%32))` from page `(id/1000)%10` of the world block.
- **Flag id -> byte and bit**:
  ```
  block = 0                      for global flags 0-9999
        = MapBlocks[id / 10000]  for map flags 1AAB0000-1AAB9999 (AA = map number, B = map block)
  group = (id / 1000) % 10;   n = id % 1000
  byte  = flagArea + block*1280 + group*128 + (n/32)*4 + 3 - (n%32)/8
  mask  = 0x80 >> (n % 8)
  ```
  MapBlocks (from er-save-manager): 1300 High Wall = 3, 1301 Lothric Castle = 4, 1310 Undead Settlement = 5,
  1320 Archdragon Peak = 7, 1330 Road of Sacrifices/Farron Keep = 9, 1341 Grand Archives = 11, 1350 Cathedral = 12,
  1370 Irithyll/Anor Londo = 15, 1380 Catacombs/Smouldering Lake = 16, 1390 Irithyll Dungeon/Profaned Capital = 17,
  1400 Cemetery/Firelink/Untended Graves = 18, 1410 Kiln = 19, 1450 Painted World = 20, 1500 Dreg Heap = 23,
  1510 Ringed City = 24, 1511 Filianore's Rest = 25. Every boss in `data/bosses/ds3.tsv` falls in one of these blocks.
  **Corroboration for all 25 bosses**: alfizari (`main_ds3.py` `bosses_offsets_for_bosses_tap` + `Resources/Json/Bosses.json`)
  and sl2-analyzer (`db_ds3/boss_flags.json`, `[distance, bit]`) give, for every boss in `data/bosses/ds3.tsv`, exactly the
  byte (`flag area - 111 + distance`) and bit this formula gives, from High Wall (block 3) to Filianore (block 25).
  sl2-analyzer cites alfizari, so that is one lineage, but it says its DS3 tables were dated on an 81-save ladder of its
  author's saves (not public, not re-checked). er-save-manager's block map is a separate source and agrees.
  alfizari's Iudex value `E0` means flags 800, 801 and 802; all three are set in all 6 of Michael's slots and clear in
  the fresh fixture, which also confirms the most-significant-bit-first order (with LSB-first, none of the bonfire or
  boss flags read set in any slot).
- **Verified on Michael's saves**:
  - Block 18: Iudex Gundyr (14000800) is set in all 6 slots. Every character has more than 3000 soul memory (Iudex gives
    3000), and none could have left the Cemetery without killing him. The Coiled Sword (Iudex's drop) is what lights
    the Firelink Shrine bonfire. The one slot that still carries it has the Cemetery of Ash bonfire (14000001) lit and
    Firelink (14000000) unlit. Every slot without the sword has Firelink lit. Bonfire flag ids are from er-save-manager's
    bonfires.json.
  - Block 3: the Warrior standing in High Wall has the High Wall (13000009) and Tower on the Wall (13000005) bonfires lit
    and the Vordt bonfire (13000002) unlit. Vordt (13000800) is unset, and the slot holds no Vordt soul. The Knight that
    never left the Cemetery has 0 bits in block 3.
  - Block 0: flag 50 (the NG-cycle flag, see NG+ below) is set and 51-58 are clear in all slots.
  - The other blocks (4-25) are **not verified on Michael's saves**, because no character has been there yet. They are
    corroborated by three tools (above). The reader warns about this when it fills `BossesDefeated`.
- **Not mapped**: the flag area is 166 blocks. The set bits in Michael's saves fit "block 0, then 5 tables of 33 blocks"
  (blocks 1-33, 34-66, 67-99, 100-132, 133-165). In each table, map block k sits at the same position, so High Wall shows
  up at 3, 36, 69 and 102 and the Cemetery at 18, 51, 84, 117 and 150. The tables are probably the other id ranges, such as
  5xxxxxxx item pickups. This is my own unverified inference, so `TryIsFlagSet` returns null for those ids.
- `BossesDefeated` lists the `boss_id`s from `data/bosses/ds3.tsv` (columns `boss_id`, `defeat_flag`) whose flag is set.
  On Michael's saves that is `[iudex-gundyr]` for all 6 slots.

## NG+, play time, deaths

| Field | Where | Status |
|---|---|---|
| NG+ cycle | **Two published locations.** (a) er-save-manager: last u32 of directory section 0x30 (`[u32 0][u32 NG+]`, slot 0x21B7A in DS30000 slot 0); it moved there from (b) in commit 2eaa7f3 "read and write NG+ counter from section 0x30" (2026-10-06), with no evidence given. (b) alfizari and sl2-analyzer: u16 right after section 0x30 (0x21B7E); sl2-analyzer says it read 1 there on a real NG+1 character. | **consistent / conflicting sources**: both read 0 on all 7 real slots, and the one-hot cycle flag 50 is set (flag 50 + cycle, 56 for NG+6 and above, common.emevd event 700 per er-save-manager). The reader reads both. If they differ it uses the one that matches the cycle flags (default (a)) and warns. Any value above 0 is unverified and warned about. A save from NG+1 would settle it. |
| Play time | Slot +0x0C, u32 ms | **verified** (equals the directory seconds) |
| Death count | **Candidate**: u32 at `directory section 0x38 offset - 0x11` (17 bytes before the event-flag section, inside section 0x10 after section 0x30), followed by u32 0xFFFFFFFF (the same "count + FFFFFFFF sentinel" shape as DSR's death counter, see save-dsr.md). | **UNVERIFIED inference, filled with a warning.** Values on the 7 real slots: fixture fresh Knight 0; DS30000 slot 2 (souls = soul memory, so it never lost souls) 0; DS30000 slot 0 (still holds the Coiled Sword, so it never reached a shop, yet holds 104 fewer souls than its soul memory: it died) 1; BonfireCollection slot 0 and 2 (same soul memory as the DS30000 copies, souls now 0, so at least two more deaths) 4 and 3; the Warrior (4.5 h) 15 in both files. It is not a rest count (slot 2 lit three bonfires and reads 0). No open-source tool reads it, and sl2-analyzer's README says "Dark Souls III stores no death counter" (no evidence given). The in-memory counter is GameDataMan +0x98 "Death Num" (TGA). To confirm: copy the save, die once offline, copy again; the field must go up by exactly 1. Without the sentinel the reader returns null. |

## Sample output (DS30000.sl2)

```
slot 0 'MP' Knight SL 9 souls 3184 SM 3288 play 496s NG 0 deaths 1 (unverified candidate)
  VGR=12 ATN=10 END=11 VIT=15 STR=13 DEX=12 INT=9 FTH=9 LCK=7
  R: Long Sword  L: Knight Shield  armour: - | - | Knight Gauntlets | Knight Leggings
  14 items incl. key item Coiled Sword; bosses [iudex-gundyr]
slot 1 'MWP' Warrior SL 17 souls 0 SM 15380 play 16303s NG 0 deaths 15 (unverified candidate)
  VGR=18 ATN=6 END=12 VIT=11 STR=20 DEX=10 INT=8 FTH=9 LCK=12
  R: Battle Axe  L: Silver Eagle Kite Shield  armour: Lothric Knight Helm | - | Lothric Knight Gauntlets | Northern Trousers
  ring: Life Ring; 36 items incl. Uchigatana, Lothric Knight set, Standard Bolt x8; bosses [iudex-gundyr]
slot 2 'MP' Knight SL 9 souls 3152 SM 3152 play 220s NG 0 deaths 0 (unverified candidate)
```

## Sources

- **er-save-manager** (Hapfel1), `src/er_save_manager/games/DS3/slot.py`, `save.py`, `character_ops.py`, `data/bonfires.json`,
  commit 98d57470dd609346f139e61a9494882cd46aa7b5: https://github.com/Hapfel1/er-save-manager
  (review pass: `catalog.py` Estus odd/even rule, `tests/test_ds3_slot.py` and the real-slot fixture
  `tests/fixtures/DS3_slot0_sanitized.bin.zip`, NG+ commit 2eaa7f36623a0e8d316aec0ec8013be680557bdf, all at HEAD
  ae8fd9c928b04183290a7f2bef4f4ab49d90beed). The fixture was only read, in a scratch directory.
  This is the most complete source: section directory, gaitem rules, player block, inventory and storage, attunement, equip slots,
  event flag blocks, NG+ and the load-screen directory. Its license is source-available, so I used it as documentation
  only and did not copy any code.
- **alfizari, Dark-Souls-3-Save-Editor-PS4-PC**, `src/main_ds3.py`, commit d818207fd4ecc16bd226b3157ff925810e34c725:
  https://github.com/alfizari/Dark-Souls-3-Save-Editor-PS4-PC . It walks the gaitem table from 0x70, gives the stat
  distances from the gaitem end, the inventory, storage and NG chain, and boss and bonfire byte distances that agree with
  the flag blocks. I read the code but did not run it: it contains obfuscated logic.
- **jtesta/souls_givifier**, `souls_givifier.py`, commit bbaf104f89b4bb34f5271a095c9c0fe2ede9cd98:
  https://github.com/jtesta/souls_givifier . It gives the USER_DATA010 in-use bytes and name table, and anchors souls on
  the character name.
- **FrankvdStam/SoulSplitter**, `src/SoulMemory/DarkSouls3/DarkSouls3.cs` (`ReadEventFlag`), `Attribute.cs`, `Boss.cs`,
  commit aeb7cbee11ffd3c0bcf3bf5eac4a861b267b5db4: https://github.com/FrankvdStam/SoulSplitter . It gives the in-memory
  flag pages, the bit order and the PlayerGameData attribute offsets.
- **The Grand Archives DS3 cheat table**, `DS3_The-Grand-Archives.CT`, commit 6f6a1e0f726f313b43814c6fa939cf60f9d8b05b:
  https://github.com/The-Grand-Archives/Dark-Souls-III-CT-TGA . It gives the in-memory equipment slot order and the
  GameDataMan play time, clear count and death count (memory only).
- **darthdemono/sl2-analyzer**, `sl2/ds3.py` (`DS3_STAT_D`, `DS3_EQUIP_D`, weapon/armour/ring slot offsets,
  `ds3_resolve_weapon`, `DS3_ESTUS`, `ds3_event_flag_base`, `ds3_journey`), `db_ds3/boss_flags.json`, `README.md`,
  commit 8b77baf59647252e92487f6752bb797e94c084b1: https://github.com/darthdemono/sl2-analyzer (Apache-2.0; facts only,
  no code copied). It follows alfizari's chain. It gives the NG+ u16 location (measured on a real NG+1 save), the weapon
  id rule measured on a real save, and the equip slots from a differential. It claims DS3 keeps no death counter.
- **mi5hmash/SL2Bonfire**, commit 5eb6c227b8fa83415d29f61e9a9de24d8f117831: https://github.com/mi5hmash/SL2Bonfire (BND4 and SL2 container).
- **SoulsFormatsNEXT** (vendored): BND4 reader and `SL2Decryptor` (DS3 key).
- docs/research/stats-ds3.md (another agent): the first pass at the stat block, which agrees with the offsets above.

## Open questions

1. **Deaths**: a candidate field is read (see above) but it is **unverified**. Comparing a save from just before a
   death with one from just after would confirm it (the field must rise by exactly 1). This needs Michael to play
   (offline) and copy the save twice. Until then `Deaths` carries a warning.
1a. **NG+ location**: er-save-manager and alfizari/sl2-analyzer disagree by 4 bytes; one NG+1 save settles it.
1b. **Estus capacity**: the quantity is the charges left, not the flask count; where the Estus/Ashen split is stored is unknown.
2. **Storage box, spells, upgraded or infused weapons, NG+ above 0, mod ids**: the code exists, but there is no real data
   to check it against. One save with a stored item, an attuned spell, a +N infused weapon and NG+1 would settle all of
   these. A BonfireCollection save that holds a DS2 weapon and a DS2 armour piece would check the mod tables (and the Alva id collision).
3. **Flag blocks 4-25 and the other 33-block tables**: they are confirmed only for the maps Michael has visited (blocks 0, 3 and 18).
   The boss defeat flags in other maps rely on er-save-manager's block numbers.
4. **Does the DS2-in-DS3 mod use other boss flags or maps?** BonfireCollection slots report map bytes 0x35 and 0x2F at
   header +0x0B, which may be mod maps. Its boss flags may differ from vanilla, so the reader warns on any file not named DS30000.sl2.
5. Unknown fields: header +0x08..0x0B, equip slots 10, 11 and 16, the third item list, and directory sections 0x40-0x58.
   er-save-manager describes 0x40 as the per-map enemy death state ("CHR" block).
