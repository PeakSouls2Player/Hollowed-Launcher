#include "selftest.h"

#include <wincodec.h>
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstdarg>
#include <cstdio>
#include <cstring>

#include "embed.h"
#include "log.h"
#include "shutdown.h"

namespace autoboot {
namespace selftest {

static std::mutex g_runMutex;

// In-game screenshots: the back buffer with the overlay drawn, as it is shown.
static std::mutex g_shotMutex;
static std::condition_variable g_shotCv;
static bool g_shotWanted = false, g_shotDone = false;
static int g_shotW = 0, g_shotH = 0;
static std::vector<uint8_t> g_shotBgra;

bool ShotWanted() {
    std::lock_guard<std::mutex> lock(g_shotMutex);
    return g_shotWanted;
}

void DeliverShot(std::vector<uint8_t>& bgra, int w, int h) {
    std::lock_guard<std::mutex> lock(g_shotMutex);
    g_shotBgra.swap(bgra);
    g_shotW = w;
    g_shotH = h;
    g_shotWanted = false;
    g_shotDone = true;
    g_shotCv.notify_all();
}

bool SavePng(const std::wstring& path, int w, int h, const std::vector<uint8_t>& bgra) {
    IWICImagingFactory* f = nullptr;
    if (FAILED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&f)))) return false;
    bool ok = false;
    IWICStream* stream = nullptr;
    IWICBitmapEncoder* enc = nullptr;
    IWICBitmapFrameEncode* frame = nullptr;
    if (SUCCEEDED(f->CreateStream(&stream)) && SUCCEEDED(stream->InitializeFromFilename(path.c_str(), GENERIC_WRITE)) &&
        SUCCEEDED(f->CreateEncoder(GUID_ContainerFormatPng, nullptr, &enc)) &&
        SUCCEEDED(enc->Initialize(stream, WICBitmapEncoderNoCache)) && SUCCEEDED(enc->CreateNewFrame(&frame, nullptr)) &&
        SUCCEEDED(frame->Initialize(nullptr)) && SUCCEEDED(frame->SetSize(w, h))) {
        WICPixelFormatGUID fmt = GUID_WICPixelFormat32bppBGRA;
        ok = SUCCEEDED(frame->SetPixelFormat(&fmt)) && IsEqualGUID(fmt, GUID_WICPixelFormat32bppBGRA) &&
             SUCCEEDED(frame->WritePixels(h, w * 4, static_cast<UINT>(bgra.size()), const_cast<BYTE*>(bgra.data()))) &&
             SUCCEEDED(frame->Commit()) && SUCCEEDED(enc->Commit());
    }
    if (frame) frame->Release();
    if (enc) enc->Release();
    if (stream) stream->Release();
    f->Release();
    return ok;
}

namespace {
// The last line of defence for every self-test input (focusgate.h): SendInput goes to the REAL foreground, so nothing is
// sent unless that window belongs to the game's process (or, played inside the launcher, the adopted game has the
// keyboard: embed::FocusInGame, as input.cpp's GameHasFocus). Releases (key up, button up) always go out, so a press cut
// short never leaves a key held.
bool GameOwnsRealForeground() {
    HWND fg = embed::RealForegroundWindow();
    DWORD pid = 0;
    if (fg) GetWindowThreadProcessId(fg, &pid);
    return pid == GetCurrentProcessId() || embed::FocusInGame();
}

bool MaySend(bool release) {
    if (release || GameOwnsRealForeground()) return true;
    static std::atomic<unsigned> refused{0};
    if (refused++ % 50 == 0) Log("selftest: input refused: the game is not the real foreground (nothing sent)");
    return false;
}

bool OurWindow(HWND w) {
    DWORD pid = 0;
    if (w) GetWindowThreadProcessId(w, &pid);
    return pid == GetCurrentProcessId();
}

// A button press goes to the window UNDER THE CURSOR, not to the foreground one. b2p (2026-11-08, twice): the cast's right
// click landed on the Claude app beside the game, which took the front. So a button down needs the cursor over a window
// of the game's process; if it isn't, the cursor is put at the centre of the game's visible foreground window first, and
// if that does not work nothing is sent.
bool CursorOverGame() {
    POINT pt{};
    if (!GetCursorPos(&pt)) return false;
    if (OurWindow(WindowFromPoint(pt))) return true;
    HWND fg = embed::RealForegroundWindow();
    if (!OurWindow(fg) || !IsWindowVisible(fg)) return false;
    RECT r{};
    if (!GetClientRect(fg, &r) || r.right <= 0 || r.bottom <= 0) return false;
    POINT c{r.right / 2, r.bottom / 2};
    if (!ClientToScreen(fg, &c) || !SetCursorPos(c.x, c.y)) return false;
    Log("selftest: cursor was outside the game window: moved to its centre (%ld,%ld) before a click", c.x, c.y);
    return GetCursorPos(&pt) && OurWindow(WindowFromPoint(pt));
}
}  // namespace

void Mouse(int dx, int dy, DWORD flags) {
    if (!MaySend((flags & (MOUSEEVENTF_LEFTUP | MOUSEEVENTF_RIGHTUP | MOUSEEVENTF_MIDDLEUP)) != 0 && dx == 0 && dy == 0)) return;
    if ((flags & (MOUSEEVENTF_LEFTDOWN | MOUSEEVENTF_RIGHTDOWN | MOUSEEVENTF_MIDDLEDOWN)) != 0 && !CursorOverGame()) {
        static std::atomic<unsigned> refused{0};
        if (refused++ % 50 == 0) Log("selftest: click refused: the cursor is not over the game window (nothing sent)");
        return;
    }
    INPUT in{};
    in.type = INPUT_MOUSE;
    in.mi.dx = dx;
    in.mi.dy = dy;
    in.mi.dwFlags = flags;
    SendInput(1, &in, sizeof(in));
}

void Sweep(int dx, int dy, int ms) {
    for (int t = 0; t < ms; t += 16) {
        Mouse(dx, dy);
        Sleep(16);
    }
}

void Key(WORD vk, bool down) {
    if (!MaySend(!down)) return;
    INPUT in = KeyInput(vk, down);
    SendInput(1, &in, sizeof(in));
}

void TapScan(WORD scan, bool extended, int holdMs) {
    if (!MaySend(false)) return;
    INPUT in = ScanInput(scan, extended, true);
    SendInput(1, &in, sizeof(in));
    Sleep(holdMs);
    in = ScanInput(scan, extended, false);
    SendInput(1, &in, sizeof(in));
}

void Tap(WORD vk, int holdMs) {
    Key(vk, true);
    Sleep(holdMs);
    Key(vk, false);
}

bool RealInFront(HWND hwnd) {
    return hwnd && (embed::RealForegroundWindow() == hwnd || (embed::IsEmbedded(hwnd) && embed::FocusInGame()));
}

void Raise(HWND hwnd) {
    if (!hwnd || ShuttingDown()) return;
    HWND fg = embed::RealForegroundWindow();
    DWORD me = GetCurrentThreadId();
    DWORD fgThread = fg ? GetWindowThreadProcessId(fg, nullptr) : 0;
    bool attached = fgThread && fgThread != me && AttachThreadInput(me, fgThread, TRUE);
    BringWindowToTop(hwnd);
    SetForegroundWindow(hwnd);
    if (attached) AttachThreadInput(me, fgThread, FALSE);
    Sleep(150);
}

// Asked before every self-test press: a closing game gets no more. The REAL foreground counts (focusgate.h).
bool Foreground(HWND hwnd, int waitMs) {
    if (ShuttingDown()) return false;
    Raise(hwnd);
    Sleep(waitMs);
    return RealInFront(hwnd);
}

std::wstring Dir() { return SiblingPath(L"selftest"); }

Session::Session(const char* logPrefix, const wchar_t* reportFile)
    : m_run(g_runMutex), m_prefix(logPrefix), m_reportFile(reportFile) {
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    CreateDirectoryW(Dir().c_str(), nullptr);
}

Shot Session::TakeShot(const char* name) {
    Shot shot;
    std::unique_lock<std::mutex> lock(g_shotMutex);
    g_shotDone = false;
    g_shotWanted = true;
    if (!g_shotCv.wait_for(lock, std::chrono::seconds(3), [] { return g_shotDone; })) {
        g_shotWanted = false;
        Log("%s: no frame for %s", m_prefix.c_str(), name);
        return shot;
    }
    shot.w = g_shotW;
    shot.h = g_shotH;
    shot.bgra.swap(g_shotBgra);
    lock.unlock();
    if (shot.w > 0) {
        std::wstring path = Dir() + L"\\" + std::wstring(name, name + strlen(name)) + L".png";
        Log("%s: %s.png %s", m_prefix.c_str(), name, SavePng(path, shot.w, shot.h, shot.bgra) ? "saved" : "could not be saved");
    }
    return shot;
}

void Session::Report(const char* fmt, ...) {
    char line[512];
    va_list args;
    va_start(args, fmt);
    vsnprintf(line, sizeof(line), fmt, args);
    va_end(args);
    Log("%s: %s", m_prefix.c_str(), line);
    m_report += line;
    m_report += "\r\n";
}

void Session::Finish() {
    HANDLE f = CreateFileW((Dir() + L"\\" + m_reportFile).c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, 0, nullptr);
    if (f != INVALID_HANDLE_VALUE) {
        DWORD wrote = 0;
        WriteFile(f, m_report.data(), static_cast<DWORD>(m_report.size()), &wrote, nullptr);
        CloseHandle(f);
    }
}

}  // namespace selftest
}  // namespace autoboot
