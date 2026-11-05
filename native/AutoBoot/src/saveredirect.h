#pragma once

#include "games.h"

namespace autoboot {
namespace saveredirect {

// [save] redirect = <file> in dscboot.ini: the game's own save file (DSR DRAKS0005.sl2, DS2 DS2SOFS0000.sl2, or
// [save] match = <file name>[, <file name>...]) is opened, probed, renamed and deleted at <file> instead, so a test plays
// a kit save and the real one is never touched (the idea of me3's savefile option). Paths whose file name starts with a
// match name (DRAKS0005.sl2.bak and the like) map to <file> plus the same suffix. Off when the key is absent. Every
// rewrite is logged. A save file inside <file>'s own folder or a [save] allow = <folder>[; <folder>...] is used as it is.
// Any other save file (*.sl2, *.sl2.*, *.bak in a game's save folder; saveredirect_model.h) the game opens, probes,
// copies or changes:
//   [save] required = 1 (dscboot-local.ini or dscboot.ini): the call fails (ERROR_ACCESS_DENIED), the game is closed
//     and the log says "SAVE refused unmatched open: <path> access=<r|w> (<api>)". Without a redirect Install refuses.
//   otherwise: let through and logged once per path and access, "saveredirect: open (not redirected): <path> access=..."
//     (normal play is unchanged).
// Returns false only when a redirect was asked for and could not be put in place (the caller then closes the game).
bool Install(GameId game);
bool Active();

}  // namespace saveredirect
}  // namespace autoboot
