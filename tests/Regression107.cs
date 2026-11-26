namespace PrivacyMasker;

internal static partial class SelfTest
{
    private static void Regression107(Action<string, Action> test)
    {
        test("PM106-02 / preserve recognized characters across standard label fragments", () =>
        {
            foreach (string stem in new[] { "ユーザー", "ログイン" })
            {
                var value = Word("Example123", 80, 105);
                var lines = new[] { Line(Word(stem, 10, 10)), Line(Word("Ｉ", 20, 35)),
                    Line(Word("ｄ：", 30, 70)), Line(value) };
                var hit = Find(lines).Single();
                Check(hit.Incomplete && !hit.CanConfirmExtent &&
                    hit.PossibleTail!.Any(area => area.Contains(value.Area)));

                var localValue = Word("Example 123", 94, 10);
                var local = Find([Line(Word(stem, 10, 10), Word("I", 44, 10),
                    Word("D:", 54, 10), localValue)]).Single();
                Check(!local.Incomplete && local.Areas.SequenceEqual([localValue.Area]));
                Check(Find([Line(Word(stem + " ", 10, 10)), ..lines[1..]]).Length == 0);
            }
        });

        static OcrWord Word(string text, int x, int y) => new(text,
            new Rectangle(x,y,text.Length * 8,16),95,
            [..text.Select((c,i) => new OcrGlyph(c.ToString(),new Rectangle(x+i*8,y,8,16),95))]);
        static OcrLine Line(params OcrWord[] words) =>
            new(words.Select(w => w.Area).Aggregate(Rectangle.Union), words);
        static Candidate[] Find(OcrLine[] lines) =>
            Detection.Find(lines, new Preferences(), default).Candidates.Where(c => c.Label == "Account").ToArray();
    }
}
