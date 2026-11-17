#include "casts.h"
#include "embed.h"
#include "games.h"
#include "input.h"
#include "log.h"
#include "memory.h"
#include "overlay.h"
#include "selftest.h"
#include "shutdown.h"

#include <xinput.h>

#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <map>
#include <mutex>
#include <sstream>
#include <vector>

// Addresses (DS3 1.15.2, see docs/research/ds3-casts.md):
//  - WorldChrMan: the pattern games.cpp uses (SoulMemory).
//  - GameDataMan: SoulsGym's pattern (core/data/darksouls3/addresses.yaml, MIT).
//  - [[[WorldChrMan]+0x80]+0x1F90]+0x18 = the player's data module: HP +0xD8, max HP +0xDC and
//    SP +0xF0 / +0xF4 are SoulsGym's; FP +0xE4 and max FP +0xE8 are inferred from that layout
//    (HP, max, base max; FP, max, base max; SP, max) and checked at run time.
//  - [GameDataMan]+0x10 = PlayerGameData; attributes from +0x44 (VGR, ATN, ...) are SoulsGym's.
//  - The attunement block (14 records of u32 spell id + u32, then s32 selected record) is the
//    save's layout (DSCollection Ds3SlotLayout); where it sits in memory is found by a scan that
//    must match exactly the spells in the casts table.

namespace autoboot {
namespace casts {

namespace {

constexpr int kSlots = 14;
constexpr int kBlockSize = kSlots * 8 + 4;
// PlayerGameData's ChrAsm: the active left / right weapon slot (s32 0..2), from The Grand Archives' DS3 table
// ("CurrentWepSlotOffset < LEFT/RIGHT >", [GameDataMan+0x10]+0x2BC/+0x2C0, read-only there). Written only by the
// self-test's self_test_weapon_write=1; whether DS3 follows a write is UNKNOWN (docs/research/ds3-casts.md).
constexpr int kLeftWepSlot = 0x2BC, kRightWepSlot = 0x2C0;

struct Spell {
    int casts = 0;   // the standard's casts (ATN 30)
    int fpCost = 0;  // DS3 Magic refIdFpCost1 of the regulation in use
    std::string name;
    int school = -1;  // Magic ezStateBehaviorType (0 sorcery, 1 miracle, 2 pyromancy), the table's 5th column; -1 = not given
};

std::map<uint32_t, Spell> g_table;

std::wstring IniPath() { return SiblingPath(L"dscboot.ini"); }

int IniInt(const wchar_t* key, int fallback) {
    return static_cast<int>(GetPrivateProfileIntW(L"casts", key, fallback, IniPath().c_str()));
}

bool LoadTable() {
    FILE* f = _wfopen(SiblingPath(L"dscboot-casts.tsv").c_str(), L"rb");
    if (!f) return false;
    std::string text;
    char chunk[4096];
    for (size_t n; (n = fread(chunk, 1, sizeof(chunk), f)) > 0;) text.append(chunk, n);
    fclose(f);
    std::istringstream in(text);
    std::string line;
    while (std::getline(in, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line.empty() || line[0] == '#' || !isdigit(static_cast<unsigned char>(line[0]))) continue;
        std::istringstream cols(line);
        std::string id, casts, fp, name, school;
        std::getline(cols, id, '\t');
        std::getline(cols, casts, '\t');
        std::getline(cols, fp, '\t');
        std::getline(cols, name, '\t');
        std::getline(cols, school, '\t');
        Spell s;
        s.casts = atoi(casts.c_str());
        s.fpCost = atoi(fp.c_str());
        s.name = name;
        if (!school.empty() && isdigit(static_cast<unsigned char>(school[0]))) s.school = atoi(school.c_str());
        if (s.casts > 0 && s.fpCost > 0) g_table[static_cast<uint32_t>(strtoul(id.c_str(), nullptr, 10))] = s;
    }
    return !g_table.empty();
}

// Every casts write (FP, slots, the self-test's) comes through here: none once the game is closing.
bool WriteI32(uintptr_t address, int32_t value) {
    SIZE_T written = 0;
    return address && !ShuttingDown() && WriteProcessMemory(GetCurrentProcess(), reinterpret_cast<void*>(address), &value, sizeof(value), &written) &&
           written == sizeof(value);
}

uintptr_t FindStatic(const char* pattern, int relOffset, int instrLength) {
    auto matches = FindAll(MainModule(), ParsePattern(pattern), 2);
    return matches.empty() ? 0 : reinterpret_cast<uintptr_t>(ResolveRelative(matches[0], relOffset, instrLength));
}

// Empty records hold 0xFFFFFFFF (the save's layout). Zero is not accepted, or every run of zeros
// next to the block would look like more of it.
bool KnownOrEmpty(uint32_t id) { return id == 0xFFFFFFFF || g_table.count(id); }

// An attunement block at buf[o]: 14 records whose ids are all empty or table spells (at least
// one spell), then a selected record in -1..13.
bool BlockAt(const std::vector<uint8_t>& buf, size_t o) {
    if (o + kBlockSize > buf.size()) return false;
    int spells = 0;
    for (int k = 0; k < kSlots; k++) {
        uint32_t id;
        memcpy(&id, &buf[o + 8 * k], 4);
        if (!KnownOrEmpty(id)) return false;
        if (id != 0xFFFFFFFF) spells++;
    }
    int32_t sel;
    memcpy(&sel, &buf[o + kSlots * 8], 4);
    return spells > 0 && sel >= -1 && sel < kSlots;
}

std::vector<uint8_t> ReadRegion(uintptr_t base, size_t size) {
    std::vector<uint8_t> buf(size, 0);
    for (size_t at = 0; at < size; at += 0x100)  // page by page, so one bad page does not void the rest
        if (!SafeRead(reinterpret_cast<void*>(base + at), &buf[at], 0x100)) memset(&buf[at], 0xCC, 0x100);
    return buf;
}

// A place that looks like the attunement block: inside PlayerGameData (via = -1), or inside the
// object its pointer at PlayerGameData+via points to.
struct Candidate {
    uintptr_t at = 0;
    int via = -1;
    int off = 0;  // offset from PlayerGameData (via -1) or from the pointed-to object
};

std::string Describe(const Candidate& c) {
    char text[64];
    if (c.via < 0) snprintf(text, sizeof(text), "PlayerGameData+0x%X", c.off);
    else snprintf(text, sizeof(text), "[PlayerGameData+0x%X]+0x%X", c.via, c.off);
    return text;
}

// Every place inside PlayerGameData, or inside an object it points to, that looks like the block.
// casts-test4 (2026-11-03, docs/research/ds3-casts.md) found two with 7 spells attuned.
std::vector<Candidate> FindCandidates(uintptr_t pgd) {
    std::vector<Candidate> out;
    auto scan = [&](uintptr_t base, size_t size, int via) {
        auto buf = ReadRegion(base, size);
        for (size_t o = 0; o + kBlockSize <= buf.size(); o += 4)
            if (BlockAt(buf, o)) {
                bool dup = false;
                for (auto& c : out) dup = dup || c.at == base + o;
                if (!dup) out.push_back({base + o, via, static_cast<int>(o)});
            }
    };
    scan(pgd, 0x3000, -1);
    auto head = ReadRegion(pgd, 0x1000);
    for (size_t o = 0; o + 8 <= head.size(); o += 8) {
        uint64_t p;
        memcpy(&p, &head[o], 8);
        if (p > 0x10000 && p < 0x7FFFFFFFFFFF && (p & 7) == 0 && p != pgd) scan(static_cast<uintptr_t>(p), 0x200, static_cast<int>(o));
    }
    return out;
}

int32_t SelectedAt(uintptr_t block) {
    int32_t sel = -2;
    return ReadI32(block + kSlots * 8, sel) ? sel : -2;
}

// Two or more candidates: the live block is the one whose selected record changes (a spell switch)
// while every other candidate keeps its own. Nothing is trusted until that happens.
struct Ambiguity {
    std::vector<Candidate> cands;
    std::vector<int32_t> sel;  // selected record of each candidate when it was last seen

    void Reset(std::vector<Candidate> c) {
        cands = std::move(c);
        sel.clear();
        for (auto& x : cands) sel.push_back(SelectedAt(x.at));
    }
    bool Same(const std::vector<Candidate>& c) const {
        if (c.size() != cands.size()) return false;
        for (size_t i = 0; i < c.size(); i++)
            if (c[i].at != cands[i].at) return false;
        return true;
    }
    // The index of the one candidate whose selected record changed, -1 = none or several.
    int Changed() {
        int which = -1, changed = 0;
        for (size_t i = 0; i < cands.size(); i++) {
            int32_t now = SelectedAt(cands[i].at);
            if (now != sel[i]) {
                changed++;
                which = static_cast<int>(i);
                sel[i] = now;
            }
        }
        return changed == 1 ? which : -1;
    }
};

struct Live {
    uintptr_t data = 0;  // player data module
    int32_t hp = 0, maxHp = 0, fp = 0, maxFp = 0;
};

bool ReadLive(uintptr_t worldChrMan, Live& l) {
    if (!FollowChain(worldChrMan, {0x80, 0x1F90, 0x18}, l.data) || !ReadPtr(l.data, l.data) || !l.data) return false;
    return ReadI32(l.data + 0xD8, l.hp) && ReadI32(l.data + 0xDC, l.maxHp) && ReadI32(l.data + 0xE4, l.fp) &&
           ReadI32(l.data + 0xE8, l.maxFp);
}

// FP above max FP is not rejected: an older build (or another tool) may have left it there, and the next write
// brings it back under DS3's max (casts-test5: FP 210 over max 72 stopped every write).
bool Plausible(const Live& l) {
    return l.maxHp > 0 && l.maxHp <= 10000 && l.hp >= 0 && l.hp <= l.maxHp && l.maxFp > 0 && l.maxFp <= 5000 && l.fp >= 0 &&
           l.fp <= 100000;
}

// What the FP loop last saw, for the self-test thread.
struct Status {
    bool player = false;
    uintptr_t pgd = 0;  // PlayerGameData
    int32_t hp = 0, fp = 0, maxFp = 0;
    uintptr_t block = 0;
    int candidates = 0;  // places that look like the block (more than one: not trusted until one changes)
    int32_t sel = -1;
    uint32_t spell = 0;
    int left = -1, max = -1;  // -1 = the selected spell is not managed
};
// One cast per press: FP drops closer than this to the previous one belong to the same cast (a held or multi-hit
// spell drains several times); a new press of any spell takes longer than this (cast animations).
constexpr ULONGLONG kCastGapMs = 500;
std::atomic<ULONGLONG> g_lastDrop{0};  // the FP loop's last drop, for the self-test (waits until a drain has stopped)
std::atomic<bool> g_refill{false};     // self-test: refill every spell's casts (as a rest) before the next spell

std::mutex g_statusMutex;
Status g_status;

template <class F> void Publish(F change) {
    std::lock_guard<std::mutex> lock(g_statusMutex);
    change(g_status);
}

Status Current() {
    std::lock_guard<std::mutex> lock(g_statusMutex);
    return g_status;
}

// ---------------------------------------------------------------------------------------------
// Self-test ([casts] self_test=1): once the world is loaded (WaitForWorld) and the block resolved, with the overlay panel
// closed, select every attuned spell in turn with the spell-switch key, cast it with real input
// and report casts left and FP before and after. Screenshots come from the overlay's Present
// hook, so they need the overlay thread ([overlay] enabled=1 or [minimap] enabled=1).

// The spells a test character is meant to carry (vanilla DS3 and DS2 ports).
const uint32_t kTestSpells[] = {1300000, 3500000, 2400000, 4007000, 8005000, 8026000, 8041000};

std::string IniText(const wchar_t* key, const char* fallback) {
    wchar_t buf[64];
    std::wstring wfallback(fallback, fallback + strlen(fallback));
    GetPrivateProfileStringW(L"casts", key, wfallback.c_str(), buf, 64, IniPath().c_str());
    return std::string(buf, buf + wcslen(buf));
}

// A key name: "lmb", "rmb" (mouse buttons), one letter or digit, or a virtual-key code (0x26).
// DS3's default keyboard layout: right-hand attack = left mouse button, left-hand attack/guard =
// right mouse button, switch spell = up arrow.
struct Press {
    WORD vk = 0;
    DWORD down = 0, up = 0;  // mouse button flags; 0 = a key
};

Press ParsePress(const std::string& text, WORD fallbackVk) {
    Press p;
    if (text == "lmb") { p.down = MOUSEEVENTF_LEFTDOWN; p.up = MOUSEEVENTF_LEFTUP; return p; }
    if (text == "rmb") { p.down = MOUSEEVENTF_RIGHTDOWN; p.up = MOUSEEVENTF_RIGHTUP; return p; }
    if (text.size() == 1 && isalnum(static_cast<unsigned char>(text[0]))) { p.vk = static_cast<WORD>(toupper(text[0])); return p; }
    unsigned long v = strtoul(text.c_str(), nullptr, 0);
    p.vk = v > 0 && v < 0xFF ? static_cast<WORD>(v) : fallbackVk;
    return p;
}

void Do(const Press& p) {
    if (p.down) {
        selftest::Mouse(0, 0, p.down);
        Sleep(120);
        selftest::Mouse(0, 0, p.up);
    } else {
        selftest::Tap(p.vk);
    }
}

// A press only while the game window is REALLY in front (one raise first if it isn't): SendInput goes to whatever
// window is, and the hooked GetForegroundWindow says "in front" during the boot when it is not (b2o, focusgate.h).
bool DoIf(HWND hwnd, const Press& p) {
    return selftest::PressIfInFront(hwnd, [&] { Do(p); });
}

}  // namespace

// One press (a D-pad button here; any XInput button for dscboot.ini [test] after_world, dllmain.cpp) through the fake
// pad the boot driver uses (hooked XInputGetState: pad 0 reads as connected while present). False when no XInput DLL
// could be hooked.
bool PadTap(WORD button) { return PadTapReads(button) >= 0; }

int PadTapReads(WORD button, std::string* why, bool keepPresent, unsigned holdMs) {
    std::string log;
    if (xinput::InstallHooks(log) == 0) {
        if (why) *why = log;
        return -1;
    }
    unsigned long reads0 = 0, fake0 = 0, reads1 = 0, fake1 = 0;
    xinput::ReadStats(reads0, fake0);
    embed::HoldFocusForBoot(true);
    xinput::SetPresent(true);
    xinput::SetFakeButtons(button);
    Sleep(holdMs);  // 160 = a tap; [test] HOLD_<button>~ms keeps it down (a raised shield, 2026-11-17)
    xinput::ReadStats(reads1, fake1);
    xinput::SetFakeButtons(0);
    Sleep(160);
    if (!keepPresent) xinput::SetPresent(false);
    embed::HoldFocusForBoot(false);
    return static_cast<int>(fake1 - fake0);
}

namespace {

// self_test_weapon_write=1: moves the active weapon slot of one hand to the next of its three (0 -> 1 -> 2 -> 0) by
// writing PlayerGameData's ChrAsm index, the way Select writes the selected spell. `what` gets "slot a -> b, holds
// yes/no" (read back after the swap time); the switch itself is confirmed only by the next cast's FP drop.
bool WriteWeaponSlot(bool right, std::string& what, int to = -1) {
    uintptr_t pgd = Current().pgd;
    int32_t cur = -1;
    if (!pgd || !ReadI32(pgd + (right ? kRightWepSlot : kLeftWepSlot), cur) || cur < 0 || cur > 2) {
        what = "weapon slot not readable (" + std::to_string(cur) + ")";
        return false;
    }
    int32_t want = to >= 0 ? to : (cur + 1) % 3, now = -1;
    if (want == cur) {
        what = "weapon slot already " + std::to_string(cur);
        return true;
    }
    if (!WriteI32(pgd + (right ? kRightWepSlot : kLeftWepSlot), want)) {
        what = "weapon slot write failed";
        return false;
    }
    Sleep(1500);
    bool read = ReadI32(Current().pgd + (right ? kRightWepSlot : kLeftWepSlot), now);
    char text[96];
    snprintf(text, sizeof(text), "weapon slot %d -> %d, holds %s", cur, want, read && now == want ? "yes" : "no");
    what = text;
    return true;
}

// Selects attunement slot `slot` in the live block. First by writing the selected record (the s32 after the 14
// records) and checking it holds for a second; if the game puts its own value back, by the spell-switch key (an
// extended key since casts-test6), then by the same key as a raw E0 scan code. The method used, or nullptr.
const char* Select(int slot, uintptr_t block, const Press& next, HWND hwnd) {
    if (Current().sel == slot) return "already selected";
    if (WriteI32(block + kSlots * 8, slot)) {
        bool held = false;
        for (int i = 0; i < 5; i++) {
            Sleep(250);
            held = SelectedAt(block) == slot && Current().sel == slot;
            if (!held) break;
        }
        if (held) return "writing the selected record";
    }
    for (int tries = 0; tries < kSlots && Current().sel != slot; tries++) {
        if (!DoIf(hwnd, next)) return nullptr;
        Sleep(700);
    }
    if (Current().sel == slot) return "the spell-switch key";
    if (!next.down && selftest::IsExtendedVk(next.vk)) {
        WORD scan = static_cast<WORD>(MapVirtualKeyW(next.vk, MAPVK_VK_TO_VSC));
        for (int tries = 0; tries < kSlots && Current().sel != slot; tries++) {
            if (!selftest::PressIfInFront(hwnd, [&] { selftest::TapScan(scan, true); })) return nullptr;
            Sleep(700);
        }
        if (Current().sel == slot) return "the spell-switch key as an E0 scan code";
    }
    return nullptr;
}

// The world is really there: DS3's loading flag is off (or unknown) and the player's HP has been readable
// and unchanged for kStableMs (FP is ours to move: casts-test5 never got 5 s of steady FP). casts-test4 (2026-11-03): the player check passes while
// DS3 still shows its loading card, and the old fixed 8 s start pressed cast on that card.
constexpr ULONGLONG kStableMs = 5000;

std::string WaitForWorld(GameState& gs) {
    while (!overlay::InWorld() && !Current().player && !ShuttingDown()) Sleep(500);
    ULONGLONG since = 0;
    int32_t hp = -1;
    Tri loading = Tri::Unknown;
    for (;;) {
        if (ShuttingDown()) return "the game is closing";
        gs.Resolve();
        loading = gs.Loading();
        Status s = Current();
        ULONGLONG now = GetTickCount64();
        bool ok = s.player && loading != Tri::Yes && s.hp == hp;
        hp = s.player ? s.hp : -1;
        if (!ok) since = now;
        else if (now - since >= kStableMs) break;
        Sleep(250);
    }
    char text[96];
    snprintf(text, sizeof(text), "world ready: loading flag %s, hp %d unchanged for %llu s",
             loading == Tri::No ? "off" : "unknown", hp, kStableMs / 1000);
    return text;
}

DWORD WINAPI SelfTest(LPVOID) {
    const bool shots = overlay::Enabled();
    GameState gs(GameId::Ds3);
    std::string ready = WaitForWorld(gs);
    if (ShuttingDown()) return 0;
    selftest::Session t("casts: self_test", L"casts-report.txt");
    t.Report("%s", ready.c_str());
    // DS3's keyboard layout: right-hand attack = left mouse button, left-hand = right mouse button, spell switch = Up
    // arrow, right-hand weapon switch = Right arrow (both extended keys under DirectInput, casts-test6).
    const Press castRight = ParsePress(IniText(L"self_test_cast", "lmb"), 0);
    const Press castLeft = ParsePress(IniText(L"self_test_cast_left", "rmb"), 0);
    const Press next = ParsePress(IniText(L"self_test_switch", "0x26"), VK_UP);
    const Press weapon = ParsePress(IniText(L"self_test_weapon", "0x27"), VK_RIGHT);
    const bool weaponWrite = IniInt(L"self_test_weapon_write", 0) != 0;  // experimental, off by default
    if (weaponWrite) t.Report("self_test_weapon_write on: the active weapon slot is written when no input switch works");
    // self_test_by_school=1 (batch runs): one try per spell by its school (the table's 5th column): sorcery = right hand (staff in
    // R1), miracle / pyromancy = left hand after writing the left slot to the Talisman / the Flame (their L slots: ini), then
    // one fallback with the other hand. Spells without a school get the full list above.
    const bool bySchool = IniInt(L"self_test_by_school", 0) != 0;
    const int leftTalisman = IniInt(L"self_test_left_talisman", 1), leftFlame = IniInt(L"self_test_left_flame", 0);
    // self_test_side_turn (mouse counts, 0 = off): turn the camera that far right 0.4 s after the press, shoot "side" at 0.6 s
    // (the projectile seen from the side; the character keeps casting where it faced), turn back right after the side shot.
    const int sideTurn = IniInt(L"self_test_side_turn", 0);
    // self_test_wait_after = ID:ms,ID:ms (empty = off): after the listed spell is cast, wait this long before the next one, so a
    // lingering effect has ended (batch2 2026-11-03: Whisper of Despair failed right after Profound Still's silence and Escape
    // Death right after Great Heal Excerpt; both cast on their own in b2e). There is no rest or SpEffect clear to call yet.
    std::map<uint32_t, int> waitAfter;
    {
        wchar_t buf[512] = {};
        GetPrivateProfileStringW(L"casts", L"self_test_wait_after", L"", buf, 512, IniPath().c_str());
        for (wchar_t* p = buf; *p;) {
            wchar_t* end = nullptr;
            unsigned long id = wcstoul(p, &end, 10);
            if (end == p || *end != L':') break;
            long ms = wcstol(end + 1, &end, 10);
            if (id > 0 && ms > 0) waitAfter[static_cast<uint32_t>(id)] = static_cast<int>(std::min(ms, 120000L));
            p = *end == L',' ? end + 1 : end;
        }
    }
    if (!waitAfter.empty()) t.Report("self_test_wait_after: %zu spell(s) wait before the next one", waitAfter.size());
    if (bySchool) t.Report("self_test_by_school on: sorcery right hand, miracle left slot %d, pyromancy left slot %d", leftTalisman, leftFlame);
    // One line per finished spell, written as it goes: after a crash the last line shows how far the run got.
    const std::wstring progress = selftest::Dir() + L"\\casts-progress.txt";
    DeleteFileW(progress.c_str());
    auto Progress = [&](const char* line) {
        if (FILE* f = _wfopen(progress.c_str(), L"ab")) { fprintf(f, "%s\r\n", line); fclose(f); }
    };
    if (!shots) t.Report("the overlay thread is off ([overlay] or [minimap] enabled=0): no screenshots");
    if (shots) overlay::ClosePanel();
    HWND hwnd = overlay::GameWindow();
    if (!hwnd)
        EnumWindows(
            [](HWND w, LPARAM out) -> BOOL {
                DWORD pid = 0;
                GetWindowThreadProcessId(w, &pid);
                if (pid != GetCurrentProcessId() || !IsWindowVisible(w) || embed::OwnedHere(w)) return TRUE;
                *reinterpret_cast<HWND*>(out) = w;
                return FALSE;
            },
            reinterpret_cast<LPARAM>(&hwnd));
    bool focused = hwnd && selftest::Foreground(hwnd);
    t.Report("start (game window %p, foreground %s)", hwnd, focused ? "yes" : "no");
    int known = 0;
    for (uint32_t id : kTestSpells) known += g_table.count(id) ? 1 : 0;
    t.Report("test spells in the casts table: %d/%zu", known, sizeof(kTestSpells) / sizeof(kTestSpells[0]));

    // The block must be resolved first (60 s). With two or more look-alikes the FP loop trusts the
    // one whose selected record changes: press spell switch (game in front only) to make it change.
    // An empty attunement can't be located (FindCandidates needs a table spell), so nothing is tested.
    ULONGLONG waitFrom = GetTickCount64();
    bool pressed = false;
    int seen = 0;
    while (!Current().block && GetTickCount64() - waitFrom < 60000) {
        Status s = Current();
        if (s.candidates > 1 && seen != s.candidates) {
            t.Report("%d places look like the attunement block: waiting for one to change its selected record", s.candidates);
            seen = s.candidates;
        }
        if (s.candidates > 1 && focused && !pressed && GetTickCount64() - waitFrom > 2000) {
            DoIf(hwnd, next);
            pressed = true;
            t.Report("pressed spell switch once to tell the live block from the stale one");
        }
        Sleep(250);
    }
    Status st = Current();
    if (!st.block) {
        t.Report("summary: NOTHING TESTED: block not resolved (%d candidate(s) after 60 s)", st.candidates);
        t.Finish();
        return 0;
    }
    std::vector<int> slots;
    for (int k = 0; k < kSlots; k++) {
        uint32_t id = 0;
        if (SafeRead(reinterpret_cast<void*>(st.block + 8 * k), &id, 4) && g_table.count(id)) slots.push_back(k);
    }
    t.Report("attunement block found: %zu attuned spells in the table", slots.size());
    if (!focused) {  // SendInput goes to whatever window is in front
        t.Report("summary: the game is not in the foreground, no inputs sent -> NOTHING TESTED");
        t.Finish();
        return 0;
    }

    int tested = 0, spent = 0;
    for (int slot : slots) {
        if (bySchool) {
            // batch runs: let a held or multi-hit spell finish draining (no FP drop for 1 s, at most 6 s), then refill every
            // spell's casts so each spell starts full (b05 2026-11-03: Dance of Fire drained Fire Snake's FP to 0)
            for (ULONGLONG w0 = GetTickCount64(); GetTickCount64() - g_lastDrop.load() < 1000 && GetTickCount64() - w0 < 6000;) Sleep(100);
            g_refill = true;
            Sleep(300);
        }
        const char* how = Select(slot, st.block, next, hwnd);
        Sleep(500);
        Status before = Current();
        if (!how || before.sel != slot) {
            t.Report("slot %d: could not select it (selected slot stays %d)", slot, before.sel);
            continue;
        }
        auto it = g_table.find(before.spell);
        const char* name = it != g_table.end() ? it->second.name.c_str() : "not in the table";
        t.Report("slot %d spell %u (%s): selected by %s", slot, before.spell, name, how);
        char shot[64];
        snprintf(shot, sizeof(shot), "casts-%u-before", before.spell);
        if (shots) t.TakeShot(shot);
        // Which hand holds the right catalyst is not read from memory (no verified offset): try the right hand,
        // then switch the right-hand weapon (Sorcerer's Staff / Pyromancy Flame / Talisman) up to twice, then the left.
        // Weapon switch (casts-test7: the keyboard Right arrow never reached DS3): first the fake pad's D-pad Right, the
        // boot driver's XInput path; then the keyboard Right arrow as a fallback. Confirmed only by the next cast.
        // fx-test1 (casts-test8): neither switch reached DS3; with self_test_weapon_write=1 the left hand's slot is then
        // written twice (L1 -> L2 -> L3) and last the right hand's (it may land on an empty slot: bare fists).
        enum Switch { None, Pad, Key, WriteLeft, WriteRight, SetLeft };
        struct Step { const char* what; const Press* press; Switch sw; int to = -1; };
        const int school = it != g_table.end() ? it->second.school : -1;
        std::vector<Step> steps;
        if (bySchool && school == 0) steps = {{"right hand (sorcery, staff)", &castRight, None}, {"left hand (fallback)", &castLeft, None}};
        else if (bySchool && (school == 1 || school == 2))
            steps = {{school == 1 ? "left hand after setting the left slot to the Talisman" : "left hand after setting the left slot to the Flame", &castLeft,
                      SetLeft, school == 1 ? leftTalisman : leftFlame},
                     {"right hand (fallback)", &castRight, None}};
        else steps = {{"right hand", &castRight, None}, {"right hand after a pad weapon switch", &castRight, Pad},
                                   {"right hand after a second pad weapon switch", &castRight, Pad},
                                   {"right hand after a key weapon switch", &castRight, Key},
                                   {"right hand after a second key weapon switch", &castRight, Key}, {"left hand", &castLeft, None}};
        if (weaponWrite && steps.size() > 2)
            steps.insert(steps.end(), {{"left hand after writing the left weapon slot", &castLeft, WriteLeft},
                                       {"left hand after writing the left weapon slot again", &castLeft, WriteLeft},
                                       {"right hand after writing the right weapon slot", &castRight, WriteRight},
                                       {"right hand after writing the right weapon slot again", &castRight, WriteRight}});
        bool used = false;
        Status start = before, after = before;
        for (const Step& s : steps) {
            if (s.sw == WriteLeft || s.sw == WriteRight || s.sw == SetLeft) {
                std::string what;
                bool ok = WriteWeaponSlot(s.sw == WriteRight, what, s.to);
                t.Report("slot %d: %s %s", slot, s.sw == WriteRight ? "right" : "left", what.c_str());
                if (!ok) continue;
            } else if (s.sw == Pad) {
                // batch2 fakes 2026-11-03: a lost foreground read as "XInput not hooked"; it is reported apart now
                if (!selftest::RealInFront(hwnd)) {
                    t.Report("slot %d: the game window is not in front; stopped (nothing pressed)", slot);
                    break;
                }
                if (!PadTap(XINPUT_GAMEPAD_DPAD_RIGHT)) {
                    t.Report("slot %d: no fake pad (XInput not hooked); skipping the pad switch", slot);
                    continue;
                }
                Sleep(1500);  // the weapon swap animation
            } else if (s.sw == Key) {
                if (!DoIf(hwnd, weapon)) { t.Report("slot %d: the game window is not in front; stopped (nothing pressed)", slot); break; }
                Sleep(1500);
            }
            Status b = Current();
            if (!DoIf(hwnd, *s.press)) { t.Report("slot %d: the game window is not in front; stopped (nothing pressed)", slot); break; }
            ULONGLONG pressedAt = GetTickCount64();
            // fx-test1: at 0.7 s the bullet had not left the staff yet; "early" at 0.4 s, "fly" at 1.0 s
            auto shotAt = [&](const char* tag, ULONGLONG ms) {
                ULONGLONG since = GetTickCount64() - pressedAt;
                if (since < ms) Sleep(static_cast<DWORD>(ms - since));
                snprintf(shot, sizeof(shot), "casts-%u-%s", before.spell, tag);
                if (shots) t.TakeShot(shot);
            };
            shotAt("early", 400);
            // the camera turns are input too: only into the game, really in front (focusgate.h)
            bool turned = sideTurn != 0 && selftest::PressIfInFront(hwnd, [&] { selftest::Mouse(sideTurn, 0); });
            shotAt("side", 600);
            // turn back at once: the 1.0 s shot frames the character again (b2j / b2k 2026-11-03: with the camera still turned,
            // the hand effects of slow casts, at about 1 s, were cut off at the frame's edge)
            if (turned) selftest::PressIfInFront(hwnd, [&] { selftest::Mouse(-sideTurn, 0); });
            shotAt("fly", 1000);
            ULONGLONG since = GetTickCount64() - pressedAt;
            if (since < 2000) Sleep(static_cast<DWORD>(2000 - since));
            snprintf(shot, sizeof(shot), "casts-%u-mid", before.spell);
            if (shots) t.TakeShot(shot);
            Sleep(1500);  // the cast's FP drop is counted on the next frames
            after = Current();
            used = b.left >= 0 && after.left >= 0 ? after.left < b.left : after.fp < b.fp;
            t.Report("slot %d: %s -> %s (casts %d -> %d, FP %d -> %d)", slot, s.what, used ? "cast" : "no cast", b.left, after.left, b.fp, after.fp);
            if (used) break;
        }
        t.Report("slot %d spell %u (%s): casts %d -> %d of %d, FP %d -> %d (max %d) -> %s", slot, start.spell, name, start.left, after.left,
                 start.max, start.fp, after.fp, after.maxFp, used ? "CAST" : "NO CAST");
        char line[256];
        snprintf(line, sizeof(line), "slot %d | %u | %s | school %d | %s | casts %d -> %d of %d | FP %d -> %d (max %d)", slot, start.spell, name, school,
                 used ? "CAST" : "NO CAST", start.left, after.left, start.max, start.fp, after.fp, after.maxFp);
        Progress(line);
        tested++;
        if (used) spent++;
        if (auto w = waitAfter.find(start.spell); w != waitAfter.end() && used) {
            t.Report("slot %d: waiting %d ms for %s's effect to end (self_test_wait_after)", slot, w->second, name);
            Sleep(static_cast<DWORD>(w->second));
        }
    }
    t.Report("summary: %d slots tested, %d cast and counted%s", tested, spent,
             tested && spent == tested ? " -> PASS" : tested ? " -> CHECK" : " -> NOTHING TESTED");
    t.Finish();
    return 0;
}

}  // namespace

double AttunementFactor(int atn) {
    // ×0.6 at ATN 10, ×1.0 at 30, ×1.25 at 50, ×1.5 at 99 (the DS2 tier factors, per point).
    static const int x[] = {10, 30, 50, 99};
    static const double y[] = {0.6, 1.0, 1.25, 1.5};
    if (atn <= x[0]) return y[0];
    for (int i = 1; i < 4; i++)
        if (atn <= x[i]) return y[i - 1] + (y[i] - y[i - 1]) * (atn - x[i - 1]) / double(x[i] - x[i - 1]);
    return y[3];
}

int MaxCasts(int standardCasts, int atn) {
    int n = static_cast<int>(std::lround(standardCasts * AttunementFactor(atn)));
    return n < 1 ? 1 : n > 99 ? 99 : n;
}

bool Enabled() { return IniInt(L"enabled", 0) != 0; }

DWORD WINAPI Run(LPVOID) {
    if (!LoadTable()) {
        Log("casts: no dscboot-casts.tsv next to the DLL (GearPort ds3-casts writes it); FP stays DS3's");
        return 0;
    }
    Log("casts: %zu spells in the table", g_table.size());
    const bool dryRun = IniInt(L"dry_run", 0) != 0;      // log only, never write
    const bool logCasts = IniInt(L"log_casts", 0) != 0;  // a log line per cast, not only when a spell runs out
    uintptr_t worldChrMan = 0, gameDataMan = 0;
    for (int tries = 0; tries < 600 && !(worldChrMan && gameDataMan) && !ShuttingDown(); tries++) {
        if (!worldChrMan)
            worldChrMan = FindStatic("48 8b 0d ? ? ? ? 45 33 c0 48 8d 55 e7 e8 ? ? ? ? 0f 2f 73 70 72 0d f3 ? ? ? ? ? ? ? ? 0f 11 43 70", 3, 7);
        if (!gameDataMan) gameDataMan = FindStatic("48 8b 05 ? ? ? ? 48 85 c0 ? ? 48 8b 40 ? c3", 3, 7);
        if (!(worldChrMan && gameDataMan)) Sleep(1000);
    }
    if (!worldChrMan || !gameDataMan) {
        Log("casts: WorldChrMan=%p GameDataMan=%p not found; FP stays DS3's", (void*)worldChrMan, (void*)gameDataMan);
        return 0;
    }
    Log("casts: WorldChrMan=%p GameDataMan=%p", (void*)worldChrMan, (void*)gameDataMan);
    if (IniInt(L"self_test", 0) != 0) {
        HANDLE t = CreateThread(nullptr, 0, SelfTest, nullptr, 0, nullptr);
        if (t) CloseHandle(t);
        Log("casts: self_test on: it starts once the world is loaded (loading flag off, HP unchanged for 5 s)");
    }

    std::map<uint32_t, int> left;   // casts left per spell id
    std::map<uint32_t, int> maxOf;  // max casts per spell id at the current ATN
    uintptr_t block = 0, blockPgd = 0;
    ULONGLONG lastFind = 0, lastBad = 0;
    uint32_t lastSpell = 0;
    int32_t written = -1;   // FP we last wrote, -1 = none (next frame only writes)
    ULONGLONG lastDrop = 0;  // the last FP drop (one cast per press: see kCastGapMs)
    int32_t lastMax = -1;   // max FP DS3 showed last frame
    bool loggedReady = false, lost = false, loggedPlayer = false, loggedTooDear = false;
    ULONGLONG lastNoBlock = 0, lastNoSpell = 0, lastAmbiguousLog = 0;
    std::string lastAmbiguous;
    Ambiguity amb;


    for (;;) {
        Sleep(4);
        if (ShuttingDown()) return 0;  // the player data is freed as the game closes
        Live l;
        uintptr_t pgd = 0;
        if (!ReadLive(worldChrMan, l) || !FollowChain(gameDataMan, {0x10}, pgd) || !ReadPtr(pgd, pgd) || !pgd) {
            Publish([](Status& st) { st.player = false; });
            if (written >= 0) lost = true;  // no player (death, loading, title): nothing to count
            written = -1;
            continue;
        }
        if (!Plausible(l)) {
            if (GetTickCount64() - lastBad > 30000) Log("casts: player data does not validate (hp %d/%d fp %d/%d); not writing", l.hp, l.maxHp, l.fp, l.maxFp);
            lastBad = GetTickCount64();
            written = -1;
            continue;
        }
        Publish([&](Status& st) {
            st.player = true;
            st.pgd = pgd;
            st.hp = l.hp;
            st.fp = l.fp;
            st.maxFp = l.maxFp;
        });
        int32_t atn = 0;
        if (!ReadI32(pgd + 0x48, atn) || atn < 1 || atn > 99) { written = -1; continue; }
        if (!loggedPlayer) {
            Log("casts: player hp %d/%d fp %d/%d atn %d", l.hp, l.maxHp, l.fp, l.maxFp, atn);
            loggedPlayer = true;
        }

        ULONGLONG now = GetTickCount64();
        // Several look-alikes: adopt the one whose selected record changed while the others kept theirs.
        if (!block && amb.cands.size() > 1 && pgd == blockPgd) {
            int i = amb.Changed();
            if (i >= 0) {
                block = amb.cands[i].at;
                std::string stale;
                for (size_t j = 0; j < amb.cands.size(); j++)
                    if (static_cast<int>(j) != i) stale += (stale.empty() ? "" : ", ") + Describe(amb.cands[j]);
                Log("casts: attunement block at %s (its selected record changed to %d; unchanged: %s)", Describe(amb.cands[i]).c_str(),
                    amb.sel[i], stale.c_str());
                Publish([&](Status& st) { st.block = block; });
                written = -1;
            }
        }
        if (pgd != blockPgd || (!block && now - lastFind > 2000)) {
            auto cands = FindCandidates(pgd);
            if (pgd != blockPgd || !amb.Same(cands)) amb.Reset(cands);
            block = cands.size() == 1 ? cands[0].at : 0;
            blockPgd = pgd;
            lastFind = now;
            Publish([&](Status& st) {
                st.block = block;
                st.candidates = static_cast<int>(cands.size());
            });
            if (block) Log("casts: attunement block at %s", Describe(cands[0]).c_str());
            else if (cands.size() > 1) {
                std::string where;
                for (auto& c : cands) where += (where.empty() ? "" : ", ") + Describe(c) + " sel " + std::to_string(SelectedAt(c.at));
                if (where != lastAmbiguous || now - lastAmbiguousLog > 60000) {
                    Log("casts: %zu places look like the attunement block (%s); not trusting any until one's selected record changes",
                        cands.size(), where.c_str());
                    lastAmbiguous = where;
                    lastAmbiguousLog = now;
                }
            } else if (now - lastNoBlock > 60000) {
                Log("casts: no attunement block yet (no spell attuned?)");
                lastNoBlock = now;
            }
            written = -1;
            if (!block) continue;
        }
        if (!block) continue;

        int32_t sel = -1;
        uint32_t spell = 0;
        if (!ReadI32(block + kSlots * 8, sel) || sel < 0 || sel >= kSlots ||
            !SafeRead(reinterpret_cast<void*>(block + 8 * sel), &spell, 4)) {
            written = -1;
            continue;
        }
        // sel, spell and its casts are published together (below), never apart: the self-test read a half-published
        // status (casts -1, fake "inputs" under 89fe829) when -1 went out first and the casts a moment later.
        auto it = g_table.find(spell);
        if (it == g_table.end()) {  // empty slot or a block that moved: look again
            Publish([&](Status& st) {
                st.sel = sel;
                st.spell = spell;
                st.left = st.max = -1;
            });
            if (spell != 0 && spell != 0xFFFFFFFF) block = 0;
            if (now - lastNoSpell > 60000) {
                Log("casts: selected slot %d holds %08x, not in the table; FP stays DS3's", sel, spell);
                lastNoSpell = now;
            }
            written = -1;
            continue;
        }
        const Spell& s = it->second;

        // max casts follow ATN; a spell gains the casts its max gained
        for (int k = 0; k < kSlots; k++) {
            uint32_t id = 0;
            if (!SafeRead(reinterpret_cast<void*>(block + 8 * k), &id, 4) || !g_table.count(id)) continue;
            int m = MaxCasts(g_table[id].casts, atn);
            auto prev = maxOf.find(id);
            if (prev == maxOf.end()) left[id] = m;
            else if (m != prev->second) left[id] = std::max(0, std::min(m, left[id] + m - prev->second));
            maxOf[id] = m;
        }

        if (g_refill.exchange(false)) {
            for (auto& e : left) e.second = maxOf[e.first];
            written = -1;
            if (logCasts) Log("casts: self_test refill, every spell refilled");
        }

        // count what happened since our last write. A frame where DS3 changed max FP itself (level up,
        // a ring, a SpEffect) is not counted: FP may have been clamped to the new max.
        bool maxChanged = lastMax >= 0 && l.maxFp != lastMax;
        lastMax = l.maxFp;
        if (written >= 0 && spell == lastSpell) {
            if (l.fp > written && l.fp == l.maxFp && l.hp == l.maxHp) {
                for (auto& e : left) e.second = maxOf[e.first];  // rest
                lastDrop = 0;  // a new life for the casts: the next drop is a new cast (fake: Soul Arrow 0.44 s after a respawn)
                Log("casts: rest, every spell refilled");
            } else if (l.fp < written && !maxChanged) {
                // One cast per press (batch test 2026-11-03: Fire Tempest counted 13, Chaos Fire Whip 20, Dance of Fire all
                // 6 from one press): FP drops closer than kCastGapMs to the previous drop are the same cast still draining,
                // whatever spell is selected now (a held drain went on after the switch to the next spell).
                if (now - lastDrop >= kCastGapMs) {
                    left[spell] = std::max(0, left[spell] - 1);
                    if (left[spell] == 0 || logCasts) Log("casts: %s used 1, %d/%d left", s.name.c_str(), left[spell], maxOf[spell]);
                }
                lastDrop = now;
                g_lastDrop = now;
            }
        } else if (lost && l.fp == l.maxFp && l.hp == l.maxHp) {
            for (auto& e : left) e.second = maxOf[e.first];  // back after a death or a warp: respawns refill
            lastDrop = 0;
            Log("casts: player back with full HP and FP, every spell refilled");
        }
        lost = false;

        // write (display only, casts-test5): max FP stays DS3's own (it puts back any max we write); FP shows
        // the selected spell's casts left as a share of it, one below max (so a rest is seen), at least one
        // cast's cost while a cast is left (the game needs FP >= cost to cast), and never above max.
        int want = maxOf[spell] > 0 ? static_cast<int>(std::lround(double(l.maxFp) * left[spell] / maxOf[spell])) : 0;
        if (left[spell] > 0) want = std::max(want, s.fpCost);
        if (want >= l.maxFp) want = l.maxFp - 1;
        if (want < 0) want = 0;
        if (left[spell] > 0 && want < s.fpCost && !loggedTooDear) {
            Log("casts: %s costs %d FP, more than DS3's max FP %d allows; it can't be cast at this ATN", s.name.c_str(), s.fpCost, l.maxFp);
            loggedTooDear = true;
        }
        if (!dryRun && l.fp != want) WriteI32(l.data + 0xE4, want);
        written = dryRun ? l.fp : want;
        lastSpell = spell;
        Publish([&](Status& st) {
            st.sel = sel;
            st.spell = spell;
            st.left = left[spell];
            st.max = maxOf[spell];
        });
        if (!loggedReady) {
            Log("casts: managing FP (atn %d, %s %d/%d)%s", atn, s.name.c_str(), left[spell], maxOf[spell], dryRun ? " [dry run]" : "");
            loggedReady = true;
        }
    }
}

}  // namespace casts
}  // namespace autoboot
