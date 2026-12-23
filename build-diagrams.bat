@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

echo ========================================================
echo   BSUIR STP Toolkit - GOST Diagrams and Document List
echo ========================================================
echo.

dotnet run --project "src\GostDiagramGenerator\GostDiagramGenerator.csproj" -c Release -- --config="project.json"

if errorlevel 1 (
    echo.
    echo [ERROR] Failed to build diagrams. Check messages above.
) else (
    echo.
    echo [DONE] Diagrams [.drawio, .pdf, .png] saved in output\
)
echo.
pause
