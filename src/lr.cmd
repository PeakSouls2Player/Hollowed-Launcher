@echo off
rem Runs Lordran.Tools. Build first: tools\dotnet\dotnet.exe build src\Lordran.Tools -c Release
set DOTNET_ROOT=C:\Modding\BonfireCollection\tools\dotnet
"%DOTNET_ROOT%\dotnet.exe" "C:\Modding\BonfireCollection\src\Lordran.Tools\bin\Release\net10.0\Lordran.Tools.dll" %*
