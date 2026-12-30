# Scan Studio Performance Benchmarks

## Hardware & Environment

- **Date:** 2026-12-30
- **CPU:** AMD Ryzen 7 7800X3D (8 cores / 16 threads)
- **RAM:** 32 GB (31.1 GB usable)
- **GPU:** AMD Radeon RX 7800 XT (plus integrated AMD Radeon Graphics)
- **OS:** Microsoft Windows 11 Pro (10.0.26300, Build 26300)
- **Scan Studio build:** commit `93e51b9`, Blood `0.0.26`, D3D12 UI (`pkg/ui`), Release build via `build.ps1` (`dist\ScanStudio\ScanStudio.exe`)
- **Reference app:** HP Scan Extended (`HPScan.exe`, HP Digital Imaging `38.0.745.0`, 32-bit Win32/GDI, `C:\Program Files (x86)\HP\HP Scan Extended\bin\HPScan.exe`)
- **Scanner & fixtures:** HP DeskJet 2700 over Wi-Fi; fixtures under `fixtures/deskjet-2700/` (`page-01-200dpi-gray.jpg` `1653×2338`, `page-02-300dpi-color.jpg` `2480×3508`)

---

## 1. Distribution Footprint & Startup (vs. HP Scan Extended)

Startup measured over 3 consecutive runs (run 1 cold, runs 2–3 warm), both configured for the same live HP DeskJet 2700. Scan Studio ran with an isolated temporary `LOCALAPPDATA` containing only `device.json`.

- **Visible main window:** top-level main app window has `IsWindowVisible`, is not DWM-cloaked, and has non-zero bounds.
- **First painted frame:** `PrintWindow(..., PW_RENDERFULLCONTENT)` confirms non-uniform rendered client pixels in the main window.
- *Note on HP Scan Extended:* `HPScan.exe` displays an untitled `600×350` splash window at `67 / 52 / 47 ms` before its main `1024×640` window opens. Scan Studio has no splash screen and probes the scanner asynchronously in the background.

| Metric | HP Scan Extended (`HPScan.exe`) | Scan Studio (Blood) | Comparison |
|---|---:|---:|---|
| Binary / distribution size | 11.51 MB (`HPScan.exe`, excl. WIA driver) | **5.33 MB** (3 files; exe 5.33 MB) | **2.2× smaller** |
| Startup to visible main window (runs 1 / 2 / 3) | 954 / 888 / 962 ms | **185 / 137 / 122 ms** | **~7× faster warm** (5.2× cold) |
| Startup to first painted main frame (runs 1 / 2 / 3) | 997 / 935 / 1,009 ms | **200 / 155 / 141 ms** | **~6.6× faster warm** (5.0× cold) |

---

## 2. Idle Resource Usage (vs. HP Scan Extended)

Measured after warmup (`4.0s` for HP Scan Extended, `2.5s` for Scan Studio) over a `5.0s` idle sampling window (`CPU %` is percentage of 1 logical core).

| Mode & Metric | HP Scan Extended (`HPScan.exe`) | Scan Studio (Blood) |
|---|---:|---:|
| **Visible window** — Working Set / Private Commit | **41.1 MB / 36.7 MB** | 111.0 MB / 141.3 MB |
| **Visible window** — Idle CPU (5s) | **0.0 ms (0.00%)** | **0.0 ms (0.00%)** |
| **Visible window** — Threads / Handles | **10** / 317 | 17 / **309** |
| **Visible window** — GDI / USER objects | 411 / 475 | **24 / 20** |
| **Tray `--background`** — Working Set / Private Commit | *N/A* | 110.1 MB / 139.1 MB |
| **Tray `--background`** — Idle CPU (5s) | *N/A* | **0.0 ms (0.00%)** |
| **Tray `--background`** — Threads / Handles | *N/A* | 16 / 301 |

*Notes:* HP Scan Extended uses classic 32-bit Win32/GDI controls (lower RAM footprint, but 17× more GDI and 24× more USER objects). Scan Studio's higher working set/private commit comes from its D3D12 GPU device/swapchain and DirectWrite text stack, while holding `0.00%` idle CPU in both visible and tray modes.

---

## 3. Scan Studio Image Pipeline (Pure Blood `pkg/image`, Release)

Measured on the DeskJet 2700 fixtures with `brightness = 12`, `contrast = 18`, `saturation = 20`, and JPEG export quality `90` (after 1 warmup iteration: 5× load, 10× preview adjust, 3× full-res export).

| Operation | Page 1 — 200 DPI Gray (`1653×2338`) | Page 2 — 300 DPI Color (`2480×3508`) |
|---|---:|---:|
| Load + preview downscale (`page_from_jpeg`, `848×1200`, 1/2 DCT on 300 DPI) | 18.66 ms/op | 26.37 ms/op |
| Preview color correction (`apply_adjustments_rgba`, `saturation != 0`) | 5.73 ms/op (`5.6 ns/px`) | 6.36 ms/op (`6.2 ns/px`) |
| Preview brightness/contrast LUT (`apply_adjustments_rgba`, `saturation == 0`) | 1.25 ms/op (`1.2 ns/px`) | — |
| Full-res export (decode + adjust + JPEG q=90) | 38.80 ms/op (`23.27 ms` LUT) | 95.29 ms/op |

---

## 4. End-to-End Headless CLI & Internal Hot Paths (Release)

- `ScanStudio.exe --ocr-test fixtures/deskjet-2700/page-01-200dpi-gray.jpg windows` (JPEG decode + Windows OCR `de-DE`, 330 words): **308 ms** cold / **278 ms** warm (in-process warm Windows OCR: **160.0 ms/op**)
- `ScanStudio.exe --ocr-test fixtures/deskjet-2700/page-01-200dpi-gray.jpg paddle` (includes load-time `onnxruntime.dll` SHA-256 verification + JPEG decode + 404-word PP-OCRv5 ONNX inference): **1,906 ms** cold / **1,853 ms** warm (warm 300 DPI Page 2 1/2 DCT decode + PaddleOCR: **1,257 ms/op**)
- `ScanStudio.exe --proof-screenshots <dir>` (load-time `onnxruntime.dll` SHA-256 check + headless D3D12 init + 2 DeskJet JPEGs + PaddleOCR + color adjustment + 5 full offscreen PNG renders): **2,047 ms** cold / **2,089 ms** warm
- Preview display pipeline (`page_display_rgba_from_parts`, `848×1200`, `0°` zero-copy rotation): **6.43 ms/op** (`90°` cache-tiled rotation: **2.07 ms/op**)
- Multipage searchable PDF assembly (`build_pdf_bytes`, 2 JPEG pages + 382 WinAnsi OCR words): **0.63 ms/op**
- Zero-clone UI session snapshot (`sync_ui_from_session`, 2 pages + 382 OCR words): **0.4 µs/op**
- Zero-clone active page reorder (`doc_reorder_active`, per swap): **0.2 µs/op**
