#pragma once
#include <cstdint>

namespace autoboot {
namespace title_exit {

// What the overlay loop knows each tick (overlay.cpp, every 100 ms).
struct Tick {
    bool inWorld = false;    // a player character exists
    bool atTitle = false;    // the game's own title signal (DSR: in-game time 0 or no GameDataMan)
    bool quitAsked = false;  // the launcher asked for this quit (a trip): its own at_title answer covers it
    uint64_t now = 0;        // ms
};

// The player left the world for the title screen by the game's own menu (System > Quit Game), not on a trip the
// launcher asked for. Fires once per stay at the title, after the title signal held for kHoldMs with no player:
// a load screen between areas also has no player, but keeps its in-game time. Ready again once a player is back.
class Watch {
public:
    static constexpr uint64_t kHoldMs = 1500;

    // DS2 has no in-game-time signal: a longer hold rides out a gap between two loading phases.
    explicit Watch(uint64_t holdMs = kHoldMs) : holdMs_(holdMs) {}

    // True on the one tick the launcher should be told.
    bool Update(const Tick& t) {
        if (t.inWorld) {
            wasInWorld_ = true;
            fired_ = false;
            since_ = 0;
            return false;
        }
        if (t.quitAsked) { wasInWorld_ = false; since_ = 0; return false; }
        if (!wasInWorld_ || fired_ || !t.atTitle) { since_ = 0; return false; }
        if (!since_) since_ = t.now ? t.now : 1;
        if (t.now - since_ < holdMs_) return false;
        fired_ = true;
        wasInWorld_ = false;
        return true;
    }

private:
    uint64_t holdMs_;
    bool wasInWorld_ = false;
    bool fired_ = false;
    uint64_t since_ = 0;
};

}  // namespace title_exit
}  // namespace autoboot
