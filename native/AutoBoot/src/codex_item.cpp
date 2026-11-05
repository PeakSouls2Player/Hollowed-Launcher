#include "codex_item.h"

#include <MinHook.h>

#include <atomic>
#include <cstdint>
#include <cstring>
#include <map>
#include <string>
#include <vector>

#include "codex_link.h"
#include "launcher_entry.h"
#include "log.h"
#include "memory.h"

#ifdef _MSC_VER
#include <intrin.h>
#define CODEX_ITEM_RETURN_ADDRESS() reinterpret_cast<uintptr_t>(_ReturnAddress())
#else
#define CODEX_ITEM_RETURN_ADDRESS() reinterpret_cast<uintptr_t>(__builtin_return_address(0))
#endif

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

// ---- DSR (codex_item.h): the item name the open menu last looked up.

// The item menus: Inventory (also a start menu child page, wrapped there) and the Equipment lists (object classes,
// launcher_entry DefaultObjects). Spells (FrpgMenuDlgEquipMagicList) look their names up elsewhere and are not here.
constexpr const char* kDsrMenus[] = {"FrpgMenuDlgInventory@NS_FRPG", "FrpgMenuDlgEquipItemList@NS_FRPG",
                                     "FrpgMenuDlgEquipWepList@NS_FRPG", "FrpgMenuDlgEquipProList@NS_FRPG",
                                     "FrpgMenuDlgEquipArrowList@NS_FRPG"};
// ItemName(id): splits the inventory id (category nibble, row) and calls GoodsName / WeaponName / ProtectorName /
// AccessoryName (exe+0x53b200; the block is shared with ItemInfo and ItemCaption, so the one whose missing-text
// fallback is "?ItemName? ID: %d" is it).
constexpr const char* kDsrDispatch = "8B C7 25 FF FF FF 0F 8B CA 3D FF FF FF 0F 0F 45 C8 C1 EF 1C 83 FF 0F 0F 45 D7";
constexpr const char* kDsrItemNameStart = "40 57 48 83 EC 70";
constexpr wchar_t kDsrItemNameFallback[] = L"?ItemName? ID: %d";

uintptr_t g_dsrBase = 0, g_dsrEnd = 0;

std::string DsrIni(const wchar_t* key, const char* fallback) {
    wchar_t buf[512];
    const wchar_t* kUnset = L"\x01";
    std::wstring wf(fallback, fallback + strlen(fallback));
    GetPrivateProfileStringW(L"codex_link", key, kUnset, buf, 512, SiblingPath(L"dscboot-local.ini").c_str());
    if (wcscmp(buf, kUnset) == 0)
        GetPrivateProfileStringW(L"codex_link", key, wf.c_str(), buf, 512, SiblingPath(L"dscboot.ini").c_str());
    std::string out;
    for (const wchar_t* c = buf; *c; c++) out.push_back(static_cast<char>(*c));
    return out;
}

// The function holding at (its .pdata entry, chained unwind info followed to the primary one).
bool FunctionBounds(uintptr_t at, uintptr_t& begin, uintptr_t& end) {
    DWORD64 imageBase = 0;
    auto* fn = RtlLookupFunctionEntry(at, &imageBase, nullptr);
    for (int i = 0; fn && i < 8; i++) {
        uint8_t hdr[4] = {};
        if (!SafeRead(reinterpret_cast<void*>(imageBase + fn->UnwindData), hdr, 4) || !((hdr[0] >> 3) & 4)) break;
        auto* chained = reinterpret_cast<PRUNTIME_FUNCTION>(imageBase + fn->UnwindData + 4 + ((hdr[2] + 1) & ~1) * 2);
        fn = chained;
    }
    if (!fn) return false;
    begin = imageBase + fn->BeginAddress;
    end = imageBase + fn->EndAddress;
    return true;
}

// A lea r, [rip + X] in [begin, end) whose X holds text.
bool LeasText(uintptr_t begin, uintptr_t end, const wchar_t* text) {
    const size_t bytes = wcslen(text) * 2;
    std::vector<uint8_t> code(end - begin);
    if (end <= begin || end - begin > 0x10000 || !SafeRead(reinterpret_cast<void*>(begin), code.data(), code.size()))
        return false;
    for (size_t i = 0; i + 7 <= code.size(); i++) {
        if ((code[i] != 0x48 && code[i] != 0x4C) || code[i + 1] != 0x8D || (code[i + 2] & 0xC7) != 0x05) continue;
        int32_t disp;
        memcpy(&disp, &code[i + 3], 4);
        uintptr_t target = begin + i + 7 + disp;
        std::vector<uint8_t> have(bytes);
        if (SafeRead(reinterpret_cast<void*>(target), have.data(), bytes) && memcmp(have.data(), text, bytes) == 0)
            return true;
    }
    return false;
}

// Every ItemName lookup: (caller rva << 32 | id) in a ring, with its time; read by the render thread.
using NameFn = uintptr_t(__fastcall*)(uintptr_t, uintptr_t, uintptr_t, uintptr_t);
NameFn g_dsrNameOriginal = nullptr;
constexpr uint64_t kDsrLookups = 64;
std::atomic<uint64_t> g_dsrLookups[kDsrLookups];
std::atomic<uint64_t> g_dsrLookupTicks[kDsrLookups];
std::atomic<uint64_t> g_dsrLookupNext{0};

uintptr_t __fastcall DsrNameDetour(uintptr_t id, uintptr_t rdx, uintptr_t r8, uintptr_t r9) {
    uintptr_t from = CODEX_ITEM_RETURN_ADDRESS();
    uint64_t rva = from >= g_dsrBase && from < g_dsrEnd ? from - g_dsrBase : 0xFFFFFFFFull;
    uint64_t n = g_dsrLookupNext.fetch_add(1, std::memory_order_relaxed);
    g_dsrLookups[n % kDsrLookups].store((rva << 32) | static_cast<uint32_t>(id), std::memory_order_relaxed);
    g_dsrLookupTicks[n % kDsrLookups].store(GetTickCount64(), std::memory_order_release);
    return g_dsrNameOriginal(id, rdx, r8, r9);
}

// Finds and hooks ItemName once (a few tries, 5 s apart). [codex_link] dsr_item_hook = 0 turns it off.
bool DsrHooked(ULONGLONG now) {
    static int tries = 0;
    static ULONGLONG lastTry = 0;
    static bool hooked = false, failed = false;
    if (hooked || failed || (lastTry && now - lastTry < 5000)) return hooked;
    lastTry = now;
    if (DsrIni(L"dsr_item_hook", "1") == "0") {
        failed = true;
        Log("codex link: item (dsr): ItemName hook off ([codex_link] dsr_item_hook = 0); no item plate");
        return false;
    }
    auto image = MainModule();
    g_dsrBase = reinterpret_cast<uintptr_t>(image.base);
    g_dsrEnd = g_dsrBase + image.size;
    uintptr_t fn = 0;
    auto matches = FindAll(image, ParsePattern(kDsrDispatch), 8);
    for (uint8_t* m : matches) {
        uintptr_t begin = 0, end = 0;
        if (!FunctionBounds(reinterpret_cast<uintptr_t>(m), begin, end) || !LeasText(begin, end, kDsrItemNameFallback))
            continue;
        auto start = ParsePattern(kDsrItemNameStart);
        bool ok = true;
        for (size_t i = 0; i < start.size() && ok; i++) {
            uint8_t b = 0;
            ok = SafeRead(reinterpret_cast<void*>(begin + i), &b, 1) && b == start[i].value;
        }
        if (ok) fn = begin;
        break;
    }
    if (!fn) {
        if (++tries >= 6) {
            failed = true;
            Log("codex link: item (dsr): ItemName not found (%zu dispatch matches); no item plate", matches.size());
        }
        return false;
    }
    MH_STATUS init = MH_Initialize();
    if ((init != MH_OK && init != MH_ERROR_ALREADY_INITIALIZED) ||
        MH_CreateHook(reinterpret_cast<void*>(fn), reinterpret_cast<void*>(&DsrNameDetour),
                      reinterpret_cast<void**>(&g_dsrNameOriginal)) != MH_OK ||
        MH_EnableHook(reinterpret_cast<void*>(fn)) != MH_OK) {
        failed = true;
        Log("codex link: item (dsr): ItemName hook failed at exe+0x%llx; no item plate",
            (unsigned long long)(fn - g_dsrBase));
        return false;
    }
    hooked = true;
    Log("codex link: item (dsr): ItemName exe+0x%llx hooked", (unsigned long long)(fn - g_dsrBase));
    return true;
}

// [codex_link] dsr_item_callers = rva,rva...: only lookups returning there count (empty: any, while a menu is open).
const std::vector<uint64_t>& DsrCallers() {
    static std::vector<uint64_t> callers;
    static bool loaded = false;
    if (!loaded) {
        loaded = true;
        std::string list = DsrIni(L"dsr_item_callers", "");
        for (size_t at = 0; at < list.size();) {
            size_t comma = list.find(',', at);
            std::string part = list.substr(at, comma == std::string::npos ? std::string::npos : comma - at);
            if (!part.empty()) callers.push_back(strtoull(part.c_str(), nullptr, 16));
            at = comma == std::string::npos ? list.size() : comma + 1;
        }
    }
    return callers;
}

// While one of the item menus runs, the item whose name it looked up last (the highlighted one: DSR's grids show
// only icons, the name is drawn for the cursor's item). Every caller and id is logged once per menu, so a run tells
// which caller is the cursor's name if more than one looks names up.
void DsrTick(GameId game, ULONGLONG now) {
    static uintptr_t lastMenu = 0;
    static const char* lastCls = nullptr;
    static ULONGLONG openedAt = 0;
    static uint64_t read = 0;
    static uint32_t offered = 0xFFFFFFFF;
    static std::map<uint64_t, int> seen;  // (caller << 32 | id) -> times, this menu
    if (!DsrHooked(now)) return;
    uintptr_t menu = 0;
    const char* cls = nullptr;
    for (const char* name : kDsrMenus)
        if ((menu = entry::ActiveObject(name, now)) != 0) {
            cls = name;
            break;
        }
    uint64_t next = g_dsrLookupNext.load(std::memory_order_acquire);
    if (menu != lastMenu) {
        if (menu) Log("codex link: item menu %s at %p", cls, reinterpret_cast<void*>(menu));
        else if (lastMenu) Log("codex link: item menu closed (%s)", lastCls);
        lastMenu = menu;
        lastCls = cls;
        openedAt = now;
        offered = 0xFFFFFFFF;
        seen.clear();
        if (!menu) read = next;  // a lookup made with no menu open belongs to no menu
    }
    if (!menu) return;
    if (next - read > kDsrLookups) read = next - kDsrLookups;
    const auto& callers = DsrCallers();
    for (; read < next; read++) {
        uint64_t e = g_dsrLookups[read % kDsrLookups].load(std::memory_order_relaxed);
        uint64_t at = g_dsrLookupTicks[read % kDsrLookups].load(std::memory_order_relaxed);
        uint32_t id = static_cast<uint32_t>(e & 0xFFFFFFFF);
        uint64_t caller = e >> 32;
        if (seen[e]++ == 0)
            Log("codex link: item lookup id=0x%08X from exe+0x%llx (%llu ms after %s opened)", id,
                (unsigned long long)caller, (unsigned long long)(at > openedAt ? at - openedAt : 0), cls);
        if (!callers.empty()) {
            bool listed = false;
            for (uint64_t c : callers) listed = listed || c == caller;
            if (!listed) continue;
        }
        if (id == 0xFFFFFFFF || (id & 0x0FFFFFFF) == 0x0FFFFFFF) continue;
        if (id != offered) Log("codex link: item id=0x%08X (from exe+0x%llx)", id, (unsigned long long)caller);
        offered = id;
    }
    if (offered == 0xFFFFFFFF) return;
    codexlink::Offer(codexlink::Kind::Item, codexlink::ItemQuery(game, "any", static_cast<int>(offered)), 300);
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
