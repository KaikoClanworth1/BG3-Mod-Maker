@echo off
rem Builds the setup program (without the app's files) into the folder given as the first argument.
setlocal
set OUT=%~1
if "%OUT%"=="" set OUT=%~dp0..\out
if not exist "%OUT%" mkdir "%OUT%"
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
set VS=
for /f "usebackq tokens=* delims=" %%i in (`call "%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%i"
if "%VS%"=="" ( echo No Visual Studio C++ tools found. & exit /b 1 )
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul
if not exist "%OUT%\setupobj" mkdir "%OUT%\setupobj"
rc /nologo /fo "%OUT%\setupobj\setup.res" "%~dp0setup.rc"
if errorlevel 1 exit /b 1
cl /nologo /std:c++17 /EHsc /O1 /MT /W3 /DUNICODE /D_UNICODE "%~dp0setup.cpp" ^
  /Fo"%OUT%\setupobj\\" /Fe"%OUT%\setup-stub.exe" ^
  /link /SUBSYSTEM:WINDOWS /MANIFEST:EMBED "%OUT%\setupobj\setup.res" user32.lib gdi32.lib ole32.lib shell32.lib shlwapi.lib advapi32.lib comctl32.lib urlmon.lib uuid.lib
if errorlevel 1 exit /b 1
rmdir /s /q "%OUT%\setupobj"
echo built %OUT%\setup-stub.exe
