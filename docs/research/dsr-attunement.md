# DSR attunement slots in the save (evidence ledger)

Question: where a Dark Souls Remastered character entry (`USER_DATA00(slot-1)`, decrypted, offsets include the 4-byte
length prefix like the rest of DSCollection) keeps the attuned spells, and how a record is encoded, so `dsc write` can
attune spells (`WritePlan.Attuned`) and a DS3-attuned list can be carried into DSR.

**Update 2026-11-05 (kit boots p9-p12, section at the end): decoded and written.** The record is `(u32 spell id, u32
remaining uses × 3)` × 12 at `+0xE364`, packed to the front, empty `(-1, 0)`, then the selected pair at `+0xE3C4` (0 with
spells, -1 without), OBSERVED in four game-written saves; a save written with `(id, 0)` pairs loaded with every spell
attuned at full uses and cast (p12). The DSR writer now writes `Attuned` (INFERRED label), and the Migrator carries a
DS3/DS2-attuned list into DSR. DSR's bonfire Attune Magic menu lists only vanilla spell ids (OBSERVED, p12), so for a
GearPort port the save (or a runtime patch) is the way in. The text below up to that section is the 2026-11-03 state.

Answer, 2026-11-03: the **location is inferred** (the empty block right after the inventory, one source names it) and the
**attuned-record format is unknown**: no DSR save on this PC has an attuned spell, and the one source never read a
game-written one. So the DSR writer still refuses `Attuned`, and the Migrator does not carry attunement into DSR (a lossy
step says so). One in-game save settles it (below).

## Evidence

| # | Claim | Label | Evidence |
|---|---|---|---|
| E1 | A block of 12 records `(u32, u32)` at `+0xE364` (right after the inventory high-water mark `+0xE360`), then an s32 at `+0xE3C4`, then the quick-item index copy `+0xE3C8` | **OBSERVED** (shape and empty value) | All 64 occupied slots of 13 distinct DSR files on this PC (list below) read exactly 12 × `(0xFFFFFFFF, 0)` then `-1`; the 6 u32 after it are the quick-item index copy the writer already validates (write-dsr.md) |
| E2 | The block is the attunement list: record = `(spell id, u32 uses)`, packed from the first; the s32 is the selected record, `-1` with none, set to 0 on the first attunement | **SOURCE, UNVERIFIED** | er-save-manager `DSR/save.py`: `OFF_ATTUNED = OFF_ITEMS_COUNT + 4` = `0xE374` in its `+0x10` frame (its ATN is `0xA8`, ours `0x98`) = our `+0xE364`; `ATTUNE_SLOTS = 12`; "u32 spell id, u32 uses ... empty (0xFFFFFFFF, 0); then the s32 index of the selected record, -1 with none. The game sets it to 0 on the first attunement". Its only test (`tests/test_dsr_inventory.py::test_attune_writes_records_uses_and_selection`) writes and reads back its own records |
| E3 | Spell id = the Magic / goods row id as the inventory stores it (Soul Arrow 3000, no type nibble) | **INFERRED** | The equipment id arrays at `+0x300` hold bare row ids (save-dsr.md); er-save-manager writes the bare id. Not seen in a record |
| E4 | Second u32 = remaining casts; er-save-manager writes `3 × Magic.maxQuantity` (`CASTS_PER_USE = 3`) | **UNKNOWN** | DS1 restores casts per attunement slot at a bonfire, so a casts field is plausible, but the factor 3 has no second source and no save shows it. Writing a wrong value here is the risk that keeps the writer off |
| E5 | 12 = 10 slots from ATN (50) + White Seance Ring + Darkmoon Seance Ring | **INFERRED** | GameRules.DsrSlots (10 at ATN 50); er-save-manager `attunement.py` (`slot_items` rings 114 and 149 add one each). Matches the 12 records of E1 |
| E6 | No other place in the character entry holds a held spell's id | **OBSERVED** (bounded) | The launcher-written MASTER slot holds 175 spells (`3000`-`5990`); a scan of every aligned u32 of its character entry outside the inventory array finds none of their ids. So nothing else (a hidden list, a copy) records spells there |
| E7 | No DSR save on this PC has an attuned spell | **OBSERVED** (bounded search) | Searched `OneDrive\Documents\NBGI`, `%LOCALAPPDATA%\DSCollection\backups`, `C:\Modding` for `*.sl2` (13 distinct DSR files after de-duplication by SHA-256: the live `DRAKS0005.sl2`, handoff / crashfix / warp / speed / embed backups, master-char saves, EchoesOfLordran's 2026-07-20 backup, DSCollection-ingame-test's `ds3-1-to-dsr.sl2`). Michael's played characters (Plato, Achilles, HAVAL, MIKEBTC, MWP) hold no spell at all; only MASTER does, and it was never attuned in game |

Probe: a read-only console app over `DsrSaveFile` that prints, per occupied slot, the held spells (goods records with ids
3000-5999), the 12 records, the s32 and the 6 quick-item index copies, then scans the entry for each held spell id. All
files were copied into a scratch folder first; the originals were never opened for writing.

## Sources

| Source | What it gave |
|---|---|
| Hapfel1/er-save-manager @ `9084231c4582c96d35929acf634d1c826347094b`, `src/er_save_manager/games/DSR/save.py` (`OFF_ATTUNED`, `ATTUNE_SLOTS`, `CASTS_PER_USE`, `attune()`), `DSR/attunement.py`, `tests/test_dsr_inventory.py` — https://github.com/Hapfel1/er-save-manager | E2, E4, E5 (single source; self-tested only) |
| Piroshkiv/DSRSave @ `049208fda12b9333f1cb97ab91dc0647d2e35c60` — https://github.com/Piroshkiv/DSRSave | Checked: no attunement field (only the ATN stat) |
| darthdemono/sl2-analyzer @ `8b77baf59647252e92487f6752bb797e94c084b1` — https://github.com/darthdemono/sl2-analyzer | Checked: no attunement field |
| Michael's DSR saves (above) | E1, E6, E7 |

## Status in the code (2026-11-03; superseded by the 2026-11-05 section at the end)

- `DsrSaveWriter` refuses `WritePlan.Attuned` and points here; it still refuses removing a held spell (write-dsr.md).
- `DsrSaveLayout.AttunementCandidate` / `AfterAttunement` keep their "inferred" comments; the reader's `Equipped.Spells` is
  still always empty.
- `Migrator` leaves `Attuned` null for a DSR target and adds a lossy "attunement" step when the master has attuned spells.

## What one in-game save would prove

On any DSR character (a copy of the live save, or Michael's): buy or carry two spells (e.g. Soul Arrow 3000 and Heal 5000),
attune both at a bonfire (Soul Arrow first), cast Soul Arrow once, select Heal, rest is not needed; quit to the menu and copy
`DRAKS0005.sl2`. Reading `+0xE364..+0xE3C8` of that slot then gives:

1. the record order and the id form (E2, E3): expect `(3000, x) (5000, y)` then 10 × `(-1, 0)`;
2. the second u32 (E4): compare x after one cast with y; if x = y - 1 per cast (or `3 × ...`), it is casts left;
3. the selected s32: 1 with Heal selected.

With that, the DSR writer can follow the DS2 one: the same refusals, the records written from the observed format, casts
taken from the observed rule, and a re-read.

## 2026-11-04: wider search, still no attuned DSR character

| # | Claim | Label | Evidence |
|---|---|---|---|
| E8 | No readable DSR save holds an attuned spell | **OBSERVED** (bounded) | Every `*.sl2` over 1 MB under `C:\Users\player`, `C:\Modding` and `Z:\` (490 files, 170 distinct by SHA-256; 18 DSR files by size, 93 occupied slots): all 12 records `(0xFFFFFFFF, 0)` and the s32 `-1`. Only the launcher-made MASTER slots hold spells (71 / 175), never attuned in game. Read-only probe over `DsrSaveFile` (scratch) |
| E9 | No second public source for the record | **OBSERVED** (one web search) | Only original-DS1 offset tables (dsfp) turned up, which their author calls unreliable for DSR |

So the writer keeps refusing `Attuned`. GearPort `_transfer\dsr-kit` holds a DSR save written with ten held spells for
attuning by hand in one Collection DSR boot; that session's save decodes the record.

Live kits (2026-11-04): DSR and DS2 have one fixed save each and `dsc boot` plays it in place, so GearPort
`_transfer\kit-swap.ps1` swaps a kit save in and out (hash-verified backup; the original restored byte-identical and
checked; refuses while a game, me3 or dsc runs, or when a swap is open / missing). Tested on scratch copies.

### 2026-11-04: DSR spell ports verified statically (GearPort verify-dsr-spells)

105 OK, 2 warnings, 0 failures of 107 after a fix: 29 DS3 -> DSR ports had Magic refId 32767 (s16 field, clamped cloned bullet
id), i.e. no bullet. Now the first bullet sits at a free id after the spell id. Coverage per direction and the DS2 pack check
(81/81): GearPort `_transfer\STATUS.md`.

## 2026-11-05: in-game kit boots p7-p9 (GearPort dsr-kit), the Attune Magic gate and the first game-written record

Real key input (vk + scan code, DSR in front, real-idle gated) drives DSR's world. On a save-written character:

| Finding | Evidence | Label |
|---|---|---|
| The bonfire menu is built by script\talk t100001.esd state 4 with AddTalkListData(slot, text, flag); "Attune Magic" (15000130) is (5, 15000130, **719**), "Level Up" (15000100) needs 11810000 | GearPort `dsr-esd` | OBSERVED (script) |
| Flag 719 off: no Attune Magic (p8, slot 1 with Plato's progress: Leave, Level Up, Covenant, Kindle, Reverse Hollowing); flag 719 set by hand: Attune Magic shown (p9) | shots p8/p9 | OBSERVED |
| The DSR writer now sets flag 719 when the written slot holds a spell (DsrSaveWriter.ApplyAttuneFlag; tests: every CheckOutput with a spell asserts the bit, the DSRSave reference gets it too) | DSCollection tests 718 pass | OBSERVED (offline) |
| Attunement record: slot +0xE364, right after the 2048-record inventory and its high-water u32 (+0xE360). Slots are 8-byte pairs (u32 spell id, u32 X); empty = (-1, 0). Attuning Soul Arrow (3000) into slot 1 wrote (3000, 87); +0xE3C4 went -1 -> 0 (the selected slot, INFERRED); Soul Arrow then cast (uses 30 -> 29) | slot-diff of p9's play copy, shots | OBSERVED; X's meaning UNKNOWN (not the record index 156, not the uses) |
| The 10 DS3 DLC ports were held (inventory: Magic / Pyromancy / Miracle with their own numbers) but not in Attune Magic's list; vanilla Soul Arrow was. Their goods rows had refId = their id (every vanilla spell goods row: -1) and the DS2 -> DSR ports' goods kept the template's magicId. GearPort fixed both and rebuilt out\dsr (verify 105 OK / 2 WARN / 0 FAIL); that this was the list's filter is INFERRED until a boot shows the ports in the list | GearPort row dsr EquipParamGoods | INFERRED |
| Attune Magic showed one slot bar entry with ATN 52 (dsc wrote ATN on a slot whose own was 10); whether more slots were usable was not tried | p9 shot 03-attune | UNKNOWN |

The DSR attunement writer stays refused until X is decoded (a second attuned spell) and a writer-made record round-trips in game.

## 2026-11-05: kit boots p10-p12: X decoded, the menu's id filter, a writer-made record attuned and cast

p10 reached the world and was lost to a power cut before any input. p11 = p9's kit with the goods-row fix; p12 = a kit save
with the ports pre-attuned by a script (GearPort `_transfer\dsr-kit\attune-kit.ps1`) and a test mod source with two exact
copies of Soul Arrow's Magic + goods rows and texts under new ids 3005 and 3950 (GearPort `dsr-kit-clones`; out\dsr untouched).
Shots: GearPort `_transfer\dsr-kit\aw\p11-pad\shots`, `p12-pad\shots`.

| Finding | Evidence | Label |
|---|---|---|
| ATN 52 gives 10 slots (the slot bar: one per spell, small circles for the free ones) | p11 shots 03/04 | OBSERVED |
| The goods-row fix did not bring the ports into Attune Magic's list (only Soul Arrow there, p11) | p11 shot 03 | OBSERVED |
| Attune Magic's list holds only vanilla spells: Soul Arrow, Great Heavy Soul Arrow, Soul Spear (INT 36), Magic Weapon, Fireball, Heal (the list wraps every 6 entries); the exact Soul Arrow copies 3005 / 3950 are in the inventory ("Soul Arrow 3005" / "3950", Magic, INT 10, 30 uses) but not in the list, and neither is any port | p12 shots 04-06, 07 | OBSERVED |
| So the list filters by spell id against something that is not the param data (same rows, same texts, new id): a fixed table of vanilla ids, probably in the exe | the above | INFERRED |
| A save written with pairs (3990, 0) (3980, 90) (4990, 0) (5990, 0) (3000, 0) loaded with all five attuned: slot bar 5 / 7 / 4 / 6 / 30 = each spell's full uses (Old Moonlight's 90 was capped at its 7) | p12 shots 01, 02 | OBSERVED |
| A port cast from the pre-attuned record: Old Moonlight, catalyst, uses 7 -> 6, cast animation and effect | p12 shot 22, 22b | OBSERVED |
| F on a bonfire slot removes its spell and the rest move up; the game then wrote (4990, 12) (5990, 18) (3000, 90), the rest (-1, 0), +0xE3C4 = 0 | p12 play copy | OBSERVED |
| X = remaining uses × 3: 12 = 3 × 4 (Floating Chaos), 18 = 3 × 6 (Lightning Arrow), 90 = 3 × 30 (Soul Arrow, p11 and p12), 87 = 3 × 29 (p9, saved after one cast); er-save-manager's `CASTS_PER_USE = 3` (E4) agrees | four game-written saves | INFERRED (fits all 4, one independent source) |
| X = 0 is accepted and the game shows full uses | p12 | OBSERVED |
| Not cast: Frozen Weapon from the catalyst hand (a weapon buff), Floating Chaos (UP and right click did nothing in the world: the spell-switch and left-hand keys are UNKNOWN on this key config) and Lightning Arrow (needs the talisman) | p12 shots 11, 24, 25 | OBSERVED |

Code (this commit): `DsrSaveLayout.Attuned` / `AttunedRecords` / `AttunedSelected` (the old "candidate" names stay as
aliases); `DsrSaveWriter` writes `WritePlan.Attuned` as (id, 0) pairs, the rest (-1, 0), the selected pair 0 (or -1 with none),
keeps a pair that already holds the same spell at the same place (the game's uses stay), refuses more than 12, duplicates,
non-spells, ports without AllowModIds and spells not held after the write, refuses a plan without `Attuned` that drops an
attuned spell, warns above the ATN slot count and always says INFERRED; Verify re-reads the pairs. `Migrator` carries an
attuned list into DSR (12 records). Tests: `DsrAttunementTests` (the game-written p12 record, a writer round-trip with ports
and vanilla spells, byte-identical rewrite, clearing, refusals; they read a temp copy of p12's play-after.sl2 named by
DSRW_KIT and skip without it).

Left: the Attune Magic id filter (a runtime patch in dscboot so players can attune ports at a bonfire); casting a pyromancy
and a miracle from a writer-made save (left-hand and spell-switch keys from DSR's key config).

## 2026-11-05: kit boot p13, the writer round-trip

| Finding | Evidence | Label |
|---|---|---|
| A save whose attunement was written by this writer (98c649e; Attuned = 4990, 5990, 3000) loaded with the three attuned at full uses 4 / 6 / 30 | p13 shots 02, 03 | OBSERVED |
| Floating Chaos (pyromancy, left hand: right click) cast, uses 4 -> 3; Lightning Arrow (miracle, Talisman via Shift + wheel up, left click) cast, uses 6 -> 5 | p13 shots 38/39, 42/42b | OBSERVED |
| After the casts and a rest the game wrote (4990, 9) (5990, 15) (3000, 90), +0xE3C4 = 1: X = 3 × remaining uses on a fifth save; +0xE3C4 is the selected pair (the spell switch moved it to Lightning Arrow) | p13 play copy | OBSERVED |
| DSR key config (keyboard and mouse): right hand left click, left hand right click, switch magic wheel up, switch item wheel down, switch right / left weapon Shift + wheel up / down | p13 shot 21 (Key settings) | OBSERVED |
| An EquipMtrlSetParam row like every vanilla spell's (row id = spell, materialId01 = spell, 1) does not bring a port or a Soul Arrow copy into Attune Magic's list | p13 shots 03-a..g | OBSERVED |
| DarkSoulsRemastered.exe (a copy) holds no static table of vanilla spell ids (u16/u32/u64 runs, strides to 64); its 3000 immediates are item switch statements | offline scan | OBSERVED (bounded) |

The menu's filter is still UNKNOWN; tracing its list builder in the exe is the next step. Until then the save writer is the
way to attune a port.

### Menu filter, offline (after p13)

| Finding | Evidence | Label |
|---|---|---|
| Every hidden spell shares its sortId (Magic and goods) with a vanilla spell: all 107 GearPort ports (cloned from a template, sortId kept: Frozen Weapon 3010, Old Moonlight 3009, Floating Chaos 3032, Lightning Arrow 3066, ...) and both Soul Arrow copies (3001 = Soul Arrow's) | GearPort `row dsr Magic` / `EquipParamGoods` over 3000-5999 | OBSERVED |
| Vanilla sortIds are unique except -1 (3710-3740, 4530) and 3301 (5500, 5710) | same | OBSERVED |
| The list is keyed by sortId (a sortId -> row map that keeps the vanilla row, then a held check on that row's id) | fits p11-p13: every listed spell has a sortId of its own, every hidden one shares one; p11 hid the ports although their vanilla partners were not held, which a plain de-duplication would not do | INFERRED |
| No exe patch planned: a param-only test is cheaper (unique sortIds for the ports, e.g. 3400+ free values, in a test source) and needs one boot | | plan |

### Kit boot p14: sortId refuted

Test source with a unique sortId (Magic and goods) for every port and copy 3005 (GearPort DsrSortIds), copy 3950 left at
3001; kit dsrkit-e (writer-made). The test source was in effect (inventory: "Soul Arrow 3005" / "Soul Arrow 3950" names from
it). Attune Magic's list again held only the six vanilla spells: no port, no 3005 (p14 shots 03-a..i, 10). So the key is not
sortId either (OBSERVED). Refuted so far: goods refId/magicId, EquipMtrlSetParam rows, sortId, texts. Left: the exe's list
builder (UNKNOWN); the save writer stays the way to attune ports. GearPort's prepared sortid-change.patch is not applied.

### Offline RE after p14 (a copy of DarkSoulsRemastered.exe, deleted afterwards)

| Finding | Evidence | Label |
|---|---|---|
| No param other than Magic, EquipParamGoods and EquipMtrlSetParam has a row for every vanilla spell id (ObjectParam 46/73, ItemLotParam 25/73, SpEffectParam 35/73, ShopLineupParam 10/73, ...), so no param keyed by spell id gates the list | GearPort `dsr-params-with` over the 73 vanilla Magic ids | OBSERVED |
| The attune caption "Select magic to attune" is text 22011 (menu.msgbnd Single_line_help); the code at 0x1406F8BD0 picks 22010 / 22011 by a getter (0x14071ABD0) with 680 callers, most likely the input device (help text per pad / keyboard), so it does not lead to the list | Iced disassembly, call xrefs | INFERRED |
| No instruction compares or offsets by a spell-range bound (-3000, 2999, 5999, 3990; the one `cmp edi,0BB7h` is a 1000 / 1001 / 4000 switch); no static table of vanilla spell ids (u16/u32/u64, strides to 64, density scan) | full decode of .text | OBSERVED (bounded) |
| Where the list builder rejects a held Magic goods record | | UNKNOWN |

Next, if wanted: a runtime trace (a dscboot hook logging Magic / goods param lookups and the inventory walk while Attune
Magic opens, one boot), which finds the builder faster than static search without symbols.

### Kit boot p15: the data-breakpoint trace (DSCollection branch dscboot-attunetrace 6fc97f8)

| Finding | Evidence | Label |
|---|---|---|
| The trace found Magic param in memory (MAGIC_PARAM_ST, 32-bit row table: stride 0xC, table +0x30) with rows 3000 and 3005, and the goods inventory records of 3000 (6 copies in memory) and 3005 (3 copies) | p15 dscboot.log "trace: scan" | OBSERVED |
| DSR crashed about 4 s after DR0-DR3 were armed, before any menu was opened: c0000005 in a module "unknown" (Arxan's decrypted code), WER BEX64 | Windows Application log 15:32:06 | OBSERVED |
| Hardware data breakpoints are not usable in DSR: Arxan reacts to them | the crash right after arming, on an otherwise identical boot (p11-p14 ran the same DLL base without it) | INFERRED |
| The only reads caught: 0x1407499F5, a linear inventory search for a record by (type, id) (`cmp [rax],r14d; cmp [rax+4],ebp`, key area +0x150 below the count at +0x140, else +0x158), called from 0x1404F3AAF / 0x1407D75AA; it read the listed and the hidden record alike | p15 trace hits; disassembly of a copy | OBSERVED; not the list builder |
| The Attune Magic reject point | | UNKNOWN |

### Kit boot p16: the hook trace (branch dscboot-attunetrace f2a8587)

| Finding | Evidence | Label |
|---|---|---|
| MinHook detours on DSR code survive Arxan: InventoryFind and the goods getter at the world, the other 23 uniform param getters 60 s later; the game ran on, Attune Magic opened and scrolled twice | p16 dscboot.log "stage 1/2 in place", shots p16-pad\shots | OBSERVED |
| Attune Magic's list again held only vanilla spells (Soul Arrow, Great Heavy Soul Arrow, Soul Spear, Magic Weapon, Fireball, Heal) | p16 shots 03-*, 10-* | OBSERVED |
| Every held spell, listed or hidden (3000, 3005, 3030, 3060, 3100, 3950, the 10 ports, 4000, 5000), goes through the EquipParamGoods getter (param 3) equally, from 3 sites (0x1407483D5, 0x14074FA3A, 0x140748FD4); 0x1407483D5 is inventory upkeep (a stack clamped to the goods row's maxNum at +0x36), not the menu | trace, disassembly of a copy | OBSERVED |
| Param 14 (Magic, INFERRED) is looked up only for the attuned spells (3000, 4990, 5990) from 0x1407531C9 (the slot bar), never for an unattuned held spell, listed or not; no hooked getter (24 of DSR's params) is called per list entry | trace | OBSERVED |
| So Attune Magic's list is not filtered through any of the 24 uniform param getters; the reject point is elsewhere (a non-uniform getter, the menu's own item list, or the text / icon path) | the above | INFERRED; reject point UNKNOWN |

### Kit boot p17: the early accessor hooks (branch dscboot-attunetrace 3be35eb)

| Finding | Evidence | Label |
|---|---|---|
| The EquipParamGoods / Magic accessors besides the by-id getter (row by index, row count, two by-id2 per param) matched by AOB 140 ms after the DLL loaded and were hooked (10 found; the offline count was 7, so the pattern also matched 3 more functions) | p17 dscboot.log "early: 10 accessor hook(s) in place" | OBSERVED |
| Not one call of those 10 hooked functions was logged through the boot, Attune Magic opened and scrolled twice (the hook logs the first call of every caller) | p17 dscboot.log: no "acc" line | OBSERVED |
| p16's stages behaved as in p16 (goods getter, InventoryFind); the list again showed only vanilla spells | p17 log, shots p17-pad\shots | OBSERVED |
| Either those accessors are not used while the game runs, or the hooks placed 140 ms after load were undone (Arxan restores or decrypts code after start; hooks placed after the world, p16, held) | | UNKNOWN which |

Next if wanted: the same accessor hooks placed after the world as well (a control): calls then and none early means the early
hooks were undone; none in both means the list does not read these params at all (the menu's own data, or the FMG / icon path).

A next trace would have to avoid debug registers: e.g. an inline hook (MinHook, as dscboot already uses in DSR) on the
inventory search above or on the Magic param row lookup, logging (id, caller) while Attune Magic is open; whether Arxan
guards those functions is UNKNOWN.
