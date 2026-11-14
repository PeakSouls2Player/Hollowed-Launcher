// Inventory search model test (inv_search_model.h). Build and run on any host:
//   g++ -std=c++17 -I src test/inv_search_model_test.cpp src/inv_search_model.cpp -o /tmp/ism && /tmp/ism
#include "inv_search_model.h"

#include <cstdio>
#include <string>
#include <vector>

using namespace autoboot::invsearch_model;

static int g_fail = 0, g_pass = 0;
#define CHECK(cond)                                                     \
    do {                                                                \
        if (cond) g_pass++;                                             \
        else {                                                          \
            g_fail++;                                                   \
            std::printf("FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond); \
        }                                                               \
    } while (0)

static std::vector<std::string> Folded(std::vector<std::string> names) {
    for (auto& n : names) n = Fold(n);
    return names;
}

int main() {
    CHECK(Fold("Havel's Greatshield") == "havels greatshield");
    CHECK(Fold("  Black Knight  Sword+5 ") == "black knight sword 5");
    CHECK(Fold("Ring of Favor & Protection") == "ring of favor protection");
    CHECK(Fold("\xC3\x89lite Knight Helm") == "elite knight helm");  // É
    CHECK(Fold("Gro\xC3\x9F") == "gross");
    CHECK(Fold("Smough\xE2\x80\x99s Hammer") == "smoughs hammer");  // curly apostrophe

    CHECK(Score("long sword", "long sword", false) == 0);
    CHECK(Score("long", "long sword", false) == 1);
    CHECK(Score("sword long", "long sword", false) == 2);
    CHECK(Score("sw", "long sword", false) == 2);
    CHECK(Score("sword", "broadsword", false) == 3);
    CHECK(Score("axe", "long sword", false) == -1);
    CHECK(Score("lonh sword", "long sword", false) == -1);
    CHECK(Score("lonh sword", "long sword", true) == 4);
    CHECK(Score("swrod", "long sword", true) == 4);   // swapped
    CHECK(Score("havel", "havels greatshield", false) == 1);
    CHECK(Score("havels", "havels ring", false) == 1);
    CHECK(Score("ax", "axe", true) == 1);
    CHECK(Score("xyz", "axe", true) == -1);  // short words get no slip

    auto names = Folded({"Dagger", "Long Sword", "Broadsword", "Bastard Sword", "Sword of Avowal", "Swordgrass", "Shortsword"});
    auto r = Rank("sword", names);
    // starts-with (Sword of Avowal, Swordgrass) first, then word starts (Long Sword, Bastard Sword), then inside.
    std::vector<int> want = {4, 5, 1, 3, 2, 6};
    CHECK(r == want);
    CHECK(Rank("", names).size() == names.size());
    CHECK(Rank("dagger", names) == std::vector<int>{0});
    CHECK(Rank("bastrd", names) == std::vector<int>{3});  // slip only because nothing matched exactly
    CHECK(Rank("zzz", names).empty());

    // PlanJump: grid of 5.
    Jump j = PlanJump(12, 40, 5, 0);
    CHECK(j.neighbor == 11 && j.dx == 1 && j.dy == 0);
    j = PlanJump(10, 40, 5, 3);
    CHECK(j.neighbor == 11 && j.dx == -1);
    j = PlanJump(10, 11, 5, 3);  // last item, alone in its row
    CHECK(j.neighbor == 5 && j.dy == 1);
    j = PlanJump(0, 1, 5, -1);
    CHECK(j.neighbor == -1);
    j = PlanJump(7, 40, 5, 7);
    CHECK(j.neighbor == -1);
    j = PlanJump(0, 40, 1, 20);  // list
    CHECK(j.neighbor == 1 && j.dy == -1);
    j = PlanJump(30, 40, 1, 2);
    CHECK(j.neighbor == 29 && j.dy == 1);

    // The view jump: DS3's grid (5 columns, 5 rows shown), DSR's list (1 column, 4 rows).
    ViewJump v = PlanViewJump(367, 368, 5, 0, 5, 0);  // far below: neighbour on the last row shown, then down
    CHECK(v.top == 68 && v.neighbor == 362 && v.dy == 1 && 362 / 5 == v.top + 4);
    v = PlanViewJump(0, 368, 5, 69, 5, 367);  // far above: neighbour on the first row shown, then up
    CHECK(v.top == 1 && v.neighbor == 5 && v.dy == -1);
    v = PlanViewJump(12, 368, 5, 0, 5, 0);  // on screen: as PlanJump
    CHECK(v.top == -1 && v.neighbor == 11 && v.dx == 1);
    v = PlanViewJump(20, 368, 5, 0, 5, 0);  // on screen, first column
    CHECK(v.top == -1 && v.neighbor == 21 && v.dx == -1);
    v = PlanViewJump(1021, 1022, 1, 0, 4, 0);
    CHECK(v.top == 1017 && v.neighbor == 1020 && v.dy == 1);
    v = PlanViewJump(511, 1022, 1, 1018, 4, 1021);
    CHECK(v.top == 512 && v.neighbor == 512 && v.dy == -1);
    v = PlanViewJump(2, 1022, 1, 0, 4, 0);
    CHECK(v.top == -1 && v.neighbor == 1 && v.dy == 1);
    v = PlanViewJump(0, 1022, 1, 0, 4, 3);
    CHECK(v.top == -1 && v.neighbor == 1 && v.dy == -1);

    int row = 0, col = 0;
    CHECK(BoardFind('k', row, col) && row == 1 && col == 0);
    CHECK(BoardFind(' ', row, col) && Board()[row][col] == kSpaceKey);
    row = 0, col = 0;
    BoardStep(row, col, -1, 0);
    CHECK(row == 0 && col == 9);
    BoardStep(row, col, 0, -1);
    CHECK(row == 3 && col == 9 && Board()[row][col] == kDoneKey);

    std::printf("%s: %d passed, %d failed\n", g_fail ? "FAIL" : "PASS", g_pass, g_fail);
    return g_fail ? 1 : 0;
}
