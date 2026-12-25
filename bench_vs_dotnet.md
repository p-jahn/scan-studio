# Scan Studio Benchmark: `main` (.NET WPF) vs `blood-rewrite` (Blood 0.0.23)

## Hardware & Environment

- **Date:** 2026-12-25
- **CPU:** AMD Ryzen 7 7800X3D (8 cores / 16 threads)
- **RAM:** 32 GB (31.1 GB usable)
- **GPU:** AMD Radeon RX 7800 XT (plus integrated AMD Radeon Graphics)
- **OS:** Microsoft Windows 11 Pro (10.0.26300, Build 26300)
- **`main` build:** commit `bfd4182`, .NET WPF (`net10.0-windows10.0.19041.0`), published `Release` `win-x64` `--self-contained true` with `.NET SDK 11.0.101`
- **`blood-rewrite` build:** commit `c645ad6`, Blood `0.0.23` (`#5451f8f8`), D3D12 UI (`pkg/ui`), Release build via `build.ps1`
- **Test fixtures:** Real HP DeskJet 2700 scans (`page-01-200dpi-gray.jpg` `1653×2338`, `page-02-300dpi-color.jpg` `2480×3508`)
- **Isolation:** Both apps launched with a fresh temporary `LOCALAPPDATA` directory so neither used an existing profile or competed for the single-instance mutex.

---

## 1. Distribution Footprint & Startup

Startup measured over 3 consecutive runs (run 1 cold, runs 2–3 warm). "Visible" = `MainWindowHandle != 0`, `IsWindowVisible`, and not DWM-cloaked; "First painted frame" = `PrintWindow(..., PW_RENDERFULLCONTENT)` confirms non-uniform rendered client pixels.

| Metric | `main` (.NET WPF) | `blood-rewrite` (Blood 0.0.23) | Difference |
|---|---:|---:|---|
| Distribution size (`dist\ScanStudio`) | 267.77 MB (645 files) | **5.36 MB (4 files; exe 5.27 MB)** | 50× smaller, 161× fewer files |
| Startup to visible window (runs 1 / 2 / 3) | 766 / 451 / 451 ms | **131 / 109 / 94 ms** | 4.1× faster warm (5.8× cold) |
| Startup to first painted frame (runs 1 / 2 / 3) | 789 / 479 / 470 ms | **149 / 118 / 107 ms** | 4.1× faster warm (5.3× cold) |

---

## 2. Idle Resource Usage

Measured after a 2.5s warmup over a 5.0s idle sampling window (`CPU %` is percentage of 1 logical core).

| Mode & Metric | `main` (.NET WPF) | `blood-rewrite` (Blood 0.0.23) |
|---|---:|---:|
| **Visible window** — Working Set / Private Commit | 140.8 MB / **75.5 MB** | **75.9 MB** / 89.8 MB |
| **Visible window** — Idle CPU (5s) | 46.9 ms (0.94%) | 46.9 ms (0.94%) |
| **Visible window** — Threads / Handles / GDI / USER | 27 / 1,093 / 32 / 35 | **16 / 294 / 18 / 16** |
| **Tray `--background`** — Working Set / Private Commit | 96.1 MB / **28.1 MB** | **70.3 MB** / 85.1 MB |
| **Tray `--background`** — Idle CPU (5s) | 62.5 ms (1.25%) | **31.2 ms (0.62%)** |
| **Tray `--background`** — Threads / Handles / GDI / USER | 27 / 529 / 15 / 19 | **16 / 289 / 7 / 8** |

---

## 3. Preview Loading, Color Correction & Full-Res Export

Measured in Release mode with `brightness = 12`, `contrast = 18`, `saturation = 20`, and JPEG export quality `90` (after 1 warmup iteration: 5× load, 10× preview adjust, 3× full-res export).

| Operation | `main` (.NET WPF / WIC) | `blood-rewrite` (pure Blood `pkg/image`) | Difference |
|---|---:|---:|---|
| **Page 1 — 200 DPI grayscale (`1653×2338`)** | | | |
| Load + preview downscale (`FromJpeg` / `page_from_jpeg`) | **16.21 ms/op** (`1400×1980`) | 20.12 ms/op (`848×1200`) | `main` 1.24× faster (WIC decode-time scaling) |
| Preview color correction (`Apply` / `apply_adjustments_rgba`) | 26.10 ms/op (`9.4 ns/px`, 7.94 MB GC alloc/op) | **6.68 ms/op** (**6.6 ns/px**, **~3.9 MB, no GC**) | 3.9× faster wall (1.4× faster/px) |
| Full-res export (decode + adjust + JPEG q=90, `912 KB`) | 58.12 ms/op | **43.03 ms/op** | 1.35× faster |
| **Page 2 — 300 DPI color (`2480×3508`)** | | | |
| Load + preview downscale (`FromJpeg` / `page_from_jpeg`) | **40.99 ms/op** (`1400×1980`) | 43.15 ms/op (`848×1200`) | ~parity |
| Preview color correction (`Apply` / `apply_adjustments_rgba`) | 24.89 ms/op (`9.0 ns/px`, 7.94 MB GC alloc/op) | **6.68 ms/op** (**6.6 ns/px**, **~3.9 MB, no GC**) | 3.7× faster wall (1.4× faster/px) |
| Full-res export (decode + adjust + JPEG q=90, `1960 KB`) | 127.14 ms/op | **99.35 ms/op** | 1.28× faster |

---

## 4. End-to-End Headless CLI Timings (`blood-rewrite` Release)

- `ScanStudio.exe --paddle-test page-01-200dpi-gray.jpg` (cold start + JPEG decode + 395-word PaddleOCR ONNX inference): 1,265 ms
- `ScanStudio.exe --proof-screenshots <dir>` (cold start + headless D3D12 init + 2 DeskJet JPEGs + PaddleOCR + color adjustment + 3 full 1280×860 PNG renders): 1,395 ms
