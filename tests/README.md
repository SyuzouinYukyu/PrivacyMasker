# Test fixtures and manual checks

Run `../test.ps1` with the published EXE. The input fixtures use generated shapes
and fictional text. The OCR timing records exclude fixture creation and report
detection separately. Only the first OCR in a process includes the first native
DLL setup. The fresh 4K engine measures fresh model initialization in a process
that already has the native bridge loaded.

For a clean environment, run on a host with Windows Sandbox already enabled:

```powershell
.\tests\windows-sandbox.ps1 -Executable .\artifacts\PrivacyMasker_v1.0.9.exe -WorkDirectory .\artifacts\sandbox-run
```

The runner disables guest networking and clipboard redirection and uses only
synthetic images. The guest writes `self-test.json` and `guest.json` to the
new results directory. A normal host run skips the clipboard test. To test
clipboard copy and paste on a host with an empty clipboard, set
`PRIVACYMASKER_TEST_EMPTY_CLIPBOARD=1` in the test process environment. The test
uses a synthetic image, skips if existing contents are present and clears only
its own unchanged clipboard entry.

For UI acceptance, open or drag a synthetic image from Explorer, run OCR and
inspect candidate outlines, accept one and exclude one, then create, move,
resize and delete a solid mask. Undo and redo. Save to a new destination and
check source dimensions and pixels. Test a monitor move between two different
DPI values and check that the masks still cover the same image pixels.
