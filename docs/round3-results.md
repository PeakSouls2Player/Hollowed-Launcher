# Round 3: item standard, Core save API and launcher save sync, integrated

Date: 2026-10-30. Code: this working tree (not committed; HEAD is `67ac085`). Labels: **observed** (seen in the files or
runs here), **inferred** (derived from code or a rule nothing has confirmed), **unknown**. Nobody can run the games here.

Round 3 merged three threads into the tree. Each was verified separately by another agent, which fixed what it found. This
document is the integration run on the merged tree: build, all tests, the migration matrix, the `dsc` transcripts and the
four in-game test files. It compares everything with milestone 2 ([`milestone2-results.md`](milestone2-results.md)).

## Summary

| What | Result (observed unless noted) |
|---|---|
| Build | `dotnet build DSCollection.slnx --no-incremental`: **0 errors**. Outside `vendor/` the only warning is CA1416 (2x, `src/dsc/Program.cs:19`, `BootCommand.Usage` is Windows-only). |
| Tests | `dotnet test DSCollection.slnx`: **211 passed, 0 failed, 0 skipped**: Core 163 (Migration 57, Online 40, Writers 30, Saves 18, Launch 13, Cli 5), Launcher.Model 48 (SaveSync 21, Inventory 14, Launch 6, PreviewMap 5, Ds3Assembly 2). Milestone 2 had 130 + 27. The suite ran twice, and both runs wrote byte-identical matrix outputs. |
| A -> B migrations | **36 of 39 pass**, as in milestone 2. The 3 others are DS2 slot 4, which is still **refused at import**. |
| A -> B -> A round trips | **36 of 36**: every back file is **byte-identical** to the source save. |
| A -> B -> C -> A chains | **14 of 14**: every home file is byte-identical to the source save. |
| Progress test (MIKEBTC "plays" in DS3) | pass |
| `dsc` transcripts (the 17 milestone-2 commands) | Same **exit code on all 17**. Every write passes its dsc self-checks (13/13, 14/14 for `--character`). The CLI outputs equal the matrix files byte for byte. Run 08 (DSR -> DS3 -> DS2 -> DSR) is still byte-identical to `DRAKS0005.sl2`. |
| The four in-game test files | **All four SHA-256 changed** (table below). Why: the item standard writes more of the master's items, and the slot's Darksign and Black Separation Crystal are now displaced. Stats, SL and the changed save entries are the same. |
| Matrix vs. the item thread's verification | `scratch/migrations/results.json` is **field for field identical** to the verifier's run (`/tmp/work-vitems/cur`) and to its pre-fix baseline (`/tmp/work-items-before/results-after.json`). So merging the saveapi and launchstep threads changed no migration result. |
| Michael's saves | never written. SHA-256 before and after every run: DRAKS0005 `48b28c5c`, DS2SOFS0000 `8a8ad45d`, DS30000 `0eb0694d`, BonfireCollection `87828fcd`. |

No test failed, and no build error had to be fixed. This integration run changed no source file. It wrote only this
document and the run outputs under `scratch/`.

## What changed in round 3

### Item standard (`Core/Migration`, `data/items`), design in [`migration.md`](migration.md) 1.0

- Goods, rings, ammo and covenants now come from `data/items/standard/item-standard.tsv`, plus `standard-overrides.tsv`
  (King's Ring and Covenant of Artorias -> `world`). They no longer come from name matches in `master-items.tsv`, which keeps
  only the weapon, armor, shield and gesture rows (1713 rows, byte-identical to HEAD's).
- `key-aliases.tsv` maps the old keys to standard ids. With it, launcher files from before the standard still load: all 2464
  HEAD keys resolve.
- New rules:
  - `same` / `merge` / `native` / `world` / `owned`;
  - stacks in standard units (Twin Humanities = 2);
  - several master stacks that land on one target id are merged;
  - soul items convert by soul value into souls (`Conversion` on the link);
  - multiplayer items are slot-own (`GameLink.SlotOwn`).
- Fixes from the verification (observed before/after):
  - Old launcher files no longer turn the slot's own Darksign or Crystal into new master entries on read-back.
  - A DS3 -> DS3 move no longer writes Way of White Circlet twice: the real writer had refused the plan.
  - `ItemCatalog.Load` now requires `standard-overrides.tsv` and `key-aliases.tsv`. Before, it fell back silently without them.

### Core save API (`Core/Saves`, `src/dsc`), notes in [`research/core-saves-api.md`](research/core-saves-api.md)

- `SaveFiles.Detect`, `GameNames`, `StartingClasses`, `CharacterIndex` (a fast slot list), `SaveReaders.ReadEach` and
  `SaveLocations` (finds the save folders) moved out of `dsc` into Core. `src/dsc/SaveDetector.cs` is deleted.
- The verifier's comparison: dsc output is identical over 66 commands on the real saves and 40 on corrupted copies (observed).
- Fixes from the verification:
  - `ReadEach` also catches `ArithmeticException`, so one bad DSR slot no longer hides all ten.
  - `CharacterIndex` flags a DSR slot that has no anchor.
  - `SaveLocations` handles errors per file.

### Launcher save sync (`Launcher.Model/Launch`), notes in [`research/launcher-save-sync.md`](research/launcher-save-sync.md)

- `SaveWriteStep` (before launch), `ReadBackStep` (after exit) and `CharacterStore` (the `character.json` store with backups).
- Fixes from the verification (tests fail before and pass after):
  - Souls gained on a stale slot outside the launcher are refused instead of written over. New `SlotSouls` on the sync
    record, and a `DiscardUnsyncedChanges` flag.
  - A read-back still retrying can no longer overwrite a launch's commit: one lock per launcher folder.
  - The post-exit read-back now finds the game west of UTC: the launch time is converted to local time.
  - Restore and prune failures now report what really happened.

## Coverage before / after

From `data/items/coverage.tsv` (HEAD vs. now). Mapped = has a writable target row (vanilla + mod). Weapons, armor and
shields are unchanged.

Fewer ring items: the standard counts a ring and its +1/+2/+3 rows as one item. For example, `ring.equip-load` = DSR/DS3
Havel's Ring and DS2 Royal Soldier's Ring, each with its +N rows (observed in the standard).

| From -> to | Category | Before: mapped / items | After: mapped / items |
|---|---|---|---|
| DSR -> DS2 | ring | 13 / 40 | 24 / 39 |
| DSR -> DS2 | ammo | 6 / 14 | 14 / 14 (10 vanilla + 4 Echoes) |
| DSR -> DS2 | goods | 44 / 80 (23 inferred-only) | 51 / 83 |
| DSR -> DS3 | ring | 25 / 40 | 33 / 39 |
| DSR -> DS3 | ammo | 12 / 14 | 14 / 14 |
| DSR -> DS3 | goods | 39 / 80 | 55 / 83 |
| DS2 -> DSR | ring | 13 / 121 | 24 / 74 |
| DS2 -> DSR | ammo | 6 / 18 | 10 / 18 |
| DS2 -> DSR | goods | 44 / 155 | 52 / 165 |
| DS2 -> DS3 | ring | 36 / 121 | 38 / 74 |
| DS2 -> DS3 | ammo | 7 / 18 | 13 / 18 |
| DS2 -> DS3 | goods | 36 / 155 | 70 / 165 |
| DS3 -> DSR | ring | 25 / 116 | 33 / 79 |
| DS3 -> DSR | ammo | 12 / 19 | 14 / 19 |
| DS3 -> DSR | goods | 39 / 138 | 62 / 144 |
| DS3 -> DS2 | ring | 36 / 116 | 38 / 79 |
| DS3 -> DS2 | ammo | 7 / 19 | 17 / 19 (13 vanilla + 4 Echoes) |
| DS3 -> DS2 | goods | 36 / 138 (6 inferred-only) | 76 / 144 |

### On Michael's characters (the 36 matrix runs, totals from `results.json`)

| | Milestone 2 | Round 3 |
|---|---|---|
| Master items written | 496 | **643** |
| Master items vaulted | 320 | **260** (includes the 4 converted soul stacks, which also stay in the stash) |
| Slot's own items kept | 239 | 167 |
| Slot's shared items displaced | 273 | 345 (Darksign and Black Separation Crystal are shared now, see open items) |
| Soul stacks converted to souls | 0 | 4 (DS3 Fading Soul -> DSR: +50 or +100 souls) |

Vault reasons (lossy lines), milestone 2 -> round 3:

| Vault reason | Milestone 2 | Round 3 |
|---|---|---|
| No equivalent | 255 | 150 |
| Inferred Echoes id only | 30 | 29 |
| Mod row only, into vanilla `DS30000.sl2` | 35 | 35 |
| New: standard `native` (exists in one game only: Eye of Death, Way of White Circlet, Soul of the Moonlight Butterfly, Transient Curse...) | - | 38 |
| New: `merge`/`same` with no row in the target (Raw Gem, Coiled Sword Fragment, Rusted Coin into DSR) | - | 4 |

Stack-cap lines went from 4 to 6: Standard Arrows now also map into DS2, so Plato's x108/x118 are capped at 99 there too.

## The four in-game test files

Generated by `EveryCharacterToEveryOtherGameAndBack`. The `dsc` runs 03, 05, 06 and 09 produce the same bytes (observed).

| File (`scratch/migrations/`) | In-game step | Milestone 2 SHA-256 | Round 3 SHA-256 | Changed |
|---|---|---|---|---|
| `dsr-4-to-ds3.sl2` | 1 | `6f1e2f5765088f68...` | `da930387c92ce14e6...` | yes |
| `dsr-4-to-ds3bc.sl2` | 2 | `7127b2b418f4245e...` | `4b2fb45ca4c3396dd...` | yes |
| `ds3-1-to-dsr.sl2` | 3 | `a8b0890e555ea11c...` | `a2acd6c540708ba10...` | yes |
| `dsr-4-to-ds2.sl2` | 4 | `b6d659e659a5bb4a...` | `c4fa9edcfb0359d78...` | yes |

The milestone 2 copies are kept in `/tmp/round3-before/scratch/migrations/` (not in the repo).

**Why they changed.** It is not a writer change. The HEAD build still produces the milestone-2 hashes (observed:
`/tmp/work-vitems/head/scratch/migrations`). The difference comes from the item standard: the migrator now writes more of
the master's goods and rings. Stats, SL and the set of changed save entries are the same as in milestone 2. The read-back
differences of the target slot (`dsc show`, files in `scratch/round3/show/*.m2.txt` and `*.r3.txt`):

- **Step 1, DS3 (`DS30000.sl2`, slot 2), and step 2, DS3 with Bonfire Collection:** 43 -> 48 entries (44 -> 49 for
  Bonfire Collection). New in the slot:
  - Saint's Ring (from the DSR Darkmoon Seance Ring, `ring.attune.1`);
  - Ember x6 (Humanity x4 + Twin Humanities, which count 2);
  - Large Soul of a Deserted Corpse x3 (DSR Large Soul of a Lost Undead, worth 400);
  - Large Titanite Shard (DSR Green Titanite Shard).
  - The soul items now map by soul value: Soul of a Nameless Soldier x4, Large Soul of an Unknown Traveler x2 and Soul of
    an Unknown Traveler. Before, they were Large Soul of a Nameless Soldier x2 and Soul of a Nameless Soldier, matched by name.
  - DSR Twinkling Titanite x4 is now **Titanite Scale** x4 (`upgrade.unique`). It was Twinkling Titanite.
  - Equipment unchanged: Battle Axe +2, Dragon Crest Shield, Havel's Ring, Blue Tearstone Ring.
- **Step 3, DSR (slot 5, MWP):**
  - souls **0 -> 100**: 2 Fading Souls converted by value;
  - Ring 1 is now **Tiny Being's Ring** (from DS3 Life Ring). It was empty;
  - new items: Twinkling Titanite (DS3 Titanite Scale), Humanity (DS3 Ember), Soul of a Lost Undead x2 and Lloyd's
    Talisman x2;
  - 13 -> 18 entries.
- **Step 4, DS2 (slot 3):**
  - Ring 1 is now **Royal Soldier's Ring** (from Havel's Ring). It was empty;
  - new items: Ring of Soul Protection, Southern Ritual Band, Human Effigy x6, Poison Moss x3 and Large Titanite Shard;
  - **Feather Arrow x16 as Echoes of Lordran row 66020000**. This is a mod row with no vanilla name: `dsc show` lists it as
    `<no name, id 66020000>`;
  - 44 -> 51 entries.
- **All targets:** the slot's own Darksign and Black Separation Crystal are displaced, and the master's copies are written
  instead. Kept items: 5 -> 3 in DS3, 12 -> 10 in DS2, 3 -> 1 in DSR. Displaced: 6 -> 8 in DS3, 12 -> 14 in DS2, 5 -> 7 in DSR.

**Consequences for Michael's in-game test** (the plan in `milestone2-results.md`, "Recommended in-game test"):

- Use the new files, or make them with the same `dsc` commands.
- Check what changed, in addition to the old checklist:
  - step 3: souls 100 and Tiny Being's Ring;
  - step 4: Royal Soldier's Ring;
  - steps 1 to 4: a Darksign is present.
- **Step 4 now needs Echoes of Lordran loaded.** The file holds a 66M arrow row. What vanilla DS2 does with an unknown goods
  id (drop it, show nothing, or crash) is **unknown**.
  - To test vanilla DS2, make the DS2 file with `--no-mods`. Observed with `--dry-run`: Feather Arrow is then vaulted
    ("exists in Ds2 only with Michael's mod (66020000); mod items are off"), and the plan holds 50 entries.
  - The full command is `dsc migrate DRAKS0005.sl2 --slot 4 --to DS2SOFS0000.sl2 --target-slot 3 --last-played --no-mods --out ...`.

## The `dsc` transcripts

Script: `scratch/round3/run-dsc.sh`. Transcripts: `scratch/cli/transcripts/NN-*.txt`. The milestone-2 transcripts,
extracted from `milestone2-results.md`, are in `/tmp/round3-before/m2transcripts/`.

| Runs | Result, compared with milestone 2 (observed) |
|---|---|
| 01-09, 12 (import / write / migrate) | Same exit codes, same self-check counts, all PASS. Output hashes: `mikebtc-ds3` `da930387`, `mikebtc-ds3bc` `4b2fb45c`, `mikebtc-ds2` `c4fa9edc`, `mwp-dsr` `a2acd6c5` (= the matrix files above), `mikebtc-home` `48b28c5c` (= `DRAKS0005.sl2`). |
| 10, 11, 13, 15, 17 | Refusals: byte-identical text and exit codes (6, 6, 5, 4, 6). |
| 14 (DSR `--last-played` on slot 4) | Still refused by the DSR writer (exit 5). |
| 16 (wrong `--character` link) | Same text and exit 5. Only the input launcher file's SHA-256 differs, because the file content changed (below). |

What differs inside the successful transcripts:

- **Import (01).** The master holds **58** shared items instead of 55: goods 16 -> 19, with Black Separation Crystal,
  Darksign and Eye of Death x3 added.
- **Item keys are now standard ids**, for example `restore.living`, `soul.2000`, `ring.equip-load`.
- **Item names.** dsc shows the standard's `std_name`, not the item's own name in the source game. Examples:
  - DSR Humanity is shown as "Ember (restore living form) x4";
  - DSR Darkmoon Seance Ring as "Saint's Ring";
  - DSR Twinkling Titanite as "Titanite Scale";
  - soul items as "Soul item worth 2000 souls".
  - This is documented as open in `migration.md` 7 ("Display names"). In a DSR import it reads as if the save held another
    game's items (observed).
- **Plan line count.** "N held after the write: A from the master, B kept" no longer always adds up: 48 = 46 + 3 - 1 in DS3,
  51 = 42 + 10 - 1 in DS2. Two master stacks (Humanity and Twin Humanities) land on one target id and are merged into one
  held entry (inferred from the merged-stack rule, `migration.md` 1.0; observed: one Ember x6 / Human Effigy x6 entry).
  The self-check "held inventory equals the plan" passes.

## Failures and defects found in this run

None in the build or the tests. Every refusal above is the expected behaviour. Two defects are outside this run's scope:
nothing was changed for them, and they are reported here.

1. **A `dsc` published outside the repo crashes (observed).** I copied `src/dsc/bin/Debug/net10.0` to `/tmp` and ran
   `dsc import` there. It ends with an unhandled `FileNotFoundException` and exit 134:
   `data/items/standard/item-standard.tsv ... not found next to .../app/data/items/master-items.tsv or above`.
   - Cause: `src/dsc/dsc.csproj` copies only `master-items.tsv` and `conversions.tsv`.
   - Fix: the csproj also needs `standard/item-standard.tsv`, `standard-overrides.tsv` and `key-aliases.tsv`.
   - The README claims "the build copies ... so `dsc` runs from any folder". Inside the repo it works, because the catalog
     is found above the app folder (observed).
   - A deployed launcher that loads `ItemCatalog` would fail the same way (inferred).
2. **A DSR slot full of noise crashes every `dsc` command (observed by the saveapi verifier, not re-run here).**
   `DsrSaveReader.ReadSlot` throws `OverflowException` (`stats.Sum`, `DsrSaveReader.cs:184`) and exits 134. Core's
   `ReadEach` now catches it; dsc's own catch lists do not.

## Open items

Collected from the three verifications and this run. Details are in the linked documents.

**Item standard** (`migration.md` 7):

- **A first write displaces the slot's Darksign and Black Separation Crystal**, and the slot's own `native` quest items
  (Dark Sigil, Loretta's Bone, Smelter Wedge, Soul of a Giant...). Observed in every matrix run. Every character here has a
  Darksign, so the master's copy is always written. A master without one would leave the slot without a Darksign (inferred).
  `world` vs. shared is the standard owner's call; nothing is checked in game.
- **Launcher file `formatVersion` is still 1**, although quantities are now in standard units and links carry `SlotOwn` and
  `Conversion`. A build from before the standard would misread a new file without refusing it (inferred). Bumping the
  version touches README and `SaveWriteStep`.
- **Standard choices to confirm in game:**
  - DSR Twinkling Titanite <-> DS3 Titanite Scale (`upgrade.unique`);
  - Humanity -> Ember / Human Effigy;
  - Darkmoon Seance Ring -> Saint's Ring / Southern Ritual Band;
  - soul items by value;
  - the DS2 Echoes arrows (66M);
  - the soul-value conversion.
  - List: `migration.md` 6, item 7 and 8.
- **Display names** are the standard's names, not the native ones (see the transcripts above).
- **Per-row hold caps** are unknown: every stack is capped at 99 (DSR ammo 999).
- **Fragile code:**
  - `ItemStandard.VanillaFromRowNames` treats every row as vanilla when `data/ref/rownames` is missing (inferred);
  - `ItemCatalog.Merge` keys its claimed ids without the item family (inferred; harmless today).
- **Same-game moves** keep one link per game: after DS3 slot 1 -> DS3 slot 2, slot 1 needs a read-back first (observed,
  existing design).

**Core save API** (`research/core-saves-api.md`):

- **`CharacterIndex`** flags only DS3 slots and DSR slots without an anchor. A DS2 slot the full reader would fail on is
  not flagged (inferred).
- **`SaveLocations`** files any non-game `.sl2` under mod saves, including vanilla DS2's `DARKSII0000.sl2` (inferred).
- **`core-saves-api.md`** still says 17 tests (now 18) and does not describe the DSR Problem flag. README has no
  `Core/Saves` row.
- **Unchecked on Windows:**
  - `SHGetKnownFolderPath`;
  - the DS2/DS3 hex folder names;
  - where Bonfire Collection keeps its save;
  - the `.co2` extension and `ForProfile`.
- **The DS2 class table is still copied** in `Migrator.cs` (`MigrationSaves.Ds2ClassIds`) and in Launcher.Model
  `CharacterLoader.cs`.

**Launcher save sync** (`research/launcher-save-sync.md` 9):

- **Online modes play another file.** Seamless Co-op uses `.dscol` and the private server `.ds3os`, but the sync writes and
  reads back the retail `.sl2`. The call site should pass `MultiplayerHub.SavePathFor`. A mode switch then needs a per-mode
  link or a relink rule (inferred).
- **`data\ref` defect.** The build output's `data\ref` holds only paramdefs, so the DS3 reader and writer defaults lose the
  mod-row names. The ids are unaffected (observed).
  - Only `SaveWriteStep.DefaultWriter` has a workaround.
  - The proper fix belongs in Core `RepoPaths` or the csproj copy step.
- **Core `Migrator.Plan` does not compare souls** in `UnsyncedChanges`. The launcher's record check covers only launches made
  through the launcher.
- **Decision for Michael:** a missed read-back of another game only warns. Aborting the launch would be safer.
- **Minor:**
  - save backups are pruned per game, not per file;
  - `SameCharacter` accepts a name prefix;
  - two restore paths cannot be injected on Linux as root.

**Carried over from milestone 2, unchanged:**

- DS2 slot 4 is refused at import.
- No empty slot can be a target.
- DSR `MakeLastPlayed` is refused for slots 1-4 until the in-game check. DS2's is inferred.
- Attuned spells are not written.
- Inferred Echoes ids are vaulted by default.
- The `milestone2-results.md` "Needs in-game check" list still applies. No written save has been loaded in a game.

## Reproduce

```bash
dotnet build DSCollection.slnx --no-incremental                # 0 errors
dotnet test DSCollection.slnx                                  # 163 + 48; rewrites scratch/migrations (about 2 min)
scratch/round3/run-dsc.sh                                      # the 17 dsc commands -> scratch/cli/transcripts
sha256sum scratch/migrations/{dsr-4-to-ds3,dsr-4-to-ds3bc,ds3-1-to-dsr,dsr-4-to-ds2}.sl2
```
