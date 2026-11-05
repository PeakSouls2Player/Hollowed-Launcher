// End-to-end check of the [trace] attune hook mode (src/attunehook.cpp) without a game: this exe carries three small
// functions whose first bytes are DSR 1.03.1's InventoryFind and two uniform param getters (param index 3 = goods and 5),
// so the unit's AOB scan finds them in the main module; it hooks them in two stages (MinHook), the test calls them and
// checks the log: spell-range ids from the right hook and param index, other ids not logged, the calls still return the
// functions' own results.
// Build (llvm-mingw): x86_64-w64-mingw32-g++ -std=c++17 -static -O1 -Isrc -Ivendor/minhook/include test/attunehook_test.cpp src/attunehook.cpp src/attunetrace.cpp src/attunetrace_model.cpp src/memory.cpp src/games.cpp vendor/minhook/src/buffer.c vendor/minhook/src/hook.c vendor/minhook/src/trampoline.c vendor/minhook/src/hde/hde64.c -o ath.exe
#include <windows.h>

#include <cstdarg>
#include <cstdio>
#include <mutex>
#include <string>
#include <vector>

#include "attunetrace.h"
#include "log.h"

// InventoryFind's real prologue, then: return id + 1 (a stand-in index); restore and return.
asm(R"(
.text
.globl fake_find
fake_find:
  .byte 0x48,0x8B,0xC4,0x48,0x89,0x58,0x08,0x48,0x89,0x68,0x10,0x48,0x89,0x70,0x18,0x48,0x89,0x78,0x20,0x41,0x56
  .byte 0x48,0x83,0xEC,0x30,0x8B,0xB1,0x80,0x01,0x00,0x00,0x41,0x8B,0xE8,0x8B,0x99,0x40,0x01,0x00,0x00,0xFF,0xC6
  .byte 0x44,0x8B,0xF2,0x48,0x8B,0xF9
  lea eax, [rbp+1]
  mov rbx, [rsp+0x40]
  mov rbp, [rsp+0x48]
  mov rsi, [rsp+0x50]
  mov rdi, [rsp+0x58]
  add rsp, 0x30
  pop r14
  ret
.globl fake_getter3
fake_getter3:
  .byte 0x48,0x89,0x5C,0x24,0x08,0x57,0x48,0x83,0xEC,0x20,0x8B,0xDA,0x48,0x8B,0xF9,0x85,0xD2
  .byte 0x0F,0x88
  .long 0
  .byte 0x33,0xD2,0x8D,0x4A,0x03
  lea eax, [rbx+1000]
  mov rbx, [rsp+0x30]
  add rsp, 0x20
  pop rdi
  ret
.globl fake_getter5
fake_getter5:
  .byte 0x48,0x89,0x5C,0x24,0x08,0x57,0x48,0x83,0xEC,0x20,0x8B,0xDA,0x48,0x8B,0xF9,0x85,0xD2
  .byte 0x0F,0x88
  .long 0
  .byte 0x33,0xD2,0x8D,0x4A,0x05
  lea eax, [rbx+5000]
  mov rbx, [rsp+0x30]
  add rsp, 0x20
  pop rdi
  ret
)");
extern "C" int fake_find(void*, uint32_t, uint32_t);
extern "C" int fake_getter3(void*, uint32_t);
extern "C" int fake_getter5(void*, uint32_t);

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

int main() {
    std::wstring ini = SiblingPath(L"dscboot.ini");
    WritePrivateProfileStringW(L"trace", L"attune", L"1", ini.c_str());
    WritePrivateProfileStringW(L"trace", L"attune_delay_ms", L"100", ini.c_str());
    WritePrivateProfileStringW(L"trace", L"attune_getters", L"1", ini.c_str());
    WritePrivateProfileStringW(L"trace", L"attune_getters_delay_ms", L"1500", ini.c_str());
    WritePrivateProfileStringW(L"trace", L"attune_seconds", L"4", ini.c_str());
    WritePrivateProfileStringW(L"trace", L"attune_summary_ms", L"1000", ini.c_str());
    attunetrace::Start(GameId::Dsr);
    int fail = 0;
    char inv[0x200] = {};
    for (int round = 0; round < 30; ++round) {
        int a = fake_find(inv, 0x40000000u, 3005), b = fake_find(inv, 0x40000000u, 3000), c = fake_find(inv, 0x10000000u, 3000);
        int g = fake_getter3(inv, 3005), h = fake_getter5(inv, 3000), i = fake_getter3(inv, 200);
        if (a != 3006 || b != 3001 || c != 3001 || g != 4005 || h != 8000 || i != 1200) { std::printf("FAIL: results changed\n"); ++fail; break; }
        Sleep(100);
    }
    Sleep(2500);
    auto Has = [&](const char* s) { std::lock_guard<std::mutex> l(g_logMutex); for (auto& x : g_log) if (x.find(s) != std::string::npos) return true; return false; };
    for (const char* s : {"InventoryFind 1 match(es), uniform param getters 2", "stage 1 in place", "find goods 3005 -> 3006",
                          "find goods 3000 -> 3001", "getter param 3 id 3005", "stage 2 in place (1 hooked)", "getter param 5 id 3000",
                          "trace: done"})
        if (!Has(s)) { std::printf("FAIL: no '%s'\n", s); ++fail; }
    if (Has("id 200 ")) { std::printf("FAIL: id 200 logged\n"); ++fail; }
    DeleteFileW(ini.c_str());
    std::printf("attunehook_test: %s\n", fail ? "FAILED" : "passed");
    return fail ? 1 : 0;
}
