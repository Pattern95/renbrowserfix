@echo off
chcp 65001 >nul
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Requesting Administrator rights...
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)
cd /d "%~dp0"
title YouTube Fix - Setup Zapret and Find Best Goodline Strategy

echo [1/3] Adding Windows Defender exclusion for "%~dp0zapret"...
powershell -NoProfile -Command "try { Add-MpPreference -ExclusionPath '%~dp0zapret' -ErrorAction Stop; Write-Host '[OK] Exclusion added.' } catch { Write-Host '[WARN] Could not add Defender exclusion automatically:' $_.Exception.Message }"
powershell -NoProfile -Command "try { Add-MpPreference -ExclusionPath '%~dp0_downloads' -ErrorAction Stop } catch {}"

echo.
echo [2/3] Installing official bol-van/zapret v72.13 (SHA256 verified)...
tools\ytfix.exe setup-zapret
if %errorlevel% neq 0 (
    echo.
    echo [ERROR] Zapret setup failed. Check output above.
    pause
    exit /b 1
)

echo.
echo [3/3] Stopping old winws.exe and testing Goodline strategies...
tools\ytfix.exe find-zapret
echo.
echo Done! Now you can run 2_Start_Zapret_Goodline.bat
pause
