// realinput's Tracker: a person's input is told from the self-test's own injected keys. Build (from native/AutoBoot):
//   x86_64-w64-mingw32-g++ -std=c++17 -O1 -static -Isrc -o realinput_test.exe test/realinput_test.cpp
#include <cstdio>

#include "realinput.h"

using autoboot::realinput::Tracker;

static int g_failed = 0;
#define CHECK(c)                                                   \
    do {                                                           \
        if (!(c)) {                                                \
            std::printf("FAIL line %d: %s\n", __LINE__, #c);       \
            g_failed++;                                            \
        }                                                          \
    } while (0)

int main() {
    // No hook: never quiet (when in doubt, refuse).
    Tracker none;
    CHECK(!none.Quiet(100000, 10000));

    // The hook's first 10 s: input before it is unknown.
    Tracker t;
    t.SetActive(true, 1000);
    CHECK(!t.Quiet(5000, 10000));
    CHECK(t.Quiet(11000, 10000));

    // Only our own keys (injected: down and up, as SendInput sends them): still quiet, at once.
    t.OnEvent(true, 11100);
    t.OnEvent(true, 11220);
    CHECK(t.Quiet(11500, 10000));

    // A real key during the wait after ours: refused, and for 10 s after it.
    t.OnEvent(true, 12000);
    t.OnEvent(false, 12050);
    t.OnEvent(true, 12100);
    CHECK(!t.Quiet(12300, 10000));
    CHECK(!t.Quiet(22000, 10000));
    CHECK(t.Quiet(22050, 10000));

    // A real mouse move with no key at all: refused too.
    t.OnEvent(false, 30000);
    CHECK(!t.Quiet(30001, 10000));

    // The hook stops: refused.
    t.SetActive(false, 50000);
    CHECK(!t.Quiet(90000, 10000));

    if (g_failed == 0) std::printf("realinput: all checks passed\n");
    return g_failed == 0 ? 0 : 1;
}
