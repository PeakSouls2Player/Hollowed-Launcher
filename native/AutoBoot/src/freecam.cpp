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
float g_gameRows[4][4] = {};
bool g_gameValid = false;
bool g_gameRowsValid = false;
bool g_look = false;      // a LookAt waits for the next update
float g_lookEye[3] = {};
float g_lookTarget[3] = {};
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
float Dot(const float a[3], const float b[3]) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }
void Cross(const float a[3], const float b[3], float out[3]) {
    out[0] = a[1] * b[2] - a[2] * b[1];
    out[1] = a[2] * b[0] - a[0] * b[2];
    out[2] = a[0] * b[1] - a[1] * b[0];
}

// Turns the rows so forward points along d (yaw about world up, then pitch about right) and moves to eye.
void ApplyLook() {
    g_look = false;
    static const float worldUp[3] = {0, 1, 0};
    float d[3] = {g_lookTarget[0] - g_lookEye[0], g_lookTarget[1] - g_lookEye[1], g_lookTarget[2] - g_lookEye[2]};
    Normalize(d);
    float fh[3] = {g_rows[2][0], 0, g_rows[2][2]}, dh[3] = {d[0], 0, d[2]};
    Normalize(fh);
    Normalize(dh);
    float c[3];
    Cross(fh, dh, c);
    float yaw = std::atan2(Dot(worldUp, c), Dot(fh, dh));
    for (int r = 0; r < 3; ++r) Rotate(g_rows[r], worldUp, yaw);
    float* right = g_rows[0];
    float f[3] = {g_rows[2][0], g_rows[2][1], g_rows[2][2]};
    Cross(f, d, c);
    float pitch = std::atan2(Dot(right, c), Dot(f, d));
    Rotate(g_rows[1], right, pitch);
    Rotate(g_rows[2], right, pitch);
    for (int r = 0; r < 3; ++r) Normalize(g_rows[r]);
    std::memcpy(g_rows[3], g_lookEye, sizeof(g_lookEye));
    std::memset(g_pending, 0, sizeof(g_pending));
}

void Step() {
    if (g_look) ApplyLook();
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
        float rows[4][4];
        if (SafeRead(reinterpret_cast<void*>(rend + 0x10), rows, sizeof(rows))) {
            if (!on) {
                std::memcpy(g_game, rows[3], sizeof(g_game));
                std::memcpy(g_gameRows, rows, sizeof(rows));
                g_gameRowsValid = true;
            }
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

// DS2 SotFS has no render-camera switch: its CameraManager keeps up to six camera operators (slots [mgr+0x18 + 8*i],
// slot 0 the FreeCameraOperator, slot 2 the in-game camera) and renders from the one at index [mgr+0x48]. The
// manager's update calls the active operator's update (vtable +0x20) and builds the render camera from its matrix
// (+0x10..+0x4F, the same rows as DSR); with another operator active it still updates the in-game one. The game's
// own SetActive (rcx = manager, edx = index) moves the free camera to where the active one is when the index is 0.
// docs/research/photo-freecam.md, F12..F15. All three found by AOB, so the build is checked by the match.
namespace ds2 {

const char* kUpdate =  // CameraManager update (rcx = manager, rdx = the step)
    "40 55 56 57 48 8D 6C 24 B9 48 81 EC D0 00 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 45 27 80 79 10 00 48 8B F2 "
    "48 8B F9 0F 84";
const char* kSetActive =  // CameraManager SetActive (rcx = manager, edx = operator index)
    "4C 8B DC 49 89 73 20 57 48 81 EC A0 00 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 80 00 00 00 48 63 41 48 "
    "48 63 FA 48 8B F1 3B C7";
const char* kCreate =  // CameraManager (re)creates slot edx (0..5) with its own allocator [mgr+8]
    "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 48 63 FA 40 32 F6 48 8B D9 83 FF 05 0F 87";
const char* kFreeUpdate =  // FreeCameraOperator update (vtable +0x20; rcx = operator, xmm1 = step): the debug pad
    "40 53 48 83 EC 30 0F 29 74 24 20 48 8B D9 0F 28 F1 E8 ?? ?? ?? ?? F3 0F 10 05 ?? ?? ?? ?? 0F 2F C6 72 ?? 48 8B 05";

using MgrUpdateFn = void (*)(void*, void*);
using SetActiveFn = void (*)(void*, int);
using CreateFn = bool (*)(void*, int);
using OpUpdateFn = void (*)(void*, float);
MgrUpdateFn g_update = nullptr;
SetActiveFn g_setActive = nullptr;
CreateFn g_create = nullptr;
OpUpdateFn g_opUpdate = nullptr;
bool g_ready = false;

uintptr_t g_mgr = 0;  // the manager the free camera was switched on in
int g_prev = -1;      // the operator it was switched away from
bool g_engaged = false;
int g_otherUpdates = 0;  // updates of another manager since g_mgr's last one

uint8_t* Find(const char* pattern) {
    auto hits = FindAll(MainModule(), ParsePattern(pattern), 2);
    return hits.size() == 1 ? hits[0] : nullptr;
}

uintptr_t Slot(uintptr_t mgr, int i) {
    uintptr_t op = 0;
    if (i < 0 || i > 5 || !ReadPtr(mgr + 0x18 + 8 * i, op)) return 0;
    return op;
}

int Active(uintptr_t mgr) {
    int32_t i = -1;
    return ReadI32(mgr + 0x48, i) ? i : -1;
}

void Detour(void* mgrPtr, void* step) {
    auto mgr = reinterpret_cast<uintptr_t>(mgrPtr);
    std::unique_lock<std::mutex> lock(g_mutex);
    if (g_engaged && mgr != g_mgr && ++g_otherUpdates > 120) {
        g_engaged = false;  // the manager it was on is gone (a load): this one is the game's camera now
        Log("freecam: ds2: camera manager replaced; free camera state dropped");
    }
    if (g_engaged && mgr != g_mgr) {
        lock.unlock();
        g_update(mgrPtr, step);
        return;
    }
    g_otherUpdates = 0;
    int idx = Active(mgr);
    if (g_engaged && idx != 0) {
        Log("freecam: ds2: the game switched the camera to operator %d; free camera off", idx);
        g_engaged = false;
        g_on = false;
        g_have = false;
    }
    // The game's own camera: the in-game operator keeps updating while the free one is shown.
    uintptr_t gameOp = Slot(mgr, g_engaged ? g_prev : idx);
    float grows[4][4];
    if (gameOp && SafeRead(reinterpret_cast<void*>(gameOp + 0x10), grows, sizeof(grows))) {
        std::memcpy(g_game, grows[3], sizeof(g_game));
        std::memcpy(g_gameRows, grows, sizeof(grows));
        g_gameValid = true;
        g_gameRowsValid = true;
    }
    uint8_t enabled = 0;
    SafeRead(reinterpret_cast<void*>(mgr + 0x10), &enabled, 1);
    if (g_on && !g_engaged && enabled && idx > 0 && gameOp) {
        float rows[4][4];
        if (SafeRead(reinterpret_cast<void*>(gameOp + 0x10), rows, sizeof(rows))) {
            if (!Slot(mgr, 0)) g_create(mgrPtr, 0);
            if (Slot(mgr, 0)) {
                std::memcpy(g_rows, rows, sizeof(rows));
                std::memset(g_pending, 0, sizeof(g_pending));
                g_have = true;
                g_start = false;
                g_prev = idx;
                g_mgr = mgr;
                g_engaged = true;
                g_setActive(mgrPtr, 0);
                if (g_logged < 2) {
                    g_logged++;
                    Log("freecam: ds2: operator %d -> free camera %p: r0 %.3f %.3f %.3f %.3f | r1 %.3f %.3f %.3f %.3f | "
                        "r2 %.3f %.3f %.3f %.3f | r3 %.2f %.2f %.2f %.2f",
                        idx, reinterpret_cast<void*>(Slot(mgr, 0)), rows[0][0], rows[0][1], rows[0][2], rows[0][3],
                        rows[1][0], rows[1][1], rows[1][2], rows[1][3], rows[2][0], rows[2][1], rows[2][2], rows[2][3],
                        rows[3][0], rows[3][1], rows[3][2], rows[3][3]);
                }
            } else {
                Log("freecam: ds2: no free camera operator could be made; free camera off");
                g_on = false;
            }
        }
    } else if (!g_on && g_engaged) {
        if (idx == 0) g_setActive(mgrPtr, g_prev);
        g_engaged = false;
    }
    lock.unlock();
    g_update(mgrPtr, step);
}

// After the operator's own update (the debug pad, the aspect ratio), the matrix the manager reads next is ours.
void OpDetour(void* op, float step) {
    g_opUpdate(op, step);
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_engaged || !g_on || reinterpret_cast<uintptr_t>(op) != Slot(g_mgr, 0)) return;
    Step();
    auto* o = static_cast<uint8_t*>(op);
    std::memcpy(o + 0x10, g_rows, sizeof(g_rows));
}

bool Install() {
    uint8_t* update = Find(kUpdate);
    uint8_t* setActive = Find(kSetActive);
    uint8_t* create = Find(kCreate);
    uint8_t* opUpdate = Find(kFreeUpdate);
    if (!update || !setActive || !create || !opUpdate) {
        Log("freecam: ds2 camera code not found (update %p, set %p, create %p, free %p); free camera off", update,
            setActive, create, opUpdate);
        return false;
    }
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
        Log("freecam: MH_Initialize failed (%d)", st);
        return false;
    }
    if (MH_CreateHook(opUpdate, reinterpret_cast<void*>(&OpDetour), reinterpret_cast<void**>(&g_opUpdate)) != MH_OK ||
        MH_CreateHook(update, reinterpret_cast<void*>(&Detour), reinterpret_cast<void**>(&g_update)) != MH_OK ||
        MH_EnableHook(opUpdate) != MH_OK || MH_EnableHook(update) != MH_OK) {
        Log("freecam: could not hook the ds2 camera update");
        return false;
    }
    g_setActive = reinterpret_cast<SetActiveFn>(setActive);
    g_create = reinterpret_cast<CreateFn>(create);
    g_ready = true;
    uint8_t* base = reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr));
    Log("freecam: ready (ds2, camera update exe+0x%X, free camera update exe+0x%X)",
        static_cast<unsigned>(update - base), static_cast<unsigned>(opUpdate - base));
    return true;
}

}  // namespace ds2

}  // namespace

bool Install(GameId game) {
    if (g_layout || ds2::g_ready) return true;
    if (g_tried) return false;
    if (game == GameId::Ds2) {
        g_tried = true;
        return ds2::Install();
    }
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

bool Available() { return g_layout != nullptr || ds2::g_ready; }

void SetOn(bool on) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (on && !g_on) g_start = true;
    if (!on) g_have = false;
    if (!on) g_look = false;
    g_on = on && (g_layout || ds2::g_ready);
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

bool GameRows(float out[4][4]) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_gameRowsValid) return false;
    std::memcpy(out, g_gameRows, sizeof(g_gameRows));
    return true;
}

void LookAt(const float eye[3], const float target[3]) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_on) return;
    std::memcpy(g_lookEye, eye, sizeof(g_lookEye));
    std::memcpy(g_lookTarget, target, sizeof(g_lookTarget));
    g_look = true;
}

bool GamePosition(float out[3]) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_gameValid) return false;
    std::memcpy(out, g_game, 3 * sizeof(float));
    return true;
}

}  // namespace freecam
}  // namespace autoboot
