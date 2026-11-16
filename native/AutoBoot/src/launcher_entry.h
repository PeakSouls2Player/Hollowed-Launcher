#pragma once
#include <windows.h>
#include <string>
#include <vector>

#include "games.h"

namespace autoboot {

// "Open launcher" next to the game's own start menu (the one Start / Menu opens), drawn by the
// overlay (overlay.cpp). Whether that menu is open is read from the game itself: the menu's class
// is found by its RTTI name in the executable, and every slot of its vtable is wrapped in a tiny
// counter thunk. Calls into those methods happen only while the menu exists and runs, so "the
// counters moved in the last few frames" means "the start menu is up".
//
// [launcher_entry] in dscboot.ini, or in dscboot-local.ini next to it (the launcher rewrites
// dscboot.ini before every start, never dscboot-local.ini; its keys win):
//   enabled = 1           the entry and its pad button
//   probe = 0             1: log each watched class's per-slot call counts once a second while they move
//   pad_button = LS       a button the start menus do not use (LS = L3, the left stick click)
//   ds3_classes / dsr_classes / ds2_classes   the start menu's RTTI names (comma separated); DS2: FeGroupInGameTopSelect
//   ds3_travel_classes / dsr_travel_classes / ds2_travel_classes   the game's own bonfire travel menu, watched the same
//                         way (DS3 WarpSelectDialog@AppMenu, DSR FrpgMenuDlgWarp@NS_FRPG; DS2
//                         FeGroupTestBonfireTransitionTop, the area list, from the 2026-11-05 travel probe)
//   ds3_cover_classes / dsr_cover_classes / ds2_cover_classes   the start menu's child pages (Inventory, Equipment,
//                         Status...): while one runs the top window still ticks under it, but the plate hides
//                         (DS3 EquipTopMenuWindow, GaitemInventoryMenu, ...; DSR FrpgMenuDlgEquipment, ...; DS2
//                         FeGroupInGameMenuEquipTop). Empty: off
//   ds3_travel_slots / dsr_travel_slots / ds2_travel_slots  only these slots of the travel classes count (empty:
//                         all but ignore_slots)
//   ds3_travel_latch / dsr_travel_latch / ds2_travel_latch = 0   1: the travel signal opens only within 3 s of a
//                         confirm (pad A, Enter or E) our hooks saw, and closes when the signal itself does
//   ds3_probe / dsr_probe / ds2_probe        extra classes only logged with probe = 1 (DS2: the in-game menu's Fe*
//                         scenes and groups, for the slot that runs only while the menu is up: scratch pickslot.ps1)
//   ds2_field = ctx       DS2 only, off by default: the start menu is open while [FeSceneInGameMenu + 0x18] + 0x1C is 0
//                         and + 0x20 is set; off at once on the menu's own close input (pad B / START, Esc), and
//                         while the launcher is up, until the field reads closed (it lags a close by ~3.5 s)
//   ds2_field = mask:<hex> DS2 only, off by default: the start menu is open while any of those child groups of
//                         FeSceneInGameMenu is active (bit i = group i's byte at +0x1E); probe = 1 logs the bits
//   ignore_slots = 0      vtable slots that do not count (0: the destructor)
//   ds3_slots / dsr_slots / ds2_slots  only these slots of the start menu classes count (a Draw slot, say);
//                         DS2 default 34 (real slot probe 2026-11-05)
//   ds3_latch / dsr_latch / ds2_latch = 0 (DS2: 1)  1: the signal opens only after a START or Esc seen by our hooks while it was
//                         closed (within 3 s), and closes on the next START / Esc or when the signal itself does.
//                         A class or field that also runs in the world then cannot show the plate by itself.
//   hold_ms = 250         the menu counts as open this long after the last call (its code pauses between frames; at
//                         120 the travel signal blinked closed, nativeui travel1 2026-11-16). The entries do not
//                         wait for it to close: they leave on the menu's own close input (native_ui.h PresenceAlpha)
//   x, y                  where the entry sits, as fractions of the game's screen (default: next to each game's menu,
//                         entry_plate.h)
// Evidence and what is still to confirm: docs/research/launcher-entry.md.
namespace entry {

struct Config {
    bool enabled = true;
    bool probe = false;
    WORD padButton = 0x0040;  // XINPUT_GAMEPAD_LEFT_THUMB
    std::string classes;
    std::string probeClasses;
    std::string travelClasses;  // <game>_travel_classes: the game's own bonfire travel menu (TravelMenuOpen)
    std::string coverClasses;   // <game>_cover_classes: the start menu's child pages (Covered)
    std::string objectClasses;  // <game>_object_classes: watched only for their live objects (ActiveObjects)
    std::string field;  // <game>_field: "mask:<hex>", a field signal instead of call counts (DS2; off by default)
    std::string ignoreSlots = "0";
    std::string onlySlots;  // <game>_slots: only these vtable slots count (empty: all but ignore_slots)
    bool latch = false;     // <game>_latch = 1: open only after a START (or Esc) our hooks saw (MenuOpen)
    std::string travelSlots;   // <game>_travel_slots: only these slots of the travel classes count
    bool travelLatch = false;  // <game>_travel_latch = 1: the travel menu opens only after a confirm our hooks saw
    DWORD holdMs = 250;
    float x = -1, y = -1;  // < 0: the game's own place (plate::DefaultAnchor)
};

const Config& Settings(GameId game);

// Overlay thread, once the player is in the world: finds the classes and wraps their vtables.
void Install(GameId game);

// Render thread, every frame: the start menu is open now (and the signal has been seen to go
// quiet at least once, so a class that runs all the time never takes over the pad button), and its top page is the
// active one (no child page: Covered).
bool MenuOpen(ULONGLONG now);

// Overlay thread: the probe's once-a-second log (only with probe = 1).
void ProbeTick(ULONGLONG now);

// The start menu counted as open on the last frame (any thread), whatever page of it is active.
bool IsOpen();
// A child page (<game>_cover_classes) was up on the last frame: MenuOpen is false then (any thread).
bool Covered();
// A child page class is watched for this game.
bool HasCover();

// The game's own bonfire travel (warp) menu is up, read by its classes' calls like the start menu ([launcher_entry]
// <game>_travel_classes). Any thread; the overlay's frame updates it (TravelTick). The cross-game travel pages
// (travel_tabs.h) and the Codex thread's resting plate read it. False until the classes are found and their calls
// have paused once (a class that ran all the time would otherwise read open in the world).
bool TravelMenuOpen();
// Render thread, every frame in the world.
void TravelTick(ULONGLONG now);

// Every watched class's calls per vtable slot so far (probe classes too), for the self-tests' own probe rounds.
struct ClassCounts {
    std::string name;
    std::vector<uint64_t> calls;
};
std::vector<ClassCounts> Counters();
// Render thread: the object a watched class's methods were last called on, when they ran in the last hold_ms and the
// object still carries the class's vtable (0 otherwise). codex_item.cpp reads DS3's item menus through it.
uintptr_t ActiveObject(const std::string& name, ULONGLONG now);
// The same for a class that can show several instances at once (DS3's FrpgMenuDlgCommonTab, the header tabs): every
// instance called since the last look, or the last one seen when none was. codex_npc.cpp reads the talk menu's tab.
std::vector<uintptr_t> ActiveObjects(const std::string& name, ULONGLONG now);
// The object classes (<game>_object_classes) that were found and wrapped.
std::vector<std::string> ObjectClasses();
// Any thread: the distinct objects among the last 64 calls on an object class (a ring the class's thunks fill, so an
// instance whose calls always come before another's is still seen) and the last one per slot; slot is the first slot
// whose latest call was on it (-1: only in the ring). Not limited by hold_ms. own: the object still carries the class's
// vtable. The others are listed too (vtable = what it carries now, 0: unreadable): a derived class's object calls the
// base vtable only inside the base's constructor and destructor (codex-links run 7: CommandSelectDialog s7/s18 at the
// talk menu's open, never found again), and a freed object carries anything.
struct SeenObject {
    uintptr_t object = 0;
    int slot = -1;
    uintptr_t vtable = 0;
    bool own = false;
};
std::vector<SeenObject> RecentObjects(const std::string& name);
// Any thread: the object (rcx) of the latest call into slot of the watched class name (0: none yet, not watched). With
// Counters() it tells which object a slot ran on, e.g. EventListDialog's deleting destructor (slot 1).
uintptr_t LastObject(const std::string& name, int slot);
// The RTTI class name of the object locator in front of vtable ("" when it isn't one), e.g. "EventListDialog".
std::string ClassNameOf(uintptr_t vtable);
// The calls so far on the watched classes whose RTTI name starts with prefix (0: none watched).
uint64_t ClassCalls(const std::string& prefix);
// The travel self-test's own probe picked the travel menu's signal ([selftest] travel_probe = 1, DS2): from now on
// only that slot of that watched class counts for TravelMenuOpen, behind the travel latch. False: not watched.
bool PickTravelSignal(const std::string& name, int slot);

// A start menu class is watched for this game (none: no plate, the pad entry is off; F1 still opens the launcher).
bool HasSignal();

// [selftest] launcher_entry = 1 (dscboot-local.ini or dscboot.ini): the overlay runs its launcher entry self-test
// once in the world (overlay.cpp, LauncherEntrySelfTest). Test-only, off by default.
bool SelfTestWanted();
// DSR: how many times the game asked for its start menu (DLConcreteConstructor<FrpgMenuDlgStartTab> slot 0) and how
// many of those got no dialog (its owner's +0x458 gate, or the allocation). 0/0 when not watched.
void StartTabCreates(unsigned long& calls, unsigned long& refused);
// [selftest] dsr_open_gate = 1 (with the self-test on): the self-test may turn the gate off for the rest of the test,
// SetOpenGate(true), after it has seen START fail with the gate as the game has it. Off at first.
bool OpenGateWanted();
void SetOpenGate(bool on);

// Test hosts only ([selftest] fake_menu = 1 in dscboot.ini, test/fakeds3_overlay.cpp): there is no game menu to
// watch, so the start menu signal is whatever the self-test sets here.
bool FakeMenu();
void SetFakeMenu(bool open);
// Test hosts only ([selftest] fake_scene = 1): the DS2 menu scene comes from the host's export dsc_fake_ds2_scene.
bool FakeScene();

// Render thread, every frame: the launcher is over the game. A field signal (ds2_field = ctx) is off while it is, and
// stays off after it until the menu reads closed, then needs a fresh open (DS2 slot 2026-11-04: the context read "open"
// again under the launcher, in an F1 round with the menu closed).
void SetLauncherShown(bool shown);

// What the game's menu reads now, latch or not (the self-test closes the real menu with this; ds2_field = ctx lags the
// close by about 3.5 s). Any other signal: IsOpen().
bool MenuReadsOpen();

}  // namespace entry
}  // namespace autoboot
