#!/bin/sh
# Builds prebuilt/dsc-fps-dsr.dll and dsc-fps-ds2.dll with llvm-mingw (x86_64-w64-mingw32-clang++ on PATH,
# e.g. https://github.com/mstorsjo/llvm-mingw 20250924 ucrt). Run from native/AutoBoot.
set -e
V=vendor/fps
OUT=${1:-prebuilt}
SHIM=$(mktemp -d)
# Upstream includes <TlHelp32.h>; MinGW ships tlhelp32.h (case matters off Windows).
INC=$(dirname "$(command -v x86_64-w64-mingw32-clang++)")/../x86_64-w64-mingw32/include
[ -f "$INC/tlhelp32.h" ] && ln -sf "$INC/tlhelp32.h" "$SHIM/TlHelp32.h"
CXX="x86_64-w64-mingw32-clang++ -std=c++17 -O2 -shared -fms-extensions -include $V/seh_compat.h -I$V -I$SHIM"
$CXX -I$V/dsr/src/common -I$V/dsr/src/dsr \
  $V/dsr/src/dsr/dllmain.cpp $V/dsr/src/dsr/proxy.cpp $V/dsr/src/common/log.cpp $V/dsr/src/common/diag.cpp \
  $V/dsr/src/dsr/settings.cpp $V/dsr/src/dsr/bonfire.cpp $V/dsr/src/dsr/patches.cpp $V/dsr/src/dsr/trace.cpp \
  $V/dsr/src/dsr/watch.cpp $V/dsr/src/dsr/inputdump.cpp $V/seh_compat.cpp \
  -o "$OUT/dsc-fps-dsr.dll" -static -luser32 -ldbghelp -lshlwapi
$CXX -I$V/ds2/src \
  $V/ds2/src/dllmain.cpp $V/ds2/src/proxy.cpp $V/ds2/src/forward.cpp $V/ds2/src/log.cpp $V/ds2/src/settings.cpp \
  $V/ds2/src/display.cpp $V/ds2/src/limiter.cpp $V/ds2/src/iat.cpp $V/ds2/src/inline_hook.cpp \
  $V/ds2/src/frame_fixes.cpp $V/ds2/src/aspect.cpp $V/ds2/src/jump_trace.cpp $V/ds2/src/dxgi_x64.cpp \
  $V/ds2/src/patches.cpp $V/seh_compat.cpp $V/ds2/exports_x64.def \
  -o "$OUT/dsc-fps-ds2.dll" -static -luser32
rm -rf "$SHIM"
echo "built $OUT/dsc-fps-dsr.dll $OUT/dsc-fps-ds2.dll"
