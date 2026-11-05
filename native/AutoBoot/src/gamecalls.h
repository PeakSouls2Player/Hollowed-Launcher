#pragma once
#include <cstdint>
#include <string>

#include "games.h"

namespace autoboot {

// Calls into the game's own code and reads of its live state, gated per game build.
//
// Every address here is tied to one exe build. Before anything is called, Init checks an
// anchor: the WorldChrMan static found by AOB scan must sit exactly where the build's table
// says. A patched or different exe fails that check, and every call then returns false
// instead of jumping to a wrong address. Offsets: docs/research/overlay.md.
namespace calls {

// Pass the boot thread's resolved GameState (WorldChrMan found). Safe to call repeatedly.
bool Init(const GameState& state);
bool Ready();
std::string Describe();  // the build that matched, or why none did, for the log

// The player's current animation id, or -1 when there is no player or no known offset.
int32_t CurrentAnimation();

// The player character's PlayerIns ([[WorldChrMan] + 0x80]), or 0 with no player loaded.
uintptr_t PlayerIns();
// The WorldChrMan object ([WorldChrMan]), or 0.
uintptr_t WorldChrManObject();

// Opens the game's own bonfire Travel menu. Call on the game's render thread (the overlay
// calls it from its Present hook, as practice tools do).
bool OpenTravelMenu();

// Quit to the title screen the way the system menu does: the game saves first. DS3 (known build) and DS2 SotFS.
bool QuitToTitle();

// The calls this game offers the launcher on the overlay link ("travel,quit", "quit" or none): DS3 with a known
// build; DS2 only while its game state reads "in the world" (the quit flag's anchor checks out).
std::string OfferedCalls();

// An event flag's value: 1 set, 0 clear, -1 when this build has no reader.
int EventFlag(uint32_t flag);

// Route B of bonfire boot (owned by the "Skip title screen" thread): warp the loaded
// character to a bonfire. DS3: the bonfire's entity id as the game's last-bonfire field holds
// it (Firelink Shrine 4002950). Returns false where not implemented for this game or build.
// Does not check the bonfire is lit; EventFlag on its BonfireWarpParam eventflagId does.
// raw: DS3 passes `id` to Lua_Warp as a spawn entity (no -1000); DSR and DS2 have no raw
// entity warp, so there it is still their bonfire id (the caller only skips the lit check).
bool WarpToBonfire(int id, bool raw = false);
std::string WarpFailure();  // why the last WarpToBonfire returned false

// DSR, test boots only: the game's own item get (category 0x40000000 = goods / key items). False with why.
bool DsrGiveItem(uint32_t category, uint32_t id, uint32_t quantity, std::string& why);

// Whether the bonfire is lit: 1 yes, 0 no, -1 unknown. DS3 reads `flag` (its lit flag);
// DSR looks the bonfire id up in NetBonfireDb (state 10 or more), DS2 in its bonfire level
// table (level above 0); both ignore `flag`.
int BonfireLit(int id, uint32_t flag);
// What the last BonfireLit read underneath, for the log: DSR "state N" (-1: not in NetBonfireDb), DS2 "level N",
// DS3 "flag N".
std::string BonfireLitRaw();

// For the difficulty work: apply a SpEffect to the player. Not implemented yet.
bool ApplySpEffect(int id);

}  // namespace calls
}  // namespace autoboot
