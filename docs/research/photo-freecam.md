# Photo mode: free camera and the games' own HUD

Static reading of the shipped executables, copied read-only from the Steam folders into
`C:\Modding\scratch\photo\re\` on 2026-11-05 (sizes and SHA-256 in `re\hashes.txt` there):

| Executable | Bytes | SHA-256 (start..end) |
|---|---|---|
| DarkSoulsRemastered.exe | 50,286,344 | A45AAA36..8D7B |
| DarkSoulsII.exe (SotFS) | 28,200,992 | 0045931B..3131 |
| DarkSoulsIII.exe (1.15.2) | 88,960,032 | EF5E07C5..498C |

Tools: Python with pefile and capstone (string search, rip-relative cross references, linear disassembly). No runtime
observation yet unless a row says so.

## Questions

1. Where does each game decide which camera the picture is rendered from? (answered for DSR and DS3; DS2 open)
2. Is there a camera the game already knows how to render from that we can drive? (answered for DSR and DS3)
3. Where is the HUD on/off option stored and read? (open)

## Findings

| # | Finding | Evidence | Type | Confidence |
|---|---|---|---|---|
| F1 | DSR: the string "DbgFreeCam" (rva 0x1310608) and "RendCam" are passed, with [mgr+0x330] and [mgr+0x18], to a debug-name function (0x2A3B00) inside the function at rva 0x2D1C90 | lea at 0x2D1E23 / 0x2D1E3D | observed (static) | high |
| F2 | DSR 0x2D1C90 (rcx = manager, xmm1 = step): if dword [mgr+0x328] != 0, the render camera [mgr+0x18] takes +0x50..+0x5C and the 4x4 at +0x10..+0x4F from the debug free camera [mgr+0x330], then calls its vtable +0x18 | disassembly 0x2D1DB1..0x2D1E20 | observed (static) | high |
| F3 | DSR: code after that reads [mgr+0x18] for the view (0x401BF0, 0x401D60 with its matrix) | 0x2D1E2A..0x2D1E93 | observed (static) | medium (what those functions do is inferred from the arguments) |
| F4 | DSR: 0x2D1C90 is called from 0x24C93E, 0x25087D and 0x257AAD, the manager being [owner+0x58] or [owner+0x80] | call sites | observed (static) | high |
| F5 | DS3 1.15.2: the same function at rva 0x62DDF0 (one caller, a tail jump at 0x8FB6BE with rcx = [owner+0x58]): switch dword [mgr+0xE0], render camera [mgr+0x10], debug free camera [mgr+0xE8], same field layout | disassembly 0x62E07D..0x62E0E5, names at 0x62E16F / 0x62E189 | observed (static) | high |
| F6 | The 4x4 at +0x10 is rows right, up, forward, position (w = 1) | DSR run 2026-11-05 03:52Z: r0 (0.819, 0, 0.574, 0), r1 (0, 1, 0, 0), r2 (-0.574, 0, 0.819, 0), r3 (-45.34, -58.42, 50.35, 1): orthonormal, w as expected | observed (runtime, DSR) | high for DSR; DS3 not run yet |
| F11 | DSR free camera renders: the self-test's shot with the camera moved up 2 m and turned 0.6 rad shows the new view, the world kept running (714 frames while on), and the shot after it is the game's own camera again | kit\\shots\\dsr DSR_..._22-52-36 / 22-52-39 | observed (runtime) | high |
| F7 | DS2: a class `FreeCameraOperator` exists (RTTI) | string search | observed (static) | high; not read further |
| F9 | DS2: FreeCameraOperator vtable rva 0x10F45B8, constructor 0x492BE0 (object 0x140 bytes, a 4x4 at +0xB0..+0xEF from constants, 50.0f at +0x100); created lazily by 0x491A6A into [holder+0x18] (index 0), a second operator (ctor 0x496E10, 0x180 bytes) into [holder+0x20]; how an operator becomes the active one in CameraManager is not read yet | disassembly 0x491A23..0x491A73, 0x492BE0.. | observed (static) | high for the facts, the holder's role inferred |
| F10 | DS2: the holder is a camera manager with six operator slots at +0x18 + 8*i (i = 0 FreeCameraOperator, 0x140 bytes; i = 1 0x180 bytes; i = 2 0x1540 bytes; i = 5 at +0x40); 0x491988 (rcx = manager, edx = slot 0..5) destroys then creates slot i; 0x491AB0 destroys it (vtable +0x18, then the allocator's +0x68); 0x491920 passes {5, [mgr+0x458]} to 0x492080, likely the switch to an operator | disassembly 0x491920..0x491B15 | observed (static); the switch's meaning inferred | medium |
| F8 | DSR: an option table names `optHUD` with id 0x219 among optVibration .. optBrightness (0x543FB5..0x544059); DS3 has `optHUD` and `Game.Option.Disp.HUD`; where the value lives is not found | strings, table at 0x543F90 | observed (static) | high for the names; storage unknown |

Search boundary: string and cross-reference search over all three executables for HUD, camera and debug-camera names;
disassembly of the functions around each hit. DS3's code is partly obfuscated; pointers into it from data were not
found (no absolute references to 0x8FB610), so its owner object is reached only through the hook.

## Design (freecam.cpp)

The update is hooked (MinHook, installed the first time photo mode opens, after checking the prologue and the switch
test bytes). While the free camera is on, before the original runs: the hook writes its matrix and the render camera's
lens into the debug free camera and sets the switch to 1; after it, the switch goes back to what it was. The game then
renders from that camera by its own path, so culling and every later reader of the render camera agree. The world,
the player and the game's own camera keep updating underneath; nothing is paused.

## Unknowns

- Whether the debug free camera's own update (if any) overwrites its matrix before the copy in some state.
- Whether the render camera goes back to the game's camera on the first frame after the switch is cleared.
- The forward row's sign (F6). The self-test moves the camera up 2 m and back 3 m, turns it 0.6 rad and logs both
  positions, so one run settles F6 and the sign.
- HUD: where the HUD option is read (F8).
