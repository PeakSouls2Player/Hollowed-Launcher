# Launcher UI and UX

The launcher should feel like a fourth Souls title screen: dark, quiet, gold on smoke, with the world you are about to enter always behind you.

## Flow

1. **Title.** The chosen world burns in out of black, then "DARK SOULS / COLLECTION" appears and "Press any button" breathes. Any key, click or pad button continues. You can skip it in Settings.
2. **Home.** The three worlds are listed like a title-screen menu: DARK SOULS III (home game), DARK SOULS II, DARK SOULS. Each one shows that save's character, lords felled and deaths. Hovering or focusing a world dissolves the backdrop to it, crossfades its music and turns the 3D character's light to its mood. The character stands in the middle (CharacterView), and a card on the right shows them as they are in that world. **Travel to Lothric** (or Enter) starts the game.
3. **Travel.** The screen sinks to black around a bonfire flame with "Travelling to Lothric". The launch steps run underneath: save sync, online mode, skip-title boot. On success the flame flares and the curtain lifts. On failure the curtain says what stopped the launch and offers a way back.
4. **Back from the game.** When the launcher gets focus again it re-reads the saves, so new levels, bosses and deaths show up.

## Pages

The top bar holds the pages. Q / E or LB / RB step through them, and a gold thread glides under the current one.

| Page | Owner | What |
|---|---|---|
| Home | shell | World choice, character, Travel |
| Character | inventory thread | Equipment, items, stats, 3D character |
| Bonfires | shell (placeholder) | Lit bonfires in all three worlds, filtered by difficulty tier, travel straight to one. Waits on the tier data |
| Bosses | shell | Lords felled per world in play order, deaths |
| Multiplayer | multiplayer thread | Account, online mode per game, party, friends |
| Settings | shell | Display, sound, travel (skip-title boot), game folders and saves, theme folders |

Each page darkens the backdrop by its own amount, so busy pages stay readable. Pages slide and fade in. With **Reduce motion** on, they only fade.

## Look

- **Type.** Cinzel for titles, navigation and captions (wide-tracked capitals). EB Garamond for headings, values and italic notes. Both are OFL and bundled in `Assets/Fonts`.
- **Colour.** Near-black smoke, bone `#e8dcc4` for text, gold `#c9a55c` for the accent. Panels are translucent so the firelight shows through.
- **Backdrop.** Each world has its own palette (Lothric: ash and ember; Drangleic: sea-teal dusk; Lordran: moonlit night), with drifting fog, two ridge lines, a flickering bonfire glow, embers, vignette and grain. Switching worlds burns the new one in with an ember edge.
- **Light.** `LauncherMood` gives the 3D character's key, rim and ambient light for the current world.

## Themes (real art and music)

No game assets ship with the launcher. Per world, `%LocalAppData%\DSCollection\themes\<ds3|ds2|dsr>\` can hold:

- `background.ogv` (a looping Theora video) or `background.png` / `.jpg` / `.webp`
- `music.ogg` / `.mp3` / `.wav` (looped, crossfaded over 2.5 s)

`themes\common\ui_move.wav`, `ui_confirm.wav` and `travel.wav` replace the built-in menu sounds. Without them, the menu sounds and the bonfire crackle are synthesized. Settings has a button to open the folder. Next step: an importer that pulls the title music and menu art out of the player's own installs.

## Files

`UI/LauncherRoot.cs` is the shell. Everything else is in `UI/Shell/`: Backdrop, AudioDirector, NavBar, TitleScreen, HomePage, BossesPage, BonfiresPage, SettingsPage, LaunchCurtain, Roster, ThemeAssets, UiSettings (`ui.json`), WorldStyle, LauncherMood.

## Testing hooks

- `DSC_SCREENSHOT=<png>` saves one frame after `DSC_SCREENSHOT_DELAY` seconds, then quits.
- `DSC_PAGE=<page name>` picks the opening page.
- `DSC_SKIP_INTRO=1` skips the title screen.
- `DSC_INV_CATEGORY=<category>` / `DSC_INV_FILTER=ds1|ds2|ds3` open Character > Inventory (`DSC_PAGE=Inventory`) on that category and world.
- `DSC_INV_MODEL=<item name or id>` (with `DSC_PAGE=Inventory`) selects that item once the saves are read and opens its 3D model gallery (the Codex's stage). Exact name first, then a name containing it; combine with `DSC_INV_CATEGORY` / `DSC_INV_FILTER` to pick the world.
- `DSC_INV_SEARCH=<words>` opens Inventory with that search typed (the first match is selected, with its "Where to get it").
- `DSC_PAGE=Covenants` opens Character > Covenants. `DSC_COVENANTS_OPEN=dsr,ds2,ds3` opens those worlds' covenant progress; `DSC_COVENANT_DSR|DS2|DS3=<id>` shows that covenant id (the table's `covenant_id`) instead of the one read from the save, for screenshots only.
- `DSC_PREVIEW_CURTAIN=1` shows the travel curtain without launching anything.
- `DSC_MAP_WORLD=dsr|ds2|ds3` opens the Map page on that world; `DSC_MAP_MINIMAP=1` turns its minimap on. `DSC_MAP_CHECKLIST=1` opens the checklist (lords and bonfires left per area), `DSC_MAP_AREA=<area>` picks an area, `DSC_MAP_ROUTES=1` shows the schematic, `DSC_MAP_TILT=0|1` the flat or the 3D (tilted relief) look. `DSC_MAP_ZOOM=<pixels per metre>` zooms the real map (after `DSC_MAP_AREA`'s glide). `DSC_MAP_EXPLORE=1` opens Explore (the fly-through) on the area in view, `DSC_MAP_EXPLORE_CAM="x,y,z,yaw,pitch"` places its camera, `DSC_MAP_DATA=<map folder>` reads the level files from there. `dsc map dsr` builds Lordran's map first.
