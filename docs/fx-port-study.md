# Spell effect (FX) porting between DSR, DS2 and DS3: feasibility study

2026-11-03. Files only: no game was started, and nothing was written into a game folder. Extracted effects and dumps:
`C:\Modding\GearPort\_transfer\fx-study\{dsr,ds2,ds3}\` (raw `.ffx`/`.fxr`, an XML dump of each, the texture/model files
named after numbers that occur in the dump, and `_report.txt`). The tool was a throwaway console app on Bonfire Collection's
SoulsFormatsNEXT plus GearPort's `GameParams.cs` (not kept).

Labels: **OBSERVED** = seen in the files on this PC; **SOURCE** = documented by a named tool; **INFERRED** = reasoned from
observations; **UNKNOWN** = not settled.

## Verdict

| Direction | Verdict | Effort (rough) |
|---|---|---|
| DSR (DS1) → DS3 | **Feasible as a narrow converter** for the handful of action types spells use; sounds come free, textures need re-wrapping and renumbering; fidelity can only be judged in game | first effect by hand-guided converter: ~1 week; spell-subset converter: 3-6 weeks incl. in-game iteration |
| DS3 → DS2 | **Not realistic now**: no writer tested for DS2 FFX authoring from FXR3 concepts, DS3's newer pieces (GPU particles, state configs, point lights, `Unk10x00` blocks) have no DS2 counterpart, sounds and textures all need porting | months; not recommended |
| DS2 → DS3 | **Feasible after DSR → DS3 exists**: DS2's FFX is the same effect model as DS1's (same action and node numbers), so the DS1 → DS3 converter can take DS2 input through a small adapter; sounds need porting | +1-2 weeks on top of DSR → DS3 |
| (DSR ↔ DS2, not asked) | **Closest pair**: one object model in two serializations | likely the cheapest converter, if ever needed |

**Smallest useful first step: recolour / retexture the template effect** in the target game. For DS3 targets, clone the
template's FXR3 under a new id, change its colour properties (and optionally point its texture field at another DS3
texture), and point the ported spell's Bullet `sfxIdBullet` / `sfxIdHit` and Magic `CastSfx1-3` at the clone.
SoulsFormats reads and re-writes all 11 DS3 spell effects without changing their model (OBSERVED below). This needs no
converter, no new textures and no sounds, and every ported spell stops looking exactly like its template within a day.

**Second step (the real proof):** port one DS1 effect into DS3 as a new FXR: DSR Soul Arrow's bullet `f0020190`
(textures BC7/DXT1, sound `s000021210` already in DS3) → a new DS3 fxr id, then load it on a test spell in game.

## 1. Where the effects live (OBSERVED)

| Game | Files | Container | Effect format |
|---|---|---|---|
| DSR | `DARK SOULS REMASTERED\sfx\FRPG_SfxBnd_CommonEffects.ffxbnd.dcx` (1331 ffx, 297 tpf, 84 flver) + `FRPG_SfxBnd_Patch.ffxbnd.dcx` (44 ffx) + per-map/per-chr bnds, loose in the install | BND3 | `.ffx` with magic `FXR\0`, version 1 → **SoulsFormats `FXR1`** |
| DS3 | `sfx\frpg_sfxbnd_commoneffects_effect.ffxbnd.dcx` (1818 fxr) + `_resource` (269 tpf, 74 flver, 6 anibnd) + dlc/map pairs; inside `Data*.bdt`, read from `C:\Modding\BonfireCollection\data\ds3\sfx` (unpacked) | BND4 | `.fxr` `FXR\0` → **`FXR3`** (Version DarkSouls3) |
| DS2 | `Game\sfx\sfx9999.ffxbnd.dcx` (1776 ffx) + `sfx9999_Append.ffxbnd.dcx` (349 ffx, newer `FRPG2_64` paths) + `sfx9999res.ffxbnd` (206 tpf, 90 flv), loose in the install | BND4 | `.ffx` with magic `DLsE` → **`FFXDLSE`** |

Correction to the brief: FFXDLSE is **DS2's** format and FXR1 is **DS1/DSR's** (OBSERVED from the magic bytes of every
extracted file), not the other way round.

## 2. Param chain and effect ids (OBSERVED, from the params on this PC)

DSR: `DSR\param\GameParam\GameParam.parambnd.dcx`; DS3: Bonfire build `Data0.before-equipment.bdt` (vanilla rows);
DS2: Echoes' `regulation-loaded.bnd` (vanilla rows). Smithbox paramdefs.

| Spell | DSR | DS3 | DS2 |
|---|---|---|---|
| Soul Arrow | Magic 3000 → Bullet 3000: `sfxId_Bullet` 20190, `sfxId_Hit` 20290; `sfxVariationId` 90 | Magic 1300000: `CastSfx1/2` 523000/523001 → Bullet 11300000: `sfxIdBullet` 523002, `sfxIdHit` 523003 | SpellParam 31010000: `sfx0Id` 5350 (cast, dummy poly 200) → BulletParam 31010000: `bulletSfxId` 5000, `muzzleFlashSfxId` 5375, `explosionSfxId` 5160 |
| Heal | Magic 5000 → SpEffect 1400 (refCategory 2): **no effect id in params**; `sfxVariationId` 70 (cast effect from the TAE) | Magic 3500000: CastSfx 525000/525001 → Bullet 13500000 `sfxIdBullet` 525002 → hit bullet → SpEffect 103500100 → SpEffectVfx 90035000 `initSfxId` 525003 | SpellParam 32010000: `sfx0Id` 5351 → BulletParam 32010000 `muzzleFlashSfxId` 5376, 32010010-14 `bulletSfxId` 5050 |
| Fireball | Magic 4000 → Bullet 6000 `sfxId_Bullet` 20185 → HitBullet 6010 `sfxId_Bullet` 20285; `sfxVariationId` 85 | Magic 2400000: CastSfx1 524000 → Bullet 12400000 `sfxIdBullet` 524002, `sfxIdHit` 524003 | SpellParam 33010000: `sfx0Id` 5117 → BulletParam 33010000 `bulletSfxId` 5090, `explosionSfxId` 5240 |

- DSR cast effects (hand glow, Heal's ring) are not in the params: they come from TAE events in `c0000.anibnd` chosen by
  `sfxVariationId` (**INFERRED**: DS3 has the same `sfxVariationId` values 70/85 next to its CastSfx params; the TAE
  events were not read). Which ffx DSR Heal plays is **UNKNOWN** from params alone.
- File names: DSR `f00NNNNN.ffx` (8 digits), DS3 `f000NNNNNN.fxr` (9 digits), DS2 `f00NNNNN.ffx`. All 25 ids were found.
- DS3 effects spawn other effects through action 132 `SFXReference` (Soul Arrow cast → 521970, Fireball hit → 521990);
  DS2 lists child effects in `ResourceSet.Vector1` (Soul Arrow bullet → `f0000200`, extracted too).

## 3. Structure comparison

### The three formats

- **DSR FXR1** (OBSERVED in the 4 dumps): a tree of typed nodes. `EffectCreateNode133` (the effect, its id) → `EffectCallNode`
  (behaviour classes 2101, 2121 …) → `ActionCallNode ActionType=N` with typed action data
  (`ClusterEmitterConeActionData28`, `ClusterEmitterBoxActionData32`, `ClusterAppearanceBillboardActionData71`,
  `ParticleAppearanceBillboardActionData59`, `ParticleAppearanceTracerActionData40`, `ParticleAppearanceRadialBlurActionData107`,
  `ClusterMovementAccelerationActionData55`, `…PartialFollow105`, `…Wobbling84`) and values as `FloatNode`, `IntNode`,
  `TickNode`, `ConstFloat`, `FloatSequence` / `FloatSequenceNode11` (keyframed curves), `IntSequenceNode5`, `SoundIDNode68`.
  Action types used by the three spells: 0 1 5 14 24 28 32 35 40 55 59 71 75 79 84 87 105 106 107.
- **DS2 FFXDLSE** (OBSERVED in the 11 dumps): `Effect ID` → `ParamList`s → `StateMap`/`State`/`Action ID=N` with typed
  params `Param1` (int), `Param7` (float), `Param11` (float sequence), `Param37 EffectID` (effect call), `Param38 ActionID`
  (action call), `Param68 SoundID`, `Param70 Tick` … plus a `ResourceSet`: Vector1 = child effects, **Vector2 = textures**
  (every id is an `s000NNN.tpf` in `sfx9999res`), Vector4 = the action types used, Vector5 = the behaviour classes (2101 2023
  2032), Vector3 empty in all 11. Action types used: 0 1 5 14 28 35 40 45 55 59 70 75 79 87 105 and DS2-only 11001 15000
  15001 18000 20004.
- **DS3 FXR3** (OBSERVED in the 11 dumps; names SOURCE: fxr docs, `ActionType` enum, https://fxr-docs.pages.dev):
  `StateMap` (states with conditions on external values / state time) → `Container` → `Effect` → `Action Id=N` with
  `Fields1/2` (ints, floats) and `Properties1/2` (Scalar/Vector/Color with interpolation, keyframes, loop, `Modifiers`).
  Ids used: 1 NodeAcceleration, 34 NodeSpin, 35 StaticNodeTransform, 55 ParticleAcceleration, 75 NodeSound, 84
  ParticleAccelerationRandomTurns, 105, 128 NodeAttributes, 129 ParticleAttributes, 130, 131 ParticleModifier, 132
  SFXReference, 199 StateConfigMap, 200, 300 PeriodicEmitter, 399 OneTimeEmitter, 400/403/404 Point/Sphere/Box emitter
  shape, 500 NoSpread, 501 CircularSpread, 600 PointSprite, 602 QuadLine, 603 BillboardEx, 604 MultiTextureBillboardEx,
  606 LegacyTracer, 608 RadialBlur, 609 PointLight, 10100 / 10400 / 10500 (unnamed, one each per effect).

**DS1 and DS2 are one effect model** (OBSERVED): the same action numbers (75 sound, 28 cone emitter, 59 billboard, 40
tracer, 55, 105 …), the same node/param type numbers (68 SoundID, 70 Tick, 11 float sequence, 37/38 effect/action call) and
the same behaviour classes (2101, 2023, 2032). DS3 keeps a few legacy numbers (1, 34, 35, 55, 75, 84) but renumbered
emitters and appearances into the 300/400/500/600 blocks and added state maps, external values and the 10x00 blocks.

### DS1 FFX → DS3 FXR3 (the valuable direction)

| Concept | Maps? | Evidence |
|---|---|---|
| Sound | **Directly**: action 75 in both, same id space. DSR's Soul Arrow / Fireball ids 21201, 21209, 21210, 7100 all exist in DS3's `fdp_main.fev` as `s000021201` … `s000007100` | OBSERVED (DS3 even plays 21210 on its own Soul Arrow bullet) |
| Textures | **Data maps, ids don't**: DSR billboards carry `TextureID` (Soul Arrow + Fireball use 1036 1046 1048 1049 1055 2002 20003 20012 20015 20016 20030 20031 50000 34); DS3 puts the id in a field of 600-604. Only 20030 and 20031 exist in DS3's commoneffects_resource, so the rest need new DS3 ids | OBSERVED |
| Texture encoding | **Re-wrap only**: DSR tpfs are DXT1 (format byte 1), BC7 (38) and BC5 (36); DS3's are DXT1 (0) and BC7 (102). Same DDS payloads, different TPF format byte | OBSERVED (DDS headers: DXT1, DX10 dxgi 98 = BC7, 83 = BC5); BC5 support in DS3 effect textures UNKNOWN |
| Models | DSR's three spells use none; DS3 Fireball uses `s03000.flver` (inferred from a matching number) | OBSERVED / INFERRED |
| Emitters | **Map with a table**: DS1 28 ClusterEmitterCone / 32 Box → DS3 300/399 emitter + 400-405 shape + 500/501 spread | INFERRED (names match; parameters not compared field by field) |
| Particles (billboards, tracers, radial blur) | **Map with a table**: DS1 59/71 billboard → 603 BillboardEx; 40 tracer → 606 LegacyTracer; 107 radial blur → 608 RadialBlur | INFERRED |
| Movement | **Partly direct**: 55 acceleration in both; DS1 84 wobbling vs DS3 84 random turns (same number, maybe not the same meaning) | INFERRED |
| Colours, curves, lifetime | **Map**: DS1 `FloatSequence` keyframes and `TickNode` times → DS3 Properties with interpolation and keyframes; lifetimes → 128/129 attributes | INFERRED |
| Cluster vs particle level | **Doesn't map directly**: DS1 has separate Cluster* and Particle* actions (a cluster of particles); DS3 has node/particle split and GPU particles (10000) | INFERRED |
| States, conditions, external values | **No DS1 counterpart** (DS1 has a simple state list); a converter would emit one state | OBSERVED (DS3 StateMap, ExternalValueList) |
| 10100 / 10400 / 10500, 609 point light | **No DS1 counterpart**; copy from the DS3 template effect | OBSERVED (present in every DS3 spell effect) / UNKNOWN meaning |
| Behaviour classes 2101/2121/2023/2032 | **No DS3 counterpart**; their meaning (UNKNOWN) decides how a DS1 call becomes a DS3 container | UNKNOWN |

### DS3 → DS2 (brief)

- Sounds: DS3's `s000523002`, `s000524002`, `s000525000` are not in DS2's `frpg2*.fev` (OBSERVED). They need porting into
  DS2's FMOD banks (FSB + FEV editing): UNKNOWN tooling.
- Textures: DS3 uses BC7; every DS2 spell texture seen is DXT1/DXT5 (OBSERVED). Whether DS2 effects accept BC7 is UNKNOWN;
  transcoding to DXT5 is the safe route.
- Structure: everything DS3 added (state maps, GPU particles, point lights, 10x00) has no DS2 slot; the converter would
  rebuild a DS1-style effect from DS3 parts. FFXDLSE writes byte-identically (below), so writing is not the problem.

### DS2 → DS3 (brief)

- Same model as DS1 (above), so a DS1 → DS3 converter covers DS2 via a node-to-param adapter. DS2-only actions 11001,
  15000, 15001, 18000, 20004 need their own mapping or are dropped (UNKNOWN meaning).
- Sounds: DS2's `s000005000` … are not in DS3 (OBSERVED); they need porting, or the DS3 template's sound is kept.
- Textures: DS2 DXT1/DXT5 `s000NNN.tpf` → re-wrap with DS3 format bytes and new ids (INFERRED: DXT5 format byte in DS3
  not observed in these 11 effects).

## 4. Tooling (OBSERVED on the 25 extracted effects)

| Format | Read | Write |
|---|---|---|
| DS2 FFXDLSE | yes, XML dump | **byte-identical** round trip on all 11 |
| DS3 FXR3 | yes, XML dump | same length, different bytes; **write → read gives the same model** on all 11 (safe to edit) |
| DSR FXR1 | yes, XML dump | **not stable**: the re-written file is ~7% larger and reads back as a different model on all 4 (SoulsFormats' FXR1 writer is not trustworthy; matters only for writing DSR effects) |
| EvenTorset/fxr (Unlicense) | DS3, Sekiro, ER, AC6, Nightreign (its README); no DS1/DS2 | SOURCE |

## 5. What it would take (INFERRED)

1. **Recolour/retexture a DS3 template** (first step): FXR3 read → change Color properties of 603/604 actions → write under a
   new id in the Bonfire DS3 build's `commoneffects_effect` → point the ported spell's Bullet/Magic sfx fields at it. Days.
2. **DSR → DS3 converter for spells**: an action map for the ~19 DS1 action types spells use; curve conversion; textures
   copied with the format byte changed and ids moved to a free DS3 range in `commoneffects_resource`; sounds kept as ids;
   DS3 template supplies 10x00/state blocks. Weeks, most of it in-game iteration (no viewer here).
3. **DS2 → DS3** reuses 2 through an adapter, plus sound porting or keeping the template's sound.
4. **DS3 → DS2** only if really wanted: rebuild in DS1 terms, transcode textures, port sounds.

## Open (what would settle the UNKNOWNs)

- The meaning of behaviour classes 2101/2121/2023/2032 and DS3's 10100/10400/10500: compare a few more effects of each kind.
- DSR cast effects: read `c0000.anibnd` TAE events for the spell cast animations with `sfxVariationId` 70/85/90.
- In game: does a recoloured DS3 clone load and show (step 1)? Does a BC5 or DXT5 texture work in a DS3 effect?

## Prototype (2026-11-03): `port-ds3-fx-from-dsr`

GearPort command (src/Fx/DsrToDs3Fx.cs, Rules/fx-dsr-ds3-actions.tsv). Files only; nothing installed, no game run.
Output: `out\ds3\sfx\` (report.txt has every DS1 action of both effects, its mapping or "not mapped", the texture renames
and the validation).

### What it does

| Step | Detail | Label |
|---|---|---|
| Inputs | DSR `sfx\FRPG_SfxBnd_CommonEffects` + `_Patch` (FXR1), DS3 vanilla sfx binders (Bonfire `data\ds3\sfx`, 21 effect + 21 resource) | OBSERVED |
| Effects | DSR `f0020190` (Soul Arrow bullet) → DS3 **900000**; DSR `f0020290` (hit) → DS3 **900001**. The 900000-900999 block is unused in all 21 DS3 effect binders (4394 ids) | OBSERVED |
| Skeleton | The DS3 Soul Arrow effect of the same role is the template: `f000523002` (bullet) and `f000523003` (hit), not `523000` (that is the cast effect). Kept from it: state map, root actions, light 609, the unnamed 10100/10400/10500 blocks, every non-drawing container | design |
| Particles | Every template container that draws (600-608) is removed; each DS1 appearance action becomes a copy of a template container of the same kind with DS1's values: 59/71 billboards → 603 BillboardEx (texture, size, colours, rotation, sprite sheet); 40 tracer → 606 LegacyTracer (texture, colour); 107 radial blur → 608 (template's values). Field positions: EvenTorset/fxr's DS3 layouts, which match the vanilla field counts (603: 17 ints/23 properties, 606: 16/14) | field layout SOURCE + OBSERVED counts; the visual match is UNKNOWN |
| Not carried | Emitters (28/32), movement (55/105/84), transforms (35), lifetimes, blend and orientation stay the template slot's (the games encode blend/orientation differently: DS1 0/2 vs DS3 4/7). DS1 actions 0, 14, 24, 79, 87, 106 have no counterpart and are dropped | design / UNKNOWN meaning |
| Curves | DS1 FloatSequence ticks → DS3 Linear properties in the vanilla layout `[n, min.., max.., t1..tn, v1..vn]` (decoded from vanilla effects); DS1 tick times are kept as they are | layout OBSERVED; time units UNKNOWN |
| Sounds | DSR's 21210 (bullet) and 7100 (hit) kept; both exist in DS3's fdp_main.fev (`s000021210`, `s000007100`) and DS3's own Soul Arrow uses the same ids | OBSERVED |
| Textures | 10 DSR textures → DS3 **89000-89009** (first free 1000-block: 90000-90999 holds 3 vanilla textures). Same DDS data; TPF format byte from DS3's own sfx textures of that DDS format: DXT1 1 → 0, BC7 38 → 102 | OBSERVED |
| Spell link | Op `fx=dsr` in Rules/ds1-ds3-spell-templates.tsv: a cloned bullet takes the converted effect of its DS1 bullet (`sfxIdBullet`/`sfxIdHit` from `out\ds3\sfx\fx-map.tsv`). Soul Arrow is shared and no DS1-only spell uses 20190/20290, so a TEST line makes "Soul Arrow (DS1 FX)" = DS3 Magic/goods **4020000**, only with `port-ds3-from-ds1-spells --fx-test 1` | design |

### Outputs

- `out\ds3\sfx\gearport_dsrfx_effect.ffxbnd.dcx` and `gearport_dsrfx_resource.ffxbnd.dcx`: only the 2 effects / 10 TPFs.
- `out\ds3\sfx\package\sfx\frpg_sfxbnd_commoneffects_effect.ffxbnd.dcx` / `_resource`: vanilla (Bonfire `data\ds3\sfx`) +
  ours, for a me3 package (`<package>\sfx\...`).
- `out\ds3\sfx\fx-map.tsv`, `report.txt`.
- `out\ds3\fx-test\`: `Data0.bdt` etc. from `port-ds3-from-ds1-spells --fx-test 1` (GearPort's DS3 regulation + spell
  4020000 with Bullet 14020000 `sfxIdBullet` 900000 / `sfxIdHit` 900001). The normal `out\ds3` outputs were restored
  byte-identical (sha in `_old\fx\out-ds3\sha-before.txt`). Its name/text is not in a msg file (the shop/text step was not
  run): give it by item id 4020000.

### How the binders load

| Claim | Label | Evidence |
|---|---|---|
| DS3 opens a fixed list of sfx binders: commoneffects, dlc1, dlc2 and one pair per map | INFERRED | Every DS3 sfx path in Smithbox's DS3 file dictionary is one of these 21 pairs; no game-code reading was done. A binder with a new name would not be opened |
| me3 serves a package file at the game's path instead of the archive's | OBSERVED (Bonfire) | Bonfire's me3 package overrides `Data0.bdt`, `msg`, `sound` ... this way |
| So the converted effects must ride in a binder DS3 opens: commoneffects (global: it holds DS3 Soul Arrow's own 523002/523003, which play in every map) | INFERRED | `package\sfx\frpg_sfxbnd_commoneffects_*` are those copies. Whether DS3 also picks up effects added to a binder it already knows (an id table) is UNKNOWN |

### Validation (offline, all pass)

- Both FXR3 re-read with SoulsFormats; write → read gives the same model.
- Every action id they use (0 1 34 35 55 75 105 128-131 199 200 300 399 400 403 500 501 603 606 608 609 10100 10400 10500)
  is among the 56 ids of DS3's 1818 vanilla commoneffects.
- Every texture id they reference in 89000-89999 is a TPF of the resource binder; the template's own texture 50065 stays.
- The 10 TPFs re-read; the override binders hold vanilla + ours (1820 / 359 files).

### What one in-game look proves

Install `package\sfx\*` and `fx-test\Data0.bdt` into a test DS3 package, give spell 4020000 and cast it next to DS3's own
Soul Arrow (1300000):
1. it loads at all (no crash on the binder, the effect and the textures);
2. the projectile and the impact draw DS1's Soul Arrow textures and colours, not DS3's, and play DS1's sounds;
3. sizes, speeds and timing look sane (the UNKNOWN units of DS1 curve times and scales);
4. what is missing (template emitters/lifetimes) — the next mapping step.

### fx-test1: the in-game look (2026-11-03 06:58–07:05, OBSERVED)

Run with `GearPort\_transfer\fx-test1` (RECIPE.md): own me3 package (`package\sfx\*` + `fx-test\Data0.bdt`), savefile
DSC-fx1.sl2 with DS3 Soul Arrow (slot 0) and Soul Arrow (DS1 FX) 4020000 (slot 1) attuned, cast by dscboot's casts
self-test with the Sorcerer's Staff. Screenshots and report in `_transfer\fx-test1\results\` (`zoom-*` = 650,250 500×350
crops, 2×).

| Point (from the list above) | Result | Evidence |
|---|---|---|
| 1. Loads | **Yes**: no crash at boot (commoneffects override with 1820 / 359 files) or on the cast; the game ran the rest of the self-test (6 more spells) and closed by its window | casts-report.txt; the game exited 3 s after the window close |
| Cast | 4020000 casts like Soul Arrow: casts 30 → 29, FP 71 → 70 | casts-report.txt |
| Fly (0.7 s) | Identical for both: the white-blue flare at the staff tip (DS3's cast effect 523000, which is not converted); the bullet has not left yet at 0.7 s | casts-1300000-fly.png / casts-4020000-fly.png |
| 2. Projectile / impact look (2 s) | **Different**. DS3 Soul Arrow: scattered small bright cyan sparks and streaks over ~300 px around and beyond the character (DS3's trailing/dissipating particles). DS1 FX: no discrete sparks; a soft, pale blue-violet diffuse glow (a haze column about head height, right of the character), dimmer and smoother. Something drawn = the effect and its textures loaded (not invisible) | zoom-casts-1300000-mid.png / zoom-casts-4020000-mid.png |
| Missing textures | None seen (no black / checker quads, no pink); the DS1 look is a haze rather than DS1's sharp arrowhead, which fits "blend, emitters, lifetimes stay the template's" (§ What it does) | same |
| 3. Size, speed, timing | **UNKNOWN**: two frames only (0.7 s, 2 s); the arrow itself is caught in neither. A frame at 0.9–1.2 s or a video is needed | — |
| Text | The HUD shows `?MagicName?` for 4020000 (no msg entry, as expected; icon is Soul Arrow's) | casts-4020000-*.png |
| Sound | Not captured | — |

Next: a shot at ~1.0 s after the press to catch the bullet; then map DS1 blend modes (0/2 → DS3 4/7) and emitter
counts so the DS1 particles are not washed out into a haze.

### Converter round 2 (2026-11-03, after fx-test1; files only, not yet seen in game)

`port-ds3-fx-from-dsr --dump` writes `out\ds3\sfx\dump\` (both DS1 effects and both DS3 templates as text, and
`survey.txt`); `--name <msg dir> <id> <text>` puts a test spell's name into a package's item msgbnds (FMG 10/14).
Old binaries, rules and outputs: `_old\fx\bin-before-round2`, `_old\fx\out-sfx-before-round2`, `_old\fx\*.before-round2`.

| Point | Result | Label |
|---|---|---|
| Blend | DS1 `BlendMode` is written as it is into 603/606 `fields1[3]`. survey.txt over every DSR effect (59/71/40) and every DS3 commoneffects 603: both games use the same values, with the same texture formats: 0 and 4 with alpha-less DXT1 (DSR 0: 408, 4: 143; DS3 0: 168, 4: 677), 2 with BC7/DXT5 (DSR 327, DS3 961), 6/7 alike. The round-1 note "DS1 0/2 vs DS3 4/7" was wrong. Soul Arrow: DS1 0 everywhere, the template 4 (fxr docs: Unk0 "seemingly identical to Add") | INFERRED (co-occurrence) |
| Particle lifetimes | DS1 71/40 `Duration` (× `DurationMult`), 59 = the end of its latest curve → the slot's 129 ParticleAttributes duration when it is a positive constant, else its 128 NodeAttributes duration. Bullet: 1 s (template) → 0.2-0.75 s; hit: 0.6 → 0.3-1.5 s | mapping INFERRED; see time units |
| Curve time units | Same in both: seconds over the particle's life. DS1: every 71 curve ends at its `Duration` (0.3, 0.4, 0.6, 0.75 in f0020190). DS3: every 603/608/609 Linear curve of the templates ends at its slot's positive 129 duration (0.8 → 0..0.8, 1.5 → 0..1.5, 0.6 → 0..0.6) or, where 129 is -0.0333, at the 128 duration (0.3, 0.5). So DS1 tick times are kept as they are | OBSERVED |
| Movement | DS1 55 → DS3 55 (gravity, acceleration, accelerationMultiplier), 105 → 65 (gravity, speed, speedMultiplier, maxTurnAngle, followFactor, turnInterval), 28 `EmitterSpeed` → 65 speed, onto the slot of the appearance they follow in DS1's tree, when the slot has that action. Soul Arrow: only the hit's two 55 `MovementFalloffMult` land (most DS1 fields are empty, the bullet slots have no 65); `EmitterSpeed` -1 (3 of 5 cones) is not written (looks like a sentinel) | positions INFERRED (parallel layouts); -1 UNKNOWN |
| Emitter counts / intervals | Not in DS1's emitter actions: SoulsFormats' FXR1 28/32 hold degree, spread, speed (and box size) only; the per-node `nodes[...]` of the unmapped DS1 actions 24/79/87/106 (dump) carry ints and curves whose meaning is unknown. The slots keep the template's 300 (interval / perEmission / totalEmissions) | UNKNOWN |
| Name | fx-test1 package msg: 4020000 = "Soul Arrow (DS1 effect)" (item_dlc1/2, FMG 10 and 14) | done |
| Validation | all offline checks pass (re-read, write→read same model, every action id seen in vanilla DS3, textures present; override binders 1820 / 359 files) | OBSERVED |

fx-test1 package rebuilt: `package\sfx\*` = round 2; `package\Data0.bdt` unchanged and still byte-identical to
`out\ds3\fx-test\Data0.bdt` (the spell rows point at effect ids 900000/900001, which did not change); hashes in
`_transfer\fx-test1\hashes.txt`, round-1 files in `_old\fx\fx-test1-before-round2`. Next run: `_transfer\fx-test2\RECIPE.md`.

### fx-test2: round 2 in game (2026-11-03 07:44–07:47, OBSERVED)

Same setup as fx-test1 with the round-2 package (`_transfer\fx-test2\RECIPE.md`); shots 0.4 / 1.0 / 2 s after the press;
side-by-sides in `_transfer\fx-test2\results\zoom\soularrow-vs-ds1-{early,fly,mid}.png` (DS3 left, DS1 right).

| Moment | DS3 Soul Arrow (1300000) | Soul Arrow (DS1 effect) (4020000) |
|---|---|---|
| 0.4 s | the cast flare at the staff tip: small white-blue spark with a soft cloud | the same flare (DS3's cast effect, not converted) |
| 1.0 s | a crisp white starburst at the staff tip: thin sharp rays in every direction, about head size | **different**: a large soft round white-blue glow (about 2× the DS3 burst), smooth bloom with faint rays, and blue light on the character and the wall; no sharp rays |
| 2 s | scattered small bright cyan sparks around and past the character (the trail fading) | a faint pale blue-violet haze beside the head; dimmer and smaller than fx-test1's (round-2 lifetimes 0.2-0.75 s), no sparks |

- The arrow body in flight is still in neither frame (it flies away from the camera and is gone between 1.0 and 2 s).
- No crash, no missing textures (no black, checker or pink quads); the HUD shows **"Soul Arrow (DS1 effect)"** (`zoom\hud-name-4020000.png`).
- Reading: round 2's DS1 particles now die on DS1's schedule (the haze shrank); the large glow at 1.0 s is DS1's own
  billboards at DS1 sizes (ScaleX 3, Scale2 up to 3) drawn additively, which look bigger and softer than DS3's spiky burst.
  Size, speed and the arrow's shape in flight: still UNKNOWN (a frame at ~0.6 s with the camera to the side would show it).

Ported pyromancy next to DS3's own (`zoom\fireball-vs-firesnake-*.png`, sheets `zoom\sheet-0/1.png`): Fireball (DS3) is an
orange fireball in the Flame hand at 0.4 s, thrown with orange fire at 1.0 s, a small orange burn left at 2 s. Fire Snake
(DS2 port 8041000, GearPort's existing port, not this converter) casts with the Flame too, but its effect is
**monochrome**: a dark grey/black smoke cloud at the hand at 0.4-1.0 s, then (2 s, character crouched with the hand on the
ground) a large white-and-black eruption along the ground; no orange fire anywhere. So its borrowed DS3 effect is not a fire
effect: the next candidate for an FX port (DS2 → DS3) or a better DS3 template.

### DS2 → DS3 adapter: `port-ds3-fx-from-ds2` (2026-11-03; files only, not yet seen in game)

src/Fx/Ds2ToDs3Fx.cs, Rules/fx-ds2-ds3-actions.tsv. `--dump <ids>` writes DS2 effects as text (out\ds3\sfx-ds2\dump\).

| Point | Result | Label |
|---|---|---|
| DS2 Fire Snake's effects | SpellParam 33300000 `sfx0Id` 5114 (cast); BulletParam chain 33300000 → childeBulletId / 02 / 03: only **33300010** has an effect, `bulletSfxId` **5675**, and every step spawns it (childeBulletId03); `explosionSfxId` is 0 on every bullet, so DS2 has **no hit effect** for Fire Snake. Ported: 5675 → DS3 **900002**. The cast effect 5114 is not ported (DS3's cast effect stays) | OBSERVED (DS2 params) |
| Template | DS3 Black Serpent (2407000), the port's template: its bullets have no `sfxIdBullet` (-1), the fire is `sfxIdHit` **524072** on each step bullet; that effect is the skeleton | OBSERVED |
| Model | DS2's calls are `Param38 ActionID + ParamList` with the DS1 action numbers, but the parameters are not in DS1's field order and DS2 uses its own appearance actions: f00005675 draws with **15001** (×3, three textures each), **15000** (sprite-sheet sparks), one **59**, a light **11001** and a distortion **20005**. The adapter reads them by position (Rules/fx-ds2-ds3-actions.tsv) into DS1 typed data (15001/15000 → DS1 71, 59 → 59, 55 → 55, 105 → 105) and the DSR converter does the rest | OBSERVED (dump) / positions INFERRED |
| Result | 5 DS3 billboard slots: textures DS2 36 / 36 / 45 / 39 / 14 → 88000-88003, blend 2 (normal, DS2's value), lifetimes 1 / 0.67 / 2 / 1.33 / 0.17 s, DS2's scale and colour curves (white → orange 1,0.5,0.25 fading) | design |
| Textures | DS2's are DXT5 (TPF format 5); DS3's commoneffects has no plain-DXT5 texture, its BC3 is DX10 dxgi 78 with format byte 5: kept 5 | INFERRED; UNKNOWN in game |
| Sound | DS2's s000005096 is not in DS3's banks: the template's sound is kept | OBSERVED (study §3) |
| Not mapped | 11001 point light (DS2's orange; the template's light stays), 20005 distortion, emitters 28/29/45 (DS2's layout differs), 113, behaviour actions 14/79/35/1 | UNKNOWN / design |
| Wiring | op `fx=ds2` in Rules/ds2-ds3-spell-templates.tsv, set on Fire Snake only: the DS2 spell's first `bulletSfxId` in its bullet tree, converted (out\ds3\sfx-ds2\fx-map-ds2.tsv: ds2Id, ds3Id, templateId), replaces the template effect wherever a cloned bullet carries it. Fire Snake: `sfxIdHit` 524072 → 900002 on 14 bullets (15041000 … 15041023) | OBSERVED (ds2-spells.tsv) |
| Validation | f000900002 re-reads, write → read same model, every action id seen in vanilla DS3, its 4 textures in the TPF binder; override binders 1821 / 363 files (vanilla + DSR + DS2) | OBSERVED (offline) |

Package: `_transfer\fx-test3\` (RECIPE.md). Its Data0.bdt is ds3-build's regulation (= GearPort out\ds3\Data0.bdt, hash
c0b0474d…) through `port-ds3-from-ds2-spells` with `fx=ds2`; only Fire Snake's line of ds2-spells.tsv changed. GearPort's
normal out\ds3 Data0.bdt / ds2-spells.tsv / text-ds2-spells.tsv were restored byte-identical (`_old\fx\out-ds3-before-fxtest3`);
that step also re-wrote out\ds3\msg\engus from the unchanged text tsvs (not backed up before; same inputs).

### fx-test3: DS2 Fire Snake's effect in game (2026-11-03 08:22-08:24, OBSERVED)

Shots `_transfer\fx-test3\results\` (`zoom\fireball-vs-firesnake.png`: Fireball top, Fire Snake bottom, 0.4 / 1.0 / 2 s).

| Moment | Fireball (DS3) | Fire Snake (900002 on the step bullets) |
|---|---|---|
| 0.4 s | orange fireball in the Flame hand | dark grey smoke at the raised hand (Black Serpent's cast effect, CastSfx: not converted) |
| 1.0 s | thrown, orange burst with sparks | the same dark smoke trail at the hand |
| 2 s | small orange fire left at the hand | character crouched, hand on the ground: a **small orange glow at the hand** only; the large white / black eruption of fx-test2 (the template 524072) **is gone**, but no orange fire runs along the ground |

- It casts (3 -> 2, FP 71 -> 48) and nothing crashed; no black, checker or pink quads.
- So 900002 replaced the template's flame but draws almost nothing. Suspects, in order: the DXT5 textures (TPF format byte 5,
  DS3's BC3 byte is for DX10 sRGB; plain DXT5 is UNKNOWN in DS3 sfx), the first of three DS2 textures per 15001 being a mask
  rather than the colour layer, the template emitters (Black Serpent's step effect emits for a moment) with DS2's tiny
  0.02 sizes on 15000. Next: re-encode the four textures as BC7 / DX10, try the second texture of 15001, a frame at 0.6 s
  with the camera to the side.
- Attempt 1 tested nothing: fx-test3's regulation lacks spell 4020000, which test-v3 attunes, and DS3 then had no attunement
  block in memory (DSCollection docs/research/ds3-casts.md).

### DS2 adapter round 2: BC7 textures, second texture (2026-11-03, offline)

- `src/Fx/Bc7.cs`: DXT1 / DXT5 → BC7 (mode 6, per-block bounds endpoints, every mip) into a DX10 DDS (DXGI 98), TPF format
  byte 102 (DS3's BC7 byte). Round trip (own decoder) on mip 0: mean error 0.1-4.9 / 255 per channel. No tool needed.
- `port-ds3-fx-from-ds2 --bc7 1` re-encodes; `--second-texture 1` draws 15001 with its second texture (DS2 36 → 67, 39 → 63);
  `--fx-variant NAME` writes to `out\ds3\sfx-ds2-NAME`. Variant A (`bc7a`: BC7, first texture), variant B (`bc7b`: BC7, second
  texture): all offline checks pass. Same effect file (900002), different textures behind 88000-88003.
- `fx=ds2` now applies only with `--fx-test 1` (900002 is not production-ready): GearPort's production out\ds3 and
  ds3-build have Fire Snake on the template's effect again; `_transfer\batch2\package\Data0.bdt` is the test build.
- Live test: `_transfer\batch2` runs b2a (variant A, Fire Snake slot 11) and b2d (variant B), with the 0.6 s side shot.

### DS2 adapter round 3: why Fire Snake drew black (2026-11-03, offline after batch2)

- batch2 b2a / b2d: variants A and B are visible but draw as black / grey smoke.
- Textures ruled out: `Bc7.PfimError` decodes our BC7 with Pfim (independent of `Fx/Bc7.cs`) against the DXT5 source: 0-4 / 255
  RGB; `Bc7.Stats`: the four DS2 textures are bright where opaque (mean RGB 180-255 where alpha > 128). Both now in the report.
- color2 ruled out: the template's (f000524072) is `One`. `Billboard` now writes color2 white when the DS1 data has no Color1
  (the DS2 adapter fills Color2 only) and reports the template's value.
- Blend: A/B wrote DS2's 2 into 603 fields1[3]; the template's fire slots use 4 and the DSR conversions 0 (both additive,
  survey). `--ds2-blend ds2|template|N` (default ds2); variant C = `--bc7 1 --ds2-blend template --fx-variant bc7c`.
  Live test prepared: `_transfer\batch2` b2f (`modroot-c`).
- `--dump-ds3 BINDER ID...` writes DS3 effects as text (template next to our conversion).

### Round 4 (2026-11-03, after b2f)

- b2f: variant C still showed black smoke at the hand: it is Black Serpent's own CastSfx (524070/524071), kept on the
  cloned Magic row. New op `cast=MAGICID` (Ds3From2Spells); Fire Snake takes Fireball's.
- 900002 still showed nothing on the ground. Checked: sfxIdHit link, binder override, TPF headers (`--dump-tpf`), FXR3
  reference lists (now in `--dump-ds3`), slot structure. `--keep-template-tex 1` = variant D (diagnostic, sfx-ds2-bc7d).

### Production (2026-11-04, after b2l)

Variant E is the default: `port-ds3-fx-from-ds2` now uses BC7 (`--bc7 0` to turn off), the template's blend
(`--ds2-blend ds2` for DS2's) and the template's emitter billboard slots (`--proto-slot` other than `emitter` for the node
slot); `fx=ds2` applies without `--fx-test` (`--fx-test 0` leaves the template's effect). Production out\ds3\sfx-ds2 is
byte-identical to the b2l variant E. Installed: ds3-build Data0 ce973dd9…, ds3-build\sfx (vanilla + the DSR conversions +
Fire Snake 900002), served by me3 as the ds3-build package. (2): no other DS2 -> DS3 or DSR -> DS3 conversion is in production
or uses a ground / emitter effect: Fire Snake is the only fx=ds2 port; fx=dsr (Soul Arrow 900000/900001) stays test-only.

## 2026-11-05: more source looks (src1 / src2, test variants; b2n)

Converted beyond Fire Snake (GearPort `--fx-variant src1|src2`; production `out\ds3\sfx`, `sfx-ds2` untouched): DSR Gravelord
Sword / Greatsword Dance (20245 / 20246 -> 900100 / 900101, template Wrath of the Gods 525312), DS2 Lifedrain Patch (5147 ->
900003, Pestilent Mist 527402), Repel (5138 -> 900004, Twisted Wall of Light 526512), Flame Swathe (5106 -> 900005, Profaned
Flame 524553). DSR jobs after Soul Arrow take ids from 900100 (`DsrToDs3Fx.SecondBlock`), clear of the DS2 block 900002-.

New rules (src2, `DsrToDs3Fx.cs`):
- **DS1 70 ClusterAppearanceMultiTexBillboard -> DS3 603 BillboardEx**: TextureID1 (DS3 603 holds one texture), Scale2 / Scale1,
  Color2 -> color1, Color1 -> color2, RotZ, RotSpeedZ, BlendMode, Duration x DurationMult -> lifetime. TextureID2 / 3 (the
  scrolling overlays, Tex2/3 UV scroll) are DROPPED. DS3 604 MultiTextureBillboardEx would hold them: not mapped yet (field
  layout from EvenTorset/fxr, no DS3 template slot in the ports' templates).
- **DS1 108 Particle3D -> DS3 605 Model** in a copy of the first model slot of a donor DS3 effect (`ModelDonorEffect` f525501,
  Wrath of the Gods' family). The DS1 model is NOT converted (DSR sfx FLVER2 v2000C, material S[D]_Add.mtd; DS3 needs v20014
  and DS3 sfx materials): `ModelMap` draws the closest DS3 model, s10002 (0.39 x 0.38 x 2.41, S[A]) for the Gravelord blade
  s15225 (0.39 x 0.96 x 3.43, S[D]_Add), sized x 3.43 / 2.41 so the blade keeps DS1's length; DS1 Scale, RotX/Y/Z, RotSpeedZ,
  Color2 -> color1, Color1 -> color2, BlendMode (605 fields1[6]), lifetime. The DS1 texture s15225 is not used (the DS3 model
  carries its own material, texture s10020). 605 layout: fields1 [0] orientation [1] model [2-4] scaleVariation [5]
  uniformScale [6] blendMode; properties1 [0-2] size [3-5] rotation [10] angularSpeedZ [12-14] color1-3 (fxr.ts,
  ActionData[Model].games[DarkSouls3]).
- Tools: `port-ds3-fx-from-ds2 --find-ds3 BINDER ACTION` (DS3 effects using an action: 269 use 605 in commoneffects),
  `--models BINDER [ID...]` (sfx FLVERs: vertices, size, materials); `row ds2|dsr PARAM ID...`.

Still unmapped (counts over the 8 converted effects):
- DS1 (DSR): 79 (unknown, 32 calls), 87 (unknown, 4), 106 (unknown, 8), 24 (unknown, 5), 30 ClusterEmitterCircle (6, no
  rule: the template's emitter shape stays), 17 and 15 (no rule), 14 (call / lifetime control), 107 radial blur where the
  template has no blur slot; DS1 sounds after the first (one 75 per template).
- DS2 (FFXDLSE adapter): 79, 35, 1 (transform / node: the template's), 28 / 29 / 45 emitters (DS2 layouts differ from DS1's
  28: the template's emitter), 11001 point light (the template's 609 stays), 20005 / 20004 distortion (DS2-only), 113, 87,
  31, 14; sounds (DS2's ids are not in DS3's banks: a sound port).
- Not converted at all: DS2 Lifedrain Patch's explosion 5296 and muzzle 5378, Flame Swathe's muzzle 5377 (only the first
  bulletSfxId of each tree is ported).

## 2026-11-08: why the Gravelord blade ring does not draw (b2o), and the staged fix (package\b2p, not run)

b2o (OBSERVED): Gravelord Sword / Greatsword Dance cast, but no blade at any shot from 0.4 to 6 s. Offline study
(C:\Modding\scratch\gravelord-study: dumps of the converted f900100, the donor f525501 and the template f525312;
`port-ds3-fx-from-dsr --dump-fxr BINDER ID OUT`):
1. **The ring is not in the effect.** DSR f20245 draws ONE blade (108 model s15225, plain 28 emitter, rise-up 15 not mapped)
   plus glow billboards; the three 30 ClusterEmitterCircle actions belong to billboards. DS1's ring is bullets: Magic 5100 ->
   Bullet 6400 (spawner: life 0.06, hitRadius 0.1, no sfx, EmittePosType 1) -> HitBulletID 6410 (blade: sfx 20245, life
   0.5, hitRadius 0.8, atk 12000); 6411 / 6412 (the same blade) are only reached by the cast animation (sfxVariation 45),
   which the port does not use (it plays Wrath of the Gods'). OBSERVED (params) / INFERRED (TAE not read).
2. **The port flattened the chain.** Ds3From1Spells pairs DS1's chain [6400, 6410] with the template's [13531000]: only
   6400 is paired, so Bullet 14014000 got the spawner's life 0.06 s and hitRadius 0.1 (6410's blade life, radius and
   damage source were dropped); b2n's Data0 then set sfxIdBullet 900100 on that 0.06 s bullet. DS3 stops a bullet's
   emitters when it dies (bulletSfxDeleteType_byLifeDead 0, "Emitter Stopped"). OBSERVED (params).
3. **Rotations in the wrong unit.** DS1 rotations are radians (1.57 / 1.5708 / 3.14), DS3's degrees (f525501 rotationZ 180,
   the templates' 360): the blade's 90-degree stand-up was written as 1.57 degrees, so the model lay flat at the caster's
   feet. Same for every converted billboard rotation and angular speed. OBSERVED (values).
4. Also different from the donor, not changed: size 1.25 / 1.25 / 1.07 (donor 0.15 / 0.15 / 0.19-0.375; DS1 scale x 3.43 /
   2.41), blend 2 (donor 4), particle life 0.75 (donor 0.2). Vanilla DS3 precedent for "several hits around the caster":
   Firestorm 12403000 (EmittePosType 1, numShoot 2, randomCreateRadius 15, life 0.1, no sfx) -> child 12403100 (sfx, life 0.5).

Staged fix (`_transfer\batch2\package\b2p`, profile `b2p.me3` = b2o's + b2p after b2n; NOT booted):
- Effects f900100 / f900101 from `port-ds3-fx-from-dsr --fx-variant src3 --fx-rad-to-deg 1` (new option, off by
  default; rotationX 89.95, rotationZ 57.3), copied into a copy of b2n's effect binder (`--replace-fxr`). Production
  out\ds3\sfx is untouched (Soul Arrow / Fire Snake would change too with the option: check them before turning it on).
- Data0 (`ds3-set ... +from`, 14 cells, ds3-regdiff): DS1's two stages back. Spawner 14014000: no sfx / hit sfx / attack,
  numShoot 3, randomCreateRadius 3, hitBulletId -> new 14014100 = the blade: sfx 900100, hit sfx 525313, attack 14014001,
  life 0.5, hitRadius 0.8 (DS1 6410), shared hit list. Greatsword: 14015000 numShoot 2 -> 14015100 (sfx 900101).
- UNKNOWN until a boot: randomCreateRadius's unit (vanilla 8-20 for Firestorm-sized areas; 3 may put the blades close
  together), whether the blades now stand and draw, and the damage feel (3 blades, radius 0.8, shared hit list as DS1).
- If it works, the production rule (`ds1-ds3-spell-templates.tsv` 5100 / 5110) and Ds3From1Spells' chain pairing need the
  same two-stage shape; not done.
