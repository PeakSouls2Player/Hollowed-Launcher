#pragma once
#include <windows.h>

#include "games.h"

namespace autoboot {

// "View in Codex" for the NPC being talked to in DS3 (codex_link.h, Kind::Npc), by the name the talk menu shows in
// its header. Found in 1.15.2 (codex-links runs 4-7); addresses come from patterns:
//   repo     = [exe+0x47972a0]  MsgRepositoryImp; the NpcName lookup (exe+0xe19d00) tries categories 0x77, 0x12,
//              0xd7, 0xff of bank 0: fmg = [[[repo+8]+0]+cat*8]
//   fmg      groups of 16 bytes at fmg+0x28 (u32 string base, first id, last id; count u32 [fmg+0xc]),
//            string offsets (u64) at [fmg+0x18], string = fmg + offset (UTF-16)
//   talk     a talk looks its speaker's name up once, as it starts: NpcName lookup <- text constructor exe+0xa672e0
//            (returns to exe+0xa67359) <- name text builder exe+0xa65fa0 (the only caller with the NpcName getter).
//            A hook on the lookup latches that id (run 7: id 2000 "Fire Keeper" at each talk's start, nothing else).
//   menu     the talk list is EventListDialog (a CommandSelectDialog, vtable exe+0x28ef718, 19 slots; built only by
//            exe+0xb4ae70, which sets its "MenuTitle/Text_0"); slot 1 is its deleting destructor. A bonfire's menu
//            and the Homeward Bone's destination popup are EventListDialogs too (run 8). The plate shows while the
//            menu that opened within 1 s of the lookup lives, never while resting at a bonfire.
// Names are read here with fault-free reads, not by calling the game. [codex_link] npc_diag / npc_scan / npc_class /
// npc_offset: diagnostics and an override, see codex_npc.cpp.
//
// DSR (the installed DarkSoulsRemastered.exe, md5 878b4603a2cc1ba2cbcd15fc6248e37e; static analysis 2026-11-05,
// not yet seen live):
//   msg      the NpcName getter exe+0x53db30 (id in ecx) reads fmg = [[MsgMan]+0x3c0] (MsgMan = [exe+0x1c7e3e8], by
//            pattern); MenuOther is [[MsgMan]+0x3e0]. FMG 32-bit: groups of 12 bytes at +0x1c, i32 offsets at +[+0x14].
//   tab      FrpgMenuDlgCommonTab@NS_FRPG draws its committed text by category (slot 16 -> exe+0x70e060): +0x210 icon,
//            +0x214 text id, +0x218 category; 0x12 = NpcName. A live tab with category 0x12 names the NPC (talk menu,
//            shop): that name is offered. No hook needed; with npc_diag the getter is hooked to log its callers.
//   rest     DSR has no animation reader here, so resting is read from the menus: the bonfire's Warp page
//            (FrpgMenuDlgWarp), or a talk list (FrpgMenuDlgTalk, a bonfire's menu is one) up 1 s with no NPC tab;
//            [codex_link] dsr_rest_tab = <category>:<text id> makes it "a tab showing that text" instead. Used only
//            for the area plate (MenuResting); the overlay's own resting state and the pipe are unchanged.
namespace codexnpc {

// Render thread, every frame in the world: offers the NPC whose name the talk menu shows (none while resting).
void Tick(GameId game, ULONGLONG now, bool resting);

// DSR: resting at a bonfire, as its menus show (see above); false in the other games. Any thread.
bool MenuResting();

}  // namespace codexnpc
}  // namespace autoboot
