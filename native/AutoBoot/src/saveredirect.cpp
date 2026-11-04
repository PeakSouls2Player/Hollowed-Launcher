#include "saveredirect.h"

#include <windows.h>

#include <atomic>
#include <mutex>
#include <set>
#include <string>

#include "MinHook.h"
#include "log.h"

namespace autoboot {
namespace saveredirect {
namespace {

std::wstring g_match;   // the save's file name, lower case (e.g. draks0005.sl2)
std::wstring g_target;  // the file the game gets instead
std::atomic<bool> g_active{false};
std::atomic<long> g_rewrites{0};

std::wstring Lower(std::wstring s) {
    for (auto& c : s) c = static_cast<wchar_t>(towlower(c));
    return s;
}

// A .sl2 the game touches that is NOT the redirected save: logged once per path and access, so a watchdog can stop
// the game at the first save open that would reach a real file ("saveredirect: open (not redirected): ..."). Cheap:
// the suffix is checked on the raw path before anything is formatted.
std::mutex g_seenMutex;
std::set<std::wstring> g_seen;

bool IsSl2(const wchar_t* path) {
    size_t n = wcslen(path);
    return n >= 4 && path[n - 4] == L'.' && towlower(path[n - 3]) == L's' && towlower(path[n - 2]) == L'l' && path[n - 1] == L'2';
}

void LogNotRedirected(const wchar_t* path, const char* api, char access) {
    std::wstring key = std::wstring(1, static_cast<wchar_t>(access)) + L"|" + path;
    {
        std::lock_guard<std::mutex> lock(g_seenMutex);
        if (g_seen.size() >= 256 || !g_seen.insert(key).second) return;
    }
    Log("saveredirect: open (not redirected): %ls access=%c (%s)", path, access, api);
}

// 'w' when the call can change the file (write, delete), else 'r'.
char AccessOf(DWORD desired) {
    const DWORD writes = GENERIC_WRITE | GENERIC_ALL | FILE_WRITE_DATA | FILE_APPEND_DATA | DELETE;
    return (desired & writes) ? 'w' : 'r';
}

// The rewritten path, or empty when the path is not the save (or a file named after it).
std::wstring Rewrite(const wchar_t* path, const char* api, char access = 'r') {
    if (!g_active.load() || !path) return {};
    std::wstring p(path);
    size_t slash = p.find_last_of(L"\\/");
    std::wstring name = Lower(slash == std::wstring::npos ? p : p.substr(slash + 1));
    if (name.compare(0, g_match.size(), g_match) != 0) {
        if (IsSl2(path)) LogNotRedirected(path, api, access);
        return {};
    }
    std::wstring out = g_target + p.substr(p.size() - (name.size() - g_match.size()));
    long n = ++g_rewrites;
    if (n <= 200 || n % 100 == 0) Log("saveredirect: %s #%ld: %ls -> %ls", api, n, path, out.c_str());
    return out;
}

std::wstring Widen(const char* s) {
    if (!s) return {};
    int n = MultiByteToWideChar(CP_ACP, 0, s, -1, nullptr, 0);
    std::wstring w(n > 0 ? n - 1 : 0, L'\0');
    if (n > 1) MultiByteToWideChar(CP_ACP, 0, s, -1, w.data(), n);
    return w;
}

using CreateFileW_t = HANDLE(WINAPI*)(LPCWSTR, DWORD, DWORD, LPSECURITY_ATTRIBUTES, DWORD, DWORD, HANDLE);
using CreateFileA_t = HANDLE(WINAPI*)(LPCSTR, DWORD, DWORD, LPSECURITY_ATTRIBUTES, DWORD, DWORD, HANDLE);
using CreateFile2_t = HANDLE(WINAPI*)(LPCWSTR, DWORD, DWORD, DWORD, void*);
using GetFileAttributesW_t = DWORD(WINAPI*)(LPCWSTR);
using GetFileAttributesA_t = DWORD(WINAPI*)(LPCSTR);
using GetFileAttributesExW_t = BOOL(WINAPI*)(LPCWSTR, GET_FILEEX_INFO_LEVELS, LPVOID);
using FindFirstFileExW_t = HANDLE(WINAPI*)(LPCWSTR, FINDEX_INFO_LEVELS, LPVOID, FINDEX_SEARCH_OPS, LPVOID, DWORD);
using FindFirstFileW_t = HANDLE(WINAPI*)(LPCWSTR, LPWIN32_FIND_DATAW);
using DeleteFileW_t = BOOL(WINAPI*)(LPCWSTR);
using MoveFileExW_t = BOOL(WINAPI*)(LPCWSTR, LPCWSTR, DWORD);
using ReplaceFileW_t = BOOL(WINAPI*)(LPCWSTR, LPCWSTR, LPCWSTR, DWORD, LPVOID, LPVOID);
using CopyFileExW_t = BOOL(WINAPI*)(LPCWSTR, LPCWSTR, LPPROGRESS_ROUTINE, LPVOID, LPBOOL, DWORD);

CreateFileW_t o_CreateFileW = nullptr;
CreateFileA_t o_CreateFileA = nullptr;
CreateFile2_t o_CreateFile2 = nullptr;
GetFileAttributesW_t o_GetFileAttributesW = nullptr;
GetFileAttributesA_t o_GetFileAttributesA = nullptr;
GetFileAttributesExW_t o_GetFileAttributesExW = nullptr;
FindFirstFileExW_t o_FindFirstFileExW = nullptr;
FindFirstFileW_t o_FindFirstFileW = nullptr;
DeleteFileW_t o_DeleteFileW = nullptr;
MoveFileExW_t o_MoveFileExW = nullptr;
ReplaceFileW_t o_ReplaceFileW = nullptr;
CopyFileExW_t o_CopyFileExW = nullptr;

// a path argument: the rewritten one when it is the save, else the original
#define PATH(var, api, access) std::wstring var##_r = Rewrite(var, api, access); LPCWSTR var##_p = var##_r.empty() ? var : var##_r.c_str()

HANDLE WINAPI h_CreateFileW(LPCWSTR f, DWORD a, DWORD s, LPSECURITY_ATTRIBUTES sa, DWORD c, DWORD fl, HANDLE t) {
    PATH(f, "CreateFileW", AccessOf(a));
    return o_CreateFileW(f_p, a, s, sa, c, fl, t);
}
HANDLE WINAPI h_CreateFileA(LPCSTR f, DWORD a, DWORD s, LPSECURITY_ATTRIBUTES sa, DWORD c, DWORD fl, HANDLE t) {
    std::wstring w = Widen(f), r = Rewrite(w.c_str(), "CreateFileA", AccessOf(a));
    return r.empty() ? o_CreateFileA(f, a, s, sa, c, fl, t) : o_CreateFileW(r.c_str(), a, s, sa, c, fl, t);
}
HANDLE WINAPI h_CreateFile2(LPCWSTR f, DWORD a, DWORD s, DWORD c, void* x) {
    PATH(f, "CreateFile2", AccessOf(a));
    return o_CreateFile2(f_p, a, s, c, x);
}
DWORD WINAPI h_GetFileAttributesW(LPCWSTR f) {
    PATH(f, "GetFileAttributesW", 'r');
    return o_GetFileAttributesW(f_p);
}
DWORD WINAPI h_GetFileAttributesA(LPCSTR f) {
    std::wstring w = Widen(f), r = Rewrite(w.c_str(), "GetFileAttributesA");
    return r.empty() ? o_GetFileAttributesA(f) : o_GetFileAttributesW(r.c_str());
}
BOOL WINAPI h_GetFileAttributesExW(LPCWSTR f, GET_FILEEX_INFO_LEVELS l, LPVOID i) {
    PATH(f, "GetFileAttributesExW", 'r');
    return o_GetFileAttributesExW(f_p, l, i);
}
HANDLE WINAPI h_FindFirstFileExW(LPCWSTR f, FINDEX_INFO_LEVELS l, LPVOID d, FINDEX_SEARCH_OPS o, LPVOID sf, DWORD fl) {
    PATH(f, "FindFirstFileExW", 'r');
    return o_FindFirstFileExW(f_p, l, d, o, sf, fl);
}
HANDLE WINAPI h_FindFirstFileW(LPCWSTR f, LPWIN32_FIND_DATAW d) {
    PATH(f, "FindFirstFileW", 'r');
    return o_FindFirstFileW(f_p, d);
}
BOOL WINAPI h_DeleteFileW(LPCWSTR f) {
    PATH(f, "DeleteFileW", 'w');
    return o_DeleteFileW(f_p);
}
BOOL WINAPI h_MoveFileExW(LPCWSTR f, LPCWSTR t, DWORD fl) {
    PATH(f, "MoveFileExW", 'w');
    PATH(t, "MoveFileExW", 'w');
    return o_MoveFileExW(f_p, t_p, fl);
}
BOOL WINAPI h_ReplaceFileW(LPCWSTR f, LPCWSTR t, LPCWSTR b, DWORD fl, LPVOID e, LPVOID r) {
    PATH(f, "ReplaceFileW", 'w');
    PATH(t, "ReplaceFileW", 'w');
    PATH(b, "ReplaceFileW", 'w');
    return o_ReplaceFileW(f_p, t_p, b_p, fl, e, r);
}
BOOL WINAPI h_CopyFileExW(LPCWSTR f, LPCWSTR t, LPPROGRESS_ROUTINE p, LPVOID d, LPBOOL c, DWORD fl) {
    PATH(f, "CopyFileExW", 'r');
    PATH(t, "CopyFileExW", 'w');
    return o_CopyFileExW(f_p, t_p, p, d, c, fl);
}

template <typename T>
bool Hook(const char* name, T detour, T* original) {
    // kernelbase holds the implementations; kernel32's exports forward or jump to them, so one hook covers both
    HMODULE m = GetModuleHandleW(L"kernelbase.dll");
    void* target = m ? reinterpret_cast<void*>(GetProcAddress(m, name)) : nullptr;
    if (!target) { Log("saveredirect: %s not found in kernelbase", name); return false; }
    MH_STATUS st = MH_CreateHook(target, reinterpret_cast<void*>(detour), reinterpret_cast<void**>(original));
    if (st != MH_OK && st != MH_ERROR_ALREADY_CREATED) { Log("saveredirect: hooking %s failed (%d)", name, st); return false; }
    st = MH_EnableHook(target);
    if (st != MH_OK && st != MH_ERROR_ENABLED) { Log("saveredirect: enabling %s failed (%d)", name, st); return false; }
    return *original != nullptr;
}

}  // namespace

bool Active() { return g_active.load(); }

bool Install(GameId game) {
    wchar_t target[MAX_PATH] = {}, match[64] = {};
    std::wstring ini = SiblingPath(L"dscboot.ini");
    GetPrivateProfileStringW(L"save", L"redirect", L"", target, MAX_PATH, ini.c_str());
    if (!target[0]) {
        // [save] required = 1 (dscboot-local.ini, which test runs write, or dscboot.ini): this boot must not play the
        // real save, so no redirect means no game (2026-11-04: two test boots without one wrote Michael's DS2 save).
        bool required = false;
        for (const wchar_t* file : {L"dscboot-local.ini", L"dscboot.ini"})
            required = required || GetPrivateProfileIntW(L"save", L"required", 0, SiblingPath(file).c_str()) == 1;
        if (required) {
            Log("saveredirect: [save] required = 1 but no [save] redirect is set; the real save must not be played");
            return false;
        }
        return true;  // off
    }
    const wchar_t* fallback = game == GameId::Dsr ? L"DRAKS0005.sl2" : game == GameId::Ds2 ? L"DS2SOFS0000.sl2" : L"";
    GetPrivateProfileStringW(L"save", L"match", fallback, match, 64, ini.c_str());
    if (!match[0]) { Log("saveredirect: [save] redirect is set but no save name is known for this game ([save] match); not installed"); return false; }
    g_target = target;
    g_match = Lower(match);
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) { Log("saveredirect: MH_Initialize failed (%d)", st); return false; }
    bool ok = Hook("CreateFileW", &h_CreateFileW, &o_CreateFileW) && Hook("CreateFileA", &h_CreateFileA, &o_CreateFileA) &&
              Hook("CreateFile2", &h_CreateFile2, &o_CreateFile2) && Hook("GetFileAttributesW", &h_GetFileAttributesW, &o_GetFileAttributesW) &&
              Hook("GetFileAttributesA", &h_GetFileAttributesA, &o_GetFileAttributesA) &&
              Hook("GetFileAttributesExW", &h_GetFileAttributesExW, &o_GetFileAttributesExW) &&
              Hook("FindFirstFileExW", &h_FindFirstFileExW, &o_FindFirstFileExW) && Hook("FindFirstFileW", &h_FindFirstFileW, &o_FindFirstFileW) &&
              Hook("DeleteFileW", &h_DeleteFileW, &o_DeleteFileW) && Hook("MoveFileExW", &h_MoveFileExW, &o_MoveFileExW) &&
              Hook("ReplaceFileW", &h_ReplaceFileW, &o_ReplaceFileW) && Hook("CopyFileExW", &h_CopyFileExW, &o_CopyFileExW);
    if (!ok) { Log("saveredirect: not every file API could be hooked; the redirect is NOT in place"); return false; }
    g_active = true;
    Log("saveredirect: on: %ls (any path named %ls*) -> %ls", match, match, target);
    return true;
}

}  // namespace saveredirect
}  // namespace autoboot
