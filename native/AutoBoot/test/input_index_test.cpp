// Checks input.cpp's pad filter across pad indexes: the fake buttons reach pad 0 (connected or not, as before) and any
// other index where a pad is really connected; an index with no pad is left alone; the overlay's block covers every
// connected pad; LastRealPad follows a pad at another index while pad 0 is not connected; the per-index counts add up.
// And JumpChain names where a jmp at a function's start leads. No hooks are made.
// Build:
//   x86_64-w64-mingw32-g++ -std=c++17 -O1 -static -I../vendor/minhook/include -o input_index_test.exe input_index_test.cpp -lpsapi
#include <cstdio>

#include "../src/input.cpp"

MH_STATUS WINAPI MH_Initialize() { return MH_OK; }
MH_STATUS WINAPI MH_CreateHook(LPVOID, LPVOID, LPVOID*) { return MH_ERROR_NOT_EXECUTABLE; }
MH_STATUS WINAPI MH_EnableHook(LPVOID) { return MH_ERROR_NOT_EXECUTABLE; }
MH_STATUS WINAPI MH_DisableHook(LPVOID) { return MH_ERROR_NOT_EXECUTABLE; }
const char* WINAPI MH_StatusToString(MH_STATUS) { return "stub"; }
namespace autoboot {
void Log(const char*, ...) {}
namespace embed {
HWND RealForegroundWindow() { return nullptr; }
bool FocusInGame() { return false; }
}  // namespace embed
}  // namespace autoboot

using namespace autoboot::xinput;

static int g_fail = 0;
static void Check(bool ok, const char* what) {
    printf("%s: %s\n", ok ? "PASS" : "FAIL", what);
    if (!ok) g_fail++;
}

// The real pads: which indexes have one, and what it holds.
static bool g_connected[4];
static WORD g_held[4];
static DWORD WINAPI Real(DWORD i, State* s) {
    memset(s, 0, sizeof(*s));
    if (i > 3 || !g_connected[i]) return ERROR_DEVICE_NOT_CONNECTED;
    s->dwPacketNumber = 100;
    s->Gamepad.wButtons = g_held[i];
    return ERROR_SUCCESS;
}

static WORD Read(DWORD i, DWORD* result = nullptr) {
    State s{};
    DWORD r = Filter(Real, i, &s);
    if (result) *result = r;
    return s.Gamepad.wButtons;
}

int main() {
    DWORD r = 0;
    // No pad anywhere: pad 0 presented with the press, the others stay not connected.
    SetFakeButtons(0x0010);
    Check(Read(0, &r) == 0x0010 && r == ERROR_SUCCESS, "no pad: pad 0 reads START (presented)");
    Check(Read(1, &r) == 0 && r == ERROR_DEVICE_NOT_CONNECTED, "no pad: pad 1 stays not connected, nothing added");

    // The real pad at index 1 (pad 0 empty): the press reaches it too.
    g_connected[1] = true;
    Check(Read(1, &r) == 0x0010 && r == ERROR_SUCCESS, "pad at 1: pad 1 reads START too");
    Check(Read(0) == 0x0010, "pad at 1: pad 0 still reads START");
    Check(!RealButtonsSeen(), "fake buttons alone are not the player taking over");
    SetFakeButtons(0);

    // The player holds A on pad 1: LastRealPad follows pad 1 while pad 0 has none. A alone is not the player taking
    // over (1786c61: A, START and GUIDE are what the boot presses or the launch press left down); X is.
    g_held[1] = 0x1000;
    Read(0);
    Read(1);
    Pad p = LastRealPad();
    Check(p.connected && p.buttons == 0x1000, "pad at 1, pad 0 empty: LastRealPad is pad 1's A");
    Check(!RealButtonsSeen(), "a real A on pad 1 is not the player taking over");
    g_held[1] = 0x4000;
    Read(0);
    Read(1);
    Check(RealButtonsSeen(), "a real X on pad 1 counts as the player");
    Check(PadActiveTick() != 0 && GetTickCount() - PadActiveTick() < 1000, "a real pad press marks the pad in use (PadActiveTick)");
    g_held[1] = 0x1000;

    // Overlay open: every connected pad reads idle.
    SetBlockGame(true);
    Check(Read(1, &r) == 0 && r == ERROR_SUCCESS, "blocked: pad 1 reads connected and idle");
    Check(Read(0, &r) == 0 && r == ERROR_SUCCESS, "blocked: pad 0 reads connected and idle");
    SetBlockGame(false);

    // A pad at 0 as well: LastRealPad stays on pad 0.
    g_connected[0] = true;
    g_held[0] = 0x2000;
    Read(1);
    Read(0);
    Read(1);
    p = LastRealPad();
    Check(p.connected && p.buttons == 0x2000, "pads at 0 and 1: LastRealPad is pad 0's B");
    Check(Read(2, &r) == 0 && r == ERROR_DEVICE_NOT_CONNECTED, "pad 2 (none) left alone");
    Check(Read(7, &r) == 0 && r == ERROR_DEVICE_NOT_CONNECTED, "an index past 3 left alone");

    // Counts since a point.
    IndexCounts before;
    IndexStats(before);
    SetFakeButtons(0x0010);
    Read(0); Read(0); Read(1); Read(3);
    SetFakeButtons(0);
    Read(0);
    std::string s = IndexStatsSince(before);
    printf("  %s\n", s.c_str());
    Check(s == "pad 0: 3 read(s), 3 found a pad, 2 with the press; pad 1: 1 read(s), 1 found a pad, 1 with the press; "
               "pad 3: 1 read(s), 0 found a pad, 0 with the press",
          "per-index counts since a point");

    // Pad 0's packet number with no real pad (the call below says not connected): presented neutral, then START, then
    // neutral again. Each change gets a new, higher number; repeated reads of the same state keep it.
    g_connected[0] = g_connected[1] = false;
    g_held[0] = g_held[1] = 0;
    SetPresent(true);
    State s0{}, s1{}, s2{}, s3{}, s4{};
    Filter(Real, 0, &s0);
    Filter(Real, 0, &s1);
    SetFakeButtons(0x0010);
    Filter(Real, 0, &s2);
    Filter(Real, 0, &s3);
    SetFakeButtons(0);
    Filter(Real, 0, &s4);
    printf("  packets %lu %lu %lu %lu %lu\n", s0.dwPacketNumber, s1.dwPacketNumber, s2.dwPacketNumber, s3.dwPacketNumber, s4.dwPacketNumber);
    Check(s0.dwPacketNumber != 0 && s1.dwPacketNumber == s0.dwPacketNumber, "no pad, neutral twice: one non-zero packet number");
    Check(s2.Gamepad.wButtons == 0x0010 && s2.dwPacketNumber > s1.dwPacketNumber && s3.dwPacketNumber == s2.dwPacketNumber,
          "no pad, START: a higher packet number, kept while held");
    Check(s4.Gamepad.wButtons == 0 && s4.dwPacketNumber > s3.dwPacketNumber, "no pad, released: higher again");
    Check(LastPacket() == s4.dwPacketNumber, "LastPacket is what the game last got");
    // A real pad at 0 whose own packet moves: ours moves too, and never goes back.
    g_connected[0] = true;
    State s5{};
    Filter(Real, 0, &s5);
    Check(s5.dwPacketNumber > s4.dwPacketNumber, "real pad appears: the packet number still goes up");
    SetPresent(false);

    // JumpChain: e9 to a buffer, then nothing.
    BYTE* code = static_cast<BYTE*>(VirtualAlloc(nullptr, 0x2000, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE));
    code[0] = 0xE9;
    *reinterpret_cast<INT32*>(code + 1) = 0x1000 - 5;
    code[0x1000] = 0x90;
    std::string chain = JumpChain(code);
    printf("  %s\n", chain.c_str());
    char want[64];
    snprintf(want, sizeof(want), " -> %p (private memory from %p)", static_cast<void*>(code + 0x1000), static_cast<void*>(code));
    Check(chain == want, "JumpChain follows e9 into private memory and names its allocation");
    // ff 25: through a pointer, into this exe.
    code[0x1000] = 0xFF;
    code[0x1001] = 0x25;
    *reinterpret_cast<INT32*>(code + 0x1002) = 0x100 - 6;
    *reinterpret_cast<void**>(code + 0x1100) = reinterpret_cast<void*>(&main);
    chain = JumpChain(code);
    printf("  %s\n", chain.c_str());
    Check(chain.find("input_index_test.exe") != std::string::npos, "JumpChain follows ff 25 into a module and names it");
    Check(JumpChain(&code[0x1100 + 8]).empty(), "no jmp: empty chain");

    printf("%s\n", g_fail ? "RESULT FAIL" : "RESULT PASS");
    return g_fail ? 1 : 0;
}
