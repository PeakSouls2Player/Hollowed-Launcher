// Tests the DS1 / DS2 / DS3 travel pages without Windows:
//   clang++ -std=c++17 -Isrc test/travel_tabs_test.cpp src/travel_tabs_model.cpp src/overlay_model.cpp -o tt && ./tt
// (exit code 0 = pass)
#include <algorithm>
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
    // DS3's Firelink is BonfireWarpParam row 0; overlay::Model keeps it, so DS1's view of DS3 starts there.
    CHECK(toDs3.size() == 3 && toDs3[1] == "ds3" && toDs3[2] == "0");

    // A page with nothing lit: no rows, nothing to pick.
    overlay::Model empty("ds2");
    Tabs none("ds2");
    none.Step(+1);
    none.Move(+1, empty);
    CHECK(none.Rows(empty).empty() && none.Selected() == -1 && none.Pick(empty).empty());

    // Keyboard paging keys: never a key the game itself uses (2026-11-05: Q / E were DSR's back and interact / confirm).
    for (const char* game : {"dsr", "ds2", "ds3"}) {
        PageKeys k = DefaultPageKeys(game);
        const auto& used = DefaultGameKeys(game);
        CHECK(k.prev && k.next && k.prev != k.next);
        CHECK(std::find(used.begin(), used.end(), k.prev) == used.end());
        CHECK(std::find(used.begin(), used.end(), k.next) == used.end());
        CHECK(std::find(used.begin(), used.end(), 'Q') != used.end());  // the old keys are the game's
        CHECK(std::find(used.begin(), used.end(), 'E') != used.end());
    }
    CHECK(KeyCaption(DefaultPageKeys("dsr").prev) == "[" && KeyCaption(DefaultPageKeys("dsr").next) == "]");
    PageKeys parsed;
    CHECK(ParsePageKeys("pageup pagedown", parsed) && KeyCaption(parsed.prev) == "PgUp" && KeyCaption(parsed.next) == "PgDn");
    CHECK(ParsePageKeys("[,]", parsed) && parsed.prev == DefaultPageKeys("ds3").prev);
    CHECK(ParsePageKeys("F5 f6", parsed) && KeyCaption(parsed.next) == "F6");
    CHECK(!ParsePageKeys("[", parsed) && !ParsePageKeys("x x", parsed) && !ParsePageKeys("nope ]", parsed));

    // travel_pick_<game> is self-test only: with the self-test off nothing is ever picked, whatever the ini holds.
    PickSetting ps;
    CHECK(!ParsePickSetting(false, "ds2 4650,2650", ps) && ps.target.empty() && ps.ids.empty());
    CHECK(ParsePickSetting(true, "ds2 4650,2650", ps) && ps.target == "ds2" && ps.ids.size() == 2 && ps.ids[0] == 4650 &&
          ps.ids[1] == 2650);
    CHECK(ParsePickSetting(true, "ds3 0", ps) && ps.target == "ds3" && ps.ids.size() == 1 && ps.ids[0] == 0);
    CHECK(ParsePickSetting(true, "dsr 1022960, 1012961", ps) && ps.ids.size() == 2 && ps.ids[1] == 1012961);
    CHECK(!ParsePickSetting(true, "", ps) && !ParsePickSetting(true, "ds2", ps) && !ParsePickSetting(true, "ds2 ", ps));
    CHECK(!ParsePickSetting(true, "ds9 1", ps) && !ParsePickSetting(true, "ds2 x", ps) && !ParsePickSetting(true, "ds2 -5", ps));

    // The wrong character loaded in Collection play: close only on a readable, different slot in a launcher-written session.
    CHECK(WrongCharacterLoaded(true, 5, 0));    // DSR 2026-11-06: Continue loaded slot 1 instead of the shared slot 6
    CHECK(!WrongCharacterLoaded(true, 5, 5));   // the shared character
    CHECK(!WrongCharacterLoaded(true, 5, -1));  // unreadable (DS2 reads -1): never closes
    CHECK(!WrongCharacterLoaded(true, -1, 0));  // no shared slot (a self-test forcing Cross Mode)
    CHECK(!WrongCharacterLoaded(false, 5, 0));  // Classic play
    CHECK(!WrongCharacterLoaded(true, 5, 12) && !WrongCharacterLoaded(true, 12, 0));  // out of range

    if (g_failed == 0) std::printf("travel_tabs: all checks passed\n");
    return g_failed == 0 ? 0 : 1;
}
