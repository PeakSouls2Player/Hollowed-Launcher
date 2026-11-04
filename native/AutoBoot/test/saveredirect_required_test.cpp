// Checks saveredirect.cpp's fail-closed key: with [save] required = 1 (dscboot-local.ini or dscboot.ini) and no
// [save] redirect, Install refuses, so dllmain closes the game before the title screen reads the real save. Without
// required it stays off as before. No hooks are made on these paths. Build (from native/AutoBoot):
//   x86_64-w64-mingw32-g++ -std=c++17 -static -Isrc -Ivendor/minhook/include -o saveredirect_required_test.exe
//     test/saveredirect_required_test.cpp vendor/minhook/src/*.c vendor/minhook/src/hde/hde64.c
#include <windows.h>

#include <cstdio>
#include <string>

#include "../src/saveredirect.cpp"

static std::wstring g_dir;

namespace autoboot {
void Log(const char* fmt, ...) {
    va_list a;
    va_start(a, fmt);
    vprintf(fmt, a);
    va_end(a);
    printf("\n");
}
std::wstring SiblingPath(const wchar_t* name) { return g_dir + L"\\" + name; }
}  // namespace autoboot

static int g_fail = 0;
static void Check(bool ok, const char* what) {
    printf("%s: %s\n", ok ? "PASS" : "FAIL", what);
    if (!ok) g_fail++;
}

static void Write(const wchar_t* name, const char* text) {
    std::wstring path = g_dir + L"\\" + name;
    if (!text) { DeleteFileW(path.c_str()); return; }
    FILE* f = _wfopen(path.c_str(), L"wb");
    fputs(text, f);
    fclose(f);
}

int main() {
    wchar_t tmp[MAX_PATH];
    GetTempPathW(MAX_PATH, tmp);
    g_dir = std::wstring(tmp) + L"dsc-saveredirect-required-test";
    CreateDirectoryW(g_dir.c_str(), nullptr);
    using autoboot::GameId;

    Write(L"dscboot.ini", "[autoboot]\r\nenabled = 1\r\n");
    Write(L"dscboot-local.ini", nullptr);
    Check(autoboot::saveredirect::Install(GameId::Ds2) && !autoboot::saveredirect::Active(),
          "no [save] keys: the redirect stays off and the boot goes on");

    Write(L"dscboot-local.ini", "[save]\r\nrequired = 1\r\n");
    Check(!autoboot::saveredirect::Install(GameId::Ds2), "required = 1 in dscboot-local.ini, no redirect: refused (DS2)");
    Check(!autoboot::saveredirect::Install(GameId::Dsr), "the same for DSR");
    Check(!autoboot::saveredirect::Install(GameId::Ds3), "the same for DS3");

    Write(L"dscboot-local.ini", nullptr);
    Write(L"dscboot.ini", "[autoboot]\r\nenabled = 1\r\n[save]\r\nrequired = 1\r\n");
    Check(!autoboot::saveredirect::Install(GameId::Ds2), "required = 1 in dscboot.ini, no redirect: refused");

    Write(L"dscboot.ini", nullptr);
    RemoveDirectoryW(g_dir.c_str());
    printf("%s\n", g_fail ? "RESULT FAIL" : "RESULT PASS");
    return g_fail ? 1 : 0;
}
