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
if /I "%~3"=="true" set "FLAGS=%FLAGS% /DSTORM_PREVIEW"
cl %FLAGS% launcher.cpp "%OUT%\launcher.res" /Fo"%OUT%\launcher.obj" /Fe"%OUT%\Z-OpenStorm.exe" /link user32.lib shell32.lib /SUBSYSTEM:WINDOWS
if errorlevel 1 exit /b 1
for %%s in (model stage) do (
    fxc /nologo /O3 /T vs_5_0 /E %%s /Fh "%OUT%\%%s.h" /Vn %%sCode card.hlsl
    if errorlevel 1 exit /b 1
)
fxc /nologo /O3 /T ps_5_0 /E shade /Fh "%OUT%\shade.h" /Vn shadeCode card.hlsl
if errorlevel 1 exit /b 1
cl %FLAGS% /LD scene.cpp /I"%OUT%" /I"%~2" /Fo"%OUT%\scene.obj" /Fe"%OUT%\StormScene.dll" /link d3d11.lib /IMPLIB:"%OUT%\StormScene.lib"
