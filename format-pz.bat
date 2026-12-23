@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

echo ========================================================
echo   BSUIR STP Toolkit - Auto-format PZ (STP 01-2024)
echo ========================================================
echo.

if "%~1"=="" (
    dotnet run --project "src\StpFormatter\StpFormatter.csproj" -c Release -- --config="project.json"
) else (
    dotnet run --project "src\StpFormatter\StpFormatter.csproj" -c Release -- --config="project.json" "--input=%~1"
)

if errorlevel 1 (
    echo.
    echo [ERROR] Failed to format PZ. Check messages above.
) else (
    echo.
    echo [DONE] Result saved in output\
)
echo.
pause
