@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

echo ========================================================
echo   BSUIR STP Toolkit — Генератор чертежей А3 и Ведомости
echo ========================================================
dotnet run --project "src\GostDiagramGenerator\GostDiagramGenerator.csproj" -c Release -- --config="project.json"
if errorlevel 1 (
    echo.
    echo [ОШИБКА] Не удалось построить чертежи. Проверьте сообщения выше.
) else (
    echo.
    echo [ГОТОВО] Чертежи .drawio, .pdf и .png сохранены в папке output\Чертежи\
)
pause
