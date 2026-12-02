#include "equip_live.h"

#include <cstdio>
#include <cstring>

#include "equip_live_model.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace equip_live {

namespace {

// DSR: GameDataMan (codex_item.cpp's pattern: GameDataMan -> +0x10 PlayerGameData -> +0x280 the inventory).
constexpr const char* kDsrGameDataPattern = "48 8B 05 ?? ?? ?? ?? 48 8B 48 10 48 81 C1 80 02 00 00";
constexpr uintptr_t kDsrInventory = 0x280, kDsrInvCount = 0x130, kDsrInvSplit = 0x140, kDsrInvFirst = 0x150,
                    kDsrInvRest = 0x158, kDsrInvEntry = 0x1c;
// Where the equip array is looked for in PlayerGameData (the save's frame puts it at 0x304 - 0x4C = 0x2B8; the
// search covers the whole object's first 4 KB in case memory and save frames differ there). The real game has the
// array at PlayerGameData+0x324 (real DSR run 2026-11-17).
constexpr size_t kDsrScanFrom = 0x100, kDsrScanTo = 0xF00, kDsrScanBytes = 0x1000;

// DS3: GameDataMan (casts.cpp's pattern), PlayerGameData +0x32C: 22 equipped ids.
constexpr const char* kDs3GameDataPattern = "48 8b 05 ? ? ? ? 48 85 c0 ? ? 48 8b 40 ? c3";
constexpr uintptr_t kDs3Equip = 0x32C;
constexpr int kDs3Slots = 22;

// DS2: GameManagerImp (games.cpp's pattern), +0xD0 PlayerCtrl, +0x86C the equipment records.
constexpr const char* kDs2GameManagerPattern = "48 8b 35 ? ? ? ? 48 8b e9 48 85 f6";
constexpr uintptr_t kDs2PlayerCtrl = 0xD0, kDs2Equip = 0x86C, kDs2Record = 0x14;
constexpr int kDs2Slots = 20, kDs2Logged = 32;

constexpr uint32_t kEmpty = 0xFFFFFFFFu;

uintptr_t g_static = 0;        // GameDataMan / GameManagerImp pointer's address
ULONGLONG g_lastFind = 0, g_lastRead = 0;
int g_findTries = 0;
bool g_resend = true, g_loggedRaw = false, g_disabled = false, g_iniRead = false;
std::string g_lastSent;
uint32_t g_current[32] = {};  // the last good read, for inv_apply (an equipped item is never boxed)
int g_currentCount = 0;
size_t g_dsrOffset = 0;        // equip array in PlayerGameData, 0 = not found yet
ULONGLONG g_dsrLastScan = 0;
int g_dsrBad = 0;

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
        Log("equip live: %s static at exe+0x%llx", GameName(game),
            static_cast<unsigned long long>(g_static - reinterpret_cast<uintptr_t>(exe)));
    } else if (g_findTries == 60) {
        Log("equip live: %s static not found after 60 tries; the launcher gets no live equipment", GameName(game));
    }
    return g_static != 0;
}

bool ReadU32s(uintptr_t at, uint32_t* out, int count) { return SafeRead(reinterpret_cast<void*>(at), out, count * 4u); }

// The held inventory, as DsrInventory keys.
bool DsrInventoryOf(uintptr_t pgd, DsrInventory& inv) {
    int32_t count = 0, split = 0;
    uintptr_t first = 0, rest = 0, invAt = pgd + kDsrInventory;
    if (!ReadI32(invAt + kDsrInvCount, count) || !ReadI32(invAt + kDsrInvSplit, split)) return false;
    if (count <= 0 || count > 8192 || split < 0) return false;
    ReadPtr(invAt + kDsrInvFirst, first);
    ReadPtr(invAt + kDsrInvRest, rest);
    int firstN = split < count ? split : count;
    std::vector<uint8_t> a(static_cast<size_t>(firstN) * kDsrInvEntry), b(static_cast<size_t>(count) * kDsrInvEntry);
    bool haveA = first && firstN > 0 && SafeRead(reinterpret_cast<void*>(first), a.data(), a.size());
    bool haveB = rest && count > split && SafeRead(reinterpret_cast<void*>(rest), b.data(), b.size());
    for (int i = 0; i < count; i++) {
        const uint8_t* e = i < split ? (haveA ? a.data() + static_cast<size_t>(i) * kDsrInvEntry : nullptr)
                                     : (haveB ? b.data() + static_cast<size_t>(i) * kDsrInvEntry : nullptr);
        if (!e) continue;
        uint32_t type = 0, id = 0;
        std::memcpy(&type, e, 4);
        std::memcpy(&id, e + 4, 4);
        if (id == kEmpty || id == 0) continue;
        inv.insert(DsrKey(type, id));
    }
    return !inv.empty();
}

bool ReadDsr(ULONGLONG now, uint32_t* ids, std::string& why) {
    uintptr_t man = 0, pgd = 0;
    if (!ReadPtr(g_static, man) || !man || !ReadPtr(man + 0x10, pgd) || !pgd) { why = "no player data"; return false; }
    if (!g_dsrOffset) {
        if (g_dsrLastScan && now - g_dsrLastScan < 3000) { why = "waiting to look again"; return false; }
        g_dsrLastScan = now;
        DsrInventory inv;
        if (!DsrInventoryOf(pgd, inv)) { why = "inventory unreadable"; return false; }
        std::vector<uint8_t> copy(kDsrScanBytes);
        if (!SafeRead(reinterpret_cast<void*>(pgd), copy.data(), copy.size())) { why = "player data unreadable"; return false; }
        size_t at = 0;
        int score = -1;
        std::vector<size_t> all;
        if (!FindDsr(copy, kDsrScanFrom, kDsrScanTo, inv, at, score, &all)) {
            why = "equip array not found (" + std::to_string(inv.size()) + " inventory items)";
            return false;
        }
        std::string list;
        for (size_t o : all) {
            char b[16];
            snprintf(b, sizeof b, "%s0x%zx", list.empty() ? "" : ",", o);
            list += b;
        }
        g_dsrOffset = at;
        Log("equip live: dsr equip ids at PlayerGameData+0x%zx (%d slots match the inventory of %zu; candidates %s)", at,
            score, inv.size(), list.c_str());
    }
    if (!ReadU32s(pgd + g_dsrOffset, ids, kDsrSlots)) { why = "equip ids unreadable"; return false; }
    // An armour slot always holds a piece (naked counts); anything else means the array moved or is mid-load.
    for (int p = 0; p < 4; p++)
        if (ids[8 + p] == 0 || ids[8 + p] == kEmpty) {
            if (++g_dsrBad >= 20) {
                Log("equip live: dsr equip ids at +0x%zx no longer look like equipment; looking again", g_dsrOffset);
                g_dsrOffset = 0;
                g_dsrBad = 0;
            }
            why = "armour slot empty";
            return false;
        }
    g_dsrBad = 0;
    return true;
}

bool ReadDs3(uint32_t* ids, std::string& why) {
    uintptr_t man = 0, pgd = 0;
    if (!ReadPtr(g_static, man) || !man || !ReadPtr(man + 0x10, pgd) || !pgd) { why = "no player data"; return false; }
    if (!ReadU32s(pgd + kDs3Equip, ids, kDs3Slots)) { why = "equip ids unreadable"; return false; }
    for (int k = 12; k < 16; k++)
        if (ids[k] == 0 || ids[k] == kEmpty) { why = "armour slot empty"; return false; }
    return true;
}

bool ReadDs2(uint32_t* ids, std::string& why) {
    uintptr_t man = 0, ctrl = 0;
    if (!ReadPtr(g_static, man) || !man || !ReadPtr(man + kDs2PlayerCtrl, ctrl) || !ctrl) { why = "no player"; return false; }
    uint8_t records[kDs2Logged * kDs2Record];
    if (!SafeRead(reinterpret_cast<void*>(ctrl + kDs2Equip), records, sizeof records)) { why = "equipment unreadable"; return false; }
    for (int i = 0; i < kDs2Slots; i++) std::memcpy(&ids[i], records + i * kDs2Record, 4);
    for (int k = 6; k < 10; k++)
        if (ids[k] == 0 || ids[k] == kEmpty) { why = "armour slot empty"; return false; }
    if (!g_loggedRaw) {
        // Log the raw records once. Real DS2 2026-11-18: 0-5 hands, 6-9 armour, 10-11 ammo, 12-15 unknown,
        // 16-19 rings, 20-29 quick items, 30+ spells.
        std::string raw;
        for (int i = 0; i < kDs2Logged; i++) {
            uint32_t w[5];
            std::memcpy(w, records + i * kDs2Record, sizeof w);
            char b[64];
            snprintf(b, sizeof b, " [%d] %08x %08x %08x %08x %08x", i, w[0], w[1], w[2], w[3], w[4]);
            raw += b;
        }
        Log("equip live: ds2 records at PlayerCtrl+0x86C:%s", raw.c_str());
    }
    return true;
}

}  // namespace

void Resend() { g_resend = true; }

int Current(uint32_t* out, int max) {
    int n = g_currentCount < max ? g_currentCount : max;
    std::memcpy(out, g_current, sizeof(uint32_t) * static_cast<size_t>(n));
    return n;
}

bool Poll(GameId game, ULONGLONG now, bool playerLoaded, std::vector<std::string>& message) {
    if (!g_iniRead) {
        g_iniRead = true;
        g_disabled = GetPrivateProfileIntW(L"equip_live", L"enabled", 1, SiblingPath(L"dscboot.ini").c_str()) == 0;
        if (g_disabled) Log("equip live: off ([equip_live] enabled = 0)");
    }
    if (g_disabled || game == GameId::Unknown) return false;
    if (!playerLoaded) {
        // Loading or at the title: what is read now is not the character. Send again once back in the world.
        g_resend = true;
        return false;
    }
    if (now - g_lastRead < 250) return false;
    g_lastRead = now;
    if (!Statics(game, now)) return false;

    uint32_t ids[kDs3Slots > kDs2Slots ? kDs3Slots : kDs2Slots] = {};
    int count = game == GameId::Dsr ? kDsrSlots : game == GameId::Ds3 ? kDs3Slots : kDs2Slots;
    std::string why;
    bool ok = game == GameId::Dsr ? ReadDsr(now, ids, why) : game == GameId::Ds3 ? ReadDs3(ids, why) : ReadDs2(ids, why);
    static std::string lastWhy;
    if (!ok) {
        if (why != lastWhy) Log("equip live: %s: nothing sent (%s)", GameName(game), why.c_str());
        lastWhy = why;
        return false;
    }
    lastWhy.clear();
    std::memcpy(g_current, ids, sizeof(uint32_t) * static_cast<size_t>(count));
    g_currentCount = count;
    std::string csv = Csv(ids, static_cast<size_t>(count));
    if (!g_loggedRaw) {
        g_loggedRaw = true;
        Log("equip live: %s first read: %s", GameName(game), csv.c_str());
    }
    if (csv == g_lastSent && !g_resend) return false;
    if (csv != g_lastSent) Log("equip live: %s equipment now %s", GameName(game), csv.c_str());
    g_lastSent = csv;
    g_resend = false;
    message = {"equip", GameName(game), csv};
    return true;
}

}  // namespace equip_live
}  // namespace autoboot
