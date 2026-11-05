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

}  // namespace

void Tick(GameId game, ULONGLONG now) {
    static int lastIndex = -1;
    static uint32_t lastId = 0;
    static uintptr_t lastMenu = 0, lastFailMenu = 0;
    static const char* lastFail = nullptr;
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
