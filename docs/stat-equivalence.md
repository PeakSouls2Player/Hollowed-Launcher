# Shared stats across DSR, DS2 and DS3

**Status:** final design, implemented in `src/DSCollection.Core/Stats/StatTranslator.cs`. It has not been
checked in play. The round trip is proven by code (section 7). The balance is a design choice. The class
tables and soft caps it uses come from wikis, and DSR is checked against no save at all.

**In one paragraph.** The launcher's character owns **points** in ten launcher stats. When the launcher
writes a save, every point becomes **exactly one native attribute point** in that game. So one launcher
level is one soul level in DSR, DS2 and DS3, and each game's character is a normal, legal build for its
SL. Most launcher stats map 1:1 to a stat of the same job ("home"). The three stats a game lacks are split
half and half ("guest") between the stats that do that job there. Every native stat has exactly one home
launcher stat. A level bought inside any game is therefore credited to that stat and writes back to the
same numbers, with no drift and no lost or gifted points.

This combines the two candidate designs, `docs/research/stat-design-budget.md` (the winner) and
`docs/research/stat-design-effect.md` (the runner-up). Section 1 scores both.

---

## 1. Verdict on the two candidates

Scores are 1-10 per criterion, judged on what each doc proposes, including its own admitted weaknesses.

| Criterion | Effect-matching | Point-budget | Why |
|---|---|---|---|
| Fairness per point across games | 5 | 7 | Effect matches positions on curves, but the same character is SL 57 / 73 / 60. Its knots are judgement calls: DS2 END at launcher 40 comes out as 20 or 58 depending on the method. The doc also admits soul-cost arbitrage. Budget makes one point cost one level everywhere and keeps every build legal for its SL. A point is not worth the same in every game, but that is each game's own balance. |
| Keeps ADP meaningful | 3 | 8 | Effect sends ADP to DSR Resistance and DS3 Luck by position only (its own weakness 4, a "dump-stat leak"). Budget turns ADP into equip load and stamina in DS3, and load plus Resistance up to 15 in DSR, which nearly every build buys anyway. |
| Simplicity for the player | 4 | 6 | Effect stores stats in hundredths, so one level in DS2 can move a DS3 stat by 0 or 2. Budget uses whole numbers, and one point is one level. It does have guest routes, fill limits, a per-character pin and overflow chains. |
| Round-trip stability | 6 | 9 | Effect is exact within one game, but has three leaks. (a) Class clamps create launcher points on read-back: launcher INT 6 is written to DS3 as the class value 10, and one level to 11 sets launcher INT to 11, so DS2 gets +5 INT free. (b) The mapping is built from curve tables, so replacing the wiki tables with param values changes what an existing character writes. (c) The DSR END tie-break is a heuristic. Budget is exact by construction, its prototype found 0 mismatches in 28,840 level-ups, and it has respec and refusal rules. |
| Implementability | 4 | 8 | Effect needs about ten curve tables (all DSR ones wiki-only), a bisection inverse and fractional storage. Budget needs integer arithmetic and three class tables. |
| **Total (of 50)** | **22** | **38** | **The point-budget design wins.** |

### What the final design takes from each

| From | Idea | Where |
|---|---|---|
| Budget | Ten launcher stats; one point = one native point; home and guest routes; fill limits counted on baseline + guest points only; 99-overflow chains; level-up credit to the home stat; respec re-solve; refusal rules; class baselines | sections 2-5 |
| Effect | **Deprived as the default class** in all three games. Then DS2 SL = DS3 SL = launcher level, and DSR is +5. | 2.4 |
| Effect | **Launcher level on DS3's scale:** level = 1 + points, which is exactly DS3 (and DS2) SL for a Deprived start | 2.4 |
| Effect | **Sync without a snapshot:** compare against what the launcher would write now and warn, instead of refusing | 5.4 |
| Effect | Soft-cap knowledge used as **preview hints** ("DSR END past the stamina cap"), not as conversion math | 6 |
| Effect | Its warnings list, and the reminder that the DS2 writer stores the stats as `... DEX INT FTH ADP` | 8 |
| New (judge) | **Dropped the budget draft's DSR Resistance pin.** Launcher LCK maps 1:1 to DSR RES with no redirect into DEX, so there is no extra per-character state; the launcher warns when RES passes 30. | 3 |
| New (judge) | **A respec keeps as many guest points as still fit** (one at a time), instead of all or nothing | 5.2 |
| New (judge) | **Every accepted sync checks itself:** it re-converts the new points and must get exactly the stats it read back, otherwise it refuses | 5 |

---

## 2. Launcher stats

### 2.1 The ten stats

The launcher shows **points spent** (0-98) per stat. Beside each one it shows what that stat becomes in each
game.

| Launcher | Job | DSR | DS2 | DS3 |
|---|---|---|---|---|
| VGR | HP | VIT | VGR | VGR |
| END | stamina | END | END | END |
| VIT | equip load | ½ END + ½ RES (RES part up to 15) | VIT | VIT |
| ATN | spells | ATN | ATN | ATN |
| STR | | STR | STR | STR |
| DEX | | DEX | DEX | DEX |
| ADP | mobility, status resistance | ½ END + ½ RES (pooled with VIT's RES part, up to 15) | ADP | ½ VIT + ½ END (END part up to 40) |
| INT | | INT | INT | INT |
| FTH | | FTH | FTH | FTH |
| LCK | fortune and status build-up | RES | ½ ADP + ½ DEX (DEX part up to 40) | LCK |

Plain cells are **home** routes (1:1). Cells with ½ are **guest** routes.

**What you get back for a level bought in a game.** Every native stat has one home launcher stat. DSR:
VIT→VGR, ATN→ATN, END→END, STR, DEX, RES→LCK, INT, FTH. DS2 and DS3: each stat goes to the launcher stat
of the same name.

### 2.2 Why the guest routes are what they are

These are the budget draft's reasons, checked against `docs/research/stats-*.md`.

- **VIT and ADP in DSR → END + RES.** DSR END carries equip load (`40 + END`), and in DSR the only way an
  attribute changes i-frames is through load. RES carries the physical defense and poison resistance that
  DS2/DS3 Vitality and DS2 Adaptability give. RES gets points only up to **15**, its first soft cap
  (poison resistance 30 → 60). The rest goes to END, where load stays linear to 99.
- **ADP in DS3 → VIT + END.** DS3 i-frames depend only on load ratio (VIT). DS2 ADP also feeds poise
  together with END. END gets points only up to **40**, where DS3 stamina caps at 160.
- **LCK in DS2 → ADP + DEX.** DS3 Luck means bleed/poison build-up and status. In DS2, poison build-up is
  `(3·DEX + ADP)/4`, bleed is `(3·DEX + FTH)/4`, and status resistance is mostly ADP. DEX gets points only
  up to **40**, the first DS2 attack-bonus soft cap.
- **LCK in DSR → RES.** RES needs a home. Pairing each game's weakest stat keeps the value about equal.

### 2.3 Rules, exactly as coded

For game G with baseline `b` (the class row at link time, with its SL `sl0`) and launcher points `d`:

```
n = b
for each native stat i:  n[i] += d[home(G, i)]
DSR:  prim = ceil(d.VIT/2) + ceil(d.ADP/2);  sec = floor(d.VIT/2) + floor(d.ADP/2)
      toRES = min(sec, max(0, 15 - b.RES));  n.RES += toRES;  n.END += prim + sec - toRES
DS2:  toDEX = min(floor(d.LCK/2), max(0, 40 - b.DEX));  n.DEX += toDEX;  n.ADP += d.LCK - toDEX
DS3:  toEND = min(floor(d.ADP/2), max(0, 40 - b.END));  n.END += toEND;  n.VIT += d.ADP - toEND
99 cap: everything above 99 pours, in order, into the first stats below 99:
      DSR END VIT RES STR DEX ATN INT FTH | DS2 VIT VGR END ADP STR DEX ATN INT FTH | DS3 VIT VGR END LCK STR DEX ATN INT FTH
      anything still left is "unplaced" (only near all-99) and gets a warning
SL_G = sl0 + sum(n - b)          (= sl0 + P - unplaced)
```

- On an odd point, the main target gets the extra one (DSR END, DS2 ADP, DS3 VIT).
- **Fill limits count the baseline plus guest points only, never home points.** This is what makes level-ups
  exact: buying a home stat in a game can never move a guest point.
- Points are whole numbers. Nothing is stored as a fraction.

### 2.4 Soul level and the recommended class

`SL_G = baseline SL + P`. The difference between games is fixed by the classes chosen.

| Start class in all three games | DSR SL | DS2 SL | DS3 SL | Launcher level (1 + P) |
|---|---|---|---|---|
| **Deprived (recommended for a new shared character)** | P + 6 | P + 1 | P + 1 | P + 1 |
| Knight | P + 5 | P + 13 | P + 9 | P + 1 |

The SL rules are DS2 `sum − 53` and DS3 `sum − 89`, both checked on Michael's saves and the same for every
class. DSR is `class start SL + sum − class start sum`, so the DSR baseline must store its class.

---

## 3. What changed from the budget draft, and why

1. **No DSR Resistance pin.** The budget draft sent Luck points above RES 30 into DEX, and had to store a
   per-character threshold to keep in-game RES levels. That is extra state, a rule the player cannot see,
   and a second route into DSR DEX. Now Luck maps to RES 1:1. When DSR RES passes 30, the preview says that
   those Luck points add little in DSR. A dedicated Luck build is the only kind that gets there.
2. **A respec keeps guest points when it can.** The draft dropped all of a game's guest points as soon as
   any of them stopped fitting. Now the largest guest stat gives up one point at a time until the respecced
   save can be solved.
3. **Grafts from the effect design:** the Deprived default and the launcher level on DS3's scale (2.4), the
   sync without a snapshot (5.4) and the soft-cap hints (6).

---

## 4. Worked examples

All four start as **Deprived** in all three games and were computed by `StatTranslator` itself. The
derived columns are labelled:

- DS2 HP is the formula confirmed on Michael's save.
- DS2 stamina, load and agility come from the formulas in `stats-ds2.md`. The roll i-frames come from one
  source.
- DSR load = 40 + END and DS3 load = 40 + VIT (formulas from 2 sources each).
- DS3 HP and FP are given only where the wiki tables have that exact row.

### A. Quality melee, launcher level 60

Points: VGR 17, END 10, VIT 2, STR 11, DEX 11, ADP 8 (P = 59).

| Game | SL | Native stats | Derived |
|---|---|---|---|
| DSR | 65 | VIT 28, ATN 11, END 27, STR 22, DEX 22, RES 15, INT 11, FTH 11 | load 67, 1 slot |
| DS2 | 60 | VGR 23, END 16, VIT 8, ATN 6, STR 17, DEX 17, ADP 14, INT 6, FTH 6 | HP 1340, stamina 112, load 50.5, AGL 92 (10-frame roll) |
| DS3 | 60 | VGR 27, ATN 10, END 24, VIT 16, STR 21, DEX 21, INT 10, FTH 10, LCK 10 | HP 1000, load 56, 1 slot |

The 8 ADP points give DS2 ADP 14, which is the 10-frame roll breakpoint at ATN 6. In DS3 they give END +4
and VIT +4. In DSR, together with VIT's 2, they give RES +4 (11 → 15, the fill limit) and END +6.

### B. Pure sorcerer, launcher level 84

Points: VGR 12, END 5, ATN 20, ADP 6, INT 40 (P = 83).

| Game | SL | Native stats | Derived |
|---|---|---|---|
| DSR | 89 | VIT 23, ATN 31, END 19, STR 11, DEX 11, RES 14, INT 51, FTH 11 | load 59, 7 slots |
| DS2 | 84 | VGR 18, END 11, VIT 6, ATN 26, STR 6, DEX 6, ADP 12, INT 46, FTH 6 | HP 1246, stamina 102, load 47.5, AGL 95 (10-frame), 5 slots |
| DS3 | 84 | VGR 22, ATN 30, END 18, VIT 13, STR 10, DEX 10, INT 50, FTH 10, LCK 10 | FP 233, load 53, 5 slots |

INT lands at 46-51 in every game, at or near the catalyst soft cap of 50. DSR gets 7 slots where the others
get 5, because DSR's slot thresholds are lower. That is DSR's own balance.

### C. DS2 adaptability-heavy dex build, launcher level 120

Points: VGR 25, END 15, VIT 10, ATN 4, STR 6, DEX 30, ADP 25, LCK 4 (P = 119).

| Game | SL | Native stats | Derived |
|---|---|---|---|
| DSR | 125 | VIT 36, ATN 15, END 57, STR 17, DEX 41, RES 19, INT 11, FTH 11 | load 97, 3 slots. Hint: END is 17 past the stamina cap, so those points add load only |
| DS2 | 120 | VGR 31, END 21, VIT 16, ATN 10, STR 12, DEX 38, ADP 33, INT 6, FTH 6 | HP 1572, stamina 121, load 62.5, AGL 107 (**13-frame roll**) |
| DS3 | 120 | VGR 35, ATN 14, END 37, VIT 33, STR 16, DEX 40, INT 10, FTH 10, LCK 14 | load 73, 2 slots |

### D. DS3 Luck/bleed build, launcher level 111 (the weak case)

Points: VGR 20, END 10, STR 10, DEX 30, LCK 40 (P = 110).

| Game | SL | Native stats | Derived |
|---|---|---|---|
| DSR | 116 | VIT 31, ATN 11, END 21, STR 21, DEX 41, RES 51, INT 11, FTH 11 | Hint: RES is 21 past its last soft cap |
| DS2 | 111 | VGR 26, END 16, VIT 6, ATN 6, STR 16, DEX 56, ADP 26, INT 6, FTH 6 | HP 1448, AGL 101 (12-frame). DEX is 16 past 40: the fill limit counts guest points only, so DEX's own 30 points push it over |
| DS3 | 111 | VGR 30, ATN 10, END 20, VIT 10, STR 20, DEX 40, INT 10, FTH 10, LCK 50 | load 50 |

A Luck build loses much of its point outside DS3. That is the honest cost of a stat that only DS3 has.

### E. Level-ups and a respec flowing between games (starting from A)

| Step | What happens | Launcher points after | DSR | DS2 | DS3 |
|---|---|---|---|---|---|
| 0 | Build A | VGR 17 END 10 VIT 2 STR 11 DEX 11 ADP 8 (level 60) | SL 65 | SL 60 | SL 60 |
| 1 | Play DS2: VGR +1, ADP +2 | VGR 18, ADP 10 (level 63) | VIT 29, END 29 (both ADP halves go to END, since RES is already at its fill limit), SL 68 | exactly as played, SL 63 | VGR 28, END 25, VIT 17, SL 63 |
| 2 | Play DS3: VIT +2, DEX +1 | VIT 4, DEX 12 (level 66) | END 31, DEX 23, SL 71 | VIT 10, DEX 18, SL 66 | exactly as played, SL 66 |
| 3a | DS3 Rosaria: all 12 DEX points into STR | STR 23, DEX 0, ADP kept at 10 | changes too (the preview is shown first) | changes too | exactly as respecced |
| 3b | Instead, DS3 Rosaria: all VIT above 10 into VGR | VGR 27, END 15, VIT 0, ADP 0 | VIT 38, RES 11 | VGR 33, ADP 6, AGL 86 | exactly as respecced |

In 3b, DS3 VIT 10 leaves no room for ADP's VIT half, so ADP's points move to their home stats (VGR, END)
and DS2 loses its agility. That is correct for a respec, but the preview must make it obvious (open
question 4).

### F. Michael's real saves (read-only, through the repo's save readers)

| Save slot | Class and SL | Import result | Re-write identical? |
|---|---|---|---|
| DS3 slot 1 "MWP" | Warrior, SL 17 | VGR 4, STR 4, DEX 1, LCK 1 (P = 10) | yes |
| DS3 slots 0 and 2 "MP" | Knight, SL 9 (unlevelled) | P = 0 | yes |
| DS2 slot 1 "MIKE" | Swordsman, SL 12 (unlevelled) | P = 0 | yes |
| DS2 slot 3 "test" | Sorcerer, SL 11 (unlevelled) | P = 0 | yes |
| DS2 slot 2 "ACHILLES" | all 99, SL 838 (edited with `--max-stats`) | imports under any DS2 class (P = 824-837), so the class has to be chosen by hand | yes |
| DS2 slot 4 | all 1, SL 1 | no class fits, so the launcher refuses to link it | n/a |

The budget draft's three examples (Knight / Sorcerer / Hunter-Swordsman-Mercenary) come out of the code
identical to its tables, natives and SLs alike. They serve as regression vectors.

---

## 5. Reading a save back after the game exits

The launcher keeps, per game: the **baseline** (class row and SL) and the **snapshot `W`** it wrote before
launch. It reads `R` after exit.

1. **Refuse** when:
   - the SL does not add up (`R.SL ≠ baseline SL + sum(R − baseline)`);
   - the SL went down;
   - a stat is below the baseline or outside 1-99.

   The launcher keeps its points and shows why.
2. **Unchanged** (`R = W`): nothing happens.
3. **Level-up** (no stat went down): each gained native point is added to its home launcher stat. Every
   other game gains exactly the same number of points and never loses any.
4. **Respec** (a stat went down at the same SL: DS2 Soul Vessel, DS3 Rosaria). The launcher keeps that
   game's guest points, giving up one at a time if they no longer fit, and solves each home stat as
   `R − baseline − guest share`. This changes the other two games too, so the UI must preview all three
   before saving. DSR has no respec, so a DSR decrease is flagged as an outside edit.
5. **Self-verify:** before accepting, the launcher converts the new points for that game, and the result
   must equal `R` exactly. Otherwise it refuses.
6. **No snapshot** (the save was played outside the launcher): use the stats the launcher would write now
   as `W`, and warn.
7. **First link** of an already-levelled character: points = `R − class row`, credited to the home stats
   (`StatTranslator.Import`). Linking a second game later: that game should be at its class row. If both
   sides are already levelled, Michael has to pick which one wins (open question 3).

---

## 6. Weaknesses that remain (honest list)

| # | Weakness | Mitigation |
|---|---|---|
| 1 | A point costs the same everywhere but is not worth the same. DS2 VGR gives about 20 HP per point in the middle band, DS3 about 29; DS2 END gives 1 stamina past 20, DS3 about 2. | None, by design: it keeps each game's own balance and keeps SL legal. |
| 2 | DSR END inflates on VIT- or ADP-heavy builds (C: END 57). | Points past 40 still add load. Preview hint. |
| 3 | Fill limits ignore home points, so a stat can overshoot a soft cap (D: DS2 DEX 56). | Needed for exact round trips. Preview hint. |
| 4 | Luck builds lose their identity outside DS3 (D: DSR RES 51). | Preview hint. Open question 2. |
| 5 | VIT and ADP do the same thing in DSR and nearly the same in DS3. | The choice between them is a DS2 choice (agility). The UI should say so. |
| 6 | A respec in one game respecs all three, and can move guest points (E 3b). | Preview required. |
| 7 | The overflow chains above 99 are arbitrary. | They only matter far above SL 600. |
| 8 | SL differs by the class offset (+5 in DSR for Deprived). | Use Deprived. |
| 9 | Data quality: the DSR class table (2 wikis) and the DS2 and DS3 class tables (1 wiki each, partly checked on a save) are used directly. The fill limits 15 / 40 / 40 rest on wiki soft caps. | The code is constants only. If param reads move a soft cap, change one number, and existing characters still re-write consistently. |

---

## 7. Proof of round-trip stability

`StatTranslator.RunRandomSelfCheck(builds, seed)` builds random characters with random classes in each game.
It covers five shapes: early game, mid game, anything, two maxed stats, and near all-99 (which exercises
the overflow chain). For each it checks:

1. In every game, native points minus baseline equal launcher points, and SL = baseline SL + P.
2. Syncing an untouched save changes nothing.
3. Every single in-game level-up of every stat below 99 is credited and re-writes exactly. The total rises
   by 1, a re-sync is a no-op, and both other games gain exactly one point and lose none.
4. A random multi-stat level-up session gets the same checks.
5. A random same-SL respec (DS2 and DS3) is accepted and re-writes exactly, the level is unchanged, and
   re-syncing is a no-op.
6. A random natively levelled character imports and re-writes exactly.
7. One more launcher point in any stat never lowers a native stat, and adds exactly one native point.
8. Six-session play sequences in random games never drift and never lower another game.
9. Every class row in the tables matches its game's SL rule.

**Result (final code):** 5 seeds × 40,000 builds = 200,000 builds, 56.7 million checks, 319,987 respecs,
**0 failures**.

**Does the check catch bugs?** One deliberate bug was planted: the DSR fill limit was made to count home
points. In 500 builds the check reported 199 failures.

---

## 8. Implementation notes

- **API** (`DSCollection.Core.Stats`, pure functions, no I/O):
  - `ToNative(game, points, baseline)` returns a `NativeBuild` with stats in the readers' `StatNames`
    order, `SoulLevel`, `UnplacedPoints` and `Warnings`. `Named` gives `GameCharacter.Stats` pairs.
  - `ReadBack(game, current, baseline, written, read, readSL)` returns a `SyncResult`: `Unchanged`,
    `LevelUp`, `Respec` or `Refused`, with the new points and warnings.
  - `Import(...)`, `SoulLevel(...)`, `SoulLevelFromStats(...)`, `HomeOf(...)`, `GuestStats(...)`,
    `StatsOf(GameCharacter)`.
  - `CheckRoundTrip(...)` and `RunRandomSelfCheck(...)` run the self-check.
  - `StatClassTables.Baseline(game, class)` and `Deprived(game)` give the class rows.
- **`GameCharacter` is unchanged.** The master state belongs in a new launcher type, which this task does
  not own. It holds `LauncherPoints` and, per game, a `NativeBaseline` (class, stats, SL) and the last
  written snapshot.
- **DS2 writer:** the save stores `VGR END VIT ATN STR DEX INT FTH ADP` (found on the real save). The
  translator works in menu order by name, so the writer must map names to save indices.
- **Derived values** next to the attributes in a save (max HP, stamina, FP and so on) are not computed
  here. The writer must recompute them or leave them for the game to fix, with a warning.
- **Warnings the translator attaches:** the design warning on every build; the DSR data warning; the
  soft-cap hints; overflow and unplaced points; a refusal reason; a respec notice; a missing snapshot.

---

## 9. Open questions for Michael

1. **Deprived by default?** Making every new shared character Deprived in all three games keeps DS2 and DS3
   SL equal to the launcher level. Existing slots (your DS2 Swordsman, DS3 Knight and Warrior) still work
   with their own class rows.
2. **Luck in DSR:** keep Luck → Resistance 1:1 (simple, as now)? Or bring back the draft's redirect of Luck
   above RES 30 into DEX, which needs one stored number per character?
3. **Both sides already levelled when linking:** which game should win by default, the most recently
   played one or the highest SL?
4. **Respec preview:** should a respec that removes guest points (example E 3b) need an extra
   confirmation?
5. **Soul costs:** each game charges souls by its own SL and cost curve, so a launcher point is cheaper in
   some games than in others. With Deprived, DSR is about 5 levels more expensive than DS2 and DS3. Accept
   that, or charge a fixed soul price per launcher point?
6. **Fill limits:** keep RES 15 / END 40 / DEX 40, or raise DSR RES to 20 so DSR END inflates less
   (weakness 2)?

## Sources

- Designs judged: `docs/research/stat-design-budget.md`, `docs/research/stat-design-effect.md`.
- Class tables, SL rules, soft caps and formulas: `docs/research/stats-dsr.md`, `stats-ds2.md` and
  `stats-ds3.md`, with the sources each one cites (wikidot, Fextralife, Fandom, wiki.gg, and checks on
  Michael's saves).
