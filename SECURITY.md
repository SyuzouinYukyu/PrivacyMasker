# Security

## Supported version and verified use

The supported release is Privacy Masker 1.0.8. The native build maps build-root prefixes out of MSVC diagnostic file names and retains relative sources and line numbers. Two clean builds at different paths produced matching DLL and EXE digests. The targeted scan found no local developer identifiers or paths in the rebuilt DLL, EXE or decompressed bundle entries. Version 1.0.7's final independent audit verified PM106-02 and established the operating limits below. See the [v1.0.8 verification summary](validation/v1.0.8/README.md).

- Inspect the entire original image even after OCR. Apply fully opaque solid masks to all sensitive areas. Mosaic alone cannot guarantee protection.
- When a review warning appears or a candidate's extent is uncertain, inspect the entire image and complete the masking before exporting. Each export requires its own review.
- Save under a new filename to a TxF-capable local NTFS volume in a folder you manage and keep outside synchronization. Cancel any overwrite prompt and choose a new name.
- Reopen the saved PNG and inspect the complete result before sharing.
- Confidential overwrites and use of the real Windows clipboard remain pending further verification. Direct saves to volumes without TxF, NAS and SMB are outside the approved scope.
- The EXE is unsigned. Windows or organizational application control may restrict startup. Keep security controls enabled. General operation on clean Windows and managed environments remains unverified.

PNG export uses an NTFS transaction. Transactional durability depends on the filesystem and device. Microsoft has warned that future Windows versions may omit TxF. [Microsoft's TxF documentation](https://learn.microsoft.com/en-us/windows/win32/fileio/transactional-ntfs-portal)

## Reporting a vulnerability

Use the repository's **Security** tab to submit a private vulnerability report if private reporting is available. Otherwise ask the maintainer privately for a disclosure channel. Include the app version, Windows environment, a short description and a synthetic example if needed. Keep real images, local details, credentials and recognized text out of reports.

## Data handling

OCR, detection and rendering run on the local CPU. Settings contain preferences,
custom rule strings and template coordinates. Enter generic field names in
rules. Images and OCR results are held in memory while the app works.

Use solid masks and examine the complete output before sharing. OCR can miss
text or infer incorrect placements. Mosaic retains image information and is
intended for ordinary image editing. A new opaque RGB image is produced for
both PNG export and clipboard export. Windows or other programs may capture
inputs or outputs separately, including via clipboard features, paging, memory
dumps, screen capture, or filesystem synchronization.

An overwrite replaces the destination PNG with the newly encoded file.
The replacement excludes named NTFS streams and requires equivalent checked
access controls. This protects the new file from inheriting old data.
Storage-level secure erasure is outside the export operation.

Export is blocked during mask gestures. The app asks for explicit confirmation
when detection has not covered the full image, results became stale, or
detection was incomplete. Invalid saved expressions are listed in Settings &
rules and isolated while valid rules and standard detection continue.

A label-like substring or spaced pipe can be part of an unquoted secret.
OCR spacing and row separation can guide mask placement while the possible
continuation remains subject to review. A closing quote can establish a
boundary at the end of a value or before a field assignment introduced by
whitespace. Punctuation of uncertain meaning after the quote remains part of
the review extent, even when it is the last recognized glyph.
Explicit extent confirmation requires solid coverage of both the candidate
and the additional area. Incomplete review survives acceptance and exclusion.
Unmapped glyphs or an extent beyond the parser's detailed scan limit keep the
review incomplete. Coverage changes that expose the area reopen review.
Right-margin confirmation leaves extent review pending, and adoption of
duplicate candidates preserves their coverage.

The app requests clipboard history and cloud exclusion for its exports. An
image already copied by another application may remain in Windows clipboard
history or cloud sync. The program cannot control external providers or erase
their copies.

The .NET single-file host extracts runtime DLLs to its Windows bundle cache.
Avoid pointing DOTNET_BUNDLE_EXTRACT_BASE_DIR at a directory writable by other
users. The OCR DLL is verified after extraction and loaded from its absolute
path with System32-only dependency fallback. Keep the EXE in a trusted
directory and run it as a standard user.
