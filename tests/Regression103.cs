namespace PrivacyMasker;

internal static partial class SelfTest
{
    private static void Regression103(Action<string, Action> test, string folder)
    {
        test("PM100-03 / spacing, OCR rows and multiple label-like fragments", () =>
        {
            const string sample = "Password: sample Profile path: text API key: tail";
            var prefs = new Preferences { Disabled = Enum.GetValues<Category>().Where(c => c != Category.Password).ToHashSet() };
            foreach (int gap in new[] { 23, 24, 25, 40, 65 })
            {
                var row = Lines([sample]).Single();
                SpaceField(row, 2, gap);
                AssertTail(FindCandidate(row, "Password", prefs), row.Words[^1].Glyphs[^1].Area);
            }
            foreach (int gap in new[] { 0, 1 })
            {
                var row = Lines([sample]).Single();
                SpaceField(row, 2, gap);
                var hit = Detection.Find([Span(row.Words[..2]), Span(row.Words[2..])], prefs, default).Candidates.Single();
                AssertTail(hit, row.Words[^1].Glyphs[^1].Area);
            }
            var wrapped = Lines(["Password: first part", "Profile path: more", "ending"]);
            wrapped[2] = Span(wrapped[2].Words.Select(w => Reposition(w, 0, 70)).ToArray());
            AssertTail(Detection.Find(wrapped, prefs, default).Candidates.Single(), wrapped[2].Words[^1].Area);
            var offsetRow = Span(wrapped[1].Words.Select(w => Reposition(w, wrapped[0].Area.Right + 25, 0)).ToArray());
            AssertTail(Detection.Find([wrapped[0], offsetRow], prefs, default).Candidates.Single(), offsetRow.Words[^1].Area);

            var longRow = Lines(["Password: sample Profile path: " + new string('Z', 4150)]).Single();
            var bounded = FindCandidate(longRow, "Password", prefs);
            Check(bounded.Incomplete && !bounded.CanConfirmExtent &&
                bounded.PossibleTail!.Any(box => box.Contains(longRow.Words[^1].Glyphs[^1].Area)));
        });

        test("PM102-01 / quoted values retain ambiguous punctuation and original glyphs", () =>
        {
            foreach (string suffix in new[] { ",", "; ", "|", "|suffix", " ; suffix", " , | ; ", " ||; , suffix",
                " , Profile path: notes", " ” suffix", " §", "，suffix" })
            {
                var row = Lines(["Password: \"sample\"" + suffix]).Single();
                var hit = FindCandidate(row, "Password");
                var glyphs = row.Words.SelectMany(word => word.Glyphs).Skip("Password:\"sample\"".Length);
                foreach (var glyph in glyphs) AssertTail(hit, glyph.Area);
            }
            foreach (string text in new[] { "Password: \"sample\"", "Password: \"with \"\"quoted\"\" word\"",
                """Password: "with \"quoted\" word" """, "Password: \"sample\" Profile path: notes" })
                Check(!Find(text).Single(hit => hit.Label == "Password").Incomplete);
            Check(Find("Password: \"unclosed").Single().Incomplete);
        });

        test("PM102-01 / unmapped primary or suffix glyphs keep review unresolved", () =>
        {
            var row = Lines(["Password: \"sample\" | suffix"]).Single();
            MakeUnmapped(row.Words, 2);
            var hit = FindCandidate(row, "Password");
            Check(hit.Incomplete && !hit.CanConfirmExtent && hit.PossibleTail!.Any(box => box.Contains(row.Words[^1].Area)));
            Check(!hit.ExtentCovered(new Size(450, 32), 4, [new Mask(new Rectangle(0, 0, 450, 32), 0, 0, MaskKind.Solid)]));

            row = Lines(["Password: sample"]).Single();
            MakeUnmapped(row.Words, 1);
            hit = FindCandidate(row, "Password");
            Check(hit.Incomplete && !hit.CanConfirmExtent && hit.Areas.Length == 0);
            using var source = Fixture(new Size(450, 60), "");
            using var form = TestWindow(folder, source);
            Get<Canvas>(form, "canvas").FocusCandidate(hit);
            Set(form, "candidates", new[] { hit });
            SetEnum(form, "analysisStatus", "Partial");
            ExpectExtentWarning(form);

            static void MakeUnmapped(OcrWord[] words, int index)
            {
                var word = words[index];
                words[index] = word with { Glyphs = word.Glyphs.Select(glyph => glyph with { Area = new Rectangle(45, 2, 0, 5) }).ToArray() };
            }
        });

        test("PM102-01 / confirmation rechecks coverage, history and detection generation", () =>
        {
            var row = Lines(["Password: \"value\" | end"]).Single();
            var words = row.Words.Select(word => Reposition(word, 12, 16)).ToArray();
            var hit = FindCandidate(Span(words), "Password");
            using var source = Fixture(new Size(row.Area.Width + 30, 70), "");
            using var form = TestWindow(folder, source);
            Set(form, "candidates", new[] { hit, new Candidate("duplicate", hit.Areas) });
            SetEnum(form, "analysisStatus", "Partial");
            Call(form, "ReviewCandidates", true, true, Array.Empty<int>(), NoPrompt);
            Call(form, "ReviewCandidates", false, false, new[] { 0 }, NoPrompt);
            ExpectExtentWarning(form);
            var history = Get<EditHistory>(form, "history");
            var tail = hit.PossibleTail!.Select(area => new Mask(area, Color.Black.ToArgb(), 4, MaskKind.Solid)).ToArray();
            Call(form, "AddMasks", (object)tail);
            Call(form, "ConfirmExtent", 0, (Func<string, bool>)(_ =>
            {
                Call(form, "Undo", false);
                return true;
            }));
            Check(history.Current.Reviewed.All(review => !review.ExtentConfirmed));
            ExpectExtentWarning(form);
            Call(form, "Undo", true);
            Call(form, "ConfirmExtent", 0, (Func<string, bool>)(_ => true));
            Check(Call(form, "ConfirmOutput", NoPrompt) is not null);
            Call(form, "ChangeMask", 1, (Func<Mask, Mask>)(mask =>
                mask with { Padding = 0, Area = new Rectangle(mask.Area.X + 1, mask.Area.Y, mask.Area.Width - 1, mask.Area.Height) }));
            ExpectExtentWarning(form);
            Call(form, "Undo", false);
            Check(Call(form, "ConfirmOutput", NoPrompt) is not null);
            Call(Get<Canvas>(form, "canvas"), "SelectMask", 1);
            Call(form, "DeleteSelected");
            ExpectExtentWarning(form);
            Call(form, "Undo", false);
            Check(Call(form, "ConfirmOutput", NoPrompt) is not null);
            Call(form, "ApplyDetectionSettings", OcrMode.Normal, new HashSet<Category> { Category.Phone }, new List<Rule>());
            Check(history.Current.Reviewed.Length == 0 && Get<Candidate[]>(form, "candidates").Length == 0);
            Check(Call(form, "ConfirmOutput", (Func<string, bool>)(_ => false)) is null);
        });

        static OcrLine Span(OcrWord[] words) => new(words.Select(word => word.Area).Aggregate(Rectangle.Union), words);
        static void AssertTail(Candidate hit, Rectangle glyph) =>
            Check(hit.Incomplete && hit.CanConfirmExtent && hit.PossibleTail!.Any(area => area.Contains(glyph)));
    }
}
