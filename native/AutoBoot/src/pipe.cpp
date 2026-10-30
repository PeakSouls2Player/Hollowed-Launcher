#include "pipe.h"

#include <windows.h>
#include <atomic>
#include <mutex>

#include "log.h"

namespace autoboot {
namespace pipe {

static std::wstring g_name;
static std::mutex g_mutex;       // handle, inbox
static std::mutex g_writeMutex;  // one write at a time
static HANDLE g_handle = INVALID_HANDLE_VALUE;
static std::atomic<bool> g_connected{false};
static std::vector<std::vector<std::string>> g_inbox;
static void (*g_onConnect)() = nullptr;

std::string Clean(const std::string& field) {
    std::string out = field;
    for (auto& c : out)
        if (c == '\t' || c == '\r' || c == '\n') c = ' ';
    return out;
}

static std::vector<std::string> Split(const std::string& line) {
    std::vector<std::string> out;
    size_t start = 0;
    while (true) {
        size_t tab = line.find('\t', start);
        out.push_back(line.substr(start, tab == std::string::npos ? std::string::npos : tab - start));
        if (tab == std::string::npos) break;
        start = tab + 1;
    }
    return out;
}

static void Close() {
    std::lock_guard<std::mutex> writeLock(g_writeMutex);
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_handle != INVALID_HANDLE_VALUE) CloseHandle(g_handle);
    g_handle = INVALID_HANDLE_VALUE;
    g_connected = false;
}

static DWORD WINAPI Loop(LPVOID) {
    bool loggedMissing = false;
    while (true) {
        // Overlapped, so a write from the render thread never waits behind the pending read
        // (a synchronous handle serialises the two).
        HANDLE h = CreateFileW(g_name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
                               FILE_FLAG_OVERLAPPED, nullptr);
        if (h == INVALID_HANDLE_VALUE) {
            if (!loggedMissing) Log("overlay: launcher pipe not available (error %lu); retrying", GetLastError());
            loggedMissing = true;
            Sleep(2000);
            continue;
        }
        DWORD mode = PIPE_READMODE_BYTE;
        SetNamedPipeHandleState(h, &mode, nullptr, nullptr);
        {
            std::lock_guard<std::mutex> lock(g_mutex);
            g_handle = h;
        }
        g_connected = true;
        loggedMissing = false;
        Log("overlay: connected to the launcher");
        if (g_onConnect) g_onConnect();

        std::string pending;
        char buf[4096];
        OVERLAPPED ov{};
        ov.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        while (true) {
            DWORD read = 0;
            ResetEvent(ov.hEvent);
            if (!ReadFile(h, buf, sizeof(buf), nullptr, &ov) && GetLastError() != ERROR_IO_PENDING) break;
            if (!GetOverlappedResult(h, &ov, &read, TRUE) || read == 0) break;
            pending.append(buf, read);
            size_t nl;
            while ((nl = pending.find('\n')) != std::string::npos) {
                std::string line = pending.substr(0, nl);
                pending.erase(0, nl + 1);
                if (!line.empty() && line.back() == '\r') line.pop_back();
                if (line.empty()) continue;
                std::lock_guard<std::mutex> lock(g_mutex);
                g_inbox.push_back(Split(line));
            }
        }
        CloseHandle(ov.hEvent);
        Close();
        Log("overlay: launcher pipe closed");
        Sleep(1000);
    }
    return 0;
}

void Start(const std::wstring& name) {
    if (!g_name.empty()) return;
    g_name = name;
    HANDLE t = CreateThread(nullptr, 0, Loop, nullptr, 0, nullptr);
    if (t) CloseHandle(t);
}

bool Connected() { return g_connected.load(); }

void OnConnect(void (*callback)()) { g_onConnect = callback; }

void Send(const std::vector<std::string>& fields) {
    std::string line;
    for (size_t i = 0; i < fields.size(); i++) {
        if (i) line += '\t';
        line += Clean(fields[i]);
    }
    line += '\n';
    std::lock_guard<std::mutex> writeLock(g_writeMutex);
    HANDLE h;
    {
        std::lock_guard<std::mutex> lock(g_mutex);
        h = g_handle;
    }
    if (h == INVALID_HANDLE_VALUE) return;
    OVERLAPPED ov{};
    ov.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    DWORD written = 0;
    if (WriteFile(h, line.data(), static_cast<DWORD>(line.size()), nullptr, &ov) || GetLastError() == ERROR_IO_PENDING) {
        // Messages are a few hundred bytes and the launcher reads continuously; never wait long
        // on the render thread.
        if (WaitForSingleObject(ov.hEvent, 200) == WAIT_OBJECT_0) GetOverlappedResult(h, &ov, &written, FALSE);
        else CancelIoEx(h, &ov), GetOverlappedResult(h, &ov, &written, TRUE);
    }
    CloseHandle(ov.hEvent);
}

std::vector<std::vector<std::string>> Receive() {
    std::lock_guard<std::mutex> lock(g_mutex);
    std::vector<std::vector<std::string>> out;
    out.swap(g_inbox);
    return out;
}

}  // namespace pipe
}  // namespace autoboot
