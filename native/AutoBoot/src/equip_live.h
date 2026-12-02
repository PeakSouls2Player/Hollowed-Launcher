#pragma once
#include <windows.h>

#include <string>
#include <vector>

#include "games.h"

namespace autoboot {

// The equipment the player has on right now, read from the game's memory and sent to the launcher whenever it changes
// (Michael, 2026-11-18: "the overlay should be reading whats equipped at all times"; the overlay's Equipment page and
// the next game's character follow it). Message: "equip" <game> <ids>, ids comma separated decimal u32 in the save's
// own slot order, so the launcher reads them with the save readers' own rules:
//   dsr: 20 ids (L1 R1 L2 R2, 4 ammo, head chest hands legs, hair, ring 1-2, 5 quick items), as the save at +0x304;
//        found in PlayerGameData by its contents (equip_live_model.h), checked against the held inventory
//   ds3: 22 ids [[GameDataMan]+0x10]+0x32C (L1 R1 L2 R2 L3 R3, 4 ammo, 2 unknown, head chest hands legs, unknown,
//        ring 1-4, covenant; The Grand Archives' DS3 table "Equipped Gear", the save's order at G+0x264)
//   ds2: 20 ids [[GameManagerImp]+0xD0]+0x86C, records of 0x14 bytes (L1 R1 L2 R2 L3 R3, head chest arms legs,
//        2 ammo, 4 unknown, ring 1-4; DS2S-META DS2REData.cs PlayerEquipmentGroup for the first ten; rings at 16-19
//        seen in a real DS2 memory read 2026-11-18)
// [equip_live] enabled = 1 (default) in dscboot.ini.
namespace equip_live {

// Called from the overlay thread's loop. Reads at most every 250 ms while the player is in the world and returns true
// with the message to send when the equipment differs from the last one sent (or after Resend()).
bool Poll(GameId game, ULONGLONG now, bool playerLoaded, std::vector<std::string>& message);

// The next Poll sends what it reads even when unchanged (a new launcher connection).
void Resend();

// The equip ids last read (0 before the first good read): copies at most `max`, returns how many.
int Current(uint32_t* out, int max);

}  // namespace equip_live
}  // namespace autoboot
