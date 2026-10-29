# Dark Souls Remastered: the save file (`DRAKS0005.sl2`)

This is the layout behind `DSCollection.Core.Games.Dsr.DsrSaveReader`, which reads every used slot into a
`GameCharacter`. The reader never writes to the save.
Code: `src/DSCollection.Core/Games/Dsr/`. `DsrSaveLayout.cs` holds every offset. `DsrSaveCrypto.cs` and `DsrSaveFile.cs`
handle the container and decryption. `DsrSaveReader.cs` does the parsing. `DsrEventFlags.cs` handles event flags and
`DsrBossTable.cs` the boss list. `DsrItemNames.cs` provides names and decodes upgrades. `DsrSyntheticSave.cs` builds a
fake encrypted save in memory for tests.

Written 2026-10-29. Revised the same day after an adversarial review that ran the reader on a real DSR save (below).

## How much to trust this

**Nothing in this file has been checked against one of Michael's saves.** Michael has no DSR save on his PC. Every value
comes from open-source tools, which are listed under Sources. Most of them were then checked on **one real
third-party save** (next section). That check refuted three published constants, which are now fixed in the code. Until
one of Michael's saves has been read, `DsrSaveLayout.VerifiedAgainstRealSave` stays `false`, and the reader adds the
layout warnings (`DsrSaveReader.UnverifiedLayoutWarnings`) to **every** character it returns.

### The real save used for checking

`Piroshkiv/DSRSave` @ 69f926a ships a real `DRAKS0005.sl2` at `ds1-save-editor/public/DRAKS0005.sl2` (4,326,608 bytes,
SHA-256 `e956792a…61d7c6`; added in 3842bc2, used by that editor's "Fix save" page as a clean base save). I read a
copy of it outside the repo; it is not committed here. It holds **one** character in slot 1: an early-game Warrior
named `0`, SL 4, 17:43 of play time, standing at Firelink after the Undead Asylum. Its menu entry also keeps a stale
record for a deleted slot-2 character (SL 20). Everything the reader reports for it is internally consistent:

- the 8 attributes are exactly the Warrior's starting values (11 8 12 13 13 11 9 9), class byte 0, and SL 4 fits the
  class formula;
- 2160 souls held and 2160 "earned" (+0xE8), which fits the Asylum Demon's 2000 souls plus a few kills;
- the Asylum Demon flag (16) is set, and the inventory holds the Big Pilgrim's Key that the Asylum Demon drops, plus the
  Dungeon Cell Key, the Undead Asylum F2 East Key and the Master Key (a starting gift), all in the key-item block;
- the event flags that are set sit almost all in the Firelink (m10_02) and Asylum (m18_01) areas;
- gender byte 0 (female) and the hair part id 3200 at +0x334 (female hair ids are 3000 + 100·i in DSRSave's mapping)
  agree;
- all 9 equipped slots' inventory indices point at a record with the same item id.

This is one save, from someone else, with one low-level NG character. It cannot check NG+ values, a non-zero death
count, rings, spells, infusions or late-game flags. Fields it does not discriminate are labelled below.

| Label | Meaning |
|---|---|
| **N sources** | N independent open-source tools give the same value. "Independent" means separately written code. sl2-analyzer cites alfizari, so when they agree that counts as one lineage, which this doc says. |
| **sl2 measured** | sl2-analyzer's README says it checked the value on its author's real DSR saves (4 saves, 9 characters, one of them an NG+2 character with all bonfires). Those saves are not public, so I could not re-check them. |
| **memory-derived** | DSR-Gadget's process-memory offsets for `PlayerGameData`, plus a constant 0x4C (see below). |
| **real save** | Read correctly from the third-party save above. "real save (non-discriminating)" means the value read is plausible but would also be read at a neighbouring wrong offset (e.g. a 0). |
| **synthetic** | Exercised by `DsrSyntheticSave` → `DsrSaveReader`. This proves the code works on the published layout. It cannot prove the published layout is right, because both sides use the same offsets. |
| **unverified** | One source, or none. |

### Offset convention

Offsets are relative to the decrypted entry plaintext **including** its 4-byte length prefix. This is what
`SL2Decryptor.DecryptSL2File` returns, and the DS2 doc (`save-ds2.md`) uses the same convention. Every source quotes
offsets **without** the prefix (sl2-analyzer, souls_givifier, alfizari), so their numbers are 4 lower; DSRSave (C# and web)
quotes them **0x10 higher** (its first 16 bytes are a phantom AES block, see below; its web editor says so itself: "the
character name sits at 0x108 here, 0xF8 there"). In code, most constants are written `P + sourceOffset` (P = 4) to keep
them traceable. Example: souls_givifier writes souls at 224 = 0xE0, so here the offset is `+0xE4`.

## Container

| What | Value | Verified how |
|---|---|---|
| File | `DRAKS0005.sl2` in `%USERPROFILE%\Documents\NBGI\DARK SOULS REMASTERED\<numeric id>\` | SL2Bonfire profile (`SaveFolderPath`, `FileName`); 2 sources |
| Container | BND4 with **11** entries `USER_DATA000`…`USER_DATA010`. The version field (header +0x18) is 8 zero bytes; PtDE differs here | pawREP, DSRSave, sl2-analyzer (`detect_game`); 3 sources |
| Geometry | Entry data starts at file offset **0x2C0**, stride **0x60030**, file size **0x4204D0**. The header is 0x40 bytes, plus 11 × 0x20 entry headers, plus 11 UTF-16 names, padded to 0x2C0. | pawREP and DSRSave hard-code these; sl2-analyzer gives slot size 0x60030; 3 sources. **real save** (SoulsFormats BND4 reads it with no problems; version bytes are zero). synthetic. If the BND4 header can't be parsed, the reader falls back to this geometry. |
| AES key | `01 23 45 67 89 AB CD EF FE DC BA 98 76 54 32 10` (not in SoulsFormats) | souls_givifier, SL2Bonfire DSR profile, pawREP, DSRSave, sl2-analyzer; **5 sources**; **real save** (all 11 entries decrypt to length 0x60000, decrypted independently with Python `cryptography` and with the reader) |
| Entry encoding | `MD5(IV + ciphertext)` (16 bytes), then `IV` (16 bytes), then AES-128-CBC ciphertext (0x60010 bytes). **The same shape as DS2 SotFS and DS3**; only the key differs. | souls_givifier, SL2Bonfire, sl2-analyzer (`decrypt_iv_prefixed`); 3 sources. **real save**: all 11 MD5s match. synthetic. |
| Plaintext | `u32 length` (0x60000), then the data, then padding of `n = 16 − (length+4) % 16` bytes, each of value `n` (no padding when already aligned) | souls_givifier `custom_pkcs7_padding`, SL2Bonfire `CustomPkcs7Padding`; 2 sources. **real save**: 12 bytes of 0x0C in every entry |
| `USER_DATA000`…`009` | Character entries of load-menu slots 1…10 | souls_givifier, SL2Bonfire (`UserDataFileNumber` 10), sl2-analyzer |
| `USER_DATA010` | Load-menu summaries (occupancy, names, levels, play time) | souls_givifier, SL2Bonfire, sl2-analyzer |

**"DSR differs from DS2/3" — what that actually means.** pawREP's unpacker and DSRSave look different from the other
tools. They take the IV from the entry's **first** 16 bytes, which are really the MD5, and then decrypt from byte 16
onwards. In CBC mode that only spoils the first 16 output bytes (`D(IV) xor MD5`). Every block after that is the real
plaintext, so their buffers are "16 garbage bytes, then `length`, then data". DSRSave's offsets are therefore the true
data offsets + 0x14. souls_givifier and sl2-analyzer do the mirror image: they decrypt `IV + ciphertext` with the IV, then
throw away the first block. All three readings come out the same as the standard `MD5 + IV + CBC(ciphertext)`.
The synthetic test decrypts every entry all three ways and gets identical plaintext.

**Data-file checksum.** I found no source that puts a second checksum inside the DSR plaintext; DSR editors only
recompute the outer MD5. But on the real save the **last u32 of the 0x60000-byte data** (+0x60000 here) is non-zero in
the used character entry and in `USER_DATA010`, and zero in the empty entries. It is not CRC-32, a byte sum, or the
first/last 4 bytes of an MD5 over the obvious ranges (I tried those). It may be an inner checksum. This does not matter
for a read-only reader; anyone who writes DSR saves must find out first (open question 6).

## Menu entry `USER_DATA010`

| Offset | Type | Meaning | Verified how |
|---|---|---|---|
| +0xB4 | u8 × 10 | Slot used (non-zero) for slots 1…10 | souls_givifier (176), SL2Bonfire (`SlotsOccupancyOffset` 176), DSRSave web (`OCCUPIED_FLAG_BASE` 0xC4 in its +0x10 frame); 3 sources. **real save** (1 0 0 …; slot 2's stale record is correctly ignored) |
| +0xC4 + 400 × (slot−1) | record | Summary record for one slot | souls_givifier (192, 400), SL2Bonfire (`SlotsDataOffset` 192, `SlotLength` 400); 2 sources. sl2-analyzer says "block start 0xC0" for DSR. sl2-analyzer quotes stride 0x170, but that number is PtDE's (from dsfp), and it finds records by name anyway. |
| record +0 | UTF-16, max 13 chars | Name | 3 sources (13 = SL2Bonfire `MaxCharacterNameLength`) |
| record +36 | u32 | Soul level | sl2-analyzer (sl2 measured), single lineage. **real save** (4, and 20 in the stale slot-2 record 400 bytes later, which also confirms the stride) |
| record +40 | u32 | Play time in seconds | sl2-analyzer (sl2 measured: 25:16:39 at level 95), single lineage. **real save** (1063 s; plausible, not checked against a screen) |
| record +44 | u32 | Souls (2160 on the real save, equal to the character's souls) | real save only; not read |

The reader reads the record at the expected spot only if the name and level there match the character. Otherwise it
searches the menu entry for the name and accepts the first hit whose level matches (sl2-analyzer's rule), and adds a
warning.

## Character entry `USER_DATA00(slot−1)`

The character block is a copy of the game's in-memory `PlayerGameData`. If you add **0x4C** to DSR-Gadget's memory
offsets (`DSROffsets.ChrData2`: Vitality 0x40 … Class 0xCE), you get exactly the save offsets that DSRSave, alfizari
and sl2-analyzer use. Three separately written save tools plus one memory tool all agree on this one frame, and the real save reads a
consistent Warrior in it.

| Offset | Type | Meaning | Verified how |
|---|---|---|---|
| +0x90 | u32 (u8 in the editors) | Vitality | DSRSave 0xA0−0x10, alfizari/sl2 anchor−375, DSR-Gadget 0x40+0x4C; 4 sources. **real save**: all 8 attributes = Warrior start |
| +0x98 | u32 | Attunement | same 4 sources |
| +0xA0 | u32 | Endurance | same 4 sources |
| +0xA8 | u32 | Strength | same 4 sources |
| +0xB0 | u32 | Dexterity | same 4 sources |
| +0xB8 | u32 | Intelligence | same 4 sources |
| +0xC0 | u32 | Faith | same 4 sources |
| +0xD4 | u32 | Humanity (shown on the status screen; not an attribute) | DSRSave 0xE4, alfizari/sl2 −307, DSR-Gadget 0x84; 4 sources. dsfp's PtDE frame puts it 4 bytes earlier; I take the 4 that agree. real save (non-discriminating: 0, and +0xD0 is 0 too) |
| +0xD8 | u32 | Resistance | DSRSave, alfizari/sl2, DSR-Gadget 0x88; 4 sources |
| +0xE0 | u32 (u16 in editors) | Soul level | DSRSave 0xF0, alfizari/sl2 −295, DSR-Gadget 0x90; 4 sources. **real save** (4, fits the class formula) |
| +0xE4 | u32 | Souls held | souls_givifier 224, alfizari/sl2 −291, DSR-Gadget 0x94; 4 sources. **real save** (2160, equal to the menu record) |
| +0xE8 | u32 | "Souls earned"? (dsfp: "earned, could be exp"; souls_givifier raises it together with souls) | 2 sources, meaning unverified (2160 on the real save = souls held, as expected for a character that has spent nothing). Not put in `SoulMemory`, because DS1 has no soul memory; `ReadDetails` exposes it |
| +0xF8 | UTF-16, max 13 chars | Name | souls_givifier 244, alfizari 0xF4, DSRSave 0x108−0x10, sl2 −271, DSR-Gadget name; 4+ sources. **real save** ("0", equal to the menu record) |
| +0x11A | u8 | Gender, 1 = male | alfizari/sl2 −237, DSR-Gadget 0xCA, dsfp (PtDE), DSRSave web 0x12A; sl2 measured. **real save** (0, consistent with the female hair id 3200 at +0x334) |
| +0x11E | u8 | Starting class 0 Warrior … 9 Deprived | DSRSave 0x12E, alfizari/sl2 −233, DSR-Gadget 0xCE; 4 sources. **real save** (0 with Warrior starting stats) |
| +0x163 | u8 | Covenant (0 none … 9 Chaos Servant) | DSRSave only; real save (non-discriminating: 0). Not exported |
| +0x17C | UTF-16 | Second copy of the name | DSRSave 0x18C, alfizari magic−139; 2 sources. real save ("0"; weak, one character). The reader warns if it differs |
| +0x207 | 21 bytes `00 FFFFFFFF 00×12 FFFFFFFF` | "Magic" anchor, 271 bytes after the name | alfizari, sl2-analyzer. **real save** (at +0x207). If the pattern is not at +0x207, the reader searches for it the way sl2-analyzer does (first match whose stats read sane) and reads the block relative to it, with a warning |
| anchor + 0x1E3A7 = +0x1E5AE | u8 | New Game+ cycle (0 = first playthrough) | alfizari `ng_distance`; sl2-analyzer reports it on its saves (NG+2 character). **Conflicts with DSRSave**, see "NG+" below. real save (non-discriminating: 0) |
| +0x298 + 4k | i32 | Equipment: index into the inventory array (below) of each slot (−1 = empty) | DSRSave C# and web. **real save**: all 9 used slots point at a record with the same id. Used to cross-check the id array |
| +0x304 + 4k | i32 | Equipment item ids: L1 +0x00, R1 +0x04, L2 +0x08, R2 +0x0C, head +0x20, chest +0x24, hands +0x28, legs +0x2C, hair part +0x30, ring 1 +0x34, ring 2 +0x38, quick item 1 +0x3C … | DSRSave lineage (C# and web, same author). **real save**: R1 Longsword, L1/L2/R2 Fists, head/chest/hands naked, legs Hard Leather Boots, hair 3200, quick item 1 the Estus Flask. Rings were empty there, so ring slots are not discriminated. The gaps (+0x10…+0x1C, probably arrows/bolts) are not read |
| +0x360 | 2048 × 28 bytes | Inventory array (next section) | DSRSave web `INVENTORY_START` 0x370 (+0x10 frame); **real save** |
| — | — | Attuned spells | **Not located** by any source. `Equipped.Spells` is always empty |
| searched (+0x1F240 on the real save) | u32 | Total deaths | Struct from sl2-analyzer (`DS1_DEATHS_OFF["dsr"]` 0x1F2D8), but **it moves**: see "World block" below. real save (0; plausible but non-discriminating) |
| deaths + 4 | u32 = 0xFFFFFFFF | Sentinel after deaths | sl2-analyzer; real save. Then a u32 (~1.5 M on sl2-analyzer's saves, 1,022,960 on the real save) and 2048 (both) |
| deaths + 0x11 | bit array | **Event flags** (see below) | sl2-analyzer's 127721 − 0x1F2D8 = 0x11; **real save** |

Soul level check: `SL = classStartSL + (sum of 8 attributes − classStartSum)`, using the class table in `stats-dsr.md`
(2 wikis agree). The reader warns if the save disagrees. A disagreement means either an edited character or a
mislocated field.

### Inventory records

The inventory is a **fixed array of 2048 records of 28 bytes at +0x360** (ending at +0xE360, where a different u32
follows). DSRSave's web editor reads it from there (`INVENTORY_START` 0x370 in its frame); its C# editor counts the
same array from 30 records earlier (`0x370 − 30·28`). The equipment index array (+0x298) indexes this array: on the
real save every equipped index points at the record with the same id. On the real save the four key items are at
indices 0–3 and **Fists is at index 64**, so 0–63 look like a key-item block (inferred from one save; the reader checks
for Fists at 64 before trusting the base).

The first version of this reader did what alfizari and sl2-analyzer do: search `+0x98C … +0xB8C` for
`00000000 00000000 A0BB0D00` (the end of record 63, then type 0, id 900000 = Fists) and read 2048 records from Fists.
On the real save that **dropped all four key items** and ran 64 records past the end of the array. The reader now reads
the array at +0x360 when Fists is at index 64 there, and uses the Fists search only as a fallback (with a warning),
placing record 0 at Fists − 64·28. Field names come from DSRSave; the field order is confirmed by parsing alfizari's
587-record "all items" blob and by the real save.

| Record + | Type | Meaning |
|---|---|---|
| 0 | u32 | Type: 0x00000000 weapon/shield/ammo/catalyst, 0x10000000 armor, 0x20000000 ring, 0x40000000 goods (spells are goods). 0xFFFFFFFF = empty |
| 4 | u32 | Item id with the upgrade baked in (below) |
| 8 | u32 | Quantity |
| 12 | u32 | Sort order. The low 12 bits are an index; the high bits are unknown (alfizari `resolve()`) |
| 16 | u32 | 1 = record in use (DSRSave "Exists") |
| 20 | u32 | Durability |
| 24 | u32 | Unknown (0, 1 or 6 in alfizari's blob) |

The reader reads all 2048 records. It skips empty or unused ones, plus the Fists and naked-armor (900000–903000)
placeholders, and skips (and counts in a warning) any record whose type is not one of the four above. Each equipment
slot's index must point at a record with the same id; a mismatch adds a warning. (The first version used index *i* at
`+0x18 + 28·i`, a misreading of DSRSave's C# frame; on the real save that produced "8 of 8 slots do not match".)

Record +12 ("sort order"): DSRSave's web editor tests the hypothesis that bytes 14–15 are a CRC-16 of the item id. Not
needed for reading; unverified here.

**Ids.** A weapon is stored as `base + path·100 + level`, where base ends in 000. Paths 1–9 are Crystal, Lightning,
Raw, Magic, Enchanted, Divine, Occult, Fire and Chaos (DSRSave `ItemInfusion`, sl2-analyzer `DS1_INFUSION` and the
Smithbox row names `… [Crystal]` at +100 agree). Armor is stored as `base + level`. Rings and goods are stored as-is.
Ammo is weapon ids 2,000,000–2,199,999. A goods id that appears in the `Magic` param is a spell. (Real save: plain
ids only, no infusions or upgrades, so the decoding is checked on the synthetic save only.)
Naming caveat: the Smithbox row names call goods 201 "Estus Flask - Drained" and 200 "Estus Flask", while DSRSave's
items.json calls 0xC9 (201) "Estus Flask"; the real save holds 201 with quantity 4 at Firelink. The names data may have
the two swapped (open question 8). In `GameCharacter`,
`InventoryItem.Id` is the param row (`stored − level`, infusion path kept), and `Upgrade` and `Infusion` hold the rest.
`Loadout` holds param rows too, so the equipped item's level is only in the inventory list. Item storage (the Bottomless
Box) has not been located.

## Event flags (bosses)

`DsrSaveReader.IsFlagSet(byte[] slotData, int flagId)` (it forwards to `DsrEventFlags.IsFlagSet`). `slotData` is
`DsrSaveFile.Character(slot)`, the decrypted character entry with its length prefix.

The flag id → bit mapping is the game's own addressing, as DSR-Gadget implements it for memory (`DSRHook.getEventFlagOffset`):

```
id as 8 digits  G AAA S NNN     (short ids get leading zeros: 16 -> 00000016)
regionOffset = groupBase[G] + areaIndex[AAA] * 0x500 + S * 128 + (NNN - NNN % 32) / 8
mask         = 0x80000000 >> (NNN % 32)        applied to the little-endian u32 at regionOffset
groupBase: 0 -> 0x0, 1 -> 0x500, 5 -> 0x5F00, 6 -> 0xB900, 7 -> 0x11300
areaIndex: 000 0, 100 1, 101 2, 102 3, 110 4, 120 5, 121 6, 130 7, 131 8, 132 9, 140 10, 141 11,
           150 12, 151 13, 160 14, 170 15, 180 16, 181 17
save byte = region + regionOffset + (31 - NNN%32) / 8,   bit = 1 << ((31 - NNN%32) % 8)
             (region = deaths + 0x11, searched per save; +0x1F251 on the real save, +0x1F2ED on sl2-analyzer's)
```

Ids with an unknown group or area are refused (an `ArgumentException`, or `false` from `TryIsFlagSet`); they are never guessed.

### World block: where deaths and the flag region are

Where the region sits **in the save** is not published by DSR-Gadget, because it reads memory. sl2-analyzer searched one
real NG+2 save for an offset at which all 12 of its boss flags and both Bells of Awakening read set. It found exactly one,
data offset 127721 (+4 → +0x1F2ED), and treats it as a per-game constant. In both PtDE and DSR the region starts 0x11
bytes after the deaths counter, which is followed by `0xFFFFFFFF`, a u32 and `2048`.

**On the real save that constant is wrong: the whole block is 0x9C bytes earlier** (deaths at +0x1F240, flags at
+0x1F251). The struct `[deaths][FFFFFFFF][u32][2048]` occurs exactly once in the entry, and the flags 0x11 after it
make sense (Asylum Demon set, flags concentrated in Firelink and the Asylum). Read at sl2-analyzer's constant, the same
save reported **Pinwheel** defeated (a 17-minute SL 4 character) and **no death count** (no sentinel). The density guard
did not catch it: the wrong spot reads 0.0014, as sparse as the right one (0.0016). So the block moves with
something variable-length before it. DSRSave's web editor agrees that it moves: it finds world flags, bonfires and
NG+ relative to "pattern1", the **last** `FFFFFFFF 00000000 FFFFFFFF 00000000` in its window 0x1F000–0x1FFFF, and says
the distance from the fixed gesture table (+0x1E498 here) to pattern1 varied from 0xCD6 to 0xD7E across 26 characters.
On the real save pattern1 is at +0x1F1FE, deaths = pattern1 + 0x42, flags = pattern1 + 0x53.

`DsrEventFlags.FindWorldBlock` therefore searches +0x1E000 … +0x21000 for the deaths struct, takes it when it is unique
(or, if not unique, the one at pattern1 + 0x42), and warns when pattern1 disagrees or is missing. If neither locates it,
the reader reports no deaths and no bosses. `IsFlagSet(slotData, flagId)` does the search itself; pass the region base
to the 3-argument overload to avoid repeating it.

### What the checks cover

- My implementation reproduces sl2-analyzer's 12 published `(offset, mask)` pairs exactly (group 1).
- DSRSave's `npc_data.json` death bits, relative to pattern1, reproduce the same addressing from pattern1 + 0x53 for
  Quelaag (9) and O&S (12) (group 0, region byte 2) and Gwyndolin (11510900) and Artorias (11210001) (group 1).
  That is a second, independent source that **group 0 sits at the start of the region**, contiguous with group 1.
- Real save: flag 16 (Asylum Demon, group 0, region byte 1) is set; the other 13 short boss ids and all 12 8-digit
  boss ids in `data/bosses/dsr.tsv` are clear, which is right for this character.

Not covered: an 8-digit boss flag that is actually set on a real save read by this code; groups 5/6/7 (offsets
≥ 0x5F00; sl2-analyzer's sanity span stops at 23156 bytes).

Guard: before reporting bosses, the reader still checks that the region's bit density is at most 0.05 (sl2-analyzer:
0.007 at the true base, ~0.32 in ordinary data). As shown above it only catches gross mislocation.
Boss ids and flags come from `data/bosses/dsr.tsv` (columns `boss_id`, `defeat_flag`), which another task compiles.

## NG+: the two sources disagree

alfizari (and sl2-analyzer, which copies it) reads NG+ at a fixed anchor + 0x1E3A7 = +0x1E5AE. DSRSave's web editor
reads it at pattern1 − 0xBC0 (+0x1E63E on the real save), which moves with the world block. They are the same byte only
when pattern1 is at its smallest distance from the gesture table (0xCD6, by DSRSave's own range), and on the real save
they are 0x90 apart; both read 0 there (an NG character), so the save cannot tell which is right. Between them sits a
list that looks variable-length: a u32 count (0x24 = 36 on the real save) right after the gesture table's terminator,
then 36 u32 ids, which is exactly 0x90 bytes. If that list grows, everything after it moves, which supports DSRSave;
but sl2-analyzer says it read NG+2 correctly at the fixed spot on its own mule. The reader reads both and reports
`NewGamePlus` only when they agree; otherwise it reports null and a warning with both values (open question 7).

## What Michael needs to provide

With one real third-party save already checked, the most useful saves from Michael are an **NG+** character (settles
NG+) and a **late-game** one with rings, infused weapons, spells and many deaths.

1. **The save file.** Copy `%USERPROFILE%\Documents\NBGI\DARK SOULS REMASTERED\<numeric folder>\DRAKS0005.sl2` to
   `data/saves/DRAKS0005.sl2`. Use a copy and leave the original alone. The game must be closed when you copy it.
2. **What the game shows for that save**, for each used slot, to compare against what the reader prints:
   - name, SL, the 8 attributes, humanity, souls, and the NG cycle shown on the load screen;
   - play time from the load menu;
   - equipped weapons (L1/L2/R1/R2), armor and rings;
   - roughly how many deaths (from the in-game counter if available, or approximately);
   - which bosses are dead (the main ones: Asylum Demon, Gargoyles, Taurus, Capra, Quelaag…).
   A screenshot of the status and equipment screens is enough.
3. **Best, if possible: a before/after pair.** Copy the save, then do exactly one thing and copy it again. Good
   choices: kill one boss (Asylum Demon, a short-id flag; or Taurus Demon, an 8-digit flag), die once, or level one
   attribute. One pair is enough to confirm the flag region, deaths and stats.

With (1) and (2), run the reader. If it matches, set `DsrSaveLayout.VerifiedAgainstRealSave = true`, update this table's
"Verified how" column, and remove the matching lines from `UnverifiedLayoutWarnings`.

## Open questions

1. Group-0 boss flags (ids 2–16): now supported by the real save (Asylum Demon) and DSRSave's bits (Quelaag, O&S).
   Still to see: one 8-digit boss flag set on a real save read by this code, and a late-game character.
2. Is the character block always at +0x207? DSRSave hard-codes it, while alfizari and sl2-analyzer search for the anchor.
   It is at +0x207 on the real save. The reader handles both cases.
3. What moves the world block (deaths + flags)? The reader searches for it, so this matters only for writers and for
   NG+ (question 7).
4. Where are attuned spells (the `EquipMagicData` equivalent) and the Bottomless Box?
5. What is `+0xE8`? souls_givifier treats it as a second souls field; it equals souls held on the real save.
6. Is the non-zero last u32 of each used entry's data an inner checksum? This only matters for writing.
7. NG+: alfizari's fixed byte or DSRSave's pattern1 − 0xBC0? Needs one of Michael's NG+ characters.
8. Estus Flask names: are goods 200/201 swapped in the Smithbox row names (`data/ref/rownames/DS1R`)?
9. Rings, infusions, upgrades, ammo and spells have not been seen in a real save read by this code.

## Sources (all read 2026-10-29)

- jtesta/souls_givifier @ bbaf104 (`souls_givifier.py`): DSR key, entry decryption, padding, menu occupancy 176 / records 192 + 400·i / 13-char names, souls at data 224/228, name at data 244. https://github.com/jtesta/souls_givifier
- mi5hmash/SL2Bonfire @ 5eb6c22 (`BonfireCore/Models/BND4/Bnd4Entry.cs`, and `profiles/Dark Souls I Remastered v1.03.bin`, decoded with the app's own `Decrypto`): key, MD5-then-IV signing, padding, save folder and file name, `SlotsOccupancyOffset` 176, `SlotsDataOffset` 192, `SlotLength` 400, `MaxCharacterNameLength` 13. https://github.com/mi5hmash/SL2Bonfire
- pawREP/Dark-Souls-Remastered-SL2-Unpacker @ 23b5def (`DSRSL2Unpacker.cpp`): key, file size 0x4204D0, data at 0x2C0, stride 0x60030. https://github.com/pawREP/Dark-Souls-Remastered-SL2-Unpacker
- Piroshkiv/DSRSave @ 69f926a (`DSRSaveEditor.cs`, `Editors/StatsEditor.cs`, `NameEditor.cs`, `CovenantEditor.cs`, `InventoryEditor.cs`, `InventoryItem.cs`): key and geometry, stats, humanity, SL, class, names, covenant, item record fields, equipment arrays. Its offsets are prefixed-plaintext + 0x10 (= data + 0x14). https://github.com/Piroshkiv/DSRSave
- Same repo, web editor `ds1-save-editor/src/apps/ds1/lib/` (`SaveFileEditor.ts` phantom-block note, `Character.ts` `findPattern1`, `NG_PLUS_RELATIVE_OFFSET`, gesture table note, `Inventory.ts` `INVENTORY_START` 0x370 and `EQUIPMENT_SLOTS`, `slotDuplicator.ts` `OCCUPIED_FLAG_BASE`, `data/npc_data.json` boss bits): inventory base, equipment index meaning, pattern1, NG+ conflict, world flags. Same author as the C# editor, so one lineage.
- Same repo, `ds1-save-editor/public/DRAKS0005.sl2` (added in 3842bc2): the real save used for checking. Read from a copy outside this repo; not committed.
- alfizari/Dark-Souls-Remastered-Save-Editor @ 9cacabc (`src/Final.py`): magic anchor and stat distances, NG+ distance 0x1E3A7, name 0xF4 and copy at magic−139, inventory scan from 0x988, 28-byte records, all-items blob. https://github.com/alfizari/Dark-Souls-Remastered-Save-Editor
- darthdemono/sl2-analyzer @ 8b77baf (`sl2/ds1.py`, `sl2/crypto.py`, `sl2/detect.py`, `db_ds1/boss_flags.json`, `README.md` "DS1 event flags" and "Assorted offsets"): flag-region base 127721, deaths 0x1F2D8 plus sentinel, menu +36/+40, density guard, 12 boss (offset, mask) pairs, real-save measurements. https://github.com/darthdemono/sl2-analyzer
- JKAnderson/DSR-Gadget @ 4c34636 (`DSR-Gadget/DSRHook.cs` `getEventFlagOffset`, `DSROffsets.cs` `ChrData2`): event-flag addressing and `PlayerGameData` memory offsets. https://github.com/JKAnderson/DSR-Gadget
- tarvitz/dsfp 0.0.1 (PyPI sdist, `dsfp/constants.py`): the PtDE layout. I used it only to compare frames. https://pypi.org/project/dsfp
- Item names: Smithbox row names in `data/ref/rownames/DS1R/`. Class starting values: `docs/research/stats-dsr.md`.
