# Scan Studio (Blood)

A native Windows desktop scanner app written in [Blood](https://github.com/anomalyco/blood) with **zero .NET dependencies** and **zero bundled external DLLs** (pure native Win32, Direct3D 12, DirectWrite, WIC, and WinRT COM OCR). Tested with the HP DeskJet 2700 over Wi-Fi; other eSCL scanners are not verified.

- Automatic mDNS device discovery (`_uscan._tcp.local.` / `_uscans._tcp.local.`) and offline/reconnect detection.
- Fast 75 DPI preview, selectable DPI and color mode, and multipage PDF 1.4 export with timestamped filenames.
- Rotate, reorder, delete/restore (recycle bin), and adjust brightness, contrast, and saturation per page.
- Local OCR for searchable PDFs with interactive word highlight previews:
  - **Windows OCR** (native WinRT COM, no .NET) built in (`de-DE` / `en-US`).
  - **PaddleOCR (PP-OCRv5)** available as an optional on-demand download (SHA-256 verified, stored under `%LOCALAPPDATA%\ScanStudio\paddleocr\`).
- HP device status, capabilities, and ink information where supported.
- Light/dark mode, Windows accent color, and German/English follow Windows automatically; window size and position (including Aero Snap) are persisted.
- Runs in the Windows system tray when closed (left-click to reopen, right-click to open or quit, `--background` to start hidden, single-instance reopen).
- Optional local MCP server (`127.0.0.1` Streamable HTTP with SSE `notifications/progress` and `requestId` deduplication, plus `--mcp-stdio` bridge) for AI clients.

## Build and run

Requires Windows 10/11 x64, [Blood](https://github.com/anomalyco/blood), Clang 16+ / `lld-link`, and Visual Studio C++ Build Tools + Windows SDK. No .NET SDK or runtime is required.

Open PowerShell in the repository folder and run:

```powershell
pwsh -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

Then double-click `Scan Studio.cmd` (or run `.\dist\ScanStudio\ScanStudio.exe`). Pass `--background` to start minimized to the system tray.

For quick command-line verification:

```powershell
# 1× 75 DPI scan + Windows OCR + PDF export against a connected scanner
.\dist\ScanStudio\ScanStudio.exe --scan-test .\test-scan.pdf

# On-demand PaddleOCR download + recognition test on a local JPEG
.\dist\ScanStudio\ScanStudio.exe --paddle-test .\path\to\page.jpg
```

## MCP access

In **Background & MCP**, enable local access (starts/stops immediately without restarting) and copy the **Streamable HTTP** or **stdio** configuration for your client. Access is limited to `127.0.0.1` and requires the bearer token in the copied configuration.

## License

Original code: [0BSD](LICENSE). Dependencies retain their own licenses; see [third-party notices](THIRD-PARTY-NOTICES.md).
