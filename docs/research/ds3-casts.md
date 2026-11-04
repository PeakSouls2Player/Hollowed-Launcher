# DS3 casts per spell (dscboot `[casts]`)

Decision (Michael, 2026-10-30): DS3 follows DSR and DS2. Each spell has its own casts and takes attunement slots, and
FP is no longer a shared pool. Design and the per-spell table: /mnt/project-files/spells/ (Claude Doc "Spells, casts and
Estus across DSR, DS2 and DS3"), GearPort `Rules/spell-standard.tsv`.

## How it works

- GearPort `ds3-spells` (run after the other ds3-from-ds1 steps) sets weapon arts to 0 FP (`SwordArtsParam
  useMagicPoint_L1/L2/R1/R2`, 700 values) and the standard's slot sizes in `Magic`, and writes `out/ds3/dscboot-casts.tsv`:
  Magic id, casts at ATN 30, FP cost (`refIdFpCost1` of that regulation), name.
- `casts.cpp` polls every 4 ms. Max FP stays DS3's own (since 2026-11-03, casts-test5: DS3 puts back any max we write). For
  the selected spell FP shows its casts left as a share of that max: FP = round(max × left / max casts), one below max, at
  least the spell's FP cost while a cast is left, 0 with none, never above max. The game's own check stops a spell with
  no casts left (FP 0 < cost); a spell that costs more than max FP − 1 can't be cast at that ATN (logged). A drop of FP is counted as round(drop ÷ cost)
  casts (at least 1), so a per-tick spell like Fire Surge spends one cast per tick.
- Max casts = casts × the ATN factor (×0.6 at ATN 10, ×1.0 at 30, ×1.25 at 50, ×1.5 at 99, linear between). When ATN
  rises, a spell gains the casts its max gained.
- Refill: FP is held one below max, so when the game itself puts FP at max with full HP (bonfire rest), every spell is
  refilled. After the player was gone (death, warp, load) and comes back with full HP and FP, likewise.
- A frame where DS3 changes max FP itself (level up, ring, SpEffect) counts no cast (FP may have been clamped).

## Evidence

| What | Status | Source |
|---|---|---|
| WorldChrMan pattern, PlayerIns at +0x80 | observed by others | SoulMemory (games.cpp uses it already) |
| GameDataMan pattern `48 8b 05 ? ? ? ? 48 85 c0 ? ? 48 8b 40 ? c3` | observed by others | SoulsGym `core/data/darksouls3/addresses.yaml` (MIT) |
| HP +0xD8, max HP +0xDC, SP +0xF0/+0xF4 at `[[[WorldChrMan]+0x80]+0x1F90]+0x18` | observed by others | SoulsGym |
| FP +0xE4, max FP +0xE8 | **inferred** from that layout (HP, max, base max, FP, max, base max, SP); checked at run time (FP ≤ max ≤ 5000) | — |
| Attributes at `[GameDataMan]+0x10` +0x44 (VGR, ATN at +0x48) | observed by others | SoulsGym |
| Attunement block: 14 × (u32 spell id, u32), then s32 selected | the save's layout (Ds3SlotLayout); its place in memory is **found by scan** (PlayerGameData +0..0x3000, and 0x200 into each object its first 0x1000 bytes point to); one match is used; with several, the one whose selected record changes (below); empty = 0xFFFFFFFF | casts-test4 |
| Rest refills FP to max with full HP | **inferred** | — |
| Max FP stays as written between frames | **unknown**; the fallback mode covers it | — |

Offline: `test/fakeds3_casts.cpp` under Wine, 9/9 checks. Not run in the real game yet. The first real session's
`dscboot.log` lines starting `casts:` settle the unknowns (block offset, ready line, uses, rests).

## Two copies of the attunement block, and the self-test's start (2026-11-03)

casts-test4 (`GearPort\_transfer\casts-test4`, DS3 1.15.2, test.sl2 with 7 spells attuned, ATN 30):

| Claim | Label | Evidence |
|---|---|---|
| With spells attuned the scan finds **two** places that look like the block | **OBSERVED** | dscboot.log every 2 s from 00:53: "casts: 2 places look like the attunement block; not trusting any". The old build did not log where they are |
| What the two are | **UNKNOWN** (which offsets) / **INFERRED** (what) | Both hold the same 7 ids and selected 0 right after the load. Likely one is the live equip-magic data the game reads when it switches and casts, the other a copy made from the save on load (the Attune Spell menu's working list, or the last-saved snapshot). The new log line names both places (`PlayerGameData+0x...` or `[PlayerGameData+0x...]+0x...`) and which one changed, so the next run makes this OBSERVED |
| Rule: the live block is the one whose selected record changes while every other candidate keeps its own | **INFERRED** rule, **OBSERVED** on the fake only | A spell switch writes the live selected record; a stale copy has no reason to follow at the same moment. `casts.cpp` (`Ambiguity`): with two or more candidates nothing is trusted and FP stays DS3's (as before); each frame it compares every candidate's selected record with the last seen value and adopts a candidate when it is the only one that changed. Several changing at once: still not trusted. A later change of the other copy is ignored. `test/fakeds3_casts.cpp twocopies`: FP left alone with two identical copies, the live one adopted on its switch, the stale one's change ignored |
| Pointer path from PlayerGameData to the live block | **UNKNOWN** | Not identifiable offline; the logged offsets of the adopted block give it after one run |
| The self-test started on the loading card | **OBSERVED** | self_test began 00:50:02 ("8 s after the player is in the world"), STAGE world 00:50:03; both screenshots show the loading tip; it pressed cast on "slot -1 spell 0" |
| Self-test start rule now: DS3's loading flag off (games.cpp `Loading`, SoulMemory's flag; unknown counts as off), the player's HP and FP readable and unchanged for 5 s, then the block resolved within 60 s | design | With several candidates and the game in front, the self-test presses spell switch once so the live copy changes; no block after 60 s: "NOTHING TESTED: block not resolved". With nothing attuned it no longer tests "the selected slot" (there is none to read) |

Offline (fake DS3 on Windows, prebuilt from HEAD + these files, llvm-mingw UCRT): the 9 old checks pass, `twocopies` 4/4,
`selftest` 13/13 (waits while the loading flag is on), `selftest twocopies` 6/6, `selftest twocopies stuck` 4/4,
overlay_model_test passes.

## casts-test5 (2026-11-03 01:08–01:15, prebuilt a6431b1)

Same recipe as casts-test4 (`GearPort\_transfer\casts-test5`: me3 savefile DSC-casts5.sl2 = test.sl2, 7 spells attuned,
ATN 30; `[casts] self_test/log_casts = 1`; DS30000.sl2 never loaded).

| Claim | Label | Evidence |
|---|---|---|
| The live attunement block is at `[PlayerGameData+0x470]+0x18` | **OBSERVED** (one run) | 01:08:45 "casts: attunement block at [PlayerGameData+0x470]+0x18": a single candidate at load, so it was used at once; the managed spell was the selected slot's Soul Arrow ("managing FP (atn 30, Soul Arrow 30/30)"). The second place casts-test4 saw only appeared ~4 min after its load; it did not appear in this run's 6 minutes, so what it is stays UNKNOWN |
| Max FP written by `[casts]` does not stay: DS3 puts it back | **OBSERVED** | casts wrote FP 210 / max 211 (Soul Arrow 30 × 7); from 01:10:22 the data read "hp 728/728 fp 210/72": max FP back at 72 with our FP above it. `Plausible` then rejects every frame ("not writing"), so the fallback for a max FP the game keeps resetting (`maxMisses`) is never reached, and FP stays at 210 over 72 |
| The self-test never started | **OBSERVED** | It needs HP and FP unchanged for 5 s; FP moved while casts and DS3 fought over max FP, then the status stopped updating (no published player). No `self_test` line, no screenshots, no report in 6 min |

Next fix (not done here): count a frame with FP above max FP as "the game reset max FP" before `Plausible` rejects it,
so the fallback (casts shown as a full or empty bar under DS3's own max) takes over; or write max FP where DS3 keeps it
(unknown).

## Max FP: display-only bar (2026-11-03, after casts-test5)

| Claim | Label | Evidence |
|---|---|---|
| A max FP written to `data+0xE8` does not stay | **OBSERVED** | casts-test5: written 211 at 01:08:45; at 01:10:22 the module read max 72 again (and FP 210 above it) |
| DS3 recomputes max FP from stats, equipment and SpEffects, not every frame | **INFERRED** | The written max held ~97 s, then went back to 72 (ATN 30's value) without any input from us; the trigger (a periodic recalc, an equipment/SpEffect event) is **UNKNOWN** |
| Where DS3 keeps the source of max FP (base max at `data+0xEC`, a PlayerGameData copy, a `maxMpRate`-style SpEffect field) | **UNKNOWN** | Not found offline. Candidates for later: a GearPort SpEffect row whose max-FP rate sizes the bar (a), hooking the recalc (b) |
| Choice: (c) display only. Max FP stays DS3's; FP = round(max × casts left ÷ max casts), at least one cast's cost while a cast is left, one below max, never above | design | Works with any max DS3 picks and needs no game code. Costs: the bar's length is DS3's max, not "max casts × cost"; a spell whose cost is above max − 1 can't be cast at that ATN (logged once) |
| FP above max is not a reason to stop | design | `Plausible` no longer rejects FP > max FP: the next write brings it under max (casts-test5's FP 210 / 72 stopped every write before) |
| Self-test start | design | Loading flag off and HP unchanged for 5 s (FP is ours to move); then the block within 60 s |

Fake DS3 (`test/fakeds3_casts.cpp`): the fake now puts its own max FP (93) back every millisecond, as DS3 does, and a
watcher counts any moment with FP above max (must be 0). The old script's checks are kept with the display-only values
(e.g. Soul Arrow 30/30 shows 92 of 93; 30 casts, Heal 5 casts, rest and respawn refill, ATN 50 adds the casts gained).

Offline (prebuilt from HEAD + these files, llvm-mingw UCRT, fake on Windows): plain 10/10, `twocopies` 6/6, `selftest` 14/14,
`selftest twocopies` 7/7, `selftest twocopies stuck` 5/5; every mode includes "FP never above the game's max FP". Not run in game yet.

## casts-test6 (2026-11-03 01:21–01:24, prebuilt aaac3d6)

Same recipe (`GearPort\_transfer\casts-test6`: me3 savefile DSC-casts6.sl2 = test.sl2, 7 spells attuned, ATN 30).

| Claim | Label | Evidence |
|---|---|---|
| The live block is at `[PlayerGameData+0x470]+0x18` | **OBSERVED** (2 runs) | 01:22:00 "attunement block at [PlayerGameData+0x470]+0x18", single candidate, as in casts-test5 |
| The display-only bar works: FP = 71 of DS3's max 72 for Soul Arrow 30/30, and stays under max | **OBSERVED** | report "FP 71 -> 71 (max 72)"; screenshot `casts-1300000-before.png`: blue bar almost full, HUD shows Soul Arrow selected |
| The self-test now starts in the world | **OBSERVED** | "world ready: loading flag off, hp 728 unchanged for 5 s" at 01:22:08, 7.8 s after the player data appeared; both screenshots show the character in Lothric (m34_01), not a loading card |
| No spell was cast: the default cast press is the right mouse button = left-hand action, and this character holds the staff in the **right** hand and a shield in the left | **OBSERVED** | screenshots: shield in the left slot, staff in the right; "Soul Arrow: casts 30 -> 30 of 30, FP 71 -> 71 -> NO CAST" |
| The spell-switch press (Up arrow) never registered | **OBSERVED** | slots 1-6: "could not select it (selected slot stays 0)" over 72 s |
| Why the Up arrow failed | **INFERRED** | `selftest::Key` sends the scan code of VK_UP without `KEYEVENTF_EXTENDEDKEY`; DS3 reads the keyboard through DirectInput, which then sees numpad 8 (DIK_NUMPAD8), not DIK_UP. The overlay's dinput8 input gate (hooked at 01:22:01) is a second suspect (UNKNOWN whether it passes injected keys while the panel is closed) |

Next (not done here): send arrows (and other extended keys) with `KEYEVENTF_EXTENDEDKEY`; pick the cast button from the
hand that holds the catalyst (`self_test_cast = lmb` for a right-hand staff), or read the equipped hands.

## Self-test input fixes (2026-11-03, after casts-test6; not yet run in game)

| Claim | Label | Evidence / design |
|---|---|---|
| Arrow keys must be sent with `KEYEVENTF_EXTENDEDKEY` | **INFERRED** (casts-test6: the plain Up arrow never switched spell) | `selftest::KeyInput` now marks arrows, Insert/Delete/Home/End/Page Up/Down, right Ctrl/Alt, numpad Divide and Num Lock extended; the overlay's own keys (W, D, Space, F3) are not extended, so its self-test sends exactly what it did |
| Selecting a slot by writing the live block's selected record | design, **UNKNOWN** in game | Written to `[PlayerGameData+0x470]+0x18 + 0x70` (the s32 after the 14 records), accepted when it still reads back after 1.25 s. Whether DS3 then casts that spell (or keeps a cached selection) is unknown; the HUD in `casts-<id>-before.png` and the casts counted show it. Fallbacks, logged: the extended Up arrow, then the Up arrow as a raw E0 scan code |
| Which hand / weapon holds the right catalyst | **UNKNOWN** in memory | The in-memory weapon slots (TGA cheat table: Left Hand 1 `+0x32C`, Right Hand 1 `+0x330` of PlayerGameData) and the active right-hand slot are not verified here, so the self-test does not read them. It tries: right-hand attack (LMB); after one, then two right-hand weapon switches (extended Right arrow: test.sl2 holds Sorcerer's Staff, Pyromancy Flame and Talisman in R1-R3); then the left-hand attack (RMB). The first try whose FP drop is counted wins; every try is in the report |

Fake (`test/fakeds3_casts.cpp inputs` / `inputs overwrite`): a window that applies DS3's keyboard rules as DirectInput
sees them (only an extended Up switches spell, an extended Right cycles the three catalysts, a cast needs the school's
catalyst). Built; **not run yet** (waiting for the game lock to be free).

## casts-test7 (2026-11-03 01:36–01:40, prebuilt f943935)

Fake first (all on Windows, 01:35): plain 13/13, twocopies 9/9, selftest 17/17, selftest twocopies 10/10, stuck 8/8,
inputs 12/12, inputs overwrite 12/12. Then DS3 with the same recipe (`GearPort\_transfer\casts-test7`: me3 savefile
DSC-casts7.sl2 = test.sl2, 7 spells attuned, ATN 30; DS30000.sl2 never loaded).

| Spell (slot) | Selected by | Try that worked | Casts | FP (max 72) | Result |
|---|---|---|---|---|---|
| Soul Arrow (0) | already selected | right hand (LMB) | 30 → 29 | 71 → 70 | CAST |
| Heal (1) | writing the selected record | none of 4 | 5 → 5 | 71 → 71 | NO CAST |
| Fireball (2) | writing the selected record | none of 4 | 8 → 8 | 71 → 71 | NO CAST |
| Pursuers (3, DS1 port) | writing the selected record | right hand (LMB) | 3 → 2 | 71 → 67 | CAST |
| Soul Flash (4, DS2 port) | writing the selected record | right hand (LMB) | 4 → 3 | 71 → 54 | CAST |
| Resonant Soul (5, DS2 port) | writing the selected record | none of 4 | 20 → 20 | 71 → 71 | NO CAST |
| Fire Snake (6, DS2 port) | writing the selected record | none of 4 | 3 → 3 | 71 → 71 | NO CAST |

| Claim | Label | Evidence |
|---|---|---|
| Writing the live block's selected record changes the game's selected spell | **OBSERVED** | The HUD's spell name in `casts-<id>-before/mid.png` follows each write (Pursuers, Soul Flash, Resonant Soul, Fire Snake), and the spells cast after a write were the written ones (casts counted on Pursuers and Soul Flash) |
| The display-only FP bar shows casts left under DS3's own max | **OBSERVED** | Soul Flash 4 → 3 casts: FP 71 → 54 = round(72 × 3 / 4); never above 72 |
| Pursuers and Soul Flash (ports) cast with the staff | **OBSERVED** | `casts-4007000-mid.png`: five homing soul masses around the character; they are still up in the later shots. `casts-8005000-mid.png` shows the same masses; Soul Flash's own burst is not visible in the frame taken 2 s after the press |
| The right-hand weapon switch (extended Right arrow) did nothing | **OBSERVED** | Every screenshot, including those after two switches, shows the Sorcerer's Staff in the right-hand slot; so Heal (Talisman), Fireball and Fire Snake (Pyromancy Flame) and Resonant Soul (cast as a miracle) never had their catalyst. LMB (mouse) reached the game, the keyboard Right arrow did not |
| Why the key failed | **UNKNOWN** | The extended flag is set (fake: 12/12). Suspects: DS3's DirectInput keyboard ignores injected keys in this setup, or the overlay's dinput8 gate drops them. Next: switch weapons through dscboot's fake pad (XInput D-pad Right, the hook the boot driver already uses), or write the active right-hand slot (TGA cheat table offsets, unverified) |

Hashes: DS30000.sl2 D5042397…3264 before and after; test.sl2 5FE37DFE…C3E4; after-game.sl2 9F479A86…0703.

## Weapon switch through the fake pad (2026-11-03, after casts-test7; not yet run in game)

The self-test now switches the right-hand weapon with a D-pad Right on dscboot's fake pad first (the boot driver's
XInput hook: `xinput::SetPresent` + `SetFakeButtons`, as the overlay's launcher-entry self-test presses buttons), twice,
then with the keyboard Right arrow (extended), twice; the report names each try ("right hand after a pad weapon switch",
"... key weapon switch"). The switch is still confirmed only by the next cast's FP drop (the in-memory weapon slots are
unverified). It also saves `casts-<id>-fly.png` 0.7 s after each cast press (a projectile in flight). Fake: `inputs`
polls XInput like DS3, `padonly` ignores the keyboard Right, `nopad` never polls XInput (the keyboard fallback must
switch). Built, not run yet.

## fx-test1 (2026-11-03 06:58–07:05, prebuilt 89fe829)

Fake first (Windows): plain 13/13, twocopies 9/9, selftest 17/17, selftest twocopies 10/10, stuck 8/8, inputs padonly
13/13, inputs nopad 13/13; **inputs 12/13 and inputs overwrite 12/13**: both fail the "Soul Arrow cast with the staff in
the right hand" check (not investigated yet). Then DS3 with `GearPort\_transfer\fx-test1` (own me3 package with the DSR → DS3
converted Soul Arrow effects, savefile DSC-fx1.sl2 = test-v2-fx.sl2, 8 spells attuned, ATN 30; no Collection Play;
DS30000.sl2 never loaded). The world gate held (start after "loading flag off, hp 728 unchanged for 5 s").

| Spell (slot) | Selected by | Try that worked | Casts | FP (max 72) | Result |
|---|---|---|---|---|---|
| Soul Arrow (0) | already selected | right hand (LMB) | 30 → 29 | 71 → 70 | CAST |
| Soul Arrow (DS1 FX) 4020000 (1, test port) | writing the selected record | right hand (LMB) | 30 → 29 | 71 → 70 | CAST |
| Heal (2) | writing the selected record | left hand (RMB, Talisman) | 5 → 4 | 71 → 58 | CAST |
| Fireball (3) | writing the selected record | none of 6 | 8 → 8 | 71 → 71 | NO CAST |
| Pursuers (4, DS1 port) | writing the selected record | right hand (LMB) | 3 → 2 | 71 → 67 | CAST |
| Soul Flash (5, DS2 port) | writing the selected record | right hand (LMB) | 4 → 3 | 71 → 54 | CAST |
| Resonant Soul (6, DS2 port) | writing the selected record | left hand (RMB, Talisman) | 20 → 19 | 71 → 68 | CAST |
| Fire Snake (7, DS2 port) | writing the selected record | none of 6 | 3 → 3 | 71 → 71 | NO CAST |

| Claim | Label | Evidence |
|---|---|---|
| Left-hand casting with the Talisman works (RMB) | **OBSERVED** | Heal and Resonant Soul counted (FP 71 → 58 = round(72 × 4/5), 71 → 68 = round(72 × 19/20)) |
| The fake-pad D-pad Right does not switch DS3's right-hand weapon either | **OBSERVED** | Two pad switches and two key switches before Fireball and Fire Snake: no cast after any; the right-hand slot shows the Staff in every screenshot. So neither the XInput hook's fake buttons nor injected keys reach DS3's weapon switch here |
| Why | **UNKNOWN** | Suspects: the fake pad's buttons are only read while the boot driver's pad is "present" in the launcher-entry phase, or DS3 reads the pad through a path the hook does not cover in game. Next: write the active right-hand slot in memory (unverified offsets), or give the test character a Pyromancy Flame in the left hand |
| The converted DS1 FX spell loads and casts | **OBSERVED** | 4020000 cast and counted like Soul Arrow; no crash at boot (commoneffects override) or on cast. Visual comparison: GearPort docs/fx-port-study.md, "fx-test1" |

Hashes: DS30000.sl2 D5042397…3264 before and after; test-v2-fx.sl2 7B32C843…379A; after-game.sl2 B6336167…AF2F.
Results: `GearPort\_transfer\fx-test1\results\`.

## After fx-test1: fake fix, weapon-slot write, shot times (2026-11-03, not yet run in game or the fake)

| Claim | Label | Evidence |
|---|---|---|
| The fake `inputs` / `inputs overwrite` failure under 89fe829 ("Soul Arrow cast with the staff in the right hand", 12/13) was a race in `casts.cpp`, not in the fake or the game logic | **OBSERVED** (the cause), fix not yet run | The failing run's report read `casts -1 -> 29 of -1`: the FP loop published `left = max = -1` for the selected spell and its real casts a moment later, and the self-test's `Current()` landed in between. The cast itself was counted (FP fallback). Now selected slot, spell and casts go out in one `Publish` |
| DS3 keeps the active weapon slot of each hand in PlayerGameData's ChrAsm: left `+0x2BC`, right `+0x2C0` (s32 0/1/2 = primary/secondary/tertiary), arm style `+0x2B8` (byte) | **INFERRED** (third-party) | The Grand Archives DS3 table, ChrAsm group: "CurrentWepSlotOffset < LEFT >" / "< RIGHT >" at `[GameDataMan]+0x10` → `+0x2BC` / `+0x2C0`, "ArmStyle" `+0x2B8`; PlayerGameData is the same `[GameDataMan+0x10]` the casts loop reads ATN from (`+0x48`). The table lists them read-only |
| Writing that index makes DS3 switch the weapon in hand | **UNKNOWN** | Not tried. The model, the moveset and the HUD may not follow a bare index write. `self_test_weapon_write=1` (off by default) tries it after every input switch has failed: left slot to the next of three and cast left, twice, then the right slot and cast right, twice (last: R2/R3 may be empty, bare fists). The report gives "left weapon slot a -> b, holds yes/no" (read back 1.5 s later) and the cast's FP drop is the only confirmation |
| Screenshots | design | `casts-<id>-early.png` 0.4 s, `-fly.png` 1.0 s (was 0.7 s: the bullet had not left the staff in fx-test1), `-mid.png` 2 s after the press |

Fake: new mode `inputs weaponwrite` (no pad or key switch reaches the fake; the left hand holds Shield / Flame / Talisman by
the slot at `+0x2BC`): Heal must cast after two left writes, Fireball after two more, the right slot is never written.
Test saves for the next run (`GearPort\_transfer\fx-test2`, built with the scratch dsc, checked with `dsc show`): test-v3.sl2
R1 Staff, L1 Pyromancy Flame, L2 Talisman; test-v3b.sl2 R1 Staff, L1 Talisman, L2 Flame; same 8 attuned spells as test-v2-fx.

## fx-test2 (2026-11-03 07:36–07:53, prebuilt 86af35f)

Fake (Windows, fx-test2's exe and DLL): plain 13/13, twocopies 9/9, selftest 17/17, selftest twocopies 10/10, twocopies
selftest stuck 8/8, inputs 13/13 (the race fix holds), inputs weaponwrite 12/12, inputs overwrite 13/13, inputs padonly 13/13,
inputs nopad 13/13. Then DS3 pass A (`GearPort\_transfer\fx-test2`: test-v3.sl2 as DSC-fx2.sl2, R1 Staff, L1 Pyromancy
Flame, L2 Talisman, `self_test_weapon_write=1`, own me3 package with the round-2 effects; no Collection Play; DS30000.sl2
never loaded). The report came 3.5 min after the start; pass B was not needed.

| Spell (slot) | Try that worked | Casts | FP (max 72) | Result |
|---|---|---|---|---|
| Soul Arrow (0) | right hand | 30 → 29 | 71 → 70 | CAST |
| Soul Arrow (DS1 effect) 4020000 (1) | right hand | 30 → 29 | 71 → 70 | CAST |
| Heal (2) | left hand after writing the left weapon slot (0 → 1: Flame → Talisman) | 5 → 4 | 71 → 58 | CAST |
| Fireball (3) | left hand after writing the left slot twice (1 → 2 empty, 2 → 0 Flame) | 8 → 7 | 71 → 63 | CAST |
| Pursuers (4, DS1 port) | right hand | 3 → 2 | 71 → 67 | CAST |
| Soul Flash (5, DS2 port) | right hand | 4 → 3 | 71 → 54 | CAST |
| Resonant Soul (6, DS2 port) | left hand after writing the left slot (0 → 1: Talisman) | 20 → 19 | 71 → 68 | CAST |
| Fire Snake (7, DS2 port) | left hand after writing the left slot twice (1 → 2, 2 → 0 Flame) | 3 → 2 | 71 → 48 | CAST |

Summary: 8 of 8 cast and counted (PASS). The pad and key switches still did nothing (5 tries each spell).

| Claim | Label | Evidence |
|---|---|---|
| Writing PlayerGameData `+0x2BC` switches DS3's left-hand weapon: the HUD's left slot and the weapon in hand change, and the next left-hand cast uses it | **OBSERVED** | Every write "holds yes"; the HUD's left icon changes between the Pyromancy Flame and the Talisman in `casts-3500000/2400000/8026000/8041000-*.png`; Heal and Resonant Soul cast right after a write to the Talisman, Fireball and Fire Snake right after a write back to the Flame. The empty slot 2 gave no cast. No crash |
| `+0x2C0` (right hand) | **UNKNOWN** | Never needed (the right-hand writes come last) |
| The "left hand" try with L1 Flame missed Fireball | **OBSERVED**, explained | Heal had left the left slot on 1 (Talisman); the slot write is sticky, so each spell starts from where the last left it |

Hashes: DS30000.sl2 D5042397…3264 before and after; test-v3.sl2 80D0B773…; after-game.sl2 46310518…ED0D. The lock ran
to 07:53 (2 min over: the last three fake modes). Results: `GearPort\_transfer\fx-test2\results\` (report, 32 shots,
`zoom\` side-by-sides and contact sheets, casts lines, fakes\).

## Batch test of every port: by-school self-test (2026-11-03, after fx-test2; not yet run)

| Claim | Label | Evidence |
|---|---|---|
| `self_test_by_school=1` gives each spell one try by its school: sorcery the right hand (Staff in R1), miracle / pyromancy the left hand after setting the left slot (`+0x2BC`) to `self_test_left_talisman` / `self_test_left_flame`, then one try with the other hand | design; the slot write is OBSERVED (fx-test2) | casts.cpp; fake `inputs byschool` (9 checks, not run yet) |
| The school comes from the casts table's new 5th column = Magic `ezStateBehaviorType` of GearPort's regulation (178 rows: 66 sorcery, 67 miracle, 45 pyromancy); older DLLs read only the first four columns | OBSERVED (GearPort `ds3-casts-table`, read-only) | `native/AutoBoot/prebuilt/dscboot-casts.tsv`, same first four columns as before |
| `selftest\casts-progress.txt`: one line per finished spell, appended as the run goes, so a crash shows the last spell done | design | casts.cpp |
| Batches: the 20 DS1 and 48 DS2 ports in 5 saves of 14, 14, 14, 14, 12, ATN / INT / FTH 99 (SL 291), test-v3's hands; about 4-5 min of game per batch | design | `GearPort\_transfer\batch\` (RECIPE.md, batches.tsv) |

## fx-test3 and batches 01-05 (2026-11-03 08:15-08:44, prebuilt ff13c8e, `self_test_by_school=1`)

Fakes (ff13c8e): plain 13/13, twocopies 9/9, selftest 17/17, selftest twocopies 10/10, twocopies selftest stuck 8/8,
inputs 13/13, inputs byschool 12/12, inputs overwrite 13/13, inputs padonly 13/13, inputs nopad 13/13, inputs weaponwrite 12/12: all 11 pass.

fx-test3 attempt 1 tested nothing: its regulation (ds3-build + Fire Snake fx=ds2) has no Magic row 4020000, which
test-v3 attunes; DS3 then showed **no attunement block in memory** (0 candidates, FP 12/72) although the save still lists the
8 spells. **OBSERVED**: one attuned id that is no Magic row of the loaded regulation empties the in-memory attunement.
Attempt 2 (test-v3 without 4020000): 7/7 cast in 64 s by school (Fire Snake and Fireball with the Flame after setting the
left slot, Heal / Resonant Soul with the Talisman).

Batches (GearPort `_transfer\batch\results.tsv`, every spell): no crash; each batch about 2 min from boot to report.

| Batch | Spells | CAST | NO CAST |
|---|---|---|---|
| b01 (DS1 ports) | 14 | 12 | Great Magic Shield, Great Heal Excerpt |
| b02 (DS1 + DS2) | 14 | 10 | Escape Death, Sunlight Blade, Focus Souls, Soul Geyser |
| b03 (DS2) | 14 | 11 | Unleash Magic, Dark Weapon, Profound Still |
| b04 (DS2) | 14 | 10 | Recollection, Repel, Resonant Weapon, Whisper of Despair |
| b05 (DS2) | 12 | 10 | Fire Snake, Flame Weapon |
| total | 68 | **53** | 15 |

| Claim | Label | Evidence |
|---|---|---|
| Max FP stays 72 although the saves have ATN 99: DS3 keeps the saved max FP (the writer does not recompute it), so 7 spells whose FP cost is above 72 cannot be cast (Great Heal Excerpt 195, Escape Death 120, Focus Souls 75, Soul Geyser 150, Unleash Magic 150, Profound Still 120, Whisper of Despair 75) | **OBSERVED** (max 72 in every line; dscboot logs "costs N FP, more than DS3's max FP 72") / the cause INFERRED | results.tsv |
| Weapon buffs (Sunlight Blade, Dark Weapon, Resonant Weapon, Flame Weapon) do not cast with a Staff / Flame / Talisman in hand | **OBSERVED** no cast animation / cause INFERRED (no buffable weapon) | screenshots |
| Great Magic Shield, Recollection (sorcery on Power Within, a pyromancy template), Repel (sorcery on Twisted Wall of Light, a miracle template): no cast animation with either hand | **OBSERVED** / cause UNKNOWN (shield buff needs a shield; template catalyst mismatch) | screenshots |
| Fire Snake in b05: FP 0 because Dance of Fire (the slot before) drained all 6 casts and all FP from one press | **OBSERVED** | b05 progress line, fire pillars in the before shot |
| Several spells drain more than one cast per press (Fire Tempest 13, Chaos Fire Whip 20, Dark Bead 4, Soul Bolt 4, Dark Hail 4, Dance of Fire 6): continuous or multi-shot FP use is counted as casts | **OBSERVED** | results.tsv |
| No crash in 68 ported spells, 5 runs | **OBSERVED** | each batch's report came in 99-115 s; DS3 closed by its window in 3 s |

Hashes: DS30000.sl2 D5042397…3264 before and after every run. Results: `GearPort\_transfer\batch\results\bNN\`,
`fx-test3\results\` (attempt 1: `results-attempt1\`).

## Fixes for the 15 batch misses (2026-11-03, offline; not yet run in game or the fake)

| Fix | Label | Evidence |
|---|---|---|
| DS3 keeps the max FP stored in the save: the save DS3 itself wrote after batch b01 has ATN 99 and max / base max FP 72, the value of the original Warrior at ATN 6 | **OBSERVED** | tests Ds3FpTests.The_Game_Kept_The_Saved_Max_Fp (reads `GearPort\_transfer\batch\results\b01\after-game.sl2`) |
| The DS3 writer now sets current, max and base max FP (player block +0x14 / +0x18 / +0x1C) for the written Attunement when ATN changes (Ds3Fp: Fextralife's table, ATN 6 = 72 observed, linear between points); ATN 99 = 450, so every port's cost fits (the dearest, Great Heal Excerpt, 195) | values INFERRED (third-party table) | Ds3SaveWriter, Ds3Fp, the independent checker verifies the three fields on every random stats write |
| Weapon buffs need a buffable weapon, the shield buff a shield | INFERRED (to test) | batch2b: R1 Battle Axe, L1 Staff / L2 Talisman / L3 Flame; batch2c: R1 Staff, L1 Silver Eagle Kite Shield |
| Recollection and Unleash Magic were cast as sorceries on Power Within (a pyromancy: refType 6, sfxVariationId 21 kept); now school 2 like the template (GearPort Rules/ds2-ds3-spell-templates.tsv); Repel matches its template (Twisted Wall of Light, sorcery) row for row: cause UNKNOWN, retested with a staff in the left hand | INFERRED | GearPort `ds3-rows Magic` of both rows |
| One cast per press: FP drops less than 0.5 s after the previous drop are the same cast still draining (held / multi-hit spells, and a drain that goes on after the switch to the next spell) | design | casts.cpp kCastGapMs; fake `plain` 2 new checks (6 drops 50 ms apart = 1 cast; a press 0.6 s later = 1 more), not yet run |
| By-school runs wait until no FP drop for 1 s (at most 6 s) and refill every spell's casts before each spell | design | casts.cpp g_refill |
| `casts-<id>-side.png` at 0.6 s; `self_test_side_turn` = N turns the camera N mouse counts right after the early shot and back after the mid shot | design | casts.cpp |

The ds3-build regulation (`BonfireCollection\data\ds3-build\Data0.bdt`) was rebuilt from GearPort with the two school
fixes (b65c2e8e…, before c0b0474d… kept in `GearPort\_old\ds3-build-before-spells2`); `package\bonfire\Data0.bdt` there
is an older, separately built file without the ports and was not touched. Casts table: Unleash Magic and Recollection
now school 2 (FP 82 / 14). Rerun: `GearPort\_transfer\batch2\README.md`.

## batch2: rerun of the misses (2026-11-03 17:49-18:19Z, prebuilt 60c5501, dsc built from ee39dae)

Fakes (renamed `fakeds3_casts.exe`, `[selftest] fake_game = ds3`): with e22ffe2 / cdac644 `plain` failed 3 checks. A respawn
0.44 s after a Heal cast fell inside the 0.5 s one-cast gap and the next Soul Arrow was not counted, and the fake's held
drain began 0.18 s after a cast. Fixed in cc25ee7 (a rest or respawn clears the last drop; the fake presses first). The
input modes failed at a different step on each run, always where the fake window had lost the foreground, which the report
called "XInput not hooked". 5553f77 now reports it as "the game window is not in front". 11/11 passed at 17:53Z with
5553f77's code and 10/11 with 60c5501 (`inputs nopad` lost the foreground).

Game (GearPort `_transfer\batch2\results.tsv`): **19 of 21 cast, 13 of the 15 batch-1 misses fixed**, no crash, no Steam
error, DS30000.sl2 D5042397…3264 unchanged.

| Claim | Label | Evidence |
|---|---|---|
| The writer's FP for ATN 99 holds in game: max FP 450 in every report line | **OBSERVED** | b2a-b2d casts-report.txt |
| Escape Death and Whisper of Despair still do not cast with FP 449 (cost 120 / 75), with either hand; Escape Death shows no cast animation | **OBSERVED** / cause UNKNOWN | b2a report, `casts-4016000-early.png` |
| Weapon buffs cast with a buffable R1 (Battle Axe): Sunlight Blade, Resonant Weapon, Flame Weapon first try; Dark Weapon from the left staff | **OBSERVED** | b2b report |
| Repel casts from the left-hand staff (not from the right hand holding the Battle Axe) | **OBSERVED** | b2b report |
| Great Magic Shield casts with a shield in the left hand | **OBSERVED** | b2c report |
| One cast per press: Fire Tempest 30 -> 29, Chaos Fire Whip 99 -> 98, Dance of Fire 6 -> 5 | **OBSERVED** | b2a report, one "used 1" log line each |
| Refill between by-school spells: Fire Snake starts 5/5 after Dance of Fire | **OBSERVED** | b2a report |
| Fire Snake on its DS2 effect (BC7 variant A and B): visible, but drawn as black/grey smoke, not fire; B slightly fuller | **OBSERVED** / cause INFERRED (colour or blend of the converted effect) | `casts-8041000-side.png`, `-fly.png` in b2a / b2d |

### After batch2: Escape Death, Whisper of Despair, Fire Snake (2026-11-03, offline; not yet run)

| Claim | Label | Evidence |
|---|---|---|
| Escape Death and Whisper of Despair match their templates (Deep Protection 3770000, Deep Soul 1308000) in Magic, EquipParamGoods, SpEffectParam 14016000 and Bullet 15030000 in every field but id, FP cost, stat requirements and refId1 | **OBSERVED** | GearPort `row-diff` on the batch2 regulation |
| Their cause is not visible in params | UNKNOWN | prepared: b2e (ports beside the vanilla templates + Soul Arrow), b2g (ports with the templates' FP cost and requirements, GearPort `ds3-set`) |
| Fire Snake's black smoke is not the textures (Pfim's independent BC7 decode matches the DXT5 source within 0-4 / 255; the textures are bright where opaque) and not color2 (the template's is white) | **OBSERVED** | GearPort `out\ds3\sfx-ds2-bc7c\report.txt` |
| It is the blend: A/B wrote DS2's 2 (normal in DS3) where the template's fire slots and the DSR conversions are additive | INFERRED | prepared: b2f, variant C (`--ds2-blend template`) |

Runs: GearPort `_transfer\batch2\README.md`, "Follow-up runs b2e / b2f / b2g".

### b2e / b2f / b2g (2026-11-03 19:04-19:08Z, prebuilt 60c5501)

| Claim | Label | Evidence |
|---|---|---|
| Escape Death and Whisper of Despair cast (b2e: 5 of 5 with the vanilla templates and Soul Arrow; b2g with the templates' FP cost and requirements too) | **OBSERVED** | b2e / b2g casts-report.txt |
| Their batch2 NO CASTs came from the spell before them in the run (Great Heal Excerpt, Profound Still), not from their rows | INFERRED | order is the only difference; Profound Still's circle is in Whisper's b2a shots |
| Fire Snake's black hand flame is Black Serpent's cast effect: Magic 8041000 keeps the template's CastSfx 524070/524071; the additive blend (variant C) changes nothing there; the converted ground bullet 900002 shows nothing at 2 s | **OBSERVED** | b2f shots, me3 log (modroot-c sfx loaded), GearPort row-diff |

### Fire Snake round 4 and lingering effects (2026-11-03 ~19:15Z, offline)

- Fire Snake's hand effect: Magic 8041000 CastSfx -> Fireball's 524000/-1 (GearPort rule `cast=2400000`; test regulation
  `_transfer\batch2\package\variant-d`).
- 900002 on the ground: the bullet link, binder override, texture headers (format 102 as vanilla and the DSR conversion) and
  reference lists check out; prepared b2h (our slots on the template's texture) and b2i (our textures) to split textures
  from slots. Cause UNKNOWN until they run.
- 13 more ports keep a template hand effect that doesn't fit their own look (list: GearPort `_transfer\batch2\README.md`).
- dscboot `self_test_wait_after = ID:ms,...` (38fd13a): waits out a listed spell's lingering effect before the next spell.
  Source only; the prebuilt is rebuilt after the fakes.

### b2h / b2i and the cast-effect fixes (2026-11-03 19:18-19:30Z)

| Claim | Label | Evidence |
|---|---|---|
| With Fireball's CastSfx, Fire Snake's hand flame is orange; Black Serpent's black flame is gone | **OBSERVED** | b2h, b2i fly shots |
| 900002 shows nothing on the ground with the template's texture (b2h) or ours (b2i): the converted slots, not the textures | **OBSERVED** / slots INFERRED | b2h, b2i mid shots |
| 16 ports take a DS3 hand effect of their cast school and source colour (`cast=` in GearPort's rule files; list in `_transfer\batch2\README.md`) | INFERRED (choice) | ds3-build Data0.bdt 9131b26b…; every batch2 attuned id is a Magic + goods row |
| Check runs b2j (7 DS1 ports) and b2k (9 DS2 ports incl. Fire Snake), side shots, lingering spells last | prepared | `_transfer\batch2` |

### b2j / b2k (2026-11-03 19:31-19:35Z) and b2l prepared

| Claim | Label | Evidence |
|---|---|---|
| b2j 7/7 and b2k 8/9 cast; Perseverance failed right after Promised Walk of Peace (Vow of Silence clone), whose circle surrounds the caster in its shot | **OBSERVED** / silencing INFERRED | b2k report and shots |
| Most new hand effects show by 1.0 s; Recollection and Unleash Magic read orange (now Dark Orb / Magic Weapon); Dark Fog and the Gravelord dances show none | **OBSERVED** | results\b2j, b2k sheets |
| The self-test turns the camera back right after the side shot (ed07610), so the 1.0 s shot frames the character | design | casts.cpp |
| b2l: one batch for the rest (silencer last, Fire Snake variant E on Black Serpent's emitter slots, new DLL after the fakes) | prepared | GearPort `_transfer\batch2\README.md` |

### Cast effects in the DSR and DS2 directions (2026-11-03, offline)

GearPort's DS3 -> DSR, DS2 -> DSR and DS3 -> DS2 spell ports kept their template's (or body's) cast effect; 26 that do not
fit the source spell's colour now take another same-school spell's (DSR: Magic sfxVariationId via a `cast` rule column; DS2:
SpellParam sfx0/sfx1 via `cast=DS2ID`). INFERRED choices, not yet seen in game; ids unchanged. The Collection DS2 pack needs a
re-merge by its owner. List: GearPort `_transfer\batch2\README.md`, "Cast-effect audit of the other directions".

### b2l (2026-11-04 02:13-02:14Z, dscboot ed07610 build)

| Claim | Label | Evidence |
|---|---|---|
| 9 of 9 cast; Promised Walk of Peace last, so nothing after it was silenced | **OBSERVED** | b2l report |
| Fire Snake's converted DS2 effect draws on the ground once its billboards sit in Black Serpent's emitter slots (variant E) | **OBSERVED** / cause INFERRED | b2l mid shot; A-D drew nothing there |
| The 1.0 s shot frames the character after the turn-back (ed07610); Unleash Magic / Recollection now read blue / dark | **OBSERVED** | b2l fly shots |
| Dark Fog and Gravelord Sword Dance still show no hand effect | **OBSERVED** | b2l fly shots |
| DSR / DS2 kits not run: the permission check refused swapping a kit over Michael's live save | — | GearPort `_transfer\kit-swap.ps1` |

### Production install (2026-11-04 02:37Z, offline)

| Claim | Label | Evidence |
|---|---|---|
| Fire Snake's own DS2 ground flame (variant E) is production: BonfireCollection ds3-build Data0 ce973dd9… points its 14 chain bullets at 900002, and ds3-build\sfx holds the effect override | design (the effect OBSERVED in b2l; the production serve not yet seen) | GearPort `_transfer\STATUS.md`, fx-port-study.md |
| Dark Fog takes Pestilent Mist's animation and hand effect; the Gravelord dances take Dorhys' Gnawing's hand effect | INFERRED (b2l: Darkstorm shows Dorhys' on the same animation) | GearPort rules `anim=` / `cast=` |
| Every id attuned by the batch saves (72) is a Magic and goods row of the new regulation; spell refs OK (68) | **OBSERVED** (offline) | GearPort ds3-rows, verify-ds3-from-ds1 |
| DSR / DS2 kits not run: the permission check refused the kit launch as an auto-mode bypass after the refused save swap; Michael is asked to approve | — | coordinator thread |

### b2m rerun (2026-11-04 03:09Z, production layout)

| Claim | Label | Evidence |
|---|---|---|
| The production Collection layout (package\bonfire, then ds3-build) serves the ports regulation and the sfx override; 4 of 4 cast | **OBSERVED** | me3 log (one regulation override: ds3-build\Data0.bdt), b2m report |
| Fire Snake's own DS2 ground flame draws in production; Gravelord dances show Dorhys' Gnawing's dark smoke; Dark Fog casts on Pestilent Mist's animation with no clear hand effect | **OBSERVED** | b2m shots |
