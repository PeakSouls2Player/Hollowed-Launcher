#pragma once
// [ds3_category_hook] (DS3 only, 2026-12-03, test build): gives three ported weapons their own animation category where
// the game's own choice ignores it (two-handed torch swings, greatbow aim / shot). Research: scratch\everyitem\hks\SURVEY.md.
//
// How DS3 1.15.2 picks a weapon animation (static, DarkSoulsIII.exe EF5E07C5...):
//   CMSG (CustomManualSelectorGenerator) 0x140F17190 -> 0x140F18AD0 (offsetType 13 right / 14 left / 16 both) -> callback
//   0x1409A2100 -> 0x1409A1F30 -> 0x1409A6780 -> 0x14088B920 "ResolveAnim"(chrIns, hand, requestedId) -> final anim id;
//   the CMSG then plays the child whose name contains "aCCC_LLLLLL" (not found: its first child).
//   ResolveAnim reads the hand's weapon id (vtable +0x300; -1 right, -2 left), its EquipParamWeapon row (word +0xEA =
//   spAtkCategory) and, when spAtk > 0, returns spAtk * 1e6 + local IF the character's animation table has that id
//   (0x14081E260); else the requested id (class category) or a hand fallback (a023 right / a048 left).
//   Measured: the ported 298 / 299 / 317 lose that table check for their two-handed / bow ids (034000, 034320, 035500)
//   while the one-handed ones (030000, 030320) pass, so the selector gets another category and plays its first child.
//
// What this hook does: after ResolveAnim, if the hand's weapon family (id / 10000 * 10000) is in `map` and the requested
// local id is one the mapped category has (compiled lists, the install-prep18 TAEs), the result becomes cat * 1e6 + local.
// Everything else (every other weapon, every other id) is the game's own result. Off unless [ds3_category_hook] map is set.
#include <cstdint>
#include <string>
#include <vector>

#include "games.h"

namespace autoboot {
namespace ds3_category_hook {

struct Mapping { int family; int category; };

// "60540000:298,42160000:299" -> mappings (bad items skipped).
std::vector<Mapping> ParseMap(const std::string& s);

// The local ids (anim id % 1e6) a mapped category has; empty = unknown category (no override).
const std::vector<int>& LocalsOf(int category);

// The decision, game-free: given the hand's weapon id, the requested id and the game's result, the id to return.
int Pick(const std::vector<Mapping>& map, int weaponId, int requestedId, int gameResult);

// ResolveAnim's first 0x48 bytes (unique in 1.15.2), and where its vtable +0x300 call and its first table-check call sit.
constexpr const char* kResolveAnim =
    "48 8B C4 55 57 41 54 41 56 41 57 48 8B EC 48 83 EC 70 48 C7 45 B8 FE FF FF FF 48 89 58 08 48 89 70 10 "
    "41 8B F0 44 8B F2 48 8B D9 44 89 45 40 41 8B F8 44 89 45 48 48 8B 81 20 01 00 00 48 85 C0 0F 84 ?? ?? ?? ?? 41 83";
constexpr int kVcallOffset = 0x6C;   // ff 90 00 03 00 00   call [rax+0x300]
constexpr int kHasAnimCall = 0x128;  // e8 rel32            call HasAnim(table, id)
// Debug probes ([ds3_category_hook] debug = N): the offsetType -> category step (0x1409A1F30) and the CMSG child pick
// (0x140F17190), both unique in 1.15.2.
constexpr const char* kCallback =
    "40 57 48 83 EC 30 48 C7 44 24 20 FE FF FF FF 48 89 5C 24 40 48 89 74 24 50 41 8B F0 48 8B D9 33 FF 83 EA 0B";
// The behaviour link step that gives clip generators their animationInternalId from the animation bundles (0x14114CCB0).
constexpr const char* kLink =
    "48 85 D2 0F 84 ?? ?? ?? ?? 48 8B C4 55 53 56 48 8D A8 F8 FD FF FF 48 81 EC F0 02 00 00 48 89 78 08 4C 89 60 E0 48 8B F1";
// DS3's own animationInternalId assigner (0x140DAC7C0): holder, anim-id -> TAE-index map.
constexpr const char* kAssign =
    "4C 8B DC 49 89 53 10 53 55 56 57 41 54 41 55 41 56 41 57 48 83 EC 38 49 C7 43 A8 FE FF FF FF 48 8B DA 48 8B F9 49 8D 43 08";
constexpr const char* kSelect =
    "40 53 48 83 EC 30 8B 81 9C 00 00 00 4C 8B CA 8B 91 98 00 00 00 0F 57 DB 48 8B D9 41 83 C8 FF 49 8B C9 89 44 24 20 E8";

// clip_cap (2026-12-03): DS3 collects a character's hkbClipGenerators into a list whose capacity is set in its constructor
// (0x140F17A21: mov ecx, 0x2000 / mov eax, 0x800 / test dl, dl / cmovne eax, ecx / mov [rdi+0x4C], eax; the item array
// [rdi+0x20] is allocated from +0x4C). Only listed generators get an animationInternalId (0x140DAC7C0); the rest keep -1
// and every selector skips them. Live c0000.behbnd has 8187 clip generators (stock 7026), pkg4 had 8248: the last 56 were
// cut. [ds3_category_hook] clip_cap = N (8193-32767) replaces the 0x2000 immediate; the 0x800 (other characters) stays.
constexpr const char* kClipCap =
    "4C 89 41 40 44 89 41 48 B9 00 20 00 00 B8 00 08 00 00 84 D2 44 89 47 50 0F 45 C1 89 47 4C";
constexpr int kClipCapImm = 9;   // offset of the 0x2000 immediate in the pattern

void Start(GameId game);

}  // namespace ds3_category_hook
}  // namespace autoboot
