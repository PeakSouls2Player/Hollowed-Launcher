// Checks launcher_entry.cpp's counter thunk on its own: a call through it counts, records the object (rcx), and
// reaches the original with every argument and the return value intact. Build:
//   x86_64-w64-mingw32-g++ -std=c++17 -O1 -static -I../src -o thunk_test.exe launcher_entry_thunk_test.cpp
#include <cstdio>

#include "../src/launcher_entry.cpp"

// The pieces launcher_entry.cpp links against, as stubs (only MakeThunk is under test).
namespace autoboot {
void Log(const char*, ...) {}
std::wstring SiblingPath(const wchar_t* name) { return name; }
ModuleImage MainModule() { return {}; }
bool SafeRead(const void* a, void* out, size_t n) { memcpy(out, a, n); return true; }
bool ReadPtr(uintptr_t a, uintptr_t& out) { out = *reinterpret_cast<uintptr_t*>(a); return true; }
namespace xinput {
WORD ParseButton(const std::string&) { return 0; }
Pad LastRealPad() { return {}; }
WORD FakeButtons() { return 0; }
}  // namespace xinput
namespace keyboard { bool GameHasFocus() { return false; } }
}  // namespace autoboot

struct Obj { int base; };

// A method-shaped function: the object in rcx, then three more arguments, one on the stack.
static long long Method(Obj* self, long long a, long long b, long long c, long long d, long long e) {
    return self->base + a * 10 + b * 100 + c * 1000 + d * 10000 + e * 100000;
}

int main() {
    using Fn = long long (*)(Obj*, long long, long long, long long, long long, long long);
    std::atomic<uint64_t> counter{0};
    std::atomic<uintptr_t> self{0};
    void* thunk = autoboot::entry::MakeThunk(&counter, &self, reinterpret_cast<uintptr_t>(&Method));
    if (!thunk) { printf("FAIL: no thunk\n"); return 1; }
    Obj o{7};
    Fn call = reinterpret_cast<Fn>(thunk);
    long long r1 = call(&o, 1, 2, 3, 4, 5);
    long long r2 = call(&o, 9, 8, 7, 6, 5);
    bool ok = r1 == Method(&o, 1, 2, 3, 4, 5) && r2 == Method(&o, 9, 8, 7, 6, 5) && counter == 2 &&
              self == reinterpret_cast<uintptr_t>(&o);
    printf("%s: results %lld %lld, calls %llu, this %s\n", ok ? "PASS" : "FAIL", r1, r2,
           (unsigned long long)counter.load(), self == reinterpret_cast<uintptr_t>(&o) ? "recorded" : "wrong");
    return ok ? 0 : 1;
}
