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

add_library(dscboot SHARED
  src/dllmain.cpp
  src/games.cpp
  src/input.cpp
  src/memory.cpp)
target_link_libraries(dscboot PRIVATE minhook)
target_compile_definitions(dscboot PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
set_target_properties(dscboot PROPERTIES PREFIX "" OUTPUT_NAME "dscboot")

if(MINGW)
  # One self-contained DLL: no libstdc++/libgcc/winpthread DLLs next to the game.
  target_link_options(dscboot PRIVATE -static -static-libgcc -static-libstdc++ -Wl,--kill-at -Wl,--exclude-all-symbols)
elseif(MSVC)
  set_property(TARGET dscboot minhook PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
endif()
