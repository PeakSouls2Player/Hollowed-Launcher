// Checks launcher_entry.cpp's DS2 field reader (FieldTick) on a mock FeSceneInGameMenu with the game's layout:
// [scene + 0x18] = context, [context + 0x7270 + 8*i] = child group i, child + 0x1E = its active byte. Build:
//   x86_64-w64-mingw32-g++ -std=c++17 -O1 -static -I../src -o field_test.exe launcher_entry_field_test.cpp
#include <cstdarg>
#include <cstdio>

#include "../src/launcher_entry.cpp"

static std::string g_log;

namespace autoboot {
void Log(const char* fmt, ...) {
    char line[512];
    va_list a;
    va_start(a, fmt);
    vsnprintf(line, sizeof(line), fmt, a);
    va_end(a);
    g_log += line;
    g_log += "\n";
}
std::wstring SiblingPath(const wchar_t* name) { return name; }
ModuleImage MainModule() { return {}; }
bool SafeRead(const void* a, void* out, size_t n) { memcpy(out, a, n); return true; }
bool ReadPtr(uintptr_t a, uintptr_t& out) { out = *reinterpret_cast<uintptr_t*>(a); return true; }
namespace xinput { WORD ParseButton(const std::string&) { return 0; } }
}  // namespace autoboot

using namespace autoboot::entry;

static int g_fail = 0;
static void Check(bool ok, const char* what) {
    printf("%s: %s\n", ok ? "PASS" : "FAIL", what);
    if (!ok) g_fail++;
}

int main() {
    // The mock scene, context and 27 child groups.
    static uint8_t scene[0x100], ctx[0x7400], children[27][0x40];
    *reinterpret_cast<uintptr_t*>(scene + 0x18) = reinterpret_cast<uintptr_t>(ctx);
    for (int i = 0; i < 27; i++) *reinterpret_cast<uintptr_t*>(ctx + 0x7270 + 8 * i) = reinterpret_cast<uintptr_t>(children[i]);

    g_ready = true;
    g_game = autoboot::GameId::Ds2;
    g_config.probe = true;
    auto* w = new Watched;
    w->name = kDs2Scene;
    w->slots = 13;
    w->lastThis = new std::atomic<uintptr_t>[13];
    for (int i = 0; i < 13; i++) w->lastThis[i] = 0;
    g_watched.push_back(w);

    FieldTick();
    Check(g_log.find("not read: no scene object yet") != std::string::npos, "no scene object yet: the reason is logged");
    g_log.clear();
    FieldTick();
    Check(g_log.empty(), "the same reason is not logged twice");

    w->lastThis[4] = reinterpret_cast<uintptr_t>(scene);
    children[0][0x1E] = 1;
    children[5][0x1E] = 1;
    FieldTick();
    Check(g_fieldBits.load() == 0x21, "groups 0 and 5 active: bits 0x21");
    Check(g_log.find("probe ds2 groups 0x0000021") != std::string::npos, "the change is logged");

    // The start menu opens: group 3 comes on; with ds2_field = mask:0x8 the signal says open, then closed again.
    g_fieldMask = 0x8;
    children[3][0x1E] = 1;
    FieldTick();
    Check(MenuOpen(GetTickCount64()), "group 3 on with mask 0x8: start menu open");
    children[3][0x1E] = 0;
    FieldTick();
    Check(!MenuOpen(GetTickCount64()), "group 3 off: start menu closed");
    Check(HasSignal(), "a field signal counts as the game's start menu signal");

    *reinterpret_cast<uintptr_t*>(scene + 0x18) = 0;
    g_log.clear();
    FieldTick();
    Check(g_log.find("scene + 0x18 is null") != std::string::npos, "a null context is logged, not read");

    printf("%s\n", g_fail ? "RESULT FAIL" : "RESULT PASS");
    return g_fail ? 1 : 0;
}
