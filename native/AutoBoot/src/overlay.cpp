#include "overlay.h"

#include <d3d11.h>
#include <dxgi.h>
#include <MinHook.h>
#include <atomic>
#include <cstdio>
#include <mutex>
#include <string>

#include "gamecalls.h"
#include "gamegate.h"
#include "minimap.h"
#include "games.h"
#include "imgui.h"
#include "imgui_impl_dx11.h"
#include "imgui_impl_win32.h"
#include "input.h"
#include "log.h"
#include "overlay_model.h"
#include "pipe.h"

extern IMGUI_IMPL_API LRESULT ImGui_ImplWin32_WndProcHandler(HWND hWnd, UINT msg, WPARAM wParam, LPARAM lParam);

namespace autoboot {
namespace overlay {

// ---------------------------------------------------------------------------------------------
// Settings ([overlay] in dscboot.ini)

struct Config {
    bool enabled = false;
    bool toast = true;
    UINT hotkey = VK_F1;
    UINT learnKey = VK_F2;  // "I am resting now": adds the current animation to the seated set
    WORD padButton = 0x0020;  // BACK / View
    std::string restAnims;
    DWORD restLeaveMs = 750;
    bool logAnims = true;
    std::wstring pipeName = L"\\\\.\\pipe\\DSCollection.Overlay";
    std::wstring fontDir;  // the launcher's Assets\Fonts
    // "auto": F1 shows the launcher itself over the game when it can, else the built-in panel.
    // "panel": always the built-in panel.
    std::string mode = "auto";
    bool borderless = true;  // turn a windowed game into a borderless one so the launcher can sit on top
};

static std::string IniString(const wchar_t* key, const char* fallback) {
    wchar_t buf[512];
    std::wstring wfallback(fallback, fallback + strlen(fallback));
    GetPrivateProfileStringW(L"overlay", key, wfallback.c_str(), buf, 512, SiblingPath(L"dscboot.ini").c_str());
    std::string out;
    for (wchar_t* p = buf; *p; p++) out.push_back(static_cast<char>(*p));
    return out;
}

static DWORD IniInt(const wchar_t* key, DWORD fallback) {
    return GetPrivateProfileIntW(L"overlay", key, static_cast<INT>(fallback), SiblingPath(L"dscboot.ini").c_str());
}

static UINT ParseHotkey(const std::string& name) {
    if (name.size() >= 2 && (name[0] == 'F' || name[0] == 'f')) {
        int n = atoi(name.c_str() + 1);
        if (n >= 1 && n <= 12) return VK_F1 + n - 1;
    }
    WORD vk = keyboard::ParseKey(name);
    return vk ? vk : VK_F1;
}

static Config LoadConfig() {
    Config c;
    c.enabled = IniInt(L"enabled", 0) != 0;
    c.toast = IniInt(L"toast", 1) != 0;
    c.hotkey = ParseHotkey(IniString(L"hotkey", "F1"));
    c.learnKey = ParseHotkey(IniString(L"learn_hotkey", "F2"));
    WORD pad = xinput::ParseButton(IniString(L"pad_button", "BACK"));
    if (pad) c.padButton = pad;
    // DS3's bonfire sit, idle and stand animations are not confirmed yet: the 68000s are a
    // guess (ledger row 4). The log lists every animation id so one rest settles it.
    c.restAnims = IniString(L"rest_anims", "68000-68999");
    c.restLeaveMs = IniInt(L"rest_leave_ms", c.restLeaveMs);
    c.logAnims = IniInt(L"log_anims", 1) != 0;
    std::string pipe = IniString(L"pipe", "");
    if (!pipe.empty()) c.pipeName = std::wstring(pipe.begin(), pipe.end());
    wchar_t dir[MAX_PATH] = {};
    GetPrivateProfileStringW(L"overlay", L"font_dir", L"", dir, MAX_PATH, SiblingPath(L"dscboot.ini").c_str());
    c.fontDir = dir;
    c.mode = IniString(L"mode", "auto");
    c.borderless = IniInt(L"borderless", 1) != 0;
    return c;
}

static Config g_config;
static std::atomic<bool> g_configLoaded{false};

// The overlay thread also runs for the minimap alone ([minimap] enabled=1, [overlay] off):
// then F1 and the panel stay off.
bool Enabled() {
    if (!g_configLoaded.exchange(true)) g_config = LoadConfig();
    return g_config.enabled || minimap::Enabled();
}

// ---------------------------------------------------------------------------------------------
// Shared state. The overlay thread writes the model and rest state; the render thread draws.

static GameId g_game = GameId::Unknown;
static std::mutex g_modelMutex;
static Model* g_model = nullptr;
static std::atomic<bool> g_resting{false};
static std::atomic<bool> g_open{false};
static std::atomic<bool> g_pendingTravelMenu{false};
static std::atomic<bool> g_travelling{false};      // cross-game travel requested
static std::atomic<bool> g_waitingForTitle{false};  // quit to title issued
static std::string g_travelTarget;                  // shown on the "Travelling" screen
static std::atomic<bool> g_inWorld{false};          // the player reached the world once (boot is over)
static std::atomic<bool> g_launcherShown{false};   // open, and the launcher window is the overlay
static std::atomic<bool> g_launcherTookFocus{false};
static ULONGLONG g_launcherShownAt = 0;
static std::atomic<int> g_windowed{-1};             // swap chain windowed: 1, exclusive fullscreen: 0
static std::string g_toastText;  // under g_modelMutex
static ULONGLONG g_toastUntil = 0;

static void SendHello() {
    pipe::Send({"hello", GameName(g_game), std::to_string(GetCurrentProcessId()),
                calls::Ready() ? "travel,quit" : ""});
    pipe::Send({"rest", g_resting ? "1" : "0"});
}

// ---------------------------------------------------------------------------------------------
// D3D11 hooks

using PresentFn = HRESULT(STDMETHODCALLTYPE*)(IDXGISwapChain*, UINT, UINT);
using ResizeBuffersFn = HRESULT(STDMETHODCALLTYPE*)(IDXGISwapChain*, UINT, UINT, UINT, DXGI_FORMAT, UINT);

static PresentFn g_present = nullptr;
static ResizeBuffersFn g_resize = nullptr;
static ID3D11Device* g_device = nullptr;
static ID3D11DeviceContext* g_context = nullptr;
static ID3D11RenderTargetView* g_rtv = nullptr;
static HWND g_hwnd = nullptr;
static WNDPROC g_wndProc = nullptr;
static bool g_imguiReady = false;
static bool g_imguiFailed = false;
static IDXGISwapChain* g_swapChain = nullptr;

static bool IsInputMessage(UINT msg) {
    return (msg >= WM_KEYFIRST && msg <= WM_KEYLAST) || (msg >= WM_MOUSEFIRST && msg <= WM_MOUSELAST) ||
           msg == WM_INPUT;
}

static LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    if (g_open && g_imguiReady) {
        ImGui_ImplWin32_WndProcHandler(hwnd, msg, wp, lp);
        // The game must not see keys or the mouse while the panel has them.
        if (IsInputMessage(msg)) return msg == WM_INPUT ? DefWindowProcW(hwnd, msg, wp, lp) : 0;
    }
    return CallWindowProcW(g_wndProc, hwnd, msg, wp, lp);
}

static void CreateTarget(IDXGISwapChain* chain) {
    ID3D11Texture2D* back = nullptr;
    if (SUCCEEDED(chain->GetBuffer(0, __uuidof(ID3D11Texture2D), reinterpret_cast<void**>(&back))) && back) {
        g_device->CreateRenderTargetView(back, nullptr, &g_rtv);
        back->Release();
    }
}

static ImVec4 Hex(unsigned rgb, float a = 1.0f) {
    return ImVec4(((rgb >> 16) & 0xFF) / 255.0f, ((rgb >> 8) & 0xFF) / 255.0f, (rgb & 0xFF) / 255.0f, a);
}

// The launcher's look (LauncherTheme.cs, WorldStyle.cs): warm near-black panels, bone text,
// gold accents, a per-world ember glow, nearly square corners.
static const unsigned kText = 0xD8D0C0, kDim = 0x8F8676, kBone = 0xE8DCC4, kGold = 0xC9A55C, kGoldDim = 0x6E5A33;

static unsigned EmberFor(const std::string& game) {
    if (game == "ds2") return 0xFFAD55;
    if (game == "dsr") return 0xFF7A30;
    return 0xFF8A3C;
}

static ImFont* g_bodyFont = nullptr;
static ImFont* g_titleFont = nullptr;  // Cinzel: titles, tabs, game names

static void ApplyStyle() {
    ImGuiStyle& s = ImGui::GetStyle();
    ImGui::StyleColorsDark(&s);
    s.WindowRounding = 2.0f;
    s.ChildRounding = 2.0f;
    s.PopupRounding = 2.0f;
    s.FrameRounding = 1.0f;
    s.GrabRounding = 1.0f;
    s.TabRounding = 1.0f;
    s.WindowBorderSize = 1.0f;
    s.PopupBorderSize = 1.0f;
    s.WindowPadding = ImVec2(18, 18);
    s.FramePadding = ImVec2(10, 5);
    s.ItemSpacing = ImVec2(10, 7);
    ImVec4 gold = Hex(kGold);
    ImVec4* c = s.Colors;
    c[ImGuiCol_WindowBg] = ImVec4(18 / 255.0f, 16 / 255.0f, 13 / 255.0f, 0.92f);
    c[ImGuiCol_ChildBg] = ImVec4(0, 0, 0, 0);
    c[ImGuiCol_PopupBg] = ImVec4(18 / 255.0f, 16 / 255.0f, 13 / 255.0f, 0.97f);
    c[ImGuiCol_Border] = ImVec4(217 / 255.0f, 184 / 255.0f, 128 / 255.0f, 0.16f);
    c[ImGuiCol_Separator] = ImVec4(217 / 255.0f, 184 / 255.0f, 128 / 255.0f, 0.16f);
    c[ImGuiCol_Text] = Hex(kText);
    c[ImGuiCol_TextDisabled] = Hex(kDim);
    c[ImGuiCol_Header] = Hex(kGoldDim, 0.35f);
    c[ImGuiCol_HeaderHovered] = Hex(kGoldDim, 0.55f);
    c[ImGuiCol_HeaderActive] = Hex(kGoldDim, 0.8f);
    c[ImGuiCol_Button] = Hex(kGoldDim, 0.45f);
    c[ImGuiCol_ButtonHovered] = Hex(kGoldDim, 0.75f);
    c[ImGuiCol_ButtonActive] = Hex(kGold, 0.6f);
    c[ImGuiCol_Tab] = ImVec4(0, 0, 0, 0);
    c[ImGuiCol_TabHovered] = Hex(kGoldDim, 0.5f);
    c[ImGuiCol_TabSelected] = Hex(kGoldDim, 0.35f);
    c[ImGuiCol_TabSelectedOverline] = gold;
    c[ImGuiCol_TabDimmedSelected] = Hex(kGoldDim, 0.25f);
    c[ImGuiCol_NavCursor] = gold;
    c[ImGuiCol_TitleBg] = Hex(0x0B0A09);
    c[ImGuiCol_TitleBgActive] = Hex(0x0B0A09);
    c[ImGuiCol_ModalWindowDimBg] = Hex(0x0B0A09, 0.6f);
    c[ImGuiCol_CheckMark] = gold;
    c[ImGuiCol_ScrollbarGrab] = Hex(kGoldDim, 0.6f);
}

static void PushTitleFont() { ImGui::PushFont(g_titleFont ? g_titleFont : ImGui::GetFont()); }

// A thin gold rule that fades at both ends, with a small diamond in the middle.
static void Rule() {
    ImDrawList* dl = ImGui::GetWindowDrawList();
    ImVec2 p = ImGui::GetCursorScreenPos();
    float w = ImGui::GetContentRegionAvail().x, y = p.y + 6, mid = p.x + w * 0.5f;
    ImU32 clear = ImGui::ColorConvertFloat4ToU32(Hex(kGold, 0.0f));
    ImU32 line = ImGui::ColorConvertFloat4ToU32(Hex(kGold, 0.45f));
    dl->AddRectFilledMultiColor(ImVec2(p.x, y), ImVec2(mid - 8, y + 1), clear, line, line, clear);
    dl->AddRectFilledMultiColor(ImVec2(mid + 8, y), ImVec2(p.x + w, y + 1), line, clear, clear, line);
    dl->AddQuadFilled(ImVec2(mid, y - 4), ImVec2(mid + 4, y), ImVec2(mid, y + 4), ImVec2(mid - 4, y),
                      ImGui::ColorConvertFloat4ToU32(Hex(kGold)));
    ImGui::Dummy(ImVec2(w, 13));
}

// Fonts: the launcher's EB Garamond and Cinzel (font_dir, written by the launcher), else Segoe UI.
static void LoadFonts(ImGuiIO& io, float scale) {
    auto add = [&](const std::wstring& path, float px) -> ImFont* {
        if (path.empty() || GetFileAttributesW(path.c_str()) == INVALID_FILE_ATTRIBUTES) return nullptr;
        char utf8[MAX_PATH * 3];
        WideCharToMultiByte(CP_UTF8, 0, path.c_str(), -1, utf8, sizeof(utf8), nullptr, nullptr);
        return io.Fonts->AddFontFromFileTTF(utf8, px * scale);
    };
    std::wstring dir = g_config.fontDir;
    if (!dir.empty()) {
        g_bodyFont = add(dir + L"\\EBGaramond.ttf", 23.0f);
        g_titleFont = add(dir + L"\\Cinzel.ttf", 19.0f);
    }
    if (!g_bodyFont) {
        wchar_t win[MAX_PATH];
        GetWindowsDirectoryW(win, MAX_PATH);
        g_bodyFont = add(std::wstring(win) + L"\\Fonts\\segoeui.ttf", 20.0f);
    }
    if (!g_bodyFont) {
        ImFontConfig cfg;
        cfg.SizePixels = 13.0f * scale;
        g_bodyFont = io.Fonts->AddFontDefault(&cfg);
    }
    io.FontDefault = g_bodyFont;
    Log("overlay: fonts %s", g_titleFont ? "launcher (EB Garamond, Cinzel)" : "fallback");
}

static bool InitImGui(IDXGISwapChain* chain) {
    DXGI_SWAP_CHAIN_DESC desc{};
    if (FAILED(chain->GetDesc(&desc)) || !desc.OutputWindow) return false;
    if (FAILED(chain->GetDevice(__uuidof(ID3D11Device), reinterpret_cast<void**>(&g_device))) || !g_device) return false;
    g_device->GetImmediateContext(&g_context);
    g_hwnd = desc.OutputWindow;
    g_swapChain = chain;

    IMGUI_CHECKVERSION();
    ImGui::CreateContext();
    ImGuiIO& io = ImGui::GetIO();
    io.IniFilename = nullptr;  // nothing written next to the game
    io.LogFilename = nullptr;
    io.ConfigFlags |= ImGuiConfigFlags_NavEnableKeyboard | ImGuiConfigFlags_NavEnableGamepad;
    io.BackendFlags |= ImGuiBackendFlags_HasGamepad;

    // Size the text to the game's resolution: 20 px at 1080p.
    RECT rc{};
    GetClientRect(g_hwnd, &rc);
    float scale = rc.bottom > 0 ? rc.bottom / 1080.0f : 1.0f;
    if (scale < 0.8f) scale = 0.8f;
    LoadFonts(io, scale);
    ApplyStyle();
    ImGui::GetStyle().ScaleAllSizes(scale);

    if (!ImGui_ImplWin32_Init(g_hwnd) || !ImGui_ImplDX11_Init(g_device, g_context)) return false;
    g_wndProc = reinterpret_cast<WNDPROC>(SetWindowLongPtrW(g_hwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(WndProc)));
    CreateTarget(chain);
    Log("overlay: drawing on hwnd=%p (%ldx%ld), font scale %.2f", g_hwnd, rc.right, rc.bottom, scale);
    return true;
}

// Real pad into ImGui's gamepad navigation (the Win32 backend's own XInput polling is off:
// it would read the blocked state).
static void FeedPad(ImGuiIO& io, const xinput::Pad& pad) {
    struct Map { WORD bit; ImGuiKey key; } map[] = {
        {0x1000, ImGuiKey_GamepadFaceDown}, {0x2000, ImGuiKey_GamepadFaceRight},
        {0x4000, ImGuiKey_GamepadFaceLeft}, {0x8000, ImGuiKey_GamepadFaceUp},
        {0x0001, ImGuiKey_GamepadDpadUp},   {0x0002, ImGuiKey_GamepadDpadDown},
        {0x0004, ImGuiKey_GamepadDpadLeft}, {0x0008, ImGuiKey_GamepadDpadRight},
        {0x0100, ImGuiKey_GamepadL1},       {0x0200, ImGuiKey_GamepadR1},
        {0x0010, ImGuiKey_GamepadStart},    {0x0020, ImGuiKey_GamepadBack},
    };
    for (auto& m : map) io.AddKeyEvent(m.key, pad.connected && (pad.buttons & m.bit));
    auto axis = [&](ImGuiKey key, float v, float dead) {
        float a = v > dead ? (v - dead) / (1.0f - dead) : 0.0f;
        io.AddKeyAnalogEvent(key, a > 0.0f, a);
    };
    const float dead = 0.3f;
    axis(ImGuiKey_GamepadLStickUp, pad.ly / 32767.0f, dead);
    axis(ImGuiKey_GamepadLStickDown, -pad.ly / 32768.0f, dead);
    axis(ImGuiKey_GamepadLStickLeft, -pad.lx / 32768.0f, dead);
    axis(ImGuiKey_GamepadLStickRight, pad.lx / 32767.0f, dead);
}

// The launcher can be the overlay when it said so, is linked, and the game is not in exclusive
// fullscreen (nothing can be drawn over that but the game itself).
static bool UseLauncher(unsigned long* pid) {
    if (g_config.mode == "panel" || !pipe::Connected() || g_windowed != 1 || !g_hwnd) return false;
    std::lock_guard<std::mutex> lock(g_modelMutex);
    if (!g_model || !g_model->LauncherOverlay()) return false;
    *pid = g_model->LauncherPid();
    return true;
}

static void SetOpen(bool open) {
    if (g_open.exchange(open) == open) return;
    xinput::SetBlockGame(open);
    gamegate::SetClosed(open);
    unsigned long launcherPid = 0;
    if (open && UseLauncher(&launcherPid)) {
        // The launcher raises its own window over ours: let it take the foreground.
        AllowSetForegroundWindow(launcherPid);
        RECT r{};
        GetWindowRect(g_hwnd, &r);
        g_launcherTookFocus = false;
        g_launcherShownAt = GetTickCount64();
        g_launcherShown = true;
        pipe::Send({"overlay", "open", "launcher", std::to_string(r.left), std::to_string(r.top),
                    std::to_string(r.right - r.left), std::to_string(r.bottom - r.top),
                    std::to_string(reinterpret_cast<uintptr_t>(g_hwnd))});
        Log("overlay: opened (launcher window over the game, %ldx%ld at %ld,%ld)", r.right - r.left,
            r.bottom - r.top, r.left, r.top);
        return;
    }
    if (!open && g_launcherShown.exchange(false)) {
        pipe::Send({"overlay", "closed"});
        if (g_hwnd) SetForegroundWindow(g_hwnd);  // the launcher allowed this before it let go
        Log("overlay: closed (back to the game from the launcher)");
        return;
    }
    if (open && g_hwnd) {
        // Start the free cursor in the middle of the panel.
        RECT rc{};
        GetClientRect(g_hwnd, &rc);
        POINT mid{rc.right / 2, rc.bottom / 2};
        ClientToScreen(g_hwnd, &mid);
        SetCursorPos(mid.x, mid.y);
    }
    pipe::Send({"overlay", open ? "open" : "closed"});
    Log("overlay: %s", open ? "opened" : "closed");
}

static void DrawToast(const Model& model) {
    ImGuiIO& io = ImGui::GetIO();
    float top = minimap::BottomEdge(io.DisplaySize.y);
    ImGui::SetNextWindowPos(ImVec2(io.DisplaySize.x - 24, top > 0 ? top + 8 : 24), ImGuiCond_Always, ImVec2(1, 0));
    ImGui::SetNextWindowBgAlpha(0.85f);
    ImGuiWindowFlags flags = ImGuiWindowFlags_NoDecoration | ImGuiWindowFlags_AlwaysAutoResize |
                             ImGuiWindowFlags_NoInputs | ImGuiWindowFlags_NoNav | ImGuiWindowFlags_NoFocusOnAppearing;
    if (ImGui::Begin("##collection-toast", nullptr, flags)) {
        PushTitleFont();
        ImGui::TextColored(Hex(EmberFor(model.CurrentGame())), "DARK SOULS COLLECTION");
        ImGui::PopFont();
        const Character& ch = model.CurrentCharacter();
        if (ch.known) ImGui::Text("%s   Level %d", ch.name.c_str(), ch.level);
        if (!g_toastText.empty() && GetTickCount64() < g_toastUntil) ImGui::TextUnformatted(g_toastText.c_str());
        ImGui::TextDisabled("F1 or View: travel and Collection");
    }
    ImGui::End();
}

static std::string g_confirmGame, g_confirmName;
static int g_confirmId = 0;

static void DrawTravelTab(const Model& model) {
    bool linked = pipe::Connected();
    bool canTravelHere = calls::Ready();
    if (!linked)
        ImGui::TextDisabled("The Collection launcher is not running: travel within this game only.");

    for (const auto& group : model.Grouped()) {
        std::string header = std::string(GameTitle(group.game)) + (group.current ? "  (this game)" : "");
        ImGui::PushStyleColor(ImGuiCol_Text, Hex(EmberFor(group.game)));
        PushTitleFont();
        bool openGroup = ImGui::CollapsingHeader((header + "##" + group.game).c_str(),
                                                 group.current ? ImGuiTreeNodeFlags_DefaultOpen : 0);
        ImGui::PopFont();
        ImGui::PopStyleColor();
        if (!openGroup) continue;
        ImGui::Indent();
        if (group.current) {
            ImGui::BeginDisabled(!canTravelHere);
            if (ImGui::Button("Open the Travel menu")) {
                g_pendingTravelMenu = true;
                SetOpen(false);
            }
            ImGui::EndDisabled();
            if (!canTravelHere) {
                ImGui::SameLine();
                ImGui::TextDisabled("not available for this game build (see dscboot.log)");
            }
        }
        for (const auto& area : group.areas) {
            const Character& ch = model.CurrentCharacter();
            bool harder = ch.tier && area.tier && area.tier > ch.tier;
            char label[256];
            if (area.tier) snprintf(label, sizeof(label), "%s   tier %d%s", area.area.c_str(), area.tier, harder ? "  (above your tier)" : "");
            else snprintf(label, sizeof(label), "%s", area.area.c_str());
            ImGui::TextDisabled("%s", label);
            for (const Destination* d : area.bonfires) {
                ImGui::PushID(d->id);
                ImGui::PushID(d->game.c_str());
                bool clicked = ImGui::Selectable(d->name.c_str(), false, 0, ImVec2(0, 0));
                ImGui::PopID();
                ImGui::PopID();
                if (!clicked) continue;
                if (group.current) {
                    // The game's own menu does the warp and keeps unlit bonfires locked.
                    if (canTravelHere) {
                        g_pendingTravelMenu = true;
                        SetOpen(false);
                    }
                } else if (linked) {
                    g_confirmGame = d->game;
                    g_confirmName = d->name;
                    g_confirmId = d->id;
                    ImGui::OpenPopup("Travel to another game");
                }
            }
        }
        ImGui::Unindent();
    }

    if (ImGui::BeginPopupModal("Travel to another game", nullptr, ImGuiWindowFlags_AlwaysAutoResize)) {
        ImGui::Text("Leave %s for %s in %s?", GameShortTitle(model.CurrentGame()), g_confirmName.c_str(),
                    GameShortTitle(g_confirmGame));
        ImGui::TextDisabled("The game saves and closes, your character is carried over, and %s starts at that bonfire.",
                            GameShortTitle(g_confirmGame));
        if (ImGui::Button("Travel")) {
            pipe::Send({"travel", g_confirmGame, std::to_string(g_confirmId)});
            g_travelTarget = g_confirmName + ", " + GameShortTitle(g_confirmGame);
            g_travelling = true;
            Log("overlay: travel requested to %s %d", g_confirmGame.c_str(), g_confirmId);
            ImGui::CloseCurrentPopup();
        }
        ImGui::SameLine();
        if (ImGui::Button("Stay")) ImGui::CloseCurrentPopup();
        ImGui::EndPopup();
    }
}

static void DrawCharacterTab(const Model& model) {
    const Character& ch = model.CurrentCharacter();
    if (!ch.known) {
        ImGui::TextDisabled("Open the Collection launcher to see the shared character here.");
        return;
    }
    PushTitleFont();
    ImGui::TextColored(Hex(kBone), "%s", ch.name.c_str());
    ImGui::PopFont();
    ImGui::Text("Level %d", ch.level);
    if (ch.tier) ImGui::TextDisabled("Suited to tier %d areas", ch.tier);
    Rule();
    for (auto& line : ch.lines) ImGui::TextUnformatted(line.c_str());
}

static void DrawCollectionTab() {
    bool linked = pipe::Connected();
    ImGui::TextWrapped("Opens the full Collection launcher over the game. Changes to your loadout are applied the next "
                       "time you travel or quit.");
    ImGui::BeginDisabled(!linked);
    if (ImGui::Button("Open the Collection launcher")) {
        pipe::Send({"open_launcher"});
        SetOpen(false);
    }
    ImGui::SameLine();
    // The wiki and lore live in the launcher; this opens it on its Codex page.
    if (ImGui::Button("Open the Codex")) {
        pipe::Send({"open_codex", ""});
        SetOpen(false);
    }
    ImGui::EndDisabled();
    if (!linked) ImGui::TextDisabled("The launcher is not running.");
}

static void DrawPanel(const Model& model) {
    ImGuiIO& io = ImGui::GetIO();
    ImGui::GetBackgroundDrawList()->AddRectFilled(ImVec2(0, 0), io.DisplaySize, IM_COL32(0, 0, 0, 120));
    ImVec2 size(io.DisplaySize.x * 0.46f, io.DisplaySize.y * 0.7f);
    ImGui::SetNextWindowSize(size, ImGuiCond_Always);
    ImGui::SetNextWindowPos(ImVec2(io.DisplaySize.x * 0.5f, io.DisplaySize.y * 0.5f), ImGuiCond_Always, ImVec2(0.5f, 0.5f));
    ImGuiWindowFlags flags = ImGuiWindowFlags_NoCollapse | ImGuiWindowFlags_NoResize | ImGuiWindowFlags_NoMove |
                             ImGuiWindowFlags_NoTitleBar;
    if (ImGui::Begin("##collection-panel", nullptr, flags)) {
        PushTitleFont();
        ImGui::TextColored(Hex(EmberFor(model.CurrentGame())), "DARK SOULS COLLECTION");
        ImGui::PopFont();
        if (!g_travelling) {
            ImGui::SameLine(ImGui::GetContentRegionAvail().x - ImGui::CalcTextSize("F1 / B to close").x + ImGui::GetCursorPosX() - 8);
            ImGui::TextDisabled("F1 / B to close");
        }
        Rule();
        if (g_travelling) {
            ImGui::Spacing();
            ImGui::TextColored(Hex(kBone), "Travelling to %s", g_travelTarget.c_str());
            ImGui::TextDisabled(g_waitingForTitle ? "Saving and returning to the title screen..."
                                                  : "Waiting for the launcher...");
        } else if (ImGui::BeginTabBar("tabs")) {
            PushTitleFont();
            bool tabTravel = ImGui::BeginTabItem("TRAVEL");
            ImGui::PopFont();
            if (tabTravel) {
                ImGui::BeginChild("travel-list");
                DrawTravelTab(model);
                ImGui::EndChild();
                ImGui::EndTabItem();
            }
            PushTitleFont();
            bool tabCharacter = ImGui::BeginTabItem("CHARACTER");
            ImGui::PopFont();
            if (tabCharacter) {
                DrawCharacterTab(model);
                ImGui::EndTabItem();
            }
            PushTitleFont();
            bool tabCollection = ImGui::BeginTabItem("COLLECTION");
            ImGui::PopFont();
            if (tabCollection) {
                DrawCollectionTab();
                ImGui::EndTabItem();
            }
            ImGui::EndTabBar();
        }
    }
    ImGui::End();
}

static bool g_lastHotkey = false;
static bool g_lastLearnKey = false;
static std::atomic<bool> g_learnRequest{false};  // set on the render thread, done on the overlay thread
static WORD g_lastPadButtons = 0;

static void HandleToggles() {
    bool focus = keyboard::GameHasFocus();
    bool hotkey = focus && (GetAsyncKeyState(static_cast<int>(g_config.hotkey)) & 0x8000);
    bool hotkeyEdge = hotkey && !g_lastHotkey;
    g_lastHotkey = hotkey;
    // Polled every frame like F1, so a quick tap is not missed.
    bool learn = focus && (GetAsyncKeyState(static_cast<int>(g_config.learnKey)) & 0x8000);
    if (learn && !g_lastLearnKey && !g_open) g_learnRequest = true;
    g_lastLearnKey = learn;

    xinput::Pad pad = xinput::LastRealPad();
    WORD pressed = pad.connected ? pad.buttons & ~g_lastPadButtons : 0;
    g_lastPadButtons = pad.connected ? pad.buttons : 0;

    if (g_open) {
        bool popup = ImGui::IsPopupOpen("", ImGuiPopupFlags_AnyPopupId);
        bool escape = focus && (GetAsyncKeyState(VK_ESCAPE) & 0x8000);
        if (hotkeyEdge || (pressed & g_config.padButton) || (!popup && ((pressed & 0x2000) || escape)))
            if (!g_travelling) SetOpen(false);
    } else {
        // F1 anywhere in the world; View only while seated, so it keeps its normal job elsewhere.
        if (hotkeyEdge || (g_resting && (pressed & g_config.padButton))) SetOpen(true);
    }
}

static HRESULT STDMETHODCALLTYPE PresentHook(IDXGISwapChain* chain, UINT sync, UINT flags) {
    if (!g_imguiReady && !g_imguiFailed) {
        g_imguiReady = InitImGui(chain);
        if (!g_imguiReady) {
            g_imguiFailed = true;
            Log("overlay: ImGui init failed; overlay off");
        }
    }
    if (g_imguiReady && chain == g_swapChain) {
        if (g_pendingTravelMenu.exchange(false)) {
            bool ok = calls::OpenTravelMenu();
            Log("overlay: Travel menu %s", ok ? "opened" : "not available");
        }
        static unsigned frame = 0;
        if (frame++ % 120 == 0) {
            BOOL fullscreen = FALSE;
            if (SUCCEEDED(chain->GetFullscreenState(&fullscreen, nullptr))) {
                int windowed = fullscreen ? 0 : 1;
                if (g_windowed.exchange(windowed) != windowed)
                    Log("overlay: game is %s", windowed ? "windowed" : "in exclusive fullscreen (built-in panel only)");
            }
        }
        if (g_launcherShown) {
            // The launcher has the foreground while it is the overlay. Coming back to the game
            // (alt-tab, a click past the launcher) closes it; so does a launcher that never shows.
            HWND fg = GetForegroundWindow();
            if (fg && fg != g_hwnd) g_launcherTookFocus = true;
            else if (g_launcherTookFocus) SetOpen(false);
            else if (GetTickCount64() - g_launcherShownAt > 3000) {
                Log("overlay: the launcher did not come up; using the built-in panel");
                g_launcherShown = false;
                pipe::Send({"overlay", "closed"});
                {
                    std::lock_guard<std::mutex> lock(g_modelMutex);
                    if (g_model) g_model->ForgetLauncher();
                }
                g_open = false;
                SetOpen(true);
            }
        } else if (g_config.enabled && g_inWorld) {
            HandleToggles();
        }
        minimap::HandleHotkey(keyboard::GameHasFocus());
        bool toast = g_config.toast && g_resting && !g_open;
        bool panel = g_open && !g_launcherShown;
        bool hud = minimap::Visible() && !g_open && !g_travelling;
        if (panel || toast || g_travelling || hud) {
            if (!g_rtv) CreateTarget(chain);
            ImGuiIO& io = ImGui::GetIO();
            io.MouseDrawCursor = panel;
            FeedPad(io, panel ? xinput::LastRealPad() : xinput::Pad{});
            ImGui_ImplDX11_NewFrame();
            ImGui_ImplWin32_NewFrame();
            ImGui::NewFrame();
            {
                std::lock_guard<std::mutex> lock(g_modelMutex);
                if (panel || g_travelling) DrawPanel(*g_model);
                else if (toast) DrawToast(*g_model);
            }
            if (hud) {
                ImGui::PushFont(g_bodyFont ? g_bodyFont : ImGui::GetFont());
                minimap::Draw(g_device);
                ImGui::PopFont();
            }
            ImGui::Render();
            ID3D11RenderTargetView* oldRtv = nullptr;
            ID3D11DepthStencilView* oldDsv = nullptr;
            g_context->OMGetRenderTargets(1, &oldRtv, &oldDsv);
            g_context->OMSetRenderTargets(1, &g_rtv, nullptr);
            ImGui_ImplDX11_RenderDrawData(ImGui::GetDrawData());
            g_context->OMSetRenderTargets(1, &oldRtv, oldDsv);
            if (oldRtv) oldRtv->Release();
            if (oldDsv) oldDsv->Release();
        }
    }
    return g_present(chain, sync, flags);
}

static HRESULT STDMETHODCALLTYPE ResizeHook(IDXGISwapChain* chain, UINT count, UINT w, UINT h, DXGI_FORMAT format,
                                            UINT flags) {
    if (chain == g_swapChain && g_rtv) {
        g_rtv->Release();
        g_rtv = nullptr;
    }
    return g_resize(chain, count, w, h, format, flags);
}

// The swap chain vtable is shared by every swap chain in the process, so one made on a hidden
// window gives the addresses to hook.
static bool InstallD3DHooks() {
    WNDCLASSEXW wc{sizeof(wc)};
    wc.lpfnWndProc = DefWindowProcW;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"dscboot-overlay-probe";
    RegisterClassExW(&wc);
    HWND probe = CreateWindowExW(0, wc.lpszClassName, L"", WS_OVERLAPPEDWINDOW, 0, 0, 64, 64, nullptr, nullptr,
                                 wc.hInstance, nullptr);
    if (!probe) return false;
    DXGI_SWAP_CHAIN_DESC sd{};
    sd.BufferCount = 1;
    sd.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    sd.BufferDesc.Width = 64;
    sd.BufferDesc.Height = 64;
    sd.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    sd.OutputWindow = probe;
    sd.SampleDesc.Count = 1;
    sd.Windowed = TRUE;
    sd.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;
    IDXGISwapChain* chain = nullptr;
    ID3D11Device* device = nullptr;
    ID3D11DeviceContext* context = nullptr;
    HRESULT hr = E_FAIL;
    // Resolved at run time, so dscboot.dll has no import of d3d11.dll (the game has it loaded).
    HMODULE d3d11 = LoadLibraryW(L"d3d11.dll");
    auto create = d3d11 ? reinterpret_cast<PFN_D3D11_CREATE_DEVICE_AND_SWAP_CHAIN>(
                              GetProcAddress(d3d11, "D3D11CreateDeviceAndSwapChain"))
                        : nullptr;
    for (D3D_DRIVER_TYPE type : {D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP}) {
        if (!create) break;
        hr = create(nullptr, type, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &sd, &chain,
                                           &device, nullptr, &context);
        if (SUCCEEDED(hr)) break;
    }
    bool ok = false;
    if (SUCCEEDED(hr) && chain) {
        void** vtable = *reinterpret_cast<void***>(chain);
        void* present = vtable[8];
        void* resize = vtable[13];
        MH_STATUS st = MH_Initialize();
        if (st == MH_OK || st == MH_ERROR_ALREADY_INITIALIZED) {
            ok = MH_CreateHook(present, reinterpret_cast<void*>(PresentHook), reinterpret_cast<void**>(&g_present)) == MH_OK &&
                 MH_CreateHook(resize, reinterpret_cast<void*>(ResizeHook), reinterpret_cast<void**>(&g_resize)) == MH_OK &&
                 MH_EnableHook(present) == MH_OK && MH_EnableHook(resize) == MH_OK;
        }
        Log("overlay: Present hook %s (dxgi Present at %p)", ok ? "installed" : "failed", present);
    } else {
        Log("overlay: could not create a probe D3D11 device (hr=0x%08lx)", static_cast<unsigned long>(hr));
    }
    if (chain) chain->Release();
    if (context) context->Release();
    if (device) device->Release();
    DestroyWindow(probe);
    UnregisterClassW(wc.lpszClassName, wc.hInstance);
    return ok;
}

// A windowed game becomes a borderless window covering its monitor, so the launcher can be
// shown on top of it and the game keeps running behind (exclusive fullscreen would minimise).
// Runs on the overlay thread: SetWindowPos waits for the game's window thread, never the
// render thread.
static void MakeBorderless(HWND hwnd) {
    static bool done = false;
    if (done) return;
    done = true;
    LONG_PTR style = GetWindowLongPtrW(hwnd, GWL_STYLE);
    MONITORINFO mi{sizeof(mi)};
    if (!GetMonitorInfoW(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), &mi)) return;
    const RECT& m = mi.rcMonitor;
    RECT w{};
    GetWindowRect(hwnd, &w);
    const LONG_PTR frame = WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
    if (!(style & frame) && w.left == m.left && w.top == m.top && w.right == m.right && w.bottom == m.bottom) {
        Log("overlay: game window is already borderless");
        return;
    }
    SetWindowLongPtrW(hwnd, GWL_STYLE, (style & ~frame) | WS_POPUP);
    SetWindowPos(hwnd, nullptr, m.left, m.top, m.right - m.left, m.bottom - m.top,
                 SWP_FRAMECHANGED | SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOACTIVATE);
    Log("overlay: game window made borderless (%ldx%ld)", m.right - m.left, m.bottom - m.top);
}

static BOOL CALLBACK FindGameWindow(HWND hwnd, LPARAM param) {
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid == GetCurrentProcessId() && IsWindowVisible(hwnd) && !GetWindow(hwnd, GW_OWNER)) {
        *reinterpret_cast<HWND*>(param) = hwnd;
        return FALSE;
    }
    return TRUE;
}

// ---------------------------------------------------------------------------------------------
// The overlay thread: game state, rest detection and the launcher link.

DWORD WINAPI Run(LPVOID) {
    if (!Enabled()) return 0;
    g_game = DetectGame();
    if (g_game != GameId::Ds3) {
        // DSR and DS2 come after the DS3 prototype (docs/research/overlay.md, plan step 4).
        Log("overlay: not available for %s yet", GameName(g_game));
        return 0;
    }
    static Model model(GameName(g_game));
    g_model = &model;
    Log("overlay: start game=%s hotkey=0x%x pad=0x%x rest_anims=%s mode=%s borderless=%d", GameName(g_game),
        g_config.hotkey, g_config.padButton, g_config.restAnims.c_str(), g_config.mode.c_str(), g_config.borderless);

    GameState state(g_game);
    ULONGLONG start = GetTickCount64();
    // Arxan unpacks the code a few seconds in; keep scanning until the anchor is there.
    while (!state.Resolved() && GetTickCount64() - start < 120000) {
        state.Resolve();
        if (!state.Resolved()) Sleep(1000);
    }
    calls::Init(state);
    Log("overlay: game calls: %s", calls::Describe().c_str());

    HWND window = nullptr;
    while (!window) {
        EnumWindows(FindGameWindow, reinterpret_cast<LPARAM>(&window));
        if (!window) Sleep(500);
    }
    if (!InstallD3DHooks()) {
        Log("overlay: RESULT off (no Present hook)");
        return 0;
    }
    // The input gate, the XInput hooks and the borderless window wait until the player is in
    // the world: during auto boot the title screen must see every press untouched.
    pipe::OnConnect(SendHello);
    pipe::Start(g_config.pipeName);

    // Animation ids learned with the learn key (F2) live in their own file next to the DLL, which
    // the launcher never rewrites, and add to rest_anims on every later launch.
    const std::wstring learnedFile = SiblingPath(L"dscboot-learned.ini");
    auto learned = [&] {
        wchar_t buf[1024] = {};
        GetPrivateProfileStringW(L"overlay", L"rest_anims", L"", buf, 1024, learnedFile.c_str());
        return std::string(buf, buf + wcslen(buf));
    };
    std::string learnedAnims = learned();
    auto seatedText = [&] { return learnedAnims.empty() ? g_config.restAnims : g_config.restAnims + "," + learnedAnims; };
    AnimRanges seated = AnimRanges::Parse(seatedText());
    RestTracker rest(seated, g_config.restLeaveMs);
    if (!learnedAnims.empty()) Log("overlay: learned seated animations: %s", learnedAnims.c_str());

    int loggedAnim = -2;
    ULONGLONG lastAnimLog = 0, lastHookTry = 0;
    int hooks = 0;
    while (true) {
        ULONGLONG now = GetTickCount64();
        if (!g_inWorld && state.PlayerLoaded() == Tri::Yes) {
            g_inWorld = true;
            Log("overlay: player in the world; %s", g_config.enabled ? "panel ready" : "minimap only");
            if (g_config.enabled) {
                std::string gateLog;
                gamegate::Install(gateLog);
                Log("overlay: input gate: %s", gateLog.c_str());
            }
        }
        if (g_inWorld && g_config.enabled && now - lastHookTry >= 2000) {
            // Auto boot may run with input = keyboard and never hook XInput; the overlay needs it.
            std::string hookLog;
            int n = xinput::InstallHooks(hookLog);
            if (n != hooks) Log("overlay: xinput: %s", hookLog.c_str());
            hooks = n;
            lastHookTry = now;
        }

        if (g_inWorld && g_config.enabled && g_config.borderless && g_windowed == 1 && g_hwnd) MakeBorderless(g_hwnd);

        minimap::Tick(GameName(g_game));
        int anim = calls::CurrentAnimation();

        if (g_learnRequest.exchange(false)) {
            if (anim < 0) {
                Log("overlay: learn key pressed, but no animation id can be read (%s)", calls::Describe().c_str());
            } else if (!seated.Contains(anim)) {
                learnedAnims += (learnedAnims.empty() ? "" : ",") + std::to_string(anim);
                std::wstring w(learnedAnims.begin(), learnedAnims.end());
                WritePrivateProfileStringW(L"overlay", L"rest_anims", w.c_str(), learnedFile.c_str());
                seated = AnimRanges::Parse(seatedText());
                rest = RestTracker(seated, g_config.restLeaveMs);
                Log("overlay: learned animation %d as seated (saved to dscboot-learned.ini)", anim);
                std::lock_guard<std::mutex> lock(g_modelMutex);
                g_toastText = "Learned: this pose now counts as resting";
                g_toastUntil = now + 6000;
            } else {
                Log("overlay: learn key pressed; animation %d already counts as seated", anim);
            }
        }

        if (g_config.logAnims && anim != loggedAnim && now - lastAnimLog >= 250) {
            Log("overlay: anim %d%s", anim, seated.Contains(anim) ? " (seated)" : "");
            loggedAnim = anim;
            lastAnimLog = now;
        }
        if (rest.Update(anim, now)) {
            g_resting = rest.Resting();
            Log("overlay: %s (anim %d)", g_resting ? "resting at a bonfire" : "stood up", anim);
            pipe::Send({"rest", g_resting ? "1" : "0", std::to_string(anim)});
        }

        for (auto& msg : pipe::Receive()) {
            std::lock_guard<std::mutex> lock(g_modelMutex);
            model.Apply(msg);
        }
        bool linked = pipe::Connected();
        bool closeRequest;
        {
            std::lock_guard<std::mutex> lock(g_modelMutex);
            if (!linked) model.ForgetLauncher();
            closeRequest = model.TakeCloseRequest();
        }
        // "Back to game" in the launcher, or the launcher went away while it was the overlay.
        if ((closeRequest || !linked) && g_launcherShown) SetOpen(false);
        bool quit;
        std::string toast;
        {
            std::lock_guard<std::mutex> lock(g_modelMutex);
            quit = model.TakeQuitRequest();
            toast = model.TakeToast();
            if (!toast.empty()) {
                g_toastText = toast;
                g_toastUntil = now + 6000;
            }
        }
        // The launcher says why a cross-game trip stopped; the player stays where they are.
        if (!toast.empty() && g_travelling && !g_waitingForTitle) g_travelling = false;
        if (quit) {
            bool ok = calls::QuitToTitle();
            Log("overlay: quit to title %s", ok ? "requested" : "not available");
            if (ok) g_waitingForTitle = true;
            else pipe::Send({"quit_failed"});
        }
        if (g_waitingForTitle && state.PlayerLoaded() == Tri::No) {
            g_waitingForTitle = false;
            g_travelling = false;
            // On a trip started from the launcher the launcher keeps the screen: no focus back.
            if (g_launcherShown.exchange(false)) {
                g_open = false;
                xinput::SetBlockGame(false);
                gamegate::SetClosed(false);
            }
            SetOpen(false);
            Log("overlay: at the title screen");
            pipe::Send({"at_title"});
        }
        Sleep(100);
    }
}

}  // namespace overlay
}  // namespace autoboot
