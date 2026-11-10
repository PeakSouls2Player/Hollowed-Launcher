# Migration: one character across DSR, DS2 and DS3

**Status (milestone 2, catalog and migrator).** The item catalog, the upgrade and infusion rules, the master character
file and the migrator (`Import`, `Plan`, `ReadBack`) are built and tested. That includes the 14 real characters in
Michael's four saves, which were opened read-only and are unchanged (SHA-256 checked before and after the test). The
migrator never writes a save. It produces a `WritePlan` for the per-game writers (`ISaveWriter`, other threads). Nothing
here has been loaded in a game yet. Everything that only the game can confirm is under "Needs in-game check".

**Item standard (2026-10-30).** Goods, rings, ammo and covenant items now come from the cross-game item standard,
`data/items/standard/item-standard.tsv` (another thread's output, built from the real params; read only here). Weapons,
shields, catalysts, armor and spells stay on `master-items.tsv`. Section 1.0 has the rules. On the real saves, 75 of the
109 goods/ring/ammo entries the old catalog vaulted across the matrix are now written, and every round trip is still exact.

**Item standard update (2026-10-30, commit `e13f83e`; round 4 here).** The standard's owner added a `max_num` column (the
hold cap per native row), made King's Ring, Covenant of Artorias and 16 quest items rule `world` (14 of them under new std
ids), and regenerated the DSR rows from Michael's patched DSR params (Estus Shard goods 2700 is a normal row). What changed
here (section 1.0, paragraphs marked round 4): both lines of `standard-overrides.tsv` are gone (the standard agrees now), the renamed std ids
have aliases (`standard-renames.tsv`), hold caps come from `max_num` (capped at the writers' stack limits), launcher files
get a one-time upgrade from formatVersion 1 to 2 (section 3), and the full migration matrix still round-trips exactly
(section 5). **Edits outside this thread's files are still to be applied** for the hold caps and the version bump to
take effect: `Migrator.cs`, `LauncherCharacter.cs` and one assertion in `SaveFilesTests.cs` (section 7, "Pending edits").

Labels follow Michael's REA method:

- **observed**: seen in the data in this repo (row names, Michael's tables, his saves).
- **inferred**: derived from observed data by a rule that nothing has confirmed.
- **unknown**: not known.

| File | What it is |
|---|---|
| `data/items/standard/item-standard.tsv` | The item standard: one row per (standard item, game, native item) for goods, rings, ammo and covenants. **Another thread's file**: read here, never edited. Bad rows are reported (section 1.0), not fixed. |
| `data/items/standard-overrides.tsv` | Ours, hand-edited: a standard item whose rule we override, with the reason. **Empty since round 4**: its two rows (King's Ring, Covenant of Artorias) are rule `world` in the standard now. The file stays because `ItemCatalog.Load` requires it. |
| `data/items/standard-renames.tsv` | Ours, hand-kept: std ids an earlier standard had -> the id that replaced them (16 rows from `e13f83e`, e.g. `goods.ds3.loretta-s-bone` -> `world.ds3.loretta-s-bone`). The builder turns each into a `key-aliases.tsv` line. |
| `data/items/master-items.tsv` | The catalog of weapons, shields, catalysts, armor and spells (plus the gestures the standard leaves out). One row per canonical item. It is **generated**, so do not edit it by hand. |
| `data/items/key-aliases.tsv` | Generated: old goods/ring/ammo keys -> standard ids, for launcher files written before the standard, renamed std ids (from `standard-renames.tsv`), and the inferred Echoes ids the standard lacks. |
| `data/items/coverage.tsv`, `unmapped.tsv`, `conversions.tsv` | Generated next to it: coverage per direction and category, every item without a target, and Michael's closest-item suggestions |
| `data/items/manual-links.tsv` | Hand links and blocks (empty so far). This is the only items file meant for hand edits. |
| `src/DSCollection.Core/Migration/ItemStandard.cs` | Loads the item standard and the overrides, and turns each standard item into a catalog row |
| `src/DSCollection.Core/Migration/ItemCatalog.cs` | Loads master-items.tsv + the standard, looks up a game id (reader conventions), and gives each row's hold cap (`CatalogItem.HoldCap`, `ItemCatalog.HoldCapOf`) |
| `src/DSCollection.Core/Migration/ItemCatalogUpgrade.cs` | The one-time launcher-file upgrade, formatVersion 1 -> 2 (`UpgradeLauncherFile`, section 3) |
| `src/DSCollection.Core/Migration/ItemCatalogBuilder.cs` | Builds the TSVs from `data/ref` |
| `src/DSCollection.Core/Migration/UpgradeRules.cs` | Reinforcement maxima, level mapping and the infusion table |
| `src/DSCollection.Core/Migration/LauncherCharacter.cs` | The master character and its versioned JSON file |
| `src/DSCollection.Core/Migration/Migrator.cs` | `Import`, `Plan`, `ReadBack`, plus `MigrationSaves` (class byte, read-only) |
| `tests/DSCollection.Core.Tests/Migration/` | 73 test cases: `ItemStandardTests` (15, the standard's rules), `ItemStandardUpdateTests` (6, the round-4 update), `LauncherFileUpgradeTests` (4, version 1 -> 2), `DsrUnreadableSlotTests` (6, the DSR reader fix of round 4, kept here because this thread owns only this folder), and the catalog, migrator and save tests. The catalog and standard tests need no saves. The save tests skip when `data/saves` is absent. `DSC_MATRIX_PRUNE=1` makes the matrix delete each run's `.sl2` outputs once checked (about 850 MB otherwise), except the four in-game test files. |

To regenerate the catalog after `data/ref`, the item standard or the builder changes, run
`DSC_REGEN_CATALOG=1 dotnet test --filter CatalogFilesAreUpToDate`. Without the variable, the same test fails when the
committed files are out of date.

## 1. The item catalog

### 1.0 The item standard: goods, rings, ammo and covenants

`ItemCatalog.Load` reads `master-items.tsv` and then `data/items/standard/item-standard.tsv` (next to the catalog as
`standard/item-standard.tsv`, else found above the app folder), `standard-overrides.tsv` and `key-aliases.tsv` (same search).
All three are required: a missing one is a `FileNotFoundException`, not a silent fallback (without the overrides King's Ring
and Covenant of Artorias would quietly become shared again). Each standard item (`std_id`) becomes one catalog row whose
key is the `std_id` (`ring.equip-load`, `soul.2000`, `covenant.darkmoon`). A master row of the goods/ring/ammo families that
shares an id with the standard is dropped; the builder no longer writes such rows (only the 68 gesture rows, which the
standard leaves out, stay in `master-items.tsv`). The standard's header says how to read it; this is how the migrator uses it
(observed in the file unless marked):

| Column / value | Use here |
|---|---|
| key `(game, native_kind, native_id)` | Native items are indexed per game **and family**: DS1 and DS3 goods and ring ids overlap (goods 100 White Sign Soapstone, ring 100 Havel's Ring). A duplicate key is refused at load. The family is the one the save reader reports: DS3 covenants are read as `Other` (ring family), DS2 Echoes arrows 66M as `Goods`. |
| direction `both` | Read and written: the row the standard item is written as in that game. |
| direction `in` | Read only (a mod duplicate or variant, e.g. DSR Twin Humanities, Green Titanite Shard): recognised, written only back into its own game (origin rule). |
| direction `tier` | A "+N" row (ring tiers): a +N item is written as the target's +N row, else the highest tier below it, else the base row (reported as `ring tier`; the master keeps the +N and it comes back). |
| direction `new-row` | The game has no row yet: the item waits in that game's stash (vault) with that reason. |
| `units` | A stack is held on the master in standard units: one Twin Humanities = 2 units of `restore.living`. A target item of u units takes `units / u` items; the rest stays on the master. |
| `max_num` | (Round 4; optional, read by header name.) How many of that native item a character holds: the hold cap of a planned stack (below, "Hold cap and overflow"). A file without the column still loads (no cap from the standard). |
| rule `same` / `merge` | One standard item: written 1:1 as the target's `both` row (merge: several native items read as one). |
| rule `native` | Exists in one game: it travels with the master and waits in the stash (vault, `Held`) in the other games. |
| rule `value` (`soul.N`) | Soul items, matched by soul value N. If the target has an N-soul item it is written 1:1. If not, the value of all such stacks is converted **greedily** into the target's own soul items (largest first, within the hold cap) and the remainder is added to the souls written. The original stacks stay on the master in the target's stash, and the conversion is recorded on the link (`GameLink.Conversion`). |
| rule `world` | Key and progress items: game-bound. The target keeps its own exactly; nothing is copied. |
| rule `owned`, category `estus` | Game-bound, as Estus was before: each slot keeps its own flasks, shards and bones exactly. The held `estus.shard` / `estus.bone` counts are recorded on the master as information only (`GameHistory.EstusItems`; the spells thread owns Estus). |
| rule `owned`, other categories | The attunement rings (`ring.attune.1/2`, `ring.northern-ritual`), Ashen Estus Ring and Hidden Blessing: written 1:1 by the standard's rows, with a needs-in-game-check line naming the owner (a choice made here, **inferred** from the rows being `both`; the spells thread may change their effect). |
| `owner`, `confidence`, `balance`, `notes` | Kept on the row (`StandardInfo`) and shown in reasons; not used for decisions. |

**Mod rows.** The standard was built from the DS2 Echoes of Lordran regulation and the DS3 Bonfire Collection params. A DS2
or DS3 row without a vanilla Smithbox row name is a mod row (`ItemStandard.VanillaFromRowNames`). Observed: the 8 DS2 Echoes
arrows 66000000-66120000 are the only ones (4 `both`, 4 `in`). They are written only with `AllowModItems` (default true) and
listed as needs in-game check, like Bonfire Collection weapons. Every DS3 row of the standard is a vanilla row. **DSR rows
are never mod rows** (round 4): the standard's DSR rows come from Michael's patched DSR params, the DSR he plays, and DSR has
no mod id column. Observed: Estus Shard goods 2700 (added by his DSR patch) is the only DSR row without a Smithbox row name;
before round 4 it was read as a mod row and the catalog row `estus.shard` had no DSR id. It is a normal DSR row now
(`DsrEstusShard2700IsANormalDsrRow`). It is Estus (rule `owned`): kept in the slot exactly and counted on the master
(`GameHistory.EstusItems`) as before.

**Inferred Echoes ids.** The old catalog inferred 50 DS2 Echoes goods ids (52M + 1000 x DS1 id). They have no row name, so
the standard (built from named rows) lacks them. They are kept on the standard item as read-only DS2 rows (from
`key-aliases.tsv`, column `ds2_inferred_id`), so Michael's DS2 slot 4 still reads 54014000 as DS1 Key to Depths (`world`,
kept in its slot). They are written only with `WriteInferredModIds`, as before.

**Hold cap and overflow.** Stacks that land on the same target id are merged into one planned stack, and each entry's share is
recorded on the link. Above the target's hold cap, the shares read in the target game stay whole and the other shares are held
back. The rest stays on the master (in the stash) and is added again on read-back.

The hold cap of a target row (`ItemCatalog.HoldCapOf`, round 4) is its `max_num` in the standard (observed: from the params),
but never more than the target writer accepts in one stack it adds (`ItemCatalog.WriterStackCap`, observed in the writers:
DSR ammo 999 and every other DSR stack 99, from DSRSave's MaxStackCount that `DsrSaveWriter` checks; DS2 99, `Ds2SaveWriter`
"alfizari's editor caps every stack at 99"; DS3 99, `Ds3SaveWriter.MaxHeldStack`). A row without `max_num` gets the writer's
cap, which is what was assumed for every row before (99, DSR ammo 999). Examples (observed in the standard): DS3 Firebomb 20,
Green Blossom 10, Pine Resins 5, Dragonslayer Greatarrow 50; DS2 Iron Arrow `max_num` 999 is capped at 99 by the DS2 writer.

The first matrix run with `max_num` alone (no writer cap) failed 2 runs and 2 chains (observed): Plato's 108 and 118 DSR
Standard Arrows were planned into DS2 Iron Arrow (`max_num` 999) and `Ds2SaveWriter` refused the stack ("quantity 108 outside
1-99"). Capping at the writer's limit fixed it; nothing else in the matrix changed (section 5).

**Read-back of a merged stack.** The slot's count of that id is split back over the shares: a shortfall comes first off the
entries read in that game, then the others, then the soul conversion; an excess goes to an entry read in that game (else the
first). A changed share becomes native to that game; an untouched one keeps its origin, so it goes home exactly.

**Soul-value conversion on read-back.** Untouched (the converted items are all there and the souls are at least the souls
added): the added souls are taken out again and the converted items are not the master's, so the originals go home exactly.
Used (a converted item is gone, or the souls fell below the souls added): the conversion is **settled**. The originals leave
the master, what is left of the converted items becomes the master's (native to that game), and the souls stay as held.
Value is kept either way.

**Exception: a slot's own multiplayer items.** On the first write over a slot, the slot's own items of standard rule `native`
and category `multiplayer` (DS3 Way of White Circlet, Forked Pale Tongue, Proof of a Concord Well Kept; DSR Orange Guidance
Soapstone, Purple Coward's Crystal; DS2 Small White Sign Soapstone) stay in the slot like game-bound items and are never the
master's (`GameLink.SlotOwn`). Why (observed): the DS3 writer keeps Way of White Circlet when the plan drops it, because one of
the six unknown extra item records after the quick slots points at it; displacing it gave a plan the writer cannot write
(every DSR and DS2 -> DS3 run of the matrix failed its verify step until this exception). When the master holds that item
itself (a DS3 character going to another DS3 slot, e.g. `DS30000.sl2` -> `BonfireCollection.sl2`), the master's copy is
written and the slot's copy goes to the Displaced vault: keeping both listed goods 119 twice, which the DS3 writer refuses
("item 0x40000077 is listed 2 times"; observed in the verification run, fixed there,
`AMasterWithItsOwnCircletTakesTheSlotsPlaceInAnotherDs3Slot`).

**Overrides (`standard-overrides.tsv`).** Empty since round 4. Its two lines made `ring.ds2.king-s-ring` and
`covenant.ds1.covenant-of-artorias` (rule `native` then) `world` here: as shared items, the first write over a slot would have
moved the slot's own ring to the Displaced vault and locked that slot out of the King's Gates or the Abyss (audit fix 3 below).
The standard agrees now: they are `world.ds2.king-s-ring` and `world.ds1.covenant-of-artorias`, rule `world`
(`KingsRingAndCovenantOfArtoriasAreWorldInTheStandardSoTheOverridesAreGone`). The loader reports an override whose std id is
gone, or whose rule the standard already has ("remove the line").

**Renamed std ids (round 4).** The update renamed 16 std ids of items it made `world` (`goods.ds1.black-eye-orb` ->
`world.ds1.black-eye-orb`, `ring.ds2.king-s-ring` -> `world.ds2.king-s-ring`, ...; the rows match on game, native kind and id,
observed in the diff `e13f83e~1..e13f83e`). A launcher file written with the first standard can hold the old ids, so
`standard-renames.tsv` lists them and the builder adds one `key-aliases.tsv` line each. The old catalog's keys (before the
standard) are aliased to the new ids directly (`kings-ring` -> `world.ds2.king-s-ring`). Two items changed rule without a new
id: `tool.dark-sigil` (DS3) and `tool.soul-vessel` (DS2).

**Old launcher files.** The one-time upgrade to formatVersion 2 (section 3, `ItemCatalogUpgrade.UpgradeLauncherFile`) does
what this paragraph describes, plus the round-4 step for items that became `world`. Files written before the standard hold old
keys (`havels-ring-plus-2`, `humanity`). `Plan` and
`ReadBack` rename them through `key-aliases.tsv` (and count a Twin Humanities stack in units). Four old rows were split by the
standard and have one alias per game, chosen by the game the entry was read from: Soul of a Nameless Soldier (DS1/DS2 800,
DS3 2000: the old catalog linked them by name, a value false friend), its Large form (1000 / 3000), Twinkling Titanite
(DS1/DS2 `upgrade.unique`, DS3 `upgrade.boss`) and Dragon Scale. Items that were game-bound and are shared now (Darksign,
Black Separation Crystal, the DS3 covenants, Way of White Circlet...) are in an old link's vault `NativeOnly`, not in its
snapshot: they were never the master's. `Plan` and `ReadBack` make them the slot's own (`GameLink.SlotOwn`), so the slot
keeps them exactly as before and reads as unchanged (`ItemsALinkedSlotKeptAsGameBoundBeforeTheStandardStayTheSlotsOwn`).
Before this fix (verification run, observed on 30 launcher files written by the HEAD build for every matrix run): every
linked slot read as changed, every home plan was refused, and a read-back made the slot's copies new master entries ("new in
Ds3: Darksign x1"; inferred: one Darksign more per linked slot once each is read back). With it, all 30 read back unchanged
and go home exactly.

**Rows reported to the standard's owner** (not edited here; labels as in this doc):

- Resolved by the update of 2026-10-30: King's Ring and Covenant of Artorias are `world` (the overrides are gone), and so are
  all the progress and quest items listed here before (DS3 Dark Sigil 490, Loretta's Bone 2118, Ritual/Divine Spear Fragment
  650/651, Roster of Knights 108, Black Eye Orb 115; DS2 Soul Vessel, Smelter Wedge, Soul of a Giant, Soul of Nadalia, Petrified
  Something, Petrified Egg; DSR Black Eye Orb 115/116, Book of the Guilty, Servant Roster, Indictment). Observed in the diff.
- **New: DSR ammo `max_num` 99 looks wrong.** All 14 DSR ammo rows have `max_num` 99, but DSRSave's items.json gives
  MaxStackCount 999 for each of them, and Michael's DSR save holds 108 and 118 Standard Arrows (Plato, slots 1 and 3; observed
  with `dsc show`). Every DSR goods and ring row's `max_num` equals DSRSave's (observed, 0 differences). The migrator follows
  `max_num` (99): conservative, so a stack from another game is held back above 99 instead of 999, and nothing is lost;
  a stack read in DSR is never cut (origin rule).
- DS2 ammo `max_num` 999 (18 rows) is above what `Ds2SaveWriter` writes (99). That is the writer's limit, not a standard defect;
  the migrator caps at the writer (above). Whether DS2 really holds 999 arrows is unknown here.
- `upgrade.t2` merges DSR Green Titanite Shard (direction `in`) with Large Titanite Shard: a DSR Green Titanite Shard is written
  as a DS3 Large Titanite Shard (inferred to be a different material: DS1 Green Titanite feeds the elemental paths).
- `world.ds1.lord-soul` (2500/2501), `world.ds1.bequeathed-lord-soul-shard` (2502/2503), `world.ds3.tower-key` (2013/2015) and
  `world.ds3.cinders-of-a-lord` (2123-2126) have several `both` rows in one game. Harmless here (world items are never
  written), but `both` means "the row written".
- (Round 3: "the standard has no `maxNum`". Resolved: the `max_num` column, round 4.)

### 8. Audit (milestone 2, adversarial check of the catalog and the migrator)

**What was checked, against what (observed unless marked):**

- **Every id against the row names.** Every `dsr_id`, `ds2_id` and `ds3_id` resolves to a row of the right param. None is missing.
- **Michael's tables, row by row.**
  - All 242 `shared` rows of `ds1-to-ds2-item-map.tsv` give the same DS2 id in the catalog, as the primary id or an alternate.
  - All 777 non-developer rows of `ds2-weapon-rows.tsv` and `ds2-armor-rows.tsv` give the same `ds3_mod_id`. The exceptions are 25 rows: recolor or alternate rows that read as their primary item (documented above), plus fists, ladder and NPC rows.
- **All 401 name-matched DS3 ids, by hand.** That is 123 armor pieces, 76 weapons, 35 shields, 9 catalysts, 56 spells, 48 rings, 41 goods and 13 ammo.
- **DS3 existence lists** (Colony Guide item lists, web). All 116 DS3 rings, all 19 DS3 ammo and all 222 DS3 weapons and catalysts in the catalog are in-game items. The only extra is Giant Door Shield, which is a shield. DS3 spells: every catalog id is in the list of 105, except the four cut ids above. Iron Flesh is missing from that list but is obtainable (Fextralife "Iron Flesh").
- **Same-name false friends** (wiki checks):
  - DS2 Rusted Coin = DS3 Rusted Coin: both raise item discovery (Fextralife).
  - DS3 Armor of Favor set exists: Shrine Handmaid, after the Ring of Favor (Fextralife).
  - DS3 Black Iron set exists: after Knight Slayer Tsorig (Fextralife).
  - Ring effects across games (Havel's, Dusk Crown, Leo, Calamity, Sun's First Born, the clutch and bite rings): the same concept in each game.
- **DSR reinforcement maxima against DSRSave items.json.** All 166 DSR weapon-family rows agree, except Straight Sword Hilt (infusion) and Crystal Shield (no reinforcement). Both are now taken from DSRSave.
- **DSR catalog completeness against DSRSave.** Every weapon, armor, ring and goods row DSRSave lists has a catalog row, except the bare-hand and naked rows, which the readers skip, and 370000 (no row name).

**Defects found and fixed:**

1. **Cut spells were writable.** DS3 Dark Orb and Combustion had DS3 ids with no goods row. DSR/DS2 Dark Orb and Combustion going to DS3 would have been written as items that do not exist. They now go to the DS3 vault.
2. **17 DS1 boss-soul weapons were dropped** from the catalog, as "boss-variant rows". A DSR save holding one read it as unknown, so it could never travel. It now has a row.
3. **Two progression rings were shared:** DSR Covenant of Artorias and DS2 King's Ring. A first write over a slot would have displaced them and locked the slot out of the Abyss or the King's Gates. They are now game-bound and kept. (The item standard makes them `native` again; `standard-overrides.tsv` keeps them `world`, section 1.0.)
4. **The equipment of vaulted items was lost on a round trip.** Read-back now keeps the master's choice for a slot left empty because its item was vaulted.
5. **Untouched stacks lost their origin on read-back**, so going home applied the inferred stack limit, for example 150 shards -> 99. They now keep the origin.
6. **Boss-weapon variant digits read as infusions** (856400 "Magic") are ignored when the item changes game.
7. **Humanity's primary DSR id is now 500**, the holdable row (it was 350).
8. **Giant Door Shield is now a shield**, not a weapon.

**Still open (not fixed here; labels as above):**

- DS1 boss weapons have no DS2 or DS3 link. Michael's table does not list them. DS1 Chaos Blade and Dragonslayer Spear share a name with the DS2/DS3 items. A `link` row in `manual-links.tsv` (ds2 id first) would join them if Michael says they are the same item (unknown).
- Renamed same items are not linked, for example DS1 Ring of the Sun Princess vs DS3 Sun Princess Ring, DS1 Spell Stoneplate Ring vs DS3 Magic Stoneplate Ring, and DS1 Ring of Favor and Protection vs DS3 Ring of Favor. Each is a `manual-links.tsv` candidate for Michael (inferred same concept).
- DSR transformation armor rows Dragon Head/Body/Arms/Legs (1000000-1003000) are in Michael's table as `new` and name-match DS3 rows. DSRSave does not list them as player items, and nobody holds them. They are harmless, but probably not items.
- The DSR reader (not a file this thread owns) reports the boss-weapon variant digit as an infusion (856400 = "Magic"). The DSR writer then refuses to write that record back ("this weapon cannot be infused"), so the origin rule cannot write it home. This needs a reader fix (`DsrItemNames.InfusionOf` for non-infusable rows).
- DS3 bows and catalysts are still assumed +5 (a documented lossy step). A DS3 reinforcement table would remove it.

## Sources, in build order

1. **Smithbox row names**, `data/ref/rownames/{DS1R,DS2S,DS3}` (observed). These give every game's item list and English names.
   - Junk, debug, NPC and placeholder rows are dropped (`ItemCatalogBuilder.IsJunkName`). The same goes for the bare-hand and "naked" rows the readers already skip.
   - A spell is an item only when its goods row exists (spells are held as goods rows of the same id). DS3 has Magic rows without one for Dark Orb 2600000, Combustion 2410000, 3513000 and 3750000 (observed); these are cut spells that no save can hold, so they are not catalog ids. Dark Orb and Combustion are also absent from the DS3 spell lists (Colony Guide's 105 DS3 spells, checked against the catalog). The DSR Magic row 5710 (Karmic Justice's explosion) is dropped the same way.
   - DS1 boss-soul weapons: the row names call them "Smough's Hammer [Club]", "Chaos Blade [Uchigatana]" and so on. The name is cut at the bracket, so the variant rows of one weapon (856000/857000, 1411000-1414000) read as one item. Rows 311000-312799 are the cursed Greatsword of Artorias, a separate item. DSRSave items.json (`DsrItemTable`) lists them as player items, +5 and not infusable (observed).
   - DSR: when one name has several rows, the row DSRSave lists is primary. Humanity is goods 500 there (observed); row 350 has the same name and is now an alternate id.
   - Rows of one game with the same name, family, armor slot and scope become one item. The lowest id is primary and the others become `*_alt_ids`. Examples: DS2 Longsword 1220000 / `[Recolor]` 5600000, and DS3 Estus 150/151.
2. **Michael's `ds1-to-ds2-item-map.tsv`** (785 rows, observed). This table is **authoritative for DS1 and DS2**: the two games are never matched by name.
   - `shared` gives the DS2 ItemParam id (`vanilla-same-item`).
   - `new` means the item exists in DS2 only with Echoes of Lordran. The table gives no id for these (see 1.4).
   - `system-map` becomes a closest-item conversion (see 1.6).
   - `system-drop`, `system-new` and `skip-gesture` make the item game-bound. Two exceptions stay shared consumables: Purging Stone and Transient Curse.
   - `via-spell` rows are skipped. The spell's Magic row carries the mapping.
   - DSR weapon rows that his table leaves out are dropped when they are ghost, design or variant rows (observed in the build log). **Exception (audit fix):** his table leaves out all 17 DS1 boss-soul weapons (Smough's Hammer, Chaos Blade, Quelaag's Furysword, Golem Axe, Greatsword of Artorias and its cursed form, Great Lord Greatsword, Abyss Greatsword, Dragon Bone Fist, Dragonslayer Spear, Moonlight Butterfly Horn, Lifehunt Scythe, Darkmoon Bow, Tin Darkmoon Catalyst, Manus Catalyst, Crystal Ring Shield, Greatshield of Artorias). They are player items in DSRSave items.json, so they are kept as DSR-only rows. No DS2 id is known for them, and none is linked to DS2 or DS3: the DS2/DS3 Chaos Blade and Dragonslayer Spear stay on their own rows, because only Michael's table links DS1 to DS2. Their keys end in `-dsr` when the name was already taken (`chaos-blade-dsr`, `dragonslayer-spear-dsr`, `lifehunt-scythe-dsr`), so existing keys did not change.
3. **Michael's `ds2-weapon-rows.tsv` / `ds2-armor-rows.tsv`** (observed). These give the DS3 row of a DS2 weapon or armor piece in his Bonfire Collection mod, and fill the **`ds3_mod_id`** column (`mod-bonfire`).
   - The armor table is keyed by ArmorParam id. The DS2 inventory and the catalog use ItemParam id = ArmorParam + 10,000,000 (`Ds2SaveLayout.ArmorParamToItemParam`).
   - Developer rows (Japanese names) are skipped. Bonfire Collection's DS2 armor rows are at 120000000+ since 2026-10-30 (they were at 80000000+, colliding with vanilla DS3 Alva rows 80000000-80003000); the builder still logs any vanilla/mod collision as a guard, and none occurs. The self-check test `NoIdIsClaimedByTwoRows` holds this.
4. **Michael's `ds2-item-map.tsv`**. The 3 `same item` rows become `manual` links: Estus Flask Shard = Estus Shard, Soul of a Nameless Soldier, and Seed of a Tree of Giants = Seed of a Giant Tree. Every other row is a closest-item conversion.
5. `data/items/manual-links.tsv`.
6. **Name matching** (inferred): each vanilla DS3 item joins the row whose DSR or DS2 name has the same normalized form. The normalized form keeps lower-case letters, digits and `+`, so "Long Sword" = "Longsword" and "Darksword" = "Dark Sword". This is also the **DS1 -> DS3 chain through DS2**. For example, Battle Axe DSR 701000 -> DS2 2010000 (Michael) -> DS3 7010000 (name). There are 401 name-matched DS3 ids. The rules:
   - Same item family: weapon, armor, ring or goods. Spells match only spells, ammo only ammo, and armor only the same slot.
   - **Game-bound items are never matched by name.** These are the false friends. For example, DS2 Tower Key 52400000 is not DS3 Tower Key 2013, and DSR Estus +1 is not DS3 Estus+1. The test `GameBoundItemsNeverLinkByNameFalseFriends` holds this.
   - When several rows match, the row with the most games wins (the DS1 -> DS2 chain). A tie is left unlinked and logged.
   - Reviewed by hand and accepted: same-name items that differ in look or class. Examples: DS3's Knight class set vs the DS1 Knight set, and DS1 Black Knight Greataxe vs DS3 Black Knight Greataxe (its DS3 id 10050000 lies in the halberd id range, but it is a greataxe; the DS3 halberd is the Black Knight Glaive). They share name and lore, so they read as one item. A real false friend found later goes in `manual-links.tsv` as `block`.
7. DS3 items still on their own become DS3-only rows.

### Columns

`canonical_key` (kebab-case, unique), `category` (weapon, shield, catalyst, armor, ring, spell, ammo, goods), `subtype`
(armor slot, bow, and for goods key, estus, progression, gesture, multiplayer, quest, material, soul or consumable),
`scope` (shared or game-bound), `display_name` (DS3 name if any, then DS2, then DSR), `dsr_id`, `ds2_id`, `ds3_id`
(vanilla), `*_source`, `ds2_mod_id` + `ds2_mod_source` (Echoes), `ds3_mod_id` + `ds3_mod_source` (Bonfire Collection),
`*_alt_ids`, `*_max` + `max_basis` (section 2), `notes`.

**Id conventions = the readers'.** These are the same ids `InventoryItem.Id` carries.

| Game | Weapons | Armor | Others |
|---|---|---|---|
| DSR | `base + path*100`. The level is separate, so the catalog key is `id - id % 1000`. | row id, level separate | own param row. DS1 reuses small ids across params (100 = Havel's Ring and White Sign Soapstone), so lookups are per family |
| DS2 | ItemParam id. Upgrade and infusion are separate record bytes. | ItemParam id (ArmorParam + 10M) | ItemParam id. Ring tiers +1/+2/+3 are their own rows. |
| DS3 | `base + infusion*100 + level`, so the key is `id - id % 10000`. Ammo is 400000-499999 as is. | row id | goods, rings and spells as is. Covenant accessories are read as `Other`. |

`ItemCatalog.PlannedId` builds the target id in the same convention, so a writer can compare its read-back field by field.

### Game-bound items (never leave their game)

Goods, rings and covenants: the item standard decides (rule `world`, Estus `owned`, and the two overrides above); the slot
keeps its own copies and nothing is copied across. **Since the standard, these are shared** (they were game-bound below):
Darksign, Black Separation Crystal, the DSR Red/Blue Eye Orbs and Dried Finger, the DS3 covenant accessories (Way of Blue,
Blade of the Darkmoon, Warrior of Sunlight and Blue Sentinels merge with the DS2 seals and the DSR Darkmoon ring), and the
`native` items listed in section 1.0. The list below is the old catalog's (before the standard), kept for the record; for
weapons, armor and spells it still holds. These are observed ids, set in `ItemCatalogBuilder.*GoodsScope`:

- **DSR**: Estus 200-215, Darksign 117, Black Separation Crystal 103, Black Eye Orb 115/116, Fire Keeper Souls 390-396, embers 800-813, keys and progression 2000-2999 (keys, Lordvessel, Lord Souls, Rite of Kindling), Peculiar Doll 384, Covenant of Artorias ring 138 (needed to walk the Abyss to the Four Kings), gestures 9000+, and Michael's `system-*` rows.
- **DS2**: keys 50M-54M, Estus 60155000-030, Estus Flask Shard, Sublime Bone Dust, Darksign, Black Separation Crystal, King's Ring 40510000 (opens the King's Gates and leaves the inventory on a new cycle like a key; Fextralife "King's Ring"), gestures (63M).
- Why progression rings are game-bound: a shared item in a slot is moved to the Displaced vault on the first write over that slot. For these two rings, that would lock the slot out of an area.
- **DS3**: Estus and Ashen Estus 150-211, Darksign, Black Separation Crystal, Roster of Knights, Way of White Circlet, Black Eye Orb, Fire Keeper Soul, Coiled Sword Fragment, Dark Sigil, spear fragments, keys 2000-2999, gestures, and covenant accessories (< 20000).

### Echoes of Lordran ids (DS2, inferred)

Michael's table names 408 DS1 items `new` but gives no DS2 id. **Observed** in his `DS2SOFS0000.sl2`, read with
`Ds2SaveReader`, are three ids with no DS2 row name:

| Id | Slot | Matches |
|---|---|---|
| weapon 7204000 | 2 | 7,000,000 + Balder Side Sword 204000 |
| weapon 8103000 | 4 | 7,000,000 + Gargoyle's Halberd 1103000 |
| goods 54014000 | 4 | 52,000,000 + 1000 × Key to Depths 2014 |

All three are `new` rows in his table. From this the builder **infers** these ids (`EchoesInferredId`):

- weapons and catalysts: 7,000,000 + DS1 id
- shields: 17,000,000 + DS1 id (the milestone brief "7M/17M+" and ds2-re-notes "shields … we use 18M"; no shield has been seen)
- goods: 52,000,000 + 1000 × DS1 id

An inferred id is dropped when it collides with a vanilla DS2 row or falls in another DS2 id range. That leaves 137 inferred ids (`mod-echoes-inferred`). Armor, rings, spells and ammo have no known pattern (unknown).

**Inferred ids are never written by default** (`MigrationOptions.WriteInferredModIds`). They are used to *recognize* Echoes items in a DS2 save on read-back. For example, ACHILLES's 7204000 reads as the Balder Side Sword.

### 1.1 The gear standard: weapons, shields, catalysts and armour (GearPort ports, 2026-11-05)

Michael (2026-11-05): "Cross item game standard". Goods, rings, ammo and covenants follow the item standard (1.0) and spells
follow `spell-ports.tsv`; weapons and armour had no standard yet, so every piece of gear without a vanilla twin went to the
vault although GearPort had already ported it. `data/items/gear-ports.tsv` (GENERATED from GearPort's `out/` map files by
`ItemCatalogTests.CatalogFilesAreUpToDate`, `DSC_REGEN_CATALOG=1`) lists every new row GearPort made, one line per target id:

| Target | Source | GearPort file | Ids |
|---|---|---|---|
| DS3 (Bonfire Collection build) | DS1 | `ds3/ds1-to-ds3-weapons.tsv`, `ds3/ds1-to-ds3-armor.tsv` (`new`) | weapons 60,000,000 + 10,000k; armour 110,000,000 + 10,000*set + 1000*slot |
| DSR (Collection DSR mount) | DS3 | `dsr/weapons.tsv`, `dsr/armor.tsv` (`ok`) | weapons 7,000,000 + 1000k; armour 8,000,000 + 10,000*set + 1000*slot |
| DSR | DS2 | `dsr/ds2-weapons.tsv`, `dsr/ds2-armor.tsv` (`ok`) | weapons 7,500,000 + 1000k; armour 8,500,000 + ... |
| DS2 (Collection pack) | DS3 | `ds2/weapon-rows.tsv`, `ds2/armor.tsv` | weapons 9,000,000 + 1000k; armour 23,4xx,xxx |

Rules:
- **A port is the same item as its source.** `GearPorts.Attach` gives it as the row's mod id in that game (source
  `mod-gearport`) unless the row already has an id there (a vanilla twin, or Bonfire Collection's DS2 row in DS3: the first
  wins, the port is noted in `ItemCatalog.LoadNotes`). The migrator writes it like any mod row: only with `AllowModItems`
  (default on), at **+0** with the level kept on the master (lossy `upgrade` line), and named in "needs in-game check".
- **Writers.** DSR: a port is accepted only with `AllowModIds`; its durability, maximum level and infusability are its
  template row's (`DsrItemTable.FindWeaponFamily` / `Find(1, ..)` fall back to the `template` column); weapon ports take the
  template's infusion paths (GearPort clones +100..+900), armour ports are +0 only (GearPort clones only the base row).
  DS3: DS1 ports are Bonfire Collection mod rows (`Ds3ItemNames.IsModWeaponRow` / `IsModArmorRow`, piece from the thousands
  digit). DS2: unchanged, the pack's ItemParam table (`ds2-item-types.tsv`) already lists all 410 DS2 ports (checked).
- Coverage after the gear standard (observed, `GearPortsTests` + a one-off count over the loaded catalog; vanilla / port / vault):
  DS3 -> DSR weapons 67/97/29, armour 98/212/56; DS3 -> DS2 weapons 63/103/27, armour 67/246/53; DS2 -> DSR weapons 58/162/3,
  armour 58/343/28; DSR -> DS3 weapons 67/48/5, armour 98/137/14. Still vaulted: **DS1 gear in DS2** (no porter since the
  Echoes content left the Collection's DS2, 2026-11-03: 49 weapons, 14 shields, 17 catalysts, 136 armour pieces), **DS3 DLC
  gear in DSR/DS2** (GearPort ported base-game DS3 only), and the pieces GearPort mapped to a "same" counterpart with another
  name (DS3 Sorcerer Hood -> DSR Sorcerer Hat): those are separate catalog rows, so they stay vaulted.

### Coverage (generated, `data/items/coverage.tsv`)

"Shared items" are the shared rows with a vanilla id in the source game. "Mod row only" means no vanilla target exists but Michael's tables give one (Bonfire Collection). "Inferred only" counts items whose only target is an inferred Echoes id. These are vaulted by default and are counted in "vault".

| From -> to | Shared items | Vanilla id | Mod row only | Inferred only | Vault (no writable id) | Mapped |
|---|---|---|---|---|---|---|
| DSR -> DS2 | 636 | 262 | 4 | 86 | 370 | 42% |
| DSR -> DS3 | 636 | 347 | 22 | 0 | 267 | 58% |
| DS2 -> DSR | 1110 | 263 | 0 | 0 | 847 | 24% |
| DS2 -> DS3 | 1110 | 319 | 601 | 0 | 190 | 83% |
| DS3 -> DSR | 994 | 354 | 0 | 0 | 640 | 36% |
| DS3 -> DS2 | 994 | 325 | 4 | 34 | 665 | 33% |

**Round 4 (the standard update, observed in `coverage.tsv` before/after the regeneration):** only goods changed. The 16 quest
items the standard made `world` are game-bound now, so they leave the shared-item counts (DSR 640 -> 636, DS2 1116 -> 1110,
DS3 1000 -> 994) and the vault column; no mapped count changed (they were `native`, which waits in the stash, so none was
mapped before). King's Ring and Covenant of Artorias were game-bound already (overrides). Goods per direction, mapped / items:
DSR -> DS2 51/83 -> 51/79, DSR -> DS3 55/83 -> 55/79, DS2 -> DSR 52/165 -> 52/159, DS2 -> DS3 70/165 -> 70/159, DS3 -> DSR
62/144 -> 62/138, DS3 -> DS2 76/144 -> 76/138. Note: the committed `coverage.tsv` and `unmapped.tsv` were not regenerated
when the standard changed (`CatalogFilesAreUpToDate` failed on HEAD `e13f83e`, observed); they are now.

Mapped / items per category:

| From -> to | weapon | shield | catalyst | armor | ring | spell | ammo | goods |
|---|---|---|---|---|---|---|---|---|
| DSR -> DS2 | 58/120 | 8/42 | 1/21 | 58/249 | 24/39 | 52/72 | 14/14 | 51/79 |
| DSR -> DS3 | 71/120 | 28/42 | 4/21 | 114/249 | 33/39 | 50/72 | 14/14 | 55/79 |
| DS2 -> DSR | 58/223 | 8/74 | 1/27 | 58/429 | 24/74 | 52/106 | 10/18 | 52/159 |
| DS2 -> DS3 | 222/223 | 74/74 | 27/27 | 429/429 | 38/74 | 47/106 | 13/18 | 70/159 |
| DS3 -> DSR | 67/193 | 26/65 | 4/28 | 98/366 | 33/79 | 50/106 | 14/19 | 62/138 |
| DS3 -> DS2 | 63/193 | 15/65 | 6/28 | 67/366 | 38/79 | 47/106 | 17/19 | 76/138 |

Ring, ammo and goods before the standard -> round 3 (mapped / items; round 4 goods are in the table above). Ring counts fell because a ring and its +N tiers are one
standard item now, and covenant tokens and accessories moved between families. Soul items without a same-value item count as
mapped (they are converted by value).

| From -> to | ring | ammo | goods |
|---|---|---|---|
| DSR -> DS2 | 13/40 -> 24/39 | 6/14 -> 14/14 | 44/80 -> 51/83 |
| DSR -> DS3 | 25/40 -> 33/39 | 12/14 -> 14/14 | 39/80 -> 55/83 |
| DS2 -> DSR | 13/121 -> 24/74 | 6/18 -> 10/18 | 44/155 -> 52/165 |
| DS2 -> DS3 | 36/121 -> 38/74 | 7/18 -> 13/18 | 36/155 -> 70/165 |
| DS3 -> DSR | 25/116 -> 33/79 | 12/19 -> 14/19 | 39/138 -> 62/144 |
| DS3 -> DS2 | 36/116 -> 38/79 | 7/19 -> 17/19 | 36/138 -> 76/144 |

The full unmapped list (2,979 lines, one per item and direction; 3,011 in round 3, 3,345 before the standard) is `data/items/unmapped.tsv`. Its patterns:

- **DSR -> DS2**: the 408 Echoes-only DS1 items (unique and boss weapons, DS1 armor sets, DS1-only rings and spells).
- **DS2 -> DS3**: DS2-only rings, spells and goods. All DS2 weapons and armor reach DS3 through Bonfire Collection, except the Binoculars "weapon".
- **DS3 -> DSR / DS2**: DS3-only gear (Lothric, Northern and Deserter sets, the Lothric Knight Sword).
- Goods, rings and ammo: the standard's `native` items (boss souls, Lifegem, Bone of Order, Eye of Death...), noted
  "standard native: waits in the stash".

`conversions.tsv` holds 90 of Michael's closest-item pairs, such as Large Ember -> Titanite Chunk and Strength Ring -> Knight's Ring (119 before the standard: a pair the standard now makes one item, such as Humanity -> Human Effigy = `restore.living`, is dropped, and goods/ring keys follow the aliases). They are many-to-one and cannot be reversed. **The migrator never applies them.** It names the suggestion in the vault reason, so Michael can decide later.

## 2. Upgrades and infusions (`UpgradeRules`)

| Game | Normal path | Infusion | Source / label |
|---|---|---|---|
| DSR | +15 for regular weapons, +5 for special ones. Catalysts cannot be reinforced (0), except the Pyromancy Flame (+15) and the Ascended Pyromancy Flame (+5). Where DSRSave items.json (`DsrItemTable`, the table the DSR writer checks against) disagrees, it wins (basis `dsrsave`, observed): Straight Sword Hilt takes no infusion, Crystal Shield cannot be reinforced. | In the id (path 1-9: Crystal, Lightning, Raw, Magic, Enchanted, Divine, Occult, Fire, Chaos). Each path has its own maximum: Magic, Divine and Fire +10, the others +5. | Regular vs special is **observed**: the row names list `[Crystal]..[Chaos]` rows only for regular weapons. The maxima are wiki rules (**inferred**). |
| DS2 | +10 regular, +5 special | A separate byte (Fire, Magic, Lightning, Dark, Poison, Bleed, Raw, Enchanted, Mundane) | No reinforcement data in the repo. The maximum is **inferred** from the DS1/DS3 twin (+5 when either twin is special). It is unknown for DS2-only weapons. |
| DS3 | +10 regular, +5 special. Bows and catalysts are assumed +5 (the row names cannot tell them apart, so a write never exceeds the real maximum). Armor: none. | `infusion*100` in the id (Heavy … Hollow) | Infusable is **observed** (the infused rows exist). The +10/+5 split is a wiki rule (**inferred**). |

- **Level mapping** is a fraction of the maximum: `round(level * toMax / fromMax)`, rounding away from zero. It is at least +1 when the source is above +0, and clamped to the target maximum. Examples: DSR +3/15 -> DS3 +2/10, DS3 +5/10 -> DSR +8/15, DSR Lightning +3 (path max 5) -> DS3 Lightning +6/10.
- A DSR row that takes no infusion carries none, whatever its hundreds digit is. The boss-weapon variant rows (Smough's Hammer 856400, Dragonslayer Spear 1051300) read with a path name ("Magic", "Raw"); the migrator ignores it when the item changes game.
- **Infusions** go through an explicit table (`UpgradeRules.InfusionTable`, a design choice). The table handles the false friend: **DS1 Crystal is not DS3 Crystal**. DS1 Crystal adds physical damage and maps to DS2/DS3 Raw, the closest. DS3 Crystal is INT magic and maps to DSR/DS2 Enchanted. Michael (2026-11-10): infusions carry across games and a game-unique infusion takes the closest match, so the dark family maps to DSR Occult and the faith family to DS2 Lightning; an infusion with no stat or element twin (DS3 Heavy, Sharp, Simple, Hollow; DS2 Poison/Bleed in DSR) arrives uninfused. Ported weapons (mod rows) take infusions too: a DSR GearPort port when its template is infusable, a DS2 mod weapon that reinforces to +10, a DS3 mod weapon whose infused row is listed in `data/ref/ds3-mod-infusions.tsv` (GearPort `ds3-infusions`).
  - Also: DS1 Magic and Enchanted -> DS3 Crystal; Divine and Occult -> DS3 Blessed; Chaos -> DS2 Fire / DS3 Chaos.
  - DS2 Dark, Poison, Bleed and Mundane have no DSR equivalent. DS3 Heavy, Sharp, Refined, Simple and Hollow have no DSR or DS2 equivalent.
  - An infusion is only written when the target weapon takes infusions: DSR and DS3 by their rows, DS2 when its inferred maximum is +10.
- **Origin rule.** An item written back into the game it was read from keeps its exact id, level and infusion. Mapping only happens when an item changes game. On read-back a canonical entry keeps its native state unless the game changed it. So DSR Magic +7 -> DS3 Crystal +7 -> DSR is still Magic +7, not Enchanted, and levels never drift on a round trip.

### Lossy cases (each one is reported, and the master always keeps the original)

- A level crossing games changes scale (e.g. +3/15 -> +2/10).
- An infusion has no equivalent, or the target weapon takes none. The weapon is written without it.
- **Armor reinforcement never crosses games.** It is written +0, and DS3 armor cannot be reinforced at all. Upgrading DSR/DS2 armor from another game's level was judged too risky: DSR armor levels are param rows, and a wrong level is an invalid id.
- **Mod rows are written at +0 with no infusion.** The upgrade and infusion digits of Bonfire Collection rows are unverified (`save-ds3.md`).
- A level whose maximum is unknown in either game (DS2-only weapons going elsewhere) is written +0.
- A DS3 or DS2 ring tier the target lacks (e.g. DS3 Havel's Ring+2 -> DSR) is written as the highest tier the target has (the base ring). The master keeps the tier, and it comes back when the item returns.
- Stacks above the target row's hold cap (its `max_num` in the item standard, never above the writer's stack limit; section 1.0) are cut. The rest is held back on the master (in the stash) and added again on read-back.
- Soul items with no same-value item in the target are converted by value (section 1.0); the originals stay in the stash.
- A stack of a multi-unit item whose units do not fill a target item keeps the rest on the master (units).

## 3. The master character (`LauncherCharacter`)

The master character holds:

- the name
- 10 launcher stat points (`StatTranslator`, `docs/stat-equivalence.md`)
- souls
- a **canonical inventory**: catalog keys only (master-items keys and item-standard ids), one entry per copy. Goods and ammo are one stack per key **and native item** (game, id), counted in standard units, so a standard item that merges several native items of one game (Humanity and Twin Humanities) goes home as the items it was read as. Each entry has a `uid` and its native state (game, id, level, infusion as that game stored it).
- a **canonical loadout**: uids, 3 per hand and 4 rings
- per game:
  - a **link**: slot, class baseline, the stats and items last written or read (the snapshot: each entry's share of a stack, with its units and the units held back), equipped game-bound items, the soul-value conversion written there (`Conversion`), the slot's own multiplayer items left in place (`SlotOwn`), and the revision
  - a **vault**:
    - `Held`: canonical items the last plan could not write there, with the reason
    - `NativeOnly`: this game's own keys, Estus and unknown ids, as last seen
    - `Displaced`: another character's gear that was in the slot before the master was first written over it
    - `Storage`: the storage box, which is not migrated
  - **history**: SL, deaths, play time, NG+, soul memory, bosses (accumulating), the Estus shards and bones held (`EstusItems`, information only), and the last sync notes

**Nothing in a vault is ever deleted by the migrator.**

The file is JSON (System.Text.Json, camelCase, enums as names) with `"format": "dscollection-launcher-character"` and
`"formatVersion"`. `LauncherCharacter.FromJson` refuses three things: another format, a newer version, and a broken
structure (duplicate uids, loadout pointing at a missing item, points outside 0-98). `Save` writes a temp file, then
moves it into place.

### Launcher file versions (round 4)

| Version | Written by | Items |
|---|---|---|
| 1 | milestone 2 and round 3 | Milestone 2: old catalog keys, stacks in items, Darksign / Black Separation Crystal / the DS3 covenants / Way of White Circlet game-bound (the slot's copies in the vault's NativeOnly). Round 3: standard ids, stacks in units, `SlotOwn` and `Conversion` on links, but std ids of the first standard and its `native` quest items as master entries. |
| 2 | this build (with the pending `LauncherCharacter.cs` edit, section 7) | Classified by the current item standard. |

**The one-time upgrade 1 -> 2** is `ItemCatalogUpgrade.UpgradeLauncherFile(catalog, character)`. It re-classifies the items
and never refuses:

1. **Keys.** Old catalog keys and renamed std ids go through `key-aliases.tsv` (a per-game alias `old@game` first). A stack
   under an old catalog key (no dot in the key) was counted in items: a multi-unit item (Twin Humanities) is counted in units.
2. **Now shared, kept by the slot.** An item a linked slot kept as game-bound when last synced (vault NativeOnly) that the
   catalog shares now becomes the slot's own (`GameLink.SlotOwn`): it stays in the slot, is never the master's, and the slot
   reads as unchanged. This was done on the fly by `Migrator.NormalizeKeys` since round 3; it is part of the upgrade now.
3. **Now game-bound, held by the master.** A master entry whose item is game-bound now (the round-4 `world` items) leaves the
   master. The linked slot that holds it keeps its copy as a game-bound item: the copy leaves the link's snapshot and is listed
   in that game's NativeOnly vault. Units held back, or an entry no tracked slot holds, are recorded in the **Displaced** vault
   of its own game: NativeOnly means "as last seen in the slot" and the next Plan or ReadBack of that game rebuilds it from the
   slot, so a record there of units the slot does not hold was dropped by the first write of that game (found by the round-4
   verification, observed in a synthetic test; Displaced is only ever appended to). Its Held-vault entries in other games and
   its loadout slot go. A slot-own item that is game-bound now moves from SlotOwn to NativeOnly. Nothing is deleted.
4. `formatVersion` becomes 2 (a newer version is left alone). `Revision` does not change, so no link becomes stale.

Every step is idempotent: a version 2 file comes out unchanged (`A_current_file_is_left_as_it_is`), so the upgrade can run on
every use. With the pending `Migrator.cs` edit it runs inside `Plan` and `ReadBack` (in place of `NormalizeKeys`), and the
committed master is written as version 2. A build from before round 4 then refuses a version 2 file ("newer than this build")
instead of misreading it, which closes the round-3 open item "Launcher file version".

Tests (`LauncherFileUpgradeTests`, observed): a pre-standard DSR file (old keys, Darksign and Black Separation Crystal in
NativeOnly) and a pre-standard DS3 covenant file plan into their linked slots with no refusal and no lossy step and read back
unchanged; a round-3 file with Loretta's Bone (`goods.ds3.loretta-s-bone`) and Dark Sigil x3 as master entries in the linked
DS3 slot, waiting in the DSR stash, plus a DS2 Soul Vessel no slot held: after the upgrade the DS3 plan holds each quest item
once (the slot's own) and reads back unchanged, the Soul Vessel is in the DS2 Displaced vault and is still there after a DS2
plan and read-back (none is written), and the DSR Held entries are gone.

On real files (observed, dry runs, `scratch/items-r4/runs/oldfiles.txt`): the 7 milestone-2 launcher files
(`/tmp/round3-before/scratch/cli`) and the 7 round-3 files (`scratch/cli`) each plan into their linked slot with exit 0, with
the HEAD build and with this build (plan identical apart from the notes, e.g. "21 item key(s) ... renamed", "6 item(s) ... stay
the slots' own", "formatVersion 1 -> 2"). A real write of the milestone-2 `mikebtc-ds3.launcher.json` into its linked slot
passes every dsc self-check and writes a version 2 launcher file. None of the 14 holds a round-4 `world` item, so step 3 is
covered by the synthetic test only. So the defect "old files read as changed" was already fixed on the fly in round 3 (the
round-3 verification); round 4 makes it a recorded one-time upgrade and adds step 3, which round 3 did not have.

## 4. The migrator

**`Import(GameCharacter, game, className)`** makes the first link.

- `className` is the slot's starting class. Read it with `MigrationSaves.StartingClass`, which uses the same bytes as `dsc show`.
- Stats go through `StatTranslator.Import`. A save that does not add up throws `MigrationRefusedException`. Michael's DS2 slot 4 (all stats 1, edited) is refused this way.
- Shared items become canonical entries. Game-bound and unknown items go to that game's `NativeOnly` vault, and the storage box to `Storage`.
- The loadout becomes uids. An equipped game-bound item (a DSR Covenant of Artorias, say) is remembered on the link. A
  covenant item of the standard worn in a ring slot (DS2 seals) is never put in a DS3 ring slot, where the same covenant is an
  accessory row read as `Other`: that slot is left empty and reported.

**`Plan(LauncherCharacter, target, slot, existingTarget?, options)` -> `(WritePlan, MigrationReport)`.** Plan is pure: it never changes the master it is given.

- **Stats** are built on the target slot's class row: the linked baseline, or `options.TargetClass` for a slot not linked yet. Without either, the plan is refused.
- **The slot must be in sync.** A linked slot whose stats or shared items differ from the last snapshot is refused ("read it back first"), unless `DiscardUnsyncedTargetChanges` is set. With that option, the shared items that are not the master's go to `Displaced`.
- **Kept**: every game-bound or unknown item of `existingTarget`, exactly as stored. That covers Estus, keys and other `world` items and gestures, so they are never deleted, plus the slot's own multiplayer items on a first write (section 1.0).
- **Displaced**: on the first write over a slot, its other shared items leave the slot and go to that game's `Displaced` vault.
- **Written**: each canonical entry, by these steps:
  - the origin rule first (see section 2);
  - a standard item (goods, ring, ammo, covenant): the target's `both` row, or the tier row (section 1.0); a mod-only row only with `AllowModItems`; soul items without a same-value item are converted by value; stacks landing on one id are merged and capped;
  - otherwise the vanilla id;
  - otherwise a mod id. This needs `AllowModItems` (default **true**, Michael's decision) and, for an inferred Echoes id, `WriteInferredModIds` (default false);
  - otherwise the item goes to the target vault with a reason, plus Michael's suggestion when `conversions.tsv` has one.
- **Equipment** maps by uid. A slot whose item is vaulted, does not fit, or is beyond the target's slot count (DSR has 2 hands and 2 rings) is left empty, and that is reported. An equipped game-bound item is re-equipped where the master's slot is empty. Attunement is not planned, because `WritePlan` has no spell slots.
- `MakeLastPlayed` is passed through from `options` unchanged. Where each game stores the last-played slot is the writers' task.
- Without `existingTarget`, only the name, stats and souls are planned (`Items` and `Equipped` are null). The link then tracks items only if its old snapshot is still current.
- The report lists `Problems` (write only when `Ok`), `Lossy` (every lossy step), `NeedsInGameCheck`, `Kept`, `Vaulted`, `Converted` (soul stacks converted by value; also in `Vaulted`), `SoulsAdded`, `Written` and `Committed`. `Committed` is the master with the link, snapshot and vault updated. **Save it only after the writer returns Ok.**

**`ReadBack(LauncherCharacter, game, afterPlay)`** runs after a session. `ReadBackDetailed` gives the report too.

- **Stats**: `StatTranslator.ReadBack` against the written snapshot. A refusal keeps the old points and reports a problem.
- **Souls**: taken from the save, minus the souls an untouched soul-value conversion added (section 1.0).
- **Items**: matched to the snapshot by uid. A record matches when it has the same catalog key, or the same written id (for a stand-in ring).
  - An unchanged item keeps its native state.
  - A changed level or infusion makes the entry native to this game.
  - A missing copy was sold, dropped or used, so it leaves the master.
  - A stack is set to what was found plus what was held back. A stack id that several entries shared is split back over them (section 1.0). An entry becomes native to this game only when its share changed here. An untouched stack keeps its origin, so it goes home without the stack limit.
  - A soul-value conversion is kept when untouched and settled when used (section 1.0).
  - New shared items become new entries.
  - This game's keys and Estus refresh its `NativeOnly` vault.
  - Items vaulted for this game are not touched.
  - **Equipment**: the slot's equipment becomes the master's loadout. Two exceptions keep the master's previous choice: slots the game does not have, and a slot the game shows empty when the master's item for it is not in this game (vaulted here). The plan had to leave that slot empty, so the empty slot was not the player's choice. Without this, A -> B -> A lost the equipped Life Ring (vaulted in DSR) and Mask of the Mother (vaulted in DS3).
- **Refused** (the master is returned unchanged) when the slot is not the linked one, or when the slot is **stale**. Stale means the master changed in another game after this slot was written. Reading such a slot would bring back items already used elsewhere, so the master must be written to this game first.
- The revision goes up when anything changed.

## 5. Michael's real characters (read-only, `data/saves`)

The test `EveryRealCharacterRoundTripsIntoItsOwnSlotUnchanged` (observed) checks every character:

- **14 of 15 import.** DS2 slot 4 is refused, as expected.
- **Plan back into its own slot** gives `Ok` with **no lossy step**. Stats, SL, souls, the held inventory multiset and the equipment come back identical.
- **Reading the unchanged slot back** changes nothing.
- **A -> B -> A** (`MikebtcToDs3AndBackLosesNothing`, observed): MIKEBTC goes into DS3 slot 1, the slot is read back unchanged, and he is planned into his own DSR slot again. The plan holds exactly his original inventory and equipment, with no vault entries and no lossy step. `RoundTripThroughAnotherGameAndBackLosesNothing` does the same on synthetic data: DS3 -> DSR -> DS3 with a vaulted ring, a ring tier and a stack held back.

The DSR, DS2, DS3 and BonfireCollection files are byte-identical before and after.

The examples below come from a scratch run of `Migrator` on the real saves, re-run with the item standard (2026-10-30,
mod items on). Counts are from that run; nothing was written. The numbers before the standard are in brackets.

**A. MIKEBTC (DSR slot 4, Warrior SL 25) -> DS3 `DS30000.sl2` slot 1 (MWP, Warrior).**

- Import:
  - DSR stats `21 8 13 20 16 11 9 9` give launcher points VGR 10, END 1, STR 7, DEX 3 (level 22).
  - There are 58 canonical items [55]: Darksign, Black Separation Crystal and Eye of Death are standard items now.
  - 10 items stay in the DSR vault [13]: 7 keys, the Rite of Kindling, the Weapon Smithbox and Estus 201 x5.
- The plan into the Warrior row gives DS3 stats `24 6 13 11 23 12 8 9 11`, SL 28.
- 50 records are planned [44]:
  - **Kept** (3): DS3 Estus 151 x3, Ashen Estus 190, and MWP's own Way of White Circlet (a slot-own multiplayer item, section 1.0).
  - **Written**: 47 master entries [39]. New among them: Humanity x6 -> Ember x6, Darkmoon Seance Ring -> Saint's Ring
    (`ring.attune.1`), Green Titanite Shard -> Large Titanite Shard (`upgrade.t2`, reported above), and the soul items by value:
    Soul of a Proud Knight (2000) x4 -> DS3 Soul of a Nameless Soldier 405 (2000). Before, DSR Soul of a Nameless Soldier (800)
    was name-matched to DS3 Soul of a Nameless Soldier (2000); now it is written as Soul of an Unknown Traveler 403 (800).
- **Battle Axe +3 -> 7010002 (+2/10), equipped R1.** This is the item Michael confirmed in game. Also equipped: Dragon Crest Shield L1, Leather Gloves and Boots, Havel's Ring 20020 and Blue Tearstone Ring 20180.
- **Vaulted (11)** [16]: Straight Sword Hilt, Heater Shield, Soul of the Moonlight Butterfly and Eye of Death (DSR `native`), Astora's Straight Sword, the Hollow Warrior, Balder and Gargoyle pieces, Gargoyle Tail Axe, and Mask of the Mother (so the head slot is empty).
- MWP's own 33 shared items [31] are **displaced** into the DS3 vault (Darksign and Black Separation Crystal are shared now).
- Needs in-game check: Hollow Soldier Shield is written as Bonfire Collection row 56390000. That row is only valid in a save loaded with the mod.

**B. MIKE (DS2 slot 1, Swordsman SL 12) -> DS3 `BonfireCollection.sl2` slot 1.**

- 25 entries are written [21] and 3 kept (DS3 Estus, Ashen Estus, the slot's Way of White Circlet). Human Effigy x9 -> Ember x9
  and Aged Feather -> Coiled Sword Fragment (`tool.return-unlimited`) are written now; Bone of Order and Lifegem (DS2 `native`)
  wait in the stash.
- Scimitar +1 -> vanilla 4030001 and Shortsword +1 -> 2000001 (DS3 has both).
- Bluemoon Greatsword, Blacksmith's Hammer, and the Tseldora, Wanderer and Imported sets become Bonfire Collection rows (`mod-bonfire`). Each is listed as needs in-game check.

**C. MWP (DS3 slot 1, Warrior SL 17) -> DSR slot 4 (MIKEBTC's slot).**

- 17 of 34 entries are written [10 of 31] and 17 go to the DSR vault (the Lothric Knight and Northern sets, Way of White Circlet,
  Raw Gem, ...). New: Life Ring -> Tiny Being's Ring 111 (`ring.life`, equipped in ring 1), Ember -> Humanity, Titanite Scale ->
  Twinkling Titanite (`upgrade.unique`), Darksign and Black Separation Crystal.
- Soul value: DS3 Fading Soul (50) x2 has no DSR 50-soul item and nothing smaller than 200: 100 souls are added, the two Fading
  Souls wait in the stash.
- MIKEBTC's keys, Rite of Kindling, Weapon Smithbox and Estus are kept, and his 58 shared items are displaced, not lost.
- Equipped: the Battle Axe 701000 and Tiny Being's Ring. The other slots are empty because their items are vaulted, and each empty slot is reported.

**D. MIKEBTC -> DS2 slot 1 (MIKE).**

- Battle Axe +3 -> 2010000 +2. The DS2 maximum is inferred.
- 16 entries are vaulted [23]. Binoculars and Bloodred Moss Clump have only an inferred Echoes id; Straight Sword Hilt 7212000 and Dragon Crest Shield 18457000 too.
- Feather Arrow x16 -> Echoes row 66020000 (needs in-game check: no vanilla DS2 row).
- The DS2 gestures are kept; Darksign and Black Separation Crystal are written from the master (DS2 ids 60360000, 62160000).

### The migration matrix after the round-4 standard update (observed, 2026-10-30)

Re-run in `/tmp/work-items-r4` (the round-4 files plus the pending `Migrator.cs` / `LauncherCharacter.cs` edits), and again
with only this thread's files on HEAD (`/tmp/work-items-r4-base`): **36 of 39 runs pass** (DS2 slot 4 refused at import, as
always), **36 of 36 back files byte-identical**, **14 of 14 chains home byte-identical**, and the four in-game test files have
the round-3 SHA-256 (`da930387`, `4b2fb45c`, `a2acd6c5`, `c4fa9edc`). `results.json` against round 3 (HEAD): the same counts
in every run (written 643, vaulted 260, kept 167, converted 4, souls added 300, displaced 345). The only differences are the
reason texts of the 6 stack-cap lines (Plato's 108/118 Standard Arrows into DS2 and DS3: "Ds2 holds at most 99 (the writer's
stack cap)", "Ds3 holds at most 99 (max_num in the item standard)", was "(inferred limit)") and the 6 "stack limit ... is
inferred from wikis" checks, which are gone. So `max_num` changed no write here: no character of Michael's carries a stack
above a lower `max_num` into another game, and none holds a round-4 `world` item (observed with `dsc show`).

### The migration matrix with the item standard (observed, 2026-10-30, round 3)

`EveryCharacterToEveryOtherGameAndBack` (every character x every other game, A -> B -> A) and
`EveryCharacterThroughAllThreeGamesAndHome` (A -> B -> C -> A), on copies of the four saves: all 36 runs pass (the 3 runs of
DS2 slot 4 are refused at import, as before), all 14 chains pass, and every round trip is exact: the home slot reads back with
the original stats, souls, held inventory and equipment, with no vault entry and no lossy step at home. The real saves'
SHA-256 is unchanged. `scratch/migrations/results.json` has per run the entries written and vaulted per category
(`WrittenByCategory`, `VaultedByCategory`), the converted soul stacks and the souls added.

Goods, rings and ammo across the 36 runs (counted by master entry):

| | Before the standard | With the standard |
|---|---|---|
| Vaulted | 109 | 45 |
| ... of the 109, now written | | 75 |
| Converted by soul value (written as souls) | | 4 (DS3 Fading Soul -> DSR, 50 or 100 souls added) |
| Vaulted now, game-bound before | | 15: the master's own Way of White Circlet (DS3 `native`, 12 runs) and Eye of Death (DSR `native`, 3 runs) wait in the stash in the other games |

What is still vaulted: the standard's `native` items (Lifegem, Bone of Order, Soul of the Moonlight Butterfly, Transient Curse,
Eye of Death, Way of White Circlet), items the target has no row for (Raw Gem, Coiled Sword Fragment and Rusted Coin into DSR),
and Binoculars / Bloodred Moss Clump into DS2 (only an inferred Echoes id).

## 6. Needs in-game check (Michael)

1. **Writer output in game.** Load each game's output (from the writers) and check:
   - the kept Estus, keys and Darksign are still there;
   - the Battle Axe is +2 in DS3;
   - the vaulted items are absent;
   - the stats and SL are right.
2. **Bonfire Collection rows.** Do 40M+/56M+/80M+ rows appear, and are they named, in `BonfireCollection.sl2` with the mod loaded? Do they break the vanilla `DS30000.sl2`? Is their upgrade encoding `base + infusion*100 + level`?
3. **Echoes ids.** One DS2 ItemParam dump from Echoes of Lordran (or one item of each kind in a save) would confirm or replace the inferred 7M/17M/52M pattern. That would turn 137 inferred ids into table ids.
4. **DS2 reinforcement maxima.** Is DS2 +10/+5 right for weapons that only DS1 or DS3 classify? Does a DS2 weapon accept the infusion byte?
5. **Stack limits.** The hold caps come from the standard's `max_num` now (observed from the params), capped at the writers'
   limits. Still to check in game: DSR ammo (`max_num` 99, but DSRSave says 999 and Plato holds 108; section 1.0), and DS2
   ammo (`max_num` 999, but the DS2 writer writes at most 99).
6. **DSR Estus 200/201.** The names look swapped (`milestone1-results.md`). Both are game-bound, so the migrator is not affected.
7. **Item standard writes.** Do the standard's 1:1 merges hold in play: DS3 Life Ring as DSR Tiny Being's Ring, DS3 Titanite
   Scale as DSR Twinkling Titanite, DS2 Aged Feather as DS3 Coiled Sword Fragment, DSR Darkmoon Blade Covenant Ring as the DS3
   Blade of the Darkmoon covenant item (written unequipped: covenants have their own slot)? Do the DS2 Echoes arrows
   66010000/66020000/66100000/66120000 appear in a DS2 save loaded with Echoes of Lordran?
8. **Soul-value conversion.** A converted soul item written into DSR or DS2 (e.g. DS3 Soul of a Proud Paladin -> DSR souls and
   soul items) gives its value when used, and the souls written include the remainder.

## 7. Unknown / open

- **Spell attunement** cannot be planned (`WritePlan` has no spell slots). The slot keeps its own attunement, as far as the writer leaves it.
- **Storage boxes** are not migrated, because DSR and DS2 boxes are not located.
- **No death or boss transfer.** Bosses and deaths are history only: a boss beaten in one game is not beaten in another.
- **Name-match equivalence** (401 DS3 ids) is inferred from names. A row that is wrong in play goes to `manual-links.tsv` (`block`). For goods, rings, ammo and covenants the item standard decides now; a wrong standard row is reported to its owner, or overridden in `standard-overrides.tsv` with a reason.
- **Per-row hold caps** (round 3: unknown). Resolved by the standard's `max_num` (section 1.0), once the pending `Migrator.cs`
  edit below is applied.
- **Display names.** A standard item is shown by its `std_name` ("Soul item worth 2000 souls", "Ember (restore living form)"), not the target's own item name; `StandardInfo.Natives` has the native names if the CLI wants them.
- **A first write displaces the slot's now-shared items** (observed in the verification run, every DSR/DS2/DS3 target slot of
  the matrix): Darksign and Black Separation Crystal of the slot written over leave it for the Displaced vault (7 records
  displaced in the DSR slot instead of 5, 8 instead of 6 in DS3, 14 instead of 12 in DS2), and the master's are written only when
  it has them (every character in the four saves has a Darksign, so every run writes the master's: observed). Same for the
  slot's own `native` quest items (Dark Sigil, Loretta's Bone, Smelter Wedge...) the standard shares. Nothing is lost (the
  vault keeps them), but a master without a Darksign would leave the slot without one (inferred).
  Whether Darksign should be `world` (or slot-own like the multiplayer items) is the standard owner's call (inferred).
- **Launcher file version** (round 3: open). Version 2 and the one-time upgrade are built (section 3); the version bump
  itself waits for the pending `LauncherCharacter.cs` edit below. README still says `"formatVersion": 1` (not this thread's
  file).
- **Pending edits outside this thread's files** (round 4; the work copy `/tmp/work-items-r4` has them: every Migration,
  Saves, Cli and Launcher.Model test passes there; the writer tests failed only with "No space left on device" on the shared
  disk and pass when run alone; patches in `scratch/items-r4/patch/`):
  - `src/DSCollection.Core/Migration/Migrator.cs`: `StackLimit(game, item, id) => item.HoldCap(game, id)`, the hold-cap loop
    uses `ItemCatalog.HoldCapOf` (and names the basis in the lossy line), the soul-conversion room and the vault reason pass
    the target id, and `NormalizeKeys` becomes `notes.AddRange(_catalog.UpgradeLauncherFile(ch).Notes)`.
  - `src/DSCollection.Core/Migration/LauncherCharacter.cs`: `CurrentFormatVersion = ItemCatalogUpgrade.LauncherFileVersion` (2).
  - `tests/DSCollection.Core.Tests/Saves/SaveFilesTests.cs`: `Assert.Throws<OverflowException>` -> `InvalidDataException`
    (the DSR reader fix below changes the exception that test pinned).
  - Add `scratch/items-r4/patch/HoldCapAndVersion2Tests.cs` to `tests/DSCollection.Core.Tests/Migration/` with the first two.
  - README: `"formatVersion": 2`, and the `dsc.csproj` copy step for `standard-renames.tsv` is not needed (the loader reads
    only `key-aliases.tsv`).
  - Until `Migrator.cs` is edited (observed in `/tmp/work-items-r4-base`): hold caps stay 99 / DSR ammo 999 as in round 3,
    and a round-3 file with a round-4 `world` item as a master entry plans it twice into its DS3 slot (the master's copy by the
    origin rule and the slot's kept copy). Observed in the round-4 verification on the owned-files-only tree: Loretta's Bone
    (`goods.ds3.loretta-s-bone`, now aliased to `world.ds3.loretta-s-bone`) gives 2 planned records and the plan is refused
    ("Ds3 slot 1 changed since the launcher last wrote or read it (Goods 2118 x1 -> x0)"), so only `--discard-target-changes`
    would write both. `Migrator.cs` as at HEAD does the same for `tool.dark-sigil` and `tool.soul-vessel` (same std id, rule
    native -> world in e13f83e; observed for Dark Sigil x3: 2 planned records, 6 in all, plan refused). No real file has one (observed: none of the 14 launcher files holds any of these keys); `migrator.diff` fixes it.
- **DSR noise slot** (round 3 defect 2, fixed in round 4 in `DsrSaveReader.ReadSlot`): an occupied DSR slot with no anchor and
  no stats in 1-99 at the fixed offsets now throws `InvalidDataException` ("DSR slot N (USER_DATA00n) is unreadable: ..."), a
  slot failure for `SaveReaders.ReadEach` and `dsc show`; an `ArithmeticException` while reading a slot is reported the same
  way. Observed on a copy of `DRAKS0005.sl2` with slot 5 replaced by an encrypted entry of random bytes
  (file in `/tmp/work-items-r4-runs/noise/`, dsc output in `scratch/items-r4/runs/show-*.txt` and `import-*.txt`): `dsc show` lists 4 characters and "could not read slot 5: ... unreadable" (the HEAD build
  showed slot 5 as a character with SL 1434373384 and negative stats); `dsc import --slot 4` exits 3 with that message, because
  dsc opens a file by reading every slot ("the first slot that cannot be read fails the open", `MigrateCommands.OpenSave`; the
  HEAD build imported slot 4 there by reading the garbage slot too). Reading only the requested slot would be a dsc change
  (not this thread's file). Tests: `DsrUnreadableSlotTests` (noise-filled synthetic slots, 3 seeds; dsc show; the overflow shape).
- **Published `dsc`.** `src/dsc/dsc.csproj` (not this thread's file) copies `master-items.tsv` and `conversions.tsv` next to `dsc.dll`, but not `standard/item-standard.tsv`, `standard-overrides.tsv` or `key-aliases.tsv`. Inside the repo `ItemCatalog.Load` finds them above the app folder; a `dsc` published outside the repo refuses to load the catalog (`FileNotFoundException`) until those three files are copied too (one line in the csproj).

## Sources

- Item standard: `data/items/standard/item-standard.tsv` and its builder `data/items/standard/tools/build.py` (DSR GameParam, DS2 SotFS regulation of the Echoes build, DS3 Data0 of the Bonfire build; another thread's output). The round-4 changes are the diff `git diff e13f83e~1 e13f83e -- data/items/standard/item-standard.tsv` (974 rows before and after; 17 rows moved from 16 old std ids to 16 `world.*` ids, 3 rule or note changes, the new `max_num` column).
- Writers' stack limits: `Ds2SaveWriter.MaxStack` (99), `Ds3SaveWriter.MaxHeldStack` (99), `DsrSaveWriter` against `DsrItemTable` (DSRSave MaxStackCount).
- Smithbox row names: `data/ref/rownames` (see `docs/research/save-*.md`).
- Michael's tables: `data/ref/ds1-to-ds2-item-map.tsv`, `ds2-weapon-rows.tsv`, `ds2-armor-rows.tsv`, `ds2-item-map.tsv`.
- Michael's notes: `data/ref/michael-code/ds2-re-notes.md` (DS2 id ranges, "we use 18M").
- Reader conventions: `Games/{Dsr,Ds2,Ds3}` and `docs/research/save-{dsr,ds2,ds3}.md`.
  - DS3 weapon id rule: sl2-analyzer's Deep Battle Axe +1 = 7010901.
  - DSR infusion paths: DSRSave, sl2-analyzer and the Smithbox rows.
  - DS2 infusion byte: DS2S-META and sl2-analyzer.
- DS1/DS2/DS3 reinforcement maxima and stack limits: Fextralife / wikidot game wikis (inferred, not checked against params).
- DSR player items, maxima and infusability: DSRSave items.json (Piroshkiv/DSRSave @ 69f926a, Apache-2.0), as `src/DSCollection.Core/Games/Dsr/DsrItemTable.cs`.
- DS3 item lists used in the audit: colony-guide.com/dark-souls-3/items/type/{ring,ammo,weapon,spell}/. Wiki pages: darksouls3.wiki.fextralife.com (Iron Flesh, Chaos Storm, Armor of Favor Set, Black Iron Armor), darksouls2.wiki.fextralife.com (Rusted Coin, King's Ring).
