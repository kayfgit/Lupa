@echo off
rem Builds Lupa, then the installer into dist\ (requires Rust and Inno Setup 6).
setlocal
cargo build --release --locked --manifest-path "%~dp0Cargo.toml" || exit /b 1

set "ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" (
    echo Inno Setup 6 was not found. Get it from https://jrsoftware.org/isdl.php
    exit /b 1
)

"%ISCC%" /Q "%~dp0installer\Lupa.iss"
