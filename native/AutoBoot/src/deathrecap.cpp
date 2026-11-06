// The death recap's game side (deathrecap.h): an HP sampler thread, death detection and the draw gate.
//
// HP fields (validated on every read: 0 <= hp <= max <= 20000):
//   DS3 1.15.2  [[PlayerIns+0x1F90]+0x18]+0xD8 hp, +0xDC max  (casts.cpp; observed by others, read in our own runs)
//   DSR         PlayerIns+0x3E8 hp, +0x3EC max                (MultiPresence DSR.cs: [WorldChrMan]+0x68 -> +0x3E8/+0x3EC)
//   DS2 SotFS   PlayerCtrl+0x168 hp, +0x170 max               (DS2S-META DS2SOffsets.cs PlayerCtrl: HP 0x168, HPMax 0x170)
// Not yet seen changing live in our own runs: the log line "deathrecap: hp ..." on the first read settles it.
#include "deathrecap.h"

#include <windows.h>
#include <shlobj.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <deque>
#include <fstream>
#include <mutex>
#include <sstream>

#include "imgui.h"
#include "log.h"
#include "memory.h"
#include "minimap.h"
#include "saveredirect.h"
#include "selftest.h"
#include "shutdown.h"

namespace autoboot {
namespace deathrecap {

struct Config {
    bool enabled = true;
    int seconds = 6;
    bool selftest = false;  // [deathrecap] selftest=1: on a TEST save only, lowers the player's HP in steps to 0 (deathrecap.cpp SelfTest)
};
static Config g_config;
static std::atomic<bool> g_configLoaded{false};

bool Enabled() {
    if (!g_configLoaded.exchange(true)) {
        const std::wstring ini = SiblingPath(L"dscboot.ini");
        g_config.enabled = GetPrivateProfileIntW(L"deathrecap", L"enabled", 1, ini.c_str()) != 0;
        g_config.selftest = GetPrivateProfileIntW(L"deathrecap", L"selftest", 0, ini.c_str()) != 0;
        g_config.seconds = std::clamp(static_cast<int>(GetPrivateProfileIntW(L"deathrecap", L"seconds", 6, ini.c_str())), 2, 60);
    }
    return g_config.enabled;
}

static GameId g_game = GameId::Unknown;
static std::mutex g_mutex;
static Recap g_recap;          // under g_mutex
static bool g_have = false;    // under g_mutex: a recap is due
static uint64_t g_respawnAt = 0;  // under g_mutex: 0 = still dead
static std::atomic<bool> g_started{false};

// Where the player's HP lives (max HP at hp + maxOffset), 0 when the chain does not resolve.
static uintptr_t HpAddress(uintptr_t player, int& maxOffset) {
    maxOffset = g_game == GameId::Ds2 ? 8 : 4;
    switch (g_game) {
        case GameId::Ds3: {
            uintptr_t modules = 0, data = 0;
            return ReadPtr(player + 0x1F90, modules) && modules && ReadPtr(modules + 0x18, data) && data ? data + 0xD8 : 0;
        }
        case GameId::Dsr: return player + 0x3E8;
        case GameId::Ds2: return player + 0x168;
        default: return 0;
    }
}

static bool ReadHp(uintptr_t player, int& hp, int& max) {
    int32_t h = -1, m = -1;
    int maxOffset = 4;
    uintptr_t at = HpAddress(player, maxOffset);
    if (!at || !ReadI32(at, h) || !ReadI32(at + maxOffset, m)) return false;
    if (m <= 0 || m > 20000 || h < 0 || h > m) return false;
    hp = h;
    max = m;
    return true;
}

static std::wstring EnemiesPath() {
    wchar_t buf[512] = {};
    GetPrivateProfileStringW(L"minimap", L"dir", L"", buf, 512, SiblingPath(L"dscboot.ini").c_str());
    std::wstring dir = buf;
    if (dir.empty()) {
        wchar_t* local = nullptr;
        if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &local)) && local) {
            dir = std::wstring(local) + L"\\DSCollection\\maps";
            CoTaskMemFree(local);
        }
    }
    std::string g = GameName(g_game);
    return dir + L"\\" + std::wstring(g.begin(), g.end()) + L"\\enemies.txt";
}

// enemies.txt, re-read when the launcher rewrites it (it may build the map while the game runs).
static std::vector<Placed> g_foes;
static FILETIME g_foesTime{};

static void LoadFoes(bool log) {
    std::wstring path = EnemiesPath();
    WIN32_FILE_ATTRIBUTE_DATA a{};
    if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &a)) {
        if (log) Log("deathrecap: no enemies.txt for %s yet (the launcher writes it with the map); the card will not name a killer", GameName(g_game));
        return;
    }
    if (CompareFileTime(&a.ftLastWriteTime, &g_foesTime) == 0) return;
    g_foesTime = a.ftLastWriteTime;
    std::ifstream in(path.c_str(), std::ios::binary);
    std::stringstream text;
    text << in.rdbuf();
    g_foes = ParseEnemies(text.str());
    Log("deathrecap: %zu placed enemies (%zu bosses) for %s", g_foes.size(),
        static_cast<size_t>(std::count_if(g_foes.begin(), g_foes.end(), [](const Placed& p) { return p.boss; })), GameName(g_game));
}

static DWORD WINAPI Sampler(LPVOID) {
    GameState state(g_game);
    while (!state.Resolved() && !ShuttingDown()) {
        state.Resolve();
        if (!state.Resolved()) Sleep(1000);
    }
    LoadFoes(true);
    std::deque<Hit> hits;
    std::deque<Sample> samples;
    struct Pos { uint64_t at; float p[3]; };
    std::deque<Pos> track;
    int last = -1, lastMax = 0, deaths = 0;
    uint64_t zeroSince = 0, lastSample = 0, lastFoes = GetTickCount64(), lastPos = 0;
    bool dead = false, loggedHp = false, loggedBad = false;
    while (!ShuttingDown()) {
        Sleep(15);
        uint64_t now = GetTickCount64();
        if (now - lastFoes > 30000) {
            lastFoes = now;
            LoadFoes(false);
        }
        uintptr_t player = state.PlayerPtr();
        int hp = 0, max = 0;
        if (!player || !ReadHp(player, hp, max)) {
            // A load, a warp, the title: the old fight is over (a recap already built stays).
            if (player && !loggedBad) {
                loggedBad = true;
                Log("deathrecap: player present but HP does not validate for %s; nothing tracked until it does", GameName(g_game));
            }
            last = -1;
            zeroSince = 0;
            hits.clear();
            samples.clear();
            track.clear();
            continue;
        }
        if (!loggedHp) {
            loggedHp = true;
            Log("deathrecap: on for %s, hp %d/%d", GameName(g_game), hp, max);
        }
        if (now - lastPos >= 100) {
            lastPos = now;
            Pos p{now, {}};
            if (minimap::LastPosition(p.p)) track.push_back(p);
            while (!track.empty() && now - track.front().at > 5000) track.pop_front();
        }
        if (last < 0) {
            // Back in the world: after a death, this is the respawn.
            last = hp;
            lastMax = max;
            samples.push_back({now, hp});
            if (dead && hp > 0) {
                dead = false;
                std::lock_guard<std::mutex> lock(g_mutex);
                g_respawnAt = now;
            }
            continue;
        }
        if (hp < last) hits.push_back({now, last - hp, hp});
        if (hp != last || now - lastSample >= 250) {
            samples.push_back({now, hp});
            lastSample = now;
        }
        while (!hits.empty() && now - hits.front().at > 60000) hits.pop_front();
        while (!samples.empty() && now - samples.front().at > 60000) samples.pop_front();

        if (hp == 0 && !dead) {
            if (!zeroSince) zeroSince = now;
            // Zero for a few frames, not one stray read.
            if (now - zeroSince >= 50) {
                dead = true;
                deaths++;
                float drop = 0, at[3] = {0, 0, 0};
                bool havePos = !track.empty();
                if (havePos) {
                    std::copy(track.back().p, track.back().p + 3, at);
                    float highest = at[1];
                    for (const auto& t : track)
                        if (zeroSince - std::min(zeroSince, t.at) <= 4000) highest = std::max(highest, t.p[1]);
                    drop = highest - at[1];
                }
                std::vector<Hit> hv(hits.begin(), hits.end());
                std::vector<Sample> sv(samples.begin(), samples.end());
                Recap r = Build(hv, sv, zeroSince, std::max(max, lastMax), drop);
                r.deaths = deaths;
                if (havePos && r.cause != Cause::Fall) {
                    if (const Placed* foe = NearestFoe(g_foes, at[0], at[1], at[2], minimap::CurrentMapId())) {
                        // A lingering effect with nobody close is the swamp or the poison, not the enemy over there.
                        bool close = std::hypot(foe->x - at[0], foe->z - at[2]) <= 10 || foe->boss;
                        if (r.cause != Cause::Lingering || close) {
                            r.killer = foe->name;
                            r.killerIsBoss = foe->boss;
                        }
                    }
                }
                Log("deathrecap: death %d at (%.1f %.1f %.1f)%s: %s, %d hits, %d damage, final %d, biggest %d, fight %.1f s, killer %s%s",
                    deaths, at[0], at[1], at[2], havePos ? "" : " (position unknown)", CauseText(r.cause), r.hitCount, r.total,
                    r.finalBlow, r.biggest, r.fightMs / 1000.0, r.killer.empty() ? "unknown" : r.killer.c_str(),
                    r.killerIsBoss ? " (boss)" : "");
                std::lock_guard<std::mutex> lock(g_mutex);
                g_recap = std::move(r);
                g_have = true;
                g_respawnAt = 0;
            }
        } else if (hp > 0) {
            zeroSince = 0;
            if (dead) {
                // Revived in place (no load between): the respawn all the same.
                dead = false;
                std::lock_guard<std::mutex> lock(g_mutex);
                g_respawnAt = now;
                hits.clear();
            }
        }
        last = hp;
        lastMax = max;
    }
    return 0;
}

// [deathrecap] selftest=1 (test saves only: the boot's [save] redirect must be on): once the world is steady, logs the
// nearest placed enemy to check enemies.txt against the live position, then writes the player's HP down in four steps to
// 0, which the game takes as a death. Screenshots (selftest\deathrecap-*.png) before, on the death screen, after the
// respawn and once the card is gone; report selftest\deathrecap-report.txt.
static bool WriteHp(uintptr_t at, int value) {
    SIZE_T n = 0;
    int32_t v = value;
    return WriteProcessMemory(GetCurrentProcess(), reinterpret_cast<void*>(at), &v, sizeof(v), &n) && n == sizeof(v);
}

static DWORD WINAPI SelfTest(LPVOID) {
    GameState state(g_game);
    while (!state.Resolved() && !ShuttingDown()) {
        state.Resolve();
        if (!state.Resolved()) Sleep(1000);
    }
    // Steady: HP readable and unchanged for 6 s, and a position known.
    int steadyHp = -1, hp = 0, max = 0;
    uint64_t since = 0;
    float pos[3] = {};
    while (!ShuttingDown()) {
        Sleep(250);
        uintptr_t player = state.PlayerPtr();
        bool ok = player && state.Loading() != Tri::Yes && ReadHp(player, hp, max) && hp > 0 && minimap::LastPosition(pos);
        uint64_t now = GetTickCount64();
        if (!ok || hp != steadyHp) { steadyHp = ok ? hp : -1; since = now; continue; }
        if (now - since >= 6000) break;
    }
    if (ShuttingDown()) return 0;
    // Never on a real save: the death costs souls and moves the character back to the bonfire.
    if (!saveredirect::Active()) {
        Log("deathrecap: selftest refused: no [save] redirect is in effect (test saves only)");
        return 0;
    }
    selftest::Session run("deathrecap: selftest", L"deathrecap-report.txt");
    std::string map = minimap::CurrentMapId();
    run.Report("game %s, hp %d/%d at (%.1f %.1f %.1f), map %s", GameName(g_game), hp, max, pos[0], pos[1], pos[2],
               map.empty() ? "unknown" : map.c_str());
    {
        const Placed* foe = NearestFoe(g_foes, pos[0], pos[1], pos[2], map);
        const Placed* any = nullptr;
        float best = 1e9f;
        for (const auto& f : g_foes) {
            float d = std::sqrt((f.x - pos[0]) * (f.x - pos[0]) + (f.y - pos[1]) * (f.y - pos[1]) + (f.z - pos[2]) * (f.z - pos[2]));
            if (d < best) best = d, any = &f;
        }
        run.Report("enemies.txt: %zu entries; nearest of any kind %s at %.1f m (%.1f %.1f %.1f); recap would name: %s",
                   g_foes.size(), any ? any->name.c_str() : "-", any ? best : 0.0f, any ? any->x : 0, any ? any->y : 0, any ? any->z : 0,
                   foe ? foe->name.c_str() : "nobody");
    }
    run.TakeShot("deathrecap-1-before");
    int steps[4] = {max * 70 / 100, max * 42 / 100, max * 18 / 100, 0};
    int waits[4] = {1300, 900, 700, 0};
    for (int i = 0; i < 4 && !ShuttingDown(); i++) {
        uintptr_t player = state.PlayerPtr();
        int maxOffset = 4, cur = 0, m = 0;
        uintptr_t at = player ? HpAddress(player, maxOffset) : 0;
        bool ok = at && ReadHp(player, cur, m) && WriteHp(at, std::min(cur, steps[i]));
        run.Report("step %d: hp %d -> %d %s", i + 1, cur, std::min(cur, steps[i]), ok ? "written" : "NOT written");
        if (!ok) break;
        Sleep(static_cast<DWORD>(waits[i]));
    }
    Sleep(3000);
    bool card = Wanted();
    run.Report("3 s after hp 0: card %s", card ? "showing" : "NOT showing");
    run.TakeShot("deathrecap-2-dead");
    // The respawn: HP back above 0 (the game reloads at the bonfire).
    uint64_t t0 = GetTickCount64();
    bool back = false;
    while (!ShuttingDown() && GetTickCount64() - t0 < 60000) {
        Sleep(250);
        uintptr_t player = state.PlayerPtr();
        if (player && state.Loading() != Tri::Yes && ReadHp(player, hp, max) && hp > 0) { back = true; break; }
    }
    run.Report("respawn: %s after %.1f s", back ? "back in the world" : "NOT seen", (GetTickCount64() - t0) / 1000.0);
    Sleep(1500);
    run.Report("1.5 s after respawn: card %s", Wanted() ? "showing" : "NOT showing");
    run.TakeShot("deathrecap-3-respawned");
    Sleep(static_cast<DWORD>(g_config.seconds * 1000 + 2000));
    run.Report("%d s after respawn: card %s (expected gone)", g_config.seconds + 3, Wanted() ? "STILL showing" : "gone");
    run.TakeShot("deathrecap-4-after");
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        run.Report("recap: killer '%s'%s, cause %s, hits %d, total %d, final %d, deaths %d", g_recap.killer.c_str(),
                   g_recap.killerIsBoss ? " (boss)" : "", CauseText(g_recap.cause), g_recap.hitCount, g_recap.total, g_recap.finalBlow, g_recap.deaths);
    }
    run.Finish();
    return 0;
}

void Start(GameId game) {
    if (!Enabled() || g_started.exchange(true)) return;
    if (game != GameId::Ds3 && game != GameId::Dsr && game != GameId::Ds2) return;
    g_game = game;
    HANDLE t = CreateThread(nullptr, 0, Sampler, nullptr, 0, nullptr);
    if (t) CloseHandle(t);
    if (g_config.selftest) {
        Log("deathrecap: selftest on: once the world is steady the player's HP is written down to 0 (test saves only)");
        HANDLE st = CreateThread(nullptr, 0, SelfTest, nullptr, 0, nullptr);
        if (st) CloseHandle(st);
    }
}

// Shown from a moment after death (the game's own death screen first) until a few seconds after the respawn; at most
// 40 s while the player stays dead (a load that never finishes).
static float Alpha(uint64_t now, uint64_t diedAt, uint64_t respawnAt) {
    const uint64_t delay = 1200, fadeIn = 350, fadeOut = 600;
    if (now < diedAt + delay) return 0;
    float in = std::min(1.0f, (now - diedAt - delay) / static_cast<float>(fadeIn));
    uint64_t end = respawnAt ? respawnAt + static_cast<uint64_t>(g_config.seconds) * 1000 : diedAt + 40000;
    if (now >= end) return 0;
    float out = std::min(1.0f, (end - now) / static_cast<float>(fadeOut));
    return std::min(in, out);
}

bool Wanted() {
    if (!g_started) return false;
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_have) return false;
    uint64_t now = GetTickCount64();
    if (Alpha(now, g_recap.diedAt, g_respawnAt) > 0) return true;
    // Past its time: done with it.
    if (now >= g_recap.diedAt + 1200) g_have = false;
    return false;
}

void Draw(ImFont* titleFont, ImFont* bodyFont, float top) {
    Recap r;
    float a;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        if (!g_have) return;
        a = Alpha(GetTickCount64(), g_recap.diedAt, g_respawnAt);
        r = g_recap;
    }
    DrawCard(r, GameName(g_game), a, titleFont, bodyFont, top);
}

}  // namespace deathrecap
}  // namespace autoboot
