# Shared stat design, effect-matching approach

This is one of several competing designs for the launcher's shared stats. The goal of this one: **a launcher
stat point buys the same real effect in every game.** "Same effect" means the same position relative to each
game's own soft caps, and, inside a soft-cap band, the same share of that band's gain. Each launcher stat is
converted to a native stat through the games' curves, so a character at launcher level N is about as strong
in DSR, DS2 and DS3.

Inputs: `docs/research/stats-dsr.md`, `stats-ds2.md`, `stats-ds3.md` (all numbers below come from there
unless a new source is cited). The worked numbers were computed with a throwaway script that implements the
rules below exactly. The tables in sections 3 and 6 can serve as test vectors for the real implementation.

## How much to trust this

| Part | Status |
|---|---|
| DS3 side (identity mapping) | Exact by construction. DS3 HP/FP/stamina rows used in examples: 1 wiki source each, a few rows **verified (save)** (see stats-ds3.md). |
| DS2 SL, HP formula, attribute save order | **verified (save)** in stats-ds2.md. |
| DS2 stamina, equip load, agility, slot curves | 2 sources or 1 source (see stats-ds2.md); equip-load base 38.5 is **derived**. |
| Every DSR curve | Wiki only; **unverified** against a DSR save or params (there is no DSR save). |
| DS3 stamina above END 40, FP at ATN 36-49 | **unverified** (interpolated). |
| The knot choices (which DS2/DSR level "matches" a DS3 level) | **design decisions**, not facts. Each is justified below. Two of them (END and VIT in DS2) were checked against one extra data point each, cited where used. |

Anything the launcher shows or writes that depends on an unverified row must add a `GameCharacter.Warnings`
entry (list in section 8).

---

## 1. Principle and reference scale

1. **The launcher's scale is DS3's scale.** A launcher stat value *is* the DS3 value of that stat. DS3 gets
   the identity mapping. DSR and DS2 values are found by matching effects against DS3's curves.
   Why DS3:
   - It has the best-verified curves (HP, FP and stamina rows checked on Michael's save).
   - Michael may later want DS3-style combat and PvP. With identity, launcher SL equals DS3 SL, and DS3
     balance (and matchmaking, which uses SL) is untouched.
   - DS3 has 9 stats in the same structure as DS2 (VGR, END and VIT split). Only LCK/ADP differ.
2. **Matching uses knots.** For each stat, a short list of matching points (knots) is fixed: base value, soft
   caps, 99. At a knot, the launcher value and the native value sit at the same position on their curves.
   Between knots, a launcher point buys the same share of the band's effect gain in each game.
3. **Every mapping ends at 99 ↔ 99.** A maxed launcher stat is maxed in every game.
4. **Base knot = Deprived.** Deprived is the only class that exists in all three games, and its flat stats
   are each game's "untrained" baseline: DSR 11 (all), DS2 6 (all), DS3 10 (all). The launcher's
   untrained baseline is 10 (DS3 Deprived).

## 2. Launcher stat list

Nine stats, with DS3's layout and ADP in Luck's place. Launcher SL = sum of the 9 stats (whole part) − 89,
the same formula as DS3. Launcher Deprived = all 10 = SL 1. Max SL 802.

| Launcher stat | DSR native | DS2 native | DS3 native | Mapping type |
|---|---|---|---|---|
| VGR (Vigor: HP) | VIT | VGR | VGR | HP curve, soft-cap knots |
| END (Endurance: stamina) | END (stamina part) | END | END | stamina gain match |
| VIT (Vitality: equip load) | END (load part) | VIT | VIT | share of each game's load range |
| ATN (Attunement) | ATT | ATN | ATN | spell-slot thresholds as knots |
| STR | STR | STR | STR | identity |
| DEX | DEX | DEX | DEX | identity |
| ADP (Adaptability) | RES | ADP | LCK | soft-cap position (no shared mechanic) |
| INT | INT | INT | INT | identity |
| FTH | FTH | FTH | FTH | identity |

DSR END is fed by **two** launcher stats (END and VIT), because DSR Endurance alone gives stamina and equip
load. See 4.3.

ADP keeps its name (Michael's request; DS2 needs it). In DS3 the same value is written as Luck, and in DSR as
Resistance. These three stats do not share a mechanic: agility exists only in DS2. They are the "ninth stat"
of each game and share only a little: status resistance (DS2 ADP: all statuses; DSR RES: poison; DS3 LCK:
curse) and status build-up (DS2 poison bonus = (3·DEX + ADP)/4; DS3 LCK: bleed and poison build-up). A DS2
"DEX + ADP" build therefore turns into a DS3 "DEX + Luck" bleed build, which is a sensible pair. See
weakness 4.

## 3. Conversion rules (launcher → native)

### 3.1 General algorithm

For one stat in one game, with launcher knots `Lk[0..m]` and native knots `Nk[0..m]`:

```
L = launcher value (real number, stored in hundredths, see 3.6), clamped to [1, 99]
find segment i with Lk[i] <= L <= Lk[i+1]
if the stat has an effect curve, and this segment starts at or above the base knot,
   and the DS3 reference curve R rises inside the segment:
     phi    = (R(L) - R(Lk[i])) / (R(Lk[i+1]) - R(Lk[i]))       # share of DS3's band gain
     target = F(Nk[i]) + phi * (F(Nk[i+1]) - F(Nk[i]))           # same share of the native band
     x      = F^-1(target)  within [Nk[i], Nk[i+1]]                # real-valued native level
else:
     x = Nk[i] + (L - Lk[i]) * (Nk[i+1] - Nk[i]) / (Lk[i+1] - Lk[i])  # linear on levels
native = floor(x + 1e-6)
native = max(native, classStart[game][stat]), min 99
```

- `R` = DS3's curve for the stat (HP for VGR, stamina for END, load = 40 + VIT for VIT), linearly
  interpolated between integer levels. `F` = the native game's curve for the same effect.
- **Rounding is floor** for every stat. Floor keeps step effects exact (for example, spell slots: a
  launcher value below a DS3 slot threshold can never round up past the DSR or DS2 threshold). It also means
  a game never gets more than the matched effect: at most one native point less, never more.
- Below the base knot (launcher 1-9), mapping is linear on levels down to 1 ↔ 1. Only class clamps make
  those values matter.

### 3.2 Knot table per stat

| Launcher stat → native | Launcher knots | Native knots | Within bands | Why these knots |
|---|---|---|---|---|
| VGR → DS3 VGR | identity | identity | - | reference |
| VGR → DS2 VGR | 1, 10, 27, 50, 99 | 1, 6, 20, 50, 99 | DS3 HP share → DS2 Vigor HP (500 + 30/20/5 per point) | DS3 HP soft caps 27 and 50; DS2 Vigor soft caps 20 and 50 |
| VGR → DSR VIT | 1, 10, 27, 50, 99 | 1, 10, 30, 50, 99 | DS3 HP share → DSR HP table | DSR soft caps 30 and 50 |
| END → DS2 END | 1, 10, 40, 99 | 1, 6, 58, 99 | DS3 stamina share → DS2 stamina | stamina gain match, see below |
| END → DSR END (stamina part) | identity | identity | - | DSR and DS3 stamina tables are within 3 points of each other from 10 to 40, and both cap at 40 (DSR 91/100/110/121/133/160 vs DS3 94/102/112/122/134/160 at 10/15/20/25/30/40) |
| VIT → DS2 VIT | 1, 10, 99 | 1, 6, 99 | DS3 load share → DS2 load | same share of each game's load range, see below |
| VIT → DSR END (load part) | identity | identity | - | both games: load = 40 + stat |
| ATN → DS2 ATN | 1, 10, 14, 18, 24, 30, 40, 50, 60, 80, 99 | 1, 10, 13, 16, 20, 25, 30, 40, 50, 60, 99 | linear on levels | DS3 slot thresholds ↔ DS2 slot thresholds, slots 1-9 |
| ATN → DSR ATT | same launcher knots | 1, 10, 12, 14, 16, 19, 23, 28, 34, 41, 99 | linear on levels | DS3 slot thresholds ↔ DSR slot thresholds, slots 1-9 |
| STR, DEX, INT, FTH | identity | identity | - | see below |
| ADP → DS3 LCK | identity | identity | - | reference |
| ADP → DS2 ADP | 1, 10, 34, 99 | 1, 6, 30, 99 | linear on levels | Deprived base; DS2 ADP 30 = AGL 105 (13 roll i-frames, the last roll breakpoint) at ATN 10. Between 10 and 34 this is exactly `DS2 ADP = launcher − 4`, so agility breakpoints survive rounding |
| ADP → DSR RES | 1, 10, 34, 99 | 1, 10, 30, 99 | linear on levels | DSR RES second soft cap 30 (poison resistance 100) at the same position as DS2 ADP 30 |

**Why END uses a stamina gain match.** DS3 and DSR stamina are on the same absolute scale (table above), and
DS2's first band matches too: DS2 END 6 → 20 gains +28 stamina (92 → 120), and DS3 END 10 → 25 gains +28
(94 → 122). So absolute stamina appears to be on one scale across the series. The DS2 knot is therefore where
DS2 has gained as much stamina over Deprived as DS3 has at its cap: DS3 40 = +66 → DS2 92 + 66 = 158 → END 58.
Inside the band, the effect rule then gives DS2 the same stamina gain as DS3 at every launcher value. One
extra data point: DS2's roll costs 30 stamina (Reddit archive,
https://lr.us.psf.lt/r/DarkSouls2Archive/comments/16vjco9/stamina/ , **1 source**). I found no number for
DS3's or DSR's roll cost, so "same scale" is **unverified**. The alternative, matching DS2's formal soft cap
20 to DS3's 40, gives DS2 END 9 / 11 / 20 at launcher 20 / 25 / 40. That leaves a launcher quality build at
98 stamina in DS2, which looked clearly too weak, so I rejected it.

**Why VIT uses a share of the load range (not absolute load).** Equip load is spent on gear, and the
launcher converts gear between games, so the right match is the same load ratio for "the same" gear. One
check: Havel's set weighs 50.0 in DSR (https://darksouls.fandom.com/wiki/Havel%27s_Set), 50 in DS2
(https://darksouls2.wiki.fextralife.com/Havel's+Set) and 58.9 in DS3
(https://darksouls3.wiki.fextralife.com/Havel's+Set). At launcher VIT 30 (DS3 load 70), Havel's set is 84% of
DS3 load. The share rule gives DS2 VIT 16 (62.5) = 80%. Absolute matching would give DS2 VIT 21 (70.0) =
71%. At launcher 40, it is 74% in DS3, 70% (share) and 62% (absolute) in DS2. The share rule is closer. This
rests on one armor set, so it is **unverified** in general.

**Why STR/DEX/INT/FTH are identity.** Their main effect is meeting weapon and spell requirements, and those
are on one native scale in all three games (for example, as far as I recall the Longsword needs about 10 STR / 10 DEX in each game; requirement
tables were not compared, so this is **unverified**). The first scaling soft cap is 40 in all three for STR/DEX (DSR 40, DS2 40, DS3 40). Any remapping
would put requirements out of step: a 16-STR weapon would need different launcher values per game.
Differences in the second cap (DS3 60, DS2 50 and 80, DSR none past 40) and in INT/FTH spell caps
(DSR/DS2 50, DS3 40/60) are accepted (weakness 6).

### 3.3 DSR Endurance: two launcher stats, one native stat

```
DSR END = max( stamina match of launcher END , load match of launcher VIT )
        = max( floor(END), floor(VIT) )           # both maps are identity
```

DSR Endurance gives both stamina and equip load, so the DSR character needs only the higher of the two to
match both effects. In the other dimension it ends up with **more** than the launcher has. This is the
faithful effect match: in DSR one stat really does both jobs. It does make DSR characters cheaper in levels
(weakness 3).

### 3.4 The resulting lookup (launcher value → native, Deprived clamps not applied)

| Launcher | 1 | 5 | 10 | 12 | 14 | 15 | 16 | 18 | 20 | 22 | 24 | 25 | 27 | 30 | 34 | 35 | 40 | 45 | 50 | 60 | 70 | 80 | 90 | 99 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| DS2 VGR | 1 | 3 | 6 | 7 | 8 | 9 | 10 | 12 | 14 | 16 | 17 | 18 | 20 | 25 | 32 | 34 | 41 | 46 | 50 | 61 | 72 | 82 | 92 | 99 |
| DSR VIT | 1 | 5 | 10 | 12 | 14 | 16 | 17 | 20 | 23 | 25 | 27 | 28 | 30 | 33 | 37 | 38 | 42 | 47 | 50 | 60 | 71 | 81 | 90 | 99 |
| DS2 END | 1 | 3 | 6 | 7 | 9 | 10 | 11 | 13 | 15 | 17 | 19 | 20 | 25 | 32 | 42 | 44 | 58 | 61 | 65 | 72 | 79 | 86 | 93 | 99 |
| DS2 VIT | 1 | 3 | 6 | 7 | 8 | 8 | 9 | 10 | 11 | 12 | 13 | 14 | 15 | 16 | 19 | 19 | 22 | 25 | 27 | 35 | 43 | 54 | 71 | 99 |
| DS2 ATN | 1 | 5 | 10 | 11 | 13 | 13 | 14 | 16 | 17 | 18 | 20 | 20 | 22 | 25 | 27 | 27 | 30 | 35 | 40 | 50 | 55 | 60 | 80 | 99 |
| DSR ATT | 1 | 5 | 10 | 11 | 12 | 12 | 13 | 14 | 14 | 15 | 16 | 16 | 17 | 19 | 20 | 21 | 23 | 25 | 28 | 34 | 37 | 41 | 71 | 99 |
| DS2 ADP | 1 | 3 | 6 | 8 | 10 | 11 | 12 | 14 | 16 | 18 | 20 | 21 | 23 | 26 | 30 | 31 | 36 | 41 | 46 | 57 | 68 | 78 | 89 | 99 |
| DSR RES | 1 | 5 | 10 | 11 | 13 | 14 | 15 | 16 | 18 | 20 | 21 | 22 | 24 | 26 | 30 | 31 | 36 | 41 | 46 | 57 | 68 | 78 | 89 | 99 |

DS3 = launcher for every stat. DSR STR/DEX/INT/FTH = launcher, and so are DS2 STR/DEX/INT/FTH.

### 3.5 What the matching buys (effect check)

| Launcher | 10 | 15 | 20 | 25 | 27 | 30 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|---|
| DS3 HP | 403 | 550 | 764 | 947 | 1000 | 1056 | 1213 | 1300 | 1323 | 1400 |
| DS2 VGR → Vigor HP | 6 → 680 | 9 → 770 | 14 → 920 | 18 → 1040 | 20 → 1100 | 25 → 1200 | 41 → 1520 | 50 → 1700 | 61 → 1755 | 99 → 1945 |
| DSR VIT → HP | 10 → 573 | 16 → 698 | 23 → 878 | 28 → 1034 | 30 → 1100 | 33 → 1170 | 42 → 1366 | 50 → 1500 | 60 → 1588 | 99 → 1900 |

(DS2 "Vigor HP" is 500 + Vigor's part only. Real DS2 HP adds 2 / 1 / 0 per point of every other stat.)

| Launcher END | 10 | 15 | 20 | 25 | 30 | 35 | 40 | 50 | 60 | 99 |
|---|---|---|---|---|---|---|---|---|---|---|
| DS3 stamina | 94 | 102 | 112 | 122 | 134 | 146 | 160 | 162* | 163* | 170 |
| DS2 END → stamina | 6 → 92 | 10 → 100 | 15 → 110 | 20 → 120 | 32 → 132 | 44 → 144 | 58 → 158 | 65 → 165 | 72 → 172 | 99 → 200 |
| DSR END → stamina | 10 → 91 | 15 → 100 | 20 → 110 | 25 → 121 | 30 → 133 | 35 → 146 | 40 → 160 | 50 → 160 | 60 → 160 | 99 → 160 |

\* DS3 stamina above 40 is **unverified** (only "+10 in total to 99" is sourced; drawn as a straight line).

| Launcher VIT | 10 | 15 | 20 | 25 | 30 | 40 | 50 | 60 | 80 | 99 |
|---|---|---|---|---|---|---|---|---|---|---|
| DS3 load (= DSR load) | 50 | 55 | 60 | 65 | 70 | 80 | 90 | 100 | 120 | 139 |
| DS2 VIT → load | 6 → 47.5 | 8 → 50.5 | 11 → 55.0 | 14 → 59.5 | 16 → 62.5 | 22 → 71.5 | 27 → 79.0 | 35 → 88.0 | 54 → 104.5 | 99 → 120.0 |
| % of max load, DS3 / DS2 | 36 / 40 | 40 / 42 | 43 / 46 | 47 / 50 | 50 / 52 | 58 / 60 | 65 / 66 | 72 / 73 | 86 / 87 | 100 / 100 |

Spell slots: by construction, the slot count is identical in all three games for slots 1-9 at every
launcher ATN. The 10th slot comes at launcher 99 in DS3, 88 in DS2 (native 75) and 83 in DSR (native 50).

### 3.6 Class minimums, the 99 cap, storage and soul level

- **Clamp:** native = min(99, max(mapped, classStart[game][stat])). If the clamp raises a value, those native
  points are free in that game. The launcher adds a warning naming the stat. Recommendation: new shared
  characters should start as **Deprived** in all three games (DSR 11, DS2 6, DS3 10 in every stat). Then
  clamps only ever matter in DSR (whose Deprived floor of 11 is above the launcher base of 10) and for
  launcher values below 10.
- **The 99 cap:** every mapping has the knot 99 ↔ 99, and native values are capped at 99.
- **Storage:** each launcher stat is stored as an integer number of **hundredths** (for example, 2057 =
  20.57). The UI shows the whole part plus a progress bar for the fraction. Fractions are needed so that a
  level bought in DS2 or DSR is never lost or rounded into a free point (see 4.2). DS3 receives
  `floor(value)`.
- **Soul level, recomputed per game from the final native stats:**
  - DSR: `SL = classStartSL + sum8 − classStartSum8` (Deprived: `sum8 − 82`). The class must be known
    (stats-dsr.md).
  - DS2: `SL = sum9 − 53` (class-free, **verified (save)**). The DS2 writer must store the attributes in the
    order VGR END VIT ATN STR DEX **INT FTH ADP** (stats-ds2.md real-save finding).
  - DS3: `SL = sum9 − 89` (class-free, **verified (save)**); equals launcher SL unless a DS3 class clamp
    applied.
  - The three SLs differ for the same launcher character. That is expected (section 6).
- **Derived values** (max HP, stamina, FP and so on) that a save stores next to the attributes are
  recomputed by the writer from the same tables, or left for the game to fix, with a warning.

## 4. Read-back: how a level-up in any game flows back

Only one game runs at a time: the launcher writes the save, the game runs, the launcher reads the save
after exit. So each sync compares one game's natives.

### 4.1 Inverse

For each stat mapping, `g(n)` = the smallest launcher value (rounded **up** to a hundredth) whose forward
mapping gives native ≥ n. Because every band has a positive span, the real-valued forward map rises
steadily, so `g` is well defined (computed by bisection). For identity maps `g(n) = n`.

Examples: DS2 VGR g(14) = 19.52, g(15) = 20.57, g(16) = 21.67; DS2 END g(15) = 20.00, g(16) = 21.00;
DS2 ADP g(30) = 34.00, g(31) = 34.95, g(32) = 35.89, g(33) = 36.83; DSR VIT g(30) = 27.00, g(31) = 27.91;
DSR ATT g(42) = 80.33.

### 4.2 Update rule (per stat)

The launcher stores `n_w`, the native value it wrote. After exit it reads `n_r`.

```
if n_r == n_w:  no change (stats untouched; a fraction carried from another game stays)
else:           L' = L + g(n_r) - g(n_w)                           # keep the carried fraction
                L' = clamp(L', g(n_r), g(n_r + 1) - 0.01)          # the forward map must give back n_r exactly
                (for n_r = 99 the upper bound is 99.00)
```

- The rule works for increases (level-ups) and decreases (DS2 Soul Vessel, DS3 Rosaria respec). DSR has no
  respec.
- The clamp guarantees the round trip: writing L' back to the same game gives exactly `n_r`. No level the
  player paid souls for is lost, and none is gifted in that game.
- **DSR END:** the level-up is credited to whichever launcher stat set the written value (the larger of END
  and VIT matches). On a tie, END is credited while the new DSR END is ≤ 40 (stamina still grows) and VIT
  above 40 (only load grows). The other stat is not touched. The next write gives DSR END = n_r again.
- **DSR RES / DS3 LCK** level-ups credit launcher ADP (and so raise DS2 ADP).
- **If the save changed while the launcher was not running** (no `n_w` record, or the record does not match
  the save before launch), use the same rule with `n_w` = the value the launcher would write now. Add a
  warning that the change was made outside the launcher.
- Launcher SL after the sync = recomputed sum − 89.

### 4.3 Worked level-ups

1. **DS2 Vigor 14 → 15**, launcher VGR 20.00 (written: DS2 14, DSR 23, DS3 20).
   `L' = 20.00 + g(15) − g(14) = 20.00 + 20.57 − 19.52 = 21.05`; the clamp [20.57, 21.66] allows it.
   Next writes: DS2 VGR 15 (950 Vigor HP), DSR VIT 24 (908 HP, was 878), DS3 VGR 21 (804 HP, was 764).
   The carried 0.48 that launcher 20.00 already had above g(14) is kept, so DS3 gets its point now.
2. **DSR Vitality 30 → 31**, launcher VGR 27.00. `L' = 27.00 + 27.91 − 27.00 = 27.91`. DSR gets 31,
   DS3 stays 27 (0.91 carried), DS2 becomes VGR 21.
3. **DS3 Vigor 27 → 28**: identity, `L' = 28.xx` (fraction kept). DS2 and DSR follow the tables.
4. **Why fractions matter** (from example C below): a DS2 character with VGR 25 / VIT 15 / ATN 12 / ADP 33
   needs launcher 29.67 / 26.58 / 12.67 / 36.83. Stored as whole numbers (29 / 26 / 12 / 36), the next DS2
   write would give VGR 23, VIT 14, ATN 11, ADP 32: **five DS2 levels lost** (SL 120 → 115).

## 5. Worked examples

All three use Deprived in every game (DSR SL = sum8 − 82, DS2 sum − 53, DS3 sum − 89). Agility is DS2 only:
investment = floor((3·ADP + ATN)/4), with menu AGL and roll i-frames from the stats-ds2.md table.

### A. Quality melee, launcher SL 60

Launcher: VGR 27, END 20, VIT 15, ATN 10, STR 22, DEX 22, ADP 13, INT 10, FTH 10.

| Game | Native stats | SL | HP | Stamina | Equip load | Other |
|---|---|---|---|---|---|---|
| DSR | VIT 30, ATT 11, END 20, STR 22, DEX 22, RES 12, INT 11, FTH 11 | 57 | 1100 | 110 | 60.0 | 1 slot. INT/FTH/ATT clamped to Deprived 11 |
| DS2 | VGR 20, END 15, VIT 8, ATN 10, STR 22, DEX 22, ADP 9, INT 10, FTH 10 | 73 | 1308 (Vigor part 1100) | 110 | 50.5 | AGL investment 9 → menu 89, 9 roll i-frames; 1 slot |
| DS3 | VGR 27, ATN 10, END 20, VIT 15, STR 22, DEX 22, INT 10, FTH 10, LCK 13 | 60 | 1000 | 112 | 55.0 | 93 FP, 1 slot, item discovery 113 |

HP sits at the first soft cap in all three games (DS3 27 / DS2 20 / DSR 30). Stamina is 110-112
everywhere. Load is 40-43% of each game's max. ADP 13 buys little agility (89): a DS2 player who wants
AGL 96 or more needs DS2 ADP 18 at ATN 10 (stats-ds2.md minimum-ADP table), so launcher ADP 22.

### B. Pure sorcerer, launcher SL 80

Launcher: VGR 22, END 15, VIT 10, ATN 30, STR 10, DEX 12, ADP 10, INT 50, FTH 10.

| Game | Native stats | SL | HP | Stamina | Equip load | Other |
|---|---|---|---|---|---|---|
| DSR | VIT 25, ATT 19, END 15, STR 11, DEX 12, RES 11, INT 50, FTH 11 | 72 | 938 | 100 | 55.0 | 5 slots |
| DS2 | VGR 16, END 10, VIT 6, ATN 25, STR 10, DEX 12, ADP 6, INT 50, FTH 10 | 92 | 1203 (Vigor 980) | 100 | 47.5 | 5 slots; AGL investment 10 → 90, 9 roll i-frames; cast speed level 27.5 |
| DS3 | VGR 22, ATN 30, END 15, VIT 10, STR 10, DEX 12, INT 50, FTH 10, LCK 10 | 80 | 842 | 102 | 50.0 | 233 FP, 5 slots |

Five slots in every game (DS3 ATN 30, DS2 25, DSR 19). INT 50 is at DS2/DSR's spell soft cap and past DS3's
first. The DS2 caster has low agility and slow casting, because DS2 cast speed comes from ATN/INT/FTH and
ATN is compressed (weakness 7).

### C. DS2 ADP-heavy dex build, DS2 SL 120 (built in DS2, read back into the launcher)

Native DS2 build: VGR 25, END 20, VIT 15, ATN 12, STR 16, DEX 40, ADP 33, INT 6, FTH 6 (SL 120).
Read back with `g`: launcher VGR 29.67, END 25.00, VIT 26.58, ATN 12.67, STR 16.00, DEX 40.00, ADP 36.83,
INT 6.00, FTH 6.00. Launcher SL 107 (sum of whole parts − 89).

| Game | Native stats | SL | HP | Stamina | Equip load | Other |
|---|---|---|---|---|---|---|
| DS2 | VGR 25, END 20, VIT 15, ATN 12, STR 16, DEX 40, ADP 33, INT 6, FTH 6 | 120 | 1463 (Vigor 1200) | 120 | 61.0 | AGL investment 27 → menu 107, **13 roll i-frames**; 1 slot |
| DSR | VIT 32, ATT 11, END 26 (= max of END 25 and VIT 26), STR 16, DEX 40, RES 33, INT 11, FTH 11 | 98 | 1147 | 123 | 66.0 | 1 slot; poison-resistance soft cap 30 passed |
| DS3 | VGR 29, ATN 12, END 25, VIT 26, STR 16, DEX 40, INT 10, FTH 10, LCK 36 | 115 | 1038 | 122 | 66.0 | 103 FP, 1 slot, item discovery 136; bleed/poison build-up in its best band (25-50). INT/FTH clamped 6 → 10 (8 free levels, so DS3 SL 115 vs launcher 107) |

The DS2 strengths (13-frame roll, AGL 107) have no stat equivalent in DSR or DS3. Those games get the same
HP position, stamina and load share, plus a Resistance or Luck investment instead. If launcher INT/FTH were
10 instead of 6, DS2 would carry 8 extra levels (SL 128) and DS3 would have no free points.

## 6. Weaknesses of this scheme

1. **SL differs per game for the same character.** A: DSR 57 / DS2 73 / DS3 60. B: 72 / 92 / 80.
   C: 98 / 120 / 115. DS2 is higher because its classes start at 6, not 10, and requirement stats are
   identity. DSR is lower because one END does two jobs and ATT needs fewer points. Offline this only shows
   up in the menu and in level-up soul costs. For PvP, DS3 (identity) is clean, DSR's SL-based matchmaking
   would see a lower SL, and DS2 matches on Soul Memory, not SL.
2. **Soul-cost arbitrage.** A launcher point costs different souls in each game: level costs follow native
   SL, and one native point is worth 0.5 to 3+ launcher points depending on the band (for example, DSR ATT
   41 → 99 spans launcher 80 → 99). A player can level where launcher points are cheapest, such as DSR
   Vitality or DS2 END around 20-40. Possible fixes, all unverified: charge launcher points a fixed soul
   price, or scale the souls written back. Not designed here.
3. **The DSR END max rule** gives DSR free stamina or load whenever launcher END ≠ VIT. DSR characters are
   relatively a little stronger in mobility per level. This is faithful to DSR, but not "equal worth" for
   the smaller of the two launcher stats.
4. **ADP has no shared mechanic.** Its knots are positional only. Agility (DS2's i-frames and estus speed)
   has no stat equivalent in DSR or DS3, where i-frames come from load ratio alone. DSR RES is a weak stat
   ("poor investment" on every wiki). DS3 LCK is mainly offence (bleed and poison build-up, Hollow
   weapons). So an ADP point is worth a lot in DS2, a little in DSR, and depends on the build in DS3. A DSR
   RES level-up raises DS2 agility, which is a "dump-stat leak". An alternative, not chosen: send part of ADP
   into DSR/DS3 equip load (lighter roll class). That breaks the one-stat-to-one-stat mapping and makes
   read-back ambiguous.
5. **Choosing a normalization changes results a lot.** DS2 END at launcher 40 is 20 with soft-cap matching,
   58 with stamina-gain matching (chosen), and about 57 with ratio-to-base matching. DS2 VIT at launcher 40
   is 22 with the load-share rule (chosen) and 28 with absolute load. Each choice rests on one extra data
   point at most (DS2 roll cost; Havel's set weights).
6. **Identity for STR/DEX/INT/FTH ignores later soft caps.** DS3's second cap is 60, DS2 has caps at 50 and
   80, DSR has none past 40, and spell catalysts cap at 50 in DSR/DS2 vs 40/60 in DS3. DSR scaling share
   (85% at 40) and DS2 ATK bonus (60% of its 50 → 200 range at 40) also differ in shape. This was accepted
   to keep weapon and spell requirements consistent.
7. **Cast speed is not matched.** It comes from DEX in DSR (cap 45) and DS3 (cap 50), but from
   (2·ATN + INT + FTH)/4 in DS2. The ATN compression (launcher 30 → DS2 25) slightly slows DS2 casting and
   lowers DS2 agility (ATN gives 1/4 of it). Extra DS2 casts (ATN 15/26/32/...) and DS3 FP are not matched;
   only slot counts are.
8. **HP is matched on the stat's own curve only.** DS2 also adds 2 / 1 / 0 HP per point of every other stat
   (+208 to +263 in the examples). DS2 hollowing (−5% per death, wiki.gg), DS3 Ember (×1.3) and rings are
   per-game states, not mapped.
9. **Class clamps give free points.** With non-Deprived classes (Michael's existing DS2 Swordsman and DS3
   Knight slots), any launcher value below a class's start value gets free native points (example C: 8 in
   DS3).
10. **Fractions make the UI more complex.** Stats are shown as whole numbers plus a fraction. A level bought
    in DS2 can move a DS3 stat by 0 or 2. Players may find "I levelled once and DS3 did not change"
    confusing. It is still better than losing levels (4.3, item 4).
11. **The 10th spell slot** arrives at launcher 83 (DSR) and 88 (DS2) but at 99 in DS3. Above the 9th DS3
    slot (launcher 80), the DSR/DS2 maps are stretched to reach 99 ↔ 99.
12. **Data quality.** Every DSR curve is wiki-only. DS3 stamina past 40 and FP at 36-49 are interpolated.
    DS2 load base 38.5 is derived. When params are read (CalcCorrectGraph), the knot tables must be
    regenerated, and some knots (for example, DS2 END 58) will move.

## 7. Implementation notes

- No change to `GameCharacter` is needed. `GameCharacter.Stats` already holds native names and values.
  The launcher's master character needs its own record (9 stats in hundredths, plus the per-game "last
  written natives" `n_w` for the read-back diff). That record belongs to whoever owns the launcher model,
  not this doc.
- Put the knot tables and the curve tables (DS3 HP, DS3 stamina, DSR HP, DSR stamina, DS2 formulas) in one
  data file, so they can be replaced by param-exact values later. Compute `g` by bisection at start-up, or
  precompute it per native value 1-99.
- Test vectors: the table in 3.4, the effect tables in 3.5, the three builds in section 5 and the level-ups
  in 4.3 (all computed with these exact rules).

## 8. Warnings the launcher should attach (GameCharacter.Warnings)

- DSR: "DSR stats converted from wiki curves; not verified against a DSR save or params."
- DSR: "DSR END = max of launcher END and VIT (one DSR stat covers stamina and load)."
- DSR/DS3: "ADP written as DSR Resistance / DS3 Luck by soft-cap position only; agility has no equivalent."
- DS2: "DS2 END matched on stamina gain; DS2 VIT matched on share of load range (design choice)."
- DS3: "Stamina above END 40 and FP at ATN 36-49 are interpolated." (only when shown)
- Any game: "<stat> raised from <mapped> to class start <n> (free points)."
- Any game: "Save changed outside the launcher; changes merged by effect."

## Sources

- Research inputs: `docs/research/stats-dsr.md`, `docs/research/stats-ds2.md`, `docs/research/stats-ds3.md`
  (each cites its wiki pages and the real-save checks).
- Havel's set weights: DSR https://darksouls.fandom.com/wiki/Havel%27s_Set (total 50.0), DS2
  https://darksouls2.wiki.fextralife.com/Havel's+Set (7.5 + 19.5 + 11.5 + 11.5 = 50), DS3
  https://darksouls3.wiki.fextralife.com/Havel's+Set (11.2 + 22.4 + 9.4 + 15.9 = 58.9). 1 source each.
- DS2 roll stamina cost 30: https://lr.us.psf.lt/r/DarkSouls2Archive/comments/16vjco9/stamina/ (Reddit
  archive, 1 source, **unverified**). DS3/DSR roll costs: searched
  (https://darksouls3.wiki.fextralife.com/Combat, https://darksouls.wiki.fextralife.com/Stamina), no
  number given.
