# Scan Studio Benchmark: `main` (.NET WPF) vs `blood-rewrite` (Blood 0.0.26)

## Hardware & Environment

- **Date:** 2026-12-29
- **CPU:** AMD Ryzen 7 7800X3D (8 cores / 16 threads)
- **RAM:** 32 GB (31.1 GB usable)
- **GPU:** AMD Radeon RX 7800 XT (plus integrated AMD Radeon Graphics)
- **OS:** Microsoft Windows 11 Pro (10.0.26300, Build 26300)
- **`main` build:** commit `bfd4182`, .NET WPF (`net10.0-windows10.0.19041.0`), published `Release` `win-x64` `--self-contained true` with `.NET SDK 11.0.101`
- **`blood-rewrite` build:** Blood `0.0.26` (`#2be6ca2d`), D3D12 UI (`pkg/ui`), native embedded `.ico` & `VERSIONINFO`, Release build via `build.ps1`
- **Test fixtures:** Real HP DeskJet 2700 scans (`page-01-200dpi-gray.jpg` `1653×2338`, `page-02-300dpi-color.jpg` `2480×3508`)
- **Isolation:** Both apps launched with a fresh temporary `LOCALAPPDATA` directory so neither used an existing profile or competed for the single-instance mutex.

---

## 1. Distribution Footprint & Startup

Startup measured over 3 consecutive runs (run 1 cold, runs 2–3 warm). "Visible" = `MainWindowHandle != 0`, `IsWindowVisible`, and not DWM-cloaked; "First painted frame" = `PrintWindow(..., PW_RENDERFULLCONTENT)` confirms non-uniform rendered client pixels.

| Metric | `main` (.NET WPF) | `blood-rewrite` (Blood 0.0.26) | Difference |
|---|---:|---:|---|
| Distribution size (`dist\ScanStudio`) | 267.77 MB (645 files) | **5.32 MB (3 files; exe 5.32 MB)** | 50× smaller, 215× fewer files |
| Startup to visible window (runs 1 / 2 / 3) | 766 / 451 / 451 ms | **194 / 124 / 109 ms** | 3.9× faster warm (3.9× cold) |
| Startup to first painted frame (runs 1 / 2 / 3) | 789 / 479 / 470 ms | **217 / 140 / 126 ms** | 3.6× faster warm (3.6× cold) |

---

## 2. Idle Resource Usage

Measured after a 2.5s warmup over a 5.0s idle sampling window (`CPU %` is percentage of 1 logical core).

| Mode & Metric | `main` (.NET WPF) | `blood-rewrite` (Blood 0.0.26) |
|---|---:|---:|
| **Visible window** — Working Set / Private Commit | 140.8 MB / **75.5 MB** | **113.9 MB** / 142.4 MB |
| **Visible window** — Idle CPU (5s) | 46.9 ms (0.94%) | **0.0 ms (0.00%)** |
| **Visible window** — Threads / Handles / GDI / USER | 27 / 1,093 / 32 / 35 | **16 / 300 / 24 / 19** |
| **Tray `--background`** — Working Set / Private Commit | **96.1 MB / 28.1 MB** | 110.1 MB / 139.2 MB |
| **Tray `--background`** — Idle CPU (5s) | 62.5 ms (1.25%) | **0.0 ms (0.00%)** |
| **Tray `--background`** — Threads / Handles / GDI / USER | 27 / 529 / 15 / 19 | **16 / 301 / 18 / 18** |

---

## 3. Preview Loading, Color Correction & Full-Res Export

Measured in Release mode with `brightness = 12`, `contrast = 18`, `saturation = 20`, and JPEG export quality `90` (after 1 warmup iteration: 5× load, 10× preview adjust, 3× full-res export).

| Operation | `main` (.NET WPF / WIC) | `blood-rewrite` (pure Blood `pkg/image`) | Difference |
|---|---:|---:|---|
| **Page 1 — 200 DPI grayscale (`1653×2338`)** | | | |
| Load + preview downscale (`FromJpeg` / `page_from_jpeg`) | **16.21 ms/op** (`1400×1980`) | 18.66 ms/op (`848×1200`) | `main` 1.15× faster |
| Preview color correction (`Apply` / `apply_adjustments_rgba`) | 26.10 ms/op (`9.4 ns/px`, 7.94 MB GC alloc/op) | **5.73 ms/op** (**5.6 ns/px**, ~3.9 MB, no GC; **1.25 ms/op** / **1.2 ns/px** via LUT when `saturation = 0`) | 4.6× faster wall (20.9× faster with grayscale LUT) |
| Full-res export (decode + adjust + JPEG q=90, `912 KB`) | 58.12 ms/op | **38.80 ms/op** (`23.27 ms/op` with grayscale LUT) | 1.50× faster (2.50× faster with LUT) |
| **Page 2 — 300 DPI color (`2480×3508`)** | | | |
| Load + preview downscale (`FromJpeg` / `page_from_jpeg`, 1/2 DCT scaling) | 40.99 ms/op (`1400×1980`) | **26.37 ms/op** (`848×1200`) | **1.55× faster than WIC** |
| Preview color correction (`Apply` / `apply_adjustments_rgba`) | 24.89 ms/op (`9.0 ns/px`, 7.94 MB GC alloc/op) | **6.36 ms/op** (**6.2 ns/px**, ~3.9 MB, no GC) | 3.9× faster wall |
| Full-res export (decode + adjust + JPEG q=90, `1960 KB`) | 127.14 ms/op | **95.29 ms/op** | 1.33× faster |

---

## 4. End-to-End Headless CLI & Internal Hot-Path Timings (`blood-rewrite` Release)

- `ScanStudio.exe --paddle-test page-01-200dpi-gray.jpg` (includes load-time `onnxruntime.dll` SHA-256 verification + JPEG decode + 395-word PaddleOCR ONNX inference): 1,377 ms (1,229 ms warm)
- `ScanStudio.exe --proof-screenshots <dir>` (includes load-time `onnxruntime.dll` SHA-256 verification + headless D3D12 init + 2 DeskJet JPEGs + PaddleOCR + color adjustment + 3 full PNG renders): 1,440 ms
- Warm 300 DPI Page 2 (`2480×3508`) 1/2 DCT decode to 1536 px + PaddleOCR inference: 1,257 ms/op
- Warm Windows OCR (`page-01-200dpi-gray.jpg`, event-driven `OcrCompletedHandler`, 302 words): 160.0 ms/op
- Preview display pipeline (`page_display_rgba_from_parts`, `848×1200`, `0°` zero-copy rotation): 6.43 ms/op (`90°` cache-tiled rotation: 2.07 ms/op)
- Multipage searchable PDF assembly (`build_pdf_bytes`, 2 JPEG pages + 382 WinAnsi OCR words): 0.63 ms/op
- Zero-clone UI session snapshot (`sync_ui_from_session`, 2 pages + 382 OCR words): 0.4 µs/op
- Zero-clone active page reorder (`doc_reorder_active`, per swap): 0.2 µs/op
