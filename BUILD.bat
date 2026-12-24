@echo off
setlocal
rem Goob's Gunsmith Guide - SPT 5.0 (server mod + client plugin).
rem Builds the server DLL and the client DLL, plus a zip of each. Nothing is copied into any game folder.
rem If your SPT install is not at D:\SPT 5.0, run:  BUILD.bat "C:\path\to\your\SPT"
set SPTARG=
if not "%~1"=="" set SPTARG=-p:SptDir="%~1"

echo Building the SERVER part for SPT 5.0 ...
cd /d "%~dp0Server"
dotnet build Server.csproj -c Release %SPTARG%
if errorlevel 1 goto fail

echo.
echo Building the CLIENT part for SPT 5.0 ...
cd /d "%~dp0Client"
dotnet build Client.csproj -c Release %SPTARG%
if errorlevel 1 goto fail

echo.
echo Done.
echo   Server zip: %~dp0Server\bin\GoobsGunsmithGuide.zip
echo   Client zip: %~dp0Client\bin\GoobsGunsmithGuide.Client.zip
echo Nothing was copied into any game folder.
pause
exit /b 0

:fail
echo.
echo BUILD FAILED. Check the red error lines above.
pause
exit /b 1
