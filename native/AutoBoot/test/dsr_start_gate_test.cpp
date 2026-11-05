// Checks launcher_entry.cpp's watch on DSR's start menu constructor (WatchDsrStartTabCreate): on a fake image with a
// stand-in for DLConcreteConstructor<FrpgMenuDlgStartTab> slot 0 (exe+0x66e110, refusing when owner +0x458 is set) in
// its vtable slot (exe+0x13adc90), every call is counted and passed through with its result; a refusal is counted;
// [selftest] dsr_open_gate makes the gate read 0 for that call only and puts it back; another build is left alone.
// Build:
//   x86_64-w64-mingw32-g++ -std=c++17 -O1 -static -I../src -o dsr_start_gate_test.exe dsr_start_gate_test.cpp
#include <cstdio>

#include "../src/launcher_entry.cpp"

namespace autoboot {
void Log(const char* fmt, ...) {
    va_list a;
    va_start(a, fmt);
    printf("  log: ");
    vprintf(fmt, a);
    printf("\n");
    va_end(a);
}
std::wstring SiblingPath(const wchar_t* name) { return name; }
ModuleImage MainModule() { return {}; }
bool SafeRead(const void* a, void* out, size_t n) { memcpy(out, a, n); return true; }
bool ReadPtr(uintptr_t a, uintptr_t& out) { out = *reinterpret_cast<uintptr_t*>(a); return true; }
namespace xinput {
WORD ParseButton(const std::string&) { return 0; }
Pad LastRealPad() { return {}; }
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
    const size_t size = 0x13b0000;
    auto* base = static_cast<uint8_t*>(VirtualAlloc(nullptr, size, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE));
    // The stand-in at exe+0x66e110: out[1] = 0x1234 unless owner[0x458] is set (then 0); returns out.
    static const uint8_t stub[] = {
        0x41, 0x80, 0xB8, 0x58, 0x04, 0x00, 0x00, 0x00,  // cmp byte [r8+0x458], 0
        0x75, 0x0C,                                      // jne refuse
        0x48, 0xC7, 0x42, 0x08, 0x34, 0x12, 0x00, 0x00,  // mov qword [rdx+8], 0x1234
        0x48, 0x89, 0xD0,                                // mov rax, rdx
        0xC3,                                            // ret
        0x48, 0xC7, 0x42, 0x08, 0x00, 0x00, 0x00, 0x00,  // refuse: mov qword [rdx+8], 0
        0x48, 0x89, 0xD0, 0xC3,                          // mov rax, rdx; ret
    };
    memcpy(base + 0x66e110, stub, sizeof(stub));
    auto** slot = reinterpret_cast<void**>(base + 0x13adc90);
    *slot = base + 0x66e110;

    auto b = reinterpret_cast<uintptr_t>(base);
    WatchDsrStartTabCreate(b);
    Check(*slot == reinterpret_cast<void*>(StartTabCreateHook), "the constructor slot now goes through the watch");

    using Fn = void* (*)(void*, void*, void*, void*, uint64_t);
    Fn create = reinterpret_cast<Fn>(*slot);
    uint8_t owner[0x470] = {};
    uintptr_t out[2] = {};

    void* r = create(nullptr, out, owner, nullptr, 0);
    unsigned long calls = 0, refused = 0;
    StartTabCreates(calls, refused);
    Check(r == out && out[1] == 0x1234 && calls == 1 && refused == 0, "gate 0: the dialog is made, counted, result passed back");

    owner[0x458] = 1;
    out[1] = 99;
    create(nullptr, out, owner, nullptr, 0);
    StartTabCreates(calls, refused);
    Check(out[1] == 0 && calls == 2 && refused == 1 && owner[0x458] == 1, "gate 1: no dialog, counted as refused, gate untouched");

    g_openGate = true;  // [selftest] dsr_open_gate = 1 with the self-test on
    create(nullptr, out, owner, nullptr, 0);
    StartTabCreates(calls, refused);
    Check(out[1] == 0x1234 && owner[0x458] == 1 && calls == 3 && refused == 1,
          "dsr_open_gate: the gate reads 0 for that call (dialog made) and is put back right after");
    g_openGate = false;

    // The self-test's switch: nothing without [selftest] dsr_open_gate, then on for the calls after it.
    SetOpenGate(true);
    create(nullptr, out, owner, nullptr, 0);
    Check(out[1] == 0 && !g_openGate.load(), "SetOpenGate without dsr_open_gate in the ini: the gate stays the game's");
    g_openGateWanted = true;
    SetOpenGate(true);
    create(nullptr, out, owner, nullptr, 0);
    Check(out[1] == 0x1234 && owner[0x458] == 1, "SetOpenGate with dsr_open_gate: the next ask gets its dialog, the gate is put back");
    SetOpenGate(false);
    create(nullptr, out, owner, nullptr, 0);
    Check(out[1] == 0, "SetOpenGate(false): the game's gate again");

    // Another build: the slot holds something else, and nothing is touched.
    auto* other = static_cast<uint8_t*>(VirtualAlloc(nullptr, size, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
    auto** otherSlot = reinterpret_cast<void**>(other + 0x13adc90);
    *otherSlot = other + 0x123456;
    WatchDsrStartTabCreate(reinterpret_cast<uintptr_t>(other));
    Check(*otherSlot == other + 0x123456, "another build (slot elsewhere): left alone");

    printf("%s\n", g_fail ? "RESULT FAIL" : "RESULT PASS");
    return g_fail ? 1 : 0;
}
