# Dark Souls II: Scholar of the First Sin (DS2): what one attribute point is worth

Scope: the nine levelable attributes of DS2 SotFS (Vigor, Endurance, Vitality, Attunement,
Strength, Dexterity, Adaptability, Intelligence, Faith), the substats they feed (HP, Stamina, Equip
Load, Agility, Poise, attunement slots and casts, cast speed, attack bonuses, defenses, status
resistances), and how soul level comes from them. Written for DSCollection, so the launcher can show
what a shared character's numbers mean in DS2 and recompute DS2's soul level.

## How much to trust this

Every table carries one of these labels:

| Label | Meaning |
|---|---|
| **real save** | Checked against Michael's real save `data/saves/DS2SOFS0000.sl2` (read-only; decrypted with the Scholar key from `vendor/SoulsFormatsNEXT`). |
| **2 sources agree** | Two independent wikis give the same numbers. Not checked against a save or params. |
| **1 source** | Only one wiki gives the numbers. |
| **derived** | Arithmetic I did on sourced numbers (shown so it can be checked). |
| **unverified** | A wiki claim with no data behind it, or two sources disagree. Code that relies on one of these must add a `GameCharacter.Warnings` entry. |

Sources fetched for this file (October 2026):

- wiki.gg (the community DS2 wiki, CC BY-SA 4.0): https://darksouls2.wiki.gg/wiki/Stats ,
  /Vigor , /Endurance , /Vitality , /Attunement , /Strength , /Intelligence , /Faith ,
  /Adaptability , /Agility , /Hollowing , /Dexterity , /Life_Ring , /Item_Discovery (all under
  `https://darksouls2.wiki.gg/wiki/`).
- Fextralife: https://darksouls2.wiki.fextralife.com/Stats , /Vigor , /Endurance , /Vitality ,
  /attunement , /Strength , /Intelligence , /Agility (all under `https://darksouls2.wiki.fextralife.com/`).
- Fandom: https://darksouls.fandom.com/wiki/Classes_(Dark_Souls_II) ,
  https://darksouls.fandom.com/wiki/Adaptability and
  https://darksouls.fandom.com/wiki/Intelligence_(Dark_Souls_II) .
- The raw agility frame-data spreadsheet that wiki.gg cites ("Fromsoft Framedata Charts", DS2 tab):
  https://docs.google.com/spreadsheets/d/18JuYshFKmHm2wkyUmxnBV6B34799QdbBpuHVG6IMrHM/edit?gid=1780049913
- Michael's verified save notes: `data/ref/michael-code/SaveDev.cs` (soul level rule).

None of the wiki pages say whether a number was measured in vanilla DS2 or in SotFS. Unless a row says
otherwise, every wiki number below is **assumed to hold for SotFS** (that assumption is itself
**unverified**, except where the real SotFS save confirms it). No game param file
(`enc_regulation.bnd.dcx`) was read for this task; the stat curves are not checked against params.

Fetch budget note: the shared web-fetch budget ran out several times during this task, so a few
pages (wiki.gg Classes, Fandom Vigor) could not be read; rows that would have used them are marked.

---

## Findings from the real save (read these first)

All read-only, from `data/saves/DS2SOFS0000.sl2`, character entries `USER_DATA001`..`004`, plus the
Data List summaries in `USER_DATA000` / `USER_DATA022`. Probe code was a throwaway console app in my
work dir; nothing under `data/saves` was written.

| Slot | Name | Saved SL | Saved attributes (save order, see below) | Matches class | +0x4C (u32) |
|---|---|---|---|---|---|
| 1 | MIKE | 12 | 4, 8, 4, 6, 9, 16, 7, 5, 6 | Swordsman, exact | 779 |
| 2 | ACHILLES | 838 | all 99 | (edited by Michael's `--max-stats`) | 2337 |
| 3 | test | 11 | 5, 6, 5, 12, 3, 7, 14, 4, 8 | Sorcerer, exact | 768 |
| 4 | (blank) | 1 | all 1 | none (externally edited test slot) | 58 |

### 1. The save's attribute order is VGR END VIT ATN STR DEX **INT FTH ADP** (real save)

`SaveDev.cs` / the task brief say the nine u16 at `USER_DATA0(slot) + 0x24` are
`VGR END VIT ATN STR DEX ADP INT FTH` (the in-game menu order). The real save disagrees:

- Fandom's class table: Swordsman = ADP 6, INT 7, FTH 5; Sorcerer = ADP 8, INT 14, FTH 4.
- Saved last three values: Swordsman slot = 7, 5, 6; Sorcerer slot = 14, 4, 8.
- The only order that fits both characters is **INT, FTH, ADP** for indices 6, 7, 8. A Sorcerer
  with INT 4 and ADP 14 is not a starting class.

The Data List summaries (`+0x20` in each record) use the same order. The sum is the same in any
order, which is why Michael's `SL == sum - 53` check passes either way. **Anyone writing the DS2
reader must map index 6 = INT, 7 = FTH, 8 = ADP.** (Confirmed on 2 characters of 1 save; the
other two slots are all-99 / all-1 and cannot tell.)

### 2. Soul level = sum of the nine attributes − 53 (real save)

Michael verified this by diffing saves. It holds for slots 1-3 above (65−53 = 12, 891−53 = 838,
64−53 = 11). Slot 4 (all 1, SL 1) breaks it, but no class can have all-1 attributes, so that slot was
made by an outside editor and is not evidence. It also holds for all 8 starting classes (see "Soul
level" below).

### 3. `+0x4C` is current HP, and the HP formula below matches it (real save, 2 characters)

`+0x4C` is the only place in each character entry that holds a plausible HP value.

- Sorcerer slot (no ring in its equip slots): HP formula gives **768**; save holds **768**. Exact.
- Swordsman slot: formula gives **742**. The slot has a Life Ring (RingParam 40010000) in its
  equipped-ring area (`+0x1D0`); wiki.gg Life_Ring says Life Ring +0 = "Increases maximum HP by 5%";
  `floor(742 × 1.05) = 779`; save holds **779**. Exact (**real save** + **1 source**).
- The all-99 slot holds 2337, not the formula's 2505, because `--max-stats` only rewrote the
  attributes and SL; the stored HP is stale. Not evidence either way.

`+0x4C` is current HP, not max HP. It equals max HP only when the character was saved at full
health and human. A reader should not treat it as max HP.

---

## Soul level from attributes

- **SL = VGR + END + VIT + ATN + STR + DEX + ADP + INT + FTH − 53**, for every class
  (**real save** + Michael's notes; also exact for all 8 classes below, **derived**).
- Unlike DSR (where the class's Resistance is "free"), **the class does not matter**: every class's
  attributes sum to `SL + 53`.
- Lowest SL 1 (Deprived, all 6). Highest SL **838** (all 99: `891 − 53`).
- Every attribute point bought raises SL by exactly 1; no attribute is weighted.

## Starting classes

Source: Fandom https://darksouls.fandom.com/wiki/Classes_(Dark_Souls_II) (**1 source** for the
table; the Swordsman and Sorcerer rows are also confirmed by the **real save**). Fextralife's
per-stat pages agree on the extremes they quote (Swordsman END 8 highest, Cleric END 3 lowest,
Bandit VIT 11 highest, Swordsman VIT 4 lowest, Sorcerer STR 3 lowest, Warrior STR 15 highest,
Bandit INT 1 lowest, Sorcerer INT 14 highest, Bandit ATN 2, Sorcerer ATN 12).

Columns are in menu order. The last five columns are **derived** with the formulas in this file.

| Class | SL | VGR | END | VIT | ATN | STR | DEX | ADP | INT | FTH | Sum | HP | Stamina | Equip load | AGL investment | Menu AGL | Roll i-frames |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Warrior | 12 | 7 | 6 | 6 | 5 | 15 | 11 | 5 | 5 | 5 | 65 | 826 | 92 | 47.5 | 5 | 85 | 8 |
| Knight | 13 | 12 | 6 | 7 | 4 | 11 | 8 | 9 | 3 | 6 | 66 | 968 | 92 | 49.0 | 7 | 87 | 8 |
| Swordsman | 12 | 4 | 8 | 4 | 6 | 9 | 16 | 6 | 7 | 5 | 65 | 742 | 96 | 44.5 | 6 | 86 | 8 |
| Bandit | 11 | 9 | 7 | 11 | 2 | 9 | 14 | 3 | 1 | 8 | 64 | 880 | 94 | 55.0 | 2 | 85 | 7 |
| Cleric | 14 | 10 | 3 | 8 | 10 | 11 | 5 | 4 | 4 | 12 | 67 | 914 | 86 | 50.5 | 5 | 85 | 8 |
| Sorcerer | 11 | 5 | 6 | 5 | 12 | 3 | 7 | 8 | 14 | 4 | 64 | 768 | 92 | 46.0 | 9 | 89 | 9 |
| Explorer | 10 | 7 | 6 | 9 | 7 | 6 | 6 | 12 | 5 | 5 | 63 | 822 | 92 | 52.0 | 10 | 90 | 9 |
| Deprived | 1 | 6 | 6 | 6 | 6 | 6 | 6 | 6 | 6 | 6 | 54 | 776 | 92 | 47.5 | 6 | 86 | 8 |

The Bandit (tier 2, 7 i-frames) and Warrior/Cleric (tier 5, 8 i-frames) rows match what the wiki.gg
Adaptability page and the frame-data sheet say about those classes (**2 sources agree** with my
derivation). The HP column is confirmed for the Sorcerer by the **real save** (768).

---

## HP

**Formula** (all stats taken as their current values; base 500 when every stat is 0):

```
HP = 500
   + Vigor part:   30 per point for points 1-20, 20 per point for 21-50, 5 per point for 51-99
   + for EACH of the other 8 attributes: 2 per point for 1-20, 1 per point for 21-50, 0 above 50
```

- Vigor rates: **2 sources agree** (Fextralife Vigor: "30 per point (0-20), 20 per point (21-50),
  5 HP per point (51-99)", base 500 at 0 Vigor; wiki.gg Vigor table rows `4-20: 30`, `21-50: 20`,
  `51-99: 5`, softcaps 20/50).
- Other-stat rate (+2 / +1 / 0): Fextralife states it on the Endurance, Vitality, Attunement,
  Strength and Intelligence pages; wiki.gg on the Endurance, Vitality and Attunement pages and the
  Stats page ("slight HP increase" for all 8). **2 sources agree** for those stats; for Dexterity,
  Adaptability and Faith only the Stats-page "slight HP increase" was read (**1 source** for the exact
  rate).
- Consistency: Fextralife Stats says max HP is **2505** at SL 838 (all 99), and its scaling table
  (other 8 stats at 0) shows 800 at Vigor 10 and 1945 at Vigor 99. `1945 + 8 × 70 = 2505`
  (**derived**, exact).
- **Real save**: matches the Sorcerer slot exactly (768) and the Swordsman slot with a Life Ring
  (779 = floor(742 × 1.05)).
- One disagreement: wiki.gg's Endurance table lists HP gain `1` for END 21-98, which would add 48 HP
  at END 99. That conflicts with Fextralife's "+0 HP (51-99)" and with the 2505 total, so I follow
  Fextralife. **Unverified** above END 50.

| Level | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| HP from Vigor (base 500 + Vigor part, others 0) | 800 | 950 | 1100 | 1200 | 1300 | 1500 | 1700 | 1750 | 1945 |
| HP added by ONE other attribute at that level | 20 | 30 | 40 | 45 | 50 | 60 | 70 | 70 | 70 |

Value of one point: Vigor 30 HP (to 20), 20 HP (21-50), 5 HP (51+). Any other attribute 2 HP (to 20),
1 HP (21-50), nothing after.

### HP modifiers that are not attributes

- **Hollowing** (wiki.gg Hollowing, **1 source**): each death cuts max HP by 5% (of the full value),
  capped at 50% lost. Ring of Binding halves it (2.5% per death, 25% cap). At Sin level 100+ the cap
  becomes 95%. Restored by Human Effigy, successful co-op as a white phantom, or praying at the Altar
  of Amana. Fextralife's older Vigor page says 10% per death to 50%; that is likely the pre-patch
  vanilla rule. **Unverified** which one SotFS uses; wiki.gg is the newer page.
- Curses (petrification-type "Curse" status) also cut max HP (Fextralife Vigor, **1 source**).
- Life Ring: +5% / +7.5% / +12.5% / +15% max HP at +0 / +1 / +2 / +3 (wiki.gg Life_Ring); the +0
  value is confirmed by the **real save** (Swordsman slot, 779).

---

## Endurance: Stamina, poise, defense

| Effect | Per point | Source |
|---|---|---|
| Stamina | +2 for END 1-20, +1 for 21-98, +2 at 99. Base 80 at END 0. | wiki.gg Endurance table (`3-20: 2`, `21-98: 1`, `99: 2`); Fextralife Endurance ("+2 (0-20), +1 (21-99)", base 80). Fextralife Stats: 100 at END 10, 200 at END 99. **2 sources agree** except the extra point at 99, which only wiki.gg and Fextralife's own 200 total support. |
| HP | +2 / +1 / 0 (see HP) | see HP |
| Physical defense | small; see Defenses | **unverified** amount |
| Innate poise | from the lower of END and ADP, see Poise | wiki.gg Endurance, **1 source** |

DS2 Endurance does **not** give equip load (that is Vitality, unlike DSR).

| END | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Max stamina (**derived**) | 100 | 110 | 120 | 125 | 130 | 140 | 150 | 160 | 200 |

Value of one point: 2 stamina up to 20, then 1 stamina (2 for the 99th).

## Vitality: Equip load, defense, poison resistance

| Effect | Per point | Source |
|---|---|---|
| Equip load | +1.5 for VIT 1-29, +1.0 for 30-49, +0.5 for 50-69, +0.25 for 70-97, +0.5 for 98-99. Softcaps 29/49/70. | wiki.gg Vitality table. Fextralife Vitality says 1.5 (0-29), 1 (30-49), 0.5 (50-70), 0.5 per two points (71-99), i.e. the same except where the 0.5 band ends (69 vs 70) and the last two points. Fextralife Stats: 53.5 at VIT 10, 120 at VIT 99. wiki.gg's rows reach exactly 120.0 at 99, so I use them. **2 sources agree** to within 0.25. |
| Base equip load | 38.5 at VIT 0 | **derived**: `53.5 − 10 × 1.5`. Not stated by either wiki. |
| HP | +2 (1-20), +1 (21-50), 0 after | see HP |
| Physical defense | small; see Defenses | **unverified** amount |
| Poison resistance | secondary stat in `(3·ADP + VIT)/4` | wiki.gg Vitality/Adaptability, **1 source** |
| Rolling | fast roll needs equip load ≤ 70% of max | Fextralife Vitality, **1 source** |

| VIT | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Max equip load (**derived** from wiki.gg rows, base 38.5) | 53.5 | 61.0 | 68.5 | 76.0 | 83.0 | 93.0 | 102.5 | 107.5 | 120.0 |

Value of one point: 1.5 weight to 29, 1.0 to 49, 0.5 to 69, 0.25 to 97.

---

## Attunement: slots, casts, cast speed, agility

DS2 has **no FP**. Spells have a fixed number of casts (uses), refilled at bonfires; Attunement adds
slots, extra casts per spell, and cast speed.

### Attunement slots (**2 sources agree**: wiki.gg Attunement, Fextralife Attunement)

| ATN reached | 10 | 13 | 16 | 20 | 25 | 30 | 40 | 50 | 60 | 75 |
|---|---|---|---|---|---|---|---|---|---|---|
| Slots | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 |

Below ATN 10 there are 0 slots. 10 slots is the stat maximum. Items add slots (Southern Ritual Band
+1/+2/+3 at +0/+1/+2, Black Witch Hat +1; Fextralife).

| ATN | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Slots | 1 | 2 | 4 | 5 | 6 | 7 | 8 | 9 | 10 |

### Extra casts

- wiki.gg: extra casts are added at **ATN 15, 26, 32, 38, 43, 49, 58, 79 and 94** (**1 source**;
  how many casts each step adds depends on the spell).
- Fextralife has a per-spell table (base 30 casts → 40 at ATN 94; base 1 → 3 at ATN 94) but says it
  is "out-of-date for the final version of SOTFS, Ver. 1.02, Calibrations 2.02" (**unverified**,
  pre-SotFS). Fextralife calls 20 and 30 the slot softcaps and 50 the casts softcap.
- Rings: Northern Ritual Band +10/20/30% casts; Hexer's Hood +10% (Fextralife).

### Cast speed (wiki.gg Attunement/Intelligence/Faith, **1 source**)

- `Cast Speed Level = (2·ATN + INT + FTH) / 4`
- The real multiplier is **linear**: 1.5× at level 1 down to 0.716× at level 99 (wiki.gg wording;
  the menu's diminishing-returns display is wrong). Read as a cast-time multiplier this is about
  −0.8% cast time per Cast Speed Level, so one ATN point is worth half a level and one INT or FTH
  point a quarter (**derived**, **unverified** whether the curve is cast time or animation speed).

### Other ATN effects

- Agility: 1/4 weight, see Agility (ADP is 3/4).
- Curse resistance: secondary stat in `(3·ADP + ATN)/4` (wiki.gg, **1 source**).
- HP +2 / +1 / 0 (see HP).

---

## Strength and Dexterity: attack bonus, requirements, defense

Both raise the "ATK: Str" / "ATK: Dex" stat bonus that is multiplied by the weapon's scaling percentage
(which depends on upgrade level and infusion). wiki.gg Strength: "Both ATK: Str and ATK: Dex scale at the
same rate, softcapping at levels 40/50/80." Table from wiki.gg Strength (**1 source** for every row;
Fextralife Strength gives the same values at 1, 10, 20, ..., 99, so **2 sources agree** at those levels):

| STR or DEX | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| ATK bonus | 57 | 68 | 80 | 91 | 102 | 140 | 155 | 162 | 200 |

Full wiki.gg row values (level: bonus): 1:50 2:51 3:52 4:53 5:53 6:54 7:55 8:56 9:56 10:57 11:59 12:61
13:63 14:66 15:68 16:70 17:73 18:75 19:77 20:80 21:82 22:84 23:86 24:89 25:91 26:93 27:95 28:98 29:100
30:102 31:105 32:109 33:113 34:117 35:121 36:124 37:128 38:132 39:136 40:140 41:141 42:143 43:144
44:146 45:147 46:149 47:150 48:152 49:153 50:155 51:155 52:156 53:157 54:158 55:158 56:159 57:160
58:161 59:161 60:162 61:162 62:163 63:164 64:165 65:166 66:166 67:167 68:168 69:169 70:170 71:171
72:173 73:174 74:176 75:177 76:179 77:180 78:182 79:183 80:185 81:185 82:186 83:187 84:188 85:188
86:189 87:190 88:191 89:191 90:192 91:192 92:193 93:194 94:195 95:196 96:197 97:198 98:199 99:200.

Value of one point (**derived** from the rows): about 0.8 (1-10), 2.3 (10-30), 3.8 (30-40), 1.5
(40-50), 0.7 (50-70), 1.5 (70-80), 0.8 (80-99). Note 31-40 is the steepest band, not a softcap at 20.

- **Two-handing** does not raise damage. For the requirement check, wiki.gg says the STR
  requirement is halved (rounded down) and Fextralife says two-handing "doubles your effective
  strength" for requirements only (**2 sources agree**; this differs from DSR/DS3's 1.5×).
- **Power stance** needs STR and DEX at 1.5× the one-hand requirement (rounded down); INT/FTH
  requirements are not multiplied (**2 sources agree**).
- **Physical defense**: wiki.gg Vitality: "Physical Defense Bonus is a substat determined by the
  average of Strength, Dexterity, Endurance and Vitality", and armor pieces scale with that bonus
  (E 18% on light helms/gauntlets/leggings up to B/A on chest pieces). Fextralife Strength: about
  1-4 defense per 4 points spent across STR/DEX/END/VIT, exact thresholds never measured.
  **Unverified** amounts (wiki.gg's numbers are only in an image).
- **Dexterity only** (wiki.gg Dexterity and Faith, **1 source**; no per-level numbers):
  - Bleed bonus: `Bleed Bonus Level = (3·DEX + FTH)/4`.
  - Poison bonus: "determined by the sum levels of DEX and ADP at a ratio of 3 to 1", i.e.
    `(3·DEX + ADP)/4`.
  - "These bonuses are multiplied with the status scaling a weapon has. The applied scaling this
    grants is 40% of what is shown in the menu." So DEX raises bleed/poison **buildup** on weapons
    that have bleed/poison, not just damage.
- Fextralife Strength claims STR "soft cap appears to be at 40"; the wiki.gg rows show the slope
  drops after 40 and again after 50 and 80, which is the same thing.

## Adaptability: Agility, resistances, poise

- **Agility**: 3/4 of Agility investment (see below). This is ADP's main job.
- **Status resistances**: `Resistance Level = (3·ADP + secondary)/4`, with secondary = VIT for
  Poison/Toxic, VGR for Petrify, ATN for Curse, FTH for Bleed (wiki.gg Adaptability, **1 source**).
  Players also have an invisible 100 bonus resistance to all non-physical damage types and all
  status effects (wiki.gg). Per-level numbers are only in a wiki.gg image: **unverified**.
- **Poison attack bonus** (1/4 weight, with DEX 3/4), **poise** (with END), **HP** (+2 / +1 / 0) (wiki.gg Stats,
  Fandom Adaptability).
- Items that raise ADP: Simpleton's Ring, Mad Warrior Mask, Vessel Shield, Handmaid's Ladle, Peasant
  set pieces except the helm (wiki.gg Adaptability).

## Agility (ADP + ATN): the exact table and breakpoints

### Formula

```
investment = floor(0.75·ADP + 0.25·ATN) = floor((3·ADP + ATN) / 4)
menu AGL   = 85                          if investment < 5   (shown as 85, but the frames still differ)
           = 80 + investment             if 5 <= investment <= 30   (85 .. 110)
           = 110 + floor((investment − 30) / 7)   above 30
```

- Investment definition: wiki.gg Adaptability/Agility and the frame-data sheet, **2 sources agree**.
- Menu value: Fextralife Agility gives `(ATN + 3·ADP)/4 + 80` up to 110 and
  `((ATN + 3·ADP) − 120)/28 + 110` above; the sheet's Menu AGL column matches that for every
  investment 1-98 (**2 sources agree**). Several investments share one menu value (the sheet labels
  them 110(a)..110(g) etc.), so **the menu AGL is not enough to know the i-frames above 110: use the
  investment**.
- Cap: wiki.gg says AGL is hard-capped at **120** with ADP 99 and ATN 99. The formula gives
  119.86, which displays 119 if floored. The sheet stops at investment 98 (119(f)). **Unverified**
  whether the menu shows 119 or 120 at 99/99.

### i-frames by investment (frame-data sheet, DS2 tab; 30 fps frames)

| Investment | Menu AGL | Roll | Backstep | Landing roll | Note in sheet |
|---|---|---|---|---|---|
| 1 | 85 | 6 | 2 | 3 | SL −44 |
| 2 | 85 | 7 | 2 | 3 | Bandit start |
| 3 | 85 | 7 | 2 | 4 | |
| 4 | 85 | 7 | 3 | 4 | |
| 5 | 85 | 8 | 3 | 4 | Warrior, Cleric start |
| 6 | 86 | 8 | 3 | 5 | |
| 7 | 87 | 8 | 4 | 5 | |
| 8 | 88 | 9 | 4 | 5 | |
| 9 | 89 | 9 | 4 | 5 | |
| 10 | 90 | 9 | 4 | 6 | |
| 11 | 91 | 9 | 5 | 6 | |
| 12 | 92 | 10 | 5 | 6 | critical roll breakpoint |
| 13 | 93 | 10 | 5 | 6 | |
| 14 | 94 | 10 | 5 | 7 | |
| 15 | 95 | 10 | 5 | 7 | |
| 16 | 96 | 11 | 6 | 7 | critical roll breakpoint |
| 17 | 97 | 11 | 6 | 7 | |
| 18 | 98 | 11 | 6 | 8 | |
| 19 | 99 | 12 | 6 | 8 | critical roll breakpoint |
| 20 | 100 | 12 | 7 | 8 | item use speed caps here |
| 21-22 | 101-102 | 12 | 7 | 8 | |
| 23-24 | 103-104 | 12 | 7 | 9 | |
| 25 | 105 | 13 | 7 | 9 | last relevant roll breakpoint |
| 26-27 | 106-107 | 13 | 7 | 9 | |
| 28-29 | 108-109 | 13 | 8 | 9 | |
| 30-32 | 110 | 13 | 8 | 10 | |
| 33-36 | 110 | 14 | 8 | 10 | |
| 37-43 | 111 | 14 | 8 | 10 | |
| 44 | 112 | 14 | 8 | 10 | |
| 45-49 | 112 | 14 | 9 | 10 | |
| 50 | 112 | 14 | 9 | 11 | |
| 51-52 | 113 | 14 | 9 | 11 | |
| 53-57 | 113 | 15 | 9 | 11 | |
| 58-64 | 114 | 15 | 9 | 11 | |
| 65-67 | 115 | 15 | 9 | 11 | |
| 68-69 | 115 | 15 | 10 | 11 | |
| 70-71 | 115 | 15 | 10 | 12 | |
| 72-78 | 116 | 16 | 10 | 12 | |
| 79-98 | 117-119 | 16 | 10 | 12 | (no further change) |

Label: **1 source** for the frame counts (the sheet is the raw data behind the wiki.gg i-frame chart,
so wiki.gg is not independent). wiki.gg's text agrees on the key points: 92/96/99 are the roll
breakpoints that matter, 96 = 11 frames, displayed 110 can be 13 or 14 roll frames and displayed
112 can be 8 or 9 backstep frames, Bandit = tier 2 with 7 frames, Warrior/Cleric = tier 5 with 8.

Fextralife's Agility page has an older, coarser table (roll: 85→5, 86→8, 88→9, 92→10, 96→11, 99→12,
105→13, 111→14, 114→15, 116→16; backstep: 85→3, 87→5, 91→6, 100→7, 108→8, 113→9). It agrees with
the sheet on the roll breakpoints from 88 up, but not at 85-87 or on several backstep points.
**Unverified** where they differ; the sheet is the more detailed and more recent data.

Rolling with too little stamina reduces i-frames (wiki.gg). i-frames are 30 fps frames
(Fextralife: 1 i-frame = 1/30 s).

### Item use, estus, weapon swap, guard

| Effect | Value | Source |
|---|---|---|
| Estus / item use time | Fextralife: 68 frames (2.267 s) at AGL ≤ 90, 63 frames (2.1 s) at 95, 58 frames (1.933 s) at ≥ 100. wiki.gg: about 2.5 s at the lowest AGL, just over 2 s at 100; only changes between 90 and 100. Sheet: "item use speed caps" at investment 20 (AGL 100). | All three agree it changes only between AGL 90 and 100 and caps at 100. The absolute times **disagree** (**unverified**). |
| Weapon swap speed | 120% at AGL ≤ 93, rising to 145% at max | wiki.gg, **1 source** |
| Guard raise speed | 100% at AGL ≤ 89, rising to 150% at max | wiki.gg, **1 source** |
| Attack speed | not affected | Fextralife Stats |

### ADP × ATN → menu AGL (roll i-frames)

**Derived** from the formula and the sheet. Rows ADP, columns ATN.

| ADP \ ATN | 1 | 2 | 5 | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 1 | 85 (6) | 85 (6) | 85 (7) | 85 (7) | 85 (7) | 85 (8) | 87 (8) | 88 (9) | 90 (9) | 93 (10) | 95 (10) | 105 (13) |
| 2 | 85 (6) | 85 (7) | 85 (7) | 85 (7) | 85 (8) | 86 (8) | 87 (8) | 89 (9) | 91 (9) | 94 (10) | 96 (11) | 106 (13) |
| 5 | 85 (7) | 85 (7) | 85 (8) | 86 (8) | 87 (8) | 88 (9) | 90 (9) | 91 (9) | 93 (10) | 96 (11) | 98 (11) | 108 (13) |
| 10 | 87 (8) | 88 (9) | 88 (9) | 90 (9) | 91 (9) | 92 (10) | 93 (10) | 95 (10) | 97 (11) | 100 (12) | 102 (12) | 110 (13) |
| 15 | 91 (9) | 91 (9) | 92 (10) | 93 (10) | 95 (10) | 96 (11) | 97 (11) | 98 (11) | 101 (12) | 103 (12) | 106 (13) | 110 (14) |
| 20 | 95 (10) | 95 (10) | 96 (11) | 97 (11) | 98 (11) | 100 (12) | 101 (12) | 102 (12) | 105 (13) | 107 (13) | 110 (13) | 111 (14) |
| 25 | 99 (12) | 99 (12) | 100 (12) | 101 (12) | 102 (12) | 103 (12) | 105 (13) | 106 (13) | 108 (13) | 110 (13) | 110 (14) | 111 (14) |
| 30 | 102 (12) | 103 (12) | 103 (12) | 105 (13) | 106 (13) | 107 (13) | 108 (13) | 110 (13) | 110 (13) | 110 (14) | 111 (14) | 112 (14) |
| 40 | 110 (13) | 110 (13) | 110 (13) | 110 (13) | 110 (14) | 110 (14) | 110 (14) | 111 (14) | 111 (14) | 111 (14) | 112 (14) | 113 (15) |
| 50 | 111 (14) | 111 (14) | 111 (14) | 111 (14) | 111 (14) | 111 (14) | 111 (14) | 112 (14) | 112 (14) | 112 (14) | 113 (14) | 114 (15) |
| 60 | 112 (14) | 112 (14) | 112 (14) | 112 (14) | 112 (14) | 112 (14) | 113 (14) | 113 (14) | 113 (15) | 113 (15) | 114 (15) | 115 (15) |
| 99 | 116 (16) | 116 (16) | 116 (16) | 116 (16) | 116 (16) | 117 (16) | 117 (16) | 117 (16) | 117 (16) | 118 (16) | 118 (16) | 119 (16) |

### Minimum ADP for each breakpoint, by ATN (**derived**)

| ATN | AGL 92 (10 roll frames) | AGL 96 (11) | AGL 99 (12) | AGL 100 (item speed cap, 7 backstep) | AGL 105 (13) |
|---|---|---|---|---|---|
| 1 | 16 | 21 | 25 | 27 | 33 |
| 2 | 16 | 21 | 25 | 26 | 33 |
| 4 | 15 | 20 | 24 | 26 | 32 |
| 5 | 15 | 20 | 24 | 25 | 32 |
| 6 | 14 | 20 | 24 | 25 | 32 |
| 7 | 14 | 19 | 23 | 25 | 31 |
| 8 | 14 | 19 | 23 | 24 | 31 |
| 9 | 13 | 19 | 23 | 24 | 31 |
| 10 | 13 | 18 | 22 | 24 | 30 |
| 12 | 12 | 18 | 22 | 23 | 30 |
| 15 | 11 | 17 | 21 | 22 | 29 |
| 20 | 10 | 15 | 19 | 20 | 27 |
| 30 | 6 | 12 | 16 | 17 | 24 |
| 40 | 3 | 8 | 12 | 14 | 20 |
| 99 | 1 | 1 | 1 | 1 | 1 |

Value of one point: below investment 30, one ADP point = 0.75 AGL and one ATN point = 0.25 AGL
(only whole investment steps count). Above investment 30, 7 investment per menu point.

---

## Intelligence and Faith: spell and elemental attack, defenses

| Element | Attack bonus scales with | Defense scales with | Softcap (wiki.gg) |
|---|---|---|---|
| Magic | INT | INT | 50 (little gain between 20 and 30) |
| Lightning | FTH | FTH | 50 |
| Fire | average of INT and FTH | average of INT and FTH | when INT + FTH = 60 |
| Dark | the lower of INT and FTH | the lower of INT and FTH | 30/30 |

Source: wiki.gg Intelligence and Faith (**1 source**; Fextralife Stats lists the same pairings
loosely). Also: Bleed bonus `(3·DEX + FTH)/4`; bleed resistance secondary stat is FTH; cast speed
`(2·ATN + INT + FTH)/4`; INT and FTH are spell requirements (pyromancies have none); HP +2 / +1 / 0.

Per-level bonus numbers: **unverified**. Fandom's Intelligence (Dark Souls II) page
(https://darksouls.fandom.com/wiki/Intelligence_(Dark_Souls_II)) and Fextralife's Intelligence page
both repeat the STR table exactly (they look copied from each other, so this is not real agreement).
wiki.gg says the magic bonus gains little between INT 20 and 30, which contradicts that table's +22.
The copied values are 57 at 10, 80 at 20, 102 at 30, 140 at 40, 155 at 50 and 200 at 99. Fextralife's
own Stats page says
Magic Bonus is 53 at INT 10, and a SotFS player comment says the page's numbers "don't match my game
at all (sotfs)" with a softcap near 20. wiki.gg gives no INT/FTH table in text (images only). Treat
the STR curve as a placeholder only:

| INT or FTH | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|
| Magic / lightning bonus (Fextralife, **unverified** for INT/FTH) | 57 | 68* | 80 | 91* | 102 | 140 | 155 | 162 | 200 |

`*` 15 and 25 are not on the Fextralife INT table; filled from the STR rows.

Defense numbers per point: **unverified** (wiki.gg shows them only as an image; the invisible +100
base applies to every non-physical type).

---

## Poise

wiki.gg Endurance: innate poise comes from the **lower** of END and ADP (raise them together):

| END + ADP band | Innate poise per level |
|---|---|
| 1-30 | 0.3 |
| 31-50 | 0.2 |
| 51-98 | 0.1 |
| 99 | 0.2 |

**1 source**, and the band column is ambiguous (the page says "Endurance plus Adaptability" while
the text says it scales with the lower stat). **Unverified**.

## Things DS2 does not have

- **No item discovery stat.** wiki.gg Item_Discovery: "Item discovery is increased by equipment and
  Bonfire Intensity"; it names no attribute (**1 source**, and neither stat overview lists one). Each
  100 points adds 1% to an item's hardcoded drop rate. Equipment: Prisoner's Hood +10, Prisoner's
  Tatters +15, Traveling Merchant Hat +25, Jester's Cap +50, Covetous Gold Serpent Ring +50/+75/+100,
  Watchdragon Parma +50, Symbol of Avarice +100, Rusted Coin +100 for 5 minutes. Bonfire Intensity
  2-8 adds +150, +250, +275, +300, +325, +350, +375. DS2 has no Luck or Humanity stat.
- **No FP / mana** (DSR and DS2 both use casts; DS3 uses FP).
- **No Resistance stat** (DSR has one; the DS2 beta also lacked it per Fandom).
- **Weapon status buildup** (bleed/poison) on a weapon scales with the Bleed bonus (3·DEX + FTH)/4
  and Poison bonus (3·DEX + ADP)/4, not with STR (wiki.gg Dexterity). No per-level numbers:
  **unverified** amounts.

## Summary: one point of each attribute, at a glance

| Attribute | One point gives | Softcaps |
|---|---|---|
| Vigor | +30 HP (1-20), +20 (21-50), +5 (51-99); petrify res (secondary, 1/4) | 20, 50 |
| Endurance | +2 stamina (1-20), +1 (21-98), +2 (99); +2/+1/0 HP; phys def (small); poise with ADP | 20 |
| Vitality | +1.5 equip load (1-29), +1 (30-49), +0.5 (50-69), +0.25 (70-97); +2/+1/0 HP; phys def; poison res (1/4) | 29, 49, 70 |
| Attunement | slots at 10/13/16/20/25/30/40/50/60/75; extra casts at 15/26/32/38/43/49/58/79/94; cast speed (weight 2 of 4); AGL 0.25; curse res (1/4); +2/+1/0 HP | 20, 30 (slots), 50 (casts) |
| Strength | ATK:Str bonus (table above); phys def; +2/+1/0 HP; 2× for 2-hand requirement | 40, 50, 80 |
| Dexterity | ATK:Dex bonus (same table); bleed bonus (3/4), poison bonus (3/4); phys def; +2/+1/0 HP | 40, 50, 80 |
| Adaptability | AGL 0.75; all status res (3/4); poison bonus (1/4); poise with END; +2/+1/0 HP | AGL breakpoints 92/96/99/100/105 |
| Intelligence | magic atk/def; fire (avg w/ FTH); dark (lower of INT/FTH); cast speed (1 of 4); +2/+1/0 HP | 50 magic, fire at INT+FTH 60, dark 30/30 |
| Faith | lightning atk/def; fire (avg); dark (lower); bleed bonus (1/4); bleed res (1/4); cast speed (1 of 4); +2/+1/0 HP | 50 lightning |

## Suggested GameCharacter.Warnings for DS2 code

Any DS2 code that shows derived stats should add warnings for:

- HP above END/other-stat 50 (wiki.gg vs Fextralife disagree for END).
- Hollowing percentage (5% vs 10% per death).
- Any INT/FTH attack bonus number (no trusted table).
- Defense and status-resistance numbers (no table).
- Agility at investment 99 (119 vs 120) and estus times (sources disagree).
- Poise.

Not a warning but a must-fix: the DS2 save stores attributes as
`VGR END VIT ATN STR DEX INT FTH ADP` (see the real-save finding above).
