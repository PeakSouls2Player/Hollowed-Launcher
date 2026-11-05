# Difficulty tiers

Decision doc (Claude Doc): https://claude.ai/artifact/YVM7FMz98HdX3h9qEE3SyX

## Decided (Michael, 2026-10-30)

- Every area of DSR, DS2 SotFS and DS3 has a shared tier 1-10. The launcher shows the character's tier and lists the
  areas of all three games by tier, with the bonfires the character has lit (Bonfires page).
- Default preset **Off**: enemies stay vanilla, tiers are only shown. **Scaled** (area rises to the character's tier
  minus one) and **Hard** (to the character's tier) are opt-in, single-player only, and only ever make an area harder.
  Online play always uses the area's own tier. **Tiered** tunes areas so a tier means the same in all three games.
- Character tier = the higher of the level tier (launcher level bands) and the gear tier (best weapon upgrade share);
  it doubles as the future PvP bracket.
- In game, the area-name banner gets a second line "DIFFICULTY LEVEL 3 ZONE" in the tier's colour
  (`TierStyle`, colours shared with the launcher).

## How the tiers were measured

DSR and DS3 scale every area themselves: each enemy's NpcParam row carries an area SpEffect (DSR 7003-7015, DS3
7010-7140) whose `maxHpRate`, attack and defense rates multiply the enemy. DSR runs from 1.2x HP (Undead Burg) to 2.7x
(Kiln), DS3 from 1.116x (High Wall) to 4.516x (Kiln). Tier = 1 + round(7 x ln(rate) / ln(that game's Kiln rate)), so
each base game spans tiers 1-8. Hubs stay at 1; DSR's Oolacile measures 7 and is floored at 8 because it is reached late.
DS3's DLC maps are not in BonfireCollection's unpacked data, so Ariandel (9) and the Dreg Heap / Ringed City (10) are
not measured.

DS2 has no area multiplier (each area has its own EnemyParam rows). Median enemy HP and souls per area disagree with the
known progression (Brightstone Cove measures as tier 2, Heide's Tower as 6), so DS2 keeps the hand placement and the
measured value is listed beside each area in `data/difficulty/area-tiers.tsv`.

Raw measurements and the survey tool (cloud-only, uses a SoulsFormats build that tolerates DS2's padding bits) are in
the project files under `difficulty/`.

## Data

- `data/difficulty/area-tiers.tsv`: one row per area: game, tier, draft tier, level band, measure, value, source
  (map and SpEffect), DS2 bonfire ids, note.
- `data/difficulty/bonfires.tsv`: DS2 bonfires (MapObjectBonfireParam id; lit when the save's bonfire level is > 0) and
  DS3 bonfires (BonfireWarpParam row and its lit event flag, names from the game's menu text). DSR bonfires are not
  listed yet: their lit flags are not decoded.
- Checked on Michael's saves: DS3 "MWP" reads Firelink Shrine, Cemetery of Ash, Iudex Gundyr, High Wall of Lothric and
  Tower on the Wall as lit (matches save-ds3.md). DS2's bonfire table also holds ids 40050-48150 that no row name
  covers; they are kept in `BonfiresLit` and ignored by the browser.

## Game file writer (built 2026-10-30, Michael: "Yes, with backups")

`Core/Difficulty/AreaScaling.cs` (`DifficultyWriter`), run by `Launch/DifficultyStep.cs` before every Collection launch
of DSR or DS3 (never Classic).

- Files: the mod's SOURCE files, edited before the session mount (docs/research/mod-mount.md): DSR GearPort's
  `out\dsr\param\GameParam\GameParam.parambnd.dcx` and `msg\ENGLISH\item.msgbnd.dcx` (hard-linked into the install for the
  session), DS3 the last me3 package holding `Data0.bdt` / `msg\engus\item_dlc2.msgbnd.dcx` (Bonfire's ds3-build).
  `DifficultyStep.FilesFrom(ModSources, game)`; the step runs before the mount step. The vanilla game folder is never
  edited (it is the resting state, and online/Classic play it). Files are overwritten in place so a live hard link
  follows.
- Enemy scaling: only the area SpEffect rows (DSR 7001-7015, DS3 7000-7170 as listed in `AreaScalingRules`; Smithbox names them "Area Scaling - <area>" / "Level Scaling - <area>"; the Black Phantom rows 7100/7300 and DS3's NG+ rows 7400+ are left alone), fields
  maxHpRate, the four (DS3: five) AttackPowerRate and DiffenceRate fields and staminaAttackRate. A row of tier r raised
  to tier t is multiplied per field by K^((t-r)/7), K = that field's value in the Kiln row (DSR 7015, DS3 7140), so the
  game's own curve is followed. Harder only. Only those rows' bytes change: the rows are spliced back into the param as
  read (SoulsFormats' full rewrite of a DS3 param is not byte for byte).
- Banner: every place-name FMG entry (`地名*.fmg`, `Place_name*`) whose name matches an area in area-tiers.tsv gets
  "\nDIFFICULTY LEVEL N ZONE" (effective tier). Colour tags (`<font color>`) are supported but off: not yet seen in game.
- Presets: Off puts everything back. Tiered = banner only. Scaled/Hard = scaling and banner. An online launch keeps the
  banner at each area's own tier and puts the rows back.
- Layering: other tools rewrite the same DSR files (GearPort, item standard, spells). The ledger
  `<launcher data>\difficulty\<game>.json` (AppDataPaths.Difficulty) keeps each touched value's original and what was written; a value
  that is no longer what was written was changed by someone else and becomes the new original. No whole-file restore
  ever. The first write of a file copies it once to `<file>.before-difficulty`.
- DS3 DLC tiers measured from their named rows (Ariandel 7150 = 4.466 -> 8, Dreg Heap 7160 = 5.25 -> 9, Ringed City
  7170 = 5.417 -> 9). No shipped area reaches tier X in any game; X is only reached by Scaled/Hard.
- Known gaps: enemies with no area row at all are not raised; DS3 NG+ adds its own 7400+ rows on top (not adjusted);
  files stay as last written if a game is started outside the launcher.
- Tests: `DifficultyWriterTests` round-trips copies of the installed files (data/saves/gamefiles, gitignored): Hard at
  tier 10 raises every row, re-apply writes nothing, a reinstall is not scaled twice, online and Off give the param back
  byte for byte and the names as shipped.

## DS2 enemy HP, damage and banner (built 2026-11-03)

`Core/Difficulty/Ds2Scaling.cs`. DS2 has no area SpEffect rows, so Scaled/Hard raise enemy HP in the pack's regulation
(`<Ds2Pack>\title\enc_regulation.bnd.dcx`, the file the boot DLL serves; never the game folder), and every preset but
Off adds the banner through a `<Ds2Pack>\gamedata\menu\text\english\mapname.fmg` (the loader's vfs serves pack files
under gamedata\ in place of the archive's, as it already does for itemname.fmg).

- `data/difficulty/ds2-enemies.tsv`: each EnemyParam row (759) with the highest tier of the areas that spawn it
  (bonfire -> area from bonfires.tsv, map fallback). Observed: spawn table from the map params. Inferred: an enemy
  shared by a low and a high area keeps the high tier, so it is never raised where it is already hard.
- HP: `hitPoint` and `hitPoint02..08` (one per NG cycle), x 2.7^((t-r)/7), DSR's Kiln HP curve, so a tier means
  the same HP jump as in DSR.
- Damage: `damageAdjustRate` x 2.5^((t-r)/7), DSR's Kiln attack curve. Evidence (observed in the pack's EnemyParam):
  median 1.0 at tiers 1-6, 1.04-1.13 at tiers 7-10 (DS2 raises its own late areas with it); 0.001 on 37 HP-10, 0-soul
  prop rows; the sibling `damageAdjustRateEnemy` is 0.01-0.5 on rows whose friendly fire is muted, so the family is
  "damage this character deals" (overall / vs player / vs enemy / vs neutral). Inferred: raising `damageAdjustRate`
  raises the enemy's damage to the player. Rows at 0.01 or below are left alone. Unverified in game.
- Banner: `data/difficulty/ds2-mapname.tsv` is the shipped English mapname.fmg (56 names; `Ds2Fmg` writes it back byte
  for byte, the layout of the pack's fmg1.py plus the shipped 16-byte padding). Names are matched to area-tiers.tsv with
  aliases for sub-areas (Lord's Private Chamber, Cathedral of Blue, Shrine of Winter, King's Passage, Undead Purgatory,
  Memory of the Old Iron King, Sunken Throne, The Old Chaos). If the pack ships its own mapname.fmg, that is the base.
  Inferred: this is the text DS2 shows on entering an area; unverified in game. No colour tags for DS2.
- Crypto: `Ds2Regulation` = IV(16) + CWC tag(16) + AES-128-CTR of a DCX BND4; the tag is the port of
  Ds2Collection\ds2cipher.py and matches the pack's own file. Only the raised rows' bytes are spliced.
- Pack owner's conditions (DS2 pack thread): the pack must hold its own bytes whenever DS2 is not running, and a rebuild
  is detected by hash. Before writing, each file is copied to `<launcher data>\difficulty\ds2-*.original` (or noted as
  absent) with `ds2.json` {Files: [File, OriginalSha, WrittenSha, Copy]}, saved before any write. `Restore()` puts each
  back byte for byte (or deletes a mapname.fmg the pack never had) only when the live file still hashes to WrittenSha;
  a rebuilt file is left alone and the copy dropped. Restore runs after the game exits
  (`DifficultyRestoreStep`, Collection launches and the failed-launch path), at launcher start when DS2 is not running,
  before every DS2 apply, and via `dsc difficulty ds2 off`.
- Tests: `Ds2ScalingTests` on a copy of the pack regulation (data/saves/gamefiles/ds2, gitignored): tag matches,
  round-trip, Hard raises HP and damage of every lower-tier row and nothing else, the banner reads "Majula\nDIFFICULTY
  LEVEL X ZONE", Tiered gives own-tier banners and untouched enemies, re-apply is not scaled twice, restore is byte exact
  and removes the added mapname.fmg, a pack-shipped mapname.fmg comes back, a rebuild is left alone, Off never writes.

## DSR area popups (built 2026-11-04)

The first in-game run showed DSR's "Firelink Shrine" popup with no tier line, although item.msgbnd's Place_name
entries carried one. The popup does not draw text.

- **Observed:** `menu\menu.drb.dcx` has a dialog `F23_MapName` (1280x200). It holds `line_white` (the rule), a
  Dynamic `subtext` Text that the game leaves empty, and 32 sprites `mapname_AA_BB_N`, one per area name. They are cut
  from `Menu20`, `Menu21` and `Menu30` in `menu\ENGLISH\menu_local.tpf.dcx` (DXT5, 2048x2048, 2048x512 and 2048x2048,
  with 12 mips). Each name cell is 1018x160 texels (2044 or 2048 wide for the long names), drawn at half size at
  `scr(384,1,893,81)`.
- **First build (62ba687), failed in game 2026-11-04:** each sprite was moved to a new, taller cell packed below its
  sheet, which grew to the next power of two (Menu20 2048x8192). The TPF went from 26 to 53 MB uncompressed and was
  rewritten by SoulsFormats. DSR exited about a second into start-up with no window (run3, observed). The cause is
  not known: it could be the size, the dimensions, or the rewrite.
- **Built (v2):** `DsrMapNameBanner` redraws each named cell in place, at its stock size. The name is scaled to 75% at
  the top of the cell, and "DIFFICULTY LEVEL N ZONE" goes along its bottom 38 rows in the tier's colour
  (`TierStyle.Colour`) with a soft shadow. `line_white` moves up 15 (1280x720 units) so it sits under the smaller name.
  Only the DXT5 blocks a cell touches are re-encoded, at every mip level; all other blocks keep their stock bytes. The
  new texture bytes are copied over the old ones inside the stock TPF (`PatchTexture`), so the TPF keeps its size and
  layout. The sprite rectangles do not change. The DRB round-trips byte for byte through SoulsFormats, and its only
  change is the rule's position.
- The lines are rendered offline from Liberation Serif (OFL) into `data/difficulty/dsr-banner-strips.bin` by
  `tools/difficulty/make-dsr-banner-strips.py`. Sprite to area mapping: `data/difficulty/dsr-mapname-sprites.tsv`.
  Valley of Drakes, Firelink Altar, Oolacile Sanctuary and the Battle of Stoicism arenas take a neighbour's tier
  (inferred).
- `DsrBannerWriter` writes the two files into GearPort's `out\dsr\menu\...`. `ModSources.DsrReplacesStock` lists
  them, so the session mount links them in only while they exist. The stock files are read from the install, checked
  against their SHA-256 (DSR 1.03.1, English), and kept in `difficulty\dsr-banner-stock\`. Off removes the two
  files, and only when they are still what the writer wrote. A file in the out folder that is not the launcher's is
  never touched. `dsc difficulty dsr ...` does the same.
- **Unknown until the in-game check:** whether v2 starts. It changes no sizes, so it should.

## Next

- See the colour tags and the banner in game once (DSR and DS3), then turn colour on.
- DS2: see HP, damage and the banner in game once (one slot).
- DSR bonfire flags, Travel (owned by the auto-boot work).

## Status screen tier (2026-11-04)

Michael asked for the cross-game tier on each game's player stats screen. The "Level" label becomes "Level (Tier N)"
for any preset but Off, with the character's tier (the number beside it is still the game's own level):

- DSR: Menu_general_text 101013 in msg\ENGLISH\menu.msgbnd.dcx (both copies of the FMG). GearPort's out\dsr has no
  menu.msgbnd, so DsrStatsLabelWriter writes one there from the install's stock file and takes it out for Off; it is
  listed in ModSources.DsrReplacesStock so the session mount links it.
- DS3: FDP_メニューテキスト 10200 in msg\engus\menu_dlc2.msgbnd.dcx of the last me3 package (Bonfire's ds3-build),
  through DifficultyWriter's ledger like the area names.
- DS2: the status screen shows icons, not words (its title pictures are english.fetexbnd and the 03/05/06 febnd hold
  bonfire, shop and blacksmith pages). The words are the help box of the highlighted row, iconhelp.fmg 909000
  "Level\nOverall attribute strength...", whose title line becomes "Level (Tier N)" (Ds2DifficultyWriter.LevelHelp).
  The pack has no iconhelp.fmg, so the stock one (GameDataEbl /menu/text/english/iconhelp.fmg, through the
  ds2-mapname-stock cache) is written to the pack's gamedata\menu\text\english with the same snapshot/restore as
  the regulation. Ds2Fmg's rewrite reads back the same text but is 16 bytes shorter than the shipped file.
- DS2 title bar (Michael 2026-11-05): ingamemenu.fmg "Player Status" (2101010, 2210002, 2210003) becomes "Player Status (Tier N)", written to the pack like iconhelp.fmg.
- Seen in game 2026-11-05: DS3 "Level (Tier 10)" fits the status column (run 6); DS2 Level help title (run 8). DSR not yet seen.

Numbers, not Roman numerals (Michael 2026-11-04): TierStyle.Numeral gives "7" for every surface (banners, the DSR popup
strips, the status label, the launcher). Labels and banner lines written earlier with numerals are still recognised.

## DS2 area popups (2026-11-05)

DS2's arrival popup is a picture too: GameDataEbl /menu/tex/icon/mapname/english/map_name_AABBC0.tpf, 54 files, each one
1024x64 DXT5 texture (one mip) with the centred name. Picture AABBC0 shows mapname.fmg id AABB000C (map_name_100400 =
10040000 Majula, map_name_101620 = 10160002 Belfry Luna). Ds2MapNameBanner shrinks the name to the top 40 rows and draws
the tier strip under it, in place (same TPF length and layout); Ds2DifficultyWriter writes them into the pack's
gamedata\menu\tex\icon\mapname\english (loose redirect, like the item icons) with the same snapshot/restore as the
regulation, and then leaves mapname.fmg (the travel menu's names) alone. Stock pictures come from GameDataEbl through
a cache in difficulty\ds2-mapname-stock. 52 of 54 pictures have a name (503760 and 503770 have none). Unverified in game.

DS2's status-screen labels are not in any English menu FMG (bofire, common, ingamemenu, ingamesystem, npcmenu,
charamaking checked): likely pictures in /menu/tex/language/english.fetexbnd.dcx; extracted next for a look.
