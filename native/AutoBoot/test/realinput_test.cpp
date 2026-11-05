// realinput's Tracker: a person's input is told from the self-test's own injected keys, and a hook Windows dropped is
// caught by the GetLastInputInfo cross-check. Build (from native/AutoBoot):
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
    const DWORD q = 10000;
    const DWORD old = 0;  // GetLastInputInfo: nothing recent (the PC idle for hours)

    // No hook: never quiet (when in doubt, refuse).
    Tracker none;
    CHECK(!none.Quiet(100000, q, old));

    // The hook's first 10 s: input before it is unknown.
    Tracker t;
    t.SetActive(true, 1000);
    CHECK(!t.Quiet(5000, q, old));
    CHECK(t.Quiet(11000, q, old));

    // Only our own keys (injected down and up; GetLastInputInfo follows them): quiet, at once.
    t.OnEvent(true, 11100);
    t.OnEvent(true, 11220);
    t.OnOwnSend(11220);
    CHECK(t.Quiet(11500, q, 11220));
    CHECK(t.Quiet(11500, q, 11400));  // the release processed late, inside the 250 ms slack

    // A real key during the wait after ours: refused, and for 10 s after it.
    t.OnEvent(true, 12000);
    t.OnOwnSend(12000);
    t.OnEvent(false, 12050);
    CHECK(!t.Quiet(12300, q, 12050));
    CHECK(!t.Quiet(22000, q, 12050));
    CHECK(t.Quiet(22050, q, 12050));

    // A real mouse move with no key at all: refused too.
    t.OnEvent(false, 30000);
    CHECK(!t.Quiet(30001, q, 30000));

    // The hook went silent (Windows dropped it): GetLastInputInfo shows input newer than our last send that the hook
    // never reported. Refused, and said so.
    Tracker d;
    d.SetActive(true, 0);
    d.OnOwnSend(20000);
    bool silent = false;
    CHECK(d.Quiet(20100, q, 20100, &silent) && !silent);  // ours (within the slack)
    CHECK(!d.Quiet(21000, q, 20900, &silent) && silent);  // 900 ms after ours, unseen by the hook
    CHECK(!d.Quiet(29000, q, 20900, &silent) && silent);  // still within 10 s of it
    CHECK(d.Quiet(31000, q, 20900, &silent) && !silent);  // 10 s later: quiet again
    // The hook heard an injected event at that time (another program's SendInput): still refused; told apart for the log.
    d.OnEvent(true, 40000);
    CHECK(!d.Quiet(40500, q, 40000, &silent) && silent && d.InjectedNear(40000, 100) && !d.InjectedNear(39000, 100));
    // No send of ours at all, and recent system input the hook did not see: refused.
    Tracker e;
    e.SetActive(true, 0);
    CHECK(!e.Quiet(50000, q, 45000, &silent) && silent);

    // The game moved its own cursor (SetCursorPos) at the unexplained time: explained, quiet, and said so.
    Tracker c;
    c.SetActive(true, 0);
    c.OnOwnSend(60000);
    c.OnGameCursor(61500);
    bool byCursor = false;
    CHECK(c.Quiet(62000, q, 61500, &silent, &byCursor) && !silent && byCursor);
    CHECK(c.Quiet(62000, q, 61700, &silent, &byCursor) && byCursor);   // within the slack
    CHECK(!c.Quiet(62500, q, 62000, &silent, &byCursor) && silent);    // 500 ms after the cursor move: not explained
    // A real mouse move at the same time as the game's cursor move: refused, the cursor move explains nothing then.
    c.OnGameCursor(70000);
    c.OnEvent(false, 70000);
    CHECK(!c.Quiet(70100, q, 70000, &silent, &byCursor) && !byCursor);

    // The hook stops: refused.
    t.SetActive(false, 50000);
    CHECK(!t.Quiet(90000, q, old));

    if (g_failed == 0) std::printf("realinput: all checks passed\n");
    return g_failed == 0 ? 0 : 1;
}
