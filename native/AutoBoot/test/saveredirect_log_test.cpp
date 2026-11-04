// Checks saveredirect.cpp's log of .sl2 files that are NOT the redirected save ("saveredirect: open (not redirected):
// <path> access=<r|w> (<api>)"), which a watchdog uses to stop a game at the first save open that would reach a real file:
// only .sl2 paths, once per path and access, never for the redirected save. No hooks are made (Rewrite is called directly).
// Build (from native/AutoBoot):
//   x86_64-w64-mingw32-g++ -std=c++17 -static -Isrc -Ivendor/minhook/include -o saveredirect_log_test.exe
//     test/saveredirect_log_test.cpp vendor/minhook/src/*.c vendor/minhook/src/hde/hde64.c
#include <windows.h>

#include <cstdarg>
#include <cstdio>
#include <string>

#include "../src/saveredirect.cpp"

static std::string g_log;

namespace autoboot {
void Log(const char* fmt, ...) {
    char line[1024];
    va_list a;
    va_start(a, fmt);
    vsnprintf(line, sizeof(line), fmt, a);
    va_end(a);
    g_log += line;
    g_log += "\n";
}
std::wstring SiblingPath(const wchar_t* name) { return name; }
}  // namespace autoboot

using namespace autoboot::saveredirect;

static int g_fail = 0;
static void Check(bool ok, const char* what) {
    printf("%s: %s\n", ok ? "PASS" : "FAIL", what);
    if (!ok) g_fail++;
}

static int Count(const char* needle) {
    int n = 0;
    for (size_t at = g_log.find(needle); at != std::string::npos; at = g_log.find(needle, at + 1)) n++;
    return n;
}

int main() {
    g_target = L"C:\\kit\\copy.sl2";
    g_match = L"bonfirecollection.sl2";
    g_active = true;

    // The redirected save: rewritten, never "not redirected".
    std::wstring r = Rewrite(L"C:\\Users\\x\\AppData\\Roaming\\DarkSoulsIII\\1\\BonfireCollection.sl2", "CreateFileW", 'w');
    Check(r == L"C:\\kit\\copy.sl2", "the redirected save is rewritten");
    Check(Count("not redirected") == 0, "and is not logged as not redirected");

    // Another .sl2: logged once per path and access.
    const wchar_t* other = L"C:\\Users\\x\\AppData\\Roaming\\DarkSoulsIII\\1\\DS30000.sl2";
    Check(Rewrite(other, "CreateFileW", 'r').empty(), "another .sl2 is left as it is");
    Check(Count("saveredirect: open (not redirected): C:\\Users\\x\\AppData\\Roaming\\DarkSoulsIII\\1\\DS30000.sl2 access=r (CreateFileW)") == 1,
          "it is logged with its path, access and api");
    Rewrite(other, "CreateFileW", 'r');
    Rewrite(other, "GetFileAttributesW", 'r');
    Check(Count("DS30000.sl2 access=r") == 1, "the same path and access again: not logged again");
    Rewrite(other, "CreateFileW", 'w');
    Check(Count("DS30000.sl2 access=w") == 1, "the same path for writing: logged once more");
    Rewrite(L"D:\\saves\\DRAKS0005.SL2", "DeleteFileW", 'w');
    Check(Count("DRAKS0005.SL2 access=w (DeleteFileW)") == 1, "the suffix in capitals counts too");

    // Not a save: nothing.
    size_t before = g_log.size();
    Rewrite(L"C:\\game\\data\\regulation.bin", "CreateFileW", 'r');
    Rewrite(L"C:\\game\\DS30000.sl2.bak", "CreateFileW", 'r');
    Rewrite(L"C:\\game\\sl2", "CreateFileW", 'r');
    Check(g_log.size() == before, "other files (and .sl2.bak, which is not a .sl2) are not logged");

    // Access from CreateFile's desired access.
    Check(AccessOf(GENERIC_READ) == 'r' && AccessOf(FILE_READ_ATTRIBUTES) == 'r', "read access reads as r");
    Check(AccessOf(GENERIC_WRITE) == 'w' && AccessOf(GENERIC_READ | GENERIC_WRITE) == 'w' && AccessOf(DELETE) == 'w' &&
              AccessOf(FILE_APPEND_DATA) == 'w',
          "write, delete and append read as w");

    // Off: nothing is rewritten or logged.
    g_active = false;
    before = g_log.size();
    Check(Rewrite(other, "CreateFileW", 'w').empty() && g_log.size() == before, "with the redirect off nothing is logged");

    printf("%s\n", g_fail ? "RESULT FAIL" : "RESULT PASS");
    return g_fail ? 1 : 0;
}
