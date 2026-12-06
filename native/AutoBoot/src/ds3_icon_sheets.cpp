#include "ds3_icon_sheets.h"

#include <windows.h>

#include <atomic>
#include <vector>

#include "MinHook.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace ds3_icon_sheets {
namespace {

using MakeFn = IconSpec* (*)(IconSpec*, int32_t);

MakeFn g_original = nullptr;
std::atomic<bool> g_hooked{false};
std::atomic<int> g_logged{0};

// Runs on the game's menu thread for every icon the menus build: no allocation, no locks; a few log lines only.
IconSpec* MakeDetour(IconSpec* out, int32_t iconId) {
    IconSpec s;
    if (out && MapExtended(iconId, s)) {
        *out = s;
        if (g_logged.fetch_add(1) < 6)
            Log("ds3_icons: icon %d -> frame %d (MENU_Icon_%05d) rect %d,%d-%d,%d", iconId, s.frame,
                (s.frame - 1) / 10 * 1000 + (s.frame - 1) % 10, s.x0, s.y0, s.x1, s.y1);
        return out;
    }
    return g_original(out, iconId);
}

bool BytesMatch(const uint8_t* at, const char* pattern) {
    auto p = ParsePattern(pattern);
    std::vector<uint8_t> b(p.size());
    if (!SafeRead(at, b.data(), b.size())) return false;
    for (size_t i = 0; i < p.size(); ++i)
        if (!p[i].wildcard && p[i].value != b[i]) return false;
    return true;
}

DWORD WINAPI HookThread(LPVOID) {
    auto img = MainModule();
    auto pattern = ParsePattern(kMakeIconSpec);
    std::vector<uint8_t*> hits;
    // DS3's code is readable at load, but give a late-decrypted or still-mapping image up to a minute.
    for (int tries = 0; tries < 60; ++tries) {
        hits = FindAll(img, pattern, 2);
        if (!hits.empty()) break;
        Sleep(1000);
    }
    if (hits.size() != 1) {
        Log("ds3_icons: MakeIconSpec %s (exactly 1 match needed): off, the game's own icons", hits.empty() ? "not found" : "found twice");
        return 0;
    }
    InstallAt(hits[0]);
    return 0;
}

}  // namespace

bool InstallAt(uint8_t* fn) {
    if (g_hooked) return true;
    if (!fn || !BytesMatch(fn, kMakeIconSpec)) {
        Log("ds3_icons: MakeIconSpec bytes differ: off");
        return false;
    }
    // The cats 0-7 branch the jle goes to, and the layout statics it reads: must be 12 columns of 160 x 160 cells, else
    // this build lays icons out differently and the extension rows would be wrong.
    uint8_t* branch = ResolveRelative(fn, kJleRelOffset, kJleRelOffset + 4);
    if (!branch || !BytesMatch(branch, kSmallBranch)) {
        Log("ds3_icons: the cats 0-7 branch of MakeIconSpec is not where expected: off");
        return false;
    }
    uint8_t* colsAt = ResolveRelative(branch, 3, 7);
    uint8_t* cellWAt = ResolveRelative(branch + 0x18, 4, 8);
    uint8_t* cellHAt = ResolveRelative(branch + 0x27, 3, 7);
    int32_t cols = 0;
    int16_t cellW = 0, cellH = 0;
    if (!colsAt || !cellWAt || !cellHAt || !SafeRead(colsAt, &cols, 4) || !SafeRead(cellWAt, &cellW, 2) ||
        !SafeRead(cellHAt, &cellH, 2)) {
        Log("ds3_icons: icon layout statics unreadable: off");
        return false;
    }
    if (cols != kCols || cellW != kCell || cellH != kCell) {
        Log("ds3_icons: icon layout is %d columns of %d x %d (expected %d of %d x %d): off", cols, cellW, cellH, kCols, kCell, kCell);
        return false;
    }
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
        Log("ds3_icons: MH_Initialize failed (%d): off", st);
        return false;
    }
    MH_STATUS cr = MH_CreateHook(fn, reinterpret_cast<void*>(&MakeDetour), reinterpret_cast<void**>(&g_original));
    MH_STATUS en = cr == MH_OK ? MH_EnableHook(fn) : cr;
    if (cr != MH_OK || en != MH_OK) {
        Log("ds3_icons: could not hook MakeIconSpec at %p (create %d, enable %d): off", fn, cr, en);
        if (cr == MH_OK) MH_RemoveHook(fn);
        return false;
    }
    g_hooked = true;
    Log("ds3_icons: on: MakeIconSpec at %p (layout %d columns of %d px at %p); icon ids %d-%d -> rows %d-%d of %d sheets",
        fn, cols, cellW, colsAt, kRangeFirst, kRangeLast, kFirstExtRow, kFirstExtRow + kExtRows - 1, kHostCount);
    Log("ds3_icons: strips: icon ids %d-%d -> rows %d-%d of MENU_Icon_08000/09000 (frames 81 / 91)", kStripFirst, kStripLast,
        kStripFirstRow, kStripFirstRow + kStripRows - 1);
    return true;
}

void Start(GameId game) {
    if (game != GameId::Ds3) return;
    UINT on = GetPrivateProfileIntW(L"ds3_icons", L"enabled", 1, SiblingPath(L"dscboot.ini").c_str());
    if (!on) {
        Log("ds3_icons: off ([ds3_icons] enabled = 0)");
        return;
    }
    if (HANDLE t = CreateThread(nullptr, 0, HookThread, nullptr, 0, nullptr)) CloseHandle(t);
}

}  // namespace ds3_icon_sheets
}  // namespace autoboot
