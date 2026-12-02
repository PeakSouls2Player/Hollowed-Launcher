#pragma once
#include <string>
#include <vector>

#include "games.h"

namespace autoboot {

// Launcher box moves applied inside the running game (Michael, 2026-12-01: "When one is changed somewhere all 3 are
// adjusted"; stage 2 of live sync). The launcher sends
//   box_put  <game> <seq> <type hex> <id> <qty>     bag -> the game's own box
//   box_take <game> <seq> <type hex> <id> <qty>     the game's own box -> bag
// (type / id as inv_live's records); the move runs on the game's render thread (the overlay's Present hook) and is
// answered with "inv_apply <seq> ok" or "inv_apply <seq> fail <why>"; the next inv_live batch shows it. DSR only so far:
// other games answer "fail not in this game yet", and the launcher keeps its "Changes wait" note for them.
// [inv_apply] enabled = 1 (default) in dscboot.ini.
namespace inv_apply {

// From the overlay thread: a launcher message. True when it was one of ours (queued or answered).
bool Accept(GameId game, const std::vector<std::string>& msg);

// From the Present hook: runs what is queued.
void RunPending(GameId game);

// What this game build can do, for hello's calls list ("box" when moves apply in game).
bool Offered(GameId game);

// Whether launcher equipment changes apply in this game ("equip" in hello): equip_set / equip_clear <game> <seq> <slot>
// <type hex> <id>, answered like box moves. DS3 so far.
bool EquipOffered(GameId game);

}  // namespace inv_apply
}  // namespace autoboot
