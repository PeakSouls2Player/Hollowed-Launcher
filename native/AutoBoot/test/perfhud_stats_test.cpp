// Tests the performance HUD's numbers without Windows: g++ -std=c++17 -Isrc test/perfhud_stats_test.cpp
// src/perfhud_stats.cpp -o /tmp/pst && /tmp/pst  (exit code 0 = pass)
#include <cmath>
#include <cstdio>

#include "perfhud_stats.h"

using namespace autoboot::perfhud;

static int g_failed = 0;
#define CHECK(x) do { if (!(x)) { printf("FAIL line %d: %s\n", __LINE__, #x); g_failed++; } } while (0)
static bool Near(double a, double b, double eps = 0.05) { return std::fabs(a - b) < eps; }

int main() {
    // Nothing yet.
    FrameTimes empty;
    Stats s0 = Compute(empty);
    CHECK(s0.fps == 0 && s0.frames == 0);

    // A steady 60: 16.667 ms each, for 10 s.
    FrameTimes steady;
    for (int i = 0; i < 600; i++) steady.Add(1000.0 / 60);
    Stats s = Compute(steady);
    CHECK(Near(s.fps, 60));
    CHECK(Near(s.frameMs, 16.667, 0.01));
    CHECK(Near(s.low1Fps, 60));
    CHECK(s.frames == 300 || s.frames == 301);  // 5 s window

    // 120 with three 50 ms hitches in the last 5 s: the 1% low (6 of ~600 frames) drops, the average barely.
    FrameTimes hitchy;
    for (int i = 0; i < 1200; i++) hitchy.Add(i % 200 == 7 ? 50.0 : 1000.0 / 120);
    Stats h = Compute(hitchy);
    CHECK(h.fps > 100 && h.fps < 121);
    CHECK(h.low1Fps < 60);
    CHECK(h.low1Fps > 10);

    // The ring keeps only its capacity, newest first.
    FrameTimes ring(4);
    for (int i = 1; i <= 6; i++) ring.Add(i);
    CHECK(ring.Count() == 4);
    CHECK(ring.Newest(0) == 6 && ring.Newest(3) == 3);

    // Old frames outside the window do not count: 2 s of 30 then 2 s of 144.
    FrameTimes change;
    for (int i = 0; i < 60; i++) change.Add(1000.0 / 30);
    for (int i = 0; i < 288; i++) change.Add(1000.0 / 144);
    Stats c = Compute(change);
    CHECK(Near(c.fps, 144, 0.5));
    CHECK(Near(c.low1Fps, 30, 0.5));  // the 30 FPS stretch is still inside the 5 s low window

    if (g_failed == 0) printf("perfhud stats: all passed\n");
    return g_failed == 0 ? 0 : 1;
}
