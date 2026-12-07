@echo off
rem DS1 gear in the Collection DS2 pack (thread "Put every item in every game", 2026-11-09): 80 DS1 weapons/shields/catalysts
rem and 249 DS1 armour pieces built by Lordran.Tools collection-ds1-gear (Echoes' porter code on DSR data) and checked by
rem collection-ds1-merge. install\title\enc_regulation.bnd.dcx is the pack's vanilla+GearPort regulation PLUS the DS1 rows, so it
rem is only applied over the regulation it was built on (base-regulation.sha256); after any other change to the pack's
rem regulation, rebuild the DS1 gear (C:\Modding\scratch\everyitem\next-batch.sh + collection-ds1-merge, see README.md).
rem 2026-12-01: the text is MERGED, never copied: install\gamedata\menu\text\english\*.fmg (itemname, detailedexplanation, from
rem 11-08) would drop every entry added to the pack later (DS2 goods, DS3 rings, tag lines), so GearPort merge-ds2-text puts
rem only the DS1-gear ids (install\new-items.tsv) into the pack's current files (an id the pack already has stays as it is),
rem then checks them (--check 1). ..\tag-text.cmd runs last and puts the can't-carry lines back. Exit 2 = a check failed.
rem DS2PACK / DS1GEAR = other pack / ds1gear folders (default C:\Modding\Ds2Collection\pack and ...\ds1gear; scratch tests).
setlocal
set B=C:\Modding\Ds2Collection
if not defined DS2PACK set DS2PACK=%B%\pack
if not defined DS1GEAR set DS1GEAR=%B%\ds1gear
set /p BASE=<"%DS1GEAR%\base-regulation.sha256"
for /f "skip=1 tokens=1" %%h in ('certutil -hashfile "%DS2PACK%\title\enc_regulation.bnd.dcx" SHA256') do if not defined NOW set NOW=%%h
if /i not "%NOW%"=="%BASE%" (
  echo ds1gear: pack regulation %NOW% is not the one the DS1 gear was built on ^(%BASE%^): DS1 gear NOT applied, rebuild it
  exit /b 1
)
set T=gamedata\menu\text\english
robocopy "%DS1GEAR%\install\gamedata" "%DS2PACK%\gamedata" /E /XD "%DS1GEAR%\install\gamedata\menu\text" /NJH /NJS /NFL /NDL > nul
robocopy "%DS1GEAR%\install\partslq" "%DS2PACK%\partslq" /E /NJH /NJS /NFL /NDL > nul
copy /y "%DS1GEAR%\install\title\enc_regulation.bnd.dcx" "%DS2PACK%\title\enc_regulation.bnd.dcx" > nul
for %%f in ("%DS1GEAR%\install\%T%\*.fmg") do (
  call :mergetext %%~nxf
  if errorlevel 1 exit /b 2
)
echo ds1gear: applied
call "%B%\tag-text.cmd"
if errorlevel 1 exit /b %errorlevel%
exit /b 0

:mergetext
if not exist "%DS2PACK%\%T%\%1" (
  echo *** ds1gear: the pack has no %T%\%1 to merge the DS1 gear text into
  exit /b 1
)
call C:\Modding\GearPort\gearport.cmd merge-ds2-text --from "%DS1GEAR%\install\%T%\%1" --into "%DS2PACK%\%T%\%1" --ids "%DS1GEAR%\install\new-items.tsv"
if errorlevel 1 (
  echo *** ds1gear: merging %1 FAILED
  exit /b 1
)
call C:\Modding\GearPort\gearport.cmd merge-ds2-text --from "%DS1GEAR%\install\%T%\%1" --into "%DS2PACK%\%T%\%1" --ids "%DS1GEAR%\install\new-items.tsv" --check 1
if errorlevel 1 (
  echo *** ds1gear: CHECK FAILED, DS1 gear entries missing in %DS2PACK%\%T%\%1
  exit /b 1
)
exit /b 0
