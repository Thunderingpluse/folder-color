@echo off
cd /d "%~dp0"
set "PYW=pythonw.exe"
if exist "%~dp0shell_ext\pythonw_path.txt" (
    set /p PYW=<"%~dp0shell_ext\pythonw_path.txt"
)
start "" "%PYW%" "%~dp0engine\watcher.py"
echo Dynamic Folder Thumbnail Watcher started in the background (auto-stops after 15m idle / 30m max).
timeout /t 2 /nobreak >nul
