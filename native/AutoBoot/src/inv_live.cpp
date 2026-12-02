#include "inv_live.h"

#include <cstdio>
#include <cstring>

#include "inv_live_model.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace inv_live {

namespace {

// Where each game keeps what the player carries (real memory reads 2026-12-01, docs/research/live-inventory.md).
//
// DSR: PlayerGameData = [[GameDataMan]+0x10] (equip_live's pattern). Held: EquipInventoryData at PGD+0x280, entries of
//   0x1c (type, id, qty, order, exists, durability, unk: the save's record) in [+0x150] for indices < split [+0x140]
//   and [+0x158] for the rest, [+0x130] entries in all (2048). Box: [PGD+0x560], records of 0x20 from +0x10 (typed
//   id, order, u16 qty, u16 in use, durability: the save's box record), 2048 of them, last used index at +0x10010.
constexpr const char* kDsrGameDataPattern = "48 8B 05 ?? ?? ?? ?? 48 8B 48 10 48 81 C1 80 02 00 00";
constexpr uintptr_t kDsrInv = 0x280, kDsrInvCount = 0x130, kDsrInvSplit = 0x140, kDsrInvFirst = 0x150,
                    kDsrInvRest = 0x158, kDsrInvEntry = 0x1c;
constexpr uintptr_t kDsrBox = 0x560, kDsrBoxFirst = 0x10, kDsrBoxEntry = 0x20, kDsrBoxLast = 0x10010;
constexpr int kDsrBoxCap = 2048, kDsrInvCap = 2048;

// DS3: PlayerGameData = [[GameDataMan]+0x10] (casts.cpp's pattern). Held: the inventory object at PGD+0x3D0;
//   storage box: the object at [PGD+0x7B0]. Both: three lists of 0x10-byte records (gaitem handle, typed id, qty,
//   index: the save's record) at [+0x18] (0x780), [+0x28] (0x80, key items), [+0x38] (0x80); empty = typed 0xFFFFFFFF.
constexpr const char* kDs3GameDataPattern = "48 8b 05 ? ? ? ? 48 85 c0 ? ? 48 8b 40 ? c3";
constexpr uintptr_t kDs3Held = 0x3D0, kDs3Storage = 0x7B0;
struct Ds3List { uintptr_t ptr; int cap; };
constexpr Ds3List kDs3Lists[] = {{0x18, 0x780}, {0x28, 0x80}, {0x38, 0x80}};

// DS2: lists = [[[GameManagerImp]+0xa8]+0x10]+0x10; the bag [lists+0x10] (0xF00 entries, codex_item.cpp) and the key
//   items [lists+0x18] (0x100, slots 0xF00..). Entries of 0x28 at list + (slot + 1) * 0x28: id +0x14, u16 slot +0x1c,
//   kind +0x1e (0 weapon, 1 shield, 2-5 armour, 7 ring, 8 goods), flags +0x1f (0x04: in the Item box), +0x20 goods
//   quantity (low u16) or f32 durability, +0x24 upgrade, +0x25 infusion. Empty: id 0.
constexpr const char* kDs2GameManagerPattern = "48 8b 35 ? ? ? ? 48 8b e9 48 85 f6";
constexpr uintptr_t kDs2Entry = 0x28, kDs2Id = 0x14, kDs2Type = 0x1e, kDs2Flags = 0x1f, kDs2Qty = 0x20,
                    kDs2Upgrade = 0x24, kDs2Infusion = 0x25;
constexpr uint8_t kDs2Goods = 8, kDs2InBox = 0x04;
constexpr int kDs2Slots = 0xF00, kDs2KeySlots = 0x100;

constexpr uint32_t kEmpty = 0xFFFFFFFFu;
constexpr ULONGLONG kEvery = 500;

uintptr_t g_static = 0;
ULONGLONG g_lastFind = 0, g_lastRead = 0;
int g_findTries = 0;
bool g_resend = true, g_disabled = false, g_iniRead = false, g_loggedFirst = false;
uint64_t g_lastHash = 0;
uint32_t g_seq = 0;

uintptr_t FindStatic(const char* pattern) {
    auto matches = FindAll(MainModule(), ParsePattern(pattern), 2);
    return matches.empty() ? 0 : reinterpret_cast<uintptr_t>(ResolveRelative(matches[0], 3, 7));
}

bool Statics(GameId game, ULONGLONG now) {
    if (g_static) return true;
    if (g_findTries >= 60 || (g_lastFind && now - g_lastFind < 5000)) return false;
    g_lastFind = now;
    g_findTries++;
    const char* pattern = game == GameId::Dsr ? kDsrGameDataPattern : game == GameId::Ds3 ? kDs3GameDataPattern
                                                                                          : kDs2GameManagerPattern;
    g_static = FindStatic(pattern);
    if (g_static) {
        HMODULE exe = GetModuleHandleW(nullptr);
        Log("inv live: %s static at exe+0x%llx", GameName(game),
            static_cast<unsigned long long>(g_static - reinterpret_cast<uintptr_t>(exe)));
    } else if (g_findTries == 60) {
        Log("inv live: %s static not found after 60 tries; the launcher gets no live inventory", GameName(game));
    }
    return g_static != 0;
}

uint32_t U32(const uint8_t* p) {
    uint32_t v;
    std::memcpy(&v, p, 4);
    return v;
}
uint16_t U16(const uint8_t* p) {
    uint16_t v;
    std::memcpy(&v, p, 2);
    return v;
}

bool Pgd(uintptr_t& pgd) {
    uintptr_t man = 0;
    return ReadPtr(g_static, man) && man && ReadPtr(man + 0x10, pgd) && pgd;
}

bool ReadDsr(std::vector<Item>& items, bool& boxKnown, std::string& why) {
    uintptr_t pgd = 0;
    if (!Pgd(pgd)) { why = "no player data"; return false; }
    uintptr_t inv = pgd + kDsrInv, first = 0, rest = 0;
    int32_t count = 0, split = 0;
    if (!ReadI32(inv + kDsrInvCount, count) || !ReadI32(inv + kDsrInvSplit, split) || count <= 0 || count > kDsrInvCap ||
        split < 0 || split > count || !ReadPtr(inv + kDsrInvFirst, first) || !ReadPtr(inv + kDsrInvRest, rest) || !first || !rest) {
        why = "inventory header unreadable";
        return false;
    }
    std::vector<uint8_t> a(static_cast<size_t>(split) * kDsrInvEntry), b(static_cast<size_t>(count) * kDsrInvEntry);
    if ((split > 0 && !SafeRead(reinterpret_cast<void*>(first), a.data(), a.size())) ||
        !SafeRead(reinterpret_cast<void*>(rest), b.data(), b.size())) {
        why = "inventory entries unreadable";
        return false;
    }
    for (int i = 0; i < count; i++) {
        const uint8_t* e = i < split ? a.data() + static_cast<size_t>(i) * kDsrInvEntry : b.data() + static_cast<size_t>(i) * kDsrInvEntry;
        uint32_t type = U32(e), id = U32(e + 4), qty = U32(e + 8), exists = U32(e + 0x10);
        if (type == kEmpty || id == kEmpty || exists == 0) continue;
        if ((type & 0x0FFFFFFFu) != 0 || ((type >> 28) != 0 && (type >> 28) != 1 && (type >> 28) != 2 && (type >> 28) != 4)) continue;
        items.push_back({false, static_cast<uint8_t>(type >> 28), id, qty, 0});
    }
    if (items.empty()) { why = "inventory empty (loading?)"; return false; }
    // The Bottomless Box.
    uintptr_t box = 0;
    int32_t last = -1;
    if (ReadPtr(pgd + kDsrBox, box) && box && ReadI32(box + kDsrBoxLast, last)) {
        int n = last >= 0 && last < kDsrBoxCap ? last + 1 : kDsrBoxCap;
        std::vector<uint8_t> r(static_cast<size_t>(n) * kDsrBoxEntry);
        if (SafeRead(reinterpret_cast<void*>(box + kDsrBoxFirst), r.data(), r.size())) {
            boxKnown = true;
            for (int i = 0; i < n; i++) {
                const uint8_t* e = r.data() + static_cast<size_t>(i) * kDsrBoxEntry;
                uint32_t typed = U32(e);
                uint16_t qty = U16(e + 8), inUse = U16(e + 10);
                if (typed == kEmpty || inUse != 1) continue;
                uint32_t type = typed >> 28;
                if (type != 0 && type != 1 && type != 2 && type != 4) continue;
                items.push_back({true, static_cast<uint8_t>(type), typed & 0x0FFFFFFFu, qty, 0});
            }
        }
    }
    return true;
}

bool ReadDs3Lists(uintptr_t object, bool box, std::vector<Item>& items) {
    bool any = false;
    for (const auto& l : kDs3Lists) {
        uintptr_t recs = 0;
        if (!ReadPtr(object + l.ptr, recs) || !recs) continue;
        std::vector<uint8_t> r(static_cast<size_t>(l.cap) * 0x10);
        if (!SafeRead(reinterpret_cast<void*>(recs), r.data(), r.size())) continue;
        any = true;
        for (int i = 0; i < l.cap; i++) {
            const uint8_t* e = r.data() + static_cast<size_t>(i) * 0x10;
            uint32_t typed = U32(e + 4), qty = U32(e + 8);
            if (typed == kEmpty || typed == 0) continue;
            items.push_back({box, static_cast<uint8_t>(typed >> 28), typed & 0x0FFFFFFFu, qty, 0});
        }
    }
    return any;
}

bool ReadDs3(std::vector<Item>& items, bool& boxKnown, std::string& why) {
    uintptr_t pgd = 0;
    if (!Pgd(pgd)) { why = "no player data"; return false; }
    if (!ReadDs3Lists(pgd + kDs3Held, false, items) || items.empty()) { why = "inventory unreadable or empty"; return false; }
    uintptr_t storage = 0;
    if (ReadPtr(pgd + kDs3Storage, storage) && storage) boxKnown = ReadDs3Lists(storage, true, items);
    return true;
}

bool ReadDs2List(uintptr_t list, int cap, std::vector<Item>& items) {
    std::vector<uint8_t> r((static_cast<size_t>(cap) + 1) * kDs2Entry);
    if (!SafeRead(reinterpret_cast<void*>(list), r.data(), r.size())) return false;
    for (int s = 0; s < cap; s++) {
        const uint8_t* e = r.data() + (static_cast<size_t>(s) + 1) * kDs2Entry;
        uint32_t id = U32(e + kDs2Id);
        if (id == 0 || id == kEmpty) continue;
        uint8_t type = e[kDs2Type], flags = e[kDs2Flags];
        uint32_t qty = 1, extra = 0;
        if (type == kDs2Goods) qty = U16(e + kDs2Qty);
        if (type < 6) {
            // exe+0x36320 (the item's upgrade): byte +0x24 for kinds 0-5; 0xFF on items never upgraded (real read).
            uint8_t up = e[kDs2Upgrade], inf = e[kDs2Infusion];
            extra = (up <= 15 ? up : 0) | (static_cast<uint32_t>(inf <= 15 ? inf : 0) << 8);
        }
        items.push_back({(flags & kDs2InBox) != 0, 0, id, qty, extra});
    }
    return true;
}

bool ReadDs2(std::vector<Item>& items, bool& boxKnown, std::string& why) {
    uintptr_t gm = 0, a = 0, b = 0, lists = 0, bag = 0, keys = 0;
    if (!ReadPtr(g_static, gm) || !gm || !ReadPtr(gm + 0xa8, a) || !a || !ReadPtr(a + 0x10, b) || !b ||
        !ReadPtr(b + 0x10, lists) || !lists || !ReadPtr(lists + 0x10, bag) || !bag) {
        why = "no bag";
        return false;
    }
    if (!ReadDs2List(bag, kDs2Slots, items) || items.empty()) { why = "bag unreadable or empty"; return false; }
    if (ReadPtr(lists + 0x18, keys) && keys) ReadDs2List(keys, kDs2KeySlots, items);
    boxKnown = true;  // the Item box is the bag's own flag
    return true;
}

}  // namespace

void Resend() { g_resend = true; }

bool Poll(GameId game, ULONGLONG now, bool playerLoaded, std::vector<std::vector<std::string>>& lines) {
    if (!g_iniRead) {
        g_iniRead = true;
        g_disabled = GetPrivateProfileIntW(L"inv_live", L"enabled", 1, SiblingPath(L"dscboot.ini").c_str()) == 0;
        if (g_disabled) Log("inv live: off ([inv_live] enabled = 0)");
    }
    if (g_disabled || game == GameId::Unknown) return false;
    if (!playerLoaded) {
        g_resend = true;
        return false;
    }
    if (now - g_lastRead < kEvery) return false;
    g_lastRead = now;
    if (!Statics(game, now)) return false;

    std::vector<Item> items;
    bool boxKnown = false;
    std::string why;
    bool ok = game == GameId::Dsr ? ReadDsr(items, boxKnown, why) : game == GameId::Ds3 ? ReadDs3(items, boxKnown, why)
                                                                                     : ReadDs2(items, boxKnown, why);
    static std::string lastWhy;
    if (!ok) {
        if (why != lastWhy) Log("inv live: %s: nothing sent (%s)", GameName(game), why.c_str());
        lastWhy = why;
        return false;
    }
    lastWhy.clear();
    uint64_t h = Hash(items, boxKnown);
    if (h == g_lastHash && !g_resend) return false;
    size_t boxed = 0;
    for (const auto& i : items) boxed += i.box;
    if (!g_loggedFirst || h != g_lastHash)
        Log("inv live: %s %s: %zu held, %zu in the box%s (seq %u)", GameName(game), g_loggedFirst ? "inventory now" : "first read",
            items.size() - boxed, boxed, boxKnown ? "" : " (box not read)", g_seq + 1);
    g_loggedFirst = true;
    g_lastHash = h;
    g_resend = false;
    lines = Messages(GameName(game), ++g_seq, items, boxKnown);
    return true;
}

}  // namespace inv_live
}  // namespace autoboot
