#pragma once
#include <cstdint>
#include <string>
#include <vector>

namespace autoboot {

// Launcher box moves applied inside the running game (live sync stage 2, DSR first): the pure record work, tested
// without a game (test/inv_apply_model_test.cpp). inv_apply.cpp runs them on copies of the game's arrays to check a move
// and find the record it starts from, then makes it with the game's own box calls (a direct write left DSR's box menu
// unaware of the item, real boot 2026-12-01); the records they write are the spec of what the game writes. The record formats are the save's own (docs/shared-box.md and
// docs/research/live-inventory.md): what the game itself writes when the player uses the Bottomless Box.
namespace inv_apply {

// DSR's held inventory: entries of 0x1c (type, id, qty, order, exists, durability, unk); indices below `split` are the
// key-item part. `nonKey` / `key` are the counts the game keeps beside them (EquipInventoryData +0x160 / +0x164).
struct DsrHeld {
    std::vector<uint8_t> entries;
    int split = 0;
    int32_t nonKey = 0, key = 0;
};

// DSR's Bottomless Box: records of 0x20 (typed id, order, u16 qty, u16 in use, durability, held unk, 12 x 0) and the
// last used index (-1 or 0.. when empty: the game keeps 0 for an empty box).
struct DsrBox {
    std::vector<uint8_t> records;
    int32_t last = 0;
};

constexpr size_t kDsrHeldEntry = 0x1c, kDsrBoxRecord = 0x20;

// Whether DSR stacks the item in one record (goods, and arrows / bolts: weapon ids 2,000,000-2,199,999).
bool DsrStacks(uint32_t type, uint32_t id);

// Held -> box, `qty` of (type, id). `equipped`: the 20 equip ids (equip_live), an equipped item is never moved.
// Returns "" when done; else why nothing changed. `held` / `box` are changed only on success; `heldTouched` /
// `boxTouched` get the indices written.
std::string DsrPut(DsrHeld& held, DsrBox& box, const uint32_t* equipped, int equippedCount, uint32_t type, uint32_t id,
                   uint32_t qty, std::vector<int>& heldTouched, std::vector<int>& boxTouched);

// Box -> held, `qty` of (type, id).
std::string DsrTake(DsrHeld& held, DsrBox& box, uint32_t type, uint32_t id, uint32_t qty, std::vector<int>& heldTouched,
                    std::vector<int>& boxTouched);

}  // namespace inv_apply
}  // namespace autoboot

namespace autoboot {
namespace inv_apply {

// DS2: the box is a flag of the bag's own entries (docs/research/live-inventory.md): entries of 0x28, id +0x14, kind
// +0x1e (8 goods), flags +0x1f (0x04 in the Item box, 0x02 equipped / in a slot), goods quantity +0x20 (low u16).
// `bag` holds the entries from slot 0 (the list's own header excluded). A move flips the flag of one whole entry; a
// stack moves only whole, and only into a side that has no stack of it yet (DS2 would merge; that is not proven here).
constexpr size_t kDs2Entry = 0x28;
// Returns "" and the entry's index in `slot` when the move can be made; else why not. Nothing is changed.
std::string Ds2Find(const std::vector<uint8_t>& bag, bool put, uint32_t id, uint32_t qty, int& slot);

}  // namespace inv_apply
}  // namespace autoboot

namespace autoboot {
namespace inv_apply {

// DS3: a list of 0x10-byte records (gaitem handle, typed id, qty, index), empty = typed 0xFFFFFFFF. The record of
// `typed` holding at least `qty` (one at a time for a non-goods item), never one whose id is equipped (`equipped`: the 22
// equip ids, nibble or not). "" and its position in `pos`, else why not.
std::string Ds3Find(const std::vector<uint8_t>& records, uint32_t typed, uint32_t qty, const uint32_t* equipped,
                    int equippedCount, int& pos);

}  // namespace inv_apply
}  // namespace autoboot
