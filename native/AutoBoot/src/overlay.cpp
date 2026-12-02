#include "overlay.h"

#include <d3d11.h>
#include <dxgi.h>
#include <MinHook.h>
#include <wincodec.h>
#include <algorithm>
#include <atomic>
#include <cstdio>
#include <chrono>
#include <cmath>
#include <condition_variable>
#include <cstdarg>
#include <cstring>
#include <mutex>
#include <vector>
#include <string>

#include "attune_page.h"
#include "attune_range.h"
#include "codex_item.h"
#include "codex_link.h"
#include "codex_npc.h"
#include "codex_probe.h"
#include "embed.h"
#include "entry_plate.h"
#include "gamecalls.h"
#include "gamegate.h"
#include "deathrecap.h"
#include "minimap.h"
#include "minimap_data.h"
#include "perfhud.h"
#include "games.h"
#include "imgui.h"
#include "imgui_impl_dx11.h"
#include "imgui_impl_win32.h"
#include "input.h"
#include "inv_search.h"
#include "inv_search_model.h"
#include "launcher_entry.h"
#include "log.h"
#include "memory.h"
#include "overlay_model.h"
#include "photo.h"
#include "title_exit_model.h"
#include "pipe.h"
#include "equip_live.h"
#include "inv_apply.h"
#include "inv_live.h"
#include "realinput.h"
#include "selftest.h"
#include "shutdown.h"
#include "travel_tabs.h"
#include "travel_tabs_model.h"
#include "menu_style.h"
#include "native_ui.h"
#include "view_scale.h"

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
    // On a pad the launcher opens from the game's own start menu ("Open launcher", launcher_entry.h).
    std::string restAnims;
    DWORD restLeaveMs = 750;
    bool logAnims = true;
    std::wstring pipeName = L"\\\\.\\pipe\\DSCollection.Overlay";
    std::wstring fontDir;  // the launcher's Assets\Fonts
    // "auto": F1 shows the launcher itself over the game when it can, else the built-in panel.
    // "panel": always the built-in panel.
    std::string mode = "auto";
    bool borderless = true;  // turn a windowed game into a borderless one so the launcher can sit on top
    bool selftest = false;   // drive the overlay once in the world and save in-game screenshots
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
    // DS3's bonfire sit, idle and stand animations are not confirmed yet: the 68000s are a
    // guess (ledger row 4). The log lists every animation id so one rest settles it.
    c.restAnims = IniString(L"rest_anims", "68000-68999");
    c.restLeaveMs = IniInt(L"rest_leave_ms", c.restLeaveMs);
    c.logAnims = IniInt(L"log_anims", 1) != 0;
    std::string pipe = IniString(L"pipe", "");
    if (!pipe.empty()) c.pipeName = std::wstring(pipe.begin(), pipe.end());
    wchar_t dir[MAX_PATH] = {};
    GetPrivateProfileStringW(L"overlay", L"font_dir", L"", dir, MAX_PATH, SiblingPath(L"dscboot.ini").c_str());
    // A test boot (not Collection play) may name the launcher's fonts in dscboot-local.ini instead.
    if (!dir[0]) GetPrivateProfileStringW(L"overlay", L"font_dir", L"", dir, MAX_PATH, SiblingPath(L"dscboot-local.ini").c_str());
    c.fontDir = dir;
    c.mode = IniString(L"mode", "auto");
    c.borderless = IniInt(L"borderless", 1) != 0;
    c.selftest = IniInt(L"selftest", 0) != 0;
    return c;
}

static Config g_config;
static std::atomic<bool> g_configLoaded{false};

// The overlay thread also runs for the minimap or the performance HUD alone ([minimap] / [perf]
// enabled=1, [overlay] off): then F1 and the panel stay off.
bool Enabled() {
    if (!g_configLoaded.exchange(true)) g_config = LoadConfig();
    return g_config.enabled || minimap::Enabled() || perfhud::Enabled();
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
static std::atomic<bool> g_inWorld{false};
static std::atomic<int> g_selectTab{-1};              // the self-test picks panel tabs          // the player reached the world once (boot is over)
static std::atomic<bool> g_launcherShown{false};   // open, and the launcher window is the overlay
static std::atomic<bool> g_launcherTookFocus{false};
static ULONGLONG g_launcherShownAt = 0;
static ULONGLONG g_launcherGoneSince = 0;  // up as the overlay, and nothing has had the real foreground since then
// A launcher that did not come up is tried again on a later open, not forgotten for the session (codex-links run
// 2026-11-05: one "did not come up" sent every later F1 and View in Codex to the built-in panel). Until then: the panel.
static std::atomic<ULONGLONG> g_launcherRetryAt{0};
// The linked launcher's process, kept from the pipe loop: while the built-in panel is up and the launcher has the
// foreground (it raised itself for a Codex link), F1 and Esc still close the panel.
static std::atomic<unsigned long> g_launcherPidSeen{0};
// DSR and DS2: no built-in panel yet (its game calls are DS3's), only the launcher over the game
// (Play inside the launcher). Opening does nothing when the launcher cannot be the overlay.
static bool g_launcherOnly = false;
// DSR (launcher-only): the panel was opened for its ATTUNE tab because the player rests at a bonfire (attune_page.h);
// and that panel's request for the launcher, taken by HandleToggles on the next frame.
static bool g_attunePanel = false;
static std::atomic<bool> g_launcherRequest{false};
// Closing with a key or button still held (Esc, F1, B, View): the game gets its input back only once it is
// let go, or that same press reaches the game too (real DSR run 5d: the Esc that closed the launcher opened the
// game's item menu).
static std::atomic<bool> g_gateUntilReleased{false};

static bool CloseInputHeld() {
    for (int vk : {VK_ESCAPE, VK_F1, VK_RETURN, VK_SPACE, VK_BACK})
        if (GetAsyncKeyState(vk) & 0x8000) return true;
    auto pad = xinput::LastRealPad();
    return pad.connected && pad.buttons != 0;
}
static std::atomic<int> g_windowed{-1};             // swap chain windowed: 1, exclusive fullscreen: 0
static std::string g_toastText;  // under g_modelMutex
static ULONGLONG g_toastUntil = 0;

static void SendHello() {
    // "box": launcher box moves apply in this game (inv_apply.h).
    std::string offered = calls::OfferedCalls();
    if (inv_apply::Offered(g_game)) offered += offered.empty() ? "box" : ",box";
    if (inv_apply::EquipOffered(g_game)) offered += offered.empty() ? "equip" : ",equip";
    pipe::Send({"hello", GameName(g_game), std::to_string(GetCurrentProcessId()), offered});
    pipe::Send({"rest", g_resting ? "1" : "0"});
    equip_live::Resend();  // a new launcher: tell it what is equipped
    inv_live::Resend();    // ... and what is carried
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
static ViewScale g_view;              // this frame's client area and back buffer (view_scale.h)
static unsigned g_mappedMouseId = 0;  // MapQueuedMouse

static ViewScale CurrentView(IDXGISwapChain* chain) {
    ViewScale v;
    DXGI_SWAP_CHAIN_DESC sd{};
    if (SUCCEEDED(chain->GetDesc(&sd))) {
        v.bufferW = static_cast<float>(sd.BufferDesc.Width);
        v.bufferH = static_cast<float>(sd.BufferDesc.Height);
    }
    RECT rc{};
    if (g_hwnd && GetClientRect(g_hwnd, &rc)) {
        v.clientW = static_cast<float>(rc.right);
        v.clientH = static_cast<float>(rc.bottom);
    }
    return v;
}

static bool IsInputMessage(UINT msg) {
    return (msg >= WM_KEYFIRST && msg <= WM_KEYLAST) || (msg >= WM_MOUSEFIRST && msg <= WM_MOUSELAST) ||
           msg == WM_INPUT;
}

// "Open launcher" beside the game's start menu (launcher_entry.h): drawn by the render thread,
// clicked on the game's window thread.
static std::atomic<bool> g_entryShown{false};
static std::atomic<bool> g_entryClicked{false};
static std::atomic<int> g_entryLeft{0}, g_entryTop{0}, g_entryRight{0}, g_entryBottom{0};  // client pixels

static bool InEntry(LPARAM lp) {
    int x = static_cast<short>(LOWORD(lp)), y = static_cast<short>(HIWORD(lp));
    return x >= g_entryLeft && x < g_entryRight && y >= g_entryTop && y < g_entryBottom;
}

// The key of a raw keyboard input message, 0 for anything else.
static int RawInputKey(LPARAM lp) {
    RAWINPUT raw{};
    UINT size = sizeof(raw);
    if (GetRawInputData(reinterpret_cast<HRAWINPUT>(lp), RID_INPUT, &raw, &size, sizeof(RAWINPUTHEADER)) == static_cast<UINT>(-1))
        return 0;
    return raw.header.dwType == RIM_TYPEKEYBOARD ? raw.data.keyboard.VKey : 0;
}

static LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN || msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN) nativeui::NoteKeyboard();
    // The inventory search page has the keyboard and mouse while it is up, and its plate takes its clicks
    // (inv_search.h); DSR reads real key events through its window, so they are held back here too.
    if (!g_open && invsearch::OnWindowMessage(msg, wp, lp)) return msg == WM_INPUT ? DefWindowProcW(hwnd, msg, wp, lp) : 0;
    // The cross-game travel pages' keys never reach the game (travel_tabs.h SwallowKey): DSR takes real key events
    // through its window, so holding back its DirectInput reads is not enough.
    if (travel_tabs::Showing()) {
        if ((msg == WM_KEYDOWN || msg == WM_KEYUP || msg == WM_SYSKEYDOWN || msg == WM_SYSKEYUP || msg == WM_CHAR) &&
            travel_tabs::SwallowKey(msg == WM_CHAR ? VkKeyScanW(static_cast<WCHAR>(wp)) & 0xFF : static_cast<int>(wp)))
            return 0;
        if (msg == WM_INPUT) {
            int key = RawInputKey(lp);
            if (key && travel_tabs::SwallowKey(key)) return DefWindowProcW(hwnd, msg, wp, lp);
        }
    }
    if (!g_open && (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP || msg == WM_LBUTTONDBLCLK)) {
        // The Codex plate (codex_link.h): the game's menu must not take the click too.
        int x = static_cast<short>(LOWORD(lp)), y = static_cast<short>(HIWORD(lp));
        if (codexlink::Click(x, y, msg == WM_LBUTTONDOWN)) return 0;
    }
    if (g_entryShown && !g_open && (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP || msg == WM_LBUTTONDBLCLK) && InEntry(lp)) {
        // The game's menu must not take the click too.
        if (msg == WM_LBUTTONDOWN) g_entryClicked = true;
        return 0;
    }
    if ((g_open || photo::Active()) && g_imguiReady) {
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
static ImFont* g_plateFont = nullptr;  // EB Garamond at the start menu entry's size (entry_plate.h)
static ID3D11ShaderResourceView* g_sunTexture = nullptr;  // the launcher's sun, on the start menu entry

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
        // Rasterised large: the plate and the travel pages size their text from the screen they draw on, which can be
        // larger than the window the fonts were made for (DS2 slot 2026-11-05: made at 720 lines, drawn at 1440).
        g_plateFont = add(dir + L"\\EBGaramond.ttf", 60.0f);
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

    // Size the text to the game's resolution: 20 px at 1080p. The resolution is the back buffer's, which can be below
    // the window's (DSR at 1080 lines in a 1440-line window made its fonts at 1.33).
    RECT rc{};
    GetClientRect(g_hwnd, &rc);
    UINT lines = desc.BufferDesc.Height ? desc.BufferDesc.Height : static_cast<UINT>(rc.bottom);
    float scale = lines > 0 ? lines / 1080.0f : 1.0f;
    if (scale < 0.8f) scale = 0.8f;
    LoadFonts(io, scale);
    ApplyStyle();
    ImGui::GetStyle().ScaleAllSizes(scale);

    if (!ImGui_ImplWin32_Init(g_hwnd) || !ImGui_ImplDX11_Init(g_device, g_context)) return false;
    g_wndProc = reinterpret_cast<WNDPROC>(SetWindowLongPtrW(g_hwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(WndProc)));
    {
        // Each game's own menu art (menu_style.h): [overlay] menu_style_dir, written by the launcher for Collection play.
        wchar_t dir[MAX_PATH] = {};
        GetPrivateProfileStringW(L"overlay", L"menu_style_dir", L"", dir, MAX_PATH, SiblingPath(L"dscboot.ini").c_str());
        // A test boot is not Collection play: its dscboot-local.ini may name a cache instead.
        if (!dir[0])
            GetPrivateProfileStringW(L"overlay", L"menu_style_dir", L"", dir, MAX_PATH, SiblingPath(L"dscboot-local.ini").c_str());
        menu_style::Init(dir, g_device);
    }
    {
        // The launcher's sun for the start menu entry (entry_plate.h).
        int size = 0;
        const uint32_t* pixels = plate::SunPixels(size);
        D3D11_TEXTURE2D_DESC d{};
        d.Width = d.Height = static_cast<UINT>(size);
        d.MipLevels = d.ArraySize = 1;
        d.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        d.SampleDesc.Count = 1;
        d.Usage = D3D11_USAGE_IMMUTABLE;
        d.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        D3D11_SUBRESOURCE_DATA data{pixels, static_cast<UINT>(size * 4), 0};
        ID3D11Texture2D* tex = nullptr;
        if (SUCCEEDED(g_device->CreateTexture2D(&d, &data, &tex)) && tex) {
            g_device->CreateShaderResourceView(tex, nullptr, &g_sunTexture);
            tex->Release();
        }
    }
    photo::Init(g_device, g_context);
    CreateTarget(chain);
    Log("overlay: drawing on hwnd=%p (client %ldx%ld, buffer %ux%u), font scale %.2f", g_hwnd, rc.right, rc.bottom,
        desc.BufferDesc.Width, desc.BufferDesc.Height, scale);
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
    if (GetTickCount64() < g_launcherRetryAt.load()) return false;
    *pid = g_model->LauncherPid();
    return true;
}

// The real foreground belongs to the linked launcher.
static bool LauncherHasForeground() {
    unsigned long launcher = g_launcherPidSeen.load();
    HWND fg = embed::RealForegroundWindow();
    if (!launcher || !fg) return false;
    DWORD pid = 0;
    GetWindowThreadProcessId(fg, &pid);
    return pid == launcher;
}

static void SetOpen(bool open) {
    if (open) invsearch::Cancel();  // the inventory search page closes under the panel or the launcher
    if (open && !g_open) g_attunePanel = g_launcherOnly && !g_launcherRequest.exchange(false) && attune_page::OfferPanel();
    if (open && g_launcherOnly && !g_open && !g_attunePanel) {
        unsigned long pid = 0;
        if (!UseLauncher(&pid)) {
            static ULONGLONG lastSaid = 0;
            if (GetTickCount64() - lastSaid > 10000) {
                lastSaid = GetTickCount64();
                Log("overlay: the launcher can't come up over the game now (no link, or exclusive fullscreen); nothing opened");
            }
            return;
        }
    }
    if (g_open.exchange(open) == open) return;
    if (!open && CloseInputHeld()) {
        g_gateUntilReleased = true;  // the present hook opens the gate once nothing is held
    } else {
        g_gateUntilReleased = false;
        xinput::SetBlockGame(open);
        gamegate::SetClosed(open);
    }
    unsigned long launcherPid = 0;
    if (open && !g_attunePanel && UseLauncher(&launcherPid)) {
        // The launcher raises its own window over ours: let it take the foreground.
        AllowSetForegroundWindow(launcherPid);
        RECT r{};
        GetWindowRect(g_hwnd, &r);
        g_launcherTookFocus = false;
        g_launcherShownAt = GetTickCount64();
        g_launcherGoneSince = 0;
        g_launcherShown = true;
        // The launcher shows the running game behind its pages (embed.h), adopted or as a window over it.
        embed::SetLiveFrameWanted(true);
        pipe::Send({"overlay", "open", "launcher", std::to_string(r.left), std::to_string(r.top),
                    std::to_string(r.right - r.left), std::to_string(r.bottom - r.top),
                    std::to_string(reinterpret_cast<uintptr_t>(g_hwnd))});
        Log("overlay: opened (launcher window over the game, %ldx%ld at %ld,%ld)", r.right - r.left,
            r.bottom - r.top, r.left, r.top);
        // Owned by the launcher (embed.h), the game sits above it: step out of sight while it is up.
        if (embed::Adopted(g_hwnd) && !embed::IsEmbedded(g_hwnd)) embed::Park(g_hwnd, true);
        return;
    }
    if (!open && g_launcherShown.exchange(false)) {
        embed::SetLiveFrameWanted(false);
        if (embed::Adopted(g_hwnd) && !embed::IsEmbedded(g_hwnd)) embed::Park(g_hwnd, false);
        pipe::Send({"overlay", "closed"});
        // Inside the launcher, the launcher hands the keyboard back itself.
        if (g_hwnd && !embed::IsEmbedded(g_hwnd)) SetForegroundWindow(g_hwnd);  // the launcher allowed this before it let go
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
    float top = (std::max)(minimap::BottomEdge(io.DisplaySize.y), perfhud::BottomEdge(io.DisplaySize.y));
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
        ImGui::TextDisabled("F1: travel and Collection");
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
            int pick = g_selectTab.exchange(-1);
            auto flag = [&](int i) { return pick == i ? ImGuiTabItemFlags_SetSelected : 0; };
            // The panel's own tabs make DS3 game calls; another game gets the panel only for the ATTUNE tab (attune_page.h).
            if (g_game == GameId::Ds3) {
            PushTitleFont();
            bool tabTravel = ImGui::BeginTabItem("TRAVEL", nullptr, flag(0));
            ImGui::PopFont();
            if (tabTravel) {
                ImGui::BeginChild("travel-list");
                DrawTravelTab(model);
                ImGui::EndChild();
                ImGui::EndTabItem();
            }
            PushTitleFont();
            bool tabCharacter = ImGui::BeginTabItem("CHARACTER", nullptr, flag(1));
            ImGui::PopFont();
            if (tabCharacter) {
                DrawCharacterTab(model);
                ImGui::EndTabItem();
            }
            PushTitleFont();
            bool tabCollection = ImGui::BeginTabItem("COLLECTION", nullptr, flag(2));
            ImGui::PopFont();
            if (tabCollection) {
                DrawCollectionTab();
                ImGui::EndTabItem();
            }
            }
            // DSR: attune held spells, ports included ([attune] page = 1; attune_page.h)
            if (attune_page::Available()) {
                PushTitleFont();
                bool tabAttune = ImGui::BeginTabItem("ATTUNE", nullptr, flag(3));
                ImGui::PopFont();
                if (tabAttune) {
                    attune_page::Style st;
                    st.title = g_titleFont;
                    st.text = kText; st.dim = kDim; st.bone = kBone; st.gold = kGold; st.goldDim = kGoldDim;
                    st.ember = EmberFor(model.CurrentGame());
                    st.rule = &Rule;
                    attune_page::Draw(st);
                    // DSR opens the launcher everywhere else; from this panel it is one step away.
                    if (g_launcherOnly && ImGui::Button("Collection launcher")) {
                        g_launcherRequest = true;
                        SetOpen(false);
                    }
                    ImGui::EndTabItem();
                }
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
    // The built-in panel up and the launcher in front (a Codex link raised it): the keys that close the panel still count.
    bool focus = keyboard::GameHasFocus() || (g_open && LauncherHasForeground());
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
    bool clicked = g_entryClicked.exchange(false);

    if (g_open) {
        bool popup = ImGui::IsPopupOpen("", ImGuiPopupFlags_AnyPopupId);
        bool escape = focus && (GetAsyncKeyState(VK_ESCAPE) & 0x8000);
        if (hotkeyEdge || (!popup && ((pressed & 0x2000) || escape)))
            if (!g_travelling) SetOpen(false);
    } else {
        // F1 anywhere in the world. On a pad: the entry's button, only while the game's own
        // start menu is up (launcher_entry.h), so the button keeps its job everywhere else.
        bool entryButton = g_entryShown && (pressed & entry::Settings(g_game).padButton) != 0;
        // The ATTUNE panel asked for the launcher (attune_page.h), or DSR at a rested bonfire: its pad button opens the panel.
        if (g_launcherRequest.load()) { SetOpen(true); return; }
        if (attune_page::OfferPanel() && (pressed & attune_page::PadButton()) != 0) { SetOpen(true); return; }
        if (hotkeyEdge || entryButton || (clicked && g_entryShown)) {
            if (entryButton || clicked) Log("overlay: Open launcher from the start menu (%s)", clicked ? "click" : "pad");
            SetOpen(true);
        }
    }
}

// The start menu entry: a small launcher-styled plate with the pad glyph and the key hint.
// Returns false when it is not drawn.
static bool EntryWanted(ULONGLONG now) {
    if (!g_config.enabled || !g_inWorld || g_open || g_launcherShown || g_travelling) return false;
    if (!entry::Settings(g_game).enabled || !entry::MenuOpen(now)) return false;
    if (g_launcherOnly) {
        unsigned long pid = 0;
        if (!UseLauncher(&pid)) return false;  // nothing would open
    }
    return true;
}

static void DrawEntry(float alpha) {
    ImGuiIO& io = ImGui::GetIO();
    const auto& cfg = entry::Settings(g_game);
    ImVec4 r;
    if (g_game == GameId::Ds3 && cfg.x < 0) {
        // DS3: an entry of the start menu's own key guide ("A :OK  B :Close"), after its last entry, in its letters and
        // icons (native_ui.h), instead of a plate above the menu (Michael, 2026-11-16: it showed up weird and lingered).
        const nativeui::Pen pen = nativeui::PenFor(g_game, g_plateFont ? g_plateFont : g_bodyFont, io.DisplaySize.y / 1080.0f);
        const nativeui::Prompt prompt{cfg.padButton == 0x0080 ? "r3" : "l3", cfg.padButton == 0x0080 ? "R" : "L", nullptr, "F1",
                                      "Open Launcher"};
        const bool pad = nativeui::PadPrompts();
        const float lh = nativeui::LineHeight(pen);
        const float x = io.DisplaySize.x * 0.2830f, y = io.DisplaySize.y * 0.7259f;
        const float w = nativeui::DrawPrompt(ImGui::GetForegroundDrawList(), pen, prompt, pad, ImVec2(x, y), 1.0f, alpha);
        r = ImVec4(x, y - lh * 0.5f, x + w, y + lh * 0.5f);
    } else {
        // In the game's own menu style, at its own place next to the menu unless [launcher_entry] x / y say otherwise.
        plate::Anchor a = plate::DefaultAnchor(g_game);
        float x = cfg.x >= 0 ? cfg.x : a.x, y = cfg.y >= 0 ? cfg.y : a.y;
        plate::Fonts fonts;
        fonts.body = g_plateFont ? g_plateFont : g_bodyFont;
        r = plate::Draw(ImGui::GetForegroundDrawList(), g_game, ImVec2(io.DisplaySize.x * x, io.DisplaySize.y * y),
                        ImVec2(a.pivotX, a.pivotY), io.DisplaySize.y / 1080.0f, cfg.padButton, fonts,
                        reinterpret_cast<ImTextureID>(g_sunTexture));
    }
    // Display size is the back buffer; the window's client area is what clicks are measured in.
    g_entryLeft = static_cast<int>(g_view.ClientX(r.x));
    g_entryTop = static_cast<int>(g_view.ClientY(r.y));
    g_entryRight = static_cast<int>(g_view.ClientX(r.z));
    g_entryBottom = static_cast<int>(g_view.ClientY(r.w));
}

// ---------------------------------------------------------------------------------------------
// In-game screenshots for the self-tests (selftest.cpp): the back buffer with the overlay drawn,
// as it is shown.

static void CaptureIfWanted(IDXGISwapChain* chain) {
    if (!selftest::ShotWanted()) return;
    std::vector<uint8_t> pixels;
    int w = 0, h = 0;
    ID3D11Texture2D* back = nullptr;
    if (SUCCEEDED(chain->GetBuffer(0, __uuidof(ID3D11Texture2D), reinterpret_cast<void**>(&back))) && back) {
        D3D11_TEXTURE2D_DESC d{};
        back->GetDesc(&d);
        bool bgra = d.Format == DXGI_FORMAT_B8G8R8A8_UNORM || d.Format == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
        bool rgba = d.Format == DXGI_FORMAT_R8G8B8A8_UNORM || d.Format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
        if ((bgra || rgba) && d.SampleDesc.Count == 1) {
            D3D11_TEXTURE2D_DESC sd = d;
            sd.Usage = D3D11_USAGE_STAGING;
            sd.BindFlags = 0;
            sd.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            sd.MiscFlags = 0;
            sd.MipLevels = 1;
            sd.ArraySize = 1;
            ID3D11Texture2D* staging = nullptr;
            if (SUCCEEDED(g_device->CreateTexture2D(&sd, nullptr, &staging)) && staging) {
                g_context->CopyResource(staging, back);
                D3D11_MAPPED_SUBRESOURCE m{};
                if (SUCCEEDED(g_context->Map(staging, 0, D3D11_MAP_READ, 0, &m))) {
                    w = static_cast<int>(d.Width);
                    h = static_cast<int>(d.Height);
                    pixels.resize(static_cast<size_t>(w) * h * 4);
                    for (int y = 0; y < h; y++) {
                        const uint8_t* src = static_cast<const uint8_t*>(m.pData) + static_cast<size_t>(y) * m.RowPitch;
                        uint8_t* dst = &pixels[static_cast<size_t>(y) * w * 4];
                        for (int x = 0; x < w; x++, src += 4, dst += 4) {
                            dst[0] = rgba ? src[2] : src[0];
                            dst[1] = src[1];
                            dst[2] = rgba ? src[0] : src[2];
                            dst[3] = 255;
                        }
                    }
                    g_context->Unmap(staging, 0);
                }
                staging->Release();
            }
        } else {
            Log("overlay: selftest: back buffer format %d / %u samples can't be captured", d.Format, d.SampleDesc.Count);
        }
        back->Release();
    }
    selftest::DeliverShot(pixels, w, h);
}

// The live picture behind the launcher's pages (embed.h): about 15 a second at the game's own
// resolution, never stalling the game. The back buffer is copied into a staging texture and read one round later, when the GPU
// is long done with it.
static ID3D11Texture2D* g_liveStaging = nullptr;
static bool g_liveCopied = false;

static void CaptureLive(IDXGISwapChain* chain) {
    if (g_liveCopied) {
        D3D11_TEXTURE2D_DESC d{};
        g_liveStaging->GetDesc(&d);
        D3D11_MAPPED_SUBRESOURCE m{};
        HRESULT hr = g_context->Map(g_liveStaging, 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &m);
        if (hr == DXGI_ERROR_WAS_STILL_DRAWING) return;
        g_liveCopied = false;
        if (SUCCEEDED(hr)) {
            bool rgba = d.Format == DXGI_FORMAT_R8G8B8A8_UNORM || d.Format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
            // Straight from the mapped staging rows into the shared picture, full size.
            embed::PublishLiveFrame(static_cast<const uint8_t*>(m.pData), static_cast<int>(d.Width),
                                    static_cast<int>(d.Height), static_cast<int>(m.RowPitch), rgba);
            g_context->Unmap(g_liveStaging, 0);
        }
    }
    if (!embed::LiveFrameWanted()) return;
    ID3D11Texture2D* back = nullptr;
    if (FAILED(chain->GetBuffer(0, __uuidof(ID3D11Texture2D), reinterpret_cast<void**>(&back))) || !back) return;
    D3D11_TEXTURE2D_DESC d{};
    back->GetDesc(&d);
    bool ok = (d.Format == DXGI_FORMAT_B8G8R8A8_UNORM || d.Format == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB ||
               d.Format == DXGI_FORMAT_R8G8B8A8_UNORM || d.Format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB) &&
              d.SampleDesc.Count == 1;
    if (ok && g_liveStaging) {
        D3D11_TEXTURE2D_DESC have{};
        g_liveStaging->GetDesc(&have);
        if (have.Width != d.Width || have.Height != d.Height || have.Format != d.Format) {
            g_liveStaging->Release();
            g_liveStaging = nullptr;
        }
    }
    if (ok && !g_liveStaging) {
        D3D11_TEXTURE2D_DESC sd = d;
        sd.Usage = D3D11_USAGE_STAGING;
        sd.BindFlags = 0;
        sd.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        sd.MiscFlags = 0;
        sd.MipLevels = 1;
        sd.ArraySize = 1;
        if (FAILED(g_device->CreateTexture2D(&sd, nullptr, &g_liveStaging))) g_liveStaging = nullptr;
    }
    if (ok && g_liveStaging) {
        g_context->CopyResource(g_liveStaging, back);
        g_liveCopied = true;
    }
    back->Release();
}

// Frames the game presented: the launcher entry self-test checks the game keeps running under the launcher.
static std::atomic<unsigned long long> g_frames{0};

static HRESULT STDMETHODCALLTYPE PresentHook(IDXGISwapChain* chain, UINT sync, UINT flags) {
    // A last frame while the game closes: nothing drawn, nothing of the game read.
    if (ShuttingDown()) return g_present(chain, sync, flags);
    if (!g_imguiReady && !g_imguiFailed) {
        g_imguiReady = InitImGui(chain);
        if (!g_imguiReady) {
            g_imguiFailed = true;
            Log("overlay: ImGui init failed; overlay off");
        }
    }
    if (g_imguiReady && chain == g_swapChain) {
        g_frames++;
        perfhud::OnPresent();
        inv_apply::RunPending(g_game);  // launcher box moves, on the game's thread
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
        if (g_gateUntilReleased && !g_open && !CloseInputHeld()) {
            g_gateUntilReleased = false;
            xinput::SetBlockGame(false);
            gamegate::SetClosed(false);
        }
        entry::SetLauncherShown(g_launcherShown.load());
        if (g_launcherShown) {
            // Keys and buttons held while the launcher is up are not new presses once it closes: the F1 that closed
            // it reopened it 18 ms later (real DS3 run 2026-10-30), its edge seen against a state from before.
            g_lastHotkey = (GetAsyncKeyState(static_cast<int>(g_config.hotkey)) & 0x8000) != 0;
            xinput::Pad held = xinput::LastRealPad();
            g_lastPadButtons = held.connected ? held.buttons : 0;
            g_entryClicked = false;
            // The launcher has the foreground while it is the overlay. Coming back to the game
            // (alt-tab, a click past the launcher) closes it; so does a launcher that never shows.
            HWND fg = GetForegroundWindow();
            ULONGLONG nowMs = GetTickCount64();
            if (fg || embed::RealForegroundWindow()) g_launcherGoneSince = 0;
            else if (!g_launcherGoneSince) g_launcherGoneSince = nowMs;
            if (fg && fg != g_hwnd) g_launcherTookFocus = true;
            // Only the game window itself counts: a NULL foreground (nothing active, mid-switch) is not the game coming back
            // (DS2 slot 2026-11-04: closed with "real foreground 0000000000000000").
            else if (fg == g_hwnd && g_launcherTookFocus) {
                HWND real = embed::RealForegroundWindow();
                Log("overlay: the game has the foreground again (real foreground %p%s); closing the launcher", real,
                    embed::FocusInGame() ? ", keyboard in the adopted game" : "");
                SetOpen(false);
            }
            // The launcher came up and then let go of the screen without a word (it hid or minimised itself; codex-links
            // run 2026-11-05: its automated-run Travel skip). Nothing has the foreground: back to the game, as from Back to
            // game. The launcher stays the overlay for the next F1.
            else if (g_launcherTookFocus && g_launcherGoneSince && nowMs - g_launcherGoneSince > 3000) {
                Log("overlay: the launcher let go of the screen without closing; back to the game");
                SetOpen(false);
            }
            // Never in front at all: it did not come up. Only before it took the foreground; after that a NULL foreground
            // is the case above, not this one.
            else if (!g_launcherTookFocus && nowMs - g_launcherShownAt > 3000) {
                Log("overlay: the launcher did not come up; %s", g_launcherOnly ? "closed" : "using the built-in panel, the launcher again in 20 s");
                g_launcherShown = false;
                embed::SetLiveFrameWanted(false);
                if (embed::Adopted(g_hwnd) && !embed::IsEmbedded(g_hwnd)) embed::Park(g_hwnd, false);
                pipe::Send({"overlay", "closed"});
                if (g_launcherOnly) {
                    g_open = false;
                    xinput::SetBlockGame(false);
                    gamegate::SetClosed(false);
                    g_launcherTookFocus = false;
                    if (GetForegroundWindow() != g_hwnd && !embed::IsEmbedded(g_hwnd)) SetForegroundWindow(g_hwnd);
                } else {
                    g_launcherRetryAt = nowMs + 20000;
                    g_open = false;
                    SetOpen(true);
                }
            }
        } else if (g_config.enabled && g_inWorld && !photo::Active()) {
            g_entryShown = EntryWanted(GetTickCount64());
            HandleToggles();
        }
        // Photo mode (photo.h): F9 in the world; nothing of the Collection's own is drawn over the picture meanwhile.
        photo::HandleInput(keyboard::GameHasFocus(), g_inWorld, g_launcherShown || g_open || g_travelling);
        bool photoOn = photo::WantsFrame();
        if (g_launcherShown || g_open || photoOn) g_entryShown = false;
        // The cross-game travel pages over the game's own travel menu (travel_tabs.h); off while the panel or the launcher
        // is up, which own the game's input then.
        bool travelTabs = false;
        if (g_config.enabled && g_inWorld && g_model && !photoOn) {
            std::lock_guard<std::mutex> lock(g_modelMutex);
            travelTabs = travel_tabs::Update(GetTickCount64(), *g_model, pipe::Connected(), g_open || g_launcherShown);
        }
        if (g_config.enabled && g_inWorld) attune_page::Tick(GetTickCount64());  // the rest detector (attune_page.h)
        // The inventory search (inv_search.h): its plate over an open item list, and its page while searching. Never over
        // the panel, the launcher, a trip, the travel pages or a photo.
        bool search = false;
        if (g_config.enabled && g_inWorld && invsearch::Enabled())
            search = invsearch::Update(GetTickCount64(), g_open || g_launcherShown || g_travelling || travelTabs || photoOn,
                                       keyboard::GameHasFocus());
        const bool searchBusy = invsearch::Busy();
        if (searchBusy) g_entryShown = false;
        // The Codex plate (codex_link.h): over the game's own menus, never over the panel, the launcher or a photo.
        codexlink::Current codex;
        {
            static WORD lastPad = 0;
            xinput::Pad pad = xinput::LastRealPad();
            WORD pressed = pad.connected ? pad.buttons & ~lastPad : 0;
            lastPad = pad.connected ? pad.buttons : 0;
            if (g_config.enabled && g_inWorld) {
                codexitem::Tick(g_game, GetTickCount64());
                codexnpc::Tick(g_game, GetTickCount64(), g_resting);
            }
            if (g_config.enabled && g_inWorld && !g_open && !g_launcherShown && !g_travelling && !travelTabs && !photoOn &&
                !searchBusy && codexlink::Enabled())
                codex = codexlink::Active(GetTickCount64());
            if (codex.kind != codexlink::Kind::None && codexlink::Pressed(pressed, keyboard::GameHasFocus(), codex.kind)) {
                Log("overlay: %s: %s", codexlink::Label(codex.kind), codex.query.c_str());
                pipe::Send({"open_codex", codex.query});
                SetOpen(true);
                codex = {};
            }
        }
        bool codexPlate = codex.kind != codexlink::Kind::None;
        if (!codexPlate) codexlink::Hidden();
        if (!photoOn) {
            minimap::HandleHotkey(keyboard::GameHasFocus());
            perfhud::HandleHotkey(keyboard::GameHasFocus());
        }
        bool toast = g_config.toast && g_resting && !g_open && !photoOn;
        bool panel = g_open && !g_launcherShown;
        bool hud = (minimap::Visible() || perfhud::Visible()) && !g_open && !g_travelling && !photoOn;
        bool entryPlate = g_entryShown;
        // In step with the game's own menu (native_ui.h PresenceAlpha): the entries leave on the menu's close input and
        // fade in as it opens, instead of going a moment after it.
        float entryAlpha = 0, codexAlpha = 0, searchAlpha = 0;
        {
            static nativeui::Presence entryP, codexP, searchP;
            const ULONGLONG tick = GetTickCount64();
            xinput::Pad cp = xinput::LastRealPad();
            const bool closing = nativeui::CloseInput(tick, keyboard::GameHasFocus(), static_cast<WORD>((cp.connected ? cp.buttons : 0) | xinput::FakeButtons()));
            const bool overPanel = g_open && !g_launcherShown;
            // The start menu's entry also leaves on its confirm (A, Enter, E): a page of the menu opens over it, and the
            // menu's own guide changes at once, while the child page reads as one only 0.4 s later (entry::Covered).
            static WORD lastConfirm = 0;
            static bool lastConfirmKey = false;
            const WORD held = static_cast<WORD>((cp.connected ? cp.buttons : 0) | xinput::FakeButtons());
            const bool confirmKey = keyboard::GameHasFocus() && ((GetAsyncKeyState(VK_RETURN) & 0x8000) || (GetAsyncKeyState('E') & 0x8000));
            const bool confirm = ((held & 0x1000) && !(lastConfirm & 0x1000)) || (confirmKey && !lastConfirmKey);
            lastConfirm = held;
            lastConfirmKey = confirmKey;
            entryAlpha = nativeui::PresenceAlpha(entryP, entryPlate && !overPanel, closing || confirm, tick);
            codexAlpha = nativeui::PresenceAlpha(codexP, codexPlate && !overPanel, closing, tick);
            searchAlpha = nativeui::PresenceAlpha(searchP, search && !overPanel && invsearch::PlateShown(), closing, tick);
        }
        ID3D11Texture2D* photoBack = nullptr;
        if (photoOn) chain->GetBuffer(0, __uuidof(ID3D11Texture2D), reinterpret_cast<void**>(&photoBack));
        // The death recap: over the game and its death and load screens, never over the panel, the launcher or photo mode.
        bool recap = !g_open && !g_launcherShown && !g_travelling && !photoOn && deathrecap::Wanted();
        if (panel || toast || g_travelling || hud || entryPlate || travelTabs || photoOn || codexPlate || recap || search) {
            if (!g_rtv) CreateTarget(chain);
            ImGuiIO& io = ImGui::GetIO();
            io.MouseDrawCursor = panel;
            FeedPad(io, panel ? xinput::LastRealPad() : xinput::Pad{});
            ImGui_ImplDX11_NewFrame();
            ImGui_ImplWin32_NewFrame();
            // What we draw into is the back buffer, which can be smaller than the window's client area the Win32 backend
            // measured (DS3 slot 2026-11-05: a 1920x1080 buffer in a 2560x1440 window once the launcher adopted it; the
            // plate drew 0.13 of the screen low and the travel page off the bottom). Lay out in the buffer's pixels;
            // clicks are mapped back to the client area where they are tested (DrawEntry), and the panel's mouse
            // positions from the client area into the buffer.
            g_view = CurrentView(chain);
            if (g_view.bufferW > 0 && g_view.bufferH > 0) io.DisplaySize = ImVec2(g_view.bufferW, g_view.bufferH);
            MapQueuedMouse(g_view, g_mappedMouseId);
            ImGui::NewFrame();
            {
                // The prompts follow the device last used, as the games switch theirs, and the key guide row starts
                // again every frame (native_ui.h).
                xinput::Pad np = xinput::LastRealPad();
                nativeui::NotePad(np.connected, np.buttons, np.lx, np.ly, np.rx, np.ry);
                nativeui::BeginFrame();
            }
            {
                std::lock_guard<std::mutex> lock(g_modelMutex);
                if (panel || g_travelling) DrawPanel(*g_model);
                else if (toast) DrawToast(*g_model);
            }
            if (entryPlate && !panel && entryAlpha > 0.01f) DrawEntry(entryAlpha);
            if (travelTabs && !panel) {
                plate::Fonts fonts;
                fonts.body = g_plateFont ? g_plateFont : g_bodyFont;
                std::lock_guard<std::mutex> lock(g_modelMutex);
                travel_tabs::Draw(*g_model, fonts, ImGui::GetIO().DisplaySize.y / 1080.0f, ImGui::GetIO().DisplaySize);
            }
            if (codexPlate && !panel) {
                RECT rc{};
                float sx = 1, sy = 1;
                if (g_hwnd && GetClientRect(g_hwnd, &rc) && io.DisplaySize.x > 0 && io.DisplaySize.y > 0) {
                    sx = rc.right / io.DisplaySize.x;
                    sy = rc.bottom / io.DisplaySize.y;
                }
                nativeui::SetEntryAlpha(codexAlpha);
                codexlink::Draw(codex, g_plateFont ? g_plateFont : g_bodyFont, sx, sy);
            } else {
                codexlink::Hidden();
            }
            if (search && !panel) {
                RECT rc{};
                float sx = 1, sy = 1;
                if (g_hwnd && GetClientRect(g_hwnd, &rc) && io.DisplaySize.x > 0 && io.DisplaySize.y > 0) {
                    sx = rc.right / io.DisplaySize.x;
                    sy = rc.bottom / io.DisplaySize.y;
                }
                nativeui::SetEntryAlpha(searchAlpha);
                invsearch::Draw(g_titleFont, g_plateFont ? g_plateFont : g_bodyFont, sx, sy);
            }
            if (photoOn) photo::Draw(photoBack);
            if (hud) {
                ImGui::PushFont(g_bodyFont ? g_bodyFont : ImGui::GetFont());
                perfhud::Draw(g_device);
                minimap::Draw(g_device);
                ImGui::PopFont();
            }
            if (recap) deathrecap::Draw(g_titleFont, g_bodyFont, minimap::BottomEdge(ImGui::GetIO().DisplaySize.y));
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
        if (photoBack) {
            photo::AfterRender(photoBack);
            photoBack->Release();
        }
        CaptureIfWanted(chain);
        if (g_launcherShown) CaptureLive(chain);
    }
    return g_present(chain, sync, flags);
}

static HRESULT STDMETHODCALLTYPE ResizeHook(IDXGISwapChain* chain, UINT count, UINT w, UINT h, DXGI_FORMAT format,
                                            UINT flags) {
    if (chain == g_swapChain && g_rtv) {
        g_rtv->Release();
        g_rtv = nullptr;
    }
    if (chain == g_swapChain) photo::OnResize();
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

// A windowed game loses its frame so the launcher can sit exactly over it. The client size
// stays the game's own render size: stretching the window to the monitor (observed on a
// 1920x1080 game on a 2560x1440 screen) left the overlay's coordinates out of step with the
// back buffer. A window smaller than its monitor is centred on it.
// Runs on the overlay thread: SetWindowPos waits for the game's window thread, never the
// render thread.
static void MakeBorderless(HWND hwnd) {
    static bool done = false;
    // Inside the launcher's window (embed.h) the launcher owns the frame and the size.
    if (done || embed::Adopted(hwnd)) return;
    done = true;
    LONG_PTR style = GetWindowLongPtrW(hwnd, GWL_STYLE);
    const LONG_PTR frame = WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
    if (!(style & frame)) {
        Log("overlay: game window is already borderless");
        return;
    }
    MONITORINFO mi{sizeof(mi)};
    if (!GetMonitorInfoW(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), &mi)) return;
    const RECT& m = mi.rcMonitor;
    RECT c{};
    GetClientRect(hwnd, &c);
    LONG w = c.right, h = c.bottom;
    LONG x = m.left + ((m.right - m.left) - w) / 2, y = m.top + ((m.bottom - m.top) - h) / 2;
    if (x < m.left) x = m.left;
    if (y < m.top) y = m.top;
    SetWindowLongPtrW(hwnd, GWL_STYLE, (style & ~frame) | WS_POPUP);
    SetWindowPos(hwnd, nullptr, x, y, w, h, SWP_FRAMECHANGED | SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOACTIVATE);
    Log("overlay: game window made borderless (%ldx%ld at %ld,%ld)", w, h, x, y);
}

// ---------------------------------------------------------------------------------------------
// Self-test ([overlay] selftest=1): once in the world, the overlay drives itself with real
// input (SendInput) and saves in-game screenshots and a report next to the DLL in selftest\.
// It checks what a player would: the mouse turns the camera with the panel closed and not
// with it open, keys don't move the character under the panel, tabs and F3 work.

using selftest::Shot;

// Mean difference per channel in a strip at the left edge, which the panel never covers.
static double StripDiff(const Shot& a, const Shot& b) {
    if (a.w == 0 || a.w != b.w || a.h != b.h) return -1;
    long long sum = 0, n = 0;
    for (int y = a.h * 15 / 100; y < a.h * 85 / 100; y += 4)
        for (int x = a.w * 2 / 100; x < a.w * 22 / 100; x += 4) {
            size_t i = (static_cast<size_t>(y) * a.w + x) * 4;
            for (int c = 0; c < 3; c++) sum += std::abs(static_cast<int>(a.bgra[i + c]) - static_cast<int>(b.bgra[i + c]));
            n += 3;
        }
    return n ? static_cast<double>(sum) / n : -1;
}

using selftest::Key;
using selftest::Mouse;
using selftest::Sweep;
using selftest::Tap;

static double Distance(const float a[3], const float b[3]) {
    double dx = a[0] - b[0], dy = a[1] - b[1], dz = a[2] - b[2];
    return std::sqrt(dx * dx + dy * dy + dz * dz);
}

static DWORD WINAPI SelfTest(LPVOID) {
    selftest::Session t("overlay: selftest", L"report.txt");
    t.Report("start (game window %p)", g_hwnd);
    bool focused = selftest::Foreground(g_hwnd);
    t.Report("game has the foreground: %s%s", focused ? "yes" : "no", focused ? "" : " (inputs may not reach the game)");

    float p0[3], p1[3];
    // 1. The world, with the minimap. Then the mouse with the panel closed: the camera turns.
    Shot world = t.TakeShot("01-world");
    Sweep(25, 0, 900);
    Sleep(400);
    Shot turned = t.TakeShot("02-camera-turned-panel-closed");
    double diffClosed = StripDiff(world, turned);
    t.Report("camera with the panel closed: picture change %.1f (big = the camera turned)", diffClosed);

    // 2. Walk forward, then sideways: the minimap probe logs the position candidates.
    bool havePos = minimap::LastPosition(p0);
    Key('W', true);
    Sleep(2500);
    Key('W', false);
    Key('D', true);
    Sleep(2000);
    Key('D', false);
    Sleep(600);
    havePos = havePos && minimap::LastPosition(p1);
    if (havePos) t.Report("walking moved the player %.2f m (position chain readable)", Distance(p0, p1));
    else t.Report("walking: position not readable with the current chain (see the minimap probe lines)");
    t.TakeShot("03-after-walk");

    // 3. The panel: the mouse, clicks and keys must not reach the game.
    SetOpen(true);
    Sleep(900);
    Shot open = t.TakeShot("04-panel-open");
    float q0[3] = {}, q1[3] = {};
    bool qa = minimap::LastPosition(q0);
    int animBefore = calls::CurrentAnimation();
    Sweep(30, 0, 700);
    Sweep(-30, 12, 700);
    Mouse(0, 0, MOUSEEVENTF_LEFTDOWN);
    Sleep(60);
    Mouse(0, 0, MOUSEEVENTF_LEFTUP);
    Tap(VK_SPACE);
    Key('W', true);
    Sleep(1200);
    Key('W', false);
    Mouse(0, 0, MOUSEEVENTF_RIGHTDOWN);
    Sleep(60);
    Mouse(0, 0, MOUSEEVENTF_RIGHTUP);
    Sleep(700);
    int animAfter = calls::CurrentAnimation();
    bool qb = qa && minimap::LastPosition(q1);
    Shot afterInput = t.TakeShot("05-panel-after-mouse-and-keys");
    double diffOpen = StripDiff(open, afterInput);
    const char* verdict = diffClosed < 0 || diffOpen < 0 ? "UNKNOWN (no screenshots)"
                          : diffClosed < 4.0          ? "INCONCLUSIVE (the camera barely moved even with the panel closed)"
                          : diffOpen < diffClosed * 0.35 ? "PASS"
                                                        : "FAIL";
    t.Report("camera with the panel open: picture change %.1f vs %.1f closed -> %s", diffOpen, diffClosed, verdict);
    if (qb) t.Report("character moved %.2f m under the panel -> %s", Distance(q0, q1), Distance(q0, q1) < 0.3 ? "PASS" : "FAIL");
    t.Report("animation before/after the inputs under the panel: %d / %d", animBefore, animAfter);
    t.Report("panel still open after the inputs: %s", g_open ? "yes" : "no");

    // 4. Tabs.
    const char* tabs[] = {"06-tab-character", "07-tab-collection", "08-tab-travel"};
    for (int i = 0; i < 3; i++) {
        g_selectTab = (i + 1) % 3;
        Sleep(500);
        t.TakeShot(tabs[i]);
    }

    // 5. Close; the mouse turns the camera again.
    SetOpen(false);
    Sleep(600);
    Shot closed = t.TakeShot("09-panel-closed");
    Sweep(-25, 0, 900);
    Sleep(400);
    Shot turnedBack = t.TakeShot("10-camera-turned-again");
    double diffAfter = StripDiff(closed, turnedBack);
    t.Report("camera after closing: picture change %.1f -> %s", diffAfter,
           diffAfter < 0 ? "UNKNOWN" : diffAfter > diffOpen * 2 && diffAfter >= 4.0 ? "PASS" : "CHECK");

    // 6. F3 hides and shows the minimap.
    Tap(VK_F3);
    Sleep(500);
    t.TakeShot("11-minimap-hidden");
    Tap(VK_F3);
    Sleep(500);
    t.TakeShot("12-minimap-shown");
    t.Report("done");
    t.Finish();
    return 0;
}

// Launcher entry self-test ([selftest] launcher_entry = 1, launcher_entry.h). Once in the world, with the launcher
// linked, it drives the "Open launcher" entry through the game's own paths and checks each step:
//  - the game's start menu opens from a fake pad START (the boot's input path) and the start menu signal sees it;
//  - the plate is drawn (screenshot), and a click (the same flag the window procedure sets), L3 (LastRealPad, as a
//    real pad reports it) or F1 brings the launcher up;
//  - the game keeps presenting frames under the launcher (never paused);
//  - the launcher closes on Esc, F1, pad B and its Back to game button, pressed inside the launcher (pipe "selftest");
//  - after each close the game has its input back and the launcher does not come back by itself within 500 ms.
// The report goes to selftest\launcher-entry.txt next to the DLL; the launcher's own pictures to DSC_SELFTEST_SHOTS.

template <class F>
static bool WaitUntil(F done, DWORD ms) {
    ULONGLONG end = GetTickCount64() + ms;
    while (GetTickCount64() < end) {
        if (done()) return true;
        Sleep(20);
    }
    return done();
}

// One pad press the game reads (fake XInput), whatever has the real foreground.
static void GamePadPress(WORD buttons, DWORD holdMs = 250) {
    // Someone is playing with a real controller: the self-test sends nothing (Michael comes first, 2026-11-08).
    if (DWORD pad = xinput::PadActiveTick(); pad && GetTickCount() - pad < 10000) {
        Log("overlay: selftest pad 0x%04x: not sent, a controller was used %lu ms ago", buttons, GetTickCount() - pad);
        return;
    }
    embed::HoldFocusForBoot(true);
    // As the boot does: the game's own window is told it is the active app (WM_ACTIVATEAPP only, the real foreground
    // does not change). DS3 reads the pad only while it thinks so, and the launcher adopting the window takes it away
    // (slot 2026-11-05: START unread until the launcher had given the game the foreground back).
    if (!keyboard::GameHasFocus()) embed::NudgeActiveForBoot();
    if (g_game == GameId::Dsr) embed::ActivateQuietly(g_hwnd, "selftest pad press");
    xinput::SetPresent(true);
    unsigned long reads0 = 0, fake0 = 0, reads1 = 0, fake1 = 0, iat0 = 0, fn0 = 0, iat1 = 0, fn1 = 0, r = 0, f = 0;
    unsigned long joy0 = 0, joyFake0 = 0, joy1 = 0, joyFake1 = 0;
    xinput::IndexCounts index0;
    xinput::IndexStats(index0);
    xinput::ReadStats(reads0, fake0);
    xinput::ReadPaths(iat0, fn0);
    gamegate::JoystickStats(joy0, joyFake0);
    // Neutral frames the game has read (3 pad reads, at most 300 ms), so the press is an edge to it. Then the press held
    // for 250 ms and until 6 reads carried it (DSR reads pad 0 twice a frame: 3 frames), at most 600 ms.
    xinput::SetFakeButtons(0);
    ULONGLONG t0 = GetTickCount64();
    Sleep(60);
    for (xinput::ReadStats(r, f); r < reads0 + 3 && GetTickCount64() - t0 < 300; xinput::ReadStats(r, f)) Sleep(10);
    unsigned long neutral = r - reads0;
    DWORD packetNeutral = xinput::LastPacket();
    xinput::SetFakeButtons(buttons);
    t0 = GetTickCount64();
    Sleep(holdMs);
    // (a short hold, for menu cursor steps: DS3's top menu repeats a held direction, inv-search run 3)
    for (xinput::ReadStats(r, f); holdMs >= 250 && f < fake0 + 6 && GetTickCount64() - t0 < 600; xinput::ReadStats(r, f)) Sleep(10);
    ULONGLONG held = GetTickCount64() - t0;
    DWORD packetPressed = xinput::LastPacket();
    xinput::SetFakeButtons(0);
    Sleep(160);
    DWORD packetAfter = xinput::LastPacket();
    xinput::ReadStats(reads1, fake1);
    xinput::ReadPaths(iat1, fn1);
    gamegate::JoystickStats(joy1, joyFake1);
    unsigned long rawList = 0, rawInfo = 0;
    xinput::RawInputCalls(rawList, rawInfo);
    embed::HoldFocusForBoot(false);
    // Whether the game read the press at all: its pad reads during the press, and how many carried it, by hook, by pad
    // index and through DirectInput; the packet numbers it got (neutral, pressed, released) and its raw input list calls.
    Log("overlay: selftest pad 0x%04x: %lu game pad read(s) (%lu through the import slot, %lu through the function), %lu "
        "with the press, %lu neutral before it, held %llu ms (focus %d); %s; DirectInput joystick: %lu read(s), %lu with the press; "
        "packets %lu/%lu/%lu; raw input list/info calls so far %lu/%lu",
        buttons, reads1 - reads0, iat1 - iat0, fn1 - fn0, fake1 - fake0, neutral, held, keyboard::GameHasFocus() ? 1 : 0,
        xinput::IndexStatsSince(index0).c_str(), joy1 - joy0, joyFake1 - joyFake0, packetNeutral, packetPressed, packetAfter,
        rawList, rawInfo);
}

// One key press the game reads through its own DirectInput keyboard (gamegate.h, the boot's key path), whatever has the
// real foreground: no SendInput, nothing reaches another program. The self-test's way into DSR's start menu when the
// fake pad's START does not open it (DSR 2026-11-05, Steam's overlay in the process: START read 30 times a press, no
// menu), so the plate, the click, L3 and the way back are still tested in the game's real menu.
// Nobody else at the PC: no real (not injected) key, click or mouse move in the last 10 s, read by realinput's
// low-level hooks, which tell the self-test's own SendInput keys from a person's (realinput.h). Until the hooks have run
// 10 s, or when they could not be installed, nobody counts as away. GetLastInputInfo counted our own keys too and needed
// a "was that ours" guess that broke (2026-11-05 07:42: our key's release read as someone at the PC).
static bool NobodyAtThePc() {
    if (!realinput::Start()) return false;
    // A controller in use is someone at the PC too (2026-11-08: a pad in use read as idle to the keyboard / mouse view).
    if (DWORD pad = xinput::PadActiveTick(); pad && GetTickCount() - pad < 10000) {
        static DWORD said = 0;
        if (pad != said) {
            said = pad;
            Log("overlay: selftest keys: a controller was used %lu ms ago; nobody at the PC = no", GetTickCount() - pad);
        }
        return false;
    }
    // The first call waits out the hooks' first 10 s (any real input in that time keeps it waiting, then refuses).
    static bool warmed = false;
    if (!warmed) {
        warmed = true;
        WaitUntil([] { return realinput::Quiet(10000); }, 11000);
    }
    return realinput::Quiet(10000);
}

// DSR: a real key event (SendInput with the virtual key and the scan code, as keyboard::Tap), only while the game's
// own window has the real foreground and nobody else is at the PC. Codex-links run 10 (2026-11-05): keybd_event keys
// with scan codes drove DSR's world and every menu (Esc opened the start menu); the key held in DirectInput's state
// bytes below (10 reads a press) opened nothing in four runs. DSR most likely takes its keys as buffered events
// (GetDeviceData), which only a real event fills. Returns false when it could not send (then the state path runs).
static bool GameKeyEvent(WORD vk, DWORD holdMs = 100) {
    if (g_game != GameId::Dsr) return false;
    // A console another program flashes up (the test stage's explorer-started copy .cmd: dba910e run 2026-11-05 16:50,
    // Windows Terminal in front for ~150 ms) moves the last-input time and shuts the gate for 10 s; the child page's two
    // keys then went to the state path and the menu never opened. So, as DsrKey does, wait up to 40 s for it to open.
    auto gateOpen = [] {
        HWND f = embed::RealForegroundWindow();
        return f && GetAncestor(f, GA_ROOT) == GetAncestor(g_hwnd, GA_ROOT) && NobodyAtThePc();
    };
    if (!gateOpen()) {
        Log("overlay: selftest key vk 0x%02x: waits for the gate (another window in front, or input not ours in the last 10 s)", vk);
        WaitUntil(gateOpen, 40000);
    }
    HWND fg = embed::RealForegroundWindow();
    if (!fg || GetAncestor(fg, GA_ROOT) != GetAncestor(g_hwnd, GA_ROOT) || !NobodyAtThePc()) {
        Log("overlay: selftest key vk 0x%02x: no key event (real foreground %p, game %p, nobody at the PC %d); state path", vk, fg,
            g_hwnd, NobodyAtThePc() ? 1 : 0);
        return false;
    }
    unsigned long calls0 = 0, events0 = 0, calls1 = 0, events1 = 0;
    gamegate::BufferedStats(calls0, events0);
    if (!keyboard::Tap(vk, holdMs)) return false;
    realinput::OwnSend();  // GetLastInputInfo's cross-check: input up to 250 ms after this is ours
    Sleep(200);
    gamegate::BufferedStats(calls1, events1);
    Log("overlay: selftest key vk 0x%02x: sent as a key event to %p; the game's buffered DirectInput reads: %lu, %lu event(s)", vk,
        fg, calls1 - calls0, events1 - events0);
    return true;
}

static void GameKeyPress(WORD vk) {
    embed::HoldFocusForBoot(true);
    if (!keyboard::GameHasFocus()) embed::NudgeActiveForBoot();
    if (g_game == GameId::Dsr) embed::ActivateQuietly(g_hwnd, "selftest key press");
    if (GameKeyEvent(vk)) {
        embed::HoldFocusForBoot(false);
        return;
    }
    unsigned long reads0 = 0, failed0 = 0, keyed0 = 0, reads1 = 0, failed1 = 0, keyed1 = 0;
    unsigned long dcalls0 = 0, devents0 = 0, dcalls1 = 0, devents1 = 0;
    gamegate::BufferedStats(dcalls0, devents0);
    gamegate::BootStats(reads0, failed0, keyed0);
    gamegate::SetBootKey(0);
    gamegate::SetBootKeys(true);
    Sleep(100);
    gamegate::SetBootKey(vk);
    ULONGLONG t0 = GetTickCount64();
    Sleep(150);
    for (gamegate::BootStats(reads1, failed1, keyed1); keyed1 < keyed0 + 6 && GetTickCount64() - t0 < 600;
         gamegate::BootStats(reads1, failed1, keyed1))
        Sleep(10);
    gamegate::SetBootKey(0);
    Sleep(160);
    gamegate::SetBootKeys(false);
    gamegate::BootStats(reads1, failed1, keyed1);
    gamegate::BufferedStats(dcalls1, devents1);
    embed::HoldFocusForBoot(false);
    Log("overlay: selftest key vk 0x%02x: %lu game keyboard read(s), %lu failed (made good), %lu with the key; buffered reads "
        "%lu, %lu event(s)", vk, reads1 - reads0, failed1 - failed0, keyed1 - keyed0, dcalls1 - dcalls0, devents1 - devents0);
}

// The key that opens and closes DSR's start menu on the keyboard: [selftest] dsr_menu_key (a key name, input.h
// ParseKey), Escape by default (DSR's default binding for the menu). Only for DSR; 0 elsewhere.
static WORD SelfTestMenuKey() {
    if (g_game != GameId::Dsr) return 0;
    wchar_t buf[32] = {};
    for (const wchar_t* file : {L"dscboot-local.ini", L"dscboot.ini"}) {
        GetPrivateProfileStringW(L"selftest", L"dsr_menu_key", L"", buf, 32, SiblingPath(file).c_str());
        if (buf[0]) break;
    }
    std::string name;
    for (const wchar_t* p = buf; *p; p++) name += static_cast<char>(*p);
    WORD vk = name.empty() ? 0 : keyboard::ParseKey(name);
    return vk ? vk : VK_ESCAPE;
}

static DWORD WINAPI LauncherEntrySelfTest(LPVOID) {
    selftest::Session t("launcher_entry: selftest", L"launcher-entry.txt");
    int pass = 0, fail = 0;
    auto check = [&](bool ok, const char* what) {
        (ok ? pass : fail)++;
        t.Report("%s: %s", ok ? "PASS" : "FAIL", what);
        return ok;
    };
    t.Report("start (%s, game window %p, launcher %s)", GameName(g_game), g_hwnd, embed::Adopted(g_hwnd) ? "adopted it" : "a window over it");

    // No start menu signal for this game (DS2 for now): with the probe on, open and close the start menu twice so the
    // probe's field diffs (launcher_entry: probe ... fields) show which field follows it. Times go in the report.
    if (!entry::HasSignal() && entry::Settings(g_game).probe) {
        for (int i = 1; i <= 2; i++) {
            t.Report("probe round %d: START (open the start menu)", i);
            GamePadPress(0x0010);
            Sleep(3000);
            t.Report("probe round %d: B (close it)", i);
            GamePadPress(0x2000);
            Sleep(3000);
        }
        t.Report("probe rounds done: compare the probe field lines at these times");
    }

    auto openMenu = [&]() {
        if (entry::FakeMenu()) {
            entry::SetFakeMenu(true);
            WaitUntil([] { return entry::IsOpen(); }, 1500);
        }
        for (int i = 0; i < 3 && !entry::IsOpen(); i++) {
            GamePadPress(0x0010);  // START
            WaitUntil([] { return entry::IsOpen(); }, 2500);
        }
        return entry::IsOpen();
    };
    // DSR only, when START did not open it: the menu key on the game's own keyboard (GameKeyPress), so the rest of
    // the round still runs in the game's real start menu. Its own check line, apart from START's.
    const WORD menuKey = SelfTestMenuKey();
    auto openMenuByKey = [&]() {
        for (int i = 0; i < 2 && !entry::IsOpen(); i++) {
            GameKeyPress(menuKey);
            WaitUntil([] { return entry::IsOpen(); }, 2500);
        }
        return entry::IsOpen();
    };
    bool keyOpened = false;  // the menu of this round was opened by the key: the key closes it too
    auto closeMenu = [&]() {
        if (entry::FakeMenu()) {
            entry::SetFakeMenu(false);
            WaitUntil([] { return !entry::IsOpen(); }, 1500);
        }
        // The game's menu itself, not the signal (ds2_field = ctx latches off under the launcher while the menu is
        // still up, and reads closed about 3.5 s after the B).
        for (int i = 0; i < 4 && entry::MenuReadsOpen(); i++) {
            // B backs out of the start menu; a menu the key opened is closed with the key (the fake pad may not reach it).
            if (keyOpened || (i >= 2 && menuKey)) GameKeyPress(menuKey);  // the key also when B did not close it twice
            else GamePadPress(0x2000);
            WaitUntil([] { return !entry::MenuReadsOpen(); }, 5000);
        }
        keyOpened = false;
        return !entry::MenuReadsOpen();
    };
    const bool ctxField = entry::Settings(g_game).field == "ctx";

    struct Way {
        const char* open;    // "click", "l3" or "f1"
        const char* kind;    // what closes it, pressed in the launcher
        const char* value;
        const char* name;
    };
    const Way ways[] = {
        {"click", "key", "Escape", "Esc"},
        {"l3", "key", "F1", "F1"},
        {"f1", "pad", "B", "pad B"},
        {"click", "action", "back_to_game", "the Back to game button"},
    };
    int n = 0;
    for (const Way& w : ways) {
        n++;
        char what[160];
        bool viaMenu = strcmp(w.open, "f1") != 0;
        if (viaMenu && !entry::HasSignal()) {
            t.Report("round %d: skipped (no start menu signal for %s: the plate and L3 are off, F1 only)", n, GameName(g_game));
            continue;
        }
        if (viaMenu) {
            snprintf(what, sizeof(what), "round %d: the start menu opens (START) and the signal sees it", n);
            char startWhat[160];
            snprintf(startWhat, sizeof(startWhat), "%s", what);
            unsigned long creates0 = 0, refused0 = 0, creates1 = 0, refused1 = 0;
            entry::StartTabCreates(creates0, refused0);
            bool opened = openMenu();
            entry::StartTabCreates(creates1, refused1);
            if (g_game == GameId::Dsr)
                t.Report("round %d: the game asked for its start menu %lu time(s), %lu got no dialog", n, creates1 - creates0,
                         refused1 - refused0);
            // DSR: a faked pad START is read by the game and never opens its start menu (2ca3dd8 run, 2026-11-05: 0 asks,
            // 3/3 rounds; a real pad untested). With the menu key to fall back on, START is informational here: the
            // round fails only if the key does not open the menu either (then START counts as failed too).
            const bool startKnownIgnored = g_game == GameId::Dsr && menuKey;
            if (opened || !startKnownIgnored) check(opened, what);
            if (!opened && g_game == GameId::Dsr && entry::OpenGateWanted()) {
                // [selftest] dsr_open_gate: START failed with the gate as the game has it; from now on the gate reads 0
                // when the game asks for its start menu, so the rest is tested in the real menu.
                entry::SetOpenGate(true);
                entry::StartTabCreates(creates0, refused0);
                opened = openMenu();
                entry::StartTabCreates(creates1, refused1);
                t.Report("round %d (gate): the game asked for its start menu %lu time(s), %lu got no dialog", n, creates1 - creates0,
                         refused1 - refused0);
                snprintf(what, sizeof(what), "round %d (gate): the start menu opens (START, dsr_open_gate) and the signal sees it", n);
                check(opened, what);
            }
            if (!opened) {
                if (!menuKey) continue;
                bool byKey = openMenuByKey();
                if (startKnownIgnored) {
                    if (byKey) t.Report("round %d: pad START ignored by DSR world, known (the menu key opened the menu)", n);
                    else check(false, startWhat);  // neither opened it: START is a real failure too
                }
                snprintf(what, sizeof(what), "round %d (key): the start menu opens (keyboard vk 0x%02x) and the signal sees it", n, menuKey);
                if (!check(byKey, what)) continue;
                keyOpened = true;
            }
            snprintf(what, sizeof(what), "round %d: the Open launcher plate is drawn", n);
            check(WaitUntil([] { return g_entryShown.load(); }, 1500), what);
            char shot[48];
            snprintf(shot, sizeof(shot), "entry-%02d-plate", n);
            t.TakeShot(shot);
        } else {
            closeMenu();
        }

        if (strcmp(w.open, "click") == 0) {
            g_entryClicked = true;  // what WndProc sets for a click on the plate
        } else if (strcmp(w.open, "l3") == 0) {
            xinput::SetTestRealButtons(0x0040);
            Sleep(200);
            xinput::SetTestRealButtons(0);
        } else if (keyboard::GameHasFocus()) {
            selftest::Tap(VK_F1);
        } else {
            t.Report("note: the game has no keyboard focus; F1's toggle is called directly");
            SetOpen(true);
        }
        snprintf(what, sizeof(what), "round %d: %s brings the launcher up", n,
                 strcmp(w.open, "click") == 0 ? "a click on the plate" : strcmp(w.open, "l3") == 0 ? "L3" : "F1");
        if (!check(WaitUntil([] { return g_launcherShown.load(); }, 3000), what)) {
            closeMenu();
            continue;
        }
        unsigned long long frames = g_frames.load();
        Sleep(1500);
        unsigned long long ran = g_frames.load() - frames;
        snprintf(what, sizeof(what), "round %d: the launcher stays up (it came up over the game)", n);
        check(g_launcherShown.load(), what);
        snprintf(what, sizeof(what), "round %d: the game keeps running under it (%llu frames in 1.5 s)", n, ran);
        check(ran >= 20, what);

        pipe::Send({"selftest", w.kind, w.value});
        snprintf(what, sizeof(what), "round %d: %s closes the launcher", n, w.name);
        check(WaitUntil([] { return !g_launcherShown.load(); }, 3000), what);
        snprintf(what, sizeof(what), "round %d: the game has its input back (gate open, pad not blocked)", n);
        check(WaitUntil([] { return !g_open && !g_gateUntilReleased && !xinput::GameBlocked() && !gamegate::Closed(); }, 2500), what);
        Sleep(500);
        snprintf(what, sizeof(what), "round %d: the launcher did not come back by itself within 500 ms", n);
        check(!g_launcherShown.load() && !g_open, what);
        if (ctxField && viaMenu) {
            // The menu is still up under where the launcher was, but its state is stale: no plate until it reads
            // closed and opens afresh.
            snprintf(what, sizeof(what), "round %d: no plate after the launcher (ctx signal latched off, menu %s)", n,
                     entry::MenuReadsOpen() ? "still reads open" : "reads closed");
            check(!entry::IsOpen() && !g_entryShown.load(), what);
        }
        closeMenu();
    }

    if (ctxField) {
        // The game's own close input turns the signal off at once (the field lags it by about 3.5 s), and L3 is the
        // game's again: it must not bring the launcher up.
        check(openMenu() && WaitUntil([] { return g_entryShown.load(); }, 1500), "ctx: the start menu opens, the plate is drawn");
        GamePadPress(0x2000);  // B, 320 ms with its release
        bool fieldStill = entry::MenuReadsOpen();
        check(!entry::IsOpen() && !g_entryShown.load(),
              fieldStill ? "ctx: B turns the signal off at once (the field still reads open)" : "ctx: B turns the signal off (the field already reads closed)");
        xinput::SetTestRealButtons(0x0040);
        Sleep(200);
        xinput::SetTestRealButtons(0);
        Sleep(800);
        check(!g_launcherShown.load() && !g_open, "ctx: L3 right after the B does not bring the launcher up");
        check(WaitUntil([] { return !entry::MenuReadsOpen(); }, 6000), "ctx: the field reads closed after the B");
        check(!entry::IsOpen() && !g_entryShown.load(), "ctx: still no signal once the field reads closed");
    }

    // A child page over the start menu hides the plate, and B back to the top page shows it again ([launcher_entry]
    // <game>_cover_classes; codex-links run 1: the plate stayed over DS3's Inventory). Right, then A: the second item
    // (DS3 Inventory); any child page counts.
    if (entry::HasCover() && !ctxField && !entry::FakeMenu()) {
        // DSR: when START does not open the menu, the menu key does (as in the rounds), and the page is then driven by
        // DSR's own keys, Right / E (enter) / Q (back), not the pad (2ca3dd8 run, 2026-11-05: pad START read and not acted
        // on, Esc as a key event opened the menu 3/3; DSR's prompts: arrows select, E enter, Q close).
        bool opened = openMenu();
        if (!opened && menuKey && openMenuByKey()) {
            opened = true;
            keyOpened = true;
            t.Report("child page: the start menu opened by the key (vk 0x%02x); the page is driven by Right / E / Q", menuKey);
        }
        const bool keys = keyOpened;
        auto press = [&](WORD pad, WORD vk) {
            if (keys) GameKeyPress(vk);
            else GamePadPress(pad);
        };
        // DS2: the icon row's full pages in turn (Equipment, Inventory, Status), the cursor left on the last one after each
        // B. The other three icons (messages, Gestures, System) open a short list under their icon, below the row and clear
        // of the plate, so the row is still the menu's top page there (run 2026-11-08 19:44). The other games: the second
        // item (DS3 Inventory).
        const int pages = g_game == GameId::Ds2 ? 3 : 1;
        if (pages > 1 && check(opened && WaitUntil([] { return g_entryShown.load(); }, 1500), "child pages: the start menu opens, the plate is drawn")) {
            for (int pg = 0; pg < pages && !ShuttingDown(); pg++) {
                if (pg) press(0x0008, VK_RIGHT);
                Sleep(300);
                press(0x1000, 'E');
                char what[96], shot[40];
                snprintf(what, sizeof(what), "child page %d: it opens and reads as a child page", pg + 1);
                check(WaitUntil([] { return entry::Covered(); }, 3000), what);
                snprintf(what, sizeof(what), "child page %d: the plate is hidden under it (the start menu still reads open)", pg + 1);
                check(WaitUntil([] { return !g_entryShown.load(); }, 1500) && entry::IsOpen(), what);
                snprintf(shot, sizeof(shot), "entry-child-page-%d", pg + 1);
                t.TakeShot(shot);
                press(0x2000, 'Q');
                snprintf(what, sizeof(what), "child page %d: B goes back to the top page and the plate shows again", pg + 1);
                check(WaitUntil([] { return !entry::Covered(); }, 3000) && WaitUntil([] { return g_entryShown.load(); }, 1500), what);
            }
        } else if (pages == 1 && check(opened && WaitUntil([] { return g_entryShown.load(); }, 1500), "child page: the start menu opens, the plate is drawn")) {
            press(0x0008, VK_RIGHT);  // right
            Sleep(300);
            press(0x1000, 'E');  // A / E: enter
            check(WaitUntil([] { return entry::Covered(); }, 3000), "child page: Inventory opens over the start menu and reads as a child page");
            check(WaitUntil([] { return !g_entryShown.load(); }, 1500) && entry::IsOpen(),
                  "child page: the plate is hidden under it (the start menu still reads open)");
            t.TakeShot("entry-child-page");
            press(0x2000, 'Q');  // B / Q: back to the top page
            check(WaitUntil([] { return !entry::Covered(); }, 3000), "child page: B goes back to the start menu's top page");
            check(WaitUntil([] { return g_entryShown.load(); }, 1500), "child page: the plate is drawn again on the top page");
            t.TakeShot("entry-child-back");
        }
        closeMenu();
    }

    Sleep(2000);
    check(!entry::IsOpen() && !g_entryShown.load(), "back in the world: no start menu signal, no plate");
    xinput::SetPresent(false);
    entry::SetOpenGate(false);
    t.Report("RESULT %s: %d passed, %d failed", fail ? "FAIL" : "PASS", pass, fail);
    t.Finish();
    return 0;
}

// The calls on the watched classes whose name starts with prefix (launcher_entry's counters, probe classes too) moved
// within ms.
static bool ClassBusy(const char* prefix, DWORD ms = 700) {
    uint64_t before = entry::ClassCalls(prefix);
    Sleep(ms);
    return entry::ClassCalls(prefix) != before;
}

// DSR's world acts only on real key events (2ca3dd8: fake XInput and DirectInput state are read and ignored; the travel
// runs of 2026-11-05 02:08-03:38 moved nothing with A or the stick). One key through GameKeyEvent: sent only while
// DSR's window is the real foreground and nobody else is at the PC. When it cannot be sent, the DSR test stops there
// (g_dsrStopped): someone is at the PC or another window is in front.
// A console another program opens for a moment (an explorer-started .cmd: travel run 2026-11-05 13:25) takes the
// foreground and moves the last-input time; the gate then stays shut for its full 10 s. So a key waits up to 40 s for
// the gate to open again (DSR back in front, NobodyAtThePc), then goes out; the gate itself is unchanged.
static bool g_dsrStopped = false;
static bool DsrKey(selftest::Session& t, WORD vk, DWORD holdMs = 100) {
    if (g_dsrStopped) return false;
    auto gateOpen = [] {
        HWND fg = embed::RealForegroundWindow();
        return fg && GetAncestor(fg, GA_ROOT) == GetAncestor(g_hwnd, GA_ROOT) && NobodyAtThePc();
    };
    if (!gateOpen()) {
        t.Report("dsr: key 0x%02x waits for the gate (another window in front, or input not ours in the last 10 s)", vk);
        if (!WaitUntil(gateOpen, 40000)) {
            g_dsrStopped = true;
            t.Report("dsr: STOPPED: key 0x%02x could not be sent as a real key in 40 s (DSR not in front, or someone at the PC)", vk);
            return false;
        }
    }
    embed::ActivateQuietly(g_hwnd, "selftest key");
    if (GameKeyEvent(vk, holdMs)) return true;
    g_dsrStopped = true;
    t.Report("dsr: STOPPED: key 0x%02x could not be sent as a real key (DSR not in front, or someone at the PC)", vk);
    return false;
}

// DSR: two movement keys held together as real key events (a diagonal, camera-relative), under DsrKey's gate.
static bool DsrChord(selftest::Session& t, WORD vk1, WORD vk2, DWORD holdMs) {
    if (!vk2) return DsrKey(t, vk1, holdMs);
    if (g_dsrStopped) return false;
    auto gateOpen = [] {
        HWND fg = embed::RealForegroundWindow();
        return fg && GetAncestor(fg, GA_ROOT) == GetAncestor(g_hwnd, GA_ROOT) && NobodyAtThePc();
    };
    if (!gateOpen() && !WaitUntil(gateOpen, 40000)) {
        g_dsrStopped = true;
        t.Report("dsr: STOPPED: keys 0x%02x+0x%02x could not be sent as real keys in 40 s (DSR not in front, or someone at the PC)", vk1, vk2);
        return false;
    }
    embed::ActivateQuietly(g_hwnd, "selftest key");
    INPUT in[2] = {};
    const WORD vks[2] = {vk1, vk2};
    for (int k = 0; k < 2; k++) {
        in[k].type = INPUT_KEYBOARD;
        in[k].ki.wVk = vks[k];
        in[k].ki.wScan = static_cast<WORD>(MapVirtualKeyW(vks[k], MAPVK_VK_TO_VSC));
    }
    SendInput(2, in, sizeof(INPUT));
    Sleep(holdMs);
    for (auto& i : in) i.ki.dwFlags |= KEYEVENTF_KEYUP;
    SendInput(2, in, sizeof(INPUT));
    realinput::OwnSend();
    Sleep(200);
    Log("overlay: selftest keys 0x%02x+0x%02x: sent as key events (held %lu ms)", vk1, vk2, holdMs);
    return true;
}

// The interact key, then up to waitMs for the bonfire's talk menu (FrpgMenuDlgTalk) to run. E: the game's own prompt
// reads "E: Rest at bonfire" (run 6, 2026-11-07, shot travel-dsr-nav-at-fire, 1 m from Firelink's fire); Q is only
// the fallback. The earlier blind runs never stood in the prompt's range. Diagnostics: FrpgMenuDlgMapAction and
// FrpgEventConditionTalk (probe classes via [launcher_entry] dsr_probe) are logged before the key; neither tracks the
// prompt (MapAction ran always in one run and never in the next; ConditionTalk never ran).
static bool DsrTryRest(selftest::Session& t, DWORD waitMs, bool& sent) {
    static bool promptShot = false;
    bool prompt = ClassBusy("FrpgMenuDlgMapAction", 600);
    bool talkCond = ClassBusy("FrpgEventConditionTalk", 300);
    Log("overlay: selftest dsr: before interact: FrpgMenuDlgMapAction %s, FrpgEventConditionTalk %s (calls %llu / %llu)",
        prompt ? "busy" : "quiet", talkCond ? "busy" : "quiet", (unsigned long long)entry::ClassCalls("FrpgMenuDlgMapAction"),
        (unsigned long long)entry::ClassCalls("FrpgEventConditionTalk"));
    if (prompt && !promptShot) {
        promptShot = true;
        t.TakeShot("travel-dsr-prompt");
        t.Report("dsr: action prompt dialog (FrpgMenuDlgMapAction) busy at the fire");
    }
    sent = DsrKey(t, 'E');
    if (sent && WaitUntil([] { return ClassBusy("FrpgMenuDlgTalk", 400); }, waitMs)) {
        t.Report("dsr: E opened the bonfire menu");
        return true;
    }
    if (!sent) return false;
    sent = DsrKey(t, 'Q');
    if (sent && WaitUntil([] { return ClassBusy("FrpgMenuDlgTalk", 400); }, waitMs)) {
        t.Report("dsr: Q opened the bonfire menu (E did not)");
        return true;
    }
    return false;
}

// DSR: walk to the bonfire's talk host by measurement, face it, interact. The "Rest at bonfire" prompt shows only within
// about 1.2 m of the fire and facing it; the blind key routes below never got there (travel runs 2026-11-05/06). The
// player's position is the minimap's live one, which is in the MSB's frame (after the warp it read Firelink's restart
// point 00 within 0.15 m, 2026-11-07). The host is Firelink's from its MSB (m10_02_00_00: c1000_0000, entity 1020960,
// 0.5 m above the fire o0200 / bonfire 1021960). Camera-relative keys are mapped to world directions by tapping W and D
// and reading how the player moved; then steps in the nearest of 8 directions until within 1.2 m, a short tap toward it
// to face it, and DsrTryRest. Returns false (the blind route follows) when the position is unreadable or the player is
// not near Firelink's fire. Run 7, 2026-11-07: sat down in 6 steps, travel self-test 11/11.
static bool SitDsrMeasured(selftest::Session& t) {
    float host[3], dist = 0, p0[3], p1[3];
    const float firelink[3] = {-51.80f, -60.10f, 55.70f};
    float pl[3];
    if (!minimap::LastPosition(pl)) {
        t.Report("dsr: nav: the player's position is unreadable; blind route");
        return false;
    }
    host[0] = firelink[0], host[1] = firelink[1], host[2] = firelink[2];
    dist = std::sqrt((host[0] - pl[0]) * (host[0] - pl[0]) + (host[2] - pl[2]) * (host[2] - pl[2]));
    t.Report("dsr: nav: player at %.2f, %.2f, %.2f; Firelink's talk host (MSB) %.2f m away", pl[0], pl[1], pl[2], dist);
    if (dist > 10.0f) {
        t.Report("dsr: nav: the player is not near Firelink's fire in the MSB's frame (or another bonfire); blind route");
        return false;
    }
    auto measure = [&](WORD vk, float out[2]) {
        if (!minimap::LastPosition(p0) || !DsrKey(t, vk, 150)) return false;
        Sleep(500);
        if (!minimap::LastPosition(p1)) return false;
        float dx = p1[0] - p0[0], dz = p1[2] - p0[2], l = std::sqrt(dx * dx + dz * dz);
        if (l < 0.05f) return false;
        out[0] = dx / l, out[1] = dz / l;
        return true;
    };
    float fwd[2], right[2];
    if (!measure('W', fwd) || !measure('D', right)) {
        t.Report("dsr: nav: W / D did not move the player measurably; blind route");
        return false;
    }
    Log("overlay: selftest dsr nav: camera forward %.2f,%.2f right %.2f,%.2f (world x,z)", fwd[0], fwd[1], right[0], right[1]);
    const WORD dirs[8][2] = {{'W', 0}, {'W', 'D'}, {'D', 0}, {'D', 'S'}, {'S', 0}, {'S', 'A'}, {'A', 0}, {'A', 'W'}};
    const float a[8] = {1, 0.707f, 0, -0.707f, -1, -0.707f, 0, 0.707f}, b[8] = {0, 0.707f, 1, 0.707f, 0, -0.707f, -1, -0.707f};
    auto best = [&](float dx, float dz) {
        int k = 0;
        float bestDot = -2;
        for (int i = 0; i < 8; i++) {
            float vx = a[i] * fwd[0] + b[i] * right[0], vz = a[i] * fwd[1] + b[i] * right[1];
            float l = std::sqrt(vx * vx + vz * vz);
            float dot = l > 0 ? (vx * dx + vz * dz) / l : -2;
            if (dot > bestDot) bestDot = dot, k = i;
        }
        return k;
    };
    bool sent = false;
    for (int step = 0; step < 14 && !ShuttingDown(); step++) {
        float p[3];
        if (!minimap::LastPosition(p)) return false;
        float dx = host[0] - p[0], dz = host[2] - p[2], d = std::sqrt(dx * dx + dz * dz);
        int k = best(dx / std::max(d, 0.01f), dz / std::max(d, 0.01f));
        Log("overlay: selftest dsr nav: step %d: %.2f m to the host; key %c%c", step, d, static_cast<char>(dirs[k][0]),
            dirs[k][1] ? static_cast<char>(dirs[k][1]) : ' ');
        if (d <= 1.2f) {
            if (!DsrChord(t, dirs[k][0], dirs[k][1], 60)) return false;  // face it
            Sleep(400);
            t.TakeShot("travel-dsr-nav-at-fire");
            if (DsrTryRest(t, 3000, sent)) {
                t.Report("dsr: nav: sat down at the bonfire (%.2f m from the host)", d);
                Sleep(800);
                return true;
            }
            if (!sent) return false;
            t.TakeShot("travel-dsr-nav-after-keys");  // sat down but the menu went unseen, or nothing happened
            // Not answered: back off a little and come in again from a slightly different angle.
            if (!DsrChord(t, dirs[(k + 4) % 8][0], dirs[(k + 4) % 8][1], 150)) return false;
            Sleep(500);
            continue;
        }
        DWORD hold = static_cast<DWORD>(std::min(400.0f, std::max(80.0f, (d - 0.8f) * 180.0f)));
        if (!DsrChord(t, dirs[k][0], dirs[k][1], hold)) return false;
        Sleep(450);
    }
    t.Report("dsr: nav: no bonfire menu after 14 measured steps");
    t.TakeShot("travel-dsr-nav-end");
    return false;
}

// DSR: sit at the bonfire. The measured route first; when it cannot run (another bonfire, no position), the blind
// route: E at the warp spawn point, then a step back toward the camera (S, 0.4 s) and short steps left (A, 0.12 s each),
// up to six positions, and at each one after the first the character turned to the 8 camera-relative directions with
// a short tap (two keys for the diagonals) and E tried after each.
static bool SitDsr(selftest::Session& t) {
    if (SitDsrMeasured(t)) return true;
    if (g_dsrStopped) return false;
    const WORD steps[6][2] = {{0, 0}, {'S', 400}, {'A', 120}, {'A', 120}, {'A', 120}, {'A', 120}};
    const WORD dirs[8][2] = {{'W', 0}, {'W', 'D'}, {'D', 0}, {'D', 'S'}, {'S', 0}, {'S', 'A'}, {'A', 0}, {'A', 'W'}};
    bool sent = false;
    for (int i = 0; i < 6 && !ShuttingDown(); i++) {
        if (steps[i][0]) {
            if (!DsrKey(t, steps[i][0], steps[i][1])) return false;
            Sleep(800);
            char shot[40];
            snprintf(shot, sizeof(shot), "travel-dsr-step-%d", i);
            t.TakeShot(shot);
        }
        if (DsrTryRest(t, i == 0 ? 4000 : 2500, sent)) {
            t.Report("dsr: sat down at the bonfire on try %d", i + 1);
            Sleep(800);
            return true;
        }
        if (!sent) return false;
        if (i == 0) continue;  // the warp spawn point: too far for any facing
        for (int d = 0; d < 8 && !ShuttingDown(); d++) {
            if (!DsrChord(t, dirs[d][0], dirs[d][1], 90)) return false;
            Sleep(350);
            if (DsrTryRest(t, 2500, sent)) {
                char shot[40];
                snprintf(shot, sizeof(shot), "travel-dsr-faced-%d-%d", i, d);
                t.TakeShot(shot);
                t.Report("dsr: sat down at the bonfire at position %d, facing %c%c", i + 1, static_cast<char>(dirs[d][0]),
                         dirs[d][1] ? static_cast<char>(dirs[d][1]) : ' ');
                Sleep(800);
                return true;
            }
            if (!sent) return false;
        }
    }
    t.Report("dsr: no bonfire menu after six positions, each with 8 facings (FrpgMenuDlgTalk quiet)");
    return false;
}

// DSR has no Travel menu opener of ours. The boot put the character at a bonfire ([autoboot] warp_bonfire): sit there
// with A and try the bonfire menu's items from the top (a talk list, FrpgMenuDlgTalk; which items it has depends on the
// character) until one opens FrpgMenuDlgWarp. An item that is not Warp is backed out of with B until the character has
// left the bonfire, so every try sits down again on the first item.
static bool OpenDsrWarpMenu(selftest::Session& t) {
    for (int item = 0; item < 8 && !ShuttingDown(); item++) {
        if (!ClassBusy("FrpgMenuDlgTalk") && !SitDsr(t)) {
            t.TakeShot("travel-dsr-no-menu");
            return false;
        }
        if (item == 0) t.TakeShot("travel-dsr-bonfire-menu");
        for (int d = 0; d < item; d++) {
            if (!DsrKey(t, VK_DOWN)) return false;
            Sleep(250);
        }
        if (!DsrKey(t, 'E')) return false;
        if (WaitUntil([] { return entry::TravelMenuOpen(); }, 3000)) {
            t.Report("dsr: the bonfire menu's item %d opened the Warp menu", item + 1);
            return true;
        }
        char shot[40];
        snprintf(shot, sizeof(shot), "travel-dsr-item-%d", item + 1);
        t.TakeShot(shot);
        t.Report("dsr: the bonfire menu's item %d is not Warp", item + 1);
        for (int b = 0; b < 3 && ClassBusy("FrpgMenuDlgTalk"); b++) {
            if (!DsrKey(t, 'Q')) return false;  // back
            Sleep(1500);
        }
        Sleep(2500);  // standing up
    }
    t.Report("dsr: no item of the bonfire menu opened the Warp menu (no Lordvessel for this character?)");
    return false;
}

// DS2: A at the bonfire until its menu's scene (FeSceneTestBonfire) runs. The first A of a boot can go unanswered with
// "Rest at bonfire" on screen (travel run 2026-11-05 02:42: the game read it 15 times, sat down only on the next A), so
// up to three, 5 s apart. Then 1.5 s for the menu to settle.
// Never an A once the Travel list reads open: in the acceptance run of 2026-11-06 21:52 (arriving at Fire Keeper's
// Dwelling) FeSceneTestBonfire stayed quiet although the character sat, the further A presses chose an area and then a
// bonfire in DS2's own list, DS2 travelled by itself and closed the menu under the tabs.
static bool SitDs2(selftest::Session& t) {
    for (int i = 0; i < 3 && !ShuttingDown(); i++) {
        if (entry::TravelMenuOpen()) {
            t.Report("ds2: the Travel list is already open after A number %d", i);
            return true;
        }
        GamePadPress(0x1000);
        if (WaitUntil([] { return ClassBusy("FeSceneTestBonfire", 400) || entry::TravelMenuOpen(); }, 5000)) {
            if (i) t.Report("ds2: sat down on A number %d", i + 1);
            Sleep(1500);
            return true;
        }
    }
    t.Report("ds2: no bonfire menu after three A (FeSceneTestBonfire quiet)");
    return false;
}

// DS2's bonfire menu: A sits down, its first item is Travel, A opens the list of areas, A an area's bonfires.
// [selftest] travel_probe = 1: no travel class is watched yet, so this boot finds one. It walks world, bonfire menu,
// area list, bonfire list, area list (B), bonfire menu (B), area list (A) for 4 s each, keeps the class slots that ran
// in every list window and in none of the others, and picks the steadiest (PickTravelSignal, behind the travel latch).
// It leaves the menu on the bonfire menu either way.
static bool ProbeDs2TravelSignal(selftest::Session& t) {
    struct Window {
        const char* what;
        bool list;
        std::vector<entry::ClassCounts> start, end;
    };
    Window w[7] = {{"world", false}, {"bonfire menu", false}, {"area list", true}, {"bonfire list", true},
                   {"area list (B)", true}, {"bonfire menu (B)", false}, {"area list (A)", true}};
    const WORD before[7] = {0, 0x1000, 0x1000, 0x1000, 0x2000, 0x2000, 0x1000};
    for (int i = 0; i < 7 && !ShuttingDown(); i++) {
        // Sitting down: until the bonfire menu's scene runs (the 02:10 run's fixed 3.5 s missed an unanswered first A,
        // so every later window was one step behind its name).
        if (i == 1) {
            SitDs2(t);
        } else if (before[i]) {
            GamePadPress(before[i]);
            Sleep(1500);
        }
        w[i].start = entry::Counters();
        Sleep(4000);
        w[i].end = entry::Counters();
        char shot[40];
        snprintf(shot, sizeof(shot), "travel-ds2-probe-%d", i);
        t.TakeShot(shot);
    }
    struct Pick {
        std::string name;
        int slot;
        uint64_t least;
    };
    std::vector<Pick> picks;
    for (size_t c = 0; c < w[0].end.size(); c++) {
        for (size_t s = 0; s < w[0].end[c].calls.size(); s++) {
            if (s == 0) continue;  // the destructor
            bool ok = true;
            uint64_t least = UINT64_MAX;
            std::string line;
            for (auto& win : w) {
                if (c >= win.end.size() || c >= win.start.size()) {
                    ok = false;
                    break;
                }
                uint64_t n = win.end[c].calls[s] - win.start[c].calls[s];
                line += " " + std::to_string(n);
                if (win.list ? n == 0 : n != 0) ok = false;
                if (win.list) least = std::min(least, n);
            }
            if (line.find_first_not_of(" 0") != std::string::npos)
                t.Report("ds2 probe %s slot %zu:%s", w[0].end[c].name.c_str(), s, line.c_str());
            if (ok) picks.push_back({w[0].end[c].name, static_cast<int>(s), least});
        }
    }
    t.Report("ds2 probe: %zu class slot(s) ran only while the travel list was up (windows: world, bonfire menu, area "
             "list, bonfire list, area list, bonfire menu, area list)", picks.size());
    // Back to the bonfire menu.
    GamePadPress(0x2000);
    Sleep(1500);
    if (picks.empty()) return false;
    std::sort(picks.begin(), picks.end(), [](const Pick& a, const Pick& b) { return a.least > b.least; });
    for (size_t i = 0; i < picks.size() && i < 8; i++)
        t.Report("ds2 probe candidate %s slot %d (at least %llu calls a list window)", picks[i].name.c_str(), picks[i].slot,
                 (unsigned long long)picks[i].least);
    t.Report("ds2 probe PICK %s slot %d", picks[0].name.c_str(), picks[0].slot);
    return entry::PickTravelSignal(picks[0].name, picks[0].slot);
}

// ---- Inventory search self-test ([selftest] inv_search = 1; inv_search.h). Opens the start menu and the item list,
// then searches for items far from the cursor and checks the game's own cursor lands on each (keyboard and pad), that
// Esc closes only the page, and in DS3 the same in an Equipment list. Report: selftest\inv-search.txt.

// The start menu entry's look and timing ([selftest] entry_look = 1): the start menu opened and closed a few times by the
// game's own START and B (the fake pad), with frames while it is open, right after the close press (60 ms and 180 ms:
// the entry must already be gone while the menu fades), and once the menu is gone. Then A on its top page (a page opens
// over it): frames at 60 ms and 500 ms. Report: selftest\entry-look.txt.
static bool EntryLookWanted() {
    for (const wchar_t* file : {L"dscboot-local.ini", L"dscboot.ini"})
        if (GetPrivateProfileIntW(L"selftest", L"entry_look", 0, SiblingPath(file).c_str()) != 0) return true;
    return false;
}

static DWORD WINAPI EntryLookSelfTest(LPVOID) {
    selftest::Session t("entry look: selftest", L"entry-look.txt");
    int pass = 0, fail = 0;
    auto check = [&](bool ok, const char* what) {
        (ok ? pass : fail)++;
        t.Report("%s: %s", ok ? "PASS" : "FAIL", what);
        return ok;
    };
    t.Report("game %s", GameName(g_game));
    // A box the save left up at arrival: B first.
    GamePadPress(0x2000, 200);
    Sleep(900);
    for (int round = 1; round <= 2; round++) {
        GamePadPress(0x0010, 200);  // START
        bool open = WaitUntil([] { return g_entryShown.load(); }, 4000);
        char what[96], shot[40];
        snprintf(what, sizeof(what), "round %d: the start menu opens and the entry shows", round);
        check(open, what);
        Sleep(700);
        snprintf(shot, sizeof(shot), "el-%d-open", round);
        t.TakeShot(shot);
        // B: the menu closes; the entry goes with the press.
        xinput::SetPresent(true);
        xinput::SetFakeButtons(0x2000);
        Sleep(60);
        snprintf(shot, sizeof(shot), "el-%d-close-060ms", round);
        t.TakeShot(shot);
        Sleep(120);
        xinput::SetFakeButtons(0);
        snprintf(shot, sizeof(shot), "el-%d-close-180ms", round);
        t.TakeShot(shot);
        xinput::SetPresent(false);
        Sleep(1200);
        snprintf(shot, sizeof(shot), "el-%d-closed", round);
        t.TakeShot(shot);
        snprintf(what, sizeof(what), "round %d: the menu is closed and the entry gone", round);
        check(!g_entryShown.load(), what);
        Sleep(800);
    }
    // A on the top page: a page of the menu opens over it.
    GamePadPress(0x0010, 200);
    if (check(WaitUntil([] { return g_entryShown.load(); }, 4000), "the start menu opens again")) {
        Sleep(700);
        xinput::SetPresent(true);
        xinput::SetFakeButtons(0x1000);
        Sleep(60);
        t.TakeShot("el-3-confirm-060ms");
        Sleep(140);
        xinput::SetFakeButtons(0);
        Sleep(300);
        t.TakeShot("el-3-page-500ms");
        xinput::SetPresent(false);
        GamePadPress(0x2000, 200);
        Sleep(700);
        GamePadPress(0x2000, 200);
        Sleep(1200);
    }
    check(!g_entryShown.load(), "back in the world: no entry");
    t.Report("RESULT %s: %d passed, %d failed", fail ? "FAIL" : "PASS", pass, fail);
    t.Finish();
    return 0;
}

static bool InvSearchSelfTestWanted() {
    for (const wchar_t* file : {L"dscboot-local.ini", L"dscboot.ini"})
        if (GetPrivateProfileIntW(L"selftest", L"inv_search", 0, SiblingPath(file).c_str()) != 0) return true;
    return false;
}

// A press on the real pad as the search page reads it (xinput::SetTestRealButtons; the game never sees it).
static void SearchPadTap(WORD buttons) {
    xinput::SetTestRealButtons(buttons);
    Sleep(110);
    xinput::SetTestRealButtons(0);
    Sleep(110);
}

static DWORD WINAPI InvSearchSelfTest(LPVOID) {
    selftest::Session t("inv search: selftest", L"inv-search.txt");
    int pass = 0, fail = 0;
    auto check = [&](bool ok, const char* what) {
        (ok ? pass : fail)++;
        t.Report("%s: %s", ok ? "PASS" : "FAIL", what);
        return ok;
    };
    const bool dsr = g_game == GameId::Dsr;
    auto press = [&](WORD padButton, WORD vk) {
        if (dsr) DsrKey(t, vk);
        else GamePadPress(padButton, (padButton & 0x000F) ? 90 : 250);  // d-pad steps short: DS3's menus repeat
        Sleep(450);
    };
    auto plateUp = [] { return invsearch::TestState().plate; };
    t.Report("game %s", GameName(g_game));

    // The start menu, then its item list (DS3 / DS2: START, Right, A; DSR: Esc, E with the bag first).
    if (dsr) {
        press(0, VK_ESCAPE);
        Sleep(600);
        press(0, 'E');
    } else {
        // The top page's cursor may sit on any icon (run 1: START, Right, A opened Status, the cursor was already on
        // Inventory): Right then A first, then back (B) and one to the left each time, reopening the menu if B closed it.
        static const WORD kSteps[] = {0x0008, 0x0004, 0x0004, 0x0004};
        for (int k = 0; k < 4 && !plateUp() && !ShuttingDown(); k++) {
            if (k) {
                press(0x2000, 0);  // B: back to the top page
                Sleep(500);
            }
            for (int i = 0; i < 3 && !entry::MenuReadsOpen() && !entry::IsOpen(); i++) {
                press(0x0010, 0);  // START
                WaitUntil([] { return entry::MenuReadsOpen() || entry::IsOpen(); }, 2500);
                Sleep(400);
            }
            press(kSteps[k], 0);
            press(0x1000, 0);
            if (WaitUntil(plateUp, 2500)) break;
            t.Report("menu: try %d opened no item list (covered %d)", k + 1, entry::Covered() ? 1 : 0);
            char shot[24];
            snprintf(shot, sizeof(shot), "is-00-try%d", k + 1);
            t.TakeShot(shot);
        }
    }
    if (!check(WaitUntil(plateUp, 3000), "an item list opens and the SEARCH plate shows over it")) {
        t.TakeShot("is-00-no-list");
        t.Report("RESULT FAIL: %d passed, %d failed", pass, fail);
        t.Finish();
        return 0;
    }
    Sleep(400);
    t.TakeShot("is-01-plate");

    // The fullest category (DS3: RB through the tabs, then LB back to the fullest; DSR: Right / Left).
    if (g_game != GameId::Ds2) {
        invsearch::TestView v;
        int best = 0, bestCount = 0, steps = 0;
        if (invsearch::TestReadList(v)) bestCount = v.count;
        t.Report("category 0: %d entries", bestCount);
        for (int i = 1; i <= 6; i++) {
            press(0x0200, VK_RIGHT);
            steps = i;
            invsearch::TestView w;
            int n = invsearch::TestReadList(w) ? w.count : -1;
            t.Report("category %d: %d entries", i, n);
            if (n > bestCount) best = i, bestCount = n;
        }
        for (int i = steps; i > best; i--) press(0x0100, VK_LEFT);
        Sleep(500);
    }

    auto runTargets = [&](const char* where, int round0) {
        invsearch::TestView v;
        if (!check(invsearch::TestReadList(v) && v.count > 0, "the open list reads in full")) return;
        int named = 0;
        for (const auto& n : v.names)
            if (!n.empty()) named++;
        t.Report("%s: %d entries, %d named, cursor %d, columns %d", where, v.count, named, v.cursor, v.columns);
        for (int i = 0; i < v.count && i < 12; i++) t.Report("  [%d] 0x%08X %s", i, v.ids[i], v.names[i].c_str());
        if (v.count > 12) t.Report("  ... [%d] 0x%08X %s", v.count - 1, v.ids[v.count - 1], v.names[v.count - 1].c_str());
        if (!check(named > 0, "the items have names")) return;
        // Targets: the last named item (a long way down), the first one (back up), one at the start of a row near the
        // middle (the press from its right).
        int last = -1, first = -1, mid = -1, cols = v.columns > 0 ? v.columns : 1;
        for (int i = v.count - 1; i >= 0 && last < 0; i--)
            if (!v.names[i].empty()) last = i;
        for (int i = 0; i < v.count && first < 0; i++)
            if (!v.names[i].empty()) first = i;
        for (int i = (v.count / 2) / cols * cols; i < v.count && mid < 0; i += cols)
            if (!v.names[i].empty() && i != last && i != first) mid = i;
        struct Pick {
            int index;
            bool pad;
        };
        std::vector<Pick> picks = {{last, false}, {first, true}};
        if (mid >= 0) picks.push_back({mid, false});
        int round = round0;
        for (const Pick& p : picks) {
            if (p.index < 0 || ShuttingDown()) continue;
            round++;
            const std::string& name = v.names[p.index];
            std::string folded = invsearch_model::Fold(name), query;
            // The first two words (or the first one for the pad).
            size_t sp = folded.find(' ');
            if (p.pad) query = folded.substr(0, sp == std::string::npos ? folded.size() : sp);
            else {
                size_t sp2 = sp == std::string::npos ? std::string::npos : folded.find(' ', sp + 1);
                query = folded.substr(0, sp2 == std::string::npos ? folded.size() : sp2);
            }
            if (p.pad && query.size() > 4) query.resize(4);
            char what[200];
            snprintf(what, sizeof(what), "%s round %d: the page opens (%s) for \"%s\" (index %d)", where, round,
                     p.pad ? "pad L3" : "keyboard", name.c_str(), p.index);
            if (p.pad) {
                xinput::SetTestRealButtons(0x0040);
                Sleep(150);
                xinput::SetTestRealButtons(0);
            } else {
                invsearch::TestOpen(false);
            }
            if (!check(WaitUntil([] { return invsearch::TestState().open; }, 2000), what)) continue;
            if (p.pad) {
                // Clear the remembered query (X deletes it at once when it is selected), then type on the letter board.
                SearchPadTap(0x4000);
                int row = 0, col = 0;
                for (char c : query) {
                    int r = 0, k = 0;
                    if (!invsearch_model::BoardFind(c, r, k)) continue;
                    while (row != r) {
                        SearchPadTap(r > row ? 0x0002 : 0x0001);
                        invsearch_model::BoardStep(row, col, 0, r > row ? 1 : -1);
                    }
                    while (col != k) {
                        SearchPadTap(k > col ? 0x0008 : 0x0004);
                        invsearch_model::BoardStep(row, col, k > col ? 1 : -1, 0);
                    }
                    SearchPadTap(0x1000);
                }
            } else {
                invsearch::TestKey(VK_DELETE);
                for (char c : query) invsearch::TestChar(c);
            }
            Sleep(350);
            invsearch::TestView s = invsearch::TestState();
            int pos = -1;
            for (size_t i = 0; i < s.results.size(); i++)
                if (s.results[i] == p.index) pos = static_cast<int>(i);
            snprintf(what, sizeof(what), "%s round %d: \"%s\" typed, %zu match(es), the item among them (at %d)", where, round,
                     s.query.c_str(), s.results.size(), pos);
            char shot[48];
            snprintf(shot, sizeof(shot), "is-%02d-typed", round);
            t.TakeShot(shot);
            if (!check(s.query == query && pos >= 0, what)) {
                invsearch::TestKey(VK_ESCAPE);
                WaitUntil([] { return !invsearch::TestState().jumping && !invsearch::TestState().open; }, 3000);
                continue;
            }
            if (p.pad) {
                SearchPadTap(0x8000);  // Y: to the results
                for (int i = 0; i < pos; i++) SearchPadTap(0x0002);
                SearchPadTap(0x1000);
            } else {
                for (int i = 0; i < pos; i++) invsearch::TestKey(VK_DOWN);
                Sleep(150);
                invsearch::TestKey(VK_RETURN);
            }
            // (step mode can take a few seconds on a long list; it gives up by itself at 30 s)
            bool done = WaitUntil([] { invsearch::TestView x = invsearch::TestState(); return !x.open && !x.jumping; }, 33000);
            int target = p.index;
            bool landed = done && WaitUntil([target] { return invsearch::TestState().cursor == target; }, 1500);
            invsearch::TestView after = invsearch::TestState();
            t.Report("%s round %d: jump: %s", where, round, after.lastJump.c_str());
            snprintf(what, sizeof(what), "%s round %d: the game's cursor is on it (cursor %d, wanted %d)", where, round, after.cursor,
                     p.index);
            check(landed, what);
            invsearch::TestView again;
            if (invsearch::TestReadList(again) && again.cursor >= 0 && again.cursor < again.count) {
                snprintf(what, sizeof(what), "%s round %d: the highlighted item is the one found (0x%08X)", where, round,
                         again.ids[again.cursor]);
                check(again.ids[again.cursor] == v.ids[p.index], what);
            }
            Sleep(500);
            snprintf(shot, sizeof(shot), "is-%02d-jumped", round);
            t.TakeShot(shot);
        }
        // Esc closes the page only: the game's list stays open under it.
        invsearch::TestOpen(false);
        if (WaitUntil([] { return invsearch::TestState().open; }, 2000)) {
            invsearch::TestKey(VK_DELETE);
            for (char c : std::string("qqzzxv")) invsearch::TestChar(c);
            Sleep(300);
            check(invsearch::TestState().results.empty(), "a name no item has: no matches");
            char shot[48];
            snprintf(shot, sizeof(shot), "is-%02d-none", round0 + 9);
            t.TakeShot(shot);
            invsearch::TestKey(VK_ESCAPE);
            check(WaitUntil([] { invsearch::TestView x = invsearch::TestState(); return !x.open && !x.jumping; }, 2500),
                  "Esc closes the page");
            Sleep(800);
            check(plateUp(), "the game's item list is still open after Esc (the plate shows again)");
        }
    };
    runTargets(g_game == GameId::Ds3 ? "inventory" : dsr ? "dsr inventory" : "ds2 inventory", 0);

    if (g_game == GameId::Ds3 && !ShuttingDown()) {
        // An Equipment list: back to the top page, Left to Equipment, A, then A on the first slot (right hand weapon 1).
        press(0x2000, 0);
        Sleep(500);
        press(0x0004, 0);
        press(0x1000, 0);
        Sleep(600);
        press(0x1000, 0);
        if (check(WaitUntil(plateUp, 4000), "an Equipment list opens with the plate")) {
            t.TakeShot("is-20-equip");
            runTargets("equipment", 20);
            press(0x2000, 0);
        }
    }
    if (dsr && !ShuttingDown()) {
        // DSR's Equipment: Q back to the menu's tabs, Right to Equipment, E, then E on the first slot. Its item list is
        // a slot's: choosing a search result there equips it and the game goes back to the Equipment page itself.
        press(0, 'Q');
        Sleep(500);
        press(0, VK_RIGHT);
        press(0, 'E');
        Sleep(700);
        t.TakeShot("is-19-equip-page");
        press(0, 'E');
        if (check(WaitUntil(plateUp, 4000), "an Equipment list opens with the search entry")) {
            Sleep(400);
            t.TakeShot("is-20-equip");
            invsearch::TestView v;
            // [inv_search] dsr_list_dump = 1 (dscboot-local.ini): the list object's first bytes while it is open and after it closed, as
            // files beside the report, to find what tells the two apart.
            static uintptr_t dumpObject = 0;
            auto dump = [&](const wchar_t* name) {
                if (!GetPrivateProfileIntW(L"inv_search", L"dsr_list_dump", 0, SiblingPath(L"dscboot-local.ini").c_str()) || !dumpObject) return;
                std::vector<uint8_t> bytes(0x600);
                if (!SafeRead(reinterpret_cast<void*>(dumpObject), bytes.data(), bytes.size())) return;
                FILE* f = _wfopen(SiblingPath((std::wstring(L"selftest/") + name).c_str()).c_str(), L"wb");
                if (!f) return;
                fwrite(bytes.data(), 1, bytes.size(), f);
                fclose(f);
            };
            if (invsearch::TestReadList(v)) dumpObject = v.menu;
            dump(L"dsr-list-open1.bin");
            Sleep(900);
            dump(L"dsr-list-open2.bin");
            std::string want;
            int at = -1;
            if (invsearch::TestReadList(v))
                for (int i = v.count - 1; i >= 0 && want.empty(); i--)
                    if (!v.names[i].empty()) want = v.names[i], at = i;
            t.Report("dsr equipment: %d entries, cursor %d, choosing \"%s\" (index %d)", v.count, v.cursor, want.c_str(), at);
            invsearch::TestOpen(false);
            if (check(!want.empty() && WaitUntil([] { return invsearch::TestState().open; }, 2000), "the page opens over the Equipment list")) {
                invsearch::TestKey(VK_DELETE);
                for (char c : want) invsearch::TestChar(c >= 'A' && c <= 'Z' ? static_cast<char>(c - 'A' + 'a') : c);
                Sleep(450);
                t.TakeShot("is-21-typed");
                invsearch::TestView s = invsearch::TestState();
                int pos = -1;
                for (int i = 0; i < static_cast<int>(s.results.size()); i++)
                    if (s.results[i] == at) pos = i;
                check(pos >= 0, "the item is among the matches");
                for (int i = 0; i < pos; i++) invsearch::TestKey(VK_DOWN);
                Sleep(150);
                invsearch::TestKey(VK_RETURN);
                check(WaitUntil([] { invsearch::TestView x = invsearch::TestState(); return !x.open && !x.jumping; }, 33000),
                      "the choice ends (jump and equip press)");
                t.Report("jump: %s", invsearch::TestState().lastJump.c_str());
                // The game goes back to the Equipment page with the item in the slot (the shot shows it). DSR keeps
                // calling the list's object under that page (run4, 2026-11-15); codex_item tells by its shown word that
                // the list is closed, so the search entry must be gone here and back when the slot's list opens again.
                Sleep(1500);
                dump(L"dsr-list-closed1.bin");
                Sleep(900);
                dump(L"dsr-list-closed2.bin");
                check(!plateUp(), "back on the Equipment page: no search entry (the list is closed)");
                t.TakeShot("is-21-equipped");
                press(0, 'E');
                check(WaitUntil(plateUp, 4000), "the slot's list opened again: the search entry is back");
                Sleep(400);
                t.TakeShot("is-22-reopened");
            }
        }
    }
    // Out of the menus.
    for (int i = 0; i < 3; i++) press(0x2000, 'Q');
    Sleep(800);
    check(!invsearch::TestState().plate, "back in the world: no plate");
    t.Report("RESULT %s: %d passed, %d failed", fail ? "FAIL" : "PASS", pass, fail);
    t.Finish();
    return 0;
}

static bool TravelProbeWanted() {
    for (const wchar_t* file : {L"dscboot-local.ini", L"dscboot.ini"}) {
        int v = static_cast<int>(GetPrivateProfileIntW(L"selftest", L"travel_probe", -1, SiblingPath(file).c_str()));
        if (v >= 0) return v == 1;
    }
    return false;
}

// The cross-game travel pages over the game's own Travel menu ([selftest] travel = 1, travel_tabs.h): open the menu
// (DS3: the overlay's same-game opener; DSR: sit at the bonfire the boot warped to and find Warp; DS2: sit, Travel, after
// the probe above when asked for), check that it reads open and that the tabs show, page through DS1 / DS2 / DS3 with
// RB (the pad as only dscboot reads it, so the game sees nothing) with a screenshot of each page, and close it with B.
// Never picks a bonfire: no trip is made.
static DWORD WINAPI TravelTabsSelfTest(LPVOID) {
    selftest::Session t("travel_tabs: selftest", L"travel-tabs.txt");
    int pass = 0, fail = 0;
    auto check = [&](bool ok, const char* what) {
        (ok ? pass : fail)++;
        t.Report("%s: %s", ok ? "PASS" : "FAIL", what);
        return ok;
    };
    t.Report("start (%s, game window %p)", GameName(g_game), g_hwnd);
    const ULONGLONG testStarted = GetTickCount64();
    t.TakeShot("travel-00-arrival");  // where the boot put the character, before the test moves anything
    travel_tabs::ForceCrossModeForTest();
    const char* own = g_game == GameId::Dsr ? "dsr" : g_game == GameId::Ds2 ? "ds2" : "ds3";
    bool opened = false;
    if (g_game == GameId::Ds3) {
        // A box the save left up at arrival (travel1, 2026-11-16: an item's text over the world) would cover the menu:
        // B on the fake pad closes it (in the world, B only rolls).
        GamePadPress(0x2000, 250);
        Sleep(900);
        g_pendingTravelMenu = true;
        opened = WaitUntil([] { return entry::TravelMenuOpen(); }, 6000);
    } else if (g_game == GameId::Dsr) {
        // [selftest] dsr_give_item = <goods id> (2510: the Lordvessel), test boots of a throwaway save copy only: the
        // game's own item get before sitting down, to see whether the bonfire menu then offers Warp.
        int give = static_cast<int>(GetPrivateProfileIntW(L"selftest", L"dsr_give_item", 0, SiblingPath(L"dscboot-local.ini").c_str()));
        if (give > 0) {
            std::string why;
            bool ok = calls::DsrGiveItem(0x40000000u, static_cast<uint32_t>(give), 1, why);
            t.Report("dsr: item get goods %d: %s", give, ok ? "called" : why.c_str());
            Sleep(3000);  // the "item received" box, then let it go
            if (ok) {
                t.TakeShot("travel-dsr-item");
                DsrKey(t, 'E');
                Sleep(1000);
            }
        }
        opened = !g_dsrStopped && OpenDsrWarpMenu(t);
    } else if (g_game == GameId::Ds2) {
        if (TravelProbeWanted()) {
            if (!ProbeDs2TravelSignal(t)) t.Report("ds2: the probe picked no travel signal");
        } else {
            SitDs2(t);
        }
        t.TakeShot("travel-ds2-bonfire-menu");
        if (!entry::TravelMenuOpen()) GamePadPress(0x1000);  // A: Travel (never into an open Travel list)
        opened = WaitUntil([] { return entry::TravelMenuOpen(); }, 4000);
    }
    if (!check(opened, "the Travel menu opens and reads open (TravelMenuOpen)")) {
        t.Report("RESULT FAIL: %d passed, %d failed", pass, fail);
        t.Finish();
        return 0;
    }
    check(WaitUntil([] { return travel_tabs::Showing(); }, 3000), "the DS1 / DS2 / DS3 tabs show over it");
    char what[96];
    snprintf(what, sizeof(what), "it opens on %s's own page", own);
    check(travel_tabs::PageGame() == own, what);
    char shot[32];
    snprintf(shot, sizeof(shot), "travel-01-%s", own);
    t.TakeShot(shot);
    // RB walks the pages in their order (DS1, DS2, DS3, wrapping) from the game's own, back to it on the third.
    const char* pages[3] = {"dsr", "ds2", "ds3"};
    int home = g_game == GameId::Dsr ? 0 : g_game == GameId::Ds2 ? 1 : 2;
    for (int i = 0; i < 3; i++) {
        const char* expect = pages[(home + 1 + i) % 3];
        xinput::SetTestRealButtons(0x0200);  // RB
        Sleep(200);
        xinput::SetTestRealButtons(0);
        Sleep(400);
        snprintf(what, sizeof(what), "RB pages to %s", expect);
        check(travel_tabs::PageGame() == expect, what);
        snprintf(shot, sizeof(shot), "travel-%02d-%s", i + 2, expect);
        if (i < 2) t.TakeShot(shot);
        if (i < 2) {
            snprintf(what, sizeof(what), "on the %s page the game's own input is held back", expect);
            check(xinput::GameBlocked() && gamegate::Closed(), what);
        }
    }
    snprintf(what, sizeof(what), "back on %s's own page the game has its input", own);
    check(WaitUntil([] { return !xinput::GameBlocked() && !gamegate::Closed(); }, 1500), what);

    // [selftest] travel_pick_<this game> = <target game> <id>[,<id>...] (cross-travel acceptance runs): page to the
    // target game's tab, move down its rows (the pad as only dscboot reads it) until the first wanted bonfire is
    // selected, and confirm with A: the tabs send the real "travel" line, so the launcher makes the trip. Once per game
    // and run folder (a marker beside the ini), so the arrival back in a game the chain started from does not pick
    // again. The menu is left open for the trip; the report ends "RESULT PICK".
    // Self-test only: read from dscboot-local.ini (never the production dscboot.ini), and parsed only while the travel
    // self-test switch is on (travel_tabs::ParsePickSetting returns nothing otherwise; travel_tabs_test.cpp).
    {
        std::wstring key = std::wstring(L"travel_pick_") + (g_game == GameId::Dsr ? L"dsr" : g_game == GameId::Ds2 ? L"ds2" : L"ds3");
        wchar_t buf[256] = {};
        GetPrivateProfileStringW(L"selftest", key.c_str(), L"", buf, 256, SiblingPath(L"dscboot-local.ini").c_str());
        std::string pick;
        for (wchar_t* c = buf; *c; ++c) pick += static_cast<char>(*c);
        std::wstring marker = SiblingPath((std::wstring(L"travel-pick-") + (key.c_str() + 12) + L".done").c_str());
        travel_tabs::PickSetting setting;
        bool wanted = travel_tabs::ParsePickSetting(travel_tabs::SelfTestWanted(), pick, setting);
        if (!pick.empty() && !wanted) t.Report("pick: \"%s\" ignored (self-test off, or not \"<game> <id>[,<id>...]\")", pick.c_str());
        if (wanted && GetFileAttributesW(marker.c_str()) == INVALID_FILE_ATTRIBUTES) {
            const std::string& target = setting.target;
            const std::vector<int>& ids = setting.ids;
            t.Report("pick: %s, wanted %s", target.c_str(), pick.c_str());
            for (int i = 0; i < 3 && travel_tabs::PageGame() != target; i++) {
                xinput::SetTestRealButtons(0x0200);  // RB
                Sleep(200);
                xinput::SetTestRealButtons(0);
                Sleep(400);
            }
            snprintf(what, sizeof(what), "pick: RB reaches the %s page", target.c_str());
            if (check(travel_tabs::PageGame() == target, what)) {
                int found = -1;
                std::string seen;
                for (int step = 0; step < 40 && found < 0; step++) {
                    xinput::SetTestRealButtons(0x0002);  // d-pad down: the next bonfire row
                    Sleep(150);
                    xinput::SetTestRealButtons(0);
                    Sleep(250);
                    int sel = travel_tabs::SelectedBonfire();
                    if (seen.size() < 200) seen += std::to_string(sel) + " ";
                    for (int id : ids)
                        if (sel == id) found = id;
                    if (step > 0 && seen.size() > 2 && sel < 0) break;
                }
                t.TakeShot("travel-pick-selected");
                snprintf(what, sizeof(what), "pick: a wanted %s bonfire is on its page and selected", target.c_str());
                if (!check(found >= 0, what)) {
                    t.Report("pick: rows selected while moving down: %s", seen.c_str());
                } else {
                    HANDLE h = CreateFileW(marker.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                    if (h != INVALID_HANDLE_VALUE) CloseHandle(h);
                    // Not before 30 s after the self-test began, about what a person takes to sit, open Travel and
                    // choose: the launcher drops a travel line while the arrival's curtain is still closing
                    // (TravelAsync returns on _launching without a word; acceptance run 2026-11-06 21:36: a pick 5 s
                    // after WARP ok made no trip).
                    while (GetTickCount64() < testStarted + 30000 && !ShuttingDown()) Sleep(250);
                    t.TakeShot("travel-pick-selected-confirm");
                    xinput::SetTestRealButtons(0x1000);  // A: travel
                    Sleep(200);
                    xinput::SetTestRealButtons(0);
                    t.Report("pick: A on %s bonfire %d: the tabs send \"travel %s %d\"; the launcher makes the trip", target.c_str(),
                             found, target.c_str(), found);
                    t.Report("RESULT PICK %s: %d passed, %d failed", fail ? "FAIL" : "PASS", pass, fail);
                    t.Finish();
                    return 0;
                }
            }
        } else if (wanted) {
            t.Report("pick: %s already done in this run (marker); the menu is closed instead", pick.c_str());
        }
    }
    // B on the game's own page closes its menu (the game reads it; a press or two, as the game wants).
    // DSR: Q, its back key, as a real key event (its world ignores the fake pad).
    for (int i = 0; i < 3 && entry::TravelMenuOpen(); i++) {
        if (g_game == GameId::Dsr) DsrKey(t, 'Q');
        else GamePadPress(0x2000);
        WaitUntil([] { return !entry::TravelMenuOpen(); }, 2500);
    }
    check(!entry::TravelMenuOpen(), g_game == GameId::Dsr ? "Q (DSR's back key) closes the Warp menu" : "B closes the Travel menu");
    check(WaitUntil([] { return !travel_tabs::Showing(); }, 1500), "the tabs go with it");
    t.Report("RESULT %s: %d passed, %d failed", fail ? "FAIL" : "PASS", pass, fail);
    t.Finish();
    return 0;
}

static BOOL CALLBACK FindGameWindow(HWND hwnd, LPARAM param) {
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid == GetCurrentProcessId() && IsWindowVisible(hwnd) && !embed::OwnedHere(hwnd)) {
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
        // The panel's game calls (travel, quitout) are DS3-only so far (docs/research/overlay.md,
        // plan step 4); DSR and DS2 get the minimap HUD and the launcher over the game.
        if ((!minimap::Enabled() && !perfhud::Enabled() && !g_config.enabled) || (g_game != GameId::Dsr && g_game != GameId::Ds2)) {
            Log("overlay: not available for %s yet", GameName(g_game));
            return 0;
        }
        // The launcher over the game works for any game; only the built-in panel is DS3's.
        g_launcherOnly = g_config.enabled;
        if (g_config.enabled) Log("overlay: panel not available for %s; launcher mode only", GameName(g_game));
        g_config.selftest = false;
    }
    static Model model(GameName(g_game));
    g_model = &model;
    photo::LoadSettings(g_game);
    Log("overlay: start game=%s hotkey=0x%x rest_anims=%s mode=%s borderless=%d", GameName(g_game),
        g_config.hotkey, g_config.restAnims.c_str(), g_config.mode.c_str(), g_config.borderless);
    // Read once here, before the render thread draws anything that asks for it.
    entry::Settings(g_game);

    GameState state(g_game);
    ULONGLONG start = GetTickCount64();
    // Arxan unpacks the code a few seconds in; keep scanning until the anchor is there.
    while (!state.Resolved() && GetTickCount64() - start < 120000 && !ShuttingDown()) {
        state.Resolve();
        if (!state.Resolved()) Sleep(1000);
    }
    calls::Init(state);
    Log("overlay: game calls: %s", calls::Describe().c_str());

    HWND window = nullptr;
    while (!window && !ShuttingDown()) {
        EnumWindows(FindGameWindow, reinterpret_cast<LPARAM>(&window));
        if (!window) Sleep(500);
    }
    // Nothing D3D happens during boot: a probe device made while the game is still starting
    // its own is one more risk at the title screen, and the overlay is only for the world.
    while (!ShuttingDown() && state.PlayerLoaded() != Tri::Yes) Sleep(250);
    if (ShuttingDown()) return 0;
    if (!InstallD3DHooks()) {
        Log("overlay: RESULT off (no Present hook)");
        return 0;
    }
    // The input gate, the XInput hooks and the borderless window wait until the player is in
    // the world: during auto boot the title screen must see every press untouched.
    pipe::OnConnect(SendHello);
    pipe::Start(g_config.pipeName);
    deathrecap::Start(g_game);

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

    // Quit Game to the title in Collection play closes the game (dscboot.ini [overlay] cross_mode, written by the launcher).
    const bool titleExitOn = GetPrivateProfileIntW(L"overlay", L"cross_mode", 0, SiblingPath(L"dscboot.ini").c_str()) == 1;
    title_exit::Watch titleWatch(g_game == GameId::Ds2 ? 4000 : title_exit::Watch::kHoldMs);
    bool lastTitleInWorld = false;
    Tri lastTitle = Tri::Unknown;
    Log("title exit: %s", titleExitOn ? "on (Quit Game closes the game)" : "off");
    int loggedAnim = -2;
    ULONGLONG lastAnimLog = 0, lastHookTry = 0;
    int hooks = 0;
    while (true) {
        // The game is closing: no more reads, game calls or launcher commands (shutdown.h).
        if (ShuttingDown()) return 0;
        ULONGLONG now = GetTickCount64();
        if (!g_inWorld && state.PlayerLoaded() == Tri::Yes) {
            g_inWorld = true;
            Log("overlay: player in the world; %s", g_config.enabled ? "panel ready" : "HUD only (minimap / performance)");
            attune_range::Configure(g_game);  // [attune] menu_range: Attune Magic lists the ports' rows (overlay on or off)
            if (g_config.enabled) {
                std::string gateLog;
                gamegate::Install(gateLog);
                Log("overlay: input gate: %s", gateLog.c_str());
                entry::Install(g_game);
                codexprobe::Install(g_game);
                travel_tabs::Configure(g_game);
                attune_page::Configure(g_game);
                invsearch::Configure(g_game);
                travel_tabs::GuardLoadedCharacter(g_game);  // Collection play: the trip's character or the game closes now
            }
        }
        entry::ProbeTick(now);
        codexprobe::Tick();
        static ULONGLONG worldAt = 0;
        static bool selftestStarted = false;
        if (g_inWorld && !worldAt) worldAt = now;
        static bool entryTestStarted = false;
        static const bool entryTestWanted = entry::SelfTestWanted();
        if (entryTestWanted && g_config.enabled && worldAt && !entryTestStarted && now - worldAt > 8000 &&
            pipe::Connected() && !g_open) {
            entryTestStarted = true;
            HANDLE t = CreateThread(nullptr, 0, LauncherEntrySelfTest, nullptr, 0, nullptr);
            if (t) CloseHandle(t);
        }
        static bool entryLookStarted = false;
        static const bool entryLookWanted = EntryLookWanted();
        if (entryLookWanted && g_config.enabled && worldAt && !entryLookStarted && now - worldAt > 12000 && !g_open && !g_launcherShown) {
            entryLookStarted = true;
            HANDLE t = CreateThread(nullptr, 0, EntryLookSelfTest, nullptr, 0, nullptr);
            if (t) CloseHandle(t);
        }
        static bool invSearchTestStarted = false;
        static const bool invSearchTestWanted = InvSearchSelfTestWanted();
        if (invSearchTestWanted && g_config.enabled && worldAt && !invSearchTestStarted && now - worldAt > 12000 && !g_open &&
            !g_launcherShown) {
            invSearchTestStarted = true;
            HANDLE t = CreateThread(nullptr, 0, InvSearchSelfTest, nullptr, 0, nullptr);
            if (t) CloseHandle(t);
        }
        static bool travelTestStarted = false;
        static const bool travelTestWanted = travel_tabs::SelfTestWanted();
        // After the launcher entry test when both are asked for (they share the pad's test path).
        if (travelTestWanted && g_config.enabled && worldAt && !travelTestStarted && now - worldAt > 10000 && pipe::Connected() &&
            !g_open && !g_launcherShown && (!entryTestWanted || entryTestStarted)) {
            travelTestStarted = true;
            HANDLE t = CreateThread(nullptr, 0, TravelTabsSelfTest, nullptr, 0, nullptr);
            if (t) CloseHandle(t);
        }
        if (g_config.selftest && g_config.enabled && worldAt && !selftestStarted && now - worldAt > 6000) {
            selftestStarted = true;
            HANDLE t = CreateThread(nullptr, 0, SelfTest, nullptr, 0, nullptr);
            if (t) CloseHandle(t);
        }
        // DSR acts on its pad and keys only once its window has had WM_ACTIVATE (embed.h ActivateQuietly): once the
        // launcher has adopted the window, and each time the launcher goes back down over the game.
        if (g_game == GameId::Dsr && g_inWorld && g_config.enabled && g_hwnd) {
            static bool adoptedSeen = false, shownBefore = false;
            bool adopted = embed::Adopted(g_hwnd), shown = g_launcherShown.load();
            if (adopted && !adoptedSeen) embed::ActivateQuietly(g_hwnd, "adopted by the launcher");
            else if (shownBefore && !shown) embed::ActivateQuietly(g_hwnd, "the launcher went back down");
            adoptedSeen = adopted;
            shownBefore = shown;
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

        minimap::Tick(GameName(g_game), state.PlayerPtr(), state.WorldPtr());
        photo::SetPlayer(g_inWorld ? state.PlayerPtr() : 0);
        // "View area in Codex" while resting at a bonfire (codex_link.h): the block the minimap reads, and the position
        // so the launcher can tell the areas of a shared block apart by the nearest bonfire.
        // DSR has no animation reader, so its resting comes from the bonfire's menus (codexnpc::MenuResting); its map
        // id, when the minimap has none (no block maps drawn yet), from PlayerIns+0x5D0 (minimap.cpp's packed id).
        if (g_config.enabled && (g_resting || codexnpc::MenuResting()) && codexlink::Enabled()) {
            std::string mapId = minimap::CurrentMapId();
            if (mapId.empty() && g_game == GameId::Dsr) {
                uintptr_t player = state.PlayerPtr();
                int32_t packed = 0;
                if (player && ReadI32(player + 0x5D0, packed) && packed > 0)
                    mapId = minimap::MapIdFromPacked(static_cast<uint32_t>(packed));
            }
            float pos[3];
            bool havePos = minimap::LastPosition(pos);
            if (!mapId.empty()) codexlink::Offer(codexlink::Kind::Area, codexlink::AreaQuery(g_game, mapId, havePos ? pos : nullptr));
        } else {
            // Up from the fire: the entry goes with the rest, not when its offer runs out 1.5 s later.
            codexlink::Withdraw(codexlink::Kind::Area);
        }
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

        // The hello again once the world is up and whenever the offered calls change: the one at connect comes before
        // the world, when DS2's quit cannot be offered yet (its game state reads a loading value then, 0x13).
        static std::string offeredCalls = "\x01";
        if (g_inWorld && pipe::Connected()) {
            std::string offered = calls::OfferedCalls();
            if (offered != offeredCalls) {
                offeredCalls = offered;
                Log("overlay: calls offered now: \"%s\"; hello again", offered.c_str());
                SendHello();
            }
        }
        // What is equipped right now, on every change (equip_live.h): the launcher's Equipment page and the next game follow it.
        if (pipe::Connected()) {
            std::vector<std::string> equipped;
            if (equip_live::Poll(g_game, now, state.PlayerLoaded() == Tri::Yes, equipped)) pipe::Send(equipped);
            // What is carried (held and the game's own box), on every change (inv_live.h), in chunks.
            std::vector<std::vector<std::string>> carried;
            if (inv_live::Poll(g_game, now, state.PlayerLoaded() == Tri::Yes, carried))
                for (auto& line : carried) pipe::Send(line);
        }
        for (auto& msg : pipe::Receive()) {
            if (inv_apply::Accept(g_game, msg)) continue;  // box_put / box_take: queued for the Present hook
            // "photo" "on" / "off": Photo mode from the launcher over the game (it closes itself first).
            if (msg.size() >= 2 && msg[0] == "photo") {
                photo::Request(msg[1] == "on");
                continue;
            }
            std::lock_guard<std::mutex> lock(g_modelMutex);
            model.Apply(msg);
        }
        bool linked = pipe::Connected();
        bool closeRequest;
        {
            std::lock_guard<std::mutex> lock(g_modelMutex);
            if (!linked) model.ForgetLauncher();
            g_launcherPidSeen = model.LauncherPid();
            closeRequest = model.TakeCloseRequest();
        }
        // "Back to game" in the launcher, or the launcher went away while it was the overlay.
        if ((closeRequest || !linked) && g_launcherShown) {
            Log("overlay: %s", closeRequest ? "the launcher asked to go back to the game" : "the launcher link dropped");
            SetOpen(false);
        }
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
            // Only in the world, with no load and no quit already under way; otherwise an answer at once, never silence
            // (the launcher falls back to closing the game in the world). No save-in-progress signal is known yet.
            Log("quit: requested");
            const char* busy = state.PlayerLoaded() != Tri::Yes ? "not in the world"
                               : state.Loading() == Tri::Yes    ? "loading"
                               : g_waitingForTitle             ? "a quit is already under way"
                                                               : nullptr;
            bool ok = !busy && calls::QuitToTitle();
            if (ok) {
                g_waitingForTitle = true;
            } else {
                Log("quit: unresolved (%s)", busy ? busy : "no quit call for this game build, or its anchor did not check out");
                pipe::Send({"quit_failed"});
            }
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
            Log("quit: ok (at title)");
            pipe::Send({"at_title"});
        }
        // Quit Game from the game's own menu in Collection play: the game saved and stands at its title screen. The
        // launcher closes it and the player is back at the bonfire (title_exit_model.h; the title signals: games.cpp
        // AtTitle). A trip the launcher asked for answers with at_title above instead.
        if (titleExitOn) {
            int32_t igt = -1;
            Tri title = state.AtTitle(&igt);
            bool inWorld = state.PlayerLoaded() == Tri::Yes;
            if (inWorld != lastTitleInWorld || title != lastTitle) {
                Log("title exit: player %s, title %s (igt %d)", inWorld ? "in the world" : "gone",
                    title == Tri::Yes ? "yes" : title == Tri::No ? "no" : "unknown", igt);
                lastTitleInWorld = inWorld;
                lastTitle = title;
            }
            if (titleWatch.Update({inWorld, title == Tri::Yes, g_waitingForTitle || g_travelling, now})) {
                bool linked = pipe::Connected();
                Log("title exit: the player quit to the title screen; %s", linked ? "asking the launcher to close the game" : "no launcher link, left at the title");
                if (linked) pipe::Send({"left_to_title"});
            }
        }
        Sleep(100);
    }
}

bool InWorld() { return g_inWorld; }
HWND GameWindow() { return g_hwnd; }
void ClosePanel() { SetOpen(false); }

bool RealKeyForTest(WORD vk, DWORD holdMs) {
    if (g_game != GameId::Dsr || !g_hwnd) return false;
    auto gateOpen = [] {
        HWND fg = embed::RealForegroundWindow();
        return fg && GetAncestor(fg, GA_ROOT) == GetAncestor(g_hwnd, GA_ROOT) && NobodyAtThePc();
    };
    if (!WaitUntil(gateOpen, 40000)) {
        Log("test: real key 0x%02x not sent: DSR not in front, or someone at the PC, for 40 s", vk);
        return false;
    }
    embed::ActivateQuietly(g_hwnd, "test real key");
    return GameKeyEvent(vk, holdMs);
}

}  // namespace overlay
}  // namespace autoboot
