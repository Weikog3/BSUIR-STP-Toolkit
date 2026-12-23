@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

set "INPUT_ARG="
if not "%~1"=="" set "INPUT_ARG=--input=%~1"

echo ========================================================
echo   BSUIR STP Toolkit — Полная сборка (ПЗ + Чертежи + Д1)
echo ========================================================
echo [1/2] Оформление пояснительной записки...
dotnet run --project "src\StpFormatter\StpFormatter.csproj" -c Release -- --config="project.json" %INPUT_ARG%
if errorlevel 1 (
    echo [ОШИБКА] Шаг 1 завершился с ошибкой.
    pause
    exit /b 1
)

echo.
echo [2/2] Генерация ДВИ, ДК и Ведомости документов...
dotnet run --project "src\GostDiagramGenerator\GostDiagramGenerator.csproj" -c Release -- --config="project.json"
if errorlevel 1 (
    echo [ОШИБКА] Шаг 2 завершился с ошибкой.
    pause
    exit /b 1
)

echo.
echo [ГОТОВО] Всё готово! Проверьте папку output\
pause
