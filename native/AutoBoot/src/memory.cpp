#include "memory.h"

#include <tlhelp32.h>
#include <cstdlib>
#include <cstring>

namespace autoboot {

std::vector<PatternByte> ParsePattern(const char* text) {
    std::vector<PatternByte> out;
    const char* p = text;
    while (*p) {
        while (*p == ' ') p++;
        if (!*p) break;
        if (*p == '?') {
            out.push_back({0, true});
            while (*p == '?') p++;
            continue;
        }
        char hex[3] = {p[0], p[1], 0};
        out.push_back({static_cast<uint8_t>(strtoul(hex, nullptr, 16)), false});
        p += 2;
    }
    return out;
}

ModuleImage MainModule() {
    ModuleImage image;
    auto base = reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr));
    auto dos = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
    auto nt = reinterpret_cast<IMAGE_NT_HEADERS*>(base + dos->e_lfanew);
    image.base = base;
    image.size = nt->OptionalHeader.SizeOfImage;
    return image;
}

static bool Readable(DWORD protect) {
    if (protect & (PAGE_GUARD | PAGE_NOACCESS)) return false;
    return protect & (PAGE_READONLY | PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READ |
                      PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY);
}

std::vector<uint8_t*> FindAll(const ModuleImage& image, const std::vector<PatternByte>& pattern, size_t maxMatches) {
    std::vector<uint8_t*> matches;
    if (pattern.empty()) return matches;
    uint8_t* cursor = image.base;
    uint8_t* end = image.base + image.size;
    while (cursor < end && matches.size() < maxMatches) {
        MEMORY_BASIC_INFORMATION mbi{};
        if (!VirtualQuery(cursor, &mbi, sizeof(mbi))) break;
        auto regionStart = static_cast<uint8_t*>(mbi.BaseAddress);
        auto regionEnd = regionStart + mbi.RegionSize;
        if (regionEnd > end) regionEnd = end;
        if (mbi.State == MEM_COMMIT && Readable(mbi.Protect) && regionEnd - regionStart >= (ptrdiff_t)pattern.size()) {
            for (uint8_t* p = regionStart; p + pattern.size() <= regionEnd && matches.size() < maxMatches; p++) {
                size_t i = 0;
                for (; i < pattern.size(); i++) {
                    if (!pattern[i].wildcard && p[i] != pattern[i].value) break;
                }
                if (i == pattern.size()) matches.push_back(p);
            }
        }
        cursor = regionEnd;
    }
    return matches;
}

uint8_t* ResolveRelative(uint8_t* match, int relOffset, int instrLength) {
    int32_t rel = 0;
    if (!SafeRead(match + relOffset, &rel, sizeof(rel))) return nullptr;
    return match + instrLength + rel;
}

bool SafeRead(const void* address, void* out, size_t size) {
    SIZE_T read = 0;
    return ReadProcessMemory(GetCurrentProcess(), address, out, size, &read) && read == size;
}

bool ReadPtr(uintptr_t address, uintptr_t& out) {
    return address && SafeRead(reinterpret_cast<void*>(address), &out, sizeof(out));
}

bool ReadI32(uintptr_t address, int32_t& out) {
    return address && SafeRead(reinterpret_cast<void*>(address), &out, sizeof(out));
}

bool FollowChain(uintptr_t base, const std::vector<intptr_t>& offsets, uintptr_t& out) {
    uintptr_t current = base;
    for (auto offset : offsets) {
        uintptr_t next = 0;
        if (!ReadPtr(current, next) || next == 0) return false;
        current = next + offset;
    }
    out = current;
    return true;
}

static std::vector<HANDLE> SuspendOtherThreads() {
    std::vector<HANDLE> suspended;
    DWORD self = GetCurrentThreadId();
    DWORD pid = GetCurrentProcessId();
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    if (snap == INVALID_HANDLE_VALUE) return suspended;
    THREADENTRY32 te{};
    te.dwSize = sizeof(te);
    for (BOOL ok = Thread32First(snap, &te); ok; ok = Thread32Next(snap, &te)) {
        if (te.th32OwnerProcessID != pid || te.th32ThreadID == self) continue;
        HANDLE h = OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT, FALSE, te.th32ThreadID);
        if (!h) continue;
        if (SuspendThread(h) == (DWORD)-1) {
            CloseHandle(h);
            continue;
        }
        suspended.push_back(h);
    }
    CloseHandle(snap);
    return suspended;
}

static void ResumeThreads(std::vector<HANDLE>& threads) {
    for (HANDLE h : threads) {
        ResumeThread(h);
        CloseHandle(h);
    }
    threads.clear();
}

bool PatchCode(uint8_t* address, const uint8_t* bytes, size_t size, std::string& error) {
    auto threads = SuspendOtherThreads();
    for (HANDLE h : threads) {
        CONTEXT ctx{};
        ctx.ContextFlags = CONTEXT_CONTROL;
        if (GetThreadContext(h, &ctx)) {
            auto ip = reinterpret_cast<uint8_t*>(ctx.Rip);
            if (ip >= address && ip < address + size) {
                ResumeThreads(threads);
                error = "a game thread is executing the patch site";
                return false;
            }
        }
    }
    DWORD old = 0;
    if (!VirtualProtect(address, size, PAGE_EXECUTE_READWRITE, &old)) {
        ResumeThreads(threads);
        error = "VirtualProtect failed";
        return false;
    }
    memcpy(address, bytes, size);
    VirtualProtect(address, size, old, &old);
    FlushInstructionCache(GetCurrentProcess(), address, size);
    ResumeThreads(threads);
    return true;
}

}  // namespace autoboot
