# Milestone 1: reading every save

Date: 2026-10-29. Tool: `dsc show <save.sl2> --max-items 5` (build from this commit). Saves: the copies in `data/saves/` (gitignored, never written; their SHA-256 values were the same before and after every run):

| File | Game | Whose | SHA-256 (first 16 hex) |
|---|---|---|---|
| `DRAKS0005.sl2` | DSR | Michael's own save, copied from `C:\Users\player\OneDrive\Documents\NBGI\DARK SOULS REMASTERED\12345678\` on 2026-10-29 16:07 | `48b28c5caabaac3e` |
| `DS2SOFS0000.sl2` | DS2 SotFS | Michael's | `8a8ad45d6164fd9c` |
| `DS30000.sl2` | DS3 | Michael's | `0eb0694d8d04ec06` |
| `BonfireCollection.sl2` | DS3 (his DS2-in-DS3 mod) | Michael's | `87828fcda7f2fd77` |

Milestone 2 (writing saves, the `dsc import` / `write` / `migrate` commands and what needs an in-game check) is in [`milestone2-results.md`](milestone2-results.md). `dsc show`, used for everything below, is still read-only.

**This was the first time the DSR reader read Michael's DSR save.** The DSR review checked the reader on a third-party save instead (DSRSave's sample, one SL 4 Warrior). Michael's save has 5 characters, up to SL 25 and 6 hours of play. Its findings are in "DSR on Michael's save" below.

## Status per game

"Verified" means checked against one of Michael's real saves, by a diff, by a class page or by an independent second decoder, as recorded in `docs/research/save-*.md`. "Consistent" means the value passes every internal check on a real save (sums, copies, cross-references) but nobody has compared it with the in-game screen. "Unverified" means it comes from sources only, or from one source, and the reader labels it in `Warnings`.

| Field | DSR | DS2 SotFS | DS3 |
|---|---|---|---|
| Container, key, game detection | verified (11 entries, every MD5 and length prefix; Michael's save and a third-party save) | verified (second decoder, 23 entries) | verified (both of Michael's files) |
| Name | consistent (two copies match; menu record matches) | verified | verified |
| Starting class | consistent (class byte fits SL = class start + points on all 5 characters) | verified for Swordsman/Sorcerer/Knight; other ids from sl2-analyzer | verified (Knight, Warrior) |
| Stats and SL | consistent (SL formula holds on all 5 characters; the levelled ones were not compared with the game screen) | verified (order and SL = sum - 53) | verified (SL = sum - 89, class rows) |
| Souls | consistent | verified | verified |
| Soul memory | n/a (DS1 has none) | verified | verified (slot = load screen) |
| Deaths | consistent, not confirmed: 18 / 0 / 8 / 55 / 0, the first non-zero values read by this code. Needs a die-once diff | unverified (one source, sl2-analyzer) | unverified candidate (inferred from 7 slots; no tool reads it) |
| Play time | consistent (menu record matched name and SL) | consistent (summary +0x78) | verified (slot and load screen agree) |
| NG+ | 0 where both sources agree; **not reported for slot 3** (the sources disagree: 255 vs 0) | 0 verified; above 0 unverified | 0 verified; above 0 unverified |
| Equipped weapons/armor | consistent (every index points at a matching inventory record) | verified (hand order, armor ids) | verified (weapon-swap differential, sl2-analyzer) |
| Equipped rings | consistent (Havel's, Red/Blue Tearstone are in the inventory) | verified | verified (Life Ring) |
| Attuned spells | not located (always empty) | 14-entry array, length unverified | layout from er-save-manager, unverified (none in Michael's saves) |
| Inventory | consistent (fixed array; key items present) | verified (record layout, upgrade byte) | verified (gaitem walk, index check) |
| Storage box | not located | not located | layout from sources, unverified (Michael's boxes are empty) |
| Item names | Smithbox DS1R row names; Estus 200/201 names look swapped (see below) | Smithbox DS2S; about 100 cut or junk ids have no name | Smithbox DS3; mod rows from `data/ref/ds2-*-rows.tsv` |
| Bosses | 26 of 26 flags read; flag rule from 2 sources; region found per save. Consistent with the items held (see below) | only 6 of 41 detectable (sl2-analyzer bytes, single source, all 0 on Michael's saves) | 25 of 25 read; bit layout verified for blocks 0/3/18 (Iudex Gundyr set, Vordt clear) |
| Launcher stats (StatTranslator) | import + write-back round trip exact on all 5 | exact on 3 of 4; slot 4 refused (edited: all stats 1) | exact on all 6 |

## DSR on Michael's save

- **Stats and class.** The reader checks SL = class start SL + (attribute sum - class start sum), using the wiki class table. No character got a warning. Example: Plato is a Knight, VIT 14 to 17, STR 11 to 16, DEX 11 to 12, so +9 levels from SL 5 gives SL 14, which matches.
- **Bosses agree with the items.**
  - MIKEBTC: Moonlight Butterfly, Bell Gargoyles and Pinwheel are set. He holds the Soul of the Moonlight Butterfly and the Rite of Kindling, which Pinwheel drops.
  - Plato (both slots): Asylum Demon and Taurus Demon are set. Both hold the Big Pilgrim's Key, which the Asylum Demon drops.
  - The two characters with under 2 minutes of play (Achilles, HAVAL) have no boss flags set.
  - These are the first real saves on which this code read set 8-digit boss flags (Taurus Demon 11010901, Moonlight Butterfly 11200900) and set low flags other than 16 (Bell Gargoyles 3, Pinwheel 6).
- **The world block moves on every character.** It is at +0x1F1B0 to +0x1F1F0, not at the fixed +0x1F2DC. The reader's search found it each time.
- **NG+ sources disagree on slot 3.** On slot 3 (Plato, Wanderer, 1 h), alfizari's fixed byte reads 255 and DSRSave's pattern1 - 0xBC0 reads 0. The reader reports nothing, as designed. A 1-hour character is almost certainly in NG, so this points to DSRSave's anchor-relative spot being the right one. That is unverified until someone reads an NG+ character.
- **Estus names.** Smithbox names goods 201 "Estus Flask - Drained". But MIKEBTC holds 201 x5 and Plato (Wanderer) holds 201 x3, while the other Plato holds 200 x1. That fits 201 = the flask with charges and 200 = empty (the DS3 rule: odd holds charges). It supports the DSR review's suspicion that the 200/201 names are swapped in the row-name data. Unverified; `data/ref` was not changed.
- **Stale wording.** Every DSR character still carries the 8 "not verified on Michael's saves" layout warnings, and the first one asks him for a DRAKS0005.sl2. That wording is now out of date, but nobody has compared these values with the game's own screens yet, so `DsrSaveLayout.VerifiedAgainstRealSave` stays false. A 2-minute check closes it: open MIKEBTC in game and compare SL 25, the stats, souls 0, Battle Axe +3, Havel's Ring + Blue Tearstone Ring, and deaths 55 if a mod or overlay shows them.

## Output

Inventories are cut to 5 items per category (`--max-items 5`). Within a file, a warning or translator note that already appeared for an earlier slot is replaced by one "(N ... omitted)" line. Everything else is the tool's output, unchanged. `--json` gives the full, untrimmed data.

### DSR: `data/saves/DRAKS0005.sl2`

```text
File:       data/saves/DRAKS0005.sl2
Game:       Dark Souls Remastered
Detected:   decrypts with the DSR key (file name agrees)
Container:  OK (every entry's MD5 and length prefix check out)
Characters: 5   (Read-only: dsc opens saves with FileAccess.Read and never writes them.)

== Slot 1: Plato =======================================================
Class       Knight   [class byte +0x11E (id 1)]
Level       SL 14   Souls 1657
Deaths      18   Play time 2:36:06   NG+ 0
Stats       VIT 17  ATN 10  END 10  STR 16  DEX 12  RES 10  INT 9  FTH 11
Launcher    level 10 (imported from the Knight class row)
  points    VGR 3  END 0  VIT 0  ATN 0  STR 5  DEX 1  ADP 0  INT 0  FTH 0  LCK 0
  -> DSR  SL 14  VIT 17  ATN 10  END 10  STR 16  DEX 12  RES 10  INT 9  FTH 11   [Knight (this save's class), same as the save]
  -> DS2  SL 10  VGR 9  END 6  VIT 6  ATN 6  STR 11  DEX 7  ADP 6  INT 6  FTH 6   [Deprived (default for a new link)]
  -> DS3  SL 10  VGR 13  ATN 10  END 10  VIT 10  STR 15  DEX 11  INT 10  FTH 10  LCK 10   [Deprived (default for a new link)]
  ~ Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.
  ~ DSR class table and soft caps are wiki values; not verified against a DSR save or params.
Equipped
  R1       Drake Sword  [211000]
  L1       Dragon Crest Shield  [1457000]
  Head     Brigand Hood  [50000]
  Hands    Leather Gloves  [242000]
  Legs     Leather Boots  [243000]
  Ring 1   Havel's Ring  [100]
  Ring 2   Red Tearstone Ring  [101]
Inventory   78 entries
  Weapon (23)
    Straight Sword Hilt  [212000]
    Tower Kite Shield  [1452000]
    Broadsword  [202000]
    Short Bow  [1200000]
    Shortsword  [200000]
    ... 18 more
  Armor (25)
    Knight Helm  [390000]
    Knight Armor  [391000]
    Knight Gauntlets  [392000]
    Knight Leggings  [393000]
    Hollow Warrior Waistcloth  [523000]
    ... 20 more
  Ring (3)
    Blue Tearstone Ring  [147]
    Havel's Ring  [100]
    Red Tearstone Ring  [101]
  Ammo (2)
    Standard Arrow  [2000000] x108
    Feather Arrow  [2002000] x16
  Goods (25)
    Master Key  [2100]
    Dungeon Cell Key  [2010]
    Undead Asylum F2 East Key  [2012]
    Big Pilgrim's Key  [2011]
    Residence Key  [2021]
    ... 20 more
Bosses      2 defeated   (26 of 26 bosses detectable)
  + Asylum Demon (Northern Undead Asylum)
  + Taurus Demon (Undead Burg)
  ~ event flags from data/bosses/dsr.tsv (2 sources agree); the flag region is located per save (see warnings)
Warnings    10
  ! DSR layout not verified on Michael's saves: offsets come from open-source editors and were checked on ONE real third-party save (DSRSave's sample, an early-game Warrior); see docs/research/save-dsr.md. Michael: provide a DRAKS0005.sl2 to verify.
  ! Name/stats/SL/souls/humanity/class/gender: character entry +0x90 (VIT) .. +0x11E (class); 4 sources agree and the real third-party save reads a consistent Warrior; not checked on Michael's saves.
  ! NewGamePlus: alfizari's fixed spot (anchor + 0x1E3A7) and DSRSave's pattern1 - 0xBC0 are both read and must agree; both read 0 on the one real save (an NG character), so a non-zero NG+ has never been checked.
  ! Deaths: u32 found by searching for [deaths][FFFFFFFF][..][2048] (sl2-analyzer's struct; it moves between saves). Located on the real third-party save (value 0); a non-zero count has never been checked.
  ! PlayTime: menu entry USER_DATA010 record +40, record stride 400; matched name/SL/occupancy on the real third-party save; not checked on Michael's saves.
  ! Inventory: fixed 2048-record array at +0x360 (key items at 0-63, Fists at 64); checked on the real third-party save; not on Michael's saves.
  ! Equipped: item-id array at +0x304 with index array at +0x298 (DSRSave); indices matched the inventory on the real third-party save (weapons and armor only; rings were empty there). Attuned spells are not located: Equipped.Spells is always empty.
  ! BossesDefeated: event-flag region = deaths + 0x11 (searched per save) with DSR-Gadget's addressing. On the real third-party save only Asylum Demon (flag 16) is set, consistent with its items; 8-digit boss flags were never seen set on a real save here.
  ! world block: world block at +0x1F1D4, not sl2-analyzer's fixed +0x1F2DC (it moves between saves)
  ! Item storage (Bottomless Box) is not located; InStorage is never set.

== Slot 2: Achilles ====================================================
Class       Warrior   [class byte +0x11E (id 0)]
Level       SL 4   Souls 60
Deaths      0   Play time 0:01:35   NG+ 0
Stats       VIT 11  ATN 8  END 12  STR 13  DEX 13  RES 11  INT 9  FTH 9
Launcher    level 1 (imported from the Warrior class row)
  points    VGR 0  END 0  VIT 0  ATN 0  STR 0  DEX 0  ADP 0  INT 0  FTH 0  LCK 0
  -> DSR  SL 4   VIT 11  ATN 8  END 12  STR 13  DEX 13  RES 11  INT 9  FTH 9   [Warrior (this save's class), same as the save]
  -> DS2  SL 1   VGR 6  END 6  VIT 6  ATN 6  STR 6  DEX 6  ADP 6  INT 6  FTH 6   [Deprived (default for a new link)]
  -> DS3  SL 1   VGR 10  ATN 10  END 10  VIT 10  STR 10  DEX 10  INT 10  FTH 10  LCK 10   [Deprived (default for a new link)]
Equipped
  R1       Straight Sword Hilt  [212000]
  Chest    Hard Leather Armor  [211000]
  Hands    Hard Leather Gauntlets  [212000]
  Legs     Hard Leather Boots  [213000]
Inventory   9 entries
  Weapon (1)
    Straight Sword Hilt  [212000]
  Armor (4)
    Standard Helm  [210000]
    Hard Leather Armor  [211000]
    Hard Leather Gauntlets  [212000]
    Hard Leather Boots  [213000]
  Goods (4)
    Master Key  [2100]
    Dungeon Cell Key  [2010]
    Black Separation Crystal  [103]
    Darksign  [117]
Bosses      0 defeated   (26 of 26 bosses detectable)
Warnings    10
  ! world block: world block at +0x1F1B0, not sl2-analyzer's fixed +0x1F2DC (it moves between saves)

  (12 warning/note line(s) identical to an earlier slot of this file omitted)
== Slot 3: Plato =======================================================
Class       Wanderer   [class byte +0x11E (id 2)]
Level       SL 12   Souls 796
Deaths      8   Play time 1:02:07   NG+ unknown
Stats       VIT 16  ATN 11  END 12  STR 11  DEX 14  RES 12  INT 11  FTH 8
Launcher    level 10 (imported from the Wanderer class row)
  points    VGR 6  END 2  VIT 0  ATN 0  STR 1  DEX 0  ADP 0  INT 0  FTH 0  LCK 0
  -> DSR  SL 12  VIT 16  ATN 11  END 12  STR 11  DEX 14  RES 12  INT 11  FTH 8   [Wanderer (this save's class), same as the save]
  -> DS2  SL 10  VGR 12  END 8  VIT 6  ATN 6  STR 7  DEX 6  ADP 6  INT 6  FTH 6   [Deprived (default for a new link)]
  -> DS3  SL 10  VGR 16  ATN 10  END 12  VIT 10  STR 11  DEX 10  INT 10  FTH 10  LCK 10   [Deprived (default for a new link)]
Equipped
  R1       Scimitar  [400000]
  R2       Short Bow  [1200000]
  L1       Leather Shield  [1408000]
  Head     Wanderer Hood  [360000]
  Chest    Wanderer Coat  [361000]
  Hands    Wanderer Manchette  [362000]
  Legs     Wanderer Boots  [363000]
Inventory   30 entries
  Weapon (9)
    Straight Sword Hilt  [212000]
    Leather Shield  [1408000]
    Scimitar  [400000]
    Battle Axe  [701000]
    Demon's Greataxe  [751000]
    ... 4 more
  Armor (6)
    Wanderer Hood  [360000]
    Wanderer Coat  [361000]
    Wanderer Manchette  [362000]
    Wanderer Boots  [363000]
    Hollow Soldier Helm  [480000]
    ... 1 more
  Ammo (1)
    Standard Arrow  [2000000] x118
  Goods (14)
    Master Key  [2100]
    Dungeon Cell Key  [2010]
    Undead Asylum F2 East Key  [2012]
    Big Pilgrim's Key  [2011]
    Black Separation Crystal  [103]
    ... 9 more
Bosses      2 defeated   (26 of 26 bosses detectable)
  + Asylum Demon (Northern Undead Asylum)
  + Taurus Demon (Undead Burg)
Warnings    11
  ! world block: world block at +0x1F1C0, not sl2-analyzer's fixed +0x1F2DC (it moves between saves)
  ! NG+ not reported: alfizari's byte +0x1E5AE reads 255 but DSRSave's pattern1 - 0xBC0 (+0x1E5BE) reads 0; the sources disagree (open question)

  (12 warning/note line(s) identical to an earlier slot of this file omitted)
== Slot 4: MIKEBTC =====================================================
Class       Warrior   [class byte +0x11E (id 0)]
Level       SL 25   Souls 0
Deaths      55   Play time 6:14:08   NG+ 0
Stats       VIT 21  ATN 8  END 13  STR 20  DEX 16  RES 11  INT 9  FTH 9
Launcher    level 22 (imported from the Warrior class row)
  points    VGR 10  END 1  VIT 0  ATN 0  STR 7  DEX 3  ADP 0  INT 0  FTH 0  LCK 0
  -> DSR  SL 25  VIT 21  ATN 8  END 13  STR 20  DEX 16  RES 11  INT 9  FTH 9   [Warrior (this save's class), same as the save]
  -> DS2  SL 22  VGR 16  END 7  VIT 6  ATN 6  STR 13  DEX 9  ADP 6  INT 6  FTH 6   [Deprived (default for a new link)]
  -> DS3  SL 22  VGR 20  ATN 10  END 11  VIT 10  STR 17  DEX 13  INT 10  FTH 10  LCK 10   [Deprived (default for a new link)]
Equipped
  R1       Battle Axe +3  [701000]
  L1       Dragon Crest Shield  [1457000]
  Head     Mask of the Mother  [600000]
  Hands    Leather Gloves  [242000]
  Legs     Leather Boots  [243000]
  Ring 1   Havel's Ring  [100]
  Ring 2   Blue Tearstone Ring  [147]
Inventory   68 entries
  Weapon (18)
    Straight Sword Hilt  [212000]
    Heater Shield  [1450000]
    Longsword  [201000]
    Wooden Shield  [1401000]
    Knight Shield  [1451000]
    ... 13 more
  Armor (16)
    Standard Helm  [210000]
    Hard Leather Armor  [211000]
    Hard Leather Gauntlets  [212000]
    Hard Leather Boots  [213000]
    Hollow Warrior Helm  [520000]
    ... 11 more
  Ring (4)
    Ring of Sacrifice  [126]
    Blue Tearstone Ring  [147]
    Havel's Ring  [100]
    Darkmoon Seance Ring  [149]
  Ammo (1)
    Feather Arrow  [2002000] x16
  Goods (29)
    Master Key  [2100]
    Dungeon Cell Key  [2010]
    Undead Asylum F2 East Key  [2012]
    Big Pilgrim's Key  [2011]
    Mystery Key  [2017]
    ... 24 more
Bosses      5 defeated   (26 of 26 bosses detectable)
  + Asylum Demon (Northern Undead Asylum)
  + Taurus Demon (Undead Burg)
  + Bell Gargoyles (Undead Parish)
  + Moonlight Butterfly (Darkroot Garden)
  + Pinwheel (The Catacombs)
Warnings    10
  ! world block: world block at +0x1F1F0, not sl2-analyzer's fixed +0x1F2DC (it moves between saves)

  (12 warning/note line(s) identical to an earlier slot of this file omitted)
== Slot 5: HAVAL =======================================================
Class       Warrior   [class byte +0x11E (id 0)]
Level       SL 4   Souls 0
Deaths      0   Play time 0:00:11   NG+ 0
Stats       VIT 11  ATN 8  END 12  STR 13  DEX 13  RES 11  INT 9  FTH 9
Launcher    level 1 (imported from the Warrior class row)
  points    VGR 0  END 0  VIT 0  ATN 0  STR 0  DEX 0  ADP 0  INT 0  FTH 0  LCK 0
  -> DSR  SL 4   VIT 11  ATN 8  END 12  STR 13  DEX 13  RES 11  INT 9  FTH 9   [Warrior (this save's class), same as the save]
  -> DS2  SL 1   VGR 6  END 6  VIT 6  ATN 6  STR 6  DEX 6  ADP 6  INT 6  FTH 6   [Deprived (default for a new link)]
  -> DS3  SL 1   VGR 10  ATN 10  END 10  VIT 10  STR 10  DEX 10  INT 10  FTH 10  LCK 10   [Deprived (default for a new link)]
Equipped
  R1       Straight Sword Hilt  [212000]
  Head     Standard Helm  [210000]
  Chest    Hard Leather Armor  [211000]
  Hands    Hard Leather Gauntlets  [212000]
  Legs     Hard Leather Boots  [213000]
Inventory   8 entries
  Weapon (1)
    Straight Sword Hilt  [212000]
  Armor (4)
    Standard Helm  [210000]
    Hard Leather Armor  [211000]
    Hard Leather Gauntlets  [212000]
    Hard Leather Boots  [213000]
  Goods (3)
    Master Key  [2100]
    Black Separation Crystal  [103]
    Darksign  [117]
Bosses      0 defeated   (26 of 26 bosses detectable)
Warnings    10
  (13 warning/note line(s) identical to an earlier slot of this file omitted)
```

### DS2 SotFS: `data/saves/DS2SOFS0000.sl2`

```text
File:       data/saves/DS2SOFS0000.sl2
Game:       Dark Souls II: Scholar of the First Sin
Detected:   decrypts with the DS2 key (file name agrees)
Container:  OK (every entry's MD5 and length prefix check out)
Characters: 4   (Read-only: dsc opens saves with FileAccess.Read and never writes them.)

== Slot 1: MIKE ========================================================
Class       Swordsman   [class byte +0x404 (id 9)]
Level       SL 12   Souls 5274   Soul memory 5274
Deaths      2   Play time 0:21:37   NG+ 0
Stats       VGR 4  END 8  VIT 4  ATN 6  STR 9  DEX 16  ADP 6  INT 7  FTH 5
Launcher    level 1 (imported from the Swordsman class row)
  points    VGR 0  END 0  VIT 0  ATN 0  STR 0  DEX 0  ADP 0  INT 0  FTH 0  LCK 0
  -> DSR  SL 6   VIT 11  ATN 11  END 11  STR 11  DEX 11  RES 11  INT 11  FTH 11   [Deprived (default for a new link)]
  -> DS2  SL 12  VGR 4  END 8  VIT 4  ATN 6  STR 9  DEX 16  ADP 6  INT 7  FTH 5   [Swordsman (this save's class), same as the save]
  -> DS3  SL 1   VGR 10  ATN 10  END 10  VIT 10  STR 10  DEX 10  INT 10  FTH 10  LCK 10   [Deprived (default for a new link)]
  ~ Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.
  ~ DSR class table and soft caps are wiki values; not verified against a DSR save or params.
Equipped
  R1       Scimitar +1  [1650000]
  R2       Blacksmith's Hammer  [2520000]
  L1       Shortsword +1  [1210000]
  Head     Tseldora Cap  [22460100]
  Chest    Tseldora Robe  [22460101]
  Hands    Tseldora Manchettes  [22460102]
  Legs     Tseldora Trousers  [22460103]
  Ring 1   Life Ring  [40010000]
  Ring 2   Ring of Steel Protection  [40050000]
Inventory   35 entries
  Weapon (4)
    Shortsword +1  [1210000]
    Scimitar +1  [1650000]
    Bluemoon Greatsword  [1870000]
    Blacksmith's Hammer  [2520000]
  Armor (12)
    Imported Hood  [21100100]
    Imported Tunic  [21100101]
    Imported Manchettes  [21100102]
    Imported Trousers  [21100103]
    Wanderer Hood  [21030100]
    ... 7 more
  Ring (2)
    Life Ring  [40010000]
    Ring of Steel Protection  [40050000]
  Goods (9)
    Darksign  [60360000]
    Black Separation Crystal  [62160000]
    Bone of Order  [62020000]
    Gold Pine Resin  [60250000]
    Lifegem  [60010000] x10
    ... 4 more
  Other (8)
    "Point" Gesture  [63000000]
    "I won't bite" Gesture  [63001000]
    "Bow" Gesture  [63003000]
    "Wave" Gesture  [63006000]
    "Pumped up" Gesture  [63007000]
    ... 3 more
Bosses      0 defeated   (6 of 41 bosses detectable)
  ~ only 6 of 41 DS2 bosses are detectable (world-entry bytes from sl2-analyzer, single source); an empty list does not mean no boss is dead
Warnings    3
  ! Deaths: u32 at character +0x6C, from one source (sl2-analyzer's 201->202 differential); not yet confirmed by diffing one of Michael's saves.
  ! BossesDefeated: only 6 of 41 DS2 bosses are detectable (world-entry bytes from sl2-analyzer, single source, unverified on Michael's saves); an empty list does not mean no boss is dead. DS2 boss event flags are not located.
  ! Item storage (Bottomless Box) is not located in the save; InStorage is never set.

== Slot 2: ACHILLES ====================================================
Class       Warrior   [class byte +0x404 (id 1)]
Level       SL 838   Souls 100000719   Soul memory 100001009
Deaths      1   Play time 0:32:21   NG+ 0
Stats       VGR 99  END 99  VIT 99  ATN 99  STR 99  DEX 99  ADP 99  INT 99  FTH 99
Launcher    level 827 (imported from the Warrior class row)
  points    VGR 92  END 93  VIT 93  ATN 94  STR 84  DEX 88  ADP 94  INT 94  FTH 94  LCK 0
  -> DSR  SL 710 VIT 99  ATN 99  END 99  STR 99  DEX 99  RES 99  INT 99  FTH 99   [Deprived (default for a new link), 122 unplaced]
  -> DS2  SL 838 VGR 99  END 99  VIT 99  ATN 99  STR 99  DEX 99  ADP 99  INT 99  FTH 99   [Warrior (this save's class), same as the save]
  -> DS3  SL 802 VGR 99  ATN 99  END 99  VIT 99  STR 99  DEX 99  INT 99  FTH 99  LCK 99   [Deprived (default for a new link), 25 unplaced]
  ~ 88 Dsr point(s) past 99 moved down the overflow chain (END, VIT, RES, STR, DEX, ATN, INT, FTH).
  ~ 122 point(s) could not be placed in Dsr (all stats at 99); its SL is 122 below the launcher's.
  ~ DSR END 99 is past the stamina cap (40); launcher VIT/ADP points there add equip load only.
  ~ DSR RES 99 is past its last soft cap (30); launcher LCK points there add little in DSR.
  ~ 95 Ds3 point(s) past 99 moved down the overflow chain (VIT, VGR, END, LCK, STR, DEX, ATN, INT, FTH).
  ~ 25 point(s) could not be placed in Ds3 (all stats at 99); its SL is 25 below the launcher's.
  ~ DS3 END 99 is past the stamina cap (40) partly from launcher ADP points.
Equipped
  R1       Demon's Great Hammer  [2710000]
  L1       Iron Parma  [11020000]
  Head     Standard Helm  [27440100]
  Chest    Hard Leather Armor  [27440101]
  Hands    Hard Leather Gauntlets  [27440102]
  Legs     Hard Leather Boots  [27440103]
Inventory   31 entries
  Weapon (4)
    Iron Parma  [11020000]
    Broken Straight Sword  [1200000]
    <no name, id 7204000>
    Demon's Great Hammer  [2710000]
  Armor (8)
    Imported Hood  [21100100]
    Imported Tunic  [21100101]
    Imported Manchettes  [21100102]
    Imported Trousers  [21100103]
    Standard Helm  [27440100]
    ... 3 more
  Ring (1)
    Life Ring  [40010000]
  Goods (10)
    Darksign  [60360000]
    Black Separation Crystal  [62160000]
    Bone of Order  [62020000]
    Lifegem  [60010000] x9
    Rusted Coin  [60320000]
    ... 5 more
  Other (8)
    "Point" Gesture  [63000000]
    "I won't bite" Gesture  [63001000]
    "Bow" Gesture  [63003000]
    "Wave" Gesture  [63006000]
    "Pumped up" Gesture  [63007000]
    ... 3 more
Bosses      0 defeated   (6 of 41 bosses detectable)
Warnings    4
  ! item ids with no name in the DS2S row names (modded or cut items?): 7204000, 60357000, 60358000

  (6 warning/note line(s) identical to an earlier slot of this file omitted)
== Slot 3: test ========================================================
Class       Sorcerer   [class byte +0x404 (id 7)]
Level       SL 11   Souls 300   Soul memory 300
Deaths      0   Play time 0:10:55   NG+ 0
Stats       VGR 5  END 6  VIT 5  ATN 12  STR 3  DEX 7  ADP 8  INT 14  FTH 4
Launcher    level 1 (imported from the Sorcerer class row)
  points    VGR 0  END 0  VIT 0  ATN 0  STR 0  DEX 0  ADP 0  INT 0  FTH 0  LCK 0
  -> DSR  SL 6   VIT 11  ATN 11  END 11  STR 11  DEX 11  RES 11  INT 11  FTH 11   [Deprived (default for a new link)]
  -> DS2  SL 11  VGR 5  END 6  VIT 5  ATN 12  STR 3  DEX 7  ADP 8  INT 14  FTH 4   [Sorcerer (this save's class), same as the save]
  -> DS3  SL 1   VGR 10  ATN 10  END 10  VIT 10  STR 10  DEX 10  INT 10  FTH 10  LCK 10   [Deprived (default for a new link)]
Equipped
  R1       Sorcerer's Staff  [3800000]
  R2       Dagger  [1000000]
  Chest    Black Hollow Mage Robe  [22180101]
  Legs     Imported Trousers  [21100103]
  Spell 1  Soul Arrow  [31010000]
Inventory   24 entries
  Weapon (2)
    Sorcerer's Staff  [3800000]
    Dagger  [1000000]
  Armor (6)
    Imported Hood  [21100100]
    Imported Tunic  [21100101]
    Imported Manchettes  [21100102]
    Imported Trousers  [21100103]
    Black Hollow Mage Robe  [22180101]
    ... 1 more
  Ring (1)
    Life Ring  [40010000]
  Spell (1)
    Soul Arrow  [31010000]
  Goods (6)
    Darksign  [60360000]
    Black Separation Crystal  [62160000]
    Bone of Order  [62020000]
    <no name, id 60357000>
    <no name, id 60358000>
    ... 1 more
  Other (8)
    "Point" Gesture  [63000000]
    "I won't bite" Gesture  [63001000]
    "Bow" Gesture  [63003000]
    "Wave" Gesture  [63006000]
    "Pumped up" Gesture  [63007000]
    ... 3 more
Bosses      0 defeated   (6 of 41 bosses detectable)
Warnings    5
  ! item ids with no name in the DS2S row names (modded or cut items?): 60357000, 60358000
  ! Attuned spells: the array at +0x208 is read as 14 entries; its true length is unverified (slots seen used: 1 on Michael's save, 4 on a sample save).

  (6 warning/note line(s) identical to an earlier slot of this file omitted)
== Slot 4: (no name) ===================================================
Class       Deprived   [class byte +0x404 (id 10)]
Level       SL 1   Souls 0   Soul memory 0
Deaths      1   Play time 0:09:23   NG+ 0
Stats       VGR 1  END 1  VIT 1  ATN 1  STR 1  DEX 1  ADP 1  INT 1  FTH 1
Launcher    refused by StatTranslator.Import
  ~ Ds2 save SL 1 does not add up (baseline SL 1 + points above baseline = -44): edited save or wrong class.
Equipped
  Head     Imported Hood  [21100100]
  Chest    Imported Tunic  [21100101]
  Hands    Imported Manchettes  [21100102]
  Legs     Imported Trousers  [21100103]
Inventory   21 entries
  Weapon (1)
    <no name, id 8103000>
  Armor (4)
    Imported Hood  [21100100]
    Imported Tunic  [21100101]
    Imported Manchettes  [21100102]
    Imported Trousers  [21100103]
  Goods (8)
    Darksign  [60360000]
    Black Separation Crystal  [62160000]
    Bone of Order  [62020000]
    <no name, id 60357000>
    <no name, id 60358000>
    ... 3 more
  Other (8)
    "Point" Gesture  [63000000]
    "I won't bite" Gesture  [63001000]
    "Bow" Gesture  [63003000]
    "Wave" Gesture  [63006000]
    "Pumped up" Gesture  [63007000]
    ... 3 more
Bosses      0 defeated   (6 of 41 bosses detectable)
Warnings    6
  ! character name is empty (the in-game name field is blank)
  ! soul level 1 != sum of attributes - 53 (-44): attributes or level were not set by normal play (save editor or mod)
  ! item ids with no name in the DS2S row names (modded or cut items?): 8103000, 54014000, 60357000, 60358000
  (4 warning/note line(s) identical to an earlier slot of this file omitted)
```

### DS3: `data/saves/DS30000.sl2`

```text
File:       data/saves/DS30000.sl2
Game:       Dark Souls III
Detected:   decrypts with the DS3 key (file name agrees)
Container:  OK (every entry's MD5 and length prefix check out)
Characters: 3   (Read-only: dsc opens saves with FileAccess.Read and never writes them.)

== Slot 0 (load screen #1): MP =========================================
Class       Knight   [USER_DATA010 class byte (id 0)]
Level       SL 9   Souls 3184   Soul memory 3288
Deaths      1   Play time 0:08:16   NG+ 0
Stats       VGR 12  ATN 10  END 11  VIT 15  STR 13  DEX 12  INT 9  FTH 9  LCK 7
Launcher    level 1 (imported from the Knight class row)
  points    VGR 0  END 0  VIT 0  ATN 0  STR 0  DEX 0  ADP 0  INT 0  FTH 0  LCK 0
  -> DSR  SL 6   VIT 11  ATN 11  END 11  STR 11  DEX 11  RES 11  INT 11  FTH 11   [Deprived (default for a new link)]
  -> DS2  SL 1   VGR 6  END 6  VIT 6  ATN 6  STR 6  DEX 6  ADP 6  INT 6  FTH 6   [Deprived (default for a new link)]
  -> DS3  SL 9   VGR 12  ATN 10  END 11  VIT 15  STR 13  DEX 12  INT 9  FTH 9  LCK 7   [Knight (this save's class), same as the save]
  ~ Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.
  ~ DSR class table and soft caps are wiki values; not verified against a DSR save or params.
Equipped
  R1       Long Sword  [2010000]
  L1       Knight Shield  [21040000]
  Hands    Knight Gauntlets  [19502000]
  Legs     Knight Leggings  [19503000]
Inventory   14 entries
  Weapon (2)
    Knight Shield  [21040000]
    Long Sword  [2010000]
  Armor (4)
    Knight Helm  [19500000]
    Knight Armor  [19501000]
    Knight Gauntlets  [19502000]
    Knight Leggings  [19503000]
  Goods (8)
    Estus Flask  [150]
    Darksign  [117]
    Black Separation Crystal  [103]
    Way of White Circlet  [119]
    Soul of a Deserted Corpse  [401]
    ... 3 more
Bosses      1 defeated   (25 of 25 bosses detectable)
  + Iudex Gundyr (Cemetery of Ash)
  ~ event flags from data/bosses/ds3.tsv (2 sources agree); bit layout verified on Michael's saves for blocks 0/3/18 only
Warnings    3
  ! Estus quantity is the charges left until the next bonfire rest, not the flask's capacity; each flask level has two ids, odd = holds charges, even = empty (empty now: Estus Flask (goods 150); its quantity field is not a charge count). Odd/even rule: er-save-manager catalog.py, consistent with Michael's saves and a fresh character (151 x3, 191 x1)
  ! BossesDefeated: flag bit layout verified on Michael's saves for Cemetery of Ash/Firelink (block 18) and High Wall (block 3) only; for the other maps, er-save-manager's block numbers agree byte-for-byte and bit-for-bit with the boss tables of alfizari and sl2-analyzer (all 25 bosses), but no save of Michael's has been there (unverified here)
  ! Deaths 1: UNVERIFIED candidate, u32 at event-flag section offset - 0x11 followed by 0xFFFFFFFF. Inferred from 7 real slots (0 on characters whose souls equal their soul memory, non-zero where souls were lost); no open-source tool reads it and sl2-analyzer says DS3 keeps no death counter. Confirm with saves taken just before and after one death

== Slot 1 (load screen #2): MWP ========================================
Class       Warrior   [USER_DATA010 class byte (id 2)]
Level       SL 17   Souls 0   Soul memory 15380
Deaths      15   Play time 4:31:43   NG+ 0
Stats       VGR 18  ATN 6  END 12  VIT 11  STR 20  DEX 10  INT 8  FTH 9  LCK 12
Launcher    level 11 (imported from the Warrior class row)
  points    VGR 4  END 0  VIT 0  ATN 0  STR 4  DEX 1  ADP 0  INT 0  FTH 0  LCK 1
  -> DSR  SL 16  VIT 15  ATN 11  END 11  STR 15  DEX 12  RES 12  INT 11  FTH 11   [Deprived (default for a new link)]
  -> DS2  SL 11  VGR 10  END 6  VIT 6  ATN 6  STR 10  DEX 7  ADP 7  INT 6  FTH 6   [Deprived (default for a new link)]
  -> DS3  SL 17  VGR 18  ATN 6  END 12  VIT 11  STR 20  DEX 10  INT 8  FTH 9  LCK 12   [Warrior (this save's class), same as the save]
Equipped
  R1       Battle Axe  [7010000]
  L1       Silver Eagle Kite Shield  [21240000]
  Head     Lothric Knight Helm  [52000000]
  Hands    Lothric Knight Gauntlets  [52002000]
  Legs     Northern Trousers  [24003000]
  Ring 1   Life Ring  [20000]
Inventory   36 entries
  Weapon (9)
    Round Shield  [20030000]
    Battle Axe  [7010000]
    Broken Straight Sword  [2030000]
    Uchigatana  [5000000]
    Lothric Knight Sword  [2060000]
    ... 4 more
  Armor (10)
    Northern Helm  [24000000]
    Northern Armor  [24001000]
    Northern Gloves  [24002000]
    Northern Trousers  [24003000]
    Master's Attire  [76501000]
    ... 5 more
  Ring (1)
    Life Ring  [20000]
  Ammo (1)
    Standard Bolt  [404000] x8
  Goods (15)
    Estus Flask  [151] x3
    Darksign  [117]
    Black Separation Crystal  [103]
    Way of White Circlet  [119]
    Ashen Estus Flask  [190]
    ... 10 more
Bosses      1 defeated   (25 of 25 bosses detectable)
  + Iudex Gundyr (Cemetery of Ash)
Warnings    3
  ! Estus quantity is the charges left until the next bonfire rest, not the flask's capacity; each flask level has two ids, odd = holds charges, even = empty (empty now: Ashen Estus Flask (goods 190); its quantity field is not a charge count). Odd/even rule: er-save-manager catalog.py, consistent with Michael's saves and a fresh character (151 x3, 191 x1)
  ! Deaths 15: UNVERIFIED candidate, u32 at event-flag section offset - 0x11 followed by 0xFFFFFFFF. Inferred from 7 real slots (0 on characters whose souls equal their soul memory, non-zero where souls were lost); no open-source tool reads it and sl2-analyzer says DS3 keeps no death counter. Confirm with saves taken just before and after one death

  (4 warning/note line(s) identical to an earlier slot of this file omitted)
== Slot 2 (load screen #3): MP =========================================
Class       Knight   [USER_DATA010 class byte (id 0)]
Level       SL 9   Souls 3152   Soul memory 3152
Deaths      0   Play time 0:03:40   NG+ 0
Stats       VGR 12  ATN 10  END 11  VIT 15  STR 13  DEX 12  INT 9  FTH 9  LCK 7
Launcher    level 1 (imported from the Knight class row)
  points    VGR 0  END 0  VIT 0  ATN 0  STR 0  DEX 0  ADP 0  INT 0  FTH 0  LCK 0
  -> DSR  SL 6   VIT 11  ATN 11  END 11  STR 11  DEX 11  RES 11  INT 11  FTH 11   [Deprived (default for a new link)]
  -> DS2  SL 1   VGR 6  END 6  VIT 6  ATN 6  STR 6  DEX 6  ADP 6  INT 6  FTH 6   [Deprived (default for a new link)]
  -> DS3  SL 9   VGR 12  ATN 10  END 11  VIT 15  STR 13  DEX 12  INT 9  FTH 9  LCK 7   [Knight (this save's class), same as the save]
Equipped
  R1       Long Sword  [2010000]
  L1       Knight Shield  [21040000]
  Head     Knight Helm  [19500000]
  Chest    Knight Armor  [19501000]
  Hands    Knight Gauntlets  [19502000]
  Legs     Knight Leggings  [19503000]
Inventory   11 entries
  Weapon (2)
    Knight Shield  [21040000]
    Long Sword  [2010000]
  Armor (4)
    Knight Helm  [19500000]
    Knight Armor  [19501000]
    Knight Gauntlets  [19502000]
    Knight Leggings  [19503000]
  Goods (5)
    Estus Flask  [151] x3
    Darksign  [117]
    Black Separation Crystal  [103]
    Way of White Circlet  [119]
    Ashen Estus Flask  [191]
Bosses      1 defeated   (25 of 25 bosses detectable)
  + Iudex Gundyr (Cemetery of Ash)
Warnings    3
  ! Estus quantity is the charges left until the next bonfire rest, not the flask's capacity; each flask level has two ids, odd = holds charges, even = empty. Odd/even rule: er-save-manager catalog.py, consistent with Michael's saves and a fresh character (151 x3, 191 x1)
  ! Deaths 0: UNVERIFIED candidate, u32 at event-flag section offset - 0x11 followed by 0xFFFFFFFF. Inferred from 7 real slots (0 on characters whose souls equal their soul memory, non-zero where souls were lost); no open-source tool reads it and sl2-analyzer says DS3 keeps no death counter. Confirm with saves taken just before and after one death
  (4 warning/note line(s) identical to an earlier slot of this file omitted)
```

### DS3 mod save: `data/saves/BonfireCollection.sl2`

```text
File:       data/saves/BonfireCollection.sl2
Game:       Dark Souls III
Detected:   decrypts with the DS3 key (file name gives no hint)
Container:  OK (every entry's MD5 and length prefix check out)
Characters: 3   (Read-only: dsc opens saves with FileAccess.Read and never writes them.)

== Slot 0 (load screen #1): MP =========================================
Class       Knight   [USER_DATA010 class byte (id 0)]
Level       SL 9   Souls 0   Soul memory 3288
Deaths      4   Play time 0:30:40   NG+ 0
Stats       VGR 12  ATN 10  END 11  VIT 15  STR 13  DEX 12  INT 9  FTH 9  LCK 7
Launcher    level 1 (imported from the Knight class row)
  points    VGR 0  END 0  VIT 0  ATN 0  STR 0  DEX 0  ADP 0  INT 0  FTH 0  LCK 0
  -> DSR  SL 6   VIT 11  ATN 11  END 11  STR 11  DEX 11  RES 11  INT 11  FTH 11   [Deprived (default for a new link)]
  -> DS2  SL 1   VGR 6  END 6  VIT 6  ATN 6  STR 6  DEX 6  ADP 6  INT 6  FTH 6   [Deprived (default for a new link)]
  -> DS3  SL 9   VGR 12  ATN 10  END 11  VIT 15  STR 13  DEX 12  INT 9  FTH 9  LCK 7   [Knight (this save's class), same as the save]
  ~ Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.
  ~ DSR class table and soft caps are wiki values; not verified against a DSR save or params.
Equipped
  R1       Long Sword  [2010000]
  L1       Knight Shield  [21040000]
  Hands    Knight Gauntlets  [19502000]
  Legs     Knight Leggings  [19503000]
Inventory   13 entries
  Weapon (2)
    Knight Shield  [21040000]
    Long Sword  [2010000]
  Armor (4)
    Knight Helm  [19500000]
    Knight Armor  [19501000]
    Knight Gauntlets  [19502000]
    Knight Leggings  [19503000]
  Goods (7)
    Estus Flask  [151] x3
    Darksign  [117]
    Black Separation Crystal  [103]
    Way of White Circlet  [119]
    Soul of a Deserted Corpse  [401]
    ... 2 more
Bosses      1 defeated   (25 of 25 bosses detectable)
  + Iudex Gundyr (Cemetery of Ash)
  ~ event flags from data/bosses/ds3.tsv (2 sources agree); bit layout verified on Michael's saves for blocks 0/3/18 only
Warnings    4
  ! Estus quantity is the charges left until the next bonfire rest, not the flask's capacity; each flask level has two ids, odd = holds charges, even = empty. Odd/even rule: er-save-manager catalog.py, consistent with Michael's saves and a fresh character (151 x3, 191 x1)
  ! BossesDefeated: flag bit layout verified on Michael's saves for Cemetery of Ash/Firelink (block 18) and High Wall (block 3) only; for the other maps, er-save-manager's block numbers agree byte-for-byte and bit-for-bit with the boss tables of alfizari and sl2-analyzer (all 25 bosses), but no save of Michael's has been there (unverified here)
  ! file is not named DS30000.sl2 (a mod save?): a mod can change item rows and boss event flags, so names and bosses may not match the mod's content
  ! Deaths 4: UNVERIFIED candidate, u32 at event-flag section offset - 0x11 followed by 0xFFFFFFFF. Inferred from 7 real slots (0 on characters whose souls equal their soul memory, non-zero where souls were lost); no open-source tool reads it and sl2-analyzer says DS3 keeps no death counter. Confirm with saves taken just before and after one death

== Slot 1 (load screen #2): MWP ========================================
Class       Warrior   [USER_DATA010 class byte (id 2)]
Level       SL 17   Souls 0   Soul memory 15380
Deaths      15   Play time 4:31:54   NG+ 0
Stats       VGR 18  ATN 6  END 12  VIT 11  STR 20  DEX 10  INT 8  FTH 9  LCK 12
Launcher    level 11 (imported from the Warrior class row)
  points    VGR 4  END 0  VIT 0  ATN 0  STR 4  DEX 1  ADP 0  INT 0  FTH 0  LCK 1
  -> DSR  SL 16  VIT 15  ATN 11  END 11  STR 15  DEX 12  RES 12  INT 11  FTH 11   [Deprived (default for a new link)]
  -> DS2  SL 11  VGR 10  END 6  VIT 6  ATN 6  STR 10  DEX 7  ADP 7  INT 6  FTH 6   [Deprived (default for a new link)]
  -> DS3  SL 17  VGR 18  ATN 6  END 12  VIT 11  STR 20  DEX 10  INT 8  FTH 9  LCK 12   [Warrior (this save's class), same as the save]
Equipped
  R1       Battle Axe  [7010000]
  L1       Silver Eagle Kite Shield  [21240000]
  Head     Lothric Knight Helm  [52000000]
  Hands    Lothric Knight Gauntlets  [52002000]
  Legs     Northern Trousers  [24003000]
  Ring 1   Life Ring  [20000]
Inventory   36 entries
  Weapon (9)
    Round Shield  [20030000]
    Battle Axe  [7010000]
    Broken Straight Sword  [2030000]
    Uchigatana  [5000000]
    Lothric Knight Sword  [2060000]
    ... 4 more
  Armor (10)
    Northern Helm  [24000000]
    Northern Armor  [24001000]
    Northern Gloves  [24002000]
    Northern Trousers  [24003000]
    Master's Attire  [76501000]
    ... 5 more
  Ring (1)
    Life Ring  [20000]
  Ammo (1)
    Standard Bolt  [404000] x8
  Goods (15)
    Estus Flask  [151] x4
    Darksign  [117]
    Black Separation Crystal  [103]
    Way of White Circlet  [119]
    Ashen Estus Flask  [190]
    ... 10 more
Bosses      1 defeated   (25 of 25 bosses detectable)
  + Iudex Gundyr (Cemetery of Ash)
Warnings    4
  ! Estus quantity is the charges left until the next bonfire rest, not the flask's capacity; each flask level has two ids, odd = holds charges, even = empty (empty now: Ashen Estus Flask (goods 190); its quantity field is not a charge count). Odd/even rule: er-save-manager catalog.py, consistent with Michael's saves and a fresh character (151 x3, 191 x1)
  ! Deaths 15: UNVERIFIED candidate, u32 at event-flag section offset - 0x11 followed by 0xFFFFFFFF. Inferred from 7 real slots (0 on characters whose souls equal their soul memory, non-zero where souls were lost); no open-source tool reads it and sl2-analyzer says DS3 keeps no death counter. Confirm with saves taken just before and after one death

  (5 warning/note line(s) identical to an earlier slot of this file omitted)
== Slot 2 (load screen #3): MP =========================================
Class       Knight   [USER_DATA010 class byte (id 0)]
Level       SL 9   Souls 0   Soul memory 3152
Deaths      3   Play time 0:06:37   NG+ 0
Stats       VGR 12  ATN 10  END 11  VIT 15  STR 13  DEX 12  INT 9  FTH 9  LCK 7
Launcher    level 1 (imported from the Knight class row)
  points    VGR 0  END 0  VIT 0  ATN 0  STR 0  DEX 0  ADP 0  INT 0  FTH 0  LCK 0
  -> DSR  SL 6   VIT 11  ATN 11  END 11  STR 11  DEX 11  RES 11  INT 11  FTH 11   [Deprived (default for a new link)]
  -> DS2  SL 1   VGR 6  END 6  VIT 6  ATN 6  STR 6  DEX 6  ADP 6  INT 6  FTH 6   [Deprived (default for a new link)]
  -> DS3  SL 9   VGR 12  ATN 10  END 11  VIT 15  STR 13  DEX 12  INT 9  FTH 9  LCK 7   [Knight (this save's class), same as the save]
Equipped
  R1       Long Sword  [2010000]
  L1       Knight Shield  [21040000]
  Head     Knight Helm  [19500000]
  Chest    Knight Armor  [19501000]
  Hands    Knight Gauntlets  [19502000]
  Legs     Knight Leggings  [19503000]
Inventory   11 entries
  Weapon (2)
    Knight Shield  [21040000]
    Long Sword  [2010000]
  Armor (4)
    Knight Helm  [19500000]
    Knight Armor  [19501000]
    Knight Gauntlets  [19502000]
    Knight Leggings  [19503000]
  Goods (5)
    Estus Flask  [151] x3
    Darksign  [117]
    Black Separation Crystal  [103]
    Way of White Circlet  [119]
    Ashen Estus Flask  [191]
Bosses      1 defeated   (25 of 25 bosses detectable)
  + Iudex Gundyr (Cemetery of Ash)
Warnings    4
  ! Deaths 3: UNVERIFIED candidate, u32 at event-flag section offset - 0x11 followed by 0xFFFFFFFF. Inferred from 7 real slots (0 on characters whose souls equal their soul memory, non-zero where souls were lost); no open-source tool reads it and sl2-analyzer says DS3 keeps no death counter. Confirm with saves taken just before and after one death
  (6 warning/note line(s) identical to an earlier slot of this file omitted)
```

## Remaining gaps

1. **DSR.** Michael should compare one levelled character with the game screen; after that, `VerifiedAgainstRealSave` can be set. Still open: NG+ above 0 (and which source is right), a death-count diff, attuned spells, the Bottomless Box, and the Estus 200/201 names.
2. **Deaths, all three games.** No die-once diff has been made. DS2 has one source; DS3 is an inferred candidate; DSR values are only plausible.
3. **DS2 bosses.** Only 6 of 41 are detectable, and DS2 boss event flags are not located in the save. The kill-counter offsets in `data/bosses/ds2.tsv` describe game memory, not the save.
4. **DS3 bosses outside Cemetery of Ash / Firelink / High Wall.** These read with the corroborated layout, but no save of Michael's has been there.
5. **NG+ above 0** has not been seen in any game.
6. **Storage boxes and attuned spells** are not verified (DS3) or not located (DSR, DS2).
7. **Launcher translation of edited characters.** DS2 slot 4 (all stats 1) is refused by design. ACHILLES (all 99) imports, but its DSR/DS3 previews cannot place every point (122 and 25 unplaced).
8. **Writing saves** is not implemented. dsc only reads.
