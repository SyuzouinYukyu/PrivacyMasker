namespace PrivacyMasker;

internal static partial class SelfTest
{
    private static void Regression104(Action<string, Action> test, string folder)
    {
        test("Detached contextual values retain an unresolved extent after manual masks", () =>
        {
            var label = FieldRow("API key: sample", 22, 44);
            var detached = FieldRow("末", 415, 178);
            var hit = FindDetached(Category.ApiKey, label, detached);
            Check(hit.PossibleTail!.Any(area => area.Contains(detached.Area)));
            using var source = Fixture(new Size(530, 270), "");
            using var form = TestWindow(folder, source);
            Set(form, "candidates", new[] { hit });
            SetEnum(form, "analysisStatus", "Partial");
            Call(form, "ReviewCandidates", true, false, new[] { 0 }, (Func<string, bool>)(_ => true));
            ExpectExtentWarning(form);
            Call(form, "AddMasks", (object)new[] { new Mask(detached.Area, Color.Black.ToArgb(), 4, MaskKind.Solid) });
            Call(form, "ConfirmExtent", 0, NoPrompt);
            ExpectExtentWarning(form);
        });

        test("Detached punctuation keeps its source coordinates after quote normalization", () =>
        {
            foreach (var symbol in new[] { "，", "；", "｜", "§" })
            {
                var quote = FieldRow("Password: 「値」", 20, 160);
                var next = FieldRow(symbol, 380, 28);
                var hit = FindDetached(Category.Password, quote, next);
                Check(hit.PossibleTail!.Any(area => area.Contains(next.Area)));
            }
            var simple = FieldRow("Password: 「値」", 20, 160);
            var caption = FieldRow("ordinary caption", 380, 28);
            var settings = new Preferences();
            Check(!Detection.Find([simple, caption], settings, default).Candidates.Single().Incomplete);
        });

        test("Trailing assignment and leftward continuation retain a review obligation", () =>
        {
            var assignment = FieldRow("Login:", 56, 17);
            var token = FieldRow("fictional", 392, 109);
            var hit = FindDetached(Category.Account, assignment, token);
            Check(hit.Areas.Length == 0 && hit.PossibleTail!.Any(area => area.Contains(token.Area)));
            var anchor = FieldRow("Password: abc", 143, 24);
            var leftward = FieldRow("X", 20, 24);
            hit = FindDetached(Category.Password, anchor, leftward);
            Check(hit.PossibleTail!.Any(area => area.Contains(leftward.Area)));
        });

        static Candidate FindDetached(Category category, params OcrLine[] rows)
        {
            var settings = new Preferences { Disabled = Enum.GetValues<Category>().Where(item => item != category).ToHashSet() };
            var hit = Detection.Find(rows, settings, default).Candidates.Single();
            Check(hit.Incomplete && !hit.CanConfirmExtent);
            return hit;
        }

        static OcrLine FieldRow(string text, int x, int y)
        {
            var area = new Rectangle(x, y, text.Length * 8, 16);
            var glyphs = text.Select((value, index) =>
                new OcrGlyph(value.ToString(), new Rectangle(x + index * 8, y, 8, 16), 90)).ToArray();
            return new OcrLine(area, [new OcrWord(text, area, 90, glyphs)]);
        }
    }
}
