// [ds3_clip_cap] (src/ds3_clip_cap.h): offline checks, no game needed.
//  1. Effective(): 0 = off, 8193-32767 kept, anything else the default 16384.
//  2. PatchAt() on a copy of the pattern bytes: writes the immediate only (little endian), every other byte unchanged;
//     refuses a buffer whose bytes differ from the pattern (and leaves it untouched).
//  3. With a DarkSoulsIII.exe path argument (read only): the pattern matches exactly once, and PatchAt() on a copy of the
//     real bytes gives "mov ecx, 16384".
// Build (from native/AutoBoot), llvm-mingw:
//   clang++ -std=c++17 -O2 -static -Isrc -o ds3_clip_cap_test.exe test/ds3_clip_cap_test.cpp src/ds3_clip_cap.cpp src/memory.cpp
//   ds3_clip_cap_test.exe "...\DARK SOULS III\Game\DarkSoulsIII.exe"
#include <windows.h>

#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <iterator>
#include <string>
#include <vector>

#include "ds3_clip_cap.h"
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
using namespace autoboot::ds3_clip_cap;

static int g_fail = 0;
#define CHECK(c)                                                                  \
    do {                                                                          \
        if (!(c)) { std::printf("FAIL line %d: %s\n", __LINE__, #c); ++g_fail; } \
    } while (0)

static std::vector<uint8_t> PatternBytes() {
    std::vector<uint8_t> b;
    for (auto& p : ParsePattern(kPattern)) b.push_back(p.value);
    return b;
}

int main(int argc, char** argv) {
    CHECK(Effective(0) == 0);
    CHECK(Effective(16384) == 16384);
    CHECK(Effective(8193) == 8193);
    CHECK(Effective(32767) == 32767);
    CHECK(Effective(8192) == kDefaultCap);
    CHECK(Effective(-1) == kDefaultCap);
    CHECK(Effective(40000) == kDefaultCap);

    auto ref = PatternBytes();
    std::vector<uint8_t> buf = ref;
    CHECK(PatchAt(buf.data(), 16384));
    uint32_t imm = 0;
    std::memcpy(&imm, buf.data() + kImmOffset, 4);
    CHECK(imm == 16384);
    for (size_t i = 0; i < buf.size(); ++i)
        if (i < (size_t)kImmOffset || i >= (size_t)kImmOffset + 4) CHECK(buf[i] == ref[i]);
    std::vector<uint8_t> other = ref;
    other[0] ^= 0xFF;
    auto before = other;
    CHECK(!PatchAt(other.data(), 16384));
    CHECK(other == before);
    CHECK(!PatchAt(buf.data(), 20000));  // already patched: bytes no longer match

    if (argc > 1) {
        std::ifstream f(argv[1], std::ios::binary);
        std::vector<uint8_t> d((std::istreambuf_iterator<char>(f)), std::istreambuf_iterator<char>());
        int hits = 0;
        size_t at = 0;
        for (size_t i = 0; i + ref.size() < d.size(); ++i)
            if (std::memcmp(d.data() + i, ref.data(), ref.size()) == 0) { ++hits; at = i; }
        std::printf("exe: %zu bytes, pattern hits %d at file offset 0x%zx\n", d.size(), hits, at);
        CHECK(hits == 1);
        if (hits == 1) {
            std::vector<uint8_t> copy(d.begin() + at, d.begin() + at + ref.size());
            CHECK(PatchAt(copy.data(), kDefaultCap));
            CHECK(copy[kImmOffset - 1] == 0xB9 && copy[kImmOffset] == 0x00 && copy[kImmOffset + 1] == 0x40);
        }
    }
    std::printf(g_fail ? "%d FAILED\n" : "all passed\n", g_fail);
    return g_fail ? 1 : 0;
}
