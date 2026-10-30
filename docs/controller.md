# Controller support

The launcher is built controller first. Mouse and keyboard still work everywhere; the Codex reads best with a mouse but
every part of it can be reached with a pad.

| Button (Xbox / PlayStation) | Keyboard | Does |
|---|---|---|
| A / Cross | Enter | Select, confirm |
| B / Circle | Esc | Back: closes what the page has open, then goes to Home. On Home over a game: back to the game |
| X / Square, Y / Triangle | X, Y | Page actions named in the prompt bar (Home: Classic play, Equipment; Equipment: Remove, Change body, Inspect; map: floors; Codex: Y search, X previous page or show all lore) |
| LB / RB (L1 / R1) | Q / E | Top bar sections (Home, Character, World, Journey, Codex, Online, Settings) |
| LT / RT (L2 / R2) | Z / C | The section's tabs (Equipment / Planner, Bonfires / Map / Bosses, Options / Saves), or the page's own tabs (Codex, Journey) |
| D-pad, left stick | Arrows | Move focus; held, it repeats |
| Right stick | Wheel | Scroll the list or text around the focus; turns and zooms the 3D character; zooms the real map |
| Menu / Options | F10 | Settings |
| View / Create | F1 | In game: back to the game |

In the game itself (dscboot): F1 brings the launcher over the game anywhere in the world. On a pad, open the game's own
start menu (Start / Options) and press L3 (left stick click): an "Open launcher" plate with the L3 glyph and the F1 key
cap sits beside the menu while it is up, and can be clicked too. L3 keeps its normal job everywhere else; there is no
button chord. How the start menu is detected: docs/research/launcher-entry.md.

How it is put together (src/DSCollection.Launcher/UI/Shell/Pad, UI/LauncherRoot.Pad.cs):

- `PadInput` registers the actions, tracks the device last used (the cursor hides while the pad drives), repeats held
  directions, scrolls with the right stick, and makes every button, slider and list focusable as it enters the tree
  (except the top bar's, which the bumpers drive, and anything with meta `pad_skip`). When the pad is used and nothing
  on the page has focus, the page's first control gets it (`IPadPage.PadFocus` overrides that).
- `PromptBar` is the strip under the pages naming what each button does now, drawn for the device in use (`PadGlyph`).
- `FocusFrame` is the gold corner frame that glides to the focused control.
- Pages opt in with small interfaces, in their own `*.Pad.cs` partial files: `IPadHints` (prompts), `IPadActions` (X / Y),
  `IPadTabs` (LT / RT inside the page), `IPadStick` (right stick), `IPadPage` (where focus lands).

Testing without a pad: `DSC_PAD_SCRIPT="rb,rt,down,a"` presses pad buttons one by one after `DSC_PAD_SCRIPT_DELAY`
seconds (default 4) and logs the page and focus after each; combine with `DSC_SCREENSHOT`.
