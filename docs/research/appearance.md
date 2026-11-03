# Appearance: each world's own look (2026-11-03)

Michael asked for a character customisation page per game: stats, items and progress shared, the look per game.
The save writers never write face, hair, gender or body (write-ds2.md, write-dsr.md, provision-*.md), so each world's
slot already keeps its own look. Character > Appearance edits one world's look in place
(`Core/Games/Looks`, `Launcher.Model/Looks`, `UI/Looks`).

All offsets were checked on Michael's own saves (11-03, src-saves of 10-30) with scratch dumpers; tests
`tests/*/Look*Tests.cs` run them against `data/saves/*` when present.

## DS3
- Slot FACE block (0xF4, at `Ds3SlotLayout.Face`): `FACE`, u32 3, u32 0xF4; +0x0C nine u32 part ids (face, hair, left eye,
  right eye, brow, beard, accessory, decal, eyelashes); +0x30 nine RGBA (skin first); +0x54 decal; +0x58 body scales;
  +0x72..+0xF0 = FaceParam row bytes 47..175 (age, aesthetic, FaceGen shape/skin/asymmetry controls).
- Body type: PlayerGameData (`GaitemEnd`) +0x9A, 1 = Type A, 0 = Type B. Load-screen copy in USER_DATA010 entry
  (+0x10A2 + 0x22A·slot): FACE at +0x3A, body type at +0x21E. The writer refuses a slot whose copy differs.
- Base templates = regulation FaceParam rows 1000-1009 (Type A) and 2000-2009 (Type B). Michael's slot 0 equals row 1000
  byte for byte over +0x72..+0xF0. Part lists: CharMakeMenuListItemParam tables 7 (hair 0-11, 101-112), 5 (brows 0-16),
  6 (beards 0-11), 3/4 (pupils 0-8).

## DSR (entry offsets include the 4-byte length prefix; DSRSave, Apache-2.0, quotes them +0x10)
- gender +0x11A (1 male), physique +0x11F, hair part id +0x334 (male 1000+100i, female 3000+100i), creator index +0x165,
  hair RGBA f32 +0xE404, eye RGBA f32 +0xE414, face 50 bytes +0xE424, skin 50 bytes +0xE456.
- Load-menu record (+0xC4 + 400·(slot-1)) copy: hair +0x60, eyes +0x70, face +0x80, skin +0xB2. All 5 of Michael's
  characters mirror exactly; the writer refuses a slot that does not.
- Face types = GameParam FaceGenParam rows 1000-1009 (male) / 2000-2009 (female), face = row[0..50], skin = row[50..100].
  Michael's characters equal row 1000. Names: menu FMG 133300+ / 133350+; physique 133200+; hair 132420+ / 132430+.

## DS2 SotFS
- Appearance block 0xA4 at character entry +0xEC (er-save-manager's 0xE8 + the prefix), copied at +0 of the slot's Data
  List record in USER_DATA000 and USER_DATA022 (all three equal on Michael's 3 characters). eye RGB +0, hair RGB +3,
  brow RGB +6, beard RGB +9, tattoo +0xC, FaceGen +0x10..+0x91, gender +0x92 (0 male), hair +0x94 (male 1-9, 11; female
  20-28, 30), tattoo/physique +0x95, brow +0x96, beard +0x98 (255 none), build +0x99 (male 0-7, female 20-27).

## Not verified in game yet
Every write still needs one in-game look per game (load the slot, see the change, quit): especially DSR's female
templates (rows 2000-2009 assumed) and DS2 gender/hair switches.

## Creating the character in the launcher
Creating the shared character from scratch still needs a game-made blank slot in DS3 (DS3's provisioner is copy-only and
a bundled template is ruled out, provision-ds3.md), so DS3's own creator stays the one-time step; its face sculptor is
also far richer than anything the launcher can preview. The Appearance page covers changing looks afterwards.
