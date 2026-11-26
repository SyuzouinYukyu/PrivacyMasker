# Rebuild the native OCR and WebP bridge

The DLL contains Tesseract OCR 5.5.4, Leptonica 1.87.0, and libwebp 1.6.0.
The release used Windows x64, Visual Studio 2022 Build Tools 17.14.37516.0,
MSVC 19.44.35228.0 (toolset 14.44.35207), Windows SDK 10.0.26100.0,
CMake 3.31.6-msvc6 and Ninja 1.12.1. Use the x64 developer shell with CMake and
Ninja on PATH. Use the same toolchain for byte-for-byte reproduction.

Download the tagged source ZIPs and confirm these SHA-256 digests. The build
leaves the upstream source trees as supplied.

| Source ZIP | SHA-256 |
| --- | --- |
| [Tesseract 5.5.4](https://codeload.github.com/tesseract-ocr/tesseract/zip/refs/tags/5.5.4) | 82E6E01FC48368C149EFD4E6F3B861983BD8A4553ED86BD240276CB74E6BB8CA |
| [Leptonica 1.87.0](https://codeload.github.com/DanBloomberg/leptonica/zip/refs/tags/1.87.0) | 2CFB7EBE6036F3D017280FA9A000C9699AB28BE8DFF8BE8E2E948E2C79917EDA |
| [libwebp 1.6.0](https://codeload.github.com/webmproject/libwebp/zip/refs/tags/v1.6.0) | 7A89BB7A6A0C30B5C0F521C2673635381B4E7C916585F4A1F702D3B47F15D5E5 |

From the Source directory, with the ZIPs extracted into `upstream`:

```powershell
.\native\build-native.ps1 -Upstream .\upstream
```

The two Release configurations use static dependency libraries and the static
MSVC C runtime. `msvc-release.cmake` passes MSVC's `/d1trimfile` for the
upstream, project and generated-file paths. This toolset option keeps stable
upstream-relative source names in `__FILE__` diagnostics. Assertions, line
numbers and exception handling remain active. Leptonica is compiled with
`/Brepro` so its diagnostic version string uses MSVC's fixed placeholders
for `__DATE__` and `__TIME__`. The final link also uses `/Brepro`
for a deterministic PE header. The build checks the linked DLL for the active
build roots and for retained relative Tesseract diagnostic names. No upstream
patch is needed.

The DLL appears at `artifacts/native/bridge/PrivacyMaskerNative.dll`. Compare
its SHA-256 with `ocr/SHA256SUMS`. For a full clean reproduction, copy that
verified DLL to `ocr/` and run `./build.ps1` from the Source directory with
.NET SDK 10.0.404. The publish step verifies the DLL and both models before
embedding them into the self-contained EXE. The two model files come from
[tessdata_fast 4.1.0](https://github.com/tesseract-ocr/tessdata_fast/tree/4.1.0).
