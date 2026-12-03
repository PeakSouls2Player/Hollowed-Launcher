#include "ds3_category_hook.h"

#include <windows.h>

#include <algorithm>
#include <atomic>
#include <cstdlib>
#include <sstream>

#include "MinHook.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace ds3_category_hook {

std::vector<Mapping> ParseMap(const std::string& s) {
    std::vector<Mapping> out;
    std::stringstream ss(s);
    std::string item;
    while (std::getline(ss, item, ',')) {
        size_t c = item.find(':');
        if (c == std::string::npos) continue;
        int fam = std::atoi(item.substr(0, c).c_str()), cat = std::atoi(item.substr(c + 1).c_str());
        if (fam <= 0 || cat <= 0 || cat > 999 || fam % 10000 != 0) continue;
        out.push_back({fam, cat});
    }
    return out;
}

const std::vector<int>& LocalsOf(int category) {
    // The entries of install-prep18's a298 (Skull Lantern, DS1 a121) and a299 / a317 (the two greatbows' DS2 shot), from
    // GearPort ds3-category-trim --cats 298-317 on install-prep18\ds3-build.
    static const std::vector<int> k298 = {30000, 30010, 30020, 30320, 30321, 30330, 30340, 30341, 30500, 30600, 30900, 30920,
                                          32000, 32030, 32060, 34000, 34010, 34020, 34320, 34321, 34340, 34341, 34500, 34600,
                                          34900, 34920};
    static const std::vector<int> kBow = {34000, 35500, 35510, 35520, 38100, 38110, 38120, 38130, 38131, 38140, 38150};
    static const std::vector<int> kNone;
    if (category == 298) return k298;
    if (category == 299 || category == 317) return kBow;
    return kNone;
}

int Pick(const std::vector<Mapping>& map, int weaponId, int requestedId, int gameResult) {
    if (weaponId <= 0 || requestedId < 0) return gameResult;
    int fam = weaponId / 10000 * 10000;
    for (const auto& m : map) {
        if (m.family != fam) continue;
        int local = requestedId % 1000000;
        const auto& l = LocalsOf(m.category);
        if (std::find(l.begin(), l.end(), local) == l.end()) return gameResult;
        return m.category * 1000000 + local;
    }
    return gameResult;
}

namespace {

using ResolveFn = int (*)(void* chr, int hand, int requestedId);
using WeaponFn = int (*)(void* chr, int h);
using HasAnimFn = bool (*)(void* table, int id);

ResolveFn g_original = nullptr;
HasAnimFn g_hasAnim = nullptr;
std::vector<Mapping> g_map;
std::atomic<int> g_logged{0};

// ResolveAnim's own hand -> vtable argument: 1 right -> -1, 0 left -> -2, -1 current grip (style 2 = left two-handed).
bool WeaponArg(void* chr, int hand, int& h) {
    uintptr_t grip = 0;
    if (!ReadPtr(reinterpret_cast<uintptr_t>(chr) + 0x120, grip) || !grip) return false;
    if (hand == 1) h = -1;
    else if (hand == 0) h = -2;
    else if (hand == -1) {
        int32_t style = 0;
        if (!ReadI32(grip, style)) return false;
        h = style == 2 ? -2 : -1;
    } else return false;
    return true;
}

// Runs on the game's behaviour thread for every weapon animation pick: no allocation, a few log lines only.
int Detour(void* chr, int hand, int requestedId) {
    int r = g_original(chr, hand, requestedId);
    int h = 0;
    if (!chr || !WeaponArg(chr, hand, h)) return r;
    uintptr_t vt = 0, fn = 0;
    if (!ReadPtr(reinterpret_cast<uintptr_t>(chr), vt) || !ReadPtr(vt + 0x300, fn) || !fn) return r;
    int wid = reinterpret_cast<WeaponFn>(fn)(chr, h);
    int pick = Pick(g_map, wid, requestedId, r);
    if (pick != r && g_logged.fetch_add(1) < 60) {
        // the game's own table check for the id we return (diagnostic: the measured cause)
        int has = -1;
        uintptr_t t = 0, table = 0;
        if (g_hasAnim && ReadPtr(reinterpret_cast<uintptr_t>(chr) + 0x50, t) && t && ReadPtr(t + 0x10, table) && table)
            has = g_hasAnim(reinterpret_cast<void*>(table), pick) ? 1 : 0;
        Log("ds3_category_hook: weapon %d hand %d requested %d: game %d -> %d (game's table has it: %d)", wid, hand,
            requestedId, r, pick, has);
    }
    return pick;
}

DWORD WINAPI HookThread(LPVOID) {
    auto img = MainModule();
    auto pattern = ParsePattern(kResolveAnim);
    std::vector<uint8_t*> hits;
    for (int tries = 0; tries < 60; ++tries) {
        hits = FindAll(img, pattern, 2);
        if (!hits.empty()) break;
        Sleep(1000);
    }
    if (hits.size() != 1) {
        Log("ds3_category_hook: ResolveAnim %s (exactly 1 match needed): off", hits.empty() ? "not found" : "found twice");
        return 0;
    }
    uint8_t* fn = hits[0];
    uint8_t vcall[6] = {}, call[5] = {};
    static const uint8_t kVcall[6] = {0xFF, 0x90, 0x00, 0x03, 0x00, 0x00};
    if (!SafeRead(fn + kVcallOffset, vcall, 6) || memcmp(vcall, kVcall, 6) != 0 || !SafeRead(fn + kHasAnimCall, call, 5) ||
        call[0] != 0xE8) {
        Log("ds3_category_hook: ResolveAnim at %p is not the expected build (vtable +0x300 / table check): off", fn);
        return 0;
    }
    g_hasAnim = reinterpret_cast<HasAnimFn>(ResolveRelative(fn + kHasAnimCall, 1, 5));
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
        Log("ds3_category_hook: MH_Initialize failed (%d): off", st);
        return 0;
    }
    MH_STATUS cr = MH_CreateHook(fn, reinterpret_cast<void*>(&Detour), reinterpret_cast<void**>(&g_original));
    MH_STATUS en = cr == MH_OK ? MH_EnableHook(fn) : cr;
    if (cr != MH_OK || en != MH_OK) {
        Log("ds3_category_hook: could not hook ResolveAnim at %p (create %d, enable %d): off", fn, cr, en);
        if (cr == MH_OK) MH_RemoveHook(fn);
        return 0;
    }
    for (const auto& m : g_map)
        Log("ds3_category_hook: on: ResolveAnim at %p; weapon family %d -> category %d (%zu ids)", fn, m.family, m.category,
            LocalsOf(m.category).size());
    return 0;
}

}  // namespace

void Start(GameId game) {
    if (game != GameId::Ds3) return;
    wchar_t wbuf[512] = {};
    GetPrivateProfileStringW(L"ds3_category_hook", L"map", L"", wbuf, 512, SiblingPath(L"dscboot.ini").c_str());
    std::string buf;
    for (const wchar_t* p = wbuf; *p; ++p) buf += *p < 128 ? static_cast<char>(*p) : '?';
    g_map = ParseMap(buf);
    g_map.erase(std::remove_if(g_map.begin(), g_map.end(), [](const Mapping& m) { return LocalsOf(m.category).empty(); }),
                g_map.end());
    if (g_map.empty()) {
        Log("ds3_category_hook: off (no [ds3_category_hook] map)");
        return;
    }
    if (HANDLE t = CreateThread(nullptr, 0, HookThread, nullptr, 0, nullptr)) CloseHandle(t);
}

}  // namespace ds3_category_hook
}  // namespace autoboot
