// Checks launcher_entry.cpp's counter thunk (and the object classes' ring thunk in front of it) on its own: a call through it counts, records the object (rcx), and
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

    // The object classes' ring thunk in front of a counter thunk: each call lands in the ring, in order, and still
    // counts and reaches the original intact.
    std::atomic<uint64_t> counter2{0}, next{0};
    std::atomic<uintptr_t> self2{0};
    std::atomic<uintptr_t> ring[autoboot::entry::kRing];
    for (auto& r : ring) r = 0;
    void* inner = autoboot::entry::MakeThunk(&counter2, &self2, reinterpret_cast<uintptr_t>(&Method));
    void* outer = inner ? autoboot::entry::MakeRingThunk(&next, ring, inner) : nullptr;
    if (!outer) { printf("FAIL: no ring thunk\n"); return 1; }
    Obj a{1}, b{2};
    Fn ringCall = reinterpret_cast<Fn>(outer);
    long long r3 = ringCall(&a, 1, 2, 3, 4, 5);
    long long r4 = ringCall(&b, 6, 7, 8, 9, 1);
    long long r5 = ringCall(&a, 2, 2, 2, 2, 2);
    bool ringOk = r3 == Method(&a, 1, 2, 3, 4, 5) && r4 == Method(&b, 6, 7, 8, 9, 1) && r5 == Method(&a, 2, 2, 2, 2, 2) &&
                  counter2 == 3 && next == 3 && ring[0] == reinterpret_cast<uintptr_t>(&a) &&
                  ring[1] == reinterpret_cast<uintptr_t>(&b) && ring[2] == reinterpret_cast<uintptr_t>(&a) &&
                  self2 == reinterpret_cast<uintptr_t>(&a);
    printf("%s: ring thunk results %lld %lld %lld, calls %llu, ring next %llu\n", ringOk ? "PASS" : "FAIL", r3, r4, r5,
           (unsigned long long)counter2.load(), (unsigned long long)next.load());
    return ok && ringOk ? 0 : 1;
}
