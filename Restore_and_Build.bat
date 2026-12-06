@echo off
setlocal
cd /d "%~dp0"
echo Restoring MIYABI...
dotnet restore Mambo.sln
if errorlevel 1 goto :error
echo.
echo Building MIYABI...
dotnet build Mambo.sln -c Debug
if errorlevel 1 goto :error
echo.
echo Build completed successfully.
pause
exit /b 0
:error
echo.
echo Restore or build failed. Make sure the .NET 8 SDK is installed.
pause
exit /b 1
