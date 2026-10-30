# Writing a Dark Souls Remastered save (DsrSaveWriter)

`DSCollection.Core.Games.Dsr.DsrSaveWriter` (implements `ISaveWriter`) puts one `WritePlan` into one character slot of a
DSR PC save (`DRAKS0005.sl2`) and writes a **new** file. The input is opened read-only and never written; a plan whose
output path is the input path is refused. The read side, with the offsets it shares, is in `docs/research/save-dsr.md`.
This page covers what the writer adds: what it writes where, the checks, the refusals and what only the game can confirm.

Labels (Michael's REA method):
- **observed**: seen in Michael's `DRAKS0005.sl2` (5 characters: Plato, Achilles, Plato, MIKEBTC, HAVAL), and where
  said, also in the third-party sample save shipped by DSRSave (one Warrior, see save-dsr.md).
- **source**: taken from another tool (named) and not contradicted by the saves.
- **inferred**: my reasoning from observed facts.
- **unknown**: not located or not checked.

Nobody can run the game here, so every claim about how the game *reacts* to a written file is "needs in-game check". The
list is at the end.

Files (all in `src/DSCollection.Core/Games/Dsr/`): `DsrSaveWriter.cs` (plan to bytes, checks), `DsrSaveContainer.cs`
(raw BND4 entry table proved against SoulsFormats, re-encryption with the original IV, the byte edit log),
`DsrItemTable.cs` (per-item stack cap, max reinforcement, durability, key-item flag; generated from DSRSave, Apache-2.0,
see the file header), new constants at the end of `DsrSaveLayout.cs`. Reader-side changes: `DsrItemNames` decodes
Pyromancy Flames as base row + level (it used to report "Pyromancy Flame +3" as row 1330300 with infusion "Raw") and
the variant rows of boss/unique weapons (the cursed Greatsword of Artorias 311000-312799, "Lifehunt Scythe [Whip]"
1151600, "Golem Axe [Battle Axe]" 704100 ...; `DsrItemNames.IsVariantRow`) without an infusion; `DsrSaveReader.ClassStartOf`
and an internal `ReadName` are exposed for the writer. `dsc show --json` on Michael's save is byte-identical before and
after these changes (no flame or variant row in his save; re-checked by the verification below).

## Plan fields

Slots are numbered 1-10 like the reader, `GameCharacter.Slot` and the load menu (USER_DATA000 = slot 1).

| `WritePlan` field | Written | Status |
|---|---|---|
| `Name` | character entry `+0xF8` and its copy `+0x17C` (characters + terminator; the rest of the buffer is left, as the game leaves it: observed leftovers such as `Achilles\0s\0`); menu record `+0` (28 bytes, zero-filled after the terminator: every observed record is) | 1-13 UTF-16 units (SL2Bonfire `MaxCharacterNameLength`, souls_givifier; the menu field is 28 bytes, observed: record +28 is another field); no NUL, control or surrogate characters |
| `Stats` | 8 u32 at `+0x90 +0x98 +0xA0 +0xA8 +0xB0 +0xD8 +0xB8 +0xC0` (VIT ATN END STR DEX RES INT FTH, `StatTranslator.StatNames(Dsr)` order); when VIT or END changes, HP / stamina too (see "HP and stamina") | layout from 4 sources (save-dsr.md), consistent on all 5 characters. Each stat 1-99 |
| `SoulLevel` | `+0xE0` and menu record `+36` | SL = class start SL + (attribute sum - class start sum), class from the class byte `+0x11E` (class table: stats-dsr.md, 2 wikis; the formula holds on all 5 characters, observed). With `Stats`, the plan's SL must equal it; without `Stats`, it must equal the slot's current value of the formula. The writer never writes an SL that disagrees with the stats |
| `Souls` | `+0xE4`; when souls go up, "souls earned" `+0xE8` rises by the same amount and its copy in the menu record `+44` follows | 0-999,999,999 (souls_givifier, source). souls_givifier raises +0xE8 with the souls (source); observed: menu record +44 equals +0xE8 on all 6 characters (incl. the sample). Earned is never lowered |
| `Items` | the 2048-record inventory array `+0x360`, its two counters, the high-water mark, equipment slots and the quick-item copy that pointed at removed items, the weapon-level byte | see "Items" |
| `Equipped` | equipment index array `+0x298` and id array `+0x304` | see "Equipment" |
| `MakeLastPlayed` | USER_DATA010 `+0x49` and the slot's save timestamp `+0x1A0` | see "Last-played slot" |

Not written: humanity, class, gender, appearance, covenant, play time, NG+, deaths, event flags/bosses (the world block
moves between characters; the writer touches nothing in it and nothing after the inventory except the fields listed),
the ATN-derived block `+0x70..+0x78`, the Bottomless Box (not located), the attunement candidate, the slot header table
and the last u32 of each entry.

### HP and stamina (added by the verification, 2026-10-29)

| Field (u32) | HP | Stamina | Evidence |
|---|---|---|---|
| current | `+0x64` | `+0x80` | observed: at most the max (Plato 3: 459 of 698 HP, 41 of 95 stamina) |
| max (with effects) | `+0x68` | `+0x84` | observed: equals the base on 5 of 6 characters; MIKEBTC 903 = 821 + 10% (an effect) |
| base max | `+0x6C` | `+0x88` | observed: = DSRSave `VIT_TO_HP[VIT]` / `END_TO_STAMINA[END]` on all 6 characters (VIT 11/16/17/21, END 10/12/13) |

DSRSave's editor writes these when VIT/END change (`Character.setStat(.., autoUpdateDerived)`: its 0x7C/0x78 = our
`+0x6C/+0x68` from `VIT_TO_HP`, its 0x98 = our `+0x88` from `END_TO_STAMINA`; source). The first version of this writer
left them alone, so a VIT/END change produced a base max HP/stamina that disagrees with the attribute, a state the game's
own level-up never leaves. The writer now (inferred, consistent with both sources): only when VIT (END) changes and the
input's base equals the table value for the old attribute, writes the base from the table; the max follows when it equalled
the base (no effect), else it is left for the game with a warning; a full current value stays full, any other is capped
at the max. Otherwise nothing is written and a warning says so. `+0x70..+0x78` (65/65/65 at ATN 10, 49 at ATN 8, 73 at
ATN 11: 8 per point, observed, no source) are never written. Whether the game recomputes these on load anyway is still
an in-game check (item 6).

## Container

- **What changes**: only `USER_DATA00(slot-1)` and `USER_DATA010`. An entry whose plaintext did not change is not
  re-encrypted, so its stored bytes are copied unchanged; a no-op plan gives a byte-identical file.
- **Re-encryption**: AES-128-CBC with the DSR key and the entry's **original IV**, no padding mode (the decrypted buffer
  already ends with the game's own 12 bytes of 0x0C, re-encrypted as they are), then `MD5(IV + ciphertext)` in front. The
  entry keeps its size (0x60030) and offset, so the BND4 header is untouched. Sources: save-dsr.md (5 tools for the key,
  3 for MD5 + IV + CBC); DSRSave's `SaveFileEditor.exportSaveFile` re-encrypts the same way (it reuses the stored IV
  through its phantom-block trick) and recomputes only the outer MD5.
- **Entry table**: read from the BND4 entry headers (`0x40 + 0x20*i`: +0x08 size, +0x10 data offset, +0x14 name offset)
  and refused unless every slice is byte-identical to what SoulsFormats' BND4 reader returns for that entry.
- **No inner checksum is written.** save-dsr.md open question 6 asked whether the last u32 of each entry's data is an
  inner checksum. Inferred: it is not. (1) It is 0 in two used characters' entries (Plato slot 1, 2.5 h; Achilles), which
  the game loads; (2) the region before it is leftover buffer data (high-entropy blocks from +0x56000 in slots 3 and 4,
  structured leftovers in others), and slot 5's value 0x00035EBE also occurs at +0x40 of slots 2 and 5 (a section
  offset); (3) DSRSave never touches it, and its exports are used as working saves (source); (4) none of CRC-32,
  Adler-32, byte sum, MD5 or SHA-256 prefixes over the obvious ranges matches (checked). The writer leaves it as is.
  Needs in-game check (item 1 below answers it).
- **Slot header**: `+0x0C` is the play time in ms (observed: 9,366,496 for Plato's 2:36:06), `+0x08` the map id (also in the
  menu record +48), and `+0x14..+0x5C` look like a section offset table (values shift by 0x24 between Plato and
  Achilles exactly where the world block shifts). Every field the writer touches has a fixed size and position, so no
  section moves and the table stays valid; the writer never writes the header.

## Items (`WritePlan.Items`: the held inventory becomes exactly the list)

### The array (observed unless noted)

2048 records of 28 bytes at `+0x360` (save-dsr.md): type, stored id, quantity, order, in-use flag, durability, last u32.

| Fact | Evidence |
|---|---|
| Records 0-63 hold key items only, 64+ everything else (Fists at 64 on new characters) | DSRSave `addItem`/`findExistingItem` (key items in 0-63, source); observed: every goods/ring record at 0-63 is in DSRSave's key-item list and every one at 64+ is not (82 of 82 records, 5 characters) |
| `+0x354` u32 = records in use at 64+, `+0x358` u32 = records in use at 0-63, `+0x35C` = 2048 | observed exact on all 5 characters (found by searching every u32 for the counts). The DSRSave sample (edited by that tool) reads 9/4 for 16/4 records: DSRSave does not maintain it |
| `+0xE360` u32 after the array = high-water mark | DSRSave `updateItemsNumber` (raises it to the new record's index, source); observed: equals the highest used index on the 3 long-played characters (142, 92, 130), 76 on the two fresh Warriors whose highest is 74 and 73. Caveat (verification): those two Warriors have game holes at 77-78, above 76, so it is not "highest index ever used"; its exact meaning is unknown. The writer only raises it to the highest used index (DSRSave's rule) |
| Order field: low 12 bits = record index, high 20 bits = sort key | observed on every used record of 6 characters; the sort key is the same for every record of a row in all 6 (113 distinct ids) and does not change with reinforcement (Battle Axe +0 in slot 3 and +3 in slot 4: both 101100) |
| A removed record (hole) | observed pattern the game leaves (Achilles 75-78, HAVAL 74-78): type and id 0xFFFFFFFF, quantity 0, order = index, in-use 0, durability 0, last 0. Never-used records: order and durability 0xFFFFFFFF too. The verification found a second game pattern: the DSRSave sample's ~120 holes keep the old sort key in the order field and often the durability and last u32 (e.g. record 145 order 0x526C091, durability 200); MIKEBTC's hole 96 keeps sort key 0x38. DSRSave's own `deleteItem` writes 0xFF everywhere with in-use 0. All three load in game (inferred: the sample and Michael's files are played saves), so the writer's choice is one of the game's own patterns |
| Durability | DSRSave items.json `Durability` is the full value: 76 held weapon/armour records equal it, 46 are lower (worn), none higher (observed). Ammo, rings and goods hold 0 (observed) |
| Weapon-level byte `+0x169` | DSRSave `Inventory.weaponLevel` (web 0x179, -0x10 frame) and `getWeaponLevel` (source: "anti-cheat detects weapon > WL", only raised automatically). Observed: the formula over the held weapons reproduces the byte on all 6 characters (5, 0, 5, 5, 0; sample 0) |
| Quick-item index copy `+0xE3C8`: 5 i32 = the quick slots' record indices, then a 6th = the selected one | observed on all 5 characters (e.g. Plato: 78 101 -1 81 -1, selected 101). Not in any source |
| `+0xE364`: 12 x (i32 id, u32) all (-1, 0), then one i32 -1 at `+0xE3C4` | 12 = DS1's attunement slot count, so probably the attuned spells (inferred; unverified: no character here has a spell). Never written |

### Before anything is written the inventory must validate (refused otherwise)

Type nibble of every used record is 0/1/2/4; the key-area rule holds; every used order field ends in its index; the two
counters equal the records in use; `+0x35C` = 2048; the high-water mark is at least the highest used index; each of the
19 equipment slots (hair excluded) points at a used record with the same stored id, hands and armour are never empty
(observed: empty hands point at Fists, empty armour at the bare piece); the quick-item copy equals the quick slots and the
selected entry is -1 or one of them.

### Resolving plan items

Ids follow the reader (`InventoryItem.Id`): weapons as param row with the infusion path (`base + path*100`), level in
`Upgrade`; armour as row, level in `Upgrade`; rings, goods and spells as their ids; ammo as weapon rows 2000000-2199999.
A plan item must be a row of the DS1R row names (Smithbox) **and** its base must be in `DsrItemTable` (DSRSave items.json,
715 rows; Michael's mods do not touch DSR, so no mod ids). Then:
- **Weapons**: stored id = row + level (Pyromancy Flame / Ascended: row + 100 x level, the level rows 1330100.. exist in the
  row names; DSRSave `upgradeLevel` handles them the same way). `Infusion` must equal the row's path (Crystal ... Chaos,
  DsrItemNames) or be empty for a path-0 row; a path > 0 needs `CanInfuse`. **Variant rows** (fixed by the verification):
  in the 19 boss/unique weapon families whose base is not infusable and reinforces to +5 or not at all (DSRSave), the
  hundreds digit is a variant row, not an infusion (row names "Lifehunt Scythe [Whip]" 1151600, "Golem Axe [Battle Axe]"
  704100; DSRSave lists nine such rows as player items). They take no `Infusion`. Before the fix the writer demanded
  `Infusion = "Divine"` for 1151600 and then refused it as "cannot be infused", so a slot holding one could never take an
  `Items` plan, and the reader reported the infusion. Two of DSRSave's rows (1412400 Crystal Ring Shield, 1508400
  Greatshield of Artorias) have no base row in the table; their family is looked up by thousand-block
  (`DsrItemTable.FindWeaponFamily`). The catalog's canonical ids (1411000, 1507000 ...) are unaffected. Max level: the table's `MaxUpgrade` for path
  0, else DSRSave `getMaxUpgradeForInfusion` (Crystal/Lightning/Raw/Enchanted/Occult/Chaos 5, Magic/Divine/Fire 10); 15
  for the Pyromancy Flame, 5 for the Ascended one. Durability: the table value, a tenth for Crystal (DSRSave `addItem`).
- **Armour**: stored id = row + level, level 0..`MaxUpgrade` (10, or 5 for unique sets); piece = thousands digit 0-3
  (head/chest/hands/legs). Durability: the table value.
- **Rings** quantity 1; **goods/spells/ammo** quantity 1..the table's `MaxStackCount` (99 goods, 999 arrows/bolts, 1
  for many keys and tools). Category must match: a goods id that is a Magic row is a `Spell`.
- Weapons, armour and rings are one record each (list copies separately); a stackable item may be listed only once.

### Matching with what the slot holds

Kept records keep their index, so every equipment slot, quick slot and copy that points at them stays valid.
1. A plan item with exactly the stored id of an unused-so-far held record keeps that record (goods/ammo/spells take the
   plan's quantity).
2. A weapon or armour whose row matches a held record with another level keeps that record and gets the new stored id (in
   the record and in every equipment slot that holds it). The sort key stays (observed: it does not depend on the level).
   An infusion change is a different row: the old record is removed and a new one added.
3. Everything else held is removed (hole pattern above), with a grouped warning; key items get their own warning.
   **Removing a spell is refused** (the attunement list is not verified). Fists and bare-armour placeholders are never
   removed and may not appear in the plan.

### Adding a record

Key items (table) go to the first free record of 0-63, everything else to the first free record from 64; records free in
the input are used before records freed by this plan. Record = type, stored id, quantity, order = sort key << 12 | index,
in-use 1, durability, last 0. **Sort key**: from any used record of the same stored id, else the same row, in any
character of the input file; else `DsrWriterOptions.SortKeys`; else 0, which is what DSRSave's `addItem` writes for
every item it adds (source: `slot.order = i`), with a grouped warning (menu order only; needs in-game check).
Counters: `+0x354`/`+0x358` = records in use; high-water = max(old, highest used index) (DSRSave rule; never lowered).
Weapon level `+0x169` = max(old, formula over the final weapons) with a warning when it rises.

Capacity refusals: key area (64) full, array (2048) full, no record left for a placeholder.

## Equipment (`WritePlan.Equipped`)

Indexes point into `WritePlan.Items`; `Equipped` without `Items` is refused. Slot numbers k (index at `+0x298 + 4k`,
stored id at `+0x304 + 4k`): 0 L1, 1 R1, 2 L2, 3 R2 (DSRSave `EQUIPMENT_SLOTS`, source), 4-7 arrows/bolts, 8 head,
9 chest, 10 hands, 11 legs, 12 hair part, 13 ring 1, 14 ring 2, 15-19 quick items (observed on the 5 characters: every
index points at a record with the same id; Plato 3's arrow slot holds his Standard Arrows; rings: Havel's, Red and Blue
Tearstone). `RightHand[j]` -> R1/R2, `LeftHand[j]` -> L1/L2, `Rings[j]` -> ring 1/2; a missing or null entry empties
the slot. Arrows/bolts, quick items and hair are kept (emptied only when their item is removed).

Checks: a hand takes a non-ammo weapon (shields, catalysts, talismans and bows are weapons), an armour slot its own piece,
a ring slot a ring; one item cannot fill two slots; the same ring id cannot be worn twice; at most 2 per hand and 2 rings.

Empty hands point at a Fists record of their own and empty armour slots at the bare piece (900000/901000/902000/903000,
type armour): observed on every character (MIKEBTC: L2 -> Fists 66, R2 -> Fists 64, an unused Fists at 67; bare head at
85). The writer first lets every emptied hand keep its own previous Fists record, then gives the other empty hands an
unclaimed one (no two hands share a Fists record), else adds one (Fists: copied from an existing Fists record, sort key 175000, durability 5; bare piece: sort key 0, durability 0,
as observed). Unreferenced placeholders are left in place (observed: MIKEBTC's unused Fists 67).

Without `Equipped`, a slot whose item the plan removes is emptied the same way (rings, arrows and quick items become
-1/-1, the observed empty pattern), the quick-item copy follows, and a removed selected quick item moves the selection
to the first remaining quick item or -1 (inferred), each with a warning.

## Last-played slot (`MakeLastPlayed`)

No tool I read documents a "last played" or "continue" field for DSR (searched DSRSave C# + web, sl2-analyzer,
souls_givifier, alfizari, SL2Bonfire, dsfp). Two facts were found in the saves instead:

1. **Each character entry stores the time of its last save**: a u64 FILETIME at `+0x1A0`, followed by the ASCII game
   version `1.03.1` at `+0x1A8` (observed on all 5 characters and the sample). Michael's values: Plato 2023-06-29,
   Achilles 2023-07-03, Plato 2023-07-21, MIKEBTC 2026-05-27, **HAVAL 2026-10-29 15:55:27**; Michael copied the file at
   16:07 the same day (milestone1-results.md), and HAVAL has 11 s of play, so slot 5 was saved last (inferred, strong).
   Whether the stamp is "last save" or "creation" cannot be told from one file (both orders agree here); the version text
   next to it suggests "written by version X at time T" (inferred).
2. **USER_DATA010 `+0x49` (u8) = index of that slot**: Michael's file reads 4 (slot 5, the newest stamp); it is the only
   byte equal to 4 in the menu header `+0x04..+0xB4`. The DSRSave sample reads 0 (its only character, slot 1). The byte
   before it (`+0x48`) mirrors the first options byte (7 / 5), so this may be part of a small block (unknown).

How the game picks the "Continue" slot is **unknown**: by `+0x49`, by the newest stamp, or otherwise.

**The two saves do not discriminate (verification, 2026-10-29).** On Michael's file the slot saved last (HAVAL) is also
the character in the highest occupied slot (5 of 5) and the last one created, so three readings give the same value 4:
"`+0x49` = slot saved last", "= highest occupied slot" and "= number of characters - 1". The DSRSave sample has one
character (all give 0). So the evidence for "last played" is zero discriminating observations, not two. Under the other
readings, writing `+0x49` = 0 for slot 1 could make the load menu misbehave (unknown), which is a guess the writer must
not make.

The writer therefore (a) **validates the reading on the input**: every used slot must have a plausible stamp (2018-2100)
followed by `1.`, the newest stamp must be unique, and `+0x49` must name that slot; otherwise `MakeLastPlayed` is refused
("does not validate on this file"); (b) when the plan's slot already has the newest stamp and `+0x49` already names it,
writes nothing (byte-identical, `Ok`); (c) otherwise **refuses** unless the input tells the readings apart (its newest
stamp is neither in the highest occupied slot nor in slot = number of characters) or `DsrWriterOptions.
AllowUnconfirmedLastPlayed` is set; (d) when allowed, writes `+0x49` = slot - 1 and, unless the plan's slot already has
the newest stamp, sets its stamp to the newest other stamp + 1 second (deterministic, never in the future). On Michael's
file `MakeLastPlayed` is refused for slots 1-4 and a no-op for slot 5 (tested). Status: **candidate, not confirmed, no
source**. A file written with `AllowUnconfirmedLastPlayed` would pass check (c) afterwards; it is the writer's own
output and must not be taken as evidence. Settling it is in-game check 2 below, which also tells whether the load menu
still lists every character.

## Checks after writing (each adds a line to `WriteResult.Checks`; any failure moves the output to `<out>.rejected`)

1. Edit log (`DsrByteEditor`): every changed plaintext byte lies inside a recorded write; menu writes only inside the
   slot's 400-byte record and, with `MakeLastPlayed`, `+0x49`. No byte moves (all fields are fixed-size).
2. Raw file: same length; every byte outside the re-encrypted entries identical; each re-encrypted entry keeps offset,
   size and IV; the BND4 entry table re-proves against SoulsFormats.
3. Output container: every MD5 and length prefix valid; every untouched entry decrypts byte-identical to the input;
   each edited entry decrypts to exactly the plaintext the writer built.
4. Re-read with `DsrSaveReader`: name, stats, SL, souls; play time, deaths and bosses unchanged; the inventory equals
   the plan (category, id, quantity, level, infusion as a multiset); each plan item sits in the record the writer chose;
   the loadout equals the plan and each equipped slot points at that record; counters, high-water, every equipment
   pointer and the quick-item copy satisfy the input rules again; no hand or armour slot empty, no two hands share a
   record; the reader shows **no warning it did not show for the input**; the menu record agrees (name, SL, souls
   earned); `+0x49` equals the plan's slot (or is unchanged without `MakeLastPlayed`); every other character still reads
   with the same slot, name, SL and play time.

## Refusals (Ok = false, nothing written)

Input: output = input; unreadable or non-DSR file; any MD5 or length prefix wrong; file size not 0x4204D0; BND4 entry
table that does not match SoulsFormats; USER_DATA010 missing; slot outside 1-10; free slot (creating characters is not
supported); character block not at the fixed offsets (anchor shifted) or inventory not at `+0x360`; class byte not 0-9;
name copies differ; menu record does not hold the character's name, SL and souls earned; with `Items`: the inventory does
not validate (list above; the DSRSave sample is refused here because its counters were not maintained by that editor);
with `MakeLastPlayed`: the last-played reading does not validate, or it validates but the file cannot tell it apart from
"highest occupied slot" / "characters - 1" and the write would change something (all of Michael's slots but 5), unless
`DsrWriterOptions.AllowUnconfirmedLastPlayed`.
Plan: wrong game; empty, over-13-unit, control/surrogate name; not 8 stats; a stat outside 1-99; SL that does not fit
the formula; SL without stats that differs from the current formula; SL below 1; souls outside 0-999,999,999; unknown
weapon / armour / ring / goods / spell / ammo ids (not a DS1R row, or base not in the item table, e.g. DS3 mod ids);
wrong category (goods vs spell, ammo vs weapon); a Pyromancy Flame level row instead of base + Upgrade; an infusion
that does not match the row, on an uninfusable weapon, on armour/rings/goods; an upgrade above the row's maximum (+16,
Crystal +6, boss weapon +6, armour +11) or on rings/goods/ammo; Fists or bare armour in the plan; quantity < 1, above the
stack cap (goods 100, ammo 1000) or > 1 for weapons/armour/rings; a stackable item listed twice; removing a spell;
`Equipped` without `Items`; an equip index outside `Items`; an item that does not fit its slot (helm in the chest, ring
or ammo in a hand); one item in two slots; the same ring twice; more than 2 per hand or 2 rings; array or key area full.
Any unexpected exception inside the writer becomes a Problem instead of being thrown.

## Warnings (written, but Michael should know)

Stats changed (base HP/stamina follow the tables; an effect on the max is left for the game); HP/stamina not written
because the input's base disagreed with the table; stats lowered (DSR has no respec); items and key items removed (grouped);
reinforcement changed on a held record; equipped or quick-slotted items removed and their slots emptied; selected quick
item moved; placeholders added; weapon-level byte raised; sort key unknown (written 0); `MakeLastPlayed` inferred.

## Needs in-game check (ordered by risk)

1. **An edited slot loads at all** (no inner checksum; the last u32 and the slot header table untouched). Test: load
   MIKEBTC after a scalars-only write (name/souls), quit, reload. This also settles save-dsr.md open question 6.
2. **Continue loads the `MakeLastPlayed` slot** (`+0x49` and the save stamp), and the load menu still lists all five
   characters. Until this passes the default writer refuses `MakeLastPlayed` on Michael's file (see "Last-played slot").
   Test: write `MakeLastPlayed` for slot 1 on a copy with `DsrWriterOptions.AllowUnconfirmedLastPlayed = true`, start the
   game: the load menu must still show all 5 characters, and Continue should load Plato (Knight), not HAVAL. Cheaper
   alternative: in game, load Plato (slot 1), rest at a bonfire, quit, copy the file: if `+0x49` then reads 0 (and HAVAL is
   still slot 5), the reading is confirmed on a game-written file and the writer accepts it without the option.
3. **Added and removed records**: the counters at `+0x354/+0x358` and the high-water mark are right, hole records are
   accepted, new key items appear under Key Items (and a hole in the key area is accepted). Test: add a Claymore +5 and a
   Basement Key, remove a Black Separation Crystal; check the inventory, rest, quit, reload.
4. **Equipment**: new weapons/armour/rings worn as planned; empty hands show Fists; a new Fists/bare-piece placeholder is
   accepted. Weight, stats and the character model should update on load.
5. **Durability** of new items (table value, Crystal a tenth) shows full; **sort key 0** only changes menu order.
6. **HP/stamina**: the base max HP/stamina are written from DSRSave's tables (observed on 6 characters); check that HP
   and stamina bars show the new VIT/END values, and that MIKEBTC's max HP effect (+10%) is recomputed.
7. **Weapon-level byte**: raised only; matters for matchmaking (DSRSave: anti-cheat compares weapons with it).
8. **Removed quick item**: the selected quick item falls back as written.
9. Stats below the class start or lowered, a raised weapon level and edited items are a ban risk on FromSoftware's
   servers: use an edited character offline (or on Seamless Co-op / the Collection server).

## Self-test (2026-10-29, on copies of the real saves)

First author's run, before the verification below. Items 6 and 7 used `MakeLastPlayed`, which the default writer now
refuses on this file (slots 1-4); items 1-5 still hold and are re-covered by the xUnit harness.

Program: `/tmp/work-dsrw/scratch/dsrw-selftest` (scratch, not committed); input copied to `scratch/in`, outputs in
`scratch/out`. `data/saves/DRAKS0005.sl2` SHA-256 checked unchanged after the run. Result: **255 checks pass, 0 fail**.
1. No-op plan and identity plan (every field = current, `Items` = current list, `Equipped` = current loadout) on all 5
   characters: output file byte-identical, no entry changed. The Migrator's own plan for each character into its own
   slot (Import -> Plan): byte-identical too.
2. Name + stats (VIT +1, STR +2) + SL + souls (+12,345) on all 5: only the slot and USER_DATA010 change; 21-25 slot bytes
   and 10-11 menu bytes; re-read matches; inventory, deaths and bosses unchanged. Souls to 0 on all 5.
3. Items on all 5: remove a goods item, raise a quantity, reinforce a held Straight Sword Hilt to +6 (same record), add
   Claymore +5, Longsword [Crystal] +3, Grass Crest Shield, Pyromancy Flame +4, the Elite Knight set (helm +2), Ring of
   Favor and Protection, Ring of Steel Protection, 50 Standard Bolts, 7 Green Blossoms and the Basement Key (key area);
   equip R1 Claymore, L1 shield, L2 empty, the four armour pieces and both rings. Re-read matches; the weapon level
   rises 5 -> 13 (Crystal +3 = 10 + 3). A chained second write restores the original list and loadout exactly
   (inventory and loadout equal the input's). Removing the equipped Battle Axe +3 and the quick-slotted Estus and Soapstone
   without a loadout empties R1 (Fists) and the quick slots, and the copy follows. Bulk: 168 weapons added in one plan
   (36 row-name rows are not in the item table and are refused). 2100 extra Daggers: refused as full.
4. Every write: untouched entries decrypt byte-identical, raw bytes outside the changed entries identical, MD5s valid.
   An independent Python check (own BND4 walk, AES and MD5; not the C# code) re-walked all 56 outputs: entry offsets,
   IVs, MD5s, length prefixes and padding; raw bytes outside the edited entries; counters, high-water, order fields,
   every equipment pointer, distinct hand records, the quick-item copy, the name copies, the SL formula, the menu
   record, menu bytes only inside occupied records or `+0x49`, and `+0x49` = newest stamp: **56 pass, 0 fail**.
5. Refusals (46 plan cases + output = input + too many items): the plan cases listed under Refusals, plus the DSRSave sample's items (counters do not
   validate) and a crafted copy whose `+0x49` names slot 2. Removing an added spell is refused.
6. `MakeLastPlayed` on all 5: 1 menu byte + 6-7 stamp bytes, except slot 5 (already last: byte-identical); chained to
   slot 1 afterwards validates again.
7. DS3 -> DSR: each of the three DS30000.sl2 characters planned by the Migrator into MIKEBTC's slot (Warrior row) with
   `MakeLastPlayed` writes and verifies (e.g. 23 items: 15 kept records, the Battle Axe reinforced back to +0, 8 new,
   53 removed).
The 87 xUnit tests in `tests/DSCollection.Core.Tests` pass with the changed reader files.

## Adversarial verification (2026-10-29, second agent)

Harness: `tests/DSCollection.Core.Tests/Writers/dsrWriterTests.cs` (xUnit, 9 tests; SKIPS when data/saves has no DSR save).
It runs on copies of every DSR save in `data/saves` (and of any in `DSRW_EXTRA`, used here for the DSRSave sample), for
every occupied slot, and checks each output with (1) its own decoder (own BND4 walk, AES-CBC, MD5, offsets from this page
and save-dsr.md; it calls no writer/container/layout code), (2) a byte whitelist (a plaintext byte may change only inside
a field the plan touches; untouched entries raw-identical; IV, offset, size, length prefix, padding kept; MD5 valid),
(3) a DSRSave reference model (its name/stat/HP/souls setters and `addItem` + `calibrateWeaponLevel`, moved into this
frame) that must agree byte for byte outside a named list of deliberate differences, and (4) `DsrSaveReader`.
`data/saves/DRAKS0005.sl2` SHA-256 is checked unchanged at the end.

Run with `DSRW_SCALAR=120 DSRW_INV=60 DSRW_CHAIN=25`, seeds 1 and 2, Michael's file + the DSRSave sample: all pass.
Per seed: ~720 random name/stats/SL/souls/MakeLastPlayed plans; 300 random inventory + equipment plans (removals,
quantity and level changes, up to 400 additions, random loadouts) plus 60 refused on the sample (counters invalid);
125 chained writes (each output is the next input) ending in a write back to the original list (multiset restored);
30 add-only plans equal to DSRSave's `addItem` outside the counters and the sort key; array limits (exactly 2048 records
accepted, high-water 2047; one more refused; a full array that needs a new Fists record refused; all 44 key items;
an empty list); 383 invalid plans and 21 crafted bad inputs (MD5, length prefix, BND4 magic, truncation, name copies,
class byte, menu record, anchor, Fists, counters, high-water, order field, equipment pointer, quick copy, record type,
`+0x49`, stamp version, stamp tie) all refused with no file left behind. Default suite (40/24/10): 112 of 112 tests pass.
Mutation check: eight injected writer bugs (counters, name copy, souls earned, hole pattern, menu SL, equipment id after
reinforcement, max HP) each make the harness fail.

Defects found and fixed: (1) boss/unique weapon variant rows read as infusions (writer refused them; reader mislabelled
them), see "Resolving plan items"; (2) base HP/stamina left inconsistent with a changed VIT/END, see "HP and stamina";
(3) `MakeLastPlayed` accepted on files that cannot confirm the `+0x49` reading, see "Last-played slot"; (4) emptying R1
could move R2's Fists placeholder to another record (harmless, but an unneeded change), now each hand keeps its own.
Deliberate differences from DSRSave that remain: the writer maintains `+0x354/+0x358` (DSRSave does not), stores the
file's sort key in new records (DSRSave 0), raises souls earned with the souls (souls_givifier), leaves the bytes after a
name's terminator as they were (DSRSave zero-fills 34 bytes, which also clears the u32 at `+0x198` that reads 1 on every
character), does not set current HP to 0x0A0A, and uses the game's hole pattern instead of DSRSave's all-0xFF one. DSRSave's
`addItem` rewrites its own variant entries (e.g. 1151600) to the base row (its infusion setter), and rates 1412xxx/1508xxx
weapons 0 for the weapon level (catalogue miss); the writer keeps the row and rates them like every +5 weapon.

## Sources

- Piroshkiv/DSRSave @ 69f926a (Apache-2.0), web editor `ds1-save-editor/src/apps/ds1/lib/`: `Inventory.ts` (key area
  0-63, `addItem` (order = index, durability, Crystal / 10), `deleteItem`, `updateItemsNumber` at 0xE370, `weaponLevel`
  0x179 and `getWeaponLevel`, `getMaxUpgradeForInfusion`, `EQUIPMENT_SLOTS`, Pyromancy Flame and Artorias id rules),
  `Character.ts` (name copies 0x108/0x18C, stats, `hp`/`stamina` setters), `constants.ts` (`VIT_TO_HP`, `END_TO_STAMINA`,
  copied into `DsrSaveWriter`), `SaveFileEditor.ts` (re-encryption with the stored IV,
  outer MD5 only), `slotDuplicator.ts` (menu occupancy and 400-byte records; "the load screen entry is cosmetic and the
  game rewrites it"); `public/json/items.json` (last changed in bfc40d2) -> `DsrItemTable.cs`. Its offsets are this
  repo's + 0x10.
- jtesta/souls_givifier @ bbaf104: souls range, souls earned raised with the souls.
- mi5hmash/SL2Bonfire @ 5eb6c22: 13-character names.
- darthdemono/sl2-analyzer, alfizari/Dark-Souls-Remastered-Save-Editor, tarvitz/dsfp: read for a last-played field (none).
- `docs/research/save-dsr.md` (reader layout and verification), `docs/milestone1-results.md` (Michael's file, copy time).
