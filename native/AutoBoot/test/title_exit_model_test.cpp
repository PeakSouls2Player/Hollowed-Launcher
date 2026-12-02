// g++ -std=c++17 -I../src title_exit_model_test.cpp -o /tmp/title_exit_model_test && /tmp/title_exit_model_test
#include "title_exit_model.h"

#include <cstdio>

using namespace autoboot::title_exit;

static int g_fail = 0;
#define CHECK(c) do { if (!(c)) { std::printf("FAIL line %d: %s\n", __LINE__, #c); g_fail++; } } while (0)

static int Run(Watch& w, bool inWorld, bool atTitle, bool quitAsked, uint64_t from, uint64_t to) {
    int fired = 0;
    for (uint64_t t = from; t <= to; t += 100) fired += w.Update({inWorld, atTitle, quitAsked, t}) ? 1 : 0;
    return fired;
}

int main() {
    {   // The boot's own title (never in the world yet): nothing.
        Watch w;
        CHECK(Run(w, false, true, false, 1000, 20000) == 0);
    }
    {   // In the world, then Quit Game: once, after the hold, and not again while it stays there.
        Watch w;
        CHECK(Run(w, true, false, false, 1000, 5000) == 0);
        CHECK(Run(w, false, true, false, 5100, 6500) == 0);  // 1.4 s: not yet
        CHECK(Run(w, false, true, false, 6600, 6600) == 1);
        CHECK(Run(w, false, true, false, 6700, 30000) == 0);
        // Continue again, then a second Quit Game: once more.
        CHECK(Run(w, true, false, false, 30100, 40000) == 0);
        CHECK(Run(w, false, true, false, 40100, 45000) == 1);
    }
    {   // A load screen (no player, in-game time running): nothing however long.
        Watch w;
        CHECK(Run(w, true, false, false, 1000, 2000) == 0);
        CHECK(Run(w, false, false, false, 2100, 60000) == 0);
        CHECK(Run(w, true, false, false, 60100, 61000) == 0);
    }
    {   // A flicker of the title signal shorter than the hold: nothing.
        Watch w;
        CHECK(Run(w, true, false, false, 1000, 2000) == 0);
        CHECK(Run(w, false, true, false, 2100, 2800) == 0);
        CHECK(Run(w, false, false, false, 2900, 5000) == 0);
        CHECK(Run(w, true, false, false, 5100, 6000) == 0);
    }
    {   // The launcher's own quit (a trip): its at_title answer covers it, the watch stays quiet.
        Watch w;
        CHECK(Run(w, true, false, false, 1000, 2000) == 0);
        CHECK(Run(w, false, true, true, 2100, 4000) == 0);
        CHECK(Run(w, false, true, false, 4100, 20000) == 0);
    }
    {   // DS2's longer hold: a 3 s gap with no player and no load flag is not the title; 4 s is.
        Watch w(4000);
        CHECK(Run(w, true, false, false, 1000, 2000) == 0);
        CHECK(Run(w, false, true, false, 2100, 5100) == 0);
        CHECK(Run(w, true, false, false, 5200, 6000) == 0);
        CHECK(Run(w, false, true, false, 6100, 10100) == 1);
    }
    std::printf(g_fail ? "%d FAILED\n" : "title_exit_model: all passed\n", g_fail);
    return g_fail ? 1 : 0;
}
