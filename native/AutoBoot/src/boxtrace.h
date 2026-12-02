#pragma once
#include "games.h"

namespace autoboot {
namespace boxtrace {

// [trace] box = 1 in dscboot.ini (off by default; DS3 and DS2): write breakpoints on the game's own box state (DS3: the
// storage and held counts, the storage's first two records; DS2: one bag entry's flags, quantity, link and the bag's free
// count, the entry of [trace] box_ds2_id) so a move in the game's own box menu logs which game code makes it ("boxtrace:"
// lines in dscboot.log, static addresses). Keys: box_delay_ms (20000), box_seconds (1500). Reads only.
void Start(GameId game);

}  // namespace boxtrace
}  // namespace autoboot
