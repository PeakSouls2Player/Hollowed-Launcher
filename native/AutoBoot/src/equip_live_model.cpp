#include "equip_live_model.h"

#include <cstring>

namespace autoboot {
namespace equip_live {

namespace {
constexpr uint32_t kEmpty = 0xFFFFFFFFu;
constexpr uint32_t kFists = 900000, kNakedFirst = 900000;
constexpr uint32_t kWeapon = 0x00000000u, kArmor = 0x10000000u, kRing = 0x20000000u, kGoods = 0x40000000u;

bool Has(const DsrInventory& inv, uint32_t type, uint32_t id) { return inv.count(DsrKey(type, id)) != 0; }
}  // namespace

int DsrScore(const uint32_t* ids, const DsrInventory& inv) {
    int hits = 0;
    // A slot that holds `bare` (fists, a naked piece) or nothing, or an item of `type` the player holds.
    auto slot = [&](uint32_t v, uint32_t type, uint32_t bare, bool emptyOk) {
        if (v == bare && bare != 0) return true;
        if (v == kEmpty) return emptyOk;
        if (v == 0) return false;
        if (!Has(inv, type, v)) return false;
        hits++;
        return true;
    };
    for (int k = 0; k < 4; k++)
        if (!slot(ids[k], kWeapon, kFists, true)) return -1;
    for (int k = 4; k < 8; k++)
        if (!slot(ids[k], kWeapon, 0, true)) return -1;
    // Armour: never empty, the naked piece stands in (900000 head, 901000 chest, 902000 hands, 903000 legs).
    for (int p = 0; p < 4; p++)
        if (!slot(ids[8 + p], kArmor, kNakedFirst + 1000u * p, false)) return -1;
    for (int k = 13; k < 15; k++)
        if (!slot(ids[k], kRing, 0, true)) return -1;
    for (int k = 15; k < 20; k++)
        if (!slot(ids[k], kGoods, 0, true)) return -1;
    return hits;
}

bool FindDsr(const std::vector<uint8_t>& pgd, size_t from, size_t to, const DsrInventory& inv, size_t& offset,
             int& score, std::vector<size_t>* all) {
    bool found = false;
    score = -1;
    for (size_t o = from & ~size_t(3); o + kDsrSlots * 4 <= pgd.size() && o <= to; o += 4) {
        uint32_t ids[kDsrSlots];
        std::memcpy(ids, pgd.data() + o, sizeof(ids));
        int s = DsrScore(ids, inv);
        if (s < 0) continue;
        if (all) all->push_back(o);
        if (s > score) {
            score = s;
            offset = o;
            found = true;
        }
    }
    return found;
}

std::string Csv(const uint32_t* ids, size_t count) {
    std::string out;
    for (size_t i = 0; i < count; i++) {
        if (i) out += ',';
        out += std::to_string(ids[i]);
    }
    return out;
}

}  // namespace equip_live
}  // namespace autoboot
