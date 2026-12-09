@echo off
setlocal EnableExtensions EnableDelayedExpansion
chcp 65001 >nul
cd /d "%~dp0"
title Ren BrowserFix - Publish to GitHub

where git >nul 2>&1
if errorlevel 1 (
    echo [ERROR] Git не найден в PATH. Установите Git for Windows: https://git-scm.com/download/win
    pause
    exit /b 1
)

if not exist ".git" (
    echo [1/4] Инициализация локального Git-репозитория ^(ветка main^)...
    git init -b main
    if errorlevel 1 (
        git init
        git checkout -b main >nul 2>&1
    )
)

for /f "delims=" %%B in ('git rev-parse --abbrev-ref HEAD 2^>nul') do set "CUR_BRANCH=%%B"
if not defined CUR_BRANCH set "CUR_BRANCH=main"

for /f "delims=" %%N in ('git config user.name 2^>nul') do set "GIT_NAME=%%N"
if not defined GIT_NAME (
    set /p "GIT_NAME=Введите имя автора для Git (например, Ваше имя): "
    if defined GIT_NAME git config user.name "!GIT_NAME!"
)

for /f "delims=" %%E in ('git config user.email 2^>nul') do set "GIT_EMAIL=%%E"
if not defined GIT_EMAIL (
    set /p "GIT_EMAIL=Введите email для Git (например, you@example.com): "
    if defined GIT_EMAIL git config user.email "!GIT_EMAIL!"
)

for /f "delims=" %%R in ('git remote get-url origin 2^>nul') do set "REMOTE_URL=%%R"
if not defined REMOTE_URL (
    echo.
    echo Удалённый репозиторий origin ещё не привязан.
    echo Введите URL репозитория GitHub или owner/repo
    echo Например: https://github.com/username/Ren-BrowserFix.git  или  username/Ren-BrowserFix
    set /p "REPO_INPUT=GitHub репозиторий: "
    if not defined REPO_INPUT (
        echo [ABORT] Репозиторий не указан.
        pause
        exit /b 1
    )
    if "!REPO_INPUT:github.com=!"=="!REPO_INPUT!" (
        set "REMOTE_URL=https://github.com/!REPO_INPUT!.git"
    ) else (
        set "REMOTE_URL=!REPO_INPUT!"
    )
    git remote add origin "!REMOTE_URL!"
    if errorlevel 1 (
        echo [ERROR] Не удалось добавить remote origin.
        pause
        exit /b 1
    )
)

echo.
echo [2/4] Синхронизация version.json с origin (!REMOTE_URL!) и manifest.json...
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$remote = '!REMOTE_URL!'.Trim(); " ^
  "$slug = $remote -replace '^https?://github\.com/','' -replace '^git@github\.com:','' -replace '\.git$',''; " ^
  "$slug = $slug.Trim('/'); " ^
  "$man = Get-Content 'chrome_extension\manifest.json' -Raw -Encoding UTF8 | ConvertFrom-Json; " ^
  "$ver = $man.version; " ^
  "$obj = [ordered]@{ version = $ver; repo = $slug; branch = '!CUR_BRANCH!' }; " ^
  "[System.IO.File]::WriteAllText((Resolve-Path '.').Path + '\version.json', ($obj | ConvertTo-Json -Depth 3), [System.Text.UTF8Encoding]::new($false)); " ^
  "Write-Output ('  version=' + $ver + ' repo=' + $slug + ' branch=' + '!CUR_BRANCH!')"

echo.
echo [3/4] Изменения к отправке:
git status -s

echo.
set "COMMIT_MSG="
set /p "COMMIT_MSG=Сообщение коммита (Enter = авто-дата): "
if not defined COMMIT_MSG (
    for /f "delims=" %%T in ('powershell -NoProfile -Command "Get-Date -Format 'yyyy-MM-dd HH:mm'"') do set "NOW_DT=%%T"
    set "COMMIT_MSG=Ren BrowserFix update !NOW_DT!"
)

echo.
echo [4/4] Добавление файлов, коммит и отправка в origin/!CUR_BRANCH!...
git add -A
git diff --cached --quiet
if errorlevel 1 (
    git commit -m "!COMMIT_MSG!"
    if errorlevel 1 (
        echo [ERROR] Ошибка коммита.
        pause
        exit /b 1
    )
) else (
    echo Нет новых изменений для коммита — выполняется push существующих коммитов...
)

git push -u origin "!CUR_BRANCH!"
if errorlevel 1 (
    echo.
    echo [ERROR] Ошибка git push. Проверьте доступ/токен GitHub и существование репозитория !REMOTE_URL!.
    pause
    exit /b 1
)

echo.
echo [OK] Проект успешно отправлен на GitHub (!REMOTE_URL! @ !CUR_BRANCH!).
pause
