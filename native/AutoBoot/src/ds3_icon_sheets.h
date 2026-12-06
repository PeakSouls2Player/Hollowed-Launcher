#pragma once
// [ds3_icons] (DS3 only, 2026-11-16): more inventory icon cells for ported items. Research, addresses and the GearPort
// contract: docs/research/ds3-icon-sheets.md.
//
// DS3 1.15.2 turns an iconId into a menu icon in one place, MakeIconSpec (0x140A45CB0, 12 callers, the only code that
// reads the layout statics at 0x1445BEFB0):
//   cat = id / 1000 (0-9, anything else = no icon); cats 0-7 use 160 x 160 cells, 12 columns (144 per sheet), cats 8-9
//   26 x 26 cells, 78 columns; n = id % 1000; sheet = n / 144; frame = cat * 10 + sheet + 1;
//   rect = ((n % 144) % 12 * 160, (n % 144) / 12 * 160, +160, +160).
// The menu's IconImage clip (Share_IconImage_Item, 91 frames, in all 27 menu gfx) shows on frame F a child "FrameF" that
// places the imported image MENU_DummyIcon_{key} (key = cat * 1000 + sheet), and the native side sets that child's
// scrollRect to the rect, in pixels of the bound texture MENU_Icon_{key}. The exe binds only 17 keys (0x140E5DB90), and
// the clip has a FrameF child only for those 17, so a new sheet would need new exports and children in every gfx.
//
// What this hook does instead: iconIds 20000 .. 22339 (no param of the installed build uses 20000+; MakeIconSpec gives
// them no icon) are routed to EXTENSION ROWS 12-24 of the 15 stock 160 px sheets, below their 12 x 12 grid: the same
// frame and image as the stock sheet, a scrollRect at y >= 1920. GearPort only has to make a host sheet 2048 x 4096 and
// paint the cells there. Every other id goes to the game's own code unchanged.
#include <cstdint>

#include "games.h"

namespace autoboot {
namespace ds3_icon_sheets {

// What MakeIconSpec writes (0x38 bytes, OBSERVED in its stores): frame, then the rect, then the knowledge-picture fields
// (+0x18 dummy image name, +0x20, +0x28 texture name format, +0x30 id), all zero for a grid icon.
struct IconSpec {
    int32_t frame;
    int32_t x0, y0, x1, y1;
    int32_t pad14;
    uint64_t q18, q20, q28;
    int32_t d30;
    int32_t pad34;
};
static_assert(sizeof(IconSpec) == 0x38, "IconSpec must match DS3's 0x38-byte icon spec");

constexpr int kCell = 160;           // px, cats 0-7 (static 0x1445BEFB0 / B2)
constexpr int kCols = 12;            // cells per row (static 0x1445BEFB4)
constexpr int kPerSheet = kCols * kCols;  // 144: the stock grid, rows 0-11
constexpr int kFirstExtRow = 12;     // first extension row: y = 1920
constexpr int kExtRows = 13;         // rows 12-24: y 1920 .. 4000, inside a 2048 x 4096 texture
constexpr int kExtPerSheet = kExtRows * kCols;  // 156
constexpr int kRangeFirst = 20000;   // the reserved iconId range (docs/research/ds3-icon-sheets.md)

// The host sheets in the order the reserved range fills them: the 15 stock 160 px sheets the exe binds (08000 / 09000 are
// the 26 px status strips and are left out). Key = cat * 1000 + sheet, texture MENU_Icon_{key:D5}.
constexpr int kHostKeys[] = {0, 1, 1000, 1001, 1002, 2000, 3000, 3001, 3002, 3003, 4000, 4001, 5000, 6000, 7000};
constexpr int kHostCount = static_cast<int>(sizeof(kHostKeys) / sizeof(kHostKeys[0]));
constexpr int kRangeCount = kHostCount * kExtPerSheet;  // 2340
constexpr int kRangeLast = kRangeFirst + kRangeCount - 1;  // 22339

// The IconImage clip frame that shows MENU_DummyIcon_{key}.
constexpr int FrameOfKey(int key) { return (key / 1000) * 10 + key % 1000 + 1; }

// Where a reserved id lives: host sheet key, row (12-24) and column (0-11). False outside the range.
struct ExtCell { int key, row, col; };
inline bool LocateExtended(int iconId, ExtCell& out) {
    if (iconId < kRangeFirst || iconId > kRangeLast) return false;
    int k = iconId - kRangeFirst, h = k / kExtPerSheet, c = k % kExtPerSheet;
    out = {kHostKeys[h], kFirstExtRow + c / kCols, c % kCols};
    return true;
}

// The spec this hook writes for a reserved id (false = not ours: the game's own function decides).
inline bool MapExtended(int iconId, IconSpec& s) {
    ExtCell e{};
    if (!LocateExtended(iconId, e)) return false;
    s = IconSpec{};
    s.frame = FrameOfKey(e.key);
    s.x0 = e.col * kCell;
    s.y0 = e.row * kCell;
    s.x1 = s.x0 + kCell;
    s.y1 = s.y0 + kCell;
    return true;
}

// The game's own mapping (MakeIconSpec), for tests and the doc: false = no icon (zero spec).
inline bool StockSpec(int iconId, IconSpec& s) {
    s = IconSpec{};
    if (iconId < 0) return false;
    int cat = iconId / 1000;
    if (cat > 9) return false;
    int cell = cat <= 7 ? 160 : 26, cols = cat <= 7 ? 12 : 78, n = iconId - cat * 1000;
    int sheet = n / (cols * cols), rem = n % (cols * cols);
    s.frame = cat * 10 + 1 + sheet;
    s.x0 = (rem % cols) * cell;
    s.y0 = (rem / cols) * cell;
    s.x1 = s.x0 + cell;
    s.y1 = s.y0 + cell;
    return true;
}

// [ds3_icons] stock_spec (2026-12-06, on with the hook unless stock_spec = 0): the spec of a STOCK cats 0-7 icon is written
// the way MapExtended writes an extension cell's, i.e. into a fresh zeroed IconSpec with the game's own values. MakeIconSpec
// never stores +0x14 / +0x34 (its stores: +0 +4 +8 +0xC +0x10 +0x18 +0x20 +0x28 +0x30), so they keep what its caller put
// there, while this hook's specs carry 0. In game (boots ic4 11-16, isf1b 12-06) hook-written cells draw at the texture's
// own pixels on 3072 / 4096-tall sheets, but the game's stock cells on the same sheets draw as if the sheet were 2048 tall
// (squashed, the red "Dummy" placeholder cell under the Estus Flask). True when `s` is to replace the game's result: a
// cats 0-7 id whose game spec equals the model (frame, rect, zero knowledge fields); false leaves the game's spec as it is.
inline bool SameIconFields(const IconSpec& a, const IconSpec& b) {
    return a.frame == b.frame && a.x0 == b.x0 && a.y0 == b.y0 && a.x1 == b.x1 && a.y1 == b.y1 && a.q18 == b.q18 &&
           a.q20 == b.q20 && a.q28 == b.q28 && a.d30 == b.d30;
}
inline bool RewriteStock(int iconId, const IconSpec& game, IconSpec& s) {
    if (iconId < 0 || iconId >= 8000) return false;
    IconSpec model;
    if (!StockSpec(iconId, model) || !SameIconFields(game, model)) return false;
    s = model;  // StockSpec starts from IconSpec{}: +0x14 / +0x34 are 0
    return true;
}

// MakeIconSpec's start, unique in DS3 1.15.2 (0x140A45CB0): push rdi; mov r9d,edx; mov rdi,rcx; test edx,edx; js;
// cat = id / 1000 (magic 0x10624DD3); js; cmp esi,7; jle <cats 0-7>; cmp esi,9; jg.
constexpr const char* kMakeIconSpec =
    "40 57 44 8B CA 48 8B F9 85 D2 0F 88 ?? ?? ?? ?? B8 D3 4D 62 10 48 89 5C 24 10 48 89 74 24 18 41 F7 E9 8B F2 "
    "C1 FE 06 8B C6 C1 E8 1F 03 F0 0F 88 ?? ?? ?? ?? 83 FE 07 0F 8E ?? ?? ?? ?? 83 FE 09 0F 8F";
constexpr int kJleRelOffset = 0x39;  // rel32 of "jle <cats 0-7>" in the pattern; the jump ends at +0x3D
// The cats 0-7 branch (0x140A45D7F): mov r8d,[cols]; ...; movsx r9d,word [cellW]; ...; movsx ecx,word [cellH].
constexpr const char* kSmallBranch =
    "44 8B 05 ?? ?? ?? ?? 8B C6 41 8B C8 69 C0 E8 03 00 00 44 2B C8 41 8B C1 44 0F BF 0D ?? ?? ?? ?? 41 0F AF C8 99 "
    "F7 F9 0F BF 0D ?? ?? ?? ??";

// Off with [ds3_icons] enabled = 0; otherwise starts a thread that finds and checks MakeIconSpec and hooks it (DS3 only).
// Any failed check is logged and leaves the game's own icons.
void Start(GameId game);

// The checks and the hook on a given MakeIconSpec (tests call this on a copy of the real bytes). Returns true when hooked.
bool InstallAt(uint8_t* makeIconSpec);

// stock_spec on / off (Start reads [ds3_icons] stock_spec, default 1; tests call this).
void SetStockSpec(bool on);

}  // namespace ds3_icon_sheets
}  // namespace autoboot
