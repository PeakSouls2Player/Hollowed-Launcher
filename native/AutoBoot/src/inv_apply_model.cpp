#include "inv_apply_model.h"

#include <cstring>

namespace autoboot {
namespace inv_apply {

namespace {

constexpr uint32_t kEmpty = 0xFFFFFFFFu;

uint32_t Get(const std::vector<uint8_t>& b, size_t at) {
    uint32_t v;
    std::memcpy(&v, b.data() + at, 4);
    return v;
}
void Put32(std::vector<uint8_t>& b, size_t at, uint32_t v) { std::memcpy(b.data() + at, &v, 4); }
uint16_t Get16(const std::vector<uint8_t>& b, size_t at) {
    uint16_t v;
    std::memcpy(&v, b.data() + at, 2);
    return v;
}
void Put16(std::vector<uint8_t>& b, size_t at, uint16_t v) { std::memcpy(b.data() + at, &v, 2); }

int HeldCount(const DsrHeld& h) { return static_cast<int>(h.entries.size() / kDsrHeldEntry); }
int BoxCount(const DsrBox& b) { return static_cast<int>(b.records.size() / kDsrBoxRecord); }

// Held record fields.
size_t H(int i, size_t field) { return static_cast<size_t>(i) * kDsrHeldEntry + field; }
size_t B(int i, size_t field) { return static_cast<size_t>(i) * kDsrBoxRecord + field; }

bool HeldIs(const DsrHeld& h, int i, uint32_t type, uint32_t id) {
    return Get(h.entries, H(i, 0)) == type && Get(h.entries, H(i, 4)) == id && Get(h.entries, H(i, 0x10)) != 0;
}
bool BoxIs(const DsrBox& b, int i, uint32_t typed) {
    return Get(b.records, B(i, 0)) == typed && Get16(b.records, B(i, 0xa)) == 1;
}

void ClearBox(DsrBox& b, int i) {
    std::memset(b.records.data() + B(i, 0), 0, kDsrBoxRecord);
    Put32(b.records, B(i, 0), kEmpty);
    Put32(b.records, B(i, 4), kEmpty);
    Put32(b.records, B(i, 0xc), kEmpty);
}

}  // namespace

bool DsrStacks(uint32_t type, uint32_t id) {
    return type == 0x40000000u || (type == 0 && id >= 2000000 && id < 2200000);
}

std::string DsrPut(DsrHeld& held, DsrBox& box, const uint32_t* equipped, int equippedCount, uint32_t type, uint32_t id,
                   uint32_t qty, std::vector<int>& heldTouched, std::vector<int>& boxTouched) {
    if (qty == 0) return "nothing to move";
    if ((type & 0x0FFFFFFFu) != 0 || (type >> 28) > 4 || (type >> 28) == 3) return "not an item type";
    // An equipped item stays where it is (the game's own box does not take it either).
    // Only the slots of the item's own type (ids repeat across types: Havel's Ring 100 and goods 100): 0-7 hands and ammo
    // (type 0), 8-11 armour (1), 13-14 rings (2), 15-19 quick items (4); equip_live.h's order.
    uint32_t kind = type >> 28;
    int lo = kind == 0 ? 0 : kind == 1 ? 8 : kind == 2 ? 13 : 15, hi = kind == 0 ? 7 : kind == 1 ? 11 : kind == 2 ? 14 : 19;
    for (int k = lo; k <= hi && k < equippedCount; k++)
        if (equipped[k] == id) return "it is equipped (or a worn item shares its id)";
    bool stacks = DsrStacks(type, id);
    int from = -1;
    for (int i = 0; i < HeldCount(held); i++)
        if (HeldIs(held, i, type, id) && Get(held.entries, H(i, 8)) >= (stacks ? qty : 1u)) { from = i; break; }
    if (from < 0) return "not held (or not that many)";
    if (from < held.split) return "a key item stays in the bag";
    if (!stacks && qty != 1) return "one at a time";
    uint32_t typed = type | id;
    // Where it goes: the same stack in the box (goods), else the first free record.
    int to = -1;
    if (stacks)
        for (int i = 0; i < BoxCount(box); i++)
            if (BoxIs(box, i, typed)) { to = i; break; }
    bool fresh = to < 0;
    if (fresh)
        for (int i = 0; i < BoxCount(box); i++)
            if (Get(box.records, B(i, 0)) == kEmpty) { to = i; break; }
    if (to < 0) return "the box is full";
    if (!fresh && Get16(box.records, B(to, 8)) + qty > 0xFFFF) return "too many for one box stack";

    if (fresh) {
        ClearBox(box, to);
        Put32(box.records, B(to, 0), typed);
        Put32(box.records, B(to, 4), Get(held.entries, H(from, 0xc)));        // order: the held record's
        Put16(box.records, B(to, 8), static_cast<uint16_t>(qty));
        Put16(box.records, B(to, 0xa), 1);
        Put32(box.records, B(to, 0xc), Get(held.entries, H(from, 0x14)));     // durability
        Put32(box.records, B(to, 0x10), Get(held.entries, H(from, 0x18)));
        if (to > box.last) box.last = to;
    } else {
        Put16(box.records, B(to, 8), static_cast<uint16_t>(Get16(box.records, B(to, 8)) + qty));
    }
    uint32_t left = Get(held.entries, H(from, 8)) - qty;
    if (left > 0) {
        Put32(held.entries, H(from, 8), left);
    } else {
        // As the game clears it: type and id 0xFFFFFFFF, quantity and exists 0; order, durability, unk stay.
        Put32(held.entries, H(from, 0), kEmpty);
        Put32(held.entries, H(from, 4), kEmpty);
        Put32(held.entries, H(from, 8), 0);
        Put32(held.entries, H(from, 0x10), 0);
        held.nonKey--;
    }
    heldTouched.push_back(from);
    boxTouched.push_back(to);
    return "";
}

std::string DsrTake(DsrHeld& held, DsrBox& box, uint32_t type, uint32_t id, uint32_t qty, std::vector<int>& heldTouched,
                    std::vector<int>& boxTouched) {
    if (qty == 0) return "nothing to move";
    if ((type & 0x0FFFFFFFu) != 0 || (type >> 28) > 4 || (type >> 28) == 3) return "not an item type";
    bool stacks = DsrStacks(type, id);
    if (!stacks && qty != 1) return "one at a time";
    uint32_t typed = type | id;
    int from = -1;
    for (int i = 0; i < BoxCount(box); i++)
        if (BoxIs(box, i, typed) && Get16(box.records, B(i, 8)) >= qty) { from = i; break; }
    if (from < 0) return "not in the box (or not that many)";
    int to = -1;
    if (stacks)
        for (int i = held.split; i < HeldCount(held); i++)
            if (HeldIs(held, i, type, id)) { to = i; break; }
    bool fresh = to < 0;
    if (fresh)
        for (int i = held.split; i < HeldCount(held); i++)
            if (Get(held.entries, H(i, 0)) == kEmpty && Get(held.entries, H(i, 0x10)) == 0) { to = i; break; }
    if (to < 0) return "the bag is full";

    if (fresh) {
        Put32(held.entries, H(to, 0), type);
        Put32(held.entries, H(to, 4), id);
        Put32(held.entries, H(to, 8), qty);
        Put32(held.entries, H(to, 0xc), Get(box.records, B(from, 4)));     // order: the box record's (the held one's)
        Put32(held.entries, H(to, 0x10), 1);
        Put32(held.entries, H(to, 0x14), Get(box.records, B(from, 0xc)));  // durability
        Put32(held.entries, H(to, 0x18), Get(box.records, B(from, 0x10)));
        held.nonKey++;
    } else {
        Put32(held.entries, H(to, 8), Get(held.entries, H(to, 8)) + qty);
    }
    uint16_t left = static_cast<uint16_t>(Get16(box.records, B(from, 8)) - qty);
    if (left > 0) Put16(box.records, B(from, 8), left);
    else ClearBox(box, from);
    heldTouched.push_back(to);
    boxTouched.push_back(from);
    return "";
}

}  // namespace inv_apply
}  // namespace autoboot

namespace autoboot {
namespace inv_apply {

std::string Ds2Find(const std::vector<uint8_t>& bag, bool put, uint32_t id, uint32_t qty, int& slot) {
    slot = -1;
    if (qty == 0 || id == 0) return "nothing to move";
    int n = static_cast<int>(bag.size() / kDs2Entry), from = -1, other = -1;
    bool goods = false;
    for (int i = 0; i < n; i++) {
        const uint8_t* e = bag.data() + static_cast<size_t>(i) * kDs2Entry;
        uint32_t eid;
        std::memcpy(&eid, e + 0x14, 4);
        if (eid != id) continue;
        bool boxed = (e[0x1f] & 0x04) != 0;
        if (boxed == !put) {
            if (put && (e[0x1f] & 0x02)) continue;  // equipped or in a slot: never moved
            if (from < 0) from = i;
        } else if (other < 0) other = i;
        goods = e[0x1e] == 8;
    }
    if (from < 0) return put ? "not in the bag (or equipped)" : "not in the box";
    const uint8_t* e = bag.data() + static_cast<size_t>(from) * kDs2Entry;
    if (e[0x1e] == 8) {
        uint16_t have;
        std::memcpy(&have, e + 0x20, 2);
        if (qty > have) return "not that many";
    } else if (qty != 1) {
        return "one at a time";
    }
    (void)goods;
    slot = from;
    return "";
}

}  // namespace inv_apply
}  // namespace autoboot

namespace autoboot {
namespace inv_apply {

std::string Ds3Find(const std::vector<uint8_t>& records, uint32_t typed, uint32_t qty, const uint32_t* equipped,
                    int equippedCount, int& pos) {
    pos = -1;
    if (qty == 0 || typed == 0xFFFFFFFFu) return "nothing to move";
    bool goods = (typed >> 28) == 4;
    if (!goods && qty != 1) return "one at a time";
    for (int k = 0; k < equippedCount && !goods; k++)
        if ((equipped[k] & 0x0FFFFFFFu) == (typed & 0x0FFFFFFFu)) return "it is equipped (or a worn item shares its id)";
    int n = static_cast<int>(records.size() / 0x10);
    for (int i = 0; i < n; i++) {
        uint32_t t, q;
        std::memcpy(&t, records.data() + static_cast<size_t>(i) * 0x10 + 4, 4);
        std::memcpy(&q, records.data() + static_cast<size_t>(i) * 0x10 + 8, 4);
        if (t == typed && q >= qty) { pos = i; return ""; }
    }
    return "not there (or not that many)";
}

}  // namespace inv_apply
}  // namespace autoboot
