#pragma once
#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

namespace autoboot {

// What the player carries, read from the running game's memory (inv_live.h) and sent to the launcher on every change.
// The pure parts live here so they can be tested without a game.
namespace inv_live {

// One inventory record as the game holds it. `box`: in the game's own box (DSR Bottomless Box, DS2 Item box, DS3
// Storage box) rather than held. `type`: the record type nibble (DSR/DS3: 0 weapon, 1 armour, 2 ring, 4 goods; DS2: 0,
// the id says what it is). `id`: the raw id without the nibble (DSR: the stored id with its upgrade digits; DS3: typed
// id & 0x0FFFFFFF; DS2: the ItemParam id). `extra`: DS2 upgrade | infusion << 8, else 0.
struct Item {
    bool box = false;
    uint8_t type = 0;
    uint32_t id = 0;
    uint32_t qty = 0;
    uint32_t extra = 0;
    bool operator==(const Item& o) const {
        return box == o.box && type == o.type && id == o.id && qty == o.qty && extra == o.extra;
    }
};

// "h:4:292:3:0" / "b:0:200000:1:0": list (h held, b box), type nibble (hex), id, quantity, extra.
std::string Record(const Item& item);

// The pipe lines for one inventory, seq numbering this send:
//   inv_begin <game> <seq> <count> <box known 0/1>
//   inv <game> <seq> <records comma separated>   (at most perLine records per line)
//   inv_end <game> <seq>
// `boxKnown` false: the game's box could not be read, the launcher keeps the save's box.
std::vector<std::vector<std::string>> Messages(const char* game, uint32_t seq, const std::vector<Item>& items,
                                               bool boxKnown, size_t perLine = 200);

// FNV-1a over the records (and boxKnown): a cheap "did it change" check.
uint64_t Hash(const std::vector<Item>& items, bool boxKnown);

// DSR keeps the inventory in two arrays sharing one index (EquipInventoryData: count, split, first part, the rest):
// entry i lives in `first` when i < split, else in `rest` at the same index. Returns where entry i is, or -1.
// (codex_item.cpp reads the same way; the split is the key-item part.)
inline long long DsrEntryIndex(int i, int count, int split, bool inFirst) {
    if (i < 0 || i >= count) return -1;
    return (i < split) == inFirst ? i : -1;
}

}  // namespace inv_live
}  // namespace autoboot
