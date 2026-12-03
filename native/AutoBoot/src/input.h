#pragma once
#include <windows.h>
#include <string>
#include <vector>

namespace autoboot {

// Fake controller presses, delivered through the game's own XInput calls (and, gamegate.h, its DirectInput joystick
// reads). Works without window focus and without a real pad: when no pad is plugged in, pad 0 reads as connected.
namespace xinput {

// Hooks XInputGetState (and the undocumented ordinal 100 XInputGetStateEx) in every XInput
// DLL the game has loaded. Safe to call repeatedly; returns the number of DLLs hooked so far.
int InstallHooks(std::string& log);
// RemoveHooks disables the hooks; the next InstallHooks enables them again.
void RemoveHooks();
// Hooks kernelbase LoadLibraryExW so an XInput DLL the game loads later is hooked the moment it loads. Once.
void HookOnLoad();

void SetFakeButtons(WORD buttons);  // 0 releases everything
// A fake left stick on the same pads (self-test only: a step toward a bonfire). 0, 0 lets the real stick through.
void SetFakeStick(SHORT lx, SHORT ly);
// The fake buttons held now (the boot's and the self-test's presses).
WORD FakeButtons();
// Pad 0 reads through the hooks (the game's and ours) and how many of them carried a fake button.
void ReadStats(unsigned long& reads, unsigned long& fakeReads);
// The same reads by the hook they came through: the game's import slot, or the function itself.
void ReadPaths(unsigned long& viaImportSlot, unsigned long& viaFunction);
// Reads of each pad index 0-3: all, those that found a pad, those that carried a fake button. The fake buttons go to
// pad 0 and to any other index where a pad is really connected (the pad the game follows may not be 0).
struct IndexCounts {
    unsigned long reads[4] = {}, connected[4] = {}, faked[4] = {};
};
void IndexStats(IndexCounts& out);
// "pad 0: 42 read(s), 0 found a pad, 20 with the press; pad 1: ..." since `before`; indexes not read are left out.
std::string IndexStatsSince(const IndexCounts& before);
// The packet number pad 0's last faked or presented read handed the game (it goes up with every change).
DWORD LastPacket();
// The game's GetRawInputDeviceList / GetRawInputDeviceInfoA calls so far (logged from its import slots, not changed).
void RawInputCalls(unsigned long& listCalls, unsigned long& infoCalls);
// While true, pad 0 reads as a connected, idle gamepad (state and capabilities) even with no
// real pad plugged in, so the game takes the faked presses. The boot sets it until its result.
void SetPresent(bool present);
// Test only ([test] pad_present): pad 0 reads as connected from now to the end of the process; SetPresent(false) and
// RemoveHooks no longer take it away. Logs the per-pad read counts every 10 s ("xinput: pad stats").
void PinPresent();
// True once a real pad reported a button the launcher did not fake: the player took over.
bool RealButtonsSeen();
// The real buttons that counted as the takeover (A, START and GUIDE never do).
WORD RealButtonsBits();

WORD ParseButton(const std::string& name);  // "A", "START", ..., "LT" / "RT" (kFakeLT / kFakeRT); 0 when unknown
// Fake trigger pulls in the fake button word (XInput's unused bits): a full left / right trigger while set.
constexpr WORD kFakeLT = 0x0400, kFakeRT = 0x0800;

// The real pad 0 as the game last polled it, before any faking or blocking.
struct Pad {
    bool connected = false;
    WORD buttons = 0;
    BYTE leftTrigger = 0, rightTrigger = 0;
    SHORT lx = 0, ly = 0, rx = 0, ry = 0;
};
Pad LastRealPad();

// While true, the game is handed a connected pad with nothing pressed (the overlay has the
// pad). Real buttons are still recorded for LastRealPad.
void SetBlockGame(bool block);
bool GameBlocked();

// Self-test only (the launcher entry self-test): LastRealPad reports these buttons held on a connected pad, as
// if the player pressed them. The game never sees them. 0 ends it.
void SetTestRealButtons(WORD buttons);
// GetTickCount when a physical pad last read as in use (a button, a trigger, a stick past the deadzone) in the game's own
// reads, before any fake of ours; 0 = never. SetTestRealButtons does not count.
DWORD PadActiveTick();

}  // namespace xinput

namespace keyboard {

// Sends a key press with SendInput (virtual key plus scan code), only while
// one of this process's windows is in the foreground. Returns false when it did not send.
bool Tap(WORD virtualKey, DWORD holdMs);
WORD ParseKey(const std::string& name);  // "RETURN", "E", "SPACE", ... ; 0 when unknown
bool GameHasFocus();

}  // namespace keyboard

}  // namespace autoboot
