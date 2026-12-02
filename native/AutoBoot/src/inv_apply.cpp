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

struct Request {
    bool put = true;
    std::string seq;
    uint32_t type = 0, id = 0, qty = 0;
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

// NOT OFFERED (real boot 2026-12-01: DS2's Item box menu did not follow the flag). Kept as the starting point.
// DS2: the bag [[[[GameManagerImp]+0xa8]+0x10]+0x10]+0x10 (inv_live.cpp reads the same), entries of 0x28 at
// bag + (slot + 1) * 0x28. The Item box is the entry's own flag (+0x1f & 0x04): a move flips it, one byte, on the game
// thread. Whole entries only (Ds2Find).
constexpr const char* kDs2GameManagerPattern = "48 8b 35 ? ? ? ? 48 8b e9 48 85 f6";
constexpr int kDs2Slots = 0xF00;
uintptr_t g_ds2Static = 0;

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
    uintptr_t flags = bag + kDs2Entry + static_cast<size_t>(slot) * kDs2Entry + 0x1f;
    uint8_t now = entries[static_cast<size_t>(slot) * kDs2Entry + 0x1f], want = r.put ? (now | 0x04) : (now & ~0x04);
    MEMORY_BASIC_INFORMATION mbi{};
    if (!VirtualQuery(reinterpret_cast<void*>(flags), &mbi, sizeof(mbi)) || mbi.State != MEM_COMMIT || (mbi.Protect & PAGE_GUARD) ||
        !(mbi.Protect & (PAGE_READWRITE | PAGE_EXECUTE_READWRITE)) || ShuttingDown())
        return "bag not writable";
    *reinterpret_cast<volatile uint8_t*>(flags) = want;
    return "";
}

}  // namespace

// DSR only: DS2's Item box menu ignored a flipped +0x1f flag in a real boot (2026-12-01: the coin stayed in the bag, the
// hammer in the box), so its box state lives elsewhere too; RunDs2 stays for that work, not offered.
bool Offered(GameId game) { return game == GameId::Dsr && Enabled(); }

bool Accept(GameId game, const std::vector<std::string>& msg) {
    if (msg.empty() || (msg[0] != "box_put" && msg[0] != "box_take")) return false;
    if (msg.size() < 6) { pipe::Send({"inv_apply", msg.size() > 2 ? msg[2] : "0", "fail", "malformed move"}); return true; }
    Request r;
    r.put = msg[0] == "box_put";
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
    std::string why = game == GameId::Dsr ? RunDsr(r) : game == GameId::Ds2 ? RunDs2(r) : "not in this game yet";
    Log("inv apply: %s %s type %x id %u x%u (seq %s): %s", GameName(game), r.put ? "put" : "take", r.type >> 28, r.id, r.qty,
        r.seq.c_str(), why.empty() ? "done" : why.c_str());
    Answer(r.seq, why);
}

}  // namespace inv_apply
}  // namespace autoboot
