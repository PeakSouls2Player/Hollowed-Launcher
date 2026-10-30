# Migration: one character across DSR, DS2 and DS3

**Status (milestone 2, catalog and migrator).** The item catalog, the upgrade and infusion rules, the master character
file and the migrator (`Import`, `Plan`, `ReadBack`) are built and tested. That includes the 14 real characters in
Michael's four saves, which were opened read-only and are unchanged (SHA-256 checked before and after the test). The
migrator never writes a save. It produces a `WritePlan` for the per-game writers (`ISaveWriter`, other threads). Nothing
here has been loaded in a game yet. Everything that only the game can confirm is under "Needs in-game check".

Labels follow Michael's REA method:

- **observed**: seen in the data in this repo (row names, Michael's tables, his saves).
- **inferred**: derived from observed data by a rule that nothing has confirmed.
- **unknown**: not known.

| File | What it is |
|---|---|
| `data/items/master-items.tsv` | The catalog. It has one row per canonical item. It is **generated**, so do not edit it by hand. |
| `data/items/coverage.tsv`, `unmapped.tsv`, `conversions.tsv` | Generated next to it: coverage per direction and category, every item without a target, and Michael's closest-item suggestions |
| `data/items/manual-links.tsv` | Hand links and blocks (empty so far). This is the only items file meant for hand edits. |
| `src/DSCollection.Core/Migration/ItemCatalog.cs` | Loads the TSV and looks up a game id (reader conventions) |
| `src/DSCollection.Core/Migration/ItemCatalogBuilder.cs` | Builds the TSVs from `data/ref` |
| `src/DSCollection.Core/Migration/UpgradeRules.cs` | Reinforcement maxima, level mapping and the infusion table |
| `src/DSCollection.Core/Migration/LauncherCharacter.cs` | The master character and its versioned JSON file |
| `src/DSCollection.Core/Migration/Migrator.cs` | `Import`, `Plan`, `ReadBack`, plus `MigrationSaves` (class byte, read-only) |
| `tests/DSCollection.Core.Tests/Migration/` | 39 tests. The catalog tests need no saves. The save tests skip when `data/saves` is absent. |

To regenerate the catalog after `data/ref` or the builder changes, run
`DSC_REGEN_CATALOG=1 dotnet test --filter CatalogFilesAreUpToDate`. Without the variable, the same test fails when the
committed files are out of date.

## 1. The item catalog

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
3. **Two progression rings were shared:** DSR Covenant of Artorias and DS2 King's Ring. A first write over a slot would have displaced them and locked the slot out of the Abyss or the King's Gates. They are now game-bound and kept.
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
   - Developer rows (Japanese names) are skipped. The mod armor rows that collide with vanilla DS3 Alva rows (80000000-80003000, `save-ds3.md`) are all developer rows, so no written id collides. The self-check test `NoIdIsClaimedByTwoRows` holds this.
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

These are observed ids, set in `ItemCatalogBuilder.*GoodsScope`:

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

### Coverage (generated, `data/items/coverage.tsv`)

"Shared items" are the shared rows with a vanilla id in the source game. "Mod row only" means no vanilla target exists but Michael's tables give one (Bonfire Collection). "Inferred only" counts items whose only target is an inferred Echoes id. These are vaulted by default and are counted in "vault".

| From -> to | Shared items | Vanilla id | Mod row only | Inferred only | Vault (no writable id) | Mapped |
|---|---|---|---|---|---|---|
| DSR -> DS2 | 638 | 240 | 0 | 109 | 398 | 38% |
| DSR -> DS3 | 638 | 321 | 22 | 0 | 295 | 54% |
| DS2 -> DSR | 1153 | 240 | 0 | 0 | 913 | 21% |
| DS2 -> DS3 | 1153 | 277 | 601 | 0 | 275 | 76% |
| DS3 -> DSR | 1031 | 321 | 0 | 0 | 710 | 31% |
| DS3 -> DS2 | 1031 | 277 | 0 | 40 | 754 | 27% |

Mapped / items per category:

| From -> to | weapon | shield | catalyst | armor | ring | spell | ammo | goods |
|---|---|---|---|---|---|---|---|---|
| DSR -> DS2 | 58/120 | 8/42 | 1/21 | 58/249 | 13/40 | 52/72 | 6/14 | 44/80 |
| DSR -> DS3 | 71/120 | 28/42 | 4/21 | 114/249 | 25/40 | 50/72 | 12/14 | 39/80 |
| DS2 -> DSR | 58/223 | 8/74 | 1/27 | 58/429 | 13/121 | 52/106 | 6/18 | 44/155 |
| DS2 -> DS3 | 222/223 | 74/74 | 27/27 | 429/429 | 36/121 | 47/106 | 7/18 | 36/155 |
| DS3 -> DSR | 67/193 | 26/65 | 4/28 | 98/366 | 25/116 | 50/106 | 12/19 | 39/138 |
| DS3 -> DS2 | 63/193 | 15/65 | 6/28 | 67/366 | 36/116 | 47/106 | 7/19 | 36/138 |

The full unmapped list (3,345 lines, one per item and direction) is `data/items/unmapped.tsv`. Its patterns:

- **DSR -> DS2**: the 408 Echoes-only DS1 items (unique and boss weapons, DS1 armor sets, DS1-only rings and spells).
- **DS2 -> DS3**: DS2-only rings, spells and goods. All DS2 weapons and armor reach DS3 through Bonfire Collection, except the Binoculars "weapon".
- **DS3 -> DSR / DS2**: DS3-only gear (Lothric, Northern and Deserter sets, the Lothric Knight Sword, ring tiers).

`conversions.tsv` holds 119 of Michael's closest-item pairs, such as Humanity -> Human Effigy and Strength Ring -> Knight's Ring. They are many-to-one and cannot be reversed. **The migrator never applies them.** It names the suggestion in the vault reason, so Michael can decide later.

## 2. Upgrades and infusions (`UpgradeRules`)

| Game | Normal path | Infusion | Source / label |
|---|---|---|---|
| DSR | +15 for regular weapons, +5 for special ones. Catalysts cannot be reinforced (0), except the Pyromancy Flame (+15) and the Ascended Pyromancy Flame (+5). Where DSRSave items.json (`DsrItemTable`, the table the DSR writer checks against) disagrees, it wins (basis `dsrsave`, observed): Straight Sword Hilt takes no infusion, Crystal Shield cannot be reinforced. | In the id (path 1-9: Crystal, Lightning, Raw, Magic, Enchanted, Divine, Occult, Fire, Chaos). Each path has its own maximum: Magic, Divine and Fire +10, the others +5. | Regular vs special is **observed**: the row names list `[Crystal]..[Chaos]` rows only for regular weapons. The maxima are wiki rules (**inferred**). |
| DS2 | +10 regular, +5 special | A separate byte (Fire, Magic, Lightning, Dark, Poison, Bleed, Raw, Enchanted, Mundane) | No reinforcement data in the repo. The maximum is **inferred** from the DS1/DS3 twin (+5 when either twin is special). It is unknown for DS2-only weapons. |
| DS3 | +10 regular, +5 special. Bows and catalysts are assumed +5 (the row names cannot tell them apart, so a write never exceeds the real maximum). Armor: none. | `infusion*100` in the id (Heavy … Hollow) | Infusable is **observed** (the infused rows exist). The +10/+5 split is a wiki rule (**inferred**). |

- **Level mapping** is a fraction of the maximum: `round(level * toMax / fromMax)`, rounding away from zero. It is at least +1 when the source is above +0, and clamped to the target maximum. Examples: DSR +3/15 -> DS3 +2/10, DS3 +5/10 -> DSR +8/15, DSR Lightning +3 (path max 5) -> DS3 Lightning +6/10.
- A DSR row that takes no infusion carries none, whatever its hundreds digit is. The boss-weapon variant rows (Smough's Hammer 856400, Dragonslayer Spear 1051300) read with a path name ("Magic", "Raw"); the migrator ignores it when the item changes game.
- **Infusions** go through an explicit table (`UpgradeRules.InfusionTable`, a design choice). The table handles the false friend: **DS1 Crystal is not DS3 Crystal**. DS1 Crystal adds physical damage and has no DS2 or DS3 equivalent. DS3 Crystal is INT magic and maps to DSR/DS2 Enchanted.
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
- A DS3 or DS2 ring tier the target lacks (e.g. DS3 Havel's Ring+2 -> DSR) is written as the base ring. The master keeps the tier, and it comes back when the item returns.
- Stacks above the target's inferred limit (DSR ammo 999, every other stack 99) are cut. The rest is held back on the master and added again on read-back.

## 3. The master character (`LauncherCharacter`)

The master character holds:

- the name
- 10 launcher stat points (`StatTranslator`, `docs/stat-equivalence.md`)
- souls
- a **canonical inventory**: catalog keys only, one entry per copy (one stack per key for goods and ammo). Each entry has a `uid` and its native state (game, id, level, infusion as that game stored it).
- a **canonical loadout**: uids, 3 per hand and 4 rings
- per game:
  - a **link**: slot, class baseline, the stats and items last written or read (the snapshot), equipped game-bound items, and the revision
  - a **vault**:
    - `Held`: canonical items the last plan could not write there, with the reason
    - `NativeOnly`: this game's own keys, Estus and unknown ids, as last seen
    - `Displaced`: another character's gear that was in the slot before the master was first written over it
    - `Storage`: the storage box, which is not migrated
  - **history**: SL, deaths, play time, NG+, soul memory, bosses (accumulating), and the last sync notes

**Nothing in a vault is ever deleted by the migrator.**

The file is JSON (System.Text.Json, camelCase, enums as names) with `"format": "dscollection-launcher-character"` and
`"formatVersion": 1`. `LauncherCharacter.FromJson` refuses three things: another format, a newer version, and a broken
structure (duplicate uids, loadout pointing at a missing item, points outside 0-98). `Save` writes a temp file, then
moves it into place.

## 4. The migrator

**`Import(GameCharacter, game, className)`** makes the first link.

- `className` is the slot's starting class. Read it with `MigrationSaves.StartingClass`, which uses the same bytes as `dsc show`.
- Stats go through `StatTranslator.Import`. A save that does not add up throws `MigrationRefusedException`. Michael's DS2 slot 4 (all stats 1, edited) is refused this way.
- Shared items become canonical entries. Game-bound and unknown items go to that game's `NativeOnly` vault, and the storage box to `Storage`.
- The loadout becomes uids. An equipped game-bound item, such as a DS3 covenant, is remembered on the link.

**`Plan(LauncherCharacter, target, slot, existingTarget?, options)` -> `(WritePlan, MigrationReport)`.** Plan is pure: it never changes the master it is given.

- **Stats** are built on the target slot's class row: the linked baseline, or `options.TargetClass` for a slot not linked yet. Without either, the plan is refused.
- **The slot must be in sync.** A linked slot whose stats or shared items differ from the last snapshot is refused ("read it back first"), unless `DiscardUnsyncedTargetChanges` is set. With that option, the shared items that are not the master's go to `Displaced`.
- **Kept**: every game-bound or unknown item of `existingTarget`, exactly as stored. That covers Estus, keys, Darksign, covenants and gestures, so they are never deleted.
- **Displaced**: on the first write over a slot, its other shared items leave the slot and go to that game's `Displaced` vault.
- **Written**: each canonical entry, by these steps:
  - the origin rule first (see section 2);
  - otherwise the vanilla id;
  - otherwise a mod id. This needs `AllowModItems` (default **true**, Michael's decision) and, for an inferred Echoes id, `WriteInferredModIds` (default false);
  - otherwise the item goes to the target vault with a reason, plus Michael's suggestion when `conversions.tsv` has one.
- **Equipment** maps by uid. A slot whose item is vaulted, does not fit, or is beyond the target's slot count (DSR has 2 hands and 2 rings) is left empty, and that is reported. An equipped game-bound item is re-equipped where the master's slot is empty. Attunement is not planned, because `WritePlan` has no spell slots.
- `MakeLastPlayed` is passed through from `options` unchanged. Where each game stores the last-played slot is the writers' task.
- Without `existingTarget`, only the name, stats and souls are planned (`Items` and `Equipped` are null). The link then tracks items only if its old snapshot is still current.
- The report lists `Problems` (write only when `Ok`), `Lossy` (every lossy step), `NeedsInGameCheck`, `Kept`, `Vaulted`, `Written` and `Committed`. `Committed` is the master with the link, snapshot and vault updated. **Save it only after the writer returns Ok.**

**`ReadBack(LauncherCharacter, game, afterPlay)`** runs after a session. `ReadBackDetailed` gives the report too.

- **Stats**: `StatTranslator.ReadBack` against the written snapshot. A refusal keeps the old points and reports a problem.
- **Souls**: taken from the save.
- **Items**: matched to the snapshot by uid. A record matches when it has the same catalog key, or the same written id (for a stand-in ring).
  - An unchanged item keeps its native state.
  - A changed level or infusion makes the entry native to this game.
  - A missing copy was sold, dropped or used, so it leaves the master.
  - A stack is set to what was found plus what was held back. It becomes native to this game only when it changed here (another id, or another quantity than written). An untouched stack keeps its origin, so it goes home without the stack limit.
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

The examples below come from a scratch run of `Migrator` on the real saves. Counts are from that run; nothing was written.

**A. MIKEBTC (DSR slot 4, Warrior SL 25) -> DS3 `DS30000.sl2` slot 1 (MWP, Warrior).**

- Import:
  - DSR stats `21 8 13 20 16 11 9 9` give launcher points VGR 10, END 1, STR 7, DEX 3 (level 22).
  - There are 55 canonical items.
  - 13 items stay in the DSR vault: 9 keys and the Rite of Kindling, Estus 201 ×5, Darksign, Black Separation Crystal and Eye of Death.
- The plan into the Warrior row gives DS3 stats `24 6 13 11 23 12 8 9 11`, SL 28.
- 44 items are written:
  - **Kept**: DS3 Estus 151 ×3, Ashen Estus 190, Darksign, Black Separation Crystal, Way of White Circlet.
  - **Written**: 39 mapped items.
- **Battle Axe +3 -> 7010002 (+2/10), equipped R1.** This is the item Michael confirmed in game. Also equipped: Dragon Crest Shield L1, Leather Gloves and Boots, Havel's Ring 20020 and Blue Tearstone Ring 20180.
- **Vaulted (16)**, among them: Straight Sword Hilt, Heater Shield, Humanity, Soul of the Moonlight Butterfly, Astora's Straight Sword, Darkmoon Seance Ring, Green Titanite Shard, and Mask of the Mother (so the head slot is empty).
- MWP's own 31 shared items are **displaced** into the DS3 vault.
- Needs in-game check: Hollow Soldier Shield is written as Bonfire Collection row 56390000. That row is only valid in a save loaded with the mod.

**B. MIKE (DS2 slot 1, Swordsman SL 12) -> DS3 `BonfireCollection.sl2` slot 1.**

- 21 items are written and 5 kept (DS3 Estus ×4 …). Bone of Order, Lifegem, Human Effigy and Aged Feather go to the vault. The Human Effigy -> Ember suggestion is not applied.
- Scimitar +1 -> vanilla 4030001 and Shortsword +1 -> 2000001 (DS3 has both).
- Bluemoon Greatsword, Blacksmith's Hammer, and the Tseldora, Wanderer and Imported sets become Bonfire Collection rows (`mod-bonfire`). Each is listed as needs in-game check.

**C. MWP (DS3 slot 1, Warrior SL 17) -> DSR slot 4 (MIKEBTC's slot).**

- 10 of 31 items are written and 21 go to the DSR vault (the Lothric Knight and Northern sets, Life Ring, Ember …).
- MIKEBTC's keys and Estus are kept, and his 55 shared items are displaced, not lost.
- Equipped: only the Battle Axe 701000. The other slots are empty because their items are vaulted, and each empty slot is reported.

**D. MIKEBTC -> DS2 slot 1 (MIKE).**

- Battle Axe +3 -> 2010000 +2. The DS2 maximum is inferred.
- 23 items are vaulted. 11 of them have only an inferred Echoes id, among them Straight Sword Hilt 7212000 and Dragon Crest Shield 18457000.
- The DS2 gestures, Darksign and Black Separation Crystal are kept.

## 6. Needs in-game check (Michael)

1. **Writer output in game.** Load each game's output (from the writers) and check:
   - the kept Estus, keys and Darksign are still there;
   - the Battle Axe is +2 in DS3;
   - the vaulted items are absent;
   - the stats and SL are right.
2. **Bonfire Collection rows.** Do 40M+/56M+/80M+ rows appear, and are they named, in `BonfireCollection.sl2` with the mod loaded? Do they break the vanilla `DS30000.sl2`? Is their upgrade encoding `base + infusion*100 + level`?
3. **Echoes ids.** One DS2 ItemParam dump from Echoes of Lordran (or one item of each kind in a save) would confirm or replace the inferred 7M/17M/52M pattern. That would turn 137 inferred ids into table ids.
4. **DS2 reinforcement maxima.** Is DS2 +10/+5 right for weapons that only DS1 or DS3 classify? Does a DS2 weapon accept the infusion byte?
5. **Stack limits.** Are 99 (and DSR ammo 999) the held-inventory limits in each game?
6. **DSR Estus 200/201.** The names look swapped (`milestone1-results.md`). Both are game-bound, so the migrator is not affected.

## 7. Unknown / open

- **Spell attunement** cannot be planned (`WritePlan` has no spell slots). The slot keeps its own attunement, as far as the writer leaves it.
- **Storage boxes** are not migrated, because DSR and DS2 boxes are not located.
- **No death or boss transfer.** Bosses and deaths are history only: a boss beaten in one game is not beaten in another.
- **Name-match equivalence** (401 DS3 ids) is inferred from names. A row that is wrong in play goes to `manual-links.tsv` (`block`).

## Sources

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
