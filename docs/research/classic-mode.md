# Classic play mode: play each game normally, with its own characters

Asked by Michael (2026-10-30): "allow users to use the launcher to just play the games normally if they want with
unique characters too", and later: make the choice between Cross Mode and Classic clear in the UI. In the UI the
Collection mode is called **Cross Mode** (the enum stays `PlayMode.Collection`).

Code: `src/DSCollection.Launcher.Model/Launch/Classic/` (PlayMode, ProfileSwitch, ClassicFiles, PlayModeSteps,
PlayModeGuide), UI `src/DSCollection.Launcher/UI/Shell/PlayModeChooser.cs` and `PlayModeGuidePanel.cs`. Tests:
`ClassicModeTests.cs`, `ClassicRealFilesTests.cs` (DSC_REAL_FILES=1: round trip on copies of this PC's real files,
observed passing on Michael's PC 2026-10-30), `PlayModeGuideTests.cs`. Not yet run with a real game.

Updated 2026-10-30 for round 5's mod mount (docs/round5-results.md section 6): game folders now rest vanilla, so
Classic no longer moves any game file, only the save.

## What each mode does

| | Cross Mode (`Collection`, default) | Classic |
|---|---|---|
| Character | the one shared character (save sync before launch, read-back after) | the game's own characters, picked on its title screen |
| Game files | the Collection's mod is mounted for the session and unmounted after (ModMountWiring) | the game folder as it rests: vanilla, checked clean |
| Start | Online tab's mode, me3 / configured program, skip-title `dscboot.dll` | `steam://rungameid/<app id>`, nothing injected |
| Save | the file the save sync writes | a separate copy, kept by the launcher |
| Journey | recorded | not recorded |

`LauncherSettings.PlayMode` picks the mode; `LaunchRequest.Mode` carries it. `IPreLaunchStep.RunsIn(mode)` defaults to
Collection only, so the save sync, loadout, mount and offline guard steps skip Classic. `GameLauncher` skips
`StarterOverride` and `Booter` and starts Classic through `SteamStarter`.

## UI

- **First Travel** (ui.json `PlayModeChosen` false): "How will you play?" (`PlayModeChooser`), Cross Mode and Classic
  side by side, each in five plain points (character, games, saves, starting, online). Picking one saves it and
  continues the journey (`LauncherRoot.RequestTravel` / `SetPlayMode`).
- **Home**: the mode chip under Travel ("CROSS MODE · one character across all three worlds ›") opens the chooser;
  HOW IT WORKS opens `PlayModeGuidePanel`: both modes compared, plus what a Classic launch of the chosen world does on
  this PC (`PlayModeGuide.For`), with a red line when Classic would refuse. It opens by itself on the first switch
  (`PlayModeGuideSeen`). The Classic card on Home repeats a refusal.
- **Settings**: Play mode option (same `SetPlayMode`).

## The save: `ProfileSwitch`

DSR and DS2 have one save file each, which the save sync writes, so the save has two sides, one in place at a time:
the Collection's (normally in place) and Classic's (kept in `%LocalAppData%\DSCollection\profiles\<game>\classic\`).

- `PlayModeStep` (first pre-launch step, both modes): with the mod mount, first undoes this game's leftover mount; in
  Classic it then brings DSR to stock (`EnsureBaseline`), refuses an unclean folder, and refuses DS2 while Echoes of
  Lordran is installed by hand (`ClassicFiles.ManualInstallProblem`: dinput8.dll and/or lordran\ in DS2's Game\ folder;
  the message tells the player to move them out, e.g. to C:\Modding\EchoesOfLordran\game-folder-files\DS2-Game, or to
  play DS2 in Cross Mode). Then `ProfileSwitch.ToClassic` / `ToCollection`.
- `SwitchBackStep` (post-exit, Classic only, instead of the read-back) puts the Collection's save back.
  `ProfileSwitch.Recover` runs at launcher start and on focus-in for crashes and Classic games that outlived the launcher.
- `ClassicFiles.For`: the game's own save (DRAKS0005.sl2, DS2SOFS0000.sl2, DS30000.sl2) only when it is the Collection's
  save (sync-<game>.json, else settings, else newest). With Bonfire's save redirect (BonfireCollection.sl2) DS30000.sl2
  is Classic's alone and is not switched. Plus `ClassicExtraFiles` from launcher.json.
- First Classic launch: Classic's save starts as a copy of the current file (both sides keep the player's existing
  characters); a stamped copy goes to `profiles\<game>\first-split\`.

Safety (each tested): nothing moves while the game runs; every file in place is copied to its side and its SHA-256
checked before anything is put over it; `state.json` records both sides' hashes and the phase before each change, and
recovery decides per file from the hash, so a file that is not the Collection's recorded one is kept as Classic progress
first; a file Classic never had that shows up during Classic is put aside in `found-during-classic\`.

`ClassicFiles.LoaderFiles` and `DsrInPlace` are kept for reference only. Switching them here as well would store a
mounted file as the Collection's side (docs/research/mod-mount-ds2.md 13). An old `state.json` listing them would
restore them once; none exists on Michael's PC.

## Needs in-game check / unknown

- A real Classic launch of each game (needs Michael's go).
- Steam Cloud (DS2, DS3) sees the save change between sessions. Inferred: with one PC it uploads the local file at the
  next launch without a conflict prompt. Not observed.
- A Classic character from the first copy may be a DSR/DS2 slot the save sync wrote, holding ported items. Delete it in
  game or keep it offline.
- Starting a game from Steam directly (not the launcher) uses whatever save is in place, normally the Collection's.
