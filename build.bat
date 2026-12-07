@echo off
setlocal
cd /d "%~dp0"

set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set REFS=/r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll
set SHARED_UI_SRC=src\Models.cs src\DarkTheme.cs src\CustomControls.cs src\IconFactory.cs src\ExtensionBridge.cs src\Gofile.cs

echo [1/7] Compiling HyperFetch_Extension_Installer.exe (bootstrap icon generator) ...
"%CSC%" /nologo /target:winexe /optimize+ /platform:anycpu %REFS% /out:HyperFetch_Extension_Installer.exe src_installer\ExtensionInstallerProgram.cs %SHARED_UI_SRC%
if errorlevel 1 goto :fail

echo [2/7] Generating multi-size Hyperfetch.ico and extension icons ...
HyperFetch_Extension_Installer.exe --gen-icon
if errorlevel 1 goto :fail

set ICON_FLAG=
if exist Hyperfetch.ico set ICON_FLAG=/win32icon:Hyperfetch.ico

echo [3/7] Compiling HyperFetch.exe and HyperFetch_Extension_Installer.exe with rounded icon ...
"%CSC%" /nologo /target:winexe /optimize+ /platform:anycpu %ICON_FLAG% %REFS% /out:HyperFetch.exe src\*.cs
if errorlevel 1 goto :fail
"%CSC%" /nologo /target:winexe /optimize+ /platform:anycpu %ICON_FLAG% %REFS% /out:HyperFetch_Extension_Installer.exe src_installer\ExtensionInstallerProgram.cs %SHARED_UI_SRC%
if errorlevel 1 goto :fail

echo [4/7] Compiling HyperFetchHost.exe ...
"%CSC%" /nologo /target:exe /optimize+ /platform:anycpu /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /out:HyperFetchHost.exe src_host\NativeHostProgram.cs
if errorlevel 1 goto :fail
copy /y HyperFetchHost.exe tests\HyperFetchHost.exe >nul

echo [5/7] Packing self-contained payload archive ...
HyperFetch_Extension_Installer.exe --pack-payload payload.zip
if errorlevel 1 goto :fail

echo [6/7] Compiling single-file installer HyperFetch_Setup.exe ...
"%CSC%" /nologo /target:winexe /optimize+ /platform:anycpu %ICON_FLAG% /res:payload.zip,HyperFetchPayload.zip %REFS% /out:HyperFetch_Setup.exe src_setup\SetupProgram.cs %SHARED_UI_SRC%
if errorlevel 1 goto :fail
if exist payload.zip del /q payload.zip

echo [7/7] Compiling verification suite tests\TestSuite.exe ...
"%CSC%" /nologo /target:exe /optimize+ /platform:anycpu %REFS% /out:tests\TestSuite.exe tests\TestSuite.cs src\DownloadEngine.cs src\Integrity.cs src\DownloadProgressForm.cs src\MainForm.cs src\Dialogs.cs src\NetworkHelpers.cs src\Resolvers.cs src\Automation.cs src\ExtraDialogs.cs %SHARED_UI_SRC%
if errorlevel 1 goto :fail

if /i not "%~1"=="--keep-intermediate" (
    for %%F in (HyperFetch.exe HyperFetchHost.exe HyperFetch_Extension_Installer.exe Hyperfetch.ico HyperFetchExt.zip HyperFetchHost.json config.json downloads.json) do (
        if exist "%%F" del /q "%%F"
    )
)

echo.
echo [OK] Hyperfetch build complete (HyperFetch_Setup.exe + tests\TestSuite.exe).
exit /b 0

:fail
echo.
echo [FAILED] Build stopped with errors.
exit /b 1
