# Human, Hollow, Embered

The launcher shows whether the character is in living form or hollowed, on the Home card and the Character page, and
draws the 3D character hollowed to match. Code: `Core/Saves/Humanity.cs` (reader, `HumanityState`),
`Launcher.Model/Saves/HumanityCarry.cs` (Cross Mode rule), `Launcher/UI/Render/Hollowing.cs` (3D),
`Launcher/UI/Shell/HumanityBadge.cs` (label and glyph).

## HumanityState

| | DS1 (DSR) | DS2 (SotFS) | DS3 |
|---|---|---|---|
| `IsHuman` (living form) | Human (not used while the form is unknown) | hollowing 0 | Embered |
| `HollowLevel` | 0 human, 1 hollow; null while unknown | hollowing counter (deaths since the last Human Effigy) | hollow level; 0 without the Dark Sigil; null with it (not located) |
| `Humanity` | humanity count | null | null |
| `Hollowing` (0..1, the look) | 0 or 1; 0 while unknown | level / 10 | 0 when Embered, else level / 15 (0.5 when unknown) |
| `Label` | Human · Humanity N / Hollow · Humanity N; "Humanity N" while unknown | Human / Hollow · Hollowing N | Embered / Unembered (+ " · Hollowing N" when the Dark Sigil's level is not 0) |

Each game keeps its own words: DS3 is never "Human", DS1 and DS2 are never "Embered". `IsHuman` is the code's name for
"living form" in all three (DS3 Embered).

## Where each game keeps it

Offsets are in the readers' frames (DSR and DS2: the decrypted entry including its 4-byte length prefix; DS3: relative to
the gaitem end, like `Ds3SlotLayout`).

- **DSR: Human/Hollow not confirmed; the reader reports the form unknown.** `HumanityState.FormKnown` is false for
  DSR. The launcher shows the humanity count alone ("HUMANITY 3", or nothing without one), with no ember or Darksign
  glyph. The 3D character is not hollowed, and `HumanityCarry.Canonical` skips the state, so it never leads a carry.
  `Carry` refuses an unknown source. Humanity count: `DsrSaveLayout.Humanity`.
  - **Refuted: +0x128 (u8) and the load-menu byte (USER_DATA010 record +0x32).** Both were inferred because MIKEBTC
    was the only character reading 1 / 0. A boot on 2026-11-04 (scratch\appearance\RESULTS.md, "DSR human check")
    loaded a copy of MASTER with +0x128 = 1 and the menu byte = 0 (`looktest\run\DRAKS0005-looktest-human.sl2`). The
    load list showed a changed thumbnail, but MASTER was hollow in game. The game then saved the copy with the menu
    byte back at 1 and +0x128 still 1, so neither one is the form. The menu record's +0x32/+0x33 is the **map id** of
    the slot's location (block, area). It mirrors the character entry's +0x0A/+0x0B: MP went 1/18 -> 2/10 (m18_01 Undead
    Asylum -> m10_02 Firelink Shrine) between two backups, and MIKEBTC is the only character in a block-0 map (0/13,
    m13_00 Catacombs). That is why it tracked MIKEBTC, and why it moved only the thumbnail.
  - **Candidate: +0xF4 (`P + 0xF0`, u32, 0 = human, 8 = hollow), `HumanityReader.DsrHumanState`.** tarvitz/dsfp's PTDE
    010 template (`templates/includes/character.bt`, `CharStats.state`, enum `HUMAN = 0, HOLLOW = 8`;
    `docs/datasheet.rst` "Soul statement" at 0xFC) puts it as the u32 right before the name. Our name is at
    `P + 0xF4`, 8 bytes before dsfp's 0x100, and gender and class sit at the same -8. The values match DS1 EMEVD's
    CharacterType (Alive 0, GrayGhost 8). On every DSR copy on this PC (16 distinct files: DSCollection backups and
    profiles, EchoesOfLordran saves-backup, scratch handoff/beta/master-char/appearance), every character reads 8:
    Plato x2, Achilles, MIKEBTC, HAVAL, MP and MASTER. That includes the two game-written MASTER copies after the boots
    (seen hollow both times) and MIKEBTC (humanity 0, 55 deaths). It agrees with every known state, but no copy holds a
    human, so 0 = human is unseen. Exhaustive diffs could not isolate a field on their own: the known-hollow characters
    are all 0-death Asylum starts, so they differ from MIKEBTC in hundreds of bytes. The reader puts the candidate's
    value in a note and keeps the form unknown while `DsrHumanStateOffsetConfirmed` is false.
  - **To confirm (one boot, nothing else):** copy `looktest\run\DRAKS0005-looktest-human.sl2` (MASTER, slot 5, reads 8)
    to a new test file and set slot 5's +0xF4 u32 to 0 (re-encrypt with the DSR writer's container code). Boot it
    offline with the save redirect, as in RESULTS.md (`dsc boot dsr --offline --no-fallback --no-autoload`, DSC_EXTRA_INI
    `[save] redirect=`), never the live save. Check two things: (1) MASTER is human in game (not rotted purple, and the
    status screen shows human form), and (2) after a save-and-quit, re-read the copy. +0xF4 should still be 0. If MASTER
    then uses a Humanity at a bonfire or dies, it should read 0 / 8 to match. Pass: set `DsrHumanStateOffsetConfirmed`
    to true. Still hollow: the candidate is refuted too. Screenshots: launcher only, plus the game window.
    `DsrHumanityWriteConfirmed` stays false until a write is wanted.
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
  puts it on a DSR plan. It stays false until the DSR form is confirmed in game (it cannot be confirmed without running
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
