# EnemyDrops

Builds `data/codex/drops-<game>.tsv`, the Codex's "Drops" section on enemy pages: every item an enemy can drop and
its vanilla chance per kill (no item discovery), straight from the games' own params. Read-only.

How the games decide a drop:

- **DSR / DS3**: each placed enemy (MSB part: model, NpcParam row, CharaInitParam row) has NpcParam lot ids
  (`itemLotId_1..6` / `ItemLotId1..6`, plus DSR's `humanityLotId`). Each lot starts a chain of ItemLotParam rows
  (id, id+1, ... until a gap); each row is one roll that gives one of its eight slots, weighted by
  `lotItemBasePoint` over the row's total (empty slots are "nothing"). `getItemFlagId` marks a one-time drop.
- **DS2**: each map's `generatorparam` row points at a `generatorregistparam` row (EnemyId -> EnemyParam:
  `modelId`, `itemLotId`, `npcStatusId`); the generator's `itemId` overrides the enemy's default lot. Each of an
  `ItemLotParam2_Chr` row's ten slots rolls on its own, `itemWeight` being the percent.

Placements are grouped per Codex page (models.tsv titles, else Smithbox's character / CharaInitParam /
NpcPlayerStatusParam names matched to the imported wiki's enemy, boss and NPC pages). Test and cut maps are left out.

Steps (as run 2026-11-03):

1. `dotnet run -- msb <msb dir> <out.tsv>` for DSR `map/MapStudio/m1*.msb` and DS3 mapstudio (DS3 DLC maps:
   `python bhd.py DLC1.bhd DLC2.bhd` with the UXM keys, then `Dump bhd <bhd.dec> <bdt> <out dir> /map/mapstudio/m45_00_00_00.msb.dcx ...`).
2. `dotnet run -- <dsr|ds3|ds2> <params> <paramdefs> <out dir> <Param,Names*>`: DSR GameParam (vanilla:
   `GameParam.parambnd.dcx.before-spells`) + `paramdef.paramdefbnd.dcx`: NpcParam,ItemLotParam. DS3 Data0.bdt +
   Smithbox DS3 Defs: same. DS2 enc_regulation + Smithbox DS2S Defs: EnemyParam,ItemLotParam2*; DS2 generator
   params (a folder of loose `.param` files) with `*`.
3. `python build.py <dump dir> <alias dir> <data/codex/models.tsv> <data/codex> <wiki dir>`; the alias dir holds
   Smithbox's `Aliases/<game>/Characters.json` and `MapNames.json` and the CharaInitParam / NpcPlayerStatusParam row
   names; the wiki dir holds the Codex's enemy/boss/NPC titles (`wiki-titles.tsv`) and the wikis' redirects.

DS2 note: the regulation read was Echoes of Lordran's installed pack, which adds rows for its own Lordran enemies but
leaves DS2's own drop rows as shipped; only DS2's own maps' generators are read.
