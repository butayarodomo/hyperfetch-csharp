# Hyperfetch (C# / .NET Framework 4.x)

Hyperfetch v1.3.0 is a Windows multi-segment HTTP/HTTPS download accelerator and browser integration suite built in C# 5 for .NET Framework 4.x (`csc.exe`), with zero external NuGet dependencies.

## Features

- **Multi-Segment Download Engine, Queue Concurrency & `.hfpart` Safety** (`src/DownloadEngine.cs`, `src/Models.cs`): Splits range-capable transfers across parallel connections (default `8`), enforces `MaxConcurrentDownloads` queueing with per-item priority ordering, writes active transfers to `.hfpart` temporary files before atomic promotion upon completion/verification, and supports refreshing expired download links (manual dialog + automatic Gofile link refresh on resume) without losing progress. Includes global and per-item/per-host token-bucket speed limiting (`GlobalSpeedLimiter`, `PerItemSpeedLimiter`), `If-Range` / validator-checked resume, and adaptive connection backoff on HTTP `429`/`503`/`403`.
- **Share Host Resolvers & Native HLS Streaming** (`src/Resolvers.cs`, `src/Gofile.cs`): `IShareResolver` plugin registry supporting Gofile (multi-file share picker, guest/custom tokens, dynamic `X-Website-Token`, HTML-vs-binary guard), Google Drive, Pixeldrain, MediaFire, GitHub Releases, and Hugging Face, alongside native `.m3u8` HLS multi-segment downloading (with AES-128 key support) and optional `yt-dlp` integration.
- **Per-Host Rules, SOCKS5 Bridge & Scheduler** (`src/NetworkHelpers.cs`, `src/Automation.cs`): Wildcard per-host rules (custom connection cap, speed limit, `Authorization` header, proxy override), RFC 1928/1929 local HTTP-to-SOCKS5 tunnel bridge (`Socks5LocalBridge`), optional system proxy passthrough, network restore auto-resume (`NetworkWatcher`), and time-window transfer scheduler (including midnight wrap-around).
- **SHA-256, PE Integrity & Post-Download Automation** (`src/Integrity.cs`, `src/Automation.cs`): Captures server `Digest` / `Content-MD5` headers or user-entered expected hashes, displays/copies SHA-256 checksums in the UI, validates PE executables (`FileIntegrity.ValidateCompletedBinary`), and optionally extracts archives (`.zip` with Zip-Slip path traversal blocking, `.7z`/`.rar` via external CLI), triggers Windows Defender CLI scans, or runs post-queue power actions (`ShutdownCountdownDialog`).
- **High-DPI WinForms Desktop UI & Taskbar Progress** (`src/MainForm.cs`, `src/DownloadProgressForm.cs`, `src/Dialogs.cs`, `src/ExtraDialogs.cs`, `src/CustomControls.cs`, `src/Program.cs`): Per-Monitor V2 DPI awareness, 5-tab `OptionsDialog`, multi-select & column-sortable table (`Ctrl`/`Shift`/header checkbox/`Ctrl+A`), batch URL importer (`BatchAddDialog` supporting `[01-10]` / `[a-z]` patterns and `.ef2` lists), drag-and-drop & clipboard monitoring, Windows 7+ taskbar progress overlay (`TaskbarProgressHelper`), delete-with-files confirmation, dark/light themes, and GitHub release update checking (`AppUpdater`).
- **Hardened Local HTTP API, SSE Events & Native Messaging Host** (`src/ExtensionBridge.cs`, `src_host/NativeHostProgram.cs`): Loopback HTTP server (`127.0.0.1:10014`) with Origin allowlist enforcement (`403` on disallowed origins), generated `X-Hyperfetch-Token` / query token authentication (`401` when unauthorized), live Server-Sent Events (`GET /api/events`), batch queueing (`POST /api/batch`), upgraded dark/light web dashboard, and `HyperFetchHost.exe` (`com.hyperfetch.host`) registration for Chromium browsers and Firefox (`HKCU\Software\Mozilla\NativeMessagingHosts\com.hyperfetch.host`).
- **Browser Extension v1.1.0** (`extension/`): Manifest V3 extension (`manifest.json`, `background.js`, `bypass_content.js`, `gofile_content.js`, `popup.html`, `popup.js`) with Firefox `browser_specific_settings` Gecko support, `Alt+Click` temporary capture bypass, native host token synchronization, live queue mini-panel, media stream sniffer with tab badge counter, and page batch link grabber.
- **Single-File Installer & Extension Registrar** (`src_setup/SetupProgram.cs`, `src_installer/ExtensionInstallerProgram.cs`): Compiles into a self-contained `HyperFetch_Setup.exe` embedding `HyperFetchPayload.zip`, supporting per-user installation under `%LOCALAPPDATA%\Programs\HyperFetch`, shortcuts (`Hyperfetch.lnk`), Windows startup registration (`--tray`), uninstaller registration (including Chromium & Mozilla native host cleanup), and silent CLI flags.

## Project Structure

```text
├── build.bat                         # Full 7-step build via .NET Framework csc.exe
├── src/                              # Core engine, WinForms UI, bridge, integrity, Gofile
├── src_host/                         # Native Messaging Host (HyperFetchHost.exe)
├── src_installer/                    # Browser integration & payload packer utility
├── src_setup/                        # Single-file GUI/silent installer & uninstaller
├── extension/                        # Manifest V3 Chrome/Edge/Brave/Firefox extension (v1.1.0)
└── tests/                            # Verification suite (42 tests), benchmarks, and layout checker
```

## Building

Requires Windows with .NET Framework 4.x (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`). No Visual Studio or NuGet restore is required.

```bat
build.bat
```

By default, `build.bat` produces:
- `HyperFetch_Setup.exe` (self-contained single-file installer with embedded payload)
- `tests\TestSuite.exe` (and copies `HyperFetchHost.exe` into `tests\`)

Pass `--keep-intermediate` to retain `HyperFetch.exe`, `HyperFetchHost.exe`, `HyperFetch_Extension_Installer.exe`, and generated `Hyperfetch.ico` / `.zip` / `.json` artifacts in the root directory:

```bat
build.bat --keep-intermediate
```

Additional test/benchmark tools can be built with:
- `tests\build_bench.bat` -> `tests\Bench.exe`
- `tests\build_layoutdump.bat` -> `tests\LayoutDump.exe`

## Installation & CLI Flags

### `HyperFetch_Setup.exe`
- **GUI install**: Run `HyperFetch_Setup.exe` (default target: `%LOCALAPPDATA%\Programs\HyperFetch`, no UAC prompt required).
- **Silent install**:
  ```bat
  HyperFetch_Setup.exe --silent
  HyperFetch_Setup.exe /S --dir="C:\Path\To\HyperFetch"
  ```
- **Uninstall**:
  ```bat
  Uninstall_HyperFetch.exe --uninstall
  Uninstall_HyperFetch.exe --uninstall --silent
  ```

### `HyperFetch.exe`
- Plain launch: opens the desktop dashboard (or activates the existing single-instance window).
- `--tray` (also `/tray`, `-tray`, `--hidden`, `--minimized`, `/minimized`): starts minimized in the system tray.
- `--url <http_or_https_url>` or `/d <http_or_https_url>`: forwards a URL to the running instance or queues it on startup.

### Browser Extension Setup
- Run `HyperFetch_Extension_Installer.exe` (or `--silent` / `/S`) to register `com.hyperfetch.host` in Chromium browsers (`Google\Chrome`, `Microsoft\Edge`, `BraveSoftware\Brave-Browser`, `Chromium`) and Firefox (`HKCU\Software\Mozilla\NativeMessagingHosts\com.hyperfetch.host`).
- Load the unpacked `extension\` directory in `chrome://extensions` (Developer mode -> Load unpacked) or Firefox (`about:debugging#/runtime/this-firefox` -> Load Temporary Add-on -> `extension\manifest.json`).
- Hold `Alt` while clicking a download link in the browser to bypass Hyperfetch capture for that click.

## Testing & Benchmarking

Run the 42-test verification suite (covers dynamic segmentation, pause/resume, native host stdio framing, web dashboard, speed throttling, WinForms UI behavior, protocol misbehavior matrix, PE & SHA-256 integrity, Gofile resolution, PNA CORS/Origin/token/SSE bridge hardening, queue concurrency & priorities, `.hfpart` lifecycle, share resolvers & native HLS `.m3u8`, SOCKS5 bridge, scheduler, ZIP/Zip-Slip guards, and GC `WeakReference` + GDI/USER/SSE leak regression):

```bat
tests\TestSuite.exe
```

Run the UI layout validation tool and loopback multi-connection benchmark:

```bat
tests\build_layoutdump.bat
tests\LayoutDump.exe

tests\build_bench.bat
tests\Bench.exe <url> <connections> <iterations>
```
