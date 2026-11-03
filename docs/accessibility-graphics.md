# Accessibility and graphics presets

Settings has two sections for these (thread "Add accessibility and graphics settings", 2026-11-03).

## Accessibility (ui.json)

| Setting | ui.json | What it does |
|---|---|---|
| Text size | `TextSize` 1 / 1.15 / 1.3 / 1.5 | Scales every reading font size in the theme and every font size override pages set on their own controls (UI/Shell/Accessibility.cs keeps each control's base size in meta `dsc_text_base`, so changes never compound). Display type (top bar, titles, world names, Travel) keeps its size. Text drawn with DrawString does not scale. Interface size (Controls) multiplies on top. |
| Colour vision | `ColorVision` Standard / RedGreen / BlueYellow | `LauncherTheme.Good` / `LauncherTheme.Danger` become green/red, blue/orange (Okabe-Ito) or cyan/rose. Use these two for any better/worse, met/unmet, ok/warning colour; never a literal green or red. |
| Stronger contrast | `StrongContrast` | Brighter DimLabel, ItalicLabel, Caption, NavButton, idle tabs, placeholders. |
| Reduce motion | `ReduceMotion` | As before; a ui.json without the key now starts from Windows' own "Show animations" (SPI_GETCLIENTAREAANIMATION). Code without settings at hand reads `Accessibility.ReduceMotion`; wrap tween lengths in `Accessibility.Seconds(s)` and slide distances in `Accessibility.Distance(px)`. |

All four apply live (LauncherRoot.ApplyUi calls `Accessibility.Apply`). Colour changes reach screens that are already built on their next refresh.

## Graphics presets (graphics.json)

`%LocalAppData%\DSCollection\graphics.json`, per game: `Window` (Windowed / Borderless / Fullscreen), `Size` ("1920x1080"), `FrameRateCap`. A missing field means "the game's own setting": nothing is written for it. `FrameRateCap` missing follows the launcher-wide cap (ui.json FrameRateCap).

- **DS3** `%AppData%\DarkSoulsIII\GraphicsConfig.xml` (ScreenMode WINDOW/FULLSCREEN) and **DS2** `%AppData%\DarkSoulsII\GraphicsConfig_SOFS.xml` (FullScreen ON/OFF): UTF-16 LE, no BOM on Michael's PC. `GameGraphicsConfig` changes only the values the preset sets, by text replacement in the file's own encoding and layout.
- Written by `GraphicsStep` before every Collection launch (never refuses a launch). Playing inside the launcher needs a windowed game, so a fullscreen game is set windowed for it.
- Backups: `backups\graphics\<game>\original-<file>` (the file before the launcher first changed it, never overwritten) plus the newest 10 timestamped copies. Settings > Graphics "Restore the game's own settings" puts the original back.
- **Borderless**: none of the games has it. The file gets windowed at the screen's size, then `BorderlessWindow` takes the frame off the game's window once it opens and fits it to its monitor (only when the game plays outside the launcher; inside it, GameWindowHost already does that).
- **DSR** keeps its options inside DRAKS0005.sl2, so it offers only Borderless (set it windowed at screen size in its own options once) and its frame rate cap.
- Frame generation (Smooth Motion) is cut from launch, so Settings no longer shows it; `SettingsPage.FrameGeneration` is kept for later.

Tests: tests/DSCollection.Core.Tests/Graphics/GraphicsPresetsTests.cs. Not yet verified in a real game: borderless restyle and the per-game cap at boot (needs a game slot).
