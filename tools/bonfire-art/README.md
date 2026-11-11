# Bonfire art

Builds `data/bonfire-art/<game>/<bonfire>.jpg`, one picture for each bonfire in `data/difficulty/bonfires.tsv`, plus
`data/bonfire-art/CREDITS.md`. The launcher shows these on the World page and the loading screen.

- `picks.json`: which wiki file each DSR bonfire uses, and for DS2, an ordered list per area. A DS2 area's bonfires
  take the list's files in turn.
- `ds3map.json`: maps each DS3 BonfireWarpParam row to its `MENU_MapImage` id (offset 16 of the row; rows without a
  picture borrow one from the row that shares their bonfire entity).
- Inputs, not committed: the wiki originals with their `manifest1.json` and `manifest2.json` (MediaWiki imageinfo) in
  `dl/`, and the DS3 pictures decoded from `menu/mapimage/*.tpf.dcx` as `ds3src/MENU_MapImage_<id>.png`.

Run it with `python build_art.py <repo root>` from a folder that holds `dl/` and `ds3src/` next to these files.

In-game shots for DS2 and DSR: `python from_shots.py <repo root> <shots dir> [picks.json] [--only-picked dsr]` takes
`<shots dir>/<game>/<bonfire>-c<N>.jpg` (one boot per bonfire with dscboot's photo-mode self-test, `[photo]
self_test_poses = bonfire`, HUD hidden; the capture harness is not in the repo), crops DS2 shots above the action
prompt photo mode cannot hide, applies the same 16:9 crop and size, and marks each replaced bonfire's CREDITS.md row
"in-game capture (photo mode)". With `--only-picked dsr` only the DSR bonfires named in picks.json are replaced.
Since 2026-11-10 all DS2 pictures and DSR Firelink Shrine are in-game shots; running build_art.py again would put the
wiki pictures back over them.
