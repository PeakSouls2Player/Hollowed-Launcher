#pragma once
#include <windows.h>

#include "games.h"

namespace autoboot {

// "View in Codex" for the NPC being talked to in DS3 (codex_link.h, Kind::Npc), by the name the talk menu shows in
// its header tab. Found statically in 1.15.2 (codex-links run4\npc-findings.md); addresses come from patterns:
//   tab      = a live FrpgMenuDlgCommonTab@NS_SPRJ (launcher_entry watches it for its objects); it shows
//              icon int [tab+0x178], text id int [tab+0x17c] from FMG category int [tab+0x180] (0x12 = NpcName,
//              committed from a request by exe+0x69b980 and drawn by exe+0x69bb00)
//   repo     = [exe+0x47972a0]  MsgRepositoryImp; the NpcName lookup (exe+0xe19d00) tries categories 0x77, 0x12,
//              0xd7, 0xff of bank 0: fmg = [[[repo+8]+0]+cat*8]
//   fmg      groups of 16 bytes at fmg+0x28 (u32 string base, first id, last id; count u32 [fmg+0xc]),
//            string offsets (u64) at [fmg+0x18], string = fmg + offset (UTF-16)
// The lookup is done here with fault-free reads, not by calling the game.
namespace codexnpc {

// Render thread, every frame in the world: offers the NPC whose name the talk menu shows.
void Tick(GameId game, ULONGLONG now);

}  // namespace codexnpc
}  // namespace autoboot
