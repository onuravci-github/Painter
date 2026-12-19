@echo off
rem Painter: double-click to build. Exe: App\Painter.exe  Log: build.log
rem Works even while Painter is open: the running exe/dll are renamed to .old first.
rem AI models are not part of the build; the app asks and downloads them on first use.
setlocal
cd /d "%~dp0"
set "OUT=%~dp0App"
set "LOG=%~dp0build.log"

echo Building Painter...
echo [%date% %time%] Build.cmd > "%LOG%"

if exist "%OUT%\Painter.exe" (
  del /q "%OUT%\Painter.old.exe" "%OUT%\Painter.old.dll" >nul 2>&1
  ren "%OUT%\Painter.exe" "Painter.old.exe" >nul 2>&1
  ren "%OUT%\Painter.dll" "Painter.old.dll" >nul 2>&1
)

dotnet publish "%~dp0Painter.csproj" -c Release -o "%OUT%" -p:DebugType=none -nologo %* >> "%LOG%" 2>&1
if errorlevel 1 goto fail

echo.
echo DONE: %OUT%\Painter.exe
echo [%date% %time%] DONE >> "%LOG%"
endlocal
if not "%NOPAUSE%"=="1" timeout /t 4 >nul
exit /b 0

:fail
rem build failed: bring the previous exe back
if not exist "%OUT%\Painter.exe" if exist "%OUT%\Painter.old.exe" ren "%OUT%\Painter.old.exe" "Painter.exe" >nul 2>&1
if not exist "%OUT%\Painter.dll" if exist "%OUT%\Painter.old.dll" ren "%OUT%\Painter.old.dll" "Painter.dll" >nul 2>&1
echo.
echo ERROR: build failed. See build.log
echo [%date% %time%] ERROR >> "%LOG%"
endlocal
if not "%NOPAUSE%"=="1" pause
exit /b 1
