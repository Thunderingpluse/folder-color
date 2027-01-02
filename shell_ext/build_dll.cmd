@echo off
setlocal
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
if errorlevel 1 exit /b 1
cd /d "%~dp0"

where python >nul 2>nul
if %errorlevel%==0 (
    python ..\tools\sync_palette.py
    if errorlevel 1 exit /b 1
) else (
    if not exist GeneratedPalette.hpp (
        echo ERROR: Missing GeneratedPalette.hpp and python not on PATH.
        exit /b 1
    )
    if not exist flyout_src\GeneratedPalette.cs (
        echo ERROR: Missing flyout_src\GeneratedPalette.cs and python not on PATH.
        exit /b 1
    )
)

rc.exe /nologo /fo FluentFolder.res FluentFolder.rc
if errorlevel 1 exit /b 1
cl.exe /nologo /std:c++17 /O2 /MT /EHsc /DUNICODE /D_UNICODE /LD FluentFolderMenu.cpp FluentFolder.res /Fe:FluentFolderMenu.dll /link /DEF:FluentFolderMenu.def ole32.lib shell32.lib shlwapi.lib advapi32.lib user32.lib uuid.lib
if errorlevel 1 exit /b 1
cl.exe /nologo /std:c++17 /O2 /MT /EHsc /DUNICODE /D_UNICODE FluentQuickApply.cpp FluentFolder.res /Fe:FluentQuickApply.exe /link /SUBSYSTEM:WINDOWS ole32.lib shell32.lib shlwapi.lib user32.lib
if errorlevel 1 exit /b 1
cl.exe /nologo /O2 /MT /EHsc /DUNICODE /D_UNICODE FolderColorWatcher.cpp FluentFolder.res /Fe:FolderColorWatcher.exe /link /SUBSYSTEM:WINDOWS shell32.lib
if errorlevel 1 exit /b 1
set "NETFX=C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
set "CSC=%NETFX%\csc.exe"
set "WPF=%NETFX%\WPF"
set "WINMD=C:\Program Files (x86)\Windows Kits\10\UnionMetadata\10.0.26100.0\Windows.winmd"
"%CSC%" /nologo /target:winexe /optimize+ /warn:4 /out:FluentColorFlyout.exe /win32icon:..\icons\Purple.ico ^
    /r:"%WPF%\PresentationFramework.dll" /r:"%WPF%\PresentationCore.dll" /r:"%WPF%\WindowsBase.dll" ^
    /r:System.Xaml.dll /r:System.Windows.Forms.dll ^
    /r:"%NETFX%\System.Runtime.dll" /r:"%NETFX%\System.Threading.Tasks.dll" ^
    /r:"%NETFX%\System.Runtime.WindowsRuntime.dll" /r:"%NETFX%\System.Runtime.InteropServices.WindowsRuntime.dll" /r:"%WINMD%" ^
    flyout_src\AssemblyInfo.cs flyout_src\Tokens.cs flyout_src\GeneratedPalette.cs flyout_src\Motion.cs ^
    flyout_src\FlyoutState.cs flyout_src\ControlCenterState.cs flyout_src\NativeWin11.cs ^
    flyout_src\PrewarmHost.cs flyout_src\StoreInterop.cs flyout_src\Services.cs ^
    flyout_src\ScreenEyedropper.cs flyout_src\BigFluentFolderControl.cs flyout_src\FlyoutWindow.cs flyout_src\ControlCenterWindow.cs flyout_src\Program.cs
if errorlevel 1 exit /b 1
del /q *.obj *.exp *.lib *.res 2>nul
echo BUILD_SUCCESS
