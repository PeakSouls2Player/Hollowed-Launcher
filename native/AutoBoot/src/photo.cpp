#include "photo.h"

#include <d3dcompiler.h>
#include <objbase.h>
#include <shlobj.h>
#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <ctime>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "freecam.h"
#include "gamehud.h"
#include "gamegate.h"
#include "imgui.h"
#include "imgui_impl_dx11.h"
#include "input.h"
#include "log.h"
#include "memory.h"
#include "minimap.h"
#include "selftest.h"

namespace autoboot {
namespace photo {

// ---------------------------------------------------------------------------------------------
// Settings

struct Settings {
    bool enabled = true;
    bool selfTest = false;  // [photo] self_test=1: once in the world, photo mode by itself, a shot per filter, no input sent
    int selfTestDelayMs = 8000;  // [photo] self_test_delay_ms: from the world to the first shot (the area name fades by ~12 s)
    std::wstring poses;          // [photo] self_test_poses: "" = the filter test; "bonfire" or a list = free camera poses
    bool hidePlayer = false;     // [photo] hide_player: DS2 self-test poses without the character (see FindLifts)
    bool hideProbe = false;      // [photo] hide_player_probe
    std::wstring hideChain;      // [photo] hide_player_chain
    float hideLift = 25.0f;       // [photo] hide_player_lift, metres
    bool hideHasOffset = false;  // [photo] hide_player_offset = f,u,r: moved this way in the player's frame instead
    float hideOffset[3] = {};
    bool hideHud = true;    // [photo] hide_hud: the game's own HUD fades out while photo mode is on (gamehud.h)
    UINT hotkey = VK_F9;
    std::wstring dir;  // the gallery root; one folder per game under it
};

static Settings g_settings;
static GameId g_game = GameId::Unknown;

static std::wstring IniW(const wchar_t* key, const wchar_t* fallback) {
    wchar_t buf[2048] = {};  // self_test_poses lists run long (abs: 7 poses ~ 400 characters)
    GetPrivateProfileStringW(L"photo", key, fallback, buf, 2048, SiblingPath(L"dscboot.ini").c_str());
    return buf;
}

static UINT ParseKey(const std::wstring& name) {
    if (name.size() >= 2 && (name[0] == L'F' || name[0] == L'f')) {
        int n = _wtoi(name.c_str() + 1);
        if (n >= 1 && n <= 24) return VK_F1 + n - 1;
    }
    std::string narrow(name.begin(), name.end());
    WORD vk = keyboard::ParseKey(narrow);
    return vk ? vk : VK_F9;
}

static std::wstring DefaultDir() {
    PWSTR local = nullptr;
    std::wstring out;
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &local)) && local)
        out = std::wstring(local) + L"\\DSCollection\\photos";
    CoTaskMemFree(local);
    return out;
}

void LoadSettings(GameId game) {
    g_game = game;
    std::wstring ini = SiblingPath(L"dscboot.ini");
    g_settings.enabled = GetPrivateProfileIntW(L"photo", L"enabled", 1, ini.c_str()) != 0;
    g_settings.hotkey = ParseKey(IniW(L"hotkey", L"F9"));
    g_settings.dir = IniW(L"dir", L"");
    g_settings.selfTest = GetPrivateProfileIntW(L"photo", L"self_test", 0, ini.c_str()) != 0;
    g_settings.hideHud = GetPrivateProfileIntW(L"photo", L"hide_hud", 1, ini.c_str()) != 0;
    g_settings.selfTestDelayMs = GetPrivateProfileIntW(L"photo", L"self_test_delay_ms", 8000, ini.c_str());
    g_settings.poses = IniW(L"self_test_poses", L"");
    g_settings.hidePlayer = GetPrivateProfileIntW(L"photo", L"hide_player", 0, ini.c_str()) != 0;
    g_settings.hideProbe = GetPrivateProfileIntW(L"photo", L"hide_player_probe", 0, ini.c_str()) != 0;
    g_settings.hideLift = static_cast<float>(_wtof(IniW(L"hide_player_lift", L"25").c_str()));
    {
        std::wstring o = IniW(L"hide_player_offset", L"");
        g_settings.hideHasOffset = swscanf_s(o.c_str(), L" %f , %f , %f", &g_settings.hideOffset[0], &g_settings.hideOffset[1],
                                             &g_settings.hideOffset[2]) == 3;
    }
    g_settings.hideChain = IniW(L"hide_player_chain", L"0xF8,0xF0,0x20; 0xF8,0xF0,0x40");
    if (g_settings.dir.empty()) g_settings.dir = DefaultDir();
    std::string dir(g_settings.dir.begin(), g_settings.dir.end());
    Log("photo: %s, hotkey vk 0x%X, gallery %s", g_settings.enabled ? "on" : "off", g_settings.hotkey, dir.c_str());
}

bool Enabled() { return g_settings.enabled; }

// ---------------------------------------------------------------------------------------------
// Filters. The HLSL below and GradeCpu are the same maths; keep them together.

static const std::vector<std::string> kFilters = {"Natural", "Ashen", "Sepia", "Noir", "Faded",
                                                   "Ember",   "Frost", "Bleach", "Abyss"};

const std::vector<std::string>& FilterNames() { return kFilters; }

static const char* kShader = R"(
cbuffer Photo : register(b0) { int mode; float strength; float vignette; float aspect; };
struct PS_INPUT { float4 pos : SV_POSITION; float4 col : COLOR0; float2 uv : TEXCOORD0; };
sampler sampler0;
Texture2D texture0;
float3 Grade(int m, float3 c) {
    float l = dot(c, float3(0.2126, 0.7152, 0.0722));
    float3 g = c;
    if (m == 1) g = l.xxx;
    else if (m == 2) g = float3(dot(c, float3(0.393, 0.769, 0.189)), dot(c, float3(0.349, 0.686, 0.168)), dot(c, float3(0.272, 0.534, 0.131)));
    else if (m == 3) { float n = saturate((pow(l, 0.9) - 0.03) / 0.85); n = n * n * (3.0 - 2.0 * n); g = n.xxx; }
    else if (m == 4) g = lerp(c, l.xxx, 0.35) * 0.85 + float3(0.10, 0.09, 0.08);
    else if (m == 5) g = c * float3(1.18, 1.00, 0.76) + float3(0.04, 0.015, 0.0);
    else if (m == 6) g = lerp(c, l.xxx, 0.2) * float3(0.88, 0.98, 1.12);
    else if (m == 7) {
        float3 o = l < 0.5 ? 2.0 * c * l : 1.0 - 2.0 * (1.0 - c) * (1.0 - l);
        g = lerp(o, l.xxx, 0.35);
    }
    else if (m == 8) g = pow(saturate(c), 1.3) * float3(0.80, 0.92, 1.05) + float3(0.0, 0.01, 0.03);
    return saturate(lerp(c, saturate(g), strength));
}
float4 main(PS_INPUT input) : SV_Target {
    float3 c = Grade(mode, texture0.Sample(sampler0, input.uv).rgb);
    float2 d = (input.uv - 0.5) * float2(aspect, 1.0) * 2.0;
    float r = length(d) / sqrt(aspect * aspect + 1.0);
    c *= 1.0 - vignette * smoothstep(0.35, 1.0, r);
    return float4(c, 1.0);
}
)";

static float Sat(float v) { return v < 0 ? 0 : v > 1 ? 1 : v; }

void GradeCpu(int m, float strength, const float in[3], float out[3]) {
    float c[3] = {in[0], in[1], in[2]}, g[3] = {c[0], c[1], c[2]};
    float l = c[0] * 0.2126f + c[1] * 0.7152f + c[2] * 0.0722f;
    auto mix = [](float a, float b, float t) { return a + (b - a) * t; };
    switch (m) {
        case 1: g[0] = g[1] = g[2] = l; break;
        case 2:
            g[0] = c[0] * 0.393f + c[1] * 0.769f + c[2] * 0.189f;
            g[1] = c[0] * 0.349f + c[1] * 0.686f + c[2] * 0.168f;
            g[2] = c[0] * 0.272f + c[1] * 0.534f + c[2] * 0.131f;
            break;
        case 3: {
            float n = Sat((std::pow(l, 0.9f) - 0.03f) / 0.85f);
            n = n * n * (3.0f - 2.0f * n);
            g[0] = g[1] = g[2] = n;
            break;
        }
        case 4: {
            const float add[3] = {0.10f, 0.09f, 0.08f};
            for (int i = 0; i < 3; i++) g[i] = mix(c[i], l, 0.35f) * 0.85f + add[i];
            break;
        }
        case 5: {
            const float mul[3] = {1.18f, 1.00f, 0.76f}, add[3] = {0.04f, 0.015f, 0.0f};
            for (int i = 0; i < 3; i++) g[i] = c[i] * mul[i] + add[i];
            break;
        }
        case 6: {
            const float mul[3] = {0.88f, 0.98f, 1.12f};
            for (int i = 0; i < 3; i++) g[i] = mix(c[i], l, 0.2f) * mul[i];
            break;
        }
        case 7:
            for (int i = 0; i < 3; i++) {
                float o = l < 0.5f ? 2.0f * c[i] * l : 1.0f - 2.0f * (1.0f - c[i]) * (1.0f - l);
                g[i] = mix(o, l, 0.35f);
            }
            break;
        case 8: {
            const float mul[3] = {0.80f, 0.92f, 1.05f}, add[3] = {0.0f, 0.01f, 0.03f};
            for (int i = 0; i < 3; i++) g[i] = std::pow(Sat(c[i]), 1.3f) * mul[i] + add[i];
            break;
        }
        default: break;
    }
    for (int i = 0; i < 3; i++) out[i] = Sat(mix(c[i], Sat(g[i]), strength));
}

// ---------------------------------------------------------------------------------------------
// State. Everything below runs on the render thread (the Present hook) unless it says otherwise.

static ID3D11Device* g_device = nullptr;
static ID3D11DeviceContext* g_context = nullptr;
static ID3D11PixelShader* g_ps = nullptr;
static ID3D11Buffer* g_cb = nullptr;
static ID3D11Texture2D* g_src = nullptr;  // this frame's picture, under the filter
static ID3D11ShaderResourceView* g_srcView = nullptr;
static bool g_shaderFailed = false;

static std::atomic<bool> g_active{false};
static std::atomic<int> g_request{0};  // 1 on, -1 off (the launcher)
static ULONGLONG g_requestAt = 0;
static bool g_releaseWhenIdle = false;  // left with a key or button still down: the game waits for the release
static bool g_lastHotkey = false;
static bool g_lastKeys[256] = {};
static WORD g_lastPad = 0;

static int g_filter = 0;
static float g_strength = 1.0f;
static bool g_vignette = false;
static bool g_barHidden = false;
static bool g_shootNow = false;      // this frame: no bar, the picture is saved after it is rendered
static int g_shotCountdown = 0;      // frames until the shot (the bar must be gone from the picture first)
static ULONGLONG g_flashAt = 0;
static std::mutex g_savedMutex;
static std::string g_savedText;     // "Saved: ..." under the bar, from the save thread
static ULONGLONG g_savedUntil = 0;

void Init(ID3D11Device* device, ID3D11DeviceContext* context) {
    g_device = device;
    g_context = context;
}

bool Active() { return g_active; }

static bool Held(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

static bool InputStillHeld() {
    for (int vk : {VK_ESCAPE, VK_SPACE, VK_RETURN, VK_LEFT, VK_RIGHT, VK_UP, VK_DOWN, int('W'), int('A'), int('S'), int('D'),
                   int('Q'), int('E'), VK_RBUTTON})
        if (Held(vk)) return true;
    if (Held(static_cast<int>(g_settings.hotkey))) return true;
    auto pad = xinput::LastRealPad();
    return pad.connected && pad.buttons != 0;
}

static void SetActive(bool on, const char* why) {
    if (g_active.exchange(on) == on) return;
    if (!on) freecam::SetOn(false);  // the game's own camera again
    if (!on) gamehud::SetHidden(false);
    if (on) {
        g_releaseWhenIdle = false;
        gamegate::SetClosed(true);
        xinput::SetBlockGame(true);
        g_barHidden = false;
        g_shotCountdown = 0;
        g_shootNow = false;
        freecam::Install(g_game);  // first use only: checks the build and hooks the camera update
        if (g_settings.hideHud && gamehud::Install(g_game)) gamehud::SetHidden(true);
    } else if (InputStillHeld()) {
        g_releaseWhenIdle = true;  // HandleInput opens the gate once nothing is held
    } else {
        gamegate::SetClosed(false);
        xinput::SetBlockGame(false);
    }
    Log("photo: %s (%s)", on ? "on" : "off", why);
}

void Request(bool on) {
    g_requestAt = GetTickCount64();
    g_request = on ? 1 : -1;
}

void OnResize() {
    if (g_srcView) g_srcView->Release();
    if (g_src) g_src->Release();
    g_srcView = nullptr;
    g_src = nullptr;
}

// A key's press edge, polled every frame (calls from dscboot.dll see the real state through the gate).
static bool Pressed(int vk, bool focus) {
    bool now = focus && Held(vk);
    bool edge = now && !g_lastKeys[vk & 0xFF];
    g_lastKeys[vk & 0xFF] = now;
    return edge;
}

// The self-test: 8 s after the world comes up, photo mode on, then a shot with Natural, Noir + vignette, Ember and
// Ashen at half strength, 1.5 s apart, then off. The log says "photo: self-test ..." and each shot is "photo: saved".
// No key or button is sent: the game is driven by nothing but its own frames. Frames counted while on prove the world
// kept running.
static ULONGLONG g_worldSince = 0;
static int g_testStep = -1;  // -1 not started, 99 done
static ULONGLONG g_testAt = 0;
static unsigned long long g_testFrames = 0;

// Pose self-test ([photo] self_test_poses): a shot from the game's camera, then one per free camera pose, then the
// game's camera again; Natural, no filter. A pose is eye and target in the player's frame: forward (the game camera's
// level forward, which after a warp is the way the character faces), up (world up), right; metres from the player's
// feet. "bonfire" = the built-in set below. The list form: "f,u,r,tf,tu,tr; ..." (eye then target). "abs:" before the
// list: eye and target are world coordinates instead (DSR: the map's MSB frame, which the minimap position read shares),
// for runs that frame a place from its map data rather than from where the character stands.
struct Pose { float eye[3]; float target[3]; std::string name; };
// An orbit around the character, looking at a point 0.4 m ahead of the feet and 0.6 m up: after a DS2 warp the
// bonfire is just ahead; DSR puts the character beside it or facing away, so one of the angles has it in frame.
static const Pose kBonfirePoses[] = {
    {{4.50f, 1.80f, 0.00f}, {0.40f, 0.60f, 0.00f}, "front"},
    {{2.25f, 2.20f, 3.90f}, {0.40f, 0.60f, 0.00f}, "front right"},
    {{2.25f, 2.20f, -3.90f}, {0.40f, 0.60f, 0.00f}, "front left"},
    {{-2.25f, 2.20f, 3.90f}, {0.40f, 0.60f, 0.00f}, "back right"},
    {{-2.25f, 2.20f, -3.90f}, {0.40f, 0.60f, 0.00f}, "back left"},
    {{-4.50f, 2.20f, 0.00f}, {0.40f, 0.60f, 0.00f}, "behind"},
    {{7.00f, 3.50f, 0.00f}, {0.40f, 0.60f, 0.00f}, "front, wide"},
};
static std::vector<Pose> g_poses;
static bool g_posesAbs = false;
static float g_origin[3] = {}, g_fwd[3] = {}, g_right[3] = {};
static int g_poseStep = -1;  // -1 not started, 99 done

// ---------------------------------------------------------------------------------------------
// The character out of the picture ([photo] hide_player = 1, DS2 self-test only). For each free camera pose's shot the
// character's physics position is held hide_player_lift m (25) straight up (written every frame) and put back after it;
// the "Rest at bonfire" prompt goes with it. The poses are placed from the position read before, so they still frame
// the bonfire's place. hide_player_chain lists what is written ("0xF8,0xF0,0x20; 0x90": [[player+0xF8]+0xF0]+0x20,
// player+0x90); a float3 that does not hold the position now is skipped. The game rewrites PlayerCtrl+0x90 every frame
// from the physics pair, so only that pair moves the model (docs/research/photo-freecam.md F23). The drops can kill the
// character (Far Fire), so this is for runs on copied saves. hide_player_probe = 1 logs every float3 in, one and two
// pointers away from the player object that matches its position and shoots pose 1 with nothing lifted, poses 2..4
// with the matches 0, 1 and 2 pointers away, the rest with all of them, logging which ones the game wrote back.
static std::atomic<uintptr_t> g_player{0};
struct Lift { uintptr_t at; float pos[3]; int level; std::string where; };
static std::vector<Lift> g_lifts;
static uintptr_t g_liftPlayer = 0;  // the character object the lifts were found on
static int g_liftGroup = -1;  // -1 nothing held; 0..2 pointers away from the player object; 9 all
// 8 m still showed the character in the front pose; 25 m is out of every pose's frame.

void SetPlayer(uintptr_t player) { g_player = player; }

static bool HideOn() { return g_settings.hidePlayer && g_game == GameId::Ds2; }

static bool WriteF3(uintptr_t at, const float v[3]) {
    SIZE_T n = 0;
    return WriteProcessMemory(GetCurrentProcess(), reinterpret_cast<void*>(at), v, 12, &n) && n == 12;
}

static bool Close3(const float a[3], const float b[3]) {
    return std::fabs(a[0] - b[0]) < 0.05f && std::fabs(a[1] - b[1]) < 0.05f && std::fabs(a[2] - b[2]) < 0.05f;
}

static void ScanForPos(uintptr_t base, size_t size, const float p[3], int level, const std::string& where) {
    std::vector<uint8_t> buf(size);
    if (!SafeRead(reinterpret_cast<void*>(base), buf.data(), size)) return;
    for (size_t off = 0; off + 12 <= size; off += 4) {
        float v[3];
        std::memcpy(v, buf.data() + off, 12);
        if (!Close3(v, p)) continue;
        bool seen = false;
        for (const auto& l : g_lifts) seen = seen || l.at == base + off;
        if (seen) continue;
        char name[96];
        snprintf(name, sizeof(name), "%s+0x%zX", where.c_str(), off);
        g_lifts.push_back({base + off, {v[0], v[1], v[2]}, level, name});
    }
}

// "0xF8,0xF0,0x20; 0x90" -> {{0xF8,0xF0,0x20},{0x90}}: [[player+0xF8]+0xF0]+0x20, player+0x90.
static std::vector<std::vector<intptr_t>> ParseChains(const std::wstring& text) {
    std::vector<std::vector<intptr_t>> out;
    std::string s(text.begin(), text.end());
    size_t at = 0;
    while (at <= s.size()) {
        size_t end = s.find(';', at);
        std::string one = s.substr(at, end == std::string::npos ? std::string::npos : end - at);
        std::vector<intptr_t> chain;
        size_t p = 0;
        while (p < one.size()) {
            size_t comma = one.find(',', p);
            std::string part = one.substr(p, comma == std::string::npos ? std::string::npos : comma - p);
            unsigned long long v = 0;
            if (sscanf_s(part.c_str(), " %llx", &v) == 1) chain.push_back(static_cast<intptr_t>(v));
            if (comma == std::string::npos) break;
            p = comma + 1;
        }
        if (!chain.empty()) out.push_back(chain);
        if (end == std::string::npos) break;
        at = end + 1;
    }
    return out;
}
// Before the poses: what to lift. Returns false when nothing was found (the poses are shot with the character).
static bool FindLifts() {
    g_lifts.clear();
    uintptr_t player = g_player.load();
    g_liftPlayer = player;
    float p[3];
    if (!player || !SafeRead(reinterpret_cast<void*>(player + 0x90), p, 12)) {
        Log("photo: hide player: no player object (0x%llx)", static_cast<unsigned long long>(player));
        return false;
    }
    if (g_settings.hideProbe) {
        ScanForPos(player, 0x1000, p, 0, "player");
        for (size_t off = 0; off < 0x800; off += 8) {
            uintptr_t q = 0;
            if (!ReadPtr(player + off, q) || q < 0x10000 || q > 0x7FFFFFFFFFFFull || (q & 7) || q == player) continue;
            char where[48];
            snprintf(where, sizeof(where), "[player+0x%zX]", off);
            ScanForPos(q, 0x600, p, 1, where);
            // Two pointers away (the physics and model objects hang off the ones above).
            for (size_t off2 = 0; off2 < 0x200; off2 += 8) {
                uintptr_t r = 0;
                if (!ReadPtr(q + off2, r) || r < 0x10000 || r > 0x7FFFFFFFFFFFull || (r & 7) || r == player || r == q) continue;
                char where2[80];
                snprintf(where2, sizeof(where2), "[[player+0x%zX]+0x%zX]", off, off2);
                ScanForPos(r, 0x400, p, 2, where2);
            }
        }
    } else {
        for (const auto& chain : ParseChains(g_settings.hideChain)) {
            uintptr_t at = player;
            std::string where = "player";
            bool ok = true;
            for (size_t i = 0; i < chain.size() && ok; ++i) {
                char hop[24];
                snprintf(hop, sizeof(hop), "+0x%llX", static_cast<unsigned long long>(chain[i]));
                if (i + 1 < chain.size()) {
                    uintptr_t q = 0;
                    ok = ReadPtr(at + chain[i], q) && q;
                    at = q;
                    where = "[" + where + hop + "]";
                } else {
                    at += chain[i];
                    where += hop;
                }
            }
            float v[3];
            // Only a float3 that holds the character's position now is lifted (a stale chain writes nothing).
            if (!ok || !SafeRead(reinterpret_cast<void*>(at), v, 12) || !Close3(v, p)) {
                Log("photo: hide player: %s does not hold the position; skipped", where.c_str());
                continue;
            }
            g_lifts.push_back({at, {v[0], v[1], v[2]}, static_cast<int>(chain.size()) - 1, where});
        }
    }    std::string list;
    for (const auto& l : g_lifts) list += " " + l.where;
    Log("photo: hide player: position %.2f %.2f %.2f, %d float3 to lift:%s", p[0], p[1], p[2],
        static_cast<int>(g_lifts.size()), list.c_str());
    return !g_lifts.empty();
}

// Groups: -1 nothing, 0..2 the matches at that many pointers from the player object, 9 all of them.
static bool InGroup(const Lift& l, int group) { return group == 9 || l.level == group; }
static std::vector<std::string> g_overwritten;

static void HoldLift() {
    if (g_liftGroup < 0) return;
    // The character object changed (a death and respawn): what was found may be freed memory now; write nothing.
    if (g_player.load() != g_liftPlayer) {
        Log("photo: hide player: the character object changed; lift dropped");
        g_liftGroup = -1;
        g_lifts.clear();
        return;
    }
    for (const auto& l : g_lifts) {
        if (!InGroup(l, g_liftGroup)) continue;
        // Up by hide_player_lift, or by hide_player_offset in the player's frame (back out of a low room).
        float up[3] = {l.pos[0], l.pos[1] + g_settings.hideLift, l.pos[2]};
        if (g_settings.hideHasOffset) {
            const float* o = g_settings.hideOffset;
            for (int i = 0; i < 3; ++i) up[i] = l.pos[i] + g_fwd[i] * o[0] + g_right[i] * o[2];
            up[1] += o[1];
        }
        float now[3];
        // Probe: which lifted values the game itself put back since the last frame (it computes them from elsewhere).
        if (g_settings.hideProbe && SafeRead(reinterpret_cast<void*>(l.at), now, 12) && std::fabs(now[1] - up[1]) > 0.1f &&
            std::find(g_overwritten.begin(), g_overwritten.end(), l.where) == g_overwritten.end())
            g_overwritten.push_back(l.where);
        WriteF3(l.at, up);
    }
}

static void SetLift(int group) {
    if (group == g_liftGroup) return;
    if (g_liftGroup >= 0) {
        if (g_settings.hideProbe) {
            std::string list;
            for (const auto& w : g_overwritten) list += " " + w;
            Log("photo: hide player: the game wrote back %d of them:%s", static_cast<int>(g_overwritten.size()), list.c_str());
        }
        for (const auto& l : g_lifts) WriteF3(l.at, l.pos);
    }
    g_overwritten.clear();
    g_liftGroup = group;
    HoldLift();
    if (group >= 0 && g_settings.hideHasOffset)
        Log("photo: hide player: moved %.1f %.1f %.1f (forward, up, right; group %d)", g_settings.hideOffset[0],
            g_settings.hideOffset[1], g_settings.hideOffset[2], group);
    else if (group >= 0)
        Log("photo: hide player: lifted %.1f m (group %d)", g_settings.hideLift, group);
    else Log("photo: hide player: put back");
}

static void ParsePoses() {
    g_poses.clear();
    std::string text(g_settings.poses.begin(), g_settings.poses.end());
    g_posesAbs = text.rfind("abs:", 0) == 0;
    if (g_posesAbs) text = text.substr(4);
    if (text == "bonfire") {
        for (const auto& p : kBonfirePoses) g_poses.push_back(p);
        return;
    }
    size_t at = 0;
    while (at < text.size()) {
        size_t end = text.find(';', at);
        std::string one = text.substr(at, end == std::string::npos ? std::string::npos : end - at);
        Pose p{};
        if (sscanf_s(one.c_str(), " %f , %f , %f , %f , %f , %f", &p.eye[0], &p.eye[1], &p.eye[2], &p.target[0],
                     &p.target[1], &p.target[2]) == 6) {
            p.name = "pose " + std::to_string(g_poses.size() + 1);
            g_poses.push_back(p);
        }
        if (end == std::string::npos) break;
        at = end + 1;
    }
}

// The player's frame from the game's camera (behind the character after a warp) and the minimap's position read; when
// that read is missing or not 1..12 m ahead of the camera, the feet are guessed 3.2 m ahead and 1.6 m down.
static bool PlayerFrame() {
    float rows[4][4];
    if (!freecam::GameRows(rows)) return false;
    float f[3] = {rows[2][0], 0, rows[2][2]};
    float fl = std::sqrt(f[0] * f[0] + f[2] * f[2]);
    float r[3] = {rows[0][0], 0, rows[0][2]};
    float rl = std::sqrt(r[0] * r[0] + r[2] * r[2]);
    if (fl < 1e-3f || rl < 1e-3f) return false;
    f[0] /= fl;
    f[2] /= fl;
    r[0] /= rl;
    r[2] /= rl;
    const float* cam = rows[3];
    float p[3] = {};
    bool read = minimap::LastPosition(p);
    float dx = p[0] - cam[0], dz = p[2] - cam[2];
    float ahead = dx * f[0] + dz * f[2], dist = std::sqrt(dx * dx + dz * dz);
    bool usable = read && dist > 1.0f && dist < 12.0f && ahead > 0.5f * dist && std::fabs(p[1] - cam[1]) < 6.0f;
    if (read && !usable)
        Log("photo: self-test: position read %.2f %.2f %.2f is not ahead of the camera (%.2f m, %.2f ahead)", p[0], p[1],
            p[2], dist, ahead);
    if (!usable) {
        p[0] = cam[0] + f[0] * 3.2f;
        p[1] = cam[1] - 1.6f;
        p[2] = cam[2] + f[2] * 3.2f;
    }
    std::memcpy(g_origin, p, sizeof(p));
    std::memcpy(g_fwd, f, sizeof(f));
    std::memcpy(g_right, r, sizeof(r));
    Log("photo: self-test: player frame at %.2f %.2f %.2f (%s), camera %.2f %.2f %.2f, forward %.3f %.3f, right %.3f %.3f",
        p[0], p[1], p[2], usable ? "position read" : "guessed", cam[0], cam[1], cam[2], f[0], f[2], r[0], r[2]);
    return true;
}

static void ToWorld(const float local[3], float out[3]) {
    for (int i = 0; i < 3; ++i) out[i] = g_origin[i] + g_fwd[i] * local[0] + g_right[i] * local[2];
    out[1] += local[1];
}

static bool g_hideFound = false;
// Lifted only around each shot: held up for 13 s DS2 counts a fall and the character dies (pilot, Far Fire).
static ULONGLONG g_putBackAt = 0;

static void PoseTest(bool inWorld) {
    ULONGLONG now = GetTickCount64();
    if (!inWorld) { g_worldSince = 0; g_liftGroup = -1; return; }
    HoldLift();
    if (!g_worldSince) g_worldSince = now;
    if (g_poseStep == 99) return;
    if (g_active) g_testFrames++;
    const int n = static_cast<int>(g_poses.size());
    if (g_poseStep == -1) {
        if (now - g_worldSince < static_cast<ULONGLONG>(g_settings.selfTestDelayMs)) return;
        ParsePoses();
        Log("photo: self-test: start (%d pose(s))", static_cast<int>(g_poses.size()));
        SetActive(true, "self-test");
        g_filter = 0;
        g_strength = 1.0f;
        g_vignette = false;
        g_poseStep = 0;
        g_testAt = now + 1000;
        return;
    }
    if (g_putBackAt && now >= g_putBackAt) {
        SetLift(-1);
        g_putBackAt = 0;
    }
    if (now < g_testAt) return;
    if (g_poseStep == 0) {
        Log("photo: self-test: shot 1 (the game's camera)");
        g_shotCountdown = 3;
        g_poseStep = 1;
        g_testAt = now + 1200;
        return;
    }
    if (g_poseStep == 1) {
        if (!freecam::Available() || n == 0 || !PlayerFrame()) {
            Log("photo: self-test: no free camera poses (free camera %s, %d pose(s))",
                freecam::Available() ? "ready" : "off", n);
            g_poseStep = 2 + 2 * n;
            g_testAt = now;
            return;
        }
        freecam::SetOn(true);
        g_hideFound = HideOn() && FindLifts();
        g_poseStep = 2;
        g_testAt = now + 700;
        return;
    }
    if (g_poseStep >= 2 && g_poseStep < 2 + 2 * n) {
        int k = (g_poseStep - 2) / 2;
        if ((g_poseStep - 2) % 2 == 0) {
            float eye[3], target[3];
            if (g_posesAbs) {
                std::memcpy(eye, g_poses[k].eye, sizeof(eye));
                std::memcpy(target, g_poses[k].target, sizeof(target));
            } else {
                ToWorld(g_poses[k].eye, eye);
                ToWorld(g_poses[k].target, target);
            }
            // Found again before each lift: after a death the respawned character's objects are new ones.
            if (g_hideFound && !g_settings.hideProbe) FindLifts();
            if (g_hideFound) SetLift(g_settings.hideProbe ? (k == 0 ? -1 : k == 1 ? 0 : k == 2 ? 1 : k == 3 ? 2 : 9) : 9);
            freecam::LookAt(eye, target);
            Log("photo: self-test: pose %d (%s): eye %.2f %.2f %.2f, target %.2f %.2f %.2f", k + 1,
                g_poses[k].name.c_str(), eye[0], eye[1], eye[2], target[0], target[1], target[2]);
            g_poseStep++;
            g_testAt = now + 300;
            return;
        }
        float pos[3] = {};
        freecam::Position(pos);
        Log("photo: self-test: shot %d (pose %d, free camera at %.2f %.2f %.2f)", k + 2, k + 1, pos[0], pos[1], pos[2]);
        g_shotCountdown = 40;  // DS3 shows the moved camera a few frames late (photo-freecam.md F22)
        if (g_hideFound) g_putBackAt = now + 1100;  // the shot is saved ~0.7 s after this
        g_poseStep++;
        // On the ground 1.5 s before the next lift: with 0.4 s DS2 kept counting a fall and killed the character (Far Fire).
        g_testAt = now + (g_hideFound ? 2600 : 1500);
        return;
    }
    if (g_poseStep == 2 + 2 * n) {
        SetLift(-1);
        freecam::SetOn(false);
        g_poseStep++;
        g_testAt = now + 1200;
        return;
    }
    if (g_poseStep == 3 + 2 * n) {
        Log("photo: self-test: shot %d (the game's camera again)", n + 2);
        g_shotCountdown = 3;
        g_poseStep++;
        g_testAt = now + 1500;
        return;
    }
    SetActive(false, "self-test");
    Log("photo: self-test: done, %llu frames presented while on (the game kept running: %s)", g_testFrames,
        g_testFrames > 60 ? "yes" : "NO");
    g_poseStep = 99;
}

static void SelfTest(bool inWorld) {
    if (!g_settings.poses.empty()) {
        PoseTest(inWorld);
        return;
    }
    ULONGLONG now = GetTickCount64();
    if (!inWorld) { g_worldSince = 0; return; }
    if (!g_worldSince) g_worldSince = now;
    if (g_testStep == 99) return;
    if (g_active) g_testFrames++;
    struct Shot { int filter; float strength; bool vignette; };
    static const Shot shots[] = {{0, 1.0f, false}, {3, 1.0f, true}, {5, 1.0f, false}, {1, 0.5f, false}};
    const int n = static_cast<int>(sizeof(shots) / sizeof(shots[0]));
    if (g_testStep == -1) {
        if (now - g_worldSince < static_cast<ULONGLONG>(g_settings.selfTestDelayMs)) return;
        Log("photo: self-test: start");
        SetActive(true, "self-test");
        g_testStep = 0;
        g_testAt = now + 1000;
        return;
    }
    if (now < g_testAt) return;
    if (g_testStep < n) {
        g_filter = shots[g_testStep].filter;
        g_strength = shots[g_testStep].strength;
        g_vignette = shots[g_testStep].vignette;
        g_shotCountdown = 3;  // the filter shows for a frame or two first
        Log("photo: self-test: shot %d (%s, %d%%%s)", g_testStep + 1, kFilters[g_filter].c_str(),
            static_cast<int>(g_strength * 100), g_vignette ? ", vignette" : "");
        g_testStep++;
        g_testAt = now + 1500;
        return;
    }
    if (g_testStep == n && freecam::Available()) {
        // The free camera: on (it starts where the game's camera is), then up 2 m, back 3 m and turned 0.6 rad, a shot.
        float game[3] = {};
        freecam::GamePosition(game);
        freecam::SetOn(true);
        Log("photo: self-test: free camera on at the game's camera %.2f %.2f %.2f", game[0], game[1], game[2]);
        g_testStep++;
        g_testAt = now + 700;
        return;
    }
    if (g_testStep == n + 1 && freecam::On()) {
        freecam::Move(0, 2.0f, -3.0f, 0.6f, 0);
        g_filter = 0;
        g_strength = 1.0f;
        g_vignette = false;
        g_shotCountdown = 40;  // DS3 shows the moved camera a few frames late (photo-freecam.md F22)
        Log("photo: self-test: shot %d (free camera moved up 2, back 3, turned 0.6)", n + 1);
        g_testStep++;
        g_testAt = now + 1500;
        return;
    }
    if (g_testStep == n + 2 && freecam::On()) {
        float pos[3] = {}, game[3] = {};
        freecam::Position(pos);
        freecam::GamePosition(game);
        freecam::SetOn(false);
        Log("photo: self-test: free camera at %.2f %.2f %.2f (the game's camera %.2f %.2f %.2f, the world went on under it)",
            pos[0], pos[1], pos[2], game[0], game[1], game[2]);
        g_testStep++;
        g_testAt = now + 1200;
        return;
    }
    if (g_testStep == n + 3) {
        float game[3] = {};
        freecam::GamePosition(game);
        Log("photo: self-test: shot %d (the game's camera again at %.2f %.2f %.2f)", n + 2, game[0], game[1], game[2]);
        g_shotCountdown = 3;
        g_testStep++;
        g_testAt = now + 1500;
        return;
    }
    SetActive(false, "self-test");
    g_filter = 0;
    g_strength = 1.0f;
    g_vignette = false;
    Log("photo: self-test: done, %llu frames presented while on (the game kept running: %s)", g_testFrames,
        g_testFrames > 60 ? "yes" : "NO");
    g_testStep = 99;
}

// The free camera (freecam.h): WASD move, Q / E down / up, the mouse with the right button held looks, Shift faster,
// Ctrl slower; on a pad the left stick moves, the right stick looks, LT / RT down / up, L3 held faster.
static LARGE_INTEGER g_lastTick{};

static float Stick(SHORT v) {
    float f = v / 32767.0f;
    if (std::fabs(f) < 0.24f) return 0;
    return f > 0 ? (f - 0.24f) / 0.76f : (f + 0.24f) / 0.76f;
}

static void FreeCamera(bool focus, const xinput::Pad& pad, bool on) {
    LARGE_INTEGER now, freq;
    QueryPerformanceCounter(&now);
    QueryPerformanceFrequency(&freq);
    float dt = g_lastTick.QuadPart ? static_cast<float>(now.QuadPart - g_lastTick.QuadPart) / freq.QuadPart : 0.0f;
    g_lastTick = now;
    if (!on || dt <= 0) return;
    if (dt > 0.1f) dt = 0.1f;
    float speed = 3.0f;  // metres a second
    float right = 0, up = 0, fwd = 0, yaw = 0, pitch = 0;
    if (focus) {
        if (Held(VK_SHIFT)) speed *= 4;
        if (Held(VK_CONTROL)) speed *= 0.25f;
        right += (Held('D') ? 1 : 0) - (Held('A') ? 1 : 0);
        fwd += (Held('W') ? 1 : 0) - (Held('S') ? 1 : 0);
        up += (Held('E') ? 1 : 0) - (Held('Q') ? 1 : 0);
        if (Held(VK_RBUTTON) && ImGui::GetCurrentContext()) {
            ImVec2 d = ImGui::GetIO().MouseDelta;
            yaw += d.x * 0.0035f;
            pitch += d.y * 0.0035f;
        }
    }
    if (pad.connected) {
        float s = (pad.buttons & 0x0040) ? 4.0f : 1.0f;  // L3
        right += Stick(pad.lx) * s;
        fwd += Stick(pad.ly) * s;
        up += (pad.rightTrigger - pad.leftTrigger) / 255.0f * s;
        yaw += Stick(pad.rx) * 2.0f * dt;
        pitch -= Stick(pad.ry) * 2.0f * dt;
    }
    if (right || up || fwd || yaw || pitch) freecam::Move(right * speed * dt, up * speed * dt, fwd * speed * dt, yaw, pitch);
}

void HandleInput(bool focus, bool inWorld, bool blocked) {
    if (g_settings.selfTest && g_settings.enabled && !blocked) SelfTest(inWorld);
    if (g_releaseWhenIdle && !g_active && !InputStillHeld()) {
        g_releaseWhenIdle = false;
        gamegate::SetClosed(false);
        xinput::SetBlockGame(false);
    }
    bool hotkey = focus && Held(static_cast<int>(g_settings.hotkey));
    bool hotkeyEdge = hotkey && !g_lastHotkey;
    g_lastHotkey = hotkey;
    xinput::Pad pad = xinput::LastRealPad();
    WORD pressed = pad.connected ? pad.buttons & ~g_lastPad : 0;
    g_lastPad = pad.connected ? pad.buttons : 0;

    int request = g_request.load();
    if (request && GetTickCount64() - g_requestAt > 5000) {
        Log("photo: the launcher's request was dropped (the game was not free within 5 s)");
        g_request = 0;
        request = 0;
    }
    if (!g_active) {
        // Keep the edges current so a key held on the way in is not a press inside.
        for (int vk : {VK_ESCAPE, VK_SPACE, VK_RETURN, VK_LEFT, VK_RIGHT, VK_UP, VK_DOWN, int('Q'), int('E'), int('V'), int('H'), int('C')})
            Pressed(vk, focus);
        if (!g_settings.enabled || !inWorld || blocked) return;
        if (request == 1) {
            g_request = 0;
            SetActive(true, "the launcher");
        } else if (hotkeyEdge) {
            SetActive(true, "hotkey");
        }
        return;
    }
    if (request == -1) {
        g_request = 0;
        SetActive(false, "the launcher");
        return;
    }
    if (request == 1) g_request = 0;
    if (!inWorld) {
        SetActive(false, "left the world");
        return;
    }
    bool leave = hotkeyEdge || Pressed(VK_ESCAPE, focus) || (pressed & 0x2000);  // B
    if (leave) {
        SetActive(false, "closed");
        return;
    }
    int n = static_cast<int>(kFilters.size());
    bool free = freecam::On();
    if (Pressed('C', focus) || (pressed & 0x0020)) {  // View / Back
        if (freecam::Available()) {
            freecam::SetOn(!free);
            Log("photo: free camera %s", free ? "off" : "on");
        }
        free = freecam::On();
    }
    FreeCamera(focus, pad, free);
    bool q = Pressed('Q', focus), e = Pressed('E', focus);  // the camera's down / up while it is free
    if (Pressed(VK_RIGHT, focus) | (e && !free) || (pressed & 0x0200)) g_filter = (g_filter + 1) % n;  // RB
    if (Pressed(VK_LEFT, focus) | (q && !free) || (pressed & 0x0100)) g_filter = (g_filter + n - 1) % n;  // LB
    if (Pressed(VK_UP, focus) || (pressed & 0x0001)) g_strength = std::fmin(1.0f, g_strength + 0.1f);
    if (Pressed(VK_DOWN, focus) || (pressed & 0x0002)) g_strength = std::fmax(0.1f, g_strength - 0.1f);
    if (Pressed('V', focus) || (pressed & 0x4000)) g_vignette = !g_vignette;  // X
    if (Pressed('H', focus) || (pressed & 0x8000)) g_barHidden = !g_barHidden;  // Y
    bool shoot = Pressed(VK_SPACE, focus) | Pressed(VK_RETURN, focus) || (pressed & 0x1000);  // A
    if (shoot && g_shotCountdown == 0 && !g_shootNow) g_shotCountdown = 2;
}

bool WantsFrame() {
    if (!g_active) return false;
    return true;
}

static bool EnsureShader() {
    if (g_ps || g_shaderFailed) return g_ps != nullptr;
    ID3DBlob* code = nullptr;
    ID3DBlob* errors = nullptr;
    HRESULT hr = D3DCompile(kShader, strlen(kShader), "photo", nullptr, nullptr, "main", "ps_4_0", 0, 0, &code, &errors);
    if (FAILED(hr) || !code) {
        Log("photo: the filter shader did not compile (0x%08lX) %s", hr,
            errors ? static_cast<const char*>(errors->GetBufferPointer()) : "");
        if (errors) errors->Release();
        g_shaderFailed = true;
        return false;
    }
    if (errors) errors->Release();
    hr = g_device->CreatePixelShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &g_ps);
    code->Release();
    D3D11_BUFFER_DESC bd{};
    bd.ByteWidth = 16;
    bd.Usage = D3D11_USAGE_DYNAMIC;
    bd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    bd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
    if (FAILED(hr) || FAILED(g_device->CreateBuffer(&bd, nullptr, &g_cb))) {
        Log("photo: the filter could not be set up");
        g_shaderFailed = true;
        if (g_ps) g_ps->Release();
        g_ps = nullptr;
        return false;
    }
    return true;
}

static bool EnsureSource(ID3D11Texture2D* back) {
    D3D11_TEXTURE2D_DESC d{};
    back->GetDesc(&d);
    if (d.SampleDesc.Count != 1) return false;
    if (g_src) {
        D3D11_TEXTURE2D_DESC have{};
        g_src->GetDesc(&have);
        if (have.Width != d.Width || have.Height != d.Height || have.Format != d.Format) OnResize();
    }
    if (g_src) return true;
    D3D11_TEXTURE2D_DESC sd = d;
    sd.Usage = D3D11_USAGE_DEFAULT;
    sd.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    sd.CPUAccessFlags = 0;
    sd.MiscFlags = 0;
    sd.MipLevels = 1;
    sd.ArraySize = 1;
    if (FAILED(g_device->CreateTexture2D(&sd, nullptr, &g_src)) || !g_src) return false;
    if (FAILED(g_device->CreateShaderResourceView(g_src, nullptr, &g_srcView))) {
        OnResize();
        return false;
    }
    return true;
}

// ImGui draw callbacks: the filter's pixel shader for the one full-screen image, then the game's own constant buffer
// back in slot 0 (ImGui's state backup does not cover the pixel shader's constant buffers).
static ID3D11Buffer* g_savedPsCb = nullptr;

static void BeginFilter(const ImDrawList*, const ImDrawCmd*) {
    g_context->PSGetConstantBuffers(0, 1, &g_savedPsCb);
    g_context->PSSetShader(g_ps, nullptr, 0);
    g_context->PSSetConstantBuffers(0, 1, &g_cb);
}

static void EndFilter(const ImDrawList*, const ImDrawCmd*) {
    g_context->PSSetConstantBuffers(0, 1, &g_savedPsCb);
    if (g_savedPsCb) g_savedPsCb->Release();
    g_savedPsCb = nullptr;
}

static const unsigned kGold = 0xC9A55C, kText = 0xD8D0C0, kDim = 0x8F8676;
static ImVec4 Hex(unsigned rgb, float a = 1.0f) {
    return ImVec4(((rgb >> 16) & 0xFF) / 255.0f, ((rgb >> 8) & 0xFF) / 255.0f, (rgb & 0xFF) / 255.0f, a);
}

static void DrawBar() {
    ImGuiIO& io = ImGui::GetIO();
    float s = io.DisplaySize.y / 1080.0f;
    if (s < 0.8f) s = 0.8f;
    ImGui::SetNextWindowPos(ImVec2(io.DisplaySize.x * 0.5f, io.DisplaySize.y - 36 * s), ImGuiCond_Always, ImVec2(0.5f, 1.0f));
    ImGui::SetNextWindowBgAlpha(0.72f);
    ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(22 * s, 14 * s));
    ImGui::PushStyleVar(ImGuiStyleVar_WindowRounding, 3 * s);
    ImGuiWindowFlags flags = ImGuiWindowFlags_NoDecoration | ImGuiWindowFlags_AlwaysAutoResize | ImGuiWindowFlags_NoMove |
                             ImGuiWindowFlags_NoSavedSettings | ImGuiWindowFlags_NoFocusOnAppearing | ImGuiWindowFlags_NoNav;
    if (ImGui::Begin("##photo", nullptr, flags)) {
        ImGui::TextColored(Hex(kGold), "PHOTO MODE");
        ImGui::SameLine(0, 24 * s);
        if (ImGui::ArrowButton("##prev", ImGuiDir_Left)) g_filter = (g_filter + static_cast<int>(kFilters.size()) - 1) % static_cast<int>(kFilters.size());
        ImGui::SameLine();
        ImGui::TextColored(Hex(kText), "%-8s", kFilters[g_filter].c_str());
        ImGui::SameLine();
        if (ImGui::ArrowButton("##next", ImGuiDir_Right)) g_filter = (g_filter + 1) % static_cast<int>(kFilters.size());
        if (g_filter != 0) {
            ImGui::SameLine(0, 16 * s);
            ImGui::TextColored(Hex(kDim), "%d%%", static_cast<int>(std::lround(g_strength * 100)));
        }
        ImGui::SameLine(0, 16 * s);
        ImGui::Checkbox("Vignette", &g_vignette);
        ImGui::SameLine(0, 24 * s);
        if (ImGui::Button("Take photo")) g_shotCountdown = 2;
        ImGui::SameLine(0, 12 * s);
        if (ImGui::Button("Done")) SetActive(false, "Done clicked");
        bool pad = xinput::LastRealPad().connected;
        bool free = freecam::On();
        if (freecam::Available()) {
            ImGui::SameLine(0, 16 * s);
            bool want = free;
            if (ImGui::Checkbox("Free camera", &want)) freecam::SetOn(want);
        }
        ImGui::TextColored(Hex(kDim), pad ? "A photo   LB/RB filter   D-pad strength   X vignette   Y hide   B done"
                                          : "Space photo   Left/Right filter   Up/Down strength   V vignette   H hide   F9/Esc done");
        if (freecam::Available())
            ImGui::TextColored(Hex(kDim), pad ? (free ? "Left stick move   Right stick look   LT/RT down/up   L3 faster   View: back to the game's camera"
                                                      : "View: free camera")
                                              : (free ? "WASD move   Q/E down/up   right mouse look   Shift faster   C: back to the game's camera"
                                                      : "C: free camera"));
        std::lock_guard<std::mutex> lock(g_savedMutex);
        if (GetTickCount64() < g_savedUntil) ImGui::TextColored(Hex(kGold), "%s", g_savedText.c_str());
    }
    ImGui::End();
    ImGui::PopStyleVar(2);
}

void Draw(ID3D11Texture2D* back) {
    if (!g_active) return;
    ImGuiIO& io = ImGui::GetIO();
    if (g_shotCountdown > 0 && --g_shotCountdown == 0) g_shootNow = true;
    bool filtered = g_filter != 0 || g_vignette;
    if (filtered && back && EnsureShader() && EnsureSource(back)) {
        g_context->CopyResource(g_src, back);
        D3D11_MAPPED_SUBRESOURCE m{};
        if (SUCCEEDED(g_context->Map(g_cb, 0, D3D11_MAP_WRITE_DISCARD, 0, &m))) {
            struct { int mode; float strength, vignette, aspect; } c{
                g_filter, g_filter ? g_strength : 0.0f, g_vignette ? 0.55f : 0.0f,
                io.DisplaySize.y > 0 ? io.DisplaySize.x / io.DisplaySize.y : 1.0f};
            memcpy(m.pData, &c, sizeof(c));
            g_context->Unmap(g_cb, 0);
        }
        ImDrawList* dl = ImGui::GetBackgroundDrawList();
        dl->AddCallback(BeginFilter, nullptr);
        dl->AddImage(reinterpret_cast<ImTextureID>(g_srcView), ImVec2(0, 0), io.DisplaySize);
        dl->AddCallback(EndFilter, nullptr);
        dl->AddCallback(ImDrawCallback_ResetRenderState, nullptr);
    }
    io.MouseDrawCursor = !g_barHidden && !g_shootNow && g_shotCountdown == 0;
    // A short white flash after a shot, the way a camera does it.
    ULONGLONG since = GetTickCount64() - g_flashAt;
    if (g_flashAt && since < 220) {
        float a = 0.45f * (1.0f - since / 220.0f);
        ImGui::GetForegroundDrawList()->AddRectFilled(ImVec2(0, 0), io.DisplaySize, ImGui::GetColorU32(ImVec4(1, 1, 1, a)));
    }
    if (!g_barHidden && !g_shootNow && g_shotCountdown == 0) DrawBar();
}

static std::wstring Widen(const std::string& s) { return std::wstring(s.begin(), s.end()); }

static void SaveAsync(std::vector<uint8_t> bgra, int w, int h, std::string filter) {
    std::wstring dir = g_settings.dir;
    GameId game = g_game;
    std::thread([bgra = std::move(bgra), w, h, filter, dir, game]() {
        CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        const char* name = GameName(game);
        std::wstring folder = dir + L"\\" + Widen(name);
        SHCreateDirectoryExW(nullptr, folder.c_str(), nullptr);
        SYSTEMTIME t{};
        GetLocalTime(&t);
        char stamp[64];
        snprintf(stamp, sizeof(stamp), "%04u-%02u-%02u_%02u-%02u-%02u", t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute, t.wSecond);
        std::string game3 = name;
        for (auto& ch : game3) ch = static_cast<char>(toupper(ch));
        std::string file = game3 + "_" + stamp + "_" + filter;
        std::wstring path = folder + L"\\" + Widen(file) + L".png";
        for (int i = 2; GetFileAttributesW(path.c_str()) != INVALID_FILE_ATTRIBUTES && i < 100; i++)
            path = folder + L"\\" + Widen(file) + L"-" + std::to_wstring(i) + L".png";
        // Written beside, then moved in: the launcher's gallery never sees half a file.
        std::wstring part = path + L".part";
        bool ok = selftest::SavePng(part, w, h, bgra) && MoveFileExW(part.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING);
        if (!ok) DeleteFileW(part.c_str());
        std::string narrow(path.begin(), path.end());
        Log("photo: %s %s (%dx%d)", ok ? "saved" : "could not save", narrow.c_str(), w, h);
        {
            std::lock_guard<std::mutex> lock(g_savedMutex);
            g_savedText = ok ? "Saved to the gallery" : "The photo could not be saved";
            g_savedUntil = GetTickCount64() + 2500;
        }
        CoUninitialize();
    }).detach();
}

void AfterRender(ID3D11Texture2D* back) {
    if (!g_shootNow) return;
    g_shootNow = false;
    g_flashAt = GetTickCount64();
    if (!back) return;
    D3D11_TEXTURE2D_DESC d{};
    back->GetDesc(&d);
    bool bgra = d.Format == DXGI_FORMAT_B8G8R8A8_UNORM || d.Format == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
    bool rgba = d.Format == DXGI_FORMAT_R8G8B8A8_UNORM || d.Format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
    if (!(bgra || rgba) || d.SampleDesc.Count != 1) {
        Log("photo: back buffer format %d / %u samples can't be saved", d.Format, d.SampleDesc.Count);
        return;
    }
    D3D11_TEXTURE2D_DESC sd = d;
    sd.Usage = D3D11_USAGE_STAGING;
    sd.BindFlags = 0;
    sd.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    sd.MiscFlags = 0;
    sd.MipLevels = 1;
    sd.ArraySize = 1;
    ID3D11Texture2D* staging = nullptr;
    if (FAILED(g_device->CreateTexture2D(&sd, nullptr, &staging)) || !staging) return;
    g_context->CopyResource(staging, back);
    D3D11_MAPPED_SUBRESOURCE m{};
    std::vector<uint8_t> pixels;
    int w = static_cast<int>(d.Width), h = static_cast<int>(d.Height);
    if (SUCCEEDED(g_context->Map(staging, 0, D3D11_MAP_READ, 0, &m))) {
        pixels.resize(static_cast<size_t>(w) * h * 4);
        for (int y = 0; y < h; y++) {
            const uint8_t* src = static_cast<const uint8_t*>(m.pData) + static_cast<size_t>(y) * m.RowPitch;
            uint8_t* dst = &pixels[static_cast<size_t>(y) * w * 4];
            for (int x = 0; x < w; x++, src += 4, dst += 4) {
                dst[0] = rgba ? src[2] : src[0];
                dst[1] = src[1];
                dst[2] = rgba ? src[0] : src[2];
                dst[3] = 255;
            }
        }
        g_context->Unmap(staging, 0);
    }
    staging->Release();
    if (!pixels.empty()) SaveAsync(std::move(pixels), w, h, kFilters[g_filter]);
}

}  // namespace photo
}  // namespace autoboot
