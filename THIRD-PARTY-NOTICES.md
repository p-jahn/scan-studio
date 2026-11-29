# Third-party components

Scan Studio's original code is licensed under [0BSD](LICENSE). Dependencies are restored from NuGet and retain their own licenses; 0BSD does not relicense them.

| Component | Version | License and upstream source |
| --- | --- | --- |
| PDFsharp | 6.2.4 | [MIT](https://github.com/empira/PDFsharp/blob/9c3863a71b12067ff36e68a92c1a1f260114e2d1/LICENSE); includes BigGustave under the Unlicense |
| Zeroconf | 3.7.16 | [MIT](https://github.com/novotnyllc/Zeroconf/blob/bd4bd55e044a9aa4b8656741214c989a5ee50ded/LICENSE.txt) |
| RapidOcrNet | 4.2.0 | [Apache-2.0 and notices](https://github.com/BobLd/RapidOcrNet/tree/708cae2fcb88720e1d891a81b5ee3e8b2bcc139e); includes MIT-licensed PContour code |
| Clipper2 | 2.0.0 | [BSL-1.0](https://www.nuget.org/packages/Clipper2/2.0.0) |
| Microsoft.ML.OnnxRuntime / Managed | 1.29.0 | [MIT and native third-party terms](https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime/1.29.0), including MPL-2.0-covered components |
| SkiaSharp and native assets | 3.119.1 | [MIT and native third-party terms](https://www.nuget.org/packages/SkiaSharp.NativeAssets.Win32/3.119.1) |
| Microsoft.Extensions.DependencyInjection.Abstractions | 8.0.2 | [MIT and third-party notices](https://www.nuget.org/packages/Microsoft.Extensions.DependencyInjection.Abstractions/8.0.2) |
| Microsoft.Extensions.Logging.Abstractions | 8.0.3 | [MIT and third-party notices](https://www.nuget.org/packages/Microsoft.Extensions.Logging.Abstractions/8.0.3) |
| System.Numerics.Tensors | 9.0.0 | [MIT and third-party notices](https://www.nuget.org/packages/System.Numerics.Tensors/9.0.0) |
| System.Reactive | 5.0.0 | [MIT](https://github.com/dotnet/reactive/blob/103c252a0ec94eac753f353131ad95cc0be1b390/LICENSE) |

The bundled-for-local-use PP-OCRv5 detection, orientation, and Latin recognition models are attributed to Baidu and/or the applicable PaddleOCR rights holders under [Apache-2.0](https://github.com/RapidAI/RapidOCR/blob/14d12ff9cc7f7c8354871e49811bd9fbde4860b0/python/MODEL_LICENSES.md). The Latin dictionary matches [PaddleOCR v3.1.0](https://github.com/PaddlePaddle/PaddleOCR/blob/31dd1984000a3823eb2b71a399feda63b22bf0e0/ppocr/utils/dict/ppocrv5_latin_dict.txt), also Apache-2.0.

.NET, WPF, and Windows SDK components have their own [Windows licensing terms](https://github.com/dotnet/core/blob/main/license-information-windows.md). PDF text uses installed Arial, subject to its [document-embedding permissions](https://learn.microsoft.com/en-us/typography/fonts/font-faq); raw Windows font files are not included.

Development dependencies include [xUnit](https://github.com/xunit/xunit) and [PdfPig](https://github.com/UglyToad/PdfPig) (Apache-2.0), and [Microsoft.NET.Test.Sdk](https://www.nuget.org/packages/Microsoft.NET.Test.Sdk) (MIT).

Before distributing compiled applications, collect the applicable package/runtime licenses and notices, check source-availability and Microsoft redistribution requirements, and reassess licensing when upgrading dependencies. This overview is not a substitute for those terms.
