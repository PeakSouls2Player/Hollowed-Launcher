# Launcher UI and UX

The launcher should feel like a fourth Souls title screen: dark, quiet, gold on smoke, with the world you are about to enter always behind you.

## Flow

1. **Title.** The chosen world burns in out of black, the Collection's sun rises behind in worn gold, then "DARK SOULS / HOLLOWED COLLECTION" appears over it and "Press any button" breathes. Any key, click or pad button continues. You can skip it in Settings.
2. **Home.** The bonfire scene of the chosen world with one menu on the left, as a title or bonfire menu: Continue (when there is a world to go back to), Travel, Character, World, Codex, Journey, Multiplayer, System. **Travel** opens the world choice in place: the three worlds as a list (focusing one dissolves the backdrop to it, crossfades its music and turns the light), the character's card, the play mode, **Travel to Lothric** and a way to the bonfire list. B or Esc comes back to the menu. Every other entry opens its section.
3. **Travel.** The screen sinks to black around a bonfire flame with "Travelling to Lothric". The launch steps run underneath: save sync, online mode, skip-title boot. On success the flame flares and the curtain lifts. On failure the curtain says what stopped the launch and offers a way back.
4. **Back from the game.** When the launcher gets focus again it re-reads the saves, so new levels, bosses and deaths show up.

## Sections and pages

There is no permanent top-level row. A section is one window with one header: the sun emblem (opens the quick menu), the section's name, its pages as the only row of tabs, search, and the profile. LB / RB (Q / E) step the tabs; B or Esc goes back to the bonfire. A page may carry one row of its own under the header, the same control everywhere (`ViewSwitch` / `WorldSwitch`): its world switch or its categories, stepped with LT / RT (Z / C).

| Section | Tabs (page) |
|---|---|
| Character | Equipment (Character), Inventory, Status (Respec and Covenants, switched on the page), Builds (Planner), Appearance |
| World | Warp (Bonfires), Map, Lords (Bosses), Merchants |
| Codex | Wiki, Lore, Questlines (three views of the Codex page) |
| Journey | Overview, Timeline, Achievements (views of the Journey page), Gallery |
| Multiplayer | Co-op (Multiplayer), PvP Arena (PvP, put off) |
| System | Options (Settings), Restore Points (Saves), Quit |

The quick menu (Start on a pad, Tab, or the emblem) is a strip of section marks with the chosen section's name under it; it jumps between sections from anywhere and is the way in over a running game, where the bonfire and Multiplayer are not offered. Search is its last entry. `UI/Shell/Sections.cs` holds the map; the flat page list in `LauncherRoot.Pages` is unchanged, so `DSC_PAGE=<page>` and `GoToPage(name)` work as before.

Each page darkens the backdrop by its own amount, so busy pages stay readable. Pages slide and fade in. With **Reduce motion** on, they only fade.

## Look

- **Type.** EB Garamond in mixed case for everything: menus, headings (title case over a thin rule), labels, values and italic notes, as the games set their menus. No letter-spaced capitals; Cinzel is kept for the wordmark alone (`LauncherTheme.Wordmark`: the title screen, the bonfire menu, the travel curtain, the setup wizard). `UI/Shell/MenuType.cs` turns any label or button text still written in capitals into title case when it enters the tree or changes; meta `keep_caps` opts a control out.
- **Widgets.** `UI/Shell/MenuWidgets.cs`: a toggle is a text row ending in a diamond (lit gold when on, hollow when off), a drop-down is a value on a thin underline with the ember glow when chosen, a text field a dark well on the same underline. The selected row or tab glows (`MenuStyle.Glow`), it is never a filled button.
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
- `DSC_SKIP_INTRO=1` skips the title screen; `DSC_SHOW_TITLE=1` shows it whatever Settings say.
- `DSC_HOME_VIEW=travel` opens Home on the world choice; `DSC_PREVIEW_QUICK=1` (or a section name) opens the quick menu.
- `DSC_INV_CATEGORY=<category>` / `DSC_INV_FILTER=ds1|ds2|ds3` open Character > Inventory (`DSC_PAGE=Inventory`) on that category and world.
- `DSC_INV_MODEL=<item name or id>` (with `DSC_PAGE=Inventory`) selects that item once the saves are read and opens its 3D model gallery (the Codex's stage). Exact name first, then a name containing it; combine with `DSC_INV_CATEGORY` / `DSC_INV_FILTER` to pick the world.
- `DSC_INV_SEARCH=<words>` opens Inventory with that search typed (the first match is selected, with its "Where to get it").
- `DSC_PAGE=Covenants` opens Character > Covenants. `DSC_COVENANTS_OPEN=dsr,ds2,ds3` opens those worlds' covenant progress; `DSC_COVENANT_DSR|DS2|DS3=<id>` shows that covenant id (the table's `covenant_id`) instead of the one read from the save, for screenshots only.
- `DSC_PREVIEW_CURTAIN=1` shows the travel curtain without launching anything.
- `DSC_MAP_WORLD=dsr|ds2|ds3` opens the Map page on that world; `DSC_MAP_MINIMAP=1` turns its minimap on. `DSC_MAP_CHECKLIST=1` opens the checklist (lords and bonfires left per area), `DSC_MAP_AREA=<area>` picks an area, `DSC_MAP_ROUTES=1` shows the schematic, `DSC_MAP_TILT=0|1` the flat or the 3D (tilted relief) look. `DSC_MAP_ZOOM=<pixels per metre>` zooms the real map (after `DSC_MAP_AREA`'s glide). `DSC_MAP_EXPLORE=1` opens Explore (the fly-through) on the area in view, `DSC_MAP_EXPLORE_CAM="x,y,z,yaw,pitch"` places its camera, `DSC_MAP_DATA=<map folder>` reads the level files from there. `dsc map dsr` builds Lordran's map first.
