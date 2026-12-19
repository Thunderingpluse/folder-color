@echo off
cd /d "%~dp0"
echo ============================================================
echo  Installing BOTH Windows 11 Modern & Classic Right-Click Menus
echo ============================================================
echo.
echo [1/2] Installing Classic / Shift+Right-Click Menu (Current User)...
python "%~dp0engine\context_menu.py" install
echo.
echo [2/2] Installing Native Windows 11 Modern Top-Level Menu (No Shift key needed)...
echo       (Windows may ask for a 1-time UAC approval to trust the local certificate.)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0shell_ext\install_modern_menu.ps1"
echo.
echo Done! You now have "Folder Color" on BOTH:
echo   - Normal Windows 11 Right-Click (directly on the first menu!)
echo   - Classic / Shift+Right-Click menu
echo.
pause
