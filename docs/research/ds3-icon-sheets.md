# DS3: more inventory icon cells (dscboot `[ds3_icons]`)

2026-11-16. Static analysis of `DarkSoulsIII.exe` 1.15.2 (Steam, 88,960,032 bytes, image base 0x140000000), read only,
with capstone + pefile, and of the menu `.gfx` files in `BonfireCollection\data\ds3\menu` (read only). Nothing here was
run in the game yet: see "Verified statically / to verify in game".

## Result in one paragraph

DS3 already computes the frame and the cell rectangle of an icon generically from the iconId (one function,
`MakeIconSpec`). What limits icons to 17 sheets is the menu side: the exe binds 17 textures by export name into each
menu movie, and the menu's icon clip has a child for only those 17 frames. Adding *new* sheets therefore needs edits to
all 27 menu `.gfx` files (new image exports, AS3 classes, clip children), not only an exe hook. Instead, dscboot routes
a reserved iconId range (**20000-22339**) to **extension rows 12-24 of the 15 stock 160 px sheets**: same frame, same
bound texture, a cell rectangle below the stock 12 x 12 grid. GearPort only has to make a host sheet 2048 x 4096 and
paint the cells there. No gfx edit, no new binding.

## How DS3 draws an item icon (addresses, DS3 1.15.2)

| What | Address | Evidence |
|---|---|---|
| `MakeIconSpec(IconSpec* out, int iconId)` | 0x140A45CB0 (0x14E bytes) | disassembly; 12 call sites (0x140A459AB, 0x140A45BB4, 0x140A45C9A, 0x140A45E0A, 0x140C00862, 0x140C00A60, 0x140C00B6A, 0x140C09CDD, 0x140C09D59, 0x140C0A043, 0x140C0A085, 0x140C0CDD4); e.g. inventory list 0x140A87F9B -> 0x140C16110 -> 0x140A45C90 -> here |
| layout statics | 0x1445BEFB0 int16 cellW = 160, +2 cellH = 160, +4 int32 cols = 12; +8 cellW = 26, +0xA cellH = 26, +0xC cols = 78 | file bytes `a0 00 a0 00 0c 00 00 00 1a 00 1a 00 4e 00 00 00`; only xrefs are MakeIconSpec's 4 loads (0x140A45CF6, 0x140A45D0E, 0x140A45D1D for cats 8-9; 0x140A45D7F, 0x140A45D97, 0x140A45DA6 for cats 0-7) |
| `SetIcon(clip, IconSpec*)` | 0x140A3D030 | gets child "IconImage" (0x1428ACE90); frame > 0 and a valid rect: goto frame (0x140A51350 -> 0x140A510C0), find child `"Frame%d"` (0x1428ACEA0) of IconImage, recurse into it with frame 0 + the rect -> 0x140E65870 sets that child's **scrollRect** (pixels x 20 twips, 0x141BFB2B0) |
| knowledge (detail) spec | 0x140A45BD0 | any id >= 0: spec+0x18 = "MENU_DummyItemKnowledgeIcon", +0x28 = "MENU_Knowledge_%05d" (statics 0x14478CD90 / 0x14478CE70, set at 0x1426827B4 / 0x142682784), +0x30 = id; bound per draw through SprjScaleform (0x140E4DD20) |
| menu movie load + sheet binds | 0x140E5DB90 (callers 0x140E5A874, 0x140E5B6A2) | movie cache at this+0x9A8 (0x140E58EA0); on a fresh load and when 0x140764170() is true, 17 unrolled pairs 0x140E5DFEA .. 0x140E5E47B |
| find texture by name | 0x140E60160 (this, char* name) | ScaleformTexRepository singleton [0x1447983B8] lookup 0x140E48280, else create via [this+0x980] vf+0x128 + 0x140E48980 |
| bind texture to export | 0x140E5F650 (this, MovieRef*, char* dummyName, tex) -> 0x140E5F5D0 | movieDef vf+0xD8(dummyName) = resource by export name; if it is an image resource (vf+0x10 & 0xFF00 == 0x100) and holds another image, 0x140E5B1F0 swaps in the texture. Consumes (unrefs) the MovieRef |
| sheet names | "MENU_Icon_00000" 0x142990B78 ... "MENU_DummyIcon_09000" 0x142990E08 | 17 pairs: 00000 00001 01000 01001 01002 02000 03000-03003 04000 04001 05000 06000 07000 08000 09000; no other xref, no format string builds these names |

`MakeIconSpec`, exactly (verified by running the copied bytes, see the test):

```
if id < 0 or id/1000 > 9: spec = 0 (no icon)
cat = id / 1000;  n = id - cat*1000
(cell, cols) = cat <= 7 ? (160, 12) : (26, 78)
sheet = n / (cols*cols);  r = n % (cols*cols)
frame = cat*10 + sheet + 1
rect  = (r % cols * cell, r / cols * cell, + cell, + cell)      // pixels of the bound texture
```

So ids 0-7999 already address sheets 0-6 of every category (frames up to cat*10+7); ids >= 10000 draw nothing.

### The menu side (.gfx)

All 27 menu movies with item icons (`01_000_fe`, `01_012`, `01_032`, `01_040`, `01_041`, `02_000`, `02_010`, `02_011`,
`02_020`, `02_051`-`02_055`, `02_070`, `02_903`, `03_001`, `03_020`, `03_030`, `03_032`, `03_033`, `03_040`, `03_041`,
`03_043`, `03_050`, `04_000` and `win\04_000`) hold the same clip `Share_IconImage_Item_*`: 91 frames; frame F
has a child named `FrameF` only for the 17 stock keys (frames 1, 2, 11, 12, 13, 21, 31-34, 41, 42, 51, 61, 71, 81, 91), each a one-frame
sprite placing the imported image `MENU_DummyIcon_{key}` (SWF tag 1009 DefineExternalImage2; declared 160 x 160, 32 x 32
for 08000 / 09000). The movies are AS3 (FileAttributes 0x08); the DummyIcon names are SymbolClass exports and also AS3
classes in the DoABC block. Every other frame (e.g. 3 = key 00002, 35 = key 03004) is empty: an id there passes
MakeIconSpec and draws nothing. (Script: `clips.py` in the session scratchpad, not kept.)

### Why not new sheets (plan B, not built)

A new sheet key K (e.g. 00002, frame 3) would need, in **every** one of the 27 gfx: a DefineExternalImage2
`MENU_DummyIcon_K`, its SymbolClass export, an AS3 BitmapData class `MENU_DummyIcon_K` in the DoABC (ABC edit), a sprite
placing it, and a PlaceObject of that sprite named `FrameF` at frame F of the IconImage clip. The exe part is small (after
0x140E5DB90 returns a freshly loaded movie, call 0x140E60160 + 0x140E5F650 for K: both are null-safe and idempotent) and
MakeIconSpec needs no change for cats 0-7. It is a gfx/ABC writer job with 27 files of risk; extension rows give the
same capacity with none of it.

## What dscboot does (`native/AutoBoot/src/ds3_icon_sheets.{h,cpp}`)

- A MinHook detour on MakeIconSpec. For iconId 20000-22339 it writes the spec itself (frame of a stock 160 px sheet,
  rect in rows 12-24); every other id calls the game's function unchanged.
- Found by AOB (`kMakeIconSpec`, unique in 1.15.2); before hooking it checks the cats 0-7 branch the `jle` goes to
  (`kSmallBranch`) and reads the layout statics through it: they must be 12 columns of 160 x 160. Any failed check, a
  pattern found 0 or 2 times, or a MinHook error is logged (`ds3_icons: ...: off`) and the game keeps its own icons.
- `[ds3_icons] enabled = 0` in dscboot.ini turns it off; on by default for DS3 (the ids are unused by any param).
- Log: `ds3_icons: on: MakeIconSpec at ...`, then the first 6 mapped icons
  (`ds3_icons: icon 20000 -> frame 1 (MENU_Icon_00000) rect 0,1920-160,2080`).
- Test: `native/AutoBoot/test/ds3_icon_sheets_test.cpp` (build line at its top): the model, the range, the real
  MakeIconSpec bytes run in an executable page against the model for every id -1..10000, and the install's refusals
  and hook on that copy (63 checks).

## GearPort contract (`port-ds3-icons`)

**IconId range.** 20000 + k, k = 0 .. 2339. Free: `GearPort ds3-iconid-scan 20000 65535 --ds3-rows-reg
BonfireCollection\data\ds3-build\Data0.bdt` -> 0 cells (2026-11-16; 10000-19999 holds only SpEffectParam buff icons,
another namespace). Set the param's `iconId` (EquipParamWeapon / Protector / Accessory / Goods) to the id.

**Where id 20000 + k is drawn.** host = k / 156, c = k % 156, row = 12 + c / 12, col = c % 12;
cell = pixels (col * 160, row * 160) to (+160, +160) of texture `MENU_Icon_{host key:D5}`:

| host | key / texture | ids | | host | key / texture | ids |
|---|---|---|---|---|---|---|
| 0 | MENU_Icon_00000 | 20000-20155 | | 8 | MENU_Icon_03002 | 21248-21403 |
| 1 | MENU_Icon_00001 | 20156-20311 | | 9 | MENU_Icon_03003 | 21404-21559 |
| 2 | MENU_Icon_01000 | 20312-20467 | | 10 | MENU_Icon_04000 | 21560-21715 |
| 3 | MENU_Icon_01001 | 20468-20623 | | 11 | MENU_Icon_04001 | 21716-21871 |
| 4 | MENU_Icon_01002 | 20624-20779 | | 12 | MENU_Icon_05000 | 21872-22027 |
| 5 | MENU_Icon_02000 | 20780-20935 | | 13 | MENU_Icon_06000 | 22028-22183 |
| 6 | MENU_Icon_03000 | 20936-21091 | | 14 | MENU_Icon_07000 | 22184-22339 |
| 7 | MENU_Icon_03001 | 21092-21247 | | | | |

(`ds3_icon_sheets::kHostKeys`; 08000 / 09000 are never hosts.)

**The file.** `menu\01_common.tpf.dcx`, the same texture names (no new textures). A host sheet that gets any extension
cell becomes **2048 x 4096** (rows 12-24 end at y = 4000); its rows 0-11 (y < 1920) stay exactly as they are (vanilla
or run 22 cells); the strip x 1920-2047 and y 4000-4095 is unused. Same encoding as the other sheets: format 102 (DX10
BC7), 1 mip, flags of MENU_Icon_01000. Fill hosts in table order and extend only those used (each costs 8 MB of BC7).
Note: the installed build already has 02000 at 2048 x 3072 and 03003 at 2048 x 2560 (Ds3Icons doubles the height); as
hosts they go to 4096.

**Detail picture.** As for every item: `menu\knowledge\menu_knowledge_{id:D5}.tpf.dcx` holding `MENU_Knowledge_{id:D5}`
(e.g. menu_knowledge_20000); the knowledge path takes any id >= 0.

**Without the hook** (DLL off, `enabled = 0`, a check failed, another game version): ids 20000+ draw no grid icon (stock
MakeIconSpec gives cat 20 > 9 an empty spec); the detail picture still shows; nothing else changes and nothing crashes.
Extended sheets without the hook are harmless (rows 12+ are never addressed).

## Verified statically / to verify in game

Verified statically: the id -> frame/rect function and its statics (the copied bytes give the model's output for every
id -1..10000); the 17 binds and the bind mechanism (export name -> image swap); the 27 clips and their 17 children; the
AOB patterns are unique in the 1.15.2 image; the hook's checks, detour and trampoline (on the copied bytes); 20000+ is
unused by every param of the installed build; dscboot builds with the hook.

To verify in game (the caller's boot): (1) the log shows `ds3_icons: on`; (2) with a host sheet extended to 4096 and an
item set to an id in the range, its icon shows in the inventory list, the equipment slot and its list, the item box,
shops, the pickup popup and the quantity box, and its detail picture shows; (3) stock icons are unchanged; (4) no
hitch opening the inventory (one extra 8 MB texture per host).

## Risks

- **Texture height 4096 is not yet seen drawn.** The scrollRect is in pixels of the bound texture, so the image is
  drawn at the texture's own size (a 2048 px sheet shows cell 143 at 1760,1760 while the import declares 160 x 160), and
  run 22 installed 02000 at 2048 x 3072. But no cell below y = 1920 has been drawn yet. If DS3 / Scaleform clamps the
  image, the fallback is the same hook with a wider sheet (4096 x 2048, columns 12-24) or plan B.
- **Another icon path** that maps ids itself would draw nothing for 20000+. Only MakeIconSpec reads the layout statics,
  and the 12 callers cover lists, slots, details and shops; the HUD quick slots and the pickup popup are worth a look.
- **Arxan.** The detour sits on DS3 .text code like dscboot's other DS3 hooks; MakeIconSpec is called only from menus.
- **Game version.** The pattern and the 12 / 160 check pin 1.15.2's layout; another version logs `off` and keeps stock icons.
- The cats 8-9 layout is 26 px, 78 columns (static), not the 32 px / 64 columns GearPort's diagnostic boot inferred for
  08000 / 09000; irrelevant here (never hosts), noted for the spell-look work.
