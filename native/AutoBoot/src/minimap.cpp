#include "minimap.h"

#include <windows.h>
#include <d3d11.h>
#include <shlobj.h>
#include <wincodec.h>

#include <atomic>
#include <cmath>
#include <cstring>
#include <mutex>
#include <sstream>
#include <vector>

#include "games.h"
#include "imgui.h"
#include "log.h"
#include "memory.h"
#include "minimap_data.h"
#include "perfhud.h"

namespace autoboot {
namespace minimap {

// ---------------------------------------------------------------------------------------------
// Settings ([minimap] in dscboot.ini)

struct Config {
    bool enabled = true;
    UINT hotkey = VK_F3;
    Style style;           // shape, size (at 1080p, scaled with the window height), colours, corner, zoom
    std::wstring dir;      // %LocalAppData%\DSCollection\maps
    // Offsets from the player object: every one but the last is followed as a pointer, the
    // last is added. Empty = the game's default (DefaultPosChain); probe=1 logs what each
    // candidate reads.
    std::vector<intptr_t> posChain;
    std::vector<intptr_t> mapChain;  // empty = map block unknown
    bool probe = false;
};

static std::wstring IniW(const wchar_t* key, const wchar_t* fallback) {
    wchar_t buf[512] = {};
    GetPrivateProfileStringW(L"minimap", key, fallback, buf, 512, SiblingPath(L"dscboot.ini").c_str());
    return buf;
}

static std::vector<intptr_t> ParseChain(const std::wstring& text) {
    std::vector<intptr_t> out;
    std::wstringstream in(text);
    std::wstring item;
    while (std::getline(in, item, L',')) {
        wchar_t* end = nullptr;
        long long v = wcstoll(item.c_str(), &end, 0);
        if (end != item.c_str()) out.push_back(static_cast<intptr_t>(v));
    }
    return out;
}

static std::string Narrow(const std::wstring& w) {
    std::string s;
    for (wchar_t c : w) s.push_back(c < 128 ? static_cast<char>(c) : '?');
    return s;
}

static std::string ChainText(const std::vector<intptr_t>& chain) {
    std::string s;
    char buf[24];
    for (auto o : chain) {
        snprintf(buf, sizeof(buf), "%s0x%llx", s.empty() ? "" : ",", static_cast<unsigned long long>(o));
        s += buf;
    }
    return s.empty() ? "none" : s;
}

static Config LoadConfig() {
    Config c;
    const std::wstring ini = SiblingPath(L"dscboot.ini");
    c.enabled = GetPrivateProfileIntW(L"minimap", L"enabled", 1, ini.c_str()) != 0;  // always on (Michael); F3 hides it
    std::wstring hk = IniW(L"hotkey", L"F3");
    if (hk.size() >= 2 && (hk[0] == L'F' || hk[0] == L'f')) {
        int n = _wtoi(hk.c_str() + 1);
        if (n >= 1 && n <= 12) c.hotkey = VK_F1 + n - 1;
    }
    std::map<std::string, std::string> look;
    for (const char* key : {"shape", "size", "size_pct", "opacity", "frame_color", "arrow_color", "background_color", "corner",
                            "margin_px", "zoom", "rotate", "show_label", "show_frame", "show_compass_n", "clear_game_hud"}) {
        std::wstring v = IniW(std::wstring(key, key + strlen(key)).c_str(), L"");
        if (!v.empty()) look[key] = Narrow(v);
    }
    look["game"] = GameName(DetectGame());  // its corners keep clear of this game's own HUD
    c.style = ParseStyle(look);
    c.dir = IniW(L"dir", L"");
    if (c.dir.empty()) {
        wchar_t* local = nullptr;
        if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &local)) && local) {
            c.dir = std::wstring(local) + L"\\DSCollection\\maps";
            CoTaskMemFree(local);
        }
    }
    c.posChain = ParseChain(IniW(L"pos_chain", L""));
    c.mapChain = ParseChain(IniW(L"map_chain", L""));
    c.probe = GetPrivateProfileIntW(L"minimap", L"probe", 0, ini.c_str()) != 0;
    return c;
}

// DS3 1.15.2: [[PlayerIns+0x1F90]+0x68]+0x80, observed tracking a walk (self-test 2026-10-30).
// DS2 SotFS: PlayerCtrl+0x90 (float3), from Michael's Ghidra notes (data/ref/michael-code/
// ds2-re-notes.md, "Player"); not yet seen live. DSR: [[PlayerIns+0x68]+0x28]+0x10 is the
// cheat-table layout (PlayerCtrl -> map data -> position), inferred only.
static std::vector<std::vector<intptr_t>> PosCandidates(const std::string& game) {
    if (game == "ds2") return {{0x90}, {0xA0}};
    if (game == "dsr") return {{0x68, 0x28, 0x10}, {0x68, 0x28, 0x20}, {0x28, 0x1C, 0x10}, {0x68, 0x10}};
    return {{0x1F90, 0x68, 0x80}, {0x18, 0x28, 0x80}, {0x1F90, 0x68, 0x70}, {0x1F90, 0x18, 0x10, 0x30}};
}

// Where each game keeps the current block as a packed id, from the 2026-10-30 probe runs
// (docs/research/overlay.md): DS2 [GameManagerImp]+0x24D0 read 0x0A02_0000 in m10_02, DSR
// PlayerIns+0x5D0 read 0x1201_0000 in m18_01. One area each, so only trusted when the block
// has a map. DS3: PlayerIns+0x1FE0 (the 10-30 probe's "packed:10240" = 0x2800_0000 = m40_00 in
// Firelink, then dismissed); the position alone can't pick DS3's block, since its blocks' map
// rects overlap in one frame (2026-12-03: Firelink and Cemetery of Ash read as Archdragon Peak).
static uintptr_t PackedMapIdAddress(const std::string& game, uintptr_t player, uintptr_t world) {
    if (game == "ds2") return world ? world + 0x24D0 : 0;
    if (game == "dsr") return player ? player + 0x5D0 : 0;
    if (game == "ds3") return player ? player + 0x1FE0 : 0;
    return 0;
}

// A packed id shaped like a real DS3 block (m30..m55, block < 10, the low half zero).
static bool PlausibleDs3Packed(uint32_t u) {
    uint32_t area = u >> 24, block = (u >> 16) & 0xFF;
    return area >= 30 && area <= 55 && block < 10 && (u & 0xFFFF) == 0;
}

static Config g_config;
static std::atomic<bool> g_configLoaded{false};

bool Enabled() {
    if (!g_configLoaded.exchange(true)) {
        g_config = LoadConfig();
        if (g_config.enabled)
            Log("minimap: on (hotkey 0x%x, %s, size %d, opacity %d, corner %d (game HUD inset %.3f,%.3f), zoom %.2f, %s, pos_chain %s, map_chain %s, maps in %s)",
                g_config.hotkey, g_config.style.shape == Shape::Circle ? "circle" : "square", g_config.style.size,
                g_config.style.opacity, static_cast<int>(g_config.style.corner), g_config.style.insetX, g_config.style.insetY, g_config.style.zoom,
                g_config.style.rotateWithPlayer ? "turns with the player" : "north up", g_config.posChain.empty() ? "game default" : ChainText(g_config.posChain).c_str(),
                ChainText(g_config.mapChain).c_str(), Narrow(g_config.dir).c_str());
    }
    return g_config.enabled;
}

// ---------------------------------------------------------------------------------------------
// Live state. The overlay thread writes it, the render thread reads it.

struct Image {
    int width = 0, height = 0;
    std::vector<uint32_t> rgba;
};

static std::mutex g_mutex;
static bool g_havePos = false;
static float g_pos[3] = {};
static float g_heading[2] = {0, -1};  // screen direction the arrow points, from the last movement
static std::string g_mapId;           // the block the player is in ("" = unknown)
static std::string g_label;           // what to call that place (labels.txt); "" = show the block id
static std::string g_loadedId;        // the block whose files were looked for
static BlockMap g_map;                // Valid() = files found
static std::vector<Image> g_images;   // one per floor, waiting for upload
static bool g_uploadPending = false;

static std::atomic<bool> g_shown{true};  // the hotkey hides and shows it

// Follows the chain from base: every offset but the last is read as a pointer.
static bool Walk(uintptr_t base, const std::vector<intptr_t>& chain, uintptr_t& out) {
    if (!base || chain.empty()) return false;
    uintptr_t a = base;
    for (size_t i = 0; i + 1 < chain.size(); i++) {
        if (!ReadPtr(a + chain[i], a) || !a) return false;
    }
    out = a + chain.back();
    return true;
}

static bool ReadPosition(uintptr_t player, const std::vector<intptr_t>& chain, float out[3]) {
    uintptr_t at = 0;
    if (!Walk(player, chain, at) || !SafeRead(reinterpret_cast<void*>(at), out, 12)) return false;
    for (int i = 0; i < 3; i++)
        if (!std::isfinite(out[i]) || std::fabs(out[i]) > 100000.0f) return false;
    return true;
}

static bool DecodePng(const std::wstring& path, Image& out) {
    IWICImagingFactory* factory = nullptr;
    if (FAILED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory))))
        return false;
    bool ok = false;
    IWICBitmapDecoder* decoder = nullptr;
    IWICBitmapFrameDecode* frame = nullptr;
    IWICFormatConverter* conv = nullptr;
    UINT w = 0, h = 0;
    if (SUCCEEDED(factory->CreateDecoderFromFilename(path.c_str(), nullptr, GENERIC_READ, WICDecodeMetadataCacheOnDemand,
                                                     &decoder)) &&
        SUCCEEDED(decoder->GetFrame(0, &frame)) && SUCCEEDED(factory->CreateFormatConverter(&conv)) &&
        SUCCEEDED(conv->Initialize(frame, GUID_WICPixelFormat32bppRGBA, WICBitmapDitherTypeNone, nullptr, 0,
                                   WICBitmapPaletteTypeCustom)) &&
        SUCCEEDED(conv->GetSize(&w, &h)) && w && h && w <= 8192 && h <= 8192) {
        out.width = static_cast<int>(w);
        out.height = static_cast<int>(h);
        out.rgba.resize(static_cast<size_t>(w) * h);
        ok = SUCCEEDED(conv->CopyPixels(nullptr, w * 4, w * h * 4, reinterpret_cast<BYTE*>(out.rgba.data())));
    }
    if (conv) conv->Release();
    if (frame) frame->Release();
    if (decoder) decoder->Release();
    factory->Release();
    return ok;
}

static bool ReadWholeFile(const std::wstring& path, std::string& out) {
    HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    LARGE_INTEGER size{};
    bool ok = GetFileSizeEx(h, &size) && size.QuadPart < (1 << 20);
    if (ok) {
        out.resize(static_cast<size_t>(size.QuadPart));
        DWORD read = 0;
        ok = out.empty() || (ReadFile(h, &out[0], static_cast<DWORD>(out.size()), &read, nullptr) && read == out.size());
    }
    CloseHandle(h);
    return ok;
}

static void LoadBlock(const std::string& game, const std::string& mapId) {
    BlockMap map;
    std::vector<Image> images;
    std::wstring folder = g_config.dir + L"\\" + std::wstring(game.begin(), game.end()) + L"\\";
    std::wstring wid(mapId.begin(), mapId.end());
    std::string text;
    if (ReadWholeFile(folder + wid + L".minimap.txt", text)) {
        map = ParseBlockMap(text);
        for (auto& floor : map.floors) {
            Image img;
            if (!DecodePng(folder + std::wstring(floor.png.begin(), floor.png.end()), img) || img.width != map.width ||
                img.height != map.height) {
                Log("minimap: %s: could not read %s at %dx%d", mapId.c_str(), floor.png.c_str(), map.width, map.height);
                map = BlockMap{};
                images.clear();
                break;
            }
            images.push_back(std::move(img));
        }
    }
    Log("minimap: block %s: %s", mapId.c_str(), map.Valid() ? "map loaded" : "no map files");
    std::lock_guard<std::mutex> lock(g_mutex);
    g_map = map;
    g_images = std::move(images);
    g_uploadPending = true;
}

// probe=1: what each candidate offset reads, so one walk in the game settles the defaults.
static void Probe(const std::string& game, uintptr_t player, uintptr_t world, ULONGLONG now) {
    static ULONGLONG last = 0;
    if (now - last < 2000) return;
    last = now;
    const auto candidates = PosCandidates(game);
    std::string line;
    char buf[160];
    for (auto& c : candidates) {
        float p[3];
        if (ReadPosition(player, c, p)) snprintf(buf, sizeof(buf), " [%s]=(%.2f %.2f %.2f)", ChainText(c).c_str(), p[0], p[1], p[2]);
        else snprintf(buf, sizeof(buf), " [%s]=unreadable", ChainText(c).c_str());
        line += buf;
    }
    Log("minimap probe: position%s", line.c_str());
    // Map ids are ints like 30010000 (m30_01_00_00), or packed as 0xAABBCCDD bytes (DS2's own
    // form): list fields shaped like one in the player, the world object and DS3's modules.
    static std::string lastIds = "-";  // so the first probe always logs, "none" included
    std::string ids;
    auto scan = [&](const char* where, uintptr_t base, intptr_t size) {
        if (!base) return;
        for (intptr_t off = 0; off < size; off += 4) {
            int32_t v = 0;
            if (!ReadI32(base + off, v) || v <= 0) continue;
            int area = v / 1000000;
            bool decimal = v % 10000 == 0 && area >= 10 && area <= 55 && v % 1000000 / 10000 < 40;
            uint32_t u = static_cast<uint32_t>(v);
            int pa = static_cast<int>(u >> 24);
            bool packed = pa >= 10 && pa <= 55 && ((u >> 16) & 0xFF) < 40 && (u & 0xFFFF) == 0;
            if (decimal || packed) {
                snprintf(buf, sizeof(buf), " %s+0x%llx=%s%d", where, static_cast<unsigned long long>(off),
                         packed ? "packed:" : "", packed ? static_cast<int>(u >> 16) : v);
                ids += buf;
            }
        }
    };
    scan("player", player, 0x2000);
    uintptr_t modules = 0;
    if (game == "ds3" && ReadPtr(player + 0x1F90, modules) && modules) {
        for (int i = 0; i < 0x30; i++) {
            uintptr_t mod = 0;
            if (!ReadPtr(modules + i * 8, mod) || !mod) continue;
            char where[32];
            snprintf(where, sizeof(where), "module[%d]", i);
            scan(where, mod, 0x400);
        }
    }
    scan("world", world, 0x4000);
    if (ids != lastIds) Log("minimap probe: map-id-shaped fields:%s", ids.empty() ? " none" : ids.c_str());
    lastIds = ids;
}

bool LastPosition(float out[3]) {
    std::lock_guard<std::mutex> lock(g_mutex);
    if (!g_havePos) return false;
    std::copy(g_pos, g_pos + 3, out);
    return true;
}

std::string CurrentMapId() {
    std::lock_guard<std::mutex> lock(g_mutex);
    return g_mapId;
}

// Every block's .minimap.txt for the game (not the images), so the block can be picked from
// the position when the game's own map id isn't known. Re-read every minute: the launcher
// may draw the maps while the game runs.
static std::vector<BlockMap> g_index;
static PlaceLabels g_labels;  // overlay thread only

static void IndexBlocks(const std::string& game) {
    static ULONGLONG last = 0;
    ULONGLONG now = GetTickCount64();
    if (last && now - last < 60000) return;
    last = now;
    std::vector<BlockMap> maps;
    std::wstring folder = g_config.dir + L"\\" + std::wstring(game.begin(), game.end()) + L"\\";
    WIN32_FIND_DATAW fd;
    HANDLE h = FindFirstFileW((folder + L"*.minimap.txt").c_str(), &fd);
    if (h != INVALID_HANDLE_VALUE) {
        do {
            std::string text;
            if (ReadWholeFile(folder + fd.cFileName, text)) {
                BlockMap m = ParseBlockMap(text);
                if (m.Valid()) maps.push_back(m);
            }
        } while (FindNextFileW(h, &fd));
        FindClose(h);
    }
    if (maps.size() != g_index.size()) Log("minimap: %zu %s block maps found", maps.size(), game.c_str());
    g_index.swap(maps);
    // Place names, written by the launcher at each boot (MinimapLabels); without them the block id stays.
    std::string text;
    PlaceLabels labels;
    if (ReadWholeFile(folder + L"labels.txt", text)) labels = ParsePlaceLabels(text);
    if (labels.areas.size() != g_labels.areas.size() || labels.bonfires.size() != g_labels.bonfires.size())
        Log("minimap: place names: %zu blocks, %zu bonfires", labels.areas.size(), labels.bonfires.size());
    g_labels = std::move(labels);
}

void Tick(const std::string& game, uintptr_t player, uintptr_t world) {
    if (!Enabled()) return;
    static bool comReady = false;
    if (!comReady) comReady = SUCCEEDED(CoInitializeEx(nullptr, COINIT_MULTITHREADED)) || true;
    static const std::vector<intptr_t> posChain =
        g_config.posChain.empty() ? PosCandidates(game).front() : g_config.posChain;
    float p[3] = {};
    bool have = player && ReadPosition(player, posChain, p);
    std::string mapId;
    uintptr_t at = 0;
    int32_t raw = 0;
    if (player && Walk(player, g_config.mapChain, at) && ReadI32(at, raw)) mapId = MapIdFromDecimal(raw);
    // The game's own packed map id, where one is known; used only when that block has a map, so
    // a wrong or stale read falls back to the position.
    if (mapId.empty() && g_config.mapChain.empty()) {
        uintptr_t idAt = PackedMapIdAddress(game, player, world);
        int32_t packed = 0;
        if (idAt && ReadI32(idAt, packed)) {
            IndexBlocks(game);
            std::string id = MapIdFromPacked(static_cast<uint32_t>(packed));
            for (auto& m : g_index)
                if (m.mapId == id) mapId = id;
            // DS3's own id wins even for a block with no map yet: "No map for this area yet" beats another
            // area's map, which the overlapping rects would give.
            if (mapId.empty() && game == "ds3" && PlausibleDs3Packed(static_cast<uint32_t>(packed))) mapId = id;
            static int32_t lastPacked = -1;
            if (packed != lastPacked) {
                Log("minimap: %s packed block id 0x%08x -> %s%s", game.c_str(), static_cast<uint32_t>(packed),
                    id.empty() ? "(none)" : id.c_str(), mapId == id && !id.empty() ? "" : " (not used)");
                lastPacked = packed;
            }
        }
    }
    if (player && g_config.probe) Probe(game, player, world, GetTickCount64());
    // No map id from the game: each game's blocks share one world frame (DS2's Drangleic too,
    // map-ds2-geometry; only its Memories and DLC sit apart near the origin), so the position
    // picks the block, the smallest rect winning where they overlap. DS3 only gets here when its
    // packed id is unreadable (rects overlap there, so this is a last resort).
    if (mapId.empty() && have) {
        IndexBlocks(game);
        int i = PickBlock(g_index, p[0], p[1], p[2]);
        if (i >= 0) mapId = g_index[static_cast<size_t>(i)].mapId;
    }
    IndexBlocks(game);  // once a minute; also (re)reads the place names
    std::string label = have ? PlaceName(g_labels, mapId, p[0], p[1], p[2]) : std::string();
    static std::string lastLabel;
    if (label != lastLabel) {
        Log("minimap: place %s -> \"%s\"", mapId.c_str(), label.c_str());
        lastLabel = label;
    }
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        if (have && g_havePos) {
            float dx = p[0] - g_pos[0], dz = p[2] - g_pos[2];
            float len = std::sqrt(dx * dx + dz * dz);
            if (len > 0.05f) g_heading[0] = dx / len, g_heading[1] = -dz / len;  // screen y grows as z falls
        }
        g_havePos = have;
        if (have) std::copy(p, p + 3, g_pos);
        g_mapId = mapId;
        g_label = label;
    }
    if (!mapId.empty() && mapId != g_loadedId) {
        g_loadedId = mapId;
        LoadBlock(game, mapId);
    }
}

// ---------------------------------------------------------------------------------------------
// Drawing

static std::vector<ID3D11ShaderResourceView*> g_textures;
static bool g_lastHotkey = false;

void Toggle() {
    g_shown = !g_shown;
    Log("minimap: %s", g_shown ? "shown" : "hidden");
}

void HandleHotkey(bool gameHasFocus) {
    bool down = gameHasFocus && (GetAsyncKeyState(static_cast<int>(g_config.hotkey)) & 0x8000);
    if (down && !g_lastHotkey) Toggle();
    g_lastHotkey = down;
}

bool Visible() { return g_config.enabled && g_shown; }

static void Upload(ID3D11Device* device) {
    for (auto* t : g_textures)
        if (t) t->Release();
    g_textures.clear();
    for (auto& img : g_images) {
        D3D11_TEXTURE2D_DESC d{};
        d.Width = img.width;
        d.Height = img.height;
        d.MipLevels = 1;
        d.ArraySize = 1;
        d.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        d.SampleDesc.Count = 1;
        d.Usage = D3D11_USAGE_DEFAULT;
        d.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        D3D11_SUBRESOURCE_DATA data{img.rgba.data(), static_cast<UINT>(img.width * 4), 0};
        ID3D11Texture2D* tex = nullptr;
        ID3D11ShaderResourceView* srv = nullptr;
        if (SUCCEEDED(device->CreateTexture2D(&d, &data, &tex)) && tex) {
            device->CreateShaderResourceView(tex, nullptr, &srv);
            tex->Release();
        }
        g_textures.push_back(srv);
    }
    g_images.clear();  // on the GPU now
}

// How much further from the screen edge the minimap sits on its corner's side, past the margin:
// the room the performance HUD takes against the edge in the same corner (it follows this corner).
static float EdgeOffset(float displayHeight) { return perfhud::StackHeight(displayHeight); }

// Where the minimap goes this frame: its top-left corner and side, in screen pixels.
struct Placement {
    float x = 0, y = 0, side = 0, scale = 1;
};

static Placement Place(float displayWidth, float displayHeight) {
    const Style& st = g_config.style;
    Placement p;
    p.scale = displayHeight / 1080.0f;
    p.side = st.size * (p.scale < 0.6f ? 0.6f : p.scale);
    // margin + the game's own HUD in that corner (HudInset), then the performance HUD's room.
    float mx = st.OffsetX(displayHeight), my = st.OffsetY(displayHeight), edge = EdgeOffset(displayHeight);
    p.x = st.Right() ? displayWidth - mx - p.side : mx;
    p.y = st.Top() ? my + edge : displayHeight - my - edge - p.side;
    return p;
}

float BottomEdge(float displayHeight) {
    // Only the top-right corner is shared (the bonfire toast sits below the minimap there).
    if (!Visible() || !g_havePos || g_config.style.corner != Corner::TopRight) return 0;
    Placement p = Place(0, displayHeight);
    return p.y + p.side + (g_config.style.showLabel ? 28 : 6) * p.scale;  // frame + block label
}

static Placement g_drawn;
static int g_drawnFrame = -1;

bool MinimapGetRect(float* x, float* y, float* w, float* h) {
    if (!Visible() || g_drawnFrame < 0 || g_drawnFrame != ImGui::GetFrameCount()) return false;
    if (x) *x = g_drawn.x;
    if (y) *y = g_drawn.y;
    if (w) *w = g_drawn.side;
    if (h) *h = g_drawn.side;
    return true;
}

static ImU32 Rgb(uint32_t rgb, float alpha) {
    int a = static_cast<int>(alpha < 0 ? 0 : alpha > 255 ? 255 : alpha);
    return IM_COL32((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF, a);
}

static ImVec2 Turn(float x, float y, float angle) {
    float c = std::cos(angle), s = std::sin(angle);
    return ImVec2(x * c - y * s, x * s + y * c);
}

// The map's turn on screen (rotate = player): the way the player last moved points up. Eased
// so a change of direction swings the map round instead of snapping it.
static float g_turn = 0;

void Draw(ID3D11Device* device) {
    if (!Visible()) return;
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_uploadPending) {
        Upload(device);
        g_uploadPending = false;
    }
    if (!g_havePos) return;  // no player (loading, title screen) or no readable position

    const float pi = 3.14159265f;
    const Style& st = g_config.style;
    ImGuiIO& io = ImGui::GetIO();
    Placement place = Place(io.DisplaySize.x, io.DisplaySize.y);
    g_drawn = place;
    g_drawnFrame = ImGui::GetFrameCount();
    float scale = place.scale, s = place.side, half = s / 2;
    ImVec2 a(place.x, place.y), b(place.x + s, place.y + s);
    ImVec2 c((a.x + b.x) / 2, (a.y + b.y) / 2);
    ImDrawList* dl = ImGui::GetForegroundDrawList();
    float op = st.opacity / 100.0f, strong = op < 0.6f ? 0.6f : op;  // frame and arrow stay readable

    if (st.rotateWithPlayer) {
        float target = -pi / 2 - std::atan2(g_heading[1], g_heading[0]);
        float d = std::remainder(target - g_turn, 2 * pi);
        float dt = io.DeltaTime > 0 && io.DeltaTime < 1 ? io.DeltaTime : 1.0f / 60;
        g_turn = std::remainder(g_turn + d * (1 - std::exp(-dt * 10)), 2 * pi);
    } else {
        g_turn = 0;
    }

    std::vector<float> outline = ShapeOutline(st.shape, c.x, c.y, half, st.shape == Shape::Circle ? half : 10 * scale);
    std::vector<ImVec2> pts;
    for (size_t i = 0; i + 1 < outline.size(); i += 2) pts.emplace_back(outline[i], outline[i + 1]);
    dl->AddConvexPolyFilled(pts.data(), static_cast<int>(pts.size()), Rgb(st.backgroundColor, 200 * op));

    int floor = g_map.Valid() ? g_map.PickFloor(g_pos[1]) : -1;
    ID3D11ShaderResourceView* tex =
        floor >= 0 && floor < static_cast<int>(g_textures.size()) ? g_textures[static_cast<size_t>(floor)] : nullptr;
    if (tex) {
        float px, py;
        g_map.ToPixel(g_pos[0], g_pos[2], px, py);
        // The outline in map pixels around the player (turned back by the map's turn), clipped
        // to the image, then drawn as one textured fan.
        std::vector<float> uv;
        for (const ImVec2& p : pts) {
            ImVec2 m = Turn((p.x - c.x) / st.zoom, (p.y - c.y) / st.zoom, -g_turn);
            uv.push_back(px + m.x);
            uv.push_back(py + m.y);
        }
        uv = ClipToRect(uv, 0, 0, static_cast<float>(g_map.width), static_cast<float>(g_map.height));
        int n = static_cast<int>(uv.size() / 2);
        if (n >= 3) {
            ImU32 tint = IM_COL32(255, 255, 255, static_cast<int>(235 * op));
            dl->PushTextureID(reinterpret_cast<ImTextureID>(tex));
            dl->PrimReserve((n - 2) * 3, n);
            ImDrawIdx base = static_cast<ImDrawIdx>(dl->_VtxCurrentIdx);
            for (int i = 0; i < n; i++) {
                ImVec2 sp = Turn((uv[2 * i] - px) * st.zoom, (uv[2 * i + 1] - py) * st.zoom, g_turn);
                dl->PrimWriteVtx(ImVec2(c.x + sp.x, c.y + sp.y), ImVec2(uv[2 * i] / g_map.width, uv[2 * i + 1] / g_map.height), tint);
            }
            for (int i = 1; i + 1 < n; i++) {
                dl->PrimWriteIdx(base);
                dl->PrimWriteIdx(static_cast<ImDrawIdx>(base + i));
                dl->PrimWriteIdx(static_cast<ImDrawIdx>(base + i + 1));
            }
            dl->PopTextureID();
        }
    } else {
        const char* text = g_mapId.empty() ? "Map unavailable" : "No map for this area yet";
        ImVec2 ts = ImGui::CalcTextSize(text);
        dl->AddText(ImVec2(c.x - ts.x / 2, c.y + 14 * scale), IM_COL32(143, 134, 118, static_cast<int>(255 * strong)), text);
    }
    // You are here: an arrow pointing where the player last moved (straight up when the map turns).
    ImVec2 h = Turn(g_heading[0], g_heading[1], g_turn);
    float hx = h.x, hy = h.y, r = 9 * scale;
    ImVec2 tip(c.x + hx * r * 1.4f, c.y + hy * r * 1.4f);
    ImVec2 l(c.x - hx * r * 0.8f - hy * r * 0.8f, c.y - hy * r * 0.8f + hx * r * 0.8f);
    ImVec2 rr(c.x - hx * r * 0.8f + hy * r * 0.8f, c.y - hy * r * 0.8f - hx * r * 0.8f);
    dl->AddTriangleFilled(tip, l, rr, Rgb(st.arrowColor, 255 * strong));
    dl->AddTriangle(tip, l, rr, IM_COL32(20, 14, 8, static_cast<int>(255 * strong)), 1.5f * scale);
    if (st.showFrame)
        dl->AddPolyline(pts.data(), static_cast<int>(pts.size()), Rgb(st.frameColor, 200 * strong), ImDrawFlags_Closed, 1.5f * scale);
    if (st.showCompass) {
        // N on the rim, where north is on screen.
        ImVec2 north = Turn(0, -1, g_turn);
        float inset = half - 13 * scale;
        ImVec2 at(c.x + north.x * inset, c.y + north.y * inset);
        ImVec2 ts = ImGui::CalcTextSize("N");
        dl->AddCircleFilled(at, 9 * scale, IM_COL32(12, 10, 8, static_cast<int>(200 * strong)));
        dl->AddText(ImVec2(at.x - ts.x / 2, at.y - ts.y / 2), Rgb(st.frameColor, 255 * strong), "N");
    }
    if (st.showLabel && !g_mapId.empty()) {
        // Under the map in a top corner, above it in a bottom one; lined up on the screen edge's side.
        // The place's name (nearest bonfire, else its area) when labels.txt knows the block, else the block id.
        const std::string& text = g_label.empty() ? g_mapId : g_label;
        ImVec2 ts = ImGui::CalcTextSize(text.c_str());
        float x = st.Right() ? b.x - ts.x - 6 * scale : a.x + 6 * scale;
        float y = st.Top() ? b.y + 4 * scale : a.y - 4 * scale - ts.y;
        dl->AddText(ImVec2(x + 1.5f * scale, y + 1.5f * scale), IM_COL32(0, 0, 0, static_cast<int>(230 * strong)), text.c_str());  // shadow: readable against a bright sky
        dl->AddText(ImVec2(x, y), IM_COL32(143, 134, 118, static_cast<int>(220 * strong)), text.c_str());
    }
}

}  // namespace minimap
}  // namespace autoboot
