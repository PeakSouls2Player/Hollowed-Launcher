# Difficulty tiers

Decision doc (Claude Doc): https://claude.ai/artifact/YVM7FMz98HdX3h9qEE3SyX

## Decided (Michael, 2026-10-30)

- Every area of DSR, DS2 SotFS and DS3 has a shared tier 1-10. The launcher shows the character's tier and lists the
  areas of all three games by tier, with the bonfires the character has lit (Bonfires page).
- Default preset **Off**: enemies stay vanilla, tiers are only shown. **Scaled** (area rises to the character's tier
  minus one) and **Hard** (to the character's tier) are opt-in, single-player only, and only ever make an area harder.
  Online play always uses the area's own tier. **Tiered** tunes areas so a tier means the same in all three games.
- Character tier = the higher of the level tier (launcher level bands) and the gear tier (best weapon upgrade share);
  it doubles as the future PvP bracket.
- In game, the area-name banner gets a second line "DIFFICULTY LEVEL III ZONE" in the tier's colour
  (`TierStyle`, colours shared with the launcher).

## How the tiers were measured

DSR and DS3 scale every area themselves: each enemy's NpcParam row carries an area SpEffect (DSR 7003-7015, DS3
7010-7140) whose `maxHpRate`, attack and defense rates multiply the enemy. DSR runs from 1.2x HP (Undead Burg) to 2.7x
(Kiln), DS3 from 1.116x (High Wall) to 4.516x (Kiln). Tier = 1 + round(7 x ln(rate) / ln(that game's Kiln rate)), so
each base game spans tiers 1-8. Hubs stay at 1; DSR's Oolacile measures 7 and is floored at 8 because it is reached late.
DS3's DLC maps are not in BonfireCollection's unpacked data, so Ariandel (9) and the Dreg Heap / Ringed City (10) are
not measured.

DS2 has no area multiplier (each area has its own EnemyParam rows). Median enemy HP and souls per area disagree with the
known progression (Brightstone Cove measures as tier 2, Heide's Tower as 6), so DS2 keeps the hand placement and the
measured value is listed beside each area in `data/difficulty/area-tiers.tsv`.

Raw measurements and the survey tool (cloud-only, uses a SoulsFormats build that tolerates DS2's padding bits) are in
the project files under `difficulty/`.

## Data

- `data/difficulty/area-tiers.tsv`: one row per area: game, tier, draft tier, level band, measure, value, source
  (map and SpEffect), DS2 bonfire ids, note.
- `data/difficulty/bonfires.tsv`: DS2 bonfires (MapObjectBonfireParam id; lit when the save's bonfire level is > 0) and
  DS3 bonfires (BonfireWarpParam row and its lit event flag, names from the game's menu text). DSR bonfires are not
  listed yet: their lit flags are not decoded.
- Checked on Michael's saves: DS3 "MWP" reads Firelink Shrine, Cemetery of Ash, Iudex Gundyr, High Wall of Lothric and
  Tower on the Wall as lit (matches save-ds3.md). DS2's bonfire table also holds ids 40050-48150 that no row name
  covers; they are kept in `BonfiresLit` and ignored by the browser.

## Next

- Scaled/Hard for DSR and DS3 need no DLL: before launch, the launcher rewrites the area SpEffect rows (7003-7015,
  7010-7140) with the rates of the effective tier. Areas that share a row rise together. Needs Michael's OK before any
  game file is written.
- DS2 needs the DLL (or, as a stopgap, the per-bonfire Ascetic level in the save).
- DSR bonfire flags, banner text (PlaceName FMG), Travel (owned by the auto-boot work).
