// g++ -std=c++17 -I../src inv_live_model_test.cpp ../src/inv_live_model.cpp -o /tmp/inv_live_model_test && /tmp/inv_live_model_test
#include "inv_live_model.h"

#include <cstdio>

using namespace autoboot::inv_live;

static int g_fail = 0;
#define CHECK(c) do { if (!(c)) { std::printf("FAIL line %d: %s\n", __LINE__, #c); g_fail++; } } while (0)

int main() {
    Item estus{false, 4, 201, 5, 0}, sword{true, 0, 200000, 1, 0}, ds2{false, 0, 1200000, 1, 3 | (2 << 8)};
    CHECK(Record(estus) == "h:4:201:5:0");
    CHECK(Record(sword) == "b:0:200000:1:0");
    CHECK(Record(ds2) == "h:0:1200000:1:515");

    // 450 items at 200 a line: begin, 3 lines (200, 200, 50), end.
    std::vector<Item> many;
    for (uint32_t k = 0; k < 450; k++) many.push_back({k % 2 == 1, 4, 1000 + k, k, 0});
    auto m = Messages("dsr", 7, many, true);
    CHECK(m.size() == 5);
    CHECK(m[0].size() == 5 && m[0][0] == "inv_begin" && m[0][1] == "dsr" && m[0][2] == "7" && m[0][3] == "450" && m[0][4] == "1");
    CHECK(m[1][0] == "inv" && m[1][2] == "7");
    size_t commas = 0;
    for (char c : m[1][3]) commas += c == ',';
    CHECK(commas == 199);
    CHECK(m[1][3].rfind("h:4:1000:0:0,b:4:1001:1:0,", 0) == 0);
    CHECK(m[3][3] == [&] { std::string s; for (uint32_t k = 400; k < 450; k++) { if (k > 400) s += ','; s += Record(many[k]); } return s; }());
    CHECK(m[4].size() == 3 && m[4][0] == "inv_end" && m[4][2] == "7");

    // Empty inventory: begin and end only; box unknown says 0.
    auto e = Messages("ds2", 1, {}, false);
    CHECK(e.size() == 2 && e[0][3] == "0" && e[0][4] == "0" && e[1][0] == "inv_end");

    // The hash follows every field and the box flag.
    std::vector<Item> a{estus, sword}, b{estus, sword};
    CHECK(Hash(a, true) == Hash(b, true));
    CHECK(Hash(a, true) != Hash(a, false));
    b[0].qty = 4;
    CHECK(Hash(a, true) != Hash(b, true));
    b = a;
    b[1].box = false;
    CHECK(Hash(a, true) != Hash(b, true));
    b = a;
    std::swap(b[0], b[1]);
    CHECK(Hash(a, true) != Hash(b, true));

    CHECK(DsrEntryIndex(3, 10, 5, true) == 3 && DsrEntryIndex(3, 10, 5, false) == -1);
    CHECK(DsrEntryIndex(7, 10, 5, false) == 7 && DsrEntryIndex(10, 10, 5, false) == -1);

    std::printf(g_fail ? "%d FAILED\n" : "inv_live_model: all passed\n", g_fail);
    return g_fail ? 1 : 0;
}
