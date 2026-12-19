@echo off
rem Painter: Release build without test code, then Dist\Painter-0.0.1-Setup.exe (+ .sha256) with the Creaps Installer.
rem No pdb or DirectML debug files, no AI models (the app downloads them on first use).  Log: package.log
setlocal
cd /d "%~dp0"
echo Packaging Painter...
if exist "Dist\publish" rmdir /s /q "Dist\publish"
dotnet publish Painter.csproj -c Release -o Dist\publish -p:NoTests=true -p:DebugType=none -nologo > package.log 2>&1 || goto failed
set "PACK=%CREAPS_PACK%"
if "%PACK%"=="" set "PACK=%~dp0..\CreapsInstaller\Dist\creaps-pack.exe"
if not exist "%PACK%" (echo creaps-pack.exe not found. Run CreapsInstaller\Package.cmd first, or set CREAPS_PACK. & goto failed)
"%PACK%" Installer\manifest.json --out Dist >> package.log 2>&1 || goto failed
echo.
echo DONE: Dist\Painter-0.0.1-Setup.exe
goto end
:failed
echo.
echo FAILED - see package.log
endlocal
if not "%NOPAUSE%"=="1" pause
exit /b 1
:end
endlocal
if not "%NOPAUSE%"=="1" timeout /t 4 >nul
exit /b 0
