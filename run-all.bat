@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

echo ========================================================
echo   BSUIR STP Toolkit - Full Build (PZ + Diagrams + D1)
echo ========================================================
echo.

echo [1/2] Formatting explanatory note (PZ)...
if "%~1"=="" (
    dotnet run --project "src\StpFormatter\StpFormatter.csproj" -c Release -- --config="project.json"
) else (
    dotnet run --project "src\StpFormatter\StpFormatter.csproj" -c Release -- --config="project.json" "--input=%~1"
)
if errorlevel 1 (
    echo.
    echo [ERROR] Step 1 failed. Check messages above.
    echo.
    pause
    exit /b 1
)

echo.
echo [2/2] Building DVI, DK and Document List (D1)...
dotnet run --project "src\GostDiagramGenerator\GostDiagramGenerator.csproj" -c Release -- --config="project.json"
if errorlevel 1 (
    echo.
    echo [ERROR] Step 2 failed. Check messages above.
    echo.
    pause
    exit /b 1
)

echo.
echo [DONE] All files saved in output\
echo.
pause
