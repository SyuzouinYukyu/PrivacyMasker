# Third-party notices

Privacy Masker bundles the following components. Corresponding texts are in
`licenses/` and in **Help → License information**.

| Component | Version | Attribution and license |
| --- | --- | --- |
| .NET and .NET Windows Desktop for Windows x64 | 10.0.15 | Microsoft and .NET Foundation contributors. MIT and associated third-party terms. `dotnet-LICENSE.txt`, `dotnet-NOTICES.txt`, `windowsdesktop-LICENSE`. |
| Tesseract OCR | 5.5.4 | Google LLC and Tesseract contributors. Apache License 2.0. `tesseract-LICENSE`, `tesseract-AUTHORS`. [Source](https://github.com/tesseract-ocr/tesseract/tree/5.5.4) |
| tessdata_fast, eng and jpn | 4.1.0 | Tesseract OCR project and contributors. Apache License 2.0. `tessdata-LICENSE`. [Source](https://github.com/tesseract-ocr/tessdata_fast/tree/4.1.0) |
| Leptonica | 1.87.0 | Dan Bloomberg and contributors. BSD 2-Clause. `leptonica-LICENSE`. [Source](https://github.com/DanBloomberg/leptonica/tree/1.87.0) |
| WebP decoding library | 1.6.0 | Copyright (c) 2010 The WebM Project authors. BSD 3-Clause and patent grant. `libwebp-COPYING`, `libwebp-PATENTS`, `libwebp-AUTHORS`. [Source](https://github.com/webmproject/libwebp/tree/v1.6.0) |
| Microsoft C/C++ static runtime | MSVC 19.44.35228 | Microsoft, Visual Studio Build Tools distributable object code. [Redistribution terms and file list](https://learn.microsoft.com/en-us/visualstudio/releases/2022/redistribution) |

The native bridge links the Tesseract LSTM engine, Leptonica and the WebP decoder
into one DLL. Tesseract graphics, network/URL input, archives, TIFF, legacy OCR,
and training utilities are disabled. Leptonica is built without image codecs.
The Windows system components are provided by Windows. Upstream sources are
built without modifying the upstream source trees.
