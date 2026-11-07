// Offline checks of the DSR attunement model (src/dsr_attune_model.h) with a fake game memory: the pointer chain, reading
// and writing the live block, the game's Compact, attuning (ports included) and removing, and every refusal.
// Build (llvm-mingw): x86_64-w64-mingw32-g++ -std=c++17 -static -O2 -Isrc test/dsr_attune_model_test.cpp src/dsr_attune_model.cpp -o dat.exe
#include <cstdio>
#include <cstring>
#include <map>
#include <vector>

#include "dsr_attune_model.h"

using namespace autoboot::dsrattune;

static int g_fail = 0, g_pass = 0;
#define CHECK(c) do { if (c) ++g_pass; else { ++g_fail; std::printf("FAIL line %d: %s\n", __LINE__, #c); } } while (0)

// A sparse fake address space.
struct FakeMemory {
    std::map<uint64_t, uint8_t> bytes;
    bool failWrites = false;
    void Put(uint64_t at, const void* p, size_t n) { for (size_t i = 0; i < n; ++i) bytes[at + i] = static_cast<const uint8_t*>(p)[i]; }
    void Put64(uint64_t at, uint64_t v) { Put(at, &v, 8); }
    Memory Api() {
        return Memory{
            [this](uint64_t at, void* out, size_t n) {
                for (size_t i = 0; i < n; ++i) {
                    auto it = bytes.find(at + i);
                    if (it == bytes.end()) return false;
                    static_cast<uint8_t*>(out)[i] = it->second;
                }
                return true;
            },
            [this](uint64_t at, const void* in, size_t n) {
                if (failWrites) return false;
                Put(at, in, n);
                return true;
            }};
    }
};

// Soul Arrow 3000 (30 uses), Great Heavy Soul Arrow 3030 (INT 16), Soul Spear 3060 (INT 36, 4 uses), Heal 5000
// (FTH 12), and GearPort ports Floating Chaos 4990 (INT 16 FTH 16, 4 uses), Lightning Arrow 5990 (FTH 35, 6 uses),
// Old Moonlight 3980 (INT 25, 2 slots here to test slot costs).
static std::map<int32_t, Spell> g_spells = {
    {3000, {3000, "Soul Arrow", 1, 30, 10, 0}},      {3030, {3030, "Great Heavy Soul Arrow", 1, 8, 16, 0}},
    {3060, {3060, "Soul Spear", 1, 4, 36, 0}},       {5000, {5000, "Heal", 1, 5, 0, 12}},
    {4990, {4990, "Floating Chaos", 1, 4, 16, 16}},  {5990, {5990, "Lightning Arrow", 1, 6, 0, 35}},
    {3980, {3980, "Old Moonlight", 2, 7, 25, 0}},
};
static const Spell* Find(int32_t id) { auto it = g_spells.find(id); return it == g_spells.end() ? nullptr : &it->second; }

int main() {
    // ---- slots
    CHECK(SlotsForAttunement(9) == 0 && SlotsForAttunement(10) == 1 && SlotsForAttunement(19) == 5 && SlotsForAttunement(52) == 10);

    // ---- the pointer chain and the live block (the game's layout: 1.03.1)
    FakeMemory mem;
    const uint64_t base = 0x7FF600000000ull, gdm = 0x20000000ull, player = 0x21000000ull, object = 0x22000000ull;
    mem.Put64(kGameDataMan - 0x140000000ull + base, gdm);
    mem.Put64(gdm + kPlayerOffset, player);
    mem.Put64(player + kEquipOffset + kAttunePtrOffset, object);
    Block live;
    live.pairs[0] = {4990, 12};   // the kit save after p13's casts: Floating Chaos 3 left (x3 = 9 after a cast; full here)
    live.pairs[1] = {5990, 18};
    live.pairs[2] = {3000, 90};
    live.selected = 1;
    mem.Put(object + kPairsOffset, live.pairs, sizeof(live.pairs));
    mem.Put(object + kSelectedOffset, &live.selected, 4);
    auto api = mem.Api();
    auto at = Locate(api, base);
    CHECK(at && *at == object);
    auto read = at ? ReadBlock(api, *at) : std::nullopt;
    CHECK(read && read->pairs[1].id == 5990 && read->pairs[1].uses3 == 18 && read->selected == 1 && UsedPairs(*read) == 3);
    {
        FakeMemory broken = mem;
        broken.Put64(gdm + kPlayerOffset, 0);
        CHECK(!Locate(broken.Api(), base));
    }

    // ---- the game's Compact: packed, the selection follows its spell, else the first used pair
    {
        Block b;
        b.pairs[0] = {3000, 90}; b.pairs[2] = {5000, 15}; b.pairs[5] = {4990, 12};
        b.selected = 2;
        Compact(b);
        CHECK(b.pairs[0].id == 3000 && b.pairs[1].id == 5000 && b.pairs[2].id == 4990 && b.pairs[3].id == -1);
        CHECK(b.selected == 1);
        b.selected = 1;
        b.pairs[1] = Pair{};
        Compact(b);
        CHECK(b.pairs[1].id == 4990 && b.selected == 0);
        Block e;
        Compact(e);
        CHECK(e.selected == -1);
    }

    // ---- attune: a port, full uses, appended; selection kept
    Character c;
    c.attunement = 52; c.intellect = 50; c.faith = 52;
    c.heldSpells = {3000, 3030, 3060, 5000, 4990, 5990, 3980};
    auto r = Attune(*read, 3980, c, Find, true);
    CHECK(r.ok);
    CHECK(r.block.pairs[3].id == 3980 && r.block.pairs[3].uses3 == 21 && r.block.selected == 1);
    std::string why;
    CHECK(WriteBlock(api, object, r.block, &why));
    auto back = ReadBlock(api, object);
    CHECK(back && back->pairs[3].id == 3980 && UsedPairs(*back) == 4);

    // ---- refusals
    CHECK(Attune(r.block, 3030, c, Find, false).why == "rest at a bonfire to attune");
    CHECK(Attune(r.block, 3000, c, Find, true).why == "every copy is attuned");
    CHECK(Attune(r.block, 3010, c, Find, true).why == "not a spell");
    {
        Character weak = c; weak.intellect = 20;
        CHECK(Attune(r.block, 3060, weak, Find, true).why == "requirements not met");
        Character low = c; low.attunement = 19;  // 5 slots, 5 used (Old Moonlight takes 2)
        CHECK(SlotsUsed(r.block, Find) == 5);
        CHECK(Attune(r.block, 3030, low, Find, true).why == "not enough slots");
        Character two = c; two.heldSpells.push_back(3000);  // a second copy may be attuned again
        CHECK(Attune(r.block, 3000, two, Find, true).ok);
        Character none = c; none.heldSpells = {3000};
        CHECK(Attune(r.block, 5000, none, Find, true).why == "not held");
    }
    {
        Block full;
        for (int i = 0; i < kPairs; ++i) full.pairs[i] = {3000, 90};
        full.selected = 0;
        Character many = c; many.extraSlots = 2; many.heldSpells.assign(13, 3000);
        CHECK(Attune(full, 3000, many, Find, true).why == "no free attunement record");
    }
    // ---- remove: the game's ClearSlot + Compact
    {
        auto rm = Remove(r.block, 1, true);  // the selected Lightning Arrow
        CHECK(rm.ok && rm.block.pairs[1].id == 3000 && rm.block.pairs[2].id == 3980 && rm.block.selected == 0);
        CHECK(!Remove(r.block, 1, false).ok);
        CHECK(Remove(r.block, 9, true).why == "empty slot");
    }
    // ---- the page rows: held spells once, attuned flag, why blocked
    {
        auto rows = Rows(r.block, c, Find, true);
        CHECK(rows.size() == 7);
        int attuned = 0, can = 0;
        for (auto& row : rows) { attuned += row.attuned; can += row.blocked.empty(); }
        CHECK(attuned == 4);
        CHECK(can == 3);  // GHSA, Soul Spear, Heal (slots 5 + 1 each fit in 10)
        auto away = Rows(r.block, c, Find, false);
        for (auto& row : away) if (!row.attuned) CHECK(row.blocked == "rest at a bonfire to attune");
    }
    // ---- writes the game would never leave are refused
    {
        Block gap; gap.pairs[0] = {3000, 90}; gap.pairs[2] = {5000, 15}; gap.selected = 0;
        CHECK(!WriteBlock(api, object, gap, &why) && why == "pairs not packed");
        Block bad; bad.pairs[0] = {3000, 90}; bad.selected = 3;
        CHECK(!WriteBlock(api, object, bad, &why) && why == "selection on an empty pair");
        Block nosel; nosel.pairs[0] = {3000, 90}; nosel.selected = -1;
        CHECK(!WriteBlock(api, object, nosel, &why) && why == "spells attuned but none selected");
        FakeMemory ro = mem; ro.failWrites = true;
        CHECK(!WriteBlock(ro.Api(), object, r.block, &why) && why == "write failed (pairs)");
        // a corrupt live block is not read as one
        int32_t junk = -7;
        FakeMemory bad2 = mem; bad2.Put(object + kSelectedOffset, &junk, 4);
        CHECK(!ReadBlock(bad2.Api(), object));
    }
    // ---- stats, held spells, Magic rows from the fake memory (1.03.1 layout)
    {
        uint32_t atn = 52, in = 50, fth = 52;
        mem.Put(player + kAtnOffset, &atn, 4); mem.Put(player + kIntOffset, &in, 4); mem.Put(player + kFthOffset, &fth, 4);
        auto pl = LocatePlayer(mem.Api(), base);
        CHECK(pl && *pl == player);
        Character got;
        CHECK(ReadStats(mem.Api(), player, got) && got.attunement == 52 && got.intellect == 50 && got.faith == 52);
        uint32_t zero = 0;
        FakeMemory bad = mem; bad.Put(player + kIntOffset, &zero, 4);
        Character g2;
        CHECK(!ReadStats(bad.Api(), player, g2));
        // inventory: 2 key records (one goods spell id that is a key item area record is still read), then normal ones
        uint64_t inv = player + kEquipOffset, keys = 0x30000000ull, recs = 0x31000000ull;
        uint32_t count = 6, keyCount = 2;
        mem.Put(inv + kInvCountOffset, &count, 4); mem.Put(inv + kInvKeyCountOffset, &keyCount, 4);
        mem.Put64(inv + kInvKeyRecordsOffset, keys); mem.Put64(inv + kInvRecordsOffset, recs);
        auto Rec = [&](uint64_t baseAt, uint32_t i, uint32_t type, uint32_t id, uint32_t qty) {
            uint32_t r[7] = {type, id, qty, i, 1, 0, 0};
            mem.Put(baseAt + 28ull * i, r, sizeof(r));
        };
        Rec(keys, 0, 0x40000000u, 2002, 1);       // a key item, not a spell
        Rec(keys, 1, 0x40000000u, 3000, 1);
        Rec(recs, 2, 0x40000000u, 4990, 1);       // a port
        Rec(recs, 3, 0x00000000u, 3030, 1);       // a weapon with a spell-like id: not a spell
        Rec(recs, 4, 0x40000000u, 3000, 1);       // a second Soul Arrow
        Rec(recs, 5, 0x40000000u, 5990, 0);       // quantity 0: not held
        std::vector<int32_t> held;
        CHECK(ReadHeldSpells(mem.Api(), player, held));
        CHECK(held.size() == 3 && held[0] == 3000 && held[1] == 4990 && held[2] == 3000);
        // Magic row: maxQuantity 4, slotLength 1, INT 16, FTH 16 (Floating Chaos)
        uint64_t row = 0x40000000ull;
        int16_t maxQ = 4; uint8_t f[3] = {1, 16, 16};
        mem.Put(row + 0x18, &maxQ, 2); mem.Put(row + 0x1D, f, 3);
        Spell s;
        CHECK(ReadMagicRow(mem.Api(), row, 4990, s) && s.maxQuantity == 4 && s.slots == 1 && s.intellect == 16 && s.faith == 16);
        CHECK(!ReadMagicRow(mem.Api(), 0, 4990, s));
        // school = ezStateBehaviorType at +0x22 (0 sorcery, 1 miracle, 2 pyromancy); anything else stays unknown
        uint8_t school = 2;
        mem.Put(row + 0x22, &school, 1);
        Spell p;
        CHECK(ReadMagicRow(mem.Api(), row, 4990, p) && p.school == 2);
        school = 7;
        mem.Put(row + 0x22, &school, 1);
        Spell q;
        CHECK(ReadMagicRow(mem.Api(), row, 4990, q) && q.school == -1);
    }
    // ---- the rest detector: talk menu up after a refill = resting; an NPC talk (no refill) is not; leaving ends it
    {
        RestDetector d;
        d.Update(1000, 5, 0);
        d.Update(1100, 6, 0);
        CHECK(!d.Resting());                 // talk, never a refill: an NPC
        RestDetector r2;
        r2.Update(10000, 1, 9500);           // refill at 9.5 s, talk calls from 10 s
        r2.Update(10100, 2, 9500);
        CHECK(r2.Resting());
        r2.Update(10500, 3, 9500);
        CHECK(r2.Resting());
        r2.Update(11400, 3, 9500);           // no talk calls for 0.9 s: the menu closed
        CHECK(!r2.Resting());
        RestDetector r3;
        r3.Update(20000, 1, 1000);           // an old refill (rested long ago), then an NPC talk
        r3.Update(20100, 2, 1000);
        CHECK(!r3.Resting());
    }
    std::printf("dsr_attune_model_test: %d passed, %d failed\n", g_pass, g_fail);
    return g_fail ? 1 : 0;
}
