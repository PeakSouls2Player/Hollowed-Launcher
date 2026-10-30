#pragma once
#include <windows.h>

namespace autoboot::serverblock {

// The game must never reach FromSoftware's servers with a Collection character, whatever state
// Steam is in. This blocks them inside the game process, at Winsock and the DNS API:
//
//   all           (a normal start: no online play is meant) every host name except localhost
//                 fails to resolve, and every connect / send to an address that is not loopback
//                 fails. Nothing leaves the game, so FromSoftware's login can never be reached.
//   fromsoftware  (Seamless Co-op, the private server: they carry their own traffic) only names
//                 under FromSoftware's domains fail to resolve.
//
// The mode comes from [serverblock] mode in dscboot.ini; anything but "fromsoftware" is "all".
// Install() is idempotent and thread-safe. It hooks, then proves the hooks answer (a blocked
// lookup and, in "all", a blocked connect, none of which touch the network), and only then
// reports success. A watchdog repeats that proof every 2 s for the life of the game and closes
// the game if it ever fails (fail closed).
enum class Mode { All, FromSoftware };

// Returns whether the block is in place and answered its own test.
bool Install();
bool Installed();
// [serverblock] required (default 1): the game may not run without the block.
bool Required();
Mode CurrentMode();
const char* ModeName(Mode mode);

}  // namespace autoboot::serverblock

// The launcher calls this on a remote thread right after LoadLibrary returned (outside the
// loader lock), and closes the game unless it returns kServerBlockOk.
extern "C" __declspec(dllexport) DWORD WINAPI DscServerBlock(LPVOID);
constexpr DWORD kServerBlockOk = 0x53420001;  // "SB" 1
