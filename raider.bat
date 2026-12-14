@echo off
rem Builds and opens the Raider desktop app: Accounts, their Chores, and "Run now".
setlocal
cd /d "%~dp0"

echo Building Raider...
set "BUILD_LOG=%TEMP%\raider-build.log"
dotnet build src\Raider.Desktop\Raider.Desktop.csproj -c Release -v quiet -nologo > "%BUILD_LOG%" 2>&1
set "BUILD_ERROR=%errorlevel%"
type "%BUILD_LOG%"
if not "%BUILD_ERROR%"=="0" (
    echo.
    echo Build failed. See the errors above.
    pause
    exit /b 1
)

rem After a Raid update wipes BepInEx, the plugin builds without Raid's interop assemblies and cannot act in the game.
rem Raider still installs it so BepInEx comes back; Raid regenerates the interop on its next start.
findstr /c:"RAIDER001" "%BUILD_LOG%" >nul
if not errorlevel 1 (
    echo.
    echo WARNING: Raid's interop assemblies are missing ^(a Raid update removes them^), so this plugin build cannot
    echo act in the game and every Chore will fail. Raider will put BepInEx back. Then:
    echo   1. Start Raid once and wait until it is in the game ^(the first start takes a few minutes^).
    echo   2. Close Raider and run raider.bat again: it builds the real plugin and puts it in the game folder.
    echo   3. Restart every running Raid.
    echo.
    pause
)

for /r "src\Raider.Desktop\bin\Release" %%F in (Raider.Desktop.exe) do (
    if exist "%%F" set "RAIDER_EXE=%%F"
)
if not defined RAIDER_EXE (
    echo Could not find Raider.Desktop.exe after the build.
    pause
    exit /b 1
)

start "" "%RAIDER_EXE%"
endlocal
