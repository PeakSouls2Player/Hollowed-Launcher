# One Estus Flask: shared progress

Decision: spells-and-estus-decision.md section 5 (approved by Michael 2026-10-30). Code: `src/DSCollection.Core/Migration/EstusProgress.cs`, tests `tests/DSCollection.Core.Tests/Migration/EstusProgressTests.cs`.

The shared character keeps `LauncherCharacter.Estus` = shards used (0-11) and bones used (0-10), at DS3's totals. It only goes up: every read of a linked slot keeps the highest progress seen.

| | Charges | Level |
|---|---|---|
| DS3 | 4 + shards (Ashen's start charge folded in) | + bones |
| DS2 | 1 + shards x 12 / 11, rounded | bones / 2, rounded (+0..+5) |
| DSR | kindle on every lit bonfire: 5 / 10 / 15 / 20 (0-2, 3-6, 7-9, 10-11 shards) | bones x 0.7, rounded (+0..+7) |

`EstusProgress.For(game)` gives that game's flask; `EstusProgress.From(game, flask)` is the smallest progress that gives a flask (carry-over).

## Evidence ledger

- Observed (item-standard.tsv, Ds3ItemNames): flask goods ids. DSR 200-215 (+0..+7, even = filled, odd = drained), DS3 150-171 (+0..+10, two ids per level), DS2 60155000 + 10 x level.
- Inferred: DS2 max charges 13 (1 + 12 shards), from the wikis; `EstusProgress.Ds2MaxCharges`.
- Unknown: where DS3 stores flask capacity (not the item quantity, which is charges left); the meaning of DS2's flask record bytes +10/+11/+12 (reader comment: current/max charges); DSR kindle levels in the save.

## Status (2026-10-30)

- Done: the model, the table, carry-over of the flask level (bones) from the held flask id on every read (`Migrator.AbsorbInventory`).
- Not yet: carry-over of charges (needs the unknowns above), and writing the flask into each game. The writers still keep each slot's own flask as it is (DS2 writer refuses to change a flask record; DS3 writer only follows the filled/drained id flip). Ashen Estus removal on DS3 write is not done.
