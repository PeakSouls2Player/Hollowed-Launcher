// Offline checks of the [trace] attune unit's model (src/attunetrace_model.h): finding a PARAM's row table and rows in a
// memory image, finding goods inventory records, and the static address mapping. No game.
// Build (llvm-mingw): x86_64-w64-mingw32-g++ -std=c++17 -static -O2 -Isrc test/attunetrace_test.cpp src/attunetrace_model.cpp -o att.exe
#include <cstdio>
#include <cstring>
#include <vector>

#include "attunetrace_model.h"

using namespace autoboot::attunetrace;

static int g_fail = 0, g_pass = 0;
#define CHECK(c) do { if (c) ++g_pass; else { ++g_fail; std::printf("FAIL line %d: %s\n", __LINE__, #c); } } while (0)

template <class T> static void Put(std::vector<uint8_t>& b, size_t at, T v) { std::memcpy(b.data() + at, &v, sizeof(T)); }

// A DSR-style (64-bit) PARAM: type at 0xC, table at 0x40, 0x18 per entry { id, pad, u64 data, u64 name }, rows of 0x40 bytes.
static std::vector<uint8_t> Param64(const std::vector<uint32_t>& ids) {
    size_t rows = ids.size(), dataStart = 0x40 + 0x18 * rows;
    std::vector<uint8_t> b(dataStart + 0x40 * rows + 64, 0);
    std::memcpy(b.data() + 0xC, "MAGIC_PARAM_ST", 15);
    for (size_t i = 0; i < rows; ++i) {
        Put<uint32_t>(b, 0x40 + 0x18 * i, ids[i]);
        Put<uint64_t>(b, 0x40 + 0x18 * i + 8, dataStart + 0x40 * i);
        Put<uint64_t>(b, 0x40 + 0x18 * i + 16, 0);
        Put<uint32_t>(b, dataStart + 0x40 * i, 0xA000 + static_cast<uint32_t>(i));  // first field of the row
    }
    return b;
}

// The 32-bit layout: table at 0x30, 0xC per entry { id, data, name }.
static std::vector<uint8_t> Param32(const std::vector<uint32_t>& ids) {
    size_t rows = ids.size(), dataStart = 0x30 + 0xC * rows;
    std::vector<uint8_t> b(dataStart + 0x20 * rows + 64, 0);
    std::memcpy(b.data() + 0xC, "MAGIC_PARAM_ST", 15);
    for (size_t i = 0; i < rows; ++i) {
        Put<uint32_t>(b, 0x30 + 0xC * i, ids[i]);
        Put<uint32_t>(b, 0x30 + 0xC * i + 4, static_cast<uint32_t>(dataStart + 0x20 * i));
    }
    return b;
}

int main() {
    std::vector<uint32_t> ids = {3000, 3005, 3010, 3020, 3030, 3040, 3050, 3060, 3070, 3100, 3990, 4000, 5000};
    {
        auto b = Param64(ids);
        auto l = DetectLayout(b.data(), b.size());
        CHECK(l.has_value());
        CHECK(l && l->stride == 0x18 && l->tableOffset == 0x40 && l->data64);
        int r3005 = l ? FindRow(b.data(), b.size(), *l, 3005) : -2;
        CHECK(r3005 == 1);
        CHECK(l && FindRow(b.data(), b.size(), *l, 3990) == 10);
        CHECK(l && FindRow(b.data(), b.size(), *l, 3001) == -1);
        uint64_t d = l ? DataOffset(b.data(), b.size(), *l, r3005) : 0;
        uint32_t first = 0;
        if (d && d + 4 <= b.size()) std::memcpy(&first, b.data() + d, 4);
        CHECK(first == 0xA001);
        CHECK(l && DataOffset(b.data(), b.size(), *l, -1) == 0);
    }
    {
        auto b = Param32(ids);
        auto l = DetectLayout(b.data(), b.size());
        CHECK(l.has_value());
        CHECK(l && l->stride == 0xC && l->tableOffset == 0x30 && !l->data64);
        CHECK(l && FindRow(b.data(), b.size(), *l, 5000) == 12);
    }
    {
        std::vector<uint8_t> junk(4096, 0x11);
        CHECK(!DetectLayout(junk.data(), junk.size()).has_value());
        CHECK(!DetectLayout(junk.data(), 0x20).has_value());
    }
    {
        // two goods records of 3005 (inventory and a save copy), one weapon record with id 3005, one with exists = 0
        std::vector<uint8_t> b(28 * 8, 0);
        auto Rec = [&](size_t i, uint32_t type, uint32_t id, uint32_t qty, uint32_t exists) {
            Put<uint32_t>(b, 28 * i, type); Put<uint32_t>(b, 28 * i + 4, id); Put<uint32_t>(b, 28 * i + 8, qty);
            Put<uint32_t>(b, 28 * i + 12, static_cast<uint32_t>(i)); Put<uint32_t>(b, 28 * i + 16, exists);
        };
        Rec(1, 0x40000000, 3005, 1, 1);
        Rec(3, 0x00000000, 3005, 1, 1);
        Rec(4, 0x40000000, 3005, 1, 0);
        Rec(6, 0x40000000, 3005, 1, 1);
        Rec(7, 0x40000000, 3000, 1, 1);
        auto f = FindGoodsRecords(b.data(), b.size(), 3005);
        CHECK(f.size() == 2);
        CHECK(f.size() == 2 && f[0] == 28 && f[1] == 28 * 6);
        CHECK(FindGoodsRecords(b.data(), b.size(), 3000).size() == 1);
        CHECK(FindGoodsRecords(b.data(), b.size(), 3990).empty());
    }
    CHECK(StaticAddress(0x7FF600001234ull, 0x7FF600000000ull, 0x2000000) == 0x140001234ull);
    CHECK(StaticAddress(0x1234, 0x7FF600000000ull, 0x2000000) == 0);
    std::printf("attunetrace_test: %d passed, %d failed\n", g_pass, g_fail);
    return g_fail ? 1 : 0;
}
