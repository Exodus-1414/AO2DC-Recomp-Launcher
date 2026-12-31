@echo off
cd /d "%~dp0"
dotnet run --project "%~dp0AO2DCLauncher\AO2DCLauncher.csproj"
if errorlevel 1 pause
