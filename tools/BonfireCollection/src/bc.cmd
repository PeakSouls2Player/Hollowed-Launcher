@echo off
rem Dark Souls III: Bonfire Collection tools
rem BC_DLL overrides the tools build (a second build folder while long jobs keep the Release one locked)
set DOTNET_ROOT=C:\Modding\BonfireCollection\tools\dotnet
if "%BC_DLL%"=="" set BC_DLL=C:\Modding\BonfireCollection\src\BonfireCollection\bin\Release\net10.0\BonfireCollection.dll
"%DOTNET_ROOT%\dotnet.exe" "%BC_DLL%" %*
