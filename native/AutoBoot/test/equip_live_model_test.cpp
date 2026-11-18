// g++ -std=c++17 -I../src equip_live_model_test.cpp ../src/equip_live_model.cpp -o /tmp/equip_live_model_test && /tmp/equip_live_model_test
#include "equip_live_model.h"

#include <cstdio>
#include <cstring>

using namespace autoboot::equip_live;

static int g_fail = 0;
#define CHECK(c) do { if (!(c)) { std::printf("FAIL line %d: %s\n", __LINE__, #c); g_fail++; } } while (0)

static void Put(std::vector<uint8_t>& b, size_t at, const uint32_t* ids, int n) { std::memcpy(b.data() + at, ids, n * 4u); }

int main() {
    DsrInventory inv;
    inv.insert(DsrKey(0x00000000, 801000));   // a weapon
    inv.insert(DsrKey(0x00000000, 1400000));  // a shield
    inv.insert(DsrKey(0x10000000, 290000));   // armour pieces
    inv.insert(DsrKey(0x10000000, 291000));
    inv.insert(DsrKey(0x10000000, 293000));
    inv.insert(DsrKey(0x20000000, 100));      // a ring
    inv.insert(DsrKey(0x40000000, 201));      // Estus

    // L1 shield, R1 weapon, L2/R2 fists, no ammo, head chest, naked hands, legs, hair, ring 1, none, Estus, 4 empty
    uint32_t real[kDsrSlots] = {1400000, 801000, 900000, 900000, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF,
                                290000, 291000, 902000, 293000, 3200, 100, 0xFFFFFFFF, 201,
                                0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF};
    CHECK(DsrScore(real, inv) == 7);

    uint32_t wrongPiece[kDsrSlots];
    std::memcpy(wrongPiece, real, sizeof real);
    wrongPiece[10] = 901000;  // the chest's naked id in the hands slot
    CHECK(DsrScore(wrongPiece, inv) == -1);

    uint32_t notHeld[kDsrSlots];
    std::memcpy(notHeld, real, sizeof real);
    notHeld[1] = 802000;  // a weapon the player does not hold
    CHECK(DsrScore(notHeld, inv) == -1);

    // In a block of player data: the array is found where it is, not at a shifted copy of part of it.
    std::vector<uint8_t> pgd(0x1000, 0);
    for (size_t i = 0; i < pgd.size(); i += 4) { uint32_t junk = 0x3F800000u + static_cast<uint32_t>(i); std::memcpy(pgd.data() + i, &junk, 4); }
    Put(pgd, 0x2B8, real, kDsrSlots);
    size_t at = 0;
    int score = 0;
    std::vector<size_t> all;
    CHECK(FindDsr(pgd, 0x100, 0xF00, inv, at, score, &all));
    CHECK(at == 0x2B8);
    CHECK(score == 7);
    CHECK(all.size() == 1);

    // A naked, fist-fighting character with nothing else still has a findable array (all bare ids in their places).
    DsrInventory empty;
    uint32_t naked[kDsrSlots] = {900000, 900000, 900000, 900000, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF,
                                 900000, 901000, 902000, 903000, 3200, 0xFFFFFFFF, 0xFFFFFFFF,
                                 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF};
    CHECK(DsrScore(naked, empty) == 0);

    CHECK(Csv(real, 3) == "1400000,801000,900000");
    std::printf(g_fail ? "%d FAILED\n" : "equip_live_model_test: all passed\n", g_fail);
    return g_fail ? 1 : 0;
}
