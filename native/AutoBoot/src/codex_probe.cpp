// Discovery probe for "View in Codex" (codex_link.h), test runs only: [codex_link] probe = 1.
//
// Finds where each game keeps the highlighted inventory item and the NPC being talked to. Two sources of raw memory,
// written to codex-probe.bin next to the dll for offline analysis (tools: scratch\codex-links\probe_scan.py):
//   1. A hook on one vtable slot ([codex_link] hook_class / hook_slot; DS3 default ItemSelectDialog@AppMenu slot 6,
//      which runs once per cursor move in the inventory and equipment lists, run1 2026-11-05). Each call records its
//      register arguments and dumps the object and what they point at, after the original has run.
//   2. The dump key ([codex_link] dump_key, F7): every live instance of the classes in dump_classes (found by
//      scanning private memory for their vtable pointer) is dumped, with one level of pointees.
// Record: "CDXP" u32 kind (1 hook, 2 key) u64 tick u32 nameLen name, u64 args[4], then blocks of
// (u64 address, u32 size, bytes) ended by an address of 0.
#include "codex_probe.h"

#include <MinHook.h>

#include <atomic>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <string>
#include <vector>

#include "input.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace codexprobe {
namespace {

std::wstring IniRaw(const wchar_t* key, const wchar_t* fallback) {
    wchar_t buf[2048];
    const wchar_t* kUnset = L"\x01";
    GetPrivateProfileStringW(L"codex_link", key, kUnset, buf, 2048, SiblingPath(L"dscboot-local.ini").c_str());
    if (wcscmp(buf, kUnset) != 0) return buf;
    GetPrivateProfileStringW(L"codex_link", key, fallback, buf, 2048, SiblingPath(L"dscboot.ini").c_str());
    return buf;
}

std::string Ini(const wchar_t* key, const char* fallback) {
    std::wstring wf(fallback, fallback + strlen(fallback));
    std::string out;
    for (wchar_t c : IniRaw(key, wf.c_str())) out.push_back(static_cast<char>(c));
    return out;
}

std::vector<std::string> Split(const std::string& list) {
    std::vector<std::string> out;
    std::string cur;
    for (char c : list + ",") {
        if (c == ',') {
            while (!cur.empty() && cur.back() == ' ') cur.pop_back();
            size_t s = cur.find_first_not_of(' ');
            if (s != std::string::npos) out.push_back(cur.substr(s));
            cur.clear();
        } else {
            cur.push_back(c);
        }
    }
    return out;
}

const char* DefaultHookClass(GameId game) {
    switch (game) {
        case GameId::Ds3: return "ItemSelectDialog@AppMenu";
        case GameId::Dsr: return "FrpgMenuDlgInventory@NS_FRPG";
        default: return "";
    }
}

const char* DefaultDumpClasses(GameId game) {
    switch (game) {
        case GameId::Ds3:
            return "ItemSelectDialog@AppMenu,GaitemInventoryMenu@AppMenu,ItemStatusWindow@AppMenu,"
                   "SprjEzStateTalkEnv@NS_SPRJ,SprjEzStateTalkEvent@NS_SPRJ,SprjWorldTalkManImpl@NS_SPRJ,"
                   "SprjEventSimpleTalkCtrl@NS_SPRJ,GenericListSelectDialog@AppMenu,CommandSelectDialog@AppMenu,"
                   "CaptionMenuWindow@AppMenu,FrpgMenuDlgTalk@NS_SPRJ";
        case GameId::Dsr:
            return "FrpgMenuDlgInventory@NS_FRPG,FrpgMenuDlgEquipItemList@NS_FRPG,FrpgMenuDlgTalk@NS_FRPG,"
                   "EzStateTalkEnv@NS_FRPG,EzStateTalkEvent@NS_FRPG,WorldTalkManImpl@NS_FRPG";
        default: return "";
    }
}

struct Region {
    uint8_t* start;
    uint8_t* end;
    bool exec;
};

std::vector<Region> Regions(uint8_t* from, uint8_t* to, bool privateOnly) {
    std::vector<Region> out;
    uint8_t* cursor = from;
    while (cursor < to) {
        MEMORY_BASIC_INFORMATION mbi{};
        if (!VirtualQuery(cursor, &mbi, sizeof(mbi))) break;
        auto start = static_cast<uint8_t*>(mbi.BaseAddress);
        auto stop = start + mbi.RegionSize;
        if (stop > to) stop = to;
        DWORD p = mbi.Protect & 0xFF;
        bool readable = mbi.State == MEM_COMMIT && !(mbi.Protect & PAGE_GUARD) && p != PAGE_NOACCESS && p != 0 && p != PAGE_EXECUTE;
        bool exec = p == PAGE_EXECUTE_READ || p == PAGE_EXECUTE_READWRITE || p == PAGE_EXECUTE_WRITECOPY;
        bool rw = p == PAGE_READWRITE;
        if (readable && (!privateOnly || (rw && mbi.Type == MEM_PRIVATE))) out.push_back({start, stop, exec});
        cursor = stop > cursor ? stop : cursor + 0x1000;
    }
    return out;
}

uint8_t* FindBytes(const std::vector<Region>& regions, const char* bytes, size_t n) {
    for (const auto& r : regions) {
        if (static_cast<size_t>(r.end - r.start) < n) continue;
        for (uint8_t* p = r.start; p + n <= r.end; p++) {
            p = static_cast<uint8_t*>(memchr(p, bytes[0], static_cast<size_t>(r.end - p) - n + 1));
            if (!p) break;
            if (memcmp(p, bytes, n) == 0) return p;
        }
    }
    return nullptr;
}

// As launcher_entry.cpp's FindVtable: type descriptor name -> complete object locator -> vtable.
uintptr_t FindVtable(const std::vector<Region>& regions, uintptr_t base, const std::string& name) {
    std::string mangled = ".?AV" + name + "@@";
    uint8_t* text = FindBytes(regions, mangled.c_str(), mangled.size() + 1);
    if (!text) return 0;
    uint32_t tdRva = static_cast<uint32_t>(reinterpret_cast<uintptr_t>(text) - 0x10 - base);
    uintptr_t col = 0;
    for (const auto& r : regions) {
        if (col) break;
        auto* p = reinterpret_cast<uint32_t*>((reinterpret_cast<uintptr_t>(r.start) + 3) & ~uintptr_t(3));
        for (; reinterpret_cast<uint8_t*>(p + 6) <= r.end; p++) {
            if (p[3] != tdRva || p[0] != 1 || p[1] != 0) continue;
            if (p[5] != static_cast<uint32_t>(reinterpret_cast<uintptr_t>(p) - base)) continue;
            col = reinterpret_cast<uintptr_t>(p);
            break;
        }
    }
    if (!col) return 0;
    for (const auto& r : regions) {
        auto* q = reinterpret_cast<uintptr_t*>((reinterpret_cast<uintptr_t>(r.start) + 7) & ~uintptr_t(7));
        for (; reinterpret_cast<uint8_t*>(q + 2) <= r.end; q++)
            if (*q == col) return reinterpret_cast<uintptr_t>(q + 1);
    }
    return 0;
}

std::mutex g_fileMutex;
FILE* g_file = nullptr;
std::atomic<int> g_hookRecords{0};
ModuleImage g_image;

struct Dumped {
    std::string name;
    uintptr_t vtable = 0;
};
std::vector<Dumped> g_dumpClasses;
std::atomic<bool> g_ready{false};
UINT g_dumpKey = VK_F7;
bool g_lastKey = false;

bool Readable(uintptr_t at, size_t n) {
    if (at < 0x10000 || at > 0x7FFFFFFFFFFF) return false;
    uint8_t probe;
    return SafeRead(reinterpret_cast<void*>(at), &probe, 1) && SafeRead(reinterpret_cast<void*>(at + n - 1), &probe, 1);
}

void Block(std::vector<uint8_t>& out, uintptr_t at, uint32_t size) {
    std::vector<uint8_t> bytes(size);
    if (!SafeRead(reinterpret_cast<void*>(at), bytes.data(), size)) return;
    uint64_t a = at;
    out.insert(out.end(), reinterpret_cast<uint8_t*>(&a), reinterpret_cast<uint8_t*>(&a) + 8);
    out.insert(out.end(), reinterpret_cast<uint8_t*>(&size), reinterpret_cast<uint8_t*>(&size) + 4);
    out.insert(out.end(), bytes.begin(), bytes.end());
}

// The object (or argument) and one level of what it points at: heap pointers only, not into the exe image.
void Deep(std::vector<uint8_t>& out, uintptr_t at, uint32_t size, uint32_t childSize, int maxChildren) {
    if (!Readable(at, size)) return;
    Block(out, at, size);
    std::vector<uint8_t> bytes(size);
    if (!SafeRead(reinterpret_cast<void*>(at), bytes.data(), size)) return;
    int children = 0;
    uintptr_t imageLo = reinterpret_cast<uintptr_t>(g_image.base), imageHi = imageLo + g_image.size;
    for (size_t i = 0; i + 8 <= size && children < maxChildren; i += 8) {
        uintptr_t p;
        memcpy(&p, &bytes[i], 8);
        if (p >= imageLo && p < imageHi) continue;
        if (!Readable(p, childSize)) continue;
        Block(out, p, childSize);
        children++;
    }
}

void Write(uint32_t kind, const std::string& name, const uintptr_t args[4], const std::vector<uint8_t>& blocks) {
    std::lock_guard<std::mutex> lock(g_fileMutex);
    if (!g_file) {
        g_file = _wfopen(SiblingPath(L"codex-probe.bin").c_str(), L"ab");
        if (!g_file) return;
    }
    uint64_t tick = GetTickCount64();
    uint32_t len = static_cast<uint32_t>(name.size());
    fwrite("CDXP", 1, 4, g_file);
    fwrite(&kind, 4, 1, g_file);
    fwrite(&tick, 8, 1, g_file);
    fwrite(&len, 4, 1, g_file);
    fwrite(name.data(), 1, len, g_file);
    for (int i = 0; i < 4; i++) {
        uint64_t a = args[i];
        fwrite(&a, 8, 1, g_file);
    }
    fwrite(blocks.data(), 1, blocks.size(), g_file);
    uint64_t end = 0;
    fwrite(&end, 8, 1, g_file);
    fflush(g_file);
}

using Fn = uintptr_t(__fastcall*)(uintptr_t, uintptr_t, uintptr_t, uintptr_t);
Fn g_original = nullptr;
std::string g_hookName;

uintptr_t __fastcall Detour(uintptr_t a, uintptr_t b, uintptr_t c, uintptr_t d) {
    uintptr_t r = g_original(a, b, c, d);
    if (g_hookRecords < 400) {
        g_hookRecords++;
        std::vector<uint8_t> blocks;
        uintptr_t args[4] = {a, b, c, d};
        Deep(blocks, a, 0x600, 0x200, 96);
        for (int i = 1; i < 4; i++) Deep(blocks, args[i], 0x100, 0x100, 16);
        Write(1, g_hookName, args, blocks);
        Log("codex probe: %s call %d (rcx %p rdx %p r8 %p r9 %p)", g_hookName.c_str(), g_hookRecords.load(),
            reinterpret_cast<void*>(a), reinterpret_cast<void*>(b), reinterpret_cast<void*>(c), reinterpret_cast<void*>(d));
    }
    return r;
}

// A slot launcher_entry has already wrapped points at its thunk (outside the image): its original is the imm64 of
// the thunk's last mov rax (bytes 27-36: 48 B8 imm64, then FF E0).
uintptr_t Unthunk(uintptr_t fn) {
    uintptr_t lo = reinterpret_cast<uintptr_t>(g_image.base), hi = lo + g_image.size;
    if (fn >= lo && fn < hi) return fn;
    uint8_t t[40];
    if (!SafeRead(reinterpret_cast<void*>(fn), t, sizeof(t))) return 0;
    if (t[27] != 0x48 || t[28] != 0xB8 || t[37] != 0xFF || t[38] != 0xE0) return 0;
    uintptr_t original;
    memcpy(&original, t + 29, 8);
    return original >= lo && original < hi ? original : 0;
}

}  // namespace

bool Enabled() {
    static const bool on = Ini(L"probe", "0") == "1";
    return on;
}

void Install(GameId game) {
    static std::atomic<bool> done{false};
    if (!Enabled() || done.exchange(true)) return;
    g_image = MainModule();
    if (!g_image.base) return;
    auto regions = Regions(g_image.base, g_image.base + g_image.size, false);
    uintptr_t base = reinterpret_cast<uintptr_t>(g_image.base);
    std::string key = Ini(L"dump_key", "F7");
    if (key.size() >= 2 && (key[0] == 'F' || key[0] == 'f')) g_dumpKey = VK_F1 + atoi(key.c_str() + 1) - 1;

    for (const auto& name : Split(Ini(L"dump_classes", DefaultDumpClasses(game)))) {
        uintptr_t vt = FindVtable(regions, base, name);
        Log("codex probe: dump class %s: %s", name.c_str(), vt ? "found" : "NOT found");
        if (vt) g_dumpClasses.push_back({name, vt});
    }

    g_hookName = Ini(L"hook_class", DefaultHookClass(game));
    int slot = atoi(Ini(L"hook_slot", game == GameId::Ds3 ? "6" : "-1").c_str());
    if (!g_hookName.empty() && slot >= 0) {
        uintptr_t vt = FindVtable(regions, base, g_hookName), fn = 0;
        if (vt && ReadPtr(vt + slot * 8, fn)) fn = Unthunk(fn);
        MH_STATUS init = MH_Initialize();
        if (!fn) {
            Log("codex probe: hook %s slot %d: function not found", g_hookName.c_str(), slot);
        } else if ((init != MH_OK && init != MH_ERROR_ALREADY_INITIALIZED) ||
                   MH_CreateHook(reinterpret_cast<void*>(fn), reinterpret_cast<void*>(&Detour), reinterpret_cast<void**>(&g_original)) != MH_OK ||
                   MH_EnableHook(reinterpret_cast<void*>(fn)) != MH_OK) {
            Log("codex probe: hook %s slot %d at exe+0x%llx: MinHook failed", g_hookName.c_str(), slot,
                static_cast<unsigned long long>(fn - base));
        } else {
            Log("codex probe: hooked %s slot %d at exe+0x%llx", g_hookName.c_str(), slot, static_cast<unsigned long long>(fn - base));
        }
    }
    g_ready = true;
}

void Tick() {
    if (!g_ready) return;
    bool key = keyboard::GameHasFocus() && (GetAsyncKeyState(static_cast<int>(g_dumpKey)) & 0x8000);
    bool edge = key && !g_lastKey;
    g_lastKey = key;
    if (!edge) return;
    static int n = 0;
    ++n;
    Log("codex probe: dump %d: scanning memory for %zu classes", n, g_dumpClasses.size());
    // Private read-write memory only: that is where the game's heaps live.
    auto heap = Regions(reinterpret_cast<uint8_t*>(0x10000), reinterpret_cast<uint8_t*>(0x7FFFFFFF0000), true);
    for (const auto& c : g_dumpClasses) {
        int found = 0;
        // Copied in chunks with fault-free reads: a region can be freed while it is scanned.
        static std::vector<uintptr_t> chunk(0x10000 / 8);
        for (const auto& r : heap) {
            if (found >= 8) break;
            for (uint8_t* at = r.start; at < r.end && found < 8; at += 0x10000) {
                size_t len = static_cast<size_t>(r.end - at) < 0x10000 ? static_cast<size_t>(r.end - at) : 0x10000;
                if (!SafeRead(at, chunk.data(), len)) continue;
                for (size_t i = 0; i < len / 8 && found < 8; i++) {
                    if (chunk[i] != c.vtable) continue;
                    uintptr_t obj = reinterpret_cast<uintptr_t>(at) + i * 8;
                    if (obj == reinterpret_cast<uintptr_t>(&c.vtable)) continue;  // our own copy
                    std::vector<uint8_t> blocks;
                    Deep(blocks, obj, 0x400, 0x100, 64);
                    uintptr_t args[4] = {obj, static_cast<uintptr_t>(n), 0, 0};
                    Write(2, c.name, args, blocks);
                    found++;
                }
            }
        }
        Log("codex probe: dump %d: %s: %d instance(s)", n, c.name.c_str(), found);
    }
}

}  // namespace codexprobe
}  // namespace autoboot
