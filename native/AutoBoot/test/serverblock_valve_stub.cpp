// A stand-in for one of Valve's DLLs: serverblock_test loads it as steamclient64.dll (Steam's own
// traffic passes) and as notvalve.dll (refused like the game's own code).
#include <winsock2.h>
#include <windows.h>
extern "C" __declspec(dllexport) int TryConnect() {
    SOCKET s = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    sockaddr_in to = {};
    to.sin_family = AF_INET;
    to.sin_port = htons(9);
    to.sin_addr.S_un.S_un_b = {192, 0, 2, 5};
    int rc = connect(s, reinterpret_cast<sockaddr*>(&to), sizeof(to));
    int err = rc == SOCKET_ERROR ? WSAGetLastError() : 0;
    closesocket(s);
    return err;
}
