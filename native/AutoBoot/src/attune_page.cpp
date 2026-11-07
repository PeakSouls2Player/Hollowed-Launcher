#include "attune_page.h"

#include <windows.h>

#include <atomic>
#include <cstdio>
#include <cstdio>
#include <map>
#include <mutex>
#include <string>

#include "MinHook.h"
#include "dsr_attune_model.h"
#include "imgui.h"
#include "launcher_entry.h"
#include "log.h"
#include "memory.h"

namespace autoboot {
namespace attune_page {
namespace {

using namespace dsrattune;

// DSR 1.03.1 (disassembly of a copy of the exe, 2026-11-07): the attunement refill, called when the player rests.
const char* kRefill = "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 30 48 8D 59 18 BF 0C 00 00 00 33 F6";
// The uniform param getter getter(out, id); the param index is the byte after the pattern (Magic = 0x0E).
const char* kGetter = "48 89 5C 24 08 57 48 83 EC 20 8B DA 48 8B F9 85 D2 0F 88 ?? ?? ?? ?? 33 D2 8D 4A";

std::atomic<bool> g_enabled{false}, g_ready{false};
std::atomic<unsigned long long> g_lastRefill{0};
using RefillFn = void (*)(void*);
RefillFn g_refill = nullptr;
struct GetterOut { int32_t id; int32_t pad; void* row; };
using GetterFn = void* (*)(GetterOut*, int32_t);
GetterFn g_magicGetter = nullptr;
uint64_t g_base = 0;
std::map<int32_t, std::string> g_names;
RestDetector g_rest;
std::string g_status;

void RefillDetour(void* obj) {
    g_refill(obj);
    unsigned long long before = g_lastRefill.exchange(GetTickCount64());
    if (!before) Log("attune_page: first attunement refill seen (the player rested)");
}

Memory Mem() {
    return Memory{[](uint64_t at, void* out, size_t n) { return SafeRead(reinterpret_cast<const void*>(at), out, n); },
                  [](uint64_t at, const void* in, size_t n) {
                      SIZE_T done = 0;
                      return WriteProcessMemory(GetCurrentProcess(), reinterpret_cast<void*>(at), in, n, &done) && done == n;
                  }};
}

void LoadNames() {
    // id <tab> name, written next to the DLL for the boot (GearPort: vanilla DSR spells and the ports)
    FILE* f = _wfopen(SiblingPath(L"dscboot-spells.tsv").c_str(), L"rb");
    char buf[512];
    while (f && fgets(buf, sizeof(buf), f)) {
        std::string line = buf;
        while (!line.empty() && (line.back() == '\n' || line.back() == '\r')) line.pop_back();
        size_t tab = line.find('\t');
        if (tab == std::string::npos) continue;
        try { g_names[std::stoi(line.substr(0, tab))] = line.substr(tab + 1); } catch (...) {}
    }
    if (f) fclose(f);
    Log("attune_page: %zu spell names", g_names.size());
}

DWORD WINAPI HookThread(LPVOID) {
    auto img = MainModule();
    g_base = reinterpret_cast<uint64_t>(img.base);
    for (int tries = 0; tries < 600 && (!g_refill || !g_magicGetter); ++tries) {  // up to 2 min (Arxan decrypts late)
        if (!g_magicGetter)
            for (auto at : FindAll(img, ParsePattern(kGetter), 32))
                if (at[27] == 0x0E) g_magicGetter = reinterpret_cast<GetterFn>(at);
        if (!g_refill) {
            auto hits = FindAll(img, ParsePattern(kRefill), 2);
            if (hits.size() == 1) {
                MH_STATUS st = MH_Initialize();
                if ((st == MH_OK || st == MH_ERROR_ALREADY_INITIALIZED) &&
                    MH_CreateHook(hits[0], reinterpret_cast<void*>(&RefillDetour), reinterpret_cast<void**>(&g_refill)) == MH_OK &&
                    MH_EnableHook(hits[0]) == MH_OK)
                    Log("attune_page: refill hooked");
                else { Log("attune_page: could not hook the refill; the page stays off"); return 0; }
            }
        }
        if (!g_refill || !g_magicGetter) Sleep(200);
    }
    if (!g_refill || !g_magicGetter) { Log("attune_page: refill %s, Magic getter %s: the page stays off", g_refill ? "found" : "not found", g_magicGetter ? "found" : "not found"); return 0; }
    LoadNames();
    g_ready = true;
    Log("attune_page: ready");
    return 0;
}

const Spell* SpellOf(int32_t id) {
    static std::map<int32_t, Spell> cache;
    auto it = cache.find(id);
    if (it != cache.end()) return &it->second;
    if (!g_magicGetter) return nullptr;
    GetterOut out{-1, 0, nullptr};
    g_magicGetter(&out, id);
    Spell s;
    if (!ReadMagicRow(Mem(), reinterpret_cast<uint64_t>(out.row), id, s)) return nullptr;
    auto n = g_names.find(id);
    s.name = n != g_names.end() ? n->second : "Spell " + std::to_string(id);
    return &(cache[id] = s);
}

void Apply(const Block& next, uint64_t object, const char* what) {
    std::string why;
    auto m = Mem();
    if (!WriteBlock(m, object, next, &why)) { g_status = std::string("not written: ") + why; Log("attune_page: %s refused: %s", what, why.c_str()); return; }
    auto back = ReadBlock(m, object);
    bool same = back && back->selected == next.selected;
    for (int i = 0; same && i < kPairs; ++i) same = back->pairs[i].id == next.pairs[i].id && back->pairs[i].uses3 == next.pairs[i].uses3;
    g_status = same ? std::string(what) : std::string(what) + " (read back differs)";
    Log("attune_page: %s; written, read back %s", what, same ? "equal" : "DIFFERENT");
}

}  // namespace

void Configure(GameId game) {
    if (game != GameId::Dsr) return;
    if (GetPrivateProfileIntW(L"attune", L"page", 0, SiblingPath(L"dscboot.ini").c_str()) != 1) return;
    g_enabled = true;
    Log("attune_page: on");
    if (HANDLE t = CreateThread(nullptr, 0, HookThread, nullptr, 0, nullptr)) CloseHandle(t);
}

bool WantsPanel(GameId game) {
    return game == GameId::Dsr && GetPrivateProfileIntW(L"attune", L"page", 0, SiblingPath(L"dscboot.ini").c_str()) == 1;
}

bool Available() { return g_enabled.load() && g_ready.load(); }

void Tick(unsigned long long now) {
    if (!Available()) return;
    bool was = g_rest.Resting();
    g_rest.Update(now, entry::ClassCalls("FrpgMenuDlgTalk"), g_lastRefill.load());
    if (was != g_rest.Resting()) Log("attune_page: resting at a bonfire: %s", g_rest.Resting() ? "yes" : "no");
}

void Draw() {
    auto m = Mem();
    auto player = LocatePlayer(m, g_base);
    auto object = Locate(m, g_base);
    auto block = object ? ReadBlock(m, *object) : std::nullopt;
    Character c;
    bool stats = player && ReadStats(m, *player, c);
    bool held = player && ReadHeldSpells(m, *player, c.heldSpells);
    if (!player || !object || !block || !stats || !held) {
        ImGui::TextDisabled("The character's attunement could not be read%s.", !stats && player ? " (attributes)" : "");
        return;
    }
    bool resting = g_rest.Resting();
    ImGui::Text("Slots %d / %d   (Attunement %d)", SlotsUsed(*block, SpellOf), SlotsAvailable(c), c.attunement);
    ImGui::TextDisabled(resting ? "Resting at a bonfire: spells can be attuned." : "Rest at a bonfire to change your attunement.");
    ImGui::Separator();
    // attuned, in slot order
    for (int i = 0; i < kPairs; ++i) {
        const Pair& p = block->pairs[i];
        if (p.id == -1) continue;
        const Spell* s = SpellOf(p.id);
        ImGui::PushID(i);
        ImGui::Text("%s%s  (%d uses)", i == block->selected ? "> " : "  ", s ? s->name.c_str() : "?", p.uses3 / 3);
        if (resting) {
            ImGui::SameLine();
            if (ImGui::SmallButton("Remove")) {
                auto r = Remove(*block, i, resting);
                if (r.ok) Apply(r.block, *object, ("removed " + (s ? s->name : std::to_string(p.id))).c_str());
                else g_status = r.why;
            }
        }
        ImGui::PopID();
    }
    ImGui::Separator();
    for (const auto& row : Rows(*block, c, SpellOf, resting)) {
        ImGui::PushID(row.spell.id);
        ImGui::Text("%s  [%d slot%s, INT %d, FTH %d]", row.spell.name.c_str(), row.spell.slots, row.spell.slots == 1 ? "" : "s",
                    row.spell.intellect, row.spell.faith);
        ImGui::SameLine();
        if (row.blocked.empty()) {
            if (ImGui::SmallButton("Attune")) {
                auto r = Attune(*block, row.spell.id, c, SpellOf, resting);
                if (r.ok) Apply(r.block, *object, r.why.c_str());
                else g_status = r.why;
            }
        } else {
            ImGui::TextDisabled("(%s)", row.blocked.c_str());
        }
        ImGui::PopID();
    }
    if (!g_status.empty()) { ImGui::Separator(); ImGui::TextUnformatted(g_status.c_str()); }
}

}  // namespace attune_page
}  // namespace autoboot
