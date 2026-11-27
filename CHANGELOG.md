# Changelog

## 1.0.9

- Added Eyedropper sampling from the normalized source image with opaque fill color for future masks.
- Added 9–14 pt GUI text size, with keyboard shortcuts and schema-1 settings support.
- 正規化済みの原画像から画素色を取得し、新規マスクに不透明色として使うスポイトを追加しました。
- GUI文字サイズを9～14 ptで変更するショートカットと、スキーマ1に対応する設定項目を追加しました。

## 1.0.8

- Normalize native diagnostic source paths at compile time and link the native DLL reproducibly.
- Verify independently built native DLLs and self-contained EXEs from two work directories.

## 1.0.7

- Preserve OCR fragment boundaries when matching standard assignment labels. Keep uncertain values under review at each export.

## 1.0.6

- Preserve pending review across fragmented contextual assignments in both OCR reading orders.
- Attribute separator glyphs to individual field spans. Other fragments on the same band stay under review.
- PNG creation and overwrite continue to require transactional local NTFS.

## 1.0.5

- Preserve original OCR word and character order through layout sorting. Review reordered value fragments, detached separators, and assignments spanning OCR bands.
- Keep uncertain coverage in the existing export review until the user explicitly approves the individual export.
- Commit PNG output with an NTFS file transaction. An interrupted save rolls back and an existing PNG is replaced only after verifying its file identity and security information.

## 1.0.4

- Keep contextual values unresolved when detached OCR bands or changes in OCR reading order can hide a continuation.
- Retain uncertainty about punctuation split from a quoted value, and flag a recognized assignment whose value is on another OCR band.

## 1.0.3

- Keep the possible continuation of a free-form value in review across wide
  gaps, label-like text, and split OCR lines. Preserve separate right-margin
  and extent confirmation.
- Include ambiguous punctuation immediately after a closing quote in the
  extent check, including trailing punctuation without further text.
- Add tests for withheld confirmation, opaque coverage, missing OCR glyph
  coordinates, and review invalidation.

## 1.0.2

- PM100-03 — Require independent layout evidence for an unquoted field boundary. Show the possible continuation and require explicit review of its solid-mask coverage.
- PM101-01 — Apply adjacent-field limits to the right margin only. Preserve the union of required margins when identical rectangles are accepted.
- Separate locked-output and protected-DACL checks. Report test phases, assertion details, and Win32 fixture errors without logging OCR text or local paths.

## 1.0.1

- PM100-01 — Replace existing PNGs with a newly encoded file without inheriting named NTFS streams. Verify destination access controls and protect the source file during commit.
- PM100-02 — Block all export paths until the active mask edit commits or is cancelled.
- PM100-03 — Map contextual values through punctuation and their full length within the processing bound. Flag uncertain or truncated results.
- PM100-04 — Keep IP address candidates next to slash separators and validate IPv4 and IPv6 CIDR lengths.
- PM100-05 — Use source OCR line membership for whole-line rules, including separated fragments.
- PM100-06 — Invalidate earlier candidates and review decisions when the detection settings change.
- PM100-07 — Recognize built-in and registered multiword field boundaries and limit padding against the next label.
- PM100-08 — Isolate invalid custom expressions while continuing standard detection and valid rules.

## 1.0.0

- Initial Windows x64 release with Japanese and English interfaces.
- Local Japanese and English OCR, standard detection and four custom rule modes.
- Candidate review, opaque masks, mosaic, history and placement templates.
- PNG and clipboard export, portable settings, and bundled license information.

