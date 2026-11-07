#pragma once
// The DS1 / DS2 / DS3 pages drawn over a game's own bonfire travel menu, free of Windows and ImGui so they can be
// tested on their own (test/travel_tabs_test.cpp). Michael, 2026-11-04: "in game the bonfire travel menus need to have
// pages for ds1 ds2 and ds3"; only for the shared cross-game character.
//
// The current game's page is the game's own list, untouched. Another game's page lists that game's lit bonfires (the
// launcher's "dest" lines, overlay::Model) by area; picking one sends "travel <game> <id>" and the launcher runs the
// trip (quiet save, quit or close, its loading screen, boot with warp_bonfire, reveal at the bonfire).
#include <string>
#include <vector>

#include "overlay_model.h"

namespace autoboot {
namespace travel_tabs {

// What the launcher says about this boot (dscboot.ini [overlay] cross_mode / shared_slot).
struct Session {
    bool crossMode = false;  // a Collection (Cross Mode) boot of the shared character
    int sharedSlot = -1;     // the save slot that holds it (0-based), -1 = not told
};

// The pages show only when all of these hold: the game's own travel menu is open, the launcher said this is a Cross
// Mode session, the launcher is connected (it runs the trip), and the loaded character is the shared one. loadedSlot
// is the slot the game has loaded, -1 when it cannot be read; then the launcher's word is relied on.
bool ShouldShow(const Session& session, bool pipeConnected, bool travelMenuOpen, int loadedSlot);

// "dsr" -> "DS1"... for the tab captions.
const char* TabCaption(const std::string& game);

// The keyboard keys that page the tabs (the pad's LB / RB), Windows virtual-key codes. They must never also be a game
// action: Q / E were (2026-11-05: in DSR's menus E confirms and Q goes back, so E on DSR's own Warp page would both page
// and pick). Each game's default is a pair its default keyboard layout leaves unbound ([ and ]); [travel]
// <game>_page_keys overrides it ("[ ]", "pageup pagedown", "z x"...). While the tabs show, the overlay swallows them.
struct PageKeys {
    int prev = 0;  // LB
    int next = 0;  // RB
};
PageKeys DefaultPageKeys(const std::string& game);
// "a b" (two key names, KeyByName) -> keys; false when either is unknown or both are the same.
bool ParsePageKeys(const std::string& text, PageKeys& out);
// A key name (letters, digits, "[" "]" ";" "'" "," "." "/" "-" "=" "`", pageup, pagedown, home, end, insert, delete,
// f1-f12) -> virtual-key code; 0 when unknown.
int KeyByName(const std::string& name);
// The key's caption for the strip's hint ("[", "PgUp", "F5"...).
std::string KeyCaption(int vk);
// The keys each game's default keyboard layout uses in the world and its menus (move, camera, attack, interact,
// confirm / back, menu, item and spell switching, gestures...). Paging keys must avoid all of them
// (test/travel_tabs_test.cpp).
const std::vector<int>& DefaultGameKeys(const std::string& game);

// Self-test only: [selftest] travel_pick_<game> = "<target game> <id>[,<id>...]" (cross-travel acceptance runs). Never
// read for production play: false (nothing to pick) unless selfTestOn, the travel self-test switch ([selftest] travel = 1),
// whatever raw holds. Also false for an unknown game or no id.
struct PickSetting {
    std::string target;    // "dsr", "ds2" or "ds3"
    std::vector<int> ids;  // in order of preference
};
bool ParsePickSetting(bool selfTestOn, const std::string& raw, PickSetting& out);

// Collection play loaded another character than the trip's: only with a Cross Mode session the launcher wrote (cross_mode
// and a known shared_slot) and a readable loaded slot (0-9) that differs. A test boot that forces Cross Mode has no
// shared slot, and an unreadable slot (-1) never counts, so neither ever closes a game. dscboot then closes the game at
// once, before it can save over the wrong character (travel_tabs.cpp GuardLoadedCharacter).
bool WrongCharacterLoaded(bool crossMode, int sharedSlot, int loadedSlot);

struct Row {
    bool header = false;  // an area name
    std::string text;
    int id = -1;          // the bonfire id the boot warps to (header: -1)
};

class Tabs {
public:
    explicit Tabs(std::string currentGame);

    // The menu opened: the current game's page, nothing selected.
    void Reset();
    // LB / Q = -1, RB / E = +1; the three pages wrap around (DS1, DS2, DS3).
    void Step(int dir);
    const std::string& PageGame() const { return pages_[page_]; }
    // The current game's page: the game's own list shows and gets the input.
    bool NativePage() const { return pages_[page_] == current_; }

    // The page's rows: area headers in the order the launcher sent them, each followed by its lit bonfires.
    std::vector<Row> Rows(const overlay::Model& model) const;
    // Up / down: the next bonfire row in that direction (headers skipped); the first move selects the first bonfire.
    void Move(int dir, const overlay::Model& model);
    int Selected() const { return selected_; }  // a bonfire id, -1 = none

    // Confirm on another game's page: the "travel" message for the launcher; empty when there is nothing to send.
    std::vector<std::string> Pick(const overlay::Model& model) const;

private:
    std::vector<std::string> pages_{"dsr", "ds2", "ds3"};
    std::string current_;
    int page_ = 0;
    int selected_ = -1;
    int Home() const;
};

}  // namespace travel_tabs
}  // namespace autoboot
