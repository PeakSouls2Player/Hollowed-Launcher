#include "codex_item.h"

#include <cstdint>
#include <cstring>

#include "codex_link.h"
#include "launcher_entry.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace codexitem {
namespace {

constexpr uintptr_t kMenuDialog = 0x2080, kDialogCount = 0x140, kDialogIndex = 0x144, kDialogList = 0x6c8;
constexpr uintptr_t kDs3Grid = 0x90;
constexpr uintptr_t kListBegin = 0x10, kListEnd = 0x18, kEntrySize = 0xB0, kEntryId = 0x3c;

// The item pages, most specific first. GaitemBaseChangeDstSelectMenu derives from GaitemSelectMenu (same dialog at
// +0x2080; 1.15.2 vtable exe+0x28fe418) and is watched in case an equipment list uses it.
constexpr const char* kMenus[] = {"GaitemInventoryMenu@AppMenu", "GaitemSelectMenu@AppMenu",
                                  "GaitemBaseChangeDstSelectMenu@AppMenu"};

// The highlighted entry's id; on failure, why (for the log).
const char* ReadHighlighted(uintptr_t menu, int& index, uint32_t& id, int& count, int& entries) {
    uintptr_t dialog = 0, list = 0, begin = 0, end = 0;
    count = entries = -1;
    if (!ReadPtr(menu + kMenuDialog, dialog) || !dialog) return "no dialog";
    if (!ReadI32(dialog + kDialogIndex, index) || !ReadI32(dialog + kDialogCount, count)) return "dialog unreadable";
    if (!ReadPtr(dialog + kDialogList, list) || !list) return "no list";
    if (!ReadPtr(list + kListBegin, begin) || !ReadPtr(list + kListEnd, end) || !begin || end < begin) return "list unreadable";
    if ((end - begin) % kEntrySize != 0 || (end - begin) / kEntrySize > 4096) return "list size odd";
    entries = static_cast<int>((end - begin) / kEntrySize);
    // A closing menu empties its list or its count first; the cursor must lie in both.
    if (index < 0 || index >= entries || index >= count) return "cursor outside the list";
    if (!SafeRead(reinterpret_cast<void*>(begin + index * kEntrySize + kEntryId), &id, sizeof(id))) return "entry unreadable";
    return nullptr;
}

// ---- DSR (codex_item.h): the highlighted row, read as the game reads it.

// The item lists: Inventory and the Equipment lists, all of FrpgMenuDlgEquipList's kind (Inventory derives from it;
// launcher_entry watches them). Spells (FrpgMenuDlgEquipMagicList) are another kind and are not here.
constexpr const char* kDsrMenus[] = {"FrpgMenuDlgInventory@NS_FRPG", "FrpgMenuDlgEquipListCommon@NS_FRPG",
                                     "FrpgMenuDlgEquipList@NS_FRPG"};
// The list (exe+0x635f6c, the Equipment list's selected-entry reader; Inventory's item menu exe+0x6aae99 reads the
// same): row = int [list+0x214] (first row shown) + int [list+0x21c] (the cursor); order = [[list+0x270]+8] (i32 per
// row); slots = [[list+0x268]+8 .. +0x10] (i32 per order index: an inventory index, < 0 for an empty row).
// The list's first row shown is +0x21c and the cursor's row on screen +0x214, rows shown +0x208 (exe+0x637580, which
// puts a chosen item on screen: top = index, row 0; or, near the end, top = rows - shown). Their sum is the index.
constexpr uintptr_t kDsrTop = 0x21c, kDsrCursor = 0x214, kDsrShown = 0x208, kDsrSlots = 0x268, kDsrOrder = 0x270;
// The inventory: [[GameDataMan]+0x10]+0x280 (EquipInventoryData, read through exe+0x638910): count +0x130, first
// part's length +0x140, entries of 0x1c bytes at [+0x150] (first part) or [+0x158] (the rest, same index);
// id = [entry+0] | [entry+4] (category in the top nibble: 0 weapon, 1 armor, 2 ring, 4 goods).
constexpr const char* kDsrGameDataPattern = "48 8B 05 ?? ?? ?? ?? 48 8B 48 10 48 81 C1 80 02 00 00";
constexpr uintptr_t kDsrInventory = 0x280, kDsrInvCount = 0x130, kDsrInvSplit = 0x140, kDsrInvFirst = 0x150,
                    kDsrInvRest = 0x158, kDsrInvEntry = 0x1c;

uintptr_t g_dsrGameData = 0;  // the address of the GameDataMan pointer

// GameDataMan, found once (a few tries, 5 s apart): every match of the pattern must name the same static.
bool DsrStatics(ULONGLONG now) {
    static int tries = 0;
    static ULONGLONG lastTry = 0;
    static bool failed = false;
    if (g_dsrGameData || failed || (lastTry && now - lastTry < 5000)) return g_dsrGameData != 0;
    lastTry = now;
    auto image = MainModule();
    auto m = FindAll(image, ParsePattern(kDsrGameDataPattern), 64);
    uintptr_t at = 0;
    for (auto* p : m) {
        uintptr_t r = reinterpret_cast<uintptr_t>(ResolveRelative(p, 3, 7));
        at = !at || at == r ? r : ~uintptr_t(0);
    }
    if (m.empty() || at == ~uintptr_t(0)) {
        if (++tries >= 6) {
            failed = true;
            Log("codex link: item (dsr): GameDataMan not found (%zu matches); no item plate", m.size());
        }
        return false;
    }
    g_dsrGameData = at;
    Log("codex link: item (dsr): GameDataMan at exe+0x%llx (%zu matches)",
        (unsigned long long)(at - reinterpret_cast<uintptr_t>(image.base)), m.size());
    return true;
}

// An Equipment list (not the Inventory) that is still up: DSR keeps the list's object alive, and called, under the
// Equipment page after an item was picked from it, with its "shown" word cleared (int [list+0x17c]: 1 while the list is
// on screen, 0 once it closed; nativeui run5, 2026-11-15, the object's bytes open and closed). The Inventory is a page of
// its own and is not judged by it.
bool DsrListShown(uintptr_t list, const char* cls) {
    if (!cls || !strstr(cls, "EquipList")) return true;
    int32_t shown = 0;
    return ReadI32(list + 0x17c, shown) && shown != 0;
}

// The live DSR item menu, if one is on screen.
uintptr_t DsrMenu(ULONGLONG now, const char*& cls) {
    for (const char* name : kDsrMenus) {
        uintptr_t menu = entry::ActiveObject(name, now);
        if (menu && DsrListShown(menu, name)) {
            cls = name;
            return menu;
        }
    }
    cls = nullptr;
    return 0;
}

// The highlighted row's item id, or why there is none.
const char* DsrHighlighted(uintptr_t list, int& row, int& slot, uint32_t& id) {
    int32_t top = 0, cursor = 0, index = -1, count = 0, split = 0;
    uintptr_t slots = 0, order = 0, begin = 0, end = 0, orderBegin = 0, man = 0, player = 0, base = 0;
    row = slot = -1;
    if (!ReadI32(list + kDsrTop, top) || !ReadI32(list + kDsrCursor, cursor)) return "list unreadable";
    if (!ReadPtr(list + kDsrSlots, slots) || !slots || !ReadPtr(list + kDsrOrder, order) || !order) return "no rows";
    if (!ReadPtr(slots + 8, begin) || !ReadPtr(slots + 0x10, end) || end < begin || (end - begin) % 4) return "rows unreadable";
    int rows = static_cast<int>((end - begin) / 4);
    row = top + cursor;
    if (rows == 0) return "empty list";
    if (rows > 4096 || row < 0 || row >= rows) return "cursor outside the list";
    if (!ReadPtr(order + 8, orderBegin) || !orderBegin || !ReadI32(orderBegin + row * 4, slot)) return "order unreadable";
    if (slot < 0 || slot >= rows || !ReadI32(begin + slot * 4, index)) return "order outside the list";
    if (index < 0) return "empty row";
    uintptr_t inv = 0;
    if (!ReadPtr(g_dsrGameData, man) || !man || !ReadPtr(man + 0x10, player) || !player) return "no player data";
    inv = player + kDsrInventory;
    if (!ReadI32(inv + kDsrInvCount, count) || !ReadI32(inv + kDsrInvSplit, split) || index >= count) return "not in the inventory";
    if (!ReadPtr(inv + (index < split ? kDsrInvFirst : kDsrInvRest), base) || !base) return "inventory unreadable";
    uint32_t category = 0, item = 0;
    uintptr_t entry = base + static_cast<uintptr_t>(index) * kDsrInvEntry;
    if (!SafeRead(reinterpret_cast<void*>(entry), &category, 4) || !SafeRead(reinterpret_cast<void*>(entry + 4), &item, 4))
        return "entry unreadable";
    id = category | item;
    return nullptr;
}

// While Inventory or an Equipment list is up: the highlighted row's item. Logs each change, and why an open list
// offers nothing (once per list and reason).
void DsrTick(GameId game, ULONGLONG now) {
    static uintptr_t lastMenu = 0, lastFailMenu = 0;
    static const char* lastFail = nullptr;
    static uint32_t lastId = 0xFFFFFFFF;
    static int lastRow = -2;
    if (!DsrStatics(now)) return;
    const char* cls = nullptr;
    uintptr_t menu = DsrMenu(now, cls);
    if (menu != lastMenu) {
        if (menu) Log("codex link: item menu %s at %p", cls, reinterpret_cast<void*>(menu));
        else Log("codex link: item menu closed");
        lastMenu = menu;
        lastId = 0xFFFFFFFF;
        lastRow = -2;
    }
    if (!menu) return;
    int row = -1, slot = -1;
    uint32_t id = 0xFFFFFFFF;
    const char* fail = DsrHighlighted(menu, row, slot, id);
    if (fail) {
        if (menu != lastFailMenu || fail != lastFail)
            Log("codex link: item menu %s: %s (row %d, slot %d)", cls, fail, row, slot);
        lastFailMenu = menu;
        lastFail = fail;
        lastRow = -2;
        return;
    }
    lastFailMenu = 0;
    lastFail = nullptr;
    if (row != lastRow || id != lastId) Log("codex link: item row=%d slot=%d id=0x%08X", row, slot, id);
    lastRow = row;
    lastId = id;
    if (id == 0xFFFFFFFF || (id & 0x0FFFFFFF) == 0x0FFFFFFF) return;
    codexlink::Offer(codexlink::Kind::Item, codexlink::ItemQuery(game, "any", static_cast<int>(id)), 300);
}


// ---- DS2 (codex_item.h): the highlighted cell of the Inventory grid.

// FeGroupInGameMenuInventory2 (launcher_entry watches it). From codex-links run 13d's dumps (cursor moved over items
// 0, 2, 3, 4) and the exe: the cursor is int [inv+0x20d8] (its FeItemSelectMenu base sits at +0x20a8); the list
// adapter InventoryItemList (vtable exe+0x10b1b08) is [inv+0x21f8]: count u64 [list+0x4038], entries of 8 bytes from
// list+0x30 rounded up to 4, a u16 bag slot first (exe+0x721f0, its GetItem).
constexpr const char* kDs2Inventory = "FeGroupInGameMenuInventory2";
constexpr uintptr_t kDs2Cursor = 0x20d8, kDs2List = 0x21f8, kDs2ListCount = 0x4038, kDs2ListEntries = 0x30;
// [inv+0x20d8] is the cursor's cell on the page shown (0..29), not in the list: the first row shown is [inv+0x2198] and
// the list index [inv+0x217c] (inventory-search run 8, 2026-11-14: a Left that scrolled read 19 / row 35 / 369 with 10
// columns). Before that, a scrolled grid read as its top page here.
constexpr uintptr_t kDs2Row = 0x2198, kDs2Columns = 10;

// The highlighted cell's index in the whole list.
bool Ds2Cursor(uintptr_t inv, int32_t& cursor) {
    int32_t cell = -1, row = 0;
    if (!ReadI32(inv + kDs2Cursor, cell) || !ReadI32(inv + kDs2Row, row) || cell < 0 || row < 0) return false;
    cursor = row * static_cast<int32_t>(kDs2Columns) + cell;
    return true;
}
// The bag: [[[[GameManagerImp]+0xa8]+0x10]+0x10]+0x10 (exe+0x3c2d0 -> 0x1abfb0 -> 0x1a6ca0), a slot <= 0xEFF is in it
// (exe+0x1b87b0), its entry is bag + (slot + 1) * 0x28 (ItemInventory2BagList, exe+0x1b2290), the item id at +0x14 and
// the upgrade at +0x24 (exe+0x36320). GameManagerImp by pattern (24 matches, one static: exe+0x16148f0).
constexpr const char* kDs2GameManagerPattern = "48 8B 05 ?? ?? ?? ?? 48 8B 90 A8 00 00 00";
constexpr uintptr_t kDs2BagEntry = 0x28, kDs2EntryId = 0x14;
constexpr uint16_t kDs2BagLast = 0xEFF;

uintptr_t g_ds2GameManager = 0;  // the address of the GameManagerImp pointer

bool Ds2Statics(ULONGLONG now) {
    static int tries = 0;
    static ULONGLONG lastTry = 0;
    static bool failed = false;
    if (g_ds2GameManager || failed || (lastTry && now - lastTry < 5000)) return g_ds2GameManager != 0;
    lastTry = now;
    auto image = MainModule();
    auto m = FindAll(image, ParsePattern(kDs2GameManagerPattern), 64);
    uintptr_t at = 0;
    for (auto* p : m) {
        uintptr_t r = reinterpret_cast<uintptr_t>(ResolveRelative(p, 3, 7));
        at = !at || at == r ? r : ~uintptr_t(0);
    }
    if (m.empty() || at == ~uintptr_t(0)) {
        if (++tries >= 6) {
            failed = true;
            Log("codex link: item (ds2): GameManagerImp not found (%zu matches); no item plate", m.size());
        }
        return false;
    }
    g_ds2GameManager = at;
    Log("codex link: item (ds2): GameManagerImp at exe+0x%llx (%zu matches)",
        (unsigned long long)(at - reinterpret_cast<uintptr_t>(image.base)), m.size());
    return true;
}

// The highlighted cell's item id, or why there is none. entry is the bag entry (for the log).
const char* Ds2Highlighted(uintptr_t inv, int& cursor, int& slot, uintptr_t& entry, uint32_t& id) {
    uintptr_t list = 0, gm = 0, a = 0, b = 0, inv0 = 0, bag = 0;
    uint64_t count = 0;
    uint16_t s = 0xFFFF;
    slot = -1;
    entry = 0;
    if (!Ds2Cursor(inv, cursor)) return "cursor unreadable";
    if (!ReadPtr(inv + kDs2List, list) || !list || !SafeRead(reinterpret_cast<void*>(list + kDs2ListCount), &count, 8))
        return "no list";
    if (count == 0) return "empty list";
    if (count > 4096 || cursor < 0 || static_cast<uint64_t>(cursor) >= count) return "cursor outside the list";
    uintptr_t entries = (list + kDs2ListEntries + 3) & ~uintptr_t(3);
    if (!SafeRead(reinterpret_cast<void*>(entries + static_cast<uintptr_t>(cursor) * 8), &s, 2)) return "entry unreadable";
    slot = s;
    if (s > kDs2BagLast) return "not in the bag";
    if (!ReadPtr(g_ds2GameManager, gm) || !gm || !ReadPtr(gm + 0xa8, a) || !a || !ReadPtr(a + 0x10, b) || !b ||
        !ReadPtr(b + 0x10, inv0) || !inv0 || !ReadPtr(inv0 + 0x10, bag) || !bag)
        return "no bag";
    entry = bag + (static_cast<uintptr_t>(s) + 1) * kDs2BagEntry;
    if (!SafeRead(reinterpret_cast<void*>(entry + kDs2EntryId), &id, 4)) return "bag entry unreadable";
    return nullptr;
}

// While Inventory is up: the highlighted item. Logs each change (with the bag entry's words, to check the id's place)
// and why an open grid offers nothing.
void Ds2Tick(GameId game, ULONGLONG now) {
    static uintptr_t lastMenu = 0, lastFailMenu = 0;
    static const char* lastFail = nullptr;
    static uint32_t lastId = 0xFFFFFFFF;
    static int lastCursor = -2;
    if (!Ds2Statics(now)) return;
    uintptr_t menu = entry::ActiveObject(kDs2Inventory, now);
    if (menu != lastMenu) {
        if (menu) Log("codex link: item menu %s at %p", kDs2Inventory, reinterpret_cast<void*>(menu));
        else Log("codex link: item menu closed");
        lastMenu = menu;
        lastId = 0xFFFFFFFF;
        lastCursor = -2;
    }
    if (!menu) return;
    int cursor = -1, slot = -1;
    uintptr_t bagEntry = 0;
    uint32_t id = 0xFFFFFFFF;
    const char* fail = Ds2Highlighted(menu, cursor, slot, bagEntry, id);
    if (fail) {
        if (menu != lastFailMenu || fail != lastFail)
            Log("codex link: item menu %s: %s (cursor %d, slot %d)", kDs2Inventory, fail, cursor, slot);
        lastFailMenu = menu;
        lastFail = fail;
        lastCursor = -2;
        return;
    }
    lastFailMenu = 0;
    lastFail = nullptr;
    if (cursor != lastCursor || id != lastId) {
        uint32_t w[10] = {};
        SafeRead(reinterpret_cast<void*>(bagEntry), w, sizeof(w));
        Log("codex link: item cursor=%d slot=%d id=%u (entry %08X %08X %08X %08X %08X %08X %08X %08X %08X %08X)", cursor,
            slot, id, w[0], w[1], w[2], w[3], w[4], w[5], w[6], w[7], w[8], w[9]);
    }
    lastCursor = cursor;
    lastId = id;
    if (id == 0 || id == 0xFFFFFFFF) return;
    codexlink::Offer(codexlink::Kind::Item, codexlink::ItemQuery(game, "any", static_cast<int>(id)), 300);
}

}  // namespace

void Tick(GameId game, ULONGLONG now) {
    static int lastIndex = -1;
    static uint32_t lastId = 0;
    static uintptr_t lastMenu = 0, lastFailMenu = 0;
    static const char* lastFail = nullptr;
    if (game == GameId::Ds2 && codexlink::Enabled()) {
        Ds2Tick(game, now);
        return;
    }
    if (game == GameId::Dsr && codexlink::Enabled()) {
        DsrTick(game, now);
        return;
    }
    if (game != GameId::Ds3 || !codexlink::Enabled()) return;
    uintptr_t menu = 0;
    const char* cls = nullptr;
    for (const char* name : kMenus)
        if ((menu = entry::ActiveObject(name, now)) != 0) {
            cls = name;
            break;
        }
    int index = -1, count = -1, entries = -1;
    uint32_t id = 0;
    const char* fail = menu ? ReadHighlighted(menu, index, id, count, entries) : "no menu";
    if (menu && menu != lastMenu) Log("codex link: item menu %s at %p", cls, reinterpret_cast<void*>(menu));
    lastMenu = menu;
    if (fail) {
        // Why an open item page offers nothing, once per page and reason.
        if (menu && (menu != lastFailMenu || fail != lastFail))
            Log("codex link: item menu %s: %s (index %d, count %d, entries %d)", cls, fail, index, count, entries);
        lastFailMenu = menu;
        lastFail = fail;
        if (lastIndex >= 0) Log("codex link: item menu closed");
        lastIndex = -1;
        return;
    }
    lastFailMenu = 0;
    lastFail = nullptr;
    if (count != entries && (index != lastIndex || id != lastId))
        Log("codex link: item menu %s: count %d, entries %d", cls, count, entries);
    if (index != lastIndex || id != lastId) Log("codex link: item idx=%d id=0x%08X", index, id);
    lastIndex = index;
    lastId = id;
    if ((id & 0x0FFFFFFF) == 0x0FFFFFFF) return;
    codexlink::Offer(codexlink::Kind::Item, codexlink::ItemQuery(game, "any", static_cast<int>(id)), 300);
}


// ---- The whole list (codex_item.h ReadList / SetCursor, for the inventory search).

namespace {

constexpr uintptr_t kDialogColumns = 0x148;

bool Ds3List(uintptr_t menu, ItemList& out, bool full) {
    uintptr_t dialog = 0, list = 0, begin = 0, end = 0;
    int32_t index = -1, count = 0, columns = 0;
    if (!ReadPtr(menu + kMenuDialog, dialog) || !dialog) return false;
    if (!ReadI32(dialog + kDialogIndex, index) || !ReadI32(dialog + kDialogCount, count)) return false;
    if (!ReadPtr(dialog + kDialogList, list) || !list) return false;
    if (!ReadPtr(list + kListBegin, begin) || !ReadPtr(list + kListEnd, end) || !begin || end < begin) return false;
    if ((end - begin) % kEntrySize != 0 || (end - begin) / kEntrySize > 4096) return false;
    int entries = static_cast<int>((end - begin) / kEntrySize);
    int n = count < entries ? count : entries;
    if (n <= 0 || index < 0 || index >= n) return false;
    ReadI32(dialog + kDialogColumns, columns);
    out.cursor = index;
    out.columns = columns >= 1 && columns <= 20 ? columns : 5;
    out.count = n;
    int32_t rowScroll = 0;  // the grid's first row shown (SetCursor)
    if (ReadI32(dialog + kDs3Grid + 0x2f8, rowScroll) && rowScroll >= 0) out.top = rowScroll;
    // Rows planned with (inv_search's PlanViewJump): more than any of its grids shows (Inventory 5, Equipment more; run 6:
    // planned with 5 in Equipment, the neighbour stayed on screen and the step did not scroll, so the cells stayed
    // stale). A neighbour planned below the screen is off it, and the game's own step scrolls the target in.
    out.rowsShown = 10;
    if (!full) return true;
    std::vector<uint8_t> raw(static_cast<size_t>(n) * kEntrySize);
    if (!SafeRead(reinterpret_cast<void*>(begin), raw.data(), raw.size())) return false;
    out.ids.resize(n);
    out.levels.assign(n, 0);
    for (int i = 0; i < n; i++) memcpy(&out.ids[i], raw.data() + i * kEntrySize + kEntryId, 4);
    return true;
}

bool DsrList(uintptr_t list, ItemList& out, bool full) {
    int32_t top = 0, cursor = 0, count = 0, split = 0;
    uintptr_t slots = 0, order = 0, begin = 0, end = 0, orderBegin = 0, man = 0, player = 0, first = 0, rest = 0;
    if (!ReadI32(list + kDsrTop, top) || !ReadI32(list + kDsrCursor, cursor)) return false;
    if (!ReadPtr(list + kDsrSlots, slots) || !slots || !ReadPtr(list + kDsrOrder, order) || !order) return false;
    if (!ReadPtr(slots + 8, begin) || !ReadPtr(slots + 0x10, end) || end < begin || (end - begin) % 4) return false;
    int rows = static_cast<int>((end - begin) / 4);
    if (rows <= 0 || rows > 4096 || top + cursor < 0 || top + cursor >= rows) return false;
    if (!ReadPtr(order + 8, orderBegin) || !orderBegin) return false;
    out.cursor = top + cursor;
    out.top = top;
    out.cursorRow = cursor;
    out.columns = 1;
    out.count = rows;
    int32_t shown = 0;
    out.rowsShown = ReadI32(list + kDsrShown, shown) && shown >= 1 && shown <= 40 ? shown : 4;
    if (!full) return true;
    if (!ReadPtr(g_dsrGameData, man) || !man || !ReadPtr(man + 0x10, player) || !player) return false;
    uintptr_t inv = player + kDsrInventory;
    if (!ReadI32(inv + kDsrInvCount, count) || !ReadI32(inv + kDsrInvSplit, split)) return false;
    if (count < 0 || count > 8192 || split < 0) return false;
    ReadPtr(inv + kDsrInvFirst, first);
    ReadPtr(inv + kDsrInvRest, rest);
    std::vector<int32_t> orderRows(rows), slotIndex(rows);
    if (!SafeRead(reinterpret_cast<void*>(orderBegin), orderRows.data(), rows * 4)) return false;
    if (!SafeRead(reinterpret_cast<void*>(begin), slotIndex.data(), rows * 4)) return false;
    // Both parts of the inventory at once (entries of 0x1c bytes; the rest part shares the index).
    int firstN = split < count ? split : count;
    std::vector<uint8_t> a(static_cast<size_t>(firstN) * kDsrInvEntry), b(static_cast<size_t>(count) * kDsrInvEntry);
    bool haveA = first && firstN > 0 && SafeRead(reinterpret_cast<void*>(first), a.data(), a.size());
    bool haveB = rest && count > split && SafeRead(reinterpret_cast<void*>(rest), b.data(), b.size());
    out.ids.assign(rows, 0xFFFFFFFF);
    out.levels.assign(rows, 0);
    for (int r = 0; r < rows; r++) {
        int slot = orderRows[r];
        if (slot < 0 || slot >= rows) continue;
        int index = slotIndex[slot];
        if (index < 0 || index >= count) continue;
        const uint8_t* e = index < split ? (haveA ? a.data() + index * kDsrInvEntry : nullptr)
                                         : (haveB ? b.data() + index * kDsrInvEntry : nullptr);
        if (!e) continue;
        uint32_t w[2];
        memcpy(w, e, 8);
        out.ids[r] = w[0] | w[1];
    }
    return true;
}

bool Ds2List(uintptr_t inv, ItemList& out, bool full) {
    int32_t cursor = -1;
    uintptr_t list = 0, gm = 0, a = 0, b = 0, inv0 = 0, bag = 0;
    uint64_t count = 0;
    if (!Ds2Cursor(inv, cursor)) return false;
    if (!ReadPtr(inv + kDs2List, list) || !list || !SafeRead(reinterpret_cast<void*>(list + kDs2ListCount), &count, 8))
        return false;
    // The cursor may sit on an empty cell of the last row (the grid's cells go on to the row's end; inventory-search run 9:
    // a Down from the row above the last read 379 of 373).
    if (count == 0 || count > 4096 || cursor < 0 || static_cast<uint64_t>(cursor) >= (count + kDs2Columns - 1) / kDs2Columns * kDs2Columns)
        return false;
    if (!ReadPtr(g_ds2GameManager, gm) || !gm || !ReadPtr(gm + 0xa8, a) || !a || !ReadPtr(a + 0x10, b) || !b ||
        !ReadPtr(b + 0x10, inv0) || !inv0 || !ReadPtr(inv0 + 0x10, bag) || !bag)
        return false;
    int n = static_cast<int>(count);
    out.cursor = cursor;
    out.columns = 0;
    out.count = n;
    if (!full) return true;
    uintptr_t entries = (list + kDs2ListEntries + 3) & ~uintptr_t(3);
    std::vector<uint64_t> cells(n);
    if (!SafeRead(reinterpret_cast<void*>(entries), cells.data(), n * 8)) return false;
    uint16_t maxSlot = 0;
    for (int i = 0; i < n; i++) {
        uint16_t sl = static_cast<uint16_t>(cells[i] & 0xFFFF);
        if (sl <= kDs2BagLast && sl > maxSlot) maxSlot = sl;
    }
    // The bag's entries up to the highest slot listed, in one read.
    std::vector<uint8_t> bagRaw((static_cast<size_t>(maxSlot) + 2) * kDs2BagEntry);
    if (!SafeRead(reinterpret_cast<void*>(bag), bagRaw.data(), bagRaw.size())) return false;
    out.ids.assign(n, 0xFFFFFFFF);
    out.levels.assign(n, 0);
    for (int i = 0; i < n; i++) {
        uint16_t sl = static_cast<uint16_t>(cells[i] & 0xFFFF);
        if (sl > kDs2BagLast) continue;
        const uint8_t* e = bagRaw.data() + (static_cast<size_t>(sl) + 1) * kDs2BagEntry;
        uint32_t id = 0, level = 0;
        memcpy(&id, e + kDs2EntryId, 4);
        memcpy(&level, e + 0x24, 4);
        out.ids[i] = id;
        out.levels[i] = level <= 15 ? static_cast<int>(level) : 0;
    }
    return true;
}

}  // namespace

bool ReadList(GameId game, ULONGLONG now, ItemList& out, bool full) {
    out = ItemList{};
    if (game == GameId::Ds3) {
        for (const char* name : kMenus)
            if ((out.menu = entry::ActiveObject(name, now)) != 0) {
                out.cls = name;
                break;
            }
        return out.menu && Ds3List(out.menu, out, full);
    }
    if (game == GameId::Dsr) {
        if (!DsrStatics(now)) return false;
        out.menu = DsrMenu(now, out.cls);
        return out.menu && DsrList(out.menu, out, full);
    }
    if (game == GameId::Ds2) {
        if (!Ds2Statics(now)) return false;
        out.menu = entry::ActiveObject(kDs2Inventory, now);
        out.cls = kDs2Inventory;
        return out.menu && Ds2List(out.menu, out, full);
    }
    return false;
}

static bool WriteI32(uintptr_t at, int32_t v) {
    MEMORY_BASIC_INFORMATION mbi{};
    if (!VirtualQuery(reinterpret_cast<void*>(at), &mbi, sizeof(mbi)) || mbi.State != MEM_COMMIT ||
        !(mbi.Protect & (PAGE_READWRITE | PAGE_EXECUTE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_WRITECOPY)) ||
        (mbi.Protect & PAGE_GUARD))
        return false;
    *reinterpret_cast<volatile int32_t*>(at) = v;
    return true;
}

bool SetCursor(GameId game, const ItemList& list, int index, int top) {
    int n = list.count;
    if (!list.menu || index < 0 || index >= n) return false;
    if (game == GameId::Ds3) {
        // The dialog's index is the item model; what the grid shows is the grid object's (dialog+0x90, embedded):
        // count +0xb0, index +0xb4, columns +0xb8, first shown column +0xc0 and row +0x2f8 (exe+0xa42c20 turns a place on
        // screen into an index: (row + [+0x2f8]) * columns + column + [+0xc0]; SetCursorIndex exe+0xa44840 stores +0xb4).
        // Run 4: the index alone moved the model, not the highlight.
        uintptr_t dialog = 0;
        if (!ReadPtr(list.menu + kMenuDialog, dialog) || !dialog) return false;
        uintptr_t grid = dialog + kDs3Grid;
        int32_t gCount = 0, gIndex = -1, gCols = 0, gColScroll = 0, gRowScroll = 0;
        bool gridOk = ReadI32(grid + 0xb0, gCount) && ReadI32(grid + 0xb4, gIndex) && ReadI32(grid + 0xb8, gCols) &&
                      ReadI32(grid + 0xc0, gColScroll) && ReadI32(grid + 0x2f8, gRowScroll) && gCount == n &&
                      gCols == list.columns && gColScroll == 0 && gRowScroll >= 0;
        if (!gridOk) {
            Log("inv search: ds3 grid: count %d index %d columns %d scroll %d,%d (list %d / %d / %d) - not as expected",
                gCount, gIndex, gCols, gColScroll, gRowScroll, n, list.cursor, list.columns);
            return false;
        }
        if (top >= 0 && !WriteI32(grid + 0x2f8, top)) return false;
        return WriteI32(grid + 0xb4, index) && WriteI32(dialog + kDialogIndex, index);
    }
    if (game == GameId::Ds2) return false;  // DS2 is moved by its own steps (inv_search.cpp)
    if (game == GameId::Dsr) {
        int shown = list.rowsShown >= 1 ? list.rowsShown : 4;
        int t = top >= 0 ? top : list.top;
        if (index < t || index >= t + shown) return false;
        return WriteI32(list.menu + kDsrTop, t) && WriteI32(list.menu + kDsrCursor, index - t);
    }
    return false;
}

}  // namespace codexitem
}  // namespace autoboot
