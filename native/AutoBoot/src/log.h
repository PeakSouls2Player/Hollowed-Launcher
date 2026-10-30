#pragma once
#include <string>

namespace autoboot {

// dscboot.log next to the DLL; one timestamped line per call (dllmain.cpp).
void Log(const char* fmt, ...);
// A file next to the DLL, e.g. dscboot.ini.
std::wstring SiblingPath(const wchar_t* fileName);

}  // namespace autoboot
