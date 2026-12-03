// [ds3_category_hook] (src/ds3_category_hook.h): offline checks, no game needed.
//  1. ParseMap: good items kept, bad ones skipped.
//  2. Pick: only a mapped family (any infusion / level id) and only a local id the category has get the override;
//     every other weapon, local id and an empty map return the game's result unchanged.
//  3. With a DarkSoulsIII.exe path argument (read only): the ResolveAnim pattern matches exactly once in the file, the
//     vtable +0x300 call and the table-check call sit at the expected offsets.
// Build (from native/AutoBoot), llvm-mingw:
//   clang++ -std=c++17 -O2 -static -Isrc -Ivendor/minhook/include -o ds3_category_hook_test.exe
//     test/ds3_category_hook_test.cpp src/ds3_category_hook.cpp src/memory.cpp vendor/minhook/src/buffer.c
//     vendor/minhook/src/hook.c vendor/minhook/src/trampoline.c vendor/minhook/src/hde/hde64.c
//   ds3_category_hook_test.exe "...\DARK SOULS III\Game\DarkSoulsIII.exe"   (2026-12-03: all passed, 1 hit at 0x88af20)
#include <windows.h>

#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <iterator>
#include <string>
#include <vector>

#include "ds3_category_hook.h"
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
using namespace autoboot::ds3_category_hook;

static int g_fail = 0;
#define CHECK(c)                                                         \
    do {                                                                 \
        if (!(c)) { std::printf("FAIL line %d: %s\n", __LINE__, #c); ++g_fail; } \
    } while (0)

int main(int argc, char** argv) {
    auto m = ParseMap("60540000:298,42160000:299, 42180000:317,bad,1234:5,60000000:0");
    CHECK(m.size() == 3);
    CHECK(m[0].family == 60540000 && m[0].category == 298);
    CHECK(m[2].family == 42180000 && m[2].category == 317);

    // lantern two-handed R1 / R2: the game gave the first-child fallback category
    CHECK(Pick(m, 60540000, 49034000, 20034000) == 298034000);
    CHECK(Pick(m, 60541500, 49034320, 36034320) == 298034320);   // infusion row
    CHECK(Pick(m, 60540000, 49030000, 298030000) == 298030000);  // already right
    CHECK(Pick(m, 60540000, 49019030, 19030) == 19030);          // torch guard: not an a298 id
    CHECK(Pick(m, 60540000, 49034330, 49034330) == 49034330);    // 2H R2 sub: left to the torch class
    // greatbows
    CHECK(Pick(m, 42160000, 45034000, 20034000) == 299034000);
    CHECK(Pick(m, 42180005, 45035500, 81035500) == 317035500);   // +5
    CHECK(Pick(m, 42160000, 45030000, 45030000) == 45030000);    // not a bow id of a299
    // controls: vanilla torch, Dragonslayer Greatbow, Longbow, empty map
    CHECK(Pick(m, 23000000, 49034000, 49034000) == 49034000);
    CHECK(Pick(m, 13600000, 83034000, 83034000) == 83034000);
    CHECK(Pick(m, 14060000, 44034000, 44034000) == 44034000);
    CHECK(Pick({}, 60540000, 49034000, 20034000) == 20034000);
    CHECK(Pick(m, -1, 49034000, 20034000) == 20034000);
    CHECK(Pick(m, 60540000, -1, -1) == -1);

    if (argc > 1) {
        std::ifstream f(argv[1], std::ios::binary);
        std::vector<uint8_t> d((std::istreambuf_iterator<char>(f)), std::istreambuf_iterator<char>());
        auto p = ParsePattern(kResolveAnim);
        int hits = 0;
        size_t at = 0;
        for (size_t i = 0; i + p.size() < d.size(); ++i) {
            bool ok = true;
            for (size_t k = 0; k < p.size() && ok; ++k) ok = p[k].wildcard || p[k].value == d[i + k];
            if (ok) { ++hits; at = i; }
        }
        std::printf("exe: %zu bytes, ResolveAnim pattern hits %d at file offset 0x%zx\n", d.size(), hits, at);
        for (const char* extra : {kCallback, kSelect, kLink, kAssign, kClipCap}) {
            auto q = ParsePattern(extra);
            int n = 0;
            for (size_t i = 0; i + q.size() < d.size(); ++i) {
                bool ok = true;
                for (size_t k = 0; k < q.size() && ok; ++k) ok = q[k].wildcard || q[k].value == d[i + k];
                if (ok) ++n;
            }
            std::printf("exe: debug probe pattern hits %d\n", n);
            CHECK(n == 1);
        }
        CHECK(hits == 1);
        if (hits == 1) {
            CHECK(d[at + kVcallOffset] == 0xFF && d[at + kVcallOffset + 1] == 0x90 && d[at + kVcallOffset + 2] == 0x00 &&
                  d[at + kVcallOffset + 3] == 0x03);
            CHECK(d[at + kHasAnimCall] == 0xE8);
        }
    }
    std::printf(g_fail ? "%d FAILED\n" : "all passed\n", g_fail);
    return g_fail ? 1 : 0;
}
