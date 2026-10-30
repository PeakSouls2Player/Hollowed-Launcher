// seh_compat.h: MSVC __try / __except (EXCEPTION_EXECUTE_HANDLER) for MinGW clang, which accepts
// the keywords but drops the handler. Force-included (-include) when building the vendored
// zofrea1 FPS unlocks. A guarded block arms a per-thread jump point; a fault inside it is caught
// by a first vectored handler, which jumps back and runs the __except block instead.
// Limits: only EXCEPTION_EXECUTE_HANDLER filters; locals changed inside the block are not read
// after a fault (the vendored sites only return or skip); nothing with a destructor is skipped.
#pragma once
#ifdef __cplusplus
#include <windows.h>

namespace seh_compat {
struct Scope {
    void* buf[5];
    Scope* prev;
    Scope();
    ~Scope();
};
}  // namespace seh_compat

#define __try if (::seh_compat::Scope seh_scope_; __builtin_setjmp(seh_scope_.buf) == 0)
#define __except(filter) else
#endif
