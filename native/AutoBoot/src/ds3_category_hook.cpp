#include "ds3_category_hook.h"

#include <windows.h>

#include <algorithm>
#include <atomic>
#include <cstdlib>
#include <sstream>

#include "MinHook.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace ds3_category_hook {

std::vector<Mapping> ParseMap(const std::string& s) {
    std::vector<Mapping> out;
    std::stringstream ss(s);
    std::string item;
    while (std::getline(ss, item, ',')) {
        size_t c = item.find(':');
        if (c == std::string::npos) continue;
        int fam = std::atoi(item.substr(0, c).c_str()), cat = std::atoi(item.substr(c + 1).c_str());
        if (fam <= 0 || cat <= 0 || cat > 999 || fam % 10000 != 0) continue;
        out.push_back({fam, cat});
    }
    return out;
}

const std::vector<int>& LocalsOf(int category) {
    // The entries of install-prep18's a298 (Skull Lantern, DS1 a121) and a299 / a317 (the two greatbows' DS2 shot), from
    // GearPort ds3-category-trim --cats 298-317 on install-prep18\ds3-build.
    static const std::vector<int> k298 = {30000, 30010, 30020, 30320, 30321, 30330, 30340, 30341, 30500, 30600, 30900, 30920,
                                          32000, 32030, 32060, 34000, 34010, 34020, 34320, 34321, 34340, 34341, 34500, 34600,
                                          34900, 34920};
    static const std::vector<int> kBow = {34000, 35500, 35510, 35520, 38100, 38110, 38120, 38130, 38131, 38140, 38150};
    static const std::vector<int> kNone;
    if (category == 298) return k298;
    if (category == 299 || category == 317) return kBow;
    return kNone;
}

int Pick(const std::vector<Mapping>& map, int weaponId, int requestedId, int gameResult) {
    if (weaponId <= 0 || requestedId < 0) return gameResult;
    int fam = weaponId / 10000 * 10000;
    for (const auto& m : map) {
        if (m.family != fam) continue;
        int local = requestedId % 1000000;
        const auto& l = LocalsOf(m.category);
        if (std::find(l.begin(), l.end(), local) == l.end()) return gameResult;
        return m.category * 1000000 + local;
    }
    return gameResult;
}

namespace {

using ResolveFn = int (*)(void* chr, int hand, int requestedId);
using WeaponFn = int (*)(void* chr, int h);
using HasAnimFn = bool (*)(void* table, int id);
using CallbackFn = int (*)(void* self, int type, int animId);  // 0x1409A1F30: category * 1e6 for a CMSG offsetType
using SelectFn = uint8_t (*)(void* cmsg, void* ctx);           // 0x140F17190: the CMSG's child index

ResolveFn g_original = nullptr;
CallbackFn g_callbackOriginal = nullptr;
SelectFn g_selectOriginal = nullptr;
HasAnimFn g_hasAnim = nullptr;
std::vector<Mapping> g_map;
std::atomic<int> g_logged{0};
std::atomic<int> g_debugLines{0};
std::atomic<void*> g_armedChr{nullptr};   // debug: the character last seen holding a mapped weapon
int g_probeIdle = 0;                      // [ds3_category_hook] probe_idle = N: up to N selector picks that hold a3xx children
std::atomic<int> g_idleLines{0};
int g_debug = 0;                          // [ds3_category_hook] debug = N: up to 3N debug lines in all
constexpr int kOverrideLines = 60;

bool Debug() { return g_debug > 0 && g_debugLines.fetch_add(1) < g_debug * 3; }

// ResolveAnim's own hand -> vtable argument: 1 right -> -1, 0 left -> -2, -1 current grip (style 2 = left two-handed).
bool WeaponArg(void* chr, int hand, int& h, int32_t& style) {
    uintptr_t grip = 0;
    style = -99;
    if (!ReadPtr(reinterpret_cast<uintptr_t>(chr) + 0x120, grip) || !grip) return false;
    ReadI32(grip, style);
    if (hand == 1) h = -1;
    else if (hand == 0) h = -2;
    else if (hand == -1) h = style == 2 ? -2 : -1;
    else return false;
    return true;
}

int WeaponOf(void* chr, int h) {
    uintptr_t vt = 0, fn = 0;
    if (!ReadPtr(reinterpret_cast<uintptr_t>(chr), vt) || !ReadPtr(vt + 0x300, fn) || !fn) return -1;
    return reinterpret_cast<WeaponFn>(fn)(chr, h);
}

bool Mapped(int wid) {
    int fam = wid / 10000 * 10000;
    for (const auto& m : g_map)
        if (m.family == fam) return true;
    return false;
}

int HasAnim(void* chr, int id) {
    uintptr_t t = 0, table = 0;
    if (!g_hasAnim || id < 0 || !ReadPtr(reinterpret_cast<uintptr_t>(chr) + 0x50, t) || !t || !ReadPtr(t + 0x10, table) || !table)
        return -1;
    return g_hasAnim(reinterpret_cast<void*>(table), id) ? 1 : 0;
}

// Runs on the game's behaviour thread for every weapon animation pick: no allocation, a few log lines only.
int Detour(void* chr, int hand, int requestedId) {
    int r = g_original(chr, hand, requestedId);
    int h = 0;
    int32_t style = 0;
    if (!chr || !WeaponArg(chr, hand, h, style)) return r;
    int wid = WeaponOf(chr, h);
    int pick = Pick(g_map, wid, requestedId, r);
    if (g_debug > 0) {
        int wr = WeaponOf(chr, -1), wl = WeaponOf(chr, -2);
        if (Mapped(wr) || Mapped(wl)) {
            g_armedChr = chr;
            if (Debug())
                Log("ds3_category_hook: dbg ResolveAnim chr %p hand %d style %d -> arg %d weapon %d (right %d left %d) "
                    "requested %d game %d (table %d) -> %d (table %d)", chr, hand, style, h, wid, wr, wl, requestedId, r,
                    HasAnim(chr, r), pick, HasAnim(chr, pick));
        }
    }
    if (pick != r && g_logged.fetch_add(1) < kOverrideLines)
        Log("ds3_category_hook: weapon %d hand %d requested %d: game %d -> %d (game's table has it: %d)", wid, hand,
            requestedId, r, pick, HasAnim(chr, pick));
    return pick;
}

// Debug probe: the per-character offsetType -> category step (0x1409A1F30, reached from the CMSG callback 0x1409A2100 and
// from 0x140D91AF7), for the armed character ([self+8] = the character ResolveAnim gets).
int CallbackDetour(void* self, int type, int animId) {
    int r = g_callbackOriginal(self, type, animId);
    // probe_idle: the idle-category step (offsetType 11 = idle category + 300) for any character, deduplicated per
    // (character, animId, result): stock DS3 should give 300000000-316000000 offsets where the a3xx clips exist
    if (g_probeIdle > 0 && type == 11) {
        static void* lastSelf[64];
        static int lastAnim[64], lastR[64], nSeen = 0;
        bool seen = false;
        for (int i = 0; i < nSeen && !seen; ++i) seen = lastSelf[i] == self && lastAnim[i] == animId && lastR[i] == r;
        if (!seen && nSeen < 64) {
            lastSelf[nSeen] = self; lastAnim[nSeen] = animId; lastR[nSeen] = r; ++nSeen;
            uintptr_t chr = 0;
            ReadPtr(reinterpret_cast<uintptr_t>(self) + 8, chr);
            if (g_idleLines.fetch_add(1) < g_probeIdle)
                Log("ds3_category_hook: idle step chr %p offsetType 11 animId %d -> category offset %d", reinterpret_cast<void*>(chr),
                    animId, r);
        }
    }
    void* armed = g_armedChr.load();
    uintptr_t chr = 0;
    if (armed && self && ReadPtr(reinterpret_cast<uintptr_t>(self) + 8, chr) && reinterpret_cast<void*>(chr) == armed && type != 11 && Debug())
        Log("ds3_category_hook: dbg category step offsetType %d animId %d -> category offset %d", type, animId, r);
    return r;
}

// Debug probe: which child a weapon CMSG picked, and for every child named a29x / a31x (the ported 290-319 categories) its
// runtime fields: animationInternalId (int16 +0xBC), mode (+0xBE) and the animation binding (+0xD0). DS3's
// hkbClipGenerator::isValid (vtable +0x68, 0x141076EB0) fails when +0xD0 == 0 and +0xBC == -1, and the CMSG then skips the
// child (0x140F172AC): the "first child" fallback.
void IdleProbe(void* cmsg, uint8_t idx);

uint8_t SelectDetour(void* cmsg, void* ctx) {
    uint8_t idx = g_selectOriginal(cmsg, ctx);
    if (g_probeIdle > 0 && cmsg) IdleProbe(cmsg, idx);
    if (!g_armedChr.load() || !cmsg) return idx;
    int32_t type = 0, anim = 0, n = 0;
    uintptr_t c = reinterpret_cast<uintptr_t>(cmsg), nameP = 0, gens = 0, gen = 0, genName = 0;
    if (!ReadI32(c + 0x98, type) || (type != 13 && type != 14 && type != 16)) return idx;
    ReadI32(c + 0x9C, anim);
    ReadI32(c + 0x90, n);
    char name[48] = {}, child[48] = {};
    if (ReadPtr(c + 0x38, nameP) && nameP) SafeRead(reinterpret_cast<void*>(nameP & ~uintptr_t(1)), name, sizeof name - 1);
    bool haveGens = ReadPtr(c + 0x88, gens) && gens;
    if (idx != 0xFF && haveGens && ReadPtr(gens + 8 * static_cast<intptr_t>(static_cast<int8_t>(idx)), gen) && gen &&
        ReadPtr(gen + 0x38, genName) && genName)
        SafeRead(reinterpret_cast<void*>(genName & ~uintptr_t(1)), child, sizeof child - 1);
    name[sizeof name - 1] = child[sizeof child - 1] = 0;
    if (!Debug()) return idx;
    Log("ds3_category_hook: dbg CMSG %s offsetType %d animId %d -> child %d of %d: %s", name, type, anim, idx, n, child);
    if (!haveGens || n <= 0 || n > 255) return idx;
    int shown = 0;
    for (int i = 0; i < n && shown < 8; ++i) {
        uintptr_t g = 0, gn = 0, bind = 0;
        char cn[48] = {};
        if (!ReadPtr(gens + 8 * i, g) || !g || !ReadPtr(g + 0x38, gn) || !gn) continue;
        SafeRead(reinterpret_cast<void*>(gn & ~uintptr_t(1)), cn, sizeof cn - 1);
        if (!(cn[0] == 'a' && cn[1] == '2' && cn[2] == '9') && !(cn[0] == 'a' && cn[1] == '3' && cn[2] == '1')) continue;
        int16_t internalId = 0;
        uint8_t mode = 0;
        SafeRead(reinterpret_cast<void*>(g + 0xBC), &internalId, 2);
        SafeRead(reinterpret_cast<void*>(g + 0xBE), &mode, 1);
        ReadPtr(g + 0xD0, bind);
        Log("ds3_category_hook: dbg   child %d %s @%p internalId %d mode %d binding %p", i, cn, reinterpret_cast<void*>(g),
            internalId, mode, reinterpret_cast<void*>(bind));
        ++shown;
    }
    return idx;
}

// probe_idle (2026-12-03, vanilla-regression check): any selector pick (any offsetType, any character) whose children include
// vanilla a300 / a302 / a303 / a310 / a312-a316 clips: the pick and, for each a3xx child, its runtime internalId and binding.
// internalId -1 with binding 0 = DS3 never bound that vanilla clip (past the per-character TAE-entry limit).
void IdleProbe(void* cmsg, uint8_t idx) {
    uintptr_t c = reinterpret_cast<uintptr_t>(cmsg), gens = 0, nameP = 0;
    int32_t type = 0, anim = 0, n = 0;
    if (!ReadI32(c + 0x90, n) || n <= 0 || n > 255 || !ReadPtr(c + 0x88, gens) || !gens) return;
    int hits[16], k = 0;
    for (int i = 0; i < n && k < 16; ++i) {
        uintptr_t g = 0, gn = 0;
        char cn[8] = {};
        if (!ReadPtr(gens + 8 * i, g) || !g || !ReadPtr(g + 0x38, gn) || !gn) continue;
        SafeRead(reinterpret_cast<void*>(gn & ~uintptr_t(1)), cn, 4);
        if (cn[0] == 'a' && cn[1] == '3' && (cn[2] == '0' || cn[2] == '1')) hits[k++] = i;
    }
    if (k == 0 || g_idleLines.fetch_add(1) >= g_probeIdle) return;
    ReadI32(c + 0x98, type);
    ReadI32(c + 0x9C, anim);
    char name[48] = {}, chosen[48] = {};
    if (ReadPtr(c + 0x38, nameP) && nameP) SafeRead(reinterpret_cast<void*>(nameP & ~uintptr_t(1)), name, sizeof name - 1);
    uintptr_t g = 0, gn = 0;
    if (idx != 0xFF && ReadPtr(gens + 8 * static_cast<intptr_t>(static_cast<int8_t>(idx)), g) && g && ReadPtr(g + 0x38, gn) && gn)
        SafeRead(reinterpret_cast<void*>(gn & ~uintptr_t(1)), chosen, sizeof chosen - 1);
    Log("ds3_category_hook: idle CMSG %s offsetType %d animId %d -> child %d of %d: %s", name, type, anim, idx, n, chosen);
    for (int j = 0; j < k; ++j) {
        uintptr_t ch = 0, chn = 0, bind = 0;
        char cn[48] = {};
        int16_t internalId = 0;
        if (!ReadPtr(gens + 8 * hits[j], ch) || !ch || !ReadPtr(ch + 0x38, chn)) continue;
        SafeRead(reinterpret_cast<void*>(chn & ~uintptr_t(1)), cn, sizeof cn - 1);
        SafeRead(reinterpret_cast<void*>(ch + 0xBC), &internalId, 2);
        ReadPtr(ch + 0xD0, bind);
        Log("ds3_category_hook: idle   child %d %s internalId %d binding %p", hits[j], cn, internalId, reinterpret_cast<void*>(bind));
    }
}

// dump_bundles (2026-12-03): at the behaviour link step (0x14114CCB0, rcx = the object whose animation bundles give every clip
// generator its animationInternalId), once per object: the bundles (name, size, running base) and the position of every
// name that starts with a29 / a30 / a31 (ported 290-299 and vanilla a300-a316, our 317), so a missing a298_034000 shows.
using LinkFn = uintptr_t (*)(void* holder, void* graph, void* out);
LinkFn g_linkOriginal = nullptr;
int g_dumpBundles = 0;
std::atomic<int> g_bundleLines{0};
void* g_dumped[8];
std::atomic<int> g_nDumped{0};

uintptr_t LinkDetour(void* holder, void* graph, void* out) {
    if (holder && g_dumpBundles > 0) {
        bool seen = false;
        int nd = g_nDumped.load();
        for (int i = 0; i < nd && i < 8; ++i) seen |= g_dumped[i] == holder;
        if (!seen && nd < 8) {
            g_dumped[g_nDumped.fetch_add(1) % 8] = holder;
            uintptr_t h = reinterpret_cast<uintptr_t>(holder), arr = 0;
            int32_t nb = 0;
            if (ReadPtr(h + 0x30, arr) && arr && ReadI32(h + 0x38, nb) && nb > 0 && nb < 4096) {
                Log("ds3_category_hook: bundles holder %p: %d bundle(s)", holder, nb);
                int base = 0;
                for (int b = 0; b < nb; ++b) {
                    uintptr_t rec = arr + 0x18 * b, bn = 0, names = 0;
                    int32_t cnt = 0;
                    char bname[64] = {};
                    if (ReadPtr(rec, bn) && (bn & ~uintptr_t(1))) SafeRead(reinterpret_cast<void*>(bn & ~uintptr_t(1)), bname, 63);
                    ReadPtr(rec + 8, names);
                    ReadI32(rec + 0x10, cnt);
                    if (g_bundleLines.fetch_add(1) < g_dumpBundles)
                        Log("ds3_category_hook: bundle %d '%s' names %d base %d", b, bname, cnt, base);
                    for (int i = 0; names && i < cnt && i < 200000; ++i) {
                        uintptr_t sp = 0;
                        char nm[24] = {};
                        if (!ReadPtr(names + 8 * i, sp) || !(sp & ~uintptr_t(1))) continue;
                        SafeRead(reinterpret_cast<void*>(sp & ~uintptr_t(1)), nm, 23);
                        if (nm[0] == 'a' && ((nm[1] == '2' && nm[2] == '9') || (nm[1] == '3' && (nm[2] == '0' || nm[2] == '1'))) &&
                            g_bundleLines.fetch_add(1) < g_dumpBundles)
                            Log("ds3_category_hook: bundle %d #%d (id %d) %s", b, i, base + i, nm);
                    }
                    base += cnt;
                }
                Log("ds3_category_hook: bundles holder %p: %d names in all", holder, base);
            }
        }
    }
    return g_linkOriginal(holder, graph, out);
}

// dump_bundles, part 2 (2026-12-03): DS3's own assigner 0x140DAC7C0 (rcx = holder, rdx = animation-id -> TAE index map) walks a
// std::map at holder+0x48 whose nodes (+0x78) hold lists of clip generators (+0x20 data, +0x48 count) and writes each one's
// animationInternalId (+0xBC) = map[parse(animationName)] (int16). After it ran: every a29x / a31x clip generator it saw,
// with the id it got, and how many generators it walked. A clone missing here keeps the file's -1.
using AssignFn = uintptr_t (*)(void* holder, void* map);
AssignFn g_assignOriginal = nullptr;
std::atomic<int> g_assignCalls{0};

void LogGen(uintptr_t gen, int list, int idx) {
    uintptr_t np = 0, ap = 0;
    char nm[40] = {}, an[24] = {};
    int16_t id = 0;
    if (ReadPtr(gen + 0x90, ap) && (ap & ~uintptr_t(1))) SafeRead(reinterpret_cast<void*>(ap & ~uintptr_t(1)), an, 23);
    if (!(an[0] == 'a' && ((an[1] == '2' && an[2] == '9') || (an[1] == '3' && (an[2] == '0' || an[2] == '1'))))) return;
    if (ReadPtr(gen + 0x38, np) && (np & ~uintptr_t(1))) SafeRead(reinterpret_cast<void*>(np & ~uintptr_t(1)), nm, 39);
    SafeRead(reinterpret_cast<void*>(gen + 0xBC), &id, 2);
    if (g_bundleLines.fetch_add(1) < g_dumpBundles)
        Log("ds3_category_hook: assign list %d #%d %s (%s) -> internalId %d", list, idx, an, nm, id);
}

uintptr_t AssignDetour(void* holder, void* map) {
    uintptr_t r = g_assignOriginal(holder, map);
    if (!holder || g_dumpBundles <= 0 || g_assignCalls.fetch_add(1) >= 16) return r;
    uintptr_t head = 0, root = 0;
    if (!ReadPtr(reinterpret_cast<uintptr_t>(holder) + 0x48, head) || !head || !ReadPtr(head + 8, root)) return r;
    uintptr_t stack[128];
    int sp = 0, lists = 0, gens = 0;
    uintptr_t cur = root;
    auto isnil = [](uintptr_t n) { uint8_t b = 1; return !n || !SafeRead(reinterpret_cast<void*>(n + 0x19), &b, 1) || b; };
    while ((!isnil(cur) || sp > 0) && lists < 100000) {
        while (!isnil(cur) && sp < 128) { stack[sp++] = cur; ReadPtr(cur, cur); }
        if (sp == 0) break;
        cur = stack[--sp];
        uintptr_t list = 0, data = 0;
        int32_t n = 0;
        if (ReadPtr(cur + 0x78, list) && list && ReadI32(list + 0x48, n) && n > 0 && n < 100000 && ReadPtr(list + 0x20, data) && data) {
            for (int i = 0; i < n; ++i) {
                uintptr_t g = 0;
                if (ReadPtr(data + 8 * i, g) && g) { LogGen(g, lists, i); ++gens; }
            }
        }
        ++lists;
        ReadPtr(cur + 0x10, cur);
    }
    Log("ds3_category_hook: assign holder %p map %p: %d lists, %d clip generators walked", holder, map, lists, gens);
    return r;
}

uint8_t* FindOne(const ModuleImage& img, const char* pat) {
    auto pattern = ParsePattern(pat);
    auto hits = FindAll(img, pattern, 2);
    return hits.size() == 1 ? hits[0] : nullptr;
}

bool Hook(uint8_t* at, void* detour, void** original, const char* what) {
    MH_STATUS cr = MH_CreateHook(at, detour, original);
    MH_STATUS en = cr == MH_OK ? MH_EnableHook(at) : cr;
    if (cr != MH_OK || en != MH_OK) {
        Log("ds3_category_hook: could not hook %s at %p (create %d, enable %d)", what, at, cr, en);
        if (cr == MH_OK) MH_RemoveHook(at);
        return false;
    }
    return true;
}

int g_clipCap = 0;

void PatchClipCap(const ModuleImage& img) {
    if (g_clipCap <= 0) return;
    uint8_t* at = FindOne(img, kClipCap);
    if (!at) { Log("ds3_category_hook: clip_cap: pattern not found (exactly 1 match needed): off"); return; }
    uint32_t v = static_cast<uint32_t>(g_clipCap);
    std::string err;
    if (!PatchCode(at + kClipCapImm, reinterpret_cast<const uint8_t*>(&v), 4, err)) {
        Log("ds3_category_hook: clip_cap: patch failed (%s): off", err.c_str());
        return;
    }
    Log("ds3_category_hook: clip_cap: player clip-generator list capacity 8192 -> %d at %p", g_clipCap, at + kClipCapImm);
}

DWORD WINAPI HookThread(LPVOID) {
    auto img = MainModule();
    PatchClipCap(img);
    if (g_map.empty() && g_probeIdle <= 0 && g_dumpBundles <= 0 && g_debug <= 0) return 0;
    auto pattern = ParsePattern(kResolveAnim);
    std::vector<uint8_t*> hits;
    for (int tries = 0; tries < 60; ++tries) {
        hits = FindAll(img, pattern, 2);
        if (!hits.empty()) break;
        Sleep(1000);
    }
    if (hits.size() != 1) {
        Log("ds3_category_hook: ResolveAnim %s (exactly 1 match needed): off", hits.empty() ? "not found" : "found twice");
        return 0;
    }
    uint8_t* fn = hits[0];
    uint8_t vcall[6] = {}, call[5] = {};
    static const uint8_t kVcall[6] = {0xFF, 0x90, 0x00, 0x03, 0x00, 0x00};
    if (!SafeRead(fn + kVcallOffset, vcall, 6) || memcmp(vcall, kVcall, 6) != 0 || !SafeRead(fn + kHasAnimCall, call, 5) ||
        call[0] != 0xE8) {
        Log("ds3_category_hook: ResolveAnim at %p is not the expected build (vtable +0x300 / table check): off", fn);
        return 0;
    }
    g_hasAnim = reinterpret_cast<HasAnimFn>(ResolveRelative(fn + kHasAnimCall, 1, 5));
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
        Log("ds3_category_hook: MH_Initialize failed (%d): off", st);
        return 0;
    }
    if (!g_map.empty() &&
        !Hook(fn, reinterpret_cast<void*>(&Detour), reinterpret_cast<void**>(&g_original), "ResolveAnim")) return 0;
    for (const auto& m : g_map)
        Log("ds3_category_hook: on: ResolveAnim at %p; weapon family %d -> category %d (%zu ids)", fn, m.family, m.category,
            LocalsOf(m.category).size());
    if (g_dumpBundles > 0) {
        uint8_t* link = FindOne(img, kLink);
        bool ok = link && Hook(link, reinterpret_cast<void*>(&LinkDetour), reinterpret_cast<void**>(&g_linkOriginal), "link");
        uint8_t* asg = FindOne(img, kAssign);
        bool ok2 = asg && Hook(asg, reinterpret_cast<void*>(&AssignDetour), reinterpret_cast<void**>(&g_assignOriginal), "assign");
        Log("ds3_category_hook: dump_bundles %d: link %p (%s), assign %p (%s)", g_dumpBundles, link, ok ? "on" : "off", asg,
            ok2 ? "on" : "off");
    }
    if (g_debug > 0 || g_probeIdle > 0) {
        uint8_t* cb = FindOne(img, kCallback);
        uint8_t* sel = FindOne(img, kSelect);
        bool a = cb && Hook(cb, reinterpret_cast<void*>(&CallbackDetour), reinterpret_cast<void**>(&g_callbackOriginal), "callback");
        bool b = sel && Hook(sel, reinterpret_cast<void*>(&SelectDetour), reinterpret_cast<void**>(&g_selectOriginal), "CMSG select");
        Log("ds3_category_hook: debug %d: probes callback %p (%s), CMSG select %p (%s)", g_debug, cb, a ? "on" : "off", sel,
            b ? "on" : "off");
    }
    return 0;
}

}  // namespace

void Start(GameId game) {
    if (game != GameId::Ds3) return;
    wchar_t wbuf[512] = {};
    GetPrivateProfileStringW(L"ds3_category_hook", L"map", L"", wbuf, 512, SiblingPath(L"dscboot.ini").c_str());
    std::string buf;
    for (const wchar_t* p = wbuf; *p; ++p) buf += *p < 128 ? static_cast<char>(*p) : '?';
    g_map = ParseMap(buf);
    g_debug = static_cast<int>(GetPrivateProfileIntW(L"ds3_category_hook", L"debug", 0, SiblingPath(L"dscboot.ini").c_str()));
    g_map.erase(std::remove_if(g_map.begin(), g_map.end(), [](const Mapping& m) { return LocalsOf(m.category).empty(); }),
                g_map.end());
    g_probeIdle = static_cast<int>(GetPrivateProfileIntW(L"ds3_category_hook", L"probe_idle", 0, SiblingPath(L"dscboot.ini").c_str()));
    g_dumpBundles = static_cast<int>(GetPrivateProfileIntW(L"ds3_category_hook", L"dump_bundles", 0, SiblingPath(L"dscboot.ini").c_str()));
    int cap = static_cast<int>(GetPrivateProfileIntW(L"ds3_category_hook", L"clip_cap", 0, SiblingPath(L"dscboot.ini").c_str()));
    g_clipCap = cap > 8192 && cap <= 32767 ? cap : 0;
    if (cap != 0 && g_clipCap == 0) Log("ds3_category_hook: clip_cap %d ignored (8193-32767)", cap);
    if (g_map.empty() && g_probeIdle <= 0 && g_dumpBundles <= 0 && g_clipCap <= 0) {
        Log("ds3_category_hook: off (no [ds3_category_hook] map)");
        return;
    }
    if (HANDLE t = CreateThread(nullptr, 0, HookThread, nullptr, 0, nullptr)) CloseHandle(t);
}

}  // namespace ds3_category_hook
}  // namespace autoboot
