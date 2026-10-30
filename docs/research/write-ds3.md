# Writing a Dark Souls III save (Ds3SaveWriter)

`DSCollection.Core.Games.Ds3.Ds3SaveWriter` (implements `ISaveWriter`) puts one `WritePlan` into one character slot of a
DS3 PC save (`DS30000.sl2`, or the Bonfire Collection copy `BonfireCollection.sl2`) and writes a **new** file.
The input is opened read-only and never written. A plan whose output path is the input path is refused.
The read side, with every offset used below, is in `docs/research/save-ds3.md`. This page covers only what the writer
adds: what it writes where, the checks it runs, what it refuses, and what only the game can confirm.

Labels (Michael's REA method):
- **observed**: seen in Michael's two real DS3 saves (6 slots).
- **source**: taken from another tool and not contradicted by the saves.
- **inferred**: my own reasoning from observed facts.
- **unknown**: not located or not checked.

Nobody can run the game here, so every claim about how the game *reacts* to a written file is "needs in-game check".
The list is at the end.

Files: `Ds3SaveWriter.cs` (plan to bytes), `Ds3ByteEditor.cs` (byte-level edit log used for the "only these bytes changed"
proof), and small read-side additions in `Ds3SaveFile.cs` (raw entry locations, `EncryptEntry`), `Ds3SlotLayout.cs`
(quick items, extra item records, second id copy, used end) and `Ds3Summary.cs` (typed equip ids, equip id copy).
`dsc show --json` output on both real saves is byte-identical before and after these read-side changes.

## Plan fields

| `WritePlan` field | Written | Status |
|---|---|---|
| `Name` | slot player block `G+0x78`, 34 bytes (16 UTF-16 units + terminator); load-screen entry `+0x00`, the same 34 bytes | verified layout (save-ds3.md); 1-16 UTF-16 units, no NUL or control characters |
| `Stats` | 9 u32 at `G+0x34..0x50` and `G+0x5C` (VGR ATN END VIT STR DEX INT FTH LCK, `StatTranslator.StatNames(Ds3)` order) | verified layout. Each stat 1-99 |
| `SoulLevel` | `G+0x60`, and load-screen `+0x22` | verified: SL = sum - 89 for every class. With `Stats`, it must equal sum - 89; without `Stats`, it must equal the slot's current sum - 89 (the writer never writes an SL that disagrees with the stats) |
| `Souls` | `G+0x64` | verified layout. 0 to 999,999,999 (er-save-manager `MAX_SOULS`, source) |
| `Items` | held inventory (common + key list), gaitem table, counters, equip and quick slots that pointed at removed items | see "Items" below |
| `Equipped` | 22 equip slots (index, id, handle), the second id copy, load-screen equip ids | see "Equipment" below |
| `MakeLastPlayed` | USER_DATA010 `+0xFE8` (i32) | see "Last-played slot" below |
| `Attuned` | 14 attunement records + s32 selected record right after the held inventory | location observed (empty block in every slot on disk); attuned-record encoding from er-save-manager, unverified: [ds3-attunement.md](ds3-attunement.md) |

`G` is the gaitem end (the player block anchor). Soul memory is never changed (it only affects matchmaking; the writer
warns when the SL goes up without it). The starting class byte, body type, NG+ counter, event flags, storage box and
appearance are never written.

## Container

- **What changes**: only `USER_DATA00N` (the plan's slot) and `USER_DATA010` (load-screen directory) can change. An entry
  whose plaintext did not change is not re-encrypted, so its stored bytes are copied unchanged.
- **Re-encryption**: AES-128-CBC with the DS3 key and the entry's **original IV**, then MD5(IV + ciphertext) in front.
  The ciphertext keeps its length, so every entry keeps its offset and size and the BND4 header is untouched.
  Source: er-save-manager `games/DS3/parser.py` (same scheme). Observed: the game's own padding (0x0C x 12 after the
  0xC0004-byte slot plaintext) is part of the decrypted buffer and is re-encrypted as is.
- The BND4 data offsets are taken from the header (`BND4Reader`) and checked to point at exactly the bytes SoulsFormats
  returns for each entry before anything is patched.

## Items (`WritePlan.Items`: the held inventory becomes exactly the list)

**Before anything is written the inventory must validate** (refused otherwise):
every handle's type nibble matches its id's type; every weapon/armour entry has a gaitem entry with the same handle and
id; every common entry's index is `0x80 + position` (observed in all 6 slots) and no two share one; the key-item count
equals the number of key entries; each of the 22 equip slots and 10 quick slots points at a held entry with the same id
and handle, and the second id copy (after the count-prefixed table before the storage box) agrees; the third list is
empty; the storage box is empty (the plan only describes held items, and stored-item decoding is unverified).

**Resolving plan items.** Each `PlannedItem` must be a row of the DS3 param names (Smithbox) or, for weapons/armour,
of Michael's Bonfire Collection tables (`data/ref/ds2-weapon-rows.tsv` 40000000-56xxxxxx, `ds2-armor-rows.tsv`
120000000-120444000; 80000000+ before 2026-10-30). Weapon ids are stored as base row + infusion x 100 + level (save-ds3.md). Mod ids are allowed by
default except in a file named `DS30000.sl2` (`Ds3WriterOptions.AllowModIds` overrides). Armour piece of a mod row comes
from the tsv's `slot` column, because mod rows do not follow the vanilla thousands-digit rule (120002000 is a chest).

**Matching with what the slot holds.** A plan item with exactly the stored id keeps its entry (same handle, position,
index). Goods and ammo take the plan's quantity. A weapon whose base row matches a held weapon with a different level or
infusion keeps that weapon's gaitem handle and gets the new id in the gaitem entry, the inventory entry and every equip
slot that holds it; its sort key moves by the level difference (er-save-manager `set_weapon_level`, source; observed rule
below). **Estus**: a plan that lists the other id of a held flask of the same level (150 <-> 151, 190 <-> 191, ...: odd =
holds charges, even = empty) keeps that entry and flips its id and handle in place; position, index and the quick slot
record stay, and only the quick slot's id copy follows. Observed, the game's own flip: the same Knight holds Estus 150 x1
at held entry 11 in `DS30000.sl2` slot 0 and 151 x3 at entry 11 in the later `BonfireCollection.sl2` slot 0, same index
0x7DA08B, quick record `(0xB0000097, 0x8B)` in both files, id copy 0x40000096 -> 0x40000097. The writer reproduces the
game's bytes exactly (test `Estus_Refill_Flips_In_Place_Like_The_Game`). A different flask level is still a remove + add
(the quick slot is then cleared, with a warning). Everything else the slot holds is removed, with three exceptions that are kept untouched: the equip
placeholders (Fists 110000, bare armour 900000-903000), the hidden goods 94, and any entry that one of the six "extra item"
records after the quick slots points at (Darksign, Black Separation Crystal, White Circlet on Michael's characters; purpose
unknown, so the writer does not orphan them and says so in a warning).

**Removing** an entry writes handle 0, id 0xFFFFFFFF, quantity 0 and, in the common list, index `0x80 + position`
(observed: that is the pattern of every hole the game left in Michael's slots 1 and 2); a key-list entry gets index 0
(observed: every empty key entry). The item's 60-byte gaitem entry is left in place. Source: er-save-manager
(`remove_item`: "the game drops unreferenced entries on its next save"). Observed: DS30000 slots 0-2 already hold many
weapon/armour gaitem entries that no inventory entry points at, so such entries are a state the game itself writes.
Observed, and consistent with the source: in the later `BonfireCollection.sl2` the game has dropped every unreferenced
gaitem entry (0 in all 3 slots, against 322 / 56 / 408 in `DS30000.sl2`) and renumbered every weapon/armour handle
(slot 0: 0x80800065... -> 0x808000D1...). Handles are therefore not stable across game saves; the writer only needs them
consistent inside the file it writes.
An equip slot whose item is removed is emptied (hands get Fists, armour the bare piece, rings/ammo/covenant become empty)
and a quick slot whose item is removed is cleared to (0, 0xFFFFFFFF) with 0xFFFFFFFF in the id copy (observed empty
pattern), each with a warning. Removing an attuned spell is refused (the attunement records are source-only).

**Adding** an entry:
- Position: the first free position of its list (holes first). Common index = `sortKey << 12 | (0x80 + position)`,
  key index = `sortKey << 12 | position` (observed on Coiled Sword, key position 0).
- **Which list.** A goods id in the key-item set (EquipParamGoods goodsType "key"; 66 ids, from the key_item column of
  er-save-manager's DS3 catalog, read only) goes to the key list, everything else to the common list. Not an id range:
  Estus Shard 2141 and Undead Bone Shard 2143 are common, Fire Keeper Soul 390 and Dark Sigil 490 are key items. Observed:
  Coiled Sword 2137 is in the key list; no common entry in the 6 slots is in the set. A mod could change goodsType (unknown).
- **Goods and rings**: handle = id with the type nibble replaced (0xB goods, 0xA ring), no gaitem entry (verified, save-ds3.md).
- **Weapons, ammo and armour** get a gaitem entry. The writer takes the first free gaitem position after the highest one in
  use (er-save-manager `_alloc_gaitem`, source; observed: positions grow in acquisition order, BonfireCollection slot 0
  starts at 0xD1). Handle = 0x80800000 / 0x90800000 | position (observed: every weapon/armour handle in the 6 slots has
  0x00800000 set and its position in the low 16 bits). Body (60 bytes): handle, id, durability, u32 0, u32 1, five empty
  gem slots (0x80000000, 0). Observed: +0x10 is 1 and the gem slots are exactly that in all 956 entries; +0x0C is 0 in
  910 of them (small values in the rest, meaning unknown).
- **Growth.** A free gaitem entry is 8 bytes and a weapon/armour entry is 60, so each new one inserts 52 zero bytes right
  after the free entry. Every directory section that starts after the insertion moves by 52 and the sections that contain
  it (0x10 and 0x18) grow by 52; the slot's size field (0xC0000) and length never change, so the last 52 bytes before
  0xC0004 are dropped. Source: er-save-manager `slot.py` ("Everything after the last section is stale buffer content that
  the game ignores, which is what absorbs growth"). Observed: in all 6 slots the directory's last section ends at
  0x724C2-0x777F4 and the 0x48000+ bytes after it hold leftover data (float-looking noise), not referenced by the
  directory. The writer refuses when the stale tail is too short and proves that the dropped bytes all lie after the last
  section.
- **Durability** (gaitem +0x08): from `Ds3WriterOptions.Durability` when given, else the highest value seen for the same
  row (weapons: base row, any infusion/level) anywhere in the input file, else `FallbackDurability` (1) with a warning.
  Observed: +0x08 equals the param durability on unworn items and is lower on worn ones (Long Sword 66 of 70); infusions
  share their base row's durability (source: the catalog). 1 can never exceed a row's maximum; the item starts almost
  broken and should be repaired by resting at a bonfire (inferred, needs in-game check). Ammo gets 0 (observed: Standard Bolt).
- **Sort key** (index bits 12-31): param sortId x 100 + level for weapons and armour, sortId for goods and rings.
  Observed: this formula reproduces every held entry's key in all 6 slots, using the catalog's sortIds. Without a param
  table here the writer copies the key from an entry of the same row anywhere in the input file, else from
  `Ds3WriterOptions.SortIds`, else (weapons) from the uninfused row, else writes 0 with a warning. The key is expected to
  change only where the menu lists the item (inferred, needs in-game check). An infusion change on a held weapon keeps the
  old key with a warning (infused sortIds are not base + infusion: checked on the catalog).
- **Quantities**: weapons, armour and rings 1 per entry (list copies separately); goods and ammo 1-99. 99 is the largest
  maxNum of any goods or ammo row (catalog, source); smaller per-row caps are not checked (needs in-game check).
  Stackable items and rings may be listed only once.

**Counters.** Held count += added - removed (observed invariant: count = real common entries + 2 in all 6 slots; the
writer checks it is preserved). Key count = number of key entries. Held last-index field = max(old, highest new index
position) (observed: it is a high-water mark, 0x92 with highest position 0x90 in slot 2). **No next-handle counter was
found**: I searched every slot (outside the gaitem table) for u32 values within 3 of the highest gaitem position, with
and without the 0x80800000/0x90800000 handle bits, and found only equip-slot handles and unrelated hits. er-save-manager
says the game renumbers handles on every save (source). So there is none to update (inferred; unknown whether the game
keeps one only in memory).

**Capacity refusals**: common list 1920 entries, key list 128, gaitem table 6144, stale tail too short.

## Equipment (`WritePlan.Equipped`)

Indexes point into `WritePlan.Items`; `Equipped` without `Items` is refused. Slot order (verified, save-ds3.md):
0 L1, 1 R1, 2 L2, 3 R2, 4 L3, 5 R3, 6-9 ammo, 12 head, 13 chest, 14 hands, 15 legs, 17-20 rings, 21 covenant.
`RightHand[j]` -> slot 1/3/5, `LeftHand[j]` -> 0/2/4, `Rings[j]` -> 17-20; a missing or null entry empties the slot.
Ammo slots, the covenant and the unknown slots 10, 11, 16 are kept (emptied only when their item is removed; an unknown
slot pointing at a removed item is refused).

Each slot gets (index position, id without type nibble, handle) at `G+0x1F0/0x264/0x2BC` and the typed id in the second
id copy (source: er-save-manager `set_equip`; observed: all 6 slots agree with this triple-plus-copy rule). Checks: a
hand takes a non-ammo weapon, an armour slot its own piece, a ring slot an accessory row >= 20000; one item cannot fill
two slots and one ring id cannot be worn twice.

Empty hands and armour slots point at placeholder entries, never at "nothing" (observed: every empty hand in the 6 slots
points at its own Fists entry, positions 0x82-0x85, and empty armour slots at bare-armour entries). The writer reuses an
unused placeholder entry and only adds a new Fists or bare-armour entry (with a gaitem) when none is free. Placeholder
entries that end up unreferenced are left in place (observed for bare armour: slot 1 holds bare head and bare legs while
wearing a helm and trousers; for Fists it is **unknown** whether the game keeps or deletes an unreferenced one).

## Load-screen summary (USER_DATA010 entry `0x10A2 + 0x22A x slot`)

Whenever the slot changes (or `MakeLastPlayed` is set), the slot's entry is synced from the written slot: name (34
bytes), soul level, play time = slot ms / 1000, soul memory, the 22 equip ids (`+0x1AA`) and the 22 typed equip ids
(`+0x152`, handle type nibble | id & 0x7FFFFF, 0 when empty; source er-save-manager `character_ops.py`; observed: the
formula reproduces the stored values in all 6 slots). Nothing else in USER_DATA010 is written. Observed side effect:
BonfireCollection slot 1's entry is 6 s behind its slot in the real file; any write to that slot brings it level.

## Last-played slot (`MakeLastPlayed`)

**Where**: USER_DATA010 `+0xFE8`, i32, index of the slot the game last loaded, -1 for none.
- Source: er-save-manager `games/DS3/save.py` `_LAST_SLOT_OFFSET = 0xFE8` (and its delete logic resets it to -1 when the
  slot it names is deleted). No other tool I read (alfizari, sl2-analyzer, souls_givifier) touches it.
- Observed: it reads 2 in `DS30000.sl2` and 0 in `BonfireCollection.sl2`, both slots the load screen lists. Between the
  two files, bytes 0x0000-0x10A1 of USER_DATA010 differ **only** at 0xFE8. The Bonfire Collection file is the later one
  (every slot has more play time there: slot 0 +1344 s, slot 1 +11 s, slot 2 +177 s), so the field changed when Michael
  played in the mod, as a last-loaded index would (inferred).
- Unknown: which slot Michael really loaded last (no save holds a timestamp; I searched every non-empty entry for FILETIME values
  in 2020-2027 and found only coincidences). So the field is **consistent, single source**, not verified.
- The writer writes the plan's slot there, refuses when the current value is not -1..9 or names a slot the load screen
  does not list (the field would not validate), re-reads it, and warns that Continue loading it is an in-game check.
  The plan's slot itself must be in use (every plan is refused on a free slot).

## Checks after writing (each one adds a line to `WriteResult.Checks`; any failure moves the output to `<out>.rejected`)

1. Raw file: same length as the input; every byte outside the re-encrypted entries is identical; each re-encrypted entry
   keeps its offset, size and IV.
2. Output container opens; every MD5 is valid; every untouched entry decrypts byte-identical to the input; each edited
   entry decrypts to exactly the plaintext the writer built.
3. Slot: `Ds3ByteEditor` maps every input byte to its output place (insertions shift bytes); every byte that was not a
   recorded write or an inserted gaitem byte is identical; inserted = dropped, and the dropped bytes lie after the last
   directory section; every section after the player data is byte-identical, shifted by the growth.
4. USER_DATA010: every changed byte is inside the slot's own entry (or the 4 bytes at 0xFE8 with `MakeLastPlayed`);
   the field at 0xFE8 is unchanged when `MakeLastPlayed` is false.
5. Re-read with `Ds3SaveReader`: name, stats, SL, souls; the inventory equals the plan (plus auto-kept entries);
   upgrade/infusion of each weapon; each equip slot's triple and id copy; the reader's loadout equals the plan; new
   gaitem entries resolve; held count keeps its "+2"; key count; last index; summary equals the slot; the reader
   reports no equip/gaitem mismatch; other slots keep their occupancy.

## Refusals (Ok = false, nothing written)

Input: output = input; unreadable or non-DS3 file; any MD5 or length prefix wrong; BND4 offsets that do not point at the
entries; USER_DATA010 missing; slot outside 0-9; free slot (creating characters is not supported); slot layout anchors
fail; slot version other than 0x62; inventory does not validate (list above); storage box or third list not empty
(Items only).
Plan: wrong game; empty, over-16-unit, control-character or unpaired-surrogate name; a null item; not 9 stats; a stat outside 1-99; SL that is not sum -
89; SL without stats that differs from the current sum - 89; souls outside 0-999,999,999; unknown weapon / armour /
ring / goods ids; category that does not fit the id; mod-only id in DS30000.sl2; infusion on a mod weapon, on a weapon
without that infused row, or on non-weapons; upgrade outside 0-10, or on armour/rings/goods/ammo; Fists, bare armour or
goods 94 in the plan (the writer manages them); quantity < 1, a weapon/armour/ring entry with quantity > 1, goods or ammo
above 99; a stackable item or ring listed twice; removing an attuned spell; `Equipped` without `Items`; an equip index
outside `Items`; an item that does not fit its slot; one item or one ring id in two slots; more than 3 hand or 4 ring
entries; held list, key list, gaitem table or stale tail full; `MakeLastPlayed` with an invalid 0xFE8 value.
Any unexpected exception inside the writer is turned into a Problem instead of being thrown.

## Warnings (written, but Michael should know)

Stats changed but HP/FP/stamina fields not recomputed; SL raised without soul memory; stats below the slot's class
start values; durability or sort key unknown (grouped per kind); upgrade above +5 (boss weapons stop at +5); upgrade
digits on mod weapons; a written weapon above the player block +0xA3 "highest upgrade reached" byte (source
er-save-manager, 0 on all of Michael's slots; affects weapon-level matchmaking only, left as is); an id that is both a
vanilla Alva row and a mod row (written as the mod piece); an equipped or quick-slotted item removed; an auto-kept extra
item; Estus quantity semantics; `MakeLastPlayed` single source.

## Needs in-game check (ordered by risk)

1. **A slot with new weapons/armour loads**: the gaitem growth and directory shift (source er-save-manager; never seen by
   the game here). Test: add one weapon, load, open the inventory, rest, quit, reload.
2. **Slot header u32 at 0x24** (the "0x20 pair" after 0x5C) changes on every game save and is not a CRC32, Adler-32 or MD5
   of the slot that I could find; the writer leaves it, as er-save-manager and alfizari do. If it were a checksum the game
   checks, every edited slot would be rejected (unknown; the first test above answers it too).
3. **Continue loads the `MakeLastPlayed` slot** (USER_DATA010 +0xFE8).
4. **Durability 1** on new items is repaired by resting; **sort key 0** only changes the menu order.
5. **HP/FP/stamina** are recomputed from the new attributes when the slot loads (the writer does not touch +0x08-0x2C).
6. **Bonfire Collection items**: the mod rows load under these ids, mod armour sits in the piece the tsv says, and
   `40000000 + level` is the mod's upgrade encoding.
7. **New key items** appear under Key Items; new common goods in their tabs.
8. **Unreferenced placeholder entries** (a Fists entry left after a weapon is equipped in its hand) are harmless.
9. Stats below the class start, a stale +0xA3 byte and unchanged soul memory only matter online. Do not take an edited
   character to FromSoftware's servers (edited items and stats are a ban risk); use it offline or on Seamless Co-op /
   the Collection server.

## Adversarial review (second agent, 2026-10-29)

Assumption: the writer corrupts saves until shown otherwise. Harness: `tests/DSCollection.Core.Tests/Writers/ds3WriterTests.cs`
(xUnit; skips when `data/saves` is absent). It runs on temp copies of both saves, every in-use slot, and checks every
output twice: with `Ds3SaveReader`, and with an **independent decoder** written in the test from save-ds3.md (own BND4
header walk, own AES-CBC and MD5, own directory/gaitem/FACE/gesture walk; it calls none of `Ds3SaveFile`, `Ds3SlotLayout`,
`Ds3Summary` or the writer). Its byte rule is stricter than the writer's own: inside the slot a byte may differ only in the
fields the plan sets (name, stats/SL, souls, equip blocks, inventory, quick records, id copy); every gaitem entry of the
input must be unchanged (a weapon's id may change only within its base row); every new gaitem entry must be a former free
entry with the documented body; the directory must move by exactly 52 x new entries; everything from the gaitem end to the
last section, the stale tail and the AES padding must equal the input shifted by the growth; in USER_DATA010 only the
slot's name/level/time/soul-memory/equip fields and 0xFE8 may differ. Semantics: counters (held count - entries, key count,
last index), every equip triple + id copy + summary copy + typed id, quick and extra records, placeholders kept, the
inventory multiset equals the plan (plus the extra-record items), the loadout equals the plan.

Runs (default seed 20261029 and seed 777): no-op / identity / shuffled-identity plans on all 6 slots (byte-identical);
600 random name/stat/souls/MakeLastPlayed plans; 180 chained random inventory + loadout plans (removals, quantity changes,
upgrades/infusions of held weapons, up to 25 new vanilla items, mod items in BonfireCollection) and a restore to the
original list with every slot empty; 5 systematic loadouts per slot; each common list filled to exactly 1920 entries
(Ok; about 280 goods plus about 1,600 new weapon/armour gaitem entries, ~84 KB of growth) and the 1921st item refused as
full; all 66 key goods added; 58-59 invalid plans per slot;
damaged inputs (MD5, magic, truncation, broken directory re-encrypted with a valid MD5, 0xFE8 = 77 / names a free slot);
crafted states (an item in the storage box, an attuned spell, 0xFE8 = -1). All pass after the fixes below.

**Compared with an independent open-source editor** (er-save-manager at ae8fd9c, run locally from a scratch copy with a
local AES shim, nothing copied into the repo): the same edits on all 6 slots (name + stats + souls, add a weapon, armour,
goods and a key item, upgrade a held weapon, equip a new weapon in R1, remove a goods item, set 0xFE8). The slot bytes are
**identical** for name/stats/souls, upgrade, equip (gaitem position, 52-byte growth, directory, equip triple and copy) and
0xFE8. Known differences only: (1) sort key of a new item that no entry in the file shows: the writer writes 0 (warning),
er-save-manager the sortId from its param catalog (3 bytes per item); (2) removed common entries: index `0x80 + position`
(writer) vs 0 (er-save-manager), both patterns the game itself leaves in Michael's slots; (3) USER_DATA010: the writer
also refreshes the typed equip ids (+0x152) and the play time, er-save-manager's equip sync does not. Durability of the
new Long Sword and Knight Helm was identical (observed value = catalog value).

Defects found and fixed:
1. A null `PlannedItem` threw `NullReferenceException` out of `Write` (the claim was "any exception becomes a Problem"), and
   exceptions of other types during verification would have left an unverified file at the output path. Now every
   exception becomes a Problem and verification failures always move the file aside.
2. A name with an unpaired UTF-16 surrogate was written, failed verification and left `<out>.rejected`; it is now refused
   before anything is written.
3. Refilling or emptying a held Estus flask (150 <-> 151) removed the entry, added a new one and cleared the quick slot;
   it now flips in place exactly as the game does (see Items).

Open (not fixed, not provable here): the per-row maxNum caps (only 99 is enforced), sort key 0 / durability 1 for rows
that no entry in the file shows (no param table can be bundled), 0xFE8 (single source), the slot header u32 at 0x24, and
everything under "Needs in-game check".

## Self-test (2026-10-29, on copies of the real saves)

Program: `/tmp/work-ds3writer/scratch/ds3w-selftest` (scratch, not committed), inputs copied to `scratch/in`, outputs in
`scratch/out`. `data/saves/*.sl2` SHA-256 checked unchanged after the run. Result: **582 checks pass, 0 fail**.
1. No-op plan and identity plan (every field = current, Items = current list, Equipped = current loadout) on all 6 slots:
   output file byte-identical to the input, no entry changed.
2. Name + stats + SL + souls on all 6 slots: only the slot and USER_DATA010 change; re-read matches; 17 bytes written in
   the slot, 11 in the summary; inventory and bosses unchanged.
3. Items on all 6 slots: remove goods, raise a quantity, upgrade a held weapon to +3, add Heavy Claymore +5, a shield,
   two armour pieces, two rings, 50 arrows, Estus Shard (common list) and Grave Key (key list); equip R1/R2/L1/head/chest/
   rings. Re-read matches; 7 gaitem entries (364 bytes) inserted. A chained second write restores the original list
   with every slot empty (6 hands -> 6 distinct Fists entries). Removing the equipped Battle Axe and the Estus Flask
   without a loadout empties R1 and quick slot 0.
4. Every write: untouched entries decrypt byte-identical, raw bytes outside the changed entries identical, MD5s valid.
   An independent Python check (own BND4/AES/MD5 code, not the C# reader) re-walked 40 outputs: directory chain, gaitem
   positions, FACE and gesture anchors, sections after the player data byte-identical and shifted by the growth,
   equip/quick/id-copy consistency, counters, summary fields, typed ids. 38 pass; the other 2 are the no-op and identity
   outputs of BonfireCollection slot 1, byte-identical to the input, which fail only the "summary play time = slot"
   assertion because of the input's own 6 s lag.
5. Mod ids: Bonfire Collection Dagger +2, Buckler, Pate's Helm/Armor written and equipped in BonfireCollection.sl2;
   refused in DS30000.sl2. Bulk: 150 mod weapons + 100 mod armour pieces in one plan (13,000 bytes of growth) pass every
   check.
6. MakeLastPlayed on all 6 slots: 1 byte changes (0xFE8) except BonfireCollection slot 1, whose summary play time is
   also brought level; when the field already names the slot the file is byte-identical. Refused on a crafted copy with
   0xFE8 = 77 and on a free slot.
7. Refusals (33 plan cases + output = input): unknown weapon/armour/goods/ring ids, unknown id in the mod range, wrong category, stat 100,
   stat 0, SL mismatch, SL without stats, 8 stats, souls -1 and 10^9, 17-character and empty names, free slot, slot 10,
   wrong game, 1920 extra weapons (more than the list holds), infusion without an infused row, +11, armour +1, goods
   twice, Fists, quantity 0, goods 100, ammo 108, equip index out of range, helm in the chest, ring in a hand, one
   weapon in two hands, Equipped without Items, 4 right-hand entries, output = input.
The existing 53 xUnit tests pass with the changed reader files.

## Sources

- er-save-manager (Hapfel1), commit ae8fd9c928b04183290a7f2bef4f4ab49d90beed, `src/er_save_manager/games/DS3/`:
  `slot.py` (gaitem allocation and growth, directory shift, stale tail, entry and removal patterns, equip and quick
  writes, second id copy, +0xA3), `save.py` (USER_DATA010 0xFE8 last slot, 0x1098 in-use), `character_ops.py`
  (directory entry fields, typed equip ids), `parser.py` (re-encryption with the original IV), `data/items.csv`
  (key_item, sort_id, durability, max_quantity columns, read only to check the observed rules and to list key goods).
  Its license is source-available (no redistribution or use in another project), so no code or data file was copied;
  the writer is my own code and the facts above are cited.
- alfizari, Dark-Souls-3-Save-Editor-PS4-PC, `src/main_ds3.py`, commit d818207; darthdemono/sl2-analyzer `sl2/ds3.py`,
  commit 8b77baf; jtesta/souls_givifier, commit bbaf104: read to look for a last-slot field (none of them has one).
- docs/research/save-ds3.md (the reader's layout and verification) and Michael's two real saves.
