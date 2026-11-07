#pragma once

#include "games.h"

namespace autoboot {
namespace attunetrace {

// [trace] attune = 1 in dscboot.ini (off by default; DSR only): finds why DSR's bonfire Attune Magic list shows only vanilla
// spells (DSCollection docs/research/dsr-attunement.md: an exact copy of Soul Arrow's rows under a new id is held but not
// listed). After the world loads it looks up, in the game's memory, the inventory records and the Magic param rows of a
// listed spell (attune_listed, 3000 Soul Arrow) and of a hidden one (attune_hidden, 3005, the kit's copy), puts hardware
// data breakpoints (DR0-DR3) on them and logs every distinct instruction that reads them, with return addresses, as
// static addresses (base 0x140000000). Code that reads the listed spell's record but never the hidden one's is near the
// list's reject point. Keys: attune_listed (3000), attune_hidden (3005), attune_delay_ms (5000), attune_seconds (900),
// attune_rotate_ms (15000: with several copies of a record in memory, the watched pair moves to the next copy).
// Lines: "trace: ..." in dscboot.log. Reads only; never writes game memory.
void Start(GameId game);

// [trace] attune_early = 1 (with attune = 1, DSR only): the EquipParamGoods / Magic accessor hooks from DLL load (call right
// after the [save] redirect is in place, before the params load); see attunehook.cpp.
void StartEarly(GameId game);

}  // namespace attunetrace
}  // namespace autoboot
