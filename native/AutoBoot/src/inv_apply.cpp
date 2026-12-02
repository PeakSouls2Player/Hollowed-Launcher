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

bool Writable(uintptr_t at, size_t n) {
    MEMORY_BASIC_INFORMATION mbi{};
    if (!VirtualQuery(reinterpret_cast<void*>(at), &mbi, sizeof(mbi)) || mbi.State != MEM_COMMIT || (mbi.Protect & PAGE_GUARD) ||
        !(mbi.Protect & (PAGE_READWRITE | PAGE_EXECUTE_READWRITE)))
        return false;
    return at + n <= reinterpret_cast<uintptr_t>(mbi.BaseAddress) + mbi.RegionSize;
}

bool Write(uintptr_t at, const void* bytes, size_t n) {
    if (!Writable(at, n) || ShuttingDown()) return false;
    std::memcpy(reinterpret_cast<void*>(at), bytes, n);
    return true;
}

std::string RunDsr(const Request& r) {
    if (!g_static) {
        auto m = FindAll(MainModule(), ParsePattern(kDsrGameDataPattern), 2);
        if (m.size() != 1) return "GameDataMan not found";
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
    // Box first, then the bag: an interrupted write leaves the item in both places (found again in the bag), never in
    // neither.
    for (int i : bt)
        if (!Write(box + kBoxFirst + static_cast<size_t>(i) * kDsrBoxRecord, b.records.data() + static_cast<size_t>(i) * kDsrBoxRecord, kDsrBoxRecord))
            return "box not writable";
    if (b.last != last && !Write(box + kBoxLast, &b.last, 4)) return "box index not writable";
    for (int i : ht)
        if (!Write(rest + static_cast<size_t>(i) * kDsrHeldEntry, held.entries.data() + static_cast<size_t>(i) * kDsrHeldEntry, kDsrHeldEntry))
            return "bag not writable";
    if (held.nonKey != nonKey && !Write(inv + kInvNonKey, &held.nonKey, 4)) return "bag count not writable";
    return "";
}

}  // namespace

bool Offered(GameId game) { return game == GameId::Dsr && Enabled(); }

bool Accept(GameId game, const std::vector<std::string>& msg) {
    if (msg.empty() || (msg[0] != "box_put" && msg[0] != "box_take")) return false;
    if (msg.size() < 7) return true;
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
    std::string why = game == GameId::Dsr ? RunDsr(r) : "not in this game yet";
    Log("inv apply: %s %s type %x id %u x%u (seq %s): %s", GameName(game), r.put ? "put" : "take", r.type >> 28, r.id, r.qty,
        r.seq.c_str(), why.empty() ? "done" : why.c_str());
    Answer(r.seq, why);
}

}  // namespace inv_apply
}  // namespace autoboot
