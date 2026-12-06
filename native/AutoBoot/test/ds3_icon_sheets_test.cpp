// [ds3_icons] (src/ds3_icon_sheets.h): offline checks, no game needed.
//  1. StockSpec() (the model of DS3's MakeIconSpec) on known ids: sheets, frames, 160 px and 26 px cells, no icon
//     outside 0-9999.
//  2. MapExtended(): the reserved range 20000-22339 fills rows 12-24 of the 15 host sheets in order; every rect is a
//     whole cell at y >= 1920 inside 2048 x 4096; frames are the clip frames of the 15 stock 160 px sheets; ids outside
//     the range are left to the game; no reserved id has a stock icon.
//  3. The REAL MakeIconSpec bytes of DarkSoulsIII.exe 1.15.2 (0x140A45CB0, 0x14E bytes, copied from the installed exe)
//     run in an executable page with the layout statics at the same rip-relative distance (0x3B79300): its output equals
//     StockSpec() for every id -1 .. 10000 and a few far ones.
//  4. InstallAt() on that copy: refuses (and does not hook) when a pattern byte or a layout static differs; then hooks;
//     afterwards reserved ids give the extension cells and every other id still gives the game's own spec (the MinHook
//     trampoline runs the relocated original).
//  5. stock_spec: the real bytes never store +0x14 / +0x34; RewriteStock takes exactly ids 0-7999 with the model's values and
//     zero padding; hooked, cats 0-7 specs come back zero-padded, cats 8-9 and stock_spec = 0 keep the game's spec.
// Build (from native/AutoBoot), llvm-mingw or MinGW-w64:
//   x86_64-w64-mingw32-g++ -std=c++17 -O2 -static -Isrc -Ivendor/minhook/include -o ds3_icon_sheets_test.exe
//     test/ds3_icon_sheets_test.cpp src/ds3_icon_sheets.cpp src/memory.cpp vendor/minhook/src/buffer.c
//     vendor/minhook/src/hook.c vendor/minhook/src/trampoline.c vendor/minhook/src/hde/hde64.c
#include <windows.h>

#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <set>
#include <string>

#include "ds3_icon_sheets.h"
#include "memory.h"

namespace autoboot {
void Log(const char* fmt, ...) {
    va_list a;
    va_start(a, fmt);
    std::printf("  log: ");
    std::vprintf(fmt, a);
    std::printf("\n");
    va_end(a);
}
std::wstring SiblingPath(const wchar_t* f) { return f; }
}  // namespace autoboot

using namespace autoboot;
using namespace autoboot::ds3_icon_sheets;

static int g_fail = 0, g_pass = 0;
#define CHECK(c) do { if (c) ++g_pass; else { ++g_fail; std::printf("FAIL line %d: %s\n", __LINE__, #c); } } while (0)

static bool SameRect(const IconSpec& s, int f, int x0, int y0, int x1, int y1) {
    return s.frame == f && s.x0 == x0 && s.y0 == y0 && s.x1 == x1 && s.y1 == y1;
}
static bool Zero(const IconSpec& s) {
    static const IconSpec z{};
    return std::memcmp(&s, &z, sizeof(s)) == 0;
}
// The fields MakeIconSpec writes (it leaves +0x14 alone).
static bool SameWritten(const IconSpec& a, const IconSpec& b) {
    return a.frame == b.frame && a.x0 == b.x0 && a.y0 == b.y0 && a.x1 == b.x1 && a.y1 == b.y1 && a.q18 == b.q18 &&
           a.q20 == b.q20 && a.q28 == b.q28 && a.d30 == b.d30;
}

// DarkSoulsIII.exe 1.15.2, 0x140A45CB0 .. 0x140A45DFE (MakeIconSpec), copied from the installed exe.
static const uint8_t kRealMake[] = {
    0x40, 0x57, 0x44, 0x8B, 0xCA, 0x48, 0x8B, 0xF9, 0x85, 0xD2, 0x0F, 0x88, 0x1E, 0x01, 0x00, 0x00,
    0xB8, 0xD3, 0x4D, 0x62, 0x10, 0x48, 0x89, 0x5C, 0x24, 0x10, 0x48, 0x89, 0x74, 0x24, 0x18, 0x41,
    0xF7, 0xE9, 0x8B, 0xF2, 0xC1, 0xFE, 0x06, 0x8B, 0xC6, 0xC1, 0xE8, 0x1F, 0x03, 0xF0, 0x0F, 0x88,
    0xD0, 0x00, 0x00, 0x00, 0x83, 0xFE, 0x07, 0x0F, 0x8E, 0x92, 0x00, 0x00, 0x00, 0x83, 0xFE, 0x09,
    0x0F, 0x8F, 0xBE, 0x00, 0x00, 0x00, 0x44, 0x8B, 0x05, 0xBF, 0x92, 0xB7, 0x03, 0x8B, 0xC6, 0x41,
    0x8B, 0xC8, 0x69, 0xC0, 0xE8, 0x03, 0x00, 0x00, 0x44, 0x2B, 0xC8, 0x41, 0x8B, 0xC1, 0x44, 0x0F,
    0xBF, 0x0D, 0xA2, 0x92, 0xB7, 0x03, 0x41, 0x0F, 0xAF, 0xC8, 0x99, 0xF7, 0xF9, 0x0F, 0xBF, 0x0D,
    0x96, 0x92, 0xB7, 0x03, 0x8B, 0xD8, 0x8B, 0xC2, 0x44, 0x8B, 0xD1, 0x45, 0x8B, 0xD9, 0x99, 0x41,
    0xF7, 0xF8, 0x44, 0x0F, 0xAF, 0xD0, 0x44, 0x0F, 0xAF, 0xDA, 0x8D, 0x04, 0xB6, 0x48, 0x8B, 0x74,
    0x24, 0x18, 0x44, 0x89, 0x5F, 0x04, 0x44, 0x89, 0x57, 0x08, 0x45, 0x8D, 0x04, 0x0A, 0x8D, 0x0C,
    0x45, 0x01, 0x00, 0x00, 0x00, 0x43, 0x8D, 0x14, 0x0B, 0x89, 0x57, 0x0C, 0x44, 0x89, 0x47, 0x10,
    0x03, 0xCB, 0x48, 0x8B, 0x5C, 0x24, 0x10, 0x33, 0xC0, 0x89, 0x0F, 0x48, 0x89, 0x47, 0x18, 0x48,
    0x89, 0x47, 0x20, 0x48, 0x89, 0x47, 0x28, 0x89, 0x47, 0x30, 0x48, 0x8B, 0xC7, 0x5F, 0xC3, 0x44,
    0x8B, 0x05, 0x2E, 0x92, 0xB7, 0x03, 0x8B, 0xC6, 0x41, 0x8B, 0xC8, 0x69, 0xC0, 0xE8, 0x03, 0x00,
    0x00, 0x44, 0x2B, 0xC8, 0x41, 0x8B, 0xC1, 0x44, 0x0F, 0xBF, 0x0D, 0x11, 0x92, 0xB7, 0x03, 0x41,
    0x0F, 0xAF, 0xC8, 0x99, 0xF7, 0xF9, 0x0F, 0xBF, 0x0D, 0x05, 0x92, 0xB7, 0x03, 0x8B, 0xD8, 0xE9,
    0x72, 0xFF, 0xFF, 0xFF, 0x48, 0x8B, 0x5C, 0x24, 0x10, 0x48, 0x8B, 0x74, 0x24, 0x18, 0x33, 0xC0,
    0x48, 0x89, 0x01, 0x48, 0x89, 0x41, 0x08, 0x89, 0x41, 0x10, 0x48, 0x89, 0x41, 0x18, 0x48, 0x89,
    0x41, 0x20, 0x48, 0x89, 0x41, 0x28, 0x89, 0x41, 0x30, 0x48, 0x8B, 0xC7, 0x5F, 0xC3, 0x33, 0xC0,
    0x48, 0x89, 0x01, 0x48, 0x89, 0x41, 0x08, 0x89, 0x41, 0x10, 0x48, 0x89, 0x41, 0x18, 0x48, 0x89,
    0x41, 0x20, 0x48, 0x89, 0x41, 0x28, 0x89, 0x41, 0x30, 0x48, 0x8B, 0xC1, 0x5F, 0xC3,
};
// The statics at 0x1445BEFB0: cellW 160, cellH 160 (int16), cols 12, then cats 8-9: 26, 26, 78.
static const uint8_t kRealStatics[] = {0xA0, 0x00, 0xA0, 0x00, 0x0C, 0x00, 0x00, 0x00, 0x1A, 0x00, 0x1A, 0x00, 0x4E, 0x00, 0x00, 0x00};
constexpr size_t kStaticsDistance = 0x1445BEFB0 - 0x140A45CB0;  // 0x3B79300

using MakeFn = IconSpec* (*)(IconSpec*, int32_t);

static IconSpec Call(MakeFn f, int id) {
    IconSpec s;
    std::memset(&s, 0xCD, sizeof(s));
    f(&s, id);
    return s;
}

int main() {
    // 1. the stock model
    IconSpec s{};
    CHECK(StockSpec(0, s) && SameRect(s, 1, 0, 0, 160, 160));
    CHECK(StockSpec(143, s) && SameRect(s, 1, 1760, 1760, 1920, 1920));
    CHECK(StockSpec(144, s) && SameRect(s, 2, 0, 0, 160, 160));
    CHECK(StockSpec(1000, s) && SameRect(s, 11, 0, 0, 160, 160));
    CHECK(StockSpec(3575, s) && SameRect(s, 34, 1760, 1760, 1920, 1920));   // 03003, last cell
    CHECK(StockSpec(3576, s) && SameRect(s, 35, 0, 0, 160, 160));           // 03004: no clip child, draws nothing
    CHECK(StockSpec(8074, s) && SameRect(s, 81, 1924, 0, 1950, 26));        // the 26 px strip
    CHECK(!StockSpec(-1, s) && Zero(s));
    CHECK(!StockSpec(10000, s) && Zero(s));
    CHECK(!StockSpec(20000, s) && Zero(s));

    // 2. the reserved range
    std::set<int> stockFrames = {1, 2, 11, 12, 13, 21, 31, 32, 33, 34, 41, 42, 51, 61, 71};  // the 15 160 px sheets
    CHECK(kRangeCount == 2340 && kRangeLast == 22339);
    CHECK(!MapExtended(kRangeFirst - 1, s) && !MapExtended(kRangeLast + 1, s) && !MapExtended(0, s) && !MapExtended(1000, s));
    CHECK(MapExtended(20000, s) && SameRect(s, 1, 0, 1920, 160, 2080));
    CHECK(MapExtended(20011, s) && SameRect(s, 1, 1760, 1920, 1920, 2080));
    CHECK(MapExtended(20155, s) && SameRect(s, 1, 1760, 3840, 1920, 4000));
    CHECK(MapExtended(20156, s) && SameRect(s, 2, 0, 1920, 160, 2080));     // 00001
    CHECK(MapExtended(20000 + 2 * 156, s) && SameRect(s, 11, 0, 1920, 160, 2080));  // 01000
    CHECK(MapExtended(22339, s) && SameRect(s, 71, 1760, 3840, 1920, 4000));      // 07000, last
    bool allGood = true;
    std::set<long long> cells;
    for (int id = kRangeFirst; id <= kRangeLast; ++id) {
        IconSpec e{}, st{};
        ExtCell c{};
        bool ok = MapExtended(id, e) && LocateExtended(id, c) && stockFrames.count(e.frame) && e.frame == FrameOfKey(c.key) &&
                  e.x1 - e.x0 == 160 && e.y1 - e.y0 == 160 && e.x0 % 160 == 0 && e.y0 % 160 == 0 && e.x1 <= 1920 &&
                  e.y0 >= 1920 && e.y1 <= 4096 && c.row >= 12 && c.row <= 24 && !StockSpec(id, st) && e.q18 == 0 &&
                  e.q20 == 0 && e.q28 == 0 && e.d30 == 0;
        cells.insert(static_cast<long long>(e.frame) * 1000000 + e.y0 * 1000 + e.x0);
        if (!ok) { allGood = false; std::printf("  id %d bad\n", id); break; }
    }
    CHECK(allGood);
    CHECK(cells.size() == static_cast<size_t>(kRangeCount));  // no two ids share a cell
    for (int i = 0; i < kHostCount; ++i) CHECK(stockFrames.count(FrameOfKey(kHostKeys[i])) == 1);

    // 3. the real bytes, run in place
    const size_t codeOff = 0x10000 + 0xCB0;
    uint8_t* region = static_cast<uint8_t*>(VirtualAlloc(nullptr, codeOff + kStaticsDistance + 0x2000, MEM_RESERVE, PAGE_NOACCESS));
    CHECK(region != nullptr);
    if (!region) return 1;
    uint8_t* code = region + codeOff;
    uint8_t* statics = code + kStaticsDistance;
    CHECK(VirtualAlloc(code - 0xCB0, 0x1000, MEM_COMMIT, PAGE_EXECUTE_READWRITE) != nullptr);
    CHECK(VirtualAlloc(reinterpret_cast<uint8_t*>(reinterpret_cast<uintptr_t>(statics) & ~uintptr_t(0xFFF)), 0x1000, MEM_COMMIT, PAGE_READWRITE) != nullptr);
    std::memset(code, 0xCC, 0x300);
    std::memcpy(code, kRealMake, sizeof(kRealMake));
    std::memcpy(statics, kRealStatics, sizeof(kRealStatics));
    FlushInstructionCache(GetCurrentProcess(), code, sizeof(kRealMake));
    auto make = reinterpret_cast<MakeFn>(code);

    // the pattern matches the real bytes exactly once, and the branch pattern at the jle target
    {
        ModuleImage img{region + 0x10000, 0x1000};
        CHECK(FindAll(img, ParsePattern(kMakeIconSpec), 4).size() == 1);
        uint8_t* branch = ResolveRelative(code, kJleRelOffset, kJleRelOffset + 4);
        CHECK(branch == code + 0xCF);  // 0x140A45D7F
        auto bp = ParsePattern(kSmallBranch);
        bool m = branch != nullptr;
        for (size_t i = 0; m && i < bp.size(); ++i) m = bp[i].wildcard || bp[i].value == branch[i];
        CHECK(m);
    }

    int mismatches = 0;
    for (int id = -1; id <= 10000 && mismatches < 5; ++id) {
        IconSpec model{};
        bool has = StockSpec(id, model);
        IconSpec real = Call(make, id);
        if (!SameWritten(real, model) || (!has && real.frame != 0)) {
            ++mismatches;
            std::printf("  stock id %d: real frame %d rect %d,%d-%d,%d, model frame %d rect %d,%d-%d,%d\n", id, real.frame, real.x0,
                        real.y0, real.x1, real.y1, model.frame, model.x0, model.y0, model.x1, model.y1);
        }
    }
    CHECK(mismatches == 0);
    for (int id : {12345, 20000, 22339, 65535, -1000}) CHECK(SameWritten(Call(make, id), IconSpec{}));
    // the game's own function never stores +0x14 / +0x34: the caller's bytes (here 0xCD) stay (stock_spec, header)
    for (int id : {0, 7, 1001, 3521, 8074}) {
        IconSpec r = Call(make, id);
        CHECK(static_cast<uint32_t>(r.pad14) == 0xCDCDCDCDu && static_cast<uint32_t>(r.pad34) == 0xCDCDCDCDu);
    }
    // RewriteStock: exactly the cats 0-7 ids, the model's values, +0x14 / +0x34 zero; anything else is left alone
    {
        int bad = 0;
        for (int id = -1; id <= 10000; ++id) {
            IconSpec game = Call(make, id), s;
            std::memset(&s, 0xEE, sizeof(s));
            bool rw = RewriteStock(id, game, s);
            IconSpec model{};
            StockSpec(id, model);
            bool want = id >= 0 && id < 8000;
            if (rw != want || (rw && std::memcmp(&s, &model, sizeof(s)) != 0) || (rw && (s.pad14 != 0 || s.pad34 != 0))) ++bad;
        }
        CHECK(bad == 0);
        IconSpec game = Call(make, 7), s{};
        game.q18 = 0x1234;   // a spec that is not the model's (e.g. a knowledge picture): not rewritten
        CHECK(!RewriteStock(7, game, s));
    }

    // 4. InstallAt: fail-safe refusals first (nothing may be hooked by them)
    code[0x20] ^= 0xFF;  // a pattern byte (the idiv by 1000)
    CHECK(!InstallAt(code));
    code[0x20] ^= 0xFF;
    statics[4] = 13;     // 13 columns: a different layout
    CHECK(!InstallAt(code));
    statics[4] = 12;
    statics[0] = 0x80;   // 128 px cells
    CHECK(!InstallAt(code));
    statics[0] = 0xA0;
    CHECK(code[0] == 0x40 && code[1] == 0x57);  // untouched: no hook was placed
    CHECK(SameRect(Call(make, 20000), 0, 0, 0, 0, 0));

    // then the real install
    CHECK(InstallAt(code));
    CHECK(code[0] == 0xE9);    // MinHook's jump
    CHECK(InstallAt(code));    // a second call is a no-op
    CHECK(SameRect(Call(make, 20000), 1, 0, 1920, 160, 2080));
    CHECK(SameRect(Call(make, 22339), 71, 1760, 3840, 1920, 4000));
    IconSpec ext = Call(make, 21000);
    IconSpec want{};
    MapExtended(21000, want);
    CHECK(std::memcmp(&ext, &want, sizeof(ext)) == 0);
    mismatches = 0;
    for (int id = -1; id <= 10000 && mismatches < 5; ++id) {
        IconSpec model{};
        StockSpec(id, model);
        if (!SameWritten(Call(make, id), model)) ++mismatches;
    }
    CHECK(mismatches == 0);   // every stock id still goes through the game's own code
    for (int id : {12345, 19999, 22340, 65535}) CHECK(SameWritten(Call(make, id), IconSpec{}));
    // stock_spec on (the default): cats 0-7 specs come back with +0x14 / +0x34 = 0 and the game's values; cats 8-9 and
    // ids without an icon are the game's (caller's 0xCD kept); stock_spec off: the game's spec untouched
    for (int id : {0, 7, 143, 1001, 2011, 3521, 7999}) {
        IconSpec r = Call(make, id), model{};
        StockSpec(id, model);
        CHECK(std::memcmp(&r, &model, sizeof(r)) == 0 && r.pad14 == 0 && r.pad34 == 0);
    }
    for (int id : {8000, 8074, 9001}) CHECK(static_cast<uint32_t>(Call(make, id).pad14) == 0xCDCDCDCDu);
    SetStockSpec(false);
    for (int id : {0, 7, 3521}) {
        IconSpec r = Call(make, id), model{};
        StockSpec(id, model);
        CHECK(SameWritten(r, model) && static_cast<uint32_t>(r.pad14) == 0xCDCDCDCDu);
    }
    CHECK(SameRect(Call(make, 20000), 1, 0, 1920, 160, 2080));   // extension cells unchanged by the switch
    SetStockSpec(true);

    std::printf("ds3_icon_sheets_test: %d passed, %d failed\n", g_pass, g_fail);
    return g_fail ? 1 : 0;
}
