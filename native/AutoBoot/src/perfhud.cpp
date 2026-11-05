#include "perfhud.h"

#include <windows.h>
#include <d3d11.h>
#include <dxgi1_4.h>
#include <psapi.h>

#include <algorithm>
#include <atomic>
#include <cfloat>
#include <cstdio>
#include <map>
#include <cstring>
#include <string>

#include "games.h"
#include "imgui.h"
#include "log.h"
#include "minimap_data.h"
#include "perfhud_stats.h"

namespace autoboot {
namespace perfhud {

// ---------------------------------------------------------------------------------------------
// Settings ([perf] in dscboot.ini; the corner and width follow [minimap])

enum class Detail { Fps, Standard, Full };

struct Config {
    bool enabled = false;  // off by default (Michael 2026-11-04): the launcher turns it on
    Detail detail = Detail::Standard;
    UINT hotkey = VK_F4;
    int target = 60;
    minimap::Corner corner = minimap::Corner::TopRight;
    int width = 240;   // the minimap's size at 1080p, so the two line up
    int margin = 24;   // the minimap's distance from the screen edges at 1080p
    float insetX = 0, insetY = 0;  // the minimap's room for the game's own HUD (minimap::HudInset)
};

static std::wstring Ini(const wchar_t* section, const wchar_t* key, const wchar_t* fallback) {
    wchar_t buf[128] = {};
    GetPrivateProfileStringW(section, key, fallback, buf, 128, SiblingPath(L"dscboot.ini").c_str());
    std::wstring s = buf;
    for (auto& c : s) c = static_cast<wchar_t>(towlower(c));
    return s;
}

static Config LoadConfig() {
    Config c;
    const std::wstring ini = SiblingPath(L"dscboot.ini");
    c.enabled = GetPrivateProfileIntW(L"perf", L"enabled", 0, ini.c_str()) != 0;
    std::wstring d = Ini(L"perf", L"detail", L"standard");
    c.detail = d == L"fps" ? Detail::Fps : d == L"full" ? Detail::Full : Detail::Standard;
    std::wstring hk = Ini(L"perf", L"hotkey", L"f4");
    if (hk.size() >= 2 && hk[0] == L'f') {
        int n = _wtoi(hk.c_str() + 1);
        if (n >= 1 && n <= 12) c.hotkey = VK_F1 + n - 1;
    }
    c.target = GetPrivateProfileIntW(L"perf", L"target", 60, ini.c_str());
    if (c.target < 20 || c.target > 1000) c.target = 60;
    // The minimap's corner, size and margin, read the way the minimap reads them (minimap_data.h).
    std::map<std::string, std::string> look;
    for (const char* key : {"size", "size_pct", "corner", "margin_px", "clear_game_hud"}) {
        std::wstring k(key, key + strlen(key)), v = Ini(L"minimap", k.c_str(), L"");
        if (!v.empty()) look[key] = std::string(v.begin(), v.end());
    }
    look["game"] = GameName(DetectGame());
    minimap::Style style = minimap::ParseStyle(look);
    c.corner = style.corner;
    c.width = std::clamp(style.size, 220, 400);  // narrower and the numbers no longer fit
    c.margin = style.margin;
    c.insetX = style.insetX;
    c.insetY = style.insetY;
    return c;
}

static Config g_config;
static std::atomic<bool> g_configLoaded{false};

bool Enabled() {
    if (!g_configLoaded.exchange(true)) {
        g_config = LoadConfig();
        if (g_config.enabled)
            Log("perfhud: on (detail %s, hotkey 0x%x, target %d FPS)",
                g_config.detail == Detail::Fps ? "fps" : g_config.detail == Detail::Full ? "full" : "standard",
                g_config.hotkey, g_config.target);
    }
    return g_config.enabled;
}

// ---------------------------------------------------------------------------------------------
// Measuring (render thread only: no locks)

static FrameTimes g_times;
static LARGE_INTEGER g_freq{}, g_last{};
static Stats g_shown;                 // what the HUD shows, refreshed 4 times a second
static ULONGLONG g_statsAt = 0;
static double g_cpu = -1;             // the game's share of all cores, %
static double g_ramGb = -1, g_vramGb = -1;
static ULONGLONG g_sysAt = 0;
static ULONGLONG g_lastCpu100ns = 0, g_lastWall100ns = 0;
static IDXGIAdapter3* g_adapter = nullptr;
static bool g_adapterTried = false;

void OnPresent() {
    if (!Enabled()) return;
    LARGE_INTEGER now;
    QueryPerformanceCounter(&now);
    if (!g_freq.QuadPart) QueryPerformanceFrequency(&g_freq);
    if (g_last.QuadPart) {
        double ms = (now.QuadPart - g_last.QuadPart) * 1000.0 / g_freq.QuadPart;
        // A gap over 2 s is a stall (alt-tab, a breakpoint, a minimised game), not a frame to average in.
        if (ms > 0 && ms < 2000) g_times.Add(ms);
        else g_times.Clear();
    }
    g_last = now;
}

static ULONGLONG FileTime100ns(const FILETIME& f) { return (static_cast<ULONGLONG>(f.dwHighDateTime) << 32) | f.dwLowDateTime; }

static void SampleSystem(ID3D11Device* device) {
    // CPU: the game's kernel + user time over wall time, across all logical processors.
    FILETIME created, exited, kernel, user, nowFt;
    GetSystemTimeAsFileTime(&nowFt);
    if (GetProcessTimes(GetCurrentProcess(), &created, &exited, &kernel, &user)) {
        ULONGLONG cpu = FileTime100ns(kernel) + FileTime100ns(user), wall = FileTime100ns(nowFt);
        static const DWORD cores = [] {
            DWORD n = GetActiveProcessorCount(ALL_PROCESSOR_GROUPS);
            return n ? n : 1;
        }();
        if (g_lastWall100ns && wall > g_lastWall100ns)
            g_cpu = std::clamp(100.0 * (cpu - g_lastCpu100ns) / (static_cast<double>(wall - g_lastWall100ns) * cores), 0.0, 100.0);
        g_lastCpu100ns = cpu;
        g_lastWall100ns = wall;
    }
    PROCESS_MEMORY_COUNTERS pmc{};
    pmc.cb = sizeof(pmc);
    if (K32GetProcessMemoryInfo(GetCurrentProcess(), &pmc, sizeof(pmc))) g_ramGb = pmc.WorkingSetSize / 1073741824.0;
    // Video memory this process uses on its GPU (DXGI 1.4, Windows 10+); left out where unavailable.
    if (!g_adapterTried && device) {
        g_adapterTried = true;
        IDXGIDevice* dxgi = nullptr;
        IDXGIAdapter* adapter = nullptr;
        if (SUCCEEDED(device->QueryInterface(__uuidof(IDXGIDevice), reinterpret_cast<void**>(&dxgi))) && dxgi) {
            if (SUCCEEDED(dxgi->GetAdapter(&adapter)) && adapter) {
                adapter->QueryInterface(__uuidof(IDXGIAdapter3), reinterpret_cast<void**>(&g_adapter));
                adapter->Release();
            }
            dxgi->Release();
        }
        Log("perfhud: video memory %s", g_adapter ? "readable" : "not readable (no DXGI 1.4 adapter)");
    }
    DXGI_QUERY_VIDEO_MEMORY_INFO info{};
    if (g_adapter && SUCCEEDED(g_adapter->QueryVideoMemoryInfo(0, DXGI_MEMORY_SEGMENT_GROUP_LOCAL, &info)))
        g_vramGb = info.CurrentUsage / 1073741824.0;
}

// ---------------------------------------------------------------------------------------------
// Drawing

static std::atomic<bool> g_hidden{false};  // the hotkey (or a test's toggle) hides and shows it
static bool g_lastHotkey = false;

void Toggle() {
    if (!Enabled()) return;
    g_hidden = !g_hidden;
    Log("perfhud: %s", g_hidden ? "hidden" : "shown");
}

void HandleHotkey(bool gameHasFocus) {
    if (!Enabled()) return;
    // Alt+F4 closes the game; it is not a hide.
    bool alt = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
    bool down = gameHasFocus && !alt && (GetAsyncKeyState(static_cast<int>(g_config.hotkey)) & 0x8000);
    if (down && !g_lastHotkey) Toggle();
    g_lastHotkey = down;
}

bool Visible() { return Enabled() && !g_hidden; }

static float Scale(float displayHeight) {
    float s = displayHeight / 1080.0f;
    return s < 0.6f ? 0.6f : s;
}

// The panel's size at a scale (the fps pill is as wide as its text, so its width is measured when drawn).
static float PanelHeight(float s) {
    switch (g_config.detail) {
        case Detail::Fps: return 40 * s;
        case Detail::Standard: return 136 * s;
        default: return 168 * s;
    }
}

float StackHeight(float displayHeight) {
    if (!Visible()) return 0;
    float s = Scale(displayHeight);
    return PanelHeight(s) + 8 * s;
}

float BottomEdge(float displayHeight) {
    if (!Visible() || (g_config.corner != minimap::Corner::TopRight && g_config.corner != minimap::Corner::TopLeft)) return 0;
    float s = Scale(displayHeight);
    return (g_config.margin / 1080.0f + g_config.insetY) * displayHeight + PanelHeight(s);
}

// Colours from the minimap and the launcher: dark glass, ember-gold frame, parchment text.
static const ImU32 kBack = IM_COL32(12, 10, 8, 200);
static const ImU32 kFrame = IM_COL32(201, 165, 92, 200);
static const ImU32 kText = IM_COL32(236, 226, 204, 255);
static const ImU32 kDim = IM_COL32(143, 134, 118, 235);
static const ImU32 kGold = IM_COL32(232, 190, 110, 255);
static const ImU32 kAmber = IM_COL32(236, 160, 72, 255);
static const ImU32 kEmber = IM_COL32(222, 92, 64, 255);

// At or near the cap reads as plain text; a drop shades to amber, a heavy one to ember.
static ImU32 RateColour(double fps) {
    if (fps <= 0) return kDim;
    double r = fps / g_config.target;
    return r >= 0.92 ? kText : r >= 0.7 ? kAmber : kEmber;
}

static void Text(ImDrawList* dl, float size, ImVec2 at, ImU32 col, const char* text) {
    dl->AddText(ImGui::GetFont(), size, at, col, text);
}

static ImVec2 Measure(float size, const char* text) { return ImGui::GetFont()->CalcTextSizeA(size, FLT_MAX, 0, text); }

void Draw(ID3D11Device* device) {
    if (!Visible()) return;
    ULONGLONG now = GetTickCount64();
    if (now - g_statsAt >= 250) {
        g_shown = Compute(g_times);
        g_statsAt = now;
    }
    if (g_config.detail == Detail::Full && now - g_sysAt >= 1000) {
        SampleSystem(device);
        g_sysAt = now;
    }

    ImGuiIO& io = ImGui::GetIO();
    float s = Scale(io.DisplaySize.y);
    // The minimap's offsets: its margin plus its room for the game's own HUD in this corner.
    float mx = (g_config.margin / 1080.0f + g_config.insetX) * io.DisplaySize.y;
    float my = (g_config.margin / 1080.0f + g_config.insetY) * io.DisplaySize.y;
    bool right = g_config.corner == minimap::Corner::TopRight || g_config.corner == minimap::Corner::BottomRight;
    bool top = g_config.corner == minimap::Corner::TopRight || g_config.corner == minimap::Corner::TopLeft;
    ImDrawList* dl = ImGui::GetForegroundDrawList();
    char buf[64];
    float pad = 10 * s, round = 10 * s;
    float h = PanelHeight(s);
    float w = g_config.width * s;

    if (g_config.detail == Detail::Fps) {
        // A pill: "120 FPS".
        snprintf(buf, sizeof(buf), "%.0f", g_shown.fps);
        float big = 30 * s, small = 18 * s;
        ImVec2 n = Measure(big, buf), u = Measure(small, "FPS");
        w = pad * 1.4f + n.x + 5 * s + u.x + pad * 1.4f;
        ImVec2 a(right ? io.DisplaySize.x - mx - w : mx, top ? my : io.DisplaySize.y - my - h);
        ImVec2 b(a.x + w, a.y + h);
        dl->AddRectFilled(a, b, kBack, h / 2);
        dl->AddRect(a, b, kFrame, h / 2, 0, 1.5f * s);
        float x = a.x + pad * 1.4f;
        Text(dl, big, ImVec2(x, a.y + (h - n.y) / 2), RateColour(g_shown.fps), buf);
        Text(dl, small, ImVec2(x + n.x + 5 * s, a.y + (h - n.y) / 2 + n.y - u.y - 2 * s), kDim, "FPS");
        return;
    }

    ImVec2 a(right ? io.DisplaySize.x - mx - w : mx, top ? my : io.DisplaySize.y - my - h);
    ImVec2 b(a.x + w, a.y + h);
    dl->AddRectFilled(a, b, kBack, round);

    // Row 1: the frame rate, large; the 1% low on the right.
    float big = 48 * s, label = 18 * s, mid = 28 * s;
    snprintf(buf, sizeof(buf), "%.0f", g_shown.fps);
    ImVec2 n = Measure(big, buf);
    float y = a.y + 2 * s;
    Text(dl, big, ImVec2(a.x + pad + 2 * s, y), RateColour(g_shown.fps), buf);
    ImVec2 fpsLabel = Measure(label, "FPS");
    Text(dl, label, ImVec2(a.x + pad + 2 * s + n.x + 6 * s, y + n.y - fpsLabel.y - 10 * s), kDim, "FPS");

    ImVec2 lowLabel = Measure(label, "1% LOW");
    Text(dl, label, ImVec2(b.x - pad - lowLabel.x, a.y + 8 * s), kDim, "1% LOW");
    snprintf(buf, sizeof(buf), "%.0f", g_shown.low1Fps);
    ImVec2 lowN = Measure(mid, buf);
    Text(dl, mid, ImVec2(b.x - pad - lowN.x, a.y + 4 * s + lowLabel.y), RateColour(g_shown.low1Fps), buf);

    // Row 2: the frame time, and a graph of the last frames under it.
    y = a.y + 58 * s;
    snprintf(buf, sizeof(buf), "%.1f ms", g_shown.frameMs);
    float small = 21 * s;
    Text(dl, small, ImVec2(a.x + pad + 2 * s, y), kText, buf);
    snprintf(buf, sizeof(buf), "cap %d", g_config.target);
    ImVec2 capN = Measure(label, buf);
    Text(dl, label, ImVec2(b.x - pad - capN.x, y + 2 * s), kDim, buf);

    ImVec2 ga(a.x + pad, y + 28 * s), gb(b.x - pad, y + 28 * s + 38 * s);
    dl->AddRectFilled(ga, gb, IM_COL32(0, 0, 0, 90), 4 * s);
    double targetMs = 1000.0 / g_config.target;
    // Spikes go up. The top is twice the cap's frame time, or the worst frame shown when worse (up to 100 ms).
    size_t count = std::min<size_t>(g_times.Count(), static_cast<size_t>((gb.x - ga.x) / (2 * s)));
    double worst = targetMs * 2;
    for (size_t i = 0; i < count; i++) worst = std::max(worst, std::min(g_times.Newest(i), 100.0));
    auto yFor = [&](double ms) { return gb.y - 2 * s - static_cast<float>(std::min(ms, worst) / worst) * (gb.y - ga.y - 4 * s); };
    float ty = yFor(targetMs);
    dl->AddLine(ImVec2(ga.x + 2 * s, ty), ImVec2(gb.x - 2 * s, ty), IM_COL32(201, 165, 92, 70), 1.0f * s);
    if (count >= 2) {
        float step = (gb.x - ga.x - 4 * s) / static_cast<float>(count - 1);
        ImVec2 prev;
        for (size_t i = 0; i < count; i++) {
            double ms = g_times.Newest(count - 1 - i);  // oldest on the left
            ImVec2 p(ga.x + 2 * s + step * static_cast<float>(i), yFor(ms));
            if (i) dl->AddLine(prev, p, ms > targetMs * 1.5 ? kAmber : kGold, 1.4f * s);
            prev = p;
        }
    }

    // Row 3 (full): the game's CPU share, memory and video memory.
    if (g_config.detail == Detail::Full) {
        float ry = gb.y + 6 * s;
        char cpu[16], ram[16], vram[16];
        if (g_cpu >= 0) snprintf(cpu, sizeof(cpu), "%.0f%%", g_cpu); else snprintf(cpu, sizeof(cpu), "-");
        if (g_ramGb >= 0) snprintf(ram, sizeof(ram), "%.1f GB", g_ramGb); else snprintf(ram, sizeof(ram), "-");
        if (g_vramGb >= 0) snprintf(vram, sizeof(vram), "%.1f GB", g_vramGb); else snprintf(vram, sizeof(vram), "-");
        const char* names[3] = {"CPU", "RAM", "VRAM"};
        const char* values[3] = {cpu, ram, vram};
        // Spread across the panel, label then value; one size smaller if a long value would not fit.
        float lsz = label, vsz = small, total = 0;
        for (int pass = 0; pass < 2; pass++) {
            total = 0;
            for (int i = 0; i < 3; i++) total += Measure(lsz, names[i]).x + 4 * s + Measure(vsz, values[i]).x;
            if (total <= w - 2 * pad - 12 * s) break;
            lsz *= 0.85f, vsz *= 0.85f;
        }
        float gap = (w - 2 * pad - total) / 2, x = a.x + pad;
        for (int i = 0; i < 3; i++) {
            ImVec2 nm = Measure(lsz, names[i]), vv = Measure(vsz, values[i]);
            Text(dl, lsz, ImVec2(x, ry + (vv.y - nm.y) - 2 * s), kDim, names[i]);
            Text(dl, vsz, ImVec2(x + nm.x + 4 * s, ry), kText, values[i]);
            x += nm.x + 4 * s + vv.x + gap;
        }
    }
    dl->AddRect(a, b, kFrame, round, 0, 1.5f * s);
}

}  // namespace perfhud
}  // namespace autoboot
