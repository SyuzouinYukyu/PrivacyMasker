# Privacy Masker v1.0.9 verification

- Windows x64 EXE SHA-256: `42C3354FE9D1528BB60321F3C92F5AEE2768911E4358837622B8A093B747488A`
- Native DLL SHA-256: `C3DB4849DEA8045EBC3B6914B87DF9B5852A59DE4BEAFE870305260FC2F27EC8` (same bytes as v1.0.8).
- Two clean publishes at separate paths matched. The targeted scan covered the apphost and all 254 decoded bundle entries, of which 252 were compressed. It detected no development-path or profile marker in the scanned artifacts.
- The official EXE started and exited normally on the test host. Nine added test groups passed. The inherited suite had 61 passes, one failure during setup of the protected DACL fixture (S38), and four checks unavailable on this host. The identical fixture failure also occurred with the official v1.0.8 EXE under the same conditions.
- The primary GUI, settings, custom dialogs and keyboard routing used synthetic input. The host DPI was 100%. WinForms scaling at 125%, 150% and 200% used simulated window geometry. Physical per-monitor DPI transitions, keyboard layouts and IME were outside the runtime test coverage.

スポイト取得色の不透明な置換と着色範囲外の画素保持を合成画像で確認しました。9 ptと14 ptの出力PNGはデコード後の全画素が一致しました。機密画像の取り扱い条件は既存の認定範囲を引き継ぎます。今回の検証で新たなネットワーク監視やクリーンWindowsでの実行は行っていません。[Security / セキュリティ](../../SECURITY.md)
