// Draws the death recap card (src/deathrecap_card.cpp) over a saved game frame and writes a PNG, nothing on screen:
// D3D11 WARP renders into a texture, WIC reads and writes PNGs. The card code is the overlay's own.
//   deathrecap_render <boss|combo|fall|poison|nameless> <ds3|dsr|ds2> <frame.png> <out.png> <font dir> [top px at 1080p]
// Build (from native/AutoBoot):
//   x86_64-w64-mingw32-g++ -std=c++17 -O1 -static -Isrc -Ivendor/imgui -Ivendor/imgui/backends -o deathrecap_render.exe
//     test/deathrecap_render.cpp src/deathrecap_card.cpp src/deathrecap_model.cpp vendor/imgui/imgui*.cpp
//     vendor/imgui/backends/imgui_impl_dx11.cpp -ld3d11 -ld3dcompiler -lwindowscodecs -lole32 -luuid
#include <windows.h>
#include <d3d11.h>
#include <wincodec.h>

#include <cstdio>
#include <string>
#include <vector>

#include "deathrecap.h"
#include "imgui.h"
#include "imgui_impl_dx11.h"

using namespace autoboot::deathrecap;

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

static Recap MakeRecap(const std::wstring& kind) {
    const int maxHp = 724;
    std::vector<Hit> hits;
    float drop = 0;
    std::string killer;
    bool boss = false;
    uint64_t died = 60000;
    if (kind == L"combo") {
        hits = {{48200, 96, 628}, {52000, 141, 487}, {58400, 160, 327}, {59100, 171, 156}, {60000, 156, 0}};
        killer = "Lothric Knight";
    } else if (kind == L"fall") {
        hits = {{51000, 40, 684}, {60000, 684, 0}};
        drop = 31;
    } else if (kind == L"poison") {
        int hp = 140;
        for (uint64_t t = 47000; hp > 0; t += 1300) { int d = hp >= 14 ? 14 : hp; hp -= d; hits.push_back({t, d, hp}); died = t; }
    } else if (kind == L"nameless") {
        hits = {{52000, 212, 512}, {55500, 230, 282}, {60000, 282, 0}};
    } else {  // boss
        hits = {{41000, 188, 536}, {47500, 64, 472}, {53800, 251, 221}, {60000, 221, 0}};
        killer = "Vordt of the Boreal Valley";
        boss = true;
    }
    std::vector<Sample> samples;
    int hp = hits.empty() ? maxHp : hits.front().hpAfter + hits.front().amount;
    for (uint64_t t = 30000; t <= died; t += 250) {
        for (const auto& h : hits) if (h.at <= t && h.at > t - 250) hp = h.hpAfter;
        samples.push_back({t, hp});
    }
    Recap r = Build(hits, samples, died, maxHp, drop);
    r.killer = killer;
    r.killerIsBoss = boss;
    r.deaths = 3;
    return r;
}

int wmain(int argc, wchar_t** argv) {
    if (argc < 6 || _wcsicmp(argv[3], argv[4]) == 0) {
        fprintf(stderr, "usage: deathrecap_render <boss|combo|fall|poison|nameless> <ds3|dsr|ds2> <frame.png> <out.png> <font dir> [top]\n");
        return 2;
    }
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    std::vector<uint8_t> bg;
    UINT w = 0, h = 0;
    if (!LoadPng(argv[3], bg, w, h)) { fprintf(stderr, "cannot read the frame\n"); return 1; }
    char game[8] = {};
    WideCharToMultiByte(CP_UTF8, 0, argv[2], -1, game, sizeof(game), nullptr, nullptr);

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
    auto font = [&](const wchar_t* file, float px) {
        char path[MAX_PATH * 3];
        WideCharToMultiByte(CP_UTF8, 0, (std::wstring(argv[5]) + L"\\" + file).c_str(), -1, path, sizeof(path), nullptr, nullptr);
        return io.Fonts->AddFontFromFileTTF(path, px * scale);
    };
    // As the overlay loads them (overlay.cpp LoadFonts).
    ImFont* body = font(L"EBGaramond.ttf", 23.0f);
    ImFont* title = font(L"Cinzel.ttf", 19.0f);
    if (!body || !title) { fprintf(stderr, "no EB Garamond / Cinzel in the font dir\n"); return 1; }
    ImGui_ImplDX11_Init(dev, ctx);
    ID3D11ShaderResourceView* frame = Texture(dev, bg.data(), w, h);

    float top = argc > 6 ? float(_wtof(argv[6])) * scale : 0;
    ImGui_ImplDX11_NewFrame();
    ImGui::NewFrame();
    ImGui::GetBackgroundDrawList()->AddImage(reinterpret_cast<ImTextureID>(frame), ImVec2(0, 0), ImVec2(float(w), float(h)));
    DrawCard(MakeRecap(argv[1]), game, 1.0f, title, body, top);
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
    // Opaque output: the frame is a screenshot.
    std::vector<uint8_t> out(size_t(w) * h * 4);
    for (UINT y = 0; y < h; y++) {
        memcpy(&out[size_t(y) * w * 4], static_cast<uint8_t*>(m.pData) + size_t(y) * m.RowPitch, size_t(w) * 4);
        for (UINT x = 0; x < w; x++) {
            uint8_t* p = &out[(size_t(y) * w + x) * 4];
            uint8_t r = p[0];
            p[0] = p[2];  // RGBA to BGRA
            p[2] = r;
            p[3] = 255;
        }
    }
    ctx->Unmap(staging, 0);
    bool ok = SavePng(argv[4], out.data(), w, h, w * 4);
    printf("%s: %ls on %ux%u\n", ok ? "ok" : "FAILED to write", argv[1], w, h);
    ImGui_ImplDX11_Shutdown();
    ImGui::DestroyContext();
    return ok ? 0 : 1;
}
