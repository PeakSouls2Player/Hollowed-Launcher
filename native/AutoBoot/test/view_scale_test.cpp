// Tests the overlay's layout when the game renders below its window's size (view_scale.h; DS3 slot 2026-11-05: a
// 1920x1080 back buffer in a 2560x1440 borderless window), and with both the same size. Headless ImGui, no window:
//   - the start menu plate and each travel page are drawn into the back buffer and stay inside it;
//   - the plate sits at the same fractions of the buffer either way;
//   - a click at the plate's middle on the window (client pixels, as WM_LBUTTONDOWN brings it) lands in the plate's
//     client rectangle (DrawEntry);
//   - the panel's mouse, queued in client pixels by the Win32 backend, hovers and clicks a button where it is drawn.
// Build (from native/AutoBoot), then run; exit code 0 = pass:
//   x86_64-w64-mingw32-g++ -std=c++17 -O1 -static -Isrc -Ivendor/imgui -o view_scale_test.exe test/view_scale_test.cpp
//     src/view_scale.cpp src/entry_plate.cpp src/menu_style.cpp src/travel_tabs_draw.cpp src/travel_tabs_model.cpp
//     src/overlay_model.cpp
//     vendor/imgui/imgui.cpp vendor/imgui/imgui_draw.cpp vendor/imgui/imgui_tables.cpp
//     vendor/imgui/imgui_widgets.cpp -ld3d11 -lwindowscodecs -lole32 -luuid
//   view_scale_test.exe [EBGaramond.ttf]
#include <windows.h>

#include <cfloat>
#include <cstdarg>
#include <cmath>
#include <cstdio>
#include <string>

#include "entry_plate.h"
#include "imgui.h"
#include "overlay_model.h"
#include "travel_tabs_draw.h"
#include "view_scale.h"

using namespace autoboot;

namespace autoboot {
void Log(const char* fmt, ...) {
    va_list a;
    va_start(a, fmt);
    vprintf(fmt, a);
    va_end(a);
    printf("\n");
}
}  // namespace autoboot

static const char* HostName(GameId g) { return g == GameId::Dsr ? "dsr" : g == GameId::Ds2 ? "ds2" : "ds3"; }

static int g_failed = 0;
#define CHECK(cond)                                                    \
    do {                                                               \
        if (!(cond)) {                                                 \
            std::printf("FAIL %s:%d %s\n", __FILE__, __LINE__, #cond); \
            g_failed++;                                                \
        }                                                              \
    } while (0)

static const char* g_fontPath = nullptr;

// Everything a draw list put down, as one rectangle.
static ImVec4 Bounds(const ImDrawList* dl) {
    ImVec4 b(FLT_MAX, FLT_MAX, -FLT_MAX, -FLT_MAX);
    for (const ImDrawVert& v : dl->VtxBuffer) {
        b.x = (std::min)(b.x, v.pos.x), b.y = (std::min)(b.y, v.pos.y);
        b.z = (std::max)(b.z, v.pos.x), b.w = (std::max)(b.w, v.pos.y);
    }
    return b;
}

static bool Inside(const ImVec4& r, float w, float h) { return r.x >= -0.5f && r.y >= -0.5f && r.z <= w + 0.5f && r.w <= h + 0.5f; }

static overlay::Model Sample() {
    overlay::Model m("ds3");
    m.Apply({"dest_begin"});
    const char* areas[] = {"Undead Asylum", "Firelink Shrine", "Undead Burg", "Undead Parish", "Darkroot Garden",
                           "Blighttown", "Sen's Fortress", "Anor Londo"};
    int id = 1000;
    for (const char* a : areas)
        for (int i = 0; i < 4; i++) {
            char name[64];
            std::snprintf(name, sizeof name, "%s %d", a, i + 1);
            m.Apply({"dest", "dsr", std::to_string(id++), name, a, "1"});
            m.Apply({"dest", "ds2", std::to_string(id++), name, a, "1"});
        }
    m.Apply({"dest_end"});
    return m;
}

// One overlay frame's setup, as PresentHook does it: ImGui_ImplWin32_NewFrame measured the client area, then the
// display becomes the back buffer and the queued mouse moves into it.
static void BeginFrame(const ViewScale& v, unsigned& mouseId) {
    ImGuiIO& io = ImGui::GetIO();
    io.DeltaTime = 1.0f / 60;
    io.DisplaySize = ImVec2(v.clientW, v.clientH);
    io.DisplaySize = ImVec2(v.bufferW, v.bufferH);
    MapQueuedMouse(v, mouseId);
    ImGui::NewFrame();
}

struct PlateResult {
    ImVec4 rect;  // back-buffer pixels
};

static PlateResult CheckPlate(GameId game, const ViewScale& v, ImFont* font, const char* what) {
    unsigned mouseId = 0;
    BeginFrame(v, mouseId);
    ImGuiIO& io = ImGui::GetIO();
    // DrawEntry's call.
    plate::Anchor a = plate::DefaultAnchor(game);
    plate::Fonts fonts;
    fonts.body = font;
    ImDrawList* dl = ImGui::GetForegroundDrawList();
    ImVec4 r = plate::Draw(dl, game, ImVec2(io.DisplaySize.x * a.x, io.DisplaySize.y * a.y), ImVec2(a.pivotX, a.pivotY),
                           io.DisplaySize.y / 1080.0f, 0x0010 /* START */, fonts, ImTextureID{});
    ImVec4 drawn = Bounds(dl);
    ImGui::EndFrame();
    std::printf("%s %s: plate %.0f,%.0f-%.0f,%.0f in %.0fx%.0f (drawn %.0f,%.0f-%.0f,%.0f)\n", what, HostName(game), r.x,
                r.y, r.z, r.w, v.bufferW, v.bufferH, drawn.x, drawn.y, drawn.z, drawn.w);
    CHECK(Inside(r, v.bufferW, v.bufferH));
    CHECK(Inside(drawn, v.bufferW, v.bufferH));
    // The anchor corner is at its fractions of the buffer.
    float ax = r.x + (r.z - r.x) * a.pivotX, ay = r.y + (r.w - r.y) * a.pivotY;
    CHECK(std::abs(ax / v.bufferW - a.x) < 0.002f);
    CHECK(std::abs(ay / v.bufferH - a.y) < 0.002f);
    // A click at its middle on the window: DrawEntry's client rectangle, InEntry's test.
    int left = static_cast<int>(v.ClientX(r.x)), top = static_cast<int>(v.ClientY(r.y));
    int right = static_cast<int>(v.ClientX(r.z)), bottom = static_cast<int>(v.ClientY(r.w));
    int cx = static_cast<int>(v.ClientX((r.x + r.z) * 0.5f)), cy = static_cast<int>(v.ClientY((r.y + r.w) * 0.5f));
    CHECK(cx >= left && cx < right && cy >= top && cy < bottom);
    // The client rectangle covers the same part of the window as the drawn one covers of the buffer.
    CHECK(std::abs(left / v.clientW - r.x / v.bufferW) < 0.002f && std::abs(bottom / v.clientH - r.w / v.bufferH) < 0.002f);
    // Below and right of it is not the plate.
    int bx = right + 2, by = bottom + 2;
    CHECK(!(bx >= left && bx < right && by >= top && by < bottom));
    return {r};
}

static void CheckTravel(GameId host, const char* page, const ViewScale& v, ImFont* font, const overlay::Model& model,
                        const char* what) {
    // travel_tabs::Draw's view, with each game's default list area.
    const float ds3[4] = {0.06f, 0.17f, 0.40f, 0.86f}, dsr[4] = {0.05f, 0.15f, 0.42f, 0.82f},
                ds2[4] = {0.04f, 0.20f, 0.37f, 0.88f};
    const float* l = host == GameId::Dsr ? dsr : host == GameId::Ds2 ? ds2 : ds3;
    unsigned mouseId = 0;
    BeginFrame(v, mouseId);
    ImGuiIO& io = ImGui::GetIO();
    travel_tabs::PageView pv;
    pv.host = host;
    pv.page = page;
    pv.native = false;
    travel_tabs::Tabs tabs(HostName(host));
    for (int i = 0; i < 3 && tabs.PageGame() != page; i++) tabs.Step(+1);
    tabs.Move(+1, model);
    pv.rows = tabs.Rows(model);
    pv.selected = tabs.Selected();
    pv.list0 = ImVec2(l[0] * io.DisplaySize.x, l[1] * io.DisplaySize.y);
    pv.list1 = ImVec2(l[2] * io.DisplaySize.x, l[3] * io.DisplaySize.y);
    pv.display = io.DisplaySize;
    ImDrawList* dl = ImGui::GetForegroundDrawList();
    travel_tabs::DrawTabs(dl, pv, font, io.DisplaySize.y / 1080.0f);
    ImVec4 drawn = Bounds(dl);
    ImGui::EndFrame();
    std::printf("%s %s travel page %s: drawn %.0f,%.0f-%.0f,%.0f in %.0fx%.0f (%zu rows)\n", what, HostName(host), page,
                drawn.x, drawn.y, drawn.z, drawn.w, v.bufferW, v.bufferH, pv.rows.size());
    CHECK(drawn.z > drawn.x);
    CHECK(Inside(drawn, v.bufferW, v.bufferH));
}

// The built-in panel: a button drawn in buffer pixels, the mouse queued in client pixels as WM_MOUSEMOVE /
// WM_LBUTTONDOWN bring it (and as the backend's GetCursorPos fallback does).
static void CheckPanelClick(const ViewScale& v, const char* what) {
    ImGuiIO& io = ImGui::GetIO();
    const ImVec2 at(v.bufferW * 0.5f - 100, v.bufferH * 0.5f - 30), size(200, 60);
    // The button's middle, as the window sees it.
    const float cx = v.ClientX(at.x + size.x * 0.5f), cy = v.ClientY(at.y + size.y * 0.5f);
    unsigned mouseId = 0;
    bool hovered = false, clicked = false;
    ImVec2 seen;
    for (int frame = 0; frame < 6; frame++) {
        if (frame == 1) io.AddMousePosEvent(cx, cy);
        if (frame == 2) io.AddMouseButtonEvent(0, true);
        if (frame == 3) io.AddMouseButtonEvent(0, false);
        BeginFrame(v, mouseId);
        ImGui::SetNextWindowPos(at);
        ImGui::SetNextWindowSize(size);
        ImGui::Begin("##panel", nullptr, ImGuiWindowFlags_NoDecoration | ImGuiWindowFlags_NoSavedSettings);
        ImGui::SetCursorScreenPos(at);
        if (ImGui::Button("Travel", size)) clicked = true;
        if (ImGui::IsItemHovered()) hovered = true;
        ImGui::End();
        seen = io.MousePos;
        ImGui::EndFrame();
    }
    std::printf("%s panel: click at client %.0f,%.0f -> mouse %.0f,%.0f (button %.0f,%.0f-%.0f,%.0f): hovered %d, clicked %d\n",
                what, cx, cy, seen.x, seen.y, at.x, at.y, at.x + size.x, at.y + size.y, hovered, clicked);
    CHECK(hovered);
    CHECK(clicked);
    CHECK(std::abs(seen.x - (at.x + size.x * 0.5f)) < 1 && std::abs(seen.y - (at.y + size.y * 0.5f)) < 1);
    // Leaving the window is not scaled into a position.
    io.AddMousePosEvent(-FLT_MAX, -FLT_MAX);
    BeginFrame(v, mouseId);
    CHECK(!ImGui::IsMousePosValid());
    ImGui::EndFrame();
}

// Events ImGui leaves queued for the next frame are moved once only.
static void CheckOnce() {
    ViewScale v{2560, 1440, 1920, 1080};
    ImGuiIO& io = ImGui::GetIO();
    unsigned mouseId = 0;
    io.AddMousePosEvent(1280, 720);
    MapQueuedMouse(v, mouseId);
    MapQueuedMouse(v, mouseId);
    io.DeltaTime = 1.0f / 60;
    io.DisplaySize = ImVec2(1920, 1080);
    ImGui::NewFrame();
    CHECK(std::abs(io.MousePos.x - 960) < 0.5f && std::abs(io.MousePos.y - 540) < 0.5f);
    ImGui::EndFrame();
}

int main(int argc, char** argv) {
    g_fontPath = argc > 1 ? argv[1] : nullptr;
    ImGui::CreateContext();
    ImGuiIO& io = ImGui::GetIO();
    io.IniFilename = nullptr;
    ImFont* font = g_fontPath ? io.Fonts->AddFontFromFileTTF(g_fontPath, 60.0f) : nullptr;
    if (!font) {
        ImFontConfig cfg;
        cfg.SizePixels = 30.0f;
        font = io.Fonts->AddFontDefault(&cfg);
    }
    unsigned char* px;
    int w, h;
    io.Fonts->GetTexDataAsRGBA32(&px, &w, &h);

    overlay::Model model = Sample();
    const struct {
        ViewScale v;
        const char* what;
    } cases[] = {
        {{2560, 1440, 1920, 1080}, "1920x1080 in 2560x1440"},
        {{1920, 1080, 1920, 1080}, "1920x1080 in 1920x1080"},
        {{2560, 1440, 2560, 1440}, "2560x1440 in 2560x1440"},
        {{2562, 1440, 1280, 720}, "1280x720 in 2562x1440"},
    };
    for (const auto& c : cases) {
        for (GameId g : {GameId::Ds3, GameId::Dsr, GameId::Ds2}) {
            PlateResult r = CheckPlate(g, c.v, font, c.what);
            // Same fractions of the buffer as when buffer and window agree.
            ViewScale same{c.v.bufferW, c.v.bufferH, c.v.bufferW, c.v.bufferH};
            PlateResult s = CheckPlate(g, same, font, "  (same)");
            CHECK(std::abs(r.rect.x - s.rect.x) < 0.5f && std::abs(r.rect.y - s.rect.y) < 0.5f &&
                  std::abs(r.rect.z - s.rect.z) < 0.5f && std::abs(r.rect.w - s.rect.w) < 0.5f);
            for (const char* page : {"dsr", "ds2", "ds3"})
                if (std::string(page) != HostName(g)) CheckTravel(g, page, c.v, font, model, c.what);
        }
        CheckPanelClick(c.v, c.what);
    }
    CheckOnce();
    ImGui::DestroyContext();
    std::printf(g_failed ? "%d check(s) failed\n" : "all passed\n", g_failed);
    return g_failed ? 1 : 0;
}
