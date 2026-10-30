# DS3 casts per spell (dscboot `[casts]`)

Decision (Michael, 2026-10-30): DS3 follows DSR and DS2. Each spell has its own casts and takes attunement slots, and
FP is no longer a shared pool. Design and the per-spell table: /mnt/project-files/spells/ (Claude Doc "Spells, casts and
Estus across DSR, DS2 and DS3"), GearPort `Rules/spell-standard.tsv`.

## How it works

- GearPort `ds3-spells` (run after the other ds3-from-ds1 steps) sets weapon arts to 0 FP (`SwordArtsParam
  useMagicPoint_L1/L2/R1/R2`, 700 values) and the standard's slot sizes in `Magic`, and writes `out/ds3/dscboot-casts.tsv`:
  Magic id, casts at ATN 30, FP cost (`refIdFpCost1` of that regulation), name.
- `casts.cpp` polls every 4 ms. For the selected spell it holds FP = casts left × FP cost and max FP = max casts × cost + 1.
  The game's own check stops a spell with no casts left (FP 0 < cost). A drop of FP is counted as round(drop ÷ cost)
  casts (at least 1), so a per-tick spell like Fire Surge spends one cast per tick.
- Max casts = casts × the ATN factor (×0.6 at ATN 10, ×1.0 at 30, ×1.25 at 50, ×1.5 at 99, linear between). When ATN
  rises, a spell gains the casts its max gained.
- Refill: FP is held one below max, so when the game itself puts FP at max with full HP (bonfire rest), every spell is
  refilled. After the player was gone (death, warp, load) and comes back with full HP and FP, likewise.
- If the game keeps resetting max FP (50 frames in a row), the bar switches to full = casts left, empty = none.

## Evidence

| What | Status | Source |
|---|---|---|
| WorldChrMan pattern, PlayerIns at +0x80 | observed by others | SoulMemory (games.cpp uses it already) |
| GameDataMan pattern `48 8b 05 ? ? ? ? 48 85 c0 ? ? 48 8b 40 ? c3` | observed by others | SoulsGym `core/data/darksouls3/addresses.yaml` (MIT) |
| HP +0xD8, max HP +0xDC, SP +0xF0/+0xF4 at `[[[WorldChrMan]+0x80]+0x1F90]+0x18` | observed by others | SoulsGym |
| FP +0xE4, max FP +0xE8 | **inferred** from that layout (HP, max, base max, FP, max, base max, SP); checked at run time (FP ≤ max ≤ 5000) | — |
| Attributes at `[GameDataMan]+0x10` +0x44 (VGR, ATN at +0x48) | observed by others | SoulsGym |
| Attunement block: 14 × (u32 spell id, u32), then s32 selected | the save's layout (Ds3SlotLayout); its place in memory is **found by scan** (PlayerGameData +0..0x3000, and 0x200 into each object its first 0x1000 bytes point to); must match exactly once; empty = 0xFFFFFFFF | — |
| Rest refills FP to max with full HP | **inferred** | — |
| Max FP stays as written between frames | **unknown**; the fallback mode covers it | — |

Offline: `test/fakeds3_casts.cpp` under Wine, 9/9 checks. Not run in the real game yet. The first real session's
`dscboot.log` lines starting `casts:` settle the unknowns (block offset, ready line, uses, rests).
