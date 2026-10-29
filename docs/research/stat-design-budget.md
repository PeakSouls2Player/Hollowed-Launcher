# Shared stat design: the point-budget scheme

Status: **design proposal**, not implemented. Written for DSCollection: one master character whose
stats are written into Dark Souls Remastered (DSR), Dark Souls II: Scholar of the First Sin (DS2) and
Dark Souls III (DS3) saves.

Inputs: `docs/research/stats-dsr.md`, `stats-ds2.md` and `stats-ds3.md` (read in full). Every game
number below comes from those files, except the DSR stamina table for END 1-99, which I fetched from
wikidot (https://darksouls.wikidot.com/endurance, October 2026). It matches the anchors in
`stats-dsr.md` at END 10/15/20/25/30/40. Nothing in this file was checked against a save. The
scheme itself is a design choice, and its balance claims are **unverified** until someone plays it.

The conversion was prototyped in a throwaway Python script (not in the repo). It produced every number
in the worked examples. It also checked two properties on 30,000 random characters across all classes:
no launcher point ever lowers a native stat, and every in-game level-up round-trips exactly. Results
are in "Properties" below.

---

## 1. The idea in one paragraph

The player owns a single pool of **points**. Each point is spent once, on one of ten launcher stats.
When the launcher writes a save, each game converts every spent point into **exactly one native
attribute point**. Which native stat receives it is set by a fixed exchange-rate table: usually 1:1
("home" routes), sometimes split ½ + ½ ("guest" routes) where one game's stat does the job of two
of another's. Because every point becomes exactly one native point, **a launcher level-up is exactly
one soul level in every game**. Each game's character is then a legal native build for its SL: it
never has more attribute points than a normal player at that SL. That property matters if Michael
later wants PvP. ADP, Luck and Resistance are each fed only by points that are also useful in the
other two games, so none of them is a dead stat or a forced tax.

## 2. Launcher stat list

Ten stats, in this order. The launcher shows **points invested** (0-98) per stat, plus the level
`P = sum of points`. It also shows a preview of each game's native stats and SL.

| # | Launcher stat | What it means across the games |
|---|---|---|
| 1 | **VGR** Vigor | Max HP |
| 2 | **END** Endurance | Stamina |
| 3 | **VIT** Vitality | Equip load, plus physical defense and poison resistance |
| 4 | **ATN** Attunement | Spell slots, casts, FP; in DS2 also cast speed and ¼ of Agility |
| 5 | **STR** Strength | Same in all three games |
| 6 | **DEX** Dexterity | Same in all three games |
| 7 | **ADP** Adaptability | Mobility and status resistance: DS2 Agility (i-frames, Estus speed); in DSR/DS3, load headroom, stamina and resistances |
| 8 | **INT** Intelligence | Same in all three games |
| 9 | **FTH** Faith | Same in all three games |
| 10 | **LCK** Luck | Fortune and status: DS3 Luck; DSR Resistance; DS2 half Adaptability, half Dexterity |

Resistance is not a launcher stat. It is DSR-only, every wiki calls it the weakest stat, and its jobs
(poison resistance, physical/fire defense) are covered by the Luck, Vitality and Adaptability routes
below.

## 3. Exchange rates: launcher points to native points

### 3.1 Table

"Home" (H) means 1:1. Every native stat in every game has exactly one home launcher stat. That is
what makes level-ups round-trip exactly (section 5).

| Launcher | DSR | DS2 | DS3 |
|---|---|---|---|
| VGR | VIT (H) | VGR (H) | VGR (H) |
| END | END (H) | END (H) | END (H) |
| VIT | guest: END ½ + RES ½, RES share filled only to 15 | VIT (H) | VIT (H) |
| ATN | ATT (H) | ATN (H) | ATN (H) |
| STR | STR (H) | STR (H) | STR (H) |
| DEX | DEX (H) | DEX (H) | DEX (H) |
| ADP | guest: END ½ + RES ½, pooled with VIT's RES share | ADP (H) | guest: VIT ½ + END ½, END share filled only to 40 |
| INT | INT (H) | INT (H) | INT (H) |
| FTH | FTH (H) | FTH (H) | FTH (H) |
| LCK | RES (H), redirected to DEX above the pin T (default 30) | guest: ADP ½ + DEX ½, DEX share filled only to 40 | LCK (H) |

Home inverse (native stat → launcher stat credited on an in-game level-up):

- DSR: VIT→VGR, ATT→ATN, END→END, STR→STR, DEX→DEX, RES→LCK, INT→INT, FTH→FTH.
- DS2 and DS3: every native stat goes to the launcher stat of the same name.

### 3.2 Why each guest route is what it is

- **VIT in DSR, END ½ + RES ½.** In DS2 and DS3, Vitality is equip load + physical defense + poison
  resistance. DSR splits those jobs: END carries the load (`40 + END`), RES carries physical/fire
  defense and poison resistance. DSR END also gives stamina, so routing all of VIT into END would
  make a DSR point "load + stamina" against DS3's "load". The half split removes that double value at
  low levels. The RES share stops at **RES 15**, RES's first soft cap (poison resistance rises 30 →
  60 over RES 10-15, then only about 2.7 per point). From there, the RES half goes to END, which
  is never wasted because DSR equip load is linear to 99.
- **ADP in DSR, END ½ + RES ½.** This is the same split, for the same reason. DS2 ADP is Agility
  (i-frames) plus all status resistances. In DSR, i-frames come only from the equip-load ratio
  (fast roll below 25%, mid roll up to 50%), which is END. Poison resistance is RES. The VIT and
  ADP RES shares are pooled, and together they fill RES only to 15.
- **ADP in DS3, VIT ½ + END ½.** In DS3, i-frames come only from the load ratio (13 i-frames below
  70%), which is VIT. DS2 ADP also gives poise together with END and status resistances. DS3 END
  carries stamina and bleed resistance, and stamina is DS3's main combat resource. The END share
  stops at **END 40**, where DS3 stamina caps (160; about 0.17 per point after). Above that it goes
  to VIT.
- **LCK in DS2, ADP ½ + DEX ½.** DS3 Luck gives bleed/poison build-up, Hollow scaling, curse
  resistance and item discovery. In DS2, bleed build-up is `(3·DEX + FTH)/4`, poison build-up is
  `(3·DEX + ADP)/4`, and curse/status resistance is `(3·ADP + x)/4`. DS2 has no item-discovery
  stat. The DEX share stops at **DEX 40**, the first DS2 attack-bonus soft cap, and the rest goes
  to ADP.
- **LCK in DSR: RES (home), then DEX.** Something must be RES's home. RES is DSR's weakest stat and
  Luck is DS3's weakest-for-most-builds stat, so pairing them gives equal value. Past RES 30 (the
  last soft cap, poison resistance 100), a Luck point would be almost dead in DSR, so it goes to DEX
  instead. In DSR, Luck-style bleed weapons (Bandit's Knife, Uchigatana, Iaito) scale mainly with
  DEX. The threshold T is a **per-character pin**. It starts at 30 and only rises when the player
  levels RES past it inside DSR (section 5.2), so a deliberate in-game RES level-up is never undone.

### 3.3 Exact conversion algorithm (per game G)

Inputs: the launcher points `d[s]` (10 values, each ≥ 0), game G's baseline `b[i]` (the native stats
when the character was linked, normally the class row) and baseline SL `sl0`, and the pin `T`
(DSR only, default 30).

```
n[i] = b[i] for every native stat i
for each launcher stat s with a home route in G:      n[home(s)] += d[s]
  (DSR: skip LCK here; it is handled below)

DSR:
  pend   = ceil(d[VIT]/2) + ceil(d[ADP]/2)            # primary halves → END
  cand   = floor(d[VIT]/2) + floor(d[ADP]/2)          # secondary halves → RES
  gRES   = min(cand, max(0, 15 - b[RES]))             # fill counts baseline + guest shares only
  n[END] += pend + (cand - gRES)
  n[RES] += gRES
  room   = max(0, T - n[RES])
  toRES  = min(d[LCK], room)
  n[RES] += toRES ;  n[DEX] += d[LCK] - toRES

DS2:
  cand   = floor(d[LCK]/2)
  gDEX   = min(cand, max(0, 40 - b[DEX]))
  n[DEX] += gDEX ;  n[ADP] += d[LCK] - gDEX           # ADP gets ceil(d/2) plus any spill

DS3:
  cand   = floor(d[ADP]/2)
  gEND   = min(cand, max(0, 40 - b[END]))
  n[END] += gEND ;  n[VIT] += d[ADP] - gEND           # VIT gets ceil(d/2) plus any spill

99 cap (all games):
  E = sum over i of max(0, n[i] - 99);  clamp every n[i] to 99
  pour E, in order, into the first stats below 99 on the game's overflow chain:
    DSR: END, VIT, RES, STR, DEX, ATT, INT, FTH
    DS2: VIT, VGR, END, ADP, STR, DEX, ATN, INT, FTH
    DS3: VIT, VGR, END, LCK, STR, DEX, ATN, INT, FTH
  anything left in E is "unplaced" (only possible near all-99) → add a Warning; that game's SL lags.

SL_G = sl0 + sum_i (n[i] - b[i])          # = sl0 + P - unplaced
```

Rounding rules, stated plainly:

- Only ½ splits exist. On an odd count, the primary target gets the extra point (`ceil`). Primaries:
  END in DSR, ADP in DS2, VIT in DS3.
- Fill limits are measured on **baseline + guest shares only, never on home points**. This is
  deliberate: an in-game level-up of a home stat must not move guest points around (section 5).
  The cost is that a heavy home investment plus a guest share can overshoot a soft cap (section 7).
- Native stats are integers. No fractional points are ever stored.

Class and baseline minimums:

- A native stat is never below its baseline, because points are ≥ 0.
- The baseline is the native stats at link time, normally the class row from each `stats-*.md`.
  DS2 and DS3 SL do not depend on class (`sum - 53`, `sum - 89`). DSR SL does, so the DSR baseline
  must store the starting SL as well: `SL = sl0 + Σ8 - Σ8baseline`. This is identical to
  `startSL + Σ8 - classΣ8` from `stats-dsr.md`.

Caps: each launcher stat is capped at 98 points (a base of 1 plus 98 is 99). A game where the home is
already 99 sends the extra point down its overflow chain, so the point is not lost. If every stat in
that game is 99, the point is unplaced.

### 3.4 SL per game

`SL_G = baseline SL_G + P`. The difference between games is fixed by the classes chosen, for
example DSR Knight 5, DS2 Knight 13, DS3 Knight 9. The launcher should show "Level P" and, beside
it, each game's SL. Max SL is not reachable through the launcher in every game, because launcher caps
and native caps differ. That only matters above P ≈ 700.

## 4. Worked examples

All three builds were computed with the algorithm above. Labels for the derived numbers:

- DSR HP and stamina come from the wikidot tables (**2 sources agree**; nothing checked against a
  DSR save). DSR load = `40 + END` (formula, 2 sources agree).
- DS2 HP is the formula confirmed on the **real save** (2 characters). DS2 stamina comes from the
  formula (2 sources agree). DS2 load uses the wiki.gg rows with a 38.5 base (**derived**). DS2 AGL
  and roll i-frames come from the investment formula plus the frame-data sheet (**1 source** for
  the frames).
- DS3 HP is from the Fandom table (1 source; VGR 12/18 checked against the save). DS3 stamina and FP
  are from Fextralife (1 source). DS3 load = `40 + VIT` (2 sources agree).
- Roll thresholds: DSR fast roll below 25% load, mid roll up to 50%. DS2 fast roll at 70% or less.
  DS3 light below 30%, medium (13 i-frames) below 70%.

### A. Quality melee, about SL 60. Classes: DSR Knight, DS2 Knight, DS3 Knight

Points (P = 51): VGR 15, END 8, VIT 2, STR 9, DEX 9, ADP 8. Everything else 0.

| Game | SL | Native stats | HP | Stamina | Equip load | Other |
|---|---|---|---|---|---|---|
| DSR | 56 | VIT 29, ATT 10, END 23, STR 20, DEX 20, RES 15, INT 9, FTH 11 | 1066 | 117 | 63.0 (fast < 15.8, mid ≤ 31.5) | 1 slot |
| DS2 | 64 | VGR 27, END 14, VIT 9, ATN 4, STR 20, DEX 17, ADP 17, INT 3, FTH 6 | 1420 | 108 | 52.0 (fast roll ≤ 36.4) | AGL 93 (investment 13), 10-frame roll; 0 slots |
| DS3 | 60 | VGR 27, ATN 10, END 23, VIT 21, STR 22, DEX 21, INT 9, FTH 9, LCK 7 | 1000 | 118 | 61.0 (medium < 42.7) | 93 FP, 1 slot |

How the 8 ADP points land: DS2 ADP +8 (AGL 93, 10 i-frames, the "critical" 92 breakpoint). In DS3,
VIT +4 and END +4. In DSR, END +4 and RES +4; the 2 VIT points add END +1 and RES +1. The pooled
RES share (5) takes RES from 10 to exactly 15, the fill limit, which gives poison resistance 60
instead of 30.

### B. Pure sorcerer, about SL 80. Classes: Sorcerer in all three games

Points (P = 74): VGR 14, END 4, ATN 14, ADP 8, INT 34. Everything else 0.

| Game | SL | Native stats | HP | Stamina | Equip load | Casting |
|---|---|---|---|---|---|---|
| DSR | 77 | VIT 22, ATT 29, END 16, STR 9, DEX 11, RES 12, INT 49, FTH 8 | 849 | 102 | 56.0 (fast < 14.0) | 7 slots |
| DS2 | 85 | VGR 19, END 10, VIT 5, ATN 26, STR 3, DEX 7, ADP 16, INT 48, FTH 4 | 1274 | 100 | 46.0 (fast roll ≤ 32.2) | 5 slots; AGL 98 (investment 18), 11-frame roll; cast-speed level 26 |
| DS3 | 80 | VGR 23, ATN 30, END 17, VIT 11, STR 7, DEX 12, INT 50, FTH 7, LCK 12 | 879 | 106 | 51.0 (medium < 35.7) | 233 FP, 5 slots |

INT lands at 48-50 in every game, just at or under the INT/catalyst soft cap of 50 in all three. In
DS2, ATN 26 does three jobs: slots, cast speed `(2·26 + 48 + 4)/4 = 26`, and ¼ of Agility. That is
why a sorcerer reaches the 11-frame roll with only ADP 16.

### C. DS2 ADP-heavy dex build, about SL 120. Classes: DSR Hunter, DS2 Swordsman, DS3 Mercenary

Points (P = 110): VGR 20, END 16, VIT 10, ATN 4, STR 8, DEX 22, ADP 24, LCK 6.

| Game | SL | Native stats | HP | Stamina | Equip load | Other |
|---|---|---|---|---|---|---|
| DSR | 114 | VIT 31, ATT 13, END 57, STR 20, DEX 36, RES 21, INT 9, FTH 9 | 1123 | 160 (capped at END 40) | 97.0 (fast < 24.2, mid ≤ 48.5) | 2 slots |
| DS2 | 122 | VGR 24, END 24, VIT 14, ATN 10, STR 17, DEX 41, ADP 33, INT 7, FTH 5 | 1444 | 124 | 59.5 (fast roll ≤ 41.6) | AGL 107 (investment 27), 13-frame roll, item-speed cap reached; 1 slot |
| DS3 | 118 | VGR 31, ATN 16, END 39, VIT 32, STR 18, DEX 38, INT 10, FTH 8, LCK 15 | 1074 | 157 | 72.0 (medium < 50.4) | 124 FP, 2 slots |

The 24 ADP points become a 13-frame roll in DS2. In DS3 they become END +12 (stamina 129 → 157,
just under the 40 cap) and VIT +12. In DSR, the ADP and VIT halves together (34 points) give RES +4
(11 → 15, the fill limit) and END +30. The 6 LCK points become DS3 LCK 15, DS2 ADP +3 and DEX +3, and DSR RES 15 → 21.

The cost shows in DSR: END 57 is 17 points past the stamina cap, so each of those points gives
only +1 load. That is still useful in DSR (it raises the fast-roll limit to 24 weight, enough for
light-to-medium armor), but it is the scheme's least efficient conversion. See section 7.

## 5. How a level-up in any game flows back

### 5.1 Normal level-ups

1. Before launch, the launcher computes the game's native stats, writes them and the SL, and stores
   a **written snapshot** `W` for that game.
2. After the game exits, the launcher reads the save back as `R`. For each native stat:
   `delta[i] = R[i] - W[i]`.
3. If every delta is ≥ 0 and `R.SL - W.SL = sum of the deltas` (normal level-ups): for each native
   stat i, add `delta[i]` to the launcher points of `home(G, i)`. Then P rises by the same amount.
   - DSR RES only: before crediting, set the pin
     `T = max(T, RESpre + delta[RES])`, where `RESpre = min(b[RES] + gRES + d[LCK], max(T, b[RES] + gRES))`
     is RES before the 99-overflow step. This keeps the player's RES points in RES even above 30.
4. On the next launch of *any* game, its natives are recomputed from the new points.

Exactness: crediting the home stat raises exactly that native stat in the game that was played, and
nothing else there. Guest shares and fill limits never read home points, and the pin covers the one
home route that has a redirect. Prototype check: 28,840 random level-ups, 0 mismatches. The only
exception is the 99-overflow chain, where a capped stat cannot be levelled in-game anyway.

Example: build A plays DS3 and levels VIT +2 and DEX +1 (DS3 SL 60 → 63). The launcher credits VIT
+2 and DEX +1 (P 51 → 54).

- DS2: VIT 9 → 11, DEX 17 → 18, SL 67.
- DSR: the RES fill is already full, so both VIT halves go to END (23 → 25, stamina 117 → 121,
  load 65). DEX 20 → 21, SL 59.

Example (DSR pin): a DSR Knight has RES baseline 10 and a guest RES share of 5. Luck points 20 would
give RES 35, so RES stops at T = 30 and DEX gets +5. If the player then levels RES 30 → 31 inside
DSR, the launcher credits LCK +1 and moves the pin to T = 31. Next write: RES 31 and DEX still +5.
The in-game choice is kept.

### 5.2 Respec (DS2 Soul Vessel, DS3 Rosaria rebirth)

If any delta is negative and the SL did not change, the player respecced in that game:

- Keep the guest points for that game (DS2: LCK; DS3: ADP). Solve each home stat:
  `d[home(i)] = R[i] - b[i] - guestShare_i`.
- If any solved value is negative, set that game's guest points to 0 and solve again, so the
  guest points move into homes.
- Show the user a before/after preview for **all three games** before saving. A respec in one game
  respecs the master character, and that changes the other two games too. DSR has no respec.

### 5.3 Refuse to sync

Refuse if the SL went down, if `R.SL ≠ baseline SL + sum(R - b)`, or if the save's name or class
changed. Keep the launcher state, and add a Warning.

### 5.4 Linking a character

- **First link (P = 0):** import from that game. The home inverse gives the points exactly. Guest
  stats start at 0.
- **Linking a game later:** the new game's character should be at its class base. Its baseline is
  the class row, and the launcher writes `baseline + converted points`.
- **Both sides already levelled:** the user must pick which side wins. The other side is rebuilt
  from its class base. Show a preview.

## 6. Is any stat wasted or a tax?

| Stat | Fed by | Wasted? | Mandatory? |
|---|---|---|---|
| DS2 ADP | launcher ADP (home) + ½ LCK | No. ADP points become load/stamina in DS3 and load plus RES up to 15 in DSR, which nearly every build buys anyway. | In DS2 the player still wants about AGL 92-105. The scheme does not remove that; it makes it free in the other games. |
| DS3 LCK | launcher LCK only | No: only deliberate Luck builds put points here, and those points become DSR RES/DEX and DS2 ADP/DEX. | No. Class base only. |
| DSR RES | ½ of VIT/ADP up to 15, then LCK up to the pin, then DEX | No. Guest points stop at the first soft cap, and LCK points stop at 30. | No. Typical builds get RES 15 for free from VIT/ADP. |
| DSR END above 40 | END + VIT/ADP halves | +1 load per point (same as a DS3 VIT point), but no stamina. Lowest-value conversion. | No. |
| DS3 END above 40 | home END only (the guest share stops at 40) | Yes, if the player buys it. The launcher should warn. | No. |

Value of one point at the middle of the curve (SL 40-120). Numbers come from the research files;
this shows the scheme is "equal price, similar purpose", not "equal value":

| Launcher stat | DSR | DS2 | DS3 |
|---|---|---|---|
| VGR (20 → 30) | +31 HP/pt | +20 HP/pt (+30 below 20) | +29 HP/pt |
| END (20 → 30) | +2.3 stamina and +1 load | +1 stamina (+2 below 20) | +2.2 stamina |
| VIT | ½ × (+1 load, +~2 stamina) + ½ RES until 15 | +1.5 load/pt to 29, then +1 | +1 load/pt |
| ADP | same as VIT | +0.75 AGL investment/pt (about 1 roll frame per 4-5 points until AGL 105) | ½ × +1 load, ½ × +2.4 stamina until END 40 |
| LCK | RES: +6 → +2.7 poison resistance/pt to 30, then DEX | ½ ADP + ½ DEX | +1 item discovery, bleed/poison build-up to 50 |

## 7. Weaknesses of this scheme

1. **Equal price, not equal value.** One point is one SL everywhere, but the games' curves differ:
   DS2 Vigor gives about 20 HP per point where DS3 gives about 29, and DS2 Endurance gives half the
   stamina per point. The scheme keeps each game's own balance; it does not make a DS2 point "as
   strong" as a DS3 point. Doing that would break SL parity, so a character could out-stat native
   players at its SL.
2. **Different SL in each game for the same P.** The class baselines differ (DSR Knight 5, DS2
   Knight 13, DS3 Knight 9), so SL differs by a constant. PvP matchmaking in DS2 uses Soul Memory,
   not SL, which the launcher does not share.
3. **DSR END inflates on ADP/VIT-heavy builds** (build C: END 57, 17 points that give load only).
   This is not wasted, but it is the worst exchange rate in the table. Raising the DSR RES fill to 20
   or 30 would spread it out, at the cost of putting points into a weak stat.
4. **ADP is still needed in DS2.** The scheme makes ADP points useful elsewhere, but a player who
   never buys launcher ADP will have DS2 AGL around 85-90 (7-9 roll frames). DS3-minded players must
   remember that VIT and ADP give the same thing outside DS2 and use ADP for their load.
5. **VIT and ADP are identical in DSR** and nearly identical in DS3 (ADP gives half END). The choice
   between them is mostly a DS2 decision. Some players may find that unintuitive.
6. **Fill limits ignore home points**, by design (needed for exact round trips). A player with high
   launcher END and high ADP can push DS3 END past 40 (build C reaches 39), or DS2 DEX past 40 with
   high DEX plus LCK. The launcher should show a "past soft cap in <game>" hint.
7. **Odd points.** A ½ split always gives the extra point to the primary target. That is
   deterministic and monotone, but a 1-point build can look lopsided.
8. **Luck builds lose their identity outside DS3.** DSR has no stat-driven bleed/poison build-up, so
   Luck becomes RES (up to 30) and then DEX. DS2 gets ½ ADP + ½ DEX. Whether that matches DS3 Luck's
   worth is **unverified**.
9. **The DSR RES pin is extra per-character state** (one integer). It only rises, which is correct,
   but it means two characters with the same points can differ in DSR.
10. **Respec in DS2/DS3 changes all three games.** That may surprise the player, so the preview in
    5.2 is required.
11. **Overflow chains are arbitrary** (which stat receives points past 99). They only matter for very high-level
    builds, and near all-99 points can go unplaced (SL lag, with a Warning).
12. **Every derived number is wiki data.** DSR has no save check at all. DS3 FP at ATN 40 and
    stamina above END 50 are single-commenter values. DS2 i-frames come from one spreadsheet. The
    exchange rates themselves rest on those effects tables, so if a param read later changes a
    soft cap (for example DS3 stamina or DSR poison resistance), the fill limits 15 and 40 should be
    revisited.

## 8. Notes for the implementer

- `GameCharacter` does not need to change. It already carries each game's native `Stats` and `SoulLevel`.
  The master state is new and belongs in a separate type (for example: points[10], per-game
  baseline {class, native stats, SL}, per-game written snapshot, pin `DsrResThreshold = 30`).
- **DS2 read/write order:** `stats-ds2.md` found that the save stores `VGR END VIT ATN STR DEX INT FTH
  ADP`, not menu order. The converter works on names, so the writer must map names to save indices.
- Recommended `GameCharacter.Warnings` texts when the launcher writes a save:
  - "Stats converted by the DSCollection point-budget scheme; balance is a design choice, unverified in play."
  - DSR: "Derived HP/stamina/load are wiki values, not checked against a DSR save."
  - When a fill limit or pin redirected points: "N <stat> points redirected to <stat> (soft-cap rule)."
  - When points are unplaced: "N points could not be placed (all targets at 99); SL is N below the launcher level."
  - On respec: "In-game respec in <game> was applied to the master character."
