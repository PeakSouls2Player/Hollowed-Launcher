#include "codex_npc.h"

#include <MinHook.h>

#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <map>
#include <mutex>
#include <set>
#include <string>
#include <thread>
#include <vector>

#include "codex_link.h"
#include "input.h"
#include "launcher_entry.h"
#include "log.h"
#include "memory.h"

#include "minimap.h"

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
// The talk menu's name (codex-links run 7: the one NpcName lookup a talk makes, as its menu opens, returns to
// exe+0xa67359). That is the text object's constructor exe+0xa672e0 (this, getter, id, ...): mov edx, edi;
// call [rbp] (the getter); then mov rdx, rax ... The lookup returns right after the call [rbp].
constexpr const char* kTextCtorCall = "8B D7 FF 55 00 48 8B D0 4C 8B CE 44 8B C7 48 8B CB E8";
constexpr size_t kTextCtorReturn = 5;
// Its only caller with the NpcName getter: exe+0xa65fa0 (out, id, flag) = lea rax, [NpcName lookup]; mov [rsp+30], rax
// ...; lea rdx, [rsp+30]; lea rcx, [rsp+50]; call exe+0xa672e0; nop; test bl, bl; je. The constructor's frame is 0x40
// bytes above the lookup's return slot (push rdi, sub rsp 0x30, the call), and the builder's 0x160 above that (push
// rbp, rsi, rdi, sub rsp 0x140, the call): the builder's own return address names who asked for the name
// (exe+0xa645b1 / exe+0xa64671 = a character's name, exe+0x7659e0, exe+0xbff1cb).
constexpr const char* kNameTextCall = "48 8D 54 24 30 48 8D 4C 24 50 E8 ?? ?? ?? ?? 90 84 DB 0F 84";
constexpr size_t kNameTextReturn = 15;
constexpr uintptr_t kCtorFrame = 0x40, kBuilderFrame = 0x160;
// The talk menu itself: EventListDialog, its vtable slot 1 = the deleting destructor (exe+0xb4e860).
constexpr const char* kTalkDialog = "EventListDialog";
constexpr int kDialogDestructorSlot = 1;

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

// The talk menu's name lookup (kTextCtorCall), latched for the render thread: the id, who asked (the builder's caller,
// rva; 0xFFFFFFFF when the stack didn't hold the expected frames) and a sequence number per lookup.
uintptr_t g_talkReturn = 0, g_textReturn = 0;
std::atomic<int32_t> g_talkId{-1};
std::atomic<uint64_t> g_talkAsker{0};
std::atomic<uint64_t> g_talkTick{0};  // GetTickCount64 at the lookup
std::atomic<uint64_t> g_talkSeq{0};

uintptr_t __fastcall NameDetour(uintptr_t repo, uintptr_t id, uintptr_t r8, uintptr_t r9) {
    uintptr_t from = CODEX_RETURN_ADDRESS();
    uint64_t rva = from >= g_base && from < g_imageEnd ? from - g_base : 0xFFFFFFFFull;
    uint64_t n = g_lookupNext.fetch_add(1, std::memory_order_relaxed);
    g_lookups[n % kLookups].store((rva << 32) | static_cast<uint32_t>(id), std::memory_order_relaxed);
    if (g_talkReturn && from == g_talkReturn) {
        // This detour's return slot: the first qword above a local of ours that holds the return address and has the
        // builder's return kCtorFrame above it (a spilled copy of from in our own frame lacks that).
        volatile uintptr_t marker = from;
        uint64_t askerRva = 0xFFFFFFFFull;
        uintptr_t at = reinterpret_cast<uintptr_t>(&marker) & ~uintptr_t(7);
        for (uintptr_t slot = at; slot < at + 0x400; slot += 8) {
            uintptr_t here = 0, up = 0, asker = 0;
            if (!SafeRead(reinterpret_cast<void*>(slot), &here, 8) || here != from) continue;
            if (!SafeRead(reinterpret_cast<void*>(slot + kCtorFrame), &up, 8) || up != g_textReturn) continue;
            if (SafeRead(reinterpret_cast<void*>(slot + kCtorFrame + kBuilderFrame), &asker, 8) && asker >= g_base &&
                asker < g_imageEnd)
                askerRva = asker - g_base;
            break;
        }
        g_talkId.store(static_cast<int32_t>(id), std::memory_order_relaxed);
        g_talkAsker.store(askerRva, std::memory_order_relaxed);
        g_talkTick.store(GetTickCount64(), std::memory_order_relaxed);
        g_talkSeq.fetch_add(1, std::memory_order_release);
    }
    return g_nameOriginal(repo, id, r8, r9);
}

void HookLookup(uintptr_t nameFn) {
    MH_STATUS init = MH_Initialize();
    if ((init != MH_OK && init != MH_ERROR_ALREADY_INITIALIZED) ||
        MH_CreateHook(reinterpret_cast<void*>(nameFn), reinterpret_cast<void*>(&NameDetour),
                      reinterpret_cast<void**>(&g_nameOriginal)) != MH_OK ||
        MH_EnableHook(reinterpret_cast<void*>(nameFn)) != MH_OK) {
        Log("codex link: npc: NpcName lookup hook failed; no NPC plate");
        g_talkReturn = 0;
        return;
    }
    Log("codex link: npc: NpcName lookup hooked");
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
            auto ctor = FindAll(image, ParsePattern(kTextCtorCall), 2);
            auto text = FindAll(image, ParsePattern(kNameTextCall), 2);
            if (ctor.size() == 1 && text.size() == 1) {
                g_textReturn = reinterpret_cast<uintptr_t>(text[0]) + kNameTextReturn;
                g_talkReturn = reinterpret_cast<uintptr_t>(ctor[0]) + kTextCtorReturn;
                Log("codex link: npc: talk name lookup returns to exe+0x%llx (name text exe+0x%llx)",
                    (unsigned long long)(g_talkReturn - base), (unsigned long long)(g_textReturn - base));
            } else {
                Log("codex link: npc: talk name call not found (%zu / %zu matches); no NPC plate", ctor.size(), text.size());
            }
            if (g_talkReturn || Settings().diag) HookLookup(nameFn);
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
    static std::set<std::pair<uintptr_t, uintptr_t>> foreign;  // (object, vtable) already logged as not the class's
    for (const auto& cls : entry::ObjectClasses()) {
        for (const auto& s : entry::RecentObjects(cls)) {
            if (!s.own) {
                // An object that called this class's vtable but carries another now: a derived class (its base's
                // constructor or destructor ran) or freed memory. Logged once per vtable it carries.
                if (foreign.size() < 512 && foreign.insert({s.object, s.vtable}).second) {
                    std::string carries = entry::ClassNameOf(s.vtable);
                    Log("codex link: npc object of %s at %p slot=%d now carries %s (vtable %s0x%llx)", cls.c_str(),
                        reinterpret_cast<void*>(s.object), s.slot, carries.empty() ? "no RTTI class" : carries.c_str(),
                        s.vtable >= g_base && s.vtable < g_imageEnd ? "exe+" : "",
                        (unsigned long long)(s.vtable >= g_base && s.vtable < g_imageEnd ? s.vtable - g_base : s.vtable));
                }
                continue;
            }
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
        size_t own = 0;
        for (const auto& s : objects) own += s.own ? 1 : 0;
        Log("codex link: npc scan %s: %zu instance(s), %zu still of the class", cls.c_str(), objects.size(), own);
        for (const auto& s : objects)
            if (s.vtable) ScanBlock(repo, cls, s.object, s.object, 0x800, "", 1, hits);
    }
    Log("codex link: npc scan done, %d NpcName id(s) found", hits);
}

// ---- The talk latch. Render thread only.
// A talk looks the speaker's name up once, as it starts (kTextCtorCall), and its menu (EventListDialog) opens when the
// greeting ends; picking Talk closes the menu for the dialogue and opens a new one after. So the name is latched at
// the lookup and bound to the one talk menu that opens within kBindMs of it (run 8: 140 ms after); it is offered while
// that menu lives and goes when it closes. Every EventListDialog is a "talk menu": a bonfire's menu and the Homeward
// Bone's destination popup too, which look no name up (run 8 showed a stale latch over a bonfire's menu), so a menu
// with no fresh lookup gets no plate, and none shows while resting at a bonfire. An unbound latch also goes on a load
// screen, a map change, the start menu, walking away (kWalkAway m from where it was latched) or kTalkQuietMs.
constexpr float kWalkAway = 12.0f;
constexpr ULONGLONG kTalkQuietMs = 45000;
constexpr ULONGLONG kBindMs = 1000;

struct Talk {
    int32_t id = -1;  // -1: nothing latched
    std::string name;
    uint64_t seq = 0;          // the last g_talkSeq handled
    ULONGLONG latchedAt = 0;   // the lookup's time
    bool bound = false;        // the latch belongs to dialog
    ULONGLONG openedAt = 0;    // when dialog was found
    ULONGLONG quietSince = 0;  // no talk menu since (the latch, or the last menu's close)
    float pos[3] = {};
    bool havePos = false;
    std::string map;
    uintptr_t dialog = 0, dialogVtable = 0;  // the live talk menu
    uintptr_t closed = 0;                    // the last one closed, and when (ActiveObjects may still name it)
    ULONGLONG closedAt = 0;
    uint64_t destructorCalls = 0;
};
Talk g_talk;
uintptr_t g_dialogClassVtable = 0;  // EventListDialog's vtable, once an object showed it

bool LoadingNow(ULONGLONG now) {
    static GameState state(GameId::Ds3);
    static ULONGLONG lastTry = 0;
    static int tries = 0;
    if (!state.Resolved() && tries < 3 && now - lastTry > 5000) {
        lastTry = now;
        tries++;
        state.Resolve();
    }
    return state.Loading() == Tri::Yes;
}

uint64_t DestructorCalls() {
    for (const auto& c : entry::Counters())
        if (c.name == kTalkDialog && c.calls.size() > static_cast<size_t>(kDialogDestructorSlot))
            return c.calls[kDialogDestructorSlot];
    return 0;
}

// Diagnostics: where the latched name's text sits in the talk menu (the object, then one pointer deep), if anywhere.
void FindNameIn(uintptr_t dialog, const std::string& name) {
    int n = MultiByteToWideChar(CP_UTF8, 0, name.c_str(), static_cast<int>(name.size()), nullptr, 0);
    if (n <= 0) return;
    std::wstring w(n, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, name.c_str(), static_cast<int>(name.size()), &w[0], n);
    const size_t bytes = w.size() * 2;
    auto find = [&](uintptr_t at, size_t size, size_t& where) {
        std::vector<uint8_t> b(size);
        if (!SafeRead(reinterpret_cast<void*>(at), b.data(), size)) return false;
        for (size_t i = 0; i + bytes <= size; i += 2)
            if (memcmp(&b[i], w.data(), bytes) == 0) {
                where = i;
                return true;
            }
        return false;
    };
    size_t where = 0;
    if (find(dialog, 0x2188, where)) {  // the dialog's allocation size (exe+0xb4aeac)
        Log("codex link: npc latch: \"%s\" is in the talk menu at +0x%zx", name.c_str(), where);
        return;
    }
    std::vector<uintptr_t> ptrs(0x2188 / 8);
    if (!SafeRead(reinterpret_cast<void*>(dialog), ptrs.data(), ptrs.size() * 8)) return;
    for (size_t i = 0; i < ptrs.size(); i++) {
        uintptr_t p = ptrs[i];
        if (p < 0x10000 || p > 0x7FFFFFFFFFFF || (p >= g_base && p < g_imageEnd) || p == dialog) continue;
        if (find(p, 0x200, where)) {
            Log("codex link: npc latch: \"%s\" is in the talk menu at [+0x%zx]+0x%zx", name.c_str(), i * 8, where);
            return;
        }
    }
    Log("codex link: npc latch: \"%s\" not found in the talk menu (or one pointer deep)", name.c_str());
}

void ClearTalk(const char* why) {
    if (g_talk.id >= 0) Log("codex link: npc latch cleared (%s)", why);
    g_talk.id = -1;
    g_talk.name.clear();
    g_talk.bound = false;
    codexlink::Withdraw(codexlink::Kind::Npc);
}

// Binds the latch to the live talk menu when the two came within kBindMs of each other, whichever came first.
void TryBind() {
    if (g_talk.id < 0 || !g_talk.dialog || g_talk.bound) return;
    ULONGLONG a = g_talk.latchedAt, b = g_talk.openedAt;
    if ((a > b ? a - b : b - a) > kBindMs) return;
    g_talk.bound = true;
    Log("codex link: npc talk menu %p is \"%s\"'s (lookup %lld ms %s it opened)", reinterpret_cast<void*>(g_talk.dialog),
        g_talk.name.c_str(), static_cast<long long>(a > b ? a - b : b - a), a > b ? "after" : "before");
    FindNameIn(g_talk.dialog, g_talk.name);
}

// The latched name to offer this frame, or "".
std::string TalkTick(uintptr_t repo, ULONGLONG now, bool resting) {
    uint64_t seq = g_talkSeq.load(std::memory_order_acquire);
    if (seq != g_talk.seq) {
        g_talk.seq = seq;
        int32_t id = g_talkId.load(std::memory_order_relaxed);
        uint64_t asker = g_talkAsker.load(std::memory_order_relaxed);
        char from[32] = "?";
        if (asker != 0xFFFFFFFFull) snprintf(from, sizeof(from), "exe+0x%llx", (unsigned long long)asker);
        std::string name = NpcName(repo, id);
        if (name.empty()) {
            Log("codex link: npc latch id=%d: no NpcName text, ignored (asked by %s)", id, from);
        } else {
            bool replaces = g_talk.id >= 0;
            g_talk.id = id;
            g_talk.name = name;
            g_talk.latchedAt = g_talkTick.load(std::memory_order_relaxed);
            g_talk.bound = false;
            g_talk.quietSince = now;
            g_talk.havePos = minimap::LastPosition(g_talk.pos);
            g_talk.map = minimap::CurrentMapId();
            Log("codex link: npc latch id=%d name=\"%s\" (asked by %s)%s", id, name.c_str(), from,
                replaces ? ", replacing the last one" : "");
            TryBind();
        }
    }

    // The talk menu: found when it starts (its calls), gone when its deleting destructor runs on it or its vtable changes.
    uint64_t destructors = DestructorCalls();
    if (g_talk.dialog) {
        uintptr_t vtable = 0;
        const char* why = nullptr;
        if (destructors != g_talk.destructorCalls &&
            entry::LastObject(kTalkDialog, kDialogDestructorSlot) == g_talk.dialog)
            why = "destroyed";
        else if (!ReadPtr(g_talk.dialog, vtable) || vtable != g_talk.dialogVtable)
            why = "its vtable changed";
        if (why) {
            Log("codex link: npc talk menu closed (%s)", why);
            bool bound = g_talk.bound;
            g_talk.closed = g_talk.dialog;
            g_talk.closedAt = now;
            g_talk.dialog = 0;
            g_talk.quietSince = now;
            codexlink::Withdraw(codexlink::Kind::Npc);
            if (bound) ClearTalk("its talk menu closed");
        }
    }
    g_talk.destructorCalls = destructors;
    if (!g_talk.dialog) {
        for (uintptr_t object : entry::ActiveObjects(kTalkDialog, now)) {
            uintptr_t vtable = 0;
            if ((object == g_talk.closed && now - g_talk.closedAt < 1000) || !ReadPtr(object, vtable)) continue;
            if (!g_dialogClassVtable) {
                if (entry::ClassNameOf(vtable) != kTalkDialog) continue;
                g_dialogClassVtable = vtable;
            }
            if (vtable != g_dialogClassVtable) continue;
            g_talk.dialog = object;
            g_talk.dialogVtable = vtable;
            g_talk.openedAt = now;
            Log("codex link: npc talk menu open (%s at %p)%s", kTalkDialog, reinterpret_cast<void*>(object),
                resting ? ", resting at a bonfire" : "");
            TryBind();
            // A latch from before kBindMs is some earlier talk's, not this menu's (it can't bind any more).
            if (g_talk.id >= 0 && !g_talk.bound && g_talk.latchedAt + kBindMs < now) ClearTalk("stale at a new menu");
            break;
        }
    }

    if (g_talk.id < 0) return "";
    std::string map = minimap::CurrentMapId();
    float pos[3] = {};
    if (resting) ClearTalk("resting at a bonfire");
    else if (LoadingNow(now)) ClearTalk("load screen");
    else if (!g_talk.map.empty() && !map.empty() && map != g_talk.map) ClearTalk("map change");
    else if (entry::IsOpen()) ClearTalk("start menu");
    else if (!g_talk.dialog && g_talk.havePos && minimap::LastPosition(pos) &&
             (pos[0] - g_talk.pos[0]) * (pos[0] - g_talk.pos[0]) + (pos[1] - g_talk.pos[1]) * (pos[1] - g_talk.pos[1]) +
                     (pos[2] - g_talk.pos[2]) * (pos[2] - g_talk.pos[2]) > kWalkAway * kWalkAway)
        ClearTalk("walked away");
    else if (!g_talk.dialog && now - g_talk.quietSince > kTalkQuietMs) ClearTalk("no talk menu for 45 s");
    return g_talk.id >= 0 && g_talk.bound && g_talk.dialog ? g_talk.name : "";
}

// ---- DSR (codex_npc.h). Render thread only.

// MsgMan (its FMGs at +8 + bnd id * 8): found through the NpcName getter exe+0x53db30, "mov esi, ecx; mov rax, [MsgMan];
// mov rcx, [rax+0x3c0]". Used only to log text.
constexpr const char* kDsrMsgPattern = "8B F1 48 8B 05 ?? ?? ?? ?? 48 8B 88 C0 03 00 00";
constexpr uintptr_t kDsrTalkFmg = 0x348, kDsrTalkFmgAlt = 0x10;    // Conversation (bnd 104, 1)
constexpr uintptr_t kDsrEventFmg = 0x330, kDsrEventFmgAlt = 0xf8;  // Event_text (bnd 101, 30)
// The talk state, G = [exe+0x1c88d98]: the line on screen at G+0x808 (-1: none; exe+0x71b870 returns its address and
// FrpgMenuDlgTalk's update copies it), and the talk list at [G+0xba0+8] (exe+0x71ba20; FrpgMenuDlgTalkMsgbox draws
// it): entries of 8 bytes from [+8] to [+0x10], each an Event_text id first.
constexpr const char* kDsrLinePattern = "48 8B 05 ?? ?? ?? ?? 48 05 08 08 00 00 C3";
constexpr const char* kDsrListPattern = "48 8B 05 ?? ?? ?? ?? 48 05 A0 0B 00 00 C3";
constexpr uintptr_t kDsrLine = 0x808, kDsrList = 0xba0 + 8;
// What only a bonfire's list offers: Level Up, Warp, Kindle, Reverse Hollowing.
constexpr int32_t kDsrBonfireTexts[] = {15000100, 15000150, 15000170, 15000270};
constexpr const char* kDsrTalk = "FrpgMenuDlgTalk@NS_FRPG";
constexpr const char* kDsrTalkList = "FrpgMenuDlgTalkMsgbox@NS_FRPG";
constexpr const char* kDsrWarp = "FrpgMenuDlgWarp@NS_FRPG";
constexpr ULONGLONG kDsrRestHoldMs = 400;

// The speaker, by the line's id: Conversation ids are <speaker><5 digits>. Built from the game's own Conversation
// FMG, each speaker's lines matched against the Dark Souls wiki's (Fandom) NPC pages (scratch codex-links run10;
// 0 is the intro, 200 and 240 matched no page and are left out). Names are the wiki's page titles.
struct DsrSpeakerName {
    int32_t group;
    const char* name;
};
constexpr DsrSpeakerName kDsrSpeakers[] = {
    {100, "Solaire of Astora"}, {110, "Darkmoon Knightess"}, {120, "Oscar, Knight of Astora"},
    {130, "Big Hat Logan"}, {140, "Griggs of Vinheim"}, {150, "Dusk of Oolacile"}, {160, "Anastacia of Astora"},
    {170, "Reah of Thorolund"}, {180, "Petrus of Thorolund"}, {190, "Vince of Thorolund"},
    {210, "Gwynevere, Princess of Sunlight"}, {220, "Dark Sun Gwyndolin"}, {230, "Laurentius of the Great Swamp"},
    {250, "Quelaag's Sister"}, {260, "Eingyi"}, {270, "Quelana of Izalith"}, {280, "Ingward"},
    {290, "Andre of Astora"}, {300, "Vamos"}, {310, "Giant Blacksmith"}, {320, "Rickert of Vinheim"},
    {330, "Undead Male Merchant"}, {340, "Undead Female Merchant"}, {350, "Crestfallen Merchant"},
    {360, "Domhnall of Zena"}, {370, "Crestfallen Warrior"}, {380, "Siegmeyer of Catarina"},
    {390, "Sieglinde of Catarina"}, {400, "Knight Lautrec of Carim"}, {410, "Shiva of the East"}, {420, "Patches"},
    {430, "Kingseeker Frampt"}, {440, "Darkstalker Kaathe"}, {460, "Crossbreed Priscilla"},
    {470, "Oswald of Carim"}, {480, "Alvina of the Darkroot Wood"}, {560, "Dusk of Oolacile"},
    {580, "Hawkeye Gough"}, {590, "Marvelous Chester"}, {600, "Lord's Blade Ciaran"}, {610, "Elizabeth"},
};

const char* DsrSpeaker(int32_t line) {
    if (line < 1000000) return nullptr;
    for (const auto& s : kDsrSpeakers)
        if (s.group == line / 100000) return s.name;
    return nullptr;
}

uintptr_t g_dsrMsgMan = 0;     // the address of the MsgMan pointer
uintptr_t g_dsrTalkState = 0;  // the address of G
std::atomic<bool> g_dsrResting{false};

// DSR's FMG (32-bit): group count +0xc, groups of 12 bytes at +0x1c (string index base, first id, last id), string
// offsets (i32) at fmg + [fmg+0x14], string = fmg + offset (UTF-16); as exe+0x53df10 reads it.
bool DsrFmgString(uintptr_t fmg, int32_t id, std::wstring& out) {
    int32_t count = 0, first = 0, last = 0, table = 0;
    if (!fmg || !ReadI32(fmg + 0xc, count) || count <= 0 || count > 100000) return false;
    if (!ReadI32(fmg + 0x20, first) || !ReadI32(fmg + 0x1c + (count - 1) * 12 + 8, last) || id < first || id > last)
        return false;
    int lo = 0, hi = count - 1, index = -1;
    while (lo <= hi) {
        int mid = (lo + hi) / 2;
        int32_t gBase = 0, gFirst = 0, gLast = 0;
        uintptr_t group = fmg + 0x1c + static_cast<uintptr_t>(mid) * 12;
        if (!ReadI32(group, gBase) || !ReadI32(group + 4, gFirst) || !ReadI32(group + 8, gLast)) return false;
        if (id > gLast) lo = mid + 1;
        else if (id < gFirst) hi = mid - 1;
        else {
            index = id - gFirst + gBase;
            break;
        }
    }
    int32_t offset = 0;
    if (index < 0 || !ReadI32(fmg + 0x14, table) || !table) return false;
    if (!ReadI32(fmg + table + static_cast<uintptr_t>(index) * 4, offset) || offset <= 0) return false;
    out.clear();
    for (uintptr_t at = fmg + offset; out.size() < 96; at += 2) {
        wchar_t c = 0;
        if (!SafeRead(reinterpret_cast<void*>(at), &c, sizeof(c))) return false;
        if (!c) break;
        out.push_back(c == L'\n' ? L' ' : c);
    }
    return !out.empty();
}

// Text by id from a MsgMan FMG, the patched one first (as the game's getters do), then the base one.
std::string DsrText(uintptr_t fmgField, uintptr_t altField, int32_t id) {
    uintptr_t man = 0, fmg = 0;
    std::wstring w;
    if (id < 0 || !g_dsrMsgMan || !ReadPtr(g_dsrMsgMan, man) || !man) return "";
    if (ReadPtr(man + fmgField, fmg) && DsrFmgString(fmg, id, w)) return Utf8(w);
    if (ReadPtr(man + altField, fmg) && DsrFmgString(fmg, id, w)) return Utf8(w);
    return "";
}

// MsgMan and G, found once (a few tries, 5 s apart).
bool DsrStatics(ULONGLONG now) {
    static int tries = 0;
    static ULONGLONG lastTry = 0;
    static bool failed = false;
    if (g_dsrTalkState || failed || (lastTry && now - lastTry < 5000)) return g_dsrTalkState != 0;
    lastTry = now;
    auto image = MainModule();
    auto msg = FindAll(image, ParsePattern(kDsrMsgPattern), 2);
    auto line = FindAll(image, ParsePattern(kDsrLinePattern), 2);
    auto list = FindAll(image, ParsePattern(kDsrListPattern), 2);
    uintptr_t a = line.size() == 1 ? reinterpret_cast<uintptr_t>(ResolveRelative(line[0], 3, 7)) : 0;
    uintptr_t b = list.size() == 1 ? reinterpret_cast<uintptr_t>(ResolveRelative(list[0], 3, 7)) : 0;
    if (!a || a != b) {
        if (++tries >= 6) {
            failed = true;
            Log("codex link: npc (dsr): talk state not found (%zu / %zu matches); no NPC or rest plate", line.size(),
                list.size());
        }
        return false;
    }
    g_dsrTalkState = a;
    if (msg.size() == 1) g_dsrMsgMan = reinterpret_cast<uintptr_t>(ResolveRelative(msg[0] + 2, 3, 7));
    uintptr_t base = reinterpret_cast<uintptr_t>(image.base);
    Log("codex link: npc (dsr): talk state at exe+0x%llx, MsgMan at exe+0x%llx",
        (unsigned long long)(g_dsrTalkState - base), (unsigned long long)(g_dsrMsgMan ? g_dsrMsgMan - base : 0));
    return true;
}

// The line on screen (-1: none).
int32_t DsrLine() {
    uintptr_t g = 0;
    int32_t id = -1;
    if (!ReadPtr(g_dsrTalkState, g) || !g || !ReadI32(g + kDsrLine, id)) return -1;
    return id;
}

// The talk list's Event_text ids (at most 16; none when it reads wrong).
std::vector<int32_t> DsrList() {
    std::vector<int32_t> out;
    uintptr_t g = 0, list = 0, begin = 0, end = 0;
    if (!ReadPtr(g_dsrTalkState, g) || !g || !ReadPtr(g + kDsrList, list) || !list || !ReadPtr(list + 8, begin) ||
        !ReadPtr(list + 0x10, end) || end < begin || (end - begin) % 8 || end - begin > 16 * 8)
        return out;
    for (uintptr_t at = begin; at < end; at += 8) {
        int32_t id = -1;
        if (!ReadI32(at, id)) return {};
        out.push_back(id);
    }
    return out;
}

// Resting at a bonfire: the Warp page is up, or the talk list (with a talk or its list on screen) offers what only a
// bonfire's menu does (Level Up, Warp, Kindle, Reverse Hollowing); held kDsrRestHoldMs after.
bool DsrRestTick(ULONGLONG now, bool talking, const std::vector<int32_t>& list) {
    static ULONGLONG restUntil = 0;
    static bool resting = false;
    bool bonfire = false;
    if (talking)
        for (int32_t id : list)
            for (int32_t b : kDsrBonfireTexts) bonfire = bonfire || id == b;
    bool warp = entry::ActiveObject(kDsrWarp, now) != 0;
    if (warp || bonfire) restUntil = now + kDsrRestHoldMs;
    bool r = warp || bonfire || now < restUntil;
    if (r != resting) {
        resting = r;
        Log("codex link: npc (dsr): %s%s", r ? "resting at a bonfire" : "no bonfire menu",
            r ? (warp ? " (Warp page)" : " (its talk list)") : "");
    }
    return resting;
}

// The NPC plate: the speaker of a line said while FrpgMenuDlgTalk lives is latched until that talk closes, and offered
// meanwhile (not while resting).
void DsrTick(GameId game, ULONGLONG now) {
    static uintptr_t talk = 0;
    static int32_t lastLine = -1;
    static std::vector<int32_t> lastList;
    static const char* speaker = nullptr;
    if (!DsrStatics(now)) return;
    uintptr_t t = entry::ActiveObject(kDsrTalk, now);
    bool talking = t || entry::ActiveObject(kDsrTalkList, now);
    if (t != talk) {
        if (t) Log("codex link: npc talk menu open (%s at %p)", kDsrTalk, reinterpret_cast<void*>(t));
        else Log("codex link: npc talk menu closed%s", speaker ? "; npc latch cleared" : "");
        talk = t;
        if (!t) {
            speaker = nullptr;
            lastLine = -1;  // the next talk logs its first line again
        }
    }
    int32_t line = DsrLine();
    std::vector<int32_t> list = DsrList();
    // The field flickers to -1 between redraws of the same line (run 11), so only a new id counts.
    if (line >= 0 && line != lastLine) {
        const char* s = DsrSpeaker(line);
        Log("codex link: npc line %d (%s) \"%s\"", line, s ? s : "no known speaker",
            DsrText(kDsrTalkFmg, kDsrTalkFmgAlt, line).c_str());
        lastLine = line;
    }
    if (line >= 0 && t && line == lastLine) {
        const char* s = DsrSpeaker(line);
        if (s && s != speaker) {
            speaker = s;
            Log("codex link: npc latch \"%s\" (line %d)", s, line);
        }
    }
    if (talking && list != lastList) {
        std::string items;
        for (int32_t id : list)
            items += " " + std::to_string(id) + " \"" + DsrText(kDsrEventFmg, kDsrEventFmgAlt, id) + "\"";
        Log("codex link: npc talk list:%s", items.empty() ? " (empty)" : items.c_str());
        lastList = list;
    }
    bool resting = DsrRestTick(now, talking, list);
    g_dsrResting.store(resting, std::memory_order_relaxed);
    if (t && speaker && !resting) codexlink::Offer(codexlink::Kind::Npc, codexlink::NpcQuery(game, speaker), 300);
}


// ---- DS2 (codex_npc.h): resting, by the bonfire's own menu. Render thread only.

// FeGroupTestBonfireTop (vtable exe+0x10ba4b8, 42 slots) is the menu a lit bonfire opens. Several instances live at once:
// the menu's own carry 0x2a at +8 and a state at +0x58 (3 while the menu is up, 5 after it closed; runs 13-14), but
// launcher_entry only ever reports a template (+8 = 0, state 0) that the opening calls run on (runs 14-15). So a call on
// the class (the menu opening) starts a scan of the game's private memory for the class's vtable on a worker thread
// (about 0.5 s, as codex_probe's dump scan); the 0x2a instances it finds are kept while their vtable stays, and resting
// lasts while one reads state 3.
constexpr const char* kDs2BonfireMenu = "FeGroupTestBonfireTop";
constexpr uintptr_t kDs2BonfireKind = 0x8, kDs2BonfireState = 0x58;
constexpr uint32_t kDs2BonfireMenuKind = 0x2a;
constexpr int32_t kDs2BonfireOpen = 3;
constexpr ULONGLONG kDs2RescanMs = 3000;
std::atomic<bool> g_ds2Resting{false};
std::mutex g_ds2ScanMutex;
std::vector<uintptr_t> g_ds2Found;  // guarded by g_ds2ScanMutex
std::atomic<bool> g_ds2Scanning{false};

// Worker thread: every object in private read-write memory whose first qword is vtable and +8 is the menu's kind.
void Ds2Scan(uintptr_t vtable) {
    std::vector<uintptr_t> found;
    std::vector<uintptr_t> chunk(0x10000 / 8);
    uint8_t* cursor = reinterpret_cast<uint8_t*>(0x10000);
    uint8_t* const top = reinterpret_cast<uint8_t*>(0x7FFFFFFF0000);
    while (cursor < top && found.size() < 32) {
        MEMORY_BASIC_INFORMATION mbi{};
        if (!VirtualQuery(cursor, &mbi, sizeof(mbi))) break;
        auto start = static_cast<uint8_t*>(mbi.BaseAddress);
        auto stop = start + mbi.RegionSize;
        if (mbi.State == MEM_COMMIT && (mbi.Protect & 0xFF) == PAGE_READWRITE && !(mbi.Protect & PAGE_GUARD) &&
            mbi.Type == MEM_PRIVATE) {
            for (uint8_t* at = start; at < stop; at += 0x10000) {
                size_t len = static_cast<size_t>(stop - at) < 0x10000 ? static_cast<size_t>(stop - at) : 0x10000;
                if (!SafeRead(at, chunk.data(), len)) continue;
                for (size_t i = 0; i + 1 < len / 8; i++)
                    if (chunk[i] == vtable && static_cast<uint32_t>(chunk[i + 1]) == kDs2BonfireMenuKind)
                        found.push_back(reinterpret_cast<uintptr_t>(at) + i * 8);
            }
        }
        cursor = stop > cursor ? stop : cursor + 0x1000;
    }
    {
        std::lock_guard<std::mutex> lock(g_ds2ScanMutex);
        g_ds2Found = std::move(found);
    }
    g_ds2Scanning.store(false);
}

void Ds2Tick(ULONGLONG now) {
    static std::set<uintptr_t> kept;
    static uintptr_t vtable = 0;
    static ULONGLONG lastScan = 0;
    static int32_t lastState = -2;
    static bool resting = false;
    uintptr_t called = entry::ActiveObject(kDs2BonfireMenu, now);
    if (called && !vtable) ReadPtr(called, vtable);
    if (called && vtable && !g_ds2Scanning.load() && now - lastScan > kDs2RescanMs) {
        lastScan = now;
        g_ds2Scanning.store(true);
        std::thread(Ds2Scan, vtable).detach();
    }
    {
        std::lock_guard<std::mutex> lock(g_ds2ScanMutex);
        for (uintptr_t m : g_ds2Found)
            if (kept.insert(m).second)
                Log("codex link: npc (ds2): bonfire menu instance %p (%zu kept)", reinterpret_cast<void*>(m), kept.size());
        g_ds2Found.clear();
    }
    int32_t state = -1;
    for (auto it = kept.begin(); it != kept.end();) {
        uintptr_t vt = 0;
        int32_t kind = 0, s = -1;
        if (!ReadPtr(*it, vt) || vt != vtable || !ReadI32(*it + kDs2BonfireKind, kind) ||
            static_cast<uint32_t>(kind) != kDs2BonfireMenuKind) {
            it = kept.erase(it);
            continue;
        }
        if (ReadI32(*it + kDs2BonfireState, s) && (state < 0 || s == kDs2BonfireOpen)) state = s;
        ++it;
    }
    if (state != lastState) {
        Log("codex link: npc (ds2): bonfire menu state %d", state);
        lastState = state;
    }
    bool r = state == kDs2BonfireOpen;
    if (r != resting) {
        resting = r;
        Log("codex link: npc (ds2): %s", r ? "resting at a bonfire (its menu)" : "no bonfire menu");
    }
    g_ds2Resting.store(resting, std::memory_order_relaxed);
}


// ---- DS2 (codex_npc.h): the NPC being talked to, by its subtitle's text id. Render thread, except the detour.

// FeTalk::Show (exe+0x50fa50; this = the FeTalk subtitle element, edx = the map's talk FMG, r8d = the text id) sets
// [this+0x1c] = 1 while the line is up (its update clears it when the line's time runs out). Talk text ids are
// <speaker><4 digits> (Emerald Herald 7000xxxx, the Fire Keepers 7050xxxx), mapped to the wiki's page titles
// (kDs2Speakers: built offline from the game's talk FMGs, each speaker's lines matched against the DS2 wiki's
// (wiki.gg) and Fandom's NPC pages, codex-links 2026-11-05; 1 (the intro) and 7590 matched no page and are left out).
constexpr const char* kDs2ShowPattern =
    "48 89 5C 24 20 89 54 24 10 55 57 41 56 48 83 EC 60 48 8B 59 08 F3 0F 10 84 24 A0 00 00 00";
constexpr uintptr_t kDs2TalkShown = 0x1c;
constexpr ULONGLONG kDs2TalkHoldMs = 1500;

struct Ds2SpeakerName {
    int32_t group;
    const char* name;
};
constexpr Ds2SpeakerName kDs2Speakers[] = {
    {3070, "Vengarl of Forossa"}, {5020, "Manscorpion Tark"}, {5060, "Grave Warden Agdayne"}, {5120, "Vendrick"},
    {5130, "Vendrick"}, {6000, "Ancient Dragon"}, {6270, "Nashandra"}, {6920, "Aldia, Scholar of the First Sin"},
    {7000, "Emerald Herald"}, {7020, "Nashandra"}, {7040, "Laddersmith Gilligan"}, {7050, "Strowen"},
    {7211, "Chancellor Wellager"}, {7230, "Housekeeper Milibeth"}, {7240, "Captain Drummond"},
    {7250, "Darkdiver Grandahl"}, {7260, "Lonesome Gavlan"}, {7410, "Saulden, the Crestfallen Warrior"},
    {7420, "Creighton the Wanderer"}, {7430, "Benhart of Jugo"}, {7440, "Mild-Mannered Pate"},
    {7510, "Cale the Cartographer"}, {7520, "Lucatiel of Mirrah"}, {7530, "Belfry Guard"}, {7531, "Belfry Guard"},
    {7540, "Merchant Hag Melentia"}, {7560, "The Rat King"}, {7581, "Alsanna, Silent Oracle"}, {7600, "Milfanito"},
    {7601, "Milfanito"}, {7610, "Maughlin the Armorer"}, {7620, "Stone Trader Chloanne"},
    {7630, "Rosabeth of Melfia"}, {7640, "Blacksmith Lenigrast"}, {7643, "Steady Hand McDuff"},
    {7660, "Carhillion of the Fold"}, {7680, "Straid of Olaphis"}, {7690, "Licia of Lindeldt"},
    {7700, "Felkin the Outcast"}, {7710, "Royal Sorcerer Navlaan"}, {7720, "Magerold of Lanafir"},
    {7750, "Weaponsmith Ornifex"}, {7770, "Sweet Shalquoir"}, {7830, "Titchy Gren"}, {7840, "Cromwell the Pardoner"},
    {7850, "Blue Sentinel Targray"}, {7860, "Sparkling Sisters Dyna & Tillo"},
};

const char* Ds2Speaker(int32_t text) {
    if (text < 10000000) return nullptr;
    for (const auto& s : kDs2Speakers)
        if (s.group == text / 10000) return s.name;
    return nullptr;
}

using Ds2ShowFn = uintptr_t(__fastcall*)(uintptr_t, uintptr_t, uintptr_t, uintptr_t);
Ds2ShowFn g_ds2ShowOriginal = nullptr;
std::atomic<uintptr_t> g_ds2TalkObject{0};
std::atomic<int32_t> g_ds2TalkText{-1};
std::atomic<uint64_t> g_ds2TalkCount{0};

// Game thread: the line just shown, before the game shows it (the original runs unchanged).
uintptr_t __fastcall Ds2ShowDetour(uintptr_t self, uintptr_t map, uintptr_t text, uintptr_t r9) {
    g_ds2TalkObject.store(self, std::memory_order_relaxed);
    g_ds2TalkText.store(static_cast<int32_t>(text), std::memory_order_relaxed);
    g_ds2TalkCount.fetch_add(1, std::memory_order_release);
    return g_ds2ShowOriginal(self, map, text, r9);
}

// Hooks FeTalk::Show once (a few tries, 5 s apart).
bool Ds2TalkHooked(ULONGLONG now) {
    static int tries = 0;
    static ULONGLONG lastTry = 0;
    static bool done = false, failed = false;
    if (done || failed || (lastTry && now - lastTry < 5000)) return done;
    lastTry = now;
    auto image = MainModule();
    auto m = FindAll(image, ParsePattern(kDs2ShowPattern), 2);
    if (m.size() != 1) {
        if (++tries >= 6) {
            failed = true;
            Log("codex link: npc (ds2): FeTalk::Show not found (%zu matches); no NPC plate", m.size());
        }
        return false;
    }
    MH_STATUS init = MH_Initialize();
    if ((init != MH_OK && init != MH_ERROR_ALREADY_INITIALIZED) ||
        MH_CreateHook(m[0], reinterpret_cast<void*>(&Ds2ShowDetour), reinterpret_cast<void**>(&g_ds2ShowOriginal)) != MH_OK ||
        MH_EnableHook(m[0]) != MH_OK) {
        failed = true;
        Log("codex link: npc (ds2): FeTalk::Show hook failed; no NPC plate");
        return false;
    }
    done = true;
    Log("codex link: npc (ds2): FeTalk::Show exe+0x%llx hooked",
        (unsigned long long)(reinterpret_cast<uintptr_t>(m[0]) - reinterpret_cast<uintptr_t>(image.base)));
    return true;
}

// The speaker of the line on screen, latched at each new line, offered while it shows (and kDs2TalkHoldMs after,
// between lines), never while resting.
void Ds2TalkTick(GameId game, ULONGLONG now, bool resting) {
    static uint64_t seen = 0;
    static const char* speaker = nullptr;
    static ULONGLONG shownUntil = 0;
    if (!Ds2TalkHooked(now)) return;
    uint64_t count = g_ds2TalkCount.load(std::memory_order_acquire);
    if (count != seen) {
        seen = count;
        int32_t text = g_ds2TalkText.load(std::memory_order_relaxed);
        const char* s = Ds2Speaker(text);
        Log("codex link: npc (ds2): line %d (%s)", text, s ? s : "no known speaker");
        if (s != speaker && s) Log("codex link: npc latch \"%s\" (line %d)", s, text);
        speaker = s;
    }
    int32_t shown = 0;
    uintptr_t talk = g_ds2TalkObject.load(std::memory_order_relaxed);
    if (talk && ReadI32(talk + kDs2TalkShown, shown) && shown) shownUntil = now + kDs2TalkHoldMs;
    if (speaker && now >= shownUntil) {
        Log("codex link: npc talk ended; npc latch cleared");
        speaker = nullptr;
    }
    if (speaker && !resting) codexlink::Offer(codexlink::Kind::Npc, codexlink::NpcQuery(game, speaker), 300);
}

}  // namespace

bool MenuResting() {
    return g_dsrResting.load(std::memory_order_relaxed) || g_ds2Resting.load(std::memory_order_relaxed);
}

void Tick(GameId game, ULONGLONG now, bool resting) {
    static int32_t lastId = -1;
    static std::string name;
    if (game == GameId::Ds2 && codexlink::Enabled()) {
        Ds2Tick(now);
        Ds2TalkTick(game, now, g_ds2Resting.load(std::memory_order_relaxed));
        return;
    }
    if (game == GameId::Dsr && codexlink::Enabled()) {
        DsrTick(game, now);
        return;
    }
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
    if (cfg.cls.empty() || cfg.offset < 0) {
        std::string talk = TalkTick(repo, now, resting);
        if (!talk.empty()) codexlink::Offer(codexlink::Kind::Npc, codexlink::NpcQuery(game, talk), 300);
        return;
    }
    // The place an earlier run's scan found (npc_class / npc_offset), instead of the latch.
    int32_t id = -1;
    for (uintptr_t object : entry::ActiveObjects(cfg.cls, now)) {
        int32_t v = -1;
        if (ReadI32(object + static_cast<uintptr_t>(cfg.offset), v) && v >= 0 && !NpcName(repo, v).empty()) {
            id = v;
            break;
        }
    }
    if (id != lastId) {
        name = NpcName(repo, id);
        if (id < 0) Log("codex link: npc %s+0x%lx: no name", cfg.cls.c_str(), cfg.offset);
        else Log("codex link: npc name id=%d name=\"%s\"", id, name.c_str());
        lastId = id;
    }
    if (id >= 0 && !name.empty()) codexlink::Offer(codexlink::Kind::Npc, codexlink::NpcQuery(game, name), 300);
}

}  // namespace codexnpc
}  // namespace autoboot

namespace autoboot {
namespace codexnpc {

std::string Ds3Text(const uint32_t* banks, int count, int32_t id, ULONGLONG now) {
    uintptr_t repo = Repository(now), r = 0;
    std::wstring w;
    if (!repo || id < 0 || !ReadPtr(repo, r) || !r) return "";
    for (int i = 0; i < count; i++)
        if (FmgString(r, banks[i], id, w)) return Utf8(w);
    return "";
}

std::string DsrText(uint32_t patchBank, uint32_t baseBank, int32_t id, ULONGLONG now) {
    DsrStatics(now);
    return DsrText(8 + patchBank * 8, 8 + baseBank * 8, id);
}

}  // namespace codexnpc
}  // namespace autoboot
