namespace PrivacyMasker;

internal static partial class SelfTest
{
    private static void Regression106(Action<string, Action> test)
    {
        test("PM103-01 / review follows a complete multi-band assignment", () =>
        {
            const string title = "Synthetic project review field";
            foreach (var kind in new[] { MatchKind.Exact, MatchKind.Contains, MatchKind.Regex })
            {
                var preferences = new Preferences
                {
                    Rules = [new Rule("Fixture", kind == MatchKind.Regex ? "^" + title + "$" : title,
                        RuleAction.Right, kind, false, true)]
                };
                var lines = new[] { "Heading", "Synthetic", "project", " ", "review", "field", "＝", "sample" }
                    .Select((text, index) => Band(text, index)).ToArray();
                var candidate = Detection.Find(lines, preferences, default).Candidates.Single(c => c.Label == "@Fixture");
                Check(candidate.Incomplete && !candidate.CanConfirmExtent);
                Check(candidate.PossibleTail!.Any(area => area.Contains(lines[^1].Area)));
                Check(!Detection.Find(lines[..^1], preferences, default).Candidates.Any(c => c.Label == "@Fixture"));
            }
        });
        test("PM102-01 / independent field ownership ends before detached punctuation", () =>
        {
            var first = Band("Password: \"sample\"", 0);
            var other = Band("Login: 「test」", 3, 260);
            var prefs = new Preferences();
            Candidate Find(OcrLine[] rows) => Detection.Find(rows, prefs, default).Candidates.Single(c => c.Label == "Password");
            Check(!Find([first, other]).Incomplete);
            var mark = Band("；", 3, 480);
            foreach (var layout in new[] { new[] { first, other, mark }, new[] { first, mark, other } })
            {
                var candidate = Find(layout);
                Check(candidate.Incomplete && !candidate.CanConfirmExtent &&
                    candidate.PossibleTail!.Any(area => area.Contains(mark.Area)));
            }
        });

        static OcrLine Band(string text, int row, int x = 12)
        {
            int y = row * 40 + 12;
            var bounds = new Rectangle(x, y, text.Length * 8, 16);
            var glyphs = text.Select((c, i) => new OcrGlyph(c.ToString(), new Rectangle(x + i * 8, y, 8, 16), 95)).ToArray();
            return new OcrLine(bounds, [new OcrWord(text, bounds, 95, glyphs)]);
        }
    }
}
