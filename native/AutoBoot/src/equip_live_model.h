#pragma once
#include <cstddef>
#include <cstdint>
#include <set>
#include <string>
#include <vector>

namespace autoboot {

// What the player has equipped, read from the running game's memory (equip_live.h) and sent to the launcher on every
// change: "equip" <game> <ids>. The pure parts live here so they can be tested without a game.
namespace equip_live {

// DSR's inventory as (record type << 32 | item id): type 0x00000000 weapon (and ammo), 0x10000000 armour,
// 0x20000000 ring, 0x40000000 goods (codex_item.cpp reads the same entries).
using DsrInventory = std::set<uint64_t>;
inline uint64_t DsrKey(uint32_t type, uint32_t id) { return (static_cast<uint64_t>(type & 0xF0000000u) << 32) | id; }

// DSR keeps 20 equip ids in the save's own order (docs/research/save-dsr.md, +0x304): L1 R1 L2 R2, four ammo slots,
// head chest hands legs, hair, ring 1 ring 2, five quick items.
constexpr int kDsrSlots = 20;

// Scores 20 u32 as DSR's equip id array against the held inventory. -1: not this array (a slot holds something it
// cannot: an id the inventory does not have, or a missing armour piece). Otherwise the number of slots whose item was
// found in the inventory (bare fists, naked pieces and empty slots do not count).
int DsrScore(const uint32_t* ids, const DsrInventory& inv);

// The best place for the array in a copy of PlayerGameData (u32 aligned, from `from` up to `to`): the highest score,
// the first of equal ones. Returns false when nothing scores. `all` (optional) gets every offset that scored.
bool FindDsr(const std::vector<uint8_t>& pgd, size_t from, size_t to, const DsrInventory& inv, size_t& offset,
             int& score, std::vector<size_t>* all = nullptr);

// Comma separated decimal u32 (the pipe field).
std::string Csv(const uint32_t* ids, size_t count);

}  // namespace equip_live
}  // namespace autoboot
