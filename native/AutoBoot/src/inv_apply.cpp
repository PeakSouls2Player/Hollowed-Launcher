#include "inv_apply.h"

#include <windows.h>

#include <cstdlib>
#include <cstring>
#include <deque>
#include <mutex>

#include "equip_live.h"
#include "inv_apply_model.h"
#include "log.h"
#include "memory.h"
#include "pipe.h"
#include "shutdown.h"

namespace autoboot {
namespace inv_apply {

namespace {

// DSR's arrays (docs/research/live-inventory.md, inv_live.cpp reads the same): PlayerGameData = [[GameDataMan]+0x10];
// EquipInventoryData at +0x280: entries [+0x150] (key part) / [+0x158] (the rest), +0x130 entries in all, +0x140 the
// key part's length, +0x160 / +0x164 the non-key and key counts. Box: [PGD+0x560], records from +0x10, last used
// index at +0x10010.
constexpr const char* kDsrGameDataPattern = "48 8B 05 ?? ?? ?? ?? 48 8B 48 10 48 81 C1 80 02 00 00";
constexpr uintptr_t kInv = 0x280, kInvCount = 0x130, kInvSplit = 0x140, kInvFirst = 0x150, kInvRest = 0x158,
                    kInvNonKey = 0x160, kInvKey = 0x164, kBox = 0x560, kBoxFirst = 0x10, kBoxLast = 0x10010;
constexpr int kBoxCap = 2048, kInvCap = 2048;
// The game's own Bottomless Box calls (the box menu's): unique on the current build.
constexpr const char* kDepositPattern =
    "48 89 6c 24 10 48 89 74 24 18 48 89 7c 24 20 41 56 48 83 ec 50 45 32 f6 49 63 f8 41 8b e9 48 8b f2 4c 8b c9 45 85 c0 0f 88 ?? ?? ?? ?? 3b ba 30 01 00 00";
constexpr const char* kWithdrawPattern =
    "4c 8b dc 53 55 56 41 55 48 83 ec 48 49 63 d8 41 8b f1 4c 8b ea 48 8b e9 45 85 c0 0f 88 ?? ?? ?? ?? 8b 81 10 00 01 00";
uintptr_t g_deposit = 0, g_withdraw = 0;

enum class Kind { Put, Take, Equip, Unequip };
struct Request {
    bool put = true;
    Kind kind = Kind::Put;
    std::string seq;
    uint32_t type = 0, id = 0, qty = 0;
    int slot = -1;
};

std::mutex g_mutex;
std::deque<Request> g_queue;
uintptr_t g_static = 0;
bool g_iniRead = false, g_disabled = false;

bool Enabled() {
    if (!g_iniRead) {
        g_iniRead = true;
        g_disabled = GetPrivateProfileIntW(L"inv_apply", L"enabled", 1, SiblingPath(L"dscboot.ini").c_str()) == 0;
        if (g_disabled) Log("inv apply: off ([inv_apply] enabled = 0)");
    }
    return !g_disabled;
}

void Answer(const std::string& seq, const std::string& why) {
    if (why.empty()) pipe::Send({"inv_apply", seq, "ok"});
    else pipe::Send({"inv_apply", seq, "fail", why});
}

std::string RunDsr(const Request& r) {
    if (!g_static) {
        auto m = FindAll(MainModule(), ParsePattern(kDsrGameDataPattern), 2);
        if (m.empty()) return "GameDataMan not found";  // the first match, as inv_live and equip_live take it
        g_static = reinterpret_cast<uintptr_t>(ResolveRelative(m[0], 3, 7));
    }
    uintptr_t man = 0, pgd = 0;
    if (!ReadPtr(g_static, man) || !man || !ReadPtr(man + 0x10, pgd) || !pgd) return "no player data";
    uintptr_t inv = pgd + kInv, first = 0, rest = 0, box = 0;
    int32_t count = 0, split = 0, nonKey = 0, key = 0, last = 0;
    if (!ReadI32(inv + kInvCount, count) || !ReadI32(inv + kInvSplit, split) || !ReadPtr(inv + kInvFirst, first) ||
        !ReadPtr(inv + kInvRest, rest) || !ReadI32(inv + kInvNonKey, nonKey) || !ReadI32(inv + kInvKey, key) ||
        !ReadPtr(pgd + kBox, box) || !box || !ReadI32(box + kBoxLast, last))
        return "inventory unreadable";
    if (count != kInvCap || split <= 0 || split >= count || !first || !rest) return "inventory layout not as expected";
    // The model takes one array: the game has one (both pointers the same on every read so far); refuse otherwise.
    if (first != rest) return "inventory split across two arrays";
    uint32_t equipped[32];
    int nEquipped = equip_live::Current(equipped, 32);
    if (nEquipped < 20) return "equipment not read yet";

    DsrHeld held;
    held.entries.resize(static_cast<size_t>(count) * kDsrHeldEntry);
    held.split = split;
    held.nonKey = nonKey;
    held.key = key;
    DsrBox b;
    b.records.resize(static_cast<size_t>(kBoxCap) * kDsrBoxRecord);
    b.last = last;
    if (!SafeRead(reinterpret_cast<void*>(rest), held.entries.data(), held.entries.size()) ||
        !SafeRead(reinterpret_cast<void*>(box + kBoxFirst), b.records.data(), b.records.size()))
        return "inventory unreadable";
    std::vector<int> ht, bt;
    std::string why = r.put ? DsrPut(held, b, equipped, nEquipped, r.type, r.id, r.qty, ht, bt)
                            : DsrTake(held, b, r.type, r.id, r.qty, ht, bt);
    if (!why.empty()) return why;
    // The model checked the move and found the record it starts from (the bag record for a put, the box record for a
    // take). The game's own box calls make it, so the box menu, the bag's lists and the counts all follow, exactly as when
    // the player uses the Bottomless Box: Deposit(box, inventory, bag index, qty), Withdraw(box, inventory, box index, qty)
    // (exe+0x768100 / exe+0x768220 on the current build; found by pattern).
    if (!g_deposit) {
        auto d = FindAll(MainModule(), ParsePattern(kDepositPattern), 2);
        auto w = FindAll(MainModule(), ParsePattern(kWithdrawPattern), 2);
        if (d.size() != 1 || w.size() != 1) return "the game's box calls were not found";
        g_deposit = reinterpret_cast<uintptr_t>(d[0]);
        g_withdraw = reinterpret_cast<uintptr_t>(w[0]);
        HMODULE exe = GetModuleHandleW(nullptr);
        Log("inv apply: dsr box calls at exe+0x%llx / exe+0x%llx",
            static_cast<unsigned long long>(g_deposit - reinterpret_cast<uintptr_t>(exe)),
            static_cast<unsigned long long>(g_withdraw - reinterpret_cast<uintptr_t>(exe)));
    }
    if (ShuttingDown()) return "the game is closing";
    using BoxCall = bool (*)(uintptr_t, uintptr_t, int32_t, int32_t);
    int from = r.put ? ht[0] : bt[0];
    bool ok = reinterpret_cast<BoxCall>(r.put ? g_deposit : g_withdraw)(box, inv, from, static_cast<int32_t>(r.qty));
    return ok ? "" : "the game refused the move";
}

// DS3: the storage box menu's own move (found with [trace] box, 2026-12-01: the storage menu's store and take both run
// through it): Move(src position, src inventory, dst inventory, qty, merge) -> bool, src / dst the held inventory
// (PGD+0x3D0) and the storage ([PGD+0x7B0]); `merge` is 0 for a store and the game's own "stacks" check of the item for
// a take (exe+0x63fa70 on the current build), as the menu passes them. The position is 0x80 + the record's place in the normal list (0x780 records).
constexpr const char* kDs3GameDataPattern = "48 8b 05 ? ? ? ? 48 85 c0 ? ? 48 8b 40 ? c3";
constexpr const char* kDs3MovePattern =
    "4c 8b dc 57 41 54 41 55 41 56 41 57 48 83 ec 70 49 c7 43 a8 fe ff ff ff 49 89 5b 10 49 89 6b 18 49 89 73 20 45 8b f1 "
    "4d 8b f8 48 8b f2 8b f9 85 c9 0f 88 ?? ?? ?? ?? 8b 82 88 00 00 00";
constexpr const char* kDs3StacksPattern = "40 57 48 83 ec 50 8b 39 8b c7 25 00 00 00 f0 3d 00 00 00 40 75 0b b8 01 00 00 00";
uintptr_t g_ds3Static = 0, g_ds3Move = 0, g_ds3Stacks = 0;

std::string RunDs3(const Request& r) {
    if (!g_ds3Static || !g_ds3Move || !g_ds3Stacks) {
        auto s = FindAll(MainModule(), ParsePattern(kDs3GameDataPattern), 2);
        auto m = FindAll(MainModule(), ParsePattern(kDs3MovePattern), 2);
        auto k = FindAll(MainModule(), ParsePattern(kDs3StacksPattern), 2);
        if (s.empty() || m.size() != 1 || k.size() != 1) return "the game's storage calls were not found";
        g_ds3Static = reinterpret_cast<uintptr_t>(ResolveRelative(s[0], 3, 7));
        g_ds3Move = reinterpret_cast<uintptr_t>(m[0]);
        g_ds3Stacks = reinterpret_cast<uintptr_t>(k[0]);
        HMODULE exe = GetModuleHandleW(nullptr);
        Log("inv apply: ds3 storage move at exe+0x%llx, stacks check at exe+0x%llx",
            static_cast<unsigned long long>(g_ds3Move - reinterpret_cast<uintptr_t>(exe)),
            static_cast<unsigned long long>(g_ds3Stacks - reinterpret_cast<uintptr_t>(exe)));
    }
    uintptr_t man = 0, pgd = 0, storage = 0;
    if (!ReadPtr(g_ds3Static, man) || !man || !ReadPtr(man + 0x10, pgd) || !pgd || !ReadPtr(pgd + 0x7B0, storage) || !storage)
        return "no player data";
    uintptr_t held = pgd + 0x3D0, src = r.put ? held : storage, dst = r.put ? storage : held, recs = 0;
    if (!ReadPtr(src + 0x18, recs) || !recs) return "inventory unreadable";
    std::vector<uint8_t> records(0x780 * 0x10);
    if (!SafeRead(reinterpret_cast<void*>(recs), records.data(), records.size())) return "inventory unreadable";
    uint32_t equipped[32];
    int nEquipped = equip_live::Current(equipped, 32);
    if (nEquipped < 22) return "equipment not read yet";
    uint32_t typed = r.type | r.id;
    int pos = -1;
    std::string why = Ds3Find(records, typed, r.qty, equipped, r.put ? nEquipped : 0, pos);
    if (!why.empty()) return why;
    if (ShuttingDown()) return "the game is closing";
    uint8_t merge = 0;
    if (!r.put) merge = reinterpret_cast<int (*)(const uint32_t*)>(g_ds3Stacks)(&typed) != 0 ? 1 : 0;
    using MoveFn = bool (*)(int32_t, uintptr_t, uintptr_t, int32_t, uint8_t);
    // The game numbers the normal list from 0x80 (the key items take 0..0x7f; the record's own index field and the
    // inventory's last index at +0x88 count the same way): a first try with the bare position was refused.
    reinterpret_cast<MoveFn>(g_ds3Move)(0x80 + pos, src, dst, static_cast<int32_t>(r.qty), merge);
    // Its result is not the answer (it returned false on moves the storage menu then showed made, real boot 2026-12-01):
    // the source record is. Moved = that record no longer holds the item, or holds `qty` fewer.
    uint8_t after[0x10];
    if (!SafeRead(reinterpret_cast<void*>(recs + static_cast<size_t>(pos) * 0x10), after, sizeof after)) return "inventory unreadable";
    uint32_t t2, q2, q1;
    std::memcpy(&t2, after + 4, 4);
    std::memcpy(&q2, after + 8, 4);
    std::memcpy(&q1, records.data() + static_cast<size_t>(pos) * 0x10 + 8, 4);
    bool moved = t2 != typed || q2 + r.qty == q1;
    return moved ? "" : "the game refused the move";
}

// DSR equipment (found with [trace] box_equip + box_guard, 2026-12-01: the Equipment menu's own path): EquipByIndex(_, slot,
// inventory index) exe+0x638000 reads the item's id from the inventory entry, calls Equip(EquipInventoryData, slot, id,
// index, true) and the menu's refresh. Taking a piece off = equipping its naked stand-in record (900000 + 1000 * piece for
// armour, 900000 fists for hands), which the inventory holds like any item. Judged by the equip id array (PGD+0x324).
constexpr const char* kDsrEquipPattern =
    "48 89 5c 24 08 57 48 83 ec 30 48 8b 05 ?? ?? ?? ?? 8b fa 48 8b 58 10 48 85 db 74 ?? 49 63 c0 48 6b c8 1c 44 3b 83 c0 03 00 00";
uintptr_t g_dsrEquip = 0;

// A ring has no naked stand-in: the Equipment menu's Remove calls Unequip(EquipInventoryData, slot) exe+0x746c40 (rings
// and quick items become Equip(eid, slot, -1, -1, false) inside it), then the refresh exe+0x631e90 (both read 2026-12-02
// from the menu's remove handler at exe+0x637ed8).
constexpr const char* kDsrUnequipPattern = "4c 8b dc 55 53 57 48 8b ec 48 83 ec 70 8b fa 48 8b d9 83 fa 03 0f 86";
constexpr const char* kDsrRefreshPattern =
    "48 89 5c 24 08 48 89 6c 24 10 48 89 74 24 18 48 89 7c 24 20 41 55 41 56 41 57 48 83 ec 20 44 8b b9 cc 01 00 00 48 8d b1 a0 01 00 00";
uintptr_t g_dsrUnequip = 0, g_dsrRefresh = 0;

std::string DsrRingOff(uintptr_t pgd, const Request& r) {
    if (!g_dsrUnequip) {
        auto u = FindAll(MainModule(), ParsePattern(kDsrUnequipPattern), 2);
        auto f = FindAll(MainModule(), ParsePattern(kDsrRefreshPattern), 2);
        if (u.size() != 1 || f.size() != 1) return "the game's unequip call was not found";
        g_dsrUnequip = reinterpret_cast<uintptr_t>(u[0]);
        g_dsrRefresh = reinterpret_cast<uintptr_t>(f[0]);
        HMODULE exe = GetModuleHandleW(nullptr);
        Log("inv apply: dsr unequip call at exe+0x%llx", static_cast<unsigned long long>(g_dsrUnequip - reinterpret_cast<uintptr_t>(exe)));
    }
    if (ShuttingDown()) return "the game is closing";
    uintptr_t eid = pgd + kInv;
    reinterpret_cast<void (*)(uintptr_t, int32_t)>(g_dsrUnequip)(eid, r.slot);
    reinterpret_cast<void (*)(uintptr_t)>(g_dsrRefresh)(eid);
    uint32_t now = 0;
    if (!SafeRead(reinterpret_cast<void*>(pgd + 0x324 + static_cast<uintptr_t>(r.slot) * 4), &now, 4)) return "equipment unreadable";
    return now != r.id ? "" : "the game kept it on";
}

std::string RunDsrEquip(const Request& r) {
    if (!g_dsrEquip) {
        auto m = FindAll(MainModule(), ParsePattern(kDsrEquipPattern), 2);
        if (m.size() != 1) return "the game's equip call was not found";
        g_dsrEquip = reinterpret_cast<uintptr_t>(m[0]);
        HMODULE exe = GetModuleHandleW(nullptr);
        Log("inv apply: dsr equip call at exe+0x%llx", static_cast<unsigned long long>(g_dsrEquip - reinterpret_cast<uintptr_t>(exe)));
    }
    if (!g_static) {
        auto m = FindAll(MainModule(), ParsePattern(kDsrGameDataPattern), 2);
        if (m.empty()) return "GameDataMan not found";
        g_static = reinterpret_cast<uintptr_t>(ResolveRelative(m[0], 3, 7));
    }
    if (r.slot < 0 || r.slot > 14 || (r.slot >= 4 && r.slot <= 7) || r.slot == 12) return "not a slot the launcher sets";
    uintptr_t man = 0, pgd = 0, rest = 0;
    int32_t count = 0;
    if (!ReadPtr(g_static, man) || !man || !ReadPtr(man + 0x10, pgd) || !pgd || !ReadI32(pgd + kInv + kInvCount, count) ||
        !ReadPtr(pgd + kInv + kInvRest, rest) || !rest || count <= 0 || count > kInvCap)
        return "inventory unreadable";
    std::vector<uint8_t> entries(static_cast<size_t>(count) * kDsrHeldEntry);
    if (!SafeRead(reinterpret_cast<void*>(rest), entries.data(), entries.size())) return "inventory unreadable";
    // What goes on: the item, or for a take-off the slot's empty stand-in.
    uint32_t type = r.type, id = r.id;
    if (r.kind == Kind::Unequip) {
        if (r.slot >= 8 && r.slot <= 11) { type = 0x10000000u; id = 900000u + 1000u * static_cast<uint32_t>(r.slot - 8); }
        else if (r.slot <= 3) { type = 0; id = 900000u; }
        else return DsrRingOff(pgd, r);
    }
    int index = -1;
    for (int i = 0; i < count; i++) {
        uint32_t t, d, exists;
        std::memcpy(&t, entries.data() + static_cast<size_t>(i) * kDsrHeldEntry, 4);
        std::memcpy(&d, entries.data() + static_cast<size_t>(i) * kDsrHeldEntry + 4, 4);
        std::memcpy(&exists, entries.data() + static_cast<size_t>(i) * kDsrHeldEntry + 0x10, 4);
        if (t == type && d == id && exists) { index = i; break; }
    }
    if (index < 0) return "not in the bag";
    if (ShuttingDown()) return "the game is closing";
    reinterpret_cast<void (*)(uintptr_t, int32_t, int32_t)>(g_dsrEquip)(0, r.slot, index);
    uint32_t now = 0;
    if (!SafeRead(reinterpret_cast<void*>(pgd + 0x324 + static_cast<uintptr_t>(r.slot) * 4), &now, 4)) return "equipment unreadable";
    return now == id ? "" : "the game did not change it";
}

// DS3 equipment (found with [trace] box_equip, 2026-12-01: equipping in the game's own Equipment menu writes the equip id
// array from these): EquipGameData = PGD+0x228; Equip(egd, slot, item ref, inventory position, 1, true, false) exe+0x584ff0
// with the ref built as the menu builds it (exe+0xa32290 then exe+0xa323e0); Unequip(egd, slot, true) exe+0x5828f0;
// then the menu's own refresh(egd) exe+0x5859a0. Slots are the equip id array's (equip_live.h): 0-5 hands, 12-15 armour,
// 17-20 rings. A move is judged by that array afterwards.
constexpr const char* kDs3EquipPattern =
    "40 55 56 57 48 81 ec 80 00 00 00 48 c7 44 24 48 fe ff ff ff 48 89 9c 24 b0 00 00 00 48 8b 05 ?? ?? ?? ?? 48 33 c4 "
    "48 89 44 24 70 41 8b f1 49 8b d8 48 63 ea 48 8b f9 48 81 c1 88 00 00 00";
constexpr const char* kDs3UnequipPattern =
    "48 8b c4 55 57 41 56 48 8d 68 a1 48 81 ec a0 00 00 00 48 c7 45 17 fe ff ff ff 48 89 58 18 48 89 70 20 48 8b 05 ?? ?? "
    "?? ?? 48 33 c4 48 89 45 3f 45 0f b6 f0 48 63 f2 48 8b f9 83 fe 05";
constexpr const char* kDs3RefreshPattern = "48 89 5c 24 08 48 89 74 24 10 57 48 83 ec 20 48 8d 99 50 02 00 00 48 8b cb e8";
constexpr const char* kDs3RefPattern =
    "48 89 5c 24 08 57 48 83 ec 20 48 8b d9 48 c7 01 00 00 00 00 c7 41 08 ff ff ff ff 48 8b ca 41 8b f8 e8";
constexpr const char* kDs3RefGetPattern = "48 89 5c 24 10 57 48 83 ec 30 48 8b 09 33 c0 48 8b fa 89 44 24 20 48 85 c9 74";
uintptr_t g_ds3Equip = 0, g_ds3Unequip = 0, g_ds3Refresh = 0, g_ds3Ref = 0, g_ds3RefGet = 0;

std::string RunDs3Equip(const Request& r) {
    if (!g_ds3Equip) {
        auto one = [](const char* p) -> uintptr_t {
            auto m = FindAll(MainModule(), ParsePattern(p), 2);
            return m.size() == 1 ? reinterpret_cast<uintptr_t>(m[0]) : 0;
        };
        uintptr_t e = one(kDs3EquipPattern), u = one(kDs3UnequipPattern), f = one(kDs3RefreshPattern), a = one(kDs3RefPattern),
                  g = one(kDs3RefGetPattern);
        if (!e || !u || !f || !a || !g) return "the game's equip calls were not found";
        g_ds3Equip = e; g_ds3Unequip = u; g_ds3Refresh = f; g_ds3Ref = a; g_ds3RefGet = g;
        HMODULE exe = GetModuleHandleW(nullptr);
        Log("inv apply: ds3 equip calls at exe+0x%llx / unequip exe+0x%llx", static_cast<unsigned long long>(e - reinterpret_cast<uintptr_t>(exe)),
            static_cast<unsigned long long>(u - reinterpret_cast<uintptr_t>(exe)));
    }
    if (!g_ds3Static) {
        auto s = FindAll(MainModule(), ParsePattern(kDs3GameDataPattern), 2);
        if (s.empty()) return "GameDataMan not found";
        g_ds3Static = reinterpret_cast<uintptr_t>(ResolveRelative(s[0], 3, 7));
    }
    uintptr_t man = 0, pgd = 0, recs = 0;
    if (!ReadPtr(g_ds3Static, man) || !man || !ReadPtr(man + 0x10, pgd) || !pgd || !ReadPtr(pgd + 0x3D0 + 0x18, recs) || !recs)
        return "no player data";
    if (r.slot < 0 || r.slot > 20 || (r.slot >= 6 && r.slot <= 11) || r.slot == 16) return "not a slot the launcher sets";
    uintptr_t egd = pgd + 0x228, ids = pgd + 0x32C;
    if (ShuttingDown()) return "the game is closing";
    if (r.kind == Kind::Unequip) {
        reinterpret_cast<void (*)(uintptr_t, int32_t, uint8_t)>(g_ds3Unequip)(egd, r.slot, 1);
    } else {
        std::vector<uint8_t> records(0x780 * 0x10);
        if (!SafeRead(reinterpret_cast<void*>(recs), records.data(), records.size())) return "inventory unreadable";
        uint32_t typed = r.type | r.id;
        int pos = -1;
        std::string why = Ds3Find(records, typed, 1, nullptr, 0, pos);
        if (!why.empty()) return why;
        struct Ref { uintptr_t p; int32_t pos; int32_t pad; } ref{};
        alignas(16) uint8_t out[128] = {};
        reinterpret_cast<void* (*)(Ref*, uintptr_t, int32_t)>(g_ds3Ref)(&ref, egd, 0x80 + pos);
        void* item = reinterpret_cast<void* (*)(Ref*, void*)>(g_ds3RefGet)(&ref, out);
        reinterpret_cast<uint8_t (*)(uintptr_t, int32_t, void*, int32_t, int32_t, uint8_t, uint8_t)>(g_ds3Equip)(egd, r.slot, item, 0x80 + pos, 1, 1, 0);
    }
    reinterpret_cast<void (*)(uintptr_t)>(g_ds3Refresh)(egd);
    uint32_t now = 0;
    if (!SafeRead(reinterpret_cast<void*>(ids + static_cast<uintptr_t>(r.slot) * 4), &now, 4)) return "equipment unreadable";
    if (r.kind == Kind::Unequip) return (now & 0x0FFFFFFFu) != (r.id & 0x0FFFFFFFu) || r.id == 0 ? "" : "the game kept it on";
    return (now & 0x0FFFFFFFu) == (r.id & 0x0FFFFFFFu) ? "" : "the game did not put it on";
}

// DS2: its Item box menu's own move (found with [trace] box, 2026-12-01; a flag write alone was not seen by the menu):
// Move(bag, slot, qty) toggles the entry between bag and box, splitting or merging stacks. The bag [[[[GameManagerImp]+0xa8]+0x10]+0x10]+0x10 (inv_live.cpp reads the same), entries of 0x28 at
// bag + (slot + 1) * 0x28. The Item box is the entry's own flag (+0x1f & 0x04): a move flips it, one byte, on the game
// thread. Whole entries only (Ds2Find).
constexpr const char* kDs2GameManagerPattern = "48 8b 35 ? ? ? ? 48 8b e9 48 85 f6";
constexpr const char* kDs2MovePattern =
    "48 89 5c 24 08 48 89 74 24 10 57 48 83 ec 30 48 8b 01 41 8b f8 0f b7 f2 48 8b d9 ff 50 08 48 8b d0 48 85 c0 0f 84 ?? ?? ?? ?? f6 40 1f 04";
constexpr int kDs2Slots = 0xF00;
uintptr_t g_ds2Static = 0;
uintptr_t g_ds2Move = 0;

std::string RunDs2(const Request& r) {
    if (!g_ds2Static) {
        auto m = FindAll(MainModule(), ParsePattern(kDs2GameManagerPattern), 2);
        if (m.empty()) return "GameManagerImp not found";
        g_ds2Static = reinterpret_cast<uintptr_t>(ResolveRelative(m[0], 3, 7));
    }
    uintptr_t gm = 0, a = 0, b = 0, lists = 0, bag = 0;
    if (!ReadPtr(g_ds2Static, gm) || !gm || !ReadPtr(gm + 0xa8, a) || !a || !ReadPtr(a + 0x10, b) || !b ||
        !ReadPtr(b + 0x10, lists) || !lists || !ReadPtr(lists + 0x10, bag) || !bag)
        return "no bag";
    std::vector<uint8_t> entries(static_cast<size_t>(kDs2Slots) * kDs2Entry);
    if (!SafeRead(reinterpret_cast<void*>(bag + kDs2Entry), entries.data(), entries.size())) return "bag unreadable";
    int slot = -1;
    std::string why = Ds2Find(entries, r.put, r.id, r.qty, slot);
    if (!why.empty()) return why;
    uintptr_t entry = bag + kDs2Entry + static_cast<size_t>(slot) * kDs2Entry;
    uint16_t gameSlot = 0;
    std::memcpy(&gameSlot, entries.data() + static_cast<size_t>(slot) * kDs2Entry + 0x1c, 2);
    if (!g_ds2Move) {
        auto m = FindAll(MainModule(), ParsePattern(kDs2MovePattern), 2);
        if (m.size() != 1) return "the game's Item box call was not found";
        g_ds2Move = reinterpret_cast<uintptr_t>(m[0]);
        HMODULE exe = GetModuleHandleW(nullptr);
        Log("inv apply: ds2 item box move at exe+0x%llx", static_cast<unsigned long long>(g_ds2Move - reinterpret_cast<uintptr_t>(exe)));
    }
    if (ShuttingDown()) return "the game is closing";
    uint8_t before[kDs2Entry];
    std::memcpy(before, entries.data() + static_cast<size_t>(slot) * kDs2Entry, kDs2Entry);
    reinterpret_cast<void (*)(uintptr_t, uint32_t, int32_t)>(g_ds2Move)(bag, gameSlot, static_cast<int32_t>(r.qty));
    // Moved = the entry left its side (cleared, or its box flag turned) or holds `qty` fewer.
    uint8_t after[kDs2Entry];
    if (!SafeRead(reinterpret_cast<void*>(entry), after, sizeof after)) return "bag unreadable";
    uint32_t id2;
    uint16_t q1, q2;
    std::memcpy(&id2, after + 0x14, 4);
    std::memcpy(&q1, before + 0x20, 2);
    std::memcpy(&q2, after + 0x20, 2);
    bool moved = id2 != r.id || ((after[0x1f] ^ before[0x1f]) & 0x04) || (before[0x1e] == 8 && q2 + r.qty == q1);
    return moved ? "" : "the game refused the move";
}

}  // namespace

// DS2 equipment (found with [trace] box: the equipped flag of a bag entry, written next to the bag's equip table at
// bag+0x25830, 8 bytes a slot, pointing at the equipped entry): Equip(bag, slot, item id, bag slot) exe+0x1b3d50,
// Unequip(bag, slot) exe+0x1b4330 (the Equipment menu reaches both through exe+0x1a7b80). Slots: the equip records'
// order (equip_live.h): 0-5 hands, 6-9 head chest arms legs. Judged by the table afterwards.
constexpr const char* kDs2EquipPattern =
    "48 89 5c 24 20 44 89 44 24 18 55 56 57 41 54 41 57 48 83 ec 20 48 8b f1 48 8b 49 20 48 63 da 41 8b d0 45 0f b7 f9 e8";
constexpr const char* kDs2UnequipPattern =
    "40 53 55 48 83 ec 28 48 89 74 24 40 48 89 7c 24 48 4c 89 74 24 50 4c 8d b1 30 58 02 00 48 63 ea";
uintptr_t g_ds2Equip = 0, g_ds2Unequip = 0;

std::string RunDs2Equip(const Request& r) {
    if (!g_ds2Equip) {
        auto e = FindAll(MainModule(), ParsePattern(kDs2EquipPattern), 2);
        auto u = FindAll(MainModule(), ParsePattern(kDs2UnequipPattern), 2);
        if (e.size() != 1 || u.size() != 1) return "the game's equip calls were not found";
        g_ds2Equip = reinterpret_cast<uintptr_t>(e[0]);
        g_ds2Unequip = reinterpret_cast<uintptr_t>(u[0]);
        HMODULE exe = GetModuleHandleW(nullptr);
        Log("inv apply: ds2 equip calls at exe+0x%llx / exe+0x%llx", static_cast<unsigned long long>(g_ds2Equip - reinterpret_cast<uintptr_t>(exe)),
            static_cast<unsigned long long>(g_ds2Unequip - reinterpret_cast<uintptr_t>(exe)));
    }
    if (!g_ds2Static) {
        auto m = FindAll(MainModule(), ParsePattern(kDs2GameManagerPattern), 2);
        if (m.empty()) return "GameManagerImp not found";
        g_ds2Static = reinterpret_cast<uintptr_t>(ResolveRelative(m[0], 3, 7));
    }
    // The launcher names slots by the equip records (rings 16-19); Equip / Unequip and the bag's table number rings 10-13
    // (the slot classes at exe+0x1b8880 and kin, read 2026-12-02: 0-5 hands, 6-9 armour, 10-13 rings, 14-17 ammo).
    int slot = r.slot >= 16 && r.slot <= 19 ? r.slot - 6 : r.slot;
    if (slot < 0 || slot > 13) return "not a slot the launcher sets";
    uintptr_t gm = 0, a = 0, b = 0, lists = 0, bag = 0;
    if (!ReadPtr(g_ds2Static, gm) || !gm || !ReadPtr(gm + 0xa8, a) || !a || !ReadPtr(a + 0x10, b) || !b ||
        !ReadPtr(b + 0x10, lists) || !lists || !ReadPtr(lists + 0x10, bag) || !bag)
        return "no bag";
    uintptr_t table = bag + 0x25830 + static_cast<uintptr_t>(slot) * 8;
    if (ShuttingDown()) return "the game is closing";
    if (r.kind == Kind::Unequip) {
        reinterpret_cast<void (*)(uintptr_t, int32_t)>(g_ds2Unequip)(bag, slot);
    } else {
        std::vector<uint8_t> entries(static_cast<size_t>(kDs2Slots) * kDs2Entry);
        if (!SafeRead(reinterpret_cast<void*>(bag + kDs2Entry), entries.data(), entries.size())) return "bag unreadable";
        int found = -1;
        for (int s = 0; s < kDs2Slots; s++) {
            const uint8_t* e = entries.data() + static_cast<size_t>(s) * kDs2Entry;
            uint32_t id;
            std::memcpy(&id, e + 0x14, 4);
            // Not boxed; a second copy of a ring that is already on (+0x1f & 0x02, equipped) before the worn one.
            if (id != r.id || (e[0x1f] & 0x04)) continue;
            if (!(e[0x1f] & 0x02)) { found = s; break; }
            if (found < 0) found = s;
        }
        if (found < 0) return "not in the bag";
        uint16_t gameSlot;
        std::memcpy(&gameSlot, entries.data() + static_cast<size_t>(found) * kDs2Entry + 0x1c, 2);
        reinterpret_cast<void (*)(uintptr_t, int32_t, uint32_t, uint32_t)>(g_ds2Equip)(bag, slot, r.id, gameSlot);
    }
    uintptr_t entry = 0;
    uint32_t id = 0;
    if (!ReadPtr(table, entry)) return "equipment unreadable";
    if (entry && !SafeRead(reinterpret_cast<void*>(entry + 0x14), &id, 4)) return "equipment unreadable";
    if (r.kind == Kind::Unequip) return entry == 0 || id != r.id ? "" : "the game kept it on";
    return entry && id == r.id ? "" : "the game did not put it on";
}

// All three games: each through its own box menu's code (DSR deposit / withdraw, DS3 storage move, DS2 Item box move).
bool Offered(GameId game) { return game != GameId::Unknown && Enabled(); }

bool EquipOffered(GameId game) { return game != GameId::Unknown && Enabled(); }

bool Accept(GameId game, const std::vector<std::string>& msg) {
    if (!msg.empty() && (msg[0] == "equip_set" || msg[0] == "equip_clear")) {
        if (msg.size() < 6) { pipe::Send({"inv_apply", msg.size() > 2 ? msg[2] : "0", "fail", "malformed equip"}); return true; }
        Request r;
        r.kind = msg[0] == "equip_set" ? Kind::Equip : Kind::Unequip;
        r.seq = msg[2];
        r.slot = std::atoi(msg[3].c_str());
        r.type = static_cast<uint32_t>(std::strtoul(msg[4].c_str(), nullptr, 16)) << 28;
        r.id = static_cast<uint32_t>(std::strtoul(msg[5].c_str(), nullptr, 10));
        if (std::string(GameName(game)) != msg[1]) { Answer(r.seq, "another game is running"); return true; }
        if (!EquipOffered(game)) { Answer(r.seq, "not in this game yet"); return true; }
        Log("inv apply: %s %s slot %d type %x id %u (seq %s) queued", GameName(game), r.kind == Kind::Equip ? "equip" : "unequip",
            r.slot, r.type >> 28, r.id, r.seq.c_str());
        std::lock_guard<std::mutex> lock(g_mutex);
        if (g_queue.size() >= 16) { Answer(r.seq, "busy"); return true; }
        g_queue.push_back(r);
        return true;
    }
    if (msg.empty() || (msg[0] != "box_put" && msg[0] != "box_take")) return false;
    if (msg.size() < 6) { pipe::Send({"inv_apply", msg.size() > 2 ? msg[2] : "0", "fail", "malformed move"}); return true; }
    Request r;
    r.put = msg[0] == "box_put";
    r.kind = r.put ? Kind::Put : Kind::Take;
    r.seq = msg[2];
    r.type = static_cast<uint32_t>(std::strtoul(msg[3].c_str(), nullptr, 16)) << 28;
    r.id = static_cast<uint32_t>(std::strtoul(msg[4].c_str(), nullptr, 10));
    r.qty = static_cast<uint32_t>(std::strtoul(msg[5].c_str(), nullptr, 10));
    std::string target = msg[1];
    if (std::string(GameName(game)) != target) { Answer(r.seq, "another game is running"); return true; }
    if (!Offered(game)) { Answer(r.seq, "not in this game yet"); return true; }
    Log("inv apply: %s %s type %x id %u x%u (seq %s) queued", GameName(game), r.put ? "put" : "take", r.type >> 28, r.id, r.qty,
        r.seq.c_str());
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_queue.size() >= 16) { Answer(r.seq, "busy"); return true; }
    g_queue.push_back(r);
    return true;
}

void RunPending(GameId game) {
    Request r;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        if (g_queue.empty()) return;
        r = g_queue.front();
        g_queue.pop_front();
    }
    std::string why;
    if (r.kind == Kind::Equip || r.kind == Kind::Unequip) {
        why = game == GameId::Ds3 ? RunDs3Equip(r) : game == GameId::Dsr ? RunDsrEquip(r) : game == GameId::Ds2 ? RunDs2Equip(r) : "not in this game yet";
        Log("inv apply: %s %s slot %d id %u (seq %s): %s", GameName(game), r.kind == Kind::Equip ? "equip" : "unequip", r.slot, r.id,
            r.seq.c_str(), why.empty() ? "done" : why.c_str());
        Answer(r.seq, why);
        return;
    }
    why = game == GameId::Dsr ? RunDsr(r) : game == GameId::Ds3 ? RunDs3(r) : game == GameId::Ds2 ? RunDs2(r) : "not in this game yet";
    Log("inv apply: %s %s type %x id %u x%u (seq %s): %s", GameName(game), r.put ? "put" : "take", r.type >> 28, r.id, r.qty,
        r.seq.c_str(), why.empty() ? "done" : why.c_str());
    Answer(r.seq, why);
}

}  // namespace inv_apply
}  // namespace autoboot
