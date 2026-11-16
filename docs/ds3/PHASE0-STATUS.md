# Dark Souls III: Bonfire Collection â€” Phase 0 status

Workspace: `C:\Modding\BonfireCollection` (not `C:\EchoesOfLordran`). Offline only; nothing launched yet.

## Tools

| Project | What | Run |
|---|---|---|
| `src\BonfireCollection` | DS3 tools on SoulsFormatsNEXT + Lordran.Tools (DS1 readers, DS3 binders, TAE, FLVER, textures, params) | `src\bc.cmd <cmd>` |
| `src\BonfireHavok` | DS3 Havok on Smithbox's HKX2 + Andre.SoulsFormats (collision, navmesh, behavior) | `dotnet src\BonfireHavok\bin\Release\net10.0\BonfireHavok.dll <cmd>` |

Data: `data\ds3` (extracted DS3 base game, survey in `data\ds3\survey`), `data\model` (neutral Lordran model), `data\ds3-build` (DS3 output staging). The two projects exchange data through the neutral model files (`.tri` collision, `.nav` navmesh), never directly.

## Gates passed

| Step | Command | Result |
|---|---|---|
| 0.1 survey | `bc survey-ds3` | 13,462 files, every MSB/EMEVD/param/Havok file reads (survey\summary.md) |
| 0.2 Havok round-trip | `BonfireHavok roundtrip` | byte-identical: navmesh 1094/1094, skeletons, 2165/2265 collision, 14951 anims. **Correction:** "stable" is NOT lossless: HKX2 drops hknpConvexPolytopeShape data (hkRelArray vertices/planes/faces/indices read as null), so lo-collision files with polytopes, chrbnd ragdolls and object physics are not proven. c0000.behbnd fails (empty mirror array). |
| 0.3 collision | `BonfireHavok collision-prove --rays 1000` | 9,781 vanilla meshes rebuilt, 19.6M rays through the trees, 2 disagree (rays starting ~2 mm from a surface) |
| 0.4 navmesh | `BonfireHavok navmesh-prove --queries 1000` | 1,094 vanilla navmeshes rebuilt; adjacency, 978k point and 978k path queries identical |
| 0.5 DS1 Hollow | `bc chr-havok/chr-tae/chr-anims/chr-model c2500`, `BonfireHavok chr-behbnd`, `bc chr-check c2500` | 0 problems |

## Rule tables (src\BonfireCollection\Rules)

- `tae-events.tsv` DS1 TAE event -> DS3 event (parameters copied by name).
- `anim-slots-humanoid.tsv` DS3 behavior slot (shared graph c9997/c9996 selector name, regex) <- DS1 animation; V/P/L status.
- `anim-events-humanoid.tsv` DS1 event animations -> DS3 event slots (DS1 9000 -> 20000 ...). **The EMEVD/MSB/AI converters must use this same ID plan.**
- `mtd-chr.tsv` DS1 character MTD -> DS3 MTD.
- Hit materials: `Ds3Collision.Material` (BonfireHavok). Collision/navmesh model names: DS1 hXXXXBY -> DS3 hXXXX0Y.

## 0.6 Asylum (m18_01_00_00 -> DS3 m18_01_00_00; m10-m29 and m36 are free in DS3, m46/47/53/54 are NOT)

| Piece | State |
|---|---|
| Collision | built: `bc ds1-collision m18_01_00_00` then `BonfireHavok ds3-collision data\model\m18_01_00_00 m18_01_00_00 data\ds3-build\map\m18_01_00_00` (47 h + 46 l models, trees checked). Ray proof vs DS1 still to add. |
| Navmesh | `bc ds1-navmesh`, `BonfireHavok ds3-navmesh` (20 DS1 navmeshes merged into 1), `bc ds3-nva ... --offset 0 200 0`. NVA facts: "VertexCount" = face count, Unk38 = face offset, Entries1 one per face, Entries2 = (face, entity) groups, connectors = (mainFace, mainEdge, targetFace, targetEdge) with gate map nodes at edge midpoints. |
| Map pieces | built: `bc map-pieces m18_01_00_00` (43 pieces, 167 textures; M[ARSN], DS1 lightmaps dropped). |
| MSB3 | first pass: `bc ds3-msb m18_01_00_00 --chr c2500` (pieces, collisions, players, Hollows). Objects/regions/events not yet. |
| Params | `bc ds3-params c2500` -> data\ds3-build\Data0.bdt (DS1 row IDs kept; fields by name, DS3-only fields from c1100 rows). |
| AI | `bc ds3-ai m18_01_00_00`: DS1 and DS3 AI share Lua 5.0 bytecode; DS1 goals copied, luainfo/luagnl rewritten; 0 unknown API names. |
| EMEVD | to do. |
| Ragdoll | deferred (DS3 hknp ragdoll; c0100/c1000/c1490/c2260 ship without). |
| Loader / offline guard | Mod Engine 0.1.13 (from Michael) in tools\modengine1: blockNetworkAccess=1, separate save, \mod folder. Not installed. |

## Known risks for the launch tests

- DS3 may only load areas it knows (L1; fallback = a free ID).
- behbnd `.hkt` tagfile twins are byte-renamed copies of the donor's; if DS3 reads them rather than the `.hkx`, bone refs are the donor's.
- Foot/hand IK removed from the Hollow (DS3 drives IK through Foot_Target helper bones DS1 lacks).
- Normal maps: BC7 re-encode, ~1.8Â° mean error; DS3's normal B channel meaning unknown (we write 128).

- HKX2 cannot read/write hknpConvexPolytopeShape (hkRelArray fields come back null): object/ragdoll physics needs our own support; Phase 0 objects use compressed-mesh collision.


## 2026-10-27 update
- Objects: `bc ds1-objects m18_01_00_00` (DS1 oNNNN -> DS3 o90NNNN; FLVER/TPF/anibnd) + `BonfireHavok ds3-objphysics data\model\obj data\ds3-build\obj` (576 bodies as compressed meshes; breakables static).
- MSB3 now also has 151 objects, 116 DS1 regions as Event regions, 9 ObjActs; DS1 event flags kept (same 1AAB_xxxx layout).
- Params also port ObjActParam rows used by the MSB.
- Package: `bc package` -> data\ds3-build\package (\bonfire mod dir, Mod Engine ini: network block, separate save, loose params).
- Gates: `BonfireHavok collision-check data\model\m18_01_00_00 m18_01_00_00 data\ds3-build\map\m18_01_00_00` (93,000 rays, 100%); `bc package-check` (2,504 refs, 0 problems); `bc chr-check c2500`.
- Waiting: Michael's OK to download DarkScript3 ds1/ds3 EMEDF JSON (for EMEVD conversion). Then launch tests need his OK to install into the game folder and Steam offline.

## 2026-10-27 evening: first areas = Firelink Shrine (DS1) + Majula (DS2); Asylum parked
- Loader: me3 v0.13.0 (tools\me3, profile bonfire-ds3.me3, start_online=false, own save). ModEngine 0.1.13 crashes 1.15.2.
- Map IDs: DS3 only loads map IDs its exe lists -> Rules\map-ids.tsv: DS1 m10_02 -> m46, DS2 m10_04 (key ds2-m10_04_00_00) -> m53 (online-only arena slots). Entities 7-digit AABxxxx; flags 1AABxxxx; bonfire travel arrival = Player part with entity bonfire - 980.
- MSB3 parts/regions need vanilla defaults (`bc msb-fields A B`): MapStudioLayer 0xFFFFFFFF (0 = nothing loads: white void/hang), group words 4-7 = 0, backread 0, LodParamID/UnkE0E -1. Collision parts at the origin, DS1 placements baked into vertices (`ds3-collision --msb`, one DS3 model per distinct placement).
- EMEVD: DS1 cutscenes don't exist in DS3 and hang the load -> replaced in place (warp in-map / 0-frame wait).
- Collision hkx: m_referencedObjects = our shapes (the template's leaked otherwise), simdTree = 2 empty nodes like vanilla.
- Firelink: `tools\build-firelink.cmd` (whole order). Collision check 220,000 rays 99.9995%.
- Majula: `bc ds2-collision` (DS2 hkp packfile -> .tri with DS3 materials), `BonfireHavok ds3-collision data\model\ds2-m10_04_00_00 m53_00_00_00 data\ds3-build\map\m53_00_00_00 --ds3-materials` (78,500 rays 100%), `bc ds2-navmesh` + `ds3-navmesh`, `bc ds2-map-pieces`, `bc ds2-msb` (also writes the m53 EMEVD: Register Bonfire). DS2 data from data\ds2 (already extracted). Surveys: `bc ds2-map-survey`, `bc ds2-msb-info`.
- Launch tests: not run since the rebuild (Michael asked not to start the game).

- Travel menu (design rule): `bc ds3-travel` (Rules\travel.tsv) adds BonfireWarpParam rows 1800/1801 (list group 14, unlock = Cemetery bonfire flag 14000001 for Phase 0) + names in menu_dlc1/2 FMG 200. Build order: ds3-params, then ds3-travel (params rewrites the regulation), then package. Note (2026-11-10): ds3-params starts from vanilla, so rerunning it wipes every later port step (DS2 equipment, GearPort ports, infusions, passives); see CONVERSION-RULES.md. Map events: `bc ds3-emevd m18_01_00_00`. Installed to Game (\bonfire, dinput8.dll, modengine.ini).
