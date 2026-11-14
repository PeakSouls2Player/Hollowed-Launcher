#pragma once
#include <windows.h>

#include <cstdint>
#include <string>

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
// DSR (the installed DarkSoulsRemastered.exe, md5 878b4603a2cc1ba2cbcd15fc6248e37e; static analysis after codex-links
// run 10, which saw no NPC name lookup and no live CommonTab at a talk):
//   talk     G = [exe+0x1c88d98] (pattern, through exe+0x71b870 / exe+0x71ba20). The line on screen is G+0x808 (-1:
//            none; FrpgMenuDlgTalk shows it); the talk list is [G+0xba0+8] (entries of 8 bytes, an Event_text id
//            first; FrpgMenuDlgTalkMsgbox shows it).
//   npc      DSR's NpcName text names only bosses and phantoms, so the speaker comes from the line: Conversation ids
//            are <speaker><5 digits>, mapped to the wiki's page titles (kDsrSpeakers, built offline from the game's
//            Conversation FMG and the wiki's NPC pages). A line said while FrpgMenuDlgTalk lives latches its speaker
//            until that talk closes; the plate shows meanwhile, not while resting.
//   rest     the bonfire's Warp page (FrpgMenuDlgWarp), or a talk list offering what only a bonfire's does (Level Up
//            15000100, Warp 15000150, Kindle 15000170, Reverse Hollowing 15000270). A talk with no list (Crestfallen
//            Warrior's, run 10) is no longer a rest. Used only for the area plate (MenuResting).
namespace codexnpc {

// Render thread, every frame in the world: offers the NPC whose name the talk menu shows (none while resting).
void Tick(GameId game, ULONGLONG now, bool resting);

// DSR: resting at a bonfire, as its menus show (see above); false in the other games. Any thread.
bool MenuResting();

// Item text from the game's own loaded messages (the inventory search's names, inv_search.h); "" when not found.
// DS3: the first of the banks (MsgRepositoryImp categories; the game's item name getters try patch, base, DLC1, DLC2:
// weapons 0x73, 0x0b, 0xd3, 0xfb) that has id. DSR: MsgMan's FMG at +8 + bank * 8, the patched one (bank) first, then
// base. Render thread (the repository is found on first use and the scan may take a few tries).
std::string Ds3Text(const uint32_t* banks, int count, int32_t id, ULONGLONG now);
std::string DsrText(uint32_t patchBank, uint32_t baseBank, int32_t id, ULONGLONG now);

}  // namespace codexnpc
}  // namespace autoboot
