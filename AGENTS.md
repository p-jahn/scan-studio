# Entire

This repository is mirrored to Entire. Local agent hook files (`.agents/hooks.json`, `.amp/plugins/entire.ts`) are gitignored, so on a fresh clone set up Entire for your agent before committing:

- **Antigravity (agy):** run `entire enable --agent antigravity` (or `entire agent add antigravity`) to install git hooks and generate `.agents/hooks.json`.
- **Amp:** run `entire enable --agent amp` (or `entire agent add amp`, requires `entire-agent-amp` on `PATH`) to install git hooks, enable `external_agents` in `.entire/settings.local.json`, and generate `.amp/plugins/entire.ts`.

# Headless Verification & Visual Proof

Do not pop up visible GUI windows when testing or gathering proof. Use the real scan fixtures under `fixtures/local/deskjet-2700/` and `pkg/ui`'s headless D3D12 offscreen renderer:

1. **Checks & headless tests:** Run `blood check` and `blood test` (covers JPEG decoding/patching, mDNS parsing, pure-Blood PaddleOCR, Windows OCR, and PDF export against the DeskJet 2700 fixtures).
2. **Headless PaddleOCR CLI check:** Run `blood run scan_studio.main -- --paddle-test fixtures/local/deskjet-2700/page-01-200dpi-gray.jpg` to verify end-to-end OCR word recognition and bounding boxes.
3. **Headless UI screenshots:** Run `blood run scan_studio.main -- --proof-screenshots <output-dir>` to render and save offscreen D3D12 PNG captures (`01-scan-paddle-ocr.png`, `02-color-adjusted.png`, `03-mcp-tab.png`) with zero visible windows.
4. **Adding new headless UI captures:** Drive `ui.app.Runner.open_headless<WinId, UiMsg>(ui.BackingScale.Scale1x)` through `r.next(...)` with `draw_app`, stage state transitions and `r.invalidate(.Main)` across ticks, capture frames via `r.with_window(.Main, { mut win => win.screenshot(path) })`, then call `r.request_quit()`.
5. **Inspect outputs:** Open the generated PNGs to visually verify layout, rendering, and the behavior under test before reporting results.
