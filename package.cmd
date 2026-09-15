@echo off
rem Builds Lupa.exe, then the installer into dist\ (requires Inno Setup 6).
setlocal
call "%~dp0build.cmd" || exit /b 1

set "ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" (
    echo Inno Setup 6 was not found. Get it from https://jrsoftware.org/isdl.php
    exit /b 1
)

"%ISCC%" /Q "%~dp0installer\Lupa.iss"
