# DSR: attuning ported spells from the overlay (design, 2026-11-07)

Why: DSR's bonfire Attune Magic lists only vanilla spells; GearPort's ports (and exact copies of vanilla rows under new ids)
are held but never listed. Seven kit boots (p11-p17, docs/research/dsr-attunement.md) narrowed but did not find the filter.
Ports attuned through the save (the DSR writer) cast in game. This page lets the player attune them while playing.

## The live attunement block (DSR 1.03.1; disassembly of a copy of the exe)

| Fact | Evidence | Label |
|---|---|---|
| `[0x141C8A530] -> +0x10 -> +0x280 -> [+0x198]` is the attunement object (the slot-bar code at 0x1406FE1A0 loads it this way, then calls ClearSlot with the menu's chosen slot `[menu+0x208]`) | disassembly | OBSERVED (the names GameDataMan / PlayerGameData for the first two links are INFERRED) |
| 12 pairs `{s32 id, s32 uses*3}` at object + 0x18, empty `(-1, 0)`; s32 selected pair at object + 0x78 | 0x14075318F, 0x140753210, 0x140753260, 0x1407532F0, 0x1407534A0 all index `obj+0x18+8i` (i <= 11) and `obj+0x78` | OBSERVED |
| Resting refills: `uses*3 = Magic.maxQuantity (row +0x18, s16) * 3` for every used pair (0x14075318F) | disassembly; matches every game-written save (p9-p13) | OBSERVED |
| ClearSlot / RemoveSpell write `(-1, 0)` and call Compact (0x1407534A0): pairs packed to the front in order, the selection follows its spell id; when that spell is gone 0x140753680 picks another | disassembly | OBSERVED; what 0x140753680 picks is INFERRED (model: the first used pair) |
| Same shape as the save (character entry +0xE364 / +0xE3C4), and a writer-made save loads attuned (p12, p13) | kit boots | OBSERVED |
| Whether anything else caches the attunement (the HUD's spell, slot totals) and needs a refresh after a write | | UNKNOWN (test in game: write, then open the menu and the HUD) |
| How to tell "the player is resting at a bonfire" from memory | | UNKNOWN (next RE: the bonfire talk state of t100001.esd / the menu state that opens Attune Magic) |

## The page

- Overlay page "Attune" (DSR only), next to the existing overlay pages; it never pauses the game (the overlay draws over
  the running game, as today).
- Lists every held spell once (goods records 3000-5999, ports included) with school, slot cost, uses, requirements and
  whether it is attuned; a slot bar shows used / available (DS1 table from Attunement, +1 per Seance ring).
- Actions: Attune (the next free pair, full uses = maxQuantity * 3, selection moves to it if none) and Remove (ClearSlot +
  Compact). Both are refused unless the player is resting at a bonfire, as the game's own menu; the rows say why
  (`dsr_attune_model.cpp` Blocked).
- Spell data at run time: the Magic row through the game's Magic getter (0x14052D470, by id) for maxQuantity (+0x18) and
  the other fields; names from the item texts the overlay already reads.
- Writes: the 12 pairs then the selected index, only a packed block with a valid selection (`WriteBlock` refuses anything
  the game never leaves), read back and compared.

## Code (branch dscboot-attune-overlay, not master)

`native/AutoBoot/src/dsr_attune_model.{h,cpp}`: the chain, read / write, Compact, Attune / Remove with refusals, the page
rows. `test/dsr_attune_model_test.cpp`: a fake address space with the chain; 35 checks pass. Not yet: the overlay page
(overlay.cpp is shared, so the page goes in its own file and a small hook-up there), the bonfire detector, the
in-game check.
