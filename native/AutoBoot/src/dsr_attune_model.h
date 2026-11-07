#pragma once
// dsr_attune_model: DSR's live attunement block and the rules for changing it, without the game (unit-tested in
// test/dsr_attune_model_test.cpp). For the planned overlay "Attune" page, which lets the player attune held spells,
// GearPort ports included: DSR's own bonfire Attune Magic menu lists only vanilla spells (DSCollection
// docs/research/dsr-attunement.md, kit boots p11-p17).
//
// The game's object (DSR 1.03.1, disassembly of a copy of the exe, 2026-11-07; OBSERVED unless noted):
//   [0x141C8A530] (GameDataMan, INFERRED name) -> +0x10 (PlayerGameData, INFERRED) -> +0x280 -> [+0x198] = the object;
//   12 pairs { s32 spell id, s32 uses * 3 } at object + 0x18, empty = (-1, 0); s32 selected pair at object + 0x78.
//   Same shape as the save (character entry +0xE364 / +0xE3C4).
//   0x14075318F refill (resting): uses*3 = Magic.maxQuantity (row +0x18, s16) * 3 for every pair;
//   0x140753210 ClearSlot(obj, i), 0x140753260 RemoveSpell(obj, id): pair = (-1, 0), then Compact;
//   0x1407534A0 Compact: pairs packed to the front in order; the selected pair follows its spell id; when that spell is
//   gone, 0x140753680 picks another (modelled here as the first used pair; INFERRED).
#include <cstdint>
#include <functional>
#include <optional>
#include <string>
#include <vector>

namespace autoboot {
namespace dsrattune {

constexpr int kPairs = 12;
constexpr uint64_t kGameDataMan = 0x141C8A530ull;  // static address in 1.03.1 (image base 0x140000000)
constexpr uint64_t kPlayerOffset = 0x10, kEquipOffset = 0x280, kAttunePtrOffset = 0x198;
constexpr uint64_t kPairsOffset = 0x18, kSelectedOffset = 0x78;

struct Pair {
    int32_t id = -1;
    int32_t uses3 = 0;  // remaining uses * 3
};

struct Block {
    Pair pairs[kPairs];
    int32_t selected = -1;
};

// What the page needs to know about a spell (from the game's Magic row and texts, or GearPort's tables).
struct Spell {
    int32_t id = 0;
    std::string name;
    int slots = 1;          // Magic.slotLength
    int maxQuantity = 1;    // Magic.maxQuantity (uses per attunement)
    int intellect = 0, faith = 0;
};

// The character as the page sees it.
struct Character {
    int attunement = 10, intellect = 10, faith = 10;
    int extraSlots = 0;                 // rings (White Seance / Darkmoon Seance: +1 each; INFERRED, not read here)
    std::vector<int32_t> heldSpells;    // goods ids of the spells in the inventory (one entry per copy held)
};

// DS1's attunement slots for an Attunement value (10 at 50+; ATN 52 -> 10 OBSERVED in kit boot p11).
int SlotsForAttunement(int atn);

int SlotsAvailable(const Character& c);
int SlotsUsed(const Block& b, const std::function<const Spell*(int32_t)>& spell);
int UsedPairs(const Block& b);

// The game's Compact (0x1407534A0).
void Compact(Block& b);

struct Result {
    bool ok = false;
    std::string why;   // refusal reason, or what was done
    Block block;       // the new block (only meaningful when ok)
};

// Attune `id` into the next free pair, as the game's menu would: refused unless the player is at a bonfire, holds more
// copies of the spell than are attuned, meets its stat requirements, and has the free slots; the pair gets full uses
// (maxQuantity * 3); the selection moves to it when nothing was selected.
Result Attune(const Block& b, int32_t id, const Character& c, const std::function<const Spell*(int32_t)>& spell, bool atBonfire);

// Remove pair `index` (the game's ClearSlot + Compact); refused unless at a bonfire.
Result Remove(const Block& b, int index, bool atBonfire);

// The page's rows: every held spell (each copy once), with whether it is attuned, its slots, and why it cannot be
// attuned now ("" when it can).
struct Row {
    Spell spell;
    bool attuned = false;
    std::string blocked;
};
std::vector<Row> Rows(const Block& b, const Character& c, const std::function<const Spell*(int32_t)>& spell, bool atBonfire);

// Memory access for the live block (the overlay passes the game's own process memory; tests pass a fake).
struct Memory {
    std::function<bool(uint64_t, void*, size_t)> read;
    std::function<bool(uint64_t, const void*, size_t)> write;
};

// The object's address from the pointer chain (module base relocates kGameDataMan), or nullopt when a link is null.
std::optional<uint64_t> Locate(const Memory& m, uint64_t moduleBase);
std::optional<Block> ReadBlock(const Memory& m, uint64_t object);
// Writes the 12 pairs, then the selected index. Refuses a block whose pairs are not packed or whose selection points at
// an empty pair (the game never leaves either), so a bad plan never reaches the game.
bool WriteBlock(const Memory& m, uint64_t object, const Block& b, std::string* why = nullptr);

}  // namespace dsrattune
}  // namespace autoboot
