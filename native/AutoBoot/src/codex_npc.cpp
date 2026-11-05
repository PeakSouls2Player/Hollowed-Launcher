#include "codex_npc.h"

#include <MinHook.h>

#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <map>
#include <string>
#include <vector>

#include "codex_link.h"
#include "input.h"
#include "launcher_entry.h"
#include "log.h"
#include "memory.h"

#ifdef _MSC_VER
#include <intrin.h>
#define CODEX_RETURN_ADDRESS() reinterpret_cast<uintptr_t>(_ReturnAddress())
#else
#define CODEX_RETURN_ADDRESS() reinterpret_cast<uintptr_t>(__builtin_return_address(0))
#endif

namespace autoboot {
namespace codexnpc {
namespace {

constexpr const char* kTabClass = "FrpgMenuDlgCommonTab@NS_SPRJ";
constexpr uintptr_t kTabIcon = 0x178, kTabTextId = 0x17c, kTabCategory = 0x180;
constexpr int32_t kNpcNameCategory = 0x12;
constexpr uint32_t kNameCategories[] = {0x77, 0x12, 0xd7, 0xff};  // the order exe+0xe19d00 tries them in

// The NpcName lookup's prologue, up to its first category (0x77) and the call into the repository.
constexpr const char* kNameFnPattern = "48 89 5C 24 08 57 48 83 EC 20 8B DA 44 8B CA 33 D2 44 8D 42 77 48 8B F9 E8";
// Its callers: mov rcx, [MsgRepositoryImp]; mov edx, e?x; call <NpcName lookup>.
constexpr const char* kRepoPattern = "48 8B 0D ?? ?? ?? ?? 8B ?? E8";

std::string IniString(const wchar_t* key, const char* fallback) {
    wchar_t buf[256];
    const wchar_t* kUnset = L"\x01";
    std::wstring wf(fallback, fallback + strlen(fallback));
    GetPrivateProfileStringW(L"codex_link", key, kUnset, buf, 256, SiblingPath(L"dscboot-local.ini").c_str());
    if (wcscmp(buf, kUnset) == 0)
        GetPrivateProfileStringW(L"codex_link", key, wf.c_str(), buf, 256, SiblingPath(L"dscboot.ini").c_str());
    std::string out;
    for (const wchar_t* c = buf; *c; c++) out.push_back(static_cast<char>(*c));
    return out;
}

// [codex_link] keys of this file (dscboot-local.ini, then dscboot.ini):
//   npc_diag = 1     log the watched object classes' instances (and the tab's fields when they change), their calls per
//                    slot every 5 s, and every NpcName lookup with its caller (a hook on exe+0xe19d00)
//   npc_scan = 0     1: on F7, scan the instances the thunks recorded (and one level of what they point at) for any
//                    int that is an NpcName id, and log where it sits
//   npc_class / npc_offset   read the speaker's NpcName id at this offset of a live instance of this watched class
//                    (it must be in [launcher_entry] ds3_object_classes) instead of the CommonTab's committed fields
struct Config {
    bool diag = true;
    bool scan = false;
    std::string cls;
    long offset = -1;
};

const Config& Settings() {
    static Config c;
    static bool loaded = false;
    if (!loaded) {
        loaded = true;
        c.diag = IniString(L"npc_diag", "1") != "0";
        c.scan = IniString(L"npc_scan", "0") == "1";
        c.cls = IniString(L"npc_class", "");
        c.offset = strtol(IniString(L"npc_offset", "-1").c_str(), nullptr, 0);
    }
    return c;
}

bool BytesAt(uintptr_t at, const char* hex) {
    auto want = ParsePattern(hex);
    for (size_t i = 0; i < want.size(); i++) {
        uint8_t b = 0;
        if (!SafeRead(reinterpret_cast<void*>(at + i), &b, 1) || b != want[i].value) return false;
    }
    return true;
}

uintptr_t g_base = 0, g_imageEnd = 0;

// Every NpcName lookup (diagnostics): (caller rva << 32 | id) in a ring the render thread reads.
using NameFn = uintptr_t(__fastcall*)(uintptr_t, uintptr_t, uintptr_t, uintptr_t);
NameFn g_nameOriginal = nullptr;
constexpr uint64_t kLookups = 32;
std::atomic<uint64_t> g_lookups[kLookups];
std::atomic<uint64_t> g_lookupNext{0};

uintptr_t __fastcall NameDetour(uintptr_t repo, uintptr_t id, uintptr_t r8, uintptr_t r9) {
    uintptr_t from = CODEX_RETURN_ADDRESS();
    uint64_t rva = from >= g_base && from < g_imageEnd ? from - g_base : 0xFFFFFFFFull;
    uint64_t n = g_lookupNext.fetch_add(1, std::memory_order_relaxed);
    g_lookups[n % kLookups].store((rva << 32) | static_cast<uint32_t>(id), std::memory_order_relaxed);
    return g_nameOriginal(repo, id, r8, r9);
}

void HookLookup(uintptr_t nameFn) {
    MH_STATUS init = MH_Initialize();
    if ((init != MH_OK && init != MH_ERROR_ALREADY_INITIALIZED) ||
        MH_CreateHook(reinterpret_cast<void*>(nameFn), reinterpret_cast<void*>(&NameDetour),
                      reinterpret_cast<void**>(&g_nameOriginal)) != MH_OK ||
        MH_EnableHook(reinterpret_cast<void*>(nameFn)) != MH_OK) {
        Log("codex link: npc: NpcName lookup hook failed (diagnostics only)");
        return;
    }
    Log("codex link: npc: NpcName lookup hooked (diagnostics)");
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
    g_base = base;
    g_imageEnd = base + image.size;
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
            if (Settings().diag) HookLookup(nameFn);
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

// The NpcName text for id (the categories in the lookup's order), or "".
std::string NpcName(uintptr_t repo, int32_t id) {
    uintptr_t r = 0;
    std::wstring w;
    if (id < 0 || !ReadPtr(repo, r) || !r) return "";
    for (uint32_t c : kNameCategories)
        if (FmgString(r, c, id, w)) return Utf8(w);
    return "";
}

// ---- Diagnostics (npc_diag, npc_scan). Render thread only.

struct SeenTab {
    std::string cls;
    int32_t fields[6] = {};  // +0x178 .. +0x18c: committed icon, text id, category, then the pending three
    ULONGLONG last = 0;
};
std::map<uintptr_t, SeenTab> g_seen;

void LogInstances(ULONGLONG now) {
    for (const auto& cls : entry::ObjectClasses()) {
        for (const auto& s : entry::RecentObjects(cls)) {
            SeenTab t;
            t.cls = cls;
            t.last = now;
            for (int i = 0; i < 6; i++)
                if (!ReadI32(s.object + kTabIcon + i * 4, t.fields[i])) t.fields[i] = -2;
            auto it = g_seen.find(s.object);
            bool fresh = it == g_seen.end() || it->second.cls != cls;
            bool changed = !fresh && cls == kTabClass && memcmp(it->second.fields, t.fields, sizeof(t.fields)) != 0;
            if (fresh || changed)
                Log("codex link: npc tab %s at %p slot=%d +178=%d +17c=%d +180=%d (pending +184=%d +188=%d +18c=%d)%s",
                    cls.c_str(), reinterpret_cast<void*>(s.object), s.slot, t.fields[0], t.fields[1], t.fields[2],
                    t.fields[3], t.fields[4], t.fields[5], fresh ? "" : " changed");
            g_seen[s.object] = t;
        }
    }
    for (auto it = g_seen.begin(); it != g_seen.end();)
        it = now - it->second.last > 30000 ? g_seen.erase(it) : std::next(it);
}

void LogCalls(ULONGLONG now) {
    static ULONGLONG lastAt = 0;
    static std::map<std::string, std::vector<uint64_t>> before;
    if (lastAt && now - lastAt < 5000) return;
    lastAt = now;
    auto objects = entry::ObjectClasses();
    for (const auto& c : entry::Counters()) {
        bool object = false;
        for (const auto& o : objects) object = object || o == c.name;
        if (!object) continue;
        auto& prev = before[c.name];
        prev.resize(c.calls.size(), 0);
        std::string line;
        for (size_t i = 0; i < c.calls.size(); i++) {
            if (c.calls[i] == prev[i]) continue;
            char part[48];
            snprintf(part, sizeof(part), " s%zu+%llu", i, (unsigned long long)(c.calls[i] - prev[i]));
            line += part;
            prev[i] = c.calls[i];
        }
        if (!line.empty()) Log("codex link: npc calls %s:%s", c.name.c_str(), line.c_str());
    }
}

void LogLookups(uintptr_t repo, ULONGLONG now) {
    static uint64_t read = 0;
    static std::map<uint64_t, std::pair<ULONGLONG, uint64_t>> logged;  // entry -> (last logged, calls since)
    uint64_t next = g_lookupNext.load(std::memory_order_relaxed);
    if (next - read > kLookups) read = next - kLookups;
    for (; read < next; read++) {
        uint64_t e = g_lookups[read % kLookups].load(std::memory_order_relaxed);
        auto& l = logged[e];
        l.second++;
        if (l.first && now - l.first < 5000) continue;
        int32_t id = static_cast<int32_t>(e & 0xFFFFFFFF);
        Log("codex link: npc lookup id=%d name=\"%s\" from exe+0x%llx (%llu call(s) since the last line)", id,
            NpcName(repo, id).c_str(), (unsigned long long)(e >> 32), (unsigned long long)l.second);
        l.first = now;
        l.second = 0;
    }
}

// Every int in [at, at + size) that is an NpcName id; then the same for what its qwords point at (heap only).
void ScanBlock(uintptr_t repo, const std::string& cls, uintptr_t object, uintptr_t at, size_t size, const char* path,
               int depth, int& hits) {
    std::vector<uint8_t> bytes(size);
    if (!SafeRead(reinterpret_cast<void*>(at), bytes.data(), size)) {
        size = 0x100;
        bytes.resize(size);
        if (!SafeRead(reinterpret_cast<void*>(at), bytes.data(), size)) return;
    }
    for (size_t i = 0; i + 4 <= size && hits < 60; i += 4) {
        int32_t v;
        memcpy(&v, &bytes[i], 4);
        if (v < 100) continue;
        std::string name = NpcName(repo, v);
        if (name.empty()) continue;
        Log("codex link: npc scan %s at %p %s+0x%zx = %d \"%s\"", cls.c_str(), reinterpret_cast<void*>(object), path, i, v,
            name.c_str());
        hits++;
    }
    if (depth <= 0) return;
    int children = 0;
    for (size_t i = 0; i + 8 <= size && hits < 60 && children < 48; i += 8) {
        uintptr_t p;
        memcpy(&p, &bytes[i], 8);
        if (p < 0x10000 || p > 0x7FFFFFFFFFFF || (p >= g_base && p < g_imageEnd) || p == at) continue;
        uint8_t probe;
        if (!SafeRead(reinterpret_cast<void*>(p), &probe, 1)) continue;
        char sub[32];
        snprintf(sub, sizeof(sub), "+0x%zx->", i);
        ScanBlock(repo, cls, object, p, 0x200, sub, depth - 1, hits);
        children++;
    }
}

void ScanKey(uintptr_t repo) {
    static bool down = false;
    bool key = keyboard::GameHasFocus() && (GetAsyncKeyState(VK_F7) & 0x8000);
    bool edge = key && !down;
    down = key;
    if (!edge) return;
    int hits = 0;
    for (const auto& cls : entry::ObjectClasses()) {
        auto objects = entry::RecentObjects(cls);
        Log("codex link: npc scan %s: %zu instance(s)", cls.c_str(), objects.size());
        for (const auto& s : objects) ScanBlock(repo, cls, s.object, s.object, 0x800, "", 1, hits);
    }
    Log("codex link: npc scan done, %d NpcName id(s) found", hits);
}

}  // namespace

void Tick(GameId game, ULONGLONG now) {
    static int32_t lastId = -1;
    static std::string name;
    if (game != GameId::Ds3 || !codexlink::Enabled()) return;
    uintptr_t repo = Repository(now);
    if (!repo) return;
    const Config& cfg = Settings();
    if (cfg.diag) {
        LogInstances(now);
        LogCalls(now);
        LogLookups(repo, now);
    }
    if (cfg.scan) ScanKey(repo);
    int32_t id = -1;
    if (!cfg.cls.empty() && cfg.offset >= 0) {
        // The place an earlier run's scan found (npc_class / npc_offset).
        for (uintptr_t object : entry::ActiveObjects(cfg.cls, now)) {
            int32_t v = -1;
            if (ReadI32(object + static_cast<uintptr_t>(cfg.offset), v) && v >= 0 && !NpcName(repo, v).empty()) {
                id = v;
                break;
            }
        }
    } else {
        // The live header tab that shows an NpcName (other tabs show menu texts).
        for (uintptr_t tab : entry::ActiveObjects(kTabClass, now)) {
            int32_t category = -1, text = -1;
            if (ReadI32(tab + kTabCategory, category) && category == kNpcNameCategory && ReadI32(tab + kTabTextId, text) &&
                text >= 0) {
                id = text;
                break;
            }
        }
    }
    if (id != lastId) {
        name = NpcName(repo, id);
        if (id < 0) Log("codex link: npc tab closed");
        else Log("codex link: npc name id=%d name=\"%s\"", id, name.c_str());
        lastId = id;
    }
    if (id >= 0 && !name.empty()) codexlink::Offer(codexlink::Kind::Npc, codexlink::NpcQuery(game, name), 300);
}

}  // namespace codexnpc
}  // namespace autoboot
