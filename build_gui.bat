@echo off
setlocal
set "DIR=%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo ERROR: .NET Framework compiler not found: %CSC%
    if /i not "%~1"=="--auto" pause
    exit /b 1
)
"%CSC%" /nologo /optimize+ /platform:x64 /target:exe /codepage:65001 /r:System.dll /r:System.Core.dll /r:System.Management.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /win32icon:"%DIR%GPUDriverAutoInstall.ico" /win32manifest:"%DIR%GPUDriverAutoInstall.manifest" /out:"%DIR%GPUDriverAutoInstallGUI.exe" "%DIR%GPUDriverAutoInstall.Core.cs" "%DIR%GPUDriverAutoInstallGUI.cs"
if errorlevel 1 (
    echo BUILD FAILED.
    if /i not "%~1"=="--auto" pause
    exit /b 1
)
echo BUILD OK: "%DIR%GPUDriverAutoInstallGUI.exe"
if /i not "%~1"=="--auto" pause
exit /b 0
