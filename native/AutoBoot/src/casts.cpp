#include "casts.h"
#include "log.h"
#include "memory.h"

#include <cmath>
#include <cstdio>
#include <map>
#include <sstream>
#include <vector>

// Addresses (DS3 1.15.2, see docs/research/ds3-casts.md):
//  - WorldChrMan: the pattern games.cpp uses (SoulMemory).
//  - GameDataMan: SoulsGym's pattern (core/data/darksouls3/addresses.yaml, MIT).
//  - [[[WorldChrMan]+0x80]+0x1F90]+0x18 = the player's data module: HP +0xD8, max HP +0xDC and
//    SP +0xF0 / +0xF4 are SoulsGym's; FP +0xE4 and max FP +0xE8 are inferred from that layout
//    (HP, max, base max; FP, max, base max; SP, max) and checked at run time.
//  - [GameDataMan]+0x10 = PlayerGameData; attributes from +0x44 (VGR, ATN, ...) are SoulsGym's.
//  - The attunement block (14 records of u32 spell id + u32, then s32 selected record) is the
//    save's layout (DSCollection Ds3SlotLayout); where it sits in memory is found by a scan that
//    must match exactly the spells in the casts table.

namespace autoboot {
namespace casts {

namespace {

constexpr int kSlots = 14;
constexpr int kBlockSize = kSlots * 8 + 4;

struct Spell {
    int casts = 0;   // the standard's casts (ATN 30)
    int fpCost = 0;  // DS3 Magic refIdFpCost1 of the regulation in use
    std::string name;
};

std::map<uint32_t, Spell> g_table;

std::wstring IniPath() { return SiblingPath(L"dscboot.ini"); }

int IniInt(const wchar_t* key, int fallback) {
    return static_cast<int>(GetPrivateProfileIntW(L"casts", key, fallback, IniPath().c_str()));
}

bool LoadTable() {
    FILE* f = _wfopen(SiblingPath(L"dscboot-casts.tsv").c_str(), L"rb");
    if (!f) return false;
    std::string text;
    char chunk[4096];
    for (size_t n; (n = fread(chunk, 1, sizeof(chunk), f)) > 0;) text.append(chunk, n);
    fclose(f);
    std::istringstream in(text);
    std::string line;
    while (std::getline(in, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line.empty() || line[0] == '#' || !isdigit(static_cast<unsigned char>(line[0]))) continue;
        std::istringstream cols(line);
        std::string id, casts, fp, name;
        std::getline(cols, id, '\t');
        std::getline(cols, casts, '\t');
        std::getline(cols, fp, '\t');
        std::getline(cols, name, '\t');
        Spell s;
        s.casts = atoi(casts.c_str());
        s.fpCost = atoi(fp.c_str());
        s.name = name;
        if (s.casts > 0 && s.fpCost > 0) g_table[static_cast<uint32_t>(strtoul(id.c_str(), nullptr, 10))] = s;
    }
    return !g_table.empty();
}

bool WriteI32(uintptr_t address, int32_t value) {
    SIZE_T written = 0;
    return address && WriteProcessMemory(GetCurrentProcess(), reinterpret_cast<void*>(address), &value, sizeof(value), &written) &&
           written == sizeof(value);
}

uintptr_t FindStatic(const char* pattern, int relOffset, int instrLength) {
    auto matches = FindAll(MainModule(), ParsePattern(pattern), 2);
    return matches.empty() ? 0 : reinterpret_cast<uintptr_t>(ResolveRelative(matches[0], relOffset, instrLength));
}

// Empty records hold 0xFFFFFFFF (the save's layout). Zero is not accepted, or every run of zeros
// next to the block would look like more of it.
bool KnownOrEmpty(uint32_t id) { return id == 0xFFFFFFFF || g_table.count(id); }

// An attunement block at buf[o]: 14 records whose ids are all empty or table spells (at least
// one spell), then a selected record in -1..13.
bool BlockAt(const std::vector<uint8_t>& buf, size_t o) {
    if (o + kBlockSize > buf.size()) return false;
    int spells = 0;
    for (int k = 0; k < kSlots; k++) {
        uint32_t id;
        memcpy(&id, &buf[o + 8 * k], 4);
        if (!KnownOrEmpty(id)) return false;
        if (id != 0xFFFFFFFF) spells++;
    }
    int32_t sel;
    memcpy(&sel, &buf[o + kSlots * 8], 4);
    return spells > 0 && sel >= -1 && sel < kSlots;
}

std::vector<uint8_t> ReadRegion(uintptr_t base, size_t size) {
    std::vector<uint8_t> buf(size, 0);
    for (size_t at = 0; at < size; at += 0x100)  // page by page, so one bad page does not void the rest
        if (!SafeRead(reinterpret_cast<void*>(base + at), &buf[at], 0x100)) memset(&buf[at], 0xCC, 0x100);
    return buf;
}

// The block inside PlayerGameData, or inside an object it points to. 0 = none, or more than one
// distinct place (then nothing is trusted).
uintptr_t FindBlock(uintptr_t pgd, int& candidates) {
    candidates = 0;
    uintptr_t found = 0;
    auto scan = [&](uintptr_t base, size_t size) {
        auto buf = ReadRegion(base, size);
        for (size_t o = 0; o + kBlockSize <= buf.size(); o += 4)
            if (BlockAt(buf, o)) {
                candidates++;
                if (!found) found = base + o;
            }
    };
    scan(pgd, 0x3000);
    auto head = ReadRegion(pgd, 0x1000);
    for (size_t o = 0; o + 8 <= head.size(); o += 8) {
        uint64_t p;
        memcpy(&p, &head[o], 8);
        if (p > 0x10000 && p < 0x7FFFFFFFFFFF && (p & 7) == 0 && p != pgd) scan(static_cast<uintptr_t>(p), 0x200);
    }
    return candidates == 1 ? found : 0;
}

struct Live {
    uintptr_t data = 0;  // player data module
    int32_t hp = 0, maxHp = 0, fp = 0, maxFp = 0;
};

bool ReadLive(uintptr_t worldChrMan, Live& l) {
    if (!FollowChain(worldChrMan, {0x80, 0x1F90, 0x18}, l.data) || !ReadPtr(l.data, l.data) || !l.data) return false;
    return ReadI32(l.data + 0xD8, l.hp) && ReadI32(l.data + 0xDC, l.maxHp) && ReadI32(l.data + 0xE4, l.fp) &&
           ReadI32(l.data + 0xE8, l.maxFp);
}

bool Plausible(const Live& l) {
    return l.maxHp > 0 && l.maxHp <= 10000 && l.hp >= 0 && l.hp <= l.maxHp && l.maxFp >= 0 && l.maxFp <= 5000 && l.fp >= 0 &&
           l.fp <= l.maxFp;
}

}  // namespace

double AttunementFactor(int atn) {
    // ×0.6 at ATN 10, ×1.0 at 30, ×1.25 at 50, ×1.5 at 99 (the DS2 tier factors, per point).
    static const int x[] = {10, 30, 50, 99};
    static const double y[] = {0.6, 1.0, 1.25, 1.5};
    if (atn <= x[0]) return y[0];
    for (int i = 1; i < 4; i++)
        if (atn <= x[i]) return y[i - 1] + (y[i] - y[i - 1]) * (atn - x[i - 1]) / double(x[i] - x[i - 1]);
    return y[3];
}

int MaxCasts(int standardCasts, int atn) {
    int n = static_cast<int>(std::lround(standardCasts * AttunementFactor(atn)));
    return n < 1 ? 1 : n > 99 ? 99 : n;
}

bool Enabled() { return IniInt(L"enabled", 0) != 0; }

DWORD WINAPI Run(LPVOID) {
    if (!LoadTable()) {
        Log("casts: no dscboot-casts.tsv next to the DLL (GearPort ds3-casts writes it); FP stays DS3's");
        return 0;
    }
    Log("casts: %zu spells in the table", g_table.size());
    const bool dryRun = IniInt(L"dry_run", 0) != 0;      // log only, never write
    const bool logCasts = IniInt(L"log_casts", 0) != 0;  // a log line per cast, not only when a spell runs out
    uintptr_t worldChrMan = 0, gameDataMan = 0;
    for (int tries = 0; tries < 600 && !(worldChrMan && gameDataMan); tries++) {
        if (!worldChrMan)
            worldChrMan = FindStatic("48 8b 0d ? ? ? ? 45 33 c0 48 8d 55 e7 e8 ? ? ? ? 0f 2f 73 70 72 0d f3 ? ? ? ? ? ? ? ? 0f 11 43 70", 3, 7);
        if (!gameDataMan) gameDataMan = FindStatic("48 8b 05 ? ? ? ? 48 85 c0 ? ? 48 8b 40 ? c3", 3, 7);
        if (!(worldChrMan && gameDataMan)) Sleep(1000);
    }
    if (!worldChrMan || !gameDataMan) {
        Log("casts: WorldChrMan=%p GameDataMan=%p not found; FP stays DS3's", (void*)worldChrMan, (void*)gameDataMan);
        return 0;
    }
    Log("casts: WorldChrMan=%p GameDataMan=%p", (void*)worldChrMan, (void*)gameDataMan);

    std::map<uint32_t, int> left;   // casts left per spell id
    std::map<uint32_t, int> maxOf;  // max casts per spell id at the current ATN
    uintptr_t block = 0, blockPgd = 0;
    ULONGLONG lastFind = 0, lastBad = 0;
    uint32_t lastSpell = 0;
    int32_t written = -1;   // FP we last wrote, -1 = none (next frame only writes)
    int32_t wroteMax = -1;  // max FP we last wrote
    bool maxWritable = true, loggedReady = false, lost = false, loggedPlayer = false;
    ULONGLONG lastNoBlock = 0, lastNoSpell = 0;
    int maxMisses = 0;

    for (;;) {
        Sleep(4);
        Live l;
        uintptr_t pgd = 0;
        if (!ReadLive(worldChrMan, l) || !FollowChain(gameDataMan, {0x10}, pgd) || !ReadPtr(pgd, pgd) || !pgd) {
            if (written >= 0) lost = true;  // no player (death, loading, title): nothing to count
            written = -1;
            continue;
        }
        if (!Plausible(l)) {
            if (GetTickCount64() - lastBad > 30000) Log("casts: player data does not validate (hp %d/%d fp %d/%d); not writing", l.hp, l.maxHp, l.fp, l.maxFp);
            lastBad = GetTickCount64();
            written = -1;
            continue;
        }
        int32_t atn = 0;
        if (!ReadI32(pgd + 0x48, atn) || atn < 1 || atn > 99) { written = -1; continue; }
        if (!loggedPlayer) {
            Log("casts: player hp %d/%d fp %d/%d atn %d", l.hp, l.maxHp, l.fp, l.maxFp, atn);
            loggedPlayer = true;
        }

        ULONGLONG now = GetTickCount64();
        if (pgd != blockPgd || (!block && now - lastFind > 2000)) {
            int n = 0;
            block = FindBlock(pgd, n);
            blockPgd = pgd;
            lastFind = now;
            if (block) Log("casts: attunement block at PlayerGameData%+lld", (long long)(block - pgd));
            else if (n > 1) Log("casts: %d places look like the attunement block; not trusting any", n);
            else if (now - lastNoBlock > 60000) {
                Log("casts: no attunement block yet (no spell attuned?)");
                lastNoBlock = now;
            }
            written = -1;
            if (!block) continue;
        }
        if (!block) continue;

        int32_t sel = -1;
        uint32_t spell = 0;
        if (!ReadI32(block + kSlots * 8, sel) || sel < 0 || sel >= kSlots ||
            !SafeRead(reinterpret_cast<void*>(block + 8 * sel), &spell, 4)) {
            written = -1;
            continue;
        }
        auto it = g_table.find(spell);
        if (it == g_table.end()) {  // empty slot or a block that moved: look again
            if (spell != 0 && spell != 0xFFFFFFFF) block = 0;
            if (now - lastNoSpell > 60000) {
                Log("casts: selected slot %d holds %08x, not in the table; FP stays DS3's", sel, spell);
                lastNoSpell = now;
            }
            written = -1;
            continue;
        }
        const Spell& s = it->second;

        // max casts follow ATN; a spell gains the casts its max gained
        for (int k = 0; k < kSlots; k++) {
            uint32_t id = 0;
            if (!SafeRead(reinterpret_cast<void*>(block + 8 * k), &id, 4) || !g_table.count(id)) continue;
            int m = MaxCasts(g_table[id].casts, atn);
            auto prev = maxOf.find(id);
            if (prev == maxOf.end()) left[id] = m;
            else if (m != prev->second) left[id] = std::max(0, std::min(m, left[id] + m - prev->second));
            maxOf[id] = m;
        }

        // count what happened since our last write. A frame where the game changed max FP itself
        // (rest, level up, or a game that recomputes it) is not counted: FP may have been clamped.
        bool maxMoved = maxWritable && wroteMax >= 0 && l.maxFp != wroteMax;
        if (written >= 0 && spell == lastSpell) {
            if (l.fp > written && l.fp == l.maxFp && l.hp == l.maxHp) {
                for (auto& e : left) e.second = maxOf[e.first];  // rest
                Log("casts: rest, every spell refilled");
            } else if (l.fp < written && !maxMoved) {
                int used = std::max(1, static_cast<int>(std::lround(double(written - l.fp) / s.fpCost)));
                left[spell] = std::max(0, left[spell] - used);
                if (left[spell] == 0 || logCasts) Log("casts: %s used %d, %d/%d left", s.name.c_str(), used, left[spell], maxOf[spell]);
            }
        } else if (lost && l.fp == l.maxFp && l.hp == l.maxHp) {
            for (auto& e : left) e.second = maxOf[e.first];  // back after a death or a warp: respawns refill
            Log("casts: player back with full HP and FP, every spell refilled");
        }
        lost = false;
        if (maxMoved) maxMisses++; else maxMisses = 0;
        if (maxWritable && maxMisses > 50) {
            maxWritable = false;
            Log("casts: the game keeps resetting max FP; casts show as a full or empty bar");
        }

        // write: FP = casts left x cost, one below max FP
        int want = left[spell] * s.fpCost;
        if (maxWritable) {
            int wantMax = maxOf[spell] * s.fpCost + 1;
            if (l.maxFp != wantMax && !dryRun) WriteI32(l.data + 0xE8, wantMax);
            l.maxFp = wantMax;
            wroteMax = dryRun ? -1 : wantMax;
        }
        if (!maxWritable) want = left[spell] > 0 ? std::max(s.fpCost, l.maxFp - 1) : 0;
        if (want >= l.maxFp) want = l.maxFp - 1;
        if (want < 0) want = 0;
        if (!dryRun && l.fp != want) WriteI32(l.data + 0xE4, want);
        written = dryRun ? l.fp : want;
        lastSpell = spell;
        if (!loggedReady) {
            Log("casts: managing FP (atn %d, %s %d/%d)%s", atn, s.name.c_str(), left[spell], maxOf[spell], dryRun ? " [dry run]" : "");
            loggedReady = true;
        }
    }
}

}  // namespace casts
}  // namespace autoboot
