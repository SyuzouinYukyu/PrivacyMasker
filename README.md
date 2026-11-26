# Privacy Masker 1.0.8

[日本語](README.ja.md)

Privacy Masker is a portable Windows 11 x64 app for reviewing and masking sensitive text in screenshots. It runs Japanese and English OCR on the local CPU, detects 16 standard categories, and supports manual solid masks, custom rules and placement templates. It opens PNG, JPEG, BMP and still WebP and writes a new image as PNG.

## Download and start

1. Download `PrivacyMasker_v1.0.8.zip` and `SHA256SUMS.txt` from [Privacy Masker v1.0.8 Releases](https://github.com/SyuzouinYukyu/PrivacyMasker/releases/tag/v1.0.8).
2. Run `Get-FileHash -Algorithm SHA256 -LiteralPath .\PrivacyMasker_v1.0.8.zip` in PowerShell and compare the result with the hash beside the ZIP name in the downloaded `SHA256SUMS.txt`.
3. Extract the ZIP to a folder you manage and open `PrivacyMasker_v1.0.8.exe`. The self-contained x64 EXE requires no installation or separate runtime. To verify the extracted EXE or manual, hash that file and compare it with its entry in the `SHA256SUMS.txt` inside the ZIP.
4. Open `PrivacyMasker_v1.0.8_Manual.html` from the extracted folder in your browser. To get it directly from the repository, open the [illustrated Japanese manual](PrivacyMasker_v1.0.8_Manual.html), use GitHub's **Download raw file** control, then open the downloaded HTML locally.

The EXE is unsigned. Windows or an organization's application control may restrict startup. Keep security controls enabled. Operation on clean Windows and on managed machines with execution controls remains unverified.

## Mask an image

1. Open or drop a supported image. The app flattens input transparency against white.
2. Run **Detect**, or choose **OCR region** and drag a region. Select a candidate to locate its outline. Accept or exclude candidates after inspecting the image.
3. Draw a **Solid mask** to cover missed content. Use **Select & edit** to move or resize the rectangle. Set its color and padding, then inspect **Result preview**.
4. For confidential images, follow the conditions below when using **Save PNG**.

Use **Settings & rules** for language, categories, preprocessing and custom rules. A rule can cover a match, a value to its right or below, or the whole line. Exact matching uses word boundaries. Contains matches substrings. Regular expressions have a time limit. Value placement is an estimate. Changes to detection settings clear earlier candidates and review decisions. Confirmed masks remain on the image.

Templates store reference dimensions, rectangles, colors and padding. Check the placement outlines before applying a template, especially when the image layout or resolution changes. The Help menu lists keyboard shortcuts and bundled licenses. The input limits are 16,384 pixels per side, 48 megapixels and 128 MiB per file.

## Privacy, transparency and safety

Image processing and OCR run on your PC. The app is designed to keep images, recognized text and results on the device. Normal use requires no internet connection, cloud OCR, external AI service, account or online authentication. Export generates an edited image and preserves the original. Windows and other apps can handle copies separately, including Windows cloud clipboard, OneDrive and other synchronization services. The verification record describes sampled observations, with no continuous network monitoring claim.

Review the source, build scripts, OCR assets and synthetic tests in this repository. The native build maps build-root prefixes out of MSVC diagnostic file names and retains relative sources and line numbers. Two clean builds at different paths produced matching DLL and EXE digests. The targeted scan found no local developer identifiers or paths in the rebuilt DLL, EXE or decompressed bundle entries. See the [verification summary](validation/v1.0.8/README.md).

Formal EXE SHA-256: `01D9812E22B9B111A0437157458C15DBD7DCFEDB6678A7326C69D316FBBFA44D`.

### Conditions for confidential images

- Inspect the entire original image even if OCR finds no candidates. Use fully opaque solid masks on all sensitive areas. Mosaic alone cannot guarantee protection.
- If a review warning appears or the extent is uncertain, inspect the entire image. Use a solid mask for any uncovered sensitive area. Each export requires its own review.
- Save to a new filename on a TxF-capable local NTFS volume in a folder you manage and keep outside synchronization. If an overwrite prompt appears, cancel it and choose a new name.
- Open the saved PNG and inspect the entire result before sharing.
- Confidential overwrites and use of the real Windows clipboard remain pending further verification. Direct saves to volumes without TxF, NAS and SMB are outside the approved scope. Microsoft cautions that TxF may be unavailable in future versions of Windows. [Microsoft's TxF documentation](https://learn.microsoft.com/en-us/windows/win32/fileio/transactional-ntfs-portal)

## Build and test

Use PowerShell on Windows x64 with .NET SDK 10.0.404. The pinned native DLL and Japanese and English models are in `ocr/`. The build verifies these assets, restores the pinned Windows x64 .NET runtime 10.0.15 and publishes a self-contained EXE. Restore can require internet access.

```powershell
.\build.ps1
.\test.ps1
```

The default output is `artifacts\PrivacyMasker_v1.0.8.exe`. Tests use synthetic images and write a JSON report under `artifacts/`. See [Native build](native/README.md) to rebuild the OCR DLL and [Test fixtures](tests/README.md) for the test scope.

## License and reporting

The application source uses the [MIT License](LICENSE). [Third-party notices](THIRD-PARTY-NOTICES.md) identify the bundled components and their terms.

Report general problems in [Issues](https://github.com/SyuzouinYukyu/PrivacyMasker/issues). Include the app version, Windows environment and steps using synthetic data. For security issues, follow the [security policy](SECURITY.md). Keep real images, recognized text and credentials out of reports.
