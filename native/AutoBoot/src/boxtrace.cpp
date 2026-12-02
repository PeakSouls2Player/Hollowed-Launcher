#include "boxtrace.h"

#include <windows.h>
#include <tlhelp32.h>

#include <atomic>
#include <cstring>
#include <map>
#include <string>

#include "log.h"
#include "memory.h"
#include "shutdown.h"

namespace autoboot {
namespace boxtrace {
namespace {

// Hardware data breakpoints (write only) on the game's own box state, so a box move made in the game's own menu shows
// which game code makes it (live sync stage 2: DS3 and DS2 need their box calls; DSR's were found by reading the exe).
// The pattern of attunetrace.cpp: a vectored handler records the instruction and the return addresses on the stack, a
// logger thread writes each distinct one once, as static addresses (base 0x140000000). Reads only; never writes the game.

constexpr int kMaxHits = 2048, kRets = 8;
struct Hit { int slot; uint64_t rip; uint64_t rets[kRets]; };
Hit g_hits[kMaxHits];
std::atomic<int> g_next{0};
std::atomic<bool> g_armed{false};
uint64_t g_watch[4] = {0, 0, 0, 0};
int g_len[4] = {4, 4, 4, 4};
const char* g_name[4] = {"", "", "", ""};
uint64_t g_modBase = 0, g_modSize = 0;
constexpr int kMaxUsed = 64;
std::atomic<uint64_t> g_used[kMaxUsed];
std::atomic<int> g_usedCount{0};

void Remember(uint64_t a) {
    if (!a) return;
    int n = g_usedCount.load() < kMaxUsed ? g_usedCount.load() : kMaxUsed;
    for (int i = 0; i < n; ++i) if (g_used[i].load() == a) return;
    int i = g_usedCount.fetch_add(1);
    if (i < kMaxUsed) g_used[i] = a;
}
bool Ours(uint64_t a) {
    int n = g_usedCount.load() < kMaxUsed ? g_usedCount.load() : kMaxUsed;
    for (int i = 0; i < n; ++i) if (a && g_used[i].load() == a) return true;
    return false;
}
bool InModule(uint64_t a) { return a >= g_modBase && a < g_modBase + g_modSize; }
uint64_t Static(uint64_t a) { return InModule(a) ? a - g_modBase + 0x140000000ull : a; }

DWORD IniInt(const wchar_t* key, DWORD fallback) {
    return GetPrivateProfileIntW(L"trace", key, static_cast<INT>(fallback), SiblingPath(L"dscboot.ini").c_str());
}

LONG CALLBACK OnException(EXCEPTION_POINTERS* info) {
    if (info->ExceptionRecord->ExceptionCode != EXCEPTION_SINGLE_STEP) return EXCEPTION_CONTINUE_SEARCH;
    CONTEXT* c = info->ContextRecord;
    DWORD64 status = c->Dr6 & 0xF;
    bool ours = false;
    for (int s = 0; s < 4; ++s)
        if ((status & (1ull << s)) && Ours((&c->Dr0)[s])) ours = true;
    if (!ours) return EXCEPTION_CONTINUE_SEARCH;
    for (int s = 0; s < 4 && g_armed.load(); ++s) {
        if (!(status & (1ull << s)) || !Ours((&c->Dr0)[s])) continue;
        int i = g_next.fetch_add(1);
        if (i >= kMaxHits) continue;
        Hit& h = g_hits[i];
        h.slot = s;
        h.rip = c->Rip;
        int n = 0;
        auto* sp = reinterpret_cast<const uint64_t*>(c->Rsp);
        for (int k = 0; k < 160 && n < kRets; ++k) {
            uint64_t v = 0;
            if (!SafeRead(sp + k, &v, 8)) break;
            if (InModule(v)) h.rets[n++] = v;
        }
        for (; n < kRets; ++n) h.rets[n] = 0;
    }
    c->Dr6 = 0;
    return EXCEPTION_CONTINUE_EXECUTION;
}

// [trace] box_guard = 1: a PAGE_GUARD on the watched places' page instead of debug registers (DSR crashed twice with
// debug registers armed, 2026-12-01). A write into [watch, watch + len) of a watched slot is recorded; the guard is put back
// after the faulting instruction with a single step (trap flag), only on that thread.
thread_local uintptr_t t_rearm = 0;
std::atomic<bool> g_guard{false};

bool InWatch(uintptr_t a, int& slot) {
    for (int s = 0; s < 4; ++s)
        if (g_watch[s] && a >= g_watch[s] && a < g_watch[s] + static_cast<uintptr_t>(g_len[s])) { slot = s; return true; }
    return false;
}

LONG CALLBACK OnGuard(EXCEPTION_POINTERS* info) {
    auto* rec = info->ExceptionRecord;
    CONTEXT* c = info->ContextRecord;
    if (rec->ExceptionCode == STATUS_GUARD_PAGE_VIOLATION && g_guard.load()) {
        uintptr_t a = static_cast<uintptr_t>(rec->ExceptionInformation[1]);
        bool ours = false;
        for (int s = 0; s < 4; ++s)
            if (g_watch[s] && (a & ~uintptr_t(0xFFF)) == (g_watch[s] & ~uintptr_t(0xFFF))) ours = true;
        if (!ours) return EXCEPTION_CONTINUE_SEARCH;
        int slot = -1;
        if (rec->ExceptionInformation[0] == 1 && InWatch(a, slot) && g_armed.load()) {
            int i = g_next.fetch_add(1);
            if (i < kMaxHits) {
                Hit& h = g_hits[i];
                h.slot = slot;
                h.rip = c->Rip;
                int n = 0;
                auto* sp = reinterpret_cast<const uint64_t*>(c->Rsp);
                for (int k = 0; k < 160 && n < kRets; ++k) {
                    uint64_t v = 0;
                    if (!SafeRead(sp + k, &v, 8)) break;
                    if (InModule(v)) h.rets[n++] = v;
                }
                for (; n < kRets; ++n) h.rets[n] = 0;
            }
        }
        t_rearm = a & ~uintptr_t(0xFFF);
        c->EFlags |= 0x100;  // one step, then the guard goes back on
        return EXCEPTION_CONTINUE_EXECUTION;
    }
    if (rec->ExceptionCode == EXCEPTION_SINGLE_STEP && t_rearm) {
        DWORD old = 0;
        VirtualProtect(reinterpret_cast<void*>(t_rearm), 1, PAGE_READWRITE | PAGE_GUARD, &old);
        t_rearm = 0;
        return EXCEPTION_CONTINUE_EXECUTION;
    }
    return EXCEPTION_CONTINUE_SEARCH;
}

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
                DWORD64 dr7 = c.Dr7 & ~0xFFFF00FFull;
                for (int s = 0; s < 4; ++s) {
                    (&c.Dr0)[s] = on ? g_watch[s] : 0;
                    if (!on || !g_watch[s]) continue;
                    DWORD64 len = g_len[s] == 1 ? 0 : g_len[s] == 2 ? 1 : g_len[s] == 8 ? 2 : 3;
                    dr7 |= (1ull << (2 * s)) | (0x1ull << (16 + 4 * s)) | (len << (18 + 4 * s));  // RW = 01: writes only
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

// The watched places, per game (docs/research/live-inventory.md).
bool Targets(GameId game) {
    if (IniInt(L"box_equip", 0) != 0) {
        // Equipment instead: the head and chest slots of the game's equip ids (equip_live.h), and two more.
        auto first2 = [](const char* pattern) -> uintptr_t {
            auto m = FindAll(MainModule(), ParsePattern(pattern), 2);
            return m.empty() ? 0 : reinterpret_cast<uintptr_t>(ResolveRelative(m[0], 3, 7));
        };
        uintptr_t base = 0;
        const char* names[4] = {"equip head", "equip chest", "equip hands", "equip right hand 1"};
        uintptr_t at[4] = {0, 0, 0, 0};
        if (game == GameId::Dsr) {
            uintptr_t st = first2("48 8B 05 ?? ?? ?? ?? 48 8B 48 10 48 81 C1 80 02 00 00"), man = 0;
            if (!st || !ReadPtr(st, man) || !man || !ReadPtr(man + 0x10, base) || !base) return false;
            base += 0x324;
            // DSR crashed with four slots armed (2026-12-01, a jump to a non-module address 6 s after arming): chest id and
            // its inventory index (the save's parallel array, +0x6C before the ids) only.
            at[1] = base + 9 * 4; at[2] = base - 0x6C + 9 * 4;
            names[2] = "equip chest index";
        } else if (game == GameId::Ds3) {
            uintptr_t st = first2("48 8b 05 ? ? ? ? 48 85 c0 ? ? 48 8b 40 ? c3"), man = 0;
            if (!st || !ReadPtr(st, man) || !man || !ReadPtr(man + 0x10, base) || !base) return false;
            base += 0x32C;
            at[0] = base + 12 * 4; at[1] = base + 13 * 4; at[2] = base + 14 * 4; at[3] = base + 1 * 4;
        } else {
            uintptr_t st = first2("48 8b 35 ? ? ? ? 48 8b e9 48 85 f6"), gm = 0;
            if (!st || !ReadPtr(st, gm) || !gm || !ReadPtr(gm + 0xD0, base) || !base) return false;
            base += 0x86C;
            at[0] = base + 6 * 0x14; at[1] = base + 7 * 0x14; at[2] = base + 8 * 0x14; at[3] = base + 1 * 0x14;
        }
        for (int s = 0; s < 4; ++s) { g_watch[s] = at[s]; g_name[s] = names[s]; g_len[s] = 4; }
        return g_watch[0] || g_watch[1];
    }
    auto first = [](const char* pattern) -> uintptr_t {
        auto m = FindAll(MainModule(), ParsePattern(pattern), 2);
        return m.empty() ? 0 : reinterpret_cast<uintptr_t>(ResolveRelative(m[0], 3, 7));
    };
    if (game == GameId::Ds3) {
        uintptr_t st = first("48 8b 05 ? ? ? ? 48 85 c0 ? ? 48 8b 40 ? c3"), man = 0, pgd = 0, storage = 0, held = 0, recs = 0;
        if (!st || !ReadPtr(st, man) || !man || !ReadPtr(man + 0x10, pgd) || !pgd || !ReadPtr(pgd + 0x7B0, storage) || !storage) return false;
        held = pgd + 0x3D0;
        if (!ReadPtr(storage + 0x18, recs) || !recs) return false;
        g_watch[0] = storage + 0x20; g_name[0] = "ds3 storage count";
        g_watch[1] = held + 0x20;    g_name[1] = "ds3 held count";
        g_watch[2] = recs + 0x04;    g_name[2] = "ds3 storage record 0 id";
        g_watch[3] = recs + 0x14;    g_name[3] = "ds3 storage record 1 id";
        return true;
    }
    if (game == GameId::Ds2) {
        uintptr_t st = first("48 8b 35 ? ? ? ? 48 8b e9 48 85 f6"), gm = 0, a = 0, b = 0, lists = 0, bag = 0;
        if (!st || !ReadPtr(st, gm) || !gm || !ReadPtr(gm + 0xa8, a) || !a || !ReadPtr(a + 0x10, b) || !b ||
            !ReadPtr(b + 0x10, lists) || !lists || !ReadPtr(lists + 0x10, bag) || !bag)
            return false;
        // The entry of [trace] box_ds2_id (default the Rusted Coin, 60320000): its flags and quantity; the bag's free count.
        uint32_t want = IniInt(L"box_ds2_id", 60320000);
        for (int s = 0; s < 0xF00; ++s) {
            uintptr_t e = bag + static_cast<uintptr_t>(s + 1) * 0x28;
            uint32_t id = 0;
            if (!SafeRead(reinterpret_cast<void*>(e + 0x14), &id, 4) || id != want) continue;
            g_watch[0] = e + 0x1c; g_name[0] = "ds2 entry slot/kind/flags"; g_len[0] = 4;
            g_watch[1] = e + 0x20; g_name[1] = "ds2 entry quantity";
            g_watch[2] = bag + 0x10; g_name[2] = "ds2 bag free count";
            g_watch[3] = e + 0x08; g_name[3] = "ds2 entry link";
            g_len[3] = 8;
            Log("boxtrace: ds2 entry of %u at slot %d (0x%llx)", want, s, static_cast<unsigned long long>(e));
            return true;
        }
        Log("boxtrace: ds2: no bag entry of %u", want);
        return false;
    }
    return false;
}

DWORD WINAPI Run(LPVOID param) {
    GameId game = static_cast<GameId>(reinterpret_cast<uintptr_t>(param));
    Sleep(IniInt(L"box_delay_ms", 20000));
    auto img = MainModule();
    g_modBase = reinterpret_cast<uint64_t>(img.base);
    g_modSize = img.size;
    for (int tries = 0; tries < 60 && !Targets(game); ++tries) Sleep(2000);
    if (!g_watch[0] && !g_watch[1] && !g_watch[2] && !g_watch[3]) { Log("boxtrace: targets not found; off"); return 0; }
    for (int s = 0; s < 4; ++s) {
        Remember(g_watch[s]);
        Log("boxtrace: DR%d %s at 0x%llx (%d bytes, writes)", s, g_name[s], static_cast<unsigned long long>(g_watch[s]), g_len[s]);
    }
    bool guard = IniInt(L"box_guard", 0) != 0;
    if (!AddVectoredExceptionHandler(1, guard ? OnGuard : OnException)) { Log("boxtrace: no vectored handler; off"); return 0; }
    g_armed = true;
    auto Guard = [] {
        for (int s = 0; s < 4; ++s) {
            if (!g_watch[s]) continue;
            DWORD old = 0;
            VirtualProtect(reinterpret_cast<void*>(g_watch[s] & ~uintptr_t(0xFFF)), 1, PAGE_READWRITE | PAGE_GUARD, &old);
        }
    };
    if (guard) { g_guard = true; Guard(); Log("boxtrace: page guard mode"); }
    else ApplyAll(true);
    std::map<std::string, int> seen;
    int done = 0;
    ULONGLONG end = GetTickCount64() + IniInt(L"box_seconds", 1500) * 1000ull;
    while (GetTickCount64() < end && !ShuttingDown()) {
        Sleep(400);
        if (guard) Guard(); else ApplyAll(true);
        int n = g_next.load() < kMaxHits ? g_next.load() : kMaxHits;
        for (; done < n; ++done) {
            const Hit& h = g_hits[done];
            char key[96];
            snprintf(key, sizeof key, "%d|%llx|%llx", h.slot, (unsigned long long)h.rip, (unsigned long long)h.rets[0]);
            if (seen[key]++ > 0) continue;
            Log("boxtrace: hit %s rip=0x%llx ret=0x%llx 0x%llx 0x%llx 0x%llx 0x%llx 0x%llx 0x%llx 0x%llx", g_name[h.slot],
                (unsigned long long)Static(h.rip), (unsigned long long)Static(h.rets[0]), (unsigned long long)Static(h.rets[1]),
                (unsigned long long)Static(h.rets[2]), (unsigned long long)Static(h.rets[3]), (unsigned long long)Static(h.rets[4]),
                (unsigned long long)Static(h.rets[5]), (unsigned long long)Static(h.rets[6]), (unsigned long long)Static(h.rets[7]));
        }
    }
    g_armed = false;
    g_guard = false;
    if (!guard) ApplyAll(false);
    Log("boxtrace: done (%d hits)", g_next.load());
    return 0;
}

}  // namespace

void Start(GameId game) {
    if (game == GameId::Unknown) return;
    if (GetPrivateProfileIntW(L"trace", L"box", 0, SiblingPath(L"dscboot.ini").c_str()) == 0) return;
    Log("boxtrace: on for %s", GameName(game));
    HANDLE t = CreateThread(nullptr, 0, Run, reinterpret_cast<LPVOID>(static_cast<uintptr_t>(game)), 0, nullptr);
    if (t) CloseHandle(t);
}

}  // namespace boxtrace
}  // namespace autoboot
