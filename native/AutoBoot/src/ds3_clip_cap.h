#pragma once
// [ds3_clip_cap] (DS3 only, 2026-12-03): raises the capacity of the player's clip-generator list.
//
// DS3 1.15.2 collects a character's hkbClipGenerators into one list (count +0x48, capacity +0x4C, items +0x20). Its
// constructor (0x140F17A00) sets the capacity to 0x2000 for the player and 0x800 for every other character:
//   0x140F17A21  mov ecx, 0x2000 / mov eax, 0x800 / test dl, dl / ... / cmovne eax, ecx / mov [rdi+0x4C], eax
// and allocates the item array from it. The add (0x140F17D70) silently drops anything past capacity, and only listed clip
// generators get an animationInternalId (0x140DAC7C0); a dropped one keeps -1, so every selector skips it and plays its
// first child instead. Stock c0000.behbnd has 7026 clip generators; the Collection's ported movesets bring it past 8192.
// (Research and the boots that proved it: scratch\everyitem\hks\SURVEY.md (l).)
//
// This replaces the 0x2000 immediate before any character loads; the 0x800 of other characters stays.
// Ini: [ds3_clip_cap] cap = N (default 16384; 0 = off, the game's 8192; valid 8193-32767).
#include <cstdint>

#include "games.h"

namespace autoboot {
namespace ds3_clip_cap {

constexpr int kDefaultCap = 16384;
constexpr int kStockCap = 0x2000;

// The constructor bytes around the immediate (unique in DarkSoulsIII.exe 1.15.2).
constexpr const char* kPattern =
    "4C 89 41 40 44 89 41 48 B9 00 20 00 00 B8 00 08 00 00 84 D2 44 89 47 50 0F 45 C1 89 47 4C";
constexpr int kImmOffset = 9;  // the 0x2000 immediate of "mov ecx, 0x2000"

// The value to write for an ini setting: 0 = leave the game alone, else 8193-32767 (anything else: default).
int Effective(int iniValue);

// Checks the bytes at `at` (pattern) and writes the new capacity. Returns true when patched (tests call this on a copy).
bool PatchAt(uint8_t* at, int cap);

void Start(GameId game);

}  // namespace ds3_clip_cap
}  // namespace autoboot
