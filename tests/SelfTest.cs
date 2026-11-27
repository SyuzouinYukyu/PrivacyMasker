using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;

namespace PrivacyMasker;

internal static partial class SelfTest
{
    private sealed record TestDiagnostic(string Phase, string Step, string Expected, string Actual,
        string ExceptionType, string HResult, int? Win32Error);
    private sealed record TestResult(string Id, string Name, string Outcome, long Milliseconds, TestDiagnostic? Detail);

    public static int Run(string output)
    {
        Images.CheckLocal(output);
        string folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $"privacy-masker-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var results = new List<TestResult>();
        var timings = new List<object>();
        object? clipboardTiming = null;
        using var engine = new OcrEngine();
        try
        {
            Test("Detection / addresses and network text", () =>
            {
                var c = Find("192.0.2.15 2001:db8::2 198.51.100.0/24 2001:db8:ff::/64",
                    "::1 ::ffff:192.0.2.33 FE80::1%8 00:11:22:33:44:55 02aa.bb00.0102");
                Check(c.Count(x => x.Label == "IPv4") >= 1);
                Check(c.Count(x => x.Label == "IPv6") == 4, string.Join(", ", c.Select(x => x.Label)));
                Check(c.Count(x => x.Label == "Cidr") == 2, string.Join(", ", c.Select(x => x.Label)));
                Check(c.Count(x => x.Label == "Mac") == 2, string.Join(", ", c.Select(x => x.Label)));
                foreach (string bad in new[] { "999.1.2.3", "192.0.002.4", "ab::45::67" })
                    Check(!Find(bad).Any(x => x.Label is "IPv4" or "IPv6" or "Cidr"), bad);
                // PM100-04 keeps the valid address in an invalid CIDR without accepting the prefix.
                Check(Find("192.0.2.1/33").Single().Label == "IPv4");
                Check(Find("2001:db8::3/129").Single().Label == "IPv6");
            });
            Test("Detection / email, URL, split punctuation", () =>
            {
                var c = Find("sample＠example．invalid", "https: / /example.invalid/path", "sample @ example . invalid");
                Check(c.Count(x => x.Label == "Email") == 2);
                Check(c.Any(x => x.Label == "Url"));
            });
            Test("Detection / cards and phones", () =>
            {
                Check(Find("4111 1111 1111 1111").Any(c => c.Label == "Card"));
                Check(!Find("4111 1111 1111 1112").Any(c => c.Label == "Card"));
                Check(Find("+1 (202) 555-0100", "090-0000-0132").Count(c => c.Label == "Phone") == 2);
            });
            Test("Detection / paths, keys, JWT and contextual values", () =>
            {
                var found = Find(@"C:\Users\Example\file.txt", @"D:\Synthetic Fixture\file.png", @"\\fixture\share\example",
                    "API key: test_value_123", "Bearer dummy_value_ABC123", "eyJhbGciOiJub25lIn0.eyJzdWIiOiJmaWN0aW9uIn0.dummy",
                    "Password: synthetic-only", "Login: example_user", "AKIA" + new string('Z', 16));
                foreach (string type in new[] { "ProfilePath", "FilePath", "Unc", "ApiKey", "AccessToken", "Jwt", "Password", "Account" })
                    Check(found.Any(c => c.Label == type), type);
                Check(found.Count(c => c.Label == "ApiKey") == 2);
            });
            Test("Detection / category overrides and no matches", () =>
            {
                var preferences = new Preferences { Disabled = [Category.Email, Category.IPv4] };
                var result = Detection.Find(Lines(["demo@example.invalid 192.0.2.10 192.0.2.0/24"]), preferences, default).Candidates;
                Check(result.Length == 1 && result[0].Label == "Cidr");
                Check(Find("ordinary text こんにちは").Length == 0);
            });
            Test("Rules / four modes, fullwidth, geometry and disabled", () =>
            {
                var p = new Preferences { Rules = [
                    new("match", "sample", RuleAction.Match, MatchKind.Exact, true, true),
                    new("right", "グループ名", RuleAction.Right, MatchKind.Contains, false, true),
                    new("below", "Profile path", RuleAction.Below, MatchKind.Exact, false, true),
                    new("line", @"^ROW\s\d+$", RuleAction.Line, MatchKind.Regex, true, true),
                    new("disabled", "sample", RuleAction.Match, MatchKind.Contains, false, false)] };
                var lines = Lines(["ｓａｍｐｌｅ SAMPLE samples", "グループ名: Example Group Next: untouched",
                    "Profile path", "synthetic-target", "ROW 123"]);
                var found = Detection.Find(lines, p, default).Candidates;
                var match = found.Single(x => x.Label == "@match");
                Check(match.Areas.Max(x => x.Right) <= 60);
                var right = found.Single(x => x.Label == "@right");
                Check(right.Areas.Min(x => x.Left) >= 60 && right.Areas.Max(x => x.Right) < 300);
                var below = found.Single(x => x.Label == "@below");
                Check(below.Ambiguous && below.Areas[0].Top == 90);
                Check(found.Any(x => x.Label == "@line") && found.All(x => x.Label != "@disabled"));
            });
            Test("Rules / bounded regex time and continued detection", () =>
            {
                var p = new Preferences { Rules = [
                    new("slow", "^(a+)+$", RuleAction.Match, MatchKind.Regex, true, true),
                    new("fast", "fixture", RuleAction.Match, MatchKind.Contains, false, true)] };
                var found = Detection.Find(Lines([new string('a', 4000) + "!", "fixture"]), p, default);
                Check(found.Timeouts == 1 && found.Candidates.Any(c => c.Label == "@fast"));
            });
            Test("Editing / history 100 operations, redo and candidate review", () =>
            {
                var h = new EditHistory();
                for (int i = 0; i < 120; i++) h.Commit(new EditState([new Mask(new Rectangle(i, 0, 5, 5), 0, 4, MaskKind.Solid)], [new CandidateReview(0, true)]));
                int undo = 0;
                while (h.CanUndo) { undo++; h.Undo(); }
                Check(undo == 100 && h.Current.Masks[0].Area.X == 19);
                h.Redo();
                Check(h.Current.Reviewed.SequenceEqual([new CandidateReview(0, true)]) && h.Current.Masks[0].Area.X == 20);
                h.ReplaceReviews();
                Check(h.Current.Reviewed.Length == 0 && h.CanRedo);
                h.Commit(new EditState([], []));
                Check(!h.CanRedo);
            });
            Test("Geometry / 4K mapping across zoom and DPI-equivalent view sizes", () =>
            {
                foreach (int size in new[] { 800, 1200, 1600 })
                {
                    var view = new Viewport { Image = new Size(3840, 2160), Window = new Size(size, size * 3 / 4) };
                    view.Fit();
                    view.Zoom(1.4, new Point(size / 2, size / 3));
                    view.Pan(-25, 16);
                    var area = new Rectangle(1110, 400, 333, 90);
                    var r = view.ScreenRect(area);
                    var a = view.ImagePoint(Point.Round(r.Location));
                    var b = view.ImagePoint(Point.Round(new PointF(r.Right, r.Bottom)));
                    Check(Math.Abs(a.X - area.Left) <= 3 && Math.Abs(b.Y - area.Bottom) <= 3);
                    view.Center(1);
                    Check(view.ScreenRect(area).Size == area.Size);
                }
            });
            Test("Settings / template scaling and round-trip", () =>
            {
                var store = new PreferenceStore(Path.Combine(folder, "settings"));
                var prefs = store.Load();
                prefs.Language = "en";
                prefs.Disabled.Add(Category.Url);
                prefs.Window = new Rectangle(33, 44, 920, 740);
                prefs.Rules.Add(new Rule("fictional", "group", RuleAction.Right, MatchKind.Contains, false, true));
                prefs.Templates.Add(new Template("fixture", new Size(200, 100), [new(new Rectangle(5, 7, 11, 9), Color.Black.ToArgb(), 4, MaskKind.Solid)]));
                store.Save(prefs);
                prefs = new PreferenceStore(Path.Combine(folder, "settings")).Load();
                Check(prefs.Language == "en" && prefs.Disabled.Contains(Category.Url) && prefs.Rules[0].Action == RuleAction.Right);
                Check(prefs.Window == new Rectangle(33, 44, 920, 740));
                Check(prefs.Templates[0].Scale(new Size(400, 200))[0].Area == new Rectangle(10, 14, 22, 18));
            });
            Test("Settings / corruption, concurrent changes and unavailable directory", () =>
            {
                string dir = Path.Combine(folder, "settings");
                string configuration = Path.Combine(dir, "settings.json");
                var a = new PreferenceStore(dir);
                var b = new PreferenceStore(dir);
                var pa = a.Load();
                var pb = b.Load();
                pa.Language = "ja";
                a.Save(pa);
                Throws<IOException>(() => b.Save(pb));
                File.WriteAllText(configuration, "{ broken");
                var corrupt = new PreferenceStore(dir);
                Throws<JsonException>(() => corrupt.Load());
                Throws<InvalidDataException>(() => corrupt.Save(pa));
                Check(File.ReadAllText(configuration) == "{ broken");
                var blocked = new PreferenceStore(configuration);
                Throws<IOException>(() => blocked.Save(pa));
            });
            Test("Input / PNG, JPEG and BMP open with dimensions", () =>
            {
                using var sample = Fixture(new Size(200, 96), "Example");
                foreach (var type in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp })
                {
                    var path = Path.Combine(folder, type + ".image");
                    sample.Save(path, type);
                    using var read = Images.Open(path, out _);
                    Check(read.Size == sample.Size && read.PixelFormat == PixelFormat.Format24bppRgb);
                }
            });
            Test("Input / corrupt, oversized, GIF and APNG rejection", () =>
            {
                using var broken = new MemoryStream(new byte[100]);
                Throws<InvalidDataException>(() => Images.Decode(broken));
                using var animated = Resource("animated.png");
                Throws<InvalidDataException>(() => Images.Decode(animated));
                using var gif = Resource("static.gif");
                Throws<InvalidDataException>(() => Images.Decode(gif));
                using var large = new MemoryStream();
                gif.Position = 0;
                using var sample = Fixture(new Size(25, 25), "");
                var bytes = Images.Png(sample);
                BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), 80_000);
                large.Write(bytes);
                large.Position = 0;
                Throws<InvalidDataException>(() => Images.Decode(large));
            });
            Test("Export / source SHA-256, overlap and exact opaque pixel replacement", () =>
            {
                using var sourceBytes = Resource("metadata.png");
                string sourcePath = Path.Combine(folder, "source.png");
                using (var write = File.Create(sourcePath)) sourceBytes.CopyTo(write);
                var before = SHA256.HashData(File.ReadAllBytes(sourcePath));
                using var sample = Images.Open(sourcePath, out var id);
                var a = new Mask(new Rectangle(5, 7, 28, 34), Color.FromArgb(13, 24, 206, 81).ToArgb(), 4, MaskKind.Solid);
                var b = new Mask(new Rectangle(1, 1, 45, 45), 0, 0, MaskKind.Mosaic);
                using var rendered = Images.Render(sample, [a, b]);
                string destination = Path.Combine(folder, "redacted.png");
                Images.Save(rendered, destination, false, sourcePath, id);
                using var read = Images.Open(destination, out _);
                var area = a.Padded(sample.Size);
                for (int y = area.Top; y < area.Bottom; y++)
                    for (int x = area.Left; x < area.Right; x++)
                        Check(read.GetPixel(x, y).ToArgb() == Color.FromArgb(24, 206, 81).ToArgb());
                Check(read.GetPixel(60, 20) == sample.GetPixel(60, 20));
                Check(before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(sourcePath))));
                Throws<IOException>(() => Images.Save(rendered, sourcePath, true, sourcePath, id));
                Check(before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(sourcePath))));
                CheckPng(File.ReadAllBytes(destination));
                CheckPng(Images.Png(rendered));
                var dib = Clip.BitmapBytes(rendered);
                Check(BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(28)) == 24);
            });
            Test("Export / atomic creation, replacement and failure cleanup", () =>
            {
                string path = Path.Combine(folder, "atomic.png");
                File.WriteAllText(path, "fixture");
                Throws<IOException>(() => Images.AtomicWrite(path, false, s => s.WriteByte(1)));
                Throws<InvalidOperationException>(() => Images.AtomicWrite(path, true, _ => throw new InvalidOperationException()));
                Check(File.ReadAllText(path) == "fixture" && !Directory.EnumerateFiles(folder, "*.tmp").Any());
                Images.AtomicWrite(path, true, s => s.WriteByte(42));
                Check(File.ReadAllBytes(path).SequenceEqual(new byte[] { 42 }));
            });
            Test("OCR / Full HD mixed cold", () => Ocr(new Size(1920, 1080), OcrMode.Auto, "mixed"));
            Test("OCR / Full HD mixed warm", () => Ocr(new Size(1920, 1080), OcrMode.Auto, "mixed"));
            Test("OCR / 4K mixed fresh engine", () =>
            {
                using var fresh = new OcrEngine();
                Ocr(new Size(3840, 2160), OcrMode.Auto, "mixed", fresh);
            });
            Test("OCR / 4K mixed warm run 1", () => Ocr(new Size(3840, 2160), OcrMode.Auto, "mixed"));
            Test("OCR / 4K mixed warm run 2", () => Ocr(new Size(3840, 2160), OcrMode.Auto, "mixed"));
            Test("OCR / English-only and Japanese-only", () =>
            {
                Ocr(new Size(1050, 450), OcrMode.Normal, "en");
                Ocr(new Size(1050, 450), OcrMode.Normal, "ja");
            });
            Test("OCR / crop, dark background, 2× coordinate conversion and confidence", () =>
            {
                var size = new Size(1200, 650);
                using var sample = Fixture(size, "", true);
                using (var graphics = Graphics.FromImage(sample))
                using (var font = new Font("Segoe UI", 28, GraphicsUnit.Pixel))
                    graphics.DrawString("email: demo@example.invalid", font, Brushes.White, 312, 234);
                var area = new Rectangle(280, 200, 570, 120);
                var lines = engine.Read(sample, area, OcrMode.Auto, default);
                Check(lines.SelectMany(x => x.Words).Any(w => w.Glyphs.Length > 0 && w.Confidence > 0));
                var hit = Detection.Find(lines, new Preferences(), default).Candidates.Single(c => c.Label == "Email");
                Check(hit.Areas.All(r => area.Contains(r) && r.Top >= 224 && r.Bottom <= 282));
            });
            Test("OCR / explicit failure, cancellation and recovery", () =>
            {
                using var sample = Fixture(new Size(800, 225), "fixture");
                Throws<InvalidDataException>(() => engine.Read(sample, new Rectangle(0, 0, 2, 2), OcrMode.Auto, default));
                using var cancel = new CancellationTokenSource();
                cancel.Cancel();
                Throws<OperationCanceledException>(() => engine.Read(sample, new Rectangle(Point.Empty, sample.Size), OcrMode.Auto, cancel.Token));
                Check(engine.Read(sample, new Rectangle(Point.Empty, sample.Size), OcrMode.Auto, default).Length > 0);
            });
            Test("GUI / main window initializes in the running executable", () =>
            {
                using var window = new MainForm(Path.Combine(folder, "gui-settings"));
                window.CreateControl();
                Check(window.Handle != IntPtr.Zero && window.Text == "Privacy Masker 1.0.9");
            });
            Test("Input / WebP decode, transparency and animation rejection", () =>
            {
                using var still = Resource("static.webp");
                using var result = Images.Decode(still);
                Check(result.Size == new Size(8, 5));
                Check(result.GetPixel(0, 0).ToArgb() == Color.White.ToArgb());
                Check(result.GetPixel(2, 2).ToArgb() == Color.Red.ToArgb());
                using var animation = Resource("animated.webp");
                Throws<InvalidDataException>(() => Images.Decode(animation));
            });
            Test("Clipboard / Win32 copy, paste and privacy flags", () =>
            {
                if (!ClipboardTest.Enabled) throw new SkippedException("Enable the empty clipboard test explicitly or use Windows Sandbox.");
                try
                {
                    var timing = ClipboardTest.Run(Path.Combine(folder, "clipboard-comparison.png"));
                    clipboardTiming = new { OutputMilliseconds = timing.Output, PasteMilliseconds = timing.Paste };
                }
                catch (Clip.ClipboardChangedException)
                {
                    throw new SkippedException("The clipboard was not empty or changed during the test.");
                }
            });
            Test("Distribution / embedded assets and license notices", () =>
            {
                var assembly = typeof(SelfTest).Assembly;
                foreach (string name in new[] { "ocr.PrivacyMaskerNative.dll", "ocr.jpn.traineddata", "ocr.eng.traineddata",
                    "licenses.dotnet-NOTICES.txt", "licenses.leptonica-LICENSE", "licenses.libwebp-COPYING",
                    "licenses.tessdata-LICENSE", "licenses.tesseract-LICENSE", "licenses.THIRD-PARTY-NOTICES.md" })
                    using (var stream = assembly.GetManifestResourceStream(name))
                        Check(stream is { Length: > 0 }, name);
            });
            Regression101(Test, folder);
            Regression102(Test, folder);
            Regression103(Test, folder);
            Regression104(Test, folder);
            Regression105(Test, folder);
            Regression106(Test);
            Regression107(Test);
            Regression109(Test, folder, output);
            var record = new
            {
                Platform = RuntimeInformation.OSDescription,
                Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                Runtime = RuntimeInformation.FrameworkDescription,
                LogicalProcessors = Environment.ProcessorCount,
                OcrTimings = timings,
                ClipboardTiming = clipboardTiming,
                Results = results
            };
            using var log = new FileStream(output, FileMode.CreateNew);
            JsonSerializer.Serialize(log, record, new JsonSerializerOptions { WriteIndented = true });
            return results.Any(r => r.Outcome == "FAIL") ? 1 : 0;
        }
        finally { Directory.Delete(folder, recursive: true); }

        void Test(string name, Action test)
        {
            string id = name.Length > 3 && name[0] == 'P' && char.IsAsciiDigit(name[1]) && char.IsAsciiDigit(name[2])
                ? name[..3] : $"S{results.Count + 1:D2}";
            var timer = Stopwatch.StartNew();
            try { test(); results.Add(new(id, name, "PASS", timer.ElapsedMilliseconds, null)); }
            catch (SkippedException ex) { results.Add(new(id, name, "SKIP", timer.ElapsedMilliseconds, Diagnose(ex))); }
            catch (Exception ex) { results.Add(new(id, name, "FAIL", timer.ElapsedMilliseconds, Diagnose(ex))); }
        }

        void Ocr(Size size, OcrMode mode, string lang, OcrEngine? alternateEngine = null)
        {
            using var bitmap = Fixture(size, lang == "en" ? "Email: demo@example.invalid" : " ");
            if (lang is "ja" or "mixed")
            {
                using var stream = Resource(lang == "ja" ? "japanese-heading.png" : "mixed-heading.png");
                using var heading = Image.FromStream(stream);
                using var drawing = Graphics.FromImage(bitmap);
                drawing.DrawImageUnscaled(heading, 25, 15);
            }
            var timer = Stopwatch.StartNew();
            var lines = (alternateEngine ?? engine).Read(bitmap, new Rectangle(Point.Empty, size), mode, default);
            long ocrMs = timer.ElapsedMilliseconds;
            timer.Restart();
            var detected = Detection.Find(lines, new Preferences(), default).Candidates;
            timings.Add(new { size.Width, size.Height, Language = lang, OcrMilliseconds = ocrMs, DetectionMilliseconds = timer.ElapsedMilliseconds });
            var text = string.Concat(lines.SelectMany(x => x.Words).Select(x => x.Text));
            if (lang != "ja")
                Check(detected.Any(c => c.Label == "Email"));
            if (lang != "en") Check(text.Contains("東京都", StringComparison.Ordinal));
        }
    }

    private sealed class SkippedException(string reason, string step = "Test prerequisite", int? win32 = null,
        string? expected = null, Exception? cause = null) : Exception(reason, cause)
    {
        public string Step { get; } = step;
        public int? Win32 { get; } = win32;
        public string Expected { get; } = expected ?? "Required test environment";
    }

    private sealed class TestAssertion(string step, string expected, string actual, Exception? cause = null,
        string phase = "assertion", int? win32 = null) : Exception(step, cause)
    {
        public string Expected { get; } = expected;
        public string Actual { get; } = actual;
        public string Phase { get; } = phase;
        public int? Win32 { get; } = win32;
    }

    private static TestDiagnostic Diagnose(Exception exception)
    {
        while (exception is System.Reflection.TargetInvocationException { InnerException: { } reflected })
            exception = reflected;
        var cause = exception.InnerException ?? exception;
        int? win32 = cause is Win32Exception error ? error.NativeErrorCode :
            (cause.HResult & unchecked((int)0xffff0000)) == unchecked((int)0x80070000) ? cause.HResult & 0xffff : null;
        string hr = $"0x{cause.HResult:X8}";
        if (exception is SkippedException skipped)
            return new("prerequisite", skipped.Step, skipped.Expected, skipped.Message, cause.GetType().Name, hr, skipped.Win32 ?? win32);
        if (exception is TestAssertion assertion)
            return new(assertion.Phase, assertion.Message, assertion.Expected, assertion.Actual, cause.GetType().Name, hr, assertion.Win32 ?? win32);
        var method = new StackTrace(exception, false).GetFrames()
            .Select(frame => frame.GetMethod()).FirstOrDefault(m => m?.DeclaringType?.Assembly == typeof(SelfTest).Assembly);
        return new("execution", method?.Name ?? "Test body", "No unexpected exception", cause.GetType().Name,
            cause.GetType().Name, hr, win32);
    }

    private static Stream Resource(string name) => typeof(SelfTest).Assembly.GetManifestResourceStream("tests." + name)
        ?? throw new InvalidDataException();

    private static Bitmap Fixture(Size size, string text, bool dark = false)
    {
        var image = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(image);
        graphics.Clear(dark ? Color.FromArgb(27, 30, 35) : Color.White);
        if (text.Length == 0) return image;
        using var font = new Font("Segoe UI", size.Width >= 3000 ? 39 : 33, GraphicsUnit.Pixel);
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        graphics.DrawString(text, font, dark ? Brushes.White : Brushes.Black, 25, 24);
        if (size.Width >= 1920)
        {
            int rows = size.Width >= 3000 ? 14 : 8;
            using var body = new Font("Segoe UI", 26, GraphicsUnit.Pixel);
            for (int i = 0; i < rows; i++)
                graphics.DrawString($"Synthetic window / example record {i + 1:00} / status ready", body, Brushes.Black, 25, 90 + i * 46);
        }
        return image;
    }

    private static OcrLine[] Lines(string[] lines) => lines.Select((line, index) =>
    {
        int x = 0;
        var words = new List<OcrWord>();
        foreach (var word in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var glyphs = word.Select((character, i) => new OcrGlyph(character.ToString(), new Rectangle(x + i * 10, index * 30, 10, 20), 99)).ToArray();
            words.Add(new OcrWord(word, new Rectangle(x, index * 30, glyphs.Length * 10, 20), 99, glyphs));
            x += glyphs.Length * 10 + 6;
        }
        return new OcrLine(new Rectangle(0, index * 30, x, 20), words.ToArray());
    }).ToArray();

    private static Candidate[] Find(params string[] lines) => Detection.Find(Lines(lines), new Preferences(), default).Candidates;

    private static void Check(bool condition, string? fixture = null,
        [CallerArgumentExpression(nameof(condition))] string step = "")
    {
        // Fixture messages can contain OCR content. The diagnostic uses the static assertion instead.
        if (!condition) throw new TestAssertion(step, "true", "false");
    }

    private static void Verify(bool condition, string step, string expected, string actual)
    {
        if (!condition) throw new TestAssertion(step, expected, actual);
    }

    private static void Throws<T>(Action action, [CallerArgumentExpression(nameof(action))] string step = "") where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        catch (TestAssertion) { throw; }
        catch (Exception error) { throw new TestAssertion(step, typeof(T).Name, error.GetType().Name, error); }
        throw new TestAssertion(step, typeof(T).Name, "Operation succeeded");
    }

    private static void CheckPng(byte[] bytes)
    {
        Check(bytes[25] == 2, "PNG is not RGB");
        for (int i = 8; i < bytes.Length;)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(i, 4));
            string type = System.Text.Encoding.ASCII.GetString(bytes, i + 4, 4);
            Check(type is "IHDR" or "IDAT" or "IEND" or "sRGB" or "gAMA" or "pHYs", type);
            i += 12 + len;
        }
    }
}

