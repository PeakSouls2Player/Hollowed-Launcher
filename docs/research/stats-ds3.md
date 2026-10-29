# Dark Souls III: what one attribute point is worth

Scope: the nine levelable attributes of Dark Souls III, latest patch 1.15.x (Vigor, Attunement,
Endurance, Vitality, Strength, Dexterity, Intelligence, Faith, Luck). The doc also covers soul level,
class starting values, and the non-attribute modifiers that change the same numbers (Ember,
rings, Hollowing). Written for DSCollection, so the launcher can show what a shared character's
numbers mean in DS3 and recompute DS3's soul level.

## How much to trust this

Every table carries one of these labels:

| Label | Meaning |
|---|---|
| **verified (save)** | Checked against Michael's real DS3 save `data/saves/DS30000.sl2` (read-only; decrypted into a scratch dir). See "Verification against Michael's save" at the end. |
| **2 sources agree** | Two independent wikis give the same numbers. Not checked against a save or params. |
| **1 source** | Only one wiki gives the numbers. |
| **derived** | Arithmetic I did on numbers from a source (shown so it can be checked). |
| **unverified** | A wiki claim with no data behind it, a wiki comment, or sources that disagree. Code that relies on one of these must add a `GameCharacter.Warnings` entry. |

The game's own `CalcCorrectGraph` rows (which hold the exact curves for HP, FP, stamina and weapon
and spell scaling) were **not** available. The Souls Modding wiki's DS3 CalcCorrectGraph page does
not exist yet (https://soulsmodding.com/doku.php?id=ds3-refmat%3Aparam%3Acalccorrectgraph returns
"This topic does not exist yet"), and no DS3 install was available to read `Data0.bdt`. A later task
can read the params and replace the wiki tables with exact values.

Patch note: the Fextralife and Fandom pages below are maintained for the current PC version
(1.15.x). None of them states which patch its tables were measured on. The two save checks below
were made on a save Michael played on the current PC version, so those rows at least hold for
1.15.x.

Research note: this session hit a shared web-fetch budget (100 fetches per hour for all agents).
Several pages I would have liked as a second source (Fandom Attunement/Vitality/Luck, Fextralife
Vigor, which blocks robots) could not be read. That is why many tables are **1 source**.

---

## Soul level from attributes

**verified (save)** and **derived** (holds for all 10 classes).

```
SL = VGR + ATN + END + VIT + STR + DEX + INT + FTH + LCK - 89
```

- Every attribute point bought raises SL by exactly 1. There is no per-attribute weighting.
- Unlike DSR, **the class does not matter**: every DS3 class starts with exactly `89 + SL` points.
  Fextralife: "All classes have a stat distribution of 99 points at level 10"
  (https://darksouls3.wiki.fextralife.com/Classes). I checked all 10 rows of the class table below:
  each sums to `89 + SL`.
- Checked on Michael's save: Knight slot (SL 9, sum 98) and a Warrior-start slot (SL 17, sum 106);
  the SL field stored in the save equals `sum - 89` in both.
- Max SL with every attribute at 99: `9 x 99 - 89 = 802`. Fextralife's Level page agrees: max soul
  level 802 (https://darksouls3.wiki.fextralife.com/Level).

Level-up cost (**1 source**, https://darksouls3.wiki.fextralife.com/Level):

- To reach level x for x >= 13: `souls = floor(0.02x^3 + 3.06x^2 + 105.6x - 895)`.
  Check: x = 13 gives 1038.9, so 1038, which matches the table (**derived**).
- Levels 2-12 come from a table instead (each about 2.5% above the last):
  2: 673, 3: 689, 4: 706, 5: 723, 6: 740, 7: 757, 8: 775, 9: 793, 10: 811, 11: 829, 12: 847,
  then 13: 1038, 14: 1238, 15: 1445.

### Class starting values

**1 source** (https://darksouls3.wiki.fextralife.com/Classes), plus Knight **verified (save)**
(Michael's slot 0 is an unlevelled Knight with exactly these values). The Warrior row is consistent
with Michael's slot 1, which is a Warrior plus 10 levels (VGR +4, STR +4, DEX +1, LCK +1).

| Class | SL | VGR | ATN | END | VIT | STR | DEX | INT | FTH | LCK | Sum |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Knight | 9 | 12 | 10 | 11 | 15 | 13 | 12 | 9 | 9 | 7 | 98 |
| Mercenary | 8 | 11 | 12 | 11 | 10 | 10 | 16 | 10 | 8 | 9 | 97 |
| Warrior | 7 | 14 | 6 | 12 | 11 | 16 | 9 | 8 | 9 | 11 | 96 |
| Herald | 9 | 12 | 10 | 9 | 12 | 12 | 11 | 8 | 13 | 11 | 98 |
| Thief | 5 | 10 | 11 | 10 | 9 | 9 | 13 | 10 | 8 | 14 | 94 |
| Assassin | 10 | 10 | 14 | 11 | 10 | 10 | 14 | 11 | 9 | 10 | 99 |
| Sorcerer | 6 | 9 | 16 | 9 | 7 | 7 | 12 | 16 | 7 | 12 | 95 |
| Pyromancer | 8 | 11 | 12 | 10 | 8 | 12 | 9 | 14 | 14 | 7 | 97 |
| Cleric | 7 | 10 | 14 | 9 | 7 | 12 | 8 | 7 | 16 | 13 | 96 |
| Deprived | 1 | 10 | 10 | 10 | 10 | 10 | 10 | 10 | 10 | 10 | 90 |

---

## Summary: per-attribute effects

| Attribute | Effects | Soft caps |
|---|---|---|
| Vigor | Max HP. Frost resistance | 27 (1000 HP), 50 (1300 HP) |
| Attunement | Max FP. Attunement (spell) slots | FP: 35; slots at 10/14/18/24/30/40/50/60/80/99 |
| Endurance | Max stamina. Lightning defense. Bleed resistance | stamina 40 (160) |
| Vitality | Equip load (40 + VIT). Physical defense. Poison resistance | none for load (linear to 99) |
| Strength | STR requirements and scaling. Two-handing counts STR x1.5. Fire defense (plus some physical) | scaling 40, 60 |
| Dexterity | DEX requirements and scaling. Casting speed. Less fall damage | scaling 40, 60; cast speed 50 |
| Intelligence | INT requirements and scaling. Sorcery power; pyromancy and dark-miracle power (with FTH). Magic defense | 40, 60 |
| Faith | FTH requirements and scaling. Miracle power; pyromancy and dark-miracle power (with INT). Dark defense | 40, 60 (some catalysts 45) |
| Luck | Item discovery (100 + LCK). Curse resistance. Bleed/poison build-up on weapons. Hollow-infusion and some unique weapon scaling | bleed scaling stops at 50 |

Every level, whichever attribute it goes into, also raises all flat defenses a little (see
"Defenses and resistances").

Things DS3 attributes do **not** do (there is no DS2-style Adaptability/Agility in DS3):

- No attribute changes roll i-frames, Estus drinking speed or item-use speed. Roll type and
  i-frames come from equip-load ratio only (13 i-frames below 70%, 12 i-frames at 70-99.9%, no roll
  at 100%+) (https://darksouls3.wiki.fextralife.com/Equip+Load,
  https://strategywiki.org/wiki/Dark_Souls_III/Stats). **2 sources agree.**
- Estus count and heal come from Estus Shards and Undead Bone Shards, not attributes.
- Spells do not have per-slot casts as in DSR/DS2: each cast costs FP, so Attunement adds casts by
  adding FP.
- Hollowing does not lower max HP (the Fextralife Hollowing page lists no HP effect,
  https://darksouls3.wiki.fextralife.com/Hollowing). **1 source.**

---

## Vigor: max HP, frost resistance

Source: Fandom (https://darksouls.fandom.com/wiki/Vigor_(Dark_Souls_III)), full table 10-99.
**1 source**, with two rows **verified (save)**: VGR 12 = 454 and VGR 18 = 681 (the save's
"base max HP" field). Fextralife's Vigor page blocks automated fetching, so it could not be used as
a second source. StrategyWiki agrees that 27 VGR gives 1,000 HP
(https://strategywiki.org/wiki/Dark_Souls_III/Stats).

| VGR | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Max HP | 403 | 550 | 764 | 947 | 1056 | 1213 | 1300 | 1323 | 1400 |

Value of one point (**derived** from the table):

- VGR 10-15: 24-35 HP per point, rising.
- VGR 16-26: 44 down to 30 HP per point. This is the best range.
- VGR 27: 1000 HP. Gains drop to about 19-23 per point (first soft cap).
- VGR 28-49: 19 down to 5 per point.
- VGR 50: 1300 HP (second soft cap). From 51 to 99 each point gives 1-3 HP (100 HP over 49 points).

Full table 10-99 (Fandom): 10:403 11:427 12:454 13:483 14:515 15:550 16:594 17:638 18:681 19:723
20:764 21:804 22:842 23:879 24:914 25:947 26:977 27:1000 28:1019 29:1038 30:1056 31:1074 32:1092
33:1109 34:1125 35:1141 36:1157 37:1172 38:1186 39:1200 40:1213 41:1226 42:1238 43:1249 44:1260
45:1269 46:1278 47:1285 48:1292 49:1297 50:1300 51:1302 52:1304 53:1307 54:1309 55:1312 56:1314
57:1316 58:1319 59:1321 60:1323 61:1326 62:1328 63:1330 64:1333 65:1335 66:1337 67:1340 68:1342
69:1344 70:1346 71:1348 72:1351 73:1353 74:1355 75:1357 76:1359 77:1361 78:1363 79:1365 80:1367
81:1369 82:1371 83:1373 84:1375 85:1377 86:1379 87:1381 88:1383 89:1385 90:1386 91:1388 92:1390
93:1391 94:1393 95:1395 96:1396 97:1397 98:1399 99:1400.
Values below 10 were not on the page (only the Sorcerer starts below 10, at VGR 9).

HP multipliers on top of the base:

- **Ember (Embered state): x1.3.** **verified (save)**: slot 0 stores base max HP 454 and max HP
  590 = floor(454 x 1.3). The same character in `BonfireCollection.sl2` (not embered) stores
  454 / 454.
- Slot 1 stores base 681 and max 728 = floor(681 x 1.07). That matches a +7% HP item such as the
  Life Ring, but I did not decode the equipment, so the cause is **unverified**.

Frost resistance (Fandom, **1 source**, only some rows given): VGR 12: 181, 15: 182, 20: 183,
24: 184, 30: 185, 35: 201, 40: 217, 45: 220, 50: 224. So Vigor adds almost nothing to frost
resistance below 30, about 3.2 per point from 30 to 40, then under 1 per point. The page does not
say at what soul level these were measured, and resistances also grow with SL, so treat the
absolute numbers as **unverified**.

---

## Attunement: FP and spell slots

Source: Fextralife (https://darksouls3.wiki.fextralife.com/Attunement). **1 source**, with ATN 10 =
93 FP **verified (save)**. The save also shows ATN 6 = 72 FP (Warrior slot), a row the wiki table
does not have.

| ATN | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Max FP | 93 | 120 | 150 | 189 | 233 | 296 * | 324 | 350 | 450 |
| Slots | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 10 |

\* The fetched table jumped from 35 to 50. 296 at ATN 40 comes from a Fextralife commenter and is
**unverified**. It fits the curve (280 at 35, 324 at 50).

Full FP rows given: 10:93 11:98 12:103 13:109 14:114 15:120 16:124 17:130 18:136 19:143 20:150
21:157 22:165 23:173 24:181 25:189 26:198 27:206 28:215 29:224 30:233 31:242 32:251 33:260 34:270
35:280 50:324 60:350 70:377 80:404 90:430 99:450. Below 10: ATN 6 = 72 (save).

Value of one point:

- ATN 10-20: 5-7 FP per point.
- ATN 20-35: 7-10 FP per point, the best range. 35 is the soft cap.
- ATN 36-99: about 2.5-3 FP per point (**derived**: 35 to 60 is 70 FP over 25 points; 60 to 99 is
  100 FP over 39 points).

Attunement slots (**2 sources agree**: Fextralife Attunement page and
https://strategywiki.org/wiki/Dark_Souls_III/Stats for 10-40; 50-99 Fextralife only):

| ATN reached | 10 | 14 | 18 | 24 | 30 | 40 | 50 | 60 | 80 | 99 |
|---|---|---|---|---|---|---|---|---|---|---|
| Slots | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 |

Below 10 ATN there are 0 slots. A point is worth a slot only at these thresholds.

Not affected by Attunement: casting speed (that is Dexterity in DS3), FP regeneration (a commenter
reports no passive FP regen from ATN, **unverified**), spell damage.

---

## Endurance: stamina, lightning defense, bleed resistance

In DS3, Endurance is stamina only. Equip load moved to Vitality (unlike DSR, where Endurance does
both).

Sources: Fextralife Endurance (https://darksouls3.wiki.fextralife.com/Endurance) and Fextralife
Stamina (https://darksouls3.wiki.fextralife.com/Stamina). These are two pages of the same wiki, so
they count as **1 source**. END 11 = 95 and END 12 = 97 are **verified (save)**.

| END | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Max stamina | 94 | 102 | 112 | 122 | 134 | 160 | 161 | 163 ** | 170 |

\*\* **derived / unverified**: both pages say END 41-99 adds only 10 stamina in total (170 at 99).
A commenter says the +1 steps come at END 46, 52, 58, ... That would give 161 at 46-51 (matching
the table's 161 at 50) and 163 at 58-63. Not measured.

Rows given on the Endurance page: 9:92 10:94 11:95 12:97 13:98 14:100 15:102 16:104 17:106 18:108
19:110 20:112 21:114 22:116 23:118 24:120 25:122 26:125 27:127 28:129 29:132 30:134 31:136 32:139
33:141 34:144 35:146 36:149 37:152 38:154 39:157 40:160 45:160 50:161.
The two pages disagree at END 17 (Endurance page 106, Stamina page 104) and END 18-19 (108/110 vs
106/108). **unverified** for 17-19.

Value of one point:

- END 10-25: about 2 stamina per point.
- END 25-40: about 2.5 stamina per point, the best range. 40 is the soft cap.
- END 41-99: about 0.17 stamina per point (10 over 59 points).

Stamina regeneration does not depend on Endurance: 45/s below 70% equip load, 37/s at 70%+ (Stamina
page, **1 source**). Rings and items change it (Chloranthy Ring, Green Blossom, Grass Crest
Shield).

Lightning defense and bleed resistance (Endurance page, **1 source**, test character's SL not
given, so **unverified** in absolute terms):

| END | 10 | 15 | 20 | 25 | 30 | 35 | 40 | 45 | 50 |
|---|---|---|---|---|---|---|---|---|---|
| Lightning defense | 83 | 89 | 96 | 101 | 106 | 118 | 130 | 140 | 149 |
| Bleed resistance | - | 163 | 164 | 165 | 166 | 182 | 198 | 201 | 205 |

The pattern: bleed resistance barely moves below END 30, then +3.2 per point from 30 to 40, then
under 1 per point. The Endurance page's text says "+1.1 Lightning defense, +0.4 in other defenses,
+0.2 in all resistances" per point. A commenter disputes the lightning figure (1.5-2 per point).

---

## Vitality: equip load, physical defense, poison resistance

Equip load (**2 sources agree**: Fextralife Equip Load page, "40.0 + 1.0 for each point of
Vitality", https://darksouls3.wiki.fextralife.com/Equip+Load; and the Fextralife Vitality page's
table, https://darksouls3.wiki.fextralife.com/Vitality. Same wiki, but the table was measured
separately):

```
max equip load = 40 + VIT     (linear 1-99, no soft cap)
```

| VIT | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Max equip load | 50 | 55 | 60 | 65 | 70 | 80 | 90 | 100 | 139 |
| Physical defense | 86 | 90 | 100 | 111 | 119 | 135 | 142 | 150 | 176 |
| Poison resistance | 109 | 110 | 111 | 112 | 113 | 145 | 152 | 159 | 208 |

The physical defense and poison resistance rows come from the Vitality page only (**1 source**,
measured on a Cleric starting at SL 7; each row's SL rises with VIT). Physical defense gains about
1.5-2 per point from 15 to 40 and 0.5-1 per point outside that range. Poison resistance gains about
3 per point from 30 to 40 and little elsewhere.

Equip-load ratio breakpoints (**2 sources agree**, Fextralife Equip Load and StrategyWiki):

| Ratio | State | Roll |
|---|---|---|
| < 30% | Light | Longer roll, 13 i-frames, fast backstep |
| 30% - 69.9% | Medium | Normal roll, 13 i-frames |
| 70% - 99.9% | Heavy | "Fat roll", 12 i-frames, slow backstep, stamina regen about 20% slower |
| >= 100% | Overburdened | No roll, backstep or run |

Modifiers (Fextralife Equip Load, **1 source**): Havel's Ring +15/17/18/19% (+0/+1/+2/+3), Ring of
Favor +5/6/7/8%. The two multiply: 139 x 1.19 x 1.08 = 178.6 is the stated maximum (**derived**
check: 178.64). Prisoner's Chain adds +5 to VIT itself, so it also raises load by 5 but does nothing
at VIT 99.

---

## Strength

Source: Fextralife (https://darksouls3.wiki.fextralife.com/Strength), with StrategyWiki agreeing on
the scaling caps. **2 sources agree** on caps; per-point damage numbers **not available**.

- **Weapon requirements and damage scaling.** "Strength's attack damage per point has a soft cap at
  40, 60, and a hard cap at 99." The real curve is a CalcCorrectGraph row (each weapon uses one).
  How much AR one point adds depends on the weapon, its upgrade, infusion and scaling letter, so no
  single per-point number exists.
- **Two-handing:** effective STR = STR x 1.5 (rounding not stated) for the weapon held in two hands, so 27 STR
  reaches the 40 soft cap two-handed and 66 reaches 99. It does not raise defenses.
- **Defense:** about +1.1 fire defense and +0.73 physical defense per point, plus +0.4 to other
  defenses and +0.2 to resistances (Fextralife prose, **unverified**). Fextralife's fire table
  (STR: fire defense): 25: 100, 30: 105, 35: 117, 40: 129, 45: 139, 50: 148. It does not match the
  1.1-per-point prose.

| STR | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Scaling zone | full | full | full | full | full | 1st soft cap | reduced | 2nd soft cap | hard cap |
| Fire defense (Fextralife table) | - | - | - | 100 | 105 | 129 | 148 | - | - |

---

## Dexterity

Source: Fextralife (https://darksouls3.wiki.fextralife.com/Dexterity) and StrategyWiki.
**2 sources agree** on cast-speed cap 50 and on reduced fall damage. Damage caps: Fextralife says
"gradual soft cap at 40, a hard cap above 80, and stops at 99"; StrategyWiki says 40 and 60.
**unverified** which is right for the second cap.

- Weapon requirements and DEX scaling (soft cap 40; see above for the disputed second cap).
- **Casting speed:** higher DEX shortens spell cast animations, capped at 50 DEX (StrategyWiki also
  says rings such as the Sage's Ring raise the cap). No per-point table exists on either page. One
  commenter's frame counts (Great Chaos Fire Orb at 60 fps: 65 frames at 40 DEX, 63 frames at 48
  DEX with rings) suggest a few frames in total. **unverified**.
- **Fall damage:** reduced by DEX (both pages). No numbers.
- **Defense:** Fextralife says "Defenses do not scale with Dexterity directly, but rather with
  overall Soul Level". Dexterity has no specialty defense.

---

## Intelligence

Source: Fextralife (https://darksouls3.wiki.fextralife.com/Intelligence). **1 source.**

- Weapon requirements and INT scaling (for weapons and infusions that scale with INT). Soft caps 40
  and 60, hard cap 99.
- **Spell power:** sorceries use INT; pyromancies and dark miracles use INT and FTH. Same caps
  (40, 60). Fextralife's spell-buff sample: INT 15: +0, 16: +0, 20: +5, 21: +7, 22: +9, 23: +11
  (depends on the catalyst, so not a general table).
- Requirements: 50 INT casts every sorcery.
- **Defense:** about +1.1 magic defense per point (prose). Table (INT: magic defense): 15: 86,
  20: 91, 25: 92, 30: 107, 35: 119, 40: 131, 45: 141, 50: 150. **unverified** (SL of the tester not
  given; the 20-25 step is suspiciously flat).

---

## Faith

Source: Fextralife (https://darksouls3.wiki.fextralife.com/Faith), StrategyWiki agreeing on 40/60.
**2 sources agree** on weapon caps.

- Weapon requirements and FTH scaling: soft caps 40 and 60, stops at 99.
- **Spell power:** miracles use FTH (soft cap 40, 45 or 60 depending on the talisman/chime);
  dark miracles and pyromancies use FTH and INT (dark-catalyst soft cap 45; pyromancy flame 40).
- Requirements: 45 FTH casts every miracle.
- **Defense:** about +1.1 dark defense per point, +0.4 other defenses, +0.2 resistances (prose,
  **unverified**; no table).

---

## Luck

Source: Fextralife (https://darksouls3.wiki.fextralife.com/Luck); StrategyWiki agrees on item
discovery and on bleed/poison. **2 sources agree** on item discovery.

**Item discovery = 100 + LCK.**

| LCK | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Item discovery | 110 | 115 | 120 | 125 | 130 | 140 | 150 | 160 | 199 |
| Curse resistance (Fextralife column) | ? | ? | ? | ? | ? | 30 | 36 | 40 | 50 |

Curse resistance: the Fextralife table starts at LCK 31 with value 3 and rises 3 per point to 30 at
LCK 40, then 1 per 1-4 points to 50 at LCK 99. These look like **increases over the value at LCK
30**, not the menu value (a menu curse resistance of 3 is not plausible). **unverified**; use only
the shape: Luck does little for curse resistance below 31, is strongest 31-40, and tapers after.

**Bleed and poison build-up on weapons** (Fextralife, **1 source**, mechanism only):

- Luck raises status build-up per hit, not the damage the status deals.
- Weapons with innate bleed/poison and Blood- or Poison-infused weapons scale build-up with LCK.
  Fextralife says the gain is best from 25 to 50 and stops at 50. Dorhy's Gnawing does not scale.
- Example (Warden Twinblades bleed per hit, base / +10): LCK 15: 31/61, 20: 31/63, 25: 32/66,
  30: 34/70, 35: 35/74, 40: 36/77, 45: 37/80, 50: 38/83, 55 and 60: 38/83 (no further gain).

**Damage scaling:** Hollow-infused weapons scale with Luck, as do Anri's Straight Sword and the
Man-grub's Staff's spells.

**Hollowing and Luck:** while Hollow (Hollowing 15+), a Hollow-infused weapon raises Luck by up to
+5 at +10, and a Hollow shield/off-hand stacks (Fextralife Luck page; the Hollowing page repeats it
as a comment). **unverified.** That bonus is temporary and is not part of the stored LCK value.

Defense: +0.4 all defenses, +0.2 all resistances per point (prose, **unverified**).

---

## Defenses and resistances

How flat defense works in DS3 is the least certain part of this doc.

- Every level, in any attribute, raises all flat defenses and resistances a little. Fextralife's
  Dexterity page: "Defenses do not scale with Dexterity directly, but rather with overall Soul
  Level; defense gains are not affected by starting class." The other attribute pages express the
  same thing as "+0.4 to all defenses and +0.2 to all resistances per point".
- On top of that, some attributes raise one defense or resistance more:

| Attribute | Extra defense | Extra resistance |
|---|---|---|
| Vigor | - | Frost |
| Endurance | Lightning | Bleed |
| Vitality | Physical | Poison |
| Strength | Fire (and some physical) | - |
| Intelligence | Magic | - |
| Faith | Dark | - |
| Luck | - | Curse |
| Attunement, Dexterity | none | none |

  Sources: StrategyWiki (Vigor/Endurance/Vitality/Strength/Intelligence/Faith/Luck mappings) and the
  Fextralife attribute pages. **2 sources agree** on the mapping; per-point numbers **unverified**.
- The Fextralife Defense page only explains damage reduction (damage taken is between 10% and 90%
  of attack, depending on the attack/defense ratio) and gives no per-level numbers
  (https://darksouls3.wiki.fextralife.com/Defense).
- The launcher should not try to recompute DS3 defenses. They are derived by the game at load time
  and are not part of the shared character.

---

## What DSCollection should do with this

- **Soul level:** recompute it as `sum of the 9 attributes - 89`. This is exact and class-independent.
- **HP/FP/stamina:** the game recomputes these from attributes when the save loads (the save also
  stores current/max/base values; see below). If the launcher writes new attributes, it should also
  write consistent `base max` values from the tables above, or leave them for the game to fix, and
  add a `GameCharacter.Warnings` entry that the base-max values are wiki-derived.
- Anything marked **unverified** above (defense numbers, curse/frost/bleed resistance tables,
  stamina 41-99, FP at 40, Luck/Hollow bonus) must not be shown as exact.

---

## Verification against Michael's save

Done read-only. `data/saves/DS30000.sl2` and `data/saves/BonfireCollection.sl2` were read; nothing
under `data/saves` was written. Each BND4 entry was decrypted in a scratch directory with the DS3
key from `vendor/SoulsFormatsNEXT/.../SL2Decryptor.cs` (16-byte MD5, 16-byte IV, AES-128-CBC).

The player-stats block was found by scanning slots for an `HP, MaxHP, BaseMaxHP` int32 triple
followed by an FP triple. Its offset **differs per slot** (0x10450, 0xD154 and 0x11560 in
`USER_DATA000-002` of `DS30000.sl2`), so a reader must locate it by pattern, not by a fixed offset.
Layout relative to the HP field (int32 each):

| +off | Field | Slot 0 (Knight) | Slot 1 (Warrior +10) |
|---|---|---|---|
| 0x00 | HP | 590 | 728 |
| 0x04 | Max HP | 590 | 728 |
| 0x08 | Base max HP | 454 | 681 |
| 0x0C | FP | 93 | 12 |
| 0x10 | Max FP | 93 | 72 |
| 0x14 | Base max FP | 93 | 72 |
| 0x1C | Stamina | 95 | 97 |
| 0x20 | Max stamina | 95 | 97 |
| 0x24 | Base max stamina | 95 | 97 |
| 0x2C | Vigor | 12 | 18 |
| 0x30 | Attunement | 10 | 6 |
| 0x34 | Endurance | 11 | 12 |
| 0x38 | Strength | 13 | 20 |
| 0x3C | Dexterity | 12 | 10 |
| 0x40 | Intelligence | 9 | 8 |
| 0x44 | Faith | 9 | 9 |
| 0x48 | Luck | 7 | 12 |
| 0x54 | Vitality | 15 | 11 |
| 0x58 | Soul level | 9 | 17 |
| 0x5C | Souls held | 3184 | 0 |
| 0x60 | Soul memory | 3288 | 15380 |

What this confirms:

- SL = sum - 89 (98 - 89 = 9; 106 - 89 = 17).
- HP: VGR 12 = 454, VGR 18 = 681 (Fandom table). Ember x1.3 (454 to 590).
- FP: ATN 10 = 93 (Fextralife), ATN 6 = 72 (new row).
- Stamina: END 11 = 95, END 12 = 97 (Fextralife).
- Slot 0 is the Knight class row exactly, unlevelled.

Slot 2 is a second unlevelled Knight (same values, 3152 souls). `BonfireCollection.sl2` holds the
same three characters, with the Knight's max HP at 454 (not embered there). The slot-1 ratio
728/681 = 1.069 points to a +7% HP item, but equipment was not decoded (**unverified**).

Five int32 values at +0xC8 (Knight 144, 149, 144, 129, 142; Warrior 176, 191, 176, 169, 194) look
like derived defense or resistance values, but I could not identify them. **unverified**; do not
use them.

The first-pass offsets are my own reading of these two saves and are **verified (save)** only for
this file and this patch. Someone else owns the DS3 save reader. Its author should cross-check these
offsets against an open-source DS3 save editor before relying on them.

## Sources

- Fandom, Vigor (Dark Souls III): https://darksouls.fandom.com/wiki/Vigor_(Dark_Souls_III)
- Fandom, Endurance (Dark Souls III): https://darksouls.fandom.com/wiki/Endurance_(Dark_Souls_III)
- Fextralife DS3: Attunement, Endurance, Stamina, Vitality, Equip Load, Strength, Dexterity,
  Intelligence, Faith, Luck, Classes, Level, Hollowing, Defense, all under
  https://darksouls3.wiki.fextralife.com/<Page> (for example https://darksouls3.wiki.fextralife.com/Luck)
- StrategyWiki, Dark Souls III/Stats: https://strategywiki.org/wiki/Dark_Souls_III/Stats
- Souls Modding wiki DS3 reference index: https://soulsmodding.com/doku.php?id=ds3-refmat:main
- Michael's save `data/saves/DS30000.sl2` (and `BonfireCollection.sl2`), read-only.
