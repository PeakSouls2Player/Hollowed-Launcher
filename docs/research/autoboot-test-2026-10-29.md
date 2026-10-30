# Auto boot test on the real games, 2026-10-29

Run on Michael's PC. Stopped after DS3 run 1 because the game crashed (see below). DSR and DS2 not run yet.

## Build and tests

- `dotnet build DSCollection.slnx -c Release` (SDK at `C:\Modding\EchoesOfLordran\workspace\tools\dotnet\dotnet.exe`; the `dotnet` on PATH has no SDK): 0 errors, 83 warnings.
- `dotnet test DSCollection.slnx -c Release --no-build`: Core.Tests 53/53 passed, Launcher.Model.Tests 27/27 passed. 80 passed, 0 failed.
- DLL used: `src\dsc\bin\Release\net10.0\native\dscboot.dll` (the prebuilt one, 244736 bytes). It couldn't be rebuilt here: VS 2022 Build Tools is installed, but `VC\Tools\MSVC` is empty (no cl.exe).

## Setup

| Game | Exe version | Mod loader | Run mode |
|---|---|---|---|
| DS3 | DarkSoulsIII.exe 1.15.2.0 | none (no dinput8.dll / modengine.ini, no SeamlessCoop) | `--no-logos`, Steam in Offline Mode |
| DSR | not run | none (only the stock xinput1_3.dll) | planned: `--no-logos`, offline |
| DS2 | not run | Seamless Co-op (`SeamlessCoop\ds2sc.dll`, `ds2sc_launcher.exe`) | planned: `--start ds2sc_launcher.exe` |

## DS3 run 1

Command: `dotnet src\dsc\bin\Release\net10.0\dsc.dll boot ds3 --no-logos` (started after 103 s idle).

dsc output:

```
[20:29:20] Waiting for DarkSoulsIII.exe
[20:29:21] Boot DLL loaded into pid 27676
[20:31:21] Boot result: Timeout (timeout after 120140ms, 15 presses)
result: Timeout (timeout after 120140ms, 15 presses)
```

dscboot.log (pid 27676, trimmed repeats):

```
20:29:21.239 start game=ds3 skip_logos=0 autoload=1 input=auto buttons=1 keys=1
20:29:21.451 state found after 0ms: WorldChrMan=exe+0x477fdb8 (1 match) Loading=exe+0x4763261 (1 match)
20:29:21.514 xinput: hooked xinput1_3.dll!XInputGetState; hooked xinput1_3.dll!#100;
20:29:21.515 t=0ms player=no loading=no presses=0
20:29:26.227 t=5000ms player=no loading=no presses=9
20:29:28.755 t=7515ms player=no loading=yes presses=13
20:29:29.440 xinput: hooked xinput1_4.dll!XInputGetState; hooked xinput1_4.dll!#100;
20:29:31.170 .. 20:29:31.573  loading flips no/yes a few times, presses=14
20:30:01.175 t=39937ms loading=no; 20:30:01.291 loading=yes presses=15
... loading=yes until the end
20:31:21.380 RESULT timeout after 120140ms, 15 presses
```

Screenshot at 20:31: the title screen with DS3's own notice, "Quit Game might not have been selected from the system menu ... OK", and "Checking save data..." at the top right. The previous DS3 session had ended uncleanly.

Outcome: **timeout, not in the world.**
- The logos went by in about 7 s (presses 1 to 13). The title screen was up by then.
- The loading flag (`exe+0x4763261`) reads yes while the notice and save check are up, so the DLL held its presses (`loading != Tri::Yes` gate in `dllmain.cpp` Run()). The coordinator has changed that gate in their copy: press whenever no player exists.

## DS3 crash

At 20:34:33, about 3 minutes after the DLL's RESULT line, DS3 (pid 27676, still on that notice) crashed:

```
Faulting application: DarkSoulsIII.exe 1.15.2.0
Faulting module: ntdll.dll 10.0.26100.9711
Exception code: 0xc0000374 (heap corruption)
Fault offset: 0x118095
WER report: C:\ProgramData\Microsoft\Windows\WER\ReportArchive\AppCrash_DarkSoulsIII.exe_b47136b4...
```

Nobody sent the game any input after 20:31 (my keys.ps1 attempt at 20:32 was refused by its idle guard, and the next one found the process already gone). The PC was in use around 20:32, so the window may have been closed by hand. DS3 is known to sometimes crash when it is closed from the title. The cause isn't known. The MinHook XInput hooks stay installed after RESULT, and the DLL stays loaded, so dscboot can't be ruled out.

Testing stopped here, as the brief says, waiting for a decision.
