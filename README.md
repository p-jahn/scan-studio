# Scan Studio

A Windows desktop Jellyware for scanning and printer information, to replace the not-so-great HP ~~bloat~~ app. Tested with the HP DeskJet 2700 over Wi-Fi; other eSCL scanners are not verified.

- Automatic device discovery and offline/reconnect detection.
- Fast preview, selectable DPI and color mode, and multipage PDF export.
- Rotate, reorder, delete, and adjust brightness, contrast, and saturation per page.
- Local Windows OCR or PaddleOCR for searchable PDFs, with recognized text visible on hover.
- HP device status and ink information where supported.
- Light/dark mode and German/English follow Windows automatically.

## Build and run

Requires Windows 11 x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on `PATH`.

Download or clone the repository, open PowerShell in its folder, and run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

Then double-click `Scan Studio.cmd`. The build downloads dependencies and OCR models automatically; no Python or GPU setup is needed.

Keep the printer on the same network. Allow discovery through Windows Firewall only on trusted private networks; if discovery fails, enter its address under **Advanced**.

Windows OCR needs the selected document language installed in Windows. PaddleOCR includes its own multilingual Latin model. Both run locally; OCR results can contain mistakes.

Pages remain in memory until exported. There is no autosave or recovery after a crash.

## License

Original code: [0BSD](LICENSE). Dependencies retain their own licenses; see [third-party notices](THIRD-PARTY-NOTICES.md).

AI was used to create this.