#pragma once
#include <cstdint>
#include <string>
#include <vector>

#include "games.h"

struct ImFont;

namespace autoboot {
namespace deathrecap {

// After the player dies, a card under the minimap says what most likely killed them and the damage they took: the
// hits of the fatal fight (amount, when), the biggest and the final blow, an HP trace, and how it ended (one blow, a
// combo, a fall, a lingering effect). It only reads game memory and draws; it never pauses the game or takes input.
//
// HP is sampled about 60 times a second on its own thread (each game's HP field: deathrecap.cpp). The likely killer is
// the placed enemy (boss first) nearest to where the player died, from enemies.txt next to the minimap files, which the
// launcher writes from the player's own install (Core Maps/EnemyPlacements.cs); without that file the card has no name.
// [deathrecap] enabled=0 in dscboot.ini turns it off; seconds = how long it stays after the respawn (default 6).

bool Enabled();  // reads the ini once

// Starts the sampler thread once (overlay thread, after the Present hook is in).
void Start(GameId game);

// ---------------------------------------------------------------------------------------------
// The pure part, unit-testable without a game.

struct Hit {
    uint64_t at = 0;     // ms (GetTickCount64)
    int amount = 0;      // HP lost in this step
    int hpAfter = 0;
};

struct Sample {
    uint64_t at = 0;
    int hp = 0;
};

struct Placed {
    float x = 0, y = 0, z = 0;
    bool boss = false;
    bool friendly = false;  // a questline NPC or merchant: never named
    std::string name;
    std::string map;        // the "m <map>" section it was listed under ("" = none)
};

enum class Cause { Slain, OneBlow, Combo, Fall, Lingering };

struct Recap {
    uint64_t diedAt = 0;
    int maxHp = 0;
    int total = 0;          // damage taken in the fight
    int biggest = 0;
    int finalBlow = 0;
    int hitCount = 0;       // hits in the fight (hits keeps only the latest kMaxHits)
    uint64_t fightMs = 0;   // from the first hit of the fight to death
    bool fromFull = false;  // HP was full when the fight began
    Cause cause = Cause::Slain;
    std::string killer;     // empty: unknown
    bool killerIsBoss = false;
    std::vector<Hit> hits;        // the fight's hits, oldest first (at most kMaxHits, the latest)
    std::vector<Sample> trace;    // HP over the fight, for the graph
    int deaths = 0;               // deaths this session, this one included
};

constexpr size_t kMaxHits = 8;

// enemies.txt lines "e x y z kind name" (kind 0 enemy, 1 boss, 2 friendly NPC), each under the latest "m <map>" line
// if any (DS2: its Memories and DLC maps overlap Drangleic's frame near the origin); '#' lines and anything else are
// skipped.
std::vector<Placed> ParseEnemies(const std::string& text);

// The likely killer near (x, y, z): a boss within 60 m across and 25 m up or down, else the nearest enemy within
// 20 m across and 8 m up or down. Friendly NPCs are never named. With a map (minimap::CurrentMapId), entries listed
// under another map are skipped; entries without a map always count. nullptr when none.
const Placed* NearestFoe(const std::vector<Placed>& foes, float x, float y, float z, const std::string& map = "");

// Builds the recap from the hits and samples before death. The fight starts after the last 8 s without a hit, at most
// 45 s before death. dropBefore = how far the player fell in the 4 s before death (metres, <= 0: did not fall or unknown).
Recap Build(const std::vector<Hit>& hits, const std::vector<Sample>& samples, uint64_t diedAt, int maxHp, float dropBefore);

const char* CauseText(Cause cause);

// Render thread, inside an ImGui frame: draws the card while it is due. top = where the card's top may start
// (under the minimap). Returns false when there is nothing to draw.
bool Wanted();
void Draw(ImFont* titleFont, ImFont* bodyFont, float top);

// The card itself (deathrecap_card.cpp, ImGui only, so test/deathrecap_render.cpp draws it without a game).
// alpha 0..1 fades the whole card; game = "dsr" | "ds2" | "ds3" picks the accent.
void DrawCard(const Recap& recap, const char* game, float alpha, ImFont* titleFont, ImFont* bodyFont, float top);

}  // namespace deathrecap
}  // namespace autoboot
