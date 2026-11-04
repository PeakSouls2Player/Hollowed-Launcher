# DSR: the boot's fake pad in the world (2026-11-04)

Why the DSR spell kit (GearPort `_transfer\dsr-kit\aw`) could not attune or cast through dscboot's `[test] after_world`
taps, what each boot showed, and the fix. OBSERVED = in a log or screenshot; INFERRED = the best reading, not seen.

## The game

- `DarkSoulsRemastered.exe` imports `XINPUT1_3.dll` by ordinal: 2 (XInputGetState) and 3 (XInputSetState); not
  XInputGetCapabilities. It also imports `DINPUT8.dll` (keyboard / mouse). OBSERVED (llvm-objdump -p).
- The game folder ships its own `xinput1_3.dll` (107,368 bytes, image base 0x400000, the June 2010 redistributable;
  sha256 756cad00…). XInputGetState's prologue is `48 89 54 24 10 89 4c 24 08 48 83 ec 58 …`: an ordinary function, no
  hook of its own. OBSERVED.

## The four boots (MP, slot 6 of a kit copy; real DRAKS0005.sl2 unchanged after each, sha256 28f8af48…)

| Boot | Start | XInput during the boot | Taps in the world | Result |
|---|---|---|---|---|
| p0 | Steam (`steam://rungameid`) | nothing hooked, nothing logged (the old DLL dropped the reason) | 1-6 "no XInput DLL hooked", 7-10 "ok" | no visible reaction |
| p1 | Steam | the same; boot `pad=0/0` (the game never read the fake pad) | 36 x "ok" | no reaction in 36 shots |
| p2 | Steam | the same | none (SendInput fallback; the PC was never idle 90 s) | — |
| p3 | direct (`--start direct`), pad-fix DLL abd1641 | `hook failed on xinput1_3.dll` (x2), `xinput modules loaded: …\DARK SOULS REMASTERED\XINPUT1_3.dll`; after the world: 2 hooks | first tap waited for 8 reads in 6.6 s; A read 10x, Y read 22x and 20x | no reaction: no rest at the bonfire, no two-handing; DSR was the real foreground; a posted WM_DEVICECHANGE (DBT_DEVNODES_CHANGED) changed nothing |

All OBSERVED (dscboot.log, the after-world shots, the foreground check).

On 2026-11-03 the launcher's DSR boots (DirectStart, older DLL) logged `hooked xinput1_3.dll!XInputGetState` 0.3 s in.
Whether the game then took pad presses in the world was never checked (the boots pressed through the title by keys).

## Reading (INFERRED)

The game reads XInputGetState through the hooked function (the reads are counted in dscboot's detour, which only the
game calls), yet acts on none of the faked buttons. Something sits between the game and the function and replaces the
state on the way back: most likely the Steam overlay / Steam Input, which wraps XInput in games it injects into (it is
injected on a direct start too, through steam_api). It may also be behind the early MinHook failures (unknown: the old
DLL did not log the status). The fake host reproduces exactly this: with a foreign layer in its
import slot that blanks the buttons after the call (`FAKE_FOREIGN`), the 2026-11-04 DLL logs every tap "read 5 time(s)"
and the fake sees no press, as in p3.

## The fix (DSCollection, after abd1641)

dscboot also puts its own detour in the game exe's import slots for XInputGetState / #100 / XInputGetCapabilities, and
takes a slot back whenever something else replaced it (each boot poll and each tap), calling what it found there first.
So it is outside any such layer and its state is the one the game gets. On the fake with the foreign layer: all taps seen
(`iat: … taken back (it held another layer, in fakegame-static.exe)`). A failing function hook now logs the MinHook
status codes and the first bytes of the target, so the next DSR boot shows what was there.

Not yet seen in DSR itself: the next kit boot's log will say whether a layer took the slot (`taken back … in
GameOverlayRenderer64.dll` would confirm Steam) and whether the taps act.
