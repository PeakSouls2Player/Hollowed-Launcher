# Dark Souls II: Scholar of the First Sin: the save file (`DS2SOFS0000.sl2`)

This is the layout behind `DSCollection.Core.Games.Ds2.Ds2SaveReader`, which reads every non-empty slot into a
`GameCharacter`. The reader never writes to the save.
Code: `src/DSCollection.Core/Games/Ds2/` (`Ds2SaveLayout.cs` holds every offset, `Ds2SaveFile.cs` does the decryption,
`Ds2SaveReader.cs` the parsing, `Ds2EventFlags.cs` the flags, bosses and bonfires, `Ds2ItemNames.cs` the names).

Written 2026-10-29.

## How much to trust this

| Label | Meaning |
|---|---|
| **real save** | Checked against Michael's `data/saves/DS2SOFS0000.sl2`, a read-only copy. Its four used slots are: 1 MIKE (Swordsman, 21 min), 2 ACHILLES (edited with Michael's `--max-stats` / `--light-all`), 3 test (a fresh Sorcerer) and 4 (blank name, all stats 1, class byte 10 = Deprived, summary map 19420000, which is not a vanilla map). Slot 4 was not produced by normal play: a Deprived starts with every stat at 6, and its map is presumably one of Michael's mod maps. Whether a save editor or the mod made it is unknown. |
| **sample save** | Checked against the decrypted save that alfizari's editor repo ships in `src/decrypted_output/`. Its slots are: 1 "Nele" (SL 370, NG+2, edited, with infused and upgraded gear), plus untouched new characters: 2-4 Swordsman, 5 Sorcerer, 6 Knight. That save was rebuilt into a BND4 in memory for the test. Nothing from it is redistributed. |
| **Michael** | From Michael's own `data/ref/michael-code/SaveDev.cs` / `ds2-re-notes.md`, which he decoded by diffing saves. |
| **N sources** | Open-source tools (listed under Sources) that agree. |
| **unverified** | Has a single source, or no source at all. The reader adds a `GameCharacter.Warnings` entry whenever it relies on one of these. |

**Offsets convention.** Every offset below is relative to the entry's plaintext **including** its 4-byte length prefix,
as `SoulsFormats.Cryptography.SL2Decryptor.DecryptSL2File` returns it. Michael's offsets use the same convention.
sl2-analyzer and alfizari's editor strip the prefix, so their published numbers are 4 lower. For example, their name offset is 960 and ours is 0x3C4 = 964.

## Container

| What | Value | Verified how |
|---|---|---|
| File | BND4 with 23 entries: `USER_DATA000` … `USER_DATA022` | real save |
| Entry encoding | `MD5(IV + ciphertext)` (16 bytes), then `IV` (16 bytes), then AES-128-CBC ciphertext. The key is SoulsFormats' Scholar key (`SL2Decryptor.GetScholarSaveKey`). | real save: all 23 MD5s match. Michael. |
| Plaintext | `u32 length`, then the data, then padding to 16 bytes | real save: all four sources agree |
| `USER_DATA000` | Data List (title-screen) summaries, first copy (6800 bytes) | Michael, real save |
| `USER_DATA001` … `010` | Character entry of Data List slot 1 … 10 (111,296 bytes each) | Michael, real save |
| `USER_DATA011` … `020` | World entry of slot 1 … 10 (501,936 bytes each): event flags, bonfires, per-map state | Michael, real save |
| `USER_DATA021` | 2 MB, not character data (contents not studied) | — |
| `USER_DATA022` | Data List summaries, second copy | Michael |

**Wrong-game saves are refused.** The MD5 does not depend on the key, so a DS3, DSR or vanilla-DS2 `.sl2` passes the MD5 check and "decrypts" to noise. `Ds2SaveFile.Parse` therefore throws `InvalidDataException` when `USER_DATA000`'s length prefix does not fit the entry (added in the adversarial review). Before the fix, `Ds2SaveReader.Read` returned ten garbage characters, with all six "bosses defeated", for `DS30000.sl2`, `BonfireCollection.sl2` and `DRAKS0005.sl2`. It now throws for all three.

A slot counts as **occupied** when its `USER_DATA000` summary has soul level ≥ 1. This matches Michael's slots 1-4 and the sample's slots 1-6.
alfizari's editor uses a different, independent test: `USER_DATA000[0x380 + 0x1F0 × (slot − 1)] != 0` (892 without the prefix). It gives the same slots on both saves. Empty summary records are all zeros on both saves.
**Open:** sl2-analyzer says that deleting a character in game "only clears its entry in the header title list". It decides occupancy from the summary *name*, and by that test Michael's blank-named slot 4 would count as empty. No save with an in-game deletion has been examined, so it is unknown whether deletion also zeroes the summary soul level.
The bytes of an empty character entry are left-over garbage, so the summary is the only reliable test.
The 10th summary record overlaps other data from +0x90 onward, so the reader only uses the first 0x90 bytes of a record.

## Data List summary record (`USER_DATA000`, record base `0x4D4 + 0x1F0 × (slot − 1)`; the copy in `USER_DATA022` has its records at `0x188 + 0x1F0 × (slot − 1)`)

| Offset | Type | Meaning | Verified how |
|---|---|---|---|
| +0x20 | u16 × 9 | Attributes, in the same order as the character entry (see below) | Michael, real save (matches the character entry) |
| +0x36 | UTF-16 | Name | Michael, real save |
| +0x78 | u32 | **Play time, seconds** | Michael (label) + sl2-analyzer (a ~1-minute differential: +62 s). Real save: 21:37 / 32:21 / 10:55 / 9:23, which is plausible for these test characters |
| +0x7C | u32 | Current map | Michael |
| +0x80 | u16 | Soul level (the reader uses it as the "occupied" test) | Michael, real save |

## Character entry (`USER_DATA0(slot)`)

| Offset | Type | Meaning | Verified how |
|---|---|---|---|
| +0x24 | u16 | VGR | Michael, real save |
| +0x26 | u16 | END | Michael, real save |
| +0x28 | u16 | VIT | Michael, real save |
| +0x2A | u16 | ATN | Michael, real save |
| +0x2C | u16 | STR | Michael, real save |
| +0x2E | u16 | DEX | Michael, real save |
| +0x30 | u16 | **INT** | real save. Fresh Swordsman: 7 / 5 / 6 at +0x30 / +0x32 / +0x34, and the class is INT 7, FTH 5, ADP 6. Fresh Sorcerer: 14 / 4 / 8, and the class is INT 14, FTH 4, ADP 8. The review re-checked both class pages on Fextralife, and also checked the sample's fresh Knight: VGR 12 … INT 3 / FTH 6 / ADP 9, which matches the Knight page. Also 3 sources: DS2S-META's in-memory order (INT 0x14, FTH 0x16, ADP 0x18), sl2-analyzer and alfizari. **This corrects `SaveDev.cs`**, whose comment says `… ADP INT FTH`. Its SL check could not catch the mistake, because a sum is the same in any order. `docs/research/stats-ds2.md` found the same thing. |
| +0x32 | u16 | **FTH** | as above |
| +0x34 | u16 | **ADP** | as above |
| +0x3C | u32 | Soul level. It equals the sum of the nine attributes − 53 in an unedited save | Michael, real save (slots 1-3; slot 4 was edited and breaks it, and the reader warns) |
| +0x40 | u32 | Souls held | Michael, real save, alfizari, sl2-analyzer |
| +0x44, +0x48 | u32 | Soul memory, two copies; the larger one is the total | Michael (the copies are equal on the real save; the reader takes the max) |
| +0x4C | u32 | Current HP (not maximum HP) | `stats-ds2.md` (real save). The reader does not use it. |
| +0x6C | u32 | **Total deaths** | **unverified**, single source: sl2-analyzer (a 201→202 differential). Real save reads 2 / 1 / 0 / 1. sl2-analyzer says +0xBC and +0x1C6C are mirrors. On Michael's save they agree (2,2,0 / 1,1,1 / 0,0,0 / 1,1,1), but on the NG+2 sample they read 196 / 33 / 286, so they are not plain mirrors. Warning emitted. |
| +0xC1 | u8 | Current covenant | sl2-analyzer (not read) |
| +0x17E, +0x17F | u8 | Gender (1 = female), hollowing | sl2-analyzer (not read) |
| +0x190 | u32 × 6 | **Equipped hand slots: L1, R1, L2, R2, L3, R3** (ItemParam ids; 3400000 = bare hand, which the reader turns into `null`) | DS2S-META's in-memory `PlayerEquipment` uses the same interleaved order (L1 0x86C, R1 0x880, L2 0x894 …). On the sample save, the fresh Knight's only weapon (Broadsword) is at +0x194 (R1) and Nele's King's Shield is at +0x190 (L1). The real save matches the starting classes: Swordsman Scimitar R1 + Shortsword L1, Sorcerer staff R1 + Dagger R2. |
| +0x1A8 | u32 × 4 | **Equipped head, chest, hands, legs** as **ArmorParam** ids (= ItemParam id − 10,000,000). 11001100-11001103 are the "[Body]" (naked) rows, which the reader turns into `null`. The reader returns ItemParam ids. | real save: MIKE's equipped 12460100… = his inventory's Tseldora set 22460100…. The fresh Sorcerer (real save) and the fresh Knight (sample) have no helmet (11001100), exactly as the Fextralife class pages list their starting armor. |
| +0x1B8, +0x1BC | u32 | 0 on every slot seen | — |
| +0x1C0 | u32 × 4 | Equipped arrows 1-2 and bolts 1-2 | sample (Lightning / Magic Arrow). Not in the model, so the reader does not output them. |
| +0x1D0 | u32 × 4 | **Equipped rings** (the +N is part of the id, e.g. 40020002 = Chloranthy Ring+2) | real save (MIKE's Life Ring + Ring of Steel Protection; `stats-ds2.md` matched the Life Ring to the HP value) |
| +0x1E0 | u32 × 10 | Quick items (belt) | real save (Lifegem) + sample. Not output. |
| +0x208 | u32 × 14 | **Attuned spells** (empty = −1) | real save: the fresh Sorcerer's Soul Arrow. Sample: Sunlight Blade ×2, Dark Weapon, Sacred Oath. 14 entries, matching the 14 spell entries of the equip index table (write-ds2.md); layout and writer: ds2-attunement.md. |
| +0x3C4 | UTF-16, up to 16 characters | Name | Michael, real save, sl2-analyzer, alfizari |
| +0x404 | u8 | Starting class (9 Swordsman, 7 Sorcerer, 2 Knight, 1 Warrior, 10 Deprived …) | real save (MIKE 9, test 7) + sl2-analyzer. Not output. |
| +0x408 | u16 | **Playthrough number: 1 = NG, 2 = NG+1 …**. The reader sets `NewGamePlus = value − 1`. | alfizari (`ng_distance`) + sl2-analyzer. The real save only has 1 (all its characters are on their first playthrough). The sample has 3 on an SL 370 character with 9M soul memory. A warning is emitted when the value is > 1. |
| +0x1E30 … +0x10E20 | 16-byte records | **Inventory** (record layout below) | alfizari + sl2-analyzer (both give these ranges); real save |
| +0x10E34 … +0x11DF4 | 16-byte records | **Key items and gestures** | same |

### Inventory record (16 bytes)

| Offset | Type | Meaning | Verified how |
|---|---|---|---|
| +0 | u32 | ItemParam id (0 = empty record) | real save: every id resolves through `ItemParam.json` except the ones listed under open questions |
| +4 | u32 | 0 in every real record (one editor-spawned sample character has 0x100) | — |
| +8 | u16 (+ u8, u8) **or** f32 | Goods, ammo, keys: the count is the low u16. The Estus Flask keeps its current/max charges in bytes +10/+11 (e.g. `01 00 0C 0C`), and its byte +12 holds 6 on the sample. That byte is probably the Estus upgrade level, which the reader drops (**unverified**). Reusable goods (Dragon Head Stone 60405000, Dragon Torso Stone 60406000) hold an f32 durability here instead (`00 00 0C 42` = 35.0), so their low u16 is 0. The reader therefore reports a goods quantity of at least 1 (review fix; before it, they read ×0). Weapons, armor and rings: f32 durability. Spells: a small number that looks like casts (Soul Arrow 30, Heal 5); **unverified**, and the reader reports spell quantity 1. | real save: the Swordsman's 10 Lifegems = 0x0A, as on Fextralife's class page. sl2-analyzer. |
| +12 | u8 | **Reinforcement (+N)** for weapons and armor | **real save:** MIKE's Scimitar and Shortsword have 1, and Fextralife's Swordsman page says "Scimitar +1 and Shortsword +1". The same holds on all three fresh sample Swordsmen. Sample: armor up to +10 (Alva Armor). sl2-analyzer agrees. |
| +13 | u8 | **Infusion** (weapons): 0 Normal, 1 Fire, 2 Magic, 3 Lightning, 4 Dark, 5 Poison, 6 Bleed, 7 Raw, 8 Enchanted, 9 Mundane | 2 sources for the id table (DS2S-META `DS2SInfusion.cs`, sl2-analyzer citing Atvaark's CE guide). On the sample, e.g. Red Iron Twinblade +10 Lightning and Black Witch's Staff +10 Dark. Michael's characters have no infused weapon, so not **real save**. |
| +14 | u16 | 0 in every record seen | — |

There is one record per weapon, armor piece, ring or spell, and one per stack of goods.
Categories come from the id range (`Ds2ItemNames.Categorize`, following Michael's notes and checked against the row names):

| ItemParam id range | Category |
|---|---|
| 1M-9.99M | weapons and catalysts |
| 11M-19.99M | shields (reported as `Weapon`) |
| 21M-29.99M | armor |
| 31M-39.99M | spells |
| 40M-49.99M | rings |
| 60,760,000-60,969,999 | ammo |
| 63M | gestures (`Other`) |
| the rest of 50M-69.99M | goods and keys |

## World entry (`USER_DATA0(10 + slot)`)

| Offset | Type | Meaning | Verified how |
|---|---|---|---|
| +0x26D14 | u32 8, u32 0x6B, u32 0x21C8, then zeros | Constant header in front of the flag section (the same on all 6 world entries checked) | real save + sample |
| +0x26D34 | 1250 bytes (stride 0x4E4) | **Event flags, category 10** (flags 100000-109999) | Michael (diffs). The real save has 34 / 148 / 102 / 95 flags set in categories 10 + 20. |
| +0x26D34 + 0x4E4 | 1250 bytes | **Event flags, category 20** (200000-209999) | Michael |
| +0x26D34 + 2×0x4E4 … | ~3 × 0x4E4 + 0x208 bytes | More bit arrays with data, holding unknown categories | **unverified**, not used |
| +0x282CC | u16 × 256 | Bonfire ids (MapObjectBonfireParam), sorted, 0-terminated | Michael. sl2-analyzer's code comment says that this array "shifts between saves", and it searches for the array by content. The review ran that content search, the longest run of known bonfire ids, on all 10 occupied world entries of the two independent saves (Michael's 4, the sample's 6). It always starts at exactly +0x282CC, so the fixed offset holds on every save seen. `Ds2EventFlags.Bonfires` now returns an empty list when the ids are not strictly ascending, as Michael's SaveDev does (empty slots hold garbage there). Real save: 77-87 ids, with 86/87 lit on ACHILLES after Michael's `--light-all`. sl2-analyzer (via Jappi88's editor) has the same table at "MapData + 0x1598", and 0x26D34 + 0x1598 = 0x282CC, so the two independent decodings agree. |
| +0x284CC | u8 × 256 | Bonfire level (0 = unlit) | Michael |
| +0x28ECE | u8, u8, u16 | Last rested bonfire | Michael (not read) |
| +0x1862, +0x65CD, +0x70E0, +0xB33A, +0xDF7B, +0x116C4 | u8 | Bytes that are non-zero once The Last Giant / Executioner's Chariot / The Rotten / Giant Lord / Velstadt / Darklurker is dead (current cycle) | **unverified**, single source: sl2-analyzer `db_ds2/boss_flags.json` (their offsets + 4), "verified by a 41-boss differential matrix" on their saves. All six are 0 on Michael's save, which is consistent: his characters have not reached any of these bosses. The NG+2 sample reads Last Giant, Chariot and Rotten as dead. |

### Event flags: how a flag id maps to a byte and bit

```
category = flagId / 10000          // 10 → flags 100000-109999, 20 → 200000-209999
bit      = flagId % 10000
offset   = 0x26D34 + index(category) * 0x4E4 + (bit >> 3)     // index: 10 → 0, 20 → 1
mask     = 0x80 >> (bit & 7)                                   // MSB first
```

The bit rule (`byte = (id % 10000) >> 3`, `mask = 1 << (7 − (id % 10000 & 7))`) is the game's own. Two sources give it:

- SoulSplitter's decompiled DS2 `ReadEventFlag`. In memory, the flag manager at `[GameManagerImp+0x70]+0x20` holds a hash table of (category, byte count, bytes) nodes.
- Michael's `SaveDev.FlagBit`.

API, all read-only:

- `Ds2SaveReader.IsFlagSet(byte[] worldData, int flagId)` is the same as `Ds2EventFlags.IsFlagSet`. It throws `NotSupportedException` for a flag whose category is not located.
- `Ds2EventFlags.TryIsFlagSet(worldData, flagId, out bool isSet)` returns false instead of throwing.
- `Ds2EventFlags.IsLocated(flagId)` and `Ds2EventFlags.Locate(flagId)` give the offset and mask.
- `Ds2SaveFile.Open(path).World(slot)` returns the decrypted world entry to pass in.
- `Ds2EventFlags.Bonfires(worldData)` returns the bonfire table.
- `Ds2EventFlags.BossStateBytes` / `BossesFromStateBytes(worldData)` give the six sl2-analyzer boss bytes. The reader puts these into `GameCharacter.BossesDefeated`, using the boss ids from `data/bosses/ds2.tsv`, and adds a warning.

**Bosses, plainly:** no source names DS2 boss *event flags*, and `data/bosses/ds2.tsv` holds SoulSplitter's in-memory **kill-counter offsets** (0x28-0x118 into `[[[GameManagerImp+0x70]+0x28]+0x20]+0x8`), not flags.
I searched the NG+2 sample's character, world, `USER_DATA000`, `021` and `022` entries for an s32, s16 or u8 array that is non-zero at the offsets of the mandatory bosses, and found nothing convincing. Michael's characters have killed no boss, so his save cannot answer this. So where the save stores the counters is still open.
Map-local flags (7-digit ids such as `1010xxx` for m10_10, set per bonfire in Michael's notes) are stored outside the category 10 and 20 arrays, and they are not located either.

## Sources

| Source | What it gave |
|---|---|
| Michael: `data/ref/michael-code/SaveDev.cs`, `ds2-re-notes.md` | The container, the summaries, stats/SL/souls/soul memory/name, the flag section, the bonfire table |
| darthdemono/sl2-analyzer @ `8b77baf59647252e92487f6752bb797e94c084b1`: `sl2/ds2.py`, `sl2/crypto.py`, `db_ds2/boss_flags.json` (LICENSE file: Apache-2.0; facts only, no code copied) — https://github.com/darthdemono/sl2-analyzer | Deaths, play time (+66 from the summary name), NG, inventory ranges and record fields, the infusion table, the six boss bytes |
| alfizari/Dark-Souls-2-Save-Editor-PS4-PC @ `4a804908ed51809b6bc4da32f7c06daf42eee0e8`: `src/ds2.py`, `src/pc.py`, and the `src/decrypted_output/` sample — https://github.com/alfizari/Dark-Souls-2-Save-Editor-PS4-PC | Stat offsets (INT/FTH/ADP order), NG offset, inventory/key ranges, the 4-byte prefix convention, the sample save |
| Nordgaren/DS2S-META @ `68f2fb64bf3c18ba7bf201e21835147a9aadc965`: `DS2S META/Util/DS2SOffsets.cs`, `List Items/DS2SInfusion.cs` — https://github.com/Nordgaren/DS2S-META | In-memory equipment order (L1 R1 L2 R2 L3 R3, head, chest, arms, legs), attribute order, infusion ids |
| FrankvdStam/SoulSplitter @ `aeb7cbee11ffd3c0bcf3bf5eac4a861b267b5db4`: `src/SoulMemory/DarkSouls2/scholar.cs` — https://github.com/FrankvdStam/SoulSplitter | The event-flag bit rule and flag-manager structure, and the boss kill-counter pointer chain |
| boblord14/Dark-Souls-2-SotFS-CT-Bob-Edition @ `3d0757f2b9e251a4d1ffa8ab96c72a6ef0694606`: `Event Flags/…/Set Event Flags/.cea` — https://github.com/boblord14/Dark-Souls-2-SotFS-CT-Bob-Edition | Confirms that the flag manager is `[[GameManagerImp]+0x70]+0x20` (`SetEventFlag(mgr, id, value)`) |
| jtesta/souls_givifier @ `bbaf104f89b4bb34f5271a095c9c0fe2ede9cd98` — https://github.com/jtesta/souls_givifier | Checked: only covers souls and the name for DS2 (name 960 = 0x3C4 − 4) |
| Fextralife DS2 class pages: https://darksouls2.wiki.fextralife.com/Swordsman , /Sorcerer , /Knight | Starting gear (Scimitar +1 / Shortsword +1, 10 Lifegems; Sorcerer robe + trousers + Soul Arrow; Knight with no helmet and no shield), used to check the upgrade byte and the armor slots |
| Smithbox row names `data/ref/rownames/DS2S/Param Row Names/English/*.json` | ItemParam / ArmorParam / RingParam / SpellParam names |

## Open questions

1. **Deaths.** +0x6C has a single source. The three candidate counters (+0x6C, +0xBC, +0x1C6C) agree on Michael's saves but not on the NG+2 sample.
   - Test: die once, then diff `USER_DATA0(slot)` before and after.
   - Test: start NG+ and diff, to see whether one of the counters resets per cycle.
2. **Boss defeats.** Neither DS2's boss event flags nor the save copy of SoulSplitter's kill counters is located.
   - Test: kill a boss (e.g. The Last Giant), save, and diff both the character entry and the world entry.
   - Look for an s32 going 0→1 near other counters, and for which map-flag bits change. That would also locate the map-local flag storage.
   - Until then only the six sl2-analyzer bytes are used.
3. **Bottomless Box (storage).**
   - I found no second item list in the character entry, the world entry, `USER_DATA000`/`021`/`022`, and no storage bit in the record (bytes +4 and +14..15 are always 0).
   - Test: deposit one item and diff.
4. ~~Attuned-spell array length~~: 14 (write-ds2.md, ds2-attunement.md). A spell record's +8 is probably its casts left (ds2-attunement.md E4).
5. **NG+.** The counter at +0x408 has only been seen at 1 on Michael's saves.
6. **Unnamed ids on Michael's save:** 60357000, 60358000 (slots 2-4), 7204000 (slot 2), 8103000 and 54014000 (slot 4).
   - The Smithbox `ItemParam.json` has only 1275 named rows. Compared with sl2-analyzer's `db_ds2` item lists, it is missing about 100 ids. They are mostly cut items (Gold / Fake Dead / Illusory Talisman 60380000-60400000, Yellow Sea Troches, Pungent Ooze, Rhoy's Stone, Shadow Claws 3510000, Weapon/Armor Smithbox 50640000/50650000, Wooden/Magic/Dark Greatarrow), the "Proper bow" gesture 63002000, a second Estus Flask row 60156000, and editor junk ids (892001xxx, 900008xxx). The sample's editor-spawned characters hold many of them.
   - None of Michael's five unnamed ids is in sl2-analyzer's lists either.
   - None of them is in the DS2S row names.
   - Their origin is unknown: they may be cut items, or items from Michael's own mod work (his notes mention custom 18M / 66M ids).
   - The reader keeps them with `Name = null` and a warning.
7. **Hand assignment.** The L/R order is backed by DS2S-META's memory layout and by the starting classes. No in-game screenshot of a two-weapon loadout was compared.
8. The flag arrays after category 20 (world +0x26D34 + 2×0x4E4 onward) hold data, but their categories are unknown.

## Adversarial review (2026-10-29)

A second agent tried to refute every "verified" claim. It used its own Python BND4/AES decoder, written without SoulsFormats, together with Michael's save, the alfizari sample (re-encrypted into a BND4) and the DS3/DSR saves.

**Upheld:**
- The container (23 MD5s match).
- Occupancy (agrees with alfizari's independent byte test).
- The stat order (Swordsman, Sorcerer and Knight match Fextralife).
- The SL formula (MIKE, ACHILLES, test, all five fresh sample characters, and Nele).
- The name and summary offsets: sl2-analyzer's name 1286, stride 496 and play time +66 equal 0x4D4 + 0x36, 0x1F0 and +0x78 once the prefix is added.
- The inventory and key ranges (sl2-analyzer and alfizari both give 0x1E2C-0x10E1C and 0x10E30-0x11DF0 without the prefix).
- The record fields: +4 and +14 are 0 in every record of the 10 characters, except one editor-spawned sample character.
- The hand order. Michael's Warrior ACHILLES has its Iron Parma, a shield, in slot 0 = L1. DS2S-META's `PlayerEquipment` gives L1 0x86C, R1 0x880, L2 0x894, R2 0x8A8.
- The armor conversion. For every equipped piece on both saves, the ArmorParam name equals the ItemParam name at +10,000,000.
- Every equipped weapon, armor piece, ring, spell and quick item is present in that character's inventory, on all 10 characters.
- The infusion table: DS2S-META `DS2SInfusion.cs` gives exactly 0-9.
- The six boss bytes match sl2-analyzer's `boss_flags.json` + 4.
- The flag bit rule matches SoulSplitter's `ReadEventFlag`.
- The flag counts 34 / 148 / 102 / 95 recount exactly.

**Fixed:**
- Wrong-game saves are now refused (see Container).
- Goods quantity: a goods record no longer reads ×0.
- The bonfire table is now checked for ascending ids.
- Slot 4's soul-level warning no longer claims that the save was "edited outside the game". It now says the attributes or level were not set by normal play.

**Still unverified:** everything that was already labelled unverified above (deaths, NG+, infusion on Michael's data, the boss bytes, storage, the spell-array length), plus the Estus byte +12 and the deleted-slot question.
