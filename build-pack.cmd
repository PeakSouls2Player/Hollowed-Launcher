@echo off
rem Builds the Collection DS2 pack: vanilla DS2 + GearPorts DS3 weapons, armour and spells only (no Echoes of Lordran content).
rem Thread "Fit ported spells into DS2 mod", 2026-11-03.
rem 2026-11-09 (thread "Every item in every game"): the pack is now built up by add-only installs that this script does NOT
rem redo: DS3 DLC gear (merge-ds2 --add-only), DS3 movesets (45 weapons, shipped files in pack\gamedata), DS1 gear
rem (ds1gear\apply.cmd refuses a different base regulation), DS1 spells, hexfix, wac. A rebuild from vanilla therefore LOSES
rem them, so it only runs with "build-pack.cmd force". Backups of each install: backup-pre-gearport-add, backup-pre-dlc-movesets,
rem backup-pre-ds1gear, backup-pre-movesets.
setlocal
if /i not "%~1"=="force" (
  echo build-pack.cmd rebuilds pack\title\enc_regulation.bnd.dcx from vanilla and drops the add-only installs ^(DS1 gear, DS3 DLC gear, DS1 spells, hexfix, wac^).
  echo Run "build-pack.cmd force" only if that is what you want.
  exit /b 1
)
set B=C:\Modding\Ds2Collection
set G=C:\Program Files (x86)\Steam\steamapps\common\Dark Souls II Scholar of the First Sin\Game
set W=C:\Modding\GearPort\out\ds2\movesets
copy /y "%G%\enc_regulation.bnd.dcx" "%B%\vanilla-enc_regulation.bnd.dcx" > %B%\build.log 2>&1
copy /y "%B%\vanilla-enc_regulation.bnd.dcx" "%B%\pack\title\enc_regulation.bnd.dcx" >> %B%\build.log 2>&1
if exist "%W%\weapons.txt" ren "%W%\weapons.txt" weapons.txt.off
call C:\Modding\GearPort\gearport.cmd merge-ds2 --pack %B%\pack --shop 0 >> %B%\build.log 2>&1
echo gearport exit %errorlevel% >> %B%\build.log
rem DS1 gear (2026-11-09): applied only over the regulation it was built on, else it says to rebuild it
call %B%\ds1gear\apply.cmd >> %B%\build.log 2>&1
if exist "%W%\weapons.txt.off" ren "%W%\weapons.txt.off" weapons.txt
echo done> %B%\build-done.txt
