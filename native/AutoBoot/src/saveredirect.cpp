#include "saveredirect.h"

#include <windows.h>

#include <atomic>
#include <mutex>
#include <set>
#include <string>

#include "MinHook.h"
#include "log.h"
#include "saveredirect_model.h"

namespace autoboot {
namespace saveredirect {
namespace {

Rule g_rule;  // set once in Install, before any hook is enabled
std::atomic<bool> g_active{false};
std::atomic<long> g_rewrites{0};

// A save file the game touches that is NOT the redirected one, without required: logged once per path and access
// ("saveredirect: open (not redirected): ..."), so a watchdog can stop the game.
std::mutex g_seenMutex;
std::set<std::wstring> g_seen;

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

// One path the game hands a file API. Returns false when the call must fail: a save file the test did not choose, with
// [save] required = 1. That is logged and the game closed (2026-11-05: a DS3 test boot whose match named
// BonfireCollection.sl2 read Michael's real BonfireCollection-master.sl2, the name me3's savefile gave it). Otherwise
// `out` is the path to use: the rewritten one, or empty for the original.
bool Guard(const wchar_t* path, const char* api, char access, std::wstring& out) {
    out.clear();
    if (!g_active.load() || !path) return true;
    Decision d = Decide(g_rule, path);
    switch (d.verdict) {
        case Verdict::Rewrite: {
            out = d.path;
            long n = ++g_rewrites;
            if (n <= 200 || n % 100 == 0) Log("saveredirect: %s #%ld: %ls -> %ls", api, n, path, out.c_str());
            return true;
        }
        case Verdict::PassLogged:
            LogNotRedirected(path, api, access);
            return true;
        case Verdict::Refuse:
            Log("SAVE refused unmatched open: %ls access=%c (%s); closing the game", path, access, api);
            Log("RESULT blocked: [save] required = 1 and the game reached a save file it was not given");
            TerminateProcess(GetCurrentProcess(), 0xDC5B0004);
            SetLastError(ERROR_ACCESS_DENIED);
            return false;
        default:
            return true;
    }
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

// a path argument: the rewritten one when it is the save, else the original; a refused one makes the hook fail with
// `fail` (ERROR_ACCESS_DENIED is set)
#define PATH(var, api, access, fail)                            \
    std::wstring var##_r;                                       \
    if (!Guard(var, api, access, var##_r)) return fail;         \
    LPCWSTR var##_p = var##_r.empty() ? var : var##_r.c_str()

HANDLE WINAPI h_CreateFileW(LPCWSTR f, DWORD a, DWORD s, LPSECURITY_ATTRIBUTES sa, DWORD c, DWORD fl, HANDLE t) {
    PATH(f, "CreateFileW", AccessOf(a), INVALID_HANDLE_VALUE);
    return o_CreateFileW(f_p, a, s, sa, c, fl, t);
}
HANDLE WINAPI h_CreateFileA(LPCSTR f, DWORD a, DWORD s, LPSECURITY_ATTRIBUTES sa, DWORD c, DWORD fl, HANDLE t) {
    std::wstring w = Widen(f), r;
    if (!Guard(w.c_str(), "CreateFileA", AccessOf(a), r)) return INVALID_HANDLE_VALUE;
    return r.empty() ? o_CreateFileA(f, a, s, sa, c, fl, t) : o_CreateFileW(r.c_str(), a, s, sa, c, fl, t);
}
HANDLE WINAPI h_CreateFile2(LPCWSTR f, DWORD a, DWORD s, DWORD c, void* x) {
    PATH(f, "CreateFile2", AccessOf(a), INVALID_HANDLE_VALUE);
    return o_CreateFile2(f_p, a, s, c, x);
}
DWORD WINAPI h_GetFileAttributesW(LPCWSTR f) {
    PATH(f, "GetFileAttributesW", 'r', INVALID_FILE_ATTRIBUTES);
    return o_GetFileAttributesW(f_p);
}
DWORD WINAPI h_GetFileAttributesA(LPCSTR f) {
    std::wstring w = Widen(f), r;
    if (!Guard(w.c_str(), "GetFileAttributesA", 'r', r)) return INVALID_FILE_ATTRIBUTES;
    return r.empty() ? o_GetFileAttributesA(f) : o_GetFileAttributesW(r.c_str());
}
BOOL WINAPI h_GetFileAttributesExW(LPCWSTR f, GET_FILEEX_INFO_LEVELS l, LPVOID i) {
    PATH(f, "GetFileAttributesExW", 'r', FALSE);
    return o_GetFileAttributesExW(f_p, l, i);
}
HANDLE WINAPI h_FindFirstFileExW(LPCWSTR f, FINDEX_INFO_LEVELS l, LPVOID d, FINDEX_SEARCH_OPS o, LPVOID sf, DWORD fl) {
    PATH(f, "FindFirstFileExW", 'r', INVALID_HANDLE_VALUE);
    return o_FindFirstFileExW(f_p, l, d, o, sf, fl);
}
HANDLE WINAPI h_FindFirstFileW(LPCWSTR f, LPWIN32_FIND_DATAW d) {
    PATH(f, "FindFirstFileW", 'r', INVALID_HANDLE_VALUE);
    return o_FindFirstFileW(f_p, d);
}
BOOL WINAPI h_DeleteFileW(LPCWSTR f) {
    PATH(f, "DeleteFileW", 'w', FALSE);
    return o_DeleteFileW(f_p);
}
BOOL WINAPI h_MoveFileExW(LPCWSTR f, LPCWSTR t, DWORD fl) {
    PATH(f, "MoveFileExW", 'w', FALSE);
    PATH(t, "MoveFileExW", 'w', FALSE);
    return o_MoveFileExW(f_p, t_p, fl);
}
BOOL WINAPI h_ReplaceFileW(LPCWSTR f, LPCWSTR t, LPCWSTR b, DWORD fl, LPVOID e, LPVOID r) {
    PATH(f, "ReplaceFileW", 'w', FALSE);
    PATH(t, "ReplaceFileW", 'w', FALSE);
    PATH(b, "ReplaceFileW", 'w', FALSE);
    return o_ReplaceFileW(f_p, t_p, b_p, fl, e, r);
}
BOOL WINAPI h_CopyFileExW(LPCWSTR f, LPCWSTR t, LPPROGRESS_ROUTINE p, LPVOID d, LPBOOL c, DWORD fl) {
    PATH(f, "CopyFileExW", 'r', FALSE);
    PATH(t, "CopyFileExW", 'w', FALSE);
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

std::wstring IniString(const wchar_t* key, const wchar_t* fallback, const std::wstring& ini) {
    std::wstring buf(2048, L'\0');
    DWORD n = GetPrivateProfileStringW(L"save", key, fallback, buf.data(), static_cast<DWORD>(buf.size()), ini.c_str());
    buf.resize(n);
    return buf;
}

}  // namespace

bool Active() { return g_active.load(); }

bool Install(GameId game) {
    std::wstring ini = SiblingPath(L"dscboot.ini");
    std::wstring target = IniString(L"redirect", L"", ini);
    // [save] required = 1 (dscboot-local.ini, which test runs write, or dscboot.ini): this boot must not play the real
    // save. No redirect means no game (2026-11-04: two test boots without one wrote Michael's DS2 save); with one, any
    // other save file the game reaches is refused and the game closed (2026-11-05, see Guard).
    bool required = false;
    for (const wchar_t* file : {L"dscboot-local.ini", L"dscboot.ini"})
        required = required || GetPrivateProfileIntW(L"save", L"required", 0, SiblingPath(file).c_str()) == 1;
    if (target.empty()) {
        if (required) {
            Log("saveredirect: [save] required = 1 but no [save] redirect is set; the real save must not be played");
            return false;
        }
        return true;  // off
    }
    const wchar_t* fallback = game == GameId::Dsr ? L"DRAKS0005.sl2" : game == GameId::Ds2 ? L"DS2SOFS0000.sl2" : L"";
    std::wstring match = IniString(L"match", fallback, ini);
    g_rule.matches = SplitList(match);
    if (g_rule.matches.empty()) { Log("saveredirect: [save] redirect is set but no save name is known for this game ([save] match); not installed"); return false; }
    g_rule.target = target;
    std::wstring normalizedTarget = Normalize(target);
    size_t slash = normalizedTarget.find_last_of(L'\\');
    if (slash != std::wstring::npos) g_rule.allow.push_back(normalizedTarget.substr(0, slash));
    for (auto& dir : SplitList(IniString(L"allow", L"", ini))) g_rule.allow.push_back(dir);
    g_rule.required = required;
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) { Log("saveredirect: MH_Initialize failed (%d)", st); return false; }
    g_active = true;  // before the hooks go live, so no call slips past the rule
    bool ok = Hook("CreateFileW", &h_CreateFileW, &o_CreateFileW) && Hook("CreateFileA", &h_CreateFileA, &o_CreateFileA) &&
              Hook("CreateFile2", &h_CreateFile2, &o_CreateFile2) && Hook("GetFileAttributesW", &h_GetFileAttributesW, &o_GetFileAttributesW) &&
              Hook("GetFileAttributesA", &h_GetFileAttributesA, &o_GetFileAttributesA) &&
              Hook("GetFileAttributesExW", &h_GetFileAttributesExW, &o_GetFileAttributesExW) &&
              Hook("FindFirstFileExW", &h_FindFirstFileExW, &o_FindFirstFileExW) && Hook("FindFirstFileW", &h_FindFirstFileW, &o_FindFirstFileW) &&
              Hook("DeleteFileW", &h_DeleteFileW, &o_DeleteFileW) && Hook("MoveFileExW", &h_MoveFileExW, &o_MoveFileExW) &&
              Hook("ReplaceFileW", &h_ReplaceFileW, &o_ReplaceFileW) && Hook("CopyFileExW", &h_CopyFileExW, &o_CopyFileExW);
    if (!ok) { g_active = false; Log("saveredirect: not every file API could be hooked; the redirect is NOT in place"); return false; }
    std::wstring allowed;
    for (auto& dir : g_rule.allow) allowed += (allowed.empty() ? L"" : L"; ") + dir;
    Log("saveredirect: on: %ls (any path named one of these*) -> %ls; allowed as is: %ls; required = %d%ls", match.c_str(),
        target.c_str(), allowed.c_str(), required ? 1 : 0,
        required ? L" (every other save file is refused and the game closed)" : L"");
    return true;
}

}  // namespace saveredirect
}  // namespace autoboot
