@echo off
setlocal
cd /d "%~dp0"
for /f "usebackq tokens=*" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSROOT=%%i"
if not defined VSROOT exit /b 1
call "%VSROOT%\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1
set "OUT=%~1"
if not exist "%OUT%" mkdir "%OUT%"
rc /nologo /fo "%OUT%\launcher.res" launcher.rc
if errorlevel 1 exit /b 1
set "FLAGS=/nologo /O2 /MT /EHsc /std:c++17 /utf-8 /DUNICODE /D_UNICODE /W4 /wd4324 /wd4100"
cl %FLAGS% launcher.cpp "%OUT%\launcher.res" /Fo"%OUT%\launcher.obj" /Fe"%OUT%\Z-OpenStorm.exe" /link user32.lib shell32.lib /SUBSYSTEM:WINDOWS
if errorlevel 1 exit /b 1
