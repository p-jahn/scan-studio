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
| Distribution size (`dist\ScanStudio`) | 267.77 MB (645 files) | **5.26 MB (3 files; exe 5.26 MB)** | 51× smaller, 215× fewer files |
| Startup to visible window (runs 1 / 2 / 3) | 766 / 451 / 451 ms | **120 / 111 / 115 ms** | 4.0× faster warm (6.4× cold) |
| Startup to first painted frame (runs 1 / 2 / 3) | 789 / 479 / 470 ms | **136 / 129 / 125 ms** | 3.7× faster warm (5.8× cold) |

---

## 2. Idle Resource Usage

Measured after a 2.5s warmup over a 5.0s idle sampling window (`CPU %` is percentage of 1 logical core).

| Mode & Metric | `main` (.NET WPF) | `blood-rewrite` (Blood 0.0.26) |
|---|---:|---:|
| **Visible window** — Working Set / Private Commit | 140.8 MB / **75.5 MB** | **109.8 MB** / 138.2 MB |
| **Visible window** — Idle CPU (5s) | **46.9 ms (0.94%)** | 78.1 ms (1.56%) |
| **Visible window** — Threads / Handles / GDI / USER | 27 / 1,093 / 32 / 35 | **16 / 302 / 24 / 19** |
| **Tray `--background`** — Working Set / Private Commit | **96.1 MB / 28.1 MB** | 108.6 MB / 139.0 MB |
| **Tray `--background`** — Idle CPU (5s) | 62.5 ms (1.25%) | **15.6 ms (0.31%)** |
| **Tray `--background`** — Threads / Handles / GDI / USER | 27 / 529 / 15 / 19 | **16 / 297 / 15 / 11** |

---

## 3. Preview Loading, Color Correction & Full-Res Export

Measured in Release mode with `brightness = 12`, `contrast = 18`, `saturation = 20`, and JPEG export quality `90` (after 1 warmup iteration: 5× load, 10× preview adjust, 3× full-res export).

| Operation | `main` (.NET WPF / WIC) | `blood-rewrite` (pure Blood `pkg/image`) | Difference |
|---|---:|---:|---|
| **Page 1 — 200 DPI grayscale (`1653×2338`)** | | | |
| Load + preview downscale (`FromJpeg` / `page_from_jpeg`) | **16.21 ms/op** (`1400×1980`) | 20.03 ms/op (`848×1200`) | `main` 1.24× faster (WIC decode-time scaling) |
| Preview color correction (`Apply` / `apply_adjustments_rgba`) | 26.10 ms/op (`9.4 ns/px`, 7.94 MB GC alloc/op) | **6.88 ms/op** (**6.8 ns/px**, **~3.9 MB, no GC**) | 3.8× faster wall (1.4× faster/px) |
| Full-res export (decode + adjust + JPEG q=90, `912 KB`) | 58.12 ms/op | **44.49 ms/op** | 1.31× faster |
| **Page 2 — 300 DPI color (`2480×3508`)** | | | |
| Load + preview downscale (`FromJpeg` / `page_from_jpeg`) | **40.99 ms/op** (`1400×1980`) | 42.93 ms/op (`848×1200`) | ~parity |
| Preview color correction (`Apply` / `apply_adjustments_rgba`) | 24.89 ms/op (`9.0 ns/px`, 7.94 MB GC alloc/op) | **7.01 ms/op** (**6.9 ns/px**, **~3.9 MB, no GC**) | 3.6× faster wall (1.3× faster/px) |
| Full-res export (decode + adjust + JPEG q=90, `1960 KB`) | 127.14 ms/op | **102.30 ms/op** | 1.24× faster |

---

## 4. End-to-End Headless CLI Timings (`blood-rewrite` Release)

- `ScanStudio.exe --paddle-test page-01-200dpi-gray.jpg` (cold start + JPEG decode + 395-word PaddleOCR ONNX inference): 1,998 ms
- `ScanStudio.exe --proof-screenshots <dir>` (cold start + headless D3D12 init + 2 DeskJet JPEGs + PaddleOCR + color adjustment + 3 full 1280×860 PNG renders): 2,110 ms
