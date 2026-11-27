using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace PrivacyMasker;

internal static partial class SelfTest
{
    private static void Regression109(Action<string, Action> test, string folder, string report)
    {
        test("PM109 E01–E04 / exact source pixel, zoom, pan and image boundaries", () =>
        {
            using var image = ColorFixture();
            using var form = TestWindow(Path.Combine(folder, "109-coordinates"), image);
            var canvas = Get<Canvas>(form, "canvas");
            var view = Get<Viewport>(canvas, "view");
            foreach (Point corner in new Point[] { new(0, 0), new(63, 0), new(0, 47), new(63, 47) })
                Check(Sample(form, Project(view, corner)) == image.GetPixel(corner.X, corner.Y).ToArgb());
            var before = Get<Preferences>(form, "settings").Argb;
            Call(form, "ToggleEyedropper");
            var bounds = view.ScreenRect(new Rectangle(Point.Empty, image.Size));
            foreach (Point outside in new Point[] { new((int)Math.Ceiling(bounds.Left) - 1, (int)bounds.Top + 12),
                new((int)Math.Ceiling(bounds.Right), (int)bounds.Top + 12),
                new((int)bounds.Left + 12, (int)Math.Ceiling(bounds.Top) - 1),
                new((int)bounds.Left + 12, (int)Math.Ceiling(bounds.Bottom)) })
            {
                Mouse(canvas, "OnMouseDown", outside);
                Check(canvas.PickingColor && Get<Preferences>(form, "settings").Argb == before);
            }
            Key(form, Keys.Escape);

            canvas.Zoom(.5);
            view.Pan(12, -7);
            view.Pan(MathF.Ceiling(view.Origin.X) - view.Origin.X, MathF.Ceiling(view.Origin.Y) - view.Origin.Y);
            var source = new Point(20, 16);
            Check(Sample(form, Point.Add(Point.Round(view.Origin), new Size(10, 8))) == SourceColor(source.X, source.Y).ToArgb());
            canvas.Zoom(4);
            Call(form, "ToggleEyedropper");
            Pan(canvas, new Point(75, 65), new Point(94, 56));
            Check(canvas.PickingColor && view.Scale == 2);
            Mouse(canvas, "OnMouseDown", Project(view, source));
            Check(!canvas.PickingColor && Get<Preferences>(form, "settings").Argb == SourceColor(source.X, source.Y).ToArgb());
        });

        test("PM109 E05–E09 / overlays, previous tool, Escape, image replacement and blocked states", () =>
        {
            using var image = ColorFixture();
            using var form = TestWindow(Path.Combine(folder, "109-state"), image);
            var canvas = Get<Canvas>(form, "canvas");
            var history = Get<EditHistory>(form, "history");
            var view = Get<Viewport>(canvas, "view");
            var maskArea = new Rectangle(4, 4, 5, 5);
            var existing = new Mask(maskArea, Color.Magenta.ToArgb(), 0, MaskKind.Solid);
            var candidate = new Candidate("Email", [maskArea]);
            Set(form, "candidates", new Candidate[] { candidate });
            Call(form, "Commit", new EditState([existing], [new CandidateReview(0, false)]));
            Call(form, "SetTool", Tool.Select);
            var corner = Project(view, maskArea.Location);
            Mouse(canvas, "OnMouseDown", corner);
            Mouse(canvas, "OnMouseUp", corner);
            Check(canvas.Selected == 0);
            canvas.RefreshContent([existing], [candidate], [], [], 0, 0, false, null);
            var prior = history.Current;
            Check(Sample(form, corner) == SourceColor(4, 4).ToArgb());
            Check(ReferenceEquals(history.Current, prior) && canvas.Selected == 0 && !history.CanRedo && canvas.Mode == Tool.Select);
            Call(form, "ToggleEyedropper");
            Check(Key(form, Keys.Escape) && !canvas.PickingColor && canvas.Selected == 0 && ReferenceEquals(history.Current, prior));

            Call(form, "ToggleEyedropper");
            Call(form, "SetTool", Tool.Mosaic);
            Check(!canvas.PickingColor && canvas.Mode == Tool.Mosaic);
            foreach (string blocked in new[] { "busy", "preview", "templateOverlay", "image" })
            {
                Call(form, "ToggleEyedropper");
                Check(canvas.PickingColor);
                object? blockedValue = blocked switch { "templateOverlay" => new[] { existing }, "image" => null, _ => true };
                object? restoredValue = blocked switch { "templateOverlay" => null, "image" => image, _ => false };
                Set(form, blocked, blockedValue);
                Call(form, "UpdateControls");
                Call(form, "ToggleEyedropper");
                Check(!canvas.PickingColor, blocked);
                Set(form, blocked, restoredValue);
                Call(form, "UpdateControls");
            }
            Mouse(canvas, "OnMouseDown", corner);
            Call(form, "ToggleEyedropper");
            Check(canvas.IsEditing && !canvas.PickingColor);
            Key(form, Keys.Control | Keys.Add);
            Check(form.Font.SizeInPoints == 9);
            canvas.CancelGesture();
            Check(form.Font.SizeInPoints == 10 && ReferenceEquals(history.Current, prior));

            Set(form, "saved", prior.Masks);
            Call(form, "ToggleEyedropper");
            using var next = ColorFixture();
            Complete(Call(form, "ImportImage", new Func<Task<(Bitmap, string?, Images.FileIdentity?)>>(
                () => Task.FromResult((next, (string?)null, (Images.FileIdentity?)null)))), pump: true);
            Check(!canvas.PickingColor && canvas.Mode == Tool.Solid);
        });

        test("PM109 E10–E12, F07, F12 / sampled mask, opaque PNG, restart and pixel invariance", () =>
        {
            string directory = Path.Combine(folder, "109-output");
            using var image = ColorFixture();
            using var form = TestWindow(directory, image);
            var canvas = Get<Canvas>(form, "canvas");
            var view = Get<Viewport>(canvas, "view");
            var preferences = Get<Preferences>(form, "settings");
            preferences.Padding = 0;
            Call(form, "ApplyChosenColor", Color.Gold);
            Call(form, "ChangeGuiFontSize", 14);
            canvas.Zoom(2);
            Pan(canvas, new Point(78, 77), new Point(91, 70));
            var target = new Rectangle(24, 16, 8, 8);
            var expected = SourceColor(20, 16);
            Check(Sample(form, Project(view, new Point(20, 16))) == expected.ToArgb());
            Mouse(canvas, "OnMouseDown", Point.Round(view.ScreenRect(target).Location));
            Mouse(canvas, "OnMouseUp", Point.Round(new PointF(view.ScreenRect(target).Right, view.ScreenRect(target).Bottom)));
            var history = Get<EditHistory>(form, "history");
            var state = history.Current;
            Check(state.Masks.Single() == new Mask(target, expected.ToArgb(), 0, MaskKind.Solid));
            Check(Get<ToolStripStatusLabel>(form, "fillColor").Text == "RGB(22, 120, 211) / #1678D3");
            Check(form.Font.SizeInPoints == 14 && Get<ListView>(form, "candidateList").Font.SizeInPoints == 14 &&
                Get<StatusStrip>(form, "status").Font.SizeInPoints == 14);

            var candidate = new Candidate("Email", [target]);
            Set(form, "candidates", new Candidate[] { candidate });
            Call(form, "Commit", state with { Reviewed = [new CandidateReview(0, true)] });
            state = history.Current;
            double zoom = canvas.ZoomValue;
            PointF origin = view.Origin;
            using var at14 = Images.Render(image, state.Masks);
            Key(form, Keys.Control | Keys.D0);
            using var at9 = Images.Render(image, history.Current.Masks);
            Check(canvas.ZoomValue == zoom && view.Origin == origin && ReferenceEquals(history.Current, state) && history.CanUndo && !history.CanRedo);
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                {
                    int pixel = (target.Contains(x, y) ? expected : image.GetPixel(x, y)).ToArgb();
                    Check(at14.GetPixel(x,y).ToArgb() == pixel && at9.GetPixel(x,y).ToArgb() == pixel);
                }

            string pixelDir = Environment.GetEnvironmentVariable("PM_SELF_TEST_SAVE_SYNTHETIC_PIXELS") == "1"
                ? Path.ChangeExtension(report, ".pixels") : directory;
            Directory.CreateDirectory(pixelDir);
            Images.Save(at14, Path.Combine(pixelDir, "gui-14pt.png"), false, null, null);
            Images.Save(at9, Path.Combine(pixelDir, "gui-9pt.png"), false, null, null);
            image.Save(Path.Combine(pixelDir, "synthetic-original.png"), ImageFormat.Png);

            Call(form, "ChangeGuiFontSize", 14);
            Call(form, "SaveSettings");
            using var reopened = new MainForm(Path.Combine(directory, "isolated-ui"));
            Check(reopened.Font.SizeInPoints == 14 && Get<Preferences>(reopened, "settings").Argb == expected.ToArgb());
            Set(form, "preview", true);
            Call(form, "UpdateControls");
            var prompts = new List<string>();
            SetEnum(form, "analysisStatus", "Range");
            Check(Call(form, "ConfirmOutput", new Func<string, bool>(message => { prompts.Add(message); return false; })) is null && prompts.Count == 1);
        });

        test("PM109 E11 / alpha and normalized transparent source", () =>
        {
            using var transparent = new Bitmap(4, 4, PixelFormat.Format32bppArgb);
            transparent.SetPixel(1, 1, Color.FromArgb(0, 12, 75, 203));
            using var encoded = new MemoryStream();
            transparent.Save(encoded, ImageFormat.Png);
            encoded.Position = 0;
            using var image = Images.Decode(encoded);
            using var form = TestWindow(Path.Combine(folder, "109-alpha"), image);
            var view = Get<Viewport>(Get<Canvas>(form, "canvas"), "view");
            Check(Sample(form, Project(view, new Point(1, 1))) == Color.White.ToArgb());
        });

        test("PM109 F01–F06, F15 / keyboard routing, size bounds and modifier combinations", () =>
        {
            using var form = new MainForm(Path.Combine(folder, "109-keys"));
            Check(form.Font.SizeInPoints == 9);
            Check(Key(form, Keys.Control | Keys.Oemplus) && form.Font.SizeInPoints == 10);
            Check(Key(form, Keys.Control | Keys.Shift | Keys.Oemplus) && form.Font.SizeInPoints == 11);
            Check(Key(form, Keys.Control | Keys.OemMinus) && form.Font.SizeInPoints == 10);
            Check(Key(form, Keys.Control | Keys.Subtract) && form.Font.SizeInPoints == 9);
            for (int i = 0; i < 9; i++) Key(form, Keys.Control | Keys.Add);
            Check(form.Font.SizeInPoints == 14);
            Check(Key(form, Keys.Control | Keys.NumPad0) && form.Font.SizeInPoints == 9);
            Check(Key(form, Keys.Control | Keys.Add, repeat: true) && form.Font.SizeInPoints == 9);
            Check(Key(form, Keys.Control | Keys.Subtract) && form.Font.SizeInPoints == 9);
            foreach (Keys keys in new[] { Keys.Oemplus, Keys.Shift | Keys.Oemplus, Keys.Alt | Keys.Control | Keys.Oemplus, Keys.Control | Keys.Shift | Keys.D0 })
                Check(!Key(form, keys) && form.Font.SizeInPoints == 9);
            Check(GuiFont.Shortcut(Keys.Control | Keys.Shift | Keys.Oem1, 9, _ => '+') == 10);
            Check(GuiFont.Shortcut(Keys.Control | Keys.Shift | Keys.OemMinus, 9, _ => '=') == 10);
            Check(GuiFont.Shortcut(Keys.Control | Keys.Shift | Keys.Oem1, 9, _ => ':') is null);
            Check(GuiFont.Shortcut(Keys.Control | Keys.Shift | Keys.OemMinus, 9, _ => '_') is null);
        });

        test("PM109 F08–F09 / modal shortcuts, settings synchronization, Apply and Cancel", () =>
        {
            string directory = Path.Combine(folder, "109-dialogs");
            using var form = new MainForm(directory);
            form.Show();
            using var timer = new System.Windows.Forms.Timer { Interval = 25 };
            Exception? failure = null;
            bool apply = false;
            timer.Tick += (_, _) =>
            {
                if (Form.ActiveForm is not DialogFrame dialog) return;
                timer.Stop();
                try
                {
                    var combo = Get<FlowLayoutPanel>(dialog, "content").Controls.OfType<ComboBox>().Single(c => c.Items.Count == 6);
                    Check(combo.SelectedIndex == 0 && dialog.Font.SizeInPoints == 9);
                    Check(Key(dialog, Keys.Control | Keys.Add) && combo.SelectedIndex == 1);
                    combo.SelectedIndex = 5;
                    Check(dialog.Font.SizeInPoints == 14 && combo.Font.SizeInPoints == 14 && form.Font.SizeInPoints == 14);
                }
                catch (Exception ex) { failure = ex; }
                finally { dialog.DialogResult = apply && failure is null ? DialogResult.OK : DialogResult.Cancel; }
            };
            timer.Start();
            Call(form, "ShowPreferences");
            if (failure is not null) throw failure;
            Check(form.Font.SizeInPoints == 9);
            apply = true;
            timer.Start();
            Call(form, "ShowPreferences");
            if (failure is not null) throw failure;
            Check(form.Font.SizeInPoints == 14 && new PreferenceStore(directory).Load().GuiFontSize == 14);
            using var help = (DialogFrame)Call(form, "CreateDialog", "Synthetic", 400)!;
            Check(help.Font.SizeInPoints == 14);
            using var modalTimer = new System.Windows.Forms.Timer { Interval = 25 };
            modalTimer.Tick += (_, _) =>
            {
                if (Form.ActiveForm is not DialogFrame dialog) return;
                modalTimer.Stop();
                try
                {
                    var footer = dialog.Controls.Cast<Control>().Single(c => c.Dock == DockStyle.Bottom);
                    Check(dialog.Font.SizeInPoints == 14 && footer.Bounds.Bottom == dialog.ClientSize.Height);
                    Check(footer.Controls.OfType<Button>().All(b => b.Font.SizeInPoints == 14 && b.Bottom <= footer.Height));
                    if (Get<FlowLayoutPanel>(dialog, "content").Controls.OfType<TextBox>().FirstOrDefault() is { ReadOnly: false } input)
                    {
                        input.Text = "Synthetic edit";
                        input.Select(2, 3);
                        Check(Key(dialog, Keys.Control | Keys.Subtract) && input.Text == "Synthetic edit" && input.SelectionStart == 2);
                        Check(Key(dialog, Keys.Control | Keys.Add));
                    }
                }
                catch (Exception ex) { failure = ex; }
                finally { dialog.DialogResult = DialogResult.Cancel; }
            };
            void CheckModal(string command, params object?[] args)
            {
                modalTimer.Start();
                Call(form, command, args);
                if (failure is not null) throw failure;
            }
            CheckModal("ShowHelp");
            CheckModal("ShowLicenses", form);
            CheckModal("ChoosePadding");
            CheckModal("ShowTemplates");
            CheckModal("EditRule", form, null);
            CheckModal("EditTemplate", form, new Template("Example", new Size(64, 48),
                [new Mask(new Rectangle(2, 2, 9, 9), Color.Black.ToArgb(), 0, MaskKind.Solid)]));
        });

        test("PM109 F10–F11 / schema 1, malformed field and preservation of other settings", () =>
        {
            string directory = Path.Combine(folder, "109-settings");
            var store = new PreferenceStore(directory);
            var value = new Preferences
            {
                Argb = Color.CornflowerBlue.ToArgb(), Language = "en", Disabled = [Category.Email],
                Rules = [new Rule("Rule", "synthetic", RuleAction.Match, MatchKind.Contains, false, true)],
                Templates = [new Template("Template", new Size(20, 20), [new Mask(new Rectangle(1, 1, 3, 3), Color.Black.ToArgb(), 0, MaskKind.Solid)])]
            };
            store.Save(value);
            string path = Path.Combine(directory, "settings.json");
            var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            foreach (string malformed in new[] { "null", "8", "15", "10.5", "10.0", "\"12\"", "true", "[]", "{}" })
            {
                json["GuiFontSize"] = JsonNode.Parse(malformed);
                File.WriteAllText(path, json.ToJsonString());
                var loaded = new PreferenceStore(directory).Load();
                Check(loaded.GuiFontSize == 9 && loaded.Argb == value.Argb && loaded.Language == "en" &&
                    loaded.Disabled.SetEquals(value.Disabled) && loaded.Rules.SequenceEqual(value.Rules) && loaded.Templates.Single().Name == "Template", malformed);
            }
            json.Remove("GuiFontSize");
            File.WriteAllText(path, json.ToJsonString());
            Check(new PreferenceStore(directory).Load().GuiFontSize == 9);
            File.WriteAllText(path, "{broken}");
            using var form = new MainForm(directory);
            Check(form.Font.SizeInPoints == 9 && Get<bool>(form, "loadFailed") && File.ReadAllText(path) == "{broken}");
        });

        test("PM109 F13–F14 / live host layout, sizes and bounded GDI usage", () =>
        {
            using var form = new MainForm(Path.Combine(folder, "109-layout"));
            form.Show();
            var toolbar = Get<ToolStrip>(form, "bottom");
            Size normalSize = form.Size;
            foreach (string language in new[] { "en", "ja" })
            foreach (int points in new[] { 9, 14 })
            foreach (Size size in new[] { form.MinimumSize, normalSize })
            {
                Get<Preferences>(form, "settings").Language = language;
                Call(form, "Translate");
                Call(form, "ChangeGuiFontSize", points);
                form.Size = size;
                Application.DoEvents();
                Check(toolbar.Height >= toolbar.Font.Height && Get<StatusStrip>(form, "status").Height >= form.Font.Height);
                Check(toolbar.Items.Cast<ToolStripItem>().Where(item => item.Placement == ToolStripItemPlacement.Main)
                    .All(item => item.Bounds.Right <= toolbar.Width && item.Bounds.Bottom <= toolbar.Height));
                Check(Get<Canvas>(form, "canvas").Height > 100 && Get<ListView>(form, "candidateList").Height > 45);
            }
            using var process = Process.GetCurrentProcess();
            uint gdiBefore = GetGuiResources(process.Handle, 0);
            for (int cycle = 0; cycle < 24; cycle++)
                for (int points = 9; points <= 14; points++) Call(form, "ChangeGuiFontSize", points);
            Check(Get<Dictionary<int, Font>>(form, "guiFonts").Count == 6 && GetGuiResources(process.Handle, 0) <= gdiBefore + 24);
            if (Environment.GetEnvironmentVariable("PM_SELF_TEST_SAVE_SYNTHETIC_PIXELS") == "1")
            {
                string evidence = Path.ChangeExtension(report, ".pixels");
                Directory.CreateDirectory(evidence);
                var workingArea = Screen.FromControl(form).WorkingArea;
                File.WriteAllText(Path.Combine(evidence, "layout-host.txt"), $"DPI={form.DeviceDpi}\nWorkingArea={workingArea.Width}x{workingArea.Height}\nMinimumWindow={form.MinimumSize.Width}x{form.MinimumSize.Height}\nNormalWindow={normalSize.Width}x{normalSize.Height}\n");
                using var blocks = new Bitmap(256, 144, PixelFormat.Format24bppRgb);
                using (var graphics = Graphics.FromImage(blocks))
                using (var blue = new SolidBrush(SourceColor(0, 0)))
                {
                    graphics.Clear(Color.White);
                    graphics.FillRectangle(blue, 0, 0, 128, 72);
                    graphics.FillRectangle(Brushes.OrangeRed, 128, 0, 128, 72);
                    graphics.FillRectangle(Brushes.DarkGray, 0, 72, 128, 72);
                    graphics.DrawString("Demo", form.Font, Brushes.Black, 158, 92);
                }
                var canvas = Get<Canvas>(form, "canvas");
                Set(form, "image", blocks);
                canvas.UseImage(blocks);
                Call(form, "UpdateControls");
                Sample(form, Project(Get<Viewport>(canvas, "view"), new Point(32, 25)));
                Call(form, "ToggleEyedropper");
                Application.DoEvents();
                using var capture = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(capture, new Rectangle(Point.Empty, capture.Size));
                capture.Save(Path.Combine(evidence, "gui-capture.png"), ImageFormat.Png);
                Set(form, "image", null);
            }
        });

        test("PM109 F13 / scaled window geometry at 125%, 150% and 200%", () =>
        {
            // Exercise WinForms layout scaling. Physical monitor DPI transitions are a separate check.
            foreach (float ratio in new[] { 1.25f, 1.5f, 2f })
            {
                using var form = new MainForm(Path.Combine(folder, "109-scale"));
                form.Show();
                form.Scale(new SizeF(ratio, ratio));
                form.Size = new Size((int)(755 * ratio), (int)(500 * ratio));
                foreach (int points in new[] { 9, 14 })
                {
                    Call(form, "ChangeGuiFontSize", points);
                    Application.DoEvents();
                    var main = Get<ToolStrip>(form, "top");
                    var secondary = Get<ToolStrip>(form, "bottom");
                    var list = Get<ListView>(form, "candidateList");
                    var footer = Get<StatusStrip>(form, "status");
                    Check(main.Height >= form.Font.Height && secondary.Height >= form.Font.Height && footer.Height >= form.Font.Height);
                    Check(list.Height > list.Font.Height * 2 && Get<Canvas>(form, "canvas").Height > 100);
                    Check(main.Items.OfType<ToolStripButton>().Count(i => i.Placement == ToolStripItemPlacement.Main) >= 4);
                }
            }
        });
    }

    private static Bitmap ColorFixture()
    {
        var image = new Bitmap(64, 48, PixelFormat.Format24bppRgb);
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++) image.SetPixel(x, y, SourceColor(x, y));
        return image;
    }

    private static Color SourceColor(int x, int y) => (x % 2 + (y % 2) * 2) switch
    {
        0 => Color.FromArgb(22, 120, 211), 1 => Color.White, 2 => Color.Black, _ => Color.FromArgb(213, 55, 8)
    };

    private static int Sample(MainForm form, Point point)
    {
        var canvas = Get<Canvas>(form, "canvas");
        Call(form, "ToggleEyedropper");
        Check(canvas.PickingColor);
        Mouse(canvas, "OnMouseDown", point);
        Check(!canvas.PickingColor);
        return Get<Preferences>(form, "settings").Argb;
    }

    private static Point Project(Viewport view, Point pixel) => new(
        (int)Math.Floor(view.Origin.X + (pixel.X + .5) * view.Scale), (int)Math.Floor(view.Origin.Y + (pixel.Y + .5) * view.Scale));

    private static bool Key(Form form, Keys keys, bool repeat = false)
    {
        var message = Message.Create(form.Handle, 0x100, IntPtr.Zero, repeat ? new IntPtr(1 << 30) : IntPtr.Zero);
        return (bool)Call(form, "ProcessCmdKey", message, keys)!;
    }

    private static void Pan(Canvas canvas, Point from, Point to)
    {
        Call(canvas, "OnMouseDown", new MouseEventArgs(MouseButtons.Right, 1, from.X, from.Y, 0));
        Call(canvas, "OnMouseUp", new MouseEventArgs(MouseButtons.Right, 1, to.X, to.Y, 0));
    }

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr process, uint flags);
}
