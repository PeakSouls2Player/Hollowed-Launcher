// dscboot.dll: injected by the DSCollection launcher into DSR, DS2 SotFS or DS3 right after
// the game starts. It removes the logo screens (DS3, DSR, DS2) and presses through the title
// screen and "Continue" until the player is standing in the world, then gets out of the way.
//
// Settings come from dscboot.ini next to this DLL (written by the launcher before each
// launch); progress goes to dscboot.log next to it. The last line the launcher looks for is
// "RESULT <ok|takeover|dialog|timeout|no-state|unsupported|disabled> ...".

#include <windows.h>
#include <cstdarg>
#include <algorithm>
#include <cstdio>
#include <cstring>
#include <memory>
#include <string>
#include <vector>

#include "games.h"
#include "input.h"
#include "log.h"
#include "memory.h"
#include "cloak.h"
#include "embed.h"
#include "casts.h"
#include "gamecalls.h"
#include "gamegate.h"
#include "launcher_entry.h"
#include "minimap.h"
#include "overlay.h"
#include "perfhud.h"
#include "fps.h"
#include "possess.h"
#include "ds3_icon_sheets.h"
#include "attunetrace.h"
#include "saveredirect.h"
#include "serverblock.h"
#include "shutdown.h"
#include "selftest.h"

namespace autoboot {

static HMODULE g_self = nullptr;
static std::wstring g_dir;

std::wstring SiblingPath(const wchar_t* fileName) { return g_dir + L"\\" + fileName; }

void Log(const char* fmt, ...) {
    char msg[1024];
    va_list args;
    va_start(args, fmt);
    vsnprintf(msg, sizeof(msg), fmt, args);
    va_end(args);
    SYSTEMTIME t;
    GetLocalTime(&t);
    char line[1200];
    int n = snprintf(line, sizeof(line), "%04d-%02d-%02d %02d:%02d:%02d.%03d pid=%lu %s\r\n", t.wYear, t.wMonth,
                     t.wDay, t.wHour, t.wMinute, t.wSecond, t.wMilliseconds, GetCurrentProcessId(), msg);
    HANDLE f = CreateFileW(SiblingPath(L"dscboot.log").c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                           nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f == INVALID_HANDLE_VALUE) return;
    DWORD written = 0;
    WriteFile(f, line, static_cast<DWORD>(n), &written, nullptr);
    CloseHandle(f);
}

struct Config {
    bool enabled = true;
    bool skipLogos = true;
    bool autoload = true;
    std::string input = "auto";  // auto | xinput | keyboard
    std::vector<WORD> buttons;   // XInput buttons, pressed in turn
    std::vector<WORD> keys;      // keyboard keys, pressed in turn
    DWORD intervalMs = 450;
    DWORD holdMs = 90;
    DWORD startDelayMs = 0;
    DWORD timeoutMs = 120000;
    DWORD settleMs = 1500;       // player must stay loaded this long before we stop
    DWORD noStateMs = 20000;     // give up when the game's state cannot be read by then
    DWORD logoWindowMs = 20000;  // only patch logos this early in the boot
    DWORD hideStallMs = 45000;   // hidden this long with no loading or player seen: try the next way of hiding (DS2 takes ~23 s to start loading)
    std::string hide = "cloak";  // cloak | alpha | off: keep the game's window out of sight until in the world
    bool mute = true;            // mute the game's audio for the same time
    DWORD revealDelayMs = 0;     // stay hidden this much longer once in the world (DS3's loading card outlasts the player check)
    int warpBonfire = 0;         // once in the world, warp here before showing the game (DS3: bonfire entity id, e.g. 4002950)
    DWORD warpFlag = 0;          // the bonfire's lit flag; warp only when it is set (0: do not check)
    DWORD warpTimeoutMs = 60000; // give up waiting for the warp's load after this
    bool warpRaw = false;        // warp_bonfire is a raw spawn entity: no lit check (DS3: passed to Lua_Warp as is)
    bool refocus = true;         // take the real foreground as a last resort when presses go unread (refocus = 0: never)
};

static std::string IniString(const wchar_t* key, const char* fallback) {
    wchar_t buf[256];
    std::wstring wfallback(fallback, fallback + strlen(fallback));
    GetPrivateProfileStringW(L"autoboot", key, wfallback.c_str(), buf, 256, SiblingPath(L"dscboot.ini").c_str());
    std::string out;
    for (wchar_t* p = buf; *p; p++) out.push_back(static_cast<char>(*p));
    return out;
}

static DWORD IniInt(const wchar_t* key, DWORD fallback) {
    return GetPrivateProfileIntW(L"autoboot", key, static_cast<INT>(fallback), SiblingPath(L"dscboot.ini").c_str());
}

template <typename Parse>
static std::vector<WORD> ParseList(const std::string& text, Parse parse, const char* what) {
    std::vector<WORD> out;
    size_t start = 0;
    while (start <= text.size()) {
        size_t end = text.find(',', start);
        if (end == std::string::npos) end = text.size();
        std::string item = text.substr(start, end - start);
        while (!item.empty() && item.front() == ' ') item.erase(item.begin());
        while (!item.empty() && item.back() == ' ') item.pop_back();
        if (!item.empty()) {
            WORD v = parse(item);
            if (v) out.push_back(v);
            else Log("ignoring unknown %s '%s'", what, item.c_str());
        }
        start = end + 1;
    }
    return out;
}

// One game key for [test] after_world (KEY_x items): held until the game's DirectInput keyboard has read it 6 times (at
// most 600 ms), through gamegate's boot key path, as the overlay self-test's GameKeyPress.
static void GameKeyTap(WORD vk) {
    std::string gateLog;
    gamegate::Install(gateLog);
    embed::HoldFocusForBoot(true);
    if (!keyboard::GameHasFocus()) embed::NudgeActiveForBoot();
    unsigned long r0 = 0, f0 = 0, k0 = 0, r1 = 0, f1 = 0, k1 = 0;
    gamegate::BootStats(r0, f0, k0);
    gamegate::SetBootKey(0);
    gamegate::SetBootKeys(true);
    Sleep(100);
    gamegate::SetBootKey(vk);
    ULONGLONG t0 = GetTickCount64();
    Sleep(150);
    for (gamegate::BootStats(r1, f1, k1); k1 < k0 + 6 && GetTickCount64() - t0 < 600; gamegate::BootStats(r1, f1, k1)) Sleep(10);
    gamegate::SetBootKey(0);
    Sleep(160);
    gamegate::SetBootKeys(false);
    embed::HoldFocusForBoot(false);
}

// dscboot.ini [test], for in-world smoke tests (off unless after_world names a button): after RESULT ok, wait
// after_world_delay_ms (3000), then press the after_world XInput buttons in turn (e.g. RB, or LB,UP:600,LB: a button may
// carry its own wait after it, BUTTON:ms) after_world_repeat times (1), each through casts::PadTap (the boot's fake pad,
// present only for the press). The next press comes after_world_gap_ms (2500) after the previous one started, or its own
// :ms. With after_world_shot_ms > 0 (and the overlay thread running), a screenshot of the game is taken that long after
// each press of a button listed in after_world_shot (default: every button), as selftest\after-world-NN-BUTTON.png next to
// the DLL. The pad stays connected for the whole series and the first press waits (after_world_pad_wait_ms, 30000) until
// the game reads the pad. after_world_file = <path>: more lines of taps, read while in the world (see below). Logs
// "test: tap RB #n (read k time(s) by the game)" (or NOT READ / FAILED), "test: shot ..." and "test: done".
static void AfterWorldTaps() {
    std::wstring ini = SiblingPath(L"dscboot.ini");
    auto Str = [&](const wchar_t* key) {
        wchar_t buf[2048] = {};
        GetPrivateProfileStringW(L"test", key, L"", buf, 2048, ini.c_str());
        std::string s;
        for (wchar_t* p = buf; *p; p++) s.push_back(static_cast<char>(*p));
        return s;
    };
    // key: a game key instead of a pad button (KEY_E, KEY_UP, KEY_RETURN, KEY_ESCAPE ...: keyboard::ParseKey names), pressed
    // through the game's own DirectInput keyboard reads (gamegate's boot key path, as the self-test's DSR menu key): no
    // SendInput, nothing reaches another program, no real foreground needed. DSR 2026-11-05: its world ignored every fake
    // pad press it read (difficulty run 8: START read 18-22 times, no menu), while the boot's keys reached its title.
    // real: REAL_<key> (REAL_E, REAL_ESCAPE, REAL_DOWN ...), DSR only: a real key event under the self-test's gate
    // (overlay::RealKeyForTest: DSR in front, nobody at the PC), since DSR's world and menus act on nothing else.
    struct Tap { std::string name; WORD button; int waitMs; WORD key = 0; bool real = false; unsigned holdMs = 160; short sx = 0, sy = 0; };  // waitMs -1 = after_world_gap_ms
    auto Parse = [](const std::string& list) {
        std::vector<Tap> taps;
        for (size_t start = 0; start <= list.size();) {
            size_t end = list.find(',', start);
            if (end == std::string::npos) end = list.size();
            std::string item = list.substr(start, end - start);
            start = end + 1;
            item.erase(0, item.find_first_not_of(" \t\r\n"));
            item.erase(item.find_last_not_of(" \t\r\n") + 1);
            if (item.empty()) continue;
            int waitMs = -1;
            if (size_t colon = item.find(':'); colon != std::string::npos) {
                waitMs = atoi(item.c_str() + colon + 1);
                item.resize(colon);
            }
            std::transform(item.begin(), item.end(), item.begin(), [](char ch) { return static_cast<char>(toupper(ch)); });
            // HOLD_<button>~ms (2026-11-17): the pad button stays down that long (a held guard), not a 160 ms tap
            unsigned holdMs = 160;
            if (item.rfind("HOLD_", 0) == 0) {
                size_t tilde = item.find('~');
                holdMs = tilde == std::string::npos ? 1500u : static_cast<unsigned>(atoi(item.c_str() + tilde + 1));
                if (tilde != std::string::npos) item.resize(tilde);
                item.erase(0, 5);
            }
            // STICK_<UP|DOWN|LEFT|RIGHT>~ms (2026-11-17): the left stick pushed that way that long (turn / walk the
            // character, e.g. away from an NPC before the attack presses); default 600 ms
            if (item.rfind("STICK_", 0) == 0) {
                size_t tilde = item.find('~');
                unsigned ms = tilde == std::string::npos ? 600u : static_cast<unsigned>(atoi(item.c_str() + tilde + 1));
                std::string dir = item.substr(6, tilde == std::string::npos ? std::string::npos : tilde - 6);
                short sx = dir == "LEFT" ? -32000 : dir == "RIGHT" ? 32000 : 0, sy = dir == "UP" ? 32000 : dir == "DOWN" ? -32000 : 0;
                if (!sx && !sy) { Log("ignoring unknown after_world stick '%s'", item.c_str()); continue; }
                Tap t{item, 0, waitMs, 0, false, ms};
                t.sx = sx; t.sy = sy;
                taps.push_back(t);
                continue;
            }
            if (item.rfind("REAL_", 0) == 0) {
                WORD vk = keyboard::ParseKey(item.substr(5));
                if (!vk) { Log("ignoring unknown after_world key '%s'", item.c_str()); continue; }
                taps.push_back({item, 0, waitMs, vk, true});
                continue;
            }
            if (item.rfind("KEY_", 0) == 0) {
                WORD vk = keyboard::ParseKey(item.substr(4));
                if (!vk) { Log("ignoring unknown after_world key '%s'", item.c_str()); continue; }
                taps.push_back({item, 0, waitMs, vk});
                continue;
            }
            WORD b = xinput::ParseButton(item);
            if (!b) { Log("ignoring unknown after_world button '%s'", item.c_str()); continue; }
            taps.push_back({item, b, waitMs, 0, false, holdMs});
        }
        return taps;
    };
    std::string list = Str(L"after_world");
    std::vector<Tap> taps = Parse(list);
    // after_world_file: a file of more tap lines (same syntax), read while in the world, so a test can go on step by step
    // from the screenshots without the real foreground (no SendInput). Each new line runs once, in order; a line "end"
    // stops reading. Lines already in the file when the world is reached run too.
    std::wstring tapFile;
    {
        wchar_t buf[MAX_PATH] = {};
        GetPrivateProfileStringW(L"test", L"after_world_file", L"", buf, MAX_PATH, ini.c_str());
        tapFile = buf;
    }
    if (taps.empty() && tapFile.empty()) return;
    DWORD delay = GetPrivateProfileIntW(L"test", L"after_world_delay_ms", 3000, ini.c_str());
    DWORD repeat = GetPrivateProfileIntW(L"test", L"after_world_repeat", 1, ini.c_str());
    DWORD gap = GetPrivateProfileIntW(L"test", L"after_world_gap_ms", 2500, ini.c_str());
    DWORD shotMs = GetPrivateProfileIntW(L"test", L"after_world_shot_ms", 0, ini.c_str());
    std::string shotList = "," + Str(L"after_world_shot") + ",";
    std::transform(shotList.begin(), shotList.end(), shotList.begin(), [](char ch) { return static_cast<char>(toupper(ch)); });
    shotList.erase(std::remove(shotList.begin(), shotList.end(), ' '), shotList.end());
    auto ShotFor = [&](const std::string& name) { return shotMs && (shotList == ",," || shotList.find("," + name + ",") != std::string::npos); };
    if (shotMs && !overlay::Enabled()) {
        Log("test: after_world_shot_ms set, but the overlay thread is off ([overlay] / [minimap] enabled=0): no screenshots");
        shotMs = 0;
    }
    Log("test: after_world %s x%lu after %lums, %lums apart%s%s%ls", list.c_str(), repeat, delay, gap,
        shotMs ? ", screenshots after presses" : "", tapFile.empty() ? "" : ", then the lines of ", tapFile.c_str());
    std::unique_ptr<selftest::Session> shots;
    if (shotMs) shots = std::make_unique<selftest::Session>("test", L"after-world.txt");
    Sleep(delay);
    // The pad is connected (present) for the whole series, and the first tap waits until the game reads it: up to
    // after_world_pad_wait_ms (30000). DSR 2026-11-04: XInput hooked late and every tap logged ok while the game read
    // nothing (pad=0/0); each tap now says how many of the game's reads carried it.
    DWORD padWait = GetPrivateProfileIntW(L"test", L"after_world_pad_wait_ms", 30000, ini.c_str());
    {
        std::string hookLog;
        int hooks = xinput::InstallHooks(hookLog);
        xinput::SetPresent(true);
        unsigned long reads0 = 0, fake0 = 0, reads = 0, fake = 0;
        xinput::ReadStats(reads0, fake0);
        ULONGLONG waitStart = GetTickCount64();
        for (reads = reads0; GetTickCount64() - waitStart < padWait && !ShuttingDown(); Sleep(100)) {
            if (hooks == 0) hooks = xinput::InstallHooks(hookLog = "");
            xinput::ReadStats(reads, fake);
            if (reads > reads0 + 5) break;
        }
        if (reads > reads0 + 5)
            Log("test: the game reads the pad (%lu reads in %llums; %d hook(s))", reads - reads0, GetTickCount64() - waitStart, hooks);
        else
            Log("test: the game did not read the pad in %lums (%d hook(s): %s); tapping anyway", padWait, hooks, hookLog.c_str());
    }
    int n = 0;
    ULONGLONG next = GetTickCount64();
    const bool isDsr = DetectGame() == GameId::Dsr;
    // false when the game is closing
    auto Run = [&](const std::vector<Tap>& series) {
        for (const auto& t : series) {
            ULONGLONG now = GetTickCount64();
            if (now < next) Sleep(static_cast<DWORD>(next - now));
            if (ShuttingDown()) { Log("test: the game is closing; stopped after %d tap(s)", n); return false; }
            n++;
            ULONGLONG pressed = GetTickCount64();
            next = pressed + (t.waitMs >= 0 ? static_cast<DWORD>(t.waitMs) : gap);
            // DSR acts on its pad and keys in the world only after WM_ACTIVATE (embed.h ActivateQuietly, 101be96); a kit run
            // has no launcher to adopt the window, so each press is preceded by the quiet activation the self-test uses.
            if (isDsr && overlay::GameWindow()) embed::ActivateQuietly(overlay::GameWindow(), "after_world press");
            if (t.real) {
                bool sent = overlay::RealKeyForTest(t.key, 100);
                Log("test: real key %s #%d %s", t.name.c_str(), n, sent ? "sent" : "NOT sent (not DSR, DSR not in front, or someone at the PC)");
            } else if (t.key) {
                unsigned long r0 = 0, f0 = 0, k0 = 0, r1 = 0, f1 = 0, k1 = 0;
                gamegate::BootStats(r0, f0, k0);
                GameKeyTap(t.key);
                gamegate::BootStats(r1, f1, k1);
                Log("test: key %s #%d: %lu game keyboard read(s), %lu with the key%s", t.name.c_str(), n, r1 - r0, k1 - k0,
                    k1 > k0 ? "" : " (NOT READ: the game did not read its keyboard during the press)");
            } else {
                std::string why;
                if (t.sx || t.sy) xinput::SetFakeStick(t.sx, t.sy);
                int seen = casts::PadTapReads(t.button, &why, true, t.holdMs);
                if (t.sx || t.sy) xinput::SetFakeStick(0, 0);
                if (seen > 0) Log("test: tap %s #%d (read %d time(s) by the game)", t.name.c_str(), n, seen);
                else if (seen == 0) Log("test: tap %s #%d NOT READ (hooked, but the game did not read the pad during the press)", t.name.c_str(), n);
                else Log("test: tap %s #%d FAILED (%s)", t.name.c_str(), n, why.c_str());
            }
            if (shots && ShotFor(t.name)) {
                ULONGLONG at = pressed + shotMs;
                if (ULONGLONG now2 = GetTickCount64(); now2 < at) Sleep(static_cast<DWORD>(at - now2));
                char name[64];
                snprintf(name, sizeof(name), "after-world-%02d-%s", n, t.name.c_str());
                selftest::Shot s = shots->TakeShot(name);
                Log("test: shot %s.png %s (%dx%d)", name, s.bgra.empty() ? "NOT taken" : "taken", s.w, s.h);
            }
        }
        return true;
    };
    for (DWORD r = 0; r < repeat; r++)
        if (!Run(taps)) return;
    if (!tapFile.empty()) {
        Log("test: reading tap lines from %ls (a line \"end\" stops)", tapFile.c_str());
        size_t done = 0;
        for (bool end = false; !end;) {
            if (ShuttingDown()) { Log("test: the game is closing; stopped after %d tap(s)", n); return; }
            std::vector<std::string> lines;
            if (FILE* f = _wfopen(tapFile.c_str(), L"rb")) {
                char line[4096];
                while (fgets(line, sizeof(line), f)) lines.push_back(line);
                fclose(f);
            }
            // only whole lines: one still being written has no newline yet
            if (!lines.empty() && lines.back().find('\n') == std::string::npos) lines.pop_back();
            for (; done < lines.size() && !end; done++) {
                std::string l = lines[done];
                l.erase(0, l.find_first_not_of(" \t\r\n"));
                l.erase(l.find_last_not_of(" \t\r\n") + 1);
                if (l.empty() || l[0] == '#') continue;
                if (_stricmp(l.c_str(), "end") == 0) { end = true; break; }
                Log("test: file line %zu: %s", done + 1, l.c_str());
                if (!Run(Parse(l))) return;
            }
            if (!end) Sleep(250);
        }
    }
    if (shots) shots->Finish();
    xinput::SetPresent(false);
    if (!overlay::Enabled()) xinput::RemoveHooks();
    Log("test: done");
}

// dscboot.ini [test] toggle_keys_at = F4:8,F4:12,F3:16,F3:20 (off unless set), for checking the in-game hotkeys without
// any key press: after RESULT ok (and after_world, if any), at each of those seconds call exactly what the hotkey calls
// (F3 = minimap::Toggle, F4 = perfhud::Toggle), log both states, and 1 s later save a screenshot as
// selftest\toggle-NN-KEY.png; toggle-00-before.png is taken 1 s before the first. Report: selftest\toggle-keys.txt.
static void ToggleKeysTest() {
    std::wstring ini = SiblingPath(L"dscboot.ini");
    wchar_t buf[512] = {};
    GetPrivateProfileStringW(L"test", L"toggle_keys_at", L"", buf, 512, ini.c_str());
    struct Toggle { std::string key; double at; };
    std::vector<Toggle> list;
    std::string text;
    for (wchar_t* p = buf; *p; p++) text.push_back(static_cast<char>(toupper(*p)));
    for (size_t start = 0; start <= text.size();) {
        size_t end = text.find(',', start);
        if (end == std::string::npos) end = text.size();
        std::string item = text.substr(start, end - start);
        start = end + 1;
        item.erase(0, item.find_first_not_of(" \t"));
        item.erase(item.find_last_not_of(" \t") + 1);
        size_t colon = item.find(':');
        if (item.empty()) continue;
        std::string key = item.substr(0, colon);
        double at = colon == std::string::npos ? -1 : atof(item.c_str() + colon + 1);
        if ((key != "F3" && key != "F4") || at < 0 || at > 600) { Log("test: ignoring toggle '%s' (F3:sec or F4:sec)", item.c_str()); continue; }
        list.push_back({key, at});
    }
    if (list.empty()) return;
    std::sort(list.begin(), list.end(), [](const Toggle& a, const Toggle& b) { return a.at < b.at; });
    if (!overlay::Enabled()) { Log("test: toggle_keys_at set, but the overlay thread is off: nothing to toggle"); return; }
    Log("test: toggle_keys_at %ls", buf);
    selftest::Session shots("test", L"toggle-keys.txt");
    ULONGLONG t0 = GetTickCount64();
    auto WaitUntil = [&](double sec) {
        ULONGLONG at = t0 + static_cast<ULONGLONG>(sec * 1000);
        while (GetTickCount64() < at && !ShuttingDown()) Sleep(50);
        return !ShuttingDown();
    };
    auto Shot = [&](const char* name) {
        selftest::Shot s = shots.TakeShot(name);
        Log("test: shot %s.png %s (%dx%d)", name, s.bgra.empty() ? "NOT taken" : "taken", s.w, s.h);
        shots.Report("%s: minimap %s, performance HUD %s, shot %s", name, minimap::Visible() ? "shown" : "hidden",
                     perfhud::Visible() ? "shown" : "hidden", s.bgra.empty() ? "NOT taken" : "taken");
    };
    if (!WaitUntil(list.front().at > 1 ? list.front().at - 1 : 0)) return;
    Shot("toggle-00-before");
    int n = 0;
    for (const auto& t : list) {
        if (!WaitUntil(t.at)) { Log("test: the game is closing; stopped after %d toggle(s)", n); return; }
        n++;
        if (t.key == "F3") minimap::Toggle();
        else perfhud::Toggle();
        Log("test: toggle %s #%d: minimap %s, performance HUD %s", t.key.c_str(), n, minimap::Visible() ? "shown" : "hidden",
            perfhud::Visible() ? "shown" : "hidden");
        if (!WaitUntil(t.at + 1)) return;
        char name[32];
        snprintf(name, sizeof(name), "toggle-%02d-%s", n, t.key.c_str());
        Shot(name);
    }
    shots.Finish();
    Log("test: toggles done");
}

// Defaults per game, used when the ini does not say. DS2 says "Press Start" on its title.
static Config LoadConfig(GameId game) {
    Config c;
    c.enabled = IniInt(L"enabled", 1) != 0;
    c.skipLogos = IniInt(L"skip_logos", 1) != 0;
    c.autoload = IniInt(L"autoload", 1) != 0;
    c.input = IniString(L"input", "auto");
    const char* defaultButtons = game == GameId::Ds2 ? "START,A" : "A";
    const char* defaultKeys = game == GameId::Ds2 ? "RETURN" : "RETURN,E";
    c.buttons = ParseList(IniString(L"buttons", defaultButtons), xinput::ParseButton, "button");
    c.keys = ParseList(IniString(L"keys", defaultKeys), keyboard::ParseKey, "key");
    c.intervalMs = IniInt(L"interval_ms", c.intervalMs);
    c.holdMs = IniInt(L"hold_ms", c.holdMs);
    c.startDelayMs = IniInt(L"start_delay_ms", c.startDelayMs);
    c.timeoutMs = IniInt(L"timeout_ms", c.timeoutMs);
    c.hide = IniString(L"hide", c.hide.c_str());
    c.mute = IniInt(L"mute", 1) != 0;
    c.settleMs = IniInt(L"settle_ms", c.settleMs);
    c.noStateMs = IniInt(L"no_state_ms", c.noStateMs);
    c.logoWindowMs = IniInt(L"logo_window_ms", c.logoWindowMs);
    c.hideStallMs = IniInt(L"hide_stall_ms", c.hideStallMs);
    c.revealDelayMs = IniInt(L"reveal_delay_ms", c.revealDelayMs);
    c.warpBonfire = static_cast<int>(IniInt(L"warp_bonfire", 0));
    c.warpFlag = IniInt(L"warp_flag", 0);
    c.warpTimeoutMs = IniInt(L"warp_timeout_ms", c.warpTimeoutMs);
    c.warpRaw = IniInt(L"warp_raw", 0) != 0;
    c.refocus = IniInt(L"refocus", 1) != 0;
    return c;
}

// Progress for the launcher's loading screen: "STAGE <name>" lines, only ever moving forward.
// boot (DLL running), menus (pressing through logos, title, Continue), loading (the game's
// loading flag after the menus; on DS3 its boot notices can raise it early), world (in game).
static int g_stage = 0;
static void Stage(int n, const char* name) {
    if (n <= g_stage) return;
    g_stage = n;
    Log("STAGE %s", name);
}

static const char* TriName(Tri t) { return t == Tri::Yes ? "yes" : t == Tri::No ? "no" : "?"; }

static bool TryLogoPatches(const GameState& state) {
    bool any = false;
    auto image = MainModule();
    for (const auto& patch : state.LogoPatches()) {
        auto pattern = ParsePattern(patch.pattern);
        auto matches = FindAll(image, pattern, 2);
        if (matches.size() > 1) {
            static bool logged = false;
            if (!logged) Log("logo patch %s: pattern matches more than once, not applied", patch.name);
            logged = true;
        }
        if (matches.size() != 1) continue;  // not unpacked yet, already patched, or ambiguous
        std::string error;
        if (patch.offset + patch.bytes.size() > pattern.size()) {
            Log("logo patch %s: bytes reach past the pattern, not applied", patch.name);
            continue;
        }
        if (PatchCode(matches[0] + patch.offset, patch.bytes.data(), patch.bytes.size(), error)) {
            Log("logo patch %s applied at exe+0x%llx", patch.name,
                (unsigned long long)(matches[0] + patch.offset - image.base));
            any = true;
        } else {
            Log("logo patch %s not applied: %s", patch.name, error.c_str());
        }
    }
    return any;
}

// A Win32 dialog (class #32770) from the game or a mod, e.g. a Seamless Co-op version error.
static BOOL CALLBACK FindDialog(HWND hwnd, LPARAM param) {
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    wchar_t cls[16] = {};
    if (pid == GetCurrentProcessId() && IsWindowVisible(hwnd) && GetClassNameW(hwnd, cls, 16) &&
        wcscmp(cls, L"#32770") == 0) {
        *reinterpret_cast<bool*>(param) = true;
        return FALSE;
    }
    return TRUE;
}

static bool DialogOpen() {
    bool found = false;
    EnumWindows(FindDialog, reinterpret_cast<LPARAM>(&found));
    return found;
}

// input = auto sends both the pad press and a key press (keys only reach the game while it has
// focus): DS3 1.15.2 ignored the fake pad alone in the first real launches.
// Research aid (REA method): when dscboot-dump.flag exists next to the DLL, write the game's
// unpacked image to dscboot-dump-<game>.bin once its code is readable, for offline analysis of
// patterns that changed between game versions. Unreadable pages are written as zeros.
static void DumpImage(GameId game) {
    if (GetFileAttributesW(SiblingPath(L"dscboot-dump.flag").c_str()) == INVALID_FILE_ATTRIBUTES) return;
    auto image = MainModule();
    wchar_t name[64];
    swprintf(name, 64, L"dscboot-dump-%hs.bin", GameName(game));
    HANDLE f = CreateFileW(SiblingPath(name).c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f == INVALID_HANDLE_VALUE) return;
    std::vector<uint8_t> page(0x10000);
    for (size_t off = 0; off < image.size; off += page.size()) {
        size_t n = std::min(page.size(), image.size - off);
        if (!SafeRead(image.base + off, page.data(), n)) {
            // Read page by page so one unreadable page does not zero the whole chunk.
            for (size_t p = 0; p < n; p += 0x1000)
                if (!SafeRead(image.base + off + p, page.data() + p, std::min<size_t>(0x1000, n - p)))
                    memset(page.data() + p, 0, std::min<size_t>(0x1000, n - p));
        }
        DWORD written = 0;
        WriteFile(f, page.data(), static_cast<DWORD>(n), &written, nullptr);
    }
    CloseHandle(f);
    Log("dumped %zu bytes of the game image to %ls", image.size, name);
}

// Bonfire boot, route B: with the character in the world and the game still hidden, warp to the
// launcher's bonfire through the game's own Travel call, then wait out that second load.
// "WARP <ok|not-lit|unsupported|no-load|timeout> ..." in the log. warp_raw = 1 (arenas): warp_bonfire is a
// spawn entity, warped to without any lit check.
static void WarpToBonfire(const Config& c, GameState& state) {
    const ULONGLONG start = GetTickCount64();
    calls::Init(state);  // DS3 needs its build anchor; DSR finds its calls by pattern
    if (!c.warpRaw && (c.warpFlag || state.Game() != GameId::Ds3)) {
        // The lit state can read 0 on the very tick the world comes up (cross-travel run 3: DS2 bonfire 4650 read 0 at
        // STAGE world, with the character in Majula): read it again every 250 ms for up to 5 s before refusing.
        int lit = 0;
        const ULONGLONG checkStart = GetTickCount64();
        for (;;) {
            lit = calls::BonfireLit(c.warpBonfire, c.warpFlag);
            ULONGLONG waited = GetTickCount64() - checkStart;
            Log("WARP lit check: %s bonfire %d reads %d (%s) after %llums", GameName(state.Game()), c.warpBonfire, lit,
                calls::BonfireLitRaw().c_str(), waited);
            if (lit == 1 || waited >= 5000 || ShuttingDown()) break;
            Sleep(250);
        }
        if (lit != 1) {
            Log("WARP not-lit: bonfire %d, flag %lu reads %d after %llums; staying where the save put us", c.warpBonfire,
                static_cast<unsigned long>(c.warpFlag), lit, GetTickCount64() - checkStart);
            return;
        }
    }
    if (!calls::WarpToBonfire(c.warpBonfire, c.warpRaw)) {
        Log("WARP unsupported: bonfire %d: %s (%s)", c.warpBonfire, calls::WarpFailure().c_str(),
            calls::Describe().c_str());
        return;
    }
    Log("warp: requested %s %d", c.warpRaw ? "raw entity" : "bonfire", c.warpBonfire);
    // The warp first unloads the player (or raises the loading flag), then loads the new map.
    bool left = false;
    ULONGLONG loadedSince = 0;
    while (GetTickCount64() - start < c.warpTimeoutMs && !ShuttingDown()) {
        ULONGLONG now = GetTickCount64();
        Tri player = state.PlayerLoaded();
        Tri loading = state.Loading();
        if (!left) {
            if (player == Tri::No || loading == Tri::Yes) {
                left = true;
                Log("warp: left the map after %llums", now - start);
            } else if (now - start >= 10000) {
                Log("WARP no-load: nothing happened 10 s after the call");
                return;
            }
        } else if (player == Tri::Yes && loading != Tri::Yes) {
            if (!loadedSince) loadedSince = now;
            if (now - loadedSince >= c.settleMs) {
                Log("WARP ok: bonfire %d after %llums", c.warpBonfire, now - start);
                return;
            }
        } else {
            loadedSince = 0;
        }
        Sleep(50);
    }
    Log("WARP timeout after %llums", GetTickCount64() - start);
}

static void Press(const Config& c, bool useXInput, size_t index) {
    bool both = c.input == "auto";
    if (useXInput && !c.buttons.empty()) xinput::SetFakeButtons(c.buttons[index % c.buttons.size()]);
    WORD key = (both || !useXInput) && !c.keys.empty() ? c.keys[index % c.keys.size()] : 0;
    if (key && !keyboard::Tap(key, c.holdMs)) {
        // Another program has the foreground: no real key (it would go there), the game's own keyboard reads see it
        // instead (gamegate.h).
        gamegate::SetBootKey(key);
        Sleep(c.holdMs);
        gamegate::SetBootKey(0);
    } else if (!key) {
        Sleep(c.holdMs);
    }
    if (useXInput) xinput::SetFakeButtons(0);
}

// DS2 reads the pad only while its input object's active byte (+0x16D) is on, as long as
// Ext.UserInput.CooperativeLevel.SetForeGround.Pad (+0x16E) is: the pad read at 0x140F05574. Only its WM_ACTIVATE
// listener (0x140F05F44) sets the byte, and the object's setup (0x140EF6640) clears it when GetActiveWindow is not the
// game. The object is the static at exe+0x1875278 with the game's window at +0x80: a top-level
// window of this process, checked before any write, so another build of the game is left alone. (Not "the largest
// window": a test host's largest was DirectInput's hidden one, 2026-11-04.) Boot only: the presses must reach a game that does not have the foreground.
static uintptr_t Ds2InputObject() {
    auto image = MainModule();
    uintptr_t obj = 0, hwnd = 0, holder = 0;
    // Test hosts (test/fakegame.cpp, FAKE_ACTIVE_GATE=ds2) export where their pointer lives.
    if (auto fake = GetProcAddress(GetModuleHandleW(nullptr), "dsc_fake_ds2_input"))
        holder = reinterpret_cast<uintptr_t>(fake);
    else if (image.base && image.size > 0x1875280)
        holder = reinterpret_cast<uintptr_t>(image.base) + 0x1875278;
    if (!holder) return 0;
    if (!ReadPtr(holder, obj) || !obj) return 0;
    if (!ReadPtr(obj + 0x80, hwnd) || !hwnd) return 0;
    HWND window = reinterpret_cast<HWND>(hwnd);
    DWORD pid = 0;
    if (!IsWindow(window) || GetAncestor(window, GA_ROOT) != window || (GetWindowThreadProcessId(window, &pid), pid) != GetCurrentProcessId())
        return 0;
    return obj;
}

struct Ds2Gates { bool known = false; uint8_t active = 0, padForeground = 0, keyboardForeground = 0; };

static Ds2Gates ReadDs2Gates() {
    Ds2Gates g;
    uintptr_t obj = Ds2InputObject();
    uint8_t b[3] = {};
    if (obj && SafeRead(reinterpret_cast<void*>(obj + 0x16D), b, 3)) {
        g.known = true;
        g.active = b[0];
        g.padForeground = b[1];
        g.keyboardForeground = b[2];
    }
    return g;
}

static bool SetDs2Active(bool active) {
    uintptr_t obj = Ds2InputObject();
    uint8_t value = active ? 1 : 0, now = 0;
    if (!obj || !SafeRead(reinterpret_cast<void*>(obj + 0x16D), &now, 1)) return false;
    if (now == value) return true;
    return WriteProcessMemory(GetCurrentProcess(), reinterpret_cast<void*>(obj + 0x16D), &value, 1, nullptr) != 0;
}

static DWORD WINAPI Run(LPVOID) {
    GameId game = DetectGame();
    if (game == GameId::Unknown) {
        Log("RESULT unsupported: host is not DarkSoulsRemastered.exe, DarkSoulsII.exe or DarkSoulsIII.exe");
        return 0;
    }
    // Stops every thread touching the game once it starts closing (shutdown.h).
    shutdown::Start();
    // The server block first: the launcher also calls DscServerBlock right after the load and
    // closes the game when it fails, but the game must not run unblocked even if it never does.
    if (!serverblock::Install() && serverblock::Required()) {
        Log("RESULT blocked: the FromSoftware server block could not be put in place; closing the game");
        TerminateProcess(GetCurrentProcess(), 0xDC5B0002);
        return 0;
    }
    // [save] redirect (test kits): before the title screen reads the save. Asked for and not in place = the game would
    // play the real save, so it is closed instead.
    if (!saveredirect::Install(game)) {
        Log("RESULT blocked: [save] redirect could not be put in place; closing the game so the real save is not used");
        TerminateProcess(GetCurrentProcess(), 0xDC5B0003);
        return 0;
    }
    attunetrace::StartEarly(game);  // [trace] attune_early: off unless set
    Config c = LoadConfig(game);
    // Frame rate unlock ([fps]): before anything else, so the DSR/DS2 unlocks see the game's
    // D3D and dinput set-up. Off or cap 60 = the game as shipped.
    fps::Start(game);
    // Boss Mode possession ([boss] enabled = 1, arena sessions and test kits only): DS3's own NPC control call.
    possess::Start(game);
    // DS3 icon cells for ported items ([ds3_icons]; on unless enabled = 0): icon ids 20000+ to the sheets' extension rows.
    ds3_icon_sheets::Start(game);
    // Hide first: the overlay's start (a D3D device to find Present) can hold this up long
    // enough for the game's first screens to show.
    if (c.enabled && c.autoload) cloak::Begin(cloak::ParseMode(c.hide.c_str()), c.mute);
    // Inside the launcher's window ([embed] enabled = 1): the game still sees itself as the
    // foreground app while it has the keyboard.
    embed::Start();
    // The overlay gets its own thread only when [overlay] enabled = 1; otherwise nothing of it
    // runs and D3D11 is never hooked.
    if (overlay::Enabled()) {
        HANDLE o = CreateThread(nullptr, 0, overlay::Run, nullptr, 0, nullptr);
        if (o) CloseHandle(o);
    }
    // DS3 casts per spell ([casts] enabled = 1): its own thread for the whole session.
    if (game == GameId::Ds3 && casts::Enabled()) {
        HANDLE k = CreateThread(nullptr, 0, casts::Run, nullptr, 0, nullptr);
        if (k) CloseHandle(k);
    }
    Log("start game=%s skip_logos=%d autoload=%d input=%s buttons=%zu keys=%zu", GameName(game), c.skipLogos,
        c.autoload, c.input.c_str(), c.buttons.size(), c.keys.size());
    if (!c.enabled) {
        Log("RESULT disabled");
        return 0;
    }

    // The launcher shows its own loading screen meanwhile; the logos, title and menus stay hidden
    // (cloak::Begin above).
    Stage(1, "boot");
    // [test] pad_present (default: 1 in DSR when [test] after_world is set, else 0): the fake pad 0 is connected from
    // the load on and never leaves, as a plugged-in pad is. DSR 2026-12-02: the world acted on fake presses only in runs
    // with a real Xbox pad connected.
    {
        std::wstring ini = SiblingPath(L"dscboot.ini");
        wchar_t aw[256] = {};
        GetPrivateProfileStringW(L"test", L"after_world", L"", aw, 256, ini.c_str());
        int pin = GetPrivateProfileIntW(L"test", L"pad_present", (game == GameId::Dsr && aw[0]) ? 1 : 0, ini.c_str());
        if (pin && c.input != "keyboard") xinput::PinPresent();
    }
    if (c.input != "keyboard") xinput::HookOnLoad();
    if (c.autoload && c.input != "keyboard") xinput::SetPresent(true);
    // The boot presses reach the game whatever has the real foreground (embed.h).
    if (c.autoload) embed::HoldFocusForBoot(true);
    // ... and its DirectInput keyboard, which DS2 only reads in the foreground (gamegate.h).
    if (c.autoload && c.input != "xinput") {
        std::string gateLog;
        gamegate::Install(gateLog);
        gamegate::SetBootKeys(true);
    }
    unsigned long ds2ActiveWrites = 0;

    GameState state(game);
    const ULONGLONG start = GetTickCount64();
    ULONGLONG lastScan = 0, lastHook = 0, nextPress = start + c.startDelayMs, loadedSince = 0, lastTrace = 0;
    bool logosDone = !c.skipLogos || state.LogoPatches().empty();
    bool seenNotLoaded = false, describedState = false, progressSeen = false;
    ULONGLONG hiddenSince = start, focusLostSince = 0, lastRefocus = 0;
    ULONGLONG lastNudge = 0;
    int refocusTries = 0;
    int xinputHooks = 0;
    bool noHookLogged = false;
    size_t pressIndex = 0;
    Tri lastPlayer = Tri::Unknown, lastLoading = Tri::Unknown;
    const char* result = "timeout";

    while (GetTickCount64() - start < c.timeoutMs) {
        ULONGLONG now = GetTickCount64();
        ULONGLONG elapsed = now - start;
        if (ShuttingDown()) {
            // Closed during the boot: leave its windows and pad alone, the game is going.
            Log("RESULT shutdown: the game closed during the boot after %llums, %zu presses", elapsed, pressIndex);
            return 0;
        }

        if (!logosDone) {
            if (TryLogoPatches(state) || elapsed > c.logoWindowMs) {
                if (elapsed > c.logoWindowMs) Log("logo patch: pattern not found in time; logos will be pressed through");
                logosDone = true;
            }
        }
        if (!c.autoload) {
            if (logosDone) { result = "ok"; break; }
            Sleep(50);
            continue;
        }

        if (!state.Resolved() && now - lastScan >= 1000) {
            state.Resolve();
            lastScan = now;
            if (state.Resolved() && !describedState) {
                Log("state found after %llums: %s", elapsed, state.Describe().c_str());
                describedState = true;
                DumpImage(game);
            }
        }
        if (c.input != "keyboard" && now - lastHook >= 1000) {
            std::string hookLog;
            int n = xinput::InstallHooks(hookLog);
            if (n != xinputHooks && !hookLog.empty()) Log("xinput: %s", hookLog.c_str());
            // Silent before 2026-11-04 when nothing could be hooked (a whole DSR boot on keys with no word why).
            else if (n == 0 && !noHookLogged && elapsed >= 5000) { Log("xinput: %s", hookLog.c_str()); noHookLogged = true; }
            xinputHooks = n;
            lastHook = now;
        }
        bool useXInput = c.input == "xinput" || (c.input == "auto" && xinputHooks > 0);

        if (xinput::RealButtonsSeen() || (keyboard::GameHasFocus() && (GetAsyncKeyState(VK_ESCAPE) & 0x8000))) {
            if (xinput::RealButtonsSeen()) Log("takeover: real pad buttons 0x%04x", xinput::RealButtonsBits());
            else Log("takeover: Esc held in the game");
            result = "takeover";
            break;
        }

        if (DialogOpen()) {
            // Leave error boxes for the player to read; a key press could dismiss one unseen.
            result = "dialog";
            break;
        }

        Tri player = state.PlayerLoaded();
        Tri loading = state.Loading();
        if (player != lastPlayer || loading != lastLoading || now - lastTrace >= 5000) {
            // What the game's input reads saw (pad 0 through the XInput hooks, the keyboard through DirectInput) and, on DS2,
            // its input gates: why presses would not land without the foreground (handoff run 7, 2026-11-04).
            unsigned long padReads = 0, padFake = 0, kbReads = 0, kbFailed = 0, kbKeyed = 0;
            xinput::ReadStats(padReads, padFake);
            gamegate::BootStats(kbReads, kbFailed, kbKeyed);
            char gates[96] = "";
            if (game == GameId::Ds2) {
                Ds2Gates g = ReadDs2Gates();
                if (g.known)
                    snprintf(gates, sizeof(gates), " ds2 active=%d pad_fg=%d kb_fg=%d (held %lu)", g.active,
                             g.padForeground, g.keyboardForeground, ds2ActiveWrites);
                else
                    snprintf(gates, sizeof(gates), " ds2 input object not found");
            }
            Log("t=%llums player=%s loading=%s presses=%zu focus=%d pad=%lu/%lu kb=%lu/%lu/%lu%s", elapsed,
                TriName(player), TriName(loading), pressIndex, keyboard::GameHasFocus() ? 1 : 0, padFake, padReads, kbKeyed,
                kbFailed, kbReads, gates);
            lastPlayer = player;
            lastLoading = loading;
            lastTrace = now;
        }
        if (player == Tri::No) seenNotLoaded = true;
        if (pressIndex > 0 && loading == Tri::Yes) Stage(3, "loading");
        // The game only reads the pad while it is the foreground window, and it can lose that
        // while hidden (a new window during loading, the launcher, Steam's popups). Take it back
        // after 3 s, at most every 3 s, until the character is in the world.
        if (player != Tri::Yes && !keyboard::GameHasFocus()) {
            if (!focusLostSince) focusLostSince = now;
            // First the game's own activation (embed.h), at most once a second; taking the real foreground stays the fallback.
            if (now - lastNudge >= 1000) {
                lastNudge = now;
                embed::NudgeActiveForBoot();
            }
            // DS2: the pad is read only while its active byte is on; keep it on (Ds2InputObject above).
            if (game == GameId::Ds2) {
                Ds2Gates g = ReadDs2Gates();
                if (g.known && !g.active && SetDs2Active(true) && ds2ActiveWrites++ == 0)
                    Log("ds2: the input object read inactive (another program has the foreground); held active for the boot");
            }
            if (c.refocus && now - focusLostSince >= 3000 && now - lastRefocus >= 3000 && refocusTries < 20) {
                lastRefocus = now;
                refocusTries++;
                if (cloak::BringToFront()) focusLostSince = 0;
            }
        } else {
            focusLostSince = 0;
        }
        // A game may stop advancing while its window is hidden (DXGI reports a cloaked window as
        // occluded). With no loading or player seen for a while, try alpha, then show the window,
        // so a stalled boot still reaches the world instead of timing out on the logos.
        if (loading == Tri::Yes || player == Tri::Yes) progressSeen = true;
        if (!progressSeen && cloak::CurrentMode() != cloak::Mode::Off && now - hiddenSince >= c.hideStallMs) {
            bool wasCloak = cloak::CurrentMode() == cloak::Mode::Cloak;
            Log("cloak: no progress after %llums hidden; %s", now - hiddenSince,
                wasCloak ? "trying alpha" : "showing the game");
            cloak::SetMode(wasCloak ? cloak::Mode::Alpha : cloak::Mode::Off);
            hiddenSince = now;
        }
        if (player == Tri::Unknown) {
            // Without the player check we cannot tell the menu from the world, so do not press:
            // a confirm button in the world talks, opens doors or sits at bonfires.
            if (elapsed > c.noStateMs) {
                Log("state not found: %s", state.Describe().c_str());
                result = "no-state";
                break;
            }
            Sleep(50);
            continue;
        }
        // The loading flag is not trusted on its own (on DS3 1.15.2 it read "yes" through the whole
        // title screen), so a player that has existed for 10 s counts as loaded whatever it says.
        if (player == Tri::Yes && seenNotLoaded) {
            if (!loadedSince) loadedSince = now;
            if (now - loadedSince >= c.settleMs && (loading != Tri::Yes || now - loadedSince >= 10000)) {
                result = "ok";
                break;
            }
            Sleep(50);
            continue;
        }
        loadedSince = 0;
        // Press whenever no player exists, even while the loading flag is up: DS3 raises it under
        // its own notices too ("Quit Game might not have been selected", checking save data),
        // which need a confirm. A real loading screen ignores the presses.
        if (player == Tri::No && now >= nextPress) {
            Stage(2, "menus");
            Press(c, useXInput, pressIndex++);
            nextPress = GetTickCount64() + c.intervalMs;
        }
        Sleep(25);
    }

    xinput::SetFakeButtons(0);
    // The launcher entry self-test (overlay.cpp) presses the pad the game has known since its title screen, as a
    // player's pad is: DSR 2026-11-05 (Steam's overlay in the process, no real pad) read START on a pad that left
    // with the boot and came back for the test 30 times a press, and never opened its start menu (the title took the
    // boot's presses on the same pad). The test lets it go when it ends.
    if (entry::SelfTestWanted() && result == std::string("ok"))
        Log("xinput: pad 0 stays connected for the launcher entry self-test");
    else
        xinput::SetPresent(false);
    embed::HoldFocusForBoot(false);
    gamegate::SetBootKeys(false);
    if (ds2ActiveWrites && !keyboard::GameHasFocus()) {
        // Hand the byte back as the game would have it: not in front, no pad input.
        SetDs2Active(false);
        Log("ds2: the boot held the input object active %lu time(s); inactive again (not in front)", ds2ActiveWrites);
    }
    if (strcmp(result, "ok") == 0 && c.autoload) {
        if (c.warpBonfire) WarpToBonfire(c, state);
        if (c.revealDelayMs) Sleep(c.revealDelayMs);
        Stage(4, "world");
        // Play inside the launcher: it adopts the window on STAGE world; stay hidden until it has.
        embed::WaitForLauncher(2000);
    }
    cloak::End();
    // The overlay reads the pad and blocks game input through the same hooks, so they stay.
    if (!overlay::Enabled()) xinput::RemoveHooks();
    Log("RESULT %s after %llums, %zu presses", result, GetTickCount64() - start, pressIndex);
    if (strcmp(result, "ok") == 0 && c.autoload) {
        attunetrace::Start(game);  // [trace] attune: off unless set
        AfterWorldTaps();  // [test] after_world: off unless set
        ToggleKeysTest();  // [test] toggle_keys_at: off unless set
    }
    return 0;
}

}  // namespace autoboot

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID reserved) {
    if (reason == DLL_PROCESS_ATTACH) {
        autoboot::g_self = module;
        DisableThreadLibraryCalls(module);
        wchar_t path[MAX_PATH] = {};
        GetModuleFileNameW(module, path, MAX_PATH);
        std::wstring dir(path);
        autoboot::g_dir = dir.substr(0, dir.find_last_of(L"\\/"));
        // Never do real work under the loader lock.
        HANDLE t = CreateThread(nullptr, 0, autoboot::Run, nullptr, 0, nullptr);
        if (t) CloseHandle(t);
    } else if (reason == DLL_PROCESS_DETACH) {
        // A non-null reserved pointer means the process is ending: only the flag (shutdown.h).
        autoboot::shutdown::OnDetach(reserved != nullptr);
    }
    return TRUE;
}
