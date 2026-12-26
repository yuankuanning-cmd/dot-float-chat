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

set "ICON_ARG="
if exist "%ROOT%assets\app.ico" set "ICON_ARG=/win32icon:"%ROOT%assets\app.ico""

echo Compiling single-file %OUTNAME% (x64, .NET Framework 4.x + embedded WebView2)...
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ %ICON_ARG% ^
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
    "%SRC%\NativeMethods.cs" ^
    "%SRC%\EmbeddedRuntimeLoader.cs" ^
    "%SRC%\Config.cs" ^
    "%SRC%\MessageQueueStore.cs" ^
    "%SRC%\IconHelper.cs" ^
    "%SRC%\DotOrbForm.cs" ^
    "%SRC%\TitleBarButton.cs" ^
    "%SRC%\QueuePanel.cs" ^
    "%SRC%\HotkeyDialog.cs" ^
    "%SRC%\ProjectSettingsDialog.cs" ^
    "%SRC%\ChatForm.cs" ^
    "%SRC%\Program.cs"

if errorlevel 1 (
    echo [ERROR] Compilation failed!
    exit /b 1
)

echo [OK] Single-file build succeeded: %OUT%\%OUTNAME%
endlocal
