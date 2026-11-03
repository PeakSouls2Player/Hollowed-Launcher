# DS3 attunement slots in the save (evidence ledger)

Question: where the DS3 character slot (`USER_DATA00N`, decrypted) keeps the attuned spells, and how a record is
encoded, so `dsc write` can attune spells (`WritePlan.Attuned`) and dscboot's `[casts]` finds them in memory.

Answer, 2026-10-30: the **location is observed**; the **encoding of an attuned record is a single source**, not yet
seen in a game-written save. The writer writes it, warns, and the first in-game run of a written save settles it.

Update, 2026-11-03 (casts-test4): **the encoding is observed**. DS3 1.15.2 loaded test.sl2's 7 written records, re-serialized
slot 1 from memory on its own save (315,067 plaintext bytes of the slot differ from the input) and wrote the 14 records and
the selected index back byte-identical: `(spell id, 0xFFFFFFFF)` per attuned spell, `(0xFFFFFFFF, 0)` empty, selected 0
(E4, E8 below). The writer's warning about E4 can go.

## Evidence

| # | Claim | Label | Evidence |
|---|---|---|---|
| E1 | The block starts at `HeldInventory + 0x8810` (`G + 0x318 + 0x8810`, right after the held inventory) | **OBSERVED** | 25 occupied slots in 9 files read with `Ds3SlotLayout` (list below): every one holds exactly 14 records `(0xFFFFFFFF, 0x00000000)` then `0xFFFFFFFF` at that offset. The 4 u32 before it end the inventory (`.., 0, 0, last index`), and the bytes after it are the quick-item records the writer already validates against the inventory (Estus `B0000097/0x8B` first in every slot). The inventory size 0x8810 is itself verified by the gesture anchor (save-ds3.md) |
| E2 | 14 records of 8 bytes, then an s32 selected record (-1 = none) | **OBSERVED** (count and empty value) / **SOURCE** (meaning of the s32) | E1 shows 14 x 8 + 4 bytes between the inventory and the quick items with nothing else in them. er-save-manager `slot.py`: `ATTUNE_SLOTS = 14`, "s32 selected attunement record, -1 with none (0 on the first attunement)" |
| E3 | Empty record = `(0xFFFFFFFF, 0)` | **OBSERVED** | E1, all 350 records seen |
| E4 | Attuned record = `(spell id, 0xFFFFFFFF)`, spell id = goods id without the type nibble (Soul Arrow `0x0013D620` = 1300000), packed from the first record | **OBSERVED** (2026-11-03) | casts-test4 (`GearPort\_transfer\casts-test4`): the game loaded `test.sl2` slot 1 (7 records written by dsc) and saved twice (00:50:19 after the load, and on exit; `after-game-0050.sl2`, `after-game.sl2`). Slot 1 was re-serialized by the game (315,067 of its plaintext bytes differ from the input, none inside the block), and the block came back identical: `(0013D620,FFFFFFFF) (003567E0,FFFFFFFF) (00249F00,FFFFFFFF) (003D2458,FFFFFFFF) (007A2588,FFFFFFFF) (007A7790,FFFFFFFF) (007AB228,FFFFFFFF)`, 7 × `(FFFFFFFF,0)`, selected 0. dscboot also found the ids in memory (E5). Before that run: | er-save-manager `slot.py` `attune()` writes `(spell_ids[k] & _EQUIP_ID_MASK, _EMPTY_ID)`. Its only test (`tests/test_ds3_slot.py::test_attune_records_and_selection`) writes and reads back its own records; it never reads an attuned spell from a game-written save. No save on this PC has a spell attuned (E6). The tail 0xFFFFFFFF in particular has no second source |
| E5 | The in-memory block (dscboot `casts.cpp`) has the same shape: 14 x (u32 id, u32) + s32 selected, inside PlayerGameData or an object it points to | **OBSERVED in part** (2026-11-03): the scan finds the attuned ids in memory, but in **two** places, so `casts.cpp` trusts neither ("casts: 2 places look like the attunement block; not trusting any", every 2 s from 00:53 on in casts-test4). Which copy is the live one is UNKNOWN. Before that run: | `casts.cpp` finds it by scan, matching only the ids and the selected record, so it accepts either tail value. The save slot is a dump of the player data the game keeps in memory (the stats, name and inventory offsets match SoulsGym's PlayerGameData layout, save-ds3.md), so the same 14-record layout in memory is expected but not observed: no attuned character has been run with `[casts]` yet |
| E6 | No DS3 save on this PC has an attuned spell | **OBSERVED** (bounded search) | Searched `C:\Modding` and `C:\Users\player` for `*.sl2`. DS3 saves: `%APPDATA%\DarkSoulsIII\0110000100bc614e\` (`DS30000.sl2`, `BonfireCollection.sl2`, `-claude`, `-testA..D`, `-vanillatest`), `GearPort\_transfer\casts-test3\` (`save-original\DS30000.sl2`, `test.sl2` before this change, `DSC-casts3-after-run.sl2`), `EchoesOfLordran\workspace\saves-backup\20261002-131543\ds3\DS30000.sl2`. Every slot: selected -1, 14 empty records. The only slot holding spells (casts-test3 slot 1, written by dsc) never had one attuned in game |
| E7 | A spell must be held to be attuned | **INFERRED** | The game's Attune Spell menu lists spells from the inventory. The writer refuses an `Attuned` spell that is not held after the write |
| E8 | More spells than ATN slots | **OBSERVED in part** (2026-11-03): with 7 spells at ATN 30 the game loads and keeps all 7 records (written back unchanged, E4). Whether all 7 can be selected and cast is still UNKNOWN (the self-test cast nothing, see casts-test4). Before that run: **UNKNOWN** | ATN 30 gives 5 slots in vanilla (GameRules), and spells can take 2-3 slots; test.sl2 has 7 attuned at ATN 30. How the game treats that on load (keeps, drops, or caps them) is unknown; the writer warns |

Slots read (file: occupied slots): casts-test3 `save-original\DS30000.sl2`: 0, 1, 2; `DSC-casts3-after-run.sl2`: 0, 1, 2;
old `test.sl2`: 0, 1, 2; EchoesOfLordran backup `DS30000.sl2`: 0; `%APPDATA%` saves: 15 slots. Probe: a read-only file
app over `Ds3SaveFile` / `Ds3SlotLayout` that prints the 14 records, the selected record, the 4 u32 before and after.

Public sources checked: er-save-manager (Hapfel1) `src/er_save_manager/games/DS3/slot.py` and `tests/test_ds3_slot.py` at
commit 98d57470dd609346f139e61a9494882cd46aa7b5 (https://github.com/Hapfel1/er-save-manager), already the main source of
save-ds3.md. A web search for other DS3 save editors with attunement found none that documents it (souls_givifier and
SL2Bonfire were listed, without attunement fields).

## What the writer does

`WritePlan.Attuned` (spell ids in slot order; null = keep the slot's own), DS3 writer only (DSR and DS2 refuse it):

- refuses more than 14 spells, duplicates, a spell not held after the write, and a non-Magic id unless mod ids are allowed;
- writes records `0..n-1 = (id, 0xFFFFFFFF)`, the rest `(0xFFFFFFFF, 0)`; the selected record stays if it is still in
  range, else 0 (or -1 with no spell);
- re-reads the output: records in order, the rest empty, selected in range, and the reader's loadout spells equal the plan;
- warns that E4 is unverified, and when the spells outnumber the ATN slots (E8).

`Migrator` fills `Attuned` for a DS3 target from the launcher loadout's spells that are DS3-native and written to DS3; with
none it stays null. Spells attuned in another game are not carried over yet (a lossy note says so).

## Test save

`GearPort\_transfer\casts-test3\test.sl2` (2026-10-30), from `save-original\DS30000.sl2` (SHA-256 95ebf6db...73fc, not
modified) slot 1 "MWP" with `test-attuned.json`: ATN 30, INT 48, FTH 49, right hand Sorcerer's Staff / Pyromancy Flame /
Talisman, and attuned in this order Soul Arrow 1300000, Heal 3500000, Fireball 2400000, Pursuers 4007000, Soul Flash
8005000, Resonant Soul 8026000, Fire Snake 8041000; selected record 0. All 13 dsc self-checks pass; `dsc show` lists the
7 spells. The previous copy is kept as `test-noattune.sl2`. The port ids (4007000, 4011000, 800xxxx) need the same
scratch catalog additions as the last test (results.md), since the repo catalog has no DS3 id for them.

## In-game run, 2026-11-03 (casts-test4)

DS3 1.15.2 through me3 0.13.0 (Bonfire package + ds3-build Data0.bdt/msg, savefile `DSC-casts4.sl2` = test.sl2, so
DS30000.sl2 was never loaded), `dsc boot ds3 --offline --overlay --dll` with the prebuilt dscboot.dll, `[casts]
enabled/self_test/log_casts = 1`, `[overlay] enabled = 1, selftest = 0`. Files: `GearPort\_transfer\casts-test4\`.

- E4 settled (above). The writer's "unverified encoding" warning can be dropped.
- The casts self-test tested nothing: it started 8 s after the player check passed (00:50:02), while DS3 still showed its
  loading card (STAGE world at 00:50:03; both screenshots `casts-0-before/mid.png` show the Firebomb loading tip), and the
  block was not trusted yet, so it pressed cast on "slot -1 spell 0": FP 12 → 12, NO CAST. Later the scan found the ids
  in two places and trusted neither (E5). No casts were counted and no port was cast.
- Fixes this points at (dscboot, not done here): start the self-test after STAGE world / the loading flag clears, and
  pick between the two in-memory copies (e.g. the one next to PlayerGameData's equipment, or the one whose selected index
  changes with the spell switch).

## Open

1. **E5**: which of the two in-memory copies is live (the casts FP bar needs it).
2. **E8**: can all 7 spells at ATN 30 be selected and cast?
3. Casts per spell and the ports (Pursuers, the DS2 ports) casting: needs the self-test fixes above, or a player.
