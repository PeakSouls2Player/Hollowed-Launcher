#pragma once
// The overlay's state, free of Windows and ImGui so it can be tested on its own
// (test/overlay_model_test.cpp).
#include <cstdint>
#include <string>
#include <utility>
#include <vector>

namespace autoboot {
namespace overlay {

// A bonfire the launcher says this character has lit, in any of the three games.
struct Destination {
    std::string game;  // dsr | ds2 | ds3
    int id = 0;        // DS3 BonfireWarpParam row id, DS2 / DSR bonfire id
    std::string name;
    std::string area;
    int tier = 0;      // area tier 1-10 from the balance work, 0 = unknown
};

struct Character {
    bool known = false;
    std::string name;
    int level = 0;
    int tier = 0;  // the tier this character is suited to, 0 = unknown
    std::vector<std::string> lines;  // short summary lines for the Character tab
};

// Animation ids that mean "seated at a bonfire", e.g. "68000-68999,69001".
struct AnimRanges {
    std::vector<std::pair<int, int>> ranges;
    static AnimRanges Parse(const std::string& text);
    bool Contains(int anim) const;
};

// Seated as soon as a seated animation shows; standing again only after leaveMs without
// one, so the short gaps between the sit, idle and menu animations do not flicker.
class RestTracker {
public:
    RestTracker(AnimRanges ranges, uint64_t leaveMs) : ranges_(std::move(ranges)), leaveMs_(leaveMs) {}
    // Returns true when Resting() changed.
    bool Update(int anim, uint64_t nowMs);
    bool Resting() const { return resting_; }

private:
    AnimRanges ranges_;
    uint64_t leaveMs_;
    bool resting_ = false;
    uint64_t lastSeatedMs_ = 0;
};

struct AreaGroup {
    std::string area;
    int tier = 0;
    std::vector<const Destination*> bonfires;
};

struct GameGroup {
    std::string game;
    bool current = false;
    std::vector<AreaGroup> areas;
};

const char* GameTitle(const std::string& game);       // "Dark Souls II: Scholar of the First Sin"
const char* GameShortTitle(const std::string& game);  // "Dark Souls II", for sentences

class Model {
public:
    explicit Model(std::string currentGame) : currentGame_(std::move(currentGame)) {}

    // One message from the launcher, already split on tabs. Unknown messages are ignored.
    void Apply(const std::vector<std::string>& message);

    const std::vector<Destination>& Destinations() const { return destinations_; }
    const Character& CurrentCharacter() const { return character_; }
    const std::string& CurrentGame() const { return currentGame_; }

    // The current game first, then DS3, DS2, DSR; areas in the order the launcher sent them.
    std::vector<GameGroup> Grouped() const;

    // Set by a "quitout" message; the overlay acts on it once and clears it.
    bool TakeQuitRequest();
    // Set by a "toast" message.
    std::string TakeToast();

    // "launcher <pid> <capabilities>": the launcher says who it is. With the "overlay"
    // capability, F1 shows the launcher itself over the game instead of the built-in panel.
    unsigned long LauncherPid() const { return launcherPid_; }
    bool LauncherOverlay() const { return launcherOverlay_; }
    void ForgetLauncher() { launcherPid_ = 0, launcherOverlay_ = false; }
    // Set by "overlay_close": the player went back to the game from the launcher.
    bool TakeCloseRequest();

private:
    std::string currentGame_;
    std::vector<Destination> destinations_, incoming_;
    bool receiving_ = false;
    Character character_;
    bool quitRequested_ = false;
    std::string toast_;
    unsigned long launcherPid_ = 0;
    bool launcherOverlay_ = false;
    bool closeRequested_ = false;
};

}  // namespace overlay
}  // namespace autoboot
