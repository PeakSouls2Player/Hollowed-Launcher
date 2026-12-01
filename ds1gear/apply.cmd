@echo off
rem DS1 gear in the Collection DS2 pack (thread "Put every item in every game", 2026-11-09): 80 DS1 weapons/shields/catalysts
rem and 249 DS1 armour pieces built by Lordran.Tools collection-ds1-gear (Echoes' porter code on DSR data) and checked by
rem collection-ds1-merge. install\title\enc_regulation.bnd.dcx is the pack's vanilla+GearPort regulation PLUS the DS1 rows, so it
rem is only applied over the regulation it was built on (base-regulation.sha256); after any other change to the pack's
rem regulation, rebuild the DS1 gear (C:\Modding\scratch\everyitem\next-batch.sh + collection-ds1-merge, see README.md).
setlocal
set B=C:\Modding\Ds2Collection
set /p BASE=<"%B%\ds1gear\base-regulation.sha256"
for /f "skip=1 tokens=1" %%h in ('certutil -hashfile "%B%\pack\title\enc_regulation.bnd.dcx" SHA256') do if not defined NOW set NOW=%%h
if /i not "%NOW%"=="%BASE%" (
  echo ds1gear: pack regulation %NOW% is not the one the DS1 gear was built on ^(%BASE%^): DS1 gear NOT applied, rebuild it
  exit /b 1
)
robocopy "%B%\ds1gear\install\gamedata" "%B%\pack\gamedata" /E /NJH /NJS /NFL /NDL > nul
robocopy "%B%\ds1gear\install\partslq" "%B%\pack\partslq" /E /NJH /NJS /NFL /NDL > nul
copy /y "%B%\ds1gear\install\title\enc_regulation.bnd.dcx" "%B%\pack\title\enc_regulation.bnd.dcx" > nul
echo ds1gear: applied
exit /b 0
