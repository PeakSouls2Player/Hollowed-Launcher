# Human, Hollow, Embered

The launcher shows whether the character is in living form or hollowed, on the Home card and the Character page, and
draws the 3D character hollowed to match. Code: `Core/Saves/Humanity.cs` (reader, `HumanityState`),
`Launcher.Model/Saves/HumanityCarry.cs` (Cross Mode rule), `Launcher/UI/Render/Hollowing.cs` (3D),
`Launcher/UI/Shell/HumanityBadge.cs` (label and glyph).

## HumanityState

| | DS1 (DSR) | DS2 (SotFS) | DS3 |
|---|---|---|---|
| `IsHuman` (living form) | Human | hollowing 0 | Embered |
| `HollowLevel` | 0 human, 1 hollow | hollowing counter (deaths since the last Human Effigy) | hollow level; 0 without the Dark Sigil; null with it (not located) |
| `Humanity` | humanity count | null | null |
| `Hollowing` (0..1, the look) | 0 or 1 | level / 10 | 0 when Embered, else level / 15 (0.5 when unknown) |
| `Label` | Human · Humanity N / Hollow · Humanity N | Human / Hollow · Hollowing N | Embered / Unembered (+ " · Hollowing N" when the Dark Sigil's level is not 0) |

Each game keeps its own words: DS3 is never "Human", DS1 and DS2 are never "Embered". `IsHuman` is the code's name for
"living form" in all three (DS3 Embered).

## Where each game keeps it

Offsets are in the readers' frames (DSR and DS2: the decrypted entry including its 4-byte length prefix; DS3: relative to
the gaitem end, like `Ds3SlotLayout`).

- **DSR, character block +0x128 (u8, 1 = human), anchor-relative.** No published editor or memory table names it.
  Inferred on Michael's saves: of the 5 characters only MIKEBTC (SL 25, 55 deaths) reads 1; the two fresh Asylum
  characters (SL 4, 0 deaths, who start Hollow in DS1) read 0. Cross-check: the load-menu record (USER_DATA010,
  record + 0x32) is its exact inverse on all 5 (1 = hollow). Not seen to change: no backup has a character turning
  human or hollow. To confirm: copy the save, reverse hollowing once offline, copy again; +0x128 must go 0 -> 1 and the
  menu byte 1 -> 0. The reader adds a note when the two disagree. Humanity: the existing `DsrSaveLayout.Humanity`.
- **DS2, character entry +0xC0 (u8).** DS2S-META's `PlayerParam` puts `HollowLevel` (0x1AC) directly before
  `CurrentCovenant` (0x1AD), and sl2-analyzer puts the covenant at save +0xC1. On 15 backups of Michael's DS2 save
  (EchoesOfLordran saves-backup, Oct 2-30) the MP test character's +0xC0 follows its death count exactly (1, 3, 5 at
  1, 3, 5 deaths); MIKE (2 deaths) reads 0, so an effigy reset it (inferred). sl2-analyzer's "hollowing" at +0x17F does
  not follow the deaths (1 at 1, 3 and 5 deaths, 2 later), so it is not used; it may be a visual stage.
- **DS3, player block +0xF0 (u8, 1 = Embered).** The Grand Archives' DS3 table: "Ember" = PlayerGameData +0x100,
  minus the save's 0x10 shift (SL 0x70 -> 0x60, name 0x88 -> 0x78). Single source. Michael's saves: 1 on DS30000 slots 0
  and 2, 0 on their BonfireCollection copies (which have more deaths, and dying un-embers). **Hollow level** is
  `GameMan +0x204E` in memory (same table), outside PlayerGameData, and its place in the save is not located. The game
  only hollows a Dark Sigil holder, so without the Dark Sigil (goods 490) the reader reports 0; with it, null. None of
  Michael's DS3 characters holds it.

## Cross Mode rule (`HumanityCarry`)

The shared character carries its state with it: the canonical state is the one read from the game played last
(`HumanityCarry.Canonical`). Into another game (`HumanityCarry.Carry(source, to, targetNow)`):

- DS3 Embered <-> DS1/DS2 Human (DS2 hollowing 0). DS3 Unembered <-> DS1/DS2 Hollow.
- DS3 hollowing level <-> DS2 hollowing depth:
  a fraction of each game's fully hollow level (DS2 10, DS3 15): DS3 10 -> DS2 7, DS2 10 -> DS3
  15. DS2 has no hollow at 0, so a hollow arriving in DS2 is at least 1; DS3 Unembered at hollowing 0 is already a hollow form.
- DS1 is only Hollow: a hollow arriving from DS1 keeps the target's own depth if the target is already hollow, else the
  shallowest hollow (DS2 Hollow · Hollowing 1, DS3 Unembered). Any hollow arriving in DS1 is Hollow.
- DS1's humanity count is never carried; it stays with DS1 (`targetNow.Humanity` is kept).
- A DS3 hollow level above 0 needs the Dark Sigil in the slot for the game to keep it; the writer must give it.

### In Travel

`SaveWriteStep` (after the plan, before the backup and the write) calls `HumanityTravel.Apply`: the canonical state is
read from the linked game with the newest read-back after play (`SaveSyncRecord.LastReadUtc`; a catch-up read-back
during this launch counts as now), carried into the target, and put on `WritePlan.Humanity` when it differs from the
slot. The game's writer writes it inside the same backed-up, verified write (no other path writes it):

- DS2 (`Ds2SaveWriter`): the hollowing byte, an allowed byte range of its own, re-read and compared.
- DS3 (`Ds3SaveWriter`): the Embered byte (a recorded write), re-read and compared. A carried hollowing level is not
  written (not located); the writer says so in a warning.
- DSR (`DsrSaveWriter`): refuses `Humanity` while `HumanityReader.DsrHumanityWriteConfirmed` is false, and Travel never
  puts it on a DSR plan. It stays false until +0x128 is seen to change in game (it cannot be confirmed without running
  DSR).

Tests: `HumanityWriteTests` (round trips on copies: only the one byte changes in the decrypted slot, every other entry
identical), `HumanityTravelTests`.

## The 3D look

`Hollowing.Apply` restyles, per instance, every material PartMeshes tags `skin` (face and body skin; never eyes or
hair) with a small skin shader: the same textures and normal map drained of colour (luminance times a per-game tone, a
little darker in the texture's shadows), mixed in by the hollowing; rougher, less back-light (no blood under the skin),
less rim. A plain colour multiply made warm DSR skin look tanned, not hollow. 0 hollowing leaves the character unchanged. `DSC_FORCE_HOLLOW=0..1` forces the amount for screenshots.

**Approximate.** No game ships its hollow face as a part this build path can load:

- DSR: `parts/FC_M_9000` is the stock full head (one material, `Ps_Body[DSBT]`, the same `FC_M_face` textures as
  FC_M_0000); FC_M_9900 is the wanderer ghost. `facegen/FaceGen.fgbnd` holds the FaceGen head and only living textures
  (`FG_face_gen`, `FG_m_face_org_d` = a living face). So DS1's hollow face is made at run time (FaceGen and its shader).
- DS2 and DS3: the face parts are inside the packed archives (no loose `parts` folder in either install here), so their
  hollow materials and MTD parameters were not read.

The tones are calibrated by eye: DS1 a leathery brown-grey, DS2 an ashen grey, DS3 dark and dried.
