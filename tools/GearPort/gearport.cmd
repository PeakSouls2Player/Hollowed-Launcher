@echo off
rem GearPort: DS3 gear into DS2 (and later DS1R). Builds the tools with Bonfire Collection's dotnet, then runs a step.
rem   gearport.cmd all-ds2        every DS3 -> DS2 step in order; output in out\ds2 (pack\gamedata\model\parts, regulation.bnd, *.tsv)
rem   gearport.cmd merge-ds2 --pack C:\Modding\EchoesOfLordran\workspace\data\sandbox\wall12\pack
rem                               adds out\ds2 to an Echoes pack (rerun after every Echoes build-pack; backup in ..\gearport-backup)
rem   gearport.cmd <step> [...]   one step: map-ds2, port-ds2-params, port-ds2-models, map-ds2-armor, port-ds2-armor, port-ds2-spells
rem   gearport.cmd port-ds2-movesets --weapons all   DS3 attack animations + weapon arts for the 37 ported melee weapons with own
rem                               DS3 clips (or --weapons DS3ID+DS3ID; after port-ds2-params): out\ds2\movesets\{morpheme4,timeact}\chr
rem                               + params in out\ds2\regulation.bnd; --budget SECONDS --resume 1 = stop in time, exit 3, run again;
rem                               --ds2-data DIR = base c0001/c000100 files (default ..\BonfireCollection\data\ds2);
rem                               moveset-probe SPATK MOTION LOCAL... = DS3 lookup
rem   gearport.cmd all-dsr        every DS3 -> DSR (DS1 Remastered) step: weapons, armour, spells (merchants sell them only with --test-shops 1); reads the game from
rem                               --dsr DIR (default the Steam DARK SOULS REMASTERED folder, read only); output in out\dsr in the
rem                               game's layout (param\GameParam, msg\ENGLISH, parts) to copy over the game's files (back them up first)
rem   gearport.cmd port-dsr-movesets --weapons all --budget 150 --resume 1   after all-dsr: the DS3 / DS2 weapons' own attack
rem                               animations (new spAtkcategory TAEs + clips in out\dsr\chr, spAtkcategory in out\dsr\param); exit 3 =
rem                               call again; report out\dsr\movesets\report.txt; verify-dsr-movesets re-checks the output.
rem                               Uses Rules\dsr-unique-specs.tsv (--unique FILE|none); when complete it runs port-dsr-specials,
rem                               port-dsr-burst and port-dsr-tags (Rules\dsr-specials.tsv, dsr-bursts.tsv, dsr-tags.tsv; --specials 0 = not)
rem   gearport.cmd port-dsr-specials | port-dsr-burst | port-dsr-tags   one of those on out\dsr (--resume 1 skips an unchanged
rem                               step; --orig-param GAMEPARAM when out\dsr already holds specials but movesets\specials-variations.tsv is missing)
rem   gearport.cmd port-tags --game ds3|ds2 --file COPY   can't-carry description lines (Rules\ds3-tags.tsv, ds2-tags.tsv) in a COPY of
rem                               DS3's item_dlc2.msgbnd.dcx / the DS2 pack's detailedexplanation.fmg (DSR: port-dsr-tags);
rem                               --check 1 = change nothing, exit 2 unless every rule line is in place (Ds2Collection\tag-text.cmd)
rem   gearport.cmd merge-ds2-text --from FMG --into PACK_FMG --ids FILE [--check 1]   an add-only install's own item text
rem                               entries (ids FILE) into the DS2 pack's current FMG, nothing else touched (Ds2Collection\ds1gear\apply.cmd)
rem   gearport.cmd strip-ds2-names REG|--pack PACK [--to FILE] [--check 1]   DS2 regulation row names off, in vanilla's nameless
rem                               form (every GearPort DS2 regulation writer already does this; Ds2Collection\build-pack.cmd runs it last);
rem                               --check 1 = change nothing, exit 2 if a name remains
rem Inputs default to ..\BonfireCollection\data, ..\BonfireCollection\tools\smithbox and Echoes' regulation-loaded.bnd.
setlocal
set ROOT=%~dp0
set DOTNET_ROOT=%ROOT%..\BonfireCollection\tools\dotnet
set DLL=%ROOT%bin\Release\net10.0\GearPort.dll
"%DOTNET_ROOT%\dotnet.exe" build "%ROOT%GearPort.csproj" -c Release -nodeReuse:false -v q || (echo build FAILED & exit /b 1)
"%DOTNET_ROOT%\dotnet.exe" "%DLL%" %*
