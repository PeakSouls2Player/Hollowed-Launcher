// Tests the death recap's pure part without Windows or a game:
//   g++ -std=c++17 -Isrc test/deathrecap_test.cpp src/deathrecap_model.cpp -o /tmp/drt && /tmp/drt  (exit 0 = pass)
#include <cstdio>
#include <string>
#include <vector>

#include "deathrecap.h"

using namespace autoboot::deathrecap;

static int g_failed = 0;
#define CHECK(x) do { if (!(x)) { printf("FAIL line %d: %s\n", __LINE__, #x); g_failed++; } } while (0)

static std::vector<Sample> Trace(const std::vector<Hit>& hits, int maxHp, uint64_t from) {
    std::vector<Sample> s{{from, maxHp}};
    for (const auto& h : hits) s.push_back({h.at, h.hpAfter});
    return s;
}

int main() {
    // enemies.txt
    auto foes = ParseEnemies(
        "# comment\r\n"
        "e 10 0 10 0 Lothric Knight\r\n"
        "e 12.5 0.5 9 0 Hollow Soldier\n"
        "e 100 0 100 1 Vordt of the Boreal Valley\n"
        "e 1 2 3 0   \n"
        "x 1 2 3 0 Nope\n"
        "e bad line\n"
        "e 0 50 0 0 Skeleton Wheel\n");
    CHECK(foes.size() == 4);
    CHECK(foes[0].name == "Lothric Knight" && !foes[0].boss && foes[0].x == 10);
    CHECK(foes[2].boss && foes[2].name == "Vordt of the Boreal Valley");

    // Nearest foe: the nearer of two within 20 m.
    const Placed* f = NearestFoe(foes, 12, 0, 9.5f);
    CHECK(f && f->name == "Hollow Soldier");
    // Too far across, and the one 50 m up does not count.
    CHECK(NearestFoe(foes, 40, 0, 40) == nullptr);
    CHECK(NearestFoe(foes, 0, 0, 0) == nullptr || NearestFoe(foes, 0, 0, 0)->name != "Skeleton Wheel");
    // In the boss's arena, the boss wins over a nearer ordinary enemy.
    foes.push_back({90, 0, 95, false, false, "Pus of Man", ""});
    // A friendly NPC is never named, even standing right where you fell.
    auto npcs = ParseEnemies("e 0 0 0 2 Irina of Carim\ne 5 0 0 0 Hollow Soldier\n");
    CHECK(npcs.size() == 2 && npcs[0].friendly && !npcs[0].boss);
    f = NearestFoe(npcs, 1, 0, 0);
    CHECK(f && f->name == "Hollow Soldier");
    npcs.pop_back();
    CHECK(NearestFoe(npcs, 1, 0, 0) == nullptr);
    CHECK(NearestFoe(npcs, 0, 0, 0) == nullptr);
    f = NearestFoe(foes, 92, 0, 96);
    CHECK(f && f->name == "Vordt of the Boreal Valley" && f->boss);
    // DS2: a Memory's boss sits under Majula in the same frame; "m <map>" sections keep it out of Majula's recap.
    auto ds2 = ParseEnemies("e 50 0 50 0 Unsectioned\nm m10_04_00_00\ne 15 6 -10 0 Hollow Infantry\n"
                            "m m10_25_00_00\ne 6.82 -16.72 -13.22 1 Aava, the King's Pet\n");
    CHECK(ds2.size() == 3 && ds2[0].map.empty() && ds2[1].map == "m10_04_00_00" && ds2[2].map == "m10_25_00_00");
    f = NearestFoe(ds2, 10.5f, 5.9f, -16.3f, "m10_04_00_00");
    CHECK(f && f->name == "Hollow Infantry");
    f = NearestFoe(ds2, 10.5f, 5.9f, -16.3f, "m10_25_00_00");
    CHECK(f && f->name == "Aava, the King's Pet");
    f = NearestFoe(ds2, 10.5f, 5.9f, -16.3f);  // map unknown: every entry counts, as before
    CHECK(f && f->name == "Aava, the King's Pet");
    f = NearestFoe(ds2, 48, 0, 48, "m10_04_00_00");  // entries without a section always count
    CHECK(f && f->name == "Unsectioned");

    // One big blow from full HP.
    {
        std::vector<Hit> hits{{10000, 700, 0}};
        Recap r = Build(hits, Trace(hits, 700, 5000), 10000, 700, 0);
        CHECK(r.cause == Cause::OneBlow);
        CHECK(r.total == 700 && r.finalBlow == 700 && r.biggest == 700 && r.hitCount == 1);
        CHECK(r.fromFull && r.fightMs == 0);
    }
    // A combo: three hits in the last 2.5 s, after an earlier one; an old hit 20 s before is another fight.
    {
        std::vector<Hit> hits{{1000, 100, 600}, {21000, 150, 550}, {28000, 200, 350}, {29000, 200, 150}, {30000, 150, 0}};
        Recap r = Build(hits, Trace(hits, 700, 0), 30000, 700, 0);
        CHECK(r.hitCount == 4);
        CHECK(r.total == 700);
        CHECK(r.cause == Cause::Combo);
        CHECK(r.fightMs == 9000);
        CHECK(r.hits.size() == 4 && r.hits.front().at == 21000 && r.hits.back().at == 30000);
        CHECK(!r.trace.empty() && r.trace.front().at >= 19500);
    }
    // A slow fight: hits seconds apart.
    {
        std::vector<Hit> hits{{10000, 300, 400}, {15000, 200, 200}, {20000, 200, 0}};
        Recap r = Build(hits, Trace(hits, 700, 0), 20000, 700, 0);
        CHECK(r.cause == Cause::Slain);
        CHECK(r.fromFull && r.fightMs == 10000);
    }
    // Poison: many small ticks.
    {
        std::vector<Hit> hits;
        int hp = 100;
        for (uint64_t t = 1000; hp > 0; t += 1000) {
            int d = hp >= 10 ? 10 : hp;
            hp -= d;
            hits.push_back({t, d, hp});
        }
        Recap r = Build(hits, Trace(hits, 700, 0), hits.back().at, 700, 0);
        CHECK(r.cause == Cause::Lingering);
        CHECK(r.hitCount == 10 && r.hits.size() == kMaxHits);
    }
    // A fall: the final drop after falling 25 m.
    {
        std::vector<Hit> hits{{5000, 50, 650}, {9000, 650, 0}};
        Recap r = Build(hits, Trace(hits, 700, 0), 9000, 700, 25);
        CHECK(r.cause == Cause::Fall);
        // Falling 3 m is not a fall death.
        CHECK(Build(hits, Trace(hits, 700, 0), 9000, 700, 3).cause == Cause::OneBlow);
    }
    // No hits at all (HP set to zero at once): nothing to show but the cause.
    {
        Recap r = Build({}, {{1000, 700}}, 2000, 700, 0);
        CHECK(r.hitCount == 0 && r.total == 0 && r.cause == Cause::Slain);
    }
    CHECK(std::string(CauseText(Cause::Fall)) == "Fell to your death");
    if (g_failed) printf("%d FAILED\n", g_failed); else printf("deathrecap_test: all passed\n");
    return g_failed ? 1 : 0;
}
