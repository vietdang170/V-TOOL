@echo off
setlocal
cd /d "%~dp0"
if exist "V-TOOL.exe.bak" del /q "V-TOOL.exe.bak" >nul 2>&1
if exist "V-TOOL.exe" move /y "V-TOOL.exe" "V-TOOL.exe.bak" >nul 2>&1
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
if errorlevel 1 (
    if not exist "V-TOOL.exe" if exist "V-TOOL.exe.bak" copy /y "V-TOOL.exe.bak" "V-TOOL.exe" >nul 2>&1
    pause
    exit /b 1
)
exit /b 0
