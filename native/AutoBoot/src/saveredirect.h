#pragma once

#include "games.h"

namespace autoboot {
namespace saveredirect {

// [save] redirect = <file> in dscboot.ini: the game's own save file (DSR DRAKS0005.sl2, DS2 DS2SOFS0000.sl2, or
// [save] match = <file name>) is opened, probed, renamed and deleted at <file> instead, so a test plays a kit save and the
// real one is never touched (the idea of me3's savefile option). Paths whose file name starts with the save's name
// (DRAKS0005.sl2.bak and the like) map to <file> plus the same suffix. Off when the key is absent. Every rewrite is logged.
// Any other .sl2 the game opens, probes or changes while the redirect is on is logged once per path and access:
// "saveredirect: open (not redirected): <path> access=<r|w> (<api>)" (a watchdog can stop the game on the first one).
// [save] required = 1 (dscboot-local.ini or dscboot.ini) without a redirect: Install refuses.
// Returns false only when a redirect was asked for and could not be put in place (the caller then closes the game).
bool Install(GameId game);
bool Active();

}  // namespace saveredirect
}  // namespace autoboot
