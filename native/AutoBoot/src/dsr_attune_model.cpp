#include "dsr_attune_model.h"

#include <algorithm>

namespace autoboot {
namespace dsrattune {

int SlotsForAttunement(int atn) {
    if (atn < 10) return 0;
    if (atn < 12) return 1;
    if (atn < 14) return 2;
    if (atn < 16) return 3;
    if (atn < 19) return 4;
    if (atn < 23) return 5;
    if (atn < 28) return 6;
    if (atn < 34) return 7;
    if (atn < 41) return 8;
    if (atn < 50) return 9;
    return 10;
}

int SlotsAvailable(const Character& c) { return std::min(kPairs, SlotsForAttunement(c.attunement) + c.extraSlots); }

int UsedPairs(const Block& b) {
    int n = 0;
    for (const auto& p : b.pairs) n += p.id != -1;
    return n;
}

int SlotsUsed(const Block& b, const std::function<const Spell*(int32_t)>& spell) {
    int n = 0;
    for (const auto& p : b.pairs)
        if (p.id != -1) {
            const Spell* s = spell(p.id);
            n += s ? std::max(1, s->slots) : 1;
        }
    return n;
}

void Compact(Block& b) {
    int32_t selectedId = b.selected >= 0 && b.selected < kPairs ? b.pairs[b.selected].id : -1;
    Pair packed[kPairs];
    int k = 0;
    for (const auto& p : b.pairs)
        if (p.id != -1) packed[k++] = p;
    for (int i = 0; i < kPairs; ++i) b.pairs[i] = i < k ? packed[i] : Pair{};
    b.selected = -1;
    if (selectedId != -1)
        for (int i = 0; i < kPairs; ++i)
            if (b.pairs[i].id == selectedId) { b.selected = i; break; }
    if (b.selected == -1 && k > 0) b.selected = 0;  // 0x140753680's pick: INFERRED as the first used pair
}

namespace {

int Held(const Character& c, int32_t id) { return static_cast<int>(std::count(c.heldSpells.begin(), c.heldSpells.end(), id)); }

int Attuned(const Block& b, int32_t id) {
    int n = 0;
    for (const auto& p : b.pairs) n += p.id == id;
    return n;
}

std::string Blocked(const Block& b, int32_t id, const Character& c, const std::function<const Spell*(int32_t)>& spell, bool atBonfire) {
    const Spell* s = spell(id);
    if (!s) return "not a spell";
    if (!atBonfire) return "rest at a bonfire to attune";
    if (Held(c, id) <= Attuned(b, id)) return Held(c, id) ? "every copy is attuned" : "not held";
    if (c.intellect < s->intellect || c.faith < s->faith) return "requirements not met";
    if (UsedPairs(b) >= kPairs) return "no free attunement record";
    if (SlotsUsed(b, spell) + std::max(1, s->slots) > SlotsAvailable(c)) return "not enough slots";
    return "";
}

}  // namespace

Result Attune(const Block& b, int32_t id, const Character& c, const std::function<const Spell*(int32_t)>& spell, bool atBonfire) {
    Result r;
    r.block = b;
    r.why = Blocked(b, id, c, spell, atBonfire);
    if (!r.why.empty()) return r;
    Compact(r.block);
    int at = UsedPairs(r.block);
    r.block.pairs[at] = Pair{id, spell(id)->maxQuantity * 3};
    if (r.block.selected == -1) r.block.selected = at;
    r.ok = true;
    r.why = "attuned " + spell(id)->name;
    return r;
}

Result Remove(const Block& b, int index, bool atBonfire) {
    Result r;
    r.block = b;
    if (!atBonfire) { r.why = "rest at a bonfire to attune"; return r; }
    if (index < 0 || index >= kPairs || b.pairs[index].id == -1) { r.why = "empty slot"; return r; }
    r.block.pairs[index] = Pair{};
    Compact(r.block);
    r.ok = true;
    r.why = "removed";
    return r;
}

std::vector<Row> Rows(const Block& b, const Character& c, const std::function<const Spell*(int32_t)>& spell, bool atBonfire) {
    std::vector<Row> rows;
    std::vector<int32_t> seen;
    for (int32_t id : c.heldSpells) {
        if (std::find(seen.begin(), seen.end(), id) != seen.end()) continue;
        seen.push_back(id);
        const Spell* s = spell(id);
        if (!s) continue;
        Row row;
        row.spell = *s;
        row.attuned = Attuned(b, id) > 0;
        row.blocked = Blocked(b, id, c, spell, atBonfire);
        rows.push_back(row);
    }
    return rows;
}

std::optional<uint64_t> Locate(const Memory& m, uint64_t moduleBase) {
    uint64_t gdm = 0, player = 0, object = 0;
    if (!m.read(kGameDataMan - 0x140000000ull + moduleBase, &gdm, 8) || !gdm) return std::nullopt;
    if (!m.read(gdm + kPlayerOffset, &player, 8) || !player) return std::nullopt;
    if (!m.read(player + kEquipOffset + kAttunePtrOffset, &object, 8) || !object) return std::nullopt;
    return object;
}

std::optional<Block> ReadBlock(const Memory& m, uint64_t object) {
    Block b;
    if (!m.read(object + kPairsOffset, b.pairs, sizeof(b.pairs))) return std::nullopt;
    if (!m.read(object + kSelectedOffset, &b.selected, 4)) return std::nullopt;
    // a sane block: ids -1 or positive, uses >= 0, selection -1..11
    for (const auto& p : b.pairs)
        if ((p.id != -1 && p.id <= 0) || p.uses3 < 0) return std::nullopt;
    if (b.selected < -1 || b.selected >= kPairs) return std::nullopt;
    return b;
}

bool WriteBlock(const Memory& m, uint64_t object, const Block& b, std::string* why) {
    auto Fail = [&](const char* w) { if (why) *why = w; return false; };
    bool gap = false;
    for (const auto& p : b.pairs) {
        if (p.id == -1) gap = true;
        else if (gap) return Fail("pairs not packed");
    }
    if (b.selected < -1 || b.selected >= kPairs) return Fail("selection out of range");
    if (b.selected >= 0 && b.pairs[b.selected].id == -1) return Fail("selection on an empty pair");
    if (b.selected == -1 && UsedPairs(b) > 0) return Fail("spells attuned but none selected");
    if (!m.write(object + kPairsOffset, b.pairs, sizeof(b.pairs))) return Fail("write failed (pairs)");
    if (!m.write(object + kSelectedOffset, &b.selected, 4)) return Fail("write failed (selected)");
    return true;
}

std::optional<uint64_t> LocatePlayer(const Memory& m, uint64_t moduleBase) {
    uint64_t gdm = 0, player = 0;
    if (!m.read(kGameDataMan - 0x140000000ull + moduleBase, &gdm, 8) || !gdm) return std::nullopt;
    if (!m.read(gdm + kPlayerOffset, &player, 8) || !player) return std::nullopt;
    return player;
}

bool ReadStats(const Memory& m, uint64_t player, Character& c) {
    uint32_t atn = 0, in = 0, fth = 0;
    if (!m.read(player + kAtnOffset, &atn, 4) || !m.read(player + kIntOffset, &in, 4) || !m.read(player + kFthOffset, &fth, 4)) return false;
    if (atn < 1 || atn > 99 || in < 1 || in > 99 || fth < 1 || fth > 99) return false;
    c.attunement = static_cast<int>(atn);
    c.intellect = static_cast<int>(in);
    c.faith = static_cast<int>(fth);
    return true;
}

bool ReadHeldSpells(const Memory& m, uint64_t player, std::vector<int32_t>& spells) {
    uint64_t inv = player + kEquipOffset;
    uint32_t count = 0, keyCount = 0;
    uint64_t keyRecords = 0, records = 0;
    if (!m.read(inv + kInvCountOffset, &count, 4) || !m.read(inv + kInvKeyCountOffset, &keyCount, 4) ||
        !m.read(inv + kInvKeyRecordsOffset, &keyRecords, 8) || !m.read(inv + kInvRecordsOffset, &records, 8))
        return false;
    if (count > 4096 || keyCount > count || !records) return false;
    spells.clear();
    for (uint32_t i = 0; i < count; ++i) {
        uint64_t at = (i < keyCount ? keyRecords : records) + 28ull * i;
        uint32_t rec[3];
        if (!(i < keyCount ? keyRecords : records) || !m.read(at, rec, sizeof(rec))) continue;
        if (rec[0] != 0x40000000u || rec[1] < 3000 || rec[1] >= 6000 || rec[2] == 0 || rec[2] > 99) continue;
        for (uint32_t k = 0; k < rec[2]; ++k) spells.push_back(static_cast<int32_t>(rec[1]));
    }
    return true;
}

bool ReadMagicRow(const Memory& m, uint64_t row, int32_t id, Spell& s) {
    int16_t maxQ = 0;
    uint8_t f[3] = {}, school = 0xFF;
    if (!row || !m.read(row + 0x18, &maxQ, 2) || !m.read(row + 0x1D, f, 3)) return false;
    if (m.read(row + 0x22, &school, 1) && school <= 2) s.school = school;
    if (maxQ < 0 || maxQ > 99) return false;
    s.id = id;
    s.maxQuantity = maxQ;
    s.slots = f[0] ? f[0] : 1;
    s.intellect = f[1];
    s.faith = f[2];
    return true;
}

void RestDetector::Update(uint64_t now, uint64_t talkCalls, uint64_t lastRefill) {
    if (talkCalls != lastCalls_) { lastCalls_ = talkCalls; lastChange_ = now; }
    bool talk = lastChange_ && now - lastChange_ < 700;  // the talk menu's methods ran in the last 0.7 s
    if (talk && !talk_) talkSince_ = now;
    talk_ = talk;
    // the refill comes as the player sits, just before the bonfire's talk menu opens
    resting_ = talk_ && lastRefill && lastRefill + 5000 >= talkSince_ && lastRefill <= now;
}

}  // namespace dsrattune
}  // namespace autoboot
