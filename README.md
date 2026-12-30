# Scan Studio

A Windows desktop scanner app written in [Blood](https://github.com/anomalyco/blood). Tested with the HP DeskJet 2700 over Wi-Fi; other eSCL scanners are not verified.

<a href="docs/screenshots/scan-dark.png">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/scan-dark.png">
    <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/scan-light.png">
    <img alt="Scan Studio main window" src="docs/screenshots/scan-dark.png" width="800">
  </picture>
</a>

<details>
<summary>More screenshots (OCR hover &amp; image correction)</summary>

### Interactive OCR hover

<a href="docs/screenshots/ocr-hover.gif"><img alt="Interactive OCR hover" src="docs/screenshots/ocr-hover.gif" width="800"></a>

### Color adjustments &amp; rotation

<a href="docs/screenshots/color-adjusted.png"><img alt="Color adjustments and rotation" src="docs/screenshots/color-adjusted.png" width="800"></a>

</details>

## Features

- Automatic mDNS device discovery (`_uscan._tcp.local.` / `_uscans._tcp.local.`) and offline/reconnect detection.
- Fast 75 DPI preview, selectable DPI and color mode, automatic upright orientation detection via parallel 4-way Windows OCR (**Auto-rotate** toggle and `page_auto_rotate` MCP tool), and multipage PDF 1.4 export with timestamped filenames and ISO A4 page sizing.
- Rotate (CW / CCW), reorder, delete/restore (recycle bin), and adjust brightness, contrast, and saturation per page.
- Local OCR for searchable PDFs with interactive word highlight previews:
  - **Windows OCR** built in (`de-DE` / `en-US`).
  - **PaddleOCR (PP-OCRv5)** available as an optional on-demand download (SHA-256 verified, stored under `%LOCALAPPDATA%\ScanStudio\paddleocr\`).
- HP device status, capabilities, and ink information where supported.
- Light/dark mode, Windows accent color, and German/English follow Windows automatically; window size and position (including Aero Snap) are persisted.
- Runs in the Windows system tray when closed (left-click to reopen, right-click to open or quit, `--background` to start hidden, single-instance reopen).
- Optional local MCP server (`127.0.0.1` Streamable HTTP with SSE `notifications/progress` and `requestId` deduplication, plus `--mcp-stdio` bridge) for AI clients.
- See [BENCHMARKS.md](BENCHMARKS.md) for startup, idle resource, and image/OCR pipeline numbers (including a comparison against HP Scan Extended).

## Build and run

Requires Windows 10/11 x64, [Blood](https://github.com/anomalyco/blood), Clang 16+ / `lld-link`, and Visual Studio C++ Build Tools + Windows SDK.

Open PowerShell in the repository folder and run:

```powershell
pwsh -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

Then double-click `Scan Studio.cmd` (or run `.\dist\ScanStudio\ScanStudio.exe`). Pass `--background` to start minimized to the system tray.

For quick command-line verification:

```powershell
# 1× 75 DPI scan + Windows OCR + PDF export against a connected scanner
.\dist\ScanStudio\ScanStudio.exe --scan-test .\test-scan.pdf

# Headless OCR test (PaddleOCR and Windows OCR) on a local JPEG
.\dist\ScanStudio\ScanStudio.exe --ocr-test .\fixtures\deskjet-2700\page-01-200dpi-gray.jpg
```

## MCP access

In **Background & MCP**, enable local access (starts/stops immediately without restarting) and copy the **Streamable HTTP** or **stdio** configuration for your client. Access is limited to `127.0.0.1` and requires the bearer token in the copied configuration.

## License

Original code: [0BSD](LICENSE). Dependencies retain their own licenses; see [third-party notices](THIRD-PARTY-NOTICES.md).
