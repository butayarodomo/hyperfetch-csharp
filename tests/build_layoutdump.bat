@echo off
setlocal
cd /d "%~dp0.."
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set REFS=/r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll
"%CSC%" /nologo /target:exe /optimize+ /platform:anycpu %REFS% /out:tests\LayoutDump.exe tests\LayoutDump.cs src\DownloadEngine.cs src\Integrity.cs src\DownloadProgressForm.cs src\MainForm.cs src\Dialogs.cs src\NetworkHelpers.cs src\Resolvers.cs src\Automation.cs src\ExtraDialogs.cs src\Models.cs src\DarkTheme.cs src\CustomControls.cs src\IconFactory.cs src\ExtensionBridge.cs src\Gofile.cs
if errorlevel 1 exit /b 1
echo [OK] LayoutDump built
