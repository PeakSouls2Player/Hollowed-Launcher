// See possess.h. Phase 0 of Boss Mode: prove that a player can drive a DS3 boss with their own pad.
//
// Pieces (all DS3 1.15.x, found by pattern; patterns from The Grand Archives' DS3 table):
//  - NpcControl(ChrIns* chr, int command): command 0 = control this NPC with the pad, 0x28 = give control back to the
//    player, 0x29 = reset to its start position. Function = match - 6.
//  - The current target: the code that reads ChrIns+0x1F90 (its data modules) of the targeted character when the
//    target's HP bar / lock-on is updated ("48 8B 80 ?? 1F 00 00 48 8B 08 48 8B 51"). A 7-byte detour stores rax.
//  - HP: [[chr+0x1F90]+0x18] = the character's data module: HP +0xD8, base max HP +0xDC, max HP +0xE0.

#include "possess.h"

#include <cstdint>
#include <cstring>
#include <initializer_list>
#include <string>

#include "input.h"
#include <cmath>
#include <xinput.h>
#include "log.h"
#include "memory.h"
#include "shutdown.h"

namespace autoboot {
namespace possess {
namespace {

std::wstring IniPath() { return SiblingPath(L"dscboot.ini"); }
int IniInt(const wchar_t* key, int fallback) { return static_cast<int>(GetPrivateProfileIntW(L"boss", key, fallback, IniPath().c_str())); }

using NpcControlFn = void(__fastcall*)(void* chr, int command);
NpcControlFn g_npcControl = nullptr;

// The detour's stub and the slot it writes the target into (both in one block near the game's code).
uint8_t* g_stub = nullptr;
volatile uintptr_t* g_targetSlot = nullptr;

// Memory within +-2 GB of the game's code, so a 5-byte jmp reaches it.
uint8_t* AllocNear(uint8_t* around, size_t size) {
    SYSTEM_INFO si;
    GetSystemInfo(&si);
    uintptr_t gran = si.dwAllocationGranularity;
    uintptr_t start = (reinterpret_cast<uintptr_t>(around) & ~(gran - 1));
    for (uintptr_t delta = gran; delta < 0x70000000; delta += gran) {
        for (int sign = -1; sign <= 1; sign += 2) {
            uintptr_t at = sign < 0 ? start - delta : start + delta;
            void* p = VirtualAlloc(reinterpret_cast<void*>(at), size, MEM_RESERVE | MEM_COMMIT, PAGE_EXECUTE_READWRITE);
            if (p) return static_cast<uint8_t*>(p);
        }
    }
    return nullptr;
}

bool InstallTargetHook(const ModuleImage& image) {
    auto hits = FindAll(image, ParsePattern("48 8b 80 ? 1f 00 00 48 8b 08 48 8b 51"), 2);
    if (hits.size() != 1) {
        Log("possess: target read %s", hits.empty() ? "not found" : "ambiguous");
        return false;
    }
    uint8_t* site = hits[0];
    uint8_t* block = AllocNear(site, 4096);
    if (!block) {
        Log("possess: no memory near the game's code for the target hook");
        return false;
    }
    g_targetSlot = reinterpret_cast<volatile uintptr_t*>(block + 64);
    *g_targetSlot = 0;
    uint8_t* p = block;
    // mov [rip+slot], rax
    p[0] = 0x48; p[1] = 0x89; p[2] = 0x05;
    int32_t rel = static_cast<int32_t>(reinterpret_cast<uint8_t*>(const_cast<uintptr_t*>(g_targetSlot)) - (p + 7));
    std::memcpy(p + 3, &rel, 4);
    p += 7;
    // the original mov rax,[rax+1F90]
    std::memcpy(p, site, 7);
    p += 7;
    // jmp [rip+0] ; back to site+7
    p[0] = 0xFF; p[1] = 0x25; p[2] = p[3] = p[4] = p[5] = 0;
    uint64_t back = reinterpret_cast<uint64_t>(site + 7);
    std::memcpy(p + 6, &back, 8);
    g_stub = block;
    FlushInstructionCache(GetCurrentProcess(), block, 64);

    uint8_t patch[7] = {0xE9, 0, 0, 0, 0, 0x90, 0x90};
    int32_t jump = static_cast<int32_t>(block - (site + 5));
    std::memcpy(patch + 1, &jump, 4);
    std::string error;
    if (!PatchCode(site, patch, sizeof patch, error)) {
        Log("possess: target hook not written: %s", error.c_str());
        return false;
    }
    Log("possess: target hook at %p -> %p", (void*)site, (void*)block);
    return true;
}

bool FindNpcControl(const ModuleImage& image) {
    auto hits = FindAll(image, ParsePattern("48 8b 05 ? ? ? ? 48 33 c4 48 89 44 24 ? 48 8b f9 81 fa ? ? ? ? 0f 8f"), 2);
    if (hits.size() != 1) {
        Log("possess: NpcControl %s", hits.empty() ? "not found" : "ambiguous");
        return false;
    }
    uint8_t* fn = hits[0] - 6;
    Log("possess: NpcControl at %p (prologue %02x %02x %02x %02x %02x %02x)", (void*)fn, fn[0], fn[1], fn[2], fn[3], fn[4], fn[5]);
    g_npcControl = reinterpret_cast<NpcControlFn>(fn);
    return true;
}

// Reads [[base+o1]+o2]...: each offset is added to the current pointer, then read. 0 on a null or unreadable link.
uintptr_t Deref(uintptr_t base, std::initializer_list<uintptr_t> offsets) {
    uintptr_t cur = base;
    for (auto o : offsets) {
        if (!cur || !ReadPtr(cur + o, cur)) return 0;
    }
    return cur;
}

// The character's data module ([[chr+0x1F90]+0x18]), or 0. chr is a ChrIns*.
uintptr_t DataModule(uintptr_t chr) { return chr ? Deref(chr, {0x1F90, 0x18}) : 0; }

std::string NameOf(uintptr_t chr) {
    uintptr_t data = DataModule(chr);
    wchar_t name[17] = {};
    if (!data || !SafeRead(reinterpret_cast<void*>(data + 0x130), name, sizeof name - sizeof(wchar_t))) return "?";
    std::string out;
    for (wchar_t c : name) { if (!c) break; out += c < 128 ? static_cast<char>(c) : '?'; }
    return out;
}

void SetHp(uintptr_t chr, int hp) {
    uintptr_t data = DataModule(chr);
    if (!data || hp <= 0) return;
    int32_t before = 0, maxBefore = 0;
    ReadI32(data + 0xD8, before);
    ReadI32(data + 0xE0, maxBefore);
    auto* fields = reinterpret_cast<int32_t*>(data);
    fields[0xDC / 4] = hp;
    fields[0xE0 / 4] = hp;
    fields[0xD8 / 4] = hp;
    Log("possess: %s HP %d/%d -> %d/%d", NameOf(chr).c_str(), before, maxBefore, hp, hp);
}

// World position: [[chr+0x1F90]+0x68]+0x80 (x, y, z) (TGA "lasthit_ptr" position).
// The player's physics module did not answer in run 3, so fall back to TGA's "igPos": [[chr+0x18]+0x28]+0x80.
bool PositionOf(uintptr_t chr, float out[3]) {
    uintptr_t m = chr ? Deref(chr, {0x1F90, 0x68}) : 0;
    if (m && SafeRead(reinterpret_cast<void*>(m + 0x80), out, 12)) return true;
    uintptr_t ig = chr ? Deref(chr, {0x18, 0x28}) : 0;
    return ig && SafeRead(reinterpret_cast<void*>(ig + 0x80), out, 12);
}

// Writes through WriteProcessMemory, which fails cleanly on a bad address instead of crashing the game.
bool SafeWrite(uintptr_t address, const void* data, size_t size) {
    SIZE_T done = 0;
    return address && WriteProcessMemory(GetCurrentProcess(), reinterpret_cast<void*>(address), data, size, &done) && done == size;
}

bool SetBit(uintptr_t address, int bit, bool on) {
    uint8_t b = 0;
    if (!address || !SafeRead(reinterpret_cast<void*>(address), &b, 1)) return false;
    b = on ? static_cast<uint8_t>(b | (1u << bit)) : static_cast<uint8_t>(b & ~(1u << bit));
    return SafeWrite(address, &b, 1);
}

// Keeps the player's own character out of a boss match while the pad drives the boss (TGA per-character flags):
// No Damage and No Dead ([[chr+0x1F90]+0x18]+0x1C0 bits 1 and 2), No Gravity (chr+0x1A08 bit 6), then lifts it
// `lift` metres straight up, out of the fight and out of the camera's way. Undone by Unpark.
void Park(uintptr_t player, float lift, bool on) {
    uintptr_t data = DataModule(player);
    bool a = SetBit(data ? data + 0x1C0 : 0, 1, on), b = SetBit(data ? data + 0x1C0 : 0, 2, on);
    bool c = SetBit(player + 0x1A08, 6, on);
    if (!on) Log("possess: player flags cleared (%d %d %d); lowering", a, b, c);
    float p[3] = {};
    bool moved = false;
    uintptr_t m = Deref(player, {0x1F90, 0x68});
    if (lift != 0 && m && SafeRead(reinterpret_cast<void*>(m + 0x80), p, 12)) {
        p[1] += on ? lift : -lift;
        moved = SafeWrite(m + 0x80, p, 12);
    }
    Log("possess: player %s (no damage %d, no dead %d, no gravity %d, moved %d)", on ? "parked" : "back", a, b, c, moved);
}

// WorldChrManDbg+0x150: the character the debug camera follows (TGA "Enable Entity Camera"); 0 = the player.
uintptr_t g_worldChrManDbg = 0;
void FollowCamera(uintptr_t chr) {
    uintptr_t dbg = 0;
    if (!g_worldChrManDbg || !ReadPtr(g_worldChrManDbg, dbg) || !dbg) { Log("possess: no WorldChrManDbg: camera stays on the player"); return; }
    *reinterpret_cast<volatile uintptr_t*>(dbg + 0x150) = chr;
    Log("possess: camera follows %p", (void*)chr);
}

void Possess(uintptr_t target, int hp) {
    Log("possess: taking control of %s (%p)", NameOf(target).c_str(), (void*)target);
    g_npcControl(reinterpret_cast<void*>(target), 0);
    SetHp(target, hp);
    FollowCamera(target);
}

void Release(uintptr_t chr) {
    Log("possess: giving control back from %s", NameOf(chr).c_str());
    g_npcControl(reinterpret_cast<void*>(chr), 0x28);
    FollowCamera(0);
}

void LogPos(const char* what, uintptr_t chr) {
    float p[3] = {};
    if (PositionOf(chr, p)) Log("possess: %s %s at %.2f %.2f %.2f", what, NameOf(chr).c_str(), p[0], p[1], p[2]);
    else Log("possess: %s %s position unreadable", what, NameOf(chr).c_str());
}

// The enemies the world holds (TGA "Kill All Mobs"): the lists at [WorldChrMan+0x1D0] and [+0x1E8] each hold a count
// at +0 and an array at [+8] whose entry i (1..count) has its ChrIns* at +i*0x38. Returns the first whose model name
// ("c5280", data module +0x130) starts with want, and logs what it saw.
uintptr_t FindEnemy(uintptr_t worldChrMan, const std::string& want) {
    uintptr_t wcm = 0;
    if (!ReadPtr(worldChrMan, wcm) || !wcm) return 0;
    std::string seen;
    uintptr_t found = 0;
    for (uintptr_t listOff : {uintptr_t(0x1D0), uintptr_t(0x1E8)}) {
        uintptr_t list = 0, set = 0;
        int32_t count = 0;
        if (!ReadPtr(wcm + listOff, list) || !list || !ReadI32(list, count) || !ReadPtr(list + 8, set) || !set) continue;
        if (count < 0 || count > 2000) continue;
        for (int i = 0; i <= count; i++) {
            uintptr_t chr = 0;
            if (!ReadPtr(set + i * 0x38, chr) || !chr || !DataModule(chr)) continue;
            std::string name = NameOf(chr);
            if (seen.size() < 400) seen += name + " ";
            if (!found && name.rfind(want, 0) == 0) found = chr;
        }
    }
    Log("possess: enemies in the world: %s", seen.empty() ? "(none)" : seen.c_str());
    return found;
}

// [boss] auto_test = 1: the whole proof of concept with no one at the keys. Presses go through the game's own XInput
// (input.h: a virtual pad 0, no OS input, works without focus). Lock on (R3), possess, then each button in turn while
// logging the boss's position; then give control back. The run's screenshots come from outside.
void AutoTest(uintptr_t worldChrMan, int hp) {
    uintptr_t player = 0;
    for (int i = 0; i < 300 && !ShuttingDown(); i++) {
        if ((player = Deref(worldChrMan, {0, 0x80})) && DataModule(player)) break;
        player = 0;
        Sleep(1000);
    }
    if (!player) { Log("RESULT possess auto_test: the player never loaded"); return; }
    Log("possess: auto_test: player loaded; waiting 15 s for the map");
    Sleep(15000);
    xinput::SetPresent(true);
    auto tap = [](WORD b, DWORD ms) { xinput::SetFakeButtons(b); Sleep(ms); xinput::SetFakeButtons(0); Sleep(150); };
    LogPos("auto_test: player", player);
    uintptr_t target = 0;
    for (int i = 0; i < 6 && !target && !ShuttingDown(); i++) {
        tap(XINPUT_GAMEPAD_RIGHT_THUMB, 200);
        Sleep(1500);
        uintptr_t t = *g_targetSlot;
        if (t && t != player && DataModule(t)) target = t;
        Log("possess: auto_test: lock-on try %d: target %p %s", i + 1, (void*)t, t ? NameOf(t).c_str() : "-");
    }
    if (!target) {
        // No lock-on (out of range, behind the camera, or the pad ignored): find the boss in the world's enemy lists.
        wchar_t w[32] = {};
        GetPrivateProfileStringW(L"boss", L"chr", L"c5", w, 32, IniPath().c_str());
        std::string want;
        for (wchar_t* c = w; *c; c++) want += static_cast<char>(*c);
        target = FindEnemy(worldChrMan, want);
        Log("possess: auto_test: no lock-on; enemy list gave %p %s", (void*)target, target ? NameOf(target).c_str() : "-");
    }
    if (!target) { Log("RESULT possess auto_test: no target (no lock-on and no boss in the enemy lists)"); xinput::SetPresent(false); return; }
    LogPos("auto_test: before", target);
    Possess(target, hp);
    Sleep(1500);
    struct Step { WORD button; const char* name; DWORD hold; };
    const Step steps[] = {
        {XINPUT_GAMEPAD_RIGHT_SHOULDER, "R1", 150}, {XINPUT_GAMEPAD_LEFT_SHOULDER, "L1", 150},
        {XINPUT_GAMEPAD_B, "B (roll)", 150}, {XINPUT_GAMEPAD_Y, "Y", 150}, {XINPUT_GAMEPAD_X, "X", 150},
        {XINPUT_GAMEPAD_DPAD_UP, "dpad up", 1500}, {XINPUT_GAMEPAD_RIGHT_SHOULDER, "R1 again", 150},
    };
    for (const auto& st : steps) {
        if (ShuttingDown()) break;
        float a[3] = {}, b[3] = {};
        bool ra = PositionOf(target, a);
        tap(st.button, st.hold);
        Sleep(2500);
        bool rb = PositionOf(target, b);
        float moved = ra && rb ? std::sqrt((a[0]-b[0])*(a[0]-b[0]) + (a[1]-b[1])*(a[1]-b[1]) + (a[2]-b[2])*(a[2]-b[2])) : -1;
        float pp[3] = {};
        PositionOf(player, pp);
        Log("possess: auto_test: %s -> boss moved %.2f m (now %.2f %.2f %.2f); player at %.2f %.2f %.2f",
            st.name, moved, b[0], b[1], b[2], pp[0], pp[1], pp[2]);
    }
    LogPos("auto_test: after", target);
    Sleep(2000);
    Release(target);
    Sleep(2000);
    tap(XINPUT_GAMEPAD_RIGHT_SHOULDER, 150);
    Sleep(2000);
    LogPos("auto_test: player after release and R1", player);
    xinput::SetPresent(false);
    Log("RESULT possess auto_test: done");
}

// [boss] ticket = <path>: the arena match flow. The launcher's BossMatchCharacter writes the ticket ([boss] chr, hp,
// match ...) for one match; the arena map holds that boss. Once the map is up: find the boss, take control of it with
// the arena HP, park the player's own character, and hand control back when the boss falls or the game closes.
// [boss] match_test = 1 also presses each button once and then drops the boss's HP to 0 to run the end of the match.
std::string TicketString(const std::wstring& ticket, const wchar_t* key) {
    wchar_t w[128] = {};
    GetPrivateProfileStringW(L"boss", key, L"", w, 128, ticket.c_str());
    std::string out;
    for (wchar_t* c = w; *c; c++) out += static_cast<char>(*c);
    return out;
}

void MatchFlow(uintptr_t worldChrMan, const std::wstring& ticket) {
    const std::string chr = TicketString(ticket, L"chr"), match = TicketString(ticket, L"match");
    const int hp = static_cast<int>(GetPrivateProfileIntW(L"boss", L"hp", 2000, ticket.c_str()));
    if (chr.size() < 2 || chr[0] != 'c') { Log("RESULT boss match: the ticket names no boss (chr '%s')", chr.c_str()); return; }
    Log("possess: boss match %s: %s at %d HP", match.c_str(), chr.c_str(), hp);
    uintptr_t player = 0;
    for (int i = 0; i < 300 && !ShuttingDown(); i++) {
        if ((player = Deref(worldChrMan, {0, 0x80})) && DataModule(player)) break;
        player = 0;
        Sleep(1000);
    }
    if (!player) { Log("RESULT boss match: the player never loaded"); return; }
    Sleep(static_cast<DWORD>(IniInt(L"settle_ms", 10000)));
    uintptr_t boss = 0;
    for (int i = 0; i < 30 && !boss && !ShuttingDown(); i++) {
        boss = FindEnemy(worldChrMan, chr);
        if (!boss) Sleep(1000);
    }
    if (!boss) { Log("RESULT boss match: %s is not in the arena", chr.c_str()); return; }
    LogPos("match: boss", boss);
    // The player object seen while loading is replaced when the map comes up: read it again now (run 4 wrote to the
    // stale one: its flags did not stick and its position read FLT_MAX).
    player = Deref(worldChrMan, {0, 0x80});
    if (!DataModule(player)) { Log("RESULT boss match: the player is gone"); return; }
    LogPos("match: player", player);
    Possess(boss, hp);
    Park(player, static_cast<float>(IniInt(L"park_lift", 40)), true);
    if (IniInt(L"match_test", 0) != 0) {
        xinput::SetPresent(true);
        const WORD buttons[] = {XINPUT_GAMEPAD_RIGHT_SHOULDER, XINPUT_GAMEPAD_LEFT_SHOULDER, XINPUT_GAMEPAD_B, XINPUT_GAMEPAD_X};
        for (WORD b : buttons) {
            if (ShuttingDown()) break;
            xinput::SetFakeButtons(b); Sleep(150); xinput::SetFakeButtons(0); Sleep(2500);
            LogPos("match_test: boss", boss);
        }
        xinput::SetPresent(false);
        LogPos("match_test: parked player", player);
        uintptr_t data = DataModule(boss);
        int32_t zero = 0;
        if (data) SafeWrite(data + 0xD8, &zero, 4);
        Log("possess: match_test: boss HP set to 0");
    }
    const char* why = "the game closed";
    while (!ShuttingDown()) {
        Sleep(250);
        uintptr_t data = DataModule(boss);
        int32_t now = 0;
        if (!data || !ReadI32(data + 0xD8, now)) { why = "the boss is gone"; break; }
        if (now <= 0) { why = "the boss fell"; Sleep(6000); break; }
    }
    Log("possess: match over (%s)", why);
    if (!ShuttingDown()) {
        Release(boss);
        Log("possess: released; checking the player");
        uintptr_t now = Deref(worldChrMan, {0, 0x80});
        Log("possess: player now %p (parked %p)", (void*)now, (void*)player);
        if (now == player && DataModule(player)) Park(player, static_cast<float>(IniInt(L"park_lift", 40)), false);
    }
    Log("RESULT boss match %s: %s; control given back", match.c_str(), why);
}

bool Pressed(int key, bool& was) {
    bool down = keyboard::GameHasFocus() && (GetAsyncKeyState(key) & 0x8000);
    bool edge = down && !was;
    was = down;
    return edge;
}

DWORD WINAPI Run(void*) {
    // DS3's code is decrypted at start: patterns can need a few seconds.
    ModuleImage image = MainModule();
    bool npc = false, hook = false;
    for (int tries = 0; tries < 120 && !(npc && hook) && !ShuttingDown(); tries++) {
        if (!npc) npc = FindNpcControl(image);
        if (!hook) hook = InstallTargetHook(image);
        if (!(npc && hook)) Sleep(1000);
    }
    if (!npc || !hook) {
        Log("RESULT possess: not available (NpcControl %s, target hook %s)", npc ? "ok" : "missing", hook ? "ok" : "missing");
        return 0;
    }
    const bool keys = IniInt(L"test_keys", 0) != 0;
    const int hp = IniInt(L"hp", 2000);
    // Same patterns casts.cpp and TGA use. WorldChrManDbg is optional (camera follow only).
    auto findStatic = [&](const char* pattern) -> uintptr_t {
        auto m = FindAll(image, ParsePattern(pattern), 2);
        return m.empty() ? 0 : reinterpret_cast<uintptr_t>(ResolveRelative(m[0], 3, 7));
    };
    uintptr_t worldChrMan = findStatic("48 8b 0d ? ? ? ? 45 33 c0 48 8d 55 e7 e8 ? ? ? ? 0f 2f 73 70 72 0d f3 ? ? ? ? ? ? ? ? 0f 11 43 70");
    g_worldChrManDbg = findStatic("48 8b 05 ? ? ? ? 66 0f 7f 44 24 40 48 85 c0");
    Log("possess: WorldChrMan %p WorldChrManDbg %p", (void*)worldChrMan, (void*)g_worldChrManDbg);
    wchar_t ticket[MAX_PATH] = {};
    GetPrivateProfileStringW(L"boss", L"ticket", L"", ticket, MAX_PATH, IniPath().c_str());
    if (ticket[0] && worldChrMan) {
        if (GetFileAttributesW(ticket) == INVALID_FILE_ATTRIBUTES) Log("RESULT boss match: no ticket file");
        else MatchFlow(worldChrMan, ticket);
    } else if (IniInt(L"auto_test", 0) != 0 && worldChrMan) {
        AutoTest(worldChrMan, hp);
    }
    Log("possess: ready%s", keys ? " (test keys: F7 possess the last target, F8 give control back, F9 log the target)" : "");
    if (!keys) return 0;  // the arena flow (match ticket) comes after the proof of concept

    uintptr_t possessed = 0;
    bool f7 = false, f8 = false, f9 = false;
    while (!ShuttingDown()) {
        Sleep(16);
        uintptr_t target = *g_targetSlot;
        if (Pressed(VK_F9, f9))
            Log("possess: target %p %s data %p", (void*)target, NameOf(target).c_str(), (void*)DataModule(target));
        if (Pressed(VK_F7, f7)) {
            if (!target || !DataModule(target)) { Log("possess: F7 with no target (lock on to the boss first)"); continue; }
            Possess(target, hp);
            possessed = target;
        }
        if (Pressed(VK_F8, f8) && possessed) {
            Release(possessed);
            possessed = 0;
        }
    }
    return 0;
}

}  // namespace

bool Enabled() { return IniInt(L"enabled", 0) != 0; }

void Start(GameId game) {
    if (game != GameId::Ds3 || !Enabled()) return;
    HANDLE t = CreateThread(nullptr, 0, Run, nullptr, 0, nullptr);
    if (t) CloseHandle(t);
    Log("possess: [boss] enabled: starting (DS3)");
}

}  // namespace possess
}  // namespace autoboot
