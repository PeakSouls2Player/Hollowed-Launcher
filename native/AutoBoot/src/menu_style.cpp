#include <cstdint>
#include "menu_style.h"

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>

#include "log.h"

namespace autoboot {
namespace menu_style {

namespace {

std::wstring g_root;
ID3D11Device* g_device = nullptr;
std::map<std::string, Style*> g_styles;  // nullptr: looked for, none

std::wstring Widen(const std::string& s) {
    int n = MultiByteToWideChar(CP_UTF8, 0, s.c_str(), -1, nullptr, 0);
    std::wstring w(n > 0 ? n - 1 : 0, L'\0');
    if (n > 1) MultiByteToWideChar(CP_UTF8, 0, s.c_str(), -1, &w[0], n);
    return w;
}

std::string Narrow(const std::wstring& w) {
    int n = WideCharToMultiByte(CP_UTF8, 0, w.c_str(), -1, nullptr, 0, nullptr, nullptr);
    std::string s(n > 0 ? n - 1 : 0, '\0');
    if (n > 1) WideCharToMultiByte(CP_UTF8, 0, w.c_str(), -1, &s[0], n, nullptr, nullptr);
    return s;
}

std::string IniGet(const std::wstring& file, const std::wstring& section, const wchar_t* key) {
    wchar_t buf[512] = {};
    GetPrivateProfileStringW(section.c_str(), key, L"", buf, 512, file.c_str());
    return Narrow(buf);
}

// A DDS file's top mip as a texture, sampled as it is (BC1 / BC3 / BC7, or any DX10 format of 4x4 blocks).
ID3D11ShaderResourceView* LoadDds(const std::wstring& path, int* outWidth = nullptr, int* outHeight = nullptr) {
    HANDLE f = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    if (f == INVALID_HANDLE_VALUE) return nullptr;
    LARGE_INTEGER size{};
    GetFileSizeEx(f, &size);
    std::vector<uint8_t> d(size.QuadPart > 0 && size.QuadPart < (64 << 20) ? static_cast<size_t>(size.QuadPart) : 0);
    DWORD got = 0;
    bool read = !d.empty() && ReadFile(f, d.data(), static_cast<DWORD>(d.size()), &got, nullptr) && got == d.size();
    CloseHandle(f);
    if (!read || d.size() < 128 || memcmp(d.data(), "DDS ", 4) != 0) return nullptr;
    auto u32 = [&](size_t at) { uint32_t v; memcpy(&v, &d[at], 4); return v; };
    UINT height = u32(12), width = u32(16);
    size_t offset = 128;
    DXGI_FORMAT format = DXGI_FORMAT_UNKNOWN;
    if (memcmp(&d[84], "DXT1", 4) == 0) format = DXGI_FORMAT_BC1_UNORM;
    else if (memcmp(&d[84], "DXT5", 4) == 0) format = DXGI_FORMAT_BC3_UNORM;
    else if (memcmp(&d[84], "DX10", 4) == 0 && d.size() >= 148) {
        format = static_cast<DXGI_FORMAT>(u32(128));
        offset = 148;
    }
    else if (memcmp(&d[84], "DXT3", 4) == 0) format = DXGI_FORMAT_BC2_UNORM;
    UINT blockBytes = 0;
    switch (format) {
        case DXGI_FORMAT_BC1_UNORM: case DXGI_FORMAT_BC1_UNORM_SRGB: case DXGI_FORMAT_BC4_UNORM: blockBytes = 8; break;
        case DXGI_FORMAT_BC2_UNORM: case DXGI_FORMAT_BC3_UNORM: case DXGI_FORMAT_BC3_UNORM_SRGB: case DXGI_FORMAT_BC5_UNORM:
        case DXGI_FORMAT_BC7_UNORM: case DXGI_FORMAT_BC7_UNORM_SRGB: blockBytes = 16; break;
        case DXGI_FORMAT_B8G8R8A8_UNORM: case DXGI_FORMAT_R8G8B8A8_UNORM: break;  // plain 32 bit
        default: return nullptr;
    }
    const bool plain = blockBytes == 0;
    if (!width || !height) return nullptr;
    // Block-compressed: the top mip only. Plain 32 bit (the launcher's own font page): every mip the file holds.
    UINT mips = plain ? u32(28) : 1;
    if (mips < 1) mips = 1;
    if (mips > 14) mips = 14;
    D3D11_SUBRESOURCE_DATA data[14] = {};
    size_t at = offset;
    UINT made = 0;
    for (UINT i = 0, w = width, h = height; i < mips; i++, w = w > 1 ? w / 2 : 1, h = h > 1 ? h / 2 : 1) {
        UINT pitch = plain ? w * 4 : ((w + 3) / 4) * blockBytes;
        size_t need = static_cast<size_t>(pitch) * (plain ? h : (h + 3) / 4);
        if (d.size() < at + need) break;
        data[i].pSysMem = &d[at];
        data[i].SysMemPitch = pitch;
        at += need;
        made++;
    }
    if (!made) return nullptr;
    if (outWidth) *outWidth = static_cast<int>(width);
    if (outHeight) *outHeight = static_cast<int>(height);
    D3D11_TEXTURE2D_DESC td{};
    td.Width = width;
    td.Height = height;
    td.MipLevels = made;
    td.ArraySize = 1;
    td.Format = format;
    td.SampleDesc.Count = 1;
    td.Usage = D3D11_USAGE_IMMUTABLE;
    td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    ID3D11Texture2D* tex = nullptr;
    ID3D11ShaderResourceView* srv = nullptr;
    if (SUCCEEDED(g_device->CreateTexture2D(&td, data, &tex)) && tex) {
        g_device->CreateShaderResourceView(tex, nullptr, &srv);
        tex->Release();
    }
    return srv;
}

Style* Load(const std::string& game) {
    std::wstring dir = g_root + L"\\" + Widen(game);
    std::wstring ini = dir + L"\\style.ini";
    if (GetFileAttributesW(ini.c_str()) == INVALID_FILE_ATTRIBUTES) {
        Log("menu_style: %s: no style.ini (plain look)", game.c_str());
        return nullptr;
    }
    auto* s = new Style;
    s->game = game;
    std::string names = IniGet(ini, L"style", L"sprites");
    std::string loaded;
    size_t at = 0;
    while (at <= names.size()) {
        size_t comma = names.find(',', at);
        std::string name = names.substr(at, comma == std::string::npos ? std::string::npos : comma - at);
        at = comma == std::string::npos ? names.size() + 1 : comma + 1;
        if (name.empty()) continue;
        std::wstring sec = L"sprite." + Widen(name);
        Sprite sp;
        sp.width = atoi(IniGet(ini, sec, L"width").c_str());
        sp.height = atoi(IniGet(ini, sec, L"height").c_str());
        sscanf(IniGet(ini, sec, L"uv").c_str(), "%f,%f,%f,%f", &sp.uv[0], &sp.uv[1], &sp.uv[2], &sp.uv[3]);
        sscanf(IniGet(ini, sec, L"slice").c_str(), "%d,%d,%d,%d", &sp.slice[0], &sp.slice[1], &sp.slice[2], &sp.slice[3]);
        sp.mirrorX = IniGet(ini, sec, L"mirror_x") == "1";
        std::string file = IniGet(ini, sec, L"file");
        sp.texture = file.empty() || sp.width <= 0 || sp.height <= 0 ? nullptr : LoadDds(dir + L"\\" + Widen(file));
        if (!sp.texture) {
            Log("menu_style: %s: piece %s not usable (%s); plain look for it", game.c_str(), name.c_str(), file.c_str());
            continue;
        }
        s->sprites[name] = sp;
        loaded += (loaded.empty() ? "" : ",") + name;
    }
    s->text = ParseColor(IniGet(ini, L"colors", L"text"));
    s->textDim = ParseColor(IniGet(ini, L"colors", L"text_dim"));
    s->accent = ParseColor(IniGet(ini, L"colors", L"accent"));
    s->header = ParseColor(IniGet(ini, L"colors", L"header"));
    s->backdrop = ParseColor(IniGet(ini, L"colors", L"backdrop"));
    auto metric = [&](const wchar_t* key) { return static_cast<float>(atof(IniGet(ini, L"metrics", key).c_str())); };
    s->fontPx = metric(L"font_px");
    s->headerFontPx = metric(L"header_font_px");
    s->rowPx = metric(L"row_px");
    s->areaRowPx = metric(L"area_row_px");
    s->panelWidthPx = metric(L"panel_width_px");
    s->paddingPx = metric(L"padding_px");
    Log("menu_style: %s: pieces %s", game.c_str(), loaded.empty() ? "none" : loaded.c_str());
    return s;
}

// One 9-slice: the rectangle p0..p1 from the texture's u0..u1 / v0..v1, margins m (pixels on screen) and mu (in uv).
void Nine(ImDrawList* dl, ImTextureID tex, ImVec2 p0, ImVec2 p1, float u0, float v0, float u1, float v1, const float m[4],
          const float mu[4], ImU32 col) {
    const float xs[4] = {p0.x, p0.x + m[0], p1.x - m[2], p1.x};
    const float ys[4] = {p0.y, p0.y + m[1], p1.y - m[3], p1.y};
    const float us[4] = {u0, u0 + mu[0], u1 - mu[2], u1};
    const float vs[4] = {v0, v0 + mu[1], v1 - mu[3], v1};
    for (int y = 0; y < 3; y++)
        for (int x = 0; x < 3; x++)
            if (xs[x + 1] > xs[x] && ys[y + 1] > ys[y])
                dl->AddImage(tex, ImVec2(xs[x], ys[y]), ImVec2(xs[x + 1], ys[y + 1]), ImVec2(us[x], vs[y]),
                             ImVec2(us[x + 1], vs[y + 1]), col);
}

}  // namespace

const Sprite* Style::Find(const char* name) const {
    auto it = sprites.find(name);
    return it == sprites.end() ? nullptr : &it->second;
}

void Init(const std::wstring& root, ID3D11Device* device) {
    g_root = root;
    g_device = device;
    Log("menu_style: %ls", root.empty() ? L"no menu_style_dir (plain looks)" : root.c_str());
}

ID3D11ShaderResourceView* LoadTexture(const std::wstring& path, int* width, int* height) {
    return g_device ? LoadDds(path, width, height) : nullptr;
}

const std::wstring& Root() { return g_root; }

const Style* Get(const std::string& game) {
    if (g_root.empty() || !g_device) return nullptr;
    auto it = g_styles.find(game);
    if (it != g_styles.end()) return it->second;
    Style* s = Load(game);
    g_styles[game] = s;
    return s;
}

ImU32 ParseColor(const std::string& text) {
    if (text.size() != 7 && text.size() != 9) return 0;
    if (text[0] != '#') return 0;
    unsigned v = static_cast<unsigned>(strtoul(text.c_str() + 1, nullptr, 16));
    unsigned r, g, b, a = 255;
    if (text.size() == 9) { r = v >> 24; g = (v >> 16) & 255; b = (v >> 8) & 255; a = v & 255; }
    else { r = v >> 16; g = (v >> 8) & 255; b = v & 255; }
    return IM_COL32(r, g, b, a);
}

void Draw(ImDrawList* dl, const Sprite& s, ImVec2 p0, ImVec2 p1, float scale, ImU32 col) {
    if (!s.texture || p1.x <= p0.x || p1.y <= p0.y) return;
    auto tex = reinterpret_cast<ImTextureID>(s.texture);
    const float du = (s.uv[2] - s.uv[0]) / s.width, dv = (s.uv[3] - s.uv[1]) / s.height;
    float m[4], mu[4];
    for (int i = 0; i < 4; i++) {
        m[i] = s.slice[i] * scale;
        mu[i] = s.slice[i] * (i % 2 == 0 ? du : dv);
    }
    float w = p1.x - p0.x, h = p1.y - p0.y;
    if (s.mirrorX) w *= 0.5f;
    // Margins wider than the rectangle shrink together (a small plate from a large frame).
    if (m[0] + m[2] > w) { float k = w / (m[0] + m[2]); m[0] *= k; m[2] *= k; }
    if (m[1] + m[3] > h) { float k = h / (m[1] + m[3]); m[1] *= k; m[3] *= k; }
    if (!s.mirrorX) {
        Nine(dl, tex, p0, p1, s.uv[0], s.uv[1], s.uv[2], s.uv[3], m, mu, col);
        return;
    }
    // The left half as cut, the right half the same piece mirrored (u reversed, left and right margins swapped).
    float mid = p0.x + w;
    Nine(dl, tex, p0, ImVec2(mid, p1.y), s.uv[0], s.uv[1], s.uv[2], s.uv[3], m, mu, col);
    const float mr[4] = {m[2], m[1], m[0], m[3]}, mur[4] = {-mu[2], mu[1], -mu[0], mu[3]};
    Nine(dl, tex, ImVec2(mid, p0.y), p1, s.uv[2], s.uv[1], s.uv[0], s.uv[3], mr, mur, col);
}

}  // namespace menu_style
}  // namespace autoboot

#include <wincodec.h>

namespace autoboot {
namespace menu_style {

namespace {
std::map<std::wstring, ID3D11ShaderResourceView*> g_pictures;  // nullptr: tried, not usable
}

ID3D11ShaderResourceView* Picture(const std::wstring& path) {
    auto it = g_pictures.find(path);
    if (it != g_pictures.end()) return it->second;
    ID3D11ShaderResourceView* srv = nullptr;
    if (g_device && GetFileAttributesW(path.c_str()) != INVALID_FILE_ATTRIBUTES) {
        // WIC on the render thread: COM may not be set up there by the game.
        HRESULT co = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        IWICImagingFactory* f = nullptr;
        IWICBitmapDecoder* dec = nullptr;
        IWICBitmapFrameDecode* frame = nullptr;
        IWICFormatConverter* conv = nullptr;
        UINT w = 0, h = 0;
        std::vector<uint8_t> rgba;
        if (SUCCEEDED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&f))) &&
            SUCCEEDED(f->CreateDecoderFromFilename(path.c_str(), nullptr, GENERIC_READ, WICDecodeMetadataCacheOnLoad, &dec)) &&
            SUCCEEDED(dec->GetFrame(0, &frame)) && SUCCEEDED(f->CreateFormatConverter(&conv)) &&
            SUCCEEDED(conv->Initialize(frame, GUID_WICPixelFormat32bppRGBA, WICBitmapDitherTypeNone, nullptr, 0, WICBitmapPaletteTypeCustom)) &&
            SUCCEEDED(conv->GetSize(&w, &h)) && w && h && w <= 4096 && h <= 4096) {
            rgba.resize(size_t(w) * h * 4);
            if (SUCCEEDED(conv->CopyPixels(nullptr, w * 4, UINT(rgba.size()), rgba.data()))) {
                D3D11_TEXTURE2D_DESC td{};
                td.Width = w;
                td.Height = h;
                td.MipLevels = td.ArraySize = 1;
                td.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
                td.SampleDesc.Count = 1;
                td.Usage = D3D11_USAGE_IMMUTABLE;
                td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
                D3D11_SUBRESOURCE_DATA data{rgba.data(), w * 4, 0};
                ID3D11Texture2D* tex = nullptr;
                if (SUCCEEDED(g_device->CreateTexture2D(&td, &data, &tex)) && tex) {
                    g_device->CreateShaderResourceView(tex, nullptr, &srv);
                    tex->Release();
                }
            }
        }
        if (conv) conv->Release();
        if (frame) frame->Release();
        if (dec) dec->Release();
        if (f) f->Release();
        if (SUCCEEDED(co)) CoUninitialize();
    }
    g_pictures[path] = srv;
    return srv;
}

}  // namespace menu_style
}  // namespace autoboot
