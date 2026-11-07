#include "attunetrace.h"

#include <windows.h>
#include <tlhelp32.h>

#include <atomic>
#include <cstring>
#include <map>
#include <string>
#include <vector>

#include "attunetrace_model.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace attunetrace {
namespace {

constexpr int kMaxHits = 4096;
constexpr int kRets = 6;

struct Hit {
    int slot;
    uint64_t rip;
    uint64_t rets[kRets];
};

Hit g_hits[kMaxHits];
std::atomic<int> g_next{0};
std::atomic<long> g_total[4];
std::atomic<bool> g_armed{false};
uint64_t g_watch[4] = {0, 0, 0, 0};
// Every address ever put in DR0-DR3 by this unit: a hit on one of them is ours even after disarming (a thread can still
// trap between g_armed = false and its debug registers being cleared; unhandled, the game would crash, test/attunetrace_live_test).
constexpr int kMaxUsed = 64;
std::atomic<uint64_t> g_used[kMaxUsed];
std::atomic<int> g_usedCount{0};
void RememberWatch(uint64_t a) {
    if (!a) return;
    int n = std::min(g_usedCount.load(), kMaxUsed);
    for (int i = 0; i < n; ++i) if (g_used[i].load() == a) return;
    int i = g_usedCount.fetch_add(1);
    if (i < kMaxUsed) g_used[i] = a;
}
bool WasOurs(uint64_t a) {
    int n = std::min(g_usedCount.load(), kMaxUsed);
    for (int i = 0; i < n; ++i) if (a && g_used[i].load() == a) return true;
    return false;
}
uint64_t g_modBase = 0, g_modSize = 0;
PVOID g_veh = nullptr;

DWORD IniInt(const wchar_t* key, DWORD fallback) {
    return GetPrivateProfileIntW(L"trace", key, static_cast<INT>(fallback), SiblingPath(L"dscboot.ini").c_str());
}

bool InModule(uint64_t a) { return a >= g_modBase && a < g_modBase + g_modSize; }

// The vectored handler: a data breakpoint of ours (DR6 B0-B3) records the instruction after the access and the first
// return addresses into the game's image found on the stack. No logging here (the logger thread writes the hits).
LONG CALLBACK OnException(EXCEPTION_POINTERS* info) {
    if (info->ExceptionRecord->ExceptionCode != EXCEPTION_SINGLE_STEP) return EXCEPTION_CONTINUE_SEARCH;
    CONTEXT* c = info->ContextRecord;
    DWORD64 status = c->Dr6 & 0xF;
    // ours: a triggered slot whose address this unit set (else the game's own single step: not touched)
    bool ours = false;
    for (int s = 0; s < 4; ++s)
        if ((status & (1ull << s)) && WasOurs((&c->Dr0)[s])) ours = true;
    if (!ours) return EXCEPTION_CONTINUE_SEARCH;
    bool record = g_armed.load();
    for (int s = 0; s < 4 && record; ++s) {
        if (!(status & (1ull << s)) || !WasOurs((&c->Dr0)[s])) continue;
        g_total[s].fetch_add(1);
        int i = g_next.fetch_add(1);
        if (i >= kMaxHits) continue;
        Hit& h = g_hits[i];
        h.slot = s;
        h.rip = c->Rip;
        int n = 0;
        auto* sp = reinterpret_cast<const uint64_t*>(c->Rsp);
        for (int k = 0; k < 96 && n < kRets; ++k) {
            uint64_t v = 0;
            if (!SafeRead(sp + k, &v, 8)) break;
            if (InModule(v)) h.rets[n++] = v;
        }
        for (; n < kRets; ++n) h.rets[n] = 0;
    }
    c->Dr6 = 0;
    return EXCEPTION_CONTINUE_EXECUTION;
}

// DR0-DR3 = g_watch (4-byte read/write breakpoints), or all off; on every thread but the caller's.
void ApplyAll(bool on) {
    DWORD self = GetCurrentThreadId(), pid = GetCurrentProcessId();
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    if (snap == INVALID_HANDLE_VALUE) return;
    THREADENTRY32 te{};
    te.dwSize = sizeof(te);
    for (BOOL ok = Thread32First(snap, &te); ok; ok = Thread32Next(snap, &te)) {
        if (te.th32OwnerProcessID != pid || te.th32ThreadID == self) continue;
        HANDLE t = OpenThread(THREAD_GET_CONTEXT | THREAD_SET_CONTEXT | THREAD_SUSPEND_RESUME, FALSE, te.th32ThreadID);
        if (!t) continue;
        if (SuspendThread(t) != static_cast<DWORD>(-1)) {
            CONTEXT c{};
            c.ContextFlags = CONTEXT_DEBUG_REGISTERS;
            if (GetThreadContext(t, &c)) {
                DWORD64 dr7 = c.Dr7 & ~0xFFFF00FFull;  // our 4 slots: enable bits 0-7, RW/LEN bits 16-31
                for (int s = 0; s < 4; ++s) {
                    (&c.Dr0)[s] = on ? g_watch[s] : 0;
                    if (on && g_watch[s]) dr7 |= (1ull << (2 * s)) | (0x3ull << (16 + 4 * s)) | (0x3ull << (18 + 4 * s));
                }
                c.Dr7 = dr7;
                SetThreadContext(t, &c);
            }
            ResumeThread(t);
        }
        CloseHandle(t);
    }
    CloseHandle(snap);
}

struct Region { uint8_t* base; size_t size; };

std::vector<Region> Regions() {
    std::vector<Region> out;
    MEMORY_BASIC_INFORMATION mbi;
    for (uint8_t* p = nullptr; VirtualQuery(p, &mbi, sizeof(mbi)) == sizeof(mbi); p = static_cast<uint8_t*>(mbi.BaseAddress) + mbi.RegionSize) {
        if (mbi.State == MEM_COMMIT && !(mbi.Protect & (PAGE_GUARD | PAGE_NOACCESS)) &&
            (mbi.Protect & (PAGE_READWRITE | PAGE_READONLY | PAGE_WRITECOPY)) && mbi.RegionSize <= (512u << 20))
            out.push_back({static_cast<uint8_t*>(mbi.BaseAddress), mbi.RegionSize});
        if (reinterpret_cast<uintptr_t>(mbi.BaseAddress) + mbi.RegionSize < reinterpret_cast<uintptr_t>(p)) break;
    }
    return out;
}

// Copies a region (fault-free) into buf; false when it cannot be read.
bool Copy(const Region& r, std::vector<uint8_t>& buf) {
    buf.resize(r.size);
    SIZE_T got = 0;
    return ReadProcessMemory(GetCurrentProcess(), r.base, buf.data(), r.size, &got) && got == r.size;
}

struct Found {
    std::vector<uint64_t> invListed, invHidden;
    uint64_t magicListed = 0, magicHidden = 0;
};

Found Scan(uint32_t listed, uint32_t hidden) {
    Found f;
    static const char kType[] = "MAGIC_PARAM_ST";
    std::vector<uint8_t> buf;
    for (const auto& r : Regions()) {
        if (!Copy(r, buf)) continue;
        for (size_t at : FindGoodsRecords(buf.data(), buf.size(), listed)) f.invListed.push_back(reinterpret_cast<uint64_t>(r.base) + at);
        for (size_t at : FindGoodsRecords(buf.data(), buf.size(), hidden)) f.invHidden.push_back(reinterpret_cast<uint64_t>(r.base) + at);
        for (size_t at = 0; at + sizeof(kType) <= buf.size(); ++at) {
            if (std::memcmp(buf.data() + at, kType, sizeof(kType)) != 0) continue;
            for (const auto& l : KnownLayouts()) {
                if (at < l.typeOffset) continue;
                size_t file = at - l.typeOffset;
                size_t size = buf.size() - file;
                auto layout = DetectLayout(buf.data() + file, size);
                if (!layout || layout->typeOffset != l.typeOffset) continue;
                int il = FindRow(buf.data() + file, size, *layout, listed), ih = FindRow(buf.data() + file, size, *layout, hidden);
                uint64_t base = reinterpret_cast<uint64_t>(r.base) + file;
                Log("trace: MAGIC_PARAM_ST at 0x%llx (stride 0x%zx, table +0x%zx): row %u %s, row %u %s", base, layout->stride,
                    layout->tableOffset, listed, il >= 0 ? "found" : "missing", hidden, ih >= 0 ? "found" : "missing");
                if (il >= 0 && !f.magicListed) f.magicListed = base + DataOffset(buf.data() + file, size, *layout, il);
                if (ih >= 0 && !f.magicHidden) f.magicHidden = base + DataOffset(buf.data() + file, size, *layout, ih);
                break;
            }
        }
    }
    return f;
}

void Flush(int& done) {
    int n = std::min(g_next.load(), kMaxHits);
    static std::map<std::string, int> seen;
    static const char* kSlot[4] = {"inv-hidden", "inv-listed", "magic-hidden", "magic-listed"};
    for (; done < n; ++done) {
        const Hit& h = g_hits[done];
        char key[256];
        snprintf(key, sizeof(key), "%d|%llx|%llx|%llx", h.slot, (unsigned long long)h.rip, (unsigned long long)h.rets[0], (unsigned long long)h.rets[1]);
        if (seen[key]++ > 0 || seen.size() > 1500) continue;
        auto S = [](uint64_t a) { return (unsigned long long)StaticAddress(a, g_modBase, g_modSize); };
        Log("trace: hit %s rip=0x%llx ret=0x%llx 0x%llx 0x%llx 0x%llx 0x%llx 0x%llx", kSlot[h.slot], S(h.rip), S(h.rets[0]),
            S(h.rets[1]), S(h.rets[2]), S(h.rets[3]), S(h.rets[4]), S(h.rets[5]));
    }
}

DWORD WINAPI Run(LPVOID) {
    DWORD delay = IniInt(L"attune_delay_ms", 5000), seconds = IniInt(L"attune_seconds", 900), rotate = IniInt(L"attune_rotate_ms", 15000);
    uint32_t listed = IniInt(L"attune_listed", 3000), hidden = IniInt(L"attune_hidden", 3005);
    Sleep(delay);
    auto img = MainModule();
    g_modBase = reinterpret_cast<uint64_t>(img.base);
    g_modSize = img.size;
    ULONGLONG t0 = GetTickCount64();
    Found f = Scan(listed, hidden);
    Log("trace: scan %llums: inventory records of %u: %zu, of %u: %zu; Magic row data %u at 0x%llx, %u at 0x%llx", GetTickCount64() - t0,
        listed, f.invListed.size(), hidden, f.invHidden.size(), listed, f.magicListed, hidden, f.magicHidden);
    for (auto a : f.invListed) Log("trace:   record %u at 0x%llx", listed, a);
    for (auto a : f.invHidden) Log("trace:   record %u at 0x%llx", hidden, a);
    size_t pairs = std::max<size_t>(1, std::min(f.invListed.size(), f.invHidden.size()));
    g_veh = AddVectoredExceptionHandler(1, OnException);
    if (!g_veh) { Log("trace: AddVectoredExceptionHandler failed; off"); return 0; }
    // id field (+4) of each record; the Magic row's first 4 bytes
    auto Arm = [&](size_t pair) {
        g_watch[0] = pair < f.invHidden.size() ? f.invHidden[pair] + 4 : 0;
        g_watch[1] = pair < f.invListed.size() ? f.invListed[pair] + 4 : 0;
        g_watch[2] = f.magicHidden & ~3ull;
        g_watch[3] = f.magicListed & ~3ull;
        for (int s = 0; s < 4; ++s) RememberWatch(g_watch[s]);
        Log("trace: armed pair %zu/%zu: DR0 inv-hidden 0x%llx, DR1 inv-listed 0x%llx, DR2 magic-hidden 0x%llx, DR3 magic-listed 0x%llx",
            pair + 1, pairs, g_watch[0], g_watch[1], g_watch[2], g_watch[3]);
        g_armed = true;
        ApplyAll(true);
    };
    size_t pair = 0;
    Arm(pair);
    int done = 0;
    ULONGLONG start = GetTickCount64(), lastRotate = start;
    while (GetTickCount64() - start < seconds * 1000ull) {
        Sleep(500);
        ApplyAll(true);  // threads started since
        Flush(done);
        if (pairs > 1 && GetTickCount64() - lastRotate >= rotate) {
            pair = (pair + 1) % pairs;
            Arm(pair);
            lastRotate = GetTickCount64();
        }
    }
    g_armed = false;
    for (int s = 0; s < 4; ++s) g_watch[s] = 0;
    ApplyAll(false);
    Flush(done);
    Log("trace: done after %lus: hits inv-hidden %ld, inv-listed %ld, magic-hidden %ld, magic-listed %ld (%d recorded)", seconds,
        g_total[0].load(), g_total[1].load(), g_total[2].load(), g_total[3].load(), std::min(g_next.load(), kMaxHits));
    // The handler stays installed: a thread whose debug registers could not be cleared (OpenThread refused) must not trap
    // into nothing; it only ever handles hits on addresses this unit armed.
    return 0;
}

}  // namespace

void StartHooks();       // attunehook.cpp
void StartEarlyHooks();  // attunehook.cpp

void StartEarly(GameId game) {
    if (game == GameId::Dsr) StartEarlyHooks();
}

void Start(GameId game) {
    if (game != GameId::Dsr || IniInt(L"attune", 0) != 1) return;
    // default: MinHook detours (attunehook.cpp). attune_mode = 2: the DR0-DR3 data breakpoints below, which crashed DSR
    // (Arxan) 4 s after arming in kit boot p15; kept for games without it.
    if (IniInt(L"attune_mode", 1) != 2) { StartHooks(); return; }
    Log("trace: attune on (DR0-DR3 data breakpoints; reads only)");
    HANDLE t = CreateThread(nullptr, 0, Run, nullptr, 0, nullptr);
    if (t) CloseHandle(t);
}

}  // namespace attunetrace
}  // namespace autoboot
