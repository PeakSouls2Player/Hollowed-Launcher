#include "ds3_clip_cap.h"

#include <windows.h>

#include <string>
#include <vector>

#include "log.h"
#include "memory.h"

namespace autoboot {
namespace ds3_clip_cap {

int Effective(int iniValue) {
    if (iniValue == 0) return 0;
    if (iniValue > kStockCap && iniValue <= 32767) return iniValue;
    return kDefaultCap;
}

bool PatchAt(uint8_t* at, int cap) {
    auto p = ParsePattern(kPattern);
    std::vector<uint8_t> b(p.size());
    if (!at || !SafeRead(at, b.data(), b.size())) return false;
    for (size_t i = 0; i < p.size(); ++i)
        if (!p[i].wildcard && p[i].value != b[i]) return false;
    uint32_t v = static_cast<uint32_t>(cap);
    std::string err;
    if (!PatchCode(at + kImmOffset, reinterpret_cast<const uint8_t*>(&v), 4, err)) {
        Log("ds3_clip_cap: write failed (%s): off", err.c_str());
        return false;
    }
    return true;
}

namespace {

int g_cap = 0;

bool TryPatch() {
    auto img = MainModule();
    auto hits = FindAll(img, ParsePattern(kPattern), 2);
    if (hits.size() != 1) return false;
    if (PatchAt(hits[0], g_cap))
        Log("ds3_clip_cap: player clip-generator list capacity %d -> %d at %p", kStockCap, g_cap, hits[0] + kImmOffset);
    else
        Log("ds3_clip_cap: list constructor at %p not patched: off", hits[0]);
    return true;
}

DWORD WINAPI PatchThread(LPVOID) {
    // DS3's code is readable at load; give a still-mapping image up to a minute (no character exists that early).
    for (int tries = 0; tries < 60; ++tries) {
        if (TryPatch()) return 0;
        Sleep(1000);
    }
    Log("ds3_clip_cap: list constructor not found (exactly 1 match needed): off, the game's 8192");
    return 0;
}

}  // namespace

void Start(GameId game) {
    if (game != GameId::Ds3) return;
    int ini = static_cast<int>(GetPrivateProfileIntW(L"ds3_clip_cap", L"cap", kDefaultCap, SiblingPath(L"dscboot.ini").c_str()));
    g_cap = Effective(ini);
    if (g_cap == 0) {
        Log("ds3_clip_cap: off ([ds3_clip_cap] cap = 0)");
        return;
    }
    if (TryPatch()) return;  // usually at once, before the game's first frame
    if (HANDLE t = CreateThread(nullptr, 0, PatchThread, nullptr, 0, nullptr)) CloseHandle(t);
}

}  // namespace ds3_clip_cap
}  // namespace autoboot
