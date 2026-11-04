// Tests the DS1 / DS2 / DS3 travel pages without Windows:
//   clang++ -std=c++17 -Isrc test/travel_tabs_test.cpp src/travel_tabs_model.cpp src/overlay_model.cpp -o tt && ./tt
// (exit code 0 = pass)
#include <cstdio>

#include "travel_tabs_model.h"

using namespace autoboot;
using namespace autoboot::travel_tabs;

static int g_failed = 0;
#define CHECK(cond)                                                    \
    do {                                                               \
        if (!(cond)) {                                                 \
            std::printf("FAIL %s:%d %s\n", __FILE__, __LINE__, #cond); \
            g_failed++;                                                \
        }                                                              \
    } while (0)

static overlay::Model Sample(const char* current) {
    overlay::Model m(current);
    m.Apply({"dest_begin"});
    m.Apply({"dest", "dsr", "1022960", "Firelink Shrine", "Firelink Shrine", "1"});
    m.Apply({"dest", "dsr", "1012961", "Sunlight Altar", "Undead Parish", "2"});
    m.Apply({"dest", "dsr", "1012964", "Undead Parish", "Undead Parish", "2"});
    m.Apply({"dest", "ds2", "4650", "Far Fire", "Majula", "1"});
    m.Apply({"dest", "ds3", "0", "Firelink Shrine", "Firelink Shrine", "1"});
    m.Apply({"dest", "ds3", "2", "Cemetery of Ash", "Cemetery of Ash", "1"});
    m.Apply({"dest_end"});
    return m;
}

int main() {
    // The gate: only the shared character in a Cross Mode session, with the launcher there and the travel menu open.
    Session cross{true, 4};
    CHECK(ShouldShow(cross, true, true, 4));
    CHECK(ShouldShow(cross, true, true, -1));      // slot unreadable: the launcher's word
    CHECK(!ShouldShow(cross, true, true, 1));      // another character of the same save (Classic's)
    CHECK(!ShouldShow(cross, false, true, 4));     // no launcher to run the trip
    CHECK(!ShouldShow(cross, true, false, 4));     // the travel menu is closed
    CHECK(!ShouldShow(Session{}, true, true, 4));  // a Classic boot, or no word from the launcher
    CHECK(ShouldShow(Session{true, -1}, true, true, 2));  // the launcher named no slot: its word

    // Pages: DS3 opens on its own (native) page; RB goes DS3 -> DS1 (wrap) -> DS2; LB back.
    auto model = Sample("ds3");
    Tabs tabs("ds3");
    CHECK(tabs.PageGame() == "ds3" && tabs.NativePage());
    CHECK(tabs.Rows(model).empty());               // the game's own list is left alone
    tabs.Step(+1);
    CHECK(tabs.PageGame() == "dsr" && !tabs.NativePage());
    tabs.Step(+1);
    CHECK(tabs.PageGame() == "ds2");
    tabs.Step(-1);
    CHECK(tabs.PageGame() == "dsr");
    CHECK(std::string(TabCaption("dsr")) == "DS1" && std::string(TabCaption("ds2")) == "DS2");

    // DS1's page: areas in the launcher's order, each with its bonfires.
    auto rows = tabs.Rows(model);
    CHECK(rows.size() == 5);
    CHECK(rows[0].header && rows[0].text == "Firelink Shrine");
    CHECK(!rows[1].header && rows[1].id == 1022960);
    CHECK(rows[2].header && rows[2].text == "Undead Parish");
    CHECK(rows[3].id == 1012961 && rows[4].id == 1012964);

    // Selection skips headers and stops at the ends; a pick sends the travel line.
    CHECK(tabs.Selected() == -1 && tabs.Pick(model).empty());
    tabs.Move(+1, model);
    CHECK(tabs.Selected() == 1022960);
    tabs.Move(+1, model);
    CHECK(tabs.Selected() == 1012961);
    tabs.Move(+1, model);
    tabs.Move(+1, model);
    CHECK(tabs.Selected() == 1012964);
    tabs.Move(-1, model);
    CHECK(tabs.Selected() == 1012961);
    auto pick = tabs.Pick(model);
    CHECK(pick.size() == 3 && pick[0] == "travel" && pick[1] == "dsr" && pick[2] == "1012961");

    // Switching pages forgets the selection; DS2's page (Majula) from DS3.
    tabs.Step(+1);
    CHECK(tabs.PageGame() == "ds2" && tabs.Selected() == -1);
    tabs.Move(+1, model);
    auto toMajula = tabs.Pick(model);
    CHECK(toMajula.size() == 3 && toMajula[1] == "ds2" && toMajula[2] == "4650");

    // Reset on every opening: back to the game's own page.
    tabs.Reset();
    CHECK(tabs.NativePage() && tabs.Selected() == -1);

    // In DS1 its own page is the first one.
    Tabs inDsr("dsr");
    CHECK(inDsr.PageGame() == "dsr" && inDsr.NativePage());
    inDsr.Step(-1);
    CHECK(inDsr.PageGame() == "ds3");             // LB wraps to DS3
    auto dsrModel = Sample("dsr");
    inDsr.Move(+1, dsrModel);
    auto toDs3 = inDsr.Pick(dsrModel);
    // DS3's Firelink is BonfireWarpParam row 0, which overlay::Model (and the launcher's protocol) drop as "no id"
    // today, so DS1's view of DS3 starts at Cemetery of Ash. Flip this when id 0 is let through.
    CHECK(toDs3.size() == 3 && toDs3[1] == "ds3" && toDs3[2] == "2");

    // A page with nothing lit: no rows, nothing to pick.
    overlay::Model empty("ds2");
    Tabs none("ds2");
    none.Step(+1);
    none.Move(+1, empty);
    CHECK(none.Rows(empty).empty() && none.Selected() == -1 && none.Pick(empty).empty());

    if (g_failed == 0) std::printf("travel_tabs: all checks passed\n");
    return g_failed == 0 ? 0 : 1;
}
