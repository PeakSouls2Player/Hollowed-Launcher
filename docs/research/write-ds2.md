# Writing a Dark Souls II: SotFS save (Ds2SaveWriter)

`DSCollection.Core.Games.Ds2.Ds2SaveWriter` (implements `ISaveWriter`) puts one `WritePlan` into one character slot of a
DS2 SotFS PC save (`DS2SOFS0000.sl2`) and writes a **new** file. The input is opened read-only and is never written. A
plan whose output path is the input path is refused, and so is one whose output reaches the input through a symbolic link
in any path component (file or directory; review fix). A hard link to the input is accepted: the output is renamed into
place, so the input's bytes cannot change (adversarial test G).
The read side, with the offsets this page builds on, is in `docs/research/save-ds2.md`. This page covers what the writer
adds: what it writes where, the new layout facts it relies on, the checks it runs, what it refuses, and what only the
game can confirm.

Written 2026-10-29. Files, all in `src/DSCollection.Core/Games/Ds2/`:

- `Ds2SaveWriter.cs`: plan to bytes, the checks, `Ds2WriterOptions`, and `CurrentPlan(path, slot)`, the plan that
  reproduces a slot exactly. It leaves out `Stats`/`SoulLevel` when the slot's SL is not sum − 53 (Michael's slot 4), and
  `Name`/`Stats`/`SoulLevel` when a summary does not mirror the character (the sample's Nele), because the writer would
  refuse those fields (review fix). On a slot whose lists have gaps, writing it closes the gaps (the only change).
- `Ds2EquipTable.cs`: the 42 equip slots, mapping each id-array entry to its index-table entry.
- `Ds2SaveContainer.cs`: where each encrypted entry sits in the file, and re-encryption with the entry's own IV.
- `Ds2SaveLayout.cs`: new constants only. The reader's behaviour is unchanged.

Labels (Michael's REA method):

| Label | Meaning |
|---|---|
| **observed** | Seen in Michael's `DS2SOFS0000.sl2` (4 used slots), or in the alfizari sample save (6 slots; see save-ds2.md). Says which. |
| **source** | Taken from another tool and not contradicted by the saves. |
| **inferred** | My own reasoning from observed facts. |
| **unknown** | Not located, or not checked. |

Nobody can run the game here. So every claim about how the game *reacts* to a written file is a "needs in-game check".
The list is at the end.

**Slot numbering.** `WritePlan.Slot` is the Data List slot 1-10, the numbering `Ds2SaveReader` gives `GameCharacter.Slot`
(and the numbering `Migrator` passes on). A plan for an empty slot (summary soul level 0) is refused. Creating a
character is not supported.

## Plan fields

| `WritePlan` field | Written where | Status |
|---|---|---|
| `Name` | Character `+0x3C4`, and summary record `+0x36` in both `USER_DATA000` and `USER_DATA022`. UTF-16, 0-terminated. The old name's span is cleared first (SaveDev's `WriteName`). | The layout is Michael's (SaveDev, verified by him) and three other tools. 1-13 UTF-16 units, no NUL, control character or surrogate. A plan that repeats the current name, even the blank name of slot 4, is not an edit. |
| `Stats` | 9 u16 at character `+0x24` in **save order** VGR END VIT ATN STR DEX **INT FTH ADP**. The plan uses menu order (`StatTranslator.StatNames(Ds2)` = VGR END VIT ATN STR DEX ADP INT FTH), and the writer maps it through the reader's offsets. The same 18 bytes are copied to summary `+0x20` in both copies. | Verified layout (save-ds2.md; SaveDev's comment has the wrong order, milestone 1). Each stat 1-99. |
| `SoulLevel` | Character `+0x3C` (u32) and summary `+0x80` (u16), both copies. | **SL = sum − 53** (verified on every class). With `Stats`, a given SL must equal sum − 53. Without `Stats`, it must equal the slot's current sum − 53 and nothing is written. The writer never writes an SL that disagrees with the stats. An SL below 1 is refused. |
| `Souls` | Character `+0x40`. Soul memory: both u32 counters `+0x44` / `+0x48`. | 0-999,999,999 (SaveDev's cap). Soul memory follows SaveDev's rule (souls given count as earned), applied to the **increase** only: each counter += max(0, new − old souls), capped at 999,999,999, then raised to at least the souls held. Re-applying the same plan therefore changes nothing (self-test). Souls going down leaves soul memory alone. A counter is **never lowered**: one that is already above 999,999,999 (an edited save) is kept (review fix; before it, repeating the current souls lowered such a counter, and the writer's own check then rejected the file). |
| `Items` | Main list (character `+0x1E30`), key list (`+0x10E34`), the equip-id array (`+0x190`-`+0x240`) and the equip index table (`+0x11E34`). | See "Items". |
| `Equipped` | R1-R3, L1-L3, head/chest/hands/legs and rings 1-4, in the id array and the index table. | See "Equipment". |
| `MakeLastPlayed` | u32 at Data List block `+0x20`: `USER_DATA000+0x370` and `USER_DATA022+0x24`. | **Inferred, no source.** See "Last-played slot". |

Never written: starting class, gender, covenant, NG+ counter, deaths, play time, HP, event flags, bonfires, the
`USER_DATA000` equip pattern, `USER_DATA021`, any world entry (`USER_DATA011`-`020`), and the other nine slots.

## Container

- **What can change**: `USER_DATA00N` (the plan's slot), `USER_DATA000` and `USER_DATA022` (the two Data List copies).
  An entry whose plaintext did not change is not re-encrypted: its stored bytes are copied as they are. A no-op plan
  writes a file byte-identical to the input (self-test).
- **Re-encryption**: AES-128-CBC with SoulsFormats' Scholar key and the entry's **original IV**, then MD5(IV + ciphertext)
  in front.
  - The plaintext keeps its length (length prefix and padding included), so every entry keeps its offset and size, and
    the BND4 header is untouched.
  - Sources: Michael's `SaveDev.cs` (in-place replacement of the edited entries; it uses a fresh IV) and alfizari
    `src/pc.py` `encrypt_sl2_data` (keeps `self._iv`).
  - `SL2Decryptor.EncryptSL2File` is not used, because it draws a random IV.
- **Locating an entry**: SoulsFormats `BND4.Read` gives each entry's encrypted bytes. Each blob must occur exactly once
  in the file, and no two blobs may overlap; otherwise the write is refused. Michael's SaveDev uses the same find-once rule.
- **Refused containers**: a stored MD5 that does not match, an impossible length prefix, and a file that is not a SotFS
  save. DS3 and DSR saves are refused by `Ds2SaveFile.Parse`'s key check (self-test: `DS30000.sl2`, `DRAKS0005.sl2`).

## New layout facts the writer relies on

All offsets include the 4-byte length prefix, as in save-ds2.md.

### Inventory block

| Offset | What | Label |
|---|---|---|
| `+0x1E10` | Block header: u32 type `0x0A`, u32 version `0x6C`, u32 size `0x100BC`. That size ends the block at `+0x11ED8`. Then 20 zero bytes. | observed (all 10 characters). The writer refuses when the type or size differs. |
| `+0x1E30` | Main list: 16-byte records, **contiguous from record 0, with no gaps**, in acquisition order (starting gear first). Empty records are all zero. | observed. Every game-written character has no gaps. The sample's editor-made Nele has 3 empty records inside her main list and 9 inside her key list (3 and 5 gap runs; observed, review recount; an earlier version of this page said 426). alfizari's `delete_item` zeroes a record in place, which is the likely cause (inferred). |
| `+0x10E20`-`+0x10E30` | One more 16-byte record space. It is zero on all 10 characters. | The writer never writes it and refuses when it is not zero. Its role is unknown: the main list may hold 3840 records (see the index rule below), but sl2-analyzer and alfizari end the list at `0x10E1C` (= `+0x10E20`), so the writer uses 3839. |
| `+0x10E30` | 4 bytes, varying: `00 FF 00 00` / `00 00 00 00` / `FF FF 00 00`. | unknown, never written |
| `+0x10E34` | Key list, 252 records: gestures (63M) first, then key items, in acquisition order. | observed |
| `+0x11DF4`-`+0x11E34` | Zero. | observed |
| **`+0x11E34`** | **Equip index table**: 42 u16, one per equip slot, holding the **global record index** of the equipped record (`0xFFFF` = empty). Order: R1 L1 R2 L2 R3 L3, head chest hands legs, ring 1-4, arrow 1-2, bolt 1-2, quick item 1-10, spell 1-14. | **observed**: on all 10 characters, every entry points at a record whose id equals the id array's value (armor + 10,000,000), and every `0xFFFF` has an empty id. The ring/ammo order was confirmed on Nele (four rings, two arrows equipped). |
| `+0x11E88` | 8 u16 **gesture shortcuts**: `0x0F00`-`0x0F07` on every character. | observed. The writer remaps them like the equip table. |
| after `+0x11E98` | Zero on 9 characters; an f32 (16726.6) on Nele. | unknown, never written |

**Global record index** (observed): main-list record *p* is *p*; key-list record *k* is `0x0F00 + k`. The gestures
`0x0F00`-`0x0F07` are key-list records 0-7 on every character.

**Hands, careful** (observed): the id array at `+0x190` is ordered L1 R1 L2 R2 L3 R3 (the reader's order, backed by
DS2S-META). The index table is ordered **R1 L1 R2 L2 R3 L3**. Examples:

- MIKE: index entry 0 points at the Scimitar, which the id array holds at R1.
- ACHILLES: index entry 1 points at the Iron Parma, which the id array holds at L1.
- The fresh Sorcerer: index entries 0 and 2 point at the staff and the dagger, which the id array holds at R1 and R2.

**Spell array length**: the index table has exactly 14 spell entries between the quick items and the gesture
shortcuts. This answers save-ds2.md open question 4 (10 or 14) with **14** (observed, structural). The reader's warning
text was not changed.

**Empty ids** (observed): bare hand 3400000; naked armor 11001100 + piece; -1 for rings, ammo, quick items and spells.
Never-saved new characters in the sample hold 0 instead of -1, and the writer accepts both. When it empties a slot it
writes the game's own value.

**Armor piece** = id % 100: 00 head, 01 chest, 02 hands, 03 legs. Observed on all 458 named armor rows of the DS2S
`ItemParam` row names, and on every equipped piece.

### Summary (Data List) records

| Where | What | Label |
|---|---|---|
| `USER_DATA000+0x350` / `USER_DATA022+0x4` | Block header: u32 type 4, u32 version (`0x6D` in 000, `0x6E` in 022 on both saves), u32 size `0x1370`. Then 20 zero bytes. Then at block `+0x20` **u32 last slot**, and at `+0x24` u32 slot count (10). | observed, both saves |
| record `−0x154` | The record really starts here: 0x1F0 bytes from base − 0x154 to base + 0x9C (face data first). | observed |
| record `−0xB0` | `USER_DATA022`: a **byte copy of character `+0x190`-`+0x240`** (equip ids incl. spells). `USER_DATA000` holds bare hands, naked armor and -1 here on every slot of both saves. | observed |
| record `+0x00`-`+0x20` | a copy of character `+0x240`-`+0x260` (an unknown table) | observed, never written |
| record `+0x20` | stats (9 u16, save order) + 2 more u16 copied from character `+0x36` / `+0x38` | observed. The writer writes only the 9 stats. |
| record `+0x80`, `+0x82` | u16 SL, u8 class | observed |

So the writer updates `USER_DATA022`'s equip copy whenever it changes the character's equip ids, **but only if** that
copy mirrored the character before the write. Otherwise it leaves the copy and warns. `USER_DATA000`'s pattern is left
alone (warning). The title-screen preview may use either copy (unknown).

## Items (`WritePlan.Items`: the slot's inventory becomes exactly this list)

**Before anything is written, the slot's inventory must validate.** Otherwise the write is refused:

- the block header;
- the zero gap between the lists;
- no record with id 0 or -1 that has other bytes set;
- every one of the 42 index entries points at a record whose id matches the id array, or is `0xFFFF` with an empty id;
- every gesture shortcut points at a gesture in the key list.

Gaps in a list are accepted, with a warning: the rewrite closes them.

**Resolving each `PlannedItem`** (refused otherwise):

- **Category**: `Category` must equal `Ds2ItemNames.Categorize(Id)` (Michael's id ranges).
- **Known ids**: the id must be one of:
  - named in the DS2S row names (`ItemParam`/`RingParam`/`SpellParam`/`ArmorParam`);
  - already held by this slot (Michael's unnamed 60357000, 60358000, 8103000, 54014000; the sample's editor ids 9000084xx);
  - in an **Echoes of Lordran mod range**: weapons 7,000,000-9,999,999, shields 17,000,000-19,999,999, goods
    52,000,000-59,999,999 and 66,000,000-66,999,999. These come from the task brief and `ds2-re-notes.md` ("we use 18M",
    "we use 66M"); there is no list of the mod's ids here, so this is **inferred**. Mod ids are on by default
    (Michael: mods are required); `Ds2WriterOptions.AllowModIds = false` refuses them. Each write lists the mod ids it
    accepted in a warning.
- **Quantity**:
  - Weapons, armor, rings and spells are one record per piece, so `Quantity` must be 1. List each piece separately.
  - Goods, ammo and gestures take 1-99. alfizari's editor caps every stack at 99 (source); the real cap per item is
    unknown. A stack the slot already holds may keep a larger count (the sample has 903 arrows).
  - The same goods id twice in a plan is refused (one stack per id, observed).
- **Upgrade**:
  - Weapons and armor take 0-10, written to record byte +12.
  - Rings carry +N in the id, so their upgrade must be 0; spells and goods must be 0 too.
  - Above +5 on a weapon gives a warning: the writer does not know which weapons stop at +5.
- **Infusion**: a name from `Ds2SaveReader.InfusionNames` (0 Normal … 9 Mundane; DS2S-META + sl2-analyzer), `null`, or
  `Unknown(n)` for a byte that a weapon of the slot already holds (enforced since the review; before it any `Unknown(n)`
  was written). Names are matched ignoring case and compared in their canonical form after the write (review fix: "fire"
  was written as Fire and then failed the writer's own check). Only weapons take one. Whether a given weapon can be infused is not
  checked; the migrator labels that as inferred.
- **Gestures** (63M) cannot be added: they are learned in game.

**Matching plan items with what the slot holds.** One plan item reuses one existing record with the same id, chosen in
this order:

1. the record already in the equip slot the plan puts that item into;
2. a record that is currently equipped anywhere (hands, armor, rings, ammo, quick items, spells);
3. a record with the same upgrade and infusion;
4. any record with the same id.

A reused record keeps all 16 bytes, durability included. Only the quantity (low u16 of +8), the upgrade (+12) and the
infusion (+13) are set to the plan's values. When a goods record's +8 is not a plain count, a quantity change is
refused: the Estus Flask keeps charges in +10/+11, and the Dragon Head/Torso Stones hold an f32 there. This rule keeps
duplicates stable: Michael's slot 3 holds two 21100103 legs, and the equipped one (record 13) is the one kept.

**Gestures the plan leaves out are kept**, with a warning. They are not inventory a character carries between games.
Every other held record the plan does not match is **removed**.

**New records.** The id goes at +0 and +4 is 0 (observed in every game-written record). What goes at +8 depends on the
category:

- Goods/ammo: the count as a u32.
- Weapons, armor and rings: an f32 **durability**. The save does not hold maximum durability and no param file is here.
  - If any occupied slot of the input file holds the same id, the writer uses the highest durability stored for it.
    Observed: fresh items hold their maximum, e.g. the Swordsman's Scimitar 40, Shortsword 60, Life Ring 120.
  - Otherwise it uses `Ds2WriterOptions.NewItemDurability`, **default 30** (inferred: 30 is the third most common value
    among the 2,536 weapon/armor/ring records of both saves, and below most real maximums). The writer warns on each such
    item.
  - Resting at a bonfire restores durability (source: <https://darksouls2.wiki.gg/wiki/Durability>), so a value below
    the maximum fixes itself. What the game does with a value above an item's maximum is unknown.
  - `NewItemDurability = null` refuses such items instead.
- Spells: the +8 value is not understood (observed 0-99 and packed bytes). It is copied from a same-id record in the
  file, or else the spell is refused.
- Estus Flask rows (60155000-60155099, 60156000) are never created, only kept.

Byte +12 is the upgrade and +13 the infusion.

**Which list a new record goes to:**

- The list where an occupied slot of the file already holds that id (observed beats the table below).
- Otherwise the key list for ids in `Ds2SaveWriter.KeyListIds`. That table is the union of sl2-analyzer
  `db_ds2/key.json` and alfizari `Resources/Json/key.json`, minus the consumables that the game-played sample character
  keeps in the main list: both spices, both Smooth & Silky Stones, Soul Vessel and Eye of the Priestess.
- Otherwise the main list.

**Rebuilding.** Each list becomes the kept records in their old order, followed by the new records in plan order. It is
written contiguously from record 0, and the rest of the list is zeroed (observed: the game's lists have no gaps).
The layout has room for 3839 main + 252 key records, but the game's bag holds fewer main-list items: 1,788 in vanilla
DS2, 3,836 with the Collection's invcap loader, and a save over that makes every pickup fail. So the writer caps the main
list at `Ds2WriterOptions.MainListCapacity` (default 1,788; Collection writes, i.e. SaveWriteStep and `dsc write` with mod
ids allowed, pass 3,836) and refuses a plan that does not fit (self-test: 3840 weapons). The index table
and the gesture shortcuts are rewritten with each kept record's new index. An equip slot whose record was removed is
emptied: the index becomes `0xFFFF` and the id becomes the game's empty value. A warning lists these slots.

## Equipment (`WritePlan.Equipped`)

`PlannedLoadout` values are indexes into `WritePlan.Items`. `Equipped` without `Items` is refused.

- Shape: 3 right, 3 left and 4 ring slots, or refused.
- Hands must hold a weapon (shields and catalysts are weapons in DS2 ids); each armor slot an armor piece of that slot
  (id % 100); each ring slot a ring.
- One item cannot fill two slots.
- `null` empties the slot.
- Two rings with the same base (id / 10) give a warning (whether the game allows it is unknown).
- Stat requirements, two-handing and equip load are not checked (warning).
- Ammo, quick items and spells are not in `PlannedLoadout`. They stay as they are, remapped to the kept record, or are
  emptied when their item is removed. Spells stay as they are unless `WritePlan.Attuned` is set, which rewrites all 14 spell slots (ds2-attunement.md).

For every planned slot the writer writes both places: the id array (ItemParam id; ArmorParam id = ItemParam − 10,000,000
for armor) and the index table (the record's new global index). After that comes `USER_DATA022`'s summary copy, as above.

## Last-played slot (`MakeLastPlayed`)

**Where (inferred, no source):** u32 at Data List block `+0x20`, the field just before the slot count (10):

- `USER_DATA000+0x370`
- `USER_DATA022+0x24`

It is a 0-based slot index. The writer writes `Slot − 1` into both copies.

Evidence:

- Michael's save reads **1** in both copies. That is slot 2, ACHILLES. ACHILLES has the most play time (32:21). Michael
  edited it last with SaveDev `--light-all`, and its bonfire table shows that the game saved it again after that edit:
  86 of 87 entries are lit, while SaveDev lights all of them. So it was loaded after the edit. **Inferred.**
- The alfizari sample reads **5** in both copies. That is slot 6, named "final test", the last of five new test
  characters. **Inferred.** A 1-based reading would name slot 5, "wdwwahm" on the sample and MIKE on Michael's save,
  which fits neither story as well.
- DS3 keeps the same kind of field 0-based (er-save-manager `_LAST_SLOT_OFFSET = 0xFE8`, see write-ds3.md). This is an
  analogy only.
- No DS2 tool I read touches this field. I checked alfizari, sl2-analyzer, DS2S-META (whose in-memory
  `PlayerBaseMisc.SaveSlot = 0x18A8` is never used) and SaveDev.

Guards (the write is refused when one fails):

- both block headers are (4, \*, 0x1370) with slot count 10 at `+0x24`;
- the two copies agree;
- the current value is 0-9.

The writer warns when the current value names an empty slot. A wrong reading could make Continue load another slot, or
nothing. That is the first in-game check below.

## Checks after writing

Each check adds a line to `WriteResult.Checks`. Any failure makes `Ok` false; the file is then kept as
`<output>.rejected` (not at the output path) unless `KeepRejectedOutput = false`.

1. **Before encryption**, for each edited plaintext (character entry and both summaries), every changed byte must lie in
   a range this plan may touch:
   - attributes and SL with `Stats`;
   - souls and soul memory with `Souls`;
   - the name span with `Name`;
   - the equip ids, both lists and the index table with `Items`;
   - in the summaries: the record's stats, name, SL and equip copy, and the last-slot u32.
2. The raw file has the same length, and every byte outside the re-encrypted blobs is identical to the input.
3. The output container parses:
   - every MD5 is valid and every blob is found exactly once;
   - every untouched entry is byte-identical both encrypted and decrypted;
   - each edited entry decrypts to exactly the built plaintext and keeps its IV.
4. Re-read with `Ds2SaveReader`:
   - name, the 9 stats by name, SL = sum − 53 in the character and both summaries, both summaries' stats, souls;
   - both soul-memory counters ≥ souls, and soul memory not lower than before;
   - the inventory equals the plan as a multiset of (category, id, quantity, upgrade, infusion), plus the kept gestures;
   - every rebuilt record is byte-equal to what was built;
   - the index table and gesture shortcuts validate again;
   - every planned equip slot holds exactly the planned record;
   - the last-slot field holds `Slot − 1` in both copies;
   - **all other slots read exactly as before** (JSON of `GameCharacter`).
5. The input file is byte-identical on disk before and after.

## Refusals (each gives `Ok = false` and a `Problems` line; nothing is written)

- **Plan**:
  - the wrong game;
  - a slot outside 1-10, or an empty slot;
  - output = input, or a link to it.
- **Container**: not a SotFS save (DS3/DSR/vanilla DS2 key check); an MD5 mismatch; a blob that is not unique.
- **Name**: 0 or more than 13 characters (SaveDev's limit); NUL, control or surrogate characters; a summary name that
  differs from the character's (SaveDev's rule).
- **Stats**:
  - not 9 values, or a stat outside 1-99;
  - a resulting SL below 1;
  - a `SoulLevel` that is not sum − 53;
  - a `SoulLevel` without `Stats` that does not match the slot;
  - a summary whose attributes do not mirror the character (refused on the sample's edited Nele).
- **Souls**: below 0 or above 999,999,999.
- **Items**:
  - an unknown id (a mod-range id too, when `AllowModIds = false`);
  - the wrong category;
  - a quantity outside the rules;
  - an upgrade above 10, or an upgrade on a ring, goods or spell;
  - an unknown infusion (also `Unknown(n)` when no weapon of the slot holds byte n), or an infusion on a non-weapon;
  - an armor id not ending in 00-03;
  - duplicate goods;
  - adding a gesture, an Estus Flask, or a spell with no same-id record in the file;
  - a new weapon/armor/ring with no durability source when `NewItemDurability = null`;
  - changing the quantity of a record whose +8 is not a plain count;
  - more records than a list holds;
  - an input inventory or index table that does not validate.
- **Equipped**: no `Items`; the wrong array sizes; an index outside `Items`; the wrong category or armor piece for the
  slot; one item in two slots.
- **MakeLastPlayed**: the block header, slot count or field does not validate, or the copies disagree.

Not refused, only warned: stats below the starting class's values (the game never makes them, but Michael's slot 4 has
all 1s); ATN lowered while spells are attuned; weapon upgrades above +5; two rings of one base; placeholder durability;
mod ids; gaps closed; equip slots emptied by a removal; gestures kept.

## Self-test (2026-10-29, `scratch/selftest`, outputs in `/tmp/ds2w-out`)

Inputs were copies: `data/saves/DS2SOFS0000.sl2`, and the alfizari sample rebuilt into a BND4 in milestone 1. The real
save's SHA-256 (`8a8ad45d6164fd9c…`) is the same before and after. 207 checks pass, 0 fail:

1. **No-op**: an empty plan on each of the 4 slots gives a file byte-identical to the input. So does the full identity
   plan from `CurrentPlan`: name, stats, souls, all items and the loadout.
   - Slot 4: its stats do not add up (SL 1, all stats 1). A plan with those `Stats` is refused; `CurrentPlan` now leaves
     them out, so its plan writes byte-identically (review).
   - Sample: the identity plan changes nothing on 5 of its 6 slots. On Nele it changes only `USER_DATA001`, by closing
     the editor's gaps (a warning).
2. **Stats, souls and name on every slot**: stats 20 15 18 12 25 22 14 10 11, SL 94, souls 12345, name "SharedN".
   - Everything reads back; soul memory ≥ souls.
   - Applying the same plan to the output changes no entry.
   - Also tested: souls lowered to 0; a 13-character name; "ACHILLES" → "Al", where the old characters after the
     terminator are cleared.
3. **Items**:
   - MIKE, in one plan:
     - remove the Blacksmith's Hammer (it was equipped R2);
     - Scimitar +1 → +5 Fire; Lifegem ×10 → ×4;
     - add a Longsword +3, an Elite Knight helm +2 and chest, a Ring of Blades, Radiant Lifegem ×7 and the mod weapon
       7,100,000;
     - add a Dagger, whose durability 60 is copied from slot 3;
     - add Lenigrast's Key, which goes to the key list after the 8 gestures because slot 2 keeps it there;
     - equip R1 Longsword, R2 Scimitar, L1 Shortsword, L2 the mod weapon, the helm and chest, ring 1 Ring of Blades,
       ring 2 Life Ring;
     - `MakeLastPlayed`.

     All of it reads back. `USER_DATA022`'s equip copy mirrors the new ids, and the identity plan of the written slot
     changes nothing.
   - Slot 3: drop one of the two legs (the equipped copy stays equipped, and the following indexes shift by one); drop
     both (legs unequipped, naked id written); empty inventory (only the 8 gestures remain, everything is unequipped).
   - Slot 4: its mod items are kept and a mod good 66,000,100 ×3 is added.
   - Sample Nele: remove all rings; her 4 equipped rings are emptied and her arrows stay.
4. **Untouched entries**: in every successful write, an independent decrypt of input and output shows that only
   `USER_DATA00N`, `000` and `022` differ, and the list matches `ChangedEntries`. Every other slot reads identically.
5. **Refusals**, each refused with a clear message:
   - **ids**: an unknown weapon id 1,234,567 and goods id 61,234,000; a mod id with `AllowModIds = false`; a Longsword
     with `NewItemDurability = null` (the Dagger in the same plan is accepted);
   - **stats**: VGR 100 or 0; SL 13 for sum − 53 = 12; SL without stats; 8 stats; slot 4's own SL with stats;
   - **items**: 3840 records; Lifegem ×100; duplicate goods; armor category on a weapon id; a weapon ×2; +11; a ring +1;
     "Crystal" infusion; an infused armor piece; adding Estus, a gesture or a spell;
   - **equipment**: a helm in the chest slot; one weapon in R1 and R2; index 999; a ring in a hand; `Equipped` without
     `Items`;
   - **name and souls**: 14 or 0 characters; 1,000,000,000 souls;
   - **slot and plan**: an empty slot 5; slot 0; a DS3 plan;
   - **files**: the DS3 and DSR files; output = input.

## Adversarial review (2026-10-29)

A second agent assumed the writer corrupts saves and tried to prove it. Harness:
`tests/DSCollection.Core.Tests/Writers/ds2WriterTests.cs` (xUnit; it **skips** when `data/saves/DS2SOFS0000.sl2` is absent;
extra inputs via `DS2W_EXTRA_SAVES`, iteration counts via `DS2W_SCALAR` / `DS2W_INVENTORY` / `DS2W_SEED`). It ran on copies
of Michael's save (4 slots) and of the alfizari sample rebuilt as a BND4 (6 slots), every occupied slot.

**How each output is checked** (independent of the writer's code):
- `Ds2Indep`, a decoder written from save-ds2.md and this page: its own BND4 header walk, AES-128-CBC with the key written
  out, MD5, and its own offsets and expected-state model. It never calls `Ds2SaveFile`, `Ds2SaveContainer`,
  `Ds2SaveLayout`, `Ds2EquipTable` or a writer helper.
- Checks: same length; BND4 header and every byte outside re-encrypted blobs identical; every MD5 valid; untouched entries
  identical encrypted and decrypted; edited entries keep IV, length prefix and padding; the changed entries are a subset
  of {slot, 000, 022} and equal `ChangedEntries`; a byte may change only where a field **the plan sets** lives (stricter
  than the writer's own list); name, stats (menu → save order), SL, souls, soul memory, both summaries and the last-slot
  field hold the expected values; the inventory is exactly the plan plus kept gestures, the lists are contiguous, kept
  records keep their bytes and order, new records follow the documented durability/+8/list rules; the 42-entry index
  table and 8 gesture shortcuts point at matching records, no record is equipped twice, planned slots hold a record with
  the planned upgrade/infusion, unplanned slots are only emptied when copies of that id were removed; USER_DATA022's equip
  copy keeps mirroring; every other slot's summary bytes are unchanged; `Ds2SaveReader` agrees with `Ds2Indep`; and
  re-applying the plan to the output changes nothing.
- **Reference editors**: for scalar plans the character entry is compared byte for byte with alfizari's `change_name` /
  `change_stats` / `change_souls` (src/ds2.py @ 4a804908) and both summaries with Michael's SaveDev edits. The only
  documented differences are soul memory (alfizari leaves it, SaveDev adds all souls given, this writer adds the
  increase) and the name tail (alfizari clears 16 characters; equal whenever the old tail is zero, which held on every
  slot). One appended goods record and one appended key item are byte-identical to alfizari's `add_items`; an appended
  weapon differs only in +4/+8 (alfizari copies them from the character's first weapon, so a Dagger would get a
  Scimitar's durability; this writer uses the same id's durability or the placeholder).
- **Mutation check of the harness**: making soul memory add all souls (SaveDev's rule) and dropping quick-item slots both
  pass the writer's own verification but are caught by the harness.

**Runs:** (a) empty plan and `CurrentPlan` on all 10 slots; (b) 30 random name/stats/souls/MakeLastPlayed plans per slot
(300) plus 13-/1-character names, all-99 stats and souls 0; (c) 10 random inventory + equipment plans per slot (drops,
upgrades 0-10, infusions, quantities, new weapons/armor/rings/goods/ammo/key items/spells/mod ids, random loadouts) plus
the empty inventory; the main list filled to exactly 3839 records on every slot (3840 refused) and every known key item
added; (e) 50+ invalid plans (all refused, nothing at the output path) plus wrong-game files and a corrupted MD5.
Result after the fixes: 10/10 tests pass; the originals' SHA-256 are unchanged.

**Defects found and fixed** (observed on copies):
1. **The input could be replaced.** An output path through a symlinked directory that leads to the input's folder was
   accepted (only a link at the last component was resolved); the final rename replaced the input file
   (SHA-256 8a8ad45d… → 7d95efdc… on a copy). Now every path component is resolved.
2. **Soul memory could be lowered**: a counter above 999,999,999 was cut to the cap even when the plan repeated the current
   souls (the writer's own check then rejected the file). Now a counter is never lowered.
3. **Lower-case infusion names** ("fire") were accepted, written as Fire, and then failed the writer's own read-back.
   The read-back now compares canonical names.
4. **`Unknown(n)` infusions** were written for any n on any weapon; now only for a byte a weapon of the slot holds.
5. **`CurrentPlan` did not always reproduce the slot**: on Michael's slot 4 (SL 1, all stats 1) it was refused. It now
   leaves out the fields the writer would refuse.
6. **A temporary file was left** when the final move failed (e.g. the output path is a directory). It is now removed.
7. This page said Nele had 426 gaps; she has 3 + 9 empty records (fixed above).

**Re-checked and upheld:** the index table's R1 L1 hand order against the L1 R1 id array; the 0x0F00 key-list base; the
summary copies (observed: USER_DATA022's record −0x154…+0x20 is a byte copy of character +0xEC…+0x260, USER_DATA000's
copies only +0xEC…+0x190 and +0x23A…+0x260); no u16 anywhere in the character or world entry equals the list counts on
all 10 characters, so no count field needs updating (observed); no internal checksum was found in the plaintexts, and
Michael's SaveDev-edited ACHILLES (outer MD5 only) was loaded and re-saved by the game (inferred from its bonfire table).
The last-slot u32 at block +0x20 is the **only** offset in USER_DATA000, 021 and 022 that reads 1 on Michael's save and 5
on the sample (u32, u16 or u8 search; a 1-based reading has no candidate at all). That raises confidence in the location
but it is still inferred: two saves, no tool documents it.

**Still open:**
- Everything under "Needs in-game check" below; nobody can load a file here.
- Two equal rings, weapons above +5, stacks above 99, durability above an item's maximum: what the game accepts.
- The key list cannot be filled to 252 through a plan (only ~31 known key ids exist), so that limit is tested only
  structurally.
- A hard link to the input as the output path is accepted (harmless, see above); a case-only different path on a
  case-sensitive file system is refused (conservative).

## Needs in-game check (nobody can run DS2 here)

1. **Continue loads the written slot after `MakeLastPlayed`.** The field location is inferred. If the title screen still
   continues another character, the field is something else. Test: write slot 1 with `MakeLastPlayed` and press
   Continue.
2. **Name, stats, SL and souls** show in the status screen and on the Data List as written. The layout is verified, but
   no file this writer made has been loaded.
3. **Current HP** (`+0x4C`) is not touched. After a VGR change, check that the game clamps or refills it.
4. **The rebuilt inventory loads**: compacted lists, appended records, records removed from the middle, and the remapped
   index table.
   - Every item shows with its upgrade and infusion.
   - Equipped weapons sit in the planned hands. The R/L order of the index table is observed, not confirmed on screen.
   - Armor and rings show as equipped.
5. **Durability of new items**: the placeholder 30 (or a copied value) shows and is restored at a bonfire. What happens
   above an item's maximum is unknown.
6. **New key items** land in the right menu (key list vs main list; Lenigrast's Key goes to the key list as in slot 2).
7. **Mod ids**: weapons/goods in the Echoes of Lordran ranges only exist with the mod. Load such a file with the mod
   installed; without it, the game's behaviour is unknown.
8. **The title-screen preview** after an equipment change (the `USER_DATA022` copy is updated; `USER_DATA000`'s
   bare/naked pattern is not).
9. **Attuned spells** after ATN goes down; **stats below the class's starting values** (slot 4 style) are accepted by the
   level-up and Soul Vessel menus.
10. **Two rings of one base**, **weapons above +5**, and **stacks capped at 99**: what the game allows.
11. Bytes the writer never touches but whose role is unknown: character `+0x10E30`, the f32 after the gesture
    shortcuts, and `USER_DATA000`'s summary version `0x6D` vs `USER_DATA022`'s `0x6E`.

## Sources

- Michael: `data/ref/michael-code/SaveDev.cs` (name/stats/SL/souls/soul-memory rules, both summaries, in-place entry
  replacement and read-back checks) and `ds2-re-notes.md` (id ranges, his mod's 18M/66M ids).
- alfizari/Dark-Souls-2-Save-Editor-PS4-PC @ `4a804908ed51809b6bc4da32f7c06daf42eee0e8`
  (https://github.com/alfizari/Dark-Souls-2-Save-Editor-PS4-PC): `src/pc.py` (re-encryption with the entry's IV),
  `src/ds2.py` (inventory ranges, `add_items` 99 cap, `delete_item`, which zeroes in place), `Resources/Json/key.json`,
  and the `src/decrypted_output/` sample save.
- darthdemono/sl2-analyzer @ `8b77baf59647252e92487f6752bb797e94c084b1` (https://github.com/darthdemono/sl2-analyzer):
  `db_ds2/key.json`, `sl2/ds2.py` (summary offsets).
- Nordgaren/DS2S-META @ `68f2fb64bf3c18ba7bf201e21835147a9aadc965` (https://github.com/Nordgaren/DS2S-META): equipment
  order, infusion ids.
- darksouls2.wiki.gg, Durability: <https://darksouls2.wiki.gg/wiki/Durability> ("Durability is restored by resting at a
  bonfire, but a broken item must be repaired first").
- Smithbox DS2S row names (`data/ref/rownames/DS2S`): item names and the armor id rule.
