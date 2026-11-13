// [attune] menu_range (src/attune_range.h): offline checks.
//  1. Widened(): only the exact bonfire range (10000, 10099) becomes (10000, 10299), and only when on.
//  2. Decide(): ini 1 on, 0 off, anything else = on only when the probe row (ShopLineupParam 10100) exists.
//  3. The two AOB patterns match the real DSR 1.03.1 bytes (copied from the installed exe: the setter at 0x14071BB00, the
//     ShopLineupParam getter at 0x1405319F0) and not a getter of another param.
//  4. MinHook on a fake setter of the same shape (mov rax,[rip+x]; mov [rax+0DD8h],ecx; mov [rax+0DDCh],edx; ret) in an
//     executable page: the trampoline relocates the rip-relative load, the detour widens (10000, 10099) and passes
//     anything else unchanged, and the game-side fields receive the values.
// Build (from native/AutoBoot):
//   x86_64-w64-mingw32-g++ -std=c++17 -O2 -static -Isrc -Ivendor/minhook/include -o attune_range_test.exe
//     test/attune_range_test.cpp src/memory.cpp <build>/libminhook.a
#include <windows.h>

#include <cstdio>
#include <cstring>
#include <string>
#include <vector>

#include "MinHook.h"
#include "attune_range.h"
#include "memory.h"

namespace autoboot {
// memory.cpp's callers in this test do not log
void Log(const char*, ...) {}
std::wstring SiblingPath(const wchar_t* f) { return f; }
}  // namespace autoboot

using namespace autoboot;
using namespace autoboot::attune_range;

static int g_fail = 0, g_pass = 0;
#define CHECK(c) do { if (c) ++g_pass; else { ++g_fail; std::printf("FAIL line %d: %s\n", __LINE__, #c); } } while (0)

static bool Matches(const std::vector<PatternByte>& p, const uint8_t* b, size_t n) {
    if (p.size() > n) return false;
    for (size_t i = 0; i < p.size(); ++i) if (!p[i].wildcard && p[i].value != b[i]) return false;
    return true;
}

// the fake game state the setter writes ([global] + 0xDD8 / + 0xDDC)
static uint8_t g_state[0xE00];
using SetterFn = void (*)(int32_t, int32_t);
static SetterFn g_orig = nullptr;
static bool g_on = true;
static void Detour(int32_t first, int32_t last) { g_orig(first, Widened(first, last, g_on)); }

int main() {
    // 1
    CHECK(Widened(10000, 10099, true) == 10299);
    CHECK(Widened(10000, 10099, false) == 10099);
    CHECK(Widened(10000, 10098, true) == 10098);
    CHECK(Widened(10001, 10099, true) == 10099);
    CHECK(Widened(2000, 2099, true) == 2099);
    CHECK(Widened(10000, 10299, true) == 10299);
    // 2
    CHECK(Decide(1, false) && Decide(1, true));
    CHECK(!Decide(0, true) && !Decide(0, false));
    CHECK(Decide(-1, true) && !Decide(-1, false));
    CHECK(Decide(7, true) && !Decide(7, false));
    // 3
    const uint8_t setter[] = {0x48, 0x8B, 0x05, 0x91, 0xD2, 0x56, 0x01, 0x89, 0x88, 0xD8, 0x0D, 0x00, 0x00, 0x89, 0x90, 0xDC, 0x0D, 0x00, 0x00, 0xC3};
    const uint8_t shopGetter[] = {0x48, 0x89, 0x5C, 0x24, 0x08, 0x57, 0x48, 0x83, 0xEC, 0x20, 0x8B, 0xDA, 0x48, 0x8B, 0xF9, 0x85, 0xD2, 0x0F, 0x88,
                                  0x99, 0x00, 0x00, 0x00, 0x33, 0xD2, 0x8D, 0x4A, 0x19, 0xE8, 0xBF};
    uint8_t magicGetter[sizeof(shopGetter)]; std::memcpy(magicGetter, shopGetter, sizeof(shopGetter)); magicGetter[27] = 0x0E;
    CHECK(Matches(ParsePattern(kSetter), setter, sizeof(setter)));
    CHECK(Matches(ParsePattern(kShopGetter), shopGetter, sizeof(shopGetter)));
    CHECK(!Matches(ParsePattern(kShopGetter), magicGetter, sizeof(magicGetter)));
    uint8_t notSetter[sizeof(setter)]; std::memcpy(notSetter, setter, sizeof(setter)); notSetter[9] = 0xE0;  // +0xDE0
    CHECK(!Matches(ParsePattern(kSetter), notSetter, sizeof(notSetter)));
    // 4: code at page+0, the global (a pointer to g_state) at page+0x100, so the load is rip-relative like the game's
    auto* page = static_cast<uint8_t*>(VirtualAlloc(nullptr, 0x1000, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE));
    CHECK(page != nullptr);
    if (page) {
        std::memcpy(page, setter, sizeof(setter));
        int32_t disp = 0x100 - 7;  // rip after the 7-byte mov
        std::memcpy(page + 3, &disp, 4);
        uint8_t* stateAddr = g_state;
        std::memcpy(page + 0x100, &stateAddr, 8);
        auto fn = reinterpret_cast<SetterFn>(page);
        auto field = [](int off) { int32_t v; std::memcpy(&v, g_state + off, 4); return v; };
        fn(1, 2);
        CHECK(field(0xDD8) == 1 && field(0xDDC) == 2);  // the fake works unhooked
        CHECK(MH_Initialize() == MH_OK);
        CHECK(MH_CreateHook(page, reinterpret_cast<void*>(&Detour), reinterpret_cast<void**>(&g_orig)) == MH_OK);
        CHECK(MH_EnableHook(page) == MH_OK);
        fn(10000, 10099);
        CHECK(field(0xDD8) == 10000 && field(0xDDC) == 10299);
        fn(10000, 10098);
        CHECK(field(0xDD8) == 10000 && field(0xDDC) == 10098);
        fn(5000, 5099);
        CHECK(field(0xDD8) == 5000 && field(0xDDC) == 5099);
        g_on = false;
        fn(10000, 10099);
        CHECK(field(0xDDC) == 10099);
        CHECK(MH_DisableHook(page) == MH_OK);
        g_on = true;
        fn(10000, 10099);
        CHECK(field(0xDDC) == 10099);  // unhooked again: the game's own values
        MH_Uninitialize();
    }
    std::printf("attune_range_test: %d passed, %d failed\n", g_pass, g_fail);
    return g_fail ? 1 : 0;
}
