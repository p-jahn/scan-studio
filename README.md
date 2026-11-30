# Scan Studio

A Windows desktop Jellyware for scanning and printer information, to replace the not-so-great HP ~~bloat~~ app. Tested with the HP DeskJet 2700 over Wi-Fi; other eSCL scanners are not verified.

- Automatic device discovery and offline/reconnect detection.
- Fast preview, selectable DPI and color mode, and multipage PDF export.
- Rotate, reorder, delete, and adjust brightness, contrast, and saturation per page.
- Local Windows OCR or PaddleOCR for searchable PDFs, with recognized text visible on hover.
- HP device status and ink information where supported.
- Light/dark mode and German/English follow Windows automatically.
- Background tray mode and an optional local MCP server for AI clients.

## Build and run

Requires Windows 11 x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on `PATH`.

Download or clone the repository, open PowerShell in its folder, and run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

Then double-click `Scan Studio.cmd`. The build downloads dependencies and OCR models automatically; no Python or GPU setup is needed.

Keep the printer on the same network. Allow discovery through Windows Firewall only on trusted private networks; if discovery fails, enter its address under **Advanced**.

Windows OCR needs the selected document language installed in Windows. PaddleOCR includes its own multilingual Latin model. Both run locally; OCR results can contain mistakes.

Closing the window keeps Scan Studio running in the system tray. Click its icon to reopen; right-click it to quit. Start `ScanStudio.exe --background` to skip opening the window.

PDFs default to `%USERPROFILE%\scans`. Removed pages can be restored in the UI or through MCP until a successful full-document export or starting a new document. Adding more scans does not clear them. Pages stay in memory while the app runs; quitting or a crash loses unsaved work.

## MCP access

In **Background & MCP**, enable local access and copy the connection configuration for your client. Choose **Streamable HTTP** or **stdio** to match the client. Keep Scan Studio running, including for stdio connections; all clients and the UI share one document. Access is off until enabled and only listens on `127.0.0.1`, authenticated with a per-profile token. Keep the copied configuration private.

Tools provide device diagnostics, scanning, page previews, adjustments, page order/removal/restoration, Windows/Paddle OCR, text search and PDF export. Long-running operations return job IDs for status and cancellation. Reuse a request ID when retrying an interrupted scan/export call, so it does not run twice. Editing tools require the current document revision to avoid overwriting another client's changes.

OCR and image processing stay local, but an AI client may send retrieved scans or text to its provider. Only connect trusted clients. PDF export accepts absolute paths; replacing an existing file requires explicit permission.

## License

Original code: [0BSD](LICENSE). Dependencies retain their own licenses; see [third-party notices](THIRD-PARTY-NOTICES.md).

AI was used to create this.
