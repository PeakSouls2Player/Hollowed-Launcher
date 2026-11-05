#include "codex_npc.h"

#include <cstdint>
#include <string>
#include <vector>

#include "codex_link.h"
#include "launcher_entry.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace codexnpc {
namespace {

constexpr const char* kTabClass = "FrpgMenuDlgCommonTab@NS_SPRJ";
constexpr uintptr_t kTabTextId = 0x17c, kTabCategory = 0x180;
constexpr int32_t kNpcNameCategory = 0x12;
constexpr uint32_t kNameCategories[] = {0x77, 0x12, 0xd7, 0xff};  // the order exe+0xe19d00 tries them in

// The NpcName lookup's prologue, up to its first category (0x77) and the call into the repository.
constexpr const char* kNameFnPattern = "48 89 5C 24 08 57 48 83 EC 20 8B DA 44 8B CA 33 D2 44 8D 42 77 48 8B F9 E8";
// Its callers: mov rcx, [MsgRepositoryImp]; mov edx, e?x; call <NpcName lookup>.
constexpr const char* kRepoPattern = "48 8B 0D ?? ?? ?? ?? 8B ?? E8";

bool BytesAt(uintptr_t at, const char* hex) {
    auto want = ParsePattern(hex);
    for (size_t i = 0; i < want.size(); i++) {
        uint8_t b = 0;
        if (!SafeRead(reinterpret_cast<void*>(at + i), &b, 1) || b != want[i].value) return false;
    }
    return true;
}

// The address of the MsgRepositoryImp global once found; the scan waits for Arxan's decrypted code and gives up
// after a few tries.
uintptr_t Repository(ULONGLONG now) {
    static int tries = 0;
    static ULONGLONG lastTry = 0;
    static uintptr_t repo = 0;
    static bool failed = false;
    if (repo || failed || (lastTry && now - lastTry < 5000)) return repo;
    lastTry = now;
    auto image = MainModule();
    uintptr_t base = reinterpret_cast<uintptr_t>(image.base);
    auto fn = FindAll(image, ParsePattern(kNameFnPattern), 2);
    if (fn.size() == 1) {
        uintptr_t nameFn = reinterpret_cast<uintptr_t>(fn[0]);
        // The other three categories, where 1.15.2 has them: 0x12 at +0x22, 0xd7 at +0x3d, 0xff at +0x55.
        bool categories = BytesAt(nameFn + 0x22, "44 8D 40 12") && BytesAt(nameFn + 0x3d, "41 B8 D7 00 00 00") &&
                          BytesAt(nameFn + 0x55, "41 B8 FF 00 00 00");
        uintptr_t found = 0;
        bool agree = true;
        for (uint8_t* m : FindAll(image, ParsePattern(kRepoPattern), 4096)) {
            if (reinterpret_cast<uintptr_t>(ResolveRelative(m + 9, 1, 5)) != nameFn) continue;
            uintptr_t r = reinterpret_cast<uintptr_t>(ResolveRelative(m, 3, 7));
            agree = agree && (!found || r == found);
            found = r;
        }
        if (categories && found && agree) {
            repo = found;
            Log("codex link: npc: msg repository exe+0x%llx, NpcName lookup exe+0x%llx", (unsigned long long)(repo - base),
                (unsigned long long)(nameFn - base));
            return repo;
        }
    }
    if (++tries >= 6) {
        failed = true;
        Log("codex link: npc: NpcName lookup not found (%zu matches); no NPC plate", fn.size());
    }
    return 0;
}

// The repository's string for id in one category, the way exe+0x2354980 finds it.
bool FmgString(uintptr_t repo, uint32_t category, int32_t id, std::wstring& out) {
    uintptr_t banks = 0, bank = 0, fmg = 0, table = 0;
    if (!ReadPtr(repo + 8, banks) || !banks || !ReadPtr(banks, bank) || !bank) return false;
    if (!ReadPtr(bank + category * 8, fmg) || !fmg) return false;
    int32_t count = 0, first = 0, last = 0;
    if (!ReadI32(fmg + 0xc, count) || count <= 0 || count > 100000) return false;
    if (!ReadI32(fmg + 0x2c, first) || !ReadI32(fmg + 0x30 + (count - 1) * 16, last) || id < first || id > last) return false;
    int lo = 0, hi = count - 1, index = -1;
    while (lo <= hi) {
        int mid = (lo + hi) / 2;
        int32_t gBase = 0, gFirst = 0, gLast = 0;
        uintptr_t group = fmg + 0x28 + static_cast<uintptr_t>(mid) * 16;
        if (!ReadI32(group, gBase) || !ReadI32(group + 4, gFirst) || !ReadI32(group + 8, gLast)) return false;
        if (id > gLast) lo = mid + 1;
        else if (id < gFirst) hi = mid - 1;
        else {
            index = id - gFirst + gBase;
            break;
        }
    }
    uintptr_t offset = 0;
    if (index < 0 || !ReadPtr(fmg + 0x18, table) || !table) return false;
    if (!ReadPtr(table + static_cast<uintptr_t>(index) * 8, offset) || !offset) return false;
    out.clear();
    for (uintptr_t at = fmg + offset; out.size() < 96; at += 2) {
        wchar_t c = 0;
        if (!SafeRead(reinterpret_cast<void*>(at), &c, sizeof(c))) return false;
        if (!c) break;
        out.push_back(c);
    }
    return !out.empty();
}

std::string Utf8(const std::wstring& w) {
    int n = WideCharToMultiByte(CP_UTF8, 0, w.c_str(), static_cast<int>(w.size()), nullptr, 0, nullptr, nullptr);
    std::string s(n > 0 ? n : 0, '\0');
    if (n > 0) WideCharToMultiByte(CP_UTF8, 0, w.c_str(), static_cast<int>(w.size()), &s[0], n, nullptr, nullptr);
    return s;
}

}  // namespace

void Tick(GameId game, ULONGLONG now) {
    static int32_t lastId = -1;
    static std::string name;
    if (game != GameId::Ds3 || !codexlink::Enabled()) return;
    uintptr_t repo = Repository(now);
    if (!repo) return;
    // The live header tab that shows an NpcName: the talk menu's (other tabs show menu texts).
    int32_t id = -1;
    for (uintptr_t tab : entry::ActiveObjects(kTabClass, now)) {
        int32_t category = -1, text = -1;
        if (ReadI32(tab + kTabCategory, category) && category == kNpcNameCategory && ReadI32(tab + kTabTextId, text) &&
            text >= 0) {
            id = text;
            break;
        }
    }
    if (id != lastId) {
        name.clear();
        uintptr_t r = 0;
        std::wstring w;
        if (id >= 0 && ReadPtr(repo, r) && r)
            for (uint32_t c : kNameCategories)
                if (FmgString(r, c, id, w)) {
                    name = Utf8(w);
                    break;
                }
        if (id < 0) Log("codex link: npc tab closed");
        else Log("codex link: npc name id=%d name=\"%s\"", id, name.c_str());
        lastId = id;
    }
    if (id >= 0 && !name.empty()) codexlink::Offer(codexlink::Kind::Npc, codexlink::NpcQuery(game, name), 300);
}

}  // namespace codexnpc
}  // namespace autoboot
