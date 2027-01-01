@echo off
cd /d "%~dp0"
where py.exe >nul 2>nul
if %errorlevel% equ 0 (
  py -3 setup_probe.py
) else (
  python setup_probe.py
)
if errorlevel 1 pause
