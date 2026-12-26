@echo off
setlocal
set "DIR=%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "WPF=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\WPF"
if not exist "%CSC%" (
    echo ERROR: .NET Framework compiler not found: %CSC%
    if /i not "%~1"=="--auto" pause
    exit /b 1
)
set "VERLINE="
for /f "delims=" %%L in ('findstr /c:"private const string Version" "%DIR%GPUDriverAutoInstallGUI.cs"') do set "VERLINE=%%L"
if not defined VERLINE (
    echo ERROR: Version constant not found in GPUDriverAutoInstallGUI.cs
    if /i not "%~1"=="--auto" pause
    exit /b 1
)
set "VERSION=%VERLINE:*Version =%"
set "VERSION=%VERSION:~2%"
set "VERSION=%VERSION:"=%"
set "VERSION=%VERSION:;=%"
set "VERSION=%VERSION: =%"
set "OUT=%DIR%GPUDriverAutoInstallGUI_v%VERSION%.exe"
"%CSC%" /nologo /optimize+ /platform:x64 /target:exe /codepage:65001 /r:System.dll /r:System.Core.dll /r:System.Management.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:"%WPF%\WindowsBase.dll" /r:"%WPF%\PresentationCore.dll" /r:"%WPF%\PresentationFramework.dll" /r:"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\System.Xaml.dll" /win32icon:"%DIR%GPUDriverAutoInstall.ico" /win32manifest:"%DIR%GPUDriverAutoInstall.manifest" /out:"%OUT%" "%DIR%GPUDriverAutoInstall.Core.cs" "%DIR%GPUDriverAutoInstall.Cli.cs" "%DIR%GPUDriverAutoInstallGUI.cs"
if errorlevel 1 (
    echo BUILD FAILED.
    if /i not "%~1"=="--auto" pause
    exit /b 1
)
echo BUILD OK: "%OUT%"
if /i not "%~1"=="--auto" pause
exit /b 0
