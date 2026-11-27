using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace PrivacyMasker;

internal static partial class SelfTest
{
    private static void Regression101(Action<string, Action> test, string folder)
    {
        test("P05 / NTFS replacement removes named streams", () =>
        {
            RequireNtfs(folder);
            string source = Path.Combine(folder, "source-ads.png"), target = Path.Combine(folder, "out-ads.png");
            using (var fixture = Resource("metadata.png"))
            using (var file = File.Create(source)) fixture.CopyTo(file);
            File.Copy(source, target);
            File.WriteAllBytes(source + ":original-fixture", [9, 8, 7, 6]);
            File.WriteAllBytes(target + ":fixture", [1, 2, 3, 4]);
            File.WriteAllBytes(target + ":unknown", [5, 6, 7, 8]);
            string before = FileHash(source);
            Check(StreamNames(target).Length == 2);
            using var image = Images.Open(source, out var id);
            using var masked = Images.Render(image, [new Mask(new Rectangle(7, 8, 10, 11), Color.Black.ToArgb(), 4, MaskKind.Solid)]);
            var old = ImageOutput.Existing(target);
            Check(old is not null);
            Images.Save(masked, target, old, source, id);
            Check(StreamNames(target).Length == 0 && FileHash(source) == before);
            Check(File.ReadAllBytes(source + ":original-fixture").SequenceEqual(new byte[] { 9, 8, 7, 6 }));
            using var png = Images.Open(target, out var replacement);
            Check(old != replacement && png.GetPixel(7, 8).ToArgb() == Color.Black.ToArgb());
            CheckPng(File.ReadAllBytes(target));
            NoTemp(folder);
        });
        test("P21 / real edit handlers block every output route", () => EditOutput(folder));
        test("P12 / punctuation and quoted contextual values", () =>
        {
            foreach (var (label, type, value) in new[]
            {
                ("Password:", "Password", "audit;trail,marker"),
                ("API key:", "ApiKey", "synthetic:a=b/c-d_e;mark,end"),
                ("Login:", "Account", "\"fictional Profile path: label-like\"")
            })
            {
                var line = Lines([$"{label} {value} Profile path: notes"]).Single();
                int first = label.Split(' ').Length, count = value.Split(' ').Length;
                SpaceField(line, first + count, 45);
                VerifyCoverage(FindCandidate(line, type), line.Words[first..(first + count)],
                    line.Words[first + count].Area, folder, incomplete: !value.StartsWith('"'));
            }
        });
        test("P13 / 180-character token and safety bound", () =>
        {
            foreach (int length in new[] { 149, 150, 151, 180 })
            {
                var line = Lines(["Access token: " + new string('Z', length)]).Single();
                VerifyCoverage(FindCandidate(line, "AccessToken"), [line.Words[^1]], null, folder);
            }
            Check(Find("Access token: " + new string('Z', 4097)).Single(c => c.Label == "AccessToken").Incomplete);
            Check(Find("Password: \"unclosed value").Single(c => c.Label == "Password").Incomplete);
        });
        test("P09 / IPv6 separators, prefix bounds and complete output pixels", () =>
        {
            foreach (var (sample, type, expected) in new[]
            {
                ("2001:db8::5 / standby","IPv6","2001:db8::5"), ("2001:db8::5/standby","IPv6","2001:db8::5"),
                ("2001:db8::5/64","Cidr","2001:db8::5/64"), ("2001:db8::5 / 64","Cidr","2001:db8::5 / 64"),
                ("2001:db8::5/0","Cidr","2001:db8::5/0"), ("2001:db8::5/128","Cidr","2001:db8::5/128"),
                ("2001:db8::5/129","IPv6","2001:db8::5"), ("2001:DB8:0:0:aBcD:0:0:2","IPv6","2001:DB8:0:0:aBcD:0:0:2"),
                ("2001:dB8::AbCd","IPv6","2001:dB8::AbCd"), ("::ffff:192.0.2.39","IPv6","::ffff:192.0.2.39"),
                ("[::1]:443","IPv6","::1"), ("192.0.2.50 / 32","Cidr","192.0.2.50 / 32"),
                ("192.0.2.50/33","IPv4","192.0.2.50"), ("192.0.2.50 / waiting","IPv4","192.0.2.50")
            })
            {
                var line = Lines([sample]).Single();
                var words = Lines([expected]).Single().Words;
                if (sample.StartsWith('[')) words[0] = Shift(words[0], 10);
                VerifyCoverage(FindCandidate(line, type), words, null, folder);
                if (sample.Contains("/129") || sample.Contains("/33")) Check(!Find(sample).Any(c => c.Label == "Cidr"));
            }
            var settings = new Preferences { Disabled = [Category.IPv6] };
            Check(Detection.Find(Lines(["2001:db8::5/standby", "2001:db8::5 / 64"]), settings, default)
                .Candidates.Single().Label == "Cidr");
        });
        test("P16 / source OCR line retains separated fragments", () =>
        {
            var settings = new Preferences { Rules = [new("row", "Real IP detected", RuleAction.Line, MatchKind.Contains, false, true)] };
            var row = Lines(["Real IP detected 192.0.2.34 end"]).Single();
            row.Words[3] = Shift(row.Words[3], 74);
            row.Words[4] = Shift(row.Words[4], 118);
            var neighbor = Shift(Lines(["neighbor"]).Single().Words[0], 460);
            var hit = Detection.Find([row, new OcrLine(neighbor.Area, [neighbor])], settings, default).Candidates.Single(c => c.Label == "@row");
            Check(hit.Ambiguous);
            VerifyCoverage(hit, row.Words, neighbor.Area, folder);
            var close = Lines(["Real IP detected 192.0.2.34"]).Single();
            VerifyCoverage(FindCandidate(close, "@row", settings), close.Words, null, folder);
        });
        test("P29 / settings invalidate reviewed candidates and allow new OCR", () => SettingsGeneration(folder));
        test("P17 / adjacent multiword and Japanese labels stay visible", () =>
        {
            var settings = new Preferences { Rules = [
                new("login", "Login", RuleAction.Right, MatchKind.Exact, false, true),
                new("label", "Synthetic Custom Header", RuleAction.Right, MatchKind.Exact, false, true)] };
            foreach (string next in new[] { "Profile path", "Real IP detected", "Access token", "VPN Config",
                "Synthetic Custom Header", "グループ名", "ユーザー名" })
            {
                var row = Lines(["Login: fake " + next + ": notes"]).Single();
                SpaceField(row, 2, 45);
                VerifyCoverage(FindCandidate(row, "@login", settings), [row.Words[1]], row.Words[2].Area, folder, incomplete: true);
                var quoted = Lines(["Login: \"fake\" " + next + ": notes"]).Single();
                SpaceField(quoted, 2, 0);
                VerifyCoverage(FindCandidate(quoted, "@login", settings), [quoted.Words[1]], quoted.Words[2].Area, folder);
            }
            var similar = Lines(["Login: useful Profile path text"]).Single();
            VerifyCoverage(FindCandidate(similar, "@login", settings), similar.Words[1..], null, folder);
        });
        test("P19 / schema-1 invalid rule is isolated and can be corrected", () =>
        {
            string path = Path.Combine(folder, "rules");
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "settings.json"),
                """{"Schema":1,"Language":"en","Rules":[{"Name":"bad","Pattern":"[","Action":"Match","Match":"Regex","CaseSensitive":false,"Enabled":true},{"Name":"good","Pattern":"fixture","Action":"Match","Match":"Contains","CaseSensitive":false,"Enabled":true}]}""");
            var store = new PreferenceStore(path);
            var settings = store.Load();
            using var form = new MainForm(path);
            Check(form.Handle != IntPtr.Zero && Get<Preferences>(form, "settings").InvalidRules.Single().Pattern == "[");
            var input = Lines(["fixture sample@example.invalid"]);
            var find = Detection.Find(input, settings, default);
            Check(find.InvalidRules == 1 && find.Candidates.Any(c => c.Label == "Email") && find.Candidates.Any(c => c.Label == "@good"));
            store.Save(settings);
            Check(new PreferenceStore(path).Load().InvalidRules.Single().Pattern == "[");
            settings.Rules[0] = settings.Rules[0] with { Pattern = "sample" };
            store.Save(settings);
            var revised = new PreferenceStore(path).Load();
            Check(revised.InvalidRules.Count == 0 && FindCandidate(input[0], "@bad", revised).Areas.Length > 0);
        });
        test("Additional / locked overwrite keeps main stream and ADS", () =>
        {
            RequireNtfs(folder);
            string target = Path.Combine(folder, "locked.png");
            using var input = Fixture(new Size(32, 32), "");
            input.Save(target, ImageFormat.Png);
            File.WriteAllBytes(target + ":fixture", [1, 1, 3, 5]);
            string before = FileHash(target);
            using (var lease = File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
                Throws<IOException>(() => Images.Save(input, target, true, null, null), "Deny overwrite while destination is open");
            VerifyFailedOverwrite(target, before, folder);
        });
        test("Additional / protected DACL rejects overwrite and keeps ACL", () =>
        {
            RequireNtfs(folder);
            string target = Path.Combine(folder, "acl.png");
            using var input = Fixture(new Size(32, 32), "");
            input.Save(target, ImageFormat.Png);
            File.WriteAllBytes(target + ":fixture", [1, 1, 3, 5]);
            string before = FileHash(target);
            var acl = new FileInfo(target).GetAccessControl();
            if (acl.AreAccessRulesProtected)
                throw new SkippedException("A new fixture already has a protected DACL.", "Prepare DACL contrast",
                    expected: "New fixture with inherited DACL");
            acl.SetAccessRuleProtection(true, true);
            try { new FileInfo(target).SetAccessControl(acl); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                FixtureUnavailable("Apply protected DACL", error.HResult & 0xffff, error);
            }
            var persisted = new FileInfo(target).GetAccessControl();
            Verify(persisted.AreAccessRulesProtected, "Verify applied DACL", "Inheritance protection set", "Inheritance protection absent");
            var expected = persisted.GetSecurityDescriptorBinaryForm();
            Throws<IOException>(() => Images.Save(input, target, true, null, null), "Deny overwrite with differing DACL");
            VerifyFailedOverwrite(target, before, folder);
            Verify(new FileInfo(target).GetAccessControl().GetSecurityDescriptorBinaryForm().SequenceEqual(expected),
                "ACL after denied overwrite", "Protected descriptor unchanged", "Descriptor changed");
        });
        test("Additional / normalized source aliases preserve original and ADS", () =>
        {
            RequireNtfs(folder);
            using var image = Fixture(new Size(40, 36), "");
            string original = Path.Combine(folder, "same-source.png");
            image.Save(original, ImageFormat.Png);
            File.WriteAllBytes(original + ":fixture", [1, 2, 3]);
            string before = FileHash(original);
            using var opened = Images.Open(original, out var id);
            Throws<IOException>(() => Images.Save(image, original.ToUpperInvariant(), true, original, id));
            Throws<IOException>(() => Images.Save(image, Path.Combine(folder, "unused", "..", "same-source.png"), true, original, id));
            Check(FileHash(original) == before && File.ReadAllBytes(original + ":fixture").SequenceEqual(new byte[] { 1, 2, 3 }));
            NoTemp(folder);
        });
        test("Additional / hard-link alias and late target substitution", () =>
        {
            RequireNtfs(folder);
            using var image = Fixture(new Size(40, 36), "");
            string original = Path.Combine(folder, "alias-source.png"), alias = Path.Combine(folder, "alias-link.png");
            image.Save(original, ImageFormat.Png);
            File.WriteAllBytes(original + ":fixture", [1, 2, 3]);
            string before = FileHash(original);
            using var opened = Images.Open(original, out var id);
            if (!CreateHardLink(alias, original, IntPtr.Zero))
                FixtureUnavailable("Create hard-link fixture", Marshal.GetLastPInvokeError());
            Verify(ImageOutput.Existing(alias) == id, "Validate hard-link fixture", "Original file ID", "Different file ID");
            Throws<IOException>(() => Images.Save(image, alias, true, original, id));
            string target = Path.Combine(folder, "changed-target.png");
            image.Save(target, ImageFormat.Png);
            var approved = ImageOutput.Existing(target);
            Throws<IOException>(() => ImageOutput.WritePng(target, approved, original, id, stream =>
            {
                image.Save(stream, ImageFormat.Png);
                File.Move(target, target + ".old");
                if (!CreateHardLink(target, original, IntPtr.Zero))
                    throw new TestAssertion("Substitute target during encoding", "Hard link created", "Win32 creation failed",
                        phase: "fixture", win32: Marshal.GetLastPInvokeError());
            }));
            Check(FileHash(original) == before && FileHash(target) == before &&
                File.ReadAllBytes(original + ":fixture").SequenceEqual(new byte[] { 1, 2, 3 }));
            NoTemp(folder);
        });
        test("Additional / partial, failed, cancelled and unscanned output warnings", () =>
        {
            using var image = Fixture(new Size(96, 72), "");
            using var window = TestWindow(folder, image);
            Call(window, "Commit", new EditState([new Mask(new Rectangle(2, 2, 7, 7), Color.Black.ToArgb(), 4, MaskKind.Solid)], []));
            foreach (var (state, word) in new[] { ("NotRun","未実行"), ("Cancelled","中止"), ("Failed","失敗"),
                ("Range","選択範囲"), ("Partial","一部"), ("Stale","再解析") })
            {
                SetEnum(window, "analysisStatus", state);
                Check(Call(window, "ConfirmOutput", (Func<string, bool>)(text => { Check(text.Contains(word)); return false; })) is null);
            }
            Set(window, "candidates", new[] { new Candidate("Password", [new Rectangle(18, 3, 6, 6)], Incomplete: true) });
            SetEnum(window, "analysisStatus", "Partial");
            Call(window, "Review", true, true);
            Check(Get<EditHistory>(window, "history").Current.Reviewed.Length == 0);
        });
        test("Additional / NTFS junction cannot redirect an image output", () =>
        {
            RequireNtfs(folder);
            string real = Path.Combine(folder, "junction-target");
            string junction = Path.Combine(folder, "junction-path");
            Directory.CreateDirectory(real);
            Directory.CreateDirectory(junction);
            CreateJunction(junction, real);
            Verify(File.GetAttributes(junction).HasFlag(FileAttributes.ReparsePoint) &&
                string.Equals(new DirectoryInfo(junction).ResolveLinkTarget(false)?.FullName, real, StringComparison.OrdinalIgnoreCase),
                "Validate junction fixture", "Reparse point targeting the fixture directory", "Different or missing target");
            using var image = Fixture(new Size(32, 32), "");
            string original = Path.Combine(real, "original.png");
            image.Save(original, ImageFormat.Png);
            string hash = FileHash(original);
            using var opened = Images.Open(original, out var id);
            Throws<IOException>(() => Images.Save(image, Path.Combine(junction, "original.png"), true, original, id));
            Throws<IOException>(() => Images.Save(image, Path.Combine(junction, "new.png"), false, null, null));
            Check(FileHash(original) == hash && !File.Exists(Path.Combine(real, "new.png")));
            Directory.Delete(junction);
        });
        test("Additional / NTFS file symbolic link cannot redirect an overwrite", () =>
        {
            RequireNtfs(folder);
            string original = Path.Combine(folder, "symbolic-target.png");
            string link = Path.Combine(folder, "symbolic-file.png");
            using var image = Fixture(new Size(32, 32), "");
            image.Save(original, ImageFormat.Png);
            try { File.CreateSymbolicLink(link, original); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                FixtureUnavailable("Create symbolic-link fixture", exception.HResult & 0xffff, exception);
            }
            string hash = FileHash(original);
            using var opened = Images.Open(original, out var id);
            Verify(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint) &&
                string.Equals(new FileInfo(link).ResolveLinkTarget(false)?.FullName, original, StringComparison.OrdinalIgnoreCase),
                "Validate symbolic-link fixture", "Reparse point targeting the original", "Different or missing target");
            Throws<IOException>(() => Images.Save(image, link, true, original, id));
            Check(FileHash(original) == hash && File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
            File.Delete(link);
        });
        test("Additional / release metadata", () =>
        {
            var version = FileVersionInfo.GetVersionInfo(Environment.ProcessPath!);
            Check(version.ProductName == "Privacy Masker" && version.ProductVersion == "1.0.9" && version.FileVersion == "1.0.9.0");
            Check(typeof(MainForm).Assembly.GetName().Version == new Version(1, 0, 9, 0));
        });
    }

    private static void EditOutput(string folder)
    {
        using var image = Fixture(new Size(96, 72), "");
        using var form = TestWindow(folder, image);
        var canvas = Get<Canvas>(form, "canvas");
        var history = Get<EditHistory>(form, "history");
        var old = new Rectangle(14, 12, 8, 8);
        var moved = new Rectangle(44, 22, 8, 8);
        Call(form, "Commit", new EditState([new Mask(old, Color.Black.ToArgb(), 0, MaskKind.Solid)], []));
        var approval = Call(form, "ConfirmOutput", NoPrompt);
        Check(approval is not null);
        canvas.Mode = Tool.Select;
        var offset = Get<Viewport>(canvas, "view").Origin;
        var start = Point.Round(new PointF(offset.X + 18, offset.Y + 16));
        var end = new Point(start.X + 30, start.Y + 10);
        Mouse(canvas, "OnMouseDown", start);
        Mouse(canvas, "OnMouseMove", end);
        Check(canvas.IsEditing && Get<Rectangle>(canvas, "transient") == moved);
        int calls = 0;
        Exception? sinkError = null;
        string file = Path.Combine(folder, "p21.png");
        uint clipboard = ClipboardSequence();
        Func<Bitmap, Mask[], Task> sink = (picture, masks) =>
        {
            calls++;
            try
            {
                using var result = Images.Render(picture, masks);
                Images.Save(result, file, false, null, null);
                var bytes = Images.Png(result);
                Check(File.ReadAllBytes(file).SequenceEqual(bytes));
                using var buffer = new MemoryStream(bytes);
                using var output = Images.Decode(buffer);
                Check(output.GetPixel(44, 22).ToArgb() == Color.Black.ToArgb());
                Check(output.GetPixel(14, 12).ToArgb() == Color.White.ToArgb());
            }
            catch (Exception exception) { sinkError = exception; }
            return Task.CompletedTask;
        };
        Complete(Call(form, "Save"));
        Complete(Call(form, "Copy"));
        Check((bool)Call(form, "ProcessCmdKey", new Message(), Keys.Control | Keys.S)!);
        Check((bool)Call(form, "ProcessCmdKey", new Message(), Keys.Control | Keys.C)!);
        Complete(Call(form, "Output", approval, "P21", sink));
        Check(calls == 0 && !File.Exists(file) && ClipboardSequence() == clipboard);
        Mouse(canvas, "OnMouseUp", end);
        Check(!canvas.IsEditing && history.Current.Masks.Single().Area == moved);
        Complete(Call(form, "Output", approval, "P21 stale", sink));
        Check(calls == 0);
        var current = Call(form, "ConfirmOutput", NoPrompt);
        Check(current is not null);
        Complete(Call(form, "Output", current, "P21 committed", sink));
        if (sinkError is not null) throw sinkError;
        Check(calls == 1 && File.Exists(file));

        var corner = Point.Round(new PointF(offset.X + moved.Right, offset.Y + moved.Bottom));
        Mouse(canvas, "OnMouseDown", corner);
        Mouse(canvas, "OnMouseMove", new(corner.X + 6, corner.Y + 8));
        Check(canvas.IsEditing && Get<Rectangle>(canvas, "transient").Size == new Size(14, 16));
        Call(form, "OnDeactivate", EventArgs.Empty);
        Check(!canvas.IsEditing && history.Current.Masks.Single().Area == moved);
        Call(form, "Undo", false);
        Check(history.Current.Masks.Single().Area == old);
        Call(form, "Undo", true);
        Check(history.Current.Masks.Single().Area == moved);

        canvas.Mode = Tool.Solid;
        Mouse(canvas, "OnMouseDown", start);
        Mouse(canvas, "OnMouseMove", end);
        Check(canvas.IsEditing && Call(form, "ConfirmOutput", NoPrompt) is null);
        Check((bool)Call(form, "ProcessCmdKey", new Message(), Keys.Escape)!);
        Check(!canvas.IsEditing && history.Current.Masks.Length == 1);
        Mouse(canvas, "OnMouseDown", start);
        Mouse(canvas, "OnMouseMove", end);
        canvas.Capture = false;
        Call(canvas, "OnMouseCaptureChanged", EventArgs.Empty);
        Check(!canvas.IsEditing && history.Current.Masks.Length == 1);
    }

    private static void SettingsGeneration(string folder)
    {
        using var input = Fixture(new Size(690, 200), "Email: sample@example.invalid");
        using var form = TestWindow(folder, input);
        var history = Get<EditHistory>(form, "history");
        var mask = new Mask(new Rectangle(10, 15, 8, 8), Color.Black.ToArgb(), 4, MaskKind.Solid);
        Set(form, "candidates", new[] { new Candidate("Account", [mask.Area]) });
        Call(form, "Commit", new EditState([mask], [new CandidateReview(0, true)]));
        var first = Call(form, "ConfirmOutput", NoPrompt);
        Check(first is not null);
        Call(form, "ApplyDetectionSettings", OcrMode.Auto, new HashSet<Category>(), new List<Rule>());
        Check(Call(form, "ConfirmOutput", NoPrompt) is not null);
        Call(form, "ApplyDetectionSettings", OcrMode.Normal, new HashSet<Category>(), new List<Rule>());
        Check(Get<Candidate[]>(form, "candidates").Length == 0 && history.Current.Reviewed.Length == 0);
        Check(history.Current.Masks.SequenceEqual([mask]) && !(bool)Call(form, "IsCurrent", first)!);
        int warnings = 0;
        Check(Call(form, "ConfirmOutput", (Func<string, bool>)(message =>
        {
            Check(message.Contains("再解析", StringComparison.Ordinal));
            warnings++;
            return false;
        })) is null && warnings == 1);

        Complete(Call(form, "Detect"), pump: true);
        Check(Get<Candidate[]>(form, "candidates").Any(c => c.Label == "Email"));
        Call(form, "Review", true, true);
        Check(Call(form, "ConfirmOutput", NoPrompt) is not null);
        int accepted = history.Current.Masks.Length;
        Complete(Call(form, "Detect"), pump: true);
        Call(form, "Review", true, true);
        Check(history.Current.Masks.Length == accepted);

        var pending = Call(form, "Detect");
        Call(form, "ApplyDetectionSettings", OcrMode.Small, new HashSet<Category> { Category.Email }, new List<Rule>());
        Complete(pending, pump: true);
        Check(Get<Candidate[]>(form, "candidates").Length == 0 &&
            form.GetType().GetField("analysisStatus", Members)!.GetValue(form)!.ToString() == "Stale");
        Complete(Call(form, "Detect"), pump: true);
        Check(Get<Candidate[]>(form, "candidates").All(c => c.Label != "Email"));
    }

    private static MainForm TestWindow(string folder, Bitmap image)
    {
        var form = new MainForm(Path.Combine(folder, "isolated-ui"));
        _ = form.Handle;
        var canvas = Get<Canvas>(form, "canvas");
        canvas.Size = new Size(220, 180);
        _ = canvas.Handle;
        Set(form, "image", image);
        canvas.UseImage(image);
        canvas.Actual();
        SetEnum(form, "analysisStatus", "Full");
        Call(form, "UpdateControls");
        return form;
    }

    private static readonly Func<string, bool> NoPrompt = _ => throw new InvalidOperationException("Unexpected output prompt.");
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object? Call(object owner, string name, params object?[] args) =>
        (owner.GetType().GetMethod(name, Members) ?? throw new InvalidOperationException(name)).Invoke(owner, args);
    private static T Get<T>(object owner, string name) => (T)owner.GetType().GetField(name, Members)!.GetValue(owner)!;
    private static void Set(object owner, string name, object? value) => owner.GetType().GetField(name, Members)!.SetValue(owner, value);
    private static void SetEnum(object owner, string name, string value) =>
        Set(owner, name, Enum.Parse(owner.GetType().GetField(name, Members)!.FieldType, value));
    private static void Mouse(Canvas canvas, string method, Point point) =>
        Call(canvas, method, new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));

    private static void Complete(object? operation, bool pump = false)
    {
        var task = (Task)operation!;
        var timer = Stopwatch.StartNew();
        while (pump && !task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        Check(task.IsCompleted, "The operation did not finish within the test scope.");
        task.GetAwaiter().GetResult();
    }

    [DllImport("user32.dll", EntryPoint = "GetClipboardSequenceNumber")]
    private static extern uint ClipboardSequence();

    private static Candidate FindCandidate(OcrLine row, string type, Preferences? settings = null) =>
        Detection.Find([row], settings ?? new Preferences(), default).Candidates.Single(c => c.Label == type);

    private static void VerifyCoverage(Candidate hit, OcrWord[] words, Rectangle? adjacent, string folder,
        bool incomplete = false)
    {
        Check(hit.Incomplete == incomplete, "Unexpected extent review status.");
        if (incomplete && adjacent is { } tail)
            Check(hit.CanConfirmExtent && hit.PossibleTail!.Any(area => area.IntersectsWith(tail)));
        var glyphs = words.SelectMany(w => w.Glyphs).ToArray();
        Check(glyphs.All(g => hit.Areas.Any(a => a.Contains(g.Area))), "Candidate missed a glyph.");
        if (adjacent is { } neighbor) Check(hit.Areas.All(a => !a.IntersectsWith(neighbor)));
        var size = new Size(Math.Max(glyphs.Max(g => g.Area.Right), adjacent?.Right ?? 0) + 5, glyphs.Max(g => g.Area.Bottom) + 5);
        using var source = Fixture(size, "");
        using var output = Images.Render(source, hit.Areas.Select(a => hit.MaskFor(a, Color.Black.ToArgb(), 4)).ToArray());
        var path = Path.Combine(folder, $"coverage-{Guid.NewGuid():N}.png");
        Images.Save(output, path, false, null, null);
        using var decoded = Images.Open(path, out _);
        foreach (var glyph in glyphs)
            for (int y = glyph.Area.Top; y < glyph.Area.Bottom; y++)
                for (int x = glyph.Area.Left; x < glyph.Area.Right; x++)
                    Check(decoded.GetPixel(x, y).ToArgb() == Color.Black.ToArgb(), "A final PNG glyph pixel was visible.");
        if (adjacent is { } visible) Check(decoded.GetPixel(visible.Left, visible.Top + 2).ToArgb() == Color.White.ToArgb());
    }

    private static OcrWord Shift(OcrWord word, int x)
    {
        Rectangle Move(Rectangle b) => new(b.X + x, b.Y, b.Width, b.Height);
        return word with { Area = Move(word.Area), Glyphs = word.Glyphs.Select(g => g with { Area = Move(g.Area) }).ToArray() };
    }

    private static void SpaceField(OcrLine row, int first, int space)
    {
        int offset = row.Words[first - 1].Area.Right + space - row.Words[first].Area.Left;
        for (int i = first; i < row.Words.Length; i++) row.Words[i] = Shift(row.Words[i], offset);
    }

    private static void VerifyFailedOverwrite(string target, string before, string folder)
    {
        Verify(FileHash(target) == before, "Main stream after denied overwrite", "Original digest", "Digest changed");
        Verify(StreamNames(target).Contains(":fixture:$DATA") && File.ReadAllBytes(target + ":fixture").SequenceEqual(new byte[] { 1, 1, 3, 5 }),
            "ADS after denied overwrite", "Named stream and bytes unchanged", "Missing or different stream");
        Verify(!Directory.EnumerateFiles(folder, ".privacy-masker-*.tmp").Any(), "Temporary output cleanup", "No temporary file", "Temporary file still present");
    }

    private static void FixtureUnavailable(string step, int error, Exception? cause = null)
    {
        if (error is 1 or 5 or 19 or 50 or 65 or 1314)
            throw new SkippedException("Windows denied the fixture operation or the filesystem does not support it.",
                step, error, "Fixture operation succeeds", cause);
        throw new TestAssertion(step, "Fixture operation succeeds", "Unexpected Win32 fixture error",
            cause, phase: "fixture", win32: error);
    }

    private static void RequireNtfs(string path)
    {
        if (!string.Equals(new DriveInfo(Path.GetPathRoot(path)!).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            throw new SkippedException("The test requires NTFS.");
    }

    private static string FileHash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static void NoTemp(string folder) => Check(!Directory.EnumerateFiles(folder, ".privacy-masker-*.tmp").Any());

    private static string[] StreamNames(string path)
    {
        using var handle = FindFirstStream(path, 0, out var data, 0);
        Check(!handle.IsInvalid, $"Stream enumeration failed: {Marshal.GetLastPInvokeError()}");
        var list = new List<string>();
        do { if (data.Name != "::$DATA") list.Add(data.Name); }
        while (FindNextStream(handle, out data));
        Check(Marshal.GetLastPInvokeError() == 38);
        return list.ToArray();
    }

    private static void CreateJunction(string path, string target)
    {
        // Mount-point REPARSE_DATA_BUFFER for a local directory in the test fixture.
        var substitute = System.Text.Encoding.Unicode.GetBytes(@"\??\" + target);
        var display = System.Text.Encoding.Unicode.GetBytes(target);
        int displayOffset = substitute.Length + 2;
        var data = new byte[16 + displayOffset + display.Length + 2];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0xA0000003);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), checked((ushort)(data.Length - 8)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), checked((ushort)substitute.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), checked((ushort)displayOffset));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), checked((ushort)display.Length));
        substitute.CopyTo(data, 16);
        display.CopyTo(data, 16 + displayOffset);
        using var directory = OpenJunction(path, 0x40000000, 0, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (directory.IsInvalid) FixtureUnavailable("Open junction fixture directory", Marshal.GetLastPInvokeError());
        if (!SetJunction(directory, 0x000900A4, data, data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
            FixtureUnavailable("Create junction fixture", Marshal.GetLastPInvokeError());
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StreamData
    {
        public long Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string Name;
    }

    private sealed class StreamSearch() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => FindClose(handle);
    }

    [DllImport("kernel32.dll", EntryPoint = "FindFirstStreamW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern StreamSearch FindFirstStream(string path, int level, out StreamData data, uint flags);
    [DllImport("kernel32.dll", EntryPoint = "FindNextStreamW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool FindNextStream(StreamSearch search, out StreamData data);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FindClose(IntPtr handle);
    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string alias, string existing, IntPtr attributes);
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle OpenJunction(string path, uint access, int share, IntPtr security,
        int creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    private static extern bool SetJunction(SafeFileHandle file, uint command, byte[] input, int inputSize,
        IntPtr output, int outputSize, out uint returned, IntPtr overlapped);
}
