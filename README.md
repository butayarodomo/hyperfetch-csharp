# Hyperfetch (C# / .NET Framework 4.x)

Hyperfetch v1.2.0 is a Windows multi-segment HTTP/HTTPS download accelerator and browser integration suite built in C# 5 for .NET Framework 4.x (`csc.exe`), with zero external NuGet dependencies.

## Features

- **Multi-Segment Download Engine & Dynamic Work-Stealing** (`src/DownloadEngine.cs`): Splits range-capable transfers across parallel connections (default `8`), dynamically splitting the largest remaining segment when workers finish early. Includes token-bucket global speed limiting (`GlobalSpeedLimiter`), `If-Range` / validator-checked resume, adaptive connection throttling on HTTP `429`/`503`, `403` concurrency backoff, and transparent fallback to single-stream mode when servers ignore `Range` headers.
- **Gofile Share Resolution** (`src/Gofile.cs`): Resolves `gofile.io/d/<id>` share URLs via guest/custom account tokens, dynamic `X-Website-Token` generation, optional API-scoped HTTP proxy support (`ProxyUrl` / `ProxyForAllRequests`), and HTML-vs-binary guards so share pages are never written as corrupt binaries.
- **SHA-256 & PE Integrity Verification** (`src/Integrity.cs`, `src/Models.cs`): Captures server `Digest` / `Content-MD5` headers or user-supplied digests, computes whole-file SHA-256 hashes, spot-checks partial files before resuming, verifies available disk space, and structurally validates Portable Executable (`.exe`, `.dll`, `.sys`, etc.) section bounds (`FileIntegrity.ValidateCompletedBinary`).
- **Dark & Light WinForms Desktop UI & Hex Core Icon** (`src/MainForm.cs`, `src/DownloadProgressForm.cs`, `src/Dialogs.cs`, `src/CustomControls.cs`, `src/DarkTheme.cs`, `src/IconFactory.cs`): Double-buffered WinForms dashboard with category rail (`All Downloads`, `Unfinished`, `Finished`, `Compressed`, `Programs`, `Video`, `Music`, `Documents`, `General`), live byte-segment visualizer, system tray integration (`--tray` startup support), dark/light theme switching, and the **Hex Core** (`Hyperfetch.ico`) UI-toned vector icon (`#191B22` -> `#0F1016` rounded hexagon, `#56A8F5` -> `#A367F7` border, stylized `H` monogram with V-bridge and pulse diamond).
- **Local HTTP Bridge, Web Dashboard & Native Messaging Host** (`src/ExtensionBridge.cs`, `src_host/NativeHostProgram.cs`): Loopback HTTP API & dark/light web dashboard on port `10014` (`/api/ping`, `/api/status`, `/api/downloads`, `/api/action`) with Private Network Access CORS headers, paired with `HyperFetchHost.exe` (`com.hyperfetch.host`) stdio native messaging for Chromium browsers.
- **Browser Extension v1.0.4** (`extension/`): Manifest V3 extension (`manifest.json`, `background.js`, `gofile_content.js`, `popup.html`, `popup.js`) supporting automatic download interception, request header/cookie forwarding, context menu capture, configurable extension/excluded-host filters, and HTTP-to-native-host fallback.
- **Single-File Installer & Extension Registrar** (`src_setup/SetupProgram.cs`, `src_installer/ExtensionInstallerProgram.cs`): Compiles into a self-contained `HyperFetch_Setup.exe` embedding `HyperFetchPayload.zip`, supporting per-user installation under `%LOCALAPPDATA%\Programs\HyperFetch`, shortcuts (`Hyperfetch.lnk`), Windows startup registration (`--tray`), uninstaller registration, and silent CLI flags.

## Project Structure

```text
├── build.bat                         # Full 7-step build via .NET Framework csc.exe
├── src/                              # Core engine, WinForms UI, bridge, integrity, Gofile
├── src_host/                         # Native Messaging Host (HyperFetchHost.exe)
├── src_installer/                    # Browser integration & payload packer utility
├── src_setup/                        # Single-file GUI/silent installer & uninstaller
├── extension/                        # Manifest V3 Chrome/Edge/Brave extension (v1.0.4)
└── tests/                            # Verification suite, benchmarks, and layout checker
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
- Run `HyperFetch_Extension_Installer.exe` (or `--silent` / `/S`) to register `com.hyperfetch.host` in `HKCU\Software\{Google\Chrome,Microsoft\Edge,BraveSoftware\Brave-Browser,Chromium}\NativeMessagingHosts\com.hyperfetch.host`.
- Load the unpacked `extension\` directory in `chrome://extensions` (Developer mode -> Load unpacked).

## Testing & Benchmarking

Run the 29-test verification suite (covers dynamic segmentation, pause/resume, native host stdio framing, web dashboard, speed throttling, WinForms UI behavior, protocol misbehavior matrix, PE & SHA-256 integrity, Gofile resolution, PNA CORS bridge, and startup-latency guards):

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
