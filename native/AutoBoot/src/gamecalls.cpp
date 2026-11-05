#include "gamecalls.h"

#include <windows.h>
#include <atomic>
#include <cstdio>

#include "log.h"
#include "memory.h"

// Addresses below are facts about the game builds, taken from veeenu's DS3 practice tool
// (github.com/veeenu/darksoulsiii-practice-tool, AGPL-3.0: lib/libds3/src/pointers.rs and
// codegen/base_addresses.rs). No code from it is copied. See docs/research/overlay.md.

namespace autoboot {
namespace calls {

struct Build {
    const char* name;
    GameId game;
    uintptr_t worldChrMan;  // anchor, exe-relative
    uintptr_t menuMan;      // static, exe-relative
    uintptr_t travelMenu;   // function, exe-relative
    intptr_t animOffset;    // PlayerIns + this -> anim module
    intptr_t quitoutOffset; // [MenuMan] + this, write 1
    uintptr_t luaEventMan;  // static, exe-relative: the event manager the Travel menu warps through
    uintptr_t luaWarp;      // function, exe-relative: (manager, a, bonfire - 1000, c), runs the game's "Lua_Warp"
    uintptr_t eventFlag;    // function, exe-relative: (unused, flag id) -> bool, reads an event flag
};

static const Build kBuilds[] = {
    {"ds3-1.15.2", GameId::Ds3, 0x477fdb8, 0x4763258, 0xbecff0, 0x1f90, 0x250, 0x4751b08, 0x475f00, 0x4ab310},
};

static const Build* g_build = nullptr;
static GameId g_game = GameId::Unknown;
static uintptr_t g_ds2GameManager = 0;  // DS2: the GameManagerImp static, from the boot's state scan
static std::atomic<bool> g_checked{false};
static std::string g_describe = "not checked";

bool Init(const GameState& state) {
    g_game = state.Game();
    if (g_game == GameId::Ds2) g_ds2GameManager = state.Address("GameManagerImp");
    if (g_build) return true;
    uintptr_t world = state.Address("WorldChrMan");
    if (!world) {
        g_describe = "WorldChrMan not found yet";
        return false;
    }
    auto base = reinterpret_cast<uintptr_t>(GetModuleHandleW(nullptr));
    char line[160];
    for (const auto& b : kBuilds) {
        if (b.game == state.Game() && world - base == b.worldChrMan) {
            g_build = &b;
            snprintf(line, sizeof(line), "build %s (anchor WorldChrMan=exe+0x%llx matched)", b.name,
                     (unsigned long long)b.worldChrMan);
            g_describe = line;
            return true;
        }
    }
    snprintf(line, sizeof(line), "no known build: WorldChrMan=exe+0x%llx; game calls off",
             (unsigned long long)(world - base));
    g_describe = line;
    g_checked = true;
    return false;
}

bool Ready() { return g_build != nullptr; }
std::string Describe() { return g_describe; }

static uintptr_t Exe(uintptr_t rva) { return reinterpret_cast<uintptr_t>(GetModuleHandleW(nullptr)) + rva; }

uintptr_t WorldChrManObject() {
    if (!g_build) return 0;
    uintptr_t world = 0;
    return ReadPtr(Exe(g_build->worldChrMan), world) ? world : 0;
}

uintptr_t PlayerIns() {
    if (!g_build) return 0;
    uintptr_t world = 0, player = 0;
    if (!ReadPtr(Exe(g_build->worldChrMan), world) || !world) return 0;
    if (!ReadPtr(world + 0x80, player)) return 0;
    return player;
}

int32_t CurrentAnimation() {
    if (!g_build) return -1;
    // [[[[WorldChrMan] + 0x80] + animOffset] + 0x80] + 0xC8 = current animation id.
    uintptr_t field = 0;
    if (!FollowChain(Exe(g_build->worldChrMan), {0x80, g_build->animOffset, 0x80, 0xC8}, field)) return -1;
    int32_t id = -1;
    if (!ReadI32(field, id)) return -1;
    return id;
}

bool OpenTravelMenu() {
    if (!g_build || !g_build->travelMenu) return false;
    // The opener takes a pointer to a 0x48-byte scratch block, zeroed.
    alignas(16) uint8_t scratch[0x48] = {};
    auto fn = reinterpret_cast<void (*)(void*)>(Exe(g_build->travelMenu));
    fn(scratch);
    return true;
}

namespace ds2 {
static bool QuitToTitle();
}

bool QuitToTitle() {
    if (g_game == GameId::Ds2) return ds2::QuitToTitle();
    if (!g_build) return false;
    uintptr_t menuMan = 0;
    if (!ReadPtr(Exe(g_build->menuMan), menuMan) || !menuMan) return false;
    auto flag = reinterpret_cast<volatile uint8_t*>(menuMan + g_build->quitoutOffset);
    uint8_t probe = 0;
    if (!SafeRead(const_cast<uint8_t*>(flag), &probe, 1)) return false;
    *flag = 1;
    return true;
}

int EventFlag(uint32_t flag) {
    if (!g_build || !g_build->eventFlag) return -1;
    // The Travel menu's own lit check: it reads the flag manager itself and ignores rcx.
    auto fn = reinterpret_cast<bool (*)(void*, uint32_t)>(Exe(g_build->eventFlag));
    return fn(nullptr, flag) ? 1 : 0;
}

// DSR: found by AOB at call time, so no build table. Facts from DSR-Gadget (JKAnderson, GPL-3.0;
// DSROffsets.cs, Resources/Assembly/BonfireWarp.txt) and SoulMemory (Remastered.cs). No code copied.
namespace dsr {

static uintptr_t Static(const char* pattern) {
    auto matches = FindAll(MainModule(), ParsePattern(pattern), 2);
    if (matches.size() != 1) return 0;
    return reinterpret_cast<uintptr_t>(ResolveRelative(matches[0], 3, 7));
}

static uintptr_t Function(const char* pattern) {
    auto matches = FindAll(MainModule(), ParsePattern(pattern), 2);
    return matches.size() == 1 ? reinterpret_cast<uintptr_t>(matches[0]) : 0;
}

// DSR bonfire ids are entity ids like 1021960 (Firelink Shrine): 1xxx950..1xxx999.
static bool LooksLikeBonfire(int32_t id) { return id >= 1000000 && id <= 1999999 && id % 10000 >= 1950; }

// The bonfire's state in NetBonfireDb: -1 unknown, 0 discovered, 10 lit (unlocked), 20+ kindled.
static int BonfireState(int id) {
    uintptr_t netMan = Static("48 83 3d ? ? ? ? 00 48 8b f1");
    if (!netMan) return -2;
    // "48 83 3d rel32 imm8" is 8 bytes long, not 7.
    netMan += 1;
    // NetBonfireDb = [[FrpgNetManImp] + 0xB68]; its list head at +0x28, items at node + 0x10.
    uintptr_t field = 0, db = 0, node = 0;
    if (!FollowChain(netMan, {0xb68}, field) || !ReadPtr(field, db) || !db) return -2;
    if (!ReadPtr(db + 0x28, node) || !node) return -2;
    uintptr_t head = node;
    for (int i = 0; i < 200; i++) {
        if (!ReadPtr(node, node) || !node || node == head) return -1;
        uintptr_t item = 0;
        int32_t itemId = 0, state = -1;
        if (!ReadPtr(node + 0x10, item) || !item) return -1;
        if (!ReadI32(item + 0x8, itemId) || !ReadI32(item + 0xc, state)) return -2;
        if (itemId == id) return state;
    }
    return -1;
}

static bool Warp(int id, std::string& why) {
    if (!LooksLikeBonfire(id)) { why = "not a DSR bonfire id"; return false; }
    uintptr_t chrClassWarp = Static("48 8B 05 ? ? ? ? 66 0F 7F 80 ? ? ? ? 0F 28 02 66 0F 7F 80 ? ? ? ? C6 80");
    uintptr_t chrClassBase = Static("48 8B 05 ? ? ? ? 48 85 C0 ? ? F3 0F 58 80 AC 00 00 00");
    uintptr_t warpFn = Function("48 89 5C 24 08 57 48 83 EC 20 48 8B D9 8B FA 48 8B 49 08 48 85 C9 0F 84 ? ? ? ? E8 ? ? ? ? 48 8B 4B 08");
    if (!chrClassWarp || !chrClassBase || !warpFn) { why = "a pattern did not match exactly once"; return false; }
    uintptr_t warpObj = 0, baseObj = 0;
    if (!ReadPtr(chrClassWarp, warpObj) || !warpObj || !ReadPtr(chrClassBase, baseObj) || !baseObj) {
        why = "statics not set yet";
        return false;
    }
    // Last bonfire: +0xB24 before 1.01.2, +0xB34 since. Only write where a bonfire id already sits.
    uintptr_t last = 0;
    for (uintptr_t off : {0xB34, 0xB24}) {
        int32_t cur = 0;
        if (ReadI32(warpObj + off, cur) && LooksLikeBonfire(cur)) { last = warpObj + off; break; }
    }
    if (!last) { why = "last-bonfire field not recognised"; return false; }
    *reinterpret_cast<volatile int32_t*>(last) = id;
    // What the Homeward Bone does: warp to the last bonfire.
    reinterpret_cast<void (*)(uintptr_t, int)>(warpFn)(baseObj, 1);
    return true;
}

}  // namespace dsr

// DS2 SotFS: also found by pattern at call time. Facts from DS2S META (Nordgaren, MIT;
// Util/DS2SOffsets.cs, Util/DS2SHook.cs Warp, Resources/Assembly/BonfireWarp.txt). No code copied.
namespace ds2 {

// [[GameManagerImp] + 0x70] = the event manager.
static uintptr_t EventManager() {
    uintptr_t gm = 0, em = 0;
    if (!g_ds2GameManager || !ReadPtr(g_ds2GameManager, gm) || !gm) return 0;
    if (!ReadPtr(gm + 0x70, em)) return 0;
    return em;
}

// Bonfire levels: [[eventManager + 0x58] + 0x20], 0x18-byte entries in bonfire id order, the
// level byte at +2 (DS2S META: Fire Keepers' Dwelling 0x2, The Far Fire 0x1A, Cardinal Tower
// 0x32). The id is taken to be the ushort at +0; a bonfire that is not found reads unknown.
static int Level(int id) {
    uintptr_t em = EventManager(), table = 0;
    if (!em || !FollowChain(em + 0x58, {0x20}, table) || !ReadPtr(table, table) || !table) return -2;
    for (int i = 0; i < 400; i++) {
        uint8_t entry[4] = {};
        if (!SafeRead(reinterpret_cast<void*>(table + i * 0x18), entry, sizeof(entry))) return -2;
        if ((entry[0] | entry[1] << 8) == id) return entry[2];
    }
    return -1;
}

static bool Warp(int id, std::string& why) {
    if (id <= 0 || id > 0xFFFF) { why = "not a DS2 bonfire id"; return false; }
    uintptr_t em = EventManager(), warpManager = 0;
    if (!em || !ReadPtr(em + 0x70, warpManager) || !warpManager) { why = "warp manager not set yet"; return false; }
    auto setTarget = dsr::Function("48 89 5C 24 08 48 89 74 24 20 57 48 83 EC 60 0F B7 FA");
    auto warp = dsr::Function("40 53 48 83 EC 60 8B 02 48 8B D9 89 01 8B 42 04");
    if (!setTarget || !warp) { why = "a pattern did not match exactly once"; return false; }
    // What the bonfire menu does: build the warp target for the bonfire, hand it to the warp manager.
    alignas(16) uint8_t target[0x200] = {};
    auto made = reinterpret_cast<void* (*)(void*, int, int)>(setTarget)(target, id, 2);
    if (!made) { why = "the game made no warp target"; return false; }
    reinterpret_cast<void (*)(uintptr_t, void*)>(warp)(warpManager, made);
    return true;
}

// Quit to title (facts from DS2S META, Nordgaren, MIT: Utils/Offsets/DS2REData.cs "GameState" and "ForceQuit",
// HookGroupObjects/CoreGameState.cs FastQuit; its BaseA is our [GameManagerImp], the player at +0xD0 in both).
// [GameManagerImp] + 0x24AC = the game state (0x1E in the world, 0x0A main menu); writing 6 to + 0x24B1 quits to
// the title the way the game's own Quit does. No code copied. The game's own code (DarkSoulsII.exe .text,
// read on disk) writes about 32 values to + 0x24AC (a state machine) and tests "cmp 0x1E" before the quit bit of
// + 0x24B1; 0x13 is a value it passes through on the way into the world (read at pipe connect, 1 s before the boot's
// STAGE world, 2026-11-04). Only 0x1E counts as in the world.
constexpr intptr_t kGameState = 0x24AC, kForceQuit = 0x24B1;
constexpr int32_t kInWorld = 0x1E;
constexpr uint8_t kQuit = 6;

// The quit is offered only when the anchor checks out: the game state reads "in the world" while a player is in it.
static bool QuitAnchored() {
    uintptr_t gm = 0;
    int32_t state = 0;
    if (!g_ds2GameManager || !ReadPtr(g_ds2GameManager, gm) || !gm) return false;
    if (!ReadI32(gm + kGameState, state)) return false;
    static int logged = -1;
    if (logged != state) {
        logged = state;
        Log("gamecalls: ds2 quit probe: [GameManagerImp]+0x24AC = 0x%x (0x1e in the world); quit %s", state,
            state == kInWorld ? "offered" : "not offered");
    }
    return state == kInWorld;
}

static bool QuitToTitle() {
    if (!QuitAnchored()) return false;
    uintptr_t gm = 0;
    if (!ReadPtr(g_ds2GameManager, gm) || !gm) return false;
    auto flag = reinterpret_cast<volatile uint8_t*>(gm + kForceQuit);
    uint8_t before = 0;
    if (!SafeRead(const_cast<uint8_t*>(flag), &before, 1)) return false;
    *flag = kQuit;
    Log("gamecalls: ds2 quit to title: wrote %u at [GameManagerImp]+0x24B1 (was %u)", kQuit, before);
    return true;
}

}  // namespace ds2

std::string OfferedCalls() {
    if (g_build) return "travel,quit";
    if (g_game == GameId::Ds2 && ds2::QuitAnchored()) return "quit";
    return "";
}

std::string g_litRaw;
std::string BonfireLitRaw() { return g_litRaw; }

int BonfireLit(int id, uint32_t flag) {
    if (g_game == GameId::Dsr) {
        int state = dsr::BonfireState(id);
        g_litRaw = state == -1 ? "state -1 (not in NetBonfireDb)" : state <= -2 ? "NetBonfireDb unreadable" : "state " + std::to_string(state);
        return state <= -2 ? -1 : (state >= 10 ? 1 : 0);
    }
    if (g_game == GameId::Ds2) {
        int level = ds2::Level(id);
        g_litRaw = "level " + std::to_string(level);
        return level < 0 ? -1 : (level > 0 ? 1 : 0);
    }
    g_litRaw = "flag " + std::to_string(flag);
    if (flag) return EventFlag(flag);
    return -1;
}

std::string g_warpWhy;
std::string WarpFailure() { return g_warpWhy; }

bool WarpToBonfire(int id, bool raw) {
    g_warpWhy.clear();
    if (g_game == GameId::Dsr) return dsr::Warp(id, g_warpWhy);
    if (g_game == GameId::Ds2) return ds2::Warp(id, g_warpWhy);
    if (!g_build || !g_build->luaWarp || id <= (raw ? 0 : 1000)) {
        g_warpWhy = g_build ? "bad bonfire id" : "no known build";
        return false;
    }
    uintptr_t manager = 0;
    if (!ReadPtr(Exe(g_build->luaEventMan), manager) || !manager) return false;
    // What the Travel menu runs on a pick: the game's "Lua_Warp" with the bonfire's entity id
    // minus 1000, the same value the menu stores for its selection (GameMan + 0xAD8 - 1000).
    // DS3 1.15 cheat tables pass it as both first arguments; the third is a menu entry's short,
    // -1 here. docs/research/autoboot.md, bonfire boot rows.
    // raw: an arena's spawn point entity, passed as is (unverified in game).
    auto fn = reinterpret_cast<void (*)(uintptr_t, int, int, int)>(Exe(g_build->luaWarp));
    const int target = raw ? id : id - 1000;
    fn(manager, target, target, -1);
    return true;
}
bool ApplySpEffect(int) { return false; }

}  // namespace calls
}  // namespace autoboot
