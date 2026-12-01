@echo off
rem Item-description tag lines in the Collection DS2 pack (2026-12-01). The pack's detailedexplanation.fmg is written over
rem whole by build-pack.cmd (merge-ds2) and ds1gear\apply.cmd (its own copy), which drops lines added afterwards. This puts
rem the can't-carry lines back (GearPort port-tags --game ds2, Rules\ds2-tags.tsv, e.g. Skull Lantern "Lantern light not
rem available in DS2: ...") and then checks every rule line is in place; exit 1 = port-tags failed, 2 = CHECK FAILED.
rem build-pack.cmd and ds1gear\apply.cmd call it last. The "From DSx" first lines are not done here: DSCollection's launcher
rem (OriginTagStep) writes them into this file at every launch, above the can't-carry line.
rem DS2PACK = the pack folder (default C:\Modding\Ds2Collection\pack; set it to a scratch copy to test).
setlocal
if not defined DS2PACK set DS2PACK=C:\Modding\Ds2Collection\pack
set F=%DS2PACK%\gamedata\menu\text\english\detailedexplanation.fmg
if not exist "%F%" (
  echo *** tag-text: no %F%
  exit /b 1
)
call C:\Modding\GearPort\gearport.cmd port-tags --game ds2 --file "%F%"
if errorlevel 1 (
  echo *** tag-text: GearPort port-tags FAILED on %F%
  exit /b 1
)
call C:\Modding\GearPort\gearport.cmd port-tags --game ds2 --file "%F%" --check 1
if errorlevel 1 (
  echo *** tag-text: CHECK FAILED, can't-carry lines missing in %F% ^(see above^)
  exit /b 2
)
echo tag-text: can't-carry lines in place
exit /b 0
