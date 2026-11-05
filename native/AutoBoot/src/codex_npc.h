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
// codex-links run 6 (MASTER at the Firelink bonfire): the Fire Keeper's talk menu showed its name header but no tab
// gave category 0x12, and statically the tab's request is only posted with 0x4d (menu texts, exe+0x75df30), so the
// talk header is likely another class. Until that is settled: [codex_link] npc_diag (instances, calls, NpcName lookups
// with their callers), npc_scan (F7: where an NpcName id sits in the watched instances) and npc_class / npc_offset
// (read the id there instead); see codex_npc.cpp.
namespace codexnpc {

// Render thread, every frame in the world: offers the NPC whose name the talk menu shows.
void Tick(GameId game, ULONGLONG now);

}  // namespace codexnpc
}  // namespace autoboot
