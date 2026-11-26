using System.Drawing.Imaging;

namespace PrivacyMasker;

internal static partial class SelfTest
{
    private static void Regression105(Action<string, Action> test, string folder)
    {
        test("PM100-03 / source-word order survives physical placement", () =>
        {
            var settings = new Preferences
            {
                Rules = [new Rule("Fixture", "保管名", RuleAction.Right, MatchKind.Exact, false, true)]
            };
            foreach (var (label, category) in new[]
            {
                ("Password:", "Password"), ("API key:", "ApiKey"), ("Access token:", "AccessToken"),
                ("Login:", "Account"), ("保管名＝", "@Fixture")
            })
            {
                var field = Observed(label, 205, 18);
                var value = Observed("sample", 345, 18);
                var first = Observed("X", 12, 18);
                var second = Observed("Y", 60, 18);
                var hit = CandidateFor(settings, category, Band(field, value, first, second));
                Pending(hit);
                Check(hit.PossibleTail!.Any(area => area.Contains(first.Area) && area.Contains(second.Area)));
                var control = CandidateFor(settings, category, Band(first, second, field, value));
                Check(!control.Incomplete);
            }
        });

        test("PM102-01 / source separators beyond the first disconnected band", () =>
        {
            var main = Band(Observed("パスワード：『仮値』", 12, 15));
            var publicBand = Band(Observed("Public caption.", 400, 92));
            var symbol = Observed("；", 240, 185);
            var pipe = Observed("｜", 282, 185);
            var mixedBand = Band(Observed("note", 194, 185), symbol, pipe, Observed("text", 300, 185));
            var later = Band(Observed("，", 400, 260));
            foreach (OcrLine[] layout in new[] { new[] { main, publicBand, mixedBand, later }, new[] { main, later, mixedBand, publicBand } })
            {
                var hit = CandidateFor(new Preferences(), "Password", layout);
                Pending(hit);
                Check(hit.PossibleTail!.Any(area => area.Contains(symbol.Area) && area.Contains(pipe.Area)));
                Check(hit.PossibleTail!.Any(area => area.Contains(later.Area)));
            }
            Check(!CandidateFor(new Preferences(), "Password", main, publicBand).Incomplete);
        });

        test("PM103-01 / assignments are recognized over source and visual fragments", () =>
        {
            var settings = new Preferences
            {
                Rules = [new Rule("Fixture", "保管名", RuleAction.Right, MatchKind.Exact, false, true)]
            };
            var sign = Band(Observed("＝", 105, 86));
            var value = Band(Observed("example", 300, 124));
            Pending(CandidateFor(settings, "Password", Band(Observed("Password", 52, 26)), sign, value));
            Pending(CandidateFor(settings, "AccessToken", Band(Observed("Access", 53, 153)),
                Band(Observed("token", 95, 31)), sign, value));
            Pending(CandidateFor(settings, "AccessToken", Band(Observed("アクセス", 30, 23)),
                Band(Observed("トークン", 87, 55)), sign, value));
            Pending(CandidateFor(settings, "@Fixture", Band(Observed("保管名", 21, 24)), sign, value));
            Check(Detection.Find([Band(Observed("Password", 25, 22)), sign], settings, default).Candidates.Length == 0);
            Check(Detection.Find([Band(Observed("Public description", 20, 24)), sign, value], settings, default).Candidates.Length == 0);
        });

        test("Unlocated source separators retain the common output warning", () =>
        {
            var label = Band(Observed("API key: ＂example＂", 25, 13));
            var unavailable = Observed("；", 410, 130) with
            {
                Area = Rectangle.Empty,
                Glyphs = [new OcrGlyph("；", Rectangle.Empty, 95)]
            };
            var between = Band(Observed("Public caption", 325, 91));
            var hit = CandidateFor(new Preferences(), "ApiKey", label, between, Band(unavailable));
            Pending(hit);
            using var source = Fixture(new Size(530, 210), "");
            using var form = TestWindow(folder, source);
            Set(form, "candidates", new[] { hit });
            SetEnum(form, "analysisStatus", "Partial");
            Call(form, "ReviewCandidates", true, false, new[] { 0 }, (Func<string, bool>)(_ => true));
            ExpectExtentWarning(form);
            Check(Call(form, "ConfirmOutput", (Func<string, bool>)(_ => true)) is not null);
            ExpectExtentWarning(form);
        });

        test("PNG transaction / rollback preserves namespace and destination", () =>
        {
            var target = Path.Combine(folder, "protected-105.png");
            using var image = new Bitmap(32, 24, PixelFormat.Format24bppRgb);
            Images.Save(image, target, false, null, null);
            var known = ImageOutput.Inspect(target) ?? throw new IOException();
            byte[] previous = File.ReadAllBytes(target);
            Throws<IOException>(() => ImageOutput.WritePng(target, known.Identity, null, null, stream =>
            {
                stream.WriteByte(42);
                stream.Flush();
                Check(File.ReadAllBytes(target).SequenceEqual(previous));
                Check(Directory.GetFiles(folder, ".privacy-masker-*.tmp").Length == 0);
                throw new IOException("Synthetic encoder cancellation.");
            }, known.Security));
            Check(ImageOutput.Existing(target) == known.Identity);
            Check(File.ReadAllBytes(target).SequenceEqual(previous));
            Check(Directory.GetFiles(folder, ".privacy-masker-*.tmp").Length == 0);
            Throws<IOException>(() => Images.Save(image, target, false, null, null));
            Check(File.ReadAllBytes(target).SequenceEqual(previous));
        });

        static OcrWord Observed(string text, int x, int y) => new(text, new Rectangle(x, y, text.Length * 8, 16), 95,
            [.. text.Select((ch, i) => new OcrGlyph(ch.ToString(), new Rectangle(x + i * 8, y, 8, 16), 95))]);
        static OcrLine Band(params OcrWord[] words) => new(words.Select(word => word.Area)
            .Where(area => !area.IsEmpty).Aggregate(Rectangle.Empty,
                (first, next) => first.IsEmpty ? next : Rectangle.Union(first, next)), words);
        static Candidate CandidateFor(Preferences preferences, string name, params OcrLine[] lines) =>
            Detection.Find(lines, preferences, default).Candidates.Single(candidate => candidate.Label == name);
        static void Pending(Candidate candidate) => Check(candidate.Incomplete && !candidate.CanConfirmExtent);
    }
}
