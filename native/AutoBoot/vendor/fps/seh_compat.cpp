// See seh_compat.h.
#include "seh_compat.h"

namespace seh_compat {
namespace {
thread_local Scope* t_top = nullptr;
PVOID g_handler = nullptr;

bool Catchable(DWORD code) {
    switch (code) {
    case EXCEPTION_ACCESS_VIOLATION:
    case EXCEPTION_IN_PAGE_ERROR:
    case STATUS_GUARD_PAGE_VIOLATION:
    case EXCEPTION_ARRAY_BOUNDS_EXCEEDED:
    case EXCEPTION_DATATYPE_MISALIGNMENT:
    case EXCEPTION_ILLEGAL_INSTRUCTION:
    case EXCEPTION_PRIV_INSTRUCTION:
    case EXCEPTION_INT_DIVIDE_BY_ZERO:
    case EXCEPTION_STACK_OVERFLOW:
        return true;
    default:
        return false;
    }
}

LONG CALLBACK Handler(EXCEPTION_POINTERS* info) {
    Scope* top = t_top;
    if (!top || !Catchable(info->ExceptionRecord->ExceptionCode)) return EXCEPTION_CONTINUE_SEARCH;
    t_top = top->prev;  // disarm first: a fault in the __except block goes to the next scope out
    __builtin_longjmp(top->buf, 1);
}
}  // namespace

Scope::Scope() : prev(t_top) {
    if (!g_handler) {
        PVOID h = AddVectoredExceptionHandler(1, Handler);
        if (InterlockedCompareExchangePointer(&g_handler, h, nullptr) != nullptr) RemoveVectoredExceptionHandler(h);
    }
    t_top = this;
}

Scope::~Scope() {
    if (t_top == this) t_top = prev;
}
}  // namespace seh_compat
