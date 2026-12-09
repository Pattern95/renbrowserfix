@echo off
chcp 65001 >nul
cd /d "%~dp0"
title YouTube Fix - Install Chrome Extension Host

tools\ytfix.exe install-ext
if %errorlevel% neq 0 (
    echo.
    pause
    exit /b 1
)

echo %~dp0chrome_extension| clip >nul 2>&1
echo.
echo Folder path copied to clipboard!
pause
