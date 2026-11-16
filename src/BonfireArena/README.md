# BonfireArena

PvP arena maps for the DS Collection (Michael, 2026-10-30): every arena runs in DS3's engine. Plan and arena list:
https://claude.ai/artifact/NksHRDLb4YDoBgrPJ22ALi

Built with the Bonfire tools' SoulsFormatsNEXT only, so it also publishes self-contained for Linux.

| Command | What |
|---|---|
| `arena build DS3DATA OUT [--only ID]` | One package per arena in `Rules\arenas.tsv` (`OUT\ID\map\mapstudio\MAP.msb.dcx`, `OUT\ID\event\MAP.emevd.dcx`) plus `OUT\arenas.json`. DS3DATA = `data\ds3`. |
| `arena topdown MAPDIR MSB OUT.png --arena ID [--px M]` | Plan view of the arena with its bounds (white box) and spawns (white dots). Also `--box cx cz half`, `--ceiling y`, `--mark x,z,...` (prints the floor height under each mark). |
| `arena survey MSB [--enemies]` | Players, bonfires, invasion points, enemies with positions. |

Each package is meant for the arena session's own me3 profile (one arena per boot), never the playthrough's.
Entity ids per arena map AAB: players A/B = AAB1990/1991, SpawnPoint = AAB2990, bounds box = AAB1995, out-of-bounds
event = 1AAB5990 (leaving the box warps the player to A).

Not yet seen in game: spawn heights, bounds, the event script and how the player gets in (dscboot warp).
