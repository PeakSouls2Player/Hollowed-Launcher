# DS1 gear in the Collection DS2 pack (2026-11-09)

80 DS1 weapons, shields and catalysts and 249 DS1 armour pieces (every DS1 piece its own DS2 item, even same-named ones),
the DS1 items DS2 lacked (DSCollection catalog audit, C:\Modding\scratch\everyitem\audit.py). Built with Echoes of Lordran's
own porters (WeaponPorter, ArmorPorter + PlayerRig) on DSR data against this pack's regulation: Lordran.Tools
`collection-ds1-gear` (source: cloud fork of EchoesOfLordran\workspace\src\Lordran.Tools, linux build in
C:\Modding\scratch\everyitem\lrpub). Nothing else of Echoes is in it.

- install\ : what was copied into ..\pack (2,437 model/icon files, the regulation, itemname/detailedexplanation.fmg).
  merge-report.txt: the check (only added rows: ItemParam +329, WeaponParam/WeaponReinforceParam +80, ArmorParam/
  ArmorReinforceParam +249; SpEffectWeapon.emevd gains DS1 weapon passives). new-items.tsv: the 329 DS2 item ids.
- Ids (Echoes' scheme): weapons 7,000,000 + DS1 id (DLC 7,9xx,xxx), catalysts 8,3xx,xxx, shields 17M/18M; armour item
  24,0SS,1PP (ArmorParam 14,0SS,1PP, model 40SS).
- Backup of the three replaced files: ..\backup-pre-ds1gear.
- apply.cmd (called by build-pack.cmd) reapplies install\ only when the pack regulation is the one it was built on
  (base-regulation.sha256); otherwise rebuild: next-batch.sh (batches of 24 armour pieces, each on the previous batch's
  regulation) then collection-ds1-merge, in C:\Modding\scratch\everyitem.
- Catalog: DSCollection branch ds1-gear-ds2 (GearPort out\ds2\ds1-to-ds2-gear.tsv as a gear-ports source).
- Not yet: DS1 unique movesets (weapons use their DS2 template class moveset, as every port does; the pack has no
  custom movesets yet), in-game check.
