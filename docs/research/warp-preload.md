# Warp preload: land the first load at the bonfire (2026-11-07)

**Problem.** A Home/Continue or cross-travel trip that names a bonfire boots the game into the save's position first. Only
after `STAGE world` does dscboot warp (`[autoboot] warp_bonfire`), and that warp is a second area load. Measured cost of
that second load: DS3 7.7 s, DS2 6.6-6.8 s, DSR 2.9-4.0 s (boots-report.md, warp-preload-report.md).

**Goal.** The first load already lands at the target bonfire.

**Switch.** `launcher.json` `"WarpPreload"`, **on by default** for DSR and DS2 since round 3 (set false to turn it off). DS3 needs `"WarpPreloadDs3": true` as well, which is off by default, so DS3 keeps the in-game warp.

## Options looked at

1. **Set the game's warp request in memory before the load** (title or load confirm, player not yet spawned). The warp
   entry points dscboot uses all need a loaded character: DSR `ChrClassWarp` +0xB34 and the Homeward Bone function on
   `[ChrClassBase]`, DS2 `[GameManagerImp]+0x70` → warp manager +0x70, DS3 `Lua_Warp` via the event manager. Each one only
   exists, or only means anything, once the world is up. Finding the field that the initial map load reads would take a
   runtime trace of Arxan-protected code, and a wrong write there corrupts a load. Not taken for any game.
2. **Write the destination into the save copy before boot.** The launcher already writes the shared character's slot
   before every Collection launch (SaveWriteStep, with backups, a temp file and independent checks). The game loads the
   character where the slot says it stands. **Taken for DSR and DS2**. DS3 is not done yet (below).

## DSR (implemented)

Where the slot keeps the character. These facts come from Michael's six characters (decrypted copies), plus one before/after diff
of a real boot warp (Part A run 2026-11-07, MP slot 6 warped to Firelink):

| Field | Where | Evidence |
|---|---|---|
| map | slot header +0x08, u32 bytes `[0][0][block][area]` (m10_02 = 0x0A020000) | all 6 slots agree with where each character was |
| position section | slot header +0x48 = (u32 offset, u32 size); the offset moves (0x35F1E-0x35FD6) | all 6 slots |
| x, y, z | section +0x04, +0x08, +0x0C (f32) | MP: (-47.12, -59.95, 55.14) before the warp, (-47.32, -59.87, 53.17) after |
| 1.0 | section +0x10 (f32) | all 6 slots; used as a sanity check |
| facing | section +0x18 (f32, radians about Y) | MP after the warp: 2.531 = 145°, the spawn region's rotation |
| last bonfire | world block deaths +8 (the reader's `LastBonfire`) | DsrSaveReader |
| load menu | menu record +0x30 map (same encoding), +0x34 place = area*100 + block*10 | all 6 records |

The warp changed only play time, x/y/z and facing in that slot. Everything else in it stayed the same, apart from trailing
buffer bytes past 0x56076.

Where a bonfire warp lands: the id the save keeps as the last bonfire (bonfires.tsv's DSR id, the object entity + 1000,
Firelink 1022960) is the EntityID of an MSB `SpawnPoint` event. Its `SpawnPointName` names a region, and that region's
position and Y rotation are where the game puts the player. Firelink's region is (-47.41, -59.82, 53.3) at 145°. The warp
saved (-47.32, -59.87, 53.17) at 2.531 rad, which is the region settled onto the ground. All 21 travel bonfires have exactly one SpawnPoint and region (read from the install, below).

The write (`DsrSaveWriter.ApplySpawn`, `WritePlan.Spawn`):
- Refuses when the position section is not recognised (bad pointer, size < 0x1C, no 1.0, non-finite values) or the world
  block is not found. SaveWriteStep then writes without the spawn, and the boot warps as before.
- Writes the header map and the menu map and place only when the map changes. It always writes x, y, z and facing, and
  writes the last bonfire when it differs, the same thing the in-game warp does.
- The writer's edit log and its re-read verify every changed byte. Tests: `WarpPreloadTests`. On a copy of Michael's save,
  slot 6 moved to Undead Burg changed 19 bytes in the slot and 2 in the menu. All other entries stayed byte-identical, and
  an independent decoder read the new position back.

The launcher (`PreloadSpawn`, `WithBonfireWarp`): with WarpPreload on, a DSR or DS2 trip whose bonfire is lit in
the character's save (or is its last bonfire) gets `SaveWriteStep.Spawn`. When the write reports that spawn written, the
boot settings carry no `warp_bonfire`, so there is no in-game warp and no second load.

Known gap: after a dscboot warp, DSR's last-bonfire field holds the object id (MP: 1021960), not the save id. No SpawnPoint
has that entity. For Firelink, the map's default player spawn is at the same spot, so a death there looks the same. The
preload writes the save id (1022960).

## Where the spawn data comes from

Nothing of the games' data ships. `BonfireSpawns` reads the player's own files when the save write runs, caches the result
per file, and returns null with a reason when anything is missing or ambiguous. A null spawn means no preload.

- **DSR** reads `map\MapStudio\<map>_00_00.msb` from the GearPort mod folder first and then the install. The map comes from
  the id (1022960 → m10_02).
- **DS2** reads the regulation from the Collection pack's `title\` first, then the Game folder. It reads
  `param\mapobjectinstanceparam_<map>.param` and `map\<map>\<map>.msb` from the pack's `gamedata\` loose files first, then
  GameDataEbl (RSA header and AES files, which `Ds2GameArchive` opens). The params are read raw at their row offsets:
  `RawParam` follows the same header rules as SoulsFormats, and a test checks that both list the same row ids.
- All 21 DSR and 77 DS2 travel bonfires resolve on Michael's installs.
- The first DS2 lookup costs about 1.8 s for the archive index and the pack's regulation; later lookups take a few ms. The
  launcher starts the lookup when the trip begins, so it runs while the curtain comes up and any running game quits.

## DS2 (implemented)

| Field | Where | Evidence |
|---|---|---|
| position | character entry +0x3A0 f32 x, y, z, then 1.0 at +0x3AC | real warp to 2650: (-180.414, 12.015, -139.612) |
| facing | +0x3B0 f32 (sin a, 0, cos a, 0) | 135° after the warp: (0.707, 0, -0.707); MP at the Far Fire: (-0.766, -0, -0.643) = -130° |
| map | +0x3C0 u32 `[0][0][block][area]` (right before the name) | every occupied slot; m10_02 after the warp |
| spot block | +0x1840 u32 map, +0x1844 x, y, z, +0x1850 angle (rad) | equal to the position after the warp; lags behind otherwise |
| summary map | Data List record +0x7C in USER_DATA000 and USER_DATA022, area*1e6 + block*1e4 | 10040000 → 10020000 after the warp |
| last bonfire | world entry +0x28ECE u8 block, u8 area, u16 id | the reader's |

Where a DS2 bonfire warp lands:
1. MapObjectBonfireParam[id].mapId gives the map (2650 → 10020000 → m10_02_00_00).
2. That map's MapObjectInstanceParam row with objCtrlId = id and objType 100 is the bonfire object (row 10020650).
3. The MSB2 Object part whose MapObjectInstanceParamID is that row stands where the bonfire is.
4. The player lands **1.1 m in front of the object, facing it**: object − 1.1 · (sin θ, 0, cos θ), facing θ.

Two independent real samples match to the third decimal:
- Fire Keeper's Dwelling 2650: the object is at (-179.636, 12.027, -140.389), facing 135°. The rule gives (-180.414, 12.027,
  -139.611), and the warp saved (-180.414, 12.015, -139.612).
- Far Fire 4650: the object is at (9.684, 5.916, -16.962), facing -130°. The rule gives (10.527, 5.916, -16.255), and MP's
  save stood at (10.526, 5.924, -16.255), facing -130°.

The write (`Ds2SaveWriter.ApplySpawn`) writes position, facing, map, the spot block, both summaries' map (only when the map
changes and the summary named the old map), and the world entry's last bonfire when it differs. It refuses (the whole write)
when the block does not have 1.0 after the position, a unit facing with y = 0, and plausible maps. The writer's
allowed-range check and its re-read cover every new byte. On a copy of the save, moving MP to the Far Fire changed 15
bytes, all inside these fields.

## DS3 (implemented, opt-in: WarpPreloadDs3)

DS3 uses the same slot layout as DSR. Slot header +0x08 holds the map, bytes `[0][0][block][area]`. Header +0x48 points to the
position section: x, y, z at +4, 1.0 at +0x10, facing in radians at +0x18. The last bonfire is the reader's candidate field
(the deaths sentinel + 4), and it holds the bonfire entity. Evidence:
- MP (slot 0) stood exactly at Firelink's SpawnPoint region 4002950 (x and z equal to the float), with 4002950 as its last
  bonfire.
- **In-game check (ds3-at-6-20261107-235841):** the copy's MP was moved from Firelink (m40) to High Wall of Lothric's
  SpawnPoint 3002950 (m30_00) and booted from Home, which does not warp in DS3. It loaded at the High Wall bonfire
  (screen 03), with no warp, RESULT ok 12.8 s. At the quit the game saved m30 at (-16.68, 41.23, -13.09), facing 1.650, which is
  the written spot.
- Facing: Firelink's region faces 78.8°, but MP faced 74.9° after the game's own warp there. The writer uses the region's
  rotation, which only affects the camera.

Spawn: a bonfire pick's lit flag gives the entity (`BonfireBoot.Ds3EntityFromLitFlag`), and the entity is the EntityID of an
MSB3 SpawnPoint region in its map (m{e/100000}_{e/10000%10}). Maps come from the me3 packages first (the later package
wins; Bonfire Collection overrides m46 and m53), then from the game's own map archives: Data5 for the base game, DLC1 for
m45, DLC2 for m50 and m51. `Ds3GameArchive` now carries those three public keys (UXM's), as it already did for Data1. All 78
DS3 travel bonfires resolve.

Why it stays opt-in: DS3 only warps on bonfire picks. The launcher preloads only a pick it knows is lit, and the save
reader reads no lit DS3 bonfires on these modded saves, so in practice the pick keeps the game's own lit check. That end of
the trip (a launcher pick with preload) has not been run in game; only the save fields have.

## Real trials (2026-11-07, copied saves, master c920d5e dscboot.dll)

| Trip | WarpPreload | Save stood | dscboot | RESULT | to_world |
|---|---|---|---|---|---|
| Home → DSR Firelink | off | Undead Burg (moved there for the test) | WARP ok 2.8 s | 11.4 s | 14.8 s |
| Home → DSR Firelink | on (shipped table, 21691f8) | Undead Burg | no warp | 8.4 s | 11.7 s |
| Home → DSR Firelink | on (runtime locator, 6b4e2be) | Undead Burg | no warp | 9.7 s | 13.1 s |
| Home → DS2 Fire Keeper's Dwelling | off | Majula (as saved) | WARP ok 6.9 s | 27.1 s | 30.2 s |
| Home → DS2 Fire Keeper's Dwelling | on (eb6689c) | Majula | no warp | 19.6 s | 23.0 s |

In every preload run the character landed at the bonfire. That matches both where the game saved it at the quit and the
in-world screenshot.

Cross-game chain with preload on (6b4e2be), time from the pick until the game is shown, against the 11-07 chain without it:

| Hop | Preload | Before |
|---|---|---|
| DS3 → DS2 (2650) | ~27 s (no warp; Save sync 197 ms, because the lookup ran while DS3 quit) | ~34 s |
| DS2 → DSR (1022960) | ~19 s (no warp) | ~22 s |
| DSR → DS3 (bonfire 0) | ~24 s (DS3 still warps 7.7 s) | ~24 s |

## DS2 sweep (round 3, 2026-11-07 23:35-23:47)

On each run's copy, MP (DS2 slot 5) was written to stand at a bonfire computed by the rule, with that bonfire as its last
bonfire. The launcher then booted it with no warp. Each one loaded at the bonfire, and the in-world screenshot shows the
bonfire prompt. The prompt says "Light bonfire" because these bonfires are not lit for MP.

| Bonfire | Area | Map | RESULT | Screen |
|---|---|---|---|---|
| 10655 Cardinal Tower | Forest of Fallen Giants | m10_10 | 20.4 s | 04 |
| 11650 Tower of Prayer | Shrine of Amana | m20_11 | 19.2 s | 04 |
| 15650 Foregarden | Aldia's Keep | m10_15 | 19.7 s | 03 |
| 31650 Tower of Flame | Heide's Tower of Flame | m10_31 | 20.3 s | 04 |
| 35650 Sanctum Walk | Shulva (DLC) | m50_35 | 20.0 s | 03 |
| 37650 Outer Wall | Frozen Eleum Loyce (DLC) | m50_37 | 19.7 s | 03 |

With the two earlier samples (2650, 4650), 8 DS2 bonfires across 8 maps have now been checked in game.
