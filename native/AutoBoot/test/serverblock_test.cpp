// Loads dscboot.dll into this process, calls DscServerBlock as the launcher does, and checks what
// the block lets through. Usage: serverblock_test <path\to\dscboot.dll> all|fromsoftware
// It writes dscboot.ini next to the DLL (so use a copy of the DLL in its own folder). Exit 0 = pass.
//
// Build (llvm-mingw): x86_64-w64-mingw32-g++ -O2 -o serverblock_test.exe serverblock_test.cpp -lws2_32 -ldnsapi
// and the Valve stand-in next to it, under both names:
//   x86_64-w64-mingw32-g++ -O2 -shared -o steamclient64.dll serverblock_valve_stub.cpp -lws2_32 (copy as notvalve.dll)
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windns.h>
#include <windows.h>

#include <cstdio>
#include <cstring>
#include <string>

static int g_failures = 0;

static void Check(bool ok, const char* what) {
    printf("%s  %s\n", ok ? "pass" : "FAIL", what);
    if (!ok) g_failures++;
}

static bool Resolves(const char* name) {
    addrinfo* r = nullptr;
    int rc = getaddrinfo(name, "443", nullptr, &r);
    if (r) freeaddrinfo(r);
    return rc == 0;
}

static bool Connects(const char* ip, int port, bool tcp, int* error) {
    SOCKET s = socket(AF_INET, tcp ? SOCK_STREAM : SOCK_DGRAM, tcp ? IPPROTO_TCP : IPPROTO_UDP);
    sockaddr_in to = {};
    to.sin_family = AF_INET;
    to.sin_port = htons(static_cast<u_short>(port));
    inet_pton(AF_INET, ip, &to.sin_addr);
    if (tcp) {
        u_long nb = 1;  // do not wait for a real handshake
        ioctlsocket(s, FIONBIO, &nb);
    }
    int rc = connect(s, reinterpret_cast<sockaddr*>(&to), sizeof(to));
    *error = rc == SOCKET_ERROR ? WSAGetLastError() : 0;
    closesocket(s);
    return rc == 0 || *error == WSAEWOULDBLOCK;
}

int main(int argc, char** argv) {
    if (argc < 3) {
        fprintf(stderr, "usage: serverblock_test <dscboot.dll> all|fromsoftware\n");
        return 2;
    }
    std::string dll = argv[1], mode = argv[2];
    std::string ini = dll.substr(0, dll.find_last_of("\\/")) + "\\dscboot.ini";
    FILE* f = fopen(ini.c_str(), "wb");
    if (!f) return 2;
    fprintf(f, "[autoboot]\r\nenabled = 0\r\n[serverblock]\r\nmode = %s\r\nrequired = 1\r\n", mode.c_str());
    fclose(f);

    WSADATA wsa;
    WSAStartup(MAKEWORD(2, 2), &wsa);
    HMODULE m = LoadLibraryA(dll.c_str());
    Check(m != nullptr, "dscboot.dll loads");
    if (!m) return 1;
    auto block = reinterpret_cast<DWORD(WINAPI*)(LPVOID)>(GetProcAddress(m, "DscServerBlock"));
    Check(block != nullptr, "DscServerBlock is exported");
    if (!block) return 1;
    Check(block(nullptr) == 0x53420001, "DscServerBlock reports the block in place");

    Check(!Resolves("frpg2-steam64-ope-login.fromsoftware-game.net"), "a FromSoftware login name does not resolve");
    Check(!Resolves("FDP-STEAM-OPE-LOGIN.FromSoftware-Game.NET"), "... in any letter case");
    hostent* h = gethostbyname("frpg1-steam-ope-login.fromsoftware-game.net");
    Check(h == nullptr, "gethostbyname refuses it too");
    PDNS_RECORD rec = nullptr;
    DNS_STATUS ds = DnsQuery_A("www.fromsoftware.jp", DNS_TYPE_A, DNS_QUERY_STANDARD, nullptr, &rec, nullptr);
    if (rec) DnsRecordListFree(rec, DnsFreeRecordList);
    Check(ds != 0, "DnsQuery_A refuses fromsoftware.jp");
    Check(Resolves("localhost"), "localhost still resolves");

    int err = 0;
    bool loop = Connects("127.0.0.1", 9, false, &err);
    Check(loop, "a loopback connect is allowed");
    bool pub = Connects("1.1.1.1", 443, true, &err);
    if (mode == "all") {
        Check(!Resolves("example.com"), "all: any other name does not resolve");
        Check(!pub && err == WSAEACCES, "all: a TCP connect to a public address is refused");
        Check(!Connects("8.8.8.8", 53, false, &err) && err == WSAEACCES, "all: a UDP connect to a public address is refused");
        SOCKET s = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
        sockaddr_in to = {};
        to.sin_family = AF_INET;
        to.sin_port = htons(9);
        inet_pton(AF_INET, "192.0.2.7", &to.sin_addr);
        int sent = sendto(s, "x", 1, 0, reinterpret_cast<sockaddr*>(&to), sizeof(to));
        Check(sent == SOCKET_ERROR && WSAGetLastError() == WSAEACCES, "all: sendto a public address is refused");
        closesocket(s);
        // Steam's own traffic: the same connect from a DLL named like Valve's, next to this exe, passes;
        // from any other DLL it is refused. (serverblock_valve_stub.cpp, copied as both names.)
        char exeDir[MAX_PATH];
        GetModuleFileNameA(nullptr, exeDir, MAX_PATH);
        *strrchr(exeDir, '\\') = 0;
        for (const char* name : {"steamclient64.dll", "notvalve.dll"}) {
            HMODULE stub = LoadLibraryA((std::string(exeDir) + "\\" + name).c_str());
            auto tryConnect = stub ? reinterpret_cast<int (*)()>(GetProcAddress(stub, "TryConnect")) : nullptr;
            if (!tryConnect) {
                Check(false, (std::string("stub ") + name + " loads").c_str());
                continue;
            }
            int e = tryConnect();
            bool valve = strcmp(name, "steamclient64.dll") == 0;
            Check(valve ? e != WSAEACCES : e == WSAEACCES,
                  valve ? "all: Steam's own DLL still reaches its servers" : "all: any other DLL is refused");
        }
    } else {
        Check(Resolves("example.com"), "fromsoftware: other names still resolve");
        Check(pub || err != WSAEACCES, "fromsoftware: connects are not refused");
    }
    // The watchdog checks every 2 s; the process must still be alive after a few rounds.
    Sleep(5000);
    Check(true, "still running after the watchdog's checks");
    printf("%s\n", g_failures == 0 ? "ALL PASS" : "FAILURES");
    return g_failures == 0 ? 0 : 1;
}
