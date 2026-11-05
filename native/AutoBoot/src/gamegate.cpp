#include "gamegate.h"
#include "input.h"
#include "realinput.h"

#include <windows.h>
#include <MinHook.h>
#include <atomic>
#include <cstring>
#include <mutex>

namespace autoboot {
namespace gamegate {

static std::atomic<bool> g_closed{false};
static std::atomic<long> g_frozenX{0}, g_frozenY{0};  // where the game thinks the cursor is
static bool g_installed = false;
static uintptr_t g_selfStart = 0, g_selfEnd = 0;

// True when the caller is dscboot.dll itself (the overlay polls keys and the cursor too).
static bool FromSelf(void* returnAddress) {
    auto a = reinterpret_cast<uintptr_t>(returnAddress);
    return a >= g_selfStart && a < g_selfEnd;
}

// ---- DirectInput 8: IDirectInputDevice8::GetDeviceState (vtable 9) and GetDeviceData (10).

using GetDeviceStateFn = HRESULT(STDMETHODCALLTYPE*)(void*, DWORD, void*);
using GetDeviceDataFn = HRESULT(STDMETHODCALLTYPE*)(void*, DWORD, void*, DWORD*, DWORD);
static GetDeviceStateFn g_getStateA = nullptr, g_getStateW = nullptr;
static GetDeviceDataFn g_getDataA = nullptr, g_getDataW = nullptr;

// The boot (dllmain.cpp, SetBootKeys): the game's keyboard reads succeed and see the boot's key whatever has the
// foreground. DS2 sets its keyboard to DISCL_FOREGROUND and drops the device on any read error (0x140F06DD0), so
// without the foreground it never sees a key.
static std::atomic<bool> g_bootKeys{false};
static std::atomic<BYTE> g_bootDik{0};
static std::atomic<unsigned long> g_bootReads{0}, g_bootFailed{0}, g_bootKeyed{0};
using AcquireFn = HRESULT(STDMETHODCALLTYPE*)(void*);
static AcquireFn g_acquireA = nullptr, g_acquireW = nullptr;

// A joystick's state (DIJOYSTATE, 80 bytes, or DIJOYSTATE2, 272): six axes and two sliders (32 bytes), four POV hats
// (16), then the buttons. DSR imports DINPUT8 beside XINPUT1_3 and its in-world START did not come through XInput pad 0
// on 2026-11-05, so a joystick read counts and carries the fake pad presses (input.h) too, in the button order an
// XInput pad has under DirectInput.
static bool IsJoystickState(DWORD size) { return size == 80 || size == 272; }
static constexpr DWORD kJoyPovs = 32, kJoyButtons = 48;
static std::atomic<unsigned long> g_joyReads{0}, g_joyFaked{0};

static void FakeJoystick(BYTE* data) {
    WORD fake = xinput::FakeButtons();
    if (!fake) return;
    static const struct { WORD bit; BYTE button; } map[] = {
        {0x1000, 0}, {0x2000, 1}, {0x4000, 2}, {0x8000, 3}, {0x0100, 4},
        {0x0200, 5}, {0x0020, 6}, {0x0010, 7}, {0x0040, 8}, {0x0080, 9},
    };
    for (auto& m : map)
        if (fake & m.bit) data[kJoyButtons + m.button] = 0x80;
    g_joyFaked++;
}

static HRESULT FilterState(GetDeviceStateFn original, void* self, DWORD size, void* data) {
    HRESULT hr = original(self, size, data);
    if (g_closed && SUCCEEDED(hr) && data) {
        memset(data, 0, size);  // nothing held, no mouse motion
        // A hat at 0 is held up; centred is 0xFFFFFFFF.
        if (IsJoystickState(size)) memset(static_cast<BYTE*>(data) + kJoyPovs, 0xFF, 16);
    }
    if (IsJoystickState(size) && data) {
        g_joyReads++;
        if (!g_closed && SUCCEEDED(hr) && !xinput::GameBlocked()) FakeJoystick(static_cast<BYTE*>(data));
    }
    if (g_bootKeys && !g_closed && size == 256 && data) {  // a keyboard's 256 key bytes
        g_bootReads++;
        if (FAILED(hr)) {
            g_bootFailed++;
            memset(data, 0, size);
            hr = S_OK;  // DI_OK
        }
        if (BYTE dik = g_bootDik.load()) {
            static_cast<BYTE*>(data)[dik] = 0x80;
            g_bootKeyed++;
        }
    }
    return hr;
}

// Buffered reads (GetDeviceData), counted: calls and the events they returned. A game that takes its keys as buffered
// events never sees a key held only in GetDeviceState's 256 bytes (the boot key path above). DSR 2026-11-05: Esc held
// in 10 of its state reads a press and no start menu, while scan-code keybd_event keys (real events) drove every menu.
static std::atomic<unsigned long> g_dataCalls{0}, g_dataEvents{0};

static HRESULT FilterData(GetDeviceDataFn original, void* self, DWORD itemSize, void* items, DWORD* count, DWORD flags) {
    HRESULT hr = original(self, itemSize, items, count, flags);  // still drains the buffer
    g_dataCalls++;
    if (SUCCEEDED(hr) && count && items) g_dataEvents += *count;
    if (g_closed && SUCCEEDED(hr) && count) *count = 0;
    return hr;
}

static HRESULT STDMETHODCALLTYPE GetStateA(void* s, DWORD n, void* d) { return FilterState(g_getStateA, s, n, d); }
static HRESULT STDMETHODCALLTYPE GetStateW(void* s, DWORD n, void* d) { return FilterState(g_getStateW, s, n, d); }
static HRESULT STDMETHODCALLTYPE GetDataA(void* s, DWORD n, void* i, DWORD* c, DWORD f) { return FilterData(g_getDataA, s, n, i, c, f); }
static HRESULT STDMETHODCALLTYPE GetDataW(void* s, DWORD n, void* i, DWORD* c, DWORD f) { return FilterData(g_getDataW, s, n, i, c, f); }

// Without the foreground a DISCL_FOREGROUND device cannot be acquired; during the boot the game is told it was (its
// reads then succeed through FilterState).
static HRESULT FilterAcquire(AcquireFn original, void* self) {
    HRESULT hr = original(self);
    return g_bootKeys && FAILED(hr) ? S_OK : hr;
}
static HRESULT STDMETHODCALLTYPE AcquireA(void* s) { return FilterAcquire(g_acquireA, s); }
static HRESULT STDMETHODCALLTYPE AcquireW(void* s) { return FilterAcquire(g_acquireW, s); }

// ---- user32: the game must not re-centre or clip the cursor, nor see keys it polls itself.

using SetCursorPosFn = BOOL(WINAPI*)(int, int);
using ClipCursorFn = BOOL(WINAPI*)(const RECT*);
using KeyStateFn = SHORT(WINAPI*)(int);
static SetCursorPosFn g_setCursorPos = nullptr;
static ClipCursorFn g_clipCursor = nullptr;
static KeyStateFn g_getAsyncKeyState = nullptr, g_getKeyState = nullptr;

using GetCursorPosFn = BOOL(WINAPI*)(POINT*);
static GetCursorPosFn g_getCursorPos = nullptr;

static BOOL WINAPI SetCursorPosHook(int x, int y) {
    // realinput's GetLastInputInfo cross-check: the game moving its own cursor is input the low-level hook does not hear.
    if (!FromSelf(__builtin_return_address(0))) realinput::OnGameCursor();
    if (g_closed && !FromSelf(__builtin_return_address(0))) return TRUE;
    if (g_closed) g_frozenX = x, g_frozenY = y;  // the overlay placed it; the game sees it stay there
    return g_setCursorPos(x, y);
}

// A game that turns the camera from cursor deltas sees a cursor that never moves.
static BOOL WINAPI GetCursorPosHook(POINT* p) {
    if (g_closed && p && !FromSelf(__builtin_return_address(0))) {
        p->x = g_frozenX;
        p->y = g_frozenY;
        return TRUE;
    }
    return g_getCursorPos(p);
}

// ---- Raw input (WM_INPUT and buffered reads): DS3 turns the camera from raw mouse motion.

using GetRawInputDataFn = UINT(WINAPI*)(HRAWINPUT, UINT, void*, UINT*, UINT);
using GetRawInputBufferFn = UINT(WINAPI*)(RAWINPUT*, UINT*, UINT);
static GetRawInputDataFn g_getRawInputData = nullptr;
static GetRawInputBufferFn g_getRawInputBuffer = nullptr;

static void Neutralise(RAWINPUT* ri) {
    if (ri->header.dwType == RIM_TYPEMOUSE) {
        ri->data.mouse.lLastX = 0;
        ri->data.mouse.lLastY = 0;
        ri->data.mouse.usButtonFlags = 0;
        ri->data.mouse.usButtonData = 0;
        ri->data.mouse.ulRawButtons = 0;
        ri->data.mouse.usFlags = MOUSE_MOVE_RELATIVE;
    } else if (ri->header.dwType == RIM_TYPEKEYBOARD) {
        ri->data.keyboard.VKey = 0xFF;  // "no key"; games skip it
        ri->data.keyboard.MakeCode = 0;
        ri->data.keyboard.Message = WM_NULL;
    }
}

static UINT WINAPI GetRawInputDataHook(HRAWINPUT h, UINT command, void* data, UINT* size, UINT headerSize) {
    UINT r = g_getRawInputData(h, command, data, size, headerSize);
    if (g_closed && command == RID_INPUT && data && r != UINT(-1) && r >= sizeof(RAWINPUTHEADER) &&
        !FromSelf(__builtin_return_address(0)))
        Neutralise(static_cast<RAWINPUT*>(data));
    return r;
}

static UINT WINAPI GetRawInputBufferHook(RAWINPUT* data, UINT* size, UINT headerSize) {
    UINT r = g_getRawInputBuffer(data, size, headerSize);  // still drains the queue
    if (g_closed && data && r != UINT(-1) && !FromSelf(__builtin_return_address(0))) return 0;
    return r;
}

static BOOL WINAPI ClipCursorHook(const RECT* rect) {
    if (g_closed && !FromSelf(__builtin_return_address(0))) return g_clipCursor(nullptr);
    return g_clipCursor(rect);
}

static SHORT WINAPI GetAsyncKeyStateHook(int key) {
    if (g_closed && !FromSelf(__builtin_return_address(0))) return 0;
    return g_getAsyncKeyState(key);
}

static SHORT WINAPI GetKeyStateHook(int key) {
    if (g_closed && !FromSelf(__builtin_return_address(0))) return 0;
    return g_getKeyState(key);
}

static bool Hook(void* target, void* detour, void** original, const char* name, std::string& log) {
    if (!target) return false;
    bool ok = MH_CreateHook(target, detour, original) == MH_OK && MH_EnableHook(target) == MH_OK;
    log += std::string(ok ? "hooked " : "failed ") + name + "; ";
    return ok;
}

// Device vtables come from a keyboard device made on our own DirectInput object; the functions
// are shared by every device of that interface (keyboard and mouse alike).
static void HookDirectInput(std::string& log) {
    HMODULE dinput = LoadLibraryW(L"dinput8.dll");
    using CreateFn = HRESULT(WINAPI*)(HINSTANCE, DWORD, REFIID, void**, void*);
    auto create = dinput ? reinterpret_cast<CreateFn>(GetProcAddress(dinput, "DirectInput8Create")) : nullptr;
    if (!create) {
        log += "no DirectInput8Create; ";
        return;
    }
    static const GUID kSysKeyboard = {0x6F1D2B61, 0xD5A0, 0x11CF, {0xBF, 0xC7, 0x44, 0x45, 0x53, 0x54, 0x00, 0x00}};
    static const GUID kDirectInput8A = {0xBF798030, 0x483A, 0x4DA2, {0xAA, 0x99, 0x5D, 0x64, 0xED, 0x36, 0x97, 0x00}};
    static const GUID kDirectInput8W = {0xBF798031, 0x483A, 0x4DA2, {0xAA, 0x99, 0x5D, 0x64, 0xED, 0x36, 0x97, 0x00}};
    // IDirectInput8::CreateDevice is vtable slot 3; Release is 2.
    using CreateDeviceFn = HRESULT(STDMETHODCALLTYPE*)(void*, REFGUID, void**, void*);
    using ReleaseFn = ULONG(STDMETHODCALLTYPE*)(void*);
    struct Variant {
        const GUID* iid;
        void* stateDetour; void** stateOrig;
        void* dataDetour; void** dataOrig;
        void* acquireDetour; void** acquireOrig;
        const char* name;
    };
    Variant variants[] = {
        {&kDirectInput8W, (void*)GetStateW, (void**)&g_getStateW, (void*)GetDataW, (void**)&g_getDataW, (void*)AcquireW, (void**)&g_acquireW, "W"},
        {&kDirectInput8A, (void*)GetStateA, (void**)&g_getStateA, (void*)GetDataA, (void**)&g_getDataA, (void*)AcquireA, (void**)&g_acquireA, "A"},
    };
    void* hooked[6] = {};
    int n = 0;
    for (auto& v : variants) {
        void* di = nullptr;
        if (FAILED(create(GetModuleHandleW(nullptr), 0x0800, *v.iid, &di, nullptr)) || !di) continue;
        void** diVtbl = *reinterpret_cast<void***>(di);
        void* device = nullptr;
        if (SUCCEEDED(reinterpret_cast<CreateDeviceFn>(diVtbl[3])(di, kSysKeyboard, &device, nullptr)) && device) {
            void** vtbl = *reinterpret_cast<void***>(device);
            void* state = vtbl[9];
            void* data = vtbl[10];
            bool seen = false;
            for (int i = 0; i < n; i++) seen = seen || hooked[i] == state;  // A and W may share code
            if (!seen) {
                std::string name = std::string("dinput8 GetDeviceState") + v.name;
                if (Hook(state, v.stateDetour, v.stateOrig, name.c_str(), log)) hooked[n++] = state;
                name = std::string("dinput8 GetDeviceData") + v.name;
                if (Hook(data, v.dataDetour, v.dataOrig, name.c_str(), log)) hooked[n++] = data;
                name = std::string("dinput8 Acquire") + v.name;  // IDirectInputDevice8::Acquire, slot 7
                if (Hook(vtbl[7], v.acquireDetour, v.acquireOrig, name.c_str(), log)) hooked[n++] = vtbl[7];
            }
            reinterpret_cast<ReleaseFn>((*reinterpret_cast<void***>(device))[2])(device);
        }
        reinterpret_cast<ReleaseFn>(diVtbl[2])(di);
    }
}

bool Install(std::string& log) {
    static std::mutex once;  // the overlay and the boot may both install
    std::lock_guard<std::mutex> lock(once);
    if (g_installed) return true;
    MH_STATUS st = MH_Initialize();
    if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
        log += "MH_Initialize failed";
        return false;
    }
    HMODULE self = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                       reinterpret_cast<LPCWSTR>(&Install), &self);
    auto* dos = reinterpret_cast<IMAGE_DOS_HEADER*>(self);
    auto* nt = reinterpret_cast<IMAGE_NT_HEADERS*>(reinterpret_cast<uint8_t*>(self) + dos->e_lfanew);
    g_selfStart = reinterpret_cast<uintptr_t>(self);
    g_selfEnd = g_selfStart + nt->OptionalHeader.SizeOfImage;

    HookDirectInput(log);
    HMODULE user32 = GetModuleHandleW(L"user32.dll");
    Hook((void*)GetProcAddress(user32, "SetCursorPos"), (void*)SetCursorPosHook, (void**)&g_setCursorPos, "SetCursorPos", log);
    Hook((void*)GetProcAddress(user32, "ClipCursor"), (void*)ClipCursorHook, (void**)&g_clipCursor, "ClipCursor", log);
    Hook((void*)GetProcAddress(user32, "GetAsyncKeyState"), (void*)GetAsyncKeyStateHook, (void**)&g_getAsyncKeyState, "GetAsyncKeyState", log);
    Hook((void*)GetProcAddress(user32, "GetKeyState"), (void*)GetKeyStateHook, (void**)&g_getKeyState, "GetKeyState", log);
    Hook((void*)GetProcAddress(user32, "GetCursorPos"), (void*)GetCursorPosHook, (void**)&g_getCursorPos, "GetCursorPos", log);
    Hook((void*)GetProcAddress(user32, "GetRawInputData"), (void*)GetRawInputDataHook, (void**)&g_getRawInputData, "GetRawInputData", log);
    Hook((void*)GetProcAddress(user32, "GetRawInputBuffer"), (void*)GetRawInputBufferHook, (void**)&g_getRawInputBuffer, "GetRawInputBuffer", log);
    g_installed = true;
    return true;
}

void SetClosed(bool closed) {
    if (closed && !g_closed) {
        POINT p{};
        if (g_getCursorPos ? g_getCursorPos(&p) : GetCursorPos(&p)) g_frozenX = p.x, g_frozenY = p.y;
    }
    g_closed = closed;
    if (closed && g_clipCursor) g_clipCursor(nullptr);  // free the cursor at once
}

bool Closed() { return g_closed.load(); }

void SetBootKeys(bool on) { g_bootKeys = on; if (!on) g_bootDik = 0; }

void SetBootKey(WORD vk) {
    BYTE dik = 0;
    if (vk) {
        // DirectInput key codes are scan codes; the extended keys (arrows) carry 0x80.
        dik = static_cast<BYTE>(MapVirtualKeyW(vk, MAPVK_VK_TO_VSC));
        if (vk == VK_UP || vk == VK_DOWN || vk == VK_LEFT || vk == VK_RIGHT) dik |= 0x80;
    }
    g_bootDik = dik;
}

void BootStats(unsigned long& reads, unsigned long& failed, unsigned long& keyed) {
    reads = g_bootReads.load();
    failed = g_bootFailed.load();
    keyed = g_bootKeyed.load();
}

void JoystickStats(unsigned long& reads, unsigned long& faked) {
    reads = g_joyReads.load();
    faked = g_joyFaked.load();
}

void BufferedStats(unsigned long& calls, unsigned long& events) {
    calls = g_dataCalls.load();
    events = g_dataEvents.load();
}

}  // namespace gamegate
}  // namespace autoboot
