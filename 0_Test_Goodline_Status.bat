@echo off
chcp 65001 >nul
cd /d "%~dp0"
title YouTube Fix - Goodline Diagnostics
tools\ytfix.exe diag
echo.
pause
