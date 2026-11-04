// Tests the overlay's state without Windows: g++ -std=c++17 -Isrc test/overlay_model_test.cpp
// src/overlay_model.cpp -o /tmp/omt && /tmp/omt  (exit code 0 = pass)
#include <cstdio>

#include "overlay_model.h"

using namespace autoboot::overlay;

static int g_failed = 0;
#define CHECK(cond)                                                    \
    do {                                                               \
        if (!(cond)) {                                                 \
            std::printf("FAIL %s:%d %s\n", __FILE__, __LINE__, #cond); \
            g_failed++;                                                \
        }                                                              \
    } while (0)

int main() {
    // Ranges
    auto r = AnimRanges::Parse("68000-68999, 69001 ,bad,70-60");
    CHECK(r.ranges.size() == 2);
    CHECK(r.Contains(68000) && r.Contains(68999) && r.Contains(69001));
    CHECK(!r.Contains(67999) && !r.Contains(69000) && !r.Contains(-1));

    // Rest tracker: seated at once, standing only after the leave delay
    RestTracker t(AnimRanges::Parse("68000-68999"), 750);
    CHECK(!t.Update(0, 0));
    CHECK(t.Update(68010, 100) && t.Resting());
    CHECK(!t.Update(-1, 500) && t.Resting());     // a gap between sit and idle animations
    CHECK(!t.Update(68020, 600) && t.Resting());
    CHECK(!t.Update(0, 1300) && t.Resting());     // 700 ms after the last seated frame
    CHECK(t.Update(0, 1400) && !t.Resting());

    // Destinations arrive as a batch and replace the old list only when complete
    Model m("ds3");
    m.Apply({"dest_begin"});
    m.Apply({"dest", "ds3", "14000000", "Firelink Shrine", "Firelink Shrine", "1"});
    m.Apply({"dest", "ds2", "10670000", "The Far Fire", "Majula", "1"});
    m.Apply({"dest", "ds3", "13000009", "High Wall of Lothric", "High Wall of Lothric", "2"});
    m.Apply({"dest", "dsr", "", "no id", "x", "1"});  // dropped: no id (id 0 is a real bonfire: DS3 Firelink)
    CHECK(m.Destinations().empty());
    m.Apply({"dest_end"});
    CHECK(m.Destinations().size() == 3);

    auto groups = m.Grouped();
    CHECK(groups.size() == 2);
    CHECK(groups[0].game == "ds3" && groups[0].current && groups[0].areas.size() == 2);
    CHECK(groups[1].game == "ds2" && !groups[1].current && groups[1].areas.size() == 1);
    CHECK(groups[1].areas[0].bonfires[0]->id == 10670000);

    // The current game is listed even with nothing lit
    Model empty("ds2");
    auto eg = empty.Grouped();
    CHECK(eg.size() == 1 && eg[0].game == "ds2" && eg[0].areas.empty());

    // Character card, quit request, toast
    m.Apply({"character", "Ashen One", "42", "3", "Vigor 20", "Strength 18"});
    CHECK(m.CurrentCharacter().known && m.CurrentCharacter().level == 42 && m.CurrentCharacter().tier == 3);
    CHECK(m.CurrentCharacter().lines.size() == 2);
    CHECK(!m.TakeQuitRequest());
    m.Apply({"quitout"});
    CHECK(m.TakeQuitRequest() && !m.TakeQuitRequest());
    m.Apply({"toast", "Travel cancelled"});
    CHECK(m.TakeToast() == "Travel cancelled" && m.TakeToast().empty());
    // The launcher introduces itself; only the "overlay" capability turns on launcher mode.
    CHECK(!m.LauncherOverlay() && m.LauncherPid() == 0);
    m.Apply({"launcher", "4321", "travel"});
    CHECK(m.LauncherPid() == 4321 && !m.LauncherOverlay());
    m.Apply({"launcher", "4321", "travel,overlay"});
    CHECK(m.LauncherOverlay());
    m.ForgetLauncher();
    CHECK(!m.LauncherOverlay() && m.LauncherPid() == 0);
    m.Apply({"launcher", "0", "overlay"});
    CHECK(!m.LauncherOverlay());
    CHECK(!m.TakeCloseRequest());
    m.Apply({"overlay_close"});
    CHECK(m.TakeCloseRequest() && !m.TakeCloseRequest());
    m.Apply({});
    m.Apply({"unknown", "x"});

    std::printf(g_failed ? "%d check(s) failed\n" : "overlay model: all checks passed\n", g_failed);
    return g_failed ? 1 : 0;
}
