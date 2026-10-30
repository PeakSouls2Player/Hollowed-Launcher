# Milestone 2: migrations end to end

Date: 2026-10-29. Code: this working tree (not committed). Harness:
`tests/DSCollection.Core.Tests/Migration/EndToEndMigrationTests.cs` (3 xUnit facts; they skip when `data/saves` is absent).
Run it with `dotnet test --filter EndToEndMigrationTests` (about 30 s). It rewrites `scratch/migrations/` (gitignored),
including `scratch/migrations/results.json`, the machine-readable source of the table below.

Labels follow Michael's REA method: **observed** (seen in the files here), **inferred** (derived by a rule nothing has
confirmed), **unknown**. Nobody can run the games here. Everything only the game can confirm is listed under
"Needs in-game check".

## Summary

| What | Result |
|---|---|
| Build | `dotnet build DSCollection.slnx`: 0 errors |
| Tests | `dotnet test DSCollection.slnx`: **130 passed, 0 failed, 0 skipped** (the 122 from before, the 3 end-to-end facts and the 5 `dsc` command facts) |
| `dsc import` / `write` / `migrate` | 17 runs on the real save copies, all as expected (see "The `dsc` commands" below); the outputs equal the end-to-end test files byte for byte |
| Integration problems between the migrator and the three writers | none found. The migrator's `WritePlan`s were accepted as they are by `DsrSaveWriter`, `Ds2SaveWriter` and `Ds3SaveWriter`. No contract change and no change to the writers or the migrator was needed. |
| A -> B migrations (every character x every other game) | **36 of 39 pass**. The other 3 are DS2 slot 4 (no name, SL 1, all stats 1), which is **refused at import**, as in milestone 1 (StatTranslator: the stats do not add up to the class). No write is attempted for it. |
| A -> B -> A round trips | **36 of 36 pass**. Each home file is **byte-identical** to the copy of the source save (observed: SHA-256 equal, `ChangedEntries` empty). |
| A -> B -> C -> A through all three games | **14 of 14 pass**. Each home file is byte-identical to the source save. |
| Progress made in another game comes home (MIKEBTC "plays" in DS3) | pass (see "Progress test") |
| Michael's saves | never written. SHA-256 is unchanged: DRAKS0005 `48b28c5c`, DS2SOFS0000 `8a8ad45d`, DS30000 `0eb0694d`, BonfireCollection `87828fcd`. The writers read only copies in `scratch/migrations/inputs/`, which are also unchanged after the run. |

## What each migration does and checks

For every character in each of the four saves, and for every other game (DS3 twice: the vanilla `DS30000.sl2` and the
mod save `BonfireCollection.sl2`):

1. **Import** the character into a master (`Migrator.Import`, with the slot's starting class).
2. **Plan** into the target slot (`Migrator.Plan`). The options are `TargetClass` = the target slot's class and
   `MakeLastPlayed = true`. Mod items are allowed (Michael: his mods are required), except for `DS30000.sl2`: there the
   DS3 writer refuses Bonfire Collection rows (vanilla game), so the plan vaults them instead (`AllowModItems = false`).
   - The plan must write or vault every master item: written + vaulted = master inventory, checked.
3. **Write** a copy of the target save with the real writer, to `scratch/migrations/<src>-<slot>-to-<target>.sl2`.
4. **Re-read** the output with the game's reader and compare with the plan:
   - name, the stats in native order, SL and souls;
   - the held inventory, as a multiset of (category, id, quantity, upgrade, infusion);
   - the storage box (unchanged);
   - the equipped hands, armor and rings, by id;
   - every other slot of the file reads exactly as before. The DS3 reader's "file is not named DS30000.sl2" warning is
     left out of this comparison: it depends on the file name.
5. **Check the container** with a BND4 walker written in the test from `save-*.md`, which uses no reader or writer code:
   - same file length;
   - every entry's MD5 is valid;
   - every byte outside the changed entries is identical;
   - the entries that differ equal the writer's `ChangedEntries`, and they lie within the expected set:
     - DSR: `USER_DATA00(slot-1)` and `USER_DATA010`;
     - DS2: the slot entry, `000` and `022`;
     - DS3: the slot entry and `010`.
6. **ReadBack** the written slot into the master (`Migrator.ReadBackDetailed`). Expected and observed: no problems and
   `Changed = false`, since nothing played in between.
7. **Back home.** Plan the master into its original slot of a copy of the source save, with `MakeLastPlayed = false`
   (see DSR below).
   - The plan must vault nothing and have no lossy step.
   - Write it to `...-back.sl2`, re-read it and compare with the **original** character: name, stats, SL, souls, held
     inventory, storage and equipment.
   - Container check as in step 5.
   - The source-game vault must be empty.

The vault is therefore covered both ways:

- **Out:** every item that could not go to B is in the master's B vault, with a reason.
- **Home:** the item comes back in A, because the back plan vaults nothing and the inventory equals the original.
- **Displaced:** the throwaway slot's own gear stays in the B vault as `Displaced`.

### Target slots (throwaway characters; no empty slot can be used)

Every writer refuses a free slot: it writes into an existing character, never creates one. So each target is a slot of a
throwaway test character in a copy of Michael's save (observed play times from `dsc show`):

| Target save | Slot | Character | Why it is throwaway |
|---|---|---|---|
| `DRAKS0005.sl2` (DSR) | 5 | HAVAL, Warrior SL 4 | 0:00:11 played, no boss flag. It is also the slot saved last, so `MakeLastPlayed` is a byte-identical no-op there; the DSR writer refuses it for slots 1-4 (see below). |
| `DS2SOFS0000.sl2` (DS2) | 3 | "test", Sorcerer SL 11 | named "test", 0:10:55 played |
| `DS30000.sl2` (DS3) | 2 | MP (3rd load-screen entry), Knight SL 9 | 0:03:40 played, a second copy of the slot-0 MP |
| `BonfireCollection.sl2` (DS3 mod) | 2 | MP (3rd entry), Knight SL 9 | 0:06:37 played |

## Every migration

"Written / vaulted / kept / displaced" counts:

- **written:** master items written to the target;
- **vaulted:** master items with no writable id in the target. They stay on the master in that game's vault.
- **kept:** the target slot's own game-bound items left exactly as they were (Estus, keys, Darksign...);
- **displaced:** the throwaway slot's shared items that left it. They are kept in the vault as `Displaced`.

"Lossy" lists what is not carried 1:1 into the target. Nothing is lost: every lossy step left the master unchanged, and
**every round trip back home restored the original exactly** (the A -> B -> A column is PASS for all 36).

The file names use these source labels: `dsr` = DRAKS0005, `ds2` = DS2SOFS0000, `ds3` = DS30000, `ds3bc` = BonfireCollection.

| # | Source: save, slot, name | Target: save, slot | Output (`scratch/migrations/`) | A -> B | A -> B -> A | Written / vaulted / kept / displaced | Lossy (stays on the master) |
|---|---|---|---|---|---|---|---|
| 1 | DRAKS0005 1 Plato | DS2SOFS0000 3 | `dsr-1-to-ds2.sl2` | PASS | PASS | 46 / 23 / 12 / 12 | 23 to the DS2 vault; 3 equip slot(s) left empty (item vaulted) |
| 2 | DRAKS0005 1 Plato | DS30000 2 | `dsr-1-to-ds3.sl2` | PASS | PASS | 47 / 22 / 5 / 6 | 22 to the DS3 vault; Standard Arrow x108: DS3 stack 99 (inferred) (rest held back); 1 equip slot(s) left empty (item vaulted) |
| 3 | DRAKS0005 1 Plato | BonfireCollection 2 | `dsr-1-to-ds3bc.sl2` | PASS | PASS | 50 / 19 / 5 / 6 | 19 to the DS3 vault; Standard Arrow x108: DS3 stack 99 (inferred) (rest held back); 1 equip slot(s) left empty (item vaulted) |
| 4 | DRAKS0005 2 Achilles | DS2SOFS0000 3 | `dsr-2-to-ds2.sl2` | PASS | PASS | 4 / 1 / 12 / 12 | 1 to the DS2 vault; 1 equip slot(s) left empty (item vaulted) |
| 5 | DRAKS0005 2 Achilles | DS30000 2 | `dsr-2-to-ds3.sl2` | PASS | PASS | 4 / 1 / 5 / 6 | 1 to the DS3 vault; 1 equip slot(s) left empty (item vaulted) |
| 6 | DRAKS0005 2 Achilles | BonfireCollection 2 | `dsr-2-to-ds3bc.sl2` | PASS | PASS | 4 / 1 / 5 / 6 | 1 to the DS3 vault; 1 equip slot(s) left empty (item vaulted) |
| 7 | DRAKS0005 3 Plato | DS2SOFS0000 3 | `dsr-3-to-ds2.sl2` | PASS | PASS | 16 / 7 / 12 / 12 | 7 to the DS2 vault; 2 equip slot(s) left empty (item vaulted) |
| 8 | DRAKS0005 3 Plato | DS30000 2 | `dsr-3-to-ds3.sl2` | PASS | PASS | 13 / 10 / 5 / 6 | 10 to the DS3 vault; Standard Arrow x118: DS3 stack 99 (inferred) (rest held back); 4 equip slot(s) left empty (item vaulted) |
| 9 | DRAKS0005 3 Plato | BonfireCollection 2 | `dsr-3-to-ds3bc.sl2` | PASS | PASS | 18 / 5 / 5 / 6 | 5 to the DS3 vault; Standard Arrow x118: DS3 stack 99 (inferred) (rest held back); 1 equip slot(s) left empty (item vaulted) |
| 10 | DRAKS0005 4 MIKEBTC | DS2SOFS0000 3 | `dsr-4-to-ds2.sl2` | PASS | PASS | 32 / 23 / 12 / 12 | 23 to the DS2 vault; Battle Axe +3/15 (DSR) -> +2/10 (DS2); 3 equip slot(s) left empty (item vaulted) |
| 11 | DRAKS0005 4 MIKEBTC | DS30000 2 | `dsr-4-to-ds3.sl2` | PASS | PASS | 38 / 17 / 5 / 6 | 17 to the DS3 vault; Battle Axe +3/15 (DSR) -> +2/10 (DS3); 1 equip slot(s) left empty (item vaulted) |
| 12 | DRAKS0005 4 MIKEBTC | BonfireCollection 2 | `dsr-4-to-ds3bc.sl2` | PASS | PASS | 39 / 16 / 5 / 6 | 16 to the DS3 vault; Battle Axe +3/15 (DSR) -> +2/10 (DS3); 1 equip slot(s) left empty (item vaulted) |
| 13 | DRAKS0005 5 HAVAL | DS2SOFS0000 3 | `dsr-5-to-ds2.sl2` | PASS | PASS | 4 / 1 / 12 / 12 | 1 to the DS2 vault; 1 equip slot(s) left empty (item vaulted) |
| 14 | DRAKS0005 5 HAVAL | DS30000 2 | `dsr-5-to-ds3.sl2` | PASS | PASS | 4 / 1 / 5 / 6 | 1 to the DS3 vault; 1 equip slot(s) left empty (item vaulted) |
| 15 | DRAKS0005 5 HAVAL | BonfireCollection 2 | `dsr-5-to-ds3bc.sl2` | PASS | PASS | 4 / 1 / 5 / 6 | 1 to the DS3 vault; 1 equip slot(s) left empty (item vaulted) |
| 16 | DS2SOFS0000 1 MIKE | DRAKS0005 5 | `ds2-1-to-dsr.sl2` | PASS | PASS | 9 / 16 / 3 / 5 | 16 to the DSR vault; Shortsword +1/10 (DS2) -> +2/15 (DSR); Scimitar +1/10 (DS2) -> +2/15 (DSR); 6 equip slot(s) left empty (item vaulted) |
| 17 | DS2SOFS0000 1 MIKE | DS30000 2 | `ds2-1-to-ds3.sl2` | PASS | PASS | 7 / 18 / 5 / 6 | 18 to the DS3 vault; 5 equip slot(s) left empty (item vaulted) |
| 18 | DS2SOFS0000 1 MIKE | BonfireCollection 2 | `ds2-1-to-ds3bc.sl2` | PASS | PASS | 21 / 4 / 5 / 6 | 4 to the DS3 vault |
| 19 | DS2SOFS0000 2 ACHILLES | DRAKS0005 5 | `ds2-2-to-dsr.sl2` | PASS | PASS | 8 / 10 / 3 / 5 | 10 to the DSR vault; 120 launcher point(s) have no room in DSR (rest held back); 1 equip slot(s) left empty (item vaulted) |
| 20 | DS2SOFS0000 2 ACHILLES | DS30000 2 | `ds2-2-to-ds3.sl2` | PASS | PASS | 8 / 10 / 5 / 6 | 10 to the DS3 vault; 33 launcher point(s) have no room in DS3 (rest held back); 2 equip slot(s) left empty (item vaulted) |
| 21 | DS2SOFS0000 2 ACHILLES | BonfireCollection 2 | `ds2-2-to-ds3bc.sl2` | PASS | PASS | 14 / 4 / 5 / 6 | 4 to the DS3 vault; 33 launcher point(s) have no room in DS3 (rest held back) |
| 22 | DS2SOFS0000 3 test | DRAKS0005 5 | `ds2-3-to-dsr.sl2` | PASS | PASS | 2 / 10 / 3 / 5 | 10 to the DSR vault; 1 attuned spell(s) are not attuned in DSR; 3 equip slot(s) left empty (item vaulted) |
| 23 | DS2SOFS0000 3 test | DS30000 2 | `ds2-3-to-ds3.sl2` | PASS | PASS | 4 / 8 / 5 / 6 | 8 to the DS3 vault; 1 attuned spell(s) are not attuned in DS3; 2 equip slot(s) left empty (item vaulted) |
| 24 | DS2SOFS0000 3 test | BonfireCollection 2 | `ds2-3-to-ds3bc.sl2` | PASS | PASS | 10 / 2 / 5 / 6 | 2 to the DS3 vault; 1 attuned spell(s) are not attuned in DS3 |
| 25 | DS2SOFS0000 4 (no name) | DRAKS0005 5 | - | REFUSED (import) | - | - | SL 1 with all stats 1 does not add up to the Deprived class (edited save) |
| 26 | DS2SOFS0000 4 (no name) | DS30000 2 | - | REFUSED (import) | - | - | SL 1 with all stats 1 does not add up to the Deprived class (edited save) |
| 27 | DS2SOFS0000 4 (no name) | BonfireCollection 2 | - | REFUSED (import) | - | - | SL 1 with all stats 1 does not add up to the Deprived class (edited save) |
| 28 | DS30000 0 MP | DRAKS0005 5 | `ds3-0-to-dsr.sl2` | PASS | PASS | 6 / 2 / 3 / 5 | 2 to the DSR vault |
| 29 | DS30000 0 MP | DS2SOFS0000 3 | `ds3-0-to-ds2.sl2` | PASS | PASS | 6 / 2 / 12 / 12 | 2 to the DS2 vault; 1 equip slot(s) left empty (item vaulted) |
| 30 | DS30000 1 MWP | DRAKS0005 5 | `ds3-1-to-dsr.sl2` | PASS | PASS | 10 / 21 / 3 / 5 | 21 to the DSR vault; 5 equip slot(s) left empty (item vaulted) |
| 31 | DS30000 1 MWP | DS2SOFS0000 3 | `ds3-1-to-ds2.sl2` | PASS | PASS | 12 / 19 / 12 / 12 | 19 to the DS2 vault; 3 equip slot(s) left empty (item vaulted) |
| 32 | DS30000 2 MP | DRAKS0005 5 | `ds3-2-to-dsr.sl2` | PASS | PASS | 6 / 0 / 3 / 5 | none |
| 33 | DS30000 2 MP | DS2SOFS0000 3 | `ds3-2-to-ds2.sl2` | PASS | PASS | 5 / 1 / 12 / 12 | 1 to the DS2 vault; 1 equip slot(s) left empty (item vaulted) |
| 34 | BonfireCollection 0 MP | DRAKS0005 5 | `ds3bc-0-to-dsr.sl2` | PASS | PASS | 6 / 2 / 3 / 5 | 2 to the DSR vault |
| 35 | BonfireCollection 0 MP | DS2SOFS0000 3 | `ds3bc-0-to-ds2.sl2` | PASS | PASS | 6 / 2 / 12 / 12 | 2 to the DS2 vault; 1 equip slot(s) left empty (item vaulted) |
| 36 | BonfireCollection 1 MWP | DRAKS0005 5 | `ds3bc-1-to-dsr.sl2` | PASS | PASS | 10 / 21 / 3 / 5 | 21 to the DSR vault; 5 equip slot(s) left empty (item vaulted) |
| 37 | BonfireCollection 1 MWP | DS2SOFS0000 3 | `ds3bc-1-to-ds2.sl2` | PASS | PASS | 12 / 19 / 12 / 12 | 19 to the DS2 vault; 3 equip slot(s) left empty (item vaulted) |
| 38 | BonfireCollection 2 MP | DRAKS0005 5 | `ds3bc-2-to-dsr.sl2` | PASS | PASS | 6 / 0 / 3 / 5 | none |
| 39 | BonfireCollection 2 MP | DS2SOFS0000 3 | `ds3bc-2-to-ds2.sl2` | PASS | PASS | 5 / 1 / 12 / 12 | 1 to the DS2 vault; 1 equip slot(s) left empty (item vaulted) |

The back files are named `<src>-<slot>-to-<target>-back.sl2`. Each one is byte-identical to the source save, so it holds
nothing new to test in game.

### What was lossy, by kind (observed in `results.json`)

- **Vault: no equivalent in the catalog** (DS1/DS2/DS3-only items such as Balder Armor, Astora's Straight Sword, Mask of
  the Mother, Humanity, embers, DS2-only rings and goods). They stay on the master and came home in every round trip.
  When the catalog names Michael's closest item, it appears in the reason ("closest item ... not applied"); the migrator
  never applies conversions.
- **Vault: mod item in vanilla DS3** (35 entries, only `DS30000.sl2` targets). A DS1/DS2 item whose only DS3 row is a
  Bonfire Collection row (Hollow Soldier Shield 56390000, the Wanderer and Imported sets...) is vaulted for the vanilla
  save and written into `BonfireCollection.sl2`. Compare rows 2/3, 17/18.
- **Vault: only an inferred Echoes id** (30 entries, DS2 targets). The DS2 id comes only from the Echoes id pattern
  (3 samples, docs/migration.md), so it is not written by default (`WriteInferredModIds = false`).
- **Equipment left empty** because the equipped item was vaulted (e.g. MIKEBTC's Mask of the Mother in DS3, Havel's
  Ring in DS2). Read-back keeps the master's choice, so the item is worn again at home (observed in the round trips).
- **Upgrade level by fraction of the maximum**:
  - MIKEBTC's Battle Axe +3/15 (DSR) is +2/10 in DS2 and DS3;
  - DS2 MIKE's Shortsword and Scimitar +1/10 are +2/15 in DSR.
  - The native level comes back unchanged at home (origin rule).
- **Stack limit 99** (inferred from wikis): Plato's Standard Arrows x108/x118 are 99 in DS3. The rest is held back on the
  master and came home.
- **Stats with no room**: DS2 ACHILLES (SL 838, every stat 99, an edited character) has 120 launcher points with no room
  in DSR and 33 with none in DS3 (every stat 99 there). They stay on the master and came home: SL 838 again.
- **Attuned spells** are not carried (WritePlan has no spell slots): DS2 "test"'s one attuned spell (DS2 spell 31010000), to be attuned again in game. The round trip still restores it, because the home slot is byte-identical.
- **Displaced**: the throwaway slot's own shared items (6 in DS3 slot 2, 12 in DS2 slot 3, 5 in DSR slot 5) leave the
  slot. They are kept in the master's vault as `Displaced`.

## Extra checks

### A -> B -> C -> A (`EveryCharacterThroughAllThreeGamesAndHome`, outputs in `scratch/migrations/chain/`)

Every importable character (14) went through both other games and home:

- DSR -> DS3 (BonfireCollection) -> DS2 -> DSR;
- DS2 -> DSR -> DS3 -> DS2;
- DS3 -> DS2 -> DSR -> DS3.

Each step was written, re-read, compared with its plan and read back (no problem, `Changed = false`). **14/14** home
files are byte-identical to the source save (observed). So vault entries from two different games come back together,
and an item that went through a lossy step in B and was vaulted in C comes home at its native level.

### Progress test (`MikebtcPlaysInDs3AndBringsTheProgressHome`, `scratch/migrations/progress/`)

MIKEBTC went to DS3. A second DS3 write then stood in for playing: STR +1, SL +1, souls 5000, Battle Axe +2 -> +3. The
read-back saw the changes ("souls 0 -> 5000", "Battle Axe: +2 -> +3 in Ds3"), and the home write gives:

- STR 20 -> 21, SL 25 -> 26 (one launcher point = one native point);
- souls 5000;
- Battle Axe +3/10 -> **+5/15** (round(3 x 15 / 10), one lossy step);
- every other item and the equipment exactly as before.

Inferred: the game would show the same, because the writers' own read-back and the independent container check both
pass.

## Last-played slot (`MakeLastPlayed`), per game

The forward plans set `MakeLastPlayed = true`. The writers accepted it on every target slot used here:

| Game | Where | Status | Source |
|---|---|---|---|
| DS3 | USER_DATA010 `+0xFE8`, i32 slot index (-1 = none) | **single source + consistent**. It reads 2 in `DS30000.sl2` and 0 in the later `BonfireCollection.sl2`, the only difference in USER_DATA010 `0x0000-0x10A1` between them. | er-save-manager `games/DS3/save.py` `_LAST_SLOT_OFFSET = 0xFE8` (write-ds3.md) |
| DS2 | u32 at Data List block `+0x20`: `USER_DATA000+0x370` and `USER_DATA022+0x24`, 0-based | **inferred, no source**. It reads 1 on Michael's save (ACHILLES, the slot loaded after his SaveDev edit) and 5 on the alfizari sample (its last test character); it is the only such offset. Guards: both copies agree, value 0-9, block headers as expected. | write-ds2.md "Last-played slot" |
| DSR | USER_DATA010 `+0x49`, u8 slot index, plus the per-slot save stamp at character `+0x1A0` | **candidate, not confirmed**. On Michael's file, "slot saved last", "highest occupied slot" and "characters - 1" all give 4, so the file cannot tell them apart. The writer **refuses** `MakeLastPlayed` for slots 1-4 (clear Problem) and accepts slot 5 as a byte-identical no-op. That is why slot 5 is the DSR target here and the back plans use `MakeLastPlayed = false`. | write-dsr.md "Last-played slot" (no tool documents it) |

Consequence: until the DSR in-game check below is done, the auto-boot (`Core/Launch`) can make DSR's Continue load only
the slot that is already last (slot 5 on Michael's file).

## The `dsc` commands: `import`, `write`, `migrate`

Code: `src/dsc/MigrateCommands.cs` (commands), `src/dsc/WriteVerifier.cs` (dsc's own self-checks), `src/dsc/CliArgs.cs`.
Tests: `tests/DSCollection.Core.Tests/Cli/DscCommandTests.cs` (5 facts; the real-save fact works on temp copies and checks
that `data/saves` is unchanged). Usage and safety rules: README.md, "Writing saves".

```
dsc import  <save.sl2> --slot N --out <launcher.json>
dsc write   <launcher.json> --to <target.sl2> --target-slot M --out <out.sl2>
dsc migrate <source.sl2> --slot N --to <target.sl2> --target-slot M --out <out.sl2> [--character <launcher.json>] [--dry-run]
```

What the commands do on top of the migrator and the writers (they call `Migrator.Import` / `ReadBackDetailed` / `Plan` and
the game's `ISaveWriter`, as the end-to-end tests do; no contract change, `WritePlan.cs` untouched):

- **Inputs are never written.** Every output (`--out`, the launcher file next to it, and `<out>.rejected`, where a writer
  keeps a failed file) must differ from every input, compared by full path ignoring case and through symbolic links.
  The SHA-256 of every input is taken first and checked again at the end; the result is printed as a self-check line.
- **Nothing is replaced without `--force`**: an existing `--out`, launcher file or `<out>.rejected` is refused (exit 6)
  before any save is opened.
- **The self-checks are always printed**: the writer's own `Checks`, `Warnings` and `Problems`, then dsc's independent
  checks: a BND4 walk written in `WriteVerifier` (same length, every MD5 valid, nothing outside the entries changed, the
  entries that differ equal the writer's `ChangedEntries` and lie in the allowed set), a re-read of the written slot
  compared field by field with the plan (name, native stats, SL, souls, held inventory as a multiset, storage box,
  equipment), every other slot reading exactly as before, the inputs unchanged, and the launcher file re-read and
  identical. A failed dsc check moves the output to `<out>.rejected` (exit 7) and the launcher file is not written.
- **`--dry-run`** prints the plan and the lossy report and writes nothing (not even the launcher file).
- **The updated launcher file goes next to the output** (`<out>.launcher.json`, or `--character-out`), never over the
  `--character` input. Reason (inferred from the migrator's rules): the committed master records "slot M holds what was
  written", which is only true for the output save. Saving it over the input before Michael copies the output into the
  game folder would make the next plan against the old save refuse with "slot changed since the launcher last wrote it".
- **`migrate --character`** reads back the source slot into the launcher file first (`ReadBackDetailed`), so progress made
  there comes along. It refuses when the file is not linked to that slot (exit 5).
- **Mod items**: allowed by default (Michael's decision). For a DS3 file named `DS30000.sl2` (the vanilla game) they are
  vaulted instead, the same rule `Ds3SaveWriter` applies; `--mods` / `--no-mods` override it.
- **`--last-played`** sets `WritePlan.MakeLastPlayed` (off by default). The writers decide whether it can be written (see
  "Last-played slot" above); DSR refuses slots 1-4 on Michael's file.
- A migration within one game (e.g. `DS30000.sl2` to `BonfireCollection.sl2`) is refused: a launcher file has one link
  per game, so the class baseline of the source slot would be used for the target slot.

### Runs on the real save copies (2026-10-30)

Run from the repo root with the Debug build (`dotnet src/dsc/bin/Debug/net10.0/dsc.dll`, shown as `dsc` below). Inputs:
`data/saves/` directly (the commands only read them); outputs in `scratch/cli/` (gitignored). SHA-256 of `data/saves`
before and after all 17 runs: `48b28c5c`, `8a8ad45d`, `0eb0694d`, `87828fcd` (unchanged, observed).

| # | Command | Exit | Result (observed) |
|---|---|---|---|
| 01 | `import DRAKS0005.sl2 --slot 4` | 0 | MIKEBTC, Warrior SL 25, Battle Axe +3 (as Michael confirmed in game): 55 shared items, 13 game-bound items in the DSR vault. Launcher file re-read identical. |
| 02 | `write mikebtc.json --to DS30000.sl2 --target-slot 2 --last-played --dry-run` | 0 | Plan: SL 30, 38 written, 5 kept, 17 vaulted, 6 displaced, 20 lossy steps. Nothing written. |
| 03 | the same without `--dry-run` | 0 | 13/13 dsc checks pass; changed `USER_DATA002`, `USER_DATA010`. Output SHA-256 `6f1e2f57...` = `scratch/migrations/dsr-4-to-ds3.sl2` (the file of in-game test step 1). |
| 04 | `migrate DRAKS0005.sl2 --slot 4 --to BonfireCollection.sl2 --target-slot 2 --last-played --dry-run` | 0 | 39 written (Hollow Soldier Shield as Bonfire Collection row 56390000), 16 vaulted. Nothing written. |
| 05 | the same with `--out` | 0 | 13/13 pass. Output `7127b2b4...` = `scratch/migrations/dsr-4-to-ds3bc.sl2` (in-game test step 2). |
| 06 | `migrate DRAKS0005.sl2 --slot 4 --to DS2SOFS0000.sl2 --target-slot 3 --last-played` | 0 | 13/13 pass; changed `USER_DATA000`, `003`, `022`. Output `b6d659e6...` = `scratch/migrations/dsr-4-to-ds2.sl2` (in-game test step 4). |
| 07 | `migrate mikebtc-ds3.sl2 --slot 2 --character mikebtc-ds3.launcher.json --to DS2SOFS0000.sl2 --target-slot 3` | 0 | Read-back of the DS3 slot: no changes. The DS2 plan equals run 06 except for the last-played step. 13/13 pass. |
| 08 | `write mikebtc-ds3-ds2.launcher.json --to DRAKS0005.sl2 --target-slot 4` | 0 | DSR -> DS3 -> DS2 -> DSR: 0 lossy steps, 0 vaulted; the writer changed no entry; the output is **byte-identical** to `DRAKS0005.sl2` (`48b28c5c...`). |
| 09 | `migrate DS30000.sl2 --slot 1 --to DRAKS0005.sl2 --target-slot 5 --last-played` | 0 | MWP into HAVAL's slot. 13/13 pass. Output `a8b0890e...` = `scratch/migrations/ds3-1-to-dsr.sl2` (in-game test step 3). Last-played: slot 5 is already last, nothing to write. |
| 10 | `write ... --to DS30000.sl2 --out data/saves/DS30000.sl2` | 6 | Refused: `--out` is the `--to` save. |
| 11 | `write ... --out scratch/cli/mikebtc-ds3.sl2` (exists) | 6 | Refused: already exists, `--force` needed. |
| 12 | the same with `--force` | 0 | Replaced; same SHA-256 as run 03 (the writers are deterministic: each entry keeps its IV). |
| 13 | `import DS2SOFS0000.sl2 --slot 4` | 5 | Refused: SL 1 with every stat 1 does not add up to Deprived (as in milestone 1). No file written. |
| 14 | `write ... --to DRAKS0005.sl2 --target-slot 4 --last-played` | 5 | Refused by `DsrSaveWriter`: USER_DATA010 `+0x49` cannot be told apart on this file. No output, no launcher file. |
| 15 | `write ... --to DS30000.sl2 --target-slot 5` | 4 | Refused: slot 5 holds no character (slots 0, 1, 2 do); the writers never create a character. |
| 16 | `migrate DRAKS0005.sl2 --slot 1 --character mikebtc.json ...` | 5 | Refused: the launcher file is linked to DSR slot 4, not 1. |
| 17 | `import ... --out scratch/cli/mikebtc.json` (exists) | 6 | Refused: already exists. |

So the CLI produces exactly the files the end-to-end tests wrote and the in-game test below uses (observed: equal
SHA-256 for runs 03, 05, 06 and 09). Michael can make them himself with the commands above instead of taking them from
`scratch/migrations/`.

The full transcripts follow (the launcher-file SHA-256 in the self-check lines differ between runs because the file
records the sync time).

<details><summary><code>01-import</code>: import MIKEBTC (DSR slot 4) into a new launcher file</summary>

```text
$ dsc import data/saves/DRAKS0005.sl2 --slot 4 --out scratch/cli/mikebtc.json
Import: DSR slot 4 of data/saves/DRAKS0005.sl2: 'MIKEBTC', Warrior SL 25, played 6:14:08

Master character 'MIKEBTC' (launcher file format dscollection-launcher-character v1, revision 1)
  launcher points  VGR 10 END 1 VIT 0 ATN 0 STR 7 DEX 3 ADP 0 INT 0 FTH 0 LCK 0 (level 22)
  souls            0
  linked           DSR slot 4, class Warrior (baseline SL 4), stats VIT 21 ATN 8 END 13 STR 20 DEX 16 RES 11 INT 9 FTH 9 SL 25
  shared items     55: 1 ammo, 16 armor, 16 goods, 4 ring, 6 shield, 12 weapon
    Straight Sword Hilt  [straight-sword-hilt; DSR 212000]
    Standard Helm  [standard-helm; DSR 210000]
    Hard Leather Armor  [hard-leather-armor; DSR 211000]
    Hard Leather Gauntlets  [hard-leather-gauntlets; DSR 212000]
    Hard Leather Boots  [hard-leather-boots; DSR 213000]
    Heater Shield  [heater-shield; DSR 1450000]
    Long Sword  [long-sword; DSR 201000]
    Humanity x4  [humanity; DSR 500]
    Titanite Shard  [titanite-shard; DSR 1000]
    Ring of Sacrifice  [ring-of-sacrifice; DSR 126]
    Wooden Shield  [wooden-shield; DSR 1401000]
    Large Soul of a Lost Undead x3  [large-soul-of-a-lost-undead; DSR 401]
    Knight Shield  [knight-shield; DSR 1451000]
    Soul of the Moonlight Butterfly  [soul-of-the-moonlight-butterfly; DSR 705]
    Partizan  [partizan; DSR 1002000]
    Hollow Warrior Helm  [hollow-warrior-helm; DSR 520000]
    Hollow Warrior Armor  [hollow-warrior-armor; DSR 521000]
    Titanite Chunk x3  [titanite-chunk; DSR 1030]
    Blue Tearstone Ring  [blue-tearstone-ring; DSR 147]
    Havel's Ring  [havels-ring; DSR 100]
    Twinkling Titanite x4  [twinkling-titanite; DSR 1130]
    Hollow Soldier Shield  [hollow-soldier-shield; DSR 1454000]
    White Sign Soapstone  [white-sign-soapstone; DSR 100]
    Claymore  [claymore; DSR 301000]
    Balder Armor  [balder-armor; DSR 511000]
    Halberd  [halberd; DSR 1100000]
    Gargoyle Tail Axe  [gargoyle-tail-axe; DSR 705000]
    Gargoyle Helm  [gargoyle-helm; DSR 630000]
    Twin Humanities  [twin-humanities; DSR 501]
    Sunlight Medal x2  [sunlight-medal; DSR 375]
    Purple Moss Clump x3  [purple-moss-clump; DSR 271]
    Bloodred Moss Clump  [bloodred-moss-clump; DSR 270]
    Battle Axe  [battle-axe; DSR 701000 +3]
    Elite Knight Helm  [elite-knight-helm; DSR 350000]
    Elite Knight Armor  [elite-knight-armor; DSR 351000]
    Elite Knight Gauntlets  [elite-knight-gauntlets; DSR 352000]
    Elite Knight Leggings  [elite-knight-leggings; DSR 353000]
    Leather Armor  [leather-armor; DSR 241000]
    Leather Gloves  [leather-gloves; DSR 242000]
    Leather Boots  [leather-boots; DSR 243000]
    Longbow  [longbow; DSR 1201000]
    Feather Arrow x16  [feather-arrow; DSR 2002000]
    Grass Crest Shield  [grass-crest-shield; DSR 1453000]
    Soul of a Proud Knight x4  [soul-of-a-proud-knight; DSR 404]
    Astora's Straight Sword  [astoras-straight-sword; DSR 209000]
    Dragon Crest Shield  [dragon-crest-shield; DSR 1457000]
    Large Soul of a Nameless Soldier x2  [large-soul-of-a-nameless-soldier; DSR 403]
    Soul of a Nameless Soldier  [soul-of-a-nameless-soldier; DSR 402]
    Winged Spear  [winged-spear; DSR 1001000]
    Zweihander  [zweihander; DSR 350000]
    Binoculars  [binoculars-goods; DSR 371]
    Darkmoon Seance Ring  [darkmoon-seance-ring; DSR 149]
    Great Scythe  [great-scythe; DSR 1150000]
    Green Titanite Shard  [green-titanite-shard; DSR 1020]
    Mask of the Mother  [mask-of-the-mother; DSR 600000]
  loadout          R Battle Axe +3 / - / -; L Dragon Crest Shield / - / -
                   head Mask of the Mother, chest -, hands Leather Gloves, legs Leather Boots
                   rings Havel's Ring / Blue Tearstone Ring / - / -
  DSR vault        13 game-bound item(s) (keys, Estus, unknown ids: stay in DSR), 0 in the storage box (not migrated), 0 held, 0 displaced
    Master Key  [Goods 2100; game-bound (key)]
    Dungeon Cell Key  [Goods 2010; game-bound (key)]
    Undead Asylum F2 East Key  [Goods 2012; game-bound (key)]
    Big Pilgrim's Key  [Goods 2011; game-bound (key)]
    Mystery Key  [Goods 2017; game-bound (key)]
    Watchtower Basement Key  [Goods 2019; game-bound (key)]
    Key to New Londo Ruins  [Goods 2008; game-bound (key)]
    Rite of Kindling  [Goods 2607; game-bound (key)]
    Weapon Smithbox  [Goods 2600; game-bound (key)]
    Black Separation Crystal  [Goods 103; game-bound (multiplayer)]
    Darksign  [Goods 117; game-bound (darksign)]
    Estus Flask - Drained x5  [Goods 201; game-bound (estus)]
    Eye of Death x3  [Goods 109; game-bound (consumable)]

dsc self-check (2 of 2 pass):
  PASS  launcher file re-read: format, version and structure valid, content identical: scratch/cli/mikebtc.json (55 items, revision 1)
  PASS  save not modified: data/saves/DRAKS0005.sl2 SHA-256 48b28c5caabaac3e

Wrote the launcher character file scratch/cli/mikebtc.json
(exit 0)
```

</details>

<details><summary><code>02-write-dry</code>: write --dry-run into DS3 slot 2 (plan and lossy report, nothing written)</summary>

```text
$ dsc write scratch/cli/mikebtc.json --to data/saves/DS30000.sl2 --target-slot 2 --last-played --dry-run
From:   launcher file scratch/cli/mikebtc.json ('MIKEBTC', revision 1)
To:     DS3 slot 2 of data/saves/DS30000.sl2: 'MP', Knight SL 9, played 0:03:40 (this character is written over)
Mod items: vaulted (DS30000.sl2 is the vanilla DS3 save; --mods overrides); last-played: mark this slot

Plan for DS3 slot 2:
  name     MIKEBTC (was 'MP')
  stats    SL 30: VGR 22 ATN 10 END 12 VIT 15 STR 20 DEX 15 INT 9 FTH 9 LCK 7
           (was SL 9: VGR 12 ATN 10 END 11 VIT 15 STR 13 DEX 12 INT 9 FTH 9 LCK 7)
  souls    0 (was 3152)
  items    43 held after the write: 38 from the master, 5 of the slot's own kept; 17 master item(s) vaulted; 6 of the slot's shared item(s) displaced to the vault
  equipped R Battle Axe +2 / - / -; L Dragon Crest Shield / - / -
           head -, chest -, hands Leather Gloves, legs Leather Boots
           rings Havel's Ring / Blue Tearstone Ring / - / -

Written from the master (38):
  Standard Helm  [Armor 74500000]
  Hard Leather Armor  [Armor 74501000]
  Hard Leather Gauntlets  [Armor 74502000]
  Hard Leather Boots  [Armor 74503000]
  Long Sword  [Weapon 2010000]
  Titanite Shard  [Goods 1000]
  Ring of Sacrifice  [Ring 20210]
  Wooden Shield  [Weapon 20110000]
  Knight Shield  [Weapon 21040000]
  Partizan  [Weapon 9030000]
  Titanite Chunk x3  [Goods 1002]
  Blue Tearstone Ring  [Ring 20180]
  Havel's Ring  [Ring 20020]
  Twinkling Titanite x4  [Goods 1030]
  White Sign Soapstone  [Goods 100]
  Claymore  [Weapon 6020000]
  Halberd  [Weapon 10030000]
  Sunlight Medal x2  [Goods 375]
  Purple Moss Clump x3  [Goods 271]
  Bloodred Moss Clump  [Goods 270]
  Battle Axe +2  [Weapon 7010002]
  Elite Knight Helm  [Armor 72000000]
  Elite Knight Armor  [Armor 72001000]
  Elite Knight Gauntlets  [Armor 72002000]
  Elite Knight Leggings  [Armor 72003000]
  Leather Armor  [Armor 76001000]
  Leather Gloves  [Armor 76002000]
  Leather Boots  [Armor 76003000]
  Longbow  [Weapon 14060000]
  Feather Arrow x16  [Ammo 400400]
  Grass Crest Shield  [Weapon 21200000]
  Dragon Crest Shield  [Weapon 21180000]
  Large Soul of a Nameless Soldier x2  [Goods 406]
  Soul of a Nameless Soldier  [Goods 405]
  Winged Spear  [Weapon 9010000]
  Zweihander  [Weapon 6040000]
  Binoculars  [Goods 371]
  Great Scythe  [Weapon 10000000]
Kept from the slot (5; game-bound or unknown items stay exactly as they are):
  Estus Flask x3  [Goods 151]
  Darksign  [Goods 117]
  Black Separation Crystal  [Goods 103]
  Way of White Circlet  [Goods 119]
  Ashen Estus Flask  [Goods 191]
Displaced (6; the slot's own shared gear, kept in the launcher file's DS3 vault, still in the input save):
  Knight Shield  [Weapon 21040000]
  Long Sword  [Weapon 2010000]
  Knight Helm  [Armor 19500000]
  Knight Armor  [Armor 19501000]
  Knight Gauntlets  [Armor 19502000]
  Knight Leggings  [Armor 19503000]

Lossy report (20 step(s), 17 of them vaulted items; nothing is lost: what is not written stays on the master character, in its DS3 vault):
  - displaced: 6 shared item record(s) in Ds3 slot 2 that are not the master's leave the slot; they are kept on the master in the Ds3 vault (Displaced)
  - vault: Straight Sword Hilt [straight-sword-hilt]: Straight Sword Hilt: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Heater Shield [heater-shield]: Heater Shield: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Humanity [humanity]: Humanity: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Large Soul of a Lost Undead [large-soul-of-a-lost-undead]: Large Soul of a Lost Undead: no Ds3 equivalent in the item catalog; Michael's closest item in Ds3: large-soul-of-a-deserted-corpse (next soul item), not applied; kept on the master in the Ds3 vault
  - vault: Soul of the Moonlight Butterfly [soul-of-the-moonlight-butterfly]: Soul of the Moonlight Butterfly: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Hollow Warrior Helm [hollow-warrior-helm]: Hollow Warrior Helm: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Hollow Warrior Armor [hollow-warrior-armor]: Hollow Warrior Armor: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Hollow Soldier Shield [hollow-soldier-shield]: Hollow Soldier Shield: exists in Ds3 only with Michael's mod (mod-bonfire 56390000); mod items are off; kept on the master in the Ds3 vault
  - vault: Balder Armor [balder-armor]: Balder Armor: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Gargoyle Tail Axe [gargoyle-tail-axe]: Gargoyle Tail Axe: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Gargoyle Helm [gargoyle-helm]: Gargoyle Helm: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Twin Humanities [twin-humanities]: Twin Humanities: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - upgrade: Battle Axe [battle-axe]: Battle Axe +3/15 (Dsr) -> +2/10 (Ds3), fraction of the maximum
  - vault: Soul of a Proud Knight [soul-of-a-proud-knight]: Soul of a Proud Knight: no Ds3 equivalent in the item catalog; Michael's closest item in Ds3: soul-of-a-proud-paladin (mid soul item), not applied; kept on the master in the Ds3 vault
  - vault: Astora's Straight Sword [astoras-straight-sword]: Astora's Straight Sword: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Darkmoon Seance Ring [darkmoon-seance-ring]: Darkmoon Seance Ring: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Green Titanite Shard [green-titanite-shard]: Green Titanite Shard: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Mask of the Mother [mask-of-the-mother]: Mask of the Mother: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - equipment: Mask of the Mother [mask-of-the-mother]: Head: Mask of the Mother is in the Ds3 vault; slot left empty
Needs in-game check (1):
  - Ds3: the title screen's Continue loads slot 2 (MakeLastPlayed)
Notes (1):
  - Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.

Dry run: nothing was written. The writer's checks run only on a real write.

dsc self-check (2 of 2 pass):
  PASS  launcher file not modified: scratch/cli/mikebtc.json SHA-256 58db05586009241c
  PASS  --to not modified: data/saves/DS30000.sl2 SHA-256 0eb0694d8d04ec06
(exit 0)
```

</details>

<details><summary><code>03-write</code>: write into DS3 slot 2 of DS30000.sl2, with --last-played</summary>

```text
$ dsc write scratch/cli/mikebtc.json --to data/saves/DS30000.sl2 --target-slot 2 --last-played --out scratch/cli/mikebtc-ds3.sl2
From:   launcher file scratch/cli/mikebtc.json ('MIKEBTC', revision 1)
To:     DS3 slot 2 of data/saves/DS30000.sl2: 'MP', Knight SL 9, played 0:03:40 (this character is written over)
Mod items: vaulted (DS30000.sl2 is the vanilla DS3 save; --mods overrides); last-played: mark this slot

Plan for DS3 slot 2:
  name     MIKEBTC (was 'MP')
  stats    SL 30: VGR 22 ATN 10 END 12 VIT 15 STR 20 DEX 15 INT 9 FTH 9 LCK 7
           (was SL 9: VGR 12 ATN 10 END 11 VIT 15 STR 13 DEX 12 INT 9 FTH 9 LCK 7)
  souls    0 (was 3152)
  items    43 held after the write: 38 from the master, 5 of the slot's own kept; 17 master item(s) vaulted; 6 of the slot's shared item(s) displaced to the vault
  equipped R Battle Axe +2 / - / -; L Dragon Crest Shield / - / -
           head -, chest -, hands Leather Gloves, legs Leather Boots
           rings Havel's Ring / Blue Tearstone Ring / - / -

Written from the master (38):
  Standard Helm  [Armor 74500000]
  Hard Leather Armor  [Armor 74501000]
  Hard Leather Gauntlets  [Armor 74502000]
  Hard Leather Boots  [Armor 74503000]
  Long Sword  [Weapon 2010000]
  Titanite Shard  [Goods 1000]
  Ring of Sacrifice  [Ring 20210]
  Wooden Shield  [Weapon 20110000]
  Knight Shield  [Weapon 21040000]
  Partizan  [Weapon 9030000]
  Titanite Chunk x3  [Goods 1002]
  Blue Tearstone Ring  [Ring 20180]
  Havel's Ring  [Ring 20020]
  Twinkling Titanite x4  [Goods 1030]
  White Sign Soapstone  [Goods 100]
  Claymore  [Weapon 6020000]
  Halberd  [Weapon 10030000]
  Sunlight Medal x2  [Goods 375]
  Purple Moss Clump x3  [Goods 271]
  Bloodred Moss Clump  [Goods 270]
  Battle Axe +2  [Weapon 7010002]
  Elite Knight Helm  [Armor 72000000]
  Elite Knight Armor  [Armor 72001000]
  Elite Knight Gauntlets  [Armor 72002000]
  Elite Knight Leggings  [Armor 72003000]
  Leather Armor  [Armor 76001000]
  Leather Gloves  [Armor 76002000]
  Leather Boots  [Armor 76003000]
  Longbow  [Weapon 14060000]
  Feather Arrow x16  [Ammo 400400]
  Grass Crest Shield  [Weapon 21200000]
  Dragon Crest Shield  [Weapon 21180000]
  Large Soul of a Nameless Soldier x2  [Goods 406]
  Soul of a Nameless Soldier  [Goods 405]
  Winged Spear  [Weapon 9010000]
  Zweihander  [Weapon 6040000]
  Binoculars  [Goods 371]
  Great Scythe  [Weapon 10000000]
Kept from the slot (5; game-bound or unknown items stay exactly as they are):
  Estus Flask x3  [Goods 151]
  Darksign  [Goods 117]
  Black Separation Crystal  [Goods 103]
  Way of White Circlet  [Goods 119]
  Ashen Estus Flask  [Goods 191]
Displaced (6; the slot's own shared gear, kept in the launcher file's DS3 vault, still in the input save):
  Knight Shield  [Weapon 21040000]
  Long Sword  [Weapon 2010000]
  Knight Helm  [Armor 19500000]
  Knight Armor  [Armor 19501000]
  Knight Gauntlets  [Armor 19502000]
  Knight Leggings  [Armor 19503000]

Lossy report (20 step(s), 17 of them vaulted items; nothing is lost: what is not written stays on the master character, in its DS3 vault):
  - displaced: 6 shared item record(s) in Ds3 slot 2 that are not the master's leave the slot; they are kept on the master in the Ds3 vault (Displaced)
  - vault: Straight Sword Hilt [straight-sword-hilt]: Straight Sword Hilt: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Heater Shield [heater-shield]: Heater Shield: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Humanity [humanity]: Humanity: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Large Soul of a Lost Undead [large-soul-of-a-lost-undead]: Large Soul of a Lost Undead: no Ds3 equivalent in the item catalog; Michael's closest item in Ds3: large-soul-of-a-deserted-corpse (next soul item), not applied; kept on the master in the Ds3 vault
  - vault: Soul of the Moonlight Butterfly [soul-of-the-moonlight-butterfly]: Soul of the Moonlight Butterfly: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Hollow Warrior Helm [hollow-warrior-helm]: Hollow Warrior Helm: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Hollow Warrior Armor [hollow-warrior-armor]: Hollow Warrior Armor: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Hollow Soldier Shield [hollow-soldier-shield]: Hollow Soldier Shield: exists in Ds3 only with Michael's mod (mod-bonfire 56390000); mod items are off; kept on the master in the Ds3 vault
  - vault: Balder Armor [balder-armor]: Balder Armor: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Gargoyle Tail Axe [gargoyle-tail-axe]: Gargoyle Tail Axe: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Gargoyle Helm [gargoyle-helm]: Gargoyle Helm: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Twin Humanities [twin-humanities]: Twin Humanities: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - upgrade: Battle Axe [battle-axe]: Battle Axe +3/15 (Dsr) -> +2/10 (Ds3), fraction of the maximum
  - vault: Soul of a Proud Knight [soul-of-a-proud-knight]: Soul of a Proud Knight: no Ds3 equivalent in the item catalog; Michael's closest item in Ds3: soul-of-a-proud-paladin (mid soul item), not applied; kept on the master in the Ds3 vault
  - vault: Astora's Straight Sword [astoras-straight-sword]: Astora's Straight Sword: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Darkmoon Seance Ring [darkmoon-seance-ring]: Darkmoon Seance Ring: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Green Titanite Shard [green-titanite-shard]: Green Titanite Shard: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Mask of the Mother [mask-of-the-mother]: Mask of the Mother: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - equipment: Mask of the Mother [mask-of-the-mother]: Head: Mask of the Mother is in the Ds3 vault; slot left empty
Needs in-game check (1):
  - Ds3: the title screen's Continue loads slot 2 (MakeLastPlayed)
Notes (1):
  - Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.

Writer (Ds3SaveWriter): OK; changed entries: USER_DATA002, USER_DATA010
  Writer self-checks (13):
    - input container: 12 entries, every MD5 and length prefix valid, every BND4 data offset checked
    - slot 2 layout anchors resolve (directory chain, gaitem walk, FACE block, gesture list); version 0x62
    - inventory validates: 16 held + 0 key entries, handles match gaitem ids, index = 0x80 + position, 22 equip slots and 10 quick slots agree with the inventory and the second id copy
    - 25 new gaitem entr(ies) at free table positions 1208, 1209, 1210, 1211, 1212, 1213, 1214, 1215, 1216, 1217, 1218, 1219, 1220, 1221, 1222, 1223, 1224, 1225, 1226, 1227, 1228, 1229, 1230, 1231, 1232 (after the highest position in use, as er-save-manager allocates)
    - MakeLastPlayed: USER_DATA010 +0xFE8 already holds slot 2
    - raw file: same length (9307472 bytes); every byte outside USER_DATA002, USER_DATA010 identical to the input; edited entries keep their offset, size and IV
    - output container: every MD5 valid; 10 untouched entr(ies) decrypt byte-identical; 2 edited entr(ies) decrypt to exactly the edited plaintext
    - slot diff: 921 byte(s) written in place, 1300 byte(s) inserted (gaitem growth; the same number of stale bytes dropped from after the last section at 0x777F4); every other byte identical to the input
    - USER_DATA010 diff: 61 byte(s) changed, all inside summary entry 2 or the last-loaded-slot field
    - counters: held count 52 (entries + 2, as before), key count 0, last index 0xB5
    - load-screen summary 2: name 'MIKEBTC', level 30, play time 220 s, soul memory 3152 and the 22 equip ids agree with the slot
    - MakeLastPlayed: re-read USER_DATA010 +0xFE8 = 2
    - re-read with Ds3SaveReader: 5 planned field group(s) match
  Writer warnings (7):
    - Estus quantity is the charges left until the next rest, not the flask's capacity (odd id = holds charges, even = empty): 2 item(s): Items[0] (Goods 151); Items[4] (Goods 191)
    - durability unknown (no Durability table given, no gaitem of the same row in this file), wrote 1; resting at a bonfire should repair it (needs in-game check): 15 item(s): Standard Helm (0x1470C7A0); Hard Leather Armor (0x1470CB88); Hard Leather Gauntlets (0x1470CF70); Hard Leather Boots (0x1470D358); Wooden Shield (0x0132DAB0); Partizan (0x0089C970); Claymore (0x005BDBA0); Leather Armor (0x1487AEE8); ... 7 more
    - inventory sort key unknown (no entry of the same row in this file, no SortIds table), wrote 0; expected to change only where the menu lists the item (needs in-game check): 34 item(s): Standard Helm (0x1470C7A0); Hard Leather Armor (0x1470CB88); Hard Leather Gauntlets (0x1470CF70); Hard Leather Boots (0x1470D358); Ring of Sacrifice (0x20004EF2); Wooden Shield (0x0132DAB0); Partizan (0x0089C970); Titanite Chunk (0x400003EA); ... 26 more
    - a written weapon is +2 but the slot's highest-upgrade-reached byte (player block +0xA3, source er-save-manager, unverified) is 0; it is left as is (it only affects weapon-level matchmaking online)
    - HP/FP/stamina current and max fields were not recomputed for the new stats; the game is expected to recompute them from the attributes on load (inferred; needs in-game check)
    - soul memory (3152) was not raised for the higher soul level; it only affects matchmaking
    - MakeLastPlayed: the last-loaded-slot field has one source (er-save-manager) and is consistent with both real saves; that the title screen's Continue loads it needs an in-game check

dsc self-check (13 of 13 pass):
  PASS  container (independent BND4 walk): same length, every MD5 valid, only the expected entries differ: 12 entries, changed: USER_DATA002, USER_DATA010
  PASS  re-read the written slot: slot 2 'MIKEBTC' SL 30
  PASS  name: planned 'MIKEBTC', read 'MIKEBTC'
  PASS  stats (native order): planned [22 10 12 15 20 15 9 9 7], read [22 10 12 15 20 15 9 9 7]
  PASS  soul level: planned 30, read 30
  PASS  souls: planned 0, read 0
  PASS  held inventory equals the plan (category, id, quantity, upgrade, infusion): 43 entries
  PASS  storage box unchanged: 0 entries
  PASS  equipped hands, armor and rings: R[7010002,,] L[21180000,,] H C A76002000 G76003000 Rings[20020,20180,,]
  PASS  every other slot reads exactly as before: 2 other character(s)
  PASS  launcher file not modified: scratch/cli/mikebtc.json SHA-256 58db05586009241c
  PASS  --to not modified: data/saves/DS30000.sl2 SHA-256 0eb0694d8d04ec06
  PASS  launcher file re-read: format, version and structure valid, content identical: scratch/cli/mikebtc-ds3.launcher.json (55 items, revision 1)

Wrote scratch/cli/mikebtc-ds3.sl2
Wrote scratch/cli/mikebtc-ds3.launcher.json (the launcher character as it is in mikebtc-ds3.sl2; use it from now on only if you use that save)
(exit 0)
```

</details>

<details><summary><code>04-migrate-dry</code>: migrate --dry-run DSR slot 4 -> BonfireCollection slot 2</summary>

```text
$ dsc migrate data/saves/DRAKS0005.sl2 --slot 4 --to data/saves/BonfireCollection.sl2 --target-slot 2 --last-played --dry-run
From:   DSR slot 4 of data/saves/DRAKS0005.sl2: 'MIKEBTC', Warrior SL 25, played 6:14:08 (imported now)
To:     DS3 slot 2 of data/saves/BonfireCollection.sl2: 'MP', Knight SL 9, played 0:06:37 (this character is written over)
Mod items: allowed (Michael's mods are required); last-played: mark this slot

Plan for DS3 slot 2:
  name     MIKEBTC (was 'MP')
  stats    SL 30: VGR 22 ATN 10 END 12 VIT 15 STR 20 DEX 15 INT 9 FTH 9 LCK 7
           (was SL 9: VGR 12 ATN 10 END 11 VIT 15 STR 13 DEX 12 INT 9 FTH 9 LCK 7)
  souls    0 (was 0)
  items    44 held after the write: 39 from the master, 5 of the slot's own kept; 16 master item(s) vaulted; 6 of the slot's shared item(s) displaced to the vault
  equipped R Battle Axe +2 / - / -; L Dragon Crest Shield / - / -
           head -, chest -, hands Leather Gloves, legs Leather Boots
           rings Havel's Ring / Blue Tearstone Ring / - / -

Written from the master (39):
  Standard Helm  [Armor 74500000]
  Hard Leather Armor  [Armor 74501000]
  Hard Leather Gauntlets  [Armor 74502000]
  Hard Leather Boots  [Armor 74503000]
  Long Sword  [Weapon 2010000]
  Titanite Shard  [Goods 1000]
  Ring of Sacrifice  [Ring 20210]
  Wooden Shield  [Weapon 20110000]
  Knight Shield  [Weapon 21040000]
  Partizan  [Weapon 9030000]
  Titanite Chunk x3  [Goods 1002]
  Blue Tearstone Ring  [Ring 20180]
  Havel's Ring  [Ring 20020]
  Twinkling Titanite x4  [Goods 1030]
  Hollow Soldier Shield  [Weapon 56390000]
  White Sign Soapstone  [Goods 100]
  Claymore  [Weapon 6020000]
  Halberd  [Weapon 10030000]
  Sunlight Medal x2  [Goods 375]
  Purple Moss Clump x3  [Goods 271]
  Bloodred Moss Clump  [Goods 270]
  Battle Axe +2  [Weapon 7010002]
  Elite Knight Helm  [Armor 72000000]
  Elite Knight Armor  [Armor 72001000]
  Elite Knight Gauntlets  [Armor 72002000]
  Elite Knight Leggings  [Armor 72003000]
  Leather Armor  [Armor 76001000]
  Leather Gloves  [Armor 76002000]
  Leather Boots  [Armor 76003000]
  Longbow  [Weapon 14060000]
  Feather Arrow x16  [Ammo 400400]
  Grass Crest Shield  [Weapon 21200000]
  Dragon Crest Shield  [Weapon 21180000]
  Large Soul of a Nameless Soldier x2  [Goods 406]
  Soul of a Nameless Soldier  [Goods 405]
  Winged Spear  [Weapon 9010000]
  Zweihander  [Weapon 6040000]
  Binoculars  [Goods 371]
  Great Scythe  [Weapon 10000000]
Kept from the slot (5; game-bound or unknown items stay exactly as they are):
  Estus Flask x3  [Goods 151]
  Darksign  [Goods 117]
  Black Separation Crystal  [Goods 103]
  Way of White Circlet  [Goods 119]
  Ashen Estus Flask  [Goods 191]
Displaced (6; the slot's own shared gear, kept in the launcher file's DS3 vault, still in the input save):
  Knight Shield  [Weapon 21040000]
  Long Sword  [Weapon 2010000]
  Knight Helm  [Armor 19500000]
  Knight Armor  [Armor 19501000]
  Knight Gauntlets  [Armor 19502000]
  Knight Leggings  [Armor 19503000]

Lossy report (19 step(s), 16 of them vaulted items; nothing is lost: what is not written stays on the master character, in its DS3 vault):
  - displaced: 6 shared item record(s) in Ds3 slot 2 that are not the master's leave the slot; they are kept on the master in the Ds3 vault (Displaced)
  - vault: Straight Sword Hilt [straight-sword-hilt]: Straight Sword Hilt: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Heater Shield [heater-shield]: Heater Shield: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Humanity [humanity]: Humanity: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Large Soul of a Lost Undead [large-soul-of-a-lost-undead]: Large Soul of a Lost Undead: no Ds3 equivalent in the item catalog; Michael's closest item in Ds3: large-soul-of-a-deserted-corpse (next soul item), not applied; kept on the master in the Ds3 vault
  - vault: Soul of the Moonlight Butterfly [soul-of-the-moonlight-butterfly]: Soul of the Moonlight Butterfly: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Hollow Warrior Helm [hollow-warrior-helm]: Hollow Warrior Helm: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Hollow Warrior Armor [hollow-warrior-armor]: Hollow Warrior Armor: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Balder Armor [balder-armor]: Balder Armor: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Gargoyle Tail Axe [gargoyle-tail-axe]: Gargoyle Tail Axe: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Gargoyle Helm [gargoyle-helm]: Gargoyle Helm: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Twin Humanities [twin-humanities]: Twin Humanities: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - upgrade: Battle Axe [battle-axe]: Battle Axe +3/15 (Dsr) -> +2/10 (Ds3), fraction of the maximum
  - vault: Soul of a Proud Knight [soul-of-a-proud-knight]: Soul of a Proud Knight: no Ds3 equivalent in the item catalog; Michael's closest item in Ds3: soul-of-a-proud-paladin (mid soul item), not applied; kept on the master in the Ds3 vault
  - vault: Astora's Straight Sword [astoras-straight-sword]: Astora's Straight Sword: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Darkmoon Seance Ring [darkmoon-seance-ring]: Darkmoon Seance Ring: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Green Titanite Shard [green-titanite-shard]: Green Titanite Shard: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Mask of the Mother [mask-of-the-mother]: Mask of the Mother: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - equipment: Mask of the Mother [mask-of-the-mother]: Head: Mask of the Mother is in the Ds3 vault; slot left empty
Needs in-game check (2):
  - Hollow Soldier Shield: Bonfire Collection weapon row 56390000 (load Ds3 with the mod)
  - Ds3: the title screen's Continue loads slot 2 (MakeLastPlayed)
Notes (1):
  - Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.

Dry run: nothing was written. The writer's checks run only on a real write.

dsc self-check (2 of 2 pass):
  PASS  source save not modified: data/saves/DRAKS0005.sl2 SHA-256 48b28c5caabaac3e
  PASS  --to not modified: data/saves/BonfireCollection.sl2 SHA-256 87828fcda7f2fd77
(exit 0)
```

</details>

<details><summary><code>05-migrate-ds3bc</code>: migrate DSR slot 4 -> BonfireCollection slot 2 (mod rows allowed), --last-played</summary>

```text
$ dsc migrate data/saves/DRAKS0005.sl2 --slot 4 --to data/saves/BonfireCollection.sl2 --target-slot 2 --last-played --out scratch/cli/mikebtc-ds3bc.sl2
From:   DSR slot 4 of data/saves/DRAKS0005.sl2: 'MIKEBTC', Warrior SL 25, played 6:14:08 (imported now)
To:     DS3 slot 2 of data/saves/BonfireCollection.sl2: 'MP', Knight SL 9, played 0:06:37 (this character is written over)
Mod items: allowed (Michael's mods are required); last-played: mark this slot

Plan for DS3 slot 2:
  name     MIKEBTC (was 'MP')
  stats    SL 30: VGR 22 ATN 10 END 12 VIT 15 STR 20 DEX 15 INT 9 FTH 9 LCK 7
           (was SL 9: VGR 12 ATN 10 END 11 VIT 15 STR 13 DEX 12 INT 9 FTH 9 LCK 7)
  souls    0 (was 0)
  items    44 held after the write: 39 from the master, 5 of the slot's own kept; 16 master item(s) vaulted; 6 of the slot's shared item(s) displaced to the vault
  equipped R Battle Axe +2 / - / -; L Dragon Crest Shield / - / -
           head -, chest -, hands Leather Gloves, legs Leather Boots
           rings Havel's Ring / Blue Tearstone Ring / - / -

Written from the master (39):
  Standard Helm  [Armor 74500000]
  Hard Leather Armor  [Armor 74501000]
  Hard Leather Gauntlets  [Armor 74502000]
  Hard Leather Boots  [Armor 74503000]
  Long Sword  [Weapon 2010000]
  Titanite Shard  [Goods 1000]
  Ring of Sacrifice  [Ring 20210]
  Wooden Shield  [Weapon 20110000]
  Knight Shield  [Weapon 21040000]
  Partizan  [Weapon 9030000]
  Titanite Chunk x3  [Goods 1002]
  Blue Tearstone Ring  [Ring 20180]
  Havel's Ring  [Ring 20020]
  Twinkling Titanite x4  [Goods 1030]
  Hollow Soldier Shield  [Weapon 56390000]
  White Sign Soapstone  [Goods 100]
  Claymore  [Weapon 6020000]
  Halberd  [Weapon 10030000]
  Sunlight Medal x2  [Goods 375]
  Purple Moss Clump x3  [Goods 271]
  Bloodred Moss Clump  [Goods 270]
  Battle Axe +2  [Weapon 7010002]
  Elite Knight Helm  [Armor 72000000]
  Elite Knight Armor  [Armor 72001000]
  Elite Knight Gauntlets  [Armor 72002000]
  Elite Knight Leggings  [Armor 72003000]
  Leather Armor  [Armor 76001000]
  Leather Gloves  [Armor 76002000]
  Leather Boots  [Armor 76003000]
  Longbow  [Weapon 14060000]
  Feather Arrow x16  [Ammo 400400]
  Grass Crest Shield  [Weapon 21200000]
  Dragon Crest Shield  [Weapon 21180000]
  Large Soul of a Nameless Soldier x2  [Goods 406]
  Soul of a Nameless Soldier  [Goods 405]
  Winged Spear  [Weapon 9010000]
  Zweihander  [Weapon 6040000]
  Binoculars  [Goods 371]
  Great Scythe  [Weapon 10000000]
Kept from the slot (5; game-bound or unknown items stay exactly as they are):
  Estus Flask x3  [Goods 151]
  Darksign  [Goods 117]
  Black Separation Crystal  [Goods 103]
  Way of White Circlet  [Goods 119]
  Ashen Estus Flask  [Goods 191]
Displaced (6; the slot's own shared gear, kept in the launcher file's DS3 vault, still in the input save):
  Knight Shield  [Weapon 21040000]
  Long Sword  [Weapon 2010000]
  Knight Helm  [Armor 19500000]
  Knight Armor  [Armor 19501000]
  Knight Gauntlets  [Armor 19502000]
  Knight Leggings  [Armor 19503000]

Lossy report (19 step(s), 16 of them vaulted items; nothing is lost: what is not written stays on the master character, in its DS3 vault):
  - displaced: 6 shared item record(s) in Ds3 slot 2 that are not the master's leave the slot; they are kept on the master in the Ds3 vault (Displaced)
  - vault: Straight Sword Hilt [straight-sword-hilt]: Straight Sword Hilt: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Heater Shield [heater-shield]: Heater Shield: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Humanity [humanity]: Humanity: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Large Soul of a Lost Undead [large-soul-of-a-lost-undead]: Large Soul of a Lost Undead: no Ds3 equivalent in the item catalog; Michael's closest item in Ds3: large-soul-of-a-deserted-corpse (next soul item), not applied; kept on the master in the Ds3 vault
  - vault: Soul of the Moonlight Butterfly [soul-of-the-moonlight-butterfly]: Soul of the Moonlight Butterfly: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Hollow Warrior Helm [hollow-warrior-helm]: Hollow Warrior Helm: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Hollow Warrior Armor [hollow-warrior-armor]: Hollow Warrior Armor: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Balder Armor [balder-armor]: Balder Armor: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Gargoyle Tail Axe [gargoyle-tail-axe]: Gargoyle Tail Axe: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Gargoyle Helm [gargoyle-helm]: Gargoyle Helm: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Twin Humanities [twin-humanities]: Twin Humanities: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - upgrade: Battle Axe [battle-axe]: Battle Axe +3/15 (Dsr) -> +2/10 (Ds3), fraction of the maximum
  - vault: Soul of a Proud Knight [soul-of-a-proud-knight]: Soul of a Proud Knight: no Ds3 equivalent in the item catalog; Michael's closest item in Ds3: soul-of-a-proud-paladin (mid soul item), not applied; kept on the master in the Ds3 vault
  - vault: Astora's Straight Sword [astoras-straight-sword]: Astora's Straight Sword: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Darkmoon Seance Ring [darkmoon-seance-ring]: Darkmoon Seance Ring: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Green Titanite Shard [green-titanite-shard]: Green Titanite Shard: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Mask of the Mother [mask-of-the-mother]: Mask of the Mother: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - equipment: Mask of the Mother [mask-of-the-mother]: Head: Mask of the Mother is in the Ds3 vault; slot left empty
Needs in-game check (2):
  - Hollow Soldier Shield: Bonfire Collection weapon row 56390000 (load Ds3 with the mod)
  - Ds3: the title screen's Continue loads slot 2 (MakeLastPlayed)
Notes (1):
  - Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.

Writer (Ds3SaveWriter): OK; changed entries: USER_DATA002, USER_DATA010
  Writer self-checks (13):
    - input container: 12 entries, every MD5 and length prefix valid, every BND4 data offset checked
    - slot 2 layout anchors resolve (directory chain, gaitem walk, FACE block, gesture list); version 0x62
    - inventory validates: 16 held + 0 key entries, handles match gaitem ids, index = 0x80 + position, 22 equip slots and 10 quick slots agree with the inventory and the second id copy
    - 26 new gaitem entr(ies) at free table positions 217, 218, 219, 220, 221, 222, 223, 224, 225, 226, 227, 228, 229, 230, 231, 232, 233, 234, 235, 236, 237, 238, 239, 240, 241, 242 (after the highest position in use, as er-save-manager allocates)
    - MakeLastPlayed: USER_DATA010 +0xFE8 (last loaded slot) 0 -> 2
    - raw file: same length (9307472 bytes); every byte outside USER_DATA002, USER_DATA010 identical to the input; edited entries keep their offset, size and IV
    - output container: every MD5 valid; 10 untouched entr(ies) decrypt byte-identical; 2 edited entr(ies) decrypt to exactly the edited plaintext
    - slot diff: 882 byte(s) written in place, 1352 byte(s) inserted (gaitem growth; the same number of stale bytes dropped from after the last section at 0x724C2); every other byte identical to the input
    - USER_DATA010 diff: 62 byte(s) changed, all inside summary entry 2 or the last-loaded-slot field
    - counters: held count 53 (entries + 2, as before), key count 0, last index 0xB6
    - load-screen summary 2: name 'MIKEBTC', level 30, play time 397 s, soul memory 3152 and the 22 equip ids agree with the slot
    - MakeLastPlayed: re-read USER_DATA010 +0xFE8 = 2
    - re-read with Ds3SaveReader: 5 planned field group(s) match
  Writer warnings (7):
    - Estus quantity is the charges left until the next rest, not the flask's capacity (odd id = holds charges, even = empty): 2 item(s): Items[0] (Goods 151); Items[4] (Goods 191)
    - durability unknown (no Durability table given, no gaitem of the same row in this file), wrote 1; resting at a bonfire should repair it (needs in-game check): 22 item(s): Standard Helm (0x1470C7A0); Hard Leather Armor (0x1470CB88); Hard Leather Gauntlets (0x1470CF70); Hard Leather Boots (0x1470D358); Wooden Shield (0x0132DAB0); Partizan (0x0089C970); Hollow Soldier Shield (0x035C7170); Claymore (0x005BDBA0); ... 14 more
    - inventory sort key unknown (no entry of the same row in this file, no SortIds table), wrote 0; expected to change only where the menu lists the item (needs in-game check): 35 item(s): Standard Helm (0x1470C7A0); Hard Leather Armor (0x1470CB88); Hard Leather Gauntlets (0x1470CF70); Hard Leather Boots (0x1470D358); Ring of Sacrifice (0x20004EF2); Wooden Shield (0x0132DAB0); Partizan (0x0089C970); Titanite Chunk (0x400003EA); ... 27 more
    - a written weapon is +2 but the slot's highest-upgrade-reached byte (player block +0xA3, source er-save-manager, unverified) is 0; it is left as is (it only affects weapon-level matchmaking online)
    - HP/FP/stamina current and max fields were not recomputed for the new stats; the game is expected to recompute them from the attributes on load (inferred; needs in-game check)
    - soul memory (3152) was not raised for the higher soul level; it only affects matchmaking
    - MakeLastPlayed: the last-loaded-slot field has one source (er-save-manager) and is consistent with both real saves; that the title screen's Continue loads it needs an in-game check

dsc self-check (13 of 13 pass):
  PASS  container (independent BND4 walk): same length, every MD5 valid, only the expected entries differ: 12 entries, changed: USER_DATA002, USER_DATA010
  PASS  re-read the written slot: slot 2 'MIKEBTC' SL 30
  PASS  name: planned 'MIKEBTC', read 'MIKEBTC'
  PASS  stats (native order): planned [22 10 12 15 20 15 9 9 7], read [22 10 12 15 20 15 9 9 7]
  PASS  soul level: planned 30, read 30
  PASS  souls: planned 0, read 0
  PASS  held inventory equals the plan (category, id, quantity, upgrade, infusion): 44 entries
  PASS  storage box unchanged: 0 entries
  PASS  equipped hands, armor and rings: R[7010002,,] L[21180000,,] H C A76002000 G76003000 Rings[20020,20180,,]
  PASS  every other slot reads exactly as before: 2 other character(s)
  PASS  source save not modified: data/saves/DRAKS0005.sl2 SHA-256 48b28c5caabaac3e
  PASS  --to not modified: data/saves/BonfireCollection.sl2 SHA-256 87828fcda7f2fd77
  PASS  launcher file re-read: format, version and structure valid, content identical: scratch/cli/mikebtc-ds3bc.launcher.json (55 items, revision 1)

Wrote scratch/cli/mikebtc-ds3bc.sl2
Wrote scratch/cli/mikebtc-ds3bc.launcher.json (the launcher character as it is in mikebtc-ds3bc.sl2; use it from now on only if you use that save)
(exit 0)
```

</details>

<details><summary><code>06-migrate-ds2</code>: migrate DSR slot 4 -> DS2 slot 3, --last-played</summary>

```text
$ dsc migrate data/saves/DRAKS0005.sl2 --slot 4 --to data/saves/DS2SOFS0000.sl2 --target-slot 3 --last-played --out scratch/cli/mikebtc-ds2.sl2
From:   DSR slot 4 of data/saves/DRAKS0005.sl2: 'MIKEBTC', Warrior SL 25, played 6:14:08 (imported now)
To:     DS2 slot 3 of data/saves/DS2SOFS0000.sl2: 'test', Sorcerer SL 11, played 0:10:55 (this character is written over)
Mod items: allowed (Michael's mods are required); last-played: mark this slot

Plan for DS2 slot 3:
  name     MIKEBTC (was 'test')
  stats    SL 32: VGR 15 END 7 VIT 5 ATN 12 STR 10 DEX 10 ADP 8 INT 14 FTH 4
           (was SL 11: VGR 5 END 6 VIT 5 ATN 12 STR 3 DEX 7 ADP 8 INT 14 FTH 4)
  souls    0 (was 300)
  items    44 held after the write: 32 from the master, 12 of the slot's own kept; 23 master item(s) vaulted; 12 of the slot's shared item(s) displaced to the vault
  equipped R Battle Axe +2 / - / -; L - / - / -
           head -, chest -, hands Leather Gloves, legs Leather Boots
           rings - / Blue Tearstone Ring / - / -

Written from the master (32):
  Standard Helm  [Armor 27440100]
  Hard Leather Armor  [Armor 27440101]
  Hard Leather Gauntlets  [Armor 27440102]
  Hard Leather Boots  [Armor 27440103]
  Long Sword  [Weapon 1220000]
  Titanite Shard  [Goods 60970000]
  Wooden Shield  [Weapon 11400000]
  Large Soul of a Lost Undead x3  [Goods 60640000]
  Partizan  [Weapon 2830000]
  Titanite Chunk x3  [Goods 60980000]
  Blue Tearstone Ring  [Ring 40280000]
  Twinkling Titanite x4  [Goods 61000000]
  Hollow Soldier Shield  [Weapon 11420000]
  White Sign Soapstone  [Goods 62030000]
  Claymore  [Weapon 1820000]
  Halberd  [Weapon 3220000]
  Sunlight Medal x2  [Goods 62120000]
  Battle Axe +2  [Weapon 2010000]
  Elite Knight Helm  [Armor 21060100]
  Elite Knight Armor  [Armor 21060101]
  Elite Knight Gauntlets  [Armor 21060102]
  Elite Knight Leggings  [Armor 21060103]
  Leather Armor  [Armor 21040101]
  Leather Gloves  [Armor 21040102]
  Leather Boots  [Armor 21040103]
  Longbow  [Weapon 4210000]
  Soul of a Proud Knight x4  [Goods 60670000]
  Large Soul of a Nameless Soldier x2  [Goods 60660000]
  Soul of a Nameless Soldier  [Goods 60650000]
  Winged Spear  [Weapon 2810000]
  Zweihander  [Weapon 5200000]
  Great Scythe  [Weapon 3000000]
Kept from the slot (12; game-bound or unknown items stay exactly as they are):
  Darksign  [Goods 60360000]
  Black Separation Crystal  [Goods 62160000]
  <id 60357000>  [Goods 60357000]
  <id 60358000>  [Goods 60358000]
  "Point" Gesture  [Other 63000000]
  "I won't bite" Gesture  [Other 63001000]
  "Bow" Gesture  [Other 63003000]
  "Wave" Gesture  [Other 63006000]
  "Pumped up" Gesture  [Other 63007000]
  "Warcry" Gesture  [Other 63009000]
  "Righty-ho!" Gesture  [Other 63012000]
  "No way" Gesture  [Other 63013000]
Displaced (12; the slot's own shared gear, kept in the launcher file's DS2 vault, still in the input save):
  Bone of Order  [Goods 62020000]
  Imported Hood  [Armor 21100100]
  Imported Tunic  [Armor 21100101]
  Imported Manchettes  [Armor 21100102]
  Imported Trousers  [Armor 21100103]
  Life Ring  [Ring 40010000]
  Sorcerer's Staff  [Weapon 3800000]
  Dagger  [Weapon 1000000]
  Black Hollow Mage Robe  [Armor 22180101]
  Imported Trousers  [Armor 21100103]
  Lifegem x10  [Goods 60010000]
  Soul Arrow  [Spell 31010000]

Lossy report (28 step(s), 23 of them vaulted items; nothing is lost: what is not written stays on the master character, in its DS2 vault):
  - displaced: 12 shared item record(s) in Ds2 slot 3 that are not the master's leave the slot; they are kept on the master in the Ds2 vault (Displaced)
  - vault: Straight Sword Hilt [straight-sword-hilt]: Straight Sword Hilt: only an inferred Echoes id (7212000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Heater Shield [heater-shield]: Heater Shield: only an inferred Echoes id (18450000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Humanity [humanity]: Humanity: no Ds2 equivalent in the item catalog; Michael's closest item in Ds2: human-effigy ('Humanity' -> 'Human Effigy' (Michael's Echoes system mapping)), not applied; kept on the master in the Ds2 vault
  - vault: Ring of Sacrifice [ring-of-sacrifice]: Ring of Sacrifice: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Knight Shield [knight-shield]: Knight Shield: only an inferred Echoes id (18451000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Soul of the Moonlight Butterfly [soul-of-the-moonlight-butterfly]: Soul of the Moonlight Butterfly: only an inferred Echoes id (52705000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Hollow Warrior Helm [hollow-warrior-helm]: Hollow Warrior Helm: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Hollow Warrior Armor [hollow-warrior-armor]: Hollow Warrior Armor: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Havel's Ring [havels-ring]: Havel's Ring: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Balder Armor [balder-armor]: Balder Armor: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Gargoyle Tail Axe [gargoyle-tail-axe]: Gargoyle Tail Axe: only an inferred Echoes id (7705000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Gargoyle Helm [gargoyle-helm]: Gargoyle Helm: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Twin Humanities [twin-humanities]: Twin Humanities: no Ds2 equivalent in the item catalog; Michael's closest item in Ds2: human-effigy ('Twin Humanities' -> 'Human Effigy' (Michael's Echoes system mapping)), not applied; kept on the master in the Ds2 vault
  - vault: Purple Moss Clump [purple-moss-clump]: Purple Moss Clump: only an inferred Echoes id (52271000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Bloodred Moss Clump [bloodred-moss-clump]: Bloodred Moss Clump: only an inferred Echoes id (52270000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - upgrade: Battle Axe [battle-axe]: Battle Axe +3/15 (Dsr) -> +2/10 (Ds2), fraction of the maximum
  - vault: Feather Arrow [feather-arrow]: Feather Arrow: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Grass Crest Shield [grass-crest-shield]: Grass Crest Shield: only an inferred Echoes id (18453000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Astora's Straight Sword [astoras-straight-sword]: Astora's Straight Sword: only an inferred Echoes id (7209000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Dragon Crest Shield [dragon-crest-shield]: Dragon Crest Shield: only an inferred Echoes id (18457000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Binoculars [binoculars-goods]: Binoculars: only an inferred Echoes id (52371000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Darkmoon Seance Ring [darkmoon-seance-ring]: Darkmoon Seance Ring: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Green Titanite Shard [green-titanite-shard]: Green Titanite Shard: no Ds2 equivalent in the item catalog; Michael's closest item in Ds2: large-titanite-shard ('Green Titanite Shard' -> 'Large Titanite Shard' (Michael's Echoes system mapping)), not applied; kept on the master in the Ds2 vault
  - vault: Mask of the Mother [mask-of-the-mother]: Mask of the Mother: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - equipment: Dragon Crest Shield [dragon-crest-shield]: L1: Dragon Crest Shield is in the Ds2 vault; slot left empty
  - equipment: Havel's Ring [havels-ring]: Ring 1: Havel's Ring is in the Ds2 vault; slot left empty
  - equipment: Mask of the Mother [mask-of-the-mother]: Head: Mask of the Mother is in the Ds2 vault; slot left empty
Needs in-game check (2):
  - Battle Axe: DS2 maximum +10 is inferred
  - Ds2: the title screen's Continue loads slot 3 (MakeLastPlayed)
Notes (1):
  - Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.

Writer (Ds2SaveWriter): OK; changed entries: USER_DATA003, USER_DATA000, USER_DATA022
  Writer self-checks (9):
    - input: BND4 with 23 entries, every MD5 matches, every blob found exactly once
    - input inventory validates: 16 main + 8 key records, all 42 equip index entries and 8 gesture shortcuts point at matching records
    - inventory rebuilt: 36 main + 8 key records (12 kept from the slot, 32 new, 12 removed, 0 gestures kept)
    - USER_DATA022: summary equip-id copy (record - 0xB0) mirrored the character before; updated to the new equipment
    - edited plaintexts change only allowed byte ranges (USER_DATA003, USER_DATA000, USER_DATA022)
    - raw file: same length; every byte outside the 3 re-encrypted entries is identical
    - re-read container: every MD5 valid; 20 untouched entries byte-identical (encrypted and decrypted); 3 edited entries decrypt to exactly the built plaintext and keep their IV
    - re-read inventory: exactly the planned 44 items (+0 kept gestures); equip index table and gesture shortcuts validate; every planned slot holds the planned record
    - re-read with Ds2SaveReader: every planned field matches; the other 9 slots read exactly as before
  Writer warnings (24):
    - weapon stat requirements, two-handing and equip load are not checked by the writer (the game applies them)
    - Items[16] (Weapon 1220000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[18] (Weapon 11400000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[20] (Weapon 2830000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[22] (Ring 40280000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[24] (Weapon 11420000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[26] (Weapon 1820000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[27] (Weapon 3220000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[29] (Weapon 2010000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[30] (Armor 21060100): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[31] (Armor 21060101): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[32] (Armor 21060102): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[33] (Armor 21060103): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[34] (Armor 21040101): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[35] (Armor 21040102): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[36] (Armor 21040103): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[37] (Weapon 4210000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[41] (Weapon 2810000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[42] (Weapon 5200000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[43] (Weapon 3000000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - removed items were unequipped: Quick1 (60010000), Spell1 (31010000)
    - USER_DATA000: summary equip ids (record - 0xB0) did not mirror the character before the write; left unchanged (the title-screen preview may show other gear until the game saves)
    - MakeLastPlayed: wrote 2 (0-based slot index) to USER_DATA000+0x370 and USER_DATA022+0x24 (was 1). Location inferred from two saves, no source: needs an in-game check that Continue loads slot 3
    - Needs an in-game check: load this slot in DS2 SotFS (with Michael's mods when mod ids were written) and compare the menu with the plan; see docs/research/write-ds2.md.

dsc self-check (13 of 13 pass):
  PASS  container (independent BND4 walk): same length, every MD5 valid, only the expected entries differ: 23 entries, changed: USER_DATA000, USER_DATA003, USER_DATA022
  PASS  re-read the written slot: slot 3 'MIKEBTC' SL 32
  PASS  name: planned 'MIKEBTC', read 'MIKEBTC'
  PASS  stats (native order): planned [15 7 5 12 10 10 8 14 4], read [15 7 5 12 10 10 8 14 4]
  PASS  soul level: planned 32, read 32
  PASS  souls: planned 0, read 0
  PASS  held inventory equals the plan (category, id, quantity, upgrade, infusion): 44 entries
  PASS  storage box unchanged: 0 entries
  PASS  equipped hands, armor and rings: R[2010000,,] L[,,] H C A21040102 G21040103 Rings[,40280000,,]
  PASS  every other slot reads exactly as before: 3 other character(s)
  PASS  source save not modified: data/saves/DRAKS0005.sl2 SHA-256 48b28c5caabaac3e
  PASS  --to not modified: data/saves/DS2SOFS0000.sl2 SHA-256 8a8ad45d6164fd9c
  PASS  launcher file re-read: format, version and structure valid, content identical: scratch/cli/mikebtc-ds2.launcher.json (55 items, revision 1)

Wrote scratch/cli/mikebtc-ds2.sl2
Wrote scratch/cli/mikebtc-ds2.launcher.json (the launcher character as it is in mikebtc-ds2.sl2; use it from now on only if you use that save)
(exit 0)
```

</details>

<details><summary><code>07-migrate-character</code>: migrate --character: DS3 output slot 2 (read back) -> DS2 slot 3</summary>

```text
$ dsc migrate scratch/cli/mikebtc-ds3.sl2 --slot 2 --character scratch/cli/mikebtc-ds3.launcher.json --to data/saves/DS2SOFS0000.sl2 --target-slot 3 --out scratch/cli/mikebtc-ds3-ds2.sl2
Read back DS3 slot 2: no changes since the launcher last wrote or read it

From:   launcher file scratch/cli/mikebtc-ds3.launcher.json ('MIKEBTC', revision 1), read back from DS3 slot 2 of scratch/cli/mikebtc-ds3.sl2
To:     DS2 slot 3 of data/saves/DS2SOFS0000.sl2: 'test', Sorcerer SL 11, played 0:10:55 (this character is written over)
Mod items: allowed (Michael's mods are required); last-played: leave as is

Plan for DS2 slot 3:
  name     MIKEBTC (was 'test')
  stats    SL 32: VGR 15 END 7 VIT 5 ATN 12 STR 10 DEX 10 ADP 8 INT 14 FTH 4
           (was SL 11: VGR 5 END 6 VIT 5 ATN 12 STR 3 DEX 7 ADP 8 INT 14 FTH 4)
  souls    0 (was 300)
  items    44 held after the write: 32 from the master, 12 of the slot's own kept; 23 master item(s) vaulted; 12 of the slot's shared item(s) displaced to the vault
  equipped R Battle Axe +2 / - / -; L - / - / -
           head -, chest -, hands Leather Gloves, legs Leather Boots
           rings - / Blue Tearstone Ring / - / -

Written from the master (32):
  Standard Helm  [Armor 27440100]
  Hard Leather Armor  [Armor 27440101]
  Hard Leather Gauntlets  [Armor 27440102]
  Hard Leather Boots  [Armor 27440103]
  Long Sword  [Weapon 1220000]
  Titanite Shard  [Goods 60970000]
  Wooden Shield  [Weapon 11400000]
  Large Soul of a Lost Undead x3  [Goods 60640000]
  Partizan  [Weapon 2830000]
  Titanite Chunk x3  [Goods 60980000]
  Blue Tearstone Ring  [Ring 40280000]
  Twinkling Titanite x4  [Goods 61000000]
  Hollow Soldier Shield  [Weapon 11420000]
  White Sign Soapstone  [Goods 62030000]
  Claymore  [Weapon 1820000]
  Halberd  [Weapon 3220000]
  Sunlight Medal x2  [Goods 62120000]
  Battle Axe +2  [Weapon 2010000]
  Elite Knight Helm  [Armor 21060100]
  Elite Knight Armor  [Armor 21060101]
  Elite Knight Gauntlets  [Armor 21060102]
  Elite Knight Leggings  [Armor 21060103]
  Leather Armor  [Armor 21040101]
  Leather Gloves  [Armor 21040102]
  Leather Boots  [Armor 21040103]
  Longbow  [Weapon 4210000]
  Soul of a Proud Knight x4  [Goods 60670000]
  Large Soul of a Nameless Soldier x2  [Goods 60660000]
  Soul of a Nameless Soldier  [Goods 60650000]
  Winged Spear  [Weapon 2810000]
  Zweihander  [Weapon 5200000]
  Great Scythe  [Weapon 3000000]
Kept from the slot (12; game-bound or unknown items stay exactly as they are):
  Darksign  [Goods 60360000]
  Black Separation Crystal  [Goods 62160000]
  <id 60357000>  [Goods 60357000]
  <id 60358000>  [Goods 60358000]
  "Point" Gesture  [Other 63000000]
  "I won't bite" Gesture  [Other 63001000]
  "Bow" Gesture  [Other 63003000]
  "Wave" Gesture  [Other 63006000]
  "Pumped up" Gesture  [Other 63007000]
  "Warcry" Gesture  [Other 63009000]
  "Righty-ho!" Gesture  [Other 63012000]
  "No way" Gesture  [Other 63013000]
Displaced (12; the slot's own shared gear, kept in the launcher file's DS2 vault, still in the input save):
  Bone of Order  [Goods 62020000]
  Imported Hood  [Armor 21100100]
  Imported Tunic  [Armor 21100101]
  Imported Manchettes  [Armor 21100102]
  Imported Trousers  [Armor 21100103]
  Life Ring  [Ring 40010000]
  Sorcerer's Staff  [Weapon 3800000]
  Dagger  [Weapon 1000000]
  Black Hollow Mage Robe  [Armor 22180101]
  Imported Trousers  [Armor 21100103]
  Lifegem x10  [Goods 60010000]
  Soul Arrow  [Spell 31010000]

Lossy report (28 step(s), 23 of them vaulted items; nothing is lost: what is not written stays on the master character, in its DS2 vault):
  - displaced: 12 shared item record(s) in Ds2 slot 3 that are not the master's leave the slot; they are kept on the master in the Ds2 vault (Displaced)
  - vault: Straight Sword Hilt [straight-sword-hilt]: Straight Sword Hilt: only an inferred Echoes id (7212000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Heater Shield [heater-shield]: Heater Shield: only an inferred Echoes id (18450000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Humanity [humanity]: Humanity: no Ds2 equivalent in the item catalog; Michael's closest item in Ds2: human-effigy ('Humanity' -> 'Human Effigy' (Michael's Echoes system mapping)), not applied; kept on the master in the Ds2 vault
  - vault: Ring of Sacrifice [ring-of-sacrifice]: Ring of Sacrifice: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Knight Shield [knight-shield]: Knight Shield: only an inferred Echoes id (18451000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Soul of the Moonlight Butterfly [soul-of-the-moonlight-butterfly]: Soul of the Moonlight Butterfly: only an inferred Echoes id (52705000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Hollow Warrior Helm [hollow-warrior-helm]: Hollow Warrior Helm: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Hollow Warrior Armor [hollow-warrior-armor]: Hollow Warrior Armor: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Havel's Ring [havels-ring]: Havel's Ring: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Balder Armor [balder-armor]: Balder Armor: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Gargoyle Tail Axe [gargoyle-tail-axe]: Gargoyle Tail Axe: only an inferred Echoes id (7705000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Gargoyle Helm [gargoyle-helm]: Gargoyle Helm: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Twin Humanities [twin-humanities]: Twin Humanities: no Ds2 equivalent in the item catalog; Michael's closest item in Ds2: human-effigy ('Twin Humanities' -> 'Human Effigy' (Michael's Echoes system mapping)), not applied; kept on the master in the Ds2 vault
  - vault: Purple Moss Clump [purple-moss-clump]: Purple Moss Clump: only an inferred Echoes id (52271000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Bloodred Moss Clump [bloodred-moss-clump]: Bloodred Moss Clump: only an inferred Echoes id (52270000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - upgrade: Battle Axe [battle-axe]: Battle Axe +3/15 (Dsr) -> +2/10 (Ds2), fraction of the maximum
  - vault: Feather Arrow [feather-arrow]: Feather Arrow: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Grass Crest Shield [grass-crest-shield]: Grass Crest Shield: only an inferred Echoes id (18453000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Astora's Straight Sword [astoras-straight-sword]: Astora's Straight Sword: only an inferred Echoes id (7209000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Dragon Crest Shield [dragon-crest-shield]: Dragon Crest Shield: only an inferred Echoes id (18457000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Binoculars [binoculars-goods]: Binoculars: only an inferred Echoes id (52371000) exists in Ds2; not written (WriteInferredModIds is off); kept on the master in the Ds2 vault
  - vault: Darkmoon Seance Ring [darkmoon-seance-ring]: Darkmoon Seance Ring: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - vault: Green Titanite Shard [green-titanite-shard]: Green Titanite Shard: no Ds2 equivalent in the item catalog; Michael's closest item in Ds2: large-titanite-shard ('Green Titanite Shard' -> 'Large Titanite Shard' (Michael's Echoes system mapping)), not applied; kept on the master in the Ds2 vault
  - vault: Mask of the Mother [mask-of-the-mother]: Mask of the Mother: no Ds2 equivalent in the item catalog; kept on the master in the Ds2 vault
  - equipment: Dragon Crest Shield [dragon-crest-shield]: L1: Dragon Crest Shield is in the Ds2 vault; slot left empty
  - equipment: Havel's Ring [havels-ring]: Ring 1: Havel's Ring is in the Ds2 vault; slot left empty
  - equipment: Mask of the Mother [mask-of-the-mother]: Head: Mask of the Mother is in the Ds2 vault; slot left empty
Needs in-game check (1):
  - Battle Axe: DS2 maximum +10 is inferred
Notes (1):
  - Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.

Writer (Ds2SaveWriter): OK; changed entries: USER_DATA003, USER_DATA000, USER_DATA022
  Writer self-checks (9):
    - input: BND4 with 23 entries, every MD5 matches, every blob found exactly once
    - input inventory validates: 16 main + 8 key records, all 42 equip index entries and 8 gesture shortcuts point at matching records
    - inventory rebuilt: 36 main + 8 key records (12 kept from the slot, 32 new, 12 removed, 0 gestures kept)
    - USER_DATA022: summary equip-id copy (record - 0xB0) mirrored the character before; updated to the new equipment
    - edited plaintexts change only allowed byte ranges (USER_DATA003, USER_DATA000, USER_DATA022)
    - raw file: same length; every byte outside the 3 re-encrypted entries is identical
    - re-read container: every MD5 valid; 20 untouched entries byte-identical (encrypted and decrypted); 3 edited entries decrypt to exactly the built plaintext and keep their IV
    - re-read inventory: exactly the planned 44 items (+0 kept gestures); equip index table and gesture shortcuts validate; every planned slot holds the planned record
    - re-read with Ds2SaveReader: every planned field matches; the other 9 slots read exactly as before
  Writer warnings (23):
    - weapon stat requirements, two-handing and equip load are not checked by the writer (the game applies them)
    - Items[16] (Weapon 1220000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[18] (Weapon 11400000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[20] (Weapon 2830000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[22] (Ring 40280000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[24] (Weapon 11420000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[26] (Weapon 1820000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[27] (Weapon 3220000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[29] (Weapon 2010000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[30] (Armor 21060100): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[31] (Armor 21060101): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[32] (Armor 21060102): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[33] (Armor 21060103): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[34] (Armor 21040101): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[35] (Armor 21040102): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[36] (Armor 21040103): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[37] (Weapon 4210000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[41] (Weapon 2810000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[42] (Weapon 5200000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - Items[43] (Weapon 3000000): durability 30 is a placeholder (no record of this id in the file); rest at a bonfire to restore it
    - removed items were unequipped: Quick1 (60010000), Spell1 (31010000)
    - USER_DATA000: summary equip ids (record - 0xB0) did not mirror the character before the write; left unchanged (the title-screen preview may show other gear until the game saves)
    - Needs an in-game check: load this slot in DS2 SotFS (with Michael's mods when mod ids were written) and compare the menu with the plan; see docs/research/write-ds2.md.

dsc self-check (14 of 14 pass):
  PASS  container (independent BND4 walk): same length, every MD5 valid, only the expected entries differ: 23 entries, changed: USER_DATA000, USER_DATA003, USER_DATA022
  PASS  re-read the written slot: slot 3 'MIKEBTC' SL 32
  PASS  name: planned 'MIKEBTC', read 'MIKEBTC'
  PASS  stats (native order): planned [15 7 5 12 10 10 8 14 4], read [15 7 5 12 10 10 8 14 4]
  PASS  soul level: planned 32, read 32
  PASS  souls: planned 0, read 0
  PASS  held inventory equals the plan (category, id, quantity, upgrade, infusion): 44 entries
  PASS  storage box unchanged: 0 entries
  PASS  equipped hands, armor and rings: R[2010000,,] L[,,] H C A21040102 G21040103 Rings[,40280000,,]
  PASS  every other slot reads exactly as before: 3 other character(s)
  PASS  source save not modified: scratch/cli/mikebtc-ds3.sl2 SHA-256 6f1e2f5765088f68
  PASS  --character not modified: scratch/cli/mikebtc-ds3.launcher.json SHA-256 fcfe81c130fcab1b
  PASS  --to not modified: data/saves/DS2SOFS0000.sl2 SHA-256 8a8ad45d6164fd9c
  PASS  launcher file re-read: format, version and structure valid, content identical: scratch/cli/mikebtc-ds3-ds2.launcher.json (55 items, revision 1)

Wrote scratch/cli/mikebtc-ds3-ds2.sl2
Wrote scratch/cli/mikebtc-ds3-ds2.launcher.json (the launcher character as it is in mikebtc-ds3-ds2.sl2; use it from now on only if you use that save)
(exit 0)
```

</details>

<details><summary><code>08-write-home</code>: write the chained launcher file home into DSR slot 4</summary>

```text
$ dsc write scratch/cli/mikebtc-ds3-ds2.launcher.json --to data/saves/DRAKS0005.sl2 --target-slot 4 --out scratch/cli/mikebtc-home.sl2
From:   launcher file scratch/cli/mikebtc-ds3-ds2.launcher.json ('MIKEBTC', revision 1)
To:     DSR slot 4 of data/saves/DRAKS0005.sl2: 'MIKEBTC', Warrior SL 25, played 6:14:08 (this character is written over)
Mod items: allowed (Michael's mods are required); last-played: leave as is

Plan for DSR slot 4:
  name     MIKEBTC (was 'MIKEBTC')
  stats    SL 25: VIT 21 ATN 8 END 13 STR 20 DEX 16 RES 11 INT 9 FTH 9
           (was SL 25: VIT 21 ATN 8 END 13 STR 20 DEX 16 RES 11 INT 9 FTH 9)
  souls    0 (was 0)
  items    68 held after the write: 55 from the master, 13 of the slot's own kept; 0 master item(s) vaulted; 0 of the slot's shared item(s) displaced to the vault
  equipped R Battle Axe +3 / -; L Dragon Crest Shield / -
           head Mask of the Mother, chest -, hands Leather Gloves, legs Leather Boots
           rings Havel's Ring / Blue Tearstone Ring

Written from the master (55):
  Straight Sword Hilt  [Weapon 212000]
  Standard Helm  [Armor 210000]
  Hard Leather Armor  [Armor 211000]
  Hard Leather Gauntlets  [Armor 212000]
  Hard Leather Boots  [Armor 213000]
  Heater Shield  [Weapon 1450000]
  Long Sword  [Weapon 201000]
  Humanity x4  [Goods 500]
  Titanite Shard  [Goods 1000]
  Ring of Sacrifice  [Ring 126]
  Wooden Shield  [Weapon 1401000]
  Large Soul of a Lost Undead x3  [Goods 401]
  Knight Shield  [Weapon 1451000]
  Soul of the Moonlight Butterfly  [Goods 705]
  Partizan  [Weapon 1002000]
  Hollow Warrior Helm  [Armor 520000]
  Hollow Warrior Armor  [Armor 521000]
  Titanite Chunk x3  [Goods 1030]
  Blue Tearstone Ring  [Ring 147]
  Havel's Ring  [Ring 100]
  Twinkling Titanite x4  [Goods 1130]
  Hollow Soldier Shield  [Weapon 1454000]
  White Sign Soapstone  [Goods 100]
  Claymore  [Weapon 301000]
  Balder Armor  [Armor 511000]
  Halberd  [Weapon 1100000]
  Gargoyle Tail Axe  [Weapon 705000]
  Gargoyle Helm  [Armor 630000]
  Twin Humanities  [Goods 501]
  Sunlight Medal x2  [Goods 375]
  Purple Moss Clump x3  [Goods 271]
  Bloodred Moss Clump  [Goods 270]
  Battle Axe +3  [Weapon 701000]
  Elite Knight Helm  [Armor 350000]
  Elite Knight Armor  [Armor 351000]
  Elite Knight Gauntlets  [Armor 352000]
  Elite Knight Leggings  [Armor 353000]
  Leather Armor  [Armor 241000]
  Leather Gloves  [Armor 242000]
  Leather Boots  [Armor 243000]
  Longbow  [Weapon 1201000]
  Feather Arrow x16  [Ammo 2002000]
  Grass Crest Shield  [Weapon 1453000]
  Soul of a Proud Knight x4  [Goods 404]
  Astora's Straight Sword  [Weapon 209000]
  Dragon Crest Shield  [Weapon 1457000]
  Large Soul of a Nameless Soldier x2  [Goods 403]
  Soul of a Nameless Soldier  [Goods 402]
  Winged Spear  [Weapon 1001000]
  Zweihander  [Weapon 350000]
  Binoculars  [Goods 371]
  Darkmoon Seance Ring  [Ring 149]
  Great Scythe  [Weapon 1150000]
  Green Titanite Shard  [Goods 1020]
  Mask of the Mother  [Armor 600000]
Kept from the slot (13; game-bound or unknown items stay exactly as they are):
  Master Key  [Goods 2100]
  Dungeon Cell Key  [Goods 2010]
  Undead Asylum F2 East Key  [Goods 2012]
  Big Pilgrim's Key  [Goods 2011]
  Mystery Key  [Goods 2017]
  Watchtower Basement Key  [Goods 2019]
  Key to New Londo Ruins  [Goods 2008]
  Rite of Kindling  [Goods 2607]
  Weapon Smithbox  [Goods 2600]
  Black Separation Crystal  [Goods 103]
  Darksign  [Goods 117]
  Estus Flask - Drained x5  [Goods 201]
  Eye of Death x3  [Goods 109]

Lossy report (0 step(s), 0 of them vaulted items; nothing is lost: what is not written stays on the master character, in its DSR vault):
  none
Notes (2):
  - Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.
  - DSR class table and soft caps are wiki values; not verified against a DSR save or params.

Writer (DsrSaveWriter): OK; changed entries: none
  Writer self-checks (9):
    - input container: 11 entries, every MD5 and length prefix valid; BND4 entry table matches SoulsFormats' reading byte for byte
    - slot 4 "MIKEBTC": character block at the fixed offsets (anchor +0x207), inventory at +0x360, name copies agree, menu record +0x574 agrees (name, SL 25, souls earned 77246)
    - inventory validates: 9 key + 66 other records match the counters, high-water 130 >= 130, every key item in 0-63 and none above, every order field ends in its index, all 19 equipment slots point at matching records, the quick-item index copy agrees; 0 of 12 attunement-candidate entries in use
    - inventory plan: 68 items -> 68 kept on their record (0 reinforced), 0 new, 0 new placeholders, 0 removed; counters 9 key / 66 other, high-water 130
    - edit log: 0 bytes changed in USER_DATA003 (), 0 in USER_DATA010 (); every changed byte lies inside a recorded write; no byte moved
    - raw file: same length; every byte outside (no entry) identical; changed entries keep offset, size and IV
    - output container: every MD5 and length prefix valid; 11 untouched entries decrypt byte-identical to the input; 0 edited entries decrypt to exactly the built plaintext
    - re-read with DsrSaveReader: name, stats, soul level, souls, play time, deaths, bosses, inventory (68 items), R1/R2, L1/L2, armour, rings, record placement, counters, high-water, equipment pointers, quick-item copy, menu record name, menu record SL, menu record souls earned, last-played byte (unchanged), other characters (slot:name:SL:play time) as planned; no new reader warning; menu record in sync
    - no field differs from the input: the output is byte-identical to the input

dsc self-check (13 of 13 pass):
  PASS  container (independent BND4 walk): same length, every MD5 valid, only the expected entries differ: 11 entries, changed: none (byte-identical)
  PASS  re-read the written slot: slot 4 'MIKEBTC' SL 25
  PASS  name: planned 'MIKEBTC', read 'MIKEBTC'
  PASS  stats (native order): planned [21 8 13 20 16 11 9 9], read [21 8 13 20 16 11 9 9]
  PASS  soul level: planned 25, read 25
  PASS  souls: planned 0, read 0
  PASS  held inventory equals the plan (category, id, quantity, upgrade, infusion): 68 entries
  PASS  storage box unchanged: 0 entries
  PASS  equipped hands, armor and rings: R[701000,] L[1457000,] H600000 C A242000 G243000 Rings[100,147]
  PASS  every other slot reads exactly as before: 4 other character(s)
  PASS  launcher file not modified: scratch/cli/mikebtc-ds3-ds2.launcher.json SHA-256 f0295a2502407098
  PASS  --to not modified: data/saves/DRAKS0005.sl2 SHA-256 48b28c5caabaac3e
  PASS  launcher file re-read: format, version and structure valid, content identical: scratch/cli/mikebtc-home.launcher.json (55 items, revision 1)

Wrote scratch/cli/mikebtc-home.sl2
Wrote scratch/cli/mikebtc-home.launcher.json (the launcher character as it is in mikebtc-home.sl2; use it from now on only if you use that save)
(exit 0)
```

</details>

<details><summary><code>09-migrate-ds3-to-dsr</code>: migrate DS3 slot 1 (MWP) -> DSR slot 5, --last-played</summary>

```text
$ dsc migrate data/saves/DS30000.sl2 --slot 1 --to data/saves/DRAKS0005.sl2 --target-slot 5 --last-played --out scratch/cli/mwp-dsr.sl2
From:   DS3 slot 1 of data/saves/DS30000.sl2: 'MWP', Warrior SL 17, played 4:31:43 (imported now)
To:     DSR slot 5 of data/saves/DRAKS0005.sl2: 'HAVAL', Warrior SL 4, played 0:00:11 (this character is written over)
Mod items: allowed (Michael's mods are required); last-played: mark this slot

Plan for DSR slot 5:
  name     MWP (was 'HAVAL')
  stats    SL 14: VIT 15 ATN 8 END 12 STR 17 DEX 14 RES 12 INT 9 FTH 9
           (was SL 4: VIT 11 ATN 8 END 12 STR 13 DEX 13 RES 11 INT 9 FTH 9)
  souls    0 (was 0)
  items    13 held after the write: 10 from the master, 3 of the slot's own kept; 21 master item(s) vaulted; 5 of the slot's shared item(s) displaced to the vault
  equipped R Battle Axe / -; L - / -
           head -, chest -, hands -, legs -
           rings - / -

Written from the master (10):
  Battle Axe  [Weapon 701000]
  Broken Straight Sword  [Weapon 203000]
  Uchigatana  [Weapon 500000]
  Firebomb  [Goods 292]
  Mail Breaker  [Weapon 600000]
  Throwing Knife x8  [Goods 290]
  Titanite Shard x2  [Goods 1000]
  Broadsword  [Weapon 202000]
  Green Blossom x2  [Goods 260]
  Standard Bolt x8  [Ammo 2100000]
Kept from the slot (3; game-bound or unknown items stay exactly as they are):
  Master Key  [Goods 2100]
  Black Separation Crystal  [Goods 103]
  Darksign  [Goods 117]
Displaced (5; the slot's own shared gear, kept in the launcher file's DSR vault, still in the input save):
  Straight Sword Hilt  [Weapon 212000]
  Standard Helm  [Armor 210000]
  Hard Leather Armor  [Armor 211000]
  Hard Leather Gauntlets  [Armor 212000]
  Hard Leather Boots  [Armor 213000]

Lossy report (27 step(s), 21 of them vaulted items; nothing is lost: what is not written stays on the master character, in its DSR vault):
  - displaced: 5 shared item record(s) in Dsr slot 5 that are not the master's leave the slot; they are kept on the master in the Dsr vault (Displaced)
  - vault: Round Shield [round-shield]: Round Shield: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Northern Helm [northern-helm]: Northern Helm: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Northern Armor [northern-armor]: Northern Armor: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Northern Gloves [northern-gloves]: Northern Gloves: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Northern Trousers [northern-trousers]: Northern Trousers: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Life Ring [life-ring]: Life Ring: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Titanite Scale [titanite-scale]: Titanite Scale: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Fading Soul [fading-soul]: Fading Soul: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Master's Attire [masters-attire]: Master's Attire: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Master's Gloves [masters-gloves]: Master's Gloves: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Ember [ember]: Ember: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Soul of a Deserted Corpse [soul-of-a-deserted-corpse]: Soul of a Deserted Corpse: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Lothric Knight Sword [lothric-knight-sword]: Lothric Knight Sword: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Lothric Knight Shield [lothric-knight-shield]: Lothric Knight Shield: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Deserter Trousers [deserter-trousers]: Deserter Trousers: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Undead Hunter Charm [undead-hunter-charm]: Undead Hunter Charm: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Lothric Knight Armor [lothric-knight-armor]: Lothric Knight Armor: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Silver Eagle Kite Shield [silver-eagle-kite-shield]: Silver Eagle Kite Shield: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Lothric Knight Gauntlets [lothric-knight-gauntlets]: Lothric Knight Gauntlets: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Lothric Knight Helm [lothric-knight-helm]: Lothric Knight Helm: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - vault: Raw Gem [raw-gem]: Raw Gem: no Dsr equivalent in the item catalog; kept on the master in the Dsr vault
  - equipment: Silver Eagle Kite Shield [silver-eagle-kite-shield]: L1: Silver Eagle Kite Shield is in the Dsr vault; slot left empty
  - equipment: Life Ring [life-ring]: Ring 1: Life Ring is in the Dsr vault; slot left empty
  - equipment: Lothric Knight Helm [lothric-knight-helm]: Head: Lothric Knight Helm is in the Dsr vault; slot left empty
  - equipment: Lothric Knight Gauntlets [lothric-knight-gauntlets]: Hands: Lothric Knight Gauntlets is in the Dsr vault; slot left empty
  - equipment: Northern Trousers [northern-trousers]: Legs: Northern Trousers is in the Dsr vault; slot left empty
Needs in-game check (1):
  - Dsr: the title screen's Continue loads slot 5 (MakeLastPlayed)
Notes (2):
  - Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.
  - DSR class table and soft caps are wiki values; not verified against a DSR save or params.

Writer (DsrSaveWriter): OK; changed entries: USER_DATA004, USER_DATA010
  Writer self-checks (9):
    - input container: 11 entries, every MD5 and length prefix valid; BND4 entry table matches SoulsFormats' reading byte for byte
    - slot 5 "HAVAL": character block at the fixed offsets (anchor +0x207), inventory at +0x360, name copies agree, menu record +0x704 agrees (name, SL 4, souls earned 0)
    - inventory validates: 1 key + 10 other records match the counters, high-water 76 >= 73, every key item in 0-63 and none above, every order field ends in its index, all 19 equipment slots point at matching records, the quick-item index copy agrees; 0 of 12 attunement-candidate entries in use
    - inventory plan: 13 items -> 3 kept on their record (0 reinforced), 10 new, 4 new placeholders, 5 removed; counters 1 key / 19 other, high-water 87
    - last-played: slot 5 already has the newest save timestamp and USER_DATA010 +0x49 = 4; nothing to write
    - edit log: 324 bytes changed in USER_DATA004 (name, name copy, stats, base max HP, max HP, current HP, soul level, inventory, equipment, inventory counts, inventory high-water), 6 in USER_DATA010 (menu name, menu soul level); every changed byte lies inside a recorded write; no byte moved
    - raw file: same length; every byte outside USER_DATA004 + USER_DATA010 identical; changed entries keep offset, size and IV
    - output container: every MD5 and length prefix valid; 9 untouched entries decrypt byte-identical to the input; 2 edited entries decrypt to exactly the built plaintext
    - re-read with DsrSaveReader: name, stats, soul level, souls, play time, deaths, bosses, inventory (13 items), R1/R2, L1/L2, armour, rings, record placement, counters, high-water, equipment pointers, quick-item copy, menu record name, menu record SL, menu record souls earned, last-played slot, other characters (slot:name:SL:play time) as planned; no new reader warning; menu record in sync
  Writer warnings (7):
    - stats changed; base max HP/stamina follow VIT/END (DSRSave tables), the game is expected to recompute effects on load (needs in-game check)
    - added the bare head placeholder 900000 (record 84)
    - added the bare chest placeholder 901000 (record 85)
    - added the bare hands placeholder 902000 (record 86)
    - added the bare legs placeholder 903000 (record 87)
    - items removed (5): Straight Sword Hilt [0:212000], Standard Helm [1:210000], Hard Leather Armor [1:211000], Hard Leather Gauntlets [1:212000], Hard Leather Boots [1:213000]
    - sort key unknown, written as 0 like DSRSave's editor (menu order only; needs in-game check) (6): Broken Straight Sword [0:203000], Uchigatana [0:500000], Mail Breaker [0:600000], Throwing Knife [4:290], Green Blossom [4:260], Standard Bolt [0:2100000]

dsc self-check (13 of 13 pass):
  PASS  container (independent BND4 walk): same length, every MD5 valid, only the expected entries differ: 11 entries, changed: USER_DATA004, USER_DATA010
  PASS  re-read the written slot: slot 5 'MWP' SL 14
  PASS  name: planned 'MWP', read 'MWP'
  PASS  stats (native order): planned [15 8 12 17 14 12 9 9], read [15 8 12 17 14 12 9 9]
  PASS  soul level: planned 14, read 14
  PASS  souls: planned 0, read 0
  PASS  held inventory equals the plan (category, id, quantity, upgrade, infusion): 13 entries
  PASS  storage box unchanged: 0 entries
  PASS  equipped hands, armor and rings: R[701000,] L[,] H C A G Rings[,]
  PASS  every other slot reads exactly as before: 4 other character(s)
  PASS  source save not modified: data/saves/DS30000.sl2 SHA-256 0eb0694d8d04ec06
  PASS  --to not modified: data/saves/DRAKS0005.sl2 SHA-256 48b28c5caabaac3e
  PASS  launcher file re-read: format, version and structure valid, content identical: scratch/cli/mwp-dsr.launcher.json (31 items, revision 1)

Wrote scratch/cli/mwp-dsr.sl2
Wrote scratch/cli/mwp-dsr.launcher.json (the launcher character as it is in mwp-dsr.sl2; use it from now on only if you use that save)
(exit 0)
```

</details>

<details><summary><code>10-refuse-out-is-input</code>: refused: --out is the --to save</summary>

```text
$ dsc write scratch/cli/mikebtc.json --to data/saves/DS30000.sl2 --target-slot 2 --out data/saves/DS30000.sl2
dsc write: --out data/saves/DS30000.sl2 is the same file as the --to; dsc never writes an input
Nothing was written.
(exit 6)
```

</details>

<details><summary><code>11-refuse-exists</code>: refused: --out already exists</summary>

```text
$ dsc write scratch/cli/mikebtc.json --to data/saves/DS30000.sl2 --target-slot 2 --out scratch/cli/mikebtc-ds3.sl2
dsc write: --out scratch/cli/mikebtc-ds3.sl2 already exists; pass --force to replace it
Nothing was written.
(exit 6)
```

</details>

<details><summary><code>12-force</code>: --force replaces the existing output (same bytes)</summary>

```text
$ dsc write scratch/cli/mikebtc.json --to data/saves/DS30000.sl2 --target-slot 2 --last-played --out scratch/cli/mikebtc-ds3.sl2 --force
From:   launcher file scratch/cli/mikebtc.json ('MIKEBTC', revision 1)
To:     DS3 slot 2 of data/saves/DS30000.sl2: 'MP', Knight SL 9, played 0:03:40 (this character is written over)
Mod items: vaulted (DS30000.sl2 is the vanilla DS3 save; --mods overrides); last-played: mark this slot

Plan for DS3 slot 2:
  name     MIKEBTC (was 'MP')
  stats    SL 30: VGR 22 ATN 10 END 12 VIT 15 STR 20 DEX 15 INT 9 FTH 9 LCK 7
           (was SL 9: VGR 12 ATN 10 END 11 VIT 15 STR 13 DEX 12 INT 9 FTH 9 LCK 7)
  souls    0 (was 3152)
  items    43 held after the write: 38 from the master, 5 of the slot's own kept; 17 master item(s) vaulted; 6 of the slot's shared item(s) displaced to the vault
  equipped R Battle Axe +2 / - / -; L Dragon Crest Shield / - / -
           head -, chest -, hands Leather Gloves, legs Leather Boots
           rings Havel's Ring / Blue Tearstone Ring / - / -

Written from the master (38):
  Standard Helm  [Armor 74500000]
  Hard Leather Armor  [Armor 74501000]
  Hard Leather Gauntlets  [Armor 74502000]
  Hard Leather Boots  [Armor 74503000]
  Long Sword  [Weapon 2010000]
  Titanite Shard  [Goods 1000]
  Ring of Sacrifice  [Ring 20210]
  Wooden Shield  [Weapon 20110000]
  Knight Shield  [Weapon 21040000]
  Partizan  [Weapon 9030000]
  Titanite Chunk x3  [Goods 1002]
  Blue Tearstone Ring  [Ring 20180]
  Havel's Ring  [Ring 20020]
  Twinkling Titanite x4  [Goods 1030]
  White Sign Soapstone  [Goods 100]
  Claymore  [Weapon 6020000]
  Halberd  [Weapon 10030000]
  Sunlight Medal x2  [Goods 375]
  Purple Moss Clump x3  [Goods 271]
  Bloodred Moss Clump  [Goods 270]
  Battle Axe +2  [Weapon 7010002]
  Elite Knight Helm  [Armor 72000000]
  Elite Knight Armor  [Armor 72001000]
  Elite Knight Gauntlets  [Armor 72002000]
  Elite Knight Leggings  [Armor 72003000]
  Leather Armor  [Armor 76001000]
  Leather Gloves  [Armor 76002000]
  Leather Boots  [Armor 76003000]
  Longbow  [Weapon 14060000]
  Feather Arrow x16  [Ammo 400400]
  Grass Crest Shield  [Weapon 21200000]
  Dragon Crest Shield  [Weapon 21180000]
  Large Soul of a Nameless Soldier x2  [Goods 406]
  Soul of a Nameless Soldier  [Goods 405]
  Winged Spear  [Weapon 9010000]
  Zweihander  [Weapon 6040000]
  Binoculars  [Goods 371]
  Great Scythe  [Weapon 10000000]
Kept from the slot (5; game-bound or unknown items stay exactly as they are):
  Estus Flask x3  [Goods 151]
  Darksign  [Goods 117]
  Black Separation Crystal  [Goods 103]
  Way of White Circlet  [Goods 119]
  Ashen Estus Flask  [Goods 191]
Displaced (6; the slot's own shared gear, kept in the launcher file's DS3 vault, still in the input save):
  Knight Shield  [Weapon 21040000]
  Long Sword  [Weapon 2010000]
  Knight Helm  [Armor 19500000]
  Knight Armor  [Armor 19501000]
  Knight Gauntlets  [Armor 19502000]
  Knight Leggings  [Armor 19503000]

Lossy report (20 step(s), 17 of them vaulted items; nothing is lost: what is not written stays on the master character, in its DS3 vault):
  - displaced: 6 shared item record(s) in Ds3 slot 2 that are not the master's leave the slot; they are kept on the master in the Ds3 vault (Displaced)
  - vault: Straight Sword Hilt [straight-sword-hilt]: Straight Sword Hilt: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Heater Shield [heater-shield]: Heater Shield: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Humanity [humanity]: Humanity: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Large Soul of a Lost Undead [large-soul-of-a-lost-undead]: Large Soul of a Lost Undead: no Ds3 equivalent in the item catalog; Michael's closest item in Ds3: large-soul-of-a-deserted-corpse (next soul item), not applied; kept on the master in the Ds3 vault
  - vault: Soul of the Moonlight Butterfly [soul-of-the-moonlight-butterfly]: Soul of the Moonlight Butterfly: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Hollow Warrior Helm [hollow-warrior-helm]: Hollow Warrior Helm: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Hollow Warrior Armor [hollow-warrior-armor]: Hollow Warrior Armor: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Hollow Soldier Shield [hollow-soldier-shield]: Hollow Soldier Shield: exists in Ds3 only with Michael's mod (mod-bonfire 56390000); mod items are off; kept on the master in the Ds3 vault
  - vault: Balder Armor [balder-armor]: Balder Armor: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Gargoyle Tail Axe [gargoyle-tail-axe]: Gargoyle Tail Axe: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Gargoyle Helm [gargoyle-helm]: Gargoyle Helm: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Twin Humanities [twin-humanities]: Twin Humanities: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - upgrade: Battle Axe [battle-axe]: Battle Axe +3/15 (Dsr) -> +2/10 (Ds3), fraction of the maximum
  - vault: Soul of a Proud Knight [soul-of-a-proud-knight]: Soul of a Proud Knight: no Ds3 equivalent in the item catalog; Michael's closest item in Ds3: soul-of-a-proud-paladin (mid soul item), not applied; kept on the master in the Ds3 vault
  - vault: Astora's Straight Sword [astoras-straight-sword]: Astora's Straight Sword: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Darkmoon Seance Ring [darkmoon-seance-ring]: Darkmoon Seance Ring: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Green Titanite Shard [green-titanite-shard]: Green Titanite Shard: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - vault: Mask of the Mother [mask-of-the-mother]: Mask of the Mother: no Ds3 equivalent in the item catalog; kept on the master in the Ds3 vault
  - equipment: Mask of the Mother [mask-of-the-mother]: Head: Mask of the Mother is in the Ds3 vault; slot left empty
Needs in-game check (1):
  - Ds3: the title screen's Continue loads slot 2 (MakeLastPlayed)
Notes (1):
  - Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.

Writer (Ds3SaveWriter): OK; changed entries: USER_DATA002, USER_DATA010
  Writer self-checks (13):
    - input container: 12 entries, every MD5 and length prefix valid, every BND4 data offset checked
    - slot 2 layout anchors resolve (directory chain, gaitem walk, FACE block, gesture list); version 0x62
    - inventory validates: 16 held + 0 key entries, handles match gaitem ids, index = 0x80 + position, 22 equip slots and 10 quick slots agree with the inventory and the second id copy
    - 25 new gaitem entr(ies) at free table positions 1208, 1209, 1210, 1211, 1212, 1213, 1214, 1215, 1216, 1217, 1218, 1219, 1220, 1221, 1222, 1223, 1224, 1225, 1226, 1227, 1228, 1229, 1230, 1231, 1232 (after the highest position in use, as er-save-manager allocates)
    - MakeLastPlayed: USER_DATA010 +0xFE8 already holds slot 2
    - raw file: same length (9307472 bytes); every byte outside USER_DATA002, USER_DATA010 identical to the input; edited entries keep their offset, size and IV
    - output container: every MD5 valid; 10 untouched entr(ies) decrypt byte-identical; 2 edited entr(ies) decrypt to exactly the edited plaintext
    - slot diff: 921 byte(s) written in place, 1300 byte(s) inserted (gaitem growth; the same number of stale bytes dropped from after the last section at 0x777F4); every other byte identical to the input
    - USER_DATA010 diff: 61 byte(s) changed, all inside summary entry 2 or the last-loaded-slot field
    - counters: held count 52 (entries + 2, as before), key count 0, last index 0xB5
    - load-screen summary 2: name 'MIKEBTC', level 30, play time 220 s, soul memory 3152 and the 22 equip ids agree with the slot
    - MakeLastPlayed: re-read USER_DATA010 +0xFE8 = 2
    - re-read with Ds3SaveReader: 5 planned field group(s) match
  Writer warnings (7):
    - Estus quantity is the charges left until the next rest, not the flask's capacity (odd id = holds charges, even = empty): 2 item(s): Items[0] (Goods 151); Items[4] (Goods 191)
    - durability unknown (no Durability table given, no gaitem of the same row in this file), wrote 1; resting at a bonfire should repair it (needs in-game check): 15 item(s): Standard Helm (0x1470C7A0); Hard Leather Armor (0x1470CB88); Hard Leather Gauntlets (0x1470CF70); Hard Leather Boots (0x1470D358); Wooden Shield (0x0132DAB0); Partizan (0x0089C970); Claymore (0x005BDBA0); Leather Armor (0x1487AEE8); ... 7 more
    - inventory sort key unknown (no entry of the same row in this file, no SortIds table), wrote 0; expected to change only where the menu lists the item (needs in-game check): 34 item(s): Standard Helm (0x1470C7A0); Hard Leather Armor (0x1470CB88); Hard Leather Gauntlets (0x1470CF70); Hard Leather Boots (0x1470D358); Ring of Sacrifice (0x20004EF2); Wooden Shield (0x0132DAB0); Partizan (0x0089C970); Titanite Chunk (0x400003EA); ... 26 more
    - a written weapon is +2 but the slot's highest-upgrade-reached byte (player block +0xA3, source er-save-manager, unverified) is 0; it is left as is (it only affects weapon-level matchmaking online)
    - HP/FP/stamina current and max fields were not recomputed for the new stats; the game is expected to recompute them from the attributes on load (inferred; needs in-game check)
    - soul memory (3152) was not raised for the higher soul level; it only affects matchmaking
    - MakeLastPlayed: the last-loaded-slot field has one source (er-save-manager) and is consistent with both real saves; that the title screen's Continue loads it needs an in-game check

dsc self-check (13 of 13 pass):
  PASS  container (independent BND4 walk): same length, every MD5 valid, only the expected entries differ: 12 entries, changed: USER_DATA002, USER_DATA010
  PASS  re-read the written slot: slot 2 'MIKEBTC' SL 30
  PASS  name: planned 'MIKEBTC', read 'MIKEBTC'
  PASS  stats (native order): planned [22 10 12 15 20 15 9 9 7], read [22 10 12 15 20 15 9 9 7]
  PASS  soul level: planned 30, read 30
  PASS  souls: planned 0, read 0
  PASS  held inventory equals the plan (category, id, quantity, upgrade, infusion): 43 entries
  PASS  storage box unchanged: 0 entries
  PASS  equipped hands, armor and rings: R[7010002,,] L[21180000,,] H C A76002000 G76003000 Rings[20020,20180,,]
  PASS  every other slot reads exactly as before: 2 other character(s)
  PASS  launcher file not modified: scratch/cli/mikebtc.json SHA-256 58db05586009241c
  PASS  --to not modified: data/saves/DS30000.sl2 SHA-256 0eb0694d8d04ec06
  PASS  launcher file re-read: format, version and structure valid, content identical: scratch/cli/mikebtc-ds3.launcher.json (55 items, revision 1)

Wrote scratch/cli/mikebtc-ds3.sl2
Wrote scratch/cli/mikebtc-ds3.launcher.json (the launcher character as it is in mikebtc-ds3.sl2; use it from now on only if you use that save)
(exit 0)
```

</details>

<details><summary><code>13-refuse-import</code>: refused: DS2 slot 4 does not add up</summary>

```text
$ dsc import data/saves/DS2SOFS0000.sl2 --slot 4 --out scratch/cli/ds2-4.json
Import: DS2 slot 4 of data/saves/DS2SOFS0000.sl2: '', Deprived SL 1, played 0:09:23
REFUSED: Ds2 slot 4 '': Ds2 save SL 1 does not add up (baseline SL 1 + points above baseline = -44): edited save or wrong class.
Nothing was written.
dsc self-check (1 of 1 pass):
  PASS  save not modified: data/saves/DS2SOFS0000.sl2 SHA-256 8a8ad45d6164fd9c
(exit 5)
```

</details>

<details><summary><code>14-refuse-dsr-lastplayed</code>: refused by the DSR writer: --last-played on slot 4</summary>

```text
$ dsc write scratch/cli/mikebtc-ds3-ds2.launcher.json --to data/saves/DRAKS0005.sl2 --target-slot 4 --last-played --out scratch/cli/mikebtc-home-lp.sl2
From:   launcher file scratch/cli/mikebtc-ds3-ds2.launcher.json ('MIKEBTC', revision 1)
To:     DSR slot 4 of data/saves/DRAKS0005.sl2: 'MIKEBTC', Warrior SL 25, played 6:14:08 (this character is written over)
Mod items: allowed (Michael's mods are required); last-played: mark this slot

Plan for DSR slot 4:
  name     MIKEBTC (was 'MIKEBTC')
  stats    SL 25: VIT 21 ATN 8 END 13 STR 20 DEX 16 RES 11 INT 9 FTH 9
           (was SL 25: VIT 21 ATN 8 END 13 STR 20 DEX 16 RES 11 INT 9 FTH 9)
  souls    0 (was 0)
  items    68 held after the write: 55 from the master, 13 of the slot's own kept; 0 master item(s) vaulted; 0 of the slot's shared item(s) displaced to the vault
  equipped R Battle Axe +3 / -; L Dragon Crest Shield / -
           head Mask of the Mother, chest -, hands Leather Gloves, legs Leather Boots
           rings Havel's Ring / Blue Tearstone Ring

Written from the master (55):
  Straight Sword Hilt  [Weapon 212000]
  Standard Helm  [Armor 210000]
  Hard Leather Armor  [Armor 211000]
  Hard Leather Gauntlets  [Armor 212000]
  Hard Leather Boots  [Armor 213000]
  Heater Shield  [Weapon 1450000]
  Long Sword  [Weapon 201000]
  Humanity x4  [Goods 500]
  Titanite Shard  [Goods 1000]
  Ring of Sacrifice  [Ring 126]
  Wooden Shield  [Weapon 1401000]
  Large Soul of a Lost Undead x3  [Goods 401]
  Knight Shield  [Weapon 1451000]
  Soul of the Moonlight Butterfly  [Goods 705]
  Partizan  [Weapon 1002000]
  Hollow Warrior Helm  [Armor 520000]
  Hollow Warrior Armor  [Armor 521000]
  Titanite Chunk x3  [Goods 1030]
  Blue Tearstone Ring  [Ring 147]
  Havel's Ring  [Ring 100]
  Twinkling Titanite x4  [Goods 1130]
  Hollow Soldier Shield  [Weapon 1454000]
  White Sign Soapstone  [Goods 100]
  Claymore  [Weapon 301000]
  Balder Armor  [Armor 511000]
  Halberd  [Weapon 1100000]
  Gargoyle Tail Axe  [Weapon 705000]
  Gargoyle Helm  [Armor 630000]
  Twin Humanities  [Goods 501]
  Sunlight Medal x2  [Goods 375]
  Purple Moss Clump x3  [Goods 271]
  Bloodred Moss Clump  [Goods 270]
  Battle Axe +3  [Weapon 701000]
  Elite Knight Helm  [Armor 350000]
  Elite Knight Armor  [Armor 351000]
  Elite Knight Gauntlets  [Armor 352000]
  Elite Knight Leggings  [Armor 353000]
  Leather Armor  [Armor 241000]
  Leather Gloves  [Armor 242000]
  Leather Boots  [Armor 243000]
  Longbow  [Weapon 1201000]
  Feather Arrow x16  [Ammo 2002000]
  Grass Crest Shield  [Weapon 1453000]
  Soul of a Proud Knight x4  [Goods 404]
  Astora's Straight Sword  [Weapon 209000]
  Dragon Crest Shield  [Weapon 1457000]
  Large Soul of a Nameless Soldier x2  [Goods 403]
  Soul of a Nameless Soldier  [Goods 402]
  Winged Spear  [Weapon 1001000]
  Zweihander  [Weapon 350000]
  Binoculars  [Goods 371]
  Darkmoon Seance Ring  [Ring 149]
  Great Scythe  [Weapon 1150000]
  Green Titanite Shard  [Goods 1020]
  Mask of the Mother  [Armor 600000]
Kept from the slot (13; game-bound or unknown items stay exactly as they are):
  Master Key  [Goods 2100]
  Dungeon Cell Key  [Goods 2010]
  Undead Asylum F2 East Key  [Goods 2012]
  Big Pilgrim's Key  [Goods 2011]
  Mystery Key  [Goods 2017]
  Watchtower Basement Key  [Goods 2019]
  Key to New Londo Ruins  [Goods 2008]
  Rite of Kindling  [Goods 2607]
  Weapon Smithbox  [Goods 2600]
  Black Separation Crystal  [Goods 103]
  Darksign  [Goods 117]
  Estus Flask - Drained x5  [Goods 201]
  Eye of Death x3  [Goods 109]

Lossy report (0 step(s), 0 of them vaulted items; nothing is lost: what is not written stays on the master character, in its DSR vault):
  none
Needs in-game check (1):
  - Dsr: the title screen's Continue loads slot 4 (MakeLastPlayed)
Notes (2):
  - Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.
  - DSR class table and soft caps are wiki values; not verified against a DSR save or params.

Writer (DsrSaveWriter): REFUSED; changed entries: none
  Writer self-checks (4):
    - input container: 11 entries, every MD5 and length prefix valid; BND4 entry table matches SoulsFormats' reading byte for byte
    - slot 4 "MIKEBTC": character block at the fixed offsets (anchor +0x207), inventory at +0x360, name copies agree, menu record +0x574 agrees (name, SL 25, souls earned 77246)
    - inventory validates: 9 key + 66 other records match the counters, high-water 130 >= 130, every key item in 0-63 and none above, every order field ends in its index, all 19 equipment slots point at matching records, the quick-item index copy agrees; 0 of 12 attunement-candidate entries in use
    - inventory plan: 68 items -> 68 kept on their record (0 reinforced), 0 new, 0 new placeholders, 0 removed; counters 9 key / 66 other, high-water 130
  Writer problems (1):
    - MakeLastPlayed: USER_DATA010 +0x49 = 4 fits "slot saved last" (slot 5) but equally "highest occupied slot" (slot 5) and "characters - 1" (5 characters); no file seen so far tells these apart and no tool documents the byte, so writing it could break the load menu. Refused; it needs the in-game check (write-dsr.md), or DsrWriterOptions.AllowUnconfirmedLastPlayed on a test copy

REFUSED: nothing was written at scratch/cli/mikebtc-home-lp.sl2.
The launcher file was not written.

dsc self-check (2 of 2 pass):
  PASS  launcher file not modified: scratch/cli/mikebtc-ds3-ds2.launcher.json SHA-256 f0295a2502407098
  PASS  --to not modified: data/saves/DRAKS0005.sl2 SHA-256 48b28c5caabaac3e
(exit 5)
```

</details>

<details><summary><code>15-refuse-empty-slot</code>: refused: DS3 slot 5 holds no character</summary>

```text
$ dsc write scratch/cli/mikebtc.json --to data/saves/DS30000.sl2 --target-slot 5 --out scratch/cli/x.sl2
dsc write: --target-slot 5: no character in that slot of data/saves/DS30000.sl2 (DS3; occupied slots: 0 'MP', 1 'MWP', 2 'MP'). The writers write into an existing character and never create one.
Nothing was written.
(exit 4)
```

</details>

<details><summary><code>16-refuse-wrong-link</code>: refused: --character is linked to DSR slot 4, not slot 1</summary>

```text
$ dsc migrate data/saves/DRAKS0005.sl2 --slot 1 --character scratch/cli/mikebtc.json --to data/saves/DS30000.sl2 --target-slot 2 --dry-run
From:   launcher file scratch/cli/mikebtc.json ('MIKEBTC', revision 1), read back from DSR slot 1 of data/saves/DRAKS0005.sl2
REFUSED: the launcher file is linked to DSR slot 4, not slot 1
Nothing was written.

dsc self-check (3 of 3 pass):
  PASS  source save not modified: data/saves/DRAKS0005.sl2 SHA-256 48b28c5caabaac3e
  PASS  --character not modified: scratch/cli/mikebtc.json SHA-256 58db05586009241c
  PASS  --to not modified: data/saves/DS30000.sl2 SHA-256 0eb0694d8d04ec06
(exit 5)
```

</details>

<details><summary><code>17-refuse-import-out-exists</code>: refused: import --out already exists</summary>

```text
$ dsc import data/saves/DRAKS0005.sl2 --slot 4 --out scratch/cli/mikebtc.json
dsc import: --out scratch/cli/mikebtc.json already exists; pass --force to replace it
Nothing was written.
(exit 6)
```

</details>

## Needs in-game check

Nothing below can be settled without the games (labels: inferred unless noted). The full lists, ordered by risk, are in
`docs/research/write-ds3.md`, `write-ds2.md` and `write-dsr.md` ("Needs in-game check").

1. **An edited slot loads at all**, in each game. Open questions per game:
   - DS3: the slot header u32 at `0x24` might be a checksum (unknown); gaitem growth and the directory shift were never
     seen by the game.
   - DSR: there is no inner checksum (inferred).
   - DS2: the rebuilt and compacted inventory lists and the remapped index table.
2. **Continue loads the `MakeLastPlayed` slot.** DS3 has a single source, DS2 is inferred, and DSR stays refused until
   this check is done (see above). The load menu must still list every character.
3. **New items**:
   - durability: DS3 writes 1 and DS2 a placeholder 30 when the file holds no item of that row; resting at a bonfire is
     expected to repair it;
   - sort key 0 changes only the menu order (DS3/DSR);
   - new key items land under Key Items.
4. **HP/FP/stamina** after stat changes:
   - DS3 and DS2 leave them for the game to recompute;
   - DSR writes the base values from DSRSave's tables, and MIKEBTC's +10% max HP effect is left for the game.
5. **Mod items**: Bonfire Collection rows in `BonfireCollection.sl2` (load DS3 with the mod), including the
   `40000000 + level` upgrade encoding. Echoes of Lordran ids in DS2: none were written by these runs, because inferred
   ids are vaulted.
6. **Limits the writers do not enforce**:
   - per-row stack maxima (only 99 is enforced; DS3 e.g. Coiled Sword);
   - DS2 weapons above +5;
   - DS3 bows and catalysts assumed +5.
7. **Equipment**:
   - DS2 hand order R1/L1 in the index table (observed, not seen on screen);
   - empty hands show Fists;
   - the title-screen preview after an equipment change.
8. **Online**: edited stats and items are a ban risk on FromSoftware's servers. Play the outputs **offline** (or on
   Seamless Co-op / the Collection server).

## Recommended in-game test for Michael (about 20 minutes)

Do it offline: Steam -> Go Offline, or unplug the network. Nothing has been copied to your PC; you copy the files
yourself.

**0. Back up first.** Copy each save folder somewhere safe:

- DS3: `%APPDATA%\DarkSoulsIII\<id>\` (the usual location, inferred)
- DS2: `%APPDATA%\DarkSoulsII\<id>\` (the usual location, inferred)
- DSR: `C:\Users\player\OneDrive\Documents\NBGI\DARK SOULS REMASTERED\12345678\` (where you copied it from, milestone1-results.md)

OneDrive syncs that DSR folder, so pause OneDrive while testing.

**1. DS3, the home game (most important): `scratch/migrations/dsr-4-to-ds3.sl2`.** This is MIKEBTC from DSR, in slot 2
(the third load-screen entry, the 3-minute MP) of a copy of your `DS30000.sl2`.
You can also make it yourself (same bytes, runs 01 and 03 above):
`dsc import DRAKS0005.sl2 --slot 4 --out mikebtc.json`, then
`dsc write mikebtc.json --to DS30000.sl2 --target-slot 2 --last-played --out DS30000-mikebtc.sl2`.

1. Copy it over `DS30000.sl2` in the DS3 folder, keeping that name. Start DS3 without mods.
2. Title screen: **Continue** should load MIKEBTC. Load Game should list MP, MWP and MIKEBTC SL 30.
3. Status screen: SL 30, VGR 22 ATN 10 END 12 VIT 15 STR 20 DEX 15 INT 9 FTH 9 LCK 7, souls 0.
4. Equipment:
   - R1 Battle Axe +2, L1 Dragon Crest Shield;
   - hands Leather Gloves, legs Leather Boots;
   - Havel's Ring and Blue Tearstone Ring;
   - head empty: Mask of the Mother has no DS3 item and waits in the vault.
5. Inventory: 13 weapons (Claymore, Zweihander, Great Scythe...), the Elite Knight set, Feather Arrows x16, and your DS3
   Estus.
6. Rest at a bonfire: the weapon durability (written as 1) should refill. Quit to the title, load again and check the
   same things.
7. Then copy the `DS30000.sl2` the game saved into `data/saves/` under a new name (e.g. `DS30000-after-test.sl2`). It
   answers the `0x24` header question and confirms `+0xFE8`.

**2. DS3 with Bonfire Collection: `scratch/migrations/dsr-4-to-ds3bc.sl2`.** The same character, with the Hollow Soldier
Shield as a mod row. Copy it over `BonfireCollection.sl2` and start the mod. Check as in step 1, and check that the
Hollow Soldier Shield shows.

**3. DSR: `scratch/migrations/ds3-1-to-dsr.sl2`.** This is MWP from DS3, in slot 5 (HAVAL) of a copy of your
`DRAKS0005.sl2`.

1. Copy it over `DRAKS0005.sl2`.
2. Load menu: all 5 characters listed, slot 5 is MWP SL 14. Continue should load it: slot 5 was already the last
   played, so this checks nothing new about Continue.
3. Status: VIT 15 ATN 8 END 12 STR 17 DEX 14 RES 12 INT 9 FTH 9. R1 Battle Axe; Uchigatana, Mail Breaker and Broadsword
   in the inventory.
4. Rest, quit, reload.

**Settle the DSR last-played byte (unlocks DSR Continue for slots 1-4):** restore your original `DRAKS0005.sl2`, load
**Plato (slot 1)**, rest at a bonfire, quit, and copy the file into `data/saves/` as `DRAKS0005-plato-last.sl2`. If
USER_DATA010 `+0x49` then reads 0, the reading is confirmed on a game-written file, and the writer will accept it
without any option.

**4. DS2: `scratch/migrations/dsr-4-to-ds2.sl2`.** This is MIKEBTC in slot 3 ("test") of a copy of your
`DS2SOFS0000.sl2`.

1. Copy it over `DS2SOFS0000.sl2`.
2. **Continue** should load MIKEBTC. This is the inferred DS2 field: if Continue loads another character, report which
   one.
3. Status: SL 32, VGR 15 END 7 VIT 5 ATN 12 STR 10 DEX 10 ADP 8 INT 14 FTH 4.
4. Equipment and inventory:
   - R1 Battle Axe +2, Leather Gloves and Leather Boots, Blue Tearstone Ring;
   - Longsword, Claymore, Zweihander and the Elite Knight set in the inventory.
5. Rest: the new items' durability (placeholder 30) should refill.

**Afterwards:** put your backups back. Send the files the games saved during the test, and note anything that looked
wrong (which step, what you saw).

## Remaining problems (not fixed here)

- **DS2 slot 4** (no name, SL 1, every stat 1) cannot be imported. StatTranslator refuses a character whose stats do not
  add up to its class, as in milestone 1. If it is a real character, the class or the stats were edited (SaveDev?), and
  a manual baseline would be needed.
- **No empty slot can be a target.** Every writer refuses a free slot, so a migration overwrites an existing character.
  That character's shared gear goes to the vault as `Displaced`, but its world state (bosses, bonfires, NPCs) stays in
  the slot. Creating a new character in an empty slot is not supported (it would need a template slot).
- **DSR `MakeLastPlayed`** is refused for slots 1-4 on Michael's file until the in-game check above is done.
- **DS2 `MakeLastPlayed`** is inferred (no source), and DS3's has a single source.
- **Attuned spells** are never written: `WritePlan` has no spell slots, so a contract addition would be needed. The
  migrator reports it as a lossy step.
- **Not linked in the catalog** (Michael decides, `data/items/manual-links.tsv`):
  - the DS1 boss-soul weapons to DS2/DS3;
  - renamed same items, e.g. Ring of the Sun Princess / Sun Princess Ring.
  - Each one is vaulted today.
- **Inferred Echoes ids** (DS1 -> DS2) are vaulted by default. Michael can turn on `WriteInferredModIds` after checking
  one in game.
- **`dsc` commands**:
  - `--last-played` cannot force the unconfirmed DSR byte (`DsrWriterOptions.AllowUnconfirmedLastPlayed` is not exposed
    on purpose); the in-game check above settles it instead.
  - A migration between two saves of the same game (vanilla DS3 to Bonfire Collection) is refused: a launcher file has
    one link per game.
  - The launcher file lives where you put it: dsc has no default folder (see README.md, "The launcher file").
- **Housekeeping**: the untracked leftovers other agents reported (`dump/`, `fixture/`, `probe/`, `py/`, `src-ext/`,
  `DSCollection/`) are no longer in the repo root (observed). The milestone 2 sources, docs and tests are still
  untracked and uncommitted.
