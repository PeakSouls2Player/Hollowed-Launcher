#include "gamecalls.h"

#include <windows.h>
#include <atomic>
#include <cstdio>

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
static std::atomic<bool> g_checked{false};
static std::string g_describe = "not checked";

bool Init(const GameState& state) {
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

bool QuitToTitle() {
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

bool WarpToBonfire(int id) {
    if (!g_build || !g_build->luaWarp || id <= 1000) return false;
    uintptr_t manager = 0;
    if (!ReadPtr(Exe(g_build->luaEventMan), manager) || !manager) return false;
    // What the Travel menu runs on a pick: the game's "Lua_Warp" with the bonfire's entity id
    // minus 1000, the same value the menu stores for its selection (GameMan + 0xAD8 - 1000).
    // DS3 1.15 cheat tables pass it as both first arguments; the third is a menu entry's short,
    // -1 here. docs/research/autoboot.md, bonfire boot rows.
    auto fn = reinterpret_cast<void (*)(uintptr_t, int, int, int)>(Exe(g_build->luaWarp));
    fn(manager, id - 1000, id - 1000, -1);
    return true;
}
bool ApplySpEffect(int) { return false; }

}  // namespace calls
}  // namespace autoboot
