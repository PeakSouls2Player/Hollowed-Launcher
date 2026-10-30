# Classic play mode: play each game normally, with its own characters

Date: 2026-10-30. Asked by Michael: "allow users to use the launcher to just play the games normally if they want with
unique characters too". Code: `src/DSCollection.Launcher.Model/Launch/Classic/`, tests
`tests/DSCollection.Launcher.Model.Tests/ClassicModeTests.cs` (10 tests, observed passing on Linux; nothing here has
been run against a real game yet).

## What Classic means

| | Collection (default) | Classic |
|---|---|---|
| Character | the one shared character (save sync before launch, read-back after) | the game's own characters, picked on its title screen |
| Game files | the Collection's mods (Mod Engine / Lordran `dinput8.dll`, DSR's patched params and item text) | stock |
| Start | Multiplayer tab's mode, configured launch program, skip-title `dscboot.dll` | `steam://rungameid/<app id>`, nothing injected |
| Save | the file the save sync writes | a separate copy, kept by the launcher |

`LauncherSettings.PlayMode` (launcher.json `"PlayMode": "Classic"`) picks the mode; `LaunchRequest.Mode` carries it.
`IPreLaunchStep.RunsIn(mode)` defaults to Collection only, so the save sync, loadout and offline guard steps are skipped
in Classic without changes. `GameLauncher` skips `StarterOverride` and `Booter` and uses `SteamStarter` in Classic.

## How the two stay apart: `ProfileSwitch`

The games read fixed file names, and DSR and DS2 have only one save file each, which the save sync writes. So each game
has two sides, and only one is in place at a time:

- the **Collection** side is normally in place;
- the **Classic** side is kept in `%LocalAppData%\DSCollection\profiles\<dsr|ds2|ds3>\classic\`.

`PlayModeStep` (first pre-launch step, both modes) puts the launch's side in place; `SwitchBackStep` (post-exit, Classic
only, instead of the read-back) puts the Collection's back once the game exits. `LauncherRoot` also runs
`ProfileSwitch.Recover` at start-up and when the launcher gets focus back, so a crash or a Classic game that outlived the
launcher is set right. The roster, the save sync and the read-back therefore only ever see the Collection's files.

Files switched (`ClassicFiles.For`):

| Game | Files | Classic's first copy |
|---|---|---|
| all | `dinput8.dll`, `modengine.ini` next to the exe | none (Classic has no loader) |
| DSR | `param\GameParam\GameParam.parambnd.dcx`, `msg\ENGLISH\item.msgbnd.dcx` (patched in place) | the first of `*.before-spells`, `*.before-items` that exists (the stock file, per the save-sync thread); refused if none |
| all | the game's own save (`DRAKS0005.sl2`, `DS2SOFS0000.sl2`, `DS30000.sl2`) when it is the Collection's save (`sync-<game>.json`, else settings, else newest) | a copy of the current file, so both sides keep the player's existing characters; a stamped copy goes to `profiles\<game>\first-split\` |
| any | `LauncherSettings.Games[g].ClassicExtraFiles` (relative to the install folder) | none |

When the Collection plays a mod save (Bonfire Collection's `BonfireCollection.sl2` through Mod Engine's save redirect),
the game's own save is already Classic's alone and is not switched.

Safety rules (each one tested):

- nothing moves while that game runs;
- every file in place is copied to its side and the copy's SHA-256 checked before anything is put over it (copies, not
  moves);
- `profiles\<game>\state.json` records both sides' hashes and the phase before each change; recovery decides per file
  from its hash: a file that is not the Collection's recorded one is Classic's progress and is kept on the Classic side
  first, so real play is never written over;
- a file the Classic side never had (a mod loader) that shows up during Classic, e.g. a mod reinstalled by hand, is put
  aside in `profiles\<game>\found-during-classic\`, never made Classic's.

## Needs in-game check / unknown

- Steam Cloud (DS2, DS3) sees the save change between sessions. Inferred: with one PC it uploads the local file at the
  next launch without a conflict prompt (the save sync already writes saves the same way). Not observed.
- A Classic character loaded from the first copy may hold items the Collection gave it in a shared slot (DSR/DS2 slots
  the save sync wrote). In Classic those slots are ordinary characters; delete them in game if they hold modded items,
  and keep such a character offline.
- Starting a game from Steam directly (not the launcher) uses whatever side is in place, normally the Collection's.
- Any new in-place DSR patch must add its file to `ClassicFiles.DsrInPlace`.
