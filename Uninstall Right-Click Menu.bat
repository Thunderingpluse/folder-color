@echo off
cd /d "%~dp0"
echo Stopping background Dynamic Thumbnail Watcher (if running)...
python "%~dp0engine\watcher.py" --stop >nul 2>&1
python "%~dp0engine\context_menu.py" startup-off >nul 2>&1
echo.
echo Removing Classic Right-Click Menu...
python "%~dp0engine\context_menu.py" uninstall
echo.
echo Removing Native Windows 11 Modern Right-Click Menu...
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0shell_ext\uninstall_modern_menu.ps1"
echo.
echo Both right-click menus and watcher removed cleanly.
echo.
pause
