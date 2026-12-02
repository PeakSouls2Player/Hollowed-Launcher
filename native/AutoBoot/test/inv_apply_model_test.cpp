// clang++ -static -std=c++17 -I../src inv_apply_model_test.cpp ../src/inv_apply_model.cpp -o inv_apply_model_test.exe
// The records here are the real ones of the DSR in-game deposit (scratch\bbox\re\analysis\findings.md, 2026-11-18):
// what the game wrote must be what DsrPut writes.
#include "inv_apply_model.h"

#include <cstdio>
#include <cstring>

using namespace autoboot::inv_apply;

static int g_fail = 0;
#define CHECK(c) do { if (!(c)) { std::printf("FAIL line %d: %s\n", __LINE__, #c); g_fail++; } } while (0)

static std::vector<uint8_t> Bytes(const char* hex) {
    std::vector<uint8_t> out;
    unsigned v;
    for (const char* p = hex; *p;) {
        while (*p == ' ') p++;
        if (!*p) break;
        std::sscanf(p, "%2x", &v);
        out.push_back(static_cast<uint8_t>(v));
        p += 2;
    }
    return out;
}

static void SetHeld(DsrHeld& h, int i, const char* hex) {
    auto b = Bytes(hex);
    std::memcpy(h.entries.data() + i * kDsrHeldEntry, b.data(), kDsrHeldEntry);
}
static std::vector<uint8_t> HeldAt(const DsrHeld& h, int i) {
    return std::vector<uint8_t>(h.entries.begin() + i * kDsrHeldEntry, h.entries.begin() + (i + 1) * kDsrHeldEntry);
}
static std::vector<uint8_t> BoxAt(const DsrBox& b, int i) {
    return std::vector<uint8_t>(b.records.begin() + i * kDsrBoxRecord, b.records.begin() + (i + 1) * kDsrBoxRecord);
}

static const char* kEmptyBox = "FF FF FF FF FF FF FF FF 00 00 00 00 FF FF FF FF 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";
static const char* kEmptyHeld = "FF FF FF FF FF FF FF FF 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";

static void Setup(DsrHeld& h, DsrBox& b) {
    h.entries.assign(200 * kDsrHeldEntry, 0);
    for (int i = 0; i < 200; i++) SetHeld(h, i, kEmptyHeld);
    h.split = 64;
    h.nonKey = 79;
    h.key = 7;
    // The records the game changed in Plato's deposit, as they were before.
    SetHeld(h, 68, "00 00 00 10 70 F3 05 00 01 00 00 00 44 40 38 00 01 00 00 00 8F 01 00 00 01 00 00 00");   // Knight Helm 399
    SetHeld(h, 81, "00 00 00 40 24 01 00 00 03 00 00 00 51 C0 02 00 01 00 00 00 00 00 00 00 00 00 00 00");   // Firebomb x3
    SetHeld(h, 134, "00 00 00 00 88 8A 01 00 01 00 00 00 86 C0 44 00 01 00 00 00 C8 00 00 00 00 00 00 00");  // Parrying Dagger
    b.records.assign(2048 * kDsrBoxRecord, 0);
    auto e = Bytes(kEmptyBox);
    for (int i = 0; i < 2048; i++) std::memcpy(b.records.data() + i * kDsrBoxRecord, e.data(), kDsrBoxRecord);
    b.last = 0;
}

int main() {
    DsrHeld h;
    DsrBox b;
    Setup(h, b);
    uint32_t equipped[20];
    for (auto& v : equipped) v = 0xFFFFFFFFu;
    equipped[1] = 211000;  // a Drake Sword in the right hand
    std::vector<int> ht, bt;

    // The game's own deposit, in its order: Firebomb 2 of 3, the Parrying Dagger, the Knight Helm (399).
    CHECK(DsrPut(h, b, equipped, 20, 0x40000000u, 292, 2, ht, bt).empty());
    CHECK(DsrPut(h, b, equipped, 20, 0x00000000u, 101000, 1, ht, bt).empty());
    CHECK(DsrPut(h, b, equipped, 20, 0x10000000u, 390000, 1, ht, bt).empty());
    CHECK(BoxAt(b, 0) == Bytes("24 01 00 40 51 C0 02 00 02 00 01 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00"));
    CHECK(BoxAt(b, 1) == Bytes("88 8A 01 00 86 C0 44 00 01 00 01 00 C8 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00"));
    CHECK(BoxAt(b, 2) == Bytes("70 F3 05 10 44 40 38 00 01 00 01 00 8F 01 00 00 01 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00"));
    CHECK(b.last == 2);
    CHECK(HeldAt(h, 81) == Bytes("00 00 00 40 24 01 00 00 01 00 00 00 51 C0 02 00 01 00 00 00 00 00 00 00 00 00 00 00"));
    CHECK(HeldAt(h, 68) == Bytes("FF FF FF FF FF FF FF FF 00 00 00 00 44 40 38 00 00 00 00 00 8F 01 00 00 01 00 00 00"));
    CHECK(HeldAt(h, 134) == Bytes("FF FF FF FF FF FF FF FF 00 00 00 00 86 C0 44 00 00 00 00 00 C8 00 00 00 00 00 00 00"));
    CHECK(h.nonKey == 77);  // two whole items left the bag (the save's count went 79 -> 76 with the bone used as well)
    CHECK(bt.size() == 3 && bt[0] == 0 && bt[2] == 2);

    // The last Firebomb joins the box stack; the held record is cleared.
    ht.clear(); bt.clear();
    CHECK(DsrPut(h, b, equipped, 20, 0x40000000u, 292, 1, ht, bt).empty());
    CHECK(BoxAt(b, 0)[8] == 3 && b.last == 2);
    CHECK(HeldAt(h, 81)[0] == 0xFF && h.nonKey == 76);

    // Refusals change nothing.
    auto heldBefore = h.entries, boxBefore = b.records;
    SetHeld(h, 90, "00 00 00 00 38 38 03 00 01 00 00 00 10 00 00 00 01 00 00 00 C8 00 00 00 00 00 00 00");  // Drake Sword (equipped)
    heldBefore = h.entries;
    CHECK(!DsrPut(h, b, equipped, 20, 0x00000000u, 211000, 1, ht, bt).empty());
    CHECK(!DsrPut(h, b, equipped, 20, 0x40000000u, 292, 1, ht, bt).empty());     // none left in the bag
    CHECK(!DsrPut(h, b, equipped, 20, 0x00000000u, 101000, 1, ht, bt).empty());  // already in the box
    SetHeld(h, 3, "00 00 00 40 34 08 00 00 01 00 00 00 00 50 FD 00 01 00 00 00 00 00 00 00 00 00 00 00");    // a key item
    heldBefore = h.entries;
    CHECK(!DsrPut(h, b, equipped, 20, 0x40000000u, 2100, 1, ht, bt).empty());
    CHECK(h.entries == heldBefore && b.records == boxBefore);

    // Taking out: the dagger comes back with its order and durability, into the first free bag record past the keys.
    ht.clear(); bt.clear();
    CHECK(DsrTake(h, b, 0x00000000u, 101000, 1, ht, bt).empty());
    CHECK(ht.size() == 1 && ht[0] == 64);
    CHECK(HeldAt(h, 64) == Bytes("00 00 00 00 88 8A 01 00 01 00 00 00 86 C0 44 00 01 00 00 00 C8 00 00 00 00 00 00 00"));
    CHECK(BoxAt(b, 1) == Bytes(kEmptyBox));
    CHECK(h.nonKey == 77);
    // Two Firebombs out of three: a new bag stack, the box keeps one.
    ht.clear(); bt.clear();
    CHECK(DsrTake(h, b, 0x40000000u, 292, 2, ht, bt).empty());
    CHECK(BoxAt(b, 0)[8] == 1);
    CHECK(HeldAt(h, 65)[8] == 2 && HeldAt(h, 65)[0x10] == 1);
    // ...and the last one joins that stack.
    CHECK(DsrTake(h, b, 0x40000000u, 292, 1, ht, bt).empty());
    CHECK(HeldAt(h, 65)[8] == 3 && BoxAt(b, 0) == Bytes(kEmptyBox));
    CHECK(!DsrTake(h, b, 0x40000000u, 292, 1, ht, bt).empty());   // the box has none left
    CHECK(!DsrTake(h, b, 0x10000000u, 390000, 2, ht, bt).empty()); // armour moves one at a time

    std::printf(g_fail ? "%d FAILED\n" : "inv_apply_model: all passed\n", g_fail);
    return g_fail ? 1 : 0;
}
