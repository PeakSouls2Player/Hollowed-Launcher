# DS2 attunement slots in the save (evidence ledger)

Question: where a Dark Souls II SotFS character entry (`USER_DATA0(slot)`, decrypted, offsets include the 4-byte length
prefix like the rest of DSCollection) keeps the attuned spells, and how a record is encoded, so `dsc write` can attune
spells (`WritePlan.Attuned`) and a DS3-attuned list can be carried into DS2.

Answer, 2026-11-03: the **location and the record format are observed** in game-written saves. The DS2 writer writes
`WritePlan.Attuned`. One byte, the selected spell, is inferred from three characters and one source; the writer only
moves it from "none" (0xFF) to 0, as the game does on the first attunement.

## Evidence

| # | Claim | Label | Evidence |
|---|---|---|---|
| E1 | 14 u32 spell ids at character `+0x208` (up to `+0x240`), packed from the first, empty = `-1` (`0` on never-saved characters) | **OBSERVED** | Michael's "test" Sorcerer: `31010000` (Soul Arrow) in slot 1, the other 13 `-1`, in all 36 file copies on this PC that hold that slot (save list below). alfizari sample slot 1 (ATN 50, a played NG+ character): `32260000, 32260000, 34060000, 32230000` (Sunlight Blade, Sunlight Blade, Dark Weapon, Sacred Oath), then `-1`; sample slot 5 (fresh Sorcerer): Soul Arrow. Never-saved sample slots 2 and 6 hold `0` in all 14. No character has a gap |
| E2 | Each spell slot k also has a u16 **global record index** at equip index table position `28 + k` (table at `+0x11E34`), `0xFFFF` = empty; the record holds the same id | **OBSERVED** | Michael's Sorcerer: index `0x0F` (or `0x0E`/`0x0B` in older copies) = a main-list record of id 31010000 with `+8 = 0x1E`. Sample slot 1: indexes 375, 329, 205, 366, each a record of the listed id. Every `-1` id has `0xFFFF`. The table's 14 spell entries are the structural reason for 14 (write-ds2.md, "Spell array length") |
| E3 | The same spell can be attuned twice, from two inventory records | **OBSERVED** | Sample slot 1: Sunlight Blade at records 375 and 329. `WritePlan.Attuned` lists ids, so the writer attunes an id once (duplicates refused) |
| E4 | A spell record's `+8` u32 is its casts left; attunement does not change it | **INFERRED** | Soul Arrow `0x1E` = 30 = its DS2 casts at full (Fextralife); the sample's Sunlight Blade 2, Dark Weapon 6, Sacred Oath 5 (partly used). Not written by the attunement code |
| E5 | `USER_DATA022`'s summary record keeps a full copy of character `+0x190..+0x240`, spells included | **OBSERVED** | Copy at record `- 0xB0` equals the character's 0xB0 bytes on every game-written slot (sample slot 1 with 4 spells, Michael's Sorcerer). er-save-manager's comment says the load-screen copy is only `0x7C` bytes (no spells); the bytes on disk say otherwise. The writer's existing mirror update covers it |
| E6 | u8 at `+0x10E31` = index of the selected attuned spell, `0xFF` before any attunement, `0` once one is | **INFERRED** (3 game-written characters + 1 source) | `0x00` on the three game-written attuned characters (Michael's Sorcerer, sample slots 1 and 5); `0xFF` on every never-attuned fresh character (sample slots 2, 3, 4, 6; Michael's other slots). `0x00` also on a few launcher-written slots with no spell. er-save-manager `DS2/save.py` `_SELECTED_SPELL_OFFSET = 0x10E2D` (its frame is 4 lower) "0xFF with none selected. The game sets it to 0 when the first spell is attuned". Which spell index a value > 0 means was not seen |
| E7 | In-game slot count: up to 10 from ATN, more from the Southern Ritual Band (+1/+2/+3) and Black Witch Hat (+1); the 14 records cover 10 + 3 + 1 | **INFERRED** | GameRules.Ds2Slots (10 slots at ATN 75); er-save-manager `_ATTUNEMENT_SLOT_ITEMS` (soulsplanner.com's counts). A spell takes one record whatever its slot cost (er-save-manager comment; sample slot 1 has 4 records at ATN 50 = 7 slots) |
| E8 | What the game does with more spells than the slots allow | **UNKNOWN** | No such save seen. The writer warns (it does not count slot costs or the ring/hat) |

Saves read (copies only, in a scratch folder; the originals were never opened for writing): 75 distinct DSR/DS2 files found
under `%APPDATA%\DarkSoulsII`, `%LOCALAPPDATA%\DSCollection\backups`, OneDrive `NBGI\DARK SOULS REMASTERED`, `C:\Modding`
(EchoesOfLordran backups, DSCollection scratch, master-char, handoff backups), de-duplicated by SHA-256: 62 DS2 files, 206
occupied slots. Plus the alfizari sample's decrypted entries (`src/decrypted_output/USERDATA_00..22`, 6 occupied slots).
Probe: a read-only console app over `Ds2SaveFile` that prints, per slot, the 14 ids, the 14 index entries with the records
they name, bytes `+0x10E30..33` and whether `USER_DATA022`'s copy mirrors the character.

## Sources

| Source | What it gave |
|---|---|
| alfizari/Dark-Souls-2-Save-Editor-PS4-PC @ `4a804908ed51809b6bc4da32f7c06daf42eee0e8`, `src/decrypted_output/` — https://github.com/alfizari/Dark-Souls-2-Save-Editor-PS4-PC | The sample save with 4 attuned spells (E1-E3, E6) |
| Hapfel1/er-save-manager @ `9084231c4582c96d35929acf634d1c826347094b`, `src/er_save_manager/games/DS2/save.py` (`EQUIPMENT_OFFSET`, `_EQUIP_SPELLS = (0x7C, 14)`, `EQUIPMENT_INDEX_OFFSET`, `_INDEX_SPELLS = 28`, `_SELECTED_SPELL_OFFSET`, `attune()`), `tests/test_ds2_equipment.py` — https://github.com/Hapfel1/er-save-manager | The same layout, independently (E1, E2, E6, E7); its tests build their own blocks, they read no game-written save |
| Michael's DS2 saves (above) | E1, E2, E4-E6 |

## What the writer does

`WritePlan.Attuned` (spell ids in slot order; null = keep the slot's own), `Ds2SaveWriter`:

- refuses before the file is read: more than 14 ids, an id listed twice, an id outside the DS2 spell range (31M-39.99M),
  and a spell that is neither in the DS2S row names nor (when mod ids are allowed) a row of the Collection's DS2 pack;
- after the inventory is written, puts spell k on a held main-list record of its id: the one already in a spell slot, else
  the first one; refuses a spell that is not held after the write;
- writes ids and index entries packed from slot 1, the rest `(-1, 0xFFFF)`; sets `+0x10E31` to 0 when it is 0xFF or past
  the last spell (an empty list keeps it);
- updates the summary copies through the existing equip-id mirror rule; the allowed byte ranges grow by the 14 ids, the 14
  index entries and the selected byte;
- re-reads: every spell slot holds the planned id on a record of that id, the rest empty, the selected byte in range, and the
  reader's `Equipped.Spells` equal the plan;
- warns when the spells outnumber the ATN slots (E8).

`Migrator` fills `Attuned` for a DS2 (and DS3) target from the master's attuned spells, in order: each becomes the id it is
written as in the target (the same spell, or its port: the catalog's mod id, built from GearPort's `out\ds2\spells.tsv` into
`data/items/spell-ports.tsv`). A spell with no counterpart there, a second copy, or one past 14 is skipped with a lossy
step. `AttunementMigrationTests.Ds3ToDs2MatchesGearPortsTable` runs every GearPort row (110): 97 attune as GearPort's DS2 id,
9 as the Collection's DS1 port of the same spell (the catalog row is shared with DS1, e.g. Magic Shield → 31650000, not
GearPort's 31350000), and 4 DS3 ids that are no catalog row (Combustion, Dark Orb, Morbid Temptation, Dorris Swarm) are not
attuned.

## Open (settled by one in-game run)

1. **E6**: attune two spells in game, select the second, save, and read `+0x10E31` (expect 1).
2. **E8**: load a written slot with more spells than its ATN slots and see what the game keeps.
3. That a written attunement shows in the Attune Spell menu and casts: load a slot written with `Attuned` (e.g. the test
   Sorcerer with Soul Arrow moved behind a second spell).
