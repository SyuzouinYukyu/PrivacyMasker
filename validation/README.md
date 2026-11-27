# Validation on 2026-11-24

`self-test-host.json` records the tests executed by the published Windows x64
EXE against synthetic content. The host was Windows 11 Pro 26H2 (build 26300),
AMD Ryzen AI 9 HX 370, 24 logical processors. Its installed .NET was outside
the test process's PATH and DOTNET_ROOT, and the test used a fresh bundle
extraction directory and a nonexistent TESSDATA_PREFIX. The test passed
with no external Tesseract executable on that PATH.

`network-host.json` records the count of TCP/UDP endpoint table samples filtered
to the application PID. This is a sampled observation, not a packet capture.
The application's native bridge imports only KERNEL32.dll, and the build
disables Tesseract network-related and graphics features.

The desktop run checked normal startup, opening a synthetic PNG, local OCR,
candidate acceptance, rectangle creation, movement, corner resize, deletion,
undo, redo and wheel zoom. The final executable's clipboard test used a
previously empty clipboard, checked the actual Windows format flags, pasted
the generated image and removed its own entry.

A clean Windows Sandbox session started with networking and host clipboard
redirection disabled. Its Application Control policy prevented starting the
unsigned test candidate. A clean-Windows startup result is therefore pending,
along with an Explorer drag-and-drop desktop test, physical monitor-to-monitor
DPI movement, continuous packet capture and a GitHub-hosted Actions run.
