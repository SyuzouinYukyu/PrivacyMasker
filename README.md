# Privacy Masker 1.0.9

[日本語](README.ja.md)

- Download for Windows x64 ([ZIP](https://github.com/SyuzouinYukyu/PrivacyMasker/releases/download/v1.0.9/PrivacyMasker_v1.0.9.zip), [SHA256SUMS.txt](https://github.com/SyuzouinYukyu/PrivacyMasker/releases/download/v1.0.9/SHA256SUMS.txt)).

- **Eyedropper** (next to **Color**) samples one pixel from the editing source. RGB and HEX appear in the status bar. It restores your previous tool after sampling, or press Esc to cancel. The sampled color applies to future masks. The Color dialog remains available to recolor a selected mask.
- Use **Ctrl++**, **Ctrl+−** or **Ctrl+0** to change or reset GUI text size (9–14 pt). The numeric keypad and Ctrl+= also work. Settings & rules offers the same sizes. Image zoom is controlled separately. The fill color and GUI text size persist in the existing settings file.
- [Illustrated Japanese manual](PrivacyMasker_v1.0.9_Manual.html)

PNG export requires a local NTFS destination that supports file transactions
(TxF). New saves reserve the name inside the transaction. An overwrite verifies
the approved file identity and security information before committing. If the
destination cannot meet those conditions, choose a different name or location.
An uncommitted save rolls back when the process terminates.

Cross-band field assignments remain under review when their extent is uncertain. A recognized field owns only its own syntax and clearly located value. Inspect separate punctuation and confirm each export.

Privacy Masker is a portable Windows 11 x64 app for reviewing and permanently
covering sensitive text in screenshots. It uses CPU-based Japanese and English
Tesseract OCR and can also be used to apply masks manually.

1. Open, drop or paste a PNG, JPEG, BMP or still WebP. Clipboard paste reads one
   image. The app flattens input transparency against white.
2. Run **Detect**, or choose **OCR region** and drag a region. Select a candidate
   to locate its outline. Accept, exclude or accept all after checking the image.
3. Draw a **Solid mask** to cover missed content. Use **Select & edit** and its
   corner handles to move or resize masks. Choose a color and padding in source
   pixels. Use the mouse wheel to zoom, and a middle/right drag to pan.
4. Inspect **Result preview**, then use **Save PNG** or **Copy image**.

Use Settings & rules for GUI text size, language, categories, OCR preprocessing, and custom
rules. A rule can cover a match, a value to its right or below, or the whole
line. Exact matching uses word boundaries, Contains matches substrings, and
regular expressions have a time limit. Value placement is an estimate.

Changes to detection settings clear prior candidates and review decisions.
Confirmed masks stay on the image. Run detection again under the new settings.
The app flags incomplete candidates and also asks before exporting an
unscanned or partially checked image. Masks can be added manually.

A purple dashed outline shows the possible continuation of an incomplete
value, including ambiguous punctuation after a quotation mark. A gap, a
label-like string or separate OCR lines can indicate where to place a mask,
while the continuation still requires review. Use solid masks to cover the
primary and additional areas, inspect the image, and select **Confirm extent**.
Export still warns when OCR could not locate the entire extent. If OCR
fragments are detached or out of reading order, inspect the image and mask
any sensitive content before approving export. An adjacent
field may limit the right margin. The left, top, and bottom retain their
standard margins. Confirming the position leaves the extent review pending.

Settings use the existing schema-1 JSON file in the `data` directory beside
the EXE. Invalid expressions from older settings remain editable.

Templates store reference dimensions and rectangles, including color and
padding. Check the green outlines before applying them, particularly when the
image or layout changes. Resolution changes scale the coordinates independently
on each axis.

Keyboard shortcuts are Ctrl+O, Ctrl+V, Ctrl+C, Ctrl+S, Ctrl+Z, Ctrl+Y, Delete
and Esc. The Help menu lists their actions and the bundled licenses.

Use solid masks for sensitive content and inspect the entire result. OCR misses
can occur even if it finds zero candidates. Mosaic is for ordinary image editing.
See [security and data handling](SECURITY.md) for clipboard and OS behavior.
Images are limited to 16,384 pixels per side, 48 megapixels and 128 MiB per file.

The v1.0.8 native build maps build-root prefixes out of MSVC diagnostic file names and retains relative sources and line numbers. Two clean builds at different paths produced matching DLL and EXE digests. The targeted scan found no local developer identifiers or paths in the rebuilt DLL, EXE or decompressed bundle entries.

## Build and test

Run these commands in PowerShell on Windows x64 with .NET SDK 10.0.404.
The pinned native DLL and OCR models are in `ocr/`. Verify them with the
build script. It restores the pinned .NET 10.0.15 Windows x64 runtime at build
time and creates a self-contained EXE. The application requires no download.

```powershell
.\build.ps1
.\test.ps1
```

The default output is `artifacts\PrivacyMasker_v1.0.9.exe`. Tests use synthetic
images and create a JSON report in the artifacts directory. See
[Native build](native/README.md) to rebuild the OCR DLL. MIT governs the app's
own code. See [third-party notices](THIRD-PARTY-NOTICES.md) for bundled code.
