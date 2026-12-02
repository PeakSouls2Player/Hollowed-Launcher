#include "games.h"
#include "log.h"
#include "memory.h"

#include <windows.h>
#include <algorithm>
#include <cstring>

// The AOB patterns and pointer chains below are facts about the games' code, taken from
// SoulMemory (FrankvdStam/SoulSplitter, src/SoulMemory/*) where they are used to detect
// loading and the player for LiveSplit. No SoulMemory code is copied. The DS3 logo patch
// is the one in bladecoding/DarkSouls3RemoveIntroScreens (MIT), turned into a pattern so
// it does not depend on per-version offsets. The DSR and DS2 logo patches are our own (static
// analysis of the retail Steam exes; docs/research/autoboot.md rows 27 and 28). See docs/research/autoboot.md.

namespace autoboot {

const char* GameName(GameId game) {
    switch (game) {
        case GameId::Dsr: return "dsr";
        case GameId::Ds2: return "ds2";
        case GameId::Ds3: return "ds3";
        default: return "unknown";
    }
}

GameId DetectGame() {
    wchar_t path[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, path, MAX_PATH);
    const wchar_t* name = wcsrchr(path, L'\\');
    name = name ? name + 1 : path;
    if (_wcsicmp(name, L"DarkSoulsRemastered.exe") == 0) return GameId::Dsr;
    if (_wcsicmp(name, L"DarkSoulsII.exe") == 0) return GameId::Ds2;
    if (_wcsicmp(name, L"DarkSoulsIII.exe") == 0) return GameId::Ds3;
    // Test hosts only (test/fakeds3_overlay.cpp built under a name that is no game's, so it never trips a
    // one-game check): [selftest] fake_game = ds3 in dscboot.ini says which game the host stands in for.
    wchar_t fake[16] = {};
    GetPrivateProfileStringW(L"selftest", L"fake_game", L"", fake, 16, SiblingPath(L"dscboot.ini").c_str());
    if (_wcsicmp(fake, L"ds3") == 0) return GameId::Ds3;
    if (_wcsicmp(fake, L"dsr") == 0) return GameId::Dsr;
    if (_wcsicmp(fake, L"ds2") == 0) return GameId::Ds2;
    return GameId::Unknown;
}

GameState::GameState(GameId game) : game_(game) {
    switch (game) {
        case GameId::Ds3:
            refs_ = {
                {"WorldChrMan", "48 8b 0d ? ? ? ? 45 33 c0 48 8d 55 e7 e8 ? ? ? ? 0f 2f 73 70 72 0d f3 ? ? ? ? ? ? ? ? 0f 11 43 70", 3, 7},
                {"Loading", "c6 05 ? ? ? ? ? e8 ? ? ? ? 84 c0 0f 94 c0 e9", 2, 7},
            };
            // call X; nop; mov r8,r15; mov rdx,r12; mov rcx,rax; call Y  ->  zero the two
            // out-pointers so the logo step is never created (bladecoding's patch). On 1.15.2 the
            // 20 bytes alone match twice; the logo site is the one followed by
            // mov dword [rsp+50h],1 (its call targets equal bladecoding's 1.13-1.15 bytes).
            logoPatches_ = {
                {"ds3-nologo", "e8 ? ? ? ? 90 4d 8b c7 49 8b d4 48 8b c8 e8 ? ? ? ? c7 44 24 50 01 00 00 00",
                 {0x48, 0x31, 0xC0, 0x48, 0x89, 0x02, 0x49, 0x89, 0x04, 0x24,
                  0x90, 0x90, 0x90, 0x90, 0x90, 0x90, 0x90, 0x90, 0x90, 0x90}},
            };
            break;
        case GameId::Dsr:
            refs_ = {
                {"WorldChrMan", "48 8b 0d ? ? ? ? 0f 28 f1 48 85 c9 74 ? 48 89 7c", 3, 7},
            };
            // TitleStep_forWin32 step 3 (STEP_NO_Logo): if (menu ready) { menu flag 0x3C = 1;
            // step = 4 }. Flag 0x3C = 1 opens FrpgMenuDlgLogo; the dialog sets it back to 0 after
            // its last logo, and step 4 (STEP_NO_LogoWait) moves on to step 5 once it reads 0.
            // Writing 0 instead of 1 (mov edx,1 -> mov edx,0) means the dialog is never asked
            // for and LogoWait passes at once. Unique in the current Steam exe (built 2022-10-11,
            // exe+0x803342); static analysis only (docs/research/autoboot.md).
            logoPatches_ = {
                {"dsr-nologo", "84 c0 74 14 ba 01 00 00 00 8d 4a 3b e8 ? ? ? ? c7 43 10 04 00 00 00",
                 {0xBA, 0x00, 0x00, 0x00, 0x00}, 4},
            };
            break;
        case GameId::Ds2:
            refs_ = {
                {"GameManagerImp", "48 8b 35 ? ? ? ? 48 8b e9 48 85 f6", 3, 7},
                {"LoadState", "48 89 05 ? ? ? ? b0 01 48 83 c4 28", 3, 7},
            };
            // FeSubStateTitleInitBranch::Enter: branch = (title seen before) ? 1 : 0. Branch 0
            // (first boot) goes WarningNoCopy -> logos 0x13..0x16 -> TitleMain (0x17); branch 1
            // (back to the title after quitting) goes straight to TitleMain. setne al -> mov al,1
            // (eax is zeroed just before) takes the game's own branch-1 path on the first boot
            // too. Unique in the current Steam exe (1.0.3.0, built 2022-09-15, exe+0xfd93f); static
            // analysis only (docs/research/autoboot.md).
            logoPatches_ = {
                {"ds2-nologo", "33 c0 38 05 ? ? ? ? c6 05 ? ? ? ? 01 0f 95 c0 89 41 10",
                 {0xB0, 0x01, 0x90}, 15},
            };
            break;
        default:
            break;
    }
    addresses_.assign(refs_.size(), 0);
    matchCounts_.assign(refs_.size(), 0);
}

void GameState::Resolve() {
    auto image = MainModule();
    for (size_t i = 0; i < refs_.size(); i++) {
        if (addresses_[i]) continue;
        auto matches = FindAll(image, ParsePattern(refs_[i].pattern), 2);
        matchCounts_[i] = static_cast<int>(matches.size());
        // Take the first match, as SoulMemory does; a second match is logged.
        if (!matches.empty()) {
            addresses_[i] = reinterpret_cast<uintptr_t>(
                ResolveRelative(matches[0], refs_[i].relOffset, refs_[i].instrLength));
        }
    }
}

bool GameState::Resolved() const {
    return !refs_.empty() && std::all_of(addresses_.begin(), addresses_.end(), [](uintptr_t a) { return a != 0; });
}

std::string GameState::Describe() const {
    std::string out;
    auto base = reinterpret_cast<uintptr_t>(GetModuleHandleW(nullptr));
    for (size_t i = 0; i < refs_.size(); i++) {
        char line[160];
        if (addresses_[i])
            snprintf(line, sizeof(line), "%s=exe+0x%llx (%d match%s) ", refs_[i].name,
                     (unsigned long long)(addresses_[i] - base), matchCounts_[i], matchCounts_[i] == 1 ? "" : "es");
        else
            snprintf(line, sizeof(line), "%s=not-found ", refs_[i].name);
        out += line;
    }
    return out;
}

uintptr_t GameState::Addr(const char* name) const {
    for (size_t i = 0; i < refs_.size(); i++)
        if (strcmp(refs_[i].name, name) == 0) return addresses_[i];
    return 0;
}

Tri GameState::PlayerLoaded() const {
    uintptr_t out = 0, value = 0;
    switch (game_) {
        case GameId::Ds3: {
            // [WorldChrMan] + 0x80 = PlayerIns; null on the title screen and main menu.
            auto base = Addr("WorldChrMan");
            if (!base) return Tri::Unknown;
            if (!FollowChain(base, {0x80}, out) || !ReadPtr(out, value)) return Tri::No;
            return value ? Tri::Yes : Tri::No;
        }
        case GameId::Dsr: {
            // [WorldChrManImp] + 0x68 = PlayerIns.
            auto base = Addr("WorldChrMan");
            if (!base) return Tri::Unknown;
            if (!FollowChain(base, {0x68}, out) || !ReadPtr(out, value)) return Tri::No;
            return value ? Tri::Yes : Tri::No;
        }
        case GameId::Ds2: {
            // [GameManagerImp] + 0xD0 = the player's character; SoulMemory reads position and
            // attributes through it, so it is set only while a character is in the world.
            auto base = Addr("GameManagerImp");
            if (!base) return Tri::Unknown;
            if (!FollowChain(base, {0xD0}, out) || !ReadPtr(out, value)) return Tri::No;
            return value ? Tri::Yes : Tri::No;
        }
        default:
            return Tri::Unknown;
    }
}

static uintptr_t Deref(uintptr_t at) {
    uintptr_t v = 0;
    return at && ReadPtr(at, v) ? v : 0;
}

uintptr_t GameState::WorldPtr() const {
    switch (game_) {
        case GameId::Ds3:
        case GameId::Dsr: return Deref(Addr("WorldChrMan"));
        case GameId::Ds2: return Deref(Addr("GameManagerImp"));
        default: return 0;
    }
}

uintptr_t GameState::PlayerPtr() const {
    uintptr_t world = WorldPtr();
    if (!world) return 0;
    switch (game_) {
        case GameId::Ds3: return Deref(world + 0x80);
        case GameId::Dsr: return Deref(world + 0x68);
        case GameId::Ds2: return Deref(world + 0xD0);
        default: return 0;
    }
}

Tri GameState::Loading() const {
    switch (game_) {
        case GameId::Ds3: {
            // SoulMemory reads an int32 one byte before the flag's resolved address.
            auto addr = Addr("Loading");
            if (!addr) return Tri::Unknown;
            int32_t v = 0;
            if (!ReadI32(addr - 1, v)) return Tri::Unknown;
            return v != 0 ? Tri::Yes : Tri::No;
        }
        case GameId::Ds2: {
            auto base = Addr("LoadState");
            if (!base) return Tri::Unknown;
            uintptr_t field = 0;
            int32_t v = 0;
            if (!FollowChain(base, {0x11C}, field) || !ReadI32(field, v)) return Tri::Unknown;
            return v == 1 ? Tri::Yes : Tri::No;
        }
        default:
            return Tri::Unknown;  // DSR: no loading flag known; the player check is enough
    }
}


// The GameDataMan static: DSR codex_item.cpp's pattern (every match must name the same static), DS3 casts.cpp's
// (SoulsGym's; the first match). Scanned at most once every 5 s until found; the code is unpacked a few seconds in.
static uintptr_t GameDataMan(GameId game) {
    static uintptr_t at = 0;
    static ULONGLONG lastTry = 0;
    if (at) return at;
    ULONGLONG now = GetTickCount64();
    if (lastTry && now - lastTry < 5000) return 0;
    lastTry = now;
    auto image = MainModule();
    const bool dsr = game == GameId::Dsr;
    auto m = FindAll(image, ParsePattern(dsr ? "48 8B 05 ?? ?? ?? ?? 48 8B 48 10 48 81 C1 80 02 00 00" : "48 8b 05 ? ? ? ? 48 85 c0 ? ? 48 8b 40 ? c3"), dsr ? 64 : 1);
    uintptr_t found = 0;
    for (auto* p : m) {
        uintptr_t r = reinterpret_cast<uintptr_t>(ResolveRelative(p, 3, 7));
        found = !found || found == r ? r : ~uintptr_t(0);
    }
    if (m.empty() || found == ~uintptr_t(0)) return 0;
    at = found;
    Log("games: %s GameDataMan at exe+0x%llx (%zu matches)", GameName(game), (unsigned long long)(at - reinterpret_cast<uintptr_t>(image.base)), m.size());
    return at;
}

Tri GameState::AtTitle(int32_t* igtOut) const {
    if (game_ == GameId::Ds2) {
        // No in-game time known for DS2: no player and not loading (the load flag covers deaths and warps).
        Tri player = PlayerLoaded(), loading = Loading();
        if (player == Tri::Unknown || loading == Tri::Unknown) return Tri::Unknown;
        return player == Tri::No && loading == Tri::No ? Tri::Yes : Tri::No;
    }
    if (game_ != GameId::Dsr && game_ != GameId::Ds3) return Tri::Unknown;
    uintptr_t stat = GameDataMan(game_);
    if (!stat) return Tri::Unknown;
    uintptr_t gdm = 0;
    if (!ReadPtr(stat, gdm)) return Tri::Unknown;
    if (!gdm) return Tri::Yes;
    int32_t igt = 0;
    if (!ReadI32(gdm + 0xA4, igt)) return Tri::Unknown;
    if (igtOut) *igtOut = igt;
    return igt == 0 ? Tri::Yes : Tri::No;
}

}  // namespace autoboot
