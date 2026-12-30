@echo off
setlocal

set "ROOT=%~dp0"
set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "OUT=%ROOT%release"
set "OUTNAME=%~1"
if "%OUTNAME%"=="" set "OUTNAME=DotFloatChat.exe"
set "LIB=%ROOT%lib"
set "SRC=%ROOT%src"

if not exist "%CSC%" (
    echo [ERROR] .NET Framework C# compiler not found at %CSC%
    exit /b 1
)

if not exist "%OUT%" mkdir "%OUT%"

if not defined CARGO_TARGET_DIR set "CARGO_TARGET_DIR=%ROOT%dist\engine"
cargo build --release --locked --manifest-path "%ROOT%compute\Cargo.toml" --target-dir "%CARGO_TARGET_DIR%"
if errorlevel 1 exit /b 1

set "ICON_ARG="
if exist "%ROOT%assets\app.ico" set "ICON_ARG=/win32icon:"%ROOT%assets\app.ico""

echo Compiling single-file %OUTNAME% (x64, .NET Framework 4.x + embedded WebView2)...
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 %ICON_ARG% ^
    /out:"%OUT%\%OUTNAME%" ^
    /r:System.dll ^
    /r:System.Core.dll ^
    /r:System.Drawing.dll ^
    /r:System.Windows.Forms.dll ^
    /r:System.Web.Extensions.dll ^
    /r:"%LIB%\Microsoft.Web.WebView2.Core.dll" ^
    /r:"%LIB%\Microsoft.Web.WebView2.WinForms.dll" ^
    /resource:"%LIB%\Microsoft.Web.WebView2.Core.dll",Microsoft.Web.WebView2.Core.dll ^
    /resource:"%LIB%\Microsoft.Web.WebView2.WinForms.dll",Microsoft.Web.WebView2.WinForms.dll ^
    /resource:"%LIB%\WebView2Loader.dll",WebView2Loader.dll ^
    /resource:"%SRC%\ReplyMonitor.js",DotFloatChat.ReplyMonitor.js ^
    /resource:"%SRC%\QueueSender.js",DotFloatChat.QueueSender.js ^
    /resource:"%CARGO_TARGET_DIR%\release\dot-compute.exe",DotFloatChat.Compute ^
    "%SRC%\ComputeLink.cs" ^
    "%SRC%\Preferences.cs" ^
    "%SRC%\TaskBoard.cs" ^
    "%SRC%\NativeMethods.cs" ^
    "%SRC%\EmbeddedRuntimeLoader.cs" ^
    "%SRC%\Config.cs" ^
    "%SRC%\MessageQueueStore.cs" ^
    "%SRC%\CompletionReceipts.cs" ^
    "%SRC%\IconHelper.cs" ^
    "%SRC%\DotOrbForm.cs" ^
    "%SRC%\TitleBarButton.cs" ^
    "%SRC%\QueuePanel.cs" ^
    "%SRC%\HotkeyDialog.cs" ^
    "%SRC%\ProjectSettingsDialog.cs" ^
    "%SRC%\DiskCleanup.cs" ^
    "%SRC%\ChatForm.cs" ^
    "%SRC%\Program.cs"

if errorlevel 1 (
    echo [ERROR] Compilation failed!
    exit /b 1
)

echo [OK] Single-file build succeeded: %OUT%\%OUTNAME%
endlocal
