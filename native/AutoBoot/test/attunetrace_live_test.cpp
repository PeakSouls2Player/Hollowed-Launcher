// End-to-end check of the [trace] attune unit (src/attunetrace.cpp) without a game: plants a goods record of 3000 and of
// 3005 and a 64-bit MAGIC_PARAM_ST with rows 3000 / 3005 in this process, writes dscboot.ini ([trace] attune = 1) next to
// the exe, starts the unit, then a worker thread reads the planted 3000 record and Magic row (never 3005's). Passes when the
// log shows the scan finding them and hits on inv-listed and magic-listed, none on the hidden ones.
// Build (llvm-mingw): x86_64-w64-mingw32-g++ -std=c++17 -static -O2 -Isrc test/attunetrace_live_test.cpp src/attunetrace.cpp src/attunehook.cpp src/attunetrace_model.cpp src/memory.cpp src/games.cpp vendor/minhook/src/*.c vendor/minhook/src/hde/hde64.c -Ivendor/minhook/include -o atl.exe
#include <windows.h>

#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <string>
#include <vector>

#include "attunetrace.h"
#include "log.h"

namespace autoboot {
static std::mutex g_logMutex;
static std::vector<std::string> g_log;
void Log(const char* fmt, ...) {
    char buf[1024];
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(buf, sizeof(buf), fmt, ap);
    va_end(ap);
    std::lock_guard<std::mutex> lock(g_logMutex);
    g_log.push_back(buf);
    std::printf("%s\n", buf);
}
std::wstring SiblingPath(const wchar_t* fileName) {
    wchar_t exe[MAX_PATH];
    GetModuleFileNameW(nullptr, exe, MAX_PATH);
    std::wstring p = exe;
    return p.substr(0, p.find_last_of(L"\\/") + 1) + fileName;
}
}  // namespace autoboot

using namespace autoboot;

static volatile uint32_t g_sink;

int main() {
    // the planted data, in one heap block
    auto* block = static_cast<uint8_t*>(VirtualAlloc(nullptr, 1 << 16, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
    uint8_t* inv = block + 0x100;  // two 28-byte records
    auto Put = [](uint8_t* p, uint32_t v) { std::memcpy(p, &v, 4); };
    uint32_t rec0[7] = {0x40000000u, 3000, 1, 156, 1, 0, 0}, rec1[7] = {0x40000000u, 3005, 1, 65, 1, 0, 0};
    std::memcpy(inv, rec0, 28);
    std::memcpy(inv + 28, rec1, 28);
    uint8_t* param = block + 0x1000;
    std::memcpy(param + 0xC, "MAGIC_PARAM_ST", 15);
    uint32_t ids[10] = {3000, 3005, 3010, 3020, 3030, 3040, 3050, 3060, 3070, 3100};
    size_t dataStart = 0x40 + 0x18 * 10;
    for (int i = 0; i < 10; ++i) {
        Put(param + 0x40 + 0x18 * i, ids[i]);
        uint64_t d = dataStart + 0x40 * i;
        std::memcpy(param + 0x40 + 0x18 * i + 8, &d, 8);
    }
    uint8_t* magic3000 = param + dataStart;

    std::wstring ini = SiblingPath(L"dscboot.ini");
    WritePrivateProfileStringW(L"trace", L"attune", L"1", ini.c_str());
    WritePrivateProfileStringW(L"trace", L"attune_delay_ms", L"100", ini.c_str());
    WritePrivateProfileStringW(L"trace", L"attune_seconds", L"6", ini.c_str());
    WritePrivateProfileStringW(L"trace", L"attune_mode", L"2", ini.c_str());  // the DR path (not the default since p15)

    // the reader starts first, so the unit has to arm a thread that already exists
    HANDLE reader = CreateThread(nullptr, 0, [](LPVOID p) -> DWORD {
        auto* b = static_cast<uint8_t*>(p);
        for (int i = 0; i < 400; ++i) {
            uint32_t v;
            std::memcpy(&v, b + 0x100 + 4, 4);            // record 3000 id
            g_sink = v;
            std::memcpy(&v, b + 0x1000 + 0x40 + 0x18 * 10, 4);  // Magic row 3000 data
            g_sink = v;
            Sleep(20);
        }
        return 0;
    }, block, 0, nullptr);
    attunetrace::Start(GameId::Dsr);
    WaitForSingleObject(reader, INFINITE);
    Sleep(7000);

    int fail = 0;
    auto Has = [&](const char* s) { for (auto& l : g_log) if (l.find(s) != std::string::npos) return true; return false; };
    auto Count = [&](const char* s) { int n = 0; for (auto& l : g_log) if (l.find(s) != std::string::npos) ++n; return n; };
    if (!Has("row 3000 found")) { std::printf("FAIL: Magic row 3000 not found\n"); ++fail; }
    if (!Has("record 3005 at")) { std::printf("FAIL: record 3005 not found\n"); ++fail; }
    if (!Has("hit inv-listed")) { std::printf("FAIL: no inv-listed hit\n"); ++fail; }
    if (!Has("hit magic-listed")) { std::printf("FAIL: no magic-listed hit\n"); ++fail; }
    if (Count("hit inv-hidden") || Count("hit magic-hidden")) { std::printf("FAIL: a hidden slot was hit\n"); ++fail; }
    if (!Has("trace: done")) { std::printf("FAIL: no done line\n"); ++fail; }
    (void)magic3000;
    DeleteFileW(ini.c_str());
    std::printf("attunetrace_live_test: %s\n", fail ? "FAILED" : "passed");
    return fail ? 1 : 0;
}
