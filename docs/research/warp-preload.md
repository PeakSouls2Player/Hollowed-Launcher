# Warp preload: land the first load at the bonfire (2026-11-07)

**Problem.** A Home/Continue or cross-travel trip that names a bonfire boots the game into the save's position first. Only
after `STAGE world` does dscboot warp (`[autoboot] warp_bonfire`), and that warp is a second area load. Measured cost of
that second load: DS3 7.7 s, DS2 6.6-6.8 s, DSR 2.9-4.0 s (boots-report.md, warp-preload-report.md).

**Goal.** The first load already lands at the target bonfire.

**Switch.** `launcher.json` `"WarpPreload": true` (default off). DSR only.

## Options looked at

1. **Set the game's warp request in memory before the load** (title or load confirm, player not yet spawned). The warp
   entry points dscboot uses all need a loaded character: DSR `ChrClassWarp` +0xB34 and the Homeward Bone function on
   `[ChrClassBase]`, DS2 `[GameManagerImp]+0x70` → warp manager +0x70, DS3 `Lua_Warp` via the event manager. Each one only
   exists, or only means anything, once the world is up. Finding the field that the initial map load reads would take a
   runtime trace of Arxan-protected code, and a wrong write there corrupts a load. Not taken for any game.
2. **Write the destination into the save copy before boot.** The launcher already writes the shared character's slot
   before every Collection launch (SaveWriteStep, with backups, a temp file and independent checks). The game loads the
   character where the slot says it stands. **Taken for DSR**. The data for DS2 and DS3 is not complete yet (below).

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
saved (-47.32, -59.87, 53.17) at 2.531 rad, which is the region settled onto the ground. `data/travel/dsr-spawns.tsv` holds
all 21 travel bonfires; each one has exactly one SpawnPoint and region.

The write (`DsrSaveWriter.ApplySpawn`, `WritePlan.Spawn`):
- Refuses when the position section is not recognised (bad pointer, size < 0x1C, no 1.0, non-finite values) or the world
  block is not found. SaveWriteStep then writes without the spawn, and the boot warps as before.
- Writes the header map and the menu map and place only when the map changes. It always writes x, y, z and facing, and
  writes the last bonfire when it differs, the same thing the in-game warp does.
- The writer's edit log and its re-read verify every changed byte. Tests: `WarpPreloadTests`. On a copy of Michael's save,
  slot 6 moved to Undead Burg changed 19 bytes in the slot and 2 in the menu. All other entries stayed byte-identical, and
  an independent decoder read the new position back.

The launcher (`PreloadSpawn`, `WithBonfireWarp`): with WarpPreload on, a DSR trip whose bonfire is in the table and lit in
the character's save (or is its last bonfire) gets `SaveWriteStep.Spawn`. When the write reports that spawn written, the
boot settings carry no `warp_bonfire`, so there is no in-game warp and no second load.

Known gap: after a dscboot warp, DSR's last-bonfire field holds the object id (MP: 1021960), not the save id. No SpawnPoint
has that entity. For Firelink, the map's default player spawn is at the same spot, so a death there looks the same. The
preload writes the save id (1022960).

## DS2 (not implemented; data found)

- Character entry (USER_DATA00n): +0x3A0 position (f32 x, y, z, 1.0), +0x3B0 facing as a direction (sin a, 0, cos a, 0),
  +0x3C2 map bytes `[block][area]` (also +0x1840 u32 `[0][0][block][area]`). The real warp to Fire Keeper's Dwelling (2650)
  set them to (-180.41, 12.02, -139.61), (0.707, 0, -0.707), m10_02.
- +0x1842 holds another (map, x, y, z, angle) block. It equals the position after a load and a stand-still, and holds the
  previous stable spot otherwise (MP before: Majula, while the last bonfire was 2650). It is not the bonfire spawn.
- Last bonfire: world entry +0x28ECE (the reader's). It was 2650 both before and after.
- Spawn rule (one sample): the Fire Keeper's Dwelling bonfire object in m10_02's MSB is at (-179.64, 12.03, -140.39),
  facing 135°. The spawn is 1.1 m in front of it with the same facing. MSB2 parts have no entity ids, so mapping a bonfire
  id to its object needs MapObjectBonfireParam (or an event table). That work and a second sample are still to do.
- The world entry (USER_DATA011+) also changed by 150k bytes on that trip (per-map state). Whether loading into a map the
  world entry was not saved in matters is untested.

## DS3 (not implemented)

A Home boot of DS3 needs no warp: the save stands at its bonfire. Only cross-travel picks warp, at 7.7 s. The slot's
section at header +0x28 (0x8E bytes, "position and map state", save-ds3.md) is the likely position block, as in DSR. The
spawn would be the warp point entity (bonfire entity − 1000, Lua_Warp's argument) in the MSB. Neither is checked yet.
