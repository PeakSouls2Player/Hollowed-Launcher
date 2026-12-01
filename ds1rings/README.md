# DS1 rings in the Collection DS2 pack (2026-11-10)

13 DS1 rings the item standard maps to DS2 ids 43,000,000 + DS1 id x 1000 were missing from the pack. Built with
Lordran.Tools `collection-ds1-rings` (Echoes RingPorter on DSR data against this pack; run with LR_RING_NO_CENSUS=1,
scratch\everyitem\run-ds1rings.sh) and checked by `collection-ds1-merge` (only added rows: ItemParam +13, RingParam +13,
SpEffectRing.emevd gains the ring events). Installed into ..\pack: regulation (sha256 ad885c9e...), itemname and
detailedexplanation.fmg, 13 icons (template canvas with the DS1 icon).

Backup before: ..\backup-pre-ds1rings-20261110 (regulation + the two FMGs). Rollback = copy those back; the icons can stay.

Effects (build.log): Speckled Stoneplate +25 magic/lightning/fire def; Dusk Crown spell uses x1.5 + max HP x0.5; Ring of Fog
sight detection x0.3; Favor and Protection HP/stamina/load x1.2; Wolf +40 poise; Calamity damage taken x2; Sun's Firstborn
miracle power x1.2 (Sun Seal kind 0x35); Bellowing Dragoncrest sorcery power x1.2 (kind 0x34, by order: CHECK IN GAME).
No DS2 effect (item info says why): Hornet, Dark Wood Grain, Rusted Iron, Orange Charred, Old Witch's.
Source: scratch\everyitem\lr-src (cloud fork of Echoes Lordran.Tools files changed for this).
