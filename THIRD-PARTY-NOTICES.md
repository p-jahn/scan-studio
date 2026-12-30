# Third-party components

Scan Studio's original code is licensed under [0BSD](LICENSE). Dependencies retain their own licenses; 0BSD does not relicense them.

## Blood standard library and packages

Scan Studio is built with [Blood](https://github.com/anomalyco/blood) (`v0.0.28`) and links Blood's standard library (`std`) and first-party packages (`ui`, `ui.app`, `ui.tokens`, `http`, `tls`, `tls.awslc`, `image`, `xml`, `zip`, and their transitive Blood packages, pinned in [package.lock](package.lock)).

| Component | Source | License |
| --- | --- | --- |
| Blood `std` and first-party packages (`ui`, `ui.app`, `http`, `tls`, `tls.awslc`, `tls.io`, `image`, `xml`, `zip`, `abi`, `color`, `gpu`, `html`, `motion`, `schedule`, `ui.*`) | [anomalyco/blood](https://github.com/anomalyco/blood/releases/tag/v0.0.28) (`c3b7430`) | [MIT](https://github.com/anomalyco/blood/blob/v0.0.28/LICENSE) (see also Blood's [THIRD-PARTY-NOTICES.md](https://github.com/anomalyco/blood/blob/v0.0.28/THIRD-PARTY-NOTICES.md) and [UNICODE-LICENSE.txt](https://github.com/anomalyco/blood/blob/v0.0.28/UNICODE-LICENSE.txt)) |
| AWS-LC (`v5.19.0`) + Argon2 (`20190702`), statically linked via `pkg/tls/awslc` | [aws/aws-lc](https://github.com/aws/aws-lc) / [P-H-C/phc-winner-argon2](https://github.com/P-H-C/phc-winner-argon2) | [Apache-2.0 / ISC / OpenSSL](https://github.com/aws/aws-lc/blob/main/LICENSE) and [Apache-2.0 / CC0-1.0](https://github.com/P-H-C/phc-winner-argon2/blob/master/LICENSE) |

## Optional on-demand PaddleOCR components (downloaded only on user request)

Scan Studio does not bundle ONNX Runtime or OCR models. If you choose to download PaddleOCR in the UI, Scan Studio downloads and SHA-256-verifies the following into `%LOCALAPPDATA%\ScanStudio\paddleocr\`:

| Component | Source | License |
| --- | --- | --- |
| Microsoft ONNX Runtime (`onnxruntime.dll`, `1.20.1`, plus build-time header `native/onnxruntime_c_api.h`) | [microsoft/onnxruntime](https://github.com/microsoft/onnxruntime/releases/tag/v1.20.1) | [MIT](https://github.com/microsoft/onnxruntime/blob/v1.20.1/LICENSE) |
| PP-OCRv5 detection, orientation, and Latin recognition models & dictionary (`RapidOcrNet` `4.2.0`) | [NuGet RapidOcrNet 4.2.0](https://www.nuget.org/packages/RapidOcrNet/4.2.0) / [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) | [Apache-2.0](https://github.com/PaddlePaddle/PaddleOCR/blob/main/LICENSE) |

## Operating system components

On Windows, Scan Studio dynamically links built-in Windows OS libraries (Win32, Direct3D 12, DirectWrite, WIC, Winsock2, WinRT COM OCR, and the Universal C Runtime / MSVC runtime), which are provided by Windows and subject to Microsoft's Windows licensing terms.

Before distributing compiled binaries, collect the applicable license and notice texts from the pinned Blood revision and verify redistribution requirements for your target platform.
