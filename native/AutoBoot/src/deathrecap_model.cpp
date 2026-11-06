// The death recap's pure part: enemies.txt, the likely killer, and the recap built from HP samples (deathrecap.h).
// No Windows or game code here: test/deathrecap_test.cpp builds it with any C++17 compiler.
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <sstream>

#include "deathrecap.h"

namespace autoboot {
namespace deathrecap {

std::vector<Placed> ParseEnemies(const std::string& text) {
    std::vector<Placed> out;
    std::istringstream in(text);
    std::string line, map;
    while (std::getline(in, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line.size() > 2 && line[0] == 'm' && line[1] == ' ') {
            map = line.substr(2);
            while (!map.empty() && map.back() == ' ') map.pop_back();
            continue;
        }
        if (line.size() < 2 || line[0] != 'e' || line[1] != ' ') continue;
        Placed p;
        p.map = map;
        int boss = 0, used = 0;
        if (sscanf(line.c_str() + 2, "%f %f %f %d %n", &p.x, &p.y, &p.z, &boss, &used) < 4 || used <= 0) continue;
        p.boss = boss == 1;
        p.friendly = boss == 2;
        p.name = line.substr(2 + used);
        while (!p.name.empty() && p.name.back() == ' ') p.name.pop_back();
        if (p.name.empty() || !std::isfinite(p.x) || !std::isfinite(p.y) || !std::isfinite(p.z)) continue;
        out.push_back(std::move(p));
    }
    return out;
}

const Placed* NearestFoe(const std::vector<Placed>& foes, float x, float y, float z, const std::string& map) {
    const Placed* best = nullptr;
    float bestD = 0;
    // Another map's entry can sit at the same coordinates (DS2's Memories near Majula), so only this map's count.
    auto here = [&](const Placed& f) { return map.empty() || f.map.empty() || f.map == map; };
    // A boss whose arena holds the player wins over a nearer ordinary enemy (adds, or one standing at the fog gate).
    for (const auto& f : foes) {
        if (!f.boss || !here(f)) continue;
        float d = std::hypot(f.x - x, f.z - z);
        if (d <= 60 && std::fabs(f.y - y) <= 25 && (!best || d < bestD)) best = &f, bestD = d;
    }
    if (best) return best;
    for (const auto& f : foes) {
        if (f.boss || f.friendly || !here(f)) continue;
        float d = std::hypot(f.x - x, f.z - z);
        if (d <= 20 && std::fabs(f.y - y) <= 8 && (!best || d < bestD)) best = &f, bestD = d;
    }
    // Friendly NPCs are never named: one standing near where you fell almost never dealt the blow.
    return best;
}

const char* CauseText(Cause cause) {
    switch (cause) {
        case Cause::OneBlow: return "Felled in a single blow";
        case Cause::Combo: return "Caught in a flurry of blows";
        case Cause::Fall: return "Fell to your death";
        case Cause::Lingering: return "Worn down by a lingering effect";
        default: return "Slain in battle";
    }
}

Recap Build(const std::vector<Hit>& hits, const std::vector<Sample>& samples, uint64_t diedAt, int maxHp, float dropBefore) {
    Recap r;
    r.diedAt = diedAt;
    r.maxHp = maxHp;
    // The fight: walk back from death while hits keep coming within 8 s of each other, at most 45 s.
    const uint64_t kGap = 8000, kMax = 45000;
    std::vector<Hit> fight;
    uint64_t prev = diedAt;
    for (auto it = hits.rbegin(); it != hits.rend(); ++it) {
        if (it->at > diedAt) continue;
        if (prev - it->at > kGap || diedAt - it->at > kMax) break;
        fight.push_back(*it);
        prev = it->at;
    }
    std::reverse(fight.begin(), fight.end());
    for (const auto& h : fight) {
        r.total += h.amount;
        r.biggest = std::max(r.biggest, h.amount);
    }
    if (!fight.empty()) {
        r.finalBlow = fight.back().amount;
        r.fightMs = diedAt - fight.front().at;
        // HP before the first hit of the fight.
        r.fromFull = maxHp > 0 && fight.front().hpAfter + fight.front().amount >= maxHp;
    }
    uint64_t from = fight.empty() ? (diedAt > 3000 ? diedAt - 3000 : 0) : fight.front().at;
    from = from > 1500 ? from - 1500 : 0;  // a little HP before the first hit, so the graph starts level
    for (const auto& s : samples)
        if (s.at >= from && s.at <= diedAt) r.trace.push_back(s);

    // How it ended.
    int recentSmall = 0;
    size_t n = fight.size();
    for (size_t i = n > 5 ? n - 5 : 0; i < n; i++)
        if (maxHp > 0 && fight[i].amount * 100 <= maxHp * 4) recentSmall++;
    int inFinal2_5s = 0;
    for (const auto& h : fight)
        if (diedAt - h.at <= 2500) inFinal2_5s++;
    bool finalSmall = n > 0 && maxHp > 0 && fight.back().amount * 100 <= maxHp * 4;
    if (dropBefore >= 10 && (n == 0 || fight.back().amount * 100 >= maxHp * 15 || diedAt - fight.back().at < 600))
        r.cause = Cause::Fall;
    else if (finalSmall && recentSmall >= 3)
        r.cause = Cause::Lingering;
    else if (n > 0 && maxHp > 0 && r.finalBlow * 100 >= maxHp * 50 && (n == 1 || diedAt - fight[n - 2].at > 3000))
        r.cause = Cause::OneBlow;
    else if (inFinal2_5s >= 3)
        r.cause = Cause::Combo;
    else
        r.cause = Cause::Slain;

    r.hitCount = static_cast<int>(fight.size());
    if (fight.size() > kMaxHits) fight.erase(fight.begin(), fight.end() - kMaxHits);
    r.hits = std::move(fight);
    return r;
}

}  // namespace deathrecap
}  // namespace autoboot
