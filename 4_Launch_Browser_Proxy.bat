@echo off
chcp 65001 >nul
cd /d "%~dp0"
title YouTube Fix - Backup ByeDPI Browser Launcher
tools\ytfix.exe proxy --mode browser
if %errorlevel% neq 0 pause
