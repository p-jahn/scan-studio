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

PDFs default to `%USERPROFILE%\scans`. Removed pages can be restored until the document is saved or a new one is started. Unsaved pages are lost when the app exits.

## MCP access

In **Background & MCP**, enable local access and copy the **Streamable HTTP** or **stdio** configuration for your client. Keep Scan Studio running; all clients and the UI share the same document. Access is limited to this computer and requires the token in the copied configuration, so keep it private.

MCP clients can read device information, scan and manage pages, adjust images, run OCR, search text, and export PDFs. Compatible clients can display estimated scan progress.

OCR and image processing stay local, but an AI client may send retrieved scans or text to its provider. Only connect trusted clients.

## License

Original code: [0BSD](LICENSE). Dependencies retain their own licenses; see [third-party notices](THIRD-PARTY-NOTICES.md).

AI was used to create this.
