#pragma once

namespace autoboot {

// Once the game starts closing, no thread of this DLL reads or writes game memory again: the
// game frees its objects while it tears down, and a write into a freed block is heap corruption
// at exit (crash triage 2026-11-04: DS3 0xC0000374 on close). Every loop that touches the game
// checks ShuttingDown() at its top and right before a write, and stops.
//
// Set by: WM_CLOSE, WM_DESTROY or WM_ENDSESSION on the game's main window (a flag-only subclass,
// in every mode), ntdll!RtlExitUserProcess (ExitProcess ends there; the detour waits 150 ms so a
// thread in the middle of a write finishes it), and DLL_PROCESS_DETACH.
bool ShuttingDown();
// Sets the flag; the first call logs one line saying why.
void BeginShutdown(const char* why);

namespace shutdown {

// The window subclass (its own short thread finds the window) and the exit hook. Returns at once.
void Start();
// DLL_PROCESS_DETACH: only sets the flag (no log: the loader lock is held). A real FreeLibrary
// (processExit false) also disables the hooks and gives the game window its procedure back.
void OnDetach(bool processExit);

}  // namespace shutdown
}  // namespace autoboot
