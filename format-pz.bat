@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

set "INPUT_ARG="
if not "%~1"=="" set "INPUT_ARG=--input=%~1"

echo ========================================================
echo   BSUIR STP Toolkit — Автооформление ПЗ (СТП 01-2024)
echo ========================================================
dotnet run --project "src\StpFormatter\StpFormatter.csproj" -c Release -- --config="project.json" %INPUT_ARG%
if errorlevel 1 (
    echo.
    echo [ОШИБКА] Не удалось оформить ПЗ. Проверьте сообщения выше.
) else (
    echo.
    echo [ГОТОВО] Результат сохранён в папке output\
)
pause
