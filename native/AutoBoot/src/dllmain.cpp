// dscboot.dll: injected by the DSCollection launcher into DSR, DS2 SotFS or DS3 right after
// the game starts. It removes the DS3 logo screens and presses through the title screen and
// "Continue" until the player is standing in the world, then gets out of the way.
//
// Settings come from dscboot.ini next to this DLL (written by the launcher before each
// launch); progress goes to dscboot.log next to it. The last line the launcher looks for is
// "RESULT <ok|takeover|dialog|timeout|no-state|unsupported|disabled> ...".

#include <windows.h>
#include <cstdarg>
#include <algorithm>
#include <cstdio>
#include <cstring>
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
#include "overlay.h"
#include "fps.h"
#include "saveredirect.h"
#include "serverblock.h"
#include "shutdown.h"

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
        if (PatchCode(matches[0], patch.bytes.data(), patch.bytes.size(), error)) {
            Log("logo patch %s applied at exe+0x%llx", patch.name,
                (unsigned long long)(matches[0] - image.base));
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
        int lit = calls::BonfireLit(c.warpBonfire, c.warpFlag);
        if (lit != 1) {
            Log("WARP not-lit: bonfire %d, flag %lu reads %d; staying where the save put us", c.warpBonfire,
                static_cast<unsigned long>(c.warpFlag), lit);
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
    if ((both || !useXInput) && !c.keys.empty()) keyboard::Tap(c.keys[index % c.keys.size()], c.holdMs);
    else Sleep(c.holdMs);
    if (useXInput) xinput::SetFakeButtons(0);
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
    Config c = LoadConfig(game);
    // Frame rate unlock ([fps]): before anything else, so the DSR/DS2 unlocks see the game's
    // D3D and dinput set-up. Off or cap 60 = the game as shipped.
    fps::Start(game);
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
    if (c.autoload && c.input != "keyboard") xinput::SetPresent(true);
    // The boot presses reach the game whatever has the real foreground (embed.h).
    if (c.autoload) embed::HoldFocusForBoot(true);

    GameState state(game);
    const ULONGLONG start = GetTickCount64();
    ULONGLONG lastScan = 0, lastHook = 0, nextPress = start + c.startDelayMs, loadedSince = 0, lastTrace = 0;
    bool logosDone = !c.skipLogos || state.LogoPatches().empty();
    bool seenNotLoaded = false, describedState = false, progressSeen = false;
    ULONGLONG hiddenSince = start, focusLostSince = 0, lastRefocus = 0;
    ULONGLONG lastNudge = 0;
    int refocusTries = 0;
    int xinputHooks = 0;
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
            if (n != xinputHooks) Log("xinput: %s", hookLog.c_str());
            xinputHooks = n;
            lastHook = now;
        }
        bool useXInput = c.input == "xinput" || (c.input == "auto" && xinputHooks > 0);

        if (xinput::RealButtonsSeen() || (keyboard::GameHasFocus() && (GetAsyncKeyState(VK_ESCAPE) & 0x8000))) {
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
            Log("t=%llums player=%s loading=%s presses=%zu focus=%d", elapsed, TriName(player), TriName(loading),
                pressIndex, keyboard::GameHasFocus() ? 1 : 0);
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
            if (now - focusLostSince >= 3000 && now - lastRefocus >= 3000 && refocusTries < 20) {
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
    xinput::SetPresent(false);
    embed::HoldFocusForBoot(false);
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
