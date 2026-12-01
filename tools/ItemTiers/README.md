# ItemTiers

Builds `data/items/item-tiers.tsv`: every DSR, DS2 and DS3 item with a **tier** (1-10, the
`data/difficulty/area-tiers.tsv` tier of the earliest area it can be had in) and a **rarity** (Common, Uncommon, Rare,
Unique, Boss). The launcher shows both on the Inventory page, the Bottomless Box and Equipment's picker
(`ItemTiers` in DSCollection.Launcher.Model); the games' own menus are untouched. Read-only over the games.

Sources, per game: map treasure (DSR/DS3 MSB treasure events; DS2 `ItemLotParam2_Other` by its row label and id),
enemy drops (MSB enemies -> NpcParam lots; DS2 per-map generators -> EnemyParam -> `ItemLotParam2_Chr`), boss and NPC
rewards (lots no map places, placed by Smithbox's `[place] item` row labels), merchants (`data/npcs/shops-*.tsv`,
tier raised by the bosses, ashes or area the unlock names; boss-soul trades by the soul's boss), DSR boss weapons
(EquipMtrlSetParam sets that take a boss soul) and class starting gear (CharaInitParam / PlayerStatusParam).
A shared map's spot takes the nearest bonfire's area (`data/difficulty/bonfires.tsv`, `data/map/bonfire-areas.tsv`).

Steps (as run 2026-12-01):

1. Params with `tools/EnemyDrops` (`dotnet run -- <game> <params> <defs> <dump>/<game> <Param,...>`):
   DSR `GameParam.parambnd.dcx.before-items` + the install's paramdef bnd: ItemLotParam, ShopLineupParam,
   CharaInitParam, NpcParam, EquipParamWeapon, EquipMtrlSetParam. DS3 install Data0.bdt + Smithbox DS3 Defs:
   ItemLotParam, ShopLineupParam, CharaInitParam, NpcParam, BonfireWarpParam. DS2 install enc_regulation + Smithbox
   DS2S Defs: ItemLotParam2_Other, ItemLotParam2_Chr, PlayerStatusParam, EnemyParam; DS2's loose per-map params
   (BonfireCollection data\ds2\param) `generator*` into `<dump>/ds2gen`.
2. Maps: `dotnet run -- msb <dump>/dsr-msb.tsv <DSR map\MapStudio>` and `... <dump>/ds3-msb.tsv <DS3 mapstudio> <DLC msb dir>`
   (DLC maps from DLC1/DLC2.bdt with EnemyDrops' `bhd.py` + `bhd`).
3. `py -3 build.py <dump> <Smithbox Assets/PARAM> <repo root>`.

Rarity: Boss = a boss soul, or made or traded from one; Common = sold without limit, a repeat drop of 25%+, or 10+
copies placed; Uncommon = a 5-25% drop or 4-9 copies; Rare = a drop under 5% or 2-3 copies; Unique = one per
playthrough. Class starting gear counts once.
