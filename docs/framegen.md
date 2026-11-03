# Frame generation (NVIDIA Smooth Motion)

The launcher can turn on NVIDIA Smooth Motion, the driver's own frame generation, for a Collection boot of DSR, DS2 or
DS3. All three games are capped at 60 fps, so Smooth Motion shows about 120. It needs an RTX 40 or 50 series GPU. It is
off by default and set per game in `%LocalAppData%\DSCollection\framegen.json` (keys `dsr`, `ds2`, `ds3`). Classic
launches never use it.

Nothing goes into the game folders. Only the game exe's NVIDIA driver profile changes, and only for the boot:

1. Before the game starts, the Frame generation step reads the profile's Smooth Motion state (see Detection). When
   NVIDIA App already has it on for the game, the step does nothing more and nothing is restored afterwards.
2. Otherwise it tries each entry of `FrameGen.Candidates` in order, keeping the first one the driver takes:
   - `0x0005F543` = 2: what NVIDIA App writes on driver 617.42 (user-set, flags 0x1002 in the raw database). NVAPI's
     EnumSettings and GetSetting don't show this id.
   - legacy: Smooth Motion - Enable (`0xB0D384C0`) = 1 with DX11 (`0x2`) added to Smooth Motion - Enabled APIs
     (`0xB0CC0875`), the ids in Profile Inspector's `CustomSettingNames.xml`. Driver 617 refuses `0xB0D384C0` (`-160`,
     NVAPI_SETTING_NOT_FOUND).

   Before writing a candidate, the step records the profile's current values for exactly that candidate's settings in
   `%LocalAppData%\DSCollection\framegen-restore.json`. If the driver refuses a write or the save, that candidate's
   values are put back and its entry is dropped before the next one is tried. If every candidate is refused, the profile
   is left as it was, the step's message starts with `unavailable: turn on Smooth Motion for this game in NVIDIA App`,
   and the game boots without it. The game is then listed in `framegen-unavailable.json` and Settings shows read-only
   status, until an apply works again.
3. After the game exits, the step puts the recorded values back. A setting the profile did not have before is deleted
   again. A profile the step had to create (`DSCollection - <exe>`, when the driver has none for the exe) is removed.
4. If the launcher died mid-session, `FrameGenStep.RecoverAtStartup()` puts the values back on its next start.

## Detection

`FrameGen.ReadState(game)` is read-only and needs no elevation. It finds the exe's profile through NVAPI, then reads
the saved driver database (`C:\ProgramData\NVIDIA Corporation\Drs\nvdrsdb0.bin` or `nvdrsdb1.bin`; `nvdrssel.bin`
says which) with `DrsDatabase`. On 617.42 a profile there is a header `53 00 | u16 | u32 | record count | name
offset`, then its records (`A4 00 10 00 | id | flags | value` for a dword, `A5 00 | size | ...` for a string), then the
name in UTF-16. The first candidate the database knows at all decides: with a nonzero value the state is On (shown as
"On in NVIDIA App"), with zero or no record in the profile it is Off. No driver or no readable database means Unknown.
A stale legacy value is ignored on a driver that has `0x5F543`. `NvDrs.Get` falls back to the same reader for ids that
GetSetting hides, so the restore file records NVIDIA App's own value and puts it back instead of deleting it.

For the Settings page, `FrameGenStep.ToggleFor(game)` returns `FrameGenToggle(Editable, State, Hint)`: read-only with
`FrameGenStep.Unavailable()`'s reason, or with the NVIDIA App hint once the driver refused every candidate.

Smooth Motion adds input latency on top of a 60 fps base, and these games have no Reflex, so it stays a per-game choice.
Don't combine it with fps-unlock mods.

## Why a scheduled task

The driver takes the Smooth Motion settings from an elevated process only: NVAPI returns `-137`
(`NVAPI_INVALID_USER_PRIVILEGE`) to a normal one. NVIDIA App gets around this with its own system service. The launcher
uses a scheduled task, set up once:

- Task: `DSCollection FrameGen`. It runs as the player's own account with highest privileges, has no triggers and is
  started on demand only, for at most one minute per run.
- Action: `"C:\Program Files\DSCollection\FrameGen\dsc-framegen.exe" sync`.
- `dsc-framegen.exe` is a Native AOT build of the frame gen code only (`src/DSCollection.FrameGenHelper`). It sits in
  Program Files, where only an administrator can replace it. As a native exe it loads no .NET host, runtime config or
  startup hooks that a user environment could redirect. The task never points at the repo's `dsc.exe`: `C:\Modding` is
  user-writable, and anything there run elevated without a prompt would be a way around UAC.

For each request, the launcher:

1. writes `%LocalAppData%\DSCollection\framegen-request.json`: `{"game":"dsr|ds2|ds3","action":"apply|restore","nonce":"..."}`;
2. runs `schtasks /run /tn "DSCollection FrameGen"`;
3. waits up to 5 s for `framegen-result.json` with the same nonce. The result holds ok, the message and the profile's
   values read back.

If the task is missing, fails or doesn't answer, the game boots without frame gen and the step's message says why. A
boot is never stopped or held up longer than that. `FrameGen.IsTaskInstalled()` and `FrameGenStep.Unavailable()` let
the Settings toggle show "needs one-time setup".

The request and restore files are user-writable, so the elevated side trusts nothing in them:

- A request only picks one of the three games and apply or restore. Paths, profiles and setting ids never come from it.
- A restore entry is used only if it names one of the three exes and that exe's own driver profile (or the
  `DSCollection - <exe>` profile it created). It must hold exactly one candidate's settings, each within range
  (`0x5F543` 0-15; legacy Enable 0-1, APIs 0-7). Any other entry is dropped unread.
- Results and the restore file are written under a new random name and renamed into place, so a link left in their
  place is replaced, never written through. Nothing is read or written when the DSCollection folder or the request file
  is a link.

## One-time setup

Build the helper once. The Native AOT build needs the Visual Studio C++ build tools, with `vswhere.exe` on `PATH`:

```powershell
$env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:PATH"
dotnet publish src\DSCollection.FrameGenHelper -c Release -o out\dsc-framegen
```

Then register the task. This shows one UAC prompt:

```powershell
src\dsc\bin\Debug\net10.0\dsc.exe framegen install-task
```

`install-task` runs `out\dsc-framegen\dsc-framegen.exe install` elevated. The helper copies itself to
`C:\Program Files\DSCollection\FrameGen\` and registers the task for the account that approved the prompt.
`dsc framegen uninstall-task` removes the task and that folder, again with one prompt.

## Checking it

```
dsc framegen status [dsr|ds2|ds3]               GPU, task, each profile's state (On/Off/Unknown) and candidate values
dsc framegen request apply|restore <game>       through the task, as the launcher does it
dsc framegen on|off <game>                      directly; works from an elevated prompt only
```

After `request restore`, or after a boot ends, `status` should show the same values it showed before `request apply`.
