# "Open launcher" in the game's start menu

Ask (Michael, 2026-10-30): no more View + Menu chord. When the game's own start menu (the one Start / Options opens)
is up, dscboot draws a small "Open launcher" plate next to it with a pad glyph and the F1 key cap; that pad button, or
a click on the plate, opens the launcher exactly like F1. Nothing happens while the menu is closed.

Code: `native/AutoBoot/src/launcher_entry.{h,cpp}` (detection), `overlay.cpp` (`EntryWanted`, `DrawEntry`,
`HandleToggles`, the click in `WndProc`).

## How "the start menu is open" is read

Each game ships MSVC RTTI. The start menu's class is found by its type descriptor name in the running image
(`.?AV<name>@@`), then its complete object locator (signature 1, offset 0, RVA of the type descriptor, RVA of itself),
then the vtable whose slot -1 points at that locator. Every slot of that vtable (until the first entry outside an
executable section) is swapped for a 26-byte thunk (`mov rax, &counter; lock inc [rax]; mov rax, original; jmp rax`:
only rax and the flags change, both free at function entry). The menu counts as open while those counters move:
within `hold_ms` (250) of the last call. Slot 0 (the destructor) does not count.

Two guards keep the pad button from being taken in the world if a class turns out to run all the time: the signal is
trusted only after it has been quiet for 1.5 s once in the world, and a signal that never pauses for ten minutes is
ignored until it does.

No offsets: the names come from the executables themselves, so a patch that moves things keeps working as long as the
class keeps its name.

## Per game

| Game | Start menu class | Checked offline (exe mapped as a read-only image, nothing run) | Confidence |
|---|---|---|---|
| DS3 1.15.2 | `NewIngameTopMenuWindow@AppMenu` | vtable exe+0x28F34C8, 19 slots | Name: high that it is the in-game top menu window (`AppMenu` is DS3's new menu system; its siblings are `EquipTopMenuWindow`, `PlayerStatusMenu`, `TitleTopDialog`). Behaviour (calls only while open, and whether it keeps running inside Equipment / Status): needs the probe |
| DSR | `FrpgMenuDlgStartTab@NS_FRPG` | vtable exe+0x13ADE30, 49 slots | Medium: the start menu is a tab strip in DS1; `FrpgMenuDlgTab` / `FrpgMenuDlgCommonTab` are the other tab dialogs. Needs the probe |
| DS2 SotFS | `FeSceneInGameMenu` | vtable exe+0x10B3D80, 13 slots | Medium-low: the in-game menu scene of DS2's Fe UI; a scene may be kept and updated while hidden, which the quiet guard would catch (the entry then never shows). Needs the probe |

The DS3 MenuMan static (exe+0x4763258) was looked at first. The public facts about it are `+0x250` (write 1: quit to
title) and `+0x54` bit 0 (show the mouse cursor, a control the practice tool sets, not a state). The Grand Archives
DS3 table reads `[[NewMenuSystem]+0x50]` as the current top dialog (it compares it with the level-up dialog's vtable;
NewMenuSystem by AOB `48 8B 05 ?? ?? ?? ?? 48 85 C0 74 ?? 80 B8 ?? ?? ?? ?? ?? 0F 95 C0 C3`). That is a fallback for
DS3 if the vtable signal misbehaves: "top dialog's vtable is `NewIngameTopMenuWindow`". No MenuMan menu-state field
is published for DSR or DS2.

## Pad button

L3 (`LS`, the left stick click), configurable. None of the three start menus' top level uses L3 as far as known
(DS3 and DSR use the sticks there only to move; DS2's menu likewise). Only acted on while the menu signal is up, so L3
keeps its job in the world. Still to confirm on a real pad in each game's menu: that L3 does nothing in the menu.

## Probe

`[launcher_entry] probe = 1` in `dscboot-local.ini` next to dscboot.dll (the launcher rewrites `dscboot.ini` before
every start and never touches that file). Extra classes are then watched too (`ds3_probe`, `dsr_probe`, `ds2_probe`),
and once a second the log lists every watched class's per-slot call counts while they move:

```
launcher_entry: NewIngameTopMenuWindow@AppMenu: vtable exe+0x28f34c8, 19 slots, watched (start menu)
launcher_entry: probe NewIngameTopMenuWindow@AppMenu 3:+60 7:+60
launcher_entry: start menu open
```

What a real run must check, per game: open and close the start menu a few times, go into a submenu and back, rest at
a bonfire, open a shop or level-up dialog. The log must show "start menu open" / "closed" in step with the menu and
nothing in the world; slot counts should only move with the menu up. If a slot runs all the time, add it to
`ignore_slots`; if the class is wrong, set `<game>_classes` to the right one from the probe list. Also check: the
plate's place next to each menu (`x`, `y` as screen fractions, default 0.04 / 0.30), the click reaching the plate
and not the menu, and that no game reacts to the vtable swap (DS3 and DSR are Arxan-protected; `.rdata` is not known
to be checked, but this is the first vtable change there).
