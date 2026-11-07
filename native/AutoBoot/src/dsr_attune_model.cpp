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

}  // namespace dsrattune
}  // namespace autoboot
