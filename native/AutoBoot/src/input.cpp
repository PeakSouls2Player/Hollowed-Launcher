#include "input.h"
#include "embed.h"
#include "log.h"

#include <MinHook.h>
#include <psapi.h>
#include <atomic>
#include <cctype>
#include <cstdio>
#include <cstring>
#include <mutex>

namespace autoboot {

namespace xinput {

// Layout of XINPUT_STATE, declared here so we do not link xinput.lib.
struct Gamepad {
    WORD wButtons;
    BYTE bLeftTrigger;
    BYTE bRightTrigger;
    SHORT sThumbLX, sThumbLY, sThumbRX, sThumbRY;
};
struct State {
    DWORD dwPacketNumber;
    Gamepad Gamepad;
};

using GetStateFn = DWORD(WINAPI*)(DWORD, State*);

static std::atomic<WORD> g_fake{0};
static std::atomic<DWORD> g_fakeSeq{0};
static std::atomic<DWORD> g_fakeStick{0};  // SetFakeStick: lx in the low word, ly in the high word; 0 = none

static void ApplyFakeStick(State* state) {
    DWORD stick = g_fakeStick.load();
    if (!stick) return;
    state->Gamepad.sThumbLX = static_cast<SHORT>(stick & 0xFFFF);
    state->Gamepad.sThumbLY = static_cast<SHORT>(stick >> 16);
}
static std::atomic<bool> g_realSeen{false};
static std::atomic<WORD> g_realBits{0};
// Real presses of these do not count as the player taking over: A and START are what the boot itself presses (a player
// pressing them only helps it along, and the press that started the game from the launcher can still be down when the
// game first reads the pad), GUIDE (0x0400, XInputGetStateEx only) opens the Xbox overlay / Steam, not the game. Before
// 2026-11-06 any of them ended the boot after ~1.5 s on Michael's real pad (DSR + DS2, RESULT takeover, 3 presses).
static constexpr WORD kNotTakeover = 0x1000 /*A*/ | 0x0010 /*START*/ | 0x0400 /*GUIDE*/;
static void NoteReal(WORD buttons, WORD fake) {
    WORD real = buttons & static_cast<WORD>(~fake) & static_cast<WORD>(~kNotTakeover);
    if (!real) return;
    g_realBits |= real;
    g_realSeen = true;
}
static std::atomic<bool> g_block{false};
static std::atomic<bool> g_present{false};
// PinPresent (test only): pad 0 reads as connected from dscboot's load to the end of the process, whatever SetPresent and
// RemoveHooks say. DSR 2026-12-02: every run whose world took the fake pad had a real Xbox pad plugged in; with none, the
// pad left after the boot and came back only for each tap, and the world never acted on it.
static std::atomic<bool> g_pinned{false};
static bool Present() { return g_present.load() || g_pinned.load(); }
static std::mutex g_padMutex;
static Pad g_lastPad;

// Where a hook of ours actually sits: MinHook's (mhAt: the export itself, or a hop of a jmp chain from it), or a pointer
// slot we swapped (slot: the qword an `ff 25` relay jumps through; slotDetour is ours, slotPrev what it held, which is
// also the hook's original). DSR 2026-12-02: xinput1_3.dll at 0xa70000, every export starting with Steam's overlay jmp;
// MinHook found no free page within 2 GB for a trampoline (MH_ERROR_MEMORY_ALLOC) on every try of the boot.
struct HookSite {
    void* mhAt = nullptr;
    void** slot = nullptr;
    void* slotDetour = nullptr;
    void* slotPrev = nullptr;
};

struct Hooked {
    const wchar_t* dll;
    LPCSTR proc;
    void* target = nullptr;
    GetStateFn original = nullptr;
    HookSite site;
};

// One slot per (dll, proc); the detours index into it.
static Hooked g_hooks[] = {
    {L"xinput1_4.dll", "XInputGetState"},     {L"xinput1_4.dll", MAKEINTRESOURCEA(100)},
    {L"xinput1_3.dll", "XInputGetState"},     {L"xinput1_3.dll", MAKEINTRESOURCEA(100)},
    {L"xinput9_1_0.dll", "XInputGetState"},   {L"xinput1_2.dll", "XInputGetState"},
    {L"xinput1_1.dll", "XInputGetState"},
};
static std::mutex g_mutex;
static bool g_mhReady = false;

static std::atomic<unsigned long> g_reads{0}, g_fakeReads{0};
// Which hook a read came through: the game's import slot (outermost) or the function itself (a caller that got the
// function some other way, or the import slot's call on into it). DSR 2026-11-05: presses read and not acted on.
static std::atomic<unsigned long> g_iatReads{0}, g_fnReads{0};
// Inside one of our import-table detours (below) on this thread: the function hooks pass the call through untouched, so a
// read is faked and counted once, by the outermost layer.
static thread_local int t_iatDepth = 0;

// Every pad index the game reads, not only 0 (DSR 2026-11-05: 20 of 42 pad 0 reads carried START and the start menu
// never opened, the day Microsoft GameInput 4.0.306, which bridges the legacy XInput DLLs, came onto the PC; the pad
// the game follows may sit at another index). Reads, reads that found a pad, reads that carried a fake button.
static std::atomic<unsigned long> g_idxReads[4], g_idxConnected[4], g_idxFaked[4];
static std::atomic<bool> g_idxUp[4];  // the last read of each index found a pad
static bool AnyOtherPad() { return g_idxUp[1].load() || g_idxUp[2].load() || g_idxUp[3].load(); }

// When a physical pad last read as in use (any button, a trigger, or a stick past the deadzone), as the game's own
// reads see it before any fake of ours is added: realinput's "nobody at the PC" for the self-tests' key events.
static std::atomic<DWORD> g_padActiveTick{0};

static void RecordPad(DWORD result, const State* state) {
    std::lock_guard<std::mutex> lock(g_padMutex);
    g_lastPad.connected = result == ERROR_SUCCESS;
    if (g_lastPad.connected) {
        const auto& g = state->Gamepad;
        auto beyond = [](SHORT v) { return v > 8000 || v < -8000; };
        if (g.wButtons || g.bLeftTrigger > 30 || g.bRightTrigger > 30 || beyond(g.sThumbLX) || beyond(g.sThumbLY) ||
            beyond(g.sThumbRX) || beyond(g.sThumbRY))
            g_padActiveTick = GetTickCount() ? GetTickCount() : 1;  // never 0: 0 means never
        g_lastPad.buttons = g.wButtons;
        g_lastPad.leftTrigger = g.bLeftTrigger;
        g_lastPad.rightTrigger = g.bRightTrigger;
        g_lastPad.lx = g.sThumbLX; g_lastPad.ly = g.sThumbLY;
        g_lastPad.rx = g.sThumbRX; g_lastPad.ry = g.sThumbRY;
    } else {
        g_lastPad = Pad{};
    }
}

static void BlockState(DWORD result, State* state) {
    // Keep the packet number moving so the game sees the release, then nothing.
    DWORD packet = result == ERROR_SUCCESS ? state->dwPacketNumber : 0;
    memset(state, 0, sizeof(*state));
    state->dwPacketNumber = packet ^ 0x80000000u;
}

// Fake trigger pulls (after_world LT / RT, 2026-11-10: DS2's strong attacks are on the triggers): the fake button word
// carries them in XInput's unused bits 0x0400 / 0x0800, which become a full trigger here and never reach the game as buttons.
static void FakeTriggers(State* state) {
    WORD b = state->Gamepad.wButtons;
    if (b & kFakeLT) state->Gamepad.bLeftTrigger = 0xFF;
    if (b & kFakeRT) state->Gamepad.bRightTrigger = 0xFF;
    state->Gamepad.wButtons = static_cast<WORD>(b & ~(kFakeLT | kFakeRT));
}

// Pads 1-3: only a pad that is really there. It is blocked with pad 0, carries the fake buttons as pad 0 does, and
// stands in for pad 0 in LastRealPad while pad 0 reads as not connected.
static DWORD FilterOther(DWORD index, DWORD result, State* state) {
    if (result != ERROR_SUCCESS) return result;
    WORD fake = g_fake.load();
    NoteReal(state->Gamepad.wButtons, fake);
    if (!g_idxUp[0].load()) RecordPad(result, state);
    if (g_block.load()) {
        BlockState(result, state);
        return ERROR_SUCCESS;
    }
    if (fake == 0 && g_fakeSeq.load() == 0) return result;
    if (fake) g_idxFaked[index]++;
    state->Gamepad.wButtons |= fake;
    FakeTriggers(state);
    ApplyFakeStick(state);
    state->dwPacketNumber += g_fakeSeq.load() << 20;
    return result;
}

// Pad 0's packet number as the game gets it while dscboot presents or presses it: a game skips a state whose packet
// number did not change, so ours goes up by one whenever what the game is handed changes (our buttons, or the real
// pad's own packet) and never goes back, whether the call below reported a pad or not. Before 2026-11-05 it was the real
// packet (0 with no pad) plus the edge count << 20.
static std::mutex g_packetMutex;
static DWORD g_outPacket = 0, g_lastRealPacket = 0;
static Gamepad g_lastOut{};
static std::atomic<DWORD> g_lastPacket0{0};
static DWORD PadZeroPacket(const State* state) {
    std::lock_guard<std::mutex> lock(g_packetMutex);
    if (state->dwPacketNumber != g_lastRealPacket || memcmp(&state->Gamepad, &g_lastOut, sizeof(Gamepad)) != 0 || g_outPacket == 0) {
        g_outPacket++;
        g_lastRealPacket = state->dwPacketNumber;
        g_lastOut = state->Gamepad;
    }
    g_lastPacket0 = g_outPacket;
    return g_outPacket;
}

// Inside Filter on this thread: one hooked XInput function can call another hooked one (xinput1_3's XInputGetState into
// its own #100, or into xinput1_4 under GameInput's bridge). Only the outermost Filter fakes and judges the state; an inner
// one passes it through, so the outer one never sees our own fake bits as the player's (a release between the two layers
// read as a real press).
static thread_local int t_filterDepth = 0;

static DWORD Filter(GetStateFn original, DWORD index, State* state) {
    if (t_filterDepth > 0) return original(index, state);
    t_filterDepth++;
    DWORD result = original(index, state);
    t_filterDepth--;
    if (index > 3 || !state) return result;
    g_idxReads[index]++;
    if (result == ERROR_SUCCESS) g_idxConnected[index]++;
    g_idxUp[index] = result == ERROR_SUCCESS;
    if (index != 0) return FilterOther(index, result, state);
    WORD fake = g_fake.load();
    g_reads++;
    (t_iatDepth > 0 ? g_iatReads : g_fnReads)++;
    if (fake && !g_block.load()) g_fakeReads++, g_idxFaked[0]++;
    if (result == ERROR_SUCCESS) {
        NoteReal(state->Gamepad.wButtons, fake);
    }
    if (result == ERROR_SUCCESS || !AnyOtherPad()) RecordPad(result, state);
    if (g_block.load()) {
        BlockState(result, state);
        return ERROR_SUCCESS;
    }
    if (fake == 0 && g_fakeSeq.load() == 0 && !Present()) return result;
    if (result != ERROR_SUCCESS) {
        // No real pad: present a neutral one so the faked buttons reach the game.
        memset(state, 0, sizeof(*state));
        result = ERROR_SUCCESS;
    }
    state->Gamepad.wButtons |= fake;
    FakeTriggers(state);
    ApplyFakeStick(state);
    state->dwPacketNumber = PadZeroPacket(state);
    return result;
}

#define DETOUR(n) \
    static DWORD WINAPI Detour##n(DWORD i, State* s) { \
        return t_iatDepth > 0 ? g_hooks[n].original(i, s) : Filter(g_hooks[n].original, i, s); \
    }
DETOUR(0) DETOUR(1) DETOUR(2) DETOUR(3) DETOUR(4) DETOUR(5) DETOUR(6)
static void* const g_detours[] = {(void*)Detour0, (void*)Detour1, (void*)Detour2, (void*)Detour3,
                                  (void*)Detour4, (void*)Detour5, (void*)Detour6};
static_assert(sizeof(g_detours) / sizeof(g_detours[0]) == sizeof(g_hooks) / sizeof(g_hooks[0]), "one detour per hook");

// XINPUT_CAPABILITIES. A game may ask for a pad's capabilities before it reads its state, and
// skip a slot that reports "not connected", so while the boot presents its pad this says yes.
struct Capabilities {
    BYTE Type;
    BYTE SubType;
    WORD Flags;
    Gamepad Gamepad;
    WORD LeftMotor, RightMotor;
};
using GetCapsFn = DWORD(WINAPI*)(DWORD, DWORD, Capabilities*);

struct HookedCaps {
    const wchar_t* dll;
    void* target = nullptr;
    GetCapsFn original = nullptr;
    HookSite site;
};
static HookedCaps g_caps[] = {{L"xinput1_4.dll"}, {L"xinput1_3.dll"}, {L"xinput9_1_0.dll"}};

static DWORD FilterCaps(GetCapsFn original, DWORD index, DWORD flags, Capabilities* caps) {
    DWORD result = original(index, flags, caps);
    if (index != 0 || !caps || result == ERROR_SUCCESS || !Present()) return result;
    memset(caps, 0, sizeof(*caps));
    caps->Type = 1;     // XINPUT_DEVTYPE_GAMEPAD
    caps->SubType = 1;  // XINPUT_DEVSUBTYPE_GAMEPAD
    caps->Gamepad.wButtons = 0xF3FF;
    caps->Gamepad.bLeftTrigger = caps->Gamepad.bRightTrigger = 0xFF;
    caps->Gamepad.sThumbLX = caps->Gamepad.sThumbLY = caps->Gamepad.sThumbRX = caps->Gamepad.sThumbRY = -64;
    return ERROR_SUCCESS;
}

#define CAPS_DETOUR(n) \
    static DWORD WINAPI CapsDetour##n(DWORD i, DWORD f, Capabilities* c) { \
        return t_iatDepth > 0 ? g_caps[n].original(i, f, c) : FilterCaps(g_caps[n].original, i, f, c); \
    }
CAPS_DETOUR(0) CAPS_DETOUR(1) CAPS_DETOUR(2)
static void* const g_capsDetours[] = {(void*)CapsDetour0, (void*)CapsDetour1, (void*)CapsDetour2};

// The first bytes of a function, for the log when it cannot be hooked (DSR 2026-11-04: xinput1_3 failed during the
// boot; a jmp there is another program's hook).
static std::string FirstBytes(const void* p) {
    MEMORY_BASIC_INFORMATION mbi{};
    const BYTE* b = static_cast<const BYTE*>(p);
    if (!VirtualQuery(b, &mbi, sizeof(mbi)) || mbi.State != MEM_COMMIT || (mbi.Protect & (PAGE_NOACCESS | PAGE_GUARD)) ||
        b + 12 > static_cast<const BYTE*>(mbi.BaseAddress) + mbi.RegionSize)
        return "(unreadable)";
    std::string out;
    for (int i = 0; i < 12; i++) {
        char hex[4];
        snprintf(hex, sizeof(hex), i ? " %02x" : "%02x", b[i]);
        out += hex;
    }
    return out;
}

static std::string OwnerOf(const void* p);

static bool Readable(const void* p, size_t n) {
    MEMORY_BASIC_INFORMATION mbi{};
    return VirtualQuery(p, &mbi, sizeof(mbi)) && mbi.State == MEM_COMMIT && !(mbi.Protect & (PAGE_NOACCESS | PAGE_GUARD)) &&
           static_cast<const BYTE*>(p) + n <= static_cast<const BYTE*>(mbi.BaseAddress) + mbi.RegionSize;
}

// Where a jmp at the start of a function leads, hop by hop (e9 rel32, ff 25 [rip+disp32]), and whose each hop is: a
// module, or private memory (a hook's relay) with its allocation base. DSR 2026-11-05: XInputGetState, #100 and
// XInputGetCapabilities in DSR's own xinput1_3.dll (base 0x400000) each began with e9 to about +0x10D000; whose, unknown.
static std::string JumpChain(const void* p) {
    std::string out;
    const BYTE* b = static_cast<const BYTE*>(p);
    for (int hop = 0; hop < 4 && b && Readable(b, 6); hop++) {
        const BYTE* next = nullptr;
        if (b[0] == 0xE9) next = b + 5 + *reinterpret_cast<const INT32*>(b + 1);
        else if (b[0] == 0xFF && b[1] == 0x25 && Readable(b + 6 + *reinterpret_cast<const INT32*>(b + 2), 8))
            next = *reinterpret_cast<const BYTE* const*>(b + 6 + *reinterpret_cast<const INT32*>(b + 2));
        if (!next) break;
        MEMORY_BASIC_INFORMATION mbi{};
        std::string owner = OwnerOf(next);
        if (owner == "no module" && VirtualQuery(next, &mbi, sizeof(mbi))) {
            char alloc[96];
            snprintf(alloc, sizeof(alloc), "private memory from %p", mbi.AllocationBase);
            owner = alloc;
        }
        char line[MAX_PATH + 64];
        snprintf(line, sizeof(line), " -> %p (%s)", static_cast<const void*>(next), owner.c_str());
        out += line;
        b = next;
    }
    return out;
}

// Every module of the process outside the Windows folder, once, for a log that has to say who else hooks the pad.
static std::string ForeignModules() {
    HMODULE mods[1024];
    DWORD bytes = 0;
    if (!K32EnumProcessModules(GetCurrentProcess(), mods, sizeof(mods), &bytes)) return "module list failed";
    wchar_t windir[MAX_PATH] = {};
    UINT wn = GetWindowsDirectoryW(windir, MAX_PATH);
    std::string out;
    for (DWORD i = 0; i < bytes / sizeof(HMODULE) && i < 1024; i++) {
        wchar_t path[MAX_PATH] = {};
        if (!GetModuleFileNameW(mods[i], path, MAX_PATH)) continue;
        if (wn && _wcsnicmp(path, windir, wn) == 0) continue;
        char line[MAX_PATH + 32];
        snprintf(line, sizeof(line), "%s%ls@%p", out.empty() ? "" : ", ", path, static_cast<void*>(mods[i]));
        out += line;
    }
    return out;
}

// Writes a pointer slot (an `ff 25` relay's qword): writable for the moment, swapped in one store when it is aligned.
static bool WriteSlot(void** slot, void* value) {
    DWORD old = 0;
    if (!VirtualProtect(slot, sizeof(void*), PAGE_EXECUTE_READWRITE, &old)) return false;
    if ((reinterpret_cast<uintptr_t>(slot) & 7) == 0) InterlockedExchangePointer(slot, value);
    else memcpy(slot, &value, sizeof(value));
    VirtualProtect(slot, sizeof(void*), old, &old);
    FlushInstructionCache(GetCurrentProcess(), slot, sizeof(void*));
    return true;
}

static void SiteEnable(HookSite& s) {
    if (s.mhAt) MH_EnableHook(s.mhAt);
    else if (s.slot && *s.slot != s.slotDetour) WriteSlot(s.slot, s.slotDetour);
}
static void SiteDisable(HookSite& s) {
    if (s.mhAt) MH_DisableHook(s.mhAt);
    else if (s.slot && *s.slot == s.slotDetour) WriteSlot(s.slot, s.slotPrev);
}

// MinHook could not place a trampoline near the target (MH_ERROR_MEMORY_ALLOC). When the target starts with another
// program's jmp (Steam's overlay: e9 -> its relay stub in low private memory -> ff 25 [qword] -> gameoverlayrenderer64),
// hook further along that chain, where we sit outside that program's layer exactly as MinHook on the target would:
//   1. an `ff 25 [rip+disp32]` hop: swap its qword for our detour; the original is what the qword held. No new memory.
//   2. else a later hop's address (a module far from the low DLL, e.g. gameoverlayrenderer64): MinHook there.
// The game's own call, a GetProcAddress pointer and the import slot all enter at the export, so all of them pass us.
static bool HookFar(void* target, void* detour, void** original, const wchar_t* dll, const char* what, std::string& log,
                    HookSite& site) {
    const BYTE* b = static_cast<const BYTE*>(target);
    for (int hop = 0; hop < 4 && b && Readable(b, 6); hop++) {
        if (b[0] == 0xFF && b[1] == 0x25) {
            auto** slot = reinterpret_cast<void**>(const_cast<BYTE*>(b + 6 + *reinterpret_cast<const INT32*>(b + 2)));
            if (!Readable(slot, sizeof(void*))) break;
            void* prev = *slot;
            if (!prev || prev == detour) break;
            *original = prev;  // before the slot points at us: a call can arrive at once
            if (!WriteSlot(slot, detour)) {
                char line[192];
                snprintf(line, sizeof(line), "far hook on %ls!%s: relay slot %p not writable (%lu); ", dll, what,
                         static_cast<void*>(slot), GetLastError());
                log += line;
                *original = nullptr;
                break;
            }
            site = HookSite{};
            site.slot = slot;
            site.slotDetour = detour;
            site.slotPrev = prev;
            char line[320];
            snprintf(line, sizeof(line), "hooked %ls!%s via relay slot %p at hop %d (MinHook: no memory near %p; slot held %p in %s); ",
                     dll, what, static_cast<void*>(slot), hop, target, prev, OwnerOf(prev).c_str());
            log += line;
            Log("xinput: far hook: %s", line);
            return true;
        }
        if (hop > 0) {
            void* at = const_cast<BYTE*>(b);
            MH_STATUS c = MH_CreateHook(at, detour, original);
            MH_STATUS e = c == MH_OK || c == MH_ERROR_ALREADY_CREATED ? MH_EnableHook(at) : c;
            if ((c == MH_OK || c == MH_ERROR_ALREADY_CREATED) && (e == MH_OK || e == MH_ERROR_ENABLED)) {
                site = HookSite{};
                site.mhAt = at;
                char line[320];
                snprintf(line, sizeof(line), "hooked %ls!%s via MinHook on hop %d at %p in %s (MinHook: no memory near %p); ", dll,
                         what, hop, at, OwnerOf(at).c_str(), target);
                log += line;
                Log("xinput: far hook: %s", line);
                return true;
            }
            if (c == MH_OK) MH_RemoveHook(at);
        }
        if (b[0] == 0xE9) { b = b + 5 + *reinterpret_cast<const INT32*>(b + 1); continue; }
        break;
    }
    char line[192];
    snprintf(line, sizeof(line), "far hook on %ls!%s: no relay slot or hookable hop in its jmp chain; ", dll, what);
    log += line;
    return false;
}

// MH_CreateHook then MH_EnableHook; on failure the status of each, the target's first bytes and where a jmp there
// leads go to log, and once the process's modules outside Windows.
static bool CreateAndEnable(void* target, void* detour, void** original, const wchar_t* dll, const char* what, std::string& log,
                            HookSite& site) {
    MH_STATUS created = MH_CreateHook(target, detour, original);
    MH_STATUS enabled = created == MH_OK || created == MH_ERROR_ALREADY_CREATED ? MH_EnableHook(target) : created;
    if ((created == MH_OK || created == MH_ERROR_ALREADY_CREATED) && (enabled == MH_OK || enabled == MH_ERROR_ENABLED)) {
        site = HookSite{};
        site.mhAt = target;
        return true;
    }
    if (created == MH_ERROR_MEMORY_ALLOC && HookFar(target, detour, original, dll, what, log, site)) return true;
    char line[256];
    snprintf(line, sizeof(line), "hook failed on %ls!%s: create %s, enable %s, bytes %s; ", dll, what, MH_StatusToString(created),
             MH_StatusToString(enabled), FirstBytes(target).c_str());
    log += line;
    // Its own line, once per function (the callers' lines run past the log's 1024 characters with three failures).
    static std::mutex onceMutex;
    static void* chained[16] = {};
    std::lock_guard<std::mutex> lock(onceMutex);
    for (void*& c : chained) {
        if (c == target) break;
        if (c) continue;
        c = target;
        std::string chain = JumpChain(target);
        Log("xinput: %ls!%s at %p%s%s", dll, what, target, chain.empty() ? ": no jmp at its start" : " jumps", chain.c_str());
        break;
    }
    static bool modulesLogged = false;
    if (!modulesLogged) {
        modulesLogged = true;
        std::string mods = ForeignModules();
        for (size_t at = 0; at < mods.size(); at += 900)
            Log("xinput: modules outside Windows%s: %s", at ? " (more)" : "", mods.substr(at, 900).c_str());
    }
    return false;
}

static void InstallCapsHooks(std::string& log) {
    for (size_t i = 0; i < sizeof(g_caps) / sizeof(g_caps[0]); i++) {
        auto& h = g_caps[i];
        if (h.target) continue;
        HMODULE mod = GetModuleHandleW(h.dll);
        if (!mod) continue;
        void* target = reinterpret_cast<void*>(GetProcAddress(mod, "XInputGetCapabilities"));
        if (!target) continue;
        if (!CreateAndEnable(target, g_capsDetours[i], reinterpret_cast<void**>(&h.original), h.dll, "XInputGetCapabilities", log,
                             h.site))
            continue;
        h.target = target;
        char line[96];
        snprintf(line, sizeof(line), "hooked %ls!XInputGetCapabilities; ", h.dll);
        log += line;
    }
}

// RemoveHooks only disables (MinHook keeps the trampolines); the next InstallHooks enables them again. Before
// 2026-11-04 it counted a disabled hook as hooked, so a tap after RemoveHooks reported success and reached nothing.
static bool g_disabled = false;

// The XInput modules loaded in this process, for the log when none could be hooked (DSR 2026-11-04: no hook for the
// whole boot, and nothing said why).
static std::string LoadedXInputModules() {
    HMODULE mods[1024];
    DWORD bytes = 0;
    if (!K32EnumProcessModules(GetCurrentProcess(), mods, sizeof(mods), &bytes)) return "module list failed";
    std::string out;
    for (DWORD i = 0; i < bytes / sizeof(HMODULE) && i < 1024; i++) {
        wchar_t path[MAX_PATH] = {};
        if (!GetModuleFileNameW(mods[i], path, MAX_PATH)) continue;
        const wchar_t* name = wcsrchr(path, L'\\');
        name = name ? name + 1 : path;
        if (_wcsnicmp(name, L"xinput", 6) != 0) continue;
        char line[MAX_PATH + 8];
        snprintf(line, sizeof(line), "%s%ls", out.empty() ? "" : ", ", path);
        out += line;
    }
    return out.empty() ? "none" : out;
}

// The game's own import table (IAT): the slots of the game exe that hold XInputGetState (ordinal 2), XInputGetStateEx
// (ordinal 100) and XInputGetCapabilities (ordinal 4). DSR 2026-11-04: the game read the hooked XInputGetState 10-22
// times per tap and acted on none; another layer between the game and the function (Steam's, INFERRED) put its own pad
// state over ours. A detour in the game's slot runs before any such layer and after it returns, so ours is the state the
// game sees. Each InstallHooks puts our detour back if something replaced it (and calls what it found there first).
struct IatHook {
    const char* name;
    WORD ordinal;
    void* detour;
    void** slot = nullptr;
    std::atomic<void*> prev{nullptr};  // what the slot held before ours (another layer, or the function)
    void* real = nullptr;              // the function itself, for a layer that calls back into ours
};
static DWORD WINAPI IatGetState(DWORD i, State* s);
static DWORD WINAPI IatGetStateEx(DWORD i, State* s);
static DWORD WINAPI IatGetCaps(DWORD i, DWORD f, Capabilities* c);
static IatHook g_iat[] = {
    {"XInputGetState", 2, (void*)IatGetState},
    {nullptr, 100, (void*)IatGetStateEx},
    {"XInputGetCapabilities", 4, (void*)IatGetCaps},
};

// Re-entered (a layer we wrapped calls the slot again): go to the function itself, or it would never end.
static DWORD IatState(IatHook& h, DWORD i, State* s) {
    if (t_iatDepth > 0) return reinterpret_cast<GetStateFn>(h.real)(i, s);
    t_iatDepth++;
    DWORD r = Filter(reinterpret_cast<GetStateFn>(h.prev.load()), i, s);
    t_iatDepth--;
    return r;
}
static DWORD WINAPI IatGetState(DWORD i, State* s) { return IatState(g_iat[0], i, s); }
static DWORD WINAPI IatGetStateEx(DWORD i, State* s) { return IatState(g_iat[1], i, s); }
static DWORD WINAPI IatGetCaps(DWORD i, DWORD f, Capabilities* c) {
    IatHook& h = g_iat[2];
    if (t_iatDepth > 0) return reinterpret_cast<GetCapsFn>(h.real)(i, f, c);
    t_iatDepth++;
    DWORD r = FilterCaps(reinterpret_cast<GetCapsFn>(h.prev.load()), i, f, c);
    t_iatDepth--;
    return r;
}

// Where a pointer goes, for the log: the module that holds it.
static std::string OwnerOf(const void* p) {
    HMODULE mod = nullptr;
    wchar_t path[MAX_PATH] = {};
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                            static_cast<LPCWSTR>(p), &mod) || !GetModuleFileNameW(mod, path, MAX_PATH))
        return "no module";
    const wchar_t* name = wcsrchr(path, L'\\');
    char out[MAX_PATH];
    snprintf(out, sizeof(out), "%ls", name ? name + 1 : path);
    return out;
}

// Returns the number of the game's XInput slots that hold our detour.
static int InstallIatHooks(std::string& log) {
    auto* base = reinterpret_cast<BYTE*>(GetModuleHandleW(nullptr));
    auto* dos = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
    if (!base || dos->e_magic != IMAGE_DOS_SIGNATURE) return 0;
    auto* nt = reinterpret_cast<IMAGE_NT_HEADERS*>(base + dos->e_lfanew);
    const auto& dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!dir.VirtualAddress) return 0;
    int ours = 0;
    for (auto* d = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + dir.VirtualAddress); d->Name; d++) {
        const char* dll = reinterpret_cast<const char*>(base + d->Name);
        if (_strnicmp(dll, "xinput", 6) != 0) continue;
        HMODULE mod = GetModuleHandleA(dll);
        if (!mod) continue;
        auto* lookup = d->OriginalFirstThunk ? reinterpret_cast<IMAGE_THUNK_DATA*>(base + d->OriginalFirstThunk) : nullptr;
        auto* iat = reinterpret_cast<IMAGE_THUNK_DATA*>(base + d->FirstThunk);
        for (size_t k = 0; iat[k].u1.Function; k++) {
            for (auto& h : g_iat) {
                void* real = reinterpret_cast<void*>(
                    GetProcAddress(mod, h.name ? h.name : MAKEINTRESOURCEA(h.ordinal)));
                if (!real) continue;
                bool match;
                if (lookup) {
                    if (IMAGE_SNAP_BY_ORDINAL(lookup[k].u1.Ordinal))
                        match = IMAGE_ORDINAL(lookup[k].u1.Ordinal) == h.ordinal;
                    else
                        match = h.name && strcmp(reinterpret_cast<IMAGE_IMPORT_BY_NAME*>(base + lookup[k].u1.AddressOfData)->Name, h.name) == 0;
                } else {
                    // No lookup table (a packed or bound exe): only a slot that still holds the function itself.
                    match = reinterpret_cast<void*>(iat[k].u1.Function) == real || reinterpret_cast<void*>(iat[k].u1.Function) == h.detour;
                }
                if (!match) continue;
                auto** slot = reinterpret_cast<void**>(&iat[k].u1.Function);
                void* cur = *slot;
                if (cur == h.detour) { ours++; break; }
                h.real = real;
                h.prev = cur;  // before the slot points at us
                DWORD old = 0;
                if (!VirtualProtect(slot, sizeof(void*), PAGE_READWRITE, &old)) {
                    char line[160];
                    snprintf(line, sizeof(line), "iat: %s!%s slot not writable (%lu); ", dll, h.name ? h.name : "#100", GetLastError());
                    log += line;
                    break;
                }
                InterlockedExchangePointer(slot, h.detour);
                VirtualProtect(slot, sizeof(void*), old, &old);
                bool again = h.slot != nullptr;
                h.slot = slot;
                ours++;
                char line[256];
                snprintf(line, sizeof(line), "iat: %s!%s %s (it held %s, in %s); ", dll, h.name ? h.name : "#100",
                         again ? "taken back" : "now ours", cur == real ? "the function" : "another layer", OwnerOf(cur).c_str());
                log += line;
                // Rare and the point of this: another layer took the slot after us. Said even when the caller drops log.
                if (again) Log("xinput: %s", line);
                break;
            }
        }
    }
    return ours;
}

// The game's raw input device list (DSR imports GetRawInputDeviceList and GetRawInputDeviceInfoA; a game may decide from
// it which pads are XInput pads, "IG_" in the name). Logged, never changed: how many devices each list call returned, and
// each device name the game asks for, once. DSR 2026-11-05 (Steam's overlay in the process): START read and not acted on.
using GetRawInputDeviceListFn = UINT(WINAPI*)(PRAWINPUTDEVICELIST, PUINT, UINT);
using GetRawInputDeviceInfoAFn = UINT(WINAPI*)(HANDLE, UINT, LPVOID, PUINT);
static GetRawInputDeviceListFn g_rawList = nullptr;
static GetRawInputDeviceInfoAFn g_rawInfo = nullptr;
static std::atomic<unsigned long> g_rawListCalls{0}, g_rawInfoCalls{0};

static UINT WINAPI RawListDetour(PRAWINPUTDEVICELIST list, PUINT count, UINT size) {
    UINT r = g_rawList(list, count, size);
    unsigned long n = ++g_rawListCalls;
    if (n <= 8 && list && r != (UINT)-1) {
        int kinds[3] = {};
        for (UINT i = 0; i < r; i++)
            if (list[i].dwType < 3) kinds[list[i].dwType]++;
        Log("rawinput: GetRawInputDeviceList call %lu: %u device(s) (%d mouse, %d keyboard, %d HID)", n, r, kinds[0], kinds[1], kinds[2]);
    }
    return r;
}

static UINT WINAPI RawInfoDetour(HANDLE device, UINT command, LPVOID data, PUINT size) {
    UINT r = g_rawInfo(device, command, data, size);
    unsigned long n = ++g_rawInfoCalls;
    static std::mutex m;
    static HANDLE seen[32] = {};
    if (command == RIDI_DEVICENAME && data && r != (UINT)-1 && r > 0) {
        std::lock_guard<std::mutex> lock(m);
        for (HANDLE& s : seen) {
            if (s == device) break;
            if (s) continue;
            s = device;
            Log("rawinput: GetRawInputDeviceInfoA call %lu: device %p is %.200s", n, device, static_cast<const char*>(data));
            break;
        }
    }
    return r;
}

static void InstallRawInputLog() {
    static std::atomic<bool> done{false};
    if (done.exchange(true)) return;
    auto* base = reinterpret_cast<BYTE*>(GetModuleHandleW(nullptr));
    auto* nt = reinterpret_cast<IMAGE_NT_HEADERS*>(base + reinterpret_cast<IMAGE_DOS_HEADER*>(base)->e_lfanew);
    const auto& dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!dir.VirtualAddress) return;
    std::string hooked;
    for (auto* d = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + dir.VirtualAddress); d->Name; d++) {
        if (_stricmp(reinterpret_cast<const char*>(base + d->Name), "user32.dll") != 0 || !d->OriginalFirstThunk) continue;
        auto* lookup = reinterpret_cast<IMAGE_THUNK_DATA*>(base + d->OriginalFirstThunk);
        auto* iat = reinterpret_cast<IMAGE_THUNK_DATA*>(base + d->FirstThunk);
        for (size_t k = 0; lookup[k].u1.AddressOfData; k++) {
            if (IMAGE_SNAP_BY_ORDINAL(lookup[k].u1.Ordinal)) continue;
            const char* name = reinterpret_cast<IMAGE_IMPORT_BY_NAME*>(base + lookup[k].u1.AddressOfData)->Name;
            void* detour = nullptr;
            void** keep = nullptr;
            if (strcmp(name, "GetRawInputDeviceList") == 0) detour = (void*)RawListDetour, keep = (void**)&g_rawList;
            else if (strcmp(name, "GetRawInputDeviceInfoA") == 0) detour = (void*)RawInfoDetour, keep = (void**)&g_rawInfo;
            else continue;
            auto** slot = reinterpret_cast<void**>(&iat[k].u1.Function);
            DWORD old = 0;
            if (!VirtualProtect(slot, sizeof(void*), PAGE_READWRITE, &old)) continue;
            *keep = *slot;
            InterlockedExchangePointer(slot, detour);
            VirtualProtect(slot, sizeof(void*), old, &old);
            hooked += hooked.empty() ? name : std::string(", ") + name;
        }
    }
    if (!hooked.empty()) Log("rawinput: logging the game's %s (import slots)", hooked.c_str());
}

void RawInputCalls(unsigned long& listCalls, unsigned long& infoCalls) {
    listCalls = g_rawListCalls.load();
    infoCalls = g_rawInfoCalls.load();
}

int InstallHooks(std::string& log) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_mhReady) {
        MH_STATUS st = MH_Initialize();
        if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
            log += "MH_Initialize failed; ";
            return 0;
        }
        g_mhReady = true;
    }
    if (g_disabled) {
        for (auto& h : g_hooks)
            if (h.target) SiteEnable(h.site);
        for (auto& h : g_caps)
            if (h.target) SiteEnable(h.site);
        g_disabled = false;
        log += "enabled again; ";
    }
    InstallCapsHooks(log);
    int hooked = 0;
    for (size_t i = 0; i < sizeof(g_hooks) / sizeof(g_hooks[0]); i++) {
        auto& h = g_hooks[i];
        if (h.target) {
            hooked++;
            continue;
        }
        HMODULE mod = GetModuleHandleW(h.dll);
        if (!mod) continue;
        void* target = reinterpret_cast<void*>(GetProcAddress(mod, h.proc));
        if (!target) continue;
        // Ordinal 100 and the named export can be the same function in some builds.
        bool duplicate = false;
        for (auto& other : g_hooks)
            if (&other != &h && other.target == target) duplicate = true;
        if (duplicate) continue;
        const char* what = IS_INTRESOURCE(h.proc) ? "#100" : h.proc;
        if (!CreateAndEnable(target, g_detours[i], reinterpret_cast<void**>(&h.original), h.dll, what, log, h.site)) continue;
        h.target = target;
        hooked++;
        char line[96];
        snprintf(line, sizeof(line), "hooked %ls!%s; ", h.dll, what);
        log += line;
    }
    hooked += InstallIatHooks(log);
    InstallRawInputLog();
    if (hooked == 0) log += "no XInput DLL hooked; xinput modules loaded: " + LoadedXInputModules() + "; ";
    return hooked;
}

void RemoveHooks() {
    std::lock_guard<std::mutex> lock(g_mutex);
    g_fake = 0;
    g_present = false;
    if (g_pinned.load()) {
        Log("xinput: pad pinned: hooks kept (RemoveHooks skipped)");
        return;
    }
    for (auto& h : g_hooks) {
        if (h.target) SiteDisable(h.site);
    }
    for (auto& h : g_caps) {
        if (h.target) SiteDisable(h.site);
    }
    g_disabled = true;
}

// Hooks an XInput DLL the moment the game loads it (kernelbase LoadLibraryExW, which LoadLibraryA/W/ExA end in), not
// at the next one-second poll of the boot or the next tap: a game can load XInput late, after the boot has its result.
using LoadLibraryExWFn = HMODULE(WINAPI*)(LPCWSTR, HANDLE, DWORD);
static LoadLibraryExWFn g_loadLibraryExW = nullptr;

static HMODULE WINAPI LoadLibraryExWDetour(LPCWSTR name, HANDLE file, DWORD flags) {
    HMODULE mod = g_loadLibraryExW(name, file, flags);
    if (mod && name && !(flags & (LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE | LOAD_LIBRARY_AS_DATAFILE_EXCLUSIVE))) {
        const wchar_t* base = wcsrchr(name, L'\\');
        base = base ? base + 1 : name;
        if (_wcsnicmp(base, L"xinput", 6) == 0) {
            std::string log;
            int n = InstallHooks(log);
            Log("xinput: %ls loaded; %d hook(s): %s", name, n, log.c_str());
        }
    }
    return mod;
}

void HookOnLoad() {
    static std::atomic<bool> done{false};
    if (done.exchange(true)) return;
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) { Log("xinput: MH_Initialize failed (%d); no load hook", st); return; }
    HMODULE kb = GetModuleHandleW(L"kernelbase.dll");
    void* target = kb ? reinterpret_cast<void*>(GetProcAddress(kb, "LoadLibraryExW")) : nullptr;
    if (!target || MH_CreateHook(target, reinterpret_cast<void*>(LoadLibraryExWDetour), reinterpret_cast<void**>(&g_loadLibraryExW)) != MH_OK ||
        MH_EnableHook(target) != MH_OK) {
        Log("xinput: LoadLibraryExW hook failed; XInput loaded later is hooked at the next poll or tap");
        return;
    }
    Log("xinput: load hook on (an XInput DLL loaded later is hooked at once)");
    // And the XInput DLLs already loaded, now: MinHook needs a trampoline within 2 GB of the function, and DSR's own
    // xinput1_3.dll sits at 0x400000. DSR 2026-11-05: hooked after the 0.8 s state scan, by when the game had taken that
    // low memory: MH_ERROR_MEMORY_ALLOC on all three until 14 s into the world (2026-11-03, hooked at 0.15 s: clean).
    std::string log;
    int n = InstallHooks(log);
    if (n) Log("xinput: at load: %d hook(s): %s", n, log.c_str());
}

void SetFakeButtons(WORD buttons) {
    if (g_fake.exchange(buttons) != buttons) g_fakeSeq++;
}

void SetFakeStick(SHORT lx, SHORT ly) {
    DWORD stick = static_cast<WORD>(lx) | (static_cast<DWORD>(static_cast<WORD>(ly)) << 16);
    if (g_fakeStick.exchange(stick) != stick) g_fakeSeq++;
}

bool RealButtonsSeen() { return g_realSeen.load(); }
WORD RealButtonsBits() { return g_realBits.load(); }

void SetPresent(bool present) { g_present = present; }

// Every 10 s while pinned: what the game's reads of each pad index found since the last line (and in all).
static DWORD WINAPI PinnedStatsThread(void*) {
    IndexCounts zero, last;
    IndexStats(last);
    for (int n = 1;; n++) {
        Sleep(10000);
        IndexCounts now;
        IndexStats(now);
        unsigned long iat = 0, fn = 0;
        ReadPaths(iat, fn);
        std::string since = IndexStatsSince(last);
        std::string total = IndexStatsSince(zero);
        Log("xinput: pad stats %ds (pinned present, fake %04x, packet %lu, reads via import slot %lu / function %lu): last 10 s: %s | in all: %s",
            n * 10, g_fake.load(), g_lastPacket0.load(), iat, fn, since.c_str(), total.c_str());
        last = now;
    }
    return 0;
}

void PinPresent() {
    if (g_pinned.exchange(true)) return;
    Log("xinput: pad 0 pinned present (connected, neutral state and capabilities) for the whole run");
    HANDLE t = CreateThread(nullptr, 0, PinnedStatsThread, nullptr, 0, nullptr);
    if (t) CloseHandle(t);
}

static std::atomic<WORD> g_testReal{0};

Pad LastRealPad() {
    std::lock_guard<std::mutex> lock(g_padMutex);
    Pad pad = g_lastPad;
    if (WORD test = g_testReal.load()) {
        pad.connected = true;
        pad.buttons |= test;
    }
    return pad;
}

void SetTestRealButtons(WORD buttons) { g_testReal = buttons; }

DWORD PadActiveTick() { return g_padActiveTick.load(); }

void SetBlockGame(bool block) { g_block = block; }

WORD FakeButtons() { return g_fake.load(); }

void ReadStats(unsigned long& reads, unsigned long& fakeReads) {
    reads = g_reads.load();
    fakeReads = g_fakeReads.load();
}

void ReadPaths(unsigned long& viaImportSlot, unsigned long& viaFunction) {
    viaImportSlot = g_iatReads.load();
    viaFunction = g_fnReads.load();
}

DWORD LastPacket() { return g_lastPacket0.load(); }

void IndexStats(IndexCounts& out) {
    for (int i = 0; i < 4; i++) {
        out.reads[i] = g_idxReads[i].load();
        out.connected[i] = g_idxConnected[i].load();
        out.faked[i] = g_idxFaked[i].load();
    }
}

std::string IndexStatsSince(const IndexCounts& before) {
    IndexCounts now;
    IndexStats(now);
    std::string out;
    for (int i = 0; i < 4; i++) {
        unsigned long r = now.reads[i] - before.reads[i];
        if (!r) continue;
        char part[80];
        snprintf(part, sizeof(part), "%spad %d: %lu read(s), %lu found a pad, %lu with the press", out.empty() ? "" : "; ", i, r,
                 now.connected[i] - before.connected[i], now.faked[i] - before.faked[i]);
        out += part;
    }
    return out.empty() ? "no pad reads" : out;
}

bool GameBlocked() { return g_block.load(); }

WORD ParseButton(const std::string& name) {
    struct { const char* name; WORD bit; } table[] = {
        {"UP", 0x0001},    {"DOWN", 0x0002}, {"LEFT", 0x0004}, {"RIGHT", 0x0008},
        {"START", 0x0010}, {"BACK", 0x0020}, {"LS", 0x0040},   {"RS", 0x0080},
        {"LB", 0x0100},    {"RB", 0x0200},   {"A", 0x1000},    {"B", 0x2000},
        {"X", 0x4000},     {"Y", 0x8000},
        // the triggers, as XInput's two unused button bits (FakeTriggers turns them into a full pull): DS2's R2 / L2
        {"LT", kFakeLT},   {"RT", kFakeRT},
    };
    for (auto& e : table)
        if (_stricmp(e.name, name.c_str()) == 0) return e.bit;
    return 0;
}

}  // namespace xinput

namespace keyboard {

bool GameHasFocus() {
    // The real foreground, not what the hooks tell the game (embed.h): a key typed now must reach us.
    HWND fg = embed::RealForegroundWindow();
    if (!fg) return false;
    DWORD pid = 0;
    GetWindowThreadProcessId(fg, &pid);
    return pid == GetCurrentProcessId() || embed::FocusInGame();
}

bool Tap(WORD vk, DWORD holdMs) {
    if (!GameHasFocus()) return false;  // never type into another program
    // Both the virtual key and the scan code: Michael's keys.ps1 found that DS3 ignores
    // KEYEVENTF_SCANCODE-only input.
    WORD scan = static_cast<WORD>(MapVirtualKeyW(vk, MAPVK_VK_TO_VSC));
    bool extended = vk == VK_UP || vk == VK_DOWN || vk == VK_LEFT || vk == VK_RIGHT;
    INPUT in[1] = {};
    in[0].type = INPUT_KEYBOARD;
    in[0].ki.wVk = vk;
    in[0].ki.wScan = scan;
    in[0].ki.dwFlags = extended ? KEYEVENTF_EXTENDEDKEY : 0;
    SendInput(1, in, sizeof(INPUT));
    Sleep(holdMs);
    in[0].ki.dwFlags |= KEYEVENTF_KEYUP;
    SendInput(1, in, sizeof(INPUT));
    return true;
}

WORD ParseKey(const std::string& name) {
    if (name.size() == 1) {
        char c = static_cast<char>(toupper(name[0]));
        if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return static_cast<WORD>(c);
    }
    struct { const char* name; WORD vk; } table[] = {
        {"RETURN", VK_RETURN}, {"ENTER", VK_RETURN}, {"SPACE", VK_SPACE}, {"ESCAPE", VK_ESCAPE},
        {"UP", VK_UP},         {"DOWN", VK_DOWN},    {"LEFT", VK_LEFT},   {"RIGHT", VK_RIGHT},
        {"TAB", VK_TAB},
    };
    for (auto& e : table)
        if (_stricmp(e.name, name.c_str()) == 0) return e.vk;
    return 0;
}

}  // namespace keyboard

}  // namespace autoboot
