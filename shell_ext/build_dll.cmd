@echo off
setlocal
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
if errorlevel 1 exit /b 1
cd /d "%~dp0"
rc.exe /nologo /fo FluentFolder.res FluentFolder.rc
if errorlevel 1 exit /b 1
cl.exe /nologo /O2 /MT /EHsc /DUNICODE /D_UNICODE /LD FluentFolderMenu.cpp FluentFolder.res /Fe:FluentFolderMenu.dll /link /DEF:FluentFolderMenu.def ole32.lib shell32.lib shlwapi.lib advapi32.lib user32.lib uuid.lib
if errorlevel 1 exit /b 1
cl.exe /nologo /O2 /MT /EHsc /DUNICODE /D_UNICODE FluentQuickApply.cpp FluentFolder.res /Fe:FluentQuickApply.exe /link /SUBSYSTEM:WINDOWS ole32.lib shell32.lib shlwapi.lib user32.lib
if errorlevel 1 exit /b 1
cl.exe /nologo /O2 /MT /EHsc /DUNICODE /D_UNICODE FolderColorWatcher.cpp FluentFolder.res /Fe:FolderColorWatcher.exe /link /SUBSYSTEM:WINDOWS shell32.lib
if errorlevel 1 exit /b 1
set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "WPF=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"
"%CSC%" /nologo /target:winexe /optimize+ /warn:4 /out:FluentColorFlyout.exe /win32icon:..\icons\Purple.ico /r:"%WPF%\PresentationFramework.dll" /r:"%WPF%\PresentationCore.dll" /r:"%WPF%\WindowsBase.dll" /r:System.Xaml.dll /r:System.Windows.Forms.dll FluentColorFlyout.cs
if errorlevel 1 exit /b 1
del /q *.obj *.exp *.lib *.res 2>nul
echo BUILD_SUCCESS
