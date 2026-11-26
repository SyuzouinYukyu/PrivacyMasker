# Privacy Masker v1.0.8 verification

The native build maps build-root prefixes out of MSVC diagnostic file names and retains relative sources and line numbers. Two clean builds at different paths produced matching DLL and EXE digests. The targeted scan found no local developer identifiers or paths in the rebuilt DLL, EXE or decompressed bundle entries.

- Windows x64 EXE SHA-256: `01D9812E22B9B111A0437157458C15DBD7DCFEDB6678A7326C69D316FBBFA44D`
- Native DLL SHA-256: `C3DB4849DEA8045EBC3B6914B87DF9B5852A59DE4BEAFE870305260FC2F27EC8`
- Pinned .NET SDK 10.0.404, runtime 10.0.15, Tesseract 5.5.4, Leptonica 1.87.0, libwebp 1.6.0 and tessdata_fast 4.1.0.

Host verification used synthetic input. The limits for confidential overwrites, the Windows clipboard, clean Windows and managed execution policies remain in [SECURITY.md](../../SECURITY.md). See the [native build](../../native/README.md) and [test instructions](../../tests/README.md).
