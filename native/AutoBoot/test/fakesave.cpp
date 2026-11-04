// Offline test for dscboot's [save] redirect (src/saveredirect.cpp), built as fakesave.exe next to dscboot.dll.
// It stands in for DSR through [selftest] fake_game = dsr, keeps a "real" save at real\DRAKS0005.sl2, loads dscboot with
// [save] redirect = redirect.sl2, then does what a game may do to its save: open and write it (W and A), probe it, list it,
// write a temp file next to it and move it over the save, delete a backup. The real save must keep its bytes and its mtime;
// the redirect file must get the data. "off": no [save] key, so the same calls must reach the real save (nothing redirected).
// Exit code 0 = every check passed.
#include <windows.h>

#include <cstdio>
#include <cstring>
#include <string>

static int g_failed = 0;
static void Check(bool ok, const char* what) {
    printf("%s %s\n", ok ? "PASS" : "FAIL", what);
    if (!ok) g_failed++;
}

static std::string Read(const std::wstring& p) {
    std::string s;
    if (FILE* f = _wfopen(p.c_str(), L"rb")) {
        char b[256];
        size_t n;
        while ((n = fread(b, 1, sizeof b, f)) > 0) s.append(b, n);
        fclose(f);
    }
    return s;
}

static FILETIME MTime(const std::wstring& p) {
    WIN32_FILE_ATTRIBUTE_DATA d{};
    // through the hooked API on purpose only for paths that are not the save; the real save is read with FindFirstFile below
    GetFileAttributesExW(p.c_str(), GetFileExInfoStandard, &d);
    return d.ftLastWriteTime;
}

static bool WriteVia(HANDLE h, const char* data) {
    if (h == INVALID_HANDLE_VALUE) return false;
    DWORD w = 0;
    BOOL ok = WriteFile(h, data, static_cast<DWORD>(strlen(data)), &w, nullptr);
    CloseHandle(h);
    return ok && w == strlen(data);
}

int main(int argc, char** argv) {
    bool off = argc > 1 && strcmp(argv[1], "off") == 0;
    wchar_t dirBuf[MAX_PATH];
    GetCurrentDirectoryW(MAX_PATH, dirBuf);
    std::wstring dir = dirBuf, realDir = dir + L"\\real", real = realDir + L"\\DRAKS0005.sl2", redirect = dir + L"\\redirect.sl2";
    // "verify": a child without dscboot reads the real files (in the test process every read of them is redirected too)
    if (argc > 1 && strcmp(argv[1], "verify") == 0)
        return Read(real) == "REAL SAVE" && Read(realDir + L"\\DRAKS0005.sl2.bak") == "REAL BACKUP" ? 0 : 1;
    CreateDirectoryW(realDir.c_str(), nullptr);
    DeleteFileW(redirect.c_str());
    DeleteFileW((redirect + L".tmp").c_str());
    { FILE* f = _wfopen(real.c_str(), L"wb"); fputs("REAL SAVE", f); fclose(f); }
    { FILE* f = _wfopen((realDir + L"\\DRAKS0005.sl2.bak").c_str(), L"wb"); fputs("REAL BACKUP", f); fclose(f); }
    Sleep(50);
    FILETIME realTime = MTime(real);   // before the DLL: not hooked yet
    std::string realBytes = Read(real);

    FILE* ini = fopen("dscboot.ini", "wb");
    fprintf(ini, "[selftest]\nfake_game=dsr\n[autoboot]\nenabled=0\n");
    if (!off) fprintf(ini, "[save]\nredirect=%ls\n", redirect.c_str());
    fclose(ini);
    if (!LoadLibraryW(L"dscboot.dll")) { printf("FAKE LoadLibrary failed %lu\n", GetLastError()); return 2; }
    Sleep(3000);  // dscboot's Run thread installs the hooks

    // the game's calls
    bool w1 = WriteVia(CreateFileW(real.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr), "KIT W");
    std::string realA(real.begin(), real.end());
    HANDLE ha = CreateFileA(realA.c_str(), FILE_APPEND_DATA, 0, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    bool w2 = WriteVia(ha, "+A");
    DWORD attrs = GetFileAttributesW(real.c_str());
    WIN32_FIND_DATAW fd{};
    HANDLE ff = FindFirstFileW(real.c_str(), &fd);
    LARGE_INTEGER found{};
    if (ff != INVALID_HANDLE_VALUE) { found.LowPart = fd.nFileSizeLow; found.HighPart = fd.nFileSizeHigh; FindClose(ff); }
    bool w3 = WriteVia(CreateFileW((real + L".tmp").c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr), "KIT TMP");
    BOOL mv = MoveFileExW((real + L".tmp").c_str(), real.c_str(), MOVEFILE_REPLACE_EXISTING);
    BOOL del = DeleteFileW((real + L".bak").c_str());

    if (off) {
        Check(w1 && w2 && w3 && mv, "off: the save calls succeed");
        Check(Read(real) == "KIT TMP", "off: they reach the real save (no [save] key, nothing redirected)");
        Check(GetFileAttributesW(redirect.c_str()) == INVALID_FILE_ATTRIBUTES, "off: no redirect file appears");
    } else {
        Check(w1 && w2, "CreateFileW / CreateFileA on the save succeed");
        Check(attrs != INVALID_FILE_ATTRIBUTES && found.QuadPart == 7, "GetFileAttributesW / FindFirstFileW see the redirect file (7 bytes \"KIT W+A\")");
        Check(w3 && mv, "a temp file next to the save is written and moved over it");
        Check(Read(redirect) == "KIT TMP", "the redirect file holds what the game wrote last");
        Check(!del, "deleting the save's .bak goes to the redirect's .bak (there is none)");
        // bytes of the real save and its .bak, read by a child process that does not load dscboot
        wchar_t exe[MAX_PATH];
        GetModuleFileNameW(nullptr, exe, MAX_PATH);
        std::wstring cmd = L"\"" + std::wstring(exe) + L"\" verify";
        STARTUPINFOW si{sizeof si};
        PROCESS_INFORMATION pi{};
        DWORD code = 99;
        if (CreateProcessW(nullptr, cmd.data(), nullptr, nullptr, FALSE, 0, nullptr, dir.c_str(), &si, &pi)) {
            WaitForSingleObject(pi.hProcess, 10000);
            GetExitCodeProcess(pi.hProcess, &code);
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
        }
        Check(code == 0, "the real save and its .bak keep their bytes (read by a child without dscboot)");
        (void)realBytes;
    }
    // the real save's mtime, read without the hooked path (FindFirstFile on the folder pattern)
    WIN32_FIND_DATAW rd{};
    HANDLE rf = FindFirstFileW((realDir + L"\\DRAKS*").c_str(), &rd);
    bool same = false;
    if (rf != INVALID_HANDLE_VALUE) {
        do {
            if (_wcsicmp(rd.cFileName, L"DRAKS0005.sl2") == 0) same = CompareFileTime(&rd.ftLastWriteTime, &realTime) == 0;
        } while (FindNextFileW(rf, &rd));
        FindClose(rf);
    }
    if (!off) Check(same, "the real save keeps its mtime");
    printf("FAKE done, %d failed\n", g_failed);
    return g_failed == 0 ? 0 : 1;
}
