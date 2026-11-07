// End-to-end check of [trace] attune_early (src/attunehook.cpp RunEarly) without a game: this exe carries functions with
// DSR 1.03.1's accessor prologues for Magic (param 14) and EquipParamGoods (param 3): row by index, row count, by-id2.
// StartEarly hooks them (MinHook); the test calls them and checks the log: each kind and param, the ids, a whole-table
// walk's max index in the caller summary, return values unchanged.
// Build (llvm-mingw): x86_64-w64-mingw32-g++ -std=c++17 -static -O1 -masm=intel -Isrc -Ivendor/minhook/include test/attunehook_early_test.cpp src/attunehook.cpp src/attunetrace.cpp src/attunetrace_model.cpp src/memory.cpp src/games.cpp vendor/minhook/src/buffer.c vendor/minhook/src/hook.c vendor/minhook/src/trampoline.c vendor/minhook/src/hde/hde64.c -o athe.exe
#include <windows.h>

#include <cstdarg>
#include <cstdio>
#include <mutex>
#include <string>
#include <vector>

#include "attunetrace.h"
#include "log.h"

asm(R"(
.text
helper_null:
  xor eax, eax
  ret
# ByIndex(out, index), param 14: out->id = 3000 + 5 * index
.globl fake_byindex14
fake_byindex14:
  .byte 0x48,0x89,0x5C,0x24,0x08,0x48,0x89,0x74,0x24,0x10,0x57,0x48,0x83,0xEC,0x20,0x8B,0xF2,0x48,0x8B,0xD9,0x33,0xFF,0x33,0xD2
  .byte 0x8D,0x4F,0x0E
  imul eax, esi, 5
  add eax, 3000
  mov [rbx], eax
  mov rbx, [rsp+0x30]
  mov rsi, [rsp+0x38]
  add rsp, 0x20
  pop rdi
  ret
# Count(), param 3: 7
.globl fake_count3
fake_count3:
  .byte 0x48,0x83,0xEC,0x28,0x33,0xD2,0x8D,0x4A,0x03,0xE8
  .long helper_null - (. + 4)
  .byte 0x48,0x85,0xC0,0x74,0x0D,0x48,0x8B,0x40,0x38,0x0F
  .byte 0xB7,0x40,0x0A
  add rsp, 0x28
  ret
  mov eax, 7
  add rsp, 0x28
  ret
# ById2(id), param 14: returns id + 1
.globl fake_byid2_14
fake_byid2_14:
  .byte 0x40,0x53,0x48,0x83,0xEC,0x20,0x33,0xD2,0x8B,0xD9,0x8D,0x4A,0x0E,0xE8
  .long helper_null - (. + 4)
  lea eax, [rbx+1]
  add rsp, 0x20
  pop rbx
  ret
)");
extern "C" void fake_byindex14(void*, uint32_t);
extern "C" int fake_count3();
extern "C" int fake_byid2_14(uint32_t);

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
    WritePrivateProfileStringW(L"trace", L"attune_early", L"1", ini.c_str());
    WritePrivateProfileStringW(L"trace", L"attune_accessors_at_world", L"1", ini.c_str());
    WritePrivateProfileStringW(L"trace", L"attune_seconds", L"3", ini.c_str());
    WritePrivateProfileStringW(L"trace", L"attune_summary_ms", L"250", ini.c_str());
    attunetrace::StartEarly(GameId::Dsr);  // must only say it waits
    attunetrace::Start(GameId::Dsr);       // the world: the accessors now
    Sleep(1500);  // the scan and hooks (the pattern search retries until found)
    int fail = 0;
    struct { int id; void* row; } out{};
    for (uint32_t i = 0; i < 5; ++i) {
        fake_byindex14(&out, i);
        if (out.id != static_cast<int>(3000 + 5 * i)) { std::printf("FAIL: by-index result %d\n", out.id); ++fail; }
    }
    if (fake_count3() != 7) { std::printf("FAIL: count result\n"); ++fail; }
    if (fake_byid2_14(3005) != 3006 || fake_byid2_14(200) != 201) { std::printf("FAIL: by-id2 result\n"); ++fail; }
    Sleep(4000);
    auto Has = [&](const char* s) { std::lock_guard<std::mutex> l(g_logMutex); for (auto& x : g_log) if (x.find(s) != std::string::npos) return true; return false; };
    for (const char* s : {"accessor hooks wait for the world", "accessor hooks now, at the world", "early: 3 accessor(s)", "early: 3 accessor hook(s) in place", "acc by-index param 14", "id 3005",
                          "acc count param 3", "acc by-id2 param 14", "max index 4"})
        if (!Has(s)) { std::printf("FAIL: no '%s'\n", s); ++fail; }
    DeleteFileW(ini.c_str());
    std::printf("attunehook_atworld_test: %s\n", fail ? "FAILED" : "passed");
    return fail ? 1 : 0;
}
