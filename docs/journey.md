# Journey stats and achievements

The Journey page (top-level, after Bosses) shows the one character's road through the three worlds: trilogy totals, where they died, which lords cost the most, a timeline, and cross-game achievements.

## Where the numbers come from

Saves only keep running totals (deaths so far, play time, soul memory, defeat flags, lit bonfires), so the launcher keeps the history itself. `JourneyBook` (Launcher.Model/Journey) compares each read of a save with the previous one and writes what changed to `%LocalAppData%\DSCollection\journey.json`. It never writes a save.

- **When it reads.** After every roster refresh (launcher start, back from a game, Settings changes) through `LauncherRoot.RecordJourney`, and right after the save sync writes a save (`JourneyBaselineStep`, a pre-launch step after `SaveWriteStep`). The second read is marked `AfterSync`: souls and levels the sync wrote are not counted as earned, so moving the one character between worlds never inflates the totals.
- **Which slot.** The slot the launcher last synced the character into (`SaveSyncRecord`), otherwise the save and slot the launcher shows (`JourneySource`).
- **First read.** The save's history is carried in: play time, deaths, soul memory and lords count towards the totals, but no area, date or session can be named for it.
- **Play time.** Sum of play-time increases per world.
- **Deaths per area.** A save keeps only a death total, so deaths are attributed per session: to the area of the lord felled in that session (last in play order), else to the area the character was pushing into (latest lit bonfire or felled lord), else to the first bonfire lit that session. Exact per-death areas would need the in-game overlay to report each death.
- **Hardest lords.** Deaths counted in a lord's area up to and including the session they fell. A lord felled in a session without a death is a clean kill.
- **Souls earned.** Soul memory increase (DS2, DS3: exact). DSR keeps no soul memory: souls-held increase plus the cost of levels bought (community formula), shown with `~`.
- **Restored or replaced saves.** Play time or deaths going down, or another name in the slot, start a new baseline: nothing negative is counted and the totals keep what they had.
- **Lords or bonfires that appear with no play time** (a reader update that can now see them) join the totals but are not counted as that session's kills.
- **Bonfires.** DS2 and DS3 from their bonfire tables; DSR the 21 warp-menu bonfires its save keeps.

## Overview extras

- **The last thirty days:** play time per day as stacked columns, one colour per world (Lothric ember, Drangleic teal, Lordran moonlight; the backdrop glows are all orange, so the chart uses its own tints). A session counts on the day the launcher read the save after it.
- **Within reach:** the four unearned achievements closest to done (`JourneyBook.ClosestAchievements`).
- **Achievement toast:** when a read of the saves earns an achievement (back from a game, or the launcher opened over the game with the overlay), a card rises in the bottom-right corner for about five seconds; clicking it opens the Journey page. `JourneyBook.Recorded` carries each observation's new entries. `DSC_PREVIEW_JOURNEY_TOAST=1` shows one for screenshots.

## Achievements

`data/journey/achievements.tsv`: 42 achievements in five groups (Across the trilogy, Lothric, Drangleic, Lordran, The road). Kinds: `bosses` (a named set of `game:boss_id`), `boss_count`, `world_main` / `world_dlc` / `world_all`, `deaths`, `playtime_hours`, `soul_level`, `souls`, `bonfires`, `worlds` (sessions played in N worlds), `ngplus`, `flawless`. Titles and descriptions are the Collection's own, not the games' trophy text. An achievement is earned the first time a read satisfies it; the time is kept in the journal, and the timeline gets an entry.

Add one by adding a row; `JourneyTests.Shipped_achievements_parse_and_name_real_bosses` checks every boss id against data/bosses.

## Testing

`DSC_PAGE=Journey DSC_JOURNEY_VIEW=Overview|Timeline|Achievements` opens the page on a tab (with `DSC_SCREENSHOT` for a frame).

## One world (game switcher)

The row above the title picks THE TRILOGY (the page as described above) or one game; it follows the world chosen on Home, like Bosses and the Map, and picking a game here sets the shell's world. In one game the tabs are:

- **Progress:** lords and bonfires area by area from `WorldProgress` (the same checklist as the World map; DSR's bonfires are its 21 warp-menu ones), the Steam achievements closest to done, and a completion share: lords felled count for half, bonfires lit and the Steam achievements the save can show for a quarter each (a part with nothing to count is left out and the others weigh more).
- **Timeline:** that world's entries only.
- **Steam achievements:** the game's own list (`data/journey/steam-achievements.tsv`, 122 in all, names and global percentages from Steam), read from the save so Steam need not be online. 79 have a rule: boss flags, items carried or stored, bonfires lit, weapon upgrade (DSR: per infusion path), deaths, NG+. A rule whose note starts with `~` is a stand-in (e.g. the bells are counted when their boss falls) and the card says so. Endings show as "an ending was reached" because the save does not record which. The other 43 (full spell lists, covenants, NPC quests) are shown as not in the save. Earned ones are stamped in the journal (`steam:<game>:<api>`) on the read that first shows them, so a used-up item keeps it; a stamp on a later read toasts like the Collection's achievements.

`DSC_JOURNEY_WORLD=dsr|ds2|ds3|trilogy` opens the page on a world (with `DSC_JOURNEY_VIEW` for the tab). Tests: `SteamAchievementsTests`.

## Invasions

The Progress tab of each world lists four counts: invaded and won, invaded and lost, invaded and drove them out, invaded and fell (and DS3's co-op completions). They come from `GameCharacter.Pvp`, which only the DS3 reader fills: hosts felled as invader (PlayerGameData HostDefeatCount) and dark spirits felled (DarkSpiritDefeatCount), at save offsets inferred from The Grand Archives' DS3 CT (memory offset - 0x10, see `Ds3SlotLayout.RelHostDefeat`). Single source, and Michael's saves have no online play to check them against. No save keeps deaths in an invasion, and no DSR or DS2 counters have been found, so those show "not in the save" until the Collection's own multiplayer server counts the invasions played through it.
