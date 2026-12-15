@echo off
rem Builds BG3ModMakerApp.exe (the C++ window program) into the folder given as the first argument.
setlocal
set OUT=%~1
if "%OUT%"=="" set OUT=%~dp0..\..\dist\BG3ModMaker
if not exist "%OUT%" mkdir "%OUT%"
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
set VS=
for /f "usebackq tokens=* delims=" %%i in (`call "%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%i"
if "%VS%"=="" ( echo No Visual Studio C++ tools found. & exit /b 1 )
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul
set WV=%~dp0..\..\third_party\webview2\build\native
if not exist "%OUT%\obj" mkdir "%OUT%\obj"
rc /nologo /fo "%OUT%\obj\app.res" "%~dp0app.rc"
if errorlevel 1 exit /b 1
cl /nologo /std:c++17 /EHsc /O2 /MT /W3 /DUNICODE /D_UNICODE /I"%WV%\include" "%~dp0main.cpp" ^
  /Fo"%OUT%\obj\\" /Fe"%OUT%\BG3ModMakerApp.exe" ^
  /link /SUBSYSTEM:WINDOWS "%OUT%\obj\app.res" "%WV%\x64\WebView2LoaderStatic.lib" user32.lib gdi32.lib ole32.lib shell32.lib shlwapi.lib winhttp.lib ws2_32.lib advapi32.lib version.lib
if errorlevel 1 exit /b 1
rmdir /s /q "%OUT%\obj"
echo built %OUT%\BG3ModMakerApp.exe
