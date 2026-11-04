#include <winsock2.h>
#include <ws2tcpip.h>
#include <mswsock.h>

#include "serverblock.h"

#include <MinHook.h>
#include <atomic>
#include <cstring>
#include <cwchar>
#include <cwctype>
#include <string>

#include "log.h"
#include "shutdown.h"

namespace autoboot::serverblock {

static std::atomic<bool> g_installed{false};
static std::atomic<long> g_blocked{0};  // every refusal, self-tests included
static Mode g_mode = Mode::All;
static SRWLOCK g_installLock = SRWLOCK_INIT;

const char* ModeName(Mode mode) { return mode == Mode::FromSoftware ? "fromsoftware" : "all"; }
Mode CurrentMode() { return g_mode; }
bool Installed() { return g_installed; }

static Mode ReadMode() {
    wchar_t buf[32] = {};
    GetPrivateProfileStringW(L"serverblock", L"mode", L"all", buf, 32, SiblingPath(L"dscboot.ini").c_str());
    return _wcsicmp(buf, L"fromsoftware") == 0 ? Mode::FromSoftware : Mode::All;
}

// ---- what is refused

static bool ContainsNoCase(const char* text, const char* part) {
    size_t n = strlen(part);
    for (const char* p = text; *p; p++)
        if (_strnicmp(p, part, n) == 0) return true;
    return false;
}

static bool IsLoopbackName(const char* name) {
    return _stricmp(name, "localhost") == 0 || _stricmp(name, "localhost.") == 0 || strncmp(name, "127.", 4) == 0 ||
           strcmp(name, "::1") == 0 || _stricmp(name, "::ffff:127.0.0.1") == 0;
}

// FromSoftware's servers live under its own domains (fromsoftware-game.net for the games'
// login servers, fromsoftware.jp); every one of them has "fromsoft" in it.
static bool IsFromSoftwareName(const char* name) { return ContainsNoCase(name, "fromsoft"); }

// The lookups to refuse. A null or empty name is a local (passive) lookup, never refused.
static bool RefuseName(const char* name) {
    if (!name || !*name) return false;
    if (IsFromSoftwareName(name)) return true;
    return g_mode == Mode::All && !IsLoopbackName(name);
}

static std::string Narrow(const wchar_t* w) {
    std::string out;
    if (!w) return out;
    for (; *w && out.size() < 255; w++) out.push_back(*w < 128 ? static_cast<char>(*w) : '?');
    return out;
}

// Only "all" refuses addresses: anything but loopback (and local AF_UNIX sockets).
static bool RefuseAddress(const sockaddr* to, int len) {
    if (g_mode != Mode::All || !to || len < static_cast<int>(sizeof(sockaddr))) return false;
    if (to->sa_family == AF_INET && len >= static_cast<int>(sizeof(sockaddr_in))) {
        auto a = reinterpret_cast<const sockaddr_in*>(to)->sin_addr.S_un.S_un_b.s_b1;
        return a != 127;
    }
    if (to->sa_family == AF_INET6 && len >= static_cast<int>(sizeof(sockaddr_in6))) {
        const IN6_ADDR& a = reinterpret_cast<const sockaddr_in6*>(to)->sin6_addr;
        static const unsigned char loop[16] = {0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1};
        if (memcmp(a.u.Byte, loop, 16) == 0) return false;
        static const unsigned char mapped[12] = {0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xff, 0xff};
        if (memcmp(a.u.Byte, mapped, 12) == 0 && a.u.Byte[12] == 127) return false;
        return true;
    }
    return to->sa_family != AF_UNIX;
}

static void Describe(const sockaddr* to, char* out, size_t size) {
    out[0] = 0;
    if (to->sa_family == AF_INET) {
        auto b = reinterpret_cast<const sockaddr_in*>(to)->sin_addr.S_un.S_un_b;
        snprintf(out, size, "%u.%u.%u.%u:%u", b.s_b1, b.s_b2, b.s_b3, b.s_b4,
                 ntohs(reinterpret_cast<const sockaddr_in*>(to)->sin_port));
    } else {
        snprintf(out, size, "family %d", to->sa_family);
    }
}

// The first refusals of each kind go to the log (then every 500th), so a game retrying its
// login does not fill it.
static thread_local bool t_selfTest = false;  // the self-test's own refusals are counted, not logged
static std::atomic<long> g_logged{0};

static void Note(const char* what, const char* target) {
    long n = ++g_blocked;
    if (t_selfTest) return;
    long shown = ++g_logged;
    if (shown <= 40 || shown % 500 == 0) Log("serverblock: refused %s %s (%ld so far, self-tests included)", what, target, n);
}

// ---- Steam's own traffic
//
// Steam must stay reachable: it proves ownership, and Steam's networking (its relay pings, P2P)
// runs inside the game from Valve's DLLs (observed 2026-11-02: DSR's steamclient sent WSASendMsg
// to Valve relays 155.133.x, 162.254.x, 103.10.x, 185.25.x on ports 27015-27117). Calls made
// directly by those DLLs, loaded from the Steam folder or the game's own folder, pass the address
// checks of "all" and its non-FromSoftware lookups. FromSoftware's names are refused for every
// caller, and the game's own code still reaches nothing.
static const wchar_t* const kValveModules[] = {
    L"steamclient64.dll", L"steamclient.dll", L"steam_api64.dll", L"steamnetworkingsockets.dll",
    L"gameoverlayrenderer64.dll", L"tier0_s64.dll", L"vstdlib_s64.dll", L"steamwebrtc64.dll",
};

static std::wstring Lower(std::wstring s) {
    for (auto& c : s) c = static_cast<wchar_t>(towlower(c));
    return s;
}

static std::wstring DirOf(const std::wstring& path) {
    size_t at = path.find_last_of(L"\\/");
    return at == std::wstring::npos ? L"" : path.substr(0, at);
}

static std::wstring SteamDir() {
    wchar_t buf[MAX_PATH] = {};
    DWORD size = sizeof(buf), type = 0;
    if (RegGetValueW(HKEY_CURRENT_USER, L"Software\\Valve\\Steam", L"SteamPath", RRF_RT_REG_SZ, &type, buf, &size) != ERROR_SUCCESS)
        return L"";
    std::wstring dir = Lower(buf);
    for (auto& c : dir) if (c == L'/') c = L'\\';
    while (!dir.empty() && dir.back() == L'\\') dir.pop_back();
    return dir;
}

static bool UnderDir(const std::wstring& dirOfFile, const std::wstring& root) {
    return !root.empty() && dirOfFile.size() >= root.size() && dirOfFile.compare(0, root.size(), root) == 0 &&
           (dirOfFile.size() == root.size() || dirOfFile[root.size()] == L'\\');
}

// Whether the code at this address belongs to one of Valve's DLLs, loaded from Steam's folder or
// the game exe's folder. The answer per module is cached (a few slots; modules do not move).
static bool FromValve(void* caller) {
    HMODULE m = nullptr;
    if (!caller || !GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                                       static_cast<LPCWSTR>(caller), &m) || !m)
        return false;
    static std::atomic<HMODULE> yes[8], no[16];
    for (auto& s : yes) if (s.load() == m) return true;
    for (auto& s : no) if (s.load() == m) return false;
    wchar_t path[MAX_PATH] = {}, exe[MAX_PATH] = {};
    GetModuleFileNameW(m, path, MAX_PATH);
    GetModuleFileNameW(nullptr, exe, MAX_PATH);
    std::wstring file = Lower(path), dir = DirOf(file), name = file.substr(dir.size() + (dir.empty() ? 0 : 1));
    bool valveName = false;
    for (auto v : kValveModules) valveName = valveName || name == v;
    static const std::wstring steam = SteamDir();
    bool ok = valveName && (UnderDir(dir, steam) || dir == DirOf(Lower(exe)));
    std::atomic<HMODULE>* slots = ok ? yes : no;
    size_t count = ok ? sizeof(yes) / sizeof(yes[0]) : sizeof(no) / sizeof(no[0]);
    for (size_t i = 0; i < count; i++) {
        HMODULE empty = nullptr;
        if (slots[i].compare_exchange_strong(empty, m)) break;
    }
    if (ok) Log("serverblock: letting Steam's own traffic through from %ls", path);
    return ok;
}

static bool RefusedName(const char* api, void* caller, const char* name) {
    if (!RefuseName(name)) return false;
    if (!IsFromSoftwareName(name) && FromValve(caller)) return false;
    Note(api, name);
    return true;
}

static bool RefusedAddress(const char* api, void* caller, const sockaddr* to, int len) {
    if (!RefuseAddress(to, len)) return false;
    if (FromValve(caller)) return false;
    char text[64];
    Describe(to, text, sizeof(text));
    Note(api, text);
    return true;
}

// ---- Winsock name lookups

using getaddrinfo_t = INT(WSAAPI*)(PCSTR, PCSTR, const ADDRINFOA*, PADDRINFOA*);
using GetAddrInfoW_t = INT(WSAAPI*)(PCWSTR, PCWSTR, const ADDRINFOW*, PADDRINFOW*);
using GetAddrInfoExA_t = INT(WSAAPI*)(PCSTR, PCSTR, DWORD, LPGUID, const ADDRINFOEXA*, PADDRINFOEXA*, timeval*,
                                      LPOVERLAPPED, LPLOOKUPSERVICE_COMPLETION_ROUTINE, LPHANDLE);
using GetAddrInfoExW_t = INT(WSAAPI*)(PCWSTR, PCWSTR, DWORD, LPGUID, const ADDRINFOEXW*, PADDRINFOEXW*, timeval*,
                                      LPOVERLAPPED, LPLOOKUPSERVICE_COMPLETION_ROUTINE, LPHANDLE);
using gethostbyname_t = hostent*(WSAAPI*)(const char*);
using WSAAsyncGetHostByName_t = HANDLE(WSAAPI*)(HWND, u_int, const char*, char*, int);
using WSAConnectByNameA_t = BOOL(WSAAPI*)(SOCKET, LPCSTR, LPCSTR, LPDWORD, LPSOCKADDR, LPDWORD, LPSOCKADDR,
                                          const timeval*, LPWSAOVERLAPPED);
using WSAConnectByNameW_t = BOOL(WSAAPI*)(SOCKET, LPWSTR, LPWSTR, LPDWORD, LPSOCKADDR, LPDWORD, LPSOCKADDR,
                                          const timeval*, LPWSAOVERLAPPED);

static getaddrinfo_t o_getaddrinfo = nullptr;
static GetAddrInfoW_t o_GetAddrInfoW = nullptr;
static GetAddrInfoExA_t o_GetAddrInfoExA = nullptr;
static GetAddrInfoExW_t o_GetAddrInfoExW = nullptr;
static gethostbyname_t o_gethostbyname = nullptr;
static WSAAsyncGetHostByName_t o_WSAAsyncGetHostByName = nullptr;
static WSAConnectByNameA_t o_WSAConnectByNameA = nullptr;
static WSAConnectByNameW_t o_WSAConnectByNameW = nullptr;

static INT WSAAPI h_getaddrinfo(PCSTR node, PCSTR service, const ADDRINFOA* hints, PADDRINFOA* result) {
    if (RefusedName("getaddrinfo", __builtin_return_address(0), node)) {
        if (result) *result = nullptr;
        WSASetLastError(WSAHOST_NOT_FOUND);
        return WSAHOST_NOT_FOUND;
    }
    return o_getaddrinfo(node, service, hints, result);
}

static INT WSAAPI h_GetAddrInfoW(PCWSTR node, PCWSTR service, const ADDRINFOW* hints, PADDRINFOW* result) {
    if (node && RefusedName("GetAddrInfoW", __builtin_return_address(0), Narrow(node).c_str())) {
        if (result) *result = nullptr;
        WSASetLastError(WSAHOST_NOT_FOUND);
        return WSAHOST_NOT_FOUND;
    }
    return o_GetAddrInfoW(node, service, hints, result);
}

static INT WSAAPI h_GetAddrInfoExA(PCSTR node, PCSTR service, DWORD ns, LPGUID id, const ADDRINFOEXA* hints,
                                   PADDRINFOEXA* result, timeval* timeout, LPOVERLAPPED ov,
                                   LPLOOKUPSERVICE_COMPLETION_ROUTINE done, LPHANDLE handle) {
    if (RefusedName("GetAddrInfoExA", __builtin_return_address(0), node)) {
        if (result) *result = nullptr;
        WSASetLastError(WSAHOST_NOT_FOUND);
        return WSAHOST_NOT_FOUND;
    }
    return o_GetAddrInfoExA(node, service, ns, id, hints, result, timeout, ov, done, handle);
}

static INT WSAAPI h_GetAddrInfoExW(PCWSTR node, PCWSTR service, DWORD ns, LPGUID id, const ADDRINFOEXW* hints,
                                   PADDRINFOEXW* result, timeval* timeout, LPOVERLAPPED ov,
                                   LPLOOKUPSERVICE_COMPLETION_ROUTINE done, LPHANDLE handle) {
    if (node && RefusedName("GetAddrInfoExW", __builtin_return_address(0), Narrow(node).c_str())) {
        if (result) *result = nullptr;
        WSASetLastError(WSAHOST_NOT_FOUND);
        return WSAHOST_NOT_FOUND;
    }
    return o_GetAddrInfoExW(node, service, ns, id, hints, result, timeout, ov, done, handle);
}

static hostent* WSAAPI h_gethostbyname(const char* name) {
    if (RefusedName("gethostbyname", __builtin_return_address(0), name)) {
        WSASetLastError(WSAHOST_NOT_FOUND);
        return nullptr;
    }
    return o_gethostbyname(name);
}

static HANDLE WSAAPI h_WSAAsyncGetHostByName(HWND wnd, u_int msg, const char* name, char* buf, int len) {
    if (RefusedName("WSAAsyncGetHostByName", __builtin_return_address(0), name)) {
        WSASetLastError(WSAHOST_NOT_FOUND);
        return nullptr;
    }
    return o_WSAAsyncGetHostByName(wnd, msg, name, buf, len);
}

static BOOL WSAAPI h_WSAConnectByNameA(SOCKET s, LPCSTR name, LPCSTR svc, LPDWORD ll, LPSOCKADDR la, LPDWORD rl,
                                       LPSOCKADDR ra, const timeval* t, LPWSAOVERLAPPED ov) {
    if (RefusedName("WSAConnectByNameA", __builtin_return_address(0), name)) {
        WSASetLastError(WSAHOST_NOT_FOUND);
        return FALSE;
    }
    return o_WSAConnectByNameA(s, name, svc, ll, la, rl, ra, t, ov);
}

static BOOL WSAAPI h_WSAConnectByNameW(SOCKET s, LPWSTR name, LPWSTR svc, LPDWORD ll, LPSOCKADDR la, LPDWORD rl,
                                       LPSOCKADDR ra, const timeval* t, LPWSAOVERLAPPED ov) {
    if (name && RefusedName("WSAConnectByNameW", __builtin_return_address(0), Narrow(name).c_str())) {
        WSASetLastError(WSAHOST_NOT_FOUND);
        return FALSE;
    }
    return o_WSAConnectByNameW(s, name, svc, ll, la, rl, ra, t, ov);
}

// ---- Winsock connections and datagrams ("all" only)

using connect_t = int(WSAAPI*)(SOCKET, const sockaddr*, int);
using WSAConnect_t = int(WSAAPI*)(SOCKET, const sockaddr*, int, LPWSABUF, LPWSABUF, LPQOS, LPQOS);
using sendto_t = int(WSAAPI*)(SOCKET, const char*, int, int, const sockaddr*, int);
using WSASendTo_t = int(WSAAPI*)(SOCKET, LPWSABUF, DWORD, LPDWORD, DWORD, const sockaddr*, int, LPWSAOVERLAPPED,
                                 LPWSAOVERLAPPED_COMPLETION_ROUTINE);
using WSASendMsg_t = int(WSAAPI*)(SOCKET, LPWSAMSG, DWORD, LPDWORD, LPWSAOVERLAPPED, LPWSAOVERLAPPED_COMPLETION_ROUTINE);
using WSAIoctl_t = int(WSAAPI*)(SOCKET, DWORD, LPVOID, DWORD, LPVOID, DWORD, LPDWORD, LPWSAOVERLAPPED,
                                LPWSAOVERLAPPED_COMPLETION_ROUTINE);

static connect_t o_connect = nullptr;
static WSAConnect_t o_WSAConnect = nullptr;
static sendto_t o_sendto = nullptr;
static WSASendTo_t o_WSASendTo = nullptr;
static WSASendMsg_t o_WSASendMsg = nullptr;
static WSAIoctl_t o_WSAIoctl = nullptr;
static std::atomic<LPFN_CONNECTEX> o_ConnectEx{nullptr};

static int WSAAPI h_connect(SOCKET s, const sockaddr* to, int len) {
    if (RefusedAddress("connect", __builtin_return_address(0), to, len)) {
        WSASetLastError(WSAEACCES);
        return SOCKET_ERROR;
    }
    return o_connect(s, to, len);
}

static int WSAAPI h_WSAConnect(SOCKET s, const sockaddr* to, int len, LPWSABUF out, LPWSABUF in, LPQOS q1, LPQOS q2) {
    if (RefusedAddress("WSAConnect", __builtin_return_address(0), to, len)) {
        WSASetLastError(WSAEACCES);
        return SOCKET_ERROR;
    }
    return o_WSAConnect(s, to, len, out, in, q1, q2);
}

static int WSAAPI h_sendto(SOCKET s, const char* buf, int n, int flags, const sockaddr* to, int len) {
    if (RefusedAddress("sendto", __builtin_return_address(0), to, len)) {
        WSASetLastError(WSAEACCES);
        return SOCKET_ERROR;
    }
    return o_sendto(s, buf, n, flags, to, len);
}

static int WSAAPI h_WSASendTo(SOCKET s, LPWSABUF bufs, DWORD count, LPDWORD sent, DWORD flags, const sockaddr* to,
                              int len, LPWSAOVERLAPPED ov, LPWSAOVERLAPPED_COMPLETION_ROUTINE done) {
    if (RefusedAddress("WSASendTo", __builtin_return_address(0), to, len)) {
        WSASetLastError(WSAEACCES);
        return SOCKET_ERROR;
    }
    return o_WSASendTo(s, bufs, count, sent, flags, to, len, ov, done);
}

static int WSAAPI h_WSASendMsg(SOCKET s, LPWSAMSG msg, DWORD flags, LPDWORD sent, LPWSAOVERLAPPED ov,
                               LPWSAOVERLAPPED_COMPLETION_ROUTINE done) {
    if (msg && msg->name && RefusedAddress("WSASendMsg", __builtin_return_address(0), msg->name, msg->namelen)) {
        WSASetLastError(WSAEACCES);
        return SOCKET_ERROR;
    }
    return o_WSASendMsg(s, msg, flags, sent, ov, done);
}

static BOOL PASCAL h_ConnectEx(SOCKET s, const sockaddr* to, int len, PVOID buf, DWORD n, LPDWORD sent,
                               LPOVERLAPPED ov) {
    if (RefusedAddress("ConnectEx", __builtin_return_address(0), to, len)) {
        WSASetLastError(WSAEACCES);
        return FALSE;
    }
    LPFN_CONNECTEX real = o_ConnectEx.load();
    if (!real) {
        WSASetLastError(WSAEACCES);
        return FALSE;
    }
    return real(s, to, len, buf, n, sent, ov);
}

// ConnectEx is not an export: the game asks for it through WSAIoctl. Hand out the guarded one.
static int WSAAPI h_WSAIoctl(SOCKET s, DWORD code, LPVOID in, DWORD inLen, LPVOID out, DWORD outLen, LPDWORD got,
                             LPWSAOVERLAPPED ov, LPWSAOVERLAPPED_COMPLETION_ROUTINE done) {
    int r = o_WSAIoctl(s, code, in, inLen, out, outLen, got, ov, done);
    static const GUID connectEx = WSAID_CONNECTEX;
    if (r == 0 && code == SIO_GET_EXTENSION_FUNCTION_POINTER && in && inLen >= sizeof(GUID) &&
        memcmp(in, &connectEx, sizeof(GUID)) == 0 && out && outLen >= sizeof(LPFN_CONNECTEX)) {
        LPFN_CONNECTEX real = *static_cast<LPFN_CONNECTEX*>(out);
        if (real && real != &h_ConnectEx) o_ConnectEx = real;
        *static_cast<LPFN_CONNECTEX*>(out) = &h_ConnectEx;
    }
    return r;
}

// ---- the DNS API (dnsapi.dll), which some code uses instead of Winsock

constexpr LONG kDnsNameError = 9003;  // DNS_ERROR_RCODE_NAME_ERROR

using DnsQuery_A_t = LONG(WINAPI*)(PCSTR, WORD, DWORD, PVOID, PVOID*, PVOID*);
using DnsQuery_W_t = LONG(WINAPI*)(PCWSTR, WORD, DWORD, PVOID, PVOID*, PVOID*);
using DnsQueryEx_t = LONG(WINAPI*)(PVOID, PVOID, PVOID);
// The start of DNS_QUERY_REQUEST (windns.h, Windows 8+): Version, then QueryName.
struct DnsQueryRequestHead {
    ULONG version;
    PCWSTR queryName;
};

static DnsQuery_A_t o_DnsQuery_A = nullptr, o_DnsQuery_UTF8 = nullptr;
static DnsQuery_W_t o_DnsQuery_W = nullptr;
static DnsQueryEx_t o_DnsQueryEx = nullptr;

static LONG WINAPI h_DnsQuery_A(PCSTR name, WORD type, DWORD opt, PVOID extra, PVOID* rec, PVOID* res) {
    if (RefusedName("DnsQuery_A", __builtin_return_address(0), name)) return kDnsNameError;
    return o_DnsQuery_A(name, type, opt, extra, rec, res);
}

static LONG WINAPI h_DnsQuery_UTF8(PCSTR name, WORD type, DWORD opt, PVOID extra, PVOID* rec, PVOID* res) {
    if (RefusedName("DnsQuery_UTF8", __builtin_return_address(0), name)) return kDnsNameError;
    return o_DnsQuery_UTF8(name, type, opt, extra, rec, res);
}

static LONG WINAPI h_DnsQuery_W(PCWSTR name, WORD type, DWORD opt, PVOID extra, PVOID* rec, PVOID* res) {
    if (name && RefusedName("DnsQuery_W", __builtin_return_address(0), Narrow(name).c_str())) return kDnsNameError;
    return o_DnsQuery_W(name, type, opt, extra, rec, res);
}

static LONG WINAPI h_DnsQueryEx(PVOID request, PVOID result, PVOID cancel) {
    auto head = static_cast<const DnsQueryRequestHead*>(request);
    if (head && head->queryName && RefusedName("DnsQueryEx", __builtin_return_address(0), Narrow(head->queryName).c_str())) return kDnsNameError;
    return o_DnsQueryEx(request, result, cancel);
}

// ---- install

struct HookSpec {
    const wchar_t* module;
    const char* name;
    void* detour;
    void** original;
    bool required;  // a missing required export fails the install
};

static bool HookOne(const HookSpec& h, std::string& missing) {
    HMODULE m = GetModuleHandleW(h.module);
    void* target = m ? reinterpret_cast<void*>(GetProcAddress(m, h.name)) : nullptr;
    if (!target) {
        if (h.required) missing += std::string(" ") + h.name;
        return !h.required;
    }
    MH_STATUS st = MH_CreateHook(target, h.detour, h.original);
    if (st != MH_OK && st != MH_ERROR_ALREADY_CREATED) {
        Log("serverblock: hooking %s failed (%d)", h.name, st);
        return false;
    }
    st = MH_EnableHook(target);
    if (st != MH_OK && st != MH_ERROR_ENABLED) {
        Log("serverblock: enabling %s failed (%d)", h.name, st);
        return false;
    }
    return *h.original != nullptr;
}

template <typename T>
static void** Slot(T& p) { return reinterpret_cast<void**>(&p); }

static bool HookAll() {
    // Both are system DLLs; the games import ws2_32 themselves, so loading it early changes nothing.
    if (!LoadLibraryW(L"ws2_32.dll")) {
        Log("serverblock: ws2_32.dll did not load (%lu)", GetLastError());
        return false;
    }
    LoadLibraryW(L"dnsapi.dll");  // optional: without it nothing in the game can use the DNS API either
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
        Log("serverblock: MH_Initialize failed (%d)", st);
        return false;
    }
    const HookSpec hooks[] = {
        {L"ws2_32.dll", "getaddrinfo", reinterpret_cast<void*>(&h_getaddrinfo), Slot(o_getaddrinfo), true},
        {L"ws2_32.dll", "GetAddrInfoW", reinterpret_cast<void*>(&h_GetAddrInfoW), Slot(o_GetAddrInfoW), true},
        {L"ws2_32.dll", "GetAddrInfoExA", reinterpret_cast<void*>(&h_GetAddrInfoExA), Slot(o_GetAddrInfoExA), true},
        {L"ws2_32.dll", "GetAddrInfoExW", reinterpret_cast<void*>(&h_GetAddrInfoExW), Slot(o_GetAddrInfoExW), true},
        {L"ws2_32.dll", "gethostbyname", reinterpret_cast<void*>(&h_gethostbyname), Slot(o_gethostbyname), true},
        {L"ws2_32.dll", "WSAAsyncGetHostByName", reinterpret_cast<void*>(&h_WSAAsyncGetHostByName), Slot(o_WSAAsyncGetHostByName), true},
        {L"ws2_32.dll", "WSAConnectByNameA", reinterpret_cast<void*>(&h_WSAConnectByNameA), Slot(o_WSAConnectByNameA), true},
        {L"ws2_32.dll", "WSAConnectByNameW", reinterpret_cast<void*>(&h_WSAConnectByNameW), Slot(o_WSAConnectByNameW), true},
        {L"ws2_32.dll", "connect", reinterpret_cast<void*>(&h_connect), Slot(o_connect), true},
        {L"ws2_32.dll", "WSAConnect", reinterpret_cast<void*>(&h_WSAConnect), Slot(o_WSAConnect), true},
        {L"ws2_32.dll", "sendto", reinterpret_cast<void*>(&h_sendto), Slot(o_sendto), true},
        {L"ws2_32.dll", "WSASendTo", reinterpret_cast<void*>(&h_WSASendTo), Slot(o_WSASendTo), true},
        {L"ws2_32.dll", "WSASendMsg", reinterpret_cast<void*>(&h_WSASendMsg), Slot(o_WSASendMsg), true},
        {L"ws2_32.dll", "WSAIoctl", reinterpret_cast<void*>(&h_WSAIoctl), Slot(o_WSAIoctl), true},
        {L"dnsapi.dll", "DnsQuery_A", reinterpret_cast<void*>(&h_DnsQuery_A), Slot(o_DnsQuery_A), false},
        {L"dnsapi.dll", "DnsQuery_UTF8", reinterpret_cast<void*>(&h_DnsQuery_UTF8), Slot(o_DnsQuery_UTF8), false},
        {L"dnsapi.dll", "DnsQuery_W", reinterpret_cast<void*>(&h_DnsQuery_W), Slot(o_DnsQuery_W), false},
        {L"dnsapi.dll", "DnsQueryEx", reinterpret_cast<void*>(&h_DnsQueryEx), Slot(o_DnsQueryEx), false},
    };
    std::string missing;
    bool ok = true;
    for (const auto& h : hooks) ok = HookOne(h, missing) && ok;
    if (!missing.empty()) Log("serverblock: missing exports:%s", missing.c_str());
    return ok;
}

// Proves the block answers through the exported entry points the game itself calls. Nothing
// here reaches the network: refused lookups never resolve, and a UDP connect sends no packet.
static bool SelfTestBody(std::string& why);

static bool SelfTest(std::string& why) {
    t_selfTest = true;
    bool ok = SelfTestBody(why);
    t_selfTest = false;
    return ok;
}

static bool SelfTestBody(std::string& why) {
    HMODULE ws = GetModuleHandleW(L"ws2_32.dll");
    auto gai = ws ? reinterpret_cast<getaddrinfo_t>(GetProcAddress(ws, "getaddrinfo")) : nullptr;
    auto gaiW = ws ? reinterpret_cast<GetAddrInfoW_t>(GetProcAddress(ws, "GetAddrInfoW")) : nullptr;
    auto ghbn = ws ? reinterpret_cast<gethostbyname_t>(GetProcAddress(ws, "gethostbyname")) : nullptr;
    if (!gai || !gaiW || !ghbn) {
        why = "ws2_32 exports not found";
        return false;
    }
    long before = g_blocked;
    PADDRINFOA a = nullptr;
    if (gai("frpg-selftest.fromsoftware-game.net", "443", nullptr, &a) == 0) {
        why = "getaddrinfo resolved a FromSoftware name";
        return false;
    }
    PADDRINFOW w = nullptr;
    if (gaiW(L"frpg-selftest.fromsoftware-game.net", L"443", nullptr, &w) == 0) {
        why = "GetAddrInfoW resolved a FromSoftware name";
        return false;
    }
    if (ghbn("frpg-selftest.fromsoftware-game.net")) {
        why = "gethostbyname resolved a FromSoftware name";
        return false;
    }
    if (g_blocked - before < 3) {
        why = "the lookups failed but not through the block";
        return false;
    }
    if (g_mode != Mode::All) return true;

    // "all": a connect to a documentation address (192.0.2.1, RFC 5737) must be refused.
    WSADATA wsa;
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) {
        why = "WSAStartup failed";
        return false;
    }
    bool ok = false;
    SOCKET s = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    if (s == INVALID_SOCKET) {
        why = "no test socket";
    } else {
        sockaddr_in to = {};
        to.sin_family = AF_INET;
        to.sin_port = htons(9);
        to.sin_addr.S_un.S_un_b = {192, 0, 2, 1};
        long mid = g_blocked;
        int r = connect(s, reinterpret_cast<sockaddr*>(&to), sizeof(to));
        int err = WSAGetLastError();
        ok = r == SOCKET_ERROR && err == WSAEACCES && g_blocked > mid;
        if (!ok) why = "a connect to a public address was not refused";
        closesocket(s);
    }
    WSACleanup();
    return ok;
}

// Two failed checks in a row (4 s) close the game: something took the hooks out.
static DWORD WINAPI Watchdog(LPVOID) {
    int failed = 0;
    for (;;) {
        Sleep(2000);
        // The game is closing: its sockets go with it; the hooks stay, the checks (and their close) stop.
        if (ShuttingDown()) return 0;
        std::string why;
        if (SelfTest(why)) {
            failed = 0;
            continue;
        }
        Log("serverblock: check failed while the game ran (%s)", why.c_str());
        if (++failed >= 2) {
            Log("serverblock: closing the game: the block is no longer proven");
            TerminateProcess(GetCurrentProcess(), 0xDC5B0001);
        }
    }
}

bool Required() {
    return GetPrivateProfileIntW(L"serverblock", L"required", 1, SiblingPath(L"dscboot.ini").c_str()) != 0;
}

bool Install() {
    AcquireSRWLockExclusive(&g_installLock);
    if (g_installed) {
        ReleaseSRWLockExclusive(&g_installLock);
        return true;
    }
    g_mode = ReadMode();
    bool hooked = HookAll();
    std::string why;
    bool ok = hooked && SelfTest(why);
    if (ok) {
        g_installed = true;
        HANDLE t = CreateThread(nullptr, 0, Watchdog, nullptr, 0, nullptr);
        if (t) CloseHandle(t);
        Log("serverblock: on, mode=%s (self-test passed)", ModeName(g_mode));
    } else {
        Log("serverblock: NOT in place, mode=%s: %s", ModeName(g_mode), hooked ? why.c_str() : "hooks failed");
    }
    ReleaseSRWLockExclusive(&g_installLock);
    return ok;
}

}  // namespace autoboot::serverblock

extern "C" __declspec(dllexport) DWORD WINAPI DscServerBlock(LPVOID) {
    return autoboot::serverblock::Install() ? kServerBlockOk : 0;
}
