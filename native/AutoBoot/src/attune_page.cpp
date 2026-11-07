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

bool Available() { return g_enabled.load() && g_ready.load(); }

bool OfferPanel() { return Available() && g_rest.Resting(); }

unsigned PadButton() {
    static unsigned button = GetPrivateProfileIntW(L"attune", L"pad_button", 0x0020, SiblingPath(L"dscboot.ini").c_str());
    return button;
}

void Tick(unsigned long long now) {
    if (!Available()) return;
    bool was = g_rest.Resting();
    g_rest.Update(now, entry::ClassCalls("FrpgMenuDlgTalk"), g_lastRefill.load());
    if (was != g_rest.Resting()) Log("attune_page: resting at a bonfire: %s", g_rest.Resting() ? "yes" : "no");
}

namespace {

ImU32 Col(unsigned rgb, float a = 1.0f) {
    return ImGui::ColorConvertFloat4ToU32(ImVec4(((rgb >> 16) & 0xFF) / 255.0f, ((rgb >> 8) & 0xFF) / 255.0f, (rgb & 0xFF) / 255.0f, a));
}

const char* SchoolName(int school) { return school == 0 ? "Sorcery" : school == 1 ? "Miracle" : school == 2 ? "Pyromancy" : "Spell"; }

// The slot meter: one diamond per slot the character has (gold: used, hollow: free), as DSR's own slot bar counts them.
void SlotMeter(const Style& st, int used, int available) {
    ImDrawList* dl = ImGui::GetWindowDrawList();
    ImVec2 p = ImGui::GetCursorScreenPos();
    float r = ImGui::GetFontSize() * 0.32f, step = r * 3.0f, y = p.y + ImGui::GetFontSize() * 0.55f;
    for (int i = 0; i < available; ++i) {
        float x = p.x + r + i * step;
        ImVec2 a(x, y - r), b(x + r, y), c(x, y + r), d(x - r, y);
        if (i < used) dl->AddQuadFilled(a, b, c, d, Col(st.gold));
        else dl->AddQuad(a, b, c, d, Col(st.goldDim), 1.5f);
    }
    ImGui::Dummy(ImVec2(available * step + r, ImGui::GetFontSize() * 1.1f));
}

// One plate: a full-width selectable row (pad / keyboard navigation and the mouse focus it); the name on the left, the
// details on the right; A, Enter or a click activates it. Returns true when activated.
bool Plate(const Style& st, const char* id, const std::string& name, const std::string& detail, bool attuned, bool selected,
           bool blocked, const std::string& note) {
    float h = ImGui::GetFontSize() * 2.1f;
    ImVec2 p = ImGui::GetCursorScreenPos();
    float w = ImGui::GetContentRegionAvail().x;
    ImGui::PushStyleColor(ImGuiCol_Header, Col(st.gold, 0.0f));
    ImGui::PushStyleColor(ImGuiCol_HeaderHovered, Col(st.gold, 0.0f));
    ImGui::PushStyleColor(ImGuiCol_HeaderActive, Col(st.gold, 0.0f));
    bool pressed = ImGui::Selectable(id, false, ImGuiSelectableFlags_None, ImVec2(w, h));
    ImGui::PopStyleColor(3);
    bool focus = ImGui::IsItemFocused() || ImGui::IsItemHovered();
    ImDrawList* dl = ImGui::GetWindowDrawList();
    // the plate: a dark band with a gold edge when focused, as the game's menu rows
    dl->AddRectFilled(p, ImVec2(p.x + w, p.y + h), Col(0x0E0B08, focus ? 0.92f : 0.55f));
    if (focus) {
        dl->AddRectFilledMultiColor(p, ImVec2(p.x + w, p.y + h), Col(st.ember, 0.28f), Col(st.ember, 0.0f), Col(st.ember, 0.0f), Col(st.ember, 0.28f));
        dl->AddRect(p, ImVec2(p.x + w, p.y + h), Col(st.gold, 0.7f));
    }
    float pad = ImGui::GetFontSize() * 0.6f, y = p.y + (h - ImGui::GetFontSize()) * 0.5f;
    float x = p.x + pad;
    if (selected) dl->AddText(ImVec2(x, y), Col(st.gold), ">");
    x += ImGui::GetFontSize() * 0.9f;
    ImFont* f = st.title ? st.title : ImGui::GetFont();
    float fs = ImGui::GetFontSize() * 1.1f;
    dl->AddText(f, fs, ImVec2(x, p.y + (h - fs) * 0.5f), Col(blocked ? st.dim : attuned ? st.gold : st.bone), name.c_str());
    std::string right = note.empty() ? detail : note;
    ImVec2 rs = ImGui::CalcTextSize(right.c_str());
    dl->AddText(ImVec2(p.x + w - pad - rs.x, y), Col(note.empty() ? st.dim : (blocked ? 0xB0533C : st.text)), right.c_str());
    return pressed;
}

}  // namespace

void Draw(const Style& st) {
    auto m = Mem();
    auto player = LocatePlayer(m, g_base);
    auto object = Locate(m, g_base);
    auto block = object ? ReadBlock(m, *object) : std::nullopt;
    Character c;
    bool stats = player && ReadStats(m, *player, c);
    bool held = player && ReadHeldSpells(m, *player, c.heldSpells);
    if (!player || !object || !block || !stats || !held) {
        ImGui::TextColored(ImGui::ColorConvertU32ToFloat4(Col(st.dim)), "The character's attunement could not be read%s.",
                           !stats && player ? " (attributes)" : "");
        return;
    }
    bool resting = g_rest.Resting();
    int used = SlotsUsed(*block, SpellOf), available = SlotsAvailable(c);

    // header: the title, the slot meter and the count
    if (st.title) ImGui::PushFont(st.title);
    ImGui::TextColored(ImGui::ColorConvertU32ToFloat4(Col(st.bone)), "Attune Magic");
    if (st.title) ImGui::PopFont();
    ImGui::SameLine();
    float right = ImGui::GetContentRegionAvail().x;
    char count[48];
    snprintf(count, sizeof(count), "Slots %d / %d", used, available);
    ImGui::SetCursorPosX(ImGui::GetCursorPosX() + right - ImGui::CalcTextSize(count).x);
    ImGui::TextColored(ImGui::ColorConvertU32ToFloat4(Col(st.text)), "%s", count);
    SlotMeter(st, used, available);
    ImGui::TextColored(ImGui::ColorConvertU32ToFloat4(Col(resting ? st.text : st.dim)), "%s",
                       resting ? "Resting at the bonfire. A / Enter: attune or remove the spell."
                               : "Rest at a bonfire to change your attunement.");
    if (st.rule) st.rule();
    ImGui::Spacing();

    ImGui::BeginChild("attune-rows", ImVec2(0, -ImGui::GetFontSize() * 2.0f), ImGuiChildFlags_NavFlattened);
    // attuned, in slot order
    ImGui::TextColored(ImGui::ColorConvertU32ToFloat4(Col(st.gold)), "ATTUNED");
    for (int i = 0; i < kPairs; ++i) {
        const Pair& p = block->pairs[i];
        if (p.id == -1) continue;
        const Spell* s = SpellOf(p.id);
        std::string name = s ? s->name : "Spell " + std::to_string(p.id);
        char detail[96];
        snprintf(detail, sizeof(detail), "%s   %d uses   %d slot%s", s ? SchoolName(s->school) : "Spell", p.uses3 / 3,
                 s ? s->slots : 1, s && s->slots != 1 ? "s" : "");
        char id[32];
        snprintf(id, sizeof(id), "##attuned%d", i);
        if (Plate(st, id, name, detail, true, i == block->selected, !resting, resting ? "" : "")) {
            auto r = Remove(*block, i, resting);
            if (r.ok) Apply(r.block, *object, ("removed " + name).c_str());
            else g_status = r.why;
        }
    }
    ImGui::Spacing();
    ImGui::TextColored(ImGui::ColorConvertU32ToFloat4(Col(st.gold)), "SPELLS HELD");
    for (const auto& row : Rows(*block, c, SpellOf, resting)) {
        if (row.attuned && row.blocked == "every copy is attuned") continue;  // shown above
        char detail[96];
        snprintf(detail, sizeof(detail), "%s   %d uses   INT %d  FTH %d", SchoolName(row.spell.school), row.spell.maxQuantity,
                 row.spell.intellect, row.spell.faith);
        char id[32];
        snprintf(id, sizeof(id), "##held%d", row.spell.id);
        bool blocked = !row.blocked.empty();
        if (Plate(st, id, row.spell.name, detail, false, false, blocked, blocked && resting ? row.blocked : "")) {
            auto r = Attune(*block, row.spell.id, c, SpellOf, resting);
            if (r.ok) Apply(r.block, *object, r.why.c_str());
            else g_status = r.why;
        }
    }
    ImGui::EndChild();
    if (!g_status.empty()) ImGui::TextColored(ImGui::ColorConvertU32ToFloat4(Col(st.text)), "%s", g_status.c_str());
}

}  // namespace attune_page
}  // namespace autoboot
