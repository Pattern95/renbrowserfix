@echo off
chcp 65001 >nul
cd /d "%~dp0"
title YouTube Fix - Backup ByeDPI Proxy (Windows PAC)
tools\ytfix.exe proxy --mode windows
if %errorlevel% neq 0 pause
