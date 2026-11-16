# DRAFT, not applied (2026-11-08): Gravelord Sword / Greatsword Dance in production

Waits for b2q (blend 4, shots in the effect's window) to show glowing blades; the radius below is b2q's to choose.
Evidence: docs/fx-port-study.md "2026-11-08"; _transfer/batch2/README b2o, b2p, b2q.

## 1. The rule (Rules/ds1-ds3-spell-templates.tsv, rows 5100 / 5110)

Today: `dmg=phys;cast=3555000`. Draft: add `fx=dsr;chain=spawner` (a new op, section 2):

    5100  Gravelord Sword Dance       3531000  5310  dmg=phys;cast=3555000;fx=dsr;chain=spawner  (note: blades from DS1's two-stage chain, b2p/b2q)
    5110  Gravelord Greatsword Dance  3531000  5310  dmg=phys;cast=3555000;fx=dsr;chain=spawner  (same)

## 2. Ds3From1Spells (the chain pairing), op `chain=spawner`

Today DS1's chain [6400 spawner, 6410 blade] is paired with the template's [13531000] by position, so the DS3 bullet gets
the spawner's life 0.06 / hitRadius 0.1 and the blade bullet is dropped. With `chain=spawner`:
- The template's first bullet (cloned as today) becomes the SPAWNER: DS1 6400's behaviour (life 0.06, EmittePosType 1)
  plus numShoot = the number of DS1 blade bullets sharing the blade's sfxId_Bullet (6410-6412: 3; 6510-6511: 2),
  randomCreateRadius = R (b2q: 3 or 8, whichever looks like DS1), sfxIdBullet / sfxIdHit / atkBullet_Id = -1,
  hitBulletId = the new child.
- A CHILD row (refBase + next, a clone of the spawner row): DS1 6410's behaviour (life 0.5, hitRadius 0.8, EmittePosType 0,
  numShoot 1, shared hit list), the template's attack (atkBullet_Id, scaled as today), sfxIdBullet = fx=dsr's map of
  DS1 sfxId_Bullet 20245 / 20246, sfxIdHit = the template's hit sfx.
- Ds3From1Verify's bullet checks (hitBulletId exists) cover the child.
This is exactly what package\b2p's Data0 has (ds3-regdiff: 14 cells + the Greatsword radius).

## 3. The effects (port-ds3-fx-from-dsr), these two jobs only

Production must not change Soul Arrow or Fire Snake. Draft: per-job options in `Jobs` instead of the global
`--fx-rad-to-deg` / `--fx-model-keep-blend` switches:

    (20245, 525312, "Gravelord Sword Dance blades ...", RadToDeg: true, ModelKeepBlend: true),
    (20246, 525312, "Gravelord Greatsword Dance blades ...", RadToDeg: true, ModelKeepBlend: true),

and `Deg` / `ModelKeepBlend` read from the job being converted (the global switches stay for test variants). Then
`port-ds3-fx-from-dsr` (production out\ds3\sfx) gives f900100 / f900101 as package\b2q has them, Soul Arrow's
900000 / 900001 unchanged (check: byte-compare those two with today's out\ds3\sfx).

## 4. Order once b2q passes

1. Code (sections 2, 3) + unit check: the two spells' Bullet rows equal package\b2q's Data0 (ds3-regdiff 0 for Bullet
   14014000 / 14014100 / 14015000 / 14015100), Soul Arrow's effects byte-equal.
2. Rebuild ds3-build through the normal path (needs the owner's install line, as the Dark Fog fix had).
3. A kit run on the production layout (like b2m) before anything ships.

## 5. APPLIED in code (2026-11-10, after b2r PASS); not installed by a rebuild

- Rules/ds1-ds3-spell-templates.tsv 5100 / 5110: `fx=dsr;chain=spawner;radius=3;count=3` / `radius=8;count=2` (b2r's tested
  values). Dark Fog 3730 already has `var=1740000`.
- src/Ds1ToDs3/Ds3From1Spells.cs, op `chain=spawner` (+ `radius=R`, `count=N`): the cloned first bullet stays the spawner
  (sfxIdBullet / sfxIdHit / atkBullet_Id -1, numShoot N, randomCreateRadius R, hitBulletId = child); child refBase + 100 = a copy
  with DS1's blade life / hitRadius / numShoot / EmittePosType / shared hit list, hitBulletId -1, sfxIdBullet = fx=dsr's map.
  DS1 has 4 blade rows each (6410-6413, 6510-6513), not 3 / 2: `count` pins the tested numbers until 4 is seen in game.
- src/Fx/DsrToDs3Fx.cs `JobOptions`: 20245 rad->deg + donor blend + model scale 0.5, 20246 the same at 0.25; other jobs as
  before. Command-line switches (test variants) still win.

Staging check (C:\Modding\scratch\gravelord-rebuild, --out there; production out\ untouched):
- port-ds3-fx-from-dsr: f900100 / f900101 dump-equal to the INSTALLED ds3-build ones; Soul Arrow 900000 / 900001 dump-equal to
  production out\ds3\sfx.
- port-ds3-from-ds1-spells on a copy of the installed Data0: 9 differences, all explained:
  - Bullet 14015100 hitRadius 0.8 -> 1: DS1 6510's real value (the stage copied Sword Dance's 0.8). Hitbox only.
  - Magic 4001000 / 4003000 / 4004000 / 4005000 / 4010000 / 4011000 FP and AtkParam 14005001 / 003 atkDark: the school
    calibration (spell-calibration.tsv) now has one shared pair fewer in schools 0 and 2 than the last production build: the
    input changed since then, not this change.
- port-ds3-from-ds2-spells: 557 differences = every DS2 port's Bullet / AtkParam / SpEffect refs renumbered 15M -> 16M
  (FreeBlock): SpEffectParam 15000000-15000070 (weapon passives from other work) now sit in the 15M block. Same rows, new ids;
  anything that names a DS2 port's 15M ref by number would need the new id.
- verify-ds3-from-ds1: spell refs OK (70 spells); range and part / text failures are the staging folder's and the known ones.
