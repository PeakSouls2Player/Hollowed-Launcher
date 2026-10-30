cmake_minimum_required(VERSION 3.20)
project(dscboot LANGUAGES C CXX)

# 64-bit only: DSR, DS2 SotFS and DS3 are all x64.
if(NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
  message(FATAL_ERROR "dscboot must be built for x64")
endif()

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

add_library(minhook STATIC
  vendor/minhook/src/buffer.c
  vendor/minhook/src/hook.c
  vendor/minhook/src/trampoline.c
  vendor/minhook/src/hde/hde64.c)
target_include_directories(minhook PUBLIC vendor/minhook/include)

# Dear ImGui for the in-game overlay. The Win32 backend's own XInput polling is off: the
# overlay feeds the real pad itself, because the game's XInput is blocked while it is open.
add_library(imgui STATIC
  vendor/imgui/imgui.cpp
  vendor/imgui/imgui_draw.cpp
  vendor/imgui/imgui_tables.cpp
  vendor/imgui/imgui_widgets.cpp
  vendor/imgui/backends/imgui_impl_dx11.cpp
  vendor/imgui/backends/imgui_impl_win32.cpp)
target_include_directories(imgui PUBLIC vendor/imgui vendor/imgui/backends)
target_compile_definitions(imgui PUBLIC IMGUI_IMPL_WIN32_DISABLE_GAMEPAD IMGUI_DISABLE_OBSOLETE_FUNCTIONS)

add_library(dscboot SHARED
  src/dllmain.cpp
  src/gamecalls.cpp
  src/games.cpp
  src/input.cpp
  src/memory.cpp
  src/overlay.cpp
  src/overlay_model.cpp
  src/pipe.cpp)
target_link_libraries(dscboot PRIVATE minhook imgui d3d11 dwmapi)
# The ImGui DX11 backend compiles its two shaders at start-up with d3dcompiler_47.dll, which
# ships with Windows 10 and 11.
if(MINGW)
  target_link_libraries(dscboot PRIVATE d3dcompiler_47)
else()
  target_link_libraries(dscboot PRIVATE d3dcompiler)
endif()
target_compile_definitions(dscboot PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
set_target_properties(dscboot PROPERTIES PREFIX "" OUTPUT_NAME "dscboot")

if(MINGW)
  # One self-contained DLL: no libstdc++/libgcc/winpthread DLLs next to the game.
  target_link_options(dscboot PRIVATE -static -static-libgcc -static-libstdc++ -Wl,--kill-at -Wl,--exclude-all-symbols)
elseif(MSVC)
  set_property(TARGET dscboot minhook imgui PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
endif()
