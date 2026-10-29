# Dark Souls Remastered (DSR): what one attribute point is worth

Scope: the eight levelable attributes of Dark Souls Remastered (Vitality, Attunement, Endurance,
Strength, Dexterity, Resistance, Intelligence, Faith), plus Humanity because it feeds the same
defense formula and owns item discovery and curse resistance. Written for DSCollection, so the
launcher can show what a shared character's numbers mean in DSR and recompute DSR's soul level.

## How much to trust this

Nothing here has been checked against a real DSR save. Michael has no DSR save, and the game's
own `GameParam` values (CalcCorrectGraph rows) were not available to read. All numbers come from
community wikis. Each table carries one of these labels:

| Label | Meaning |
|---|---|
| **2 sources agree** | Two independent wikis give the same numbers. This is the best we have. Still not checked against a save or params. |
| **1 source** | Only one wiki gives the numbers. |
| **derived** | Arithmetic I did on numbers from a source (shown so it can be checked). |
| **unverified** | A claim from a wiki or its comments with no data behind it, or two sources disagree. Code that relies on one of these must add a `GameCharacter.Warnings` entry. |

DSR and PTDE (Prepare to Die Edition): Fextralife's DSR page lists no changes to stats, leveling,
HP, stamina, equip load, defenses or resistances. Its only listed changes are to Estus for
phantoms and humanity healing during invasions
(https://darksouls.wiki.fextralife.com/Dark+Souls+Remaster). The one stat-adjacent change found is
the poison tick rate: same damage per tick, faster ticks, so more total damage
(https://darksouls.wikidot.com/poison). Every table below is a PTDE-era wiki table and is assumed to
hold for DSR. That assumption is **unverified**.

### Primary-data pointer (for a future check against params)

The Souls Modding wiki's DS1 "Vanilla CalcCorrectGraph" page lists which param rows drive which
player stat (https://soulsmodding.com/doku.php?id=ds1-refmat:vanilla-calccorrectgraph). It does not
give the rows' numbers:

| Row | Drives | Input |
|---|---|---|
| 0 | Weapon scaling (STR/DEX; normal, raw, crystal, unique weapons) | the stat |
| 1 | Weapon scaling (INT/FTH; magic, enchanted, divine, occult weapons) | the stat |
| 11-16 | Catalyst and talisman spell scaling (Logan's, Talisman, Darkmoon, generic catalyst, static, Ivory/Sunlight) | INT or FTH |
| 100 | Max HP | Vitality |
| 102 | "Natural" (base) defense | sum of all stats |
| 110 / 111 | Poison / toxic resistance | Resistance |
| 112 | Bleed resistance | Endurance |
| 113 | Curse resistance | Humanity |
| 200 | Level-up soul cost | soul level |

The same page says max stamina and equip load are **hardcoded**, not param-driven. The field
semantics (piecewise stages `stageMaxVal0-4` / `stageMaxGrowVal0-4` with per-stage exponent
`adjPt_maxGrowVal0-3`) are on https://soulsmodding.com/doku.php?id=ds1-refmat:param:calccorrectgraph.
A later task can read `GameParam.parambnd.dcx` from a DSR install and replace every wiki table
below with param-exact values.

---

## Soul level from attributes

DSR does not use soul level for anything mechanical by itself. Defenses come from the stat total
(see "Defenses" below). Soul level is purely sum-based:

- **Every attribute point bought raises SL by exactly 1.** There is no per-attribute weighting.
- **Starting level ignores Resistance.** In every class, the seven attributes other than Resistance
  sum to `71 + starting SL`. Two quotes: wikidot, "Disregarding the Resistance figure, all classes
  start with a total of 71 stat points plus one per Soul Level"
  (https://darksouls.wikidot.com/classes); Fextralife, "The starting level of a character ignores
  the Resistance stat" (https://darksouls.wiki.fextralife.com/Classes). I checked this against all
  10 classes below, and it holds for every one (**derived**, exact).

So, for a character of a known starting class:

```
SL = (VIT + ATT + END + STR + DEX + INT + FTH) - 71  +  (RES - classStartRES)
   = startSL + (sum of all 8 attributes - classStartSum8)
```

Because Resistance's class value is "free", **the class matters**. You cannot get SL from the
attributes alone unless you know the starting class, or at least its starting Resistance. If only
the 8 attributes are known, `SL = sum8 - 82` is exact for every class whose starting RES is 11
(Warrior, Bandit, Hunter, Cleric, Deprived). It is off by -1 to +3 for the others.

Max SL with every attribute at 99 is `792 - classStartSum8 + startSL`. That gives 709 (Wanderer,
Pyromancer) to 713 (Sorcerer), matching wikidot's class table
(https://darksouls.wikidot.com/soul-level).

Level-up cost (wikidot, **1 source**, said to be accurate for level 12 and up):
`souls = 0.02x^3 + 3.06x^2 + 105.6x - 895`, x = level. The cost depends only on the level, not the
class. The game reads it from CalcCorrectGraph row 200.

### Class starting values (**2 sources agree**: wikidot classes page and Fextralife Classes page)

| Class | SL | VIT | ATT | END | STR | DEX | RES | INT | FTH | Sum of 8 | Max SL |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Warrior | 4 | 11 | 8 | 12 | 13 | 13 | 11 | 9 | 9 | 86 | 710 |
| Knight | 5 | 14 | 10 | 10 | 11 | 11 | 10 | 9 | 11 | 86 | 711 |
| Wanderer | 3 | 10 | 11 | 10 | 10 | 14 | 12 | 11 | 8 | 86 | 709 |
| Thief | 5 | 9 | 11 | 9 | 9 | 15 | 10 | 12 | 11 | 86 | 711 |
| Bandit | 4 | 12 | 8 | 14 | 14 | 9 | 11 | 8 | 10 | 86 | 710 |
| Hunter | 4 | 11 | 9 | 11 | 12 | 14 | 11 | 9 | 9 | 86 | 710 |
| Sorcerer | 3 | 8 | 15 | 8 | 9 | 11 | 8 | 15 | 8 | 82 | 713 |
| Pyromancer | 1 | 10 | 12 | 11 | 12 | 9 | 12 | 10 | 8 | 84 | 709 |
| Cleric | 2 | 11 | 11 | 9 | 12 | 8 | 11 | 8 | 14 | 84 | 710 |
| Deprived | 6 | 11 | 11 | 11 | 11 | 11 | 11 | 11 | 11 | 88 | 710 |

Every class starts with 0 Humanity. Sources: https://darksouls.wikidot.com/classes and
https://darksouls.wiki.fextralife.com/Classes.

---

## Summary: per-attribute effects

| Attribute | Effects | Soft caps |
|---|---|---|
| Vitality | Max HP. Base defense (through the stat total, like every attribute) | 30, 50 |
| Attunement | Attunement (spell) slots. Base defense | slots stop at 50 |
| Endurance | Max stamina, **and** equip load, **and** bleed resistance. Base defense | stamina stops at 40. Equip load is linear to 99 |
| Strength | STR weapon/shield requirements and STR scaling damage. Two-handing counts STR x1.5. Base defense | scaling 20, 40 |
| Dexterity | DEX requirements and scaling. Cast speed of attack spells. Base defense | scaling 20, 40. Cast speed tops out at 45 |
| Resistance | Extra physical defense and fire defense, plus poison (and toxic) resistance. Base defense | 15, 30 (gains roughly halve at each) |
| Intelligence | INT requirements and scaling. Sorcery power (catalyst Magic Adjust). Homing Soulmass projectile count. Base defense | weapons 40/50. Catalysts 50 (Logan's 45) |
| Faith | FTH requirements and scaling. Miracle power (talisman Magic Adjust). Extra magic defense. Base defense | weapons 50. Talismans 50 |
| Humanity (not levelable) | Item discovery. Curse resistance. Adds to the stat total for defense. Chaos/Humanity weapon scaling | item discovery 10, curse 30 |

Things DSR attributes do **not** do (there is no DS2-style Agility in DSR):

- No attribute changes roll i-frames, Estus drinking speed or item-use speed. Roll type and
  i-frames depend only on equip-load percentage (and rings such as the Dark Wood Grain Ring).
  Sources: https://darksouls.wikidot.com/endurance and https://darksouls.fandom.com/wiki/Stamina.
- Attunement does not change spell casts per slot (each spell has fixed uses per slot) or cast
  speed (Dexterity does) (https://darksouls.wikidot.com/attunement).
- Hollowing does not reduce max HP in DSR (https://darksouls.wikidot.com/vitality,
  https://darksouls.wiki.fextralife.com/Humanity). Curse halves max HP.
- Vitality has no direct effect on poison, bleed or curse resistance.

---

## Vitality: max HP

**2 sources agree** (wikidot https://darksouls.wikidot.com/vitality and Fandom
https://darksouls.fandom.com/wiki/Vitality_(Dark_Souls)). Fextralife
(https://darksouls.wiki.fextralife.com/Vitality) differs by 1 HP at VIT 8, 10, 14, 17, 19 and 20
(for example, 572 instead of 573 at VIT 10). I took the two sources that agree.

| VIT | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Max HP | 573 | 682 | 793 | 938 | 1100 | 1325 | 1500 | 1588 | 1900 |

Value of one point:

- VIT 1-15: about 20 HP per point.
- VIT 16-30: about 22-34 HP per point. Gains rise toward 30, the sweet spot.
- VIT 31-40: about 22 HP per point.
- VIT 41-50: about 20 HP per point, falling to 11 at 50.
- VIT 51-99: about 8-9 HP per point, falling to 6-7.

The soft caps are 30 and 50. VIT 1 = 400 HP. Rings and items multiply the base: Ring of Favor and
Protection +20%, Tiny Being's Ring +5%, Mask of the Mother +10%, Dusk Crown Ring -50%. Curse -50%
(wikidot).

Full 1-99 table (wikidot and Fandom; 41-99 identical on all three wikis): 1:400 2:415 3:433 4:451
5:471 6:490 7:511 8:531 9:552 10:573 11:594 12:616 13:638 14:659 15:682 16:698 17:719 18:742 19:767
20:793 21:821 22:849 23:878 24:908 25:938 26:970 27:1001 28:1034 29:1066 30:1100 31:1123 32:1147
33:1170 34:1193 35:1216 36:1239 37:1261 38:1283 39:1304 40:1325 41:1346 42:1366 43:1386 44:1405
45:1424 46:1442 47:1458 48:1474 49:1489 50:1500 51:1508 52:1517 53:1526 54:1535 55:1544 56:1553
57:1562 58:1571 59:1580 60:1588 61:1597 62:1606 63:1615 64:1623 65:1632 66:1641 67:1649 68:1658
69:1666 70:1675 71:1683 72:1692 73:1700 74:1709 75:1717 76:1725 77:1734 78:1742 79:1750 80:1758
81:1767 82:1775 83:1783 84:1791 85:1799 86:1807 87:1814 88:1822 89:1830 90:1837 91:1845 92:1852
93:1860 94:1867 95:1874 96:1881 97:1888 98:1894 99:1900.

---

## Attunement: spell slots

**2 sources agree** (https://darksouls.wikidot.com/attunement,
https://darksouls.wiki.fextralife.com/Attunement).

Slots by ATT: 0-9 → 0, 10-11 → 1, 12-13 → 2, 14-15 → 3, 16-18 → 4, 19-22 → 5, 23-27 → 6,
28-33 → 7, 34-40 → 8, 41-49 → 9, 50+ → 10.

| ATT | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Slots | 1 | 3 | 5 | 6 | 7 | 8 | 10 | 10 | 10 |

- A point is worth a slot only at the thresholds 10, 12, 14, 16, 19, 23, 28, 34, 41 and 50. Every
  other point gives no slot, only base defense and SL.
- The White Seance Ring and the Darkmoon Seance Ring each add 1 slot, so 12 is the maximum.
- Some spells take 2 slots. Casts come from the spell itself: attuning the same spell twice doubles
  its casts.
- No effect on casting speed, FP (DSR has no FP) or spell power. A Fextralife commenter says spell
  effects are better at 99 ATT. This is **unverified** and anecdotal.

---

## Endurance: stamina, equip load, bleed resistance

In DSR, Endurance covers **both** stamina and equip load (DS2 splits these into END/VIT, and DS3
into END/VIT). It also gives bleed resistance.

Source: wikidot (https://darksouls.wikidot.com/endurance) gives the full 1-99 table. Fextralife
(https://darksouls.wiki.fextralife.com/Endurance) agrees on stamina and equip load at 10, 20, …, 99.
Fandom (https://darksouls.fandom.com/wiki/Stamina) agrees on stamina 88 at END 8, 110 at 20, 160 at
40, and on `equip load = 40 + END`.

| END | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Max stamina (**2 sources agree**) | 91 | 100 | 110 | 121 | 133 | 160 | 160 | 160 | 160 |
| Equip load (**2 sources agree**, formula) | 50.0 | 55.0 | 60.0 | 65.0 | 70.0 | 80.0 | 90.0 | 100.0 | 139.0 |
| Bleed resistance (**1 source**) | 30 [sic, see note] | 60 | 73 | 87 | 100 | 107 | 114 | 122 | 150 |

### Stamina

- END 1-8: +1 per point (END 1 = 81, END 8 = 88).
- END 9-20: about +2 per point.
- END 21-40: +2 to +3 per point.
- Above 40: **0**, capped at 160.
- Fandom's summary gave END 1 as 80. Wikidot gives 81, which fits the +1 per point run up to
  88 at END 8, so I used 81. This value is **unverified**.
- Ring of Favor and Protection: +20% (192 maximum).
- Base regeneration is 45 per second (Fandom). It is cut 20% above 50% equip load and 30% above
  100%. It is cut 80% while guarding or on a ladder.
- Stamina is **hardcoded**, not a CalcCorrectGraph row (Souls Modding).

### Equip load

`equip load = 40 + END`, so exactly +1.0 per point all the way to 99. There is no soft cap.

- Multipliers: Havel's Ring +50%, Ring of Favor and Protection +20%, Mask of the Father +5%
  (wikidot).
- Armor, weapons, shields and catalysts count toward the load. Rings, ammo and consumables do not.

Roll and movement by load percentage (wikidot, Fandom, **2 sources agree**):

| Load | Weight class | Roll and movement |
|---|---|---|
| < 25% | Light | Fast roll |
| 25-50% | Medium | Mid roll, slightly fewer i-frames |
| > 50-100% | Heavy | Fat roll, much shorter invulnerability, slower |
| ≥ 100% | Over-encumbered | No roll, no sprint, walk only |

This is the only way a DSR attribute affects i-frames: through Endurance raising the load limit.

### Bleed resistance

Driven by CalcCorrectGraph row 112. Values are from the wikidot table only.

- END 1-9: +3 to +4 per point (10 at END 1, 37 at END 9).
- END 10-15: +4 per point.
- END 15-30: about +2.7 per point.
- Above 30: about +0.7 per point (+7 per 10 levels), up to 150 at 99.

**Note:** wikidot prints 30 at END 10, between 37 (END 9) and 44 (END 11). That is impossible for a
monotonic curve. 40 fits the neighbours, so this is a source typo; I verified the page itself
prints 30. The page also prints 128, 127, 128 at END 66-68. Treat both as **unverified**.

From END 15 upward, the bleed curve is the same as the poison-from-Resistance curve (both 60, 73,
100, 107, 114, 122, 150 at 15, 20, 30, 40, 50, 60, 99). Bleed damage itself is a share of max HP:
weapon bleed rating / 10 percent, for example 300 → 30%
(https://darksouls.fandom.com/wiki/Bleed_(Dark_Souls)).

---

## Strength

Strength gives weapon and shield requirements, damage on STR-scaling weapons, and base defense
(through the stat total). It has no direct effect on equip load, stamina or swing speed.

Sources: https://darksouls.wikidot.com/strength,
https://darksouls.fandom.com/wiki/Strength_(Dark_Souls),
https://darksouls.wiki.fextralife.com/Strength.

- **Two-handing** counts Strength x1.5, rounded down, for both requirements and damage. Fist
  weapons and greatbows are exceptions. So two-handed scaling caps at an effective 99 when the real
  STR is 66.
- **Below the requirement:** damage is reduced and the moveset changes to slow swings. Strength is
  the only stat that changes animations. A shield below its requirement staggers you when blocking.

### Scaling curve

CalcCorrectGraph row 0 is used for STR and DEX on normal, raw, crystal and unique weapons. On
magic, enchanted, divine and occult paths, STR/DEX use row 1 (soft cap 50), per wikidot.

The table below shows the share of a weapon's full stat bonus reached at each stat level.
Fextralife gives the anchors 10 → 5%, 20 → 40%, 40 → 85%, 99 → 100%, with a constant rate per
level inside each range (https://darksouls.wiki.fextralife.com/Weapon+Scaling). The in-between
values are linear interpolation (**derived**; the real param exponents are **unverified**).

| STR/DEX | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Share of full bonus | 5% | 22.5% | 40% | 51.3% | 62.5% | 85% | 87.5% | 90.1% | 100% |
| Gain per point after this level | 3.5% | 3.5% | 2.25% | 2.25% | 2.25% | 0.25% | 0.25% | 0.25% | - |

Attack rating from the stat = weapon base × scaling coefficient × share above. Rule of thumb:
the 10-20 range is the best value per point, 20-40 gives about 64% of that rate, and points past
40 are close to wasted.

The soft caps are 20 and 40. When two-handing they arrive at real STR 14 and 27 (wikidot stats
page, https://darksouls.wikidot.com/stats).

---

## Dexterity

Dexterity gives DEX requirements (including bows), damage on DEX-scaling weapons, cast speed for
attack spells, and base defense. Scaling uses the same curve and table as Strength above. There is
no two-hand bonus for DEX.

- **Cast speed:** DEX speeds up attack sorceries, pyromancies and miracles only. Buffs, heals, Wrath
  of the Gods, bows and crossbows are not affected. The two wikis disagree on where it starts:
  - wikidot (https://darksouls.wikidot.com/dexterity): it begins at DEX 27 for slow sorceries and
    43 for fast ones, then cast time falls linearly to a maximum at 45.
  - Fextralife (https://darksouls.wiki.fextralife.com/Dexterity): it begins at 35 and is maximal at
    45. Pyromancy is about 20-27% faster and sorcery or miracles about 8-10% faster.

  Both agree that **45 is the cap**. Where it starts is **unverified**.
- DEX has no effect on roll i-frames, Estus speed or item-use speed. There is no Agility in DSR.

---

## Resistance

Resistance raises physical defense and fire defense (on top of the base defense every attribute
gives) and poison resistance (and toxic resistance, CalcCorrectGraph rows 110 and 111, which are
identical). It gives no extra magic or lightning defense.

Sources: https://darksouls.wikidot.com/resistance and
https://darksouls.wiki.fextralife.com/Resistance.

Its defensive value fades at higher SL, because defense gains have diminishing returns tied to the
stat total. Every wiki calls Resistance a poor investment. Its class value is not even counted in
the starting SL (see above).

### Poison resistance

**1 source** for the full set (wikidot). Fextralife agrees at 10 (30), 50 (114) and 99 (150).

| RES | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Poison resistance | 30 | 60 | 73 | ~87 (not listed; the bleed curve gives 87) | 100 | 107 | 114 | 122 | 150 |

Value of one point:

- RES 8-10: +2 per point (8 = 26, 9 = 28).
- RES 10-15: +6 per point.
- RES 15-30: about +2.7 per point.
- RES 30-99: about +0.7 per point.

The soft caps are 15 and 30. The Poisonbite Ring multiplies base poison resistance by 5. Poison
duration is fixed (3 minutes) and is not affected by resistance (https://darksouls.wikidot.com/poison).

### Physical and fire defense

No source gives per-point numbers. The wikidot stats page says the soft caps are 15 and 30. Wikidot
and the Faith page say magic and fire defense use "identical equations", with Resistance feeding
fire defense the way Faith feeds magic defense. The size of the bonus is **unverified**.

A Fextralife stats-page claim that Resistance gives a flat damage reduction of "1 point per point of
Resistance or 1%, whichever is lower" (https://darksouls.wiki.fextralife.com/Stats) is
**unverified**. The page gives no data for it.

---

## Intelligence

Intelligence gives INT requirements for weapons and sorceries, damage on INT-scaling weapons
(magic and enchanted paths, Moonlight Greatsword, Velka's Rapier), sorcery power through the
catalyst's Magic Adjust, the number of Homing Soulmass and Homing Crystal Soulmass projectiles, and
base defense.

Sources: https://darksouls.wikidot.com/intelligence,
https://darksouls.wiki.fextralife.com/Intelligence.

- INT does **not** raise pyromancy power. Pyromancy scales only with the Pyromancy Flame's upgrade
  level.
- INT does not raise magic defense directly. Faith does.

### Scaling curve

For INT/FTH weapon scaling, CalcCorrectGraph row 1 is used. Fextralife anchors: 10 → 5%,
30 → 50%, 50 → 80%, 99 → 100%. In-between values are linear interpolation (**derived**).

| INT/FTH | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Share of full bonus | 5% | 16.3% | 27.5% | 38.8% | 50% | 65% | 80% | 84.1% | 100% |
| Gain per point after this level | 2.25% | 2.25% | 2.25% | 2.25% | 1.5% | 1.5% | 0.41% | 0.41% | - |

- **Catalyst Magic Adjust:** rows 11-16 depend on the catalyst. The soft cap is 50 for most
  catalysts, and Logan's Catalyst drops sharply past 45 (wikidot stats page). No per-level Magic
  Adjust tables were found. They are **unverified**.
- **Homing Soulmass:** a Fextralife commenter says it fires 2 projectiles at 16 INT and 3 at 19,
  and so on. This is **unverified**.

---

## Faith

Faith gives FTH requirements for weapons and miracles, damage on FTH-scaling weapons (divine and
occult paths), miracle power through the talisman's Magic Adjust, extra magic defense, and base
defense. Faith is also needed to join the Warrior of Sunlight covenant.

Sources: https://darksouls.wikidot.com/faith, https://darksouls.wiki.fextralife.com/Faith,
https://darksouls.fandom.com/wiki/Magic_Defense.

- Weapon scaling uses the INT/FTH table above.
- Talisman Magic Adjust soft cap: 50, with a sharp drop after it (wikidot stats page). No per-level
  table was found.
- **Magic defense:** Fandom says "Faith will raise it more than any other". Wikidot says magic
  defense uses the same equation as fire defense, with Faith in the place of Resistance. There are
  no per-point numbers (**unverified**).

---

## Defenses: how all attributes contribute

The base ("natural") defense for physical, magic, fire and lightning comes from CalcCorrectGraph row
102. Its input is **the sum of all attributes plus held Humanity**, not SL as such. Wikidot: "Soul
level itself is not responsible for defenses, but rather the total amount of stats", and "the
amount of Humanity is added to this sum of stats" (https://darksouls.wikidot.com/soul-level).

So **every** attribute point, including Vitality and Attunement, adds the same amount of base
defense. Then:

- Resistance adds an extra bonus to physical and fire defense.
- Faith adds an extra bonus to magic defense.
- Armor adds on top.

Fextralife notes that past about level 80, a level-up no longer raises all four defenses every time
(https://darksouls.wiki.fextralife.com/Stats).

### Size of the base defense per point

The only numeric table found is Humanity's, for an SL 1 character (Fextralife
https://darksouls.wiki.fextralife.com/Humanity, wikidot https://darksouls.wikidot.com/humanity):

| Extra stat total from SL 1 | +1 | +5 | +10 | +15 | +20 | +25 | +30 | +99 |
|---|---|---|---|---|---|---|---|---|
| Physical | 1 | 7 | 13 | 20 | 27 | 33 | 40 | 109 |
| Magic | 1 | 6 | 13 | 19 | 25 | 31 | 37 | 101 |
| Fire | 1 | 6 | 13 | 19 | 25 | 31 | 37 | 106 |
| Lightning | 2 | 8 | 15 | 22 | 30 | 37 | 44 | 117 |

The columns are Humanity points, 0 → N. Because Humanity enters the same sum as attributes, this is
also an estimate of what N extra attribute points give a fresh character (**derived**; the
equivalence is the wikis' statement and is **unverified**).

Per point, that is about +1.3 physical/magic/fire and +1.5 lightning per point at low totals,
falling to about +1 later.

---

## Humanity (not an attribute, but it shares the defense formula)

Holding Humanity also gives item discovery and curse resistance. **2 sources agree** for both
(https://darksouls.wiki.fextralife.com/Humanity and https://darksouls.wikidot.com/humanity):

| Humanity | 0 | 1 | 2 | 3 | 5 | 10 | 15 | 20 | 25 | 30+ |
|---|---|---|---|---|---|---|---|---|---|---|
| Item discovery | 100 | 150 | 158 | 165 | 180 | 210 | 210 | 210 | 210 | 210 |
| Curse resistance | 30 | 40 | 50 | 60 | 80 | 120 | 128 | 135 | 143 | 150 |

The two tables disagree past 30: Fextralife lists 153 at 31, while wikidot lists 150 flat from 30
to 99 (**unverified**).

Chaos and Humanity-scaling weapons stop gaining at 10 Humanity. Humanity is not an attribute: it
does not count toward SL and cannot be leveled.

---

## Notes for DSCollection

1. **Recompute SL when writing DSR stats.** Use `SL = classStartSL + Σ8 − classStartΣ8`, with the
   class table above. If the class is unknown, `Σ8 − 82` is exact only for classes that start with
   RES 11. Otherwise add a `Warnings` entry. Clamp attributes to 1-99.
2. **Endurance.** DS2 and DS3 split stamina and equip load across Endurance and Vitality. DSR
   Endurance alone gives both. Any cross-game stat mapping must not double-count it. (The mapping
   itself is outside this document.)
3. **Resistance has no DS2 or DS3 equivalent.** Mapping it in or out is a design choice. Mark the
   choice in `Warnings`.
4. **Humanity is not one of the 8 attributes.** Keep it separate from `Stats`.
5. **Labelling.** Every value in this file is wiki-sourced and **unverified against DSR params or a
   DSR save**. Exact wiki tables (HP, stamina, equip load, attunement slots, class stats) can be
   used as-is. Anything labelled "derived" or "unverified" should carry a `Warnings` entry where it
   reaches the user.

## Sources

- Fextralife DS1 wiki: https://darksouls.wiki.fextralife.com/Vitality, /Attunement, /Endurance,
  /Strength, /Dexterity, /Resistance, /Intelligence, /Faith, /Humanity, /Stats, /Classes,
  /Weapon+Scaling, /Magic+Defense, /Dark+Souls+Remaster
- Wikidot DS1 wiki: https://darksouls.wikidot.com/stats, /vitality, /attunement, /endurance,
  /strength, /dexterity, /resistance, /intelligence, /faith, /humanity, /soul-level, /classes, /poison
- Fandom DS wiki: https://darksouls.fandom.com/wiki/Vitality_(Dark_Souls),
  https://darksouls.fandom.com/wiki/Stamina, https://darksouls.fandom.com/wiki/Strength_(Dark_Souls),
  https://darksouls.fandom.com/wiki/Bleed_(Dark_Souls), https://darksouls.fandom.com/wiki/Magic_Defense
- Souls Modding wiki (param semantics): https://soulsmodding.com/doku.php?id=ds1-refmat:vanilla-calccorrectgraph,
  https://soulsmodding.com/doku.php?id=ds1-refmat:param:calccorrectgraph
