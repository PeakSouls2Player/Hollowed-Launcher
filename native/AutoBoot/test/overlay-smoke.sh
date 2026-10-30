#!/usr/bin/env bash
# Runs the overlay smoke test under Wine on a virtual display and saves screenshots.
# Usage: test/overlay-smoke.sh <dscboot.dll> <out dir>
set -u
DLL=$1; OUT=$2
# Click targets on the 1280x720 virtual screen with FONT_DIR set, read off the screenshots.
TRAVEL_XY=${TRAVEL_XY:-"438 235"}; CHAR_TAB_XY=${CHAR_TAB_XY:-"446 188"}; TRAVEL_TAB_XY=${TRAVEL_TAB_XY:-"386 188"}
DS2_XY=${DS2_XY:-"500 347"}; DS2_FIRST_XY=${DS2_FIRST_XY:-"409 381"}; CONFIRM_XY=${CONFIRM_XY:-"393 397"}
HERE=$(cd "$(dirname "$0")" && pwd)
WORK=$(mktemp -d)
mkdir -p "$OUT"
x86_64-w64-mingw32-g++ -std=c++17 -O1 -static -o "$WORK/DarkSoulsIII.exe" "$HERE/fakeds3_overlay.cpp" -ld3d11 -ldinput8 -ldxguid -lgdi32 || exit 2
cp "$DLL" "$WORK/dscboot.dll"
printf '[autoboot]\r\nenabled = 0\r\n[overlay]\r\nenabled = 1\r\n' > "$WORK/dscboot.ini"
# The panel run's click targets assume the framed window; launcher mode tests borderless too.
[ -z "${LAUNCHER:-}" ] && printf 'borderless = 0\r\n' >> "$WORK/dscboot.ini"
# Optional: the launcher's fonts (FONT_DIR = a Linux path holding EBGaramond.ttf and Cinzel.ttf).
if [ -n "${FONT_DIR:-}" ]; then
  mkdir -p "$WORK/fonts" && cp "$FONT_DIR"/*.ttf "$WORK/fonts/"
  printf 'font_dir = Z:%s\r\n' "$(echo "$WORK/fonts" | tr / '\\')" >> "$WORK/dscboot.ini"
fi
# LEARN=1: start with no seated animations and teach the sit pose with the learn key (F2).
[ -n "${LEARN:-}" ] && printf 'rest_anims = 1\r\n' >> "$WORK/dscboot.ini"
# SELFTEST=1: the overlay drives itself once in the world and saves screenshots + report.txt.
[ -n "${SELFTEST:-}" ] && printf 'selftest = 1\r\n' >> "$WORK/dscboot.ini"
# (sections are read once each, so [minimap] goes after every [overlay] line)
# Minimap: one block map (a 400x400 test pattern, 0.5 m per pixel, centred on 0,0) and the
# fake's map id field; probe=1 logs the candidate offsets.
mkdir -p "$WORK/maps/ds3"
printf 'map m40_00_00_00 -100 100 0.5 400 400\nfloor 0 -20 20 m40_00_00_00.f0.png\n' > "$WORK/maps/ds3/m40_00_00_00.minimap.txt"
convert -size 400x400 xc:'#2a241c' -fill '#6e5a33' -draw 'rectangle 40,40 360,360' -fill '#2a241c' -draw 'rectangle 60,60 340,340' \
  -fill '#8f8676' -draw 'circle 200,200 200,215' -fill '#c9a55c' -draw 'rectangle 195,0 205,400' "$WORK/maps/ds3/m40_00_00_00.f0.png"
printf '[minimap]\r\ndir = Z:%s\r\nprobe = 1\r\n' "$(echo "$WORK/maps" | tr / '\\')" >> "$WORK/dscboot.ini"
# The self-test run finds the block from the position (no map id), like real DS3 for now.
[ -z "${SELFTEST:-}" ] && printf 'map_chain = 0x1E00\r\n' >> "$WORK/dscboot.ini"
export DISPLAY=:97 WINEDEBUG=-all WINEPREFIX=${WINEPREFIX:-$HOME/.wine-overlay}
Xvfb :97 -screen 0 1280x720x24 >/dev/null 2>&1 & XVFB=$!
sleep 1
wineboot -i >/dev/null 2>&1
[ -n "${LAUNCHER:-}" ] && export FAKE_LAUNCHER_OVERLAY=1
(cd "$WORK" && wine DarkSoulsIII.exe > "$OUT/fakeds3.out" 2>&1; echo "exit $?" >> "$OUT/fakeds3.out") & GAME=$!
sleep 5
WIN=$(xdotool search --name "DARK SOULS III" | head -1)
[ -n "$WIN" ] && xdotool windowactivate --sync "$WIN" 2>/dev/null; xdotool windowfocus "$WIN" 2>/dev/null
if [ -n "${LEARN:-}" ]; then
  for i in 1 2 3 4 5; do
    xdotool key F2; sleep 0.7
    grep -q "learned animation" "$WORK/dscboot.log" 2>/dev/null && break
  done
fi
xdotool keydown space; sleep 0.25; xdotool keyup space; sleep 0.3  # with the panel closed the game does see it
xdotool mousemove_relative 40 20; sleep 0.2; xdotool mousemove_relative -- -40 -20; sleep 0.3  # and the mouse
sleep 2;  import -window root "$OUT/1-toast.png"
if [ -n "${SELFTEST:-}" ]; then
  for i in $(seq 1 60); do [ -f "$WORK/selftest/report.txt" ] && break; sleep 1; done
  mkdir -p "$OUT/selftest" && cp "$WORK"/selftest/* "$OUT/selftest/" 2>/dev/null
  cat "$OUT/selftest/report.txt" 2>/dev/null
  cp "$WORK/dscboot.log" "$OUT/dscboot.log" 2>/dev/null
  kill $GAME 2>/dev/null; wineserver -k 2>/dev/null; kill $XVFB 2>/dev/null
  [ -f "$OUT/selftest/report.txt" ] && exit 0 || exit 1
fi
if [ -n "${LAUNCHER:-}" ]; then
  # Launcher mode: F1 brings the (fake) launcher window over the game; it sends "Back to game"
  # after 4 s; the second F1 ends in a cross-game trip that quits to the title.
  for n in 1 2; do
    for i in 1 2 3 4 5; do
      xdotool key F1; sleep 1
      [ "$(grep -c "launcher window over the game" "$WORK/dscboot.log")" -ge $n ] && break
    done
    sleep 0.5; import -window root "$OUT/L$n-launcher-over-game.png"
    for i in 1 2 3; do xdotool mousemove_relative 60 25; sleep 0.15; done
    xdotool keydown space; sleep 0.25; xdotool keyup space
    sleep 5; import -window root "$OUT/L$n-after.png"
    WIN=$(xdotool search --name "DARK SOULS III" | head -1)
  done
  wait $GAME
  cp "$WORK/dscboot.log" "$OUT/dscboot.log" 2>/dev/null
  kill $XVFB 2>/dev/null
  tail -3 "$OUT/fakeds3.out"
  exit 0
fi
# F1 until the log says the panel opened (focus on a virtual display can take a moment).
for i in 1 2 3 4 5; do
  xdotool key F1; sleep 1
  grep -q "overlay: opened" "$WORK/dscboot.log" 2>/dev/null && break
done
sleep 0.5; import -window root "$OUT/2-panel.png"
# The game must not see keys or mouse motion while the panel is open (DirectInput, raw input, cursor).
xdotool keydown space; sleep 0.25; xdotool keyup space; sleep 0.3
for i in 1 2 3 4; do xdotool mousemove_relative 60 25; sleep 0.15; done
# "Open the Travel menu" (the window sits at 4,30 on the virtual screen)
xdotool mousemove $TRAVEL_XY click 1
sleep 2; import -window root "$OUT/3-after-travel-menu.png"
for i in 1 2 3 4 5; do
  xdotool key F1; sleep 1
  [ "$(grep -c "overlay: opened" "$WORK/dscboot.log")" -ge 2 ] && break
done
xdotool mousemove $CHAR_TAB_XY click 1
sleep 1.5;  import -window root "$OUT/4-character-tab.png"
# Back to Travel, open the DS2 group, pick its first bonfire: the cross-game confirm.
xdotool mousemove $TRAVEL_TAB_XY click 1; sleep 0.5
xdotool mousemove $DS2_XY click 1; sleep 0.8
import -window root "$OUT/5-other-games.png"
xdotool mousemove $DS2_FIRST_XY click 1; sleep 0.8
import -window root "$OUT/6-confirm.png"
xdotool mousemove $CONFIRM_XY click 1; sleep 1
import -window root "$OUT/7-travelling.png"
wait $GAME
cp "$WORK/dscboot.log" "$OUT/dscboot.log" 2>/dev/null
kill $XVFB 2>/dev/null
tail -3 "$OUT/fakeds3.out"
