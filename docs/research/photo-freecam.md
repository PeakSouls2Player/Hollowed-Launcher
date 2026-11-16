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

1. Where does each game decide which camera the picture is rendered from? (answered for all three)
2. Is there a camera the game already knows how to render from that we can drive? (answered for all three)
3. Where is the HUD on/off option stored and read? (DS2: a hide path in the frontend, F16..F18; DSR and DS3: H1..H6)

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
| F12 | DS2: CameraManager (RTTI, vtable rva 0x10F45A8, 0x460 bytes, ctor 0x491710, made by GameManagerImp at 0x1BC93A into [gm+0x20]): +0x08 allocator, +0x10 byte enabled, +0x18 + 8*i six operator slots, +0x48 the active index (-1 at start), +0x50 + 0x90*i one render camera per slot | ctor 0x491710..0x491837 | observed (static) | high |
| F13 | DS2: the update 0x492880 (rcx = manager, rdx = step) calls the active operator's vtable +0x20 (update, xmm1 = step) and +0x28, then builds render camera [idx] from the operator's 4x4 at +0x10..+0x4F and its lens (+0x90, +0x98, +0x9C); when the index is not 2 it updates operator 2 (the in-game camera) into render camera 2 as well | 0x49291B..0x492BA7 | observed (static) | high |
| F14 | DS2: SetActive 0x492310 (rcx = manager, edx = index): to index 0 it hands the free camera the old operator's position (+0x40) and +0x30 row through 0x492E60, and its lens; then [mgr+0x48] = index and [global+0x1158] = &render camera [index]. 0x491980 (rcx, edx = slot) makes slot 0 a FreeCameraOperator (ctor 0x492BE0, 0x140 bytes) with the manager's allocator | 0x492310..0x492439, 0x491980.. | observed (static) | high |
| F15 | DS2: FreeCameraOperator update 0x492FA0 (vtable +0x20) runs the debug pad step 0x493780 and stores the aspect ratio at +0x94; it writes the 4x4 at +0x10 the manager reads right after | 0x492FA0..0x493025, 0x492E60 | observed (static) | medium (what 0x493780 reads is not followed) |
| F16 | DS2: FeOperatorFrontend (RTTI, vtable rva 0x10FA628) update = vtable +0x20 (0x507360); it owns the HUD scenes (FeSceneHpGuage, FeSceneSoul, FeScenePanelLEquip, ... made in 0x507EA0) and a list of fading scenes at +0x2E8 (count +0x338), state +0x340 | 0x507360.., 0x507EA0.. | observed (static) | high |
| F17 | DS2: 0x507A80 (the fade step): with the byte [frontend+0x08] set, every listed scene is sent animation 0x68 (fade out) unless it already plays 0x68 or 0x65 and the state becomes 0x68; a change of the player's numbers (+0x458 / +0x45C against the player's own) starts the fade in (0x66, 0x73) | 0x507BCA..0x507E6C | observed (static) | medium (animation meanings inferred from the order) |
| F18 | DS2 free camera and HUD hide render (2026-11-05 05:08Z, copied save, self-test only): operator 2 -> free camera with the start rows r0 (-0.643, 0, 0.766), r1 (0, 1, 0), r2 (-0.766, 0, -0.643), r3 (13.28, 7.34, -13.94, 1) (orthonormal, same layout as DSR); the shot after up 2 / back 3 / turn 0.6 shows the new view with the player small at the bottom; the game's camera came back at the same place; 691 frames while on. HP bar, equipment panel and soul counter are gone in all six shots and back in a desktop capture 5 s after photo mode is off (state 0x66 = fading in). The "Light bonfire" prompt (FeSceneGuide) stays: it is not in the fading list (9 scenes) | ds2-freecam\shots, dscboot.log | observed (runtime) | high |
| F19 | DS3 runs 2026-11-05 04:45Z and 05:10Z: the hook ran (start rows r0 (-0.261, 0, 0.965), r1 (0, 1, 0), r2 (-0.965, 0, -0.261), r3 (276.92, -54.74, 607.29, 1): orthonormal, same layout) and the free camera moved 3 m, but the picture did not change (shot 5 vs 6 mean abs difference 0.6 of 255), with the debug switch (F5) and with the pose path (byte [mgr+0x48] = 1 and the 4x4 at mgr+0x60, which the update copies into [mgr+0x10] and [mgr+0x18]) | kit\\shots\\ds3 00-10-53 / 00-10-55 | observed (runtime) | high |
| F20 | DS3 decrypted at runtime (run 05:57Z): the normal hand-off 0x989EA0 copies the camera into [global+0x18] and 0x989F10 sets bit 4 of [global+0x28]; the debug hand-off 0x989E20 copies into [global+0x20] and 0x989E90 sets bit 5. [mgr+0x48] is 0 every frame (the game does not use the pose path), [mgr+0x18] = [mgr+0x10] + 0x60. A late write of our pose into both cameras after the update did not move the picture either (mean abs difference 0.8): the main view in DS3 is not taken from this manager's cameras, or is taken before it runs | dscboot.log freecam: code / diag lines, shots 00-57-01 / 00-57-04 | observed (runtime) | high for the bytes and the result; why is unknown |
| F21 | DS3 run 2026-11-05 07:11Z (test-only build, [photo] freecam_probe=1): a memory scan for 4x4s at the camera position found 60+ copies in render buffers (cap hit), none with an RTTI owner; the camera global [exe+0x4789CD8] has two cameras, +0x18 (left at the default (0, 4, -8) by the game: the normal hand-off never runs) and +0x20 (the debug hand-off; held our pose). Writing our pose into both after the update did not move the picture either (shot 5 vs 6 mean abs difference 1.2). The DS3 picture's camera is still unknown; the DS3 free camera stays off | kit\\dscboot.log freecam: g / probe lines, shots 02-11-58 / 02-12-00 | observed (runtime) | high for the result; the render path is unknown |
| F22 | DS3 runs 2026-11-05 19:20..19:52 PC time (test builds): F19..F21 were a timing error in the test, not a dead path. The self-test took shot 5 three frames after the move; DS3 shows the moved camera only some frames later (DSR at once). With the plain switch path of F19 and no other write (`[photo] freecam_view_writes=0`), a second shot 40 frames after the move is from the free camera (raised and turned; mean abs difference 18.2 against the game's camera, against 0.5 for the immediate shot), and the game's camera is back after the free camera goes off. The probe of runs 4..9 (SprjPersCam in the camera global at +0x8 / +0x10, ChrCam, ChrExFollowCam, DbgCamera, GXViewVolume) is not needed. DS3 free camera on again; the self-test waits 40 frames | kit\\dscboot-diag*.log, kit\\shots-run8, shots 14-52-41 / 14-52-43 / 14-52-45 | observed (runtime) | high for the result; the number of frames of lag is not measured |
| F23 | DS2 runs 2026-11-16 (bonfire reshoot, [photo] hide_player_probe=1): of the float3s holding the character's position, PlayerCtrl+0x90/+0xA0 and 41 more one pointer away are written back by the game every frame and moving them does not move the model; lifting the ones two pointers away moves the character out of the picture, and the physics pair `[[PlayerCtrl+0xF8]+0xF0]+0x20` and `+0x40` alone does it (pilot: Far Fire, Cardinal Tower, all free camera shots without the character, and the "Rest at bonfire" prompt gone with it). Held up 8..40 m, or lifted only ~1.1 s per shot with 0.4..1.5 s on the ground between, the character still died at Far Fire after 3..7 lifts ("YOU DIED"; not at Cardinal Tower): kept to the self-test on copied saves. The write is a move the physics checks, not a teleport: a low ceiling stops a lift (legs in the top of the picture, the prompt still up; 33 of 77 bonfires), lifting down is stopped by the floor, and in very low rooms the character does not move at all; moving it 4 m back along the floor (hide_player_offset) got those out. After a death the respawned character has new objects, so the chain is found again before each shot. No draw switch was looked for (the DS2 exe copy of re\ was gone) | live runs, scratch\bonfirenoplayer | observed | high |
| F8 | DSR: an option table names `optHUD` with id 0x219 among optVibration .. optBrightness (0x543FB5..0x544059); DS3 has `optHUD` and `Game.Option.Disp.HUD`; where the value lives is not found | strings, table at 0x543F90 | observed (static) | high for the names; storage unknown |

Search boundary: string and cross-reference search over all three executables for HUD, camera and debug-camera names;
disassembly of the functions around each hit. DS3's code is partly obfuscated; pointers into it from data were not
found (no absolute references to 0x8FB610), so its owner object is reached only through the hook.

### HUD (gamehud.cpp)

| # | Finding | Evidence | Type | Confidence |
|---|---|---|---|---|
| H1 | DSR: the game options are [GameDataMan]+0x58 (GameDataMan at rva 0x1C8A530; getter 0x755D40); its defaults (ctor 0x75C3C0) start 05 0A 05 00 0A 0A 0A 01 00 01, the same bytes as DS3's (H3) | 0x755D40, 0x75C3C0 | observed (static) | high |
| H2 | DSR: FrpgMenuDlgPCGauge (vtable rva 0x13B06B8) update = vtable +0x80 (0x679A60): unless 0x71B580 says otherwise it calls the options getter and passes byte +0x11 to 0xED83C0, the dialog base's setter of byte [dialog+0xE4] (visible); it is the only reader of +0x11 among the getter's 70 callers, so +0x11 is the HUD option | 0x679AE2..0x679AFD, 0xED83C0 | observed (static); "HUD" inferred from the only reader being the gauge's visible flag | medium |
| H3 | DS3 1.15.2: GameDataMan at rva 0x47572B8 (stored by 0x5965CB after ctor 0x594E90); options = [gdm]+0x58, 0x88 bytes, ctor 0x59FA00; getter 0x597290 (`mov rax,[gdm]; test; je; mov rax,[rax+0x58]; ret`, unique) | 0x594E90.., 0x597290 | observed (static) | high |
| H4 | DS3: byte +0x11 of the options is the HUD option: the HUD layout 0xC01E30 reads it, and with 0 it clears every element's visible flag (+0x0C, +0x18, ... of its block); 2 takes another path (0xAF6400, a third mode); the options menu writes it from its item at dialog +0x190 (0x71E839). +0x10 (1 by default, reset 0x5A0360) feeds only a legacy dialog's setter (0x6ED48A) and a text component (0xBA0430 -> 0xB0D9B0); clearing +0x10 left the HUD on screen (run 2026-11-05 05:38Z) | 0xC01E74..0xC01EAB, 0xC0259D, 0x71E7B0 | observed (static and runtime) | high for +0x11 being read there; that it hides the HUD is runtime (H5) |
| H5 | DSR HUD hide renders (2026-11-05 05:35Z, copied save, self-test only): HP and stamina bars, the four equipment slots and the soul counter are gone in all six shots (filters and free camera); a desktop capture 5 s after photo mode is off shows them all again. The hook saw options byte +0x11 = 1 (H2) | scratch\\photo\\hud\\shots\\dsr, run-dsr\\desktop-photo-off.png, dscboot.log | observed (runtime) | high |
| H6 | DS3 HUD hide renders (2026-11-05 05:53Z, copied save, self-test only): with options byte +0x11 = 0 the HP/FP/stamina bars, the equipment slots with "Estus Flask" and the soul counter are gone in all six shots; back to 1 when photo mode closes, and the HUD is back in a desktop capture 5 s later | scratch\\photo\\hud\\shots\\ds3, run-ds3\\desktop-photo-off.png, dscboot.log | observed (runtime) | high |

The option tables (DSR `optHUD` 0x219, DS3 0x1F1, F8) only map menu items; the values are read through the getters
above. DS3's `CSFeAutoHideCtrl::VISIBLE_MODE` appears only as a debug-menu item type; its owner was not found (much of
DS3's code is encrypted in the file, e.g. around 0xAF5B20). DS2's "Light bonfire" prompt (FeSceneGuide, frontend slot
9) runs its own animations (0x67, 0x7B) from its update 0x509690 and is not in the fading list, so the DS2 fade does
not cover it; no cheap switch found.

## Design (freecam.cpp)

The update is hooked (MinHook, installed the first time photo mode opens, after checking the prologue and the switch
test bytes). While the free camera is on, before the original runs: the hook writes its matrix and the render camera's
lens into the debug free camera and sets the switch to 1; after it, the switch goes back to what it was. The game then
renders from that camera by its own path, so culling and every later reader of the render camera agree. The world,
the player and the game's own camera keep updating underneath; nothing is paused.

DS2 (freecam.cpp, namespace ds2): the manager update (F13) and the FreeCameraOperator update (F15) are hooked, both
found by AOB. Free camera on: at the next manager update the hook reads the active operator's 4x4 as the start pose,
makes slot 0 if it is empty (0x491980) and calls the game's SetActive(0); after the free operator's own update the hook
writes the pose into its +0x10 matrix, so the manager renders from it. The in-game camera keeps updating (F13). Off:
SetActive(the index it came from), only if the game has not switched the camera itself meanwhile (then the free camera
just turns off).

HUD (gamehud.cpp), DS2: the frontend update (F16) is hooked; while photo mode is on the byte [frontend+0x08] is
set for each call and put back after it (F17). On leaving, [frontend+0x458] gets a value no player has, so the next
update fades the HUD back in.

DSR: the gauge update (H2) is hooked; while photo mode is on the hook clears options byte +0x11 for the call and puts
the player's value back after it, so the dialog's visible flag goes off and the option (and the save) never changes.
DS3: the readers are spread and partly encrypted, so options byte +0x11 itself is 0 while photo mode is on and the
player's value goes back when it closes (only if the byte is still the 0 written). A save written while photo mode is
on would hold HUD off until the next save.

## Unknowns

- Whether the debug free camera's own update (if any) overwrites its matrix before the copy in some state.
- Whether the render camera goes back to the game's camera on the first frame after the switch is cleared.
- How many frames DS3 takes to show a moved free camera (F22: more than 3, at most 40).
- The forward row's sign (F6). The self-test moves the camera up 2 m and back 3 m, turns it 0.6 rad and logs both
  positions, so one run settles F6 and the sign.
- HUD: DS2's action prompt (FeSceneGuide) and other scenes outside the fading list (F16) still show in photo mode.
