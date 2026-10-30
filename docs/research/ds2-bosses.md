# DS2 SotFS: where the save records boss defeats

Written 2026-10-29. Scope: PC `DS2SOFS0000.sl2`, the world entry `USER_DATA0(10+slot)`.

**All offsets below include the 4-byte length prefix**, as our `Ds2SaveLayout` does. sl2-analyzer, alfizari and Hapfel1 quote them 4 lower.

## Summary

- **All 41 bosses are mapped.** Each kill writes three records in the world entry, and all three are keyed by the fight's `BossBattleParam` row:
  1. a **global "once killed" event flag**, a bit in the category-10 array we already read, which has a second copy;
  2. a **u32 defeat count** (a global "event value"), also with a second copy;
  3. a **map-local "killed" flag**, which keeps the boss out of its arena and is cleared by a Bonfire Ascetic.
- **sl2-analyzer's six bytes are something else.** They are the u8 **generator kill counts** of the boss generators in the per-map generator records.
- **SoulSplitter's in-memory kill-counter offsets are exactly 4 × the defeat-value id, for all 41 bosses.** So the counters our tsv holds are the same u32 array the save serialises. That array sits at world **+0x27B18**, so the count for a boss is at **+0x27B18 + tsv `defeat_flag`**.
- Confidence: the rule is **observed on one independent save** (alfizari's NG+2 sample "Nele"). On that save the three records agree for all 41 bosses: 14 defeated and 27 not, with no disagreement. Hapfel1's unit test also encodes the bytes "the game wrote for a Last Giant kill". On Michael's own saves every record reads clear and they agree, but none of his characters has killed a boss, so a set bit has never been seen there (see "Status in this tree").

## (b) Addressing rule, with evidence

The anchor is the first bonfire id array at world **+0x282CC** (our `Ds2SaveLayout.BonfireTable`). Hapfel1 locates everything below relative to that anchor; I list it here at absolute offsets.

| Record | Rule (world entry, prefix included) | Copy |
|---|---|---|
| Once-killed flag `F` (100950-101080) | i = F − 100000; byte **+0x26D34 + i/8**, mask **0x80 >> (i%8)**. This is our existing `Ds2EventFlags.Locate`, category 10. | same bit +0x604C later (only the first 428 bytes of the flag array are mirrored) |
| Defeat count, value id `V` | u32 LE at **+0x27B18 + 4·V** (= +0x27B18 + SoulSplitter BossType offset) | +0x604C later (+0x2DB64 + 4·V) |
| Map killed flag `K` = A BB LLLLLL (e.g. 110000081 → m10_10, local 81) | map = m(A·10)_BB. r = index of that map's record in the per-map record list (below). Byte **+0x276FC + 25·r + L/8**, mask **0x80 >> (L%8)**. Only local ids < 200 are stored (25 bytes per map). | none kept in step |
| Boss generator kill count (sl2-analyzer's bytes) | Per-map records start at **+0x24**, stride **0xB10**: u32 mapId (AA<<24\|BB<<16), u32 count, 8 bytes, u16 generatorIds[256] at +0x10, u8 killCount[256] at +0x210. killCount[k] belongs to generatorIds[k]. | — |

The per-map record list holds 38 records on the sample, in the same fixed order in all 10 world entries, including empty slots. The order is: #0 m10_02, #1 m10_04, #2 m10_10, #3 m10_14, #4 m10_16, #5 m10_17, #6 m10_18, #7 m10_19, #8 m10_21, #9 m10_23, #10 m10_25, #11 m10_28, #12 m10_31, #13 m10_32, #14 m10_34, #15 m20_03, #16 m20_10, #17 m20_11, #18 m20_15, #19 m20_21, #20 m20_24, #21 m20_27, #22 m40_50, #23 m40_51, #24 m40_52, #25 m40_03, #26 m10_11, #27 m10_24, #28 m10_33, #29 m10_15, #30 m10_27, #31 m10_29, #32 m10_30, #33 m20_26, #34 m50_35, #35 m50_36, #36 m50_37, #37 m50_38. A reader should build r from the records rather than hard-code it (stop at the first u32 whose low 16 bits are non-zero, or that is 0). Hapfel1 does the same.

Evidence:
- **Observed (my decode of the sample):**
  - The per-map record chain starts at +0x24 (0x20 stripped) with stride 0xB10, and its u16 lists are the maps' `GeneratorParam` row ids. In m10_10, 853 = "The Pursuer [Boss]" and 857 = "The Last Giant [Boss]" per Paramdex names.
  - sl2-analyzer's six offsets (prefix-stripped, as they quote them; +4 for ours) land exactly on killCount[k] of the boss generators: 0x185E → m10_10 index 14 = gen 857, 0x65C9 → m10_23 index 9 = gen 816 (Chariot), 0x70DC → m10_25 index 12 = gen 851 (Rotten). The other three (Giant Lord, Velstadt, Darklurker) fall in records that are empty on the sample, at indices 6, 7 and 0 of maps m20_10, m20_24 and m40_03, whose boss generators are 800, 800 and 811.
- **Observed (sample, all 41 bosses):** the once flag (both copies), the count (both copies) and the map flag are all set, or all clear, for every boss. Defeated on "Nele": Pursuer, Last Giant, Freja, Prowling Magus, Ruin Sentinels, Lost Sinner, Covetous, Mytha, Old Iron King, Skeleton Lords, Chariot, Rotten (count 6), Dragonrider, Najka. The chance of that agreeing by accident at 41 × 5 positions is negligible.
- **Source (code + test):** Hapfel1/er-save-manager `src/er_save_manager/games/DS2/save.py` (BossStates, the `_EVENT_VALUES_BEFORE_IDS`/`_MAP_FLAGS_BEFORE_IDS`/`_NPC_FLAGS_BEFORE_IDS` constants), `regulation.py` docstring (BossBattleParam fields killedEventId 0x10, onceKilledEventId 0x14, bonfireEventValueId 0x18) and `regulation_vanilla.py` `BOSS_FIGHTS` (41 rows). `tests/test_ds2_bosses.py` says its bytes are those "the game wrote for a Last Giant kill". The repo was at commit d1731fd70cb6675207acbf6e7bc224b3819128e2 (2026-10-29). Its license is "Source-Available", so take facts only and copy no code. https://github.com/Hapfel1/er-save-manager
- **Independent corroboration:** SoulSplitter `BossType.cs` offsets equal 4 × `bonfireEventValueId` for all 41 bosses (checked against our tsv). In memory, `[[[GameManagerImp+0x70]+0x28]+0x20]+0x8` is therefore the event-value array, and in the save it is at +0x27B18. https://github.com/FrankvdStam/SoulSplitter/blob/aeb7cbee11ffd3c0bcf3bf5eac4a861b267b5db4/src/SoulMemory/DarkSouls2/BossType.cs
- Paramdex names (BossBattleParam row names and per-map GeneratorParam names) come from pseudostripy/DS2S-META @ b450994925b528addc36706430f5329fe6a2eb41, `DS2S META/Resources/Paramdex_DS2S_09272022/Names/`. Paramdex defines field 0x10 of BossBattleParam as "Boss Destruction Flag ID". https://github.com/pseudostripy/DS2S-META
- The sample is alfizari/Dark-Souls-2-Save-Editor-PS4-PC @ 4a804908ed51809b6bc4da32f7c06daf42eee0e8, `src/decrypted_output/USERDATA_11` (already decrypted, prefix stripped). https://github.com/alfizari/Dark-Souls-2-Save-Editor-PS4-PC

### Semantics: which record to use

| Record | Means | Survives |
|---|---|---|
| once flag + count | killed at least once (count = number of wins) | Bonfire Ascetic (Hapfel1) |
| map killed flag | boss currently gone from its arena | cleared by Ascetic (Hapfel1), so "respawned" = count > 0 and map flag clear |
| generator kill count | unreliable: Hapfel1 says the counts are dropped/rewritten on rest/map load and reset by Ascetic | — |

**Recommendation:** use **once flag OR count > 0** as "defeated" and the map flag as "currently defeated". Drop the six sl2-analyzer bytes.

**Unknown: what NG+ does.** "Nele" is NG+2 (u16 +0x408 = 3), yet the counts are 1, the Rotten's is 6, and mandatory NG bosses such as Giant Lord read 0. Either these records reset at each NG+ (so they mean "this cycle"), or the sample's NG counter was edited (it ships with a save editor). Michael's NG+ test, already on the list, settles it.

**Side conflict:** Hapfel1 treats global flags 100000-119999 as one contiguous 2500-byte bit array at +0x26D34, so the second 1250-byte block would hold 110000-119999. Our `Ds2EventFlags` calls that second block category 20 (200000+). The boss flags are all in the first 1250 bytes, so this does not affect bosses. It is worth rechecking against Michael's SaveDev diffs.

## (a) Per boss

Columns: once flag id → byte/mask (copy +0x604C); defeat count u32 offset (copy +0x604C); map killed flag → map, record #, byte/mask (record # assumes the sample's fixed order); boss generator id(s) in that map's record (from Paramdex names, where `?` means not named); the sample's state as once/count/map.

Confidence for every row: the offsets are **inferred** from the rule, which is **observed** on one save plus a source's kill diff. The rows with a non-zero sample state were **observed** set together on that save, and the rows reading 0/0/0 were observed clear together. The generator ids are **inferred** from Paramdex names. The ones marked `?` are **unknown**, and they are not needed for the recommended records.

| boss_id | BossBattleParam row | once-killed flag -> world +off / mask (copy +0x604C) | defeat count u32 -> world +off (copy +0x604C) | map killed flag -> m.. rec# -> +off / mask | boss generator id(s) | sample Nele (NG+2) flag/count/map |
|---|---|---|---|---|---|---|
| the-last-giant | 1010010 | 100971 -> +0x26DAD / 0x10 | value 31 -> +0x27B94 | 110000081 -> m10_10 #2 -> +0x27738 / 0x40 | 857 | 1/1/1 |
| the-pursuer | 1010000 | 100968 -> +0x26DAD / 0x80 | value 28 -> +0x27B88 | 110000086 -> m10_10 #2 -> +0x27738 / 0x02 | 853 | 1/1/1 |
| dragonrider | 1031000 | 100959 -> +0x26DAB / 0x01 | value 19 -> +0x27B64 | 131000081 -> m10_31 #12 -> +0x27832 / 0x40 | 842 | 1/1/1 |
| old-dragonslayer | 1031010 | 100960 -> +0x26DAC / 0x80 | value 20 -> +0x27B68 | 131000086 -> m10_31 #12 -> +0x27832 / 0x02 | 843 | 0/0/0 |
| flexile-sentry | 1018000 | 100961 -> +0x26DAC / 0x40 | value 21 -> +0x27B6C | 118000081 -> m10_18 #6 -> +0x2779C / 0x40 | 844 | 0/0/0 |
| ruin-sentinels | 1016000 | 100962 -> +0x26DAC / 0x20 | value 22 -> +0x27B70 | 116000081 -> m10_16 #4 -> +0x2776A / 0x40 | 845-847 | 1/1/1 |
| the-lost-sinner | 1016010 | 100963 -> +0x26DAC / 0x10 | value 23 -> +0x27B74 | 116000086 -> m10_16 #4 -> +0x2776A / 0x02 | 848 | 1/1/1 |
| belfry-gargoyles | 1016020 | 101001 -> +0x26DB1 / 0x40 | value 42 -> +0x27BC0 | 116000091 -> m10_16 #4 -> +0x2776B / 0x10 | 8000-8004? | 0/0/0 |
| skeleton-lords | 1023000 | 100954 -> +0x26DAB / 0x20 | value 14 -> +0x27B50 | 123000086 -> m10_23 #9 -> +0x277E7 / 0x02 | 839-841 | 1/1/1 |
| executioners-chariot | 1023010 | 100953 -> +0x26DAB / 0x40 | value 13 -> +0x27B4C | 123000081 -> m10_23 #9 -> +0x277E7 / 0x40 | 816 | 1/1/1 |
| covetous-demon | 1017000 | 100955 -> +0x26DAB / 0x10 | value 15 -> +0x27B54 | 117000081 -> m10_17 #5 -> +0x27783 / 0x40 | 800 | 1/1/1 |
| mytha-the-baneful-queen | 1017010 | 100956 -> +0x26DAB / 0x08 | value 16 -> +0x27B58 | 117000091 -> m10_17 #5 -> +0x27784 / 0x10 | 801 | 1/1/1 |
| smelter-demon | 1019000 | 100964 -> +0x26DAC / 0x08 | value 24 -> +0x27B78 | 119000081 -> m10_19 #7 -> +0x277B5 / 0x40 | 806 | 0/0/0 |
| old-iron-king | 1019010 | 100952 -> +0x26DAB / 0x80 | value 12 -> +0x27B48 | 119000086 -> m10_19 #7 -> +0x277B5 / 0x02 | 807 | 1/1/1 |
| scorpioness-najka | 1032000 | 100957 -> +0x26DAB / 0x04 | value 17 -> +0x27B5C | 132000081 -> m10_32 #13 -> +0x2784B / 0x40 | 824 | 1/1/1 |
| royal-rat-authority | 1033000 | 100967 -> +0x26DAC / 0x01 | value 27 -> +0x27B84 | 133000081 -> m10_33 #28 -> +0x279C2 / 0x40 | 852 | 0/0/0 |
| prowling-magus-and-congregation | 1014010 | 101000 -> +0x26DB1 / 0x80 | value 41 -> +0x27BBC | 114000096 -> m10_14 #3 -> +0x27753 / 0x80 | ? | 1/1/1 |
| the-dukes-dear-freja | 1014000 | 100951 -> +0x26DAA / 0x01 | value 11 -> +0x27B44 | 114000081 -> m10_14 #3 -> +0x27751 / 0x40 | 803 | 1/1/1 |
| royal-rat-vanguard | 1034000 | 100965 -> +0x26DAC / 0x04 | value 25 -> +0x27B7C | 134000081 -> m10_34 #14 -> +0x27864 / 0x40 | 850? | 0/0/0 |
| the-rotten | 1025000 | 100966 -> +0x26DAC / 0x02 | value 26 -> +0x27B80 | 125000081 -> m10_25 #10 -> +0x27800 / 0x40 | 851 | 1/6/1 |
| twin-dragonriders | 1021000 | 100980 -> +0x26DAE / 0x08 | value 40 -> +0x27BB8 | 221000081 -> m20_21 #19 -> +0x278E1 / 0x40 | 863,864 | 0/0/0 |
| looking-glass-knight | 1021010 | 100958 -> +0x26DAB / 0x02 | value 18 -> +0x27B60 | 221000086 -> m20_21 #19 -> +0x278E1 / 0x02 | 825 | 0/0/0 |
| demon-of-song | 2011000 | 100950 -> +0x26DAA / 0x02 | value 10 -> +0x27B40 | 211000081 -> m20_11 #17 -> +0x278AF / 0x40 | 802 | 0/0/0 |
| velstadt-the-royal-aegis | 2024000 | 100975 -> +0x26DAD / 0x01 | value 35 -> +0x27BA4 | 224000081 -> m20_24 #20 -> +0x278FA / 0x40 | 800 | 0/0/0 |
| vendrick | 2024010 | 100978 -> +0x26DAE / 0x20 | value 38 -> +0x27BB0 | 224000086 -> m20_24 #20 -> +0x278FA / 0x02 | 230 | 0/0/0 |
| guardian-dragon | 1015000 | 100970 -> +0x26DAD / 0x20 | value 30 -> +0x27B90 | 115000081 -> m10_15 #29 -> +0x279DB / 0x40 | 800 | 0/0/0 |
| ancient-dragon | 1027000 | 100977 -> +0x26DAE / 0x40 | value 37 -> +0x27BAC | 127000081 -> m10_27 #30 -> +0x279F4 / 0x40 | 800 | 0/0/0 |
| giant-lord | 2010000 | 100972 -> +0x26DAD / 0x08 | value 32 -> +0x27B98 | 210000081 -> m20_10 #16 -> +0x27896 / 0x40 | 800 | 0/0/0 |
| throne-watcher-and-defender | 1021020 | 100974 -> +0x26DAD / 0x02 | value 34 -> +0x27BA0 | 221000091 -> m20_21 #19 -> +0x278E2 / 0x10 | 860,862 | 0/0/0 |
| nashandra | 1021030 | 100973 -> +0x26DAD / 0x04 | value 33 -> +0x27B9C | 221000096 -> m20_21 #19 -> +0x278E3 / 0x80 | 859 | 0/0/0 |
| aldia-scholar-of-the-first-sin | 1021040 | 101080 -> +0x26DBB / 0x80 | value 70 -> +0x27C30 | 221000006 -> m20_21 #19 -> +0x278D7 / 0x02 | 910 | 0/0/0 |
| darklurker | 4003000 | 100979 -> +0x26DAE / 0x10 | value 39 -> +0x27BB4 | 403000081 -> m40_03 #25 -> +0x27977 / 0x40 | 811 | 0/0/0 |
| elana-the-squalid-queen | 5030000 | 101050 -> +0x26DB7 / 0x20 | value 50 -> +0x27BE0 | 535000081 -> m50_35 #34 -> +0x27A58 / 0x40 | 900 | 0/0/0 |
| sinh-the-slumbering-dragon | 5030030 | 101051 -> +0x26DB7 / 0x10 | value 53 -> +0x27BEC | 535000096 -> m50_35 #34 -> +0x27A5A / 0x80 | 901 | 0/0/0 |
| graverobber-varg-and-cerah | 5030020 | 101053 -> +0x26DB7 / 0x04 | value 61 -> +0x27C0C | 535000091 -> m50_35 #34 -> +0x27A59 / 0x10 | ? | 0/0/0 |
| fume-knight | 5036000 | 101061 -> +0x26DB8 / 0x04 | value 51 -> +0x27BE4 | 536000081 -> m50_36 #35 -> +0x27A71 / 0x40 | 903 | 0/0/0 |
| sir-alonne | 5036010 | 101062 -> +0x26DB8 / 0x02 | value 62 -> +0x27C10 | 536000086 -> m50_36 #35 -> +0x27A71 / 0x02 | 904 | 0/0/0 |
| blue-smelter-demon | 5036020 | 101063 -> +0x26DB8 / 0x01 | value 63 -> +0x27C14 | 536000091 -> m50_36 #35 -> +0x27A72 / 0x10 | 905 | 0/0/0 |
| aava-the-kings-pet | 5037030 | 101071 -> +0x26DB9 / 0x01 | value 52 -> +0x27BE8 | 537000081 -> m50_37 #36 -> +0x27A8A / 0x40 | 909/910? | 0/0/0 |
| burnt-ivory-king | 5037000 | 101070 -> +0x26DB9 / 0x02 | value 65 -> +0x27C1C | 537000086 -> m50_37 #36 -> +0x27A8A / 0x02 | 908 | 0/0/0 |
| lud-and-zallen | 5037010 | 101072 -> +0x26DBA / 0x80 | value 66 -> +0x27C20 | 537000091 -> m50_37 #36 -> +0x27A8B / 0x10 | 907,(910?) | 0/0/0 |

## (c) What Michael's before/after diff needs to confirm

**Cheapest test: The Last Giant** (Forest of Fallen Giants, the first mandatory boss, reachable from a fresh character). The Pursuer, in the same map, is the alternative.

Steps:
1. Copy `DS2SOFS0000.sl2` just before the fog gate.
2. Kill the boss and quit to the menu.
3. Copy the save again.
4. Diff the world entry of that slot.

Expected (prefix-included offsets):

| Expect | Offset | Change |
|---|---|---|
| once flag 100971 | +0x26DAD and +0x2CDF9 | bit 0x10 set |
| defeat count, value 31 | +0x27B94 and +0x2DBE0 | u32 0 → 1 |
| map flag 110000081 | +0x276FC + 25·r(m10_10) + 10, which is +0x27738 if m10_10 is record #2 as on the sample | bit 0x40 set |
| generator 857 kill count | m10_10 record + 0x210 + index(857) (+0x1862 on the sample's layout) | 0 → 1 (may be transient) |

What it confirms:
- The rule, on Michael's own save.
- That the map-record order (r) is the same on his save.
- That the copy distance 0x604C holds.

**Optional second step:** use a Bonfire Ascetic at the Cardinal Tower bonfire (10655). The map flag should clear while the once flag and the count stay, which confirms the semantics.

**NG+ test:** enter NG+ and check whether the once flags and counts reset. This settles the open question above.

Anything else that changes in the diff is the unmapped "other data", for example Hapfel1's Lenigrast-style kill side-records.

## Status in this tree (2026-10-30)

Implemented in `src/DSCollection.Core/Games/Ds2/Ds2BossFlags.cs` (table `data/bosses/ds2-save-bosses.tsv`). Tests:
`tests/DSCollection.Core.Tests/Bosses/Ds2BossFlagsTests.cs`. `Ds2SaveReader` reports a boss as defeated when the once flag
is set or the count is above 0. `Ds2EventFlags.BossStateBytes`/`BossesFromStateBytes` (the six sl2-analyzer bytes) are
`[Obsolete]`.

- **Observed (bosses thread, Michael's `DS2SOFS0000.sl2`, read-only copy):** 4 characters (MIKE, ACHILLES, test, unnamed
  slot 4), 0 bosses defeated by all three records. The once flags, both count copies and the map flags are all clear.
  That fits 9-32 minutes of play. The per-map record order matches the sample for the first 38 records. Slots 2-4 add 4
  more records at the end (m18_01, m19_42, m19_41, m19_40), so r does not change for any boss map.
- **Observed (same save):** the unused slots 5-10 hold garbage: without the guard below, 39 of the 41 once flags read as
  set (either copy; no count pair agrees above 0), so 39 bosses would read as defeated (re-read 2026-10-30; an earlier
  note said "all 41"). The u32 at +0x24 reads 0x08080808, so it is the "low 16 bits non-zero" check of `MapRecordOrder`,
  not the "id is 0" check, that rejects these slots. `Ds2BossFlags.Read` returns an empty list when the world entry has
  no per-map records. Tests: `UnusedSlotGarbageIsNotReadAsKills` (id 0 at +0x24) and
  `UnusedSlotGarbageWithTheRealSaveShapeIsNotReadAsKills` (0x08 bytes, the real shape); with the low-bits check removed
  only the second one fails (observed).
- **Real-save test:** `MichaelsDs2SaveCopyReadsNoKillsAndSkipsUnusedSlots` reads the bytes of `data/saves/DS2SOFS0000.sl2`
  (skipped when the file is absent; nothing is written) and checks the facts above: 4 occupied slots, the sample's 38
  records first, 41 states with 0 kills, and an empty read for slots 5-10.
- **Table:** `Ds2BossFlags.Bosses` is compiled in; nothing reads `data/bosses/ds2-save-bosses.tsv`. The test
  `SaveBossTsvMatchesTheTableTheReaderUses` keeps the two equal (observed failing on a one-value drift).
- **Sample test:** `ThirdPartySampleIfPresent` is skipped (not passed) when `DSC_DS2_SAMPLE` is unset.
- **Observed (here):** `dsc show data/saves/DS2SOFS0000.sl2` reads 0 defeated, 41 of 41 detectable, on all 4 characters.
  `ThirdPartySampleIfPresent` passes with `DSC_DS2_SAMPLE` pointing at the sample's `USERDATA_11`.
- **Not in this tree (observed in the code):** the bosses patch also made `Ds2SaveReader` warn when a world entry has no per-map
  records, when the once flag and the count disagree, and when a defeated boss is back in its arena (Bonfire Ascetic).
  Round 6 left `Ds2SaveReader.cs` as it is. Unused slots do not reach the report: `Ds2SaveReader.Read` returns null for
  a slot that `IsSlotOccupied` rejects (observed in the code).
- **Open:** the global-flag block conflict above, and NG+.
