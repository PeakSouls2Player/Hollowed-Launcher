// Draws the native-style prompts, search page and travel pages (src/native_ui.cpp, src/travel_tabs_draw.cpp) over a saved frame of a game's real menu and
// writes the result as a PNG, with nothing on screen: D3D11 WARP renders into a texture, WIC reads and writes PNGs.
// The drawing code is the overlay's own, so the picture is what the game shows.
//   native_ui_render <ds3|dsr|ds2> <frame.png> <out.png> <font dir with EBGaramond.ttf> [--style <menu-style dir>]
//                    [--mode guide|page|loose|travel] [--page dsr|ds2|ds3] [--pad 0|1] [--board 0|1] [--query text] [--area x0,y0,x1,y1]
//                    [--erase x0,y0,x1,y1[;x0,y0,x1,y1...]] [--at x,y]
// --erase covers older plates baked into the frame with the pixels just above them.
// Build (from native/AutoBoot):
//   x86_64-w64-mingw32-g++ -std=c++17 -O1 -static -Isrc -Ivendor/imgui -Ivendor/imgui/backends -o native_ui_render.exe
//     test/native_ui_render.cpp src/native_ui.cpp src/game_font.cpp src/entry_plate.cpp src/menu_style.cpp
//     src/inv_search_model.cpp src/travel_tabs_draw.cpp src/travel_tabs_model.cpp src/overlay_model.cpp vendor/imgui/imgui*.cpp vendor/imgui/backends/imgui_impl_dx11.cpp
//     -ld3d11 -ld3dcompiler -lwindowscodecs -lole32 -luuid
#include <windows.h>
#include <d3d11.h>
#include <wincodec.h>

#include <cstdarg>
#include <cstdio>
#include <string>
#include <vector>

#include "entry_plate.h"
#include "menu_style.h"
#include "native_ui.h"
#include "overlay_model.h"
#include "travel_tabs_draw.h"
#include "imgui.h"
#include "imgui_impl_dx11.h"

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

static bool LoadPng(const wchar_t* path, std::vector<uint8_t>& rgba, UINT& w, UINT& h) {
    IWICImagingFactory* f = nullptr;
    if (FAILED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&f)))) return false;
    IWICBitmapDecoder* dec = nullptr;
    IWICBitmapFrameDecode* frame = nullptr;
    IWICFormatConverter* conv = nullptr;
    bool ok = SUCCEEDED(f->CreateDecoderFromFilename(path, nullptr, GENERIC_READ, WICDecodeMetadataCacheOnLoad, &dec)) &&
              SUCCEEDED(dec->GetFrame(0, &frame)) && SUCCEEDED(f->CreateFormatConverter(&conv)) &&
              SUCCEEDED(conv->Initialize(frame, GUID_WICPixelFormat32bppRGBA, WICBitmapDitherTypeNone, nullptr, 0,
                                         WICBitmapPaletteTypeCustom)) &&
              SUCCEEDED(conv->GetSize(&w, &h));
    if (ok) {
        rgba.resize(size_t(w) * h * 4);
        ok = SUCCEEDED(conv->CopyPixels(nullptr, w * 4, UINT(rgba.size()), rgba.data()));
    }
    if (conv) conv->Release();
    if (frame) frame->Release();
    if (dec) dec->Release();
    f->Release();
    return ok;
}

static bool SavePng(const wchar_t* path, const uint8_t* bgra, UINT w, UINT h, UINT stride) {
    IWICImagingFactory* f = nullptr;
    if (FAILED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&f)))) return false;
    IWICStream* s = nullptr;
    IWICBitmapEncoder* enc = nullptr;
    IWICBitmapFrameEncode* frame = nullptr;
    WICPixelFormatGUID fmt = GUID_WICPixelFormat32bppBGRA;  // the PNG encoder's own format
    bool ok = SUCCEEDED(f->CreateStream(&s)) && SUCCEEDED(s->InitializeFromFilename(path, GENERIC_WRITE)) &&
              SUCCEEDED(f->CreateEncoder(GUID_ContainerFormatPng, nullptr, &enc)) &&
              SUCCEEDED(enc->Initialize(s, WICBitmapEncoderNoCache)) && SUCCEEDED(enc->CreateNewFrame(&frame, nullptr)) &&
              SUCCEEDED(frame->Initialize(nullptr)) && SUCCEEDED(frame->SetSize(w, h)) &&
              SUCCEEDED(frame->SetPixelFormat(&fmt)) && IsEqualGUID(fmt, GUID_WICPixelFormat32bppBGRA) &&
              SUCCEEDED(frame->WritePixels(h, stride, stride * h, const_cast<uint8_t*>(bgra))) &&
              SUCCEEDED(frame->Commit()) && SUCCEEDED(enc->Commit());
    if (frame) frame->Release();
    if (enc) enc->Release();
    if (s) s->Release();
    f->Release();
    return ok;
}

static ID3D11ShaderResourceView* Texture(ID3D11Device* dev, const void* rgba, UINT w, UINT h) {
    D3D11_TEXTURE2D_DESC d{};
    d.Width = w;
    d.Height = h;
    d.MipLevels = 1;
    d.ArraySize = 1;
    d.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    d.SampleDesc.Count = 1;
    d.Usage = D3D11_USAGE_DEFAULT;
    d.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    D3D11_SUBRESOURCE_DATA data{rgba, w * 4, 0};
    ID3D11Texture2D* tex = nullptr;
    ID3D11ShaderResourceView* srv = nullptr;
    if (SUCCEEDED(dev->CreateTexture2D(&d, &data, &tex))) {
        dev->CreateShaderResourceView(tex, nullptr, &srv);
        tex->Release();
    }
    return srv;
}

int wmain(int argc, wchar_t** argv) {
    if (argc < 5) {
        fprintf(stderr, "usage: native_ui_render <ds3|dsr|ds2> <frame.png> <out.png> <font dir> [options]\n");
        return 2;
    }
    GameId game = wcscmp(argv[1], L"dsr") == 0 ? GameId::Dsr : wcscmp(argv[1], L"ds2") == 0 ? GameId::Ds2 : GameId::Ds3;
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    std::vector<uint8_t> bg;
    UINT w = 0, h = 0;
    if (!LoadPng(argv[2], bg, w, h)) { fprintf(stderr, "cannot read the frame\n"); return 1; }
    const wchar_t *erase = nullptr, *styleDir = nullptr, *mode = L"guide", *areaArg = nullptr, *atArg = nullptr;
    bool pad = true, board = true;
    std::string query = "mask of", pageName = "ds3";
    for (int i = 5; i + 1 < argc; i += 2) {
        if (!wcscmp(argv[i], L"--erase")) erase = argv[i + 1];
        else if (!wcscmp(argv[i], L"--style")) styleDir = argv[i + 1];
        else if (!wcscmp(argv[i], L"--mode")) mode = argv[i + 1];
        else if (!wcscmp(argv[i], L"--pad")) pad = argv[i + 1][0] == L'1';
        else if (!wcscmp(argv[i], L"--board")) board = argv[i + 1][0] == L'1';
        else if (!wcscmp(argv[i], L"--area")) areaArg = argv[i + 1];
        else if (!wcscmp(argv[i], L"--at")) atArg = argv[i + 1];
        else if (!wcscmp(argv[i], L"--page")) { pageName.clear(); for (const wchar_t* p = argv[i + 1]; *p; p++) pageName.push_back(static_cast<char>(*p)); }
        else if (!wcscmp(argv[i], L"--query")) { query.clear(); for (const wchar_t* p = argv[i + 1]; *p; p++) query.push_back(static_cast<char>(*p)); }
    }
    for (const wchar_t* p = erase; p && *p;) {
        float e[4];
        if (swscanf(p, L"%f,%f,%f,%f", &e[0], &e[1], &e[2], &e[3]) == 4) {
            int x0 = int(e[0] * w), y0 = int(e[1] * h), x1 = int(e[2] * w), y1 = int(e[3] * h), dy = y1 - y0 + 2;
            for (int y = y0; y < y1; y++)
                if (y - dy >= 0) memcpy(&bg[(size_t(y) * w + x0) * 4], &bg[(size_t(y - dy) * w + x0) * 4], size_t(x1 - x0) * 4);
        }
        p = wcschr(p, L';');
        if (p) p++;
    }

    ID3D11Device* dev = nullptr;
    ID3D11DeviceContext* ctx = nullptr;
    if (FAILED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &dev, nullptr, &ctx))) {
        fprintf(stderr, "no WARP device\n");
        return 1;
    }
    D3D11_TEXTURE2D_DESC td{};
    td.Width = w;
    td.Height = h;
    td.MipLevels = 1;
    td.ArraySize = 1;
    td.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    td.SampleDesc.Count = 1;
    td.Usage = D3D11_USAGE_DEFAULT;
    td.BindFlags = D3D11_BIND_RENDER_TARGET;
    ID3D11Texture2D* target = nullptr;
    ID3D11RenderTargetView* rtv = nullptr;
    dev->CreateTexture2D(&td, nullptr, &target);
    dev->CreateRenderTargetView(target, nullptr, &rtv);

    ImGui::CreateContext();
    ImGuiIO& io = ImGui::GetIO();
    io.IniFilename = nullptr;
    io.DisplaySize = ImVec2(float(w), float(h));
    const float scale = h / 1080.0f;
    char font[MAX_PATH * 3];
    WideCharToMultiByte(CP_UTF8, 0, (std::wstring(argv[4]) + L"\\EBGaramond.ttf").c_str(), -1, font, sizeof(font), nullptr, nullptr);
    ImFont* body = io.Fonts->AddFontFromFileTTF(font, 60.0f * scale);  // as the overlay loads the plate font
    if (!body) { fprintf(stderr, "no EB Garamond in the font dir\n"); return 1; }
    ImGui_ImplDX11_Init(dev, ctx);
    ID3D11ShaderResourceView* frame = Texture(dev, bg.data(), w, h);

    menu_style::Init(styleDir ? styleDir : L"", dev);
    ImGui_ImplDX11_NewFrame();
    ImGui::NewFrame();
    ImGui::GetBackgroundDrawList()->AddImage(reinterpret_cast<ImTextureID>(frame), ImVec2(0, 0), ImVec2(float(w), float(h)));
    ImDrawList* dl = ImGui::GetForegroundDrawList();
    const ImVec2 D{static_cast<float>(w), static_cast<float>(h)};
    nativeui::ForcePrompts(pad ? 1 : 0);
    nativeui::Pen pen = nativeui::PenFor(game, body, scale);
    static const nativeui::Prompt kSearch{"l3", "L", "key_slash", "/", "Search"}, kCodex{"r3", "R", "key_f4", "F4", "Open Codex"};
    ImVec4 r(0, 0, 0, 0);
    if (!wcscmp(mode, L"guide")) {
        nativeui::BeginFrame();
        r = nativeui::GuideEntry(dl, pen, kCodex, D);
        ImVec4 s = nativeui::GuideEntry(dl, pen, kSearch, D);
        r.x = s.x;
    } else if (!wcscmp(mode, L"travel")) {
        // --page <dsr|ds2|ds3>: that game's page inside this game's travel menu (the host's own page: the picker only).
        const char* host = game == GameId::Dsr ? "dsr" : game == GameId::Ds2 ? "ds2" : "ds3";
        overlay::Model model(host);
        model.Apply({"dest_begin"});
        const char* dests[][4] = {
            {"dsr", "1022960", "Firelink Shrine", "Firelink Shrine"}, {"dsr", "1012961", "Undead Burg", "Undead Burg"},
            {"dsr", "1012962", "Sunlight Altar", "Undead Parish"}, {"dsr", "1502961", "Daughter of Chaos", "Blighttown"},
            {"ds2", "4650", "The Far Fire", "Majula"}, {"ds2", "10670000", "Crestfallen's Retreat", "Forest of Fallen Giants"},
            {"ds2", "10670001", "Cardinal Tower", "Forest of Fallen Giants"}, {"ds2", "10670002", "Soldiers' Rest", "Forest of Fallen Giants"},
            {"ds3", "0", "Firelink Shrine", "Firelink Shrine"}, {"ds3", "2", "Cemetery of Ash", "Cemetery of Ash"},
            {"ds3", "3", "Iudex Gundyr", "Cemetery of Ash"}, {"ds3", "5", "High Wall of Lothric", "High Wall of Lothric"},
            {"ds3", "6", "Tower on the Wall", "High Wall of Lothric"},
        };
        for (auto& d : dests) model.Apply({"dest", d[0], d[1], d[2], d[3], "1"});
        model.Apply({"dest_end"});
        travel_tabs::Tabs tabs(host);
        for (int i = 0; i < 3 && tabs.PageGame() != pageName; i++) tabs.Step(+1);
        tabs.Move(+1, model);
        tabs.Move(+1, model);
        travel_tabs::PageView v;
        v.host = game;
        v.page = pageName;
        v.native = tabs.NativePage();
        if (!v.native) v.rows = tabs.Rows(model);
        if (tabs.Selected() < 0) tabs.Move(+1, model);
        v.selected = tabs.Selected();
        v.display = D;
        v.prevKey = game == GameId::Dsr ? "[" : "Q";
        v.nextKey = game == GameId::Dsr ? "]" : "E";
        v.artDir = L"C:/Modding/scratch/nativeui/wt/data/bonfire-art";
        travel_tabs::DrawTabs(dl, v, body, scale);
    } else if (!wcscmp(mode, L"loose")) {
        float at[2] = {0.09f, 0.108f};
        if (atArg) swscanf(atArg, L"%f,%f", &at[0], &at[1]);
        r = nativeui::LooseEntry(dl, pen, kCodex, D, ImVec2(at[0], at[1]));
    } else {
        float a[4] = {0.047f, 0.268f, 0.347f, 0.865f};
        if (game == GameId::Dsr) a[0] = 0.080f, a[1] = 0.330f, a[2] = 0.645f, a[3] = 0.868f;
        if (game == GameId::Ds2) a[0] = 0.078f, a[1] = 0.192f, a[2] = 0.690f, a[3] = 0.812f;
        if (areaArg) swscanf(areaArg, L"%f,%f,%f,%f", &a[0], &a[1], &a[2], &a[3]);
        static std::vector<std::string> names = {"Mask of the Sealer", "Mask of Velka", "Mask of the Father", "Mask of the Child",
                                                 "Mask of Judgment", "Mask of the Mother", "Estus Flask", "Divine Blessing+5"};
        static std::vector<int> results = {0, 1, 2, 3, 4, 5};
        static int first = 0;
        nativeui::SearchView v;
        v.game = game;
        v.display = D;
        v.l0 = ImVec2(a[0] * w, a[1] * h);
        v.l1 = ImVec2(a[2] * w, a[3] * h);
        v.query = query;
        v.padOrigin = pad;
        v.boardFocus = pad && board;
        v.boardRow = 1;
        v.boardCol = 3;
        v.names = &names;
        v.results = &results;
        v.selected = 1;
        v.firstShown = &first;
        nativeui::DrawSearchPage(dl, v, body);
        r = ImVec4(v.l0.x, v.l0.y, v.l1.x, v.l1.y);
    }
    ImGui::Render();
    const float clear[4] = {0, 0, 0, 1};
    ctx->ClearRenderTargetView(rtv, clear);
    ctx->OMSetRenderTargets(1, &rtv, nullptr);
    D3D11_VIEWPORT vp{0, 0, float(w), float(h), 0, 1};
    ctx->RSSetViewports(1, &vp);
    ImGui_ImplDX11_RenderDrawData(ImGui::GetDrawData());

    D3D11_TEXTURE2D_DESC sd = td;
    sd.Usage = D3D11_USAGE_STAGING;
    sd.BindFlags = 0;
    sd.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ID3D11Texture2D* staging = nullptr;
    dev->CreateTexture2D(&sd, nullptr, &staging);
    ctx->CopyResource(staging, target);
    D3D11_MAPPED_SUBRESOURCE m{};
    if (FAILED(ctx->Map(staging, 0, D3D11_MAP_READ, 0, &m))) { fprintf(stderr, "cannot read back\n"); return 1; }
    std::vector<uint8_t> out(size_t(w) * h * 4);
    for (UINT y = 0; y < h; y++) {
        memcpy(&out[size_t(y) * w * 4], static_cast<uint8_t*>(m.pData) + size_t(y) * m.RowPitch, size_t(w) * 4);
        for (UINT x = 0; x < w; x++) {
            uint8_t* p = &out[(size_t(y) * w + x) * 4];
            uint8_t t = p[0];
            p[0] = p[2];  // RGBA to BGRA
            p[2] = t;
            p[3] = 255;
        }
    }
    ctx->Unmap(staging, 0);
    bool ok = SavePng(argv[3], out.data(), w, h, w * 4);
    printf("%s: drawn at %.0f,%.0f-%.0f,%.0f on %ux%u\n", ok ? "ok" : "FAILED to write", r.x, r.y, r.z, r.w, w, h);
    ImGui_ImplDX11_Shutdown();
    ImGui::DestroyContext();
    return ok ? 0 : 1;
}
