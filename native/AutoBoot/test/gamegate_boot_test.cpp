// Checks gamegate.cpp's boot keyboard (SetBootKeys / SetBootKey): while the boot runs, a game's DirectInput keyboard
// read that fails for want of the foreground (DS2: DISCL_FOREGROUND, the device dropped on any error) succeeds and sees
// the boot's key; Acquire succeeds too. Nothing changes outside the boot or for non-keyboard reads. No hooks are made.
// Build:
//   x86_64-w64-mingw32-g++ -std=c++17 -O1 -static -I../vendor/minhook/include -o gamegate_boot_test.exe gamegate_boot_test.cpp
#include <cstdio>

#include "../src/gamegate.cpp"

// gamegate.cpp's hooks are never installed here.
MH_STATUS WINAPI MH_Initialize() { return MH_OK; }
MH_STATUS WINAPI MH_CreateHook(LPVOID, LPVOID, LPVOID*) { return MH_ERROR_NOT_EXECUTABLE; }
MH_STATUS WINAPI MH_EnableHook(LPVOID) { return MH_ERROR_NOT_EXECUTABLE; }

// input.cpp's fake pad, as the joystick reads see it.
static WORD g_testFake = 0;
static bool g_testBlocked = false;
namespace autoboot::xinput {
WORD FakeButtons() { return g_testFake; }
bool GameBlocked() { return g_testBlocked; }
}  // namespace autoboot::xinput

using namespace autoboot::gamegate;

static int g_fail = 0;
static void Check(bool ok, const char* what) {
    printf("%s: %s\n", ok ? "PASS" : "FAIL", what);
    if (!ok) g_fail++;
}

static HRESULT g_next = S_OK;
static HRESULT STDMETHODCALLTYPE Original(void*, DWORD size, void* data) {
    if (SUCCEEDED(g_next)) memset(data, 0, size);
    return g_next;
}
static HRESULT STDMETHODCALLTYPE OriginalAcquire(void*) { return g_next; }

int main() {
    const HRESULT notAcquired = static_cast<HRESULT>(0x8007000C);  // DIERR_NOTACQUIRED
    BYTE keys[256];
    const BYTE dikReturn = 0x1C;

    g_next = notAcquired;
    Check(FilterState(Original, nullptr, sizeof(keys), keys) == notAcquired, "no boot: a failed read stays failed");
    Check(FilterAcquire(OriginalAcquire, nullptr) == notAcquired, "no boot: a failed Acquire stays failed");

    SetBootKeys(true);
    memset(keys, 0xEE, sizeof(keys));
    Check(FilterState(Original, nullptr, sizeof(keys), keys) == S_OK && keys[dikReturn] == 0 && keys[0x39] == 0,
          "boot, no key: a failed keyboard read succeeds with nothing held");
    Check(FilterAcquire(OriginalAcquire, nullptr) == S_OK, "boot: a failed Acquire succeeds");

    SetBootKey(VK_RETURN);
    Check(FilterState(Original, nullptr, sizeof(keys), keys) == S_OK && keys[dikReturn] == 0x80,
          "boot, RETURN held: the read sees DIK_RETURN");
    g_next = S_OK;
    Check(FilterState(Original, nullptr, sizeof(keys), keys) == S_OK && keys[dikReturn] == 0x80,
          "boot, RETURN held, in front: the real read carries it too");

    SetBootKey(VK_UP);
    FilterState(Original, nullptr, sizeof(keys), keys);
    Check(keys[0xC8] == 0x80, "boot, UP held: the extended DIK_UP (0xC8)");

    BYTE mouse[16] = {};
    g_next = notAcquired;
    Check(FilterState(Original, nullptr, sizeof(mouse), mouse) == notAcquired, "boot: a mouse read (16 bytes) is left alone");

    SetBootKey(0);
    FilterState(Original, nullptr, sizeof(keys), keys);
    Check(keys[dikReturn] == 0 && keys[0xC8] == 0, "boot, key released: nothing held");

    SetClosed(true);
    SetBootKey(VK_RETURN);
    Check(FilterState(Original, nullptr, sizeof(keys), keys) == notAcquired, "the gate closed (overlay open): no boot key");
    SetClosed(false);

    unsigned long reads = 0, failed = 0, keyed = 0;
    BootStats(reads, failed, keyed);
    Check(reads == 5 && failed == 3 && keyed == 3, "the boot's read counts (5 keyboard reads, 3 failed, 3 with the key)");

    SetBootKeys(false);
    FilterState(Original, nullptr, sizeof(keys), keys);
    Check(FilterState(Original, nullptr, sizeof(keys), keys) == notAcquired, "the boot over: failed reads stay failed");

    // DirectInput joysticks (DIJOYSTATE 80 bytes, DIJOYSTATE2 272): the fake pad's buttons in an XInput pad's
    // DirectInput order (START = button 7, B = 1, LS = 8), only on a read that succeeded, never while the game is blocked.
    BYTE joy[272];
    g_next = S_OK;
    FilterState(Original, nullptr, 80, joy);
    Check(joy[48 + 7] == 0, "joystick, no fake press: START (button 7) not held");
    g_testFake = 0x0010;
    FilterState(Original, nullptr, 80, joy);
    Check(joy[48 + 7] == 0x80 && joy[48 + 1] == 0, "joystick (DIJOYSTATE), fake START: button 7 held, B not");
    g_testFake = 0x2000 | 0x0040;
    FilterState(Original, nullptr, sizeof(joy), joy);
    Check(joy[48 + 1] == 0x80 && joy[48 + 8] == 0x80 && joy[48 + 7] == 0, "joystick (DIJOYSTATE2), fake B + LS: buttons 1 and 8");
    g_next = notAcquired;
    memset(joy, 0, sizeof(joy));
    Check(FilterState(Original, nullptr, 80, joy) == notAcquired && joy[48 + 1] == 0, "joystick, failed read: left failed and empty");
    g_next = S_OK;
    g_testBlocked = true;
    FilterState(Original, nullptr, 80, joy);
    Check(joy[48 + 1] == 0, "joystick, game blocked (overlay has the pad): no fake press");
    g_testBlocked = false;
    SetClosed(true);
    FilterState(Original, nullptr, 80, joy);
    DWORD pov = 0;
    memcpy(&pov, joy + 32, sizeof(pov));
    Check(joy[48 + 1] == 0 && pov == 0xFFFFFFFFu, "joystick, gate closed: nothing held, hat centred (not up)");
    SetClosed(false);
    FilterState(Original, nullptr, 16, mouse);
    Check(mouse[12] == 0, "a mouse read (16 bytes) gets no fake buttons");
    g_testFake = 0;
    unsigned long joyReads = 0, joyFaked = 0;
    JoystickStats(joyReads, joyFaked);
    Check(joyReads == 6 && joyFaked == 2, "joystick read counts (6 reads, 2 with a fake press)");

    // Buffered reads (GetDeviceData): counted with the events they returned; the gate closed still empties them.
    struct Item { DWORD ofs, data, time, seq; UINT_PTR app; } buf[8] = {};
    auto data3 = [](void*, DWORD, void*, DWORD* count, DWORD) -> HRESULT { *count = 3; return S_OK; };
    DWORD n = 8;
    FilterData(data3, nullptr, sizeof(Item), buf, &n, 0);
    SetClosed(true);
    n = 8;
    FilterData(data3, nullptr, sizeof(Item), buf, &n, 0);
    SetClosed(false);
    unsigned long dataCalls = 0, dataEvents = 0;
    BufferedStats(dataCalls, dataEvents);
    Check(dataCalls == 2 && dataEvents == 6 && n == 0, "buffered reads counted (2 calls, 6 events); gate closed hands out none");

    printf("%s\n", g_fail ? "RESULT FAIL" : "RESULT PASS");
    return g_fail ? 1 : 0;
}
