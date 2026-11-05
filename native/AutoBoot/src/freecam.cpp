#include "freecam.h"

#include <windows.h>
#include <cmath>
#include <cstring>
#include <mutex>

#include "MinHook.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace freecam {

namespace {

struct Layout {
    GameId game;
    const char* name;
    uint32_t update;      // exe-relative: the camera manager's per-frame update
    uint8_t prologue[14]; // its first bytes
    uint32_t check;       // exe-relative: the switch test and the two loads after it
    uint8_t checkBytes[24];
    int checkLen;
    uint32_t rendOff;     // [mgr + this] = RendCam
    uint32_t dbgOff;      // [mgr + this] = DbgFreeCam
    uint32_t switchOff;   // dword at mgr + this: non-zero = RendCam takes DbgFreeCam
};

// Observed in the shipped executables (DarkSoulsRemastered.exe sha256 A45AAA36..8D7B, DarkSoulsIII.exe 1.15.2
// sha256 EF5E07C5..498C), docs/research/photo-freecam.md.
const Layout kLayouts[] = {
    {GameId::Dsr, "dsr", 0x2D1C90,
     {0x48, 0x8B, 0xC4, 0x55, 0x56, 0x57, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57},
     0x2D1DB1,  // cmp dword [rsi+328h], 0; je; mov rbx, [rsi+18h]; mov rcx, [rsi+330h]
     {0x83, 0xBE, 0x28, 0x03, 0x00, 0x00, 0x00, 0x74, 0x69, 0x48, 0x8B, 0x5E, 0x18, 0x48, 0x8B, 0x8E, 0x30, 0x03, 0x00,
      0x00},
     20, 0x18, 0x330, 0x328},
    {GameId::Ds3, "ds3-1.15.2", 0x62DDF0,
     {0x48, 0x8B, 0xC4, 0x55, 0x56, 0x57, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57},
     0x62E07D,  // cmp [rsi+0E0h], r13d; je; mov rbx, [rsi+10h]; mov rcx, [rsi+0E8h]
     {0x44, 0x39, 0xAE, 0xE0, 0x00, 0x00, 0x00, 0x0F, 0x84, 0xE5, 0x00, 0x00, 0x00, 0x48, 0x8B, 0x5E, 0x10, 0x48, 0x8B,
      0x8E, 0xE8, 0x00, 0x00, 0x00},
     24, 0x10, 0xE8, 0xE0},
};

using UpdateFn = void (*)(void*, float, void*, void*);
UpdateFn g_original = nullptr;
const Layout* g_layout = nullptr;
bool g_tried = false;

std::mutex g_mutex;
bool g_on = false;
bool g_start = false;     // take the game's camera as the start on the next update
bool g_have = false;      // g_rows holds a pose
float g_rows[4][4] = {};  // right, up, forward, position (w): the matrix written into DbgFreeCam
float g_pending[5] = {};  // right, up, forward, yaw, pitch since the last update
float g_game[3] = {};
bool g_gameValid = false;
int g_logged = 0;

uint8_t* Exe(uint32_t rva) { return reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr)) + rva; }

bool Matches(const uint8_t* at, const uint8_t* bytes, int n) {
    uint8_t have[32] = {};
    return SafeRead(at, have, n) && std::memcmp(have, bytes, n) == 0;
}

void Rotate(float v[3], const float axis[3], float angle) {
    float c = std::cos(angle), s = std::sin(angle);
    float d = v[0] * axis[0] + v[1] * axis[1] + v[2] * axis[2];
    float x[3] = {axis[1] * v[2] - axis[2] * v[1], axis[2] * v[0] - axis[0] * v[2], axis[0] * v[1] - axis[1] * v[0]};
    for (int i = 0; i < 3; ++i) v[i] = v[i] * c + x[i] * s + axis[i] * d * (1 - c);
}

void Normalize(float v[3]) {
    float l = std::sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
    if (l > 1e-6f) for (int i = 0; i < 3; ++i) v[i] /= l;
}

// Applies the pending movement to the pose. The rows keep the game's own handedness: every turn is a rotation of the
// rows the game gave, never a rebuild from angles.
void Step() {
    float* right = g_rows[0];
    float* up = g_rows[1];
    float* fwd = g_rows[2];
    static const float worldUp[3] = {0, 1, 0};
    float yaw = g_pending[3], pitch = g_pending[4];
    if (yaw != 0) for (int r = 0; r < 3; ++r) Rotate(g_rows[r], worldUp, yaw);
    if (pitch != 0) {
        float u[3] = {up[0], up[1], up[2]}, f[3] = {fwd[0], fwd[1], fwd[2]};
        Rotate(u, right, pitch);
        Rotate(f, right, pitch);
        if (std::fabs(f[1]) < 0.985f) {
            std::memcpy(up, u, sizeof(u));
            std::memcpy(fwd, f, sizeof(f));
        }
    }
    Normalize(right);
    Normalize(up);
    Normalize(fwd);
    for (int i = 0; i < 3; ++i)
        g_rows[3][i] += right[i] * g_pending[0] + worldUp[i] * g_pending[1] + fwd[i] * g_pending[2];
    std::memset(g_pending, 0, sizeof(g_pending));
}

void Detour(void* mgr, float step, void* a, void* b) {
    const Layout* l = g_layout;
    uint8_t* m = static_cast<uint8_t*>(mgr);
    uintptr_t rend = 0, dbg = 0;
    std::unique_lock<std::mutex> lock(g_mutex);
    if (l && m) {
        ReadPtr(reinterpret_cast<uintptr_t>(m + l->rendOff), rend);
        ReadPtr(reinterpret_cast<uintptr_t>(m + l->dbgOff), dbg);
    }
    bool on = g_on && rend && dbg;
    if (rend) {
        float pos[4];
        if (SafeRead(reinterpret_cast<void*>(rend + 0x40), pos, sizeof(pos))) {
            if (!on) std::memcpy(g_game, pos, sizeof(g_game));
            g_gameValid = true;
        }
    }
    if (!on) {
        lock.unlock();
        g_original(mgr, step, a, b);
        return;
    }
    if (g_start || !g_have) {
        float rows[4][4];
        if (!SafeRead(reinterpret_cast<void*>(rend + 0x10), rows, sizeof(rows))) {
            lock.unlock();
            g_original(mgr, step, a, b);
            return;
        }
        std::memcpy(g_rows, rows, sizeof(rows));
        std::memset(g_pending, 0, sizeof(g_pending));
        g_start = false;
        g_have = true;
        if (g_logged < 2) {
            g_logged++;
            Log("freecam: start from RendCam %p: r0 %.3f %.3f %.3f %.3f | r1 %.3f %.3f %.3f %.3f | r2 %.3f %.3f %.3f %.3f | "
                "r3 %.2f %.2f %.2f %.2f",
                reinterpret_cast<void*>(rend), rows[0][0], rows[0][1], rows[0][2], rows[0][3], rows[1][0], rows[1][1],
                rows[1][2], rows[1][3], rows[2][0], rows[2][1], rows[2][2], rows[2][3], rows[3][0], rows[3][1], rows[3][2],
                rows[3][3]);
        }
    }
    Step();
    float lens[4];
    bool lensOk = SafeRead(reinterpret_cast<void*>(rend + 0x50), lens, sizeof(lens));
    auto* d = reinterpret_cast<uint8_t*>(dbg);
    std::memcpy(d + 0x10, g_rows, sizeof(g_rows));
    if (lensOk) std::memcpy(d + 0x50, lens, sizeof(lens));
    auto* sw = reinterpret_cast<volatile uint32_t*>(m + l->switchOff);
    uint32_t before = *sw;
    *sw = 1;
    lock.unlock();
    g_original(mgr, step, a, b);
    *sw = before;
}

}  // namespace

bool Install(GameId game) {
    if (g_layout) return true;
    if (g_tried) return false;
    for (const auto& l : kLayouts) {
        if (l.game != game) continue;
        if (!Matches(Exe(l.update), l.prologue, sizeof(l.prologue)) || !Matches(Exe(l.check), l.checkBytes, l.checkLen)) {
            Log("freecam: %s camera update does not match this build; free camera off", GameName(game));
            g_tried = true;
            return false;
        }
        MH_STATUS st = MH_Initialize();
        if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
            Log("freecam: MH_Initialize failed (%d)", st);
            g_tried = true;
            return false;
        }
        void* target = Exe(l.update);
        if (MH_CreateHook(target, reinterpret_cast<void*>(&Detour), reinterpret_cast<void**>(&g_original)) != MH_OK ||
            MH_EnableHook(target) != MH_OK) {
            Log("freecam: could not hook the camera update at exe+0x%X", l.update);
            g_tried = true;
            return false;
        }
        g_layout = &l;
        Log("freecam: ready (%s, camera update exe+0x%X)", l.name, l.update);
        return true;
    }
    if (!g_tried) Log("freecam: not available in %s", GameName(game));
    g_tried = true;
    return false;
}

bool Available() { return g_layout != nullptr; }

void SetOn(bool on) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (on && !g_on) g_start = true;
    if (!on) g_have = false;
    g_on = on && g_layout;
    std::memset(g_pending, 0, sizeof(g_pending));
}

bool On() {
    std::lock_guard<std::mutex> lock(g_mutex);
    return g_on;
}

void Move(float right, float up, float forward, float yaw, float pitch) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_on) return;
    g_pending[0] += right;
    g_pending[1] += up;
    g_pending[2] += forward;
    g_pending[3] += yaw;
    g_pending[4] += pitch;
}

bool Position(float out[3]) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_have) return false;
    std::memcpy(out, g_rows[3], 3 * sizeof(float));
    return true;
}

bool GamePosition(float out[3]) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_gameValid) return false;
    std::memcpy(out, g_game, 3 * sizeof(float));
    return true;
}

}  // namespace freecam
}  // namespace autoboot
