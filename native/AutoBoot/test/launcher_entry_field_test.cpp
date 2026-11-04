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
WORD g_pad = 0;  // the pad's buttons as dscboot's hooks see them
namespace xinput {
WORD ParseButton(const std::string&) { return 0; }
Pad LastRealPad() { Pad p; p.connected = true; p.buttons = g_pad; return p; }
WORD FakeButtons() { return 0; }
}  // namespace xinput
namespace keyboard { bool GameHasFocus() { return false; } }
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

    // ds2_field = ctx: open while +0x1C is 0 and +0x20 is set (the DS2 slot of 2026-11-04).
    g_fieldMask = 0;
    g_fieldCtx = true;
    children[0][0x1E] = children[5][0x1E] = 0;
    auto setCtx = [&](uint32_t flag, uint32_t size) {
        *reinterpret_cast<uint32_t*>(ctx + 0x1C) = flag;
        *reinterpret_cast<uint32_t*>(ctx + 0x20) = size;
        FieldTick();
    };
    auto open = [] { return MenuOpen(GetTickCount64()); };
    setCtx(0x1000, 0);
    Check(!open(), "ctx at boot (+0x1C 0x1000): closed");
    setCtx(0, 0x44A04000);
    Check(open(), "ctx +0x1C 0, +0x20 1282.0: open");
    autoboot::g_pad = 0x2000;  // B: the game's close input
    Check(!open(), "B while open: the signal goes off at once");
    autoboot::g_pad = 0;
    FieldTick();
    Check(!open(), "the field still reads open after the B: the signal stays off");
    autoboot::g_pad = 0x0040;  // L3 now is the game's: the overlay acts on it only with the signal on
    Check(!open(), "L3 after the B: still off");
    autoboot::g_pad = 0;
    setCtx(0x20000, 0);
    Check(!open(), "ctx +0x1C 0x20000: closed");
    setCtx(0, 0x44A04000);
    Check(open(), "a fresh open after the close: on again");
    SetLauncherShown(true);
    Check(!open(), "the launcher is up: off");
    setCtx(0x20000, 0);
    setCtx(0, 0x44A04000);
    Check(!open(), "closed and open again under the launcher: still off");
    SetLauncherShown(false);
    FieldTick();
    Check(!open(), "the launcher gone, the field still reads open: off until it reads closed");
    setCtx(0x20000, 0);
    setCtx(0, 0x44A04000);
    Check(open(), "closed, then a fresh open after the launcher: on");
    // The real close passes through +0x1C 0x200 with the size still set, then 0 again (DS2 slot 00:32).
    autoboot::g_pad = 0x2000;
    Check(!open(), "B: off");
    autoboot::g_pad = 0;
    setCtx(0x200, 0x44A04000);
    Check(!open() && MenuReadsOpen(), "mid-close (+0x1C 0x200, size set): off, the menu still up");
    setCtx(0, 0x44A04000);
    Check(!open(), "back to 0 mid-close: the latch holds, still off");
    setCtx(0x20000, 0);
    Check(!open() && !MenuReadsOpen(), "the close lands (size 0): closed");
    setCtx(0, 0x44A04000);
    Check(open(), "a fresh open after that: on");
    autoboot::g_pad = 0x0010;  // START closes it too
    Check(!open(), "START while open: off at once");
    autoboot::g_pad = 0;
    g_fieldCtx = false;

    // The input latch (ds2_latch = 1) over the group mask: a group that is on in the world does not open it by itself.
    g_config.latch = true;
    g_fieldMask = 0x8;
    children[3][0x1E] = 1;
    FieldTick();
    ULONGLONG t0 = GetTickCount64();
    Check(!MenuOpen(t0), "latch: the signal on with no START: closed");
    autoboot::g_pad = 0x0010;
    Check(MenuOpen(t0 + 10), "latch: START while the signal is on: open");
    autoboot::g_pad = 0;
    Check(MenuOpen(t0 + 20), "latch: START released: still open");
    autoboot::g_pad = 0x0010;
    Check(!MenuOpen(t0 + 30), "latch: the next START: closed");
    autoboot::g_pad = 0;
    MenuOpen(t0 + 40);
    children[3][0x1E] = 0;
    FieldTick();
    autoboot::g_pad = 0x0010;
    Check(!MenuOpen(t0 + 50), "latch: START with the signal off: armed, still closed");
    autoboot::g_pad = 0;
    children[3][0x1E] = 1;
    FieldTick();
    Check(MenuOpen(t0 + 600), "latch: the signal follows within 3 s: open");
    children[3][0x1E] = 0;
    FieldTick();
    Check(!MenuOpen(t0 + 700), "latch: the signal closes: closed");
    children[3][0x1E] = 1;
    FieldTick();
    Check(!MenuOpen(t0 + 800), "latch: the signal back on with no new START: closed");
    autoboot::g_pad = 0x0010;
    MenuOpen(t0 + 900);
    autoboot::g_pad = 0;
    children[3][0x1E] = 0;
    FieldTick();
    MenuOpen(t0 + 1000);
    children[3][0x1E] = 1;
    FieldTick();
    Check(!MenuOpen(t0 + 5000), "latch: an armed START expires after 3 s");
    g_config.latch = false;
    g_fieldMask = 0;
    children[3][0x1E] = 0;

    *reinterpret_cast<uintptr_t*>(scene + 0x18) = 0;
    g_log.clear();
    FieldTick();
    Check(g_log.find("scene + 0x18 is null") != std::string::npos, "a null context is logged, not read");

    printf("%s\n", g_fail ? "RESULT FAIL" : "RESULT PASS");
    return g_fail ? 1 : 0;
}
