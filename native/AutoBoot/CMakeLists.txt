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
  src/casts.cpp
  src/attune_page.cpp
  src/attune_range.cpp
  src/dsr_attune_model.cpp
  src/cloak.cpp
  src/d3d_runtime.cpp
  src/deathrecap.cpp
  src/deathrecap_card.cpp
  src/deathrecap_model.cpp
  src/embed.cpp
  src/equip_live.cpp
  src/equip_live_model.cpp
  src/inv_apply.cpp
  src/inv_apply_model.cpp
  src/inv_live.cpp
  src/inv_live_model.cpp
  src/dllmain.cpp
  src/fps.cpp
  src/gamecalls.cpp
  src/gamegate.cpp
  src/games.cpp
  src/input.cpp
  src/codex_item.cpp
  src/codex_link.cpp
  src/codex_npc.cpp
  src/codex_probe.cpp
  src/inv_search.cpp
  src/inv_search_model.cpp
  src/entry_plate.cpp
  src/menu_style.cpp
  src/game_font.cpp
  src/native_ui.cpp
  src/travel_tabs.cpp
  src/travel_tabs_draw.cpp
  src/view_scale.cpp
  src/travel_tabs_model.cpp
  src/launcher_entry.cpp
  src/memory.cpp
  src/overlay.cpp
  src/minimap.cpp
  src/minimap_data.cpp
  src/overlay_model.cpp
  src/perfhud.cpp
  src/perfhud_stats.cpp
  src/photo.cpp
  src/freecam.cpp
  src/gamehud.cpp
  src/pipe.cpp
  src/possess.cpp
  src/ds3_icon_sheets.cpp
  src/ds3_category_hook.cpp
  src/realinput.cpp
  src/attunehook.cpp
  src/attunetrace.cpp
  src/boxtrace.cpp
  src/attunetrace_model.cpp
  src/saveredirect.cpp
  src/saveredirect_model.cpp
  src/selftest.cpp
  src/serverblock.cpp
  src/shutdown.cpp)
# No D3D import libraries: d3d11.dll and d3dcompiler_47.dll are loaded at run time by the
# overlay (overlay.cpp, d3d_runtime.cpp), so a plain boot does not depend on them.
target_link_libraries(dscboot PRIVATE minhook imgui dwmapi ole32 uuid ws2_32 winmm windowscodecs)
target_compile_definitions(dscboot PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
set_target_properties(dscboot PROPERTIES PREFIX "" OUTPUT_NAME "dscboot")

if(MINGW)
  # One self-contained DLL: no libstdc++/libgcc/winpthread DLLs next to the game.
  target_link_options(dscboot PRIVATE -static -static-libgcc -static-libstdc++ -Wl,--kill-at -Wl,--exclude-all-symbols)
elseif(MSVC)
  set_property(TARGET dscboot minhook imgui PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
endif()
