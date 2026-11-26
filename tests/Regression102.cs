using System.Drawing.Imaging;

namespace PrivacyMasker;

internal static partial class SelfTest
{
    private static void Regression102(Action<string, Action> test, string folder)
    {
        test("P30 / same-line label-like text retains an unresolved suffix", () =>
            BoundaryWorkflow("Password: sample Profile path: audit suffix", folder, "p30"));
        test("P31 / spaced pipe retains an unresolved suffix", () =>
            BoundaryWorkflow("Password: sample | audit suffix", folder, "p31"));
        test("P32 / touching adjacent field clips only the right margin", () =>
        {
            var row = Lines(["Password: fake Profile path: notes"]).Single();
            SpaceField(row, 2, 0);
            var words = row.Words.Select(word => Reposition(word, 12, 15)).ToArray();
            var first = new OcrLine(Rectangle.Union(words[0].Area, words[1].Area), words[..2]);
            var second = new OcrLine(Rectangle.Union(words[2].Area, words[^1].Area), words[2..]);
            var hit = Detection.Find([first, second], new Preferences(), default).Candidates.Single(c => c.Label == "Password");
            Check(hit.Incomplete && hit.CanConfirmExtent && hit.NextFieldLeft == words[1].Area.Right && hit.NeedsPositionCheck(4));
            using var source = Fixture(new Size(words[^1].Area.Right + 12, 60), "");
            PaintGlyphs(source, words[1..]);
            using var form = TestWindow(folder, source);
            Set(form, "candidates", new[] { hit });
            SetEnum(form, "analysisStatus", "Partial");
            int prompts = 0;
            Call(form, "ReviewCandidates", true, false, new[] { 0 }, (Func<string, bool>)(_ => { prompts++; return true; }));
            var mask = Get<EditHistory>(form, "history").Current.Masks.Single();
            var a = words[1].Area;
            var expected = Rectangle.FromLTRB(a.Left - 4, a.Top - 4, a.Right, a.Bottom + 4);
            Check(prompts == 2 && mask.Area == a && mask.Padding == 4 && mask.RightPaddingLimit == 0);
            ExpectExtentWarning(form);
            Check(mask.Padded(source.Size) == expected);
            using (var drawing = Graphics.FromImage(source))
            {
                drawing.FillRectangle(Brushes.Crimson, a.Left - 4, a.Top, 1, 1);
                drawing.FillRectangle(Brushes.Crimson, a.Left, a.Top - 4, 1, 1);
                drawing.FillRectangle(Brushes.Crimson, a.Left, a.Bottom + 3, 1, 1);
            }
            AssertSavedMask(source, [mask], [expected], folder, "p32");
        });

        test("Additional / shared field parser and independent-layout controls", () =>
        {
            var rules = new Preferences { Rules = [new("custom", "Synthetic label", RuleAction.Right, MatchKind.Exact, false, true)] };
            foreach (var (sample, type) in new[]
            {
                ("API key: sample Profile path: suffix","ApiKey"),
                ("Access token: sample | audit suffix","AccessToken"),
                ("Login: sample Profile path: suffix","Account"),
                ("Synthetic label: sample | audit suffix","@custom")
            })
            {
                var row = Lines([sample]).Single();
                var hit = FindCandidate(row, type, rules);
                Check(hit.Incomplete && hit.CanConfirmExtent && hit.NextFieldLeft is null &&
                    hit.PossibleTail!.Any(box => box.Contains(row.Words[^1].Area)));
            }
            var quoted = Lines(["Password: \"sample Profile path: audit | suffix\" Profile path: notes"]).Single();
            VerifyCoverage(FindCandidate(quoted, "Password"), quoted.Words[1..7], quoted.Words[7].Area, folder);
            var unquoted = Lines(["Password: fixture words;and,more"]).Single();
            VerifyCoverage(FindCandidate(unquoted, "Password"), unquoted.Words[1..], null, folder);
            var independent = Lines(["Login: fake Profile path: notes"]).Single();
            SpaceField(independent, 2, 42);
            VerifyCoverage(FindCandidate(independent, "Account"), [independent.Words[1]], independent.Words[2].Area, folder, incomplete: true);
        });

        test("Additional / directional margins, image edges and mosaic overlap", () =>
        {
            using var source = Fixture(new Size(52, 48), "");
            using (var g = Graphics.FromImage(source)) g.Clear(Color.Crimson);
            var area = new Rectangle(16, 14, 9, 8);
            foreach (int padding in new[] { 0, 4, 7 })
                foreach (int gap in new[] { 0, 1, 3, 4, 8 })
                {
                    var mask = new Candidate("fixture", [area], NextFieldLeft: area.Right + gap)
                        .MaskFor(area, Color.Black.ToArgb(), padding);
                    var expected = Rectangle.FromLTRB(area.Left - padding, area.Top - padding,
                        area.Right + Math.Min(gap, padding), area.Bottom + padding);
                    Check(mask.Padded(source.Size) == expected && expected.Contains(area));
                    using var rendered = Images.Render(source, [mask]);
                    CheckOpaquePixels(source, rendered, [expected]);
                }
            foreach (var corner in new[] { new Point(0, 0), new Point(48, 0), new Point(0, 44), new Point(48, 44) })
            {
                var rect = new Rectangle(corner, new Size(4, 4));
                var mask = new Mask(rect, Color.Black.ToArgb(), 4, MaskKind.Solid, 1);
                var expected = Rectangle.Intersect(new Rectangle(Point.Empty, source.Size),
                    Rectangle.FromLTRB(rect.Left - 4, rect.Top - 4, rect.Right + 1, rect.Bottom + 4));
                Check(mask.Padded(source.Size) == expected);
                using var output = Images.Render(source, [mask, new Mask(expected, 0, 0, MaskKind.Mosaic)]);
                CheckOpaquePixels(source, output, [expected]);
            }
        });

        test("Additional / candidate aggregation is order independent and never shrinks", () =>
        {
            using var source = Fixture(new Size(60, 50), "");
            var area = new Rectangle(17, 16, 8, 10);
            foreach (var order in new[] { new[] { 0, 1 }, new[] { 1, 0 } })
            {
                using var form = TestWindow(folder, source);
                Set(form, "candidates", new[] { new Candidate("capped", [area], NextFieldLeft: area.Right),
                    new Candidate("uncapped", [area]) });
                foreach (int index in order)
                    Call(form, "ReviewCandidates", true, false, new[] { index }, (Func<string, bool>)(_ => true));
                var state = Get<EditHistory>(form, "history").Current;
                var expected = Rectangle.FromLTRB(13, 12, 29, 30);
                Check(state.Reviewed.Length == 2 && state.Masks.Single().Padded(source.Size) == expected);
                using var output = Images.Render(source, state.Masks);
                CheckOpaquePixels(source, output, [expected]);
            }
            using var bulk = TestWindow(folder, source);
            Set(bulk, "candidates", new[] { new Candidate("limited", [area], NextFieldLeft: area.Right + 1),
                new Candidate("open", [area]) });
            Call(bulk, "ReviewCandidates", true, true, Array.Empty<int>(), (Func<string, bool>)(_ => true));
            Check(Get<EditHistory>(bulk, "history").Current.Masks.Single().RightPadding == 4);
        });

        test("Additional / directional masks survive templates and history with safe geometry edits", () =>
        {
            using var source = Fixture(new Size(100, 80), "");
            var mask = new Mask(new Rectangle(30, 25, 18, 12), Color.Black.ToArgb(), 4, MaskKind.Solid, 0);
            var store = new PreferenceStore(Path.Combine(folder, "direction-template"));
            var settings = store.Load();
            settings.Templates.Add(new Template("synthetic", source.Size, [mask, mask with { RightPaddingLimit = null }]));
            store.Save(settings);
            var template = new PreferenceStore(Path.Combine(folder, "direction-template")).Load().Templates.Single();
            Check(template.Masks[0] == mask && template.Masks[1].RightPaddingLimit is null && template.Masks[1].RightPadding == 4);
            Check(template.Scale(source.Size)[0] == mask && template.Scale(new Size(200, 160))[0].RightPadding == 4);

            using var form = TestWindow(folder, source);
            Call(form, "AddMasks", (object)new[] { mask });
            var canvas = Get<Canvas>(form, "canvas");
            canvas.Mode = Tool.Select;
            var offset = Get<Viewport>(canvas, "view").Origin;
            var start = Point.Round(new PointF(offset.X + 38, offset.Y + 30));
            var end = new Point(start.X + 9, start.Y + 6);
            Mouse(canvas, "OnMouseDown", start);
            Mouse(canvas, "OnMouseMove", end);
            Mouse(canvas, "OnMouseUp", end);
            var history = Get<EditHistory>(form, "history");
            var moved = history.Current.Masks.Single();
            Check(moved.Area.Location == new Point(39, 31) && moved.RightPaddingLimit is null);
            var corner = Point.Round(new PointF(offset.X + moved.Area.Right, offset.Y + moved.Area.Bottom));
            Mouse(canvas, "OnMouseDown", corner);
            Mouse(canvas, "OnMouseMove", new(corner.X + 7, corner.Y + 7));
            Mouse(canvas, "OnMouseUp", new(corner.X + 7, corner.Y + 7));
            var resized = history.Current.Masks.Single();
            Check(resized.Area.Size == new Size(25, 19) && resized.RightPadding == 4);
            Call(form, "Undo", false);
            Check(history.Current.Masks.Single() == moved);
            Call(form, "Undo", false);
            Check(history.Current.Masks.Single() == mask);
            Call(form, "Undo", true);
            Call(form, "Undo", true);
            Check(history.Current.Masks.Single() == resized);
            AssertSavedMask(source, [resized], [resized.Padded(source.Size)], folder, "edited-direction");
        });
    }

    private static void BoundaryWorkflow(string text, string folder, string stem)
    {
        var line = Lines([text]).Single();
        var words = line.Words.Select(word => Reposition(word, 12, 14)).ToArray();
        var row = new OcrLine(Rectangle.Union(words[0].Area, words[^1].Area), words);
        var hit = FindCandidate(row, "Password");
        Check(hit.Incomplete && hit.CanConfirmExtent && hit.NextFieldLeft is null);
        Check(hit.Areas.Any(area => area.Contains(words[1].Area)));
        Check(words[2..].SelectMany(word => word.Glyphs).All(glyph => hit.PossibleTail!.Any(area => area.Contains(glyph.Area))));
        using var source = Fixture(new Size(words[^1].Area.Right + 12, 65), "");
        PaintGlyphs(source, words[1..]);
        using var form = TestWindow(folder, source);
        Set(form, "candidates", new[] { hit });
        SetEnum(form, "analysisStatus", "Partial");
        Call(form, "RefreshList");
        var history = Get<EditHistory>(form, "history");
        var review = Get<ListView>(form, "candidateList");
        Check(review.Items[0].SubItems[1].Text.Contains("不完全"));
        Call(form, "ReviewCandidates", true, true, new[] { 0 }, NoPrompt);
        Check(history.Current.Masks.Length == 0 && history.Current.Reviewed.Length == 0);
        Call(form, "ReviewCandidates", false, false, new[] { 0 }, NoPrompt);
        Check(history.Current.Reviewed.Single() == new CandidateReview(0, false));
        ExpectExtentWarning(form);
        Call(form, "Undo", false);
        Call(form, "ReviewCandidates", true, false, new[] { 0 }, (Func<string, bool>)(message =>
        {
            Check(message.Contains("不完全"));
            return true;
        }));
        Call(form, "ConfirmExtent", 0, NoPrompt);
        Check(!history.Current.Reviewed.Single().ExtentConfirmed && review.Items[0].SubItems[1].Text.Contains("不完全"));
        ExpectExtentWarning(form);

        var supplement = hit.PossibleTail!.SelectMany(a =>
        {
            var bounds = new Mask(a, 0, 4, MaskKind.Solid).Padded(source.Size);
            int half = bounds.Width / 2;
            return new[]
            {
                new Mask(new Rectangle(bounds.X, bounds.Y, half, bounds.Height), Color.Black.ToArgb(), 0, MaskKind.Solid),
                new Mask(new Rectangle(bounds.X + half, bounds.Y, bounds.Width - half, bounds.Height), Color.Black.ToArgb(), 0, MaskKind.Solid)
            };
        }).ToArray();
        Call(form, "AddMasks", (object)supplement);
        ExpectExtentWarning(form);
        Call(form, "ConfirmExtent", 0, (Func<string, bool>)(_ => true));
        Check(history.Current.Reviewed.Single().ExtentConfirmed && review.Items[0].SubItems[1].Text == "範囲確認済み");
        var approval = Call(form, "ConfirmOutput", NoPrompt);
        Check(approval is not null);
        Set(form, "analysisHadErrors", true);
        ExpectExtentWarning(form);
        Set(form, "analysisHadErrors", false);
        var expected = hit.Areas.Concat(hit.PossibleTail!)
            .Select(area => new Mask(area, 0, 4, MaskKind.Solid).Padded(source.Size)).ToArray();
        Exception? error = null;
        int outputs = 0;
        Func<Bitmap, Mask[], Task> output = (snapshot, masks) =>
        {
            outputs++;
            try { AssertSavedMask(snapshot, masks, expected, folder, stem); }
            catch (Exception failure) { error = failure; }
            return Task.CompletedTask;
        };
        Complete(Call(form, "Output", approval, "fixture", output));
        if (error is not null) throw error;
        Check(outputs == 1);
        Call(form, "ChangeMask", history.Current.Masks.Length - 1,
            (Func<Mask, Mask>)(m => m.WithArea(new Rectangle(m.Area.X, m.Area.Y + 25, m.Area.Width, m.Area.Height))));
        ExpectExtentWarning(form);
        Call(form, "Undo", false);
        Check(Call(form, "ConfirmOutput", NoPrompt) is not null);
        Call(form, "Undo", true);
        ExpectExtentWarning(form);
    }

    private static void ExpectExtentWarning(MainForm form)
    {
        int prompts = 0;
        var approved = Call(form, "ConfirmOutput", (Func<string, bool>)(text =>
        {
            Check(text.Contains("一部未完了"));
            prompts++;
            return false;
        }));
        Check(approved is null && prompts == 1);
    }

    private static void PaintGlyphs(Bitmap source, OcrWord[] words)
    {
        using var drawing = Graphics.FromImage(source);
        foreach (var glyph in words.SelectMany(word => word.Glyphs)) drawing.FillRectangle(Brushes.Crimson, glyph.Area);
    }

    private static OcrWord Reposition(OcrWord word, int x, int y)
    {
        Rectangle Move(Rectangle bounds) => new(bounds.X + x, bounds.Y + y, bounds.Width, bounds.Height);
        return word with { Area = Move(word.Area), Glyphs = word.Glyphs.Select(g => g with { Area = Move(g.Area) }).ToArray() };
    }

    private static void AssertSavedMask(Bitmap source, Mask[] masks, Rectangle[] expected, string folder, string stem)
    {
        using var rendered = Images.Render(source, masks);
        var path = Path.Combine(folder, stem + ".png");
        Images.Save(rendered, path, false, null, null);
        byte[] bytes = File.ReadAllBytes(path);
        Check(bytes.SequenceEqual(Images.Png(rendered)));
        CheckPng(bytes);
        using var opened = Images.Open(path, out _);
        CheckOpaquePixels(source, opened, expected);
    }

    private static void CheckOpaquePixels(Bitmap source, Bitmap output, Rectangle[] expected)
    {
        for (int y = 0; y < source.Height; y++)
            for (int x = 0; x < source.Width; x++)
                Check(output.GetPixel(x, y).ToArgb() == (expected.Any(area => area.Contains(x, y))
                    ? Color.Black.ToArgb() : source.GetPixel(x, y).ToArgb()));
    }
}
