#include "codex_item.h"

#include <cstdint>

#include "codex_link.h"
#include "launcher_entry.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace codexitem {
namespace {

constexpr uintptr_t kMenuDialog = 0x2080, kDialogCount = 0x140, kDialogIndex = 0x144, kDialogList = 0x6c8;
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
constexpr uintptr_t kDsrTop = 0x214, kDsrCursor = 0x21c, kDsrSlots = 0x268, kDsrOrder = 0x270;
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
    uintptr_t menu = 0;
    const char* cls = nullptr;
    for (const char* name : kDsrMenus)
        if ((menu = entry::ActiveObject(name, now)) != 0) {
            cls = name;
            break;
        }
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

}  // namespace

void Tick(GameId game, ULONGLONG now) {
    static int lastIndex = -1;
    static uint32_t lastId = 0;
    static uintptr_t lastMenu = 0, lastFailMenu = 0;
    static const char* lastFail = nullptr;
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

}  // namespace codexitem
}  // namespace autoboot
