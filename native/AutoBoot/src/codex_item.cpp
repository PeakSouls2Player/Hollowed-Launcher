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

// The highlighted entry's id; false when anything on the way does not hold together.
bool ReadHighlighted(uintptr_t menu, int& index, uint32_t& id) {
    uintptr_t dialog = 0, list = 0, begin = 0, end = 0;
    int32_t count = 0;
    if (!ReadPtr(menu + kMenuDialog, dialog) || !dialog) return false;
    if (!ReadI32(dialog + kDialogIndex, index) || !ReadI32(dialog + kDialogCount, count)) return false;
    if (!ReadPtr(dialog + kDialogList, list) || !list) return false;
    if (!ReadPtr(list + kListBegin, begin) || !ReadPtr(list + kListEnd, end) || !begin || end < begin) return false;
    if ((end - begin) % kEntrySize != 0 || (end - begin) / kEntrySize != static_cast<uintptr_t>(count)) return false;
    if (index < 0 || index >= count) return false;
    return SafeRead(reinterpret_cast<void*>(begin + index * kEntrySize + kEntryId), &id, sizeof(id));
}

}  // namespace

void Tick(GameId game, ULONGLONG now) {
    static int lastIndex = -1;
    static uint32_t lastId = 0;
    if (game != GameId::Ds3 || !codexlink::Enabled()) return;
    uintptr_t menu = entry::ActiveObject("GaitemInventoryMenu@AppMenu", now);
    if (!menu) menu = entry::ActiveObject("GaitemSelectMenu@AppMenu", now);
    int index = -1;
    uint32_t id = 0;
    if (!menu || !ReadHighlighted(menu, index, id)) {
        if (lastIndex >= 0) Log("codex link: item menu closed");
        lastIndex = -1;
        return;
    }
    if (index != lastIndex || id != lastId) Log("codex link: item idx=%d id=0x%08X", index, id);
    lastIndex = index;
    lastId = id;
    if ((id & 0x0FFFFFFF) == 0x0FFFFFFF) return;
    codexlink::Offer(codexlink::Kind::Item, codexlink::ItemQuery(game, "any", static_cast<int>(id)), 300);
}

}  // namespace codexitem
}  // namespace autoboot
