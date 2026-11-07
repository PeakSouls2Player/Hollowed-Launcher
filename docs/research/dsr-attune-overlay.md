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

## Kit boot p18 (2026-11-07, branch d2261a3, prebuilt md5 1FAC8566…): the page works in game

| Finding | Evidence | Label |
|---|---|---|
| With [attune] page = 1 the refill hook, the Magic getter and 191 names loaded; F1 at the bonfire opened the panel with only the ATTUNE tab | p18 dscboot.log "attune_page: ready", "overlay: opened"; shot 03-panel | OBSERVED |
| The rest detector said "resting: yes" when the player sat (refill + talk menu) and "no" once the game's Attune Magic replaced the talk menu | log | OBSERVED |
| The page read the live block, stats (ATN 52) and every held spell: the 3 attuned (Floating Chaos, Lightning Arrow, Soul Arrow, uses 4 / 6 / 30), the 10 DS3 ports, the vanilla spells and both Soul Arrow copies; slots 3 / 10 | shot 03-panel | OBSERVED; so the stat offsets (save less 0x50) hold |
| Attune on Snap Freeze (a port) wrote the block and read it back equal; the page showed it attuned with 9 uses, slots 4 / 10; the game's menu under the panel did not react to the click | log "attuned Snap Freeze; written, read back equal"; shot 04 | OBSERVED |
| The game's own Attune Magic then showed Snap Freeze in its slot bar (4th, 9 uses) | shot 06-native-attune | OBSERVED |
| After leaving, Snap Freeze was selected (wheel) and cast: uses 9 -> 8, its cloud effect | shots 09, 10, 10b | OBSERVED |
| The goods / Magic accessor hooks placed after the world (p17's control) saw no call either, through the game's Attune Magic: those accessors are not used while playing; p17's early hooks were not undone | log | OBSERVED |

So a player can attune GearPort's ports at a bonfire from the overlay. The game's own list still shows only vanilla spells
(its filter is still UNKNOWN; not needed for this path).

## Code (branch dscboot-attune-overlay, not master)

`native/AutoBoot/src/dsr_attune_model.{h,cpp}`: the chain, read / write, Compact, Attune / Remove with refusals, the page
rows, the Magic row (maxQuantity, slots, requirements, school at +0x22), the rest detector.
`test/dsr_attune_model_test.cpp`: a fake address space with the chain; 49 checks pass.

`native/AutoBoot/src/attune_page.{h,cpp}`: the refill hook, the Magic getter, the names, the page. The page is drawn in
the panel's own look (title font, gold rule, ember slot diamonds, plates for rows like the start-menu entry), as two
sections, ATTUNED and SPELLS HELD; every row is a selectable plate, so the pad (D-pad / stick, A to attune or remove) and
the mouse both drive it. A blocked row says why.

F1 and the start-menu plate (overlay.cpp): in DSR they open the Collection launcher as before, except while the player
rests at a bonfire (`attune_page::OfferPanel`). There F1, the plate, or the pad's `[attune] pad_button` (View / Back,
0x0020) open the overlay's own panel with the ATTUNE tab and a "Collection launcher" button that opens the launcher.
The open panel blocks the game's input the same way as the DS3 panel (WndProc drops input, `xinput::SetBlockGame`,
`gamegate::SetClosed`); B / Esc / F1 close it.

Shipping: the launcher writes `[attune] page = 1` for DSR (`AutoBootSettings.DsrAttune`, on by default for DSR) and
stages `dscboot-spells.tsv` next to the DLL (`GameBooter.SpellNames`), from `native/AutoBoot/prebuilt/` like the DS3 casts
table. The table is made with GearPort `dsr-spell-names out\dsr\msg\ENGLISH\item.msgbnd.dcx <out>` (189 names from
GearPort's DSR build, 2026-11-07).
