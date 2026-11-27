using System.Diagnostics;
using System.Reflection;

namespace PrivacyMasker;

internal sealed partial class MainForm : Form
{
    private const string ProductTitle = "Privacy Masker 1.0.9";
    private readonly PreferenceStore settingsStore;
    private readonly Preferences settings;
    private readonly EditHistory history = new();
    private readonly OcrEngine engine = new();
    private readonly Canvas canvas = new() { Dock = DockStyle.Fill };
    private readonly ListView candidateList = new() { View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false, Dock = DockStyle.Fill };
    private readonly SplitContainer split = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2, BorderStyle = BorderStyle.None };
    private readonly TableLayoutPanel baseLayout = new() { ColumnCount = 1, RowCount = 4, Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly ToolStrip top = new() { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Fill, CanOverflow = true };
    private readonly ToolStrip bottom = new() { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Fill, CanOverflow = true };
    private readonly StatusStrip status = new() { Dock = DockStyle.Fill, SizingGrip = false, ShowItemToolTips = true };
    private readonly ToolStripStatusLabel notice = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel dimensions = new();
    private readonly ToolStripStatusLabel fillColor = new();
    private readonly FlowLayoutPanel candidateButtons = new() { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
    private readonly Label candidateHeading = new() { AutoSize = true, Padding = new Padding(8, 9, 4, 5) };
    private readonly Dictionary<string, ToolStripItem> toolbar = [];
    private readonly Dictionary<string, Button> side = [];
    private readonly Color ink = Color.FromArgb(22, 50, 64);
    private readonly Color paper = Color.FromArgb(244, 249, 251);
    private static readonly Color Accent = Color.FromArgb(15, 95, 102);
    private Bitmap? image;
    private string? original;
    private Images.FileIdentity? originalId;
    private Mask[] saved = [];
    private Mask[]? templateOverlay;
    private Candidate[] candidates = [];
    private Rectangle? region;
    private enum AnalysisStatus { NotRun, Running, Full, Range, Stale, Failed, Cancelled, Partial }
    private AnalysisStatus analysisStatus;
    private bool analysisHadErrors;
    private long imageGeneration, settingsGeneration, scanGeneration;
    private readonly record struct ScanRequest(long Image, long Settings, long Run, Rectangle? Region, OcrMode Mode);
    private ScanRequest CurrentScan => new(imageGeneration, settingsGeneration, scanGeneration, region, ocrMode);
    private OcrMode ocrMode;
    private CancellationTokenSource? cancellation;
    private bool busy, preview, rebuilding, loadFailed;
    private string? imageName;
    private bool Ja => settings.Language == "ja";
    private EditState State => history.Current;
    private string L(string ja, string en) => Ja ? ja : en;

    public MainForm(string? settingsDirectory = null)
    {
        settingsStore = new PreferenceStore(settingsDirectory ?? Path.Combine(AppContext.BaseDirectory, "data"));
        try { settings = settingsStore.Load(); }
        catch { settings = new Preferences(); loadFailed = true; }
        ocrMode = settings.Ocr;
        Text = ProductTitle;
        guiFontSize = settings.GuiFontSize;
        Font = GetGuiFont(guiFontSize);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(1180, 730);
        MinimumSize = new Size(755, 500);
        ForeColor = ink;
        BackColor = paper;
        AllowDrop = true;
        using (var icon = typeof(MainForm).Assembly.GetManifestResourceStream("PrivacyMasker.ico")!)
            Icon = new Icon(icon);
        if (settings.Window.Width >= 755 && settings.Window.Height >= 500 &&
            Screen.AllScreens.Any(x => Rectangle.Intersect(x.WorkingArea, settings.Window) is { Width: >= 200, Height: >= 150 }))
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = settings.Window;
        }

        BuildUi();
        canvas.Drawn += (r, tool) =>
        {
            if (tool == Tool.OcrRange)
            {
                region = r;
                SetTool(Tool.Solid);
                _ = Detect();
            }
            else AddMasks([NewMask(r, tool == Tool.Mosaic ? MaskKind.Mosaic : MaskKind.Solid)]);
        };
        canvas.Changed += (i, r) =>
        {
            ChangeMask(i, mask => mask.WithArea(r));
        };
        canvas.SelectionChanged += UpdateControls;
        canvas.EditingChanged += () =>
        {
            UpdateControls();
            if (!canvas.HasGesture && pendingGuiFontSize is int points)
            {
                pendingGuiFontSize = null;
                ChangeGuiFontSize(points);
            }
        };
        canvas.ColorPicked += PickFillColor;
        Deactivate += (_, _) => canvas.CancelGesture();
        canvas.ViewChanged += UpdateDimensions;
        candidateList.SelectedIndexChanged += (_, _) =>
        {
            if (rebuilding) return;
            if (candidateList.SelectedIndices.Count == 1) canvas.FocusCandidate(candidates[candidateList.SelectedIndices[0]]);
            UpdateControls();
        };
        candidateList.DoubleClick += (_, _) => Review(true, false);
        DragEnter += (_, e) =>
        {
            if (!busy && templateOverlay is null && e.Data?.GetDataPresent(DataFormats.FileDrop, false) == true) e.Effect = DragDropEffects.Copy;
        };
        DragDrop += async (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop, false) is string[] { Length: 1 } paths)
                await LoadPath(paths[0]);
            else SetStatus(L("画像を1枚ずつドロップしてください。", "Drop one image at a time."));
        };
        Shown += (_, _) =>
        {
            FitWindowToScreen();
            int right = LogicalToDeviceUnits(285);
            int leftMin = LogicalToDeviceUnits(250);
            int rightMin = LogicalToDeviceUnits(220);
            if (split.Width >= leftMin + rightMin + split.SplitterWidth)
            {
                split.SplitterDistance = Math.Clamp(split.Width - right, leftMin, split.Width - rightMin - split.SplitterWidth);
                split.Panel1MinSize = leftMin;
                split.Panel2MinSize = rightMin;
            }
            ResizeCandidateColumns();
            if (loadFailed) Warn(L("設定を読み込めませんでした。既定値を使用し、設定ファイルを保護します。",
                "Settings could not be loaded. Defaults are in use and the settings file is protected."));
            else if (settings.InvalidRules.Count != 0)
                SetStatus(L("無効な正規表現を持つルールを隔離しました。設定・ルールで確認できます。",
                    "Rules with invalid regular expressions were isolated. Review them in Settings & rules."));
        };
        FormClosing += (_, e) =>
        {
            CancelEyedropper();
            if (busy) { cancellation?.Cancel(); e.Cancel = true; return; }
            if (!ConfirmDiscard()) { e.Cancel = true; return; }
            settings.Window = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (!loadFailed) SaveSettings();
        };
        FormClosed += (_, _) => { image?.Dispose(); engine.Dispose(); };
        SetTool(Tool.Solid);
        Translate();
        ApplyGuiFont();
    }

    private void BuildUi()
    {
        SuspendLayout();
        baseLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        baseLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        baseLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        baseLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        baseLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var strip in new[] { top, bottom })
        {
            strip.Padding = new Padding(6, 4, 6, 4);
            strip.BackColor = paper;
            strip.Font = Font;
            strip.RenderMode = ToolStripRenderMode.Professional;
        }
        Add(top, "open", async () => await OpenDialog());
        Add(top, "paste", async () => await Paste());
        top.Items.Add(new ToolStripSeparator());
        Add(top, "detect", async () => { region = null; await Detect(); });
        Add(top, "range", () => SetTool(Tool.OcrRange));
        Add(top, "cancel", () => cancellation?.Cancel());
        top.Items.Add(new ToolStripSeparator());
        Add(top, "save", async () => await Save());
        Add(top, "copy", async () => await Copy());
        top.Items.Add(new ToolStripSeparator());
        Add(top, "settings", ShowPreferences);
        Add(top, "templates", ShowTemplates);
        Add(top, "help", ShowHelp);
        Add(top, "applyTemplate", () => FinishTemplate(true));
        Add(top, "cancelTemplate", () => FinishTemplate(false));
        Add(bottom, "solid", () => SetTool(Tool.Solid));
        Add(bottom, "mosaic", () =>
        {
            SetTool(Tool.Mosaic);
            SetStatus(L("モザイクは補助加工です。機密情報には不透明な塗りつぶしを使ってください。",
                "Mosaic is an enhancement. Use a solid mask for sensitive content."));
        });
        Add(bottom, "select", () => SetTool(Tool.Select));
        Add(bottom, "color", ChooseColor);
        toolbar["color"].DisplayStyle = ToolStripItemDisplayStyle.ImageAndText;
        Add(bottom, "eyedropper", ToggleEyedropper);
        Add(bottom, "padding", ChoosePadding);
        Add(bottom, "delete", DeleteSelected);
        Add(bottom, "clear", Clear);
        bottom.Items.Add(new ToolStripSeparator());
        Add(bottom, "undo", () => Undo(false));
        Add(bottom, "redo", () => Undo(true));
        bottom.Items.Add(new ToolStripSeparator());
        Add(bottom, "zoomOut", () => canvas.Zoom(1 / 1.2));
        Add(bottom, "zoomIn", () => canvas.Zoom(1.2));
        Add(bottom, "pan", () => SetTool(Tool.Pan));
        Add(bottom, "fit", canvas.Fit);
        Add(bottom, "actual", canvas.Actual);
        Add(bottom, "preview", () => { preview = !preview; canvas.ClearSelection(); UpdateControls(); });

        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, BackColor = paper };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        candidateList.Columns.Add("", 135);
        candidateList.Columns.Add("", 100);
        candidateList.BorderStyle = BorderStyle.FixedSingle;
        panel.Controls.Add(candidateHeading, 0, 0);
        panel.SizeChanged += (_, _) => candidateHeading.MaximumSize = new Size(Math.Max(1, panel.ClientSize.Width - candidateHeading.Margin.Horizontal), 0);
        panel.Controls.Add(candidateList, 0, 1);
        panel.Controls.Add(candidateButtons, 0, 2);
        candidateButtons.Padding = new Padding(4);
        Side("accept", () => Review(true, false));
        Side("exclude", () => Review(false, false));
        Side("acceptAll", () => Review(true, true));
        Side("confirmExtent", ConfirmSelectedExtent);
        split.Panel1.Controls.Add(canvas);
        split.Panel2.Controls.Add(panel);
        status.Items.AddRange([notice, dimensions, fillColor]);
        status.BackColor = paper;
        status.ForeColor = ink;
        baseLayout.Controls.Add(top, 0, 0);
        baseLayout.Controls.Add(bottom, 0, 1);
        baseLayout.Controls.Add(split, 0, 2);
        baseLayout.Controls.Add(status, 0, 3);
        Controls.Add(baseLayout);
        ResumeLayout();
    }

    private void Add(ToolStrip strip, string key, Action action)
    {
        var item = new ToolStripButton { DisplayStyle = ToolStripItemDisplayStyle.Text, Padding = new Padding(3, 2, 3, 2), ForeColor = ink };
        item.Click += (_, _) => action();
        strip.Items.Add(item);
        toolbar.Add(key, item);
    }

    private void Side(string key, Action action)
    {
        var item = new Button { AutoSize = true, UseVisualStyleBackColor = true };
        item.Click += (_, _) => action();
        candidateButtons.Controls.Add(item);
        side.Add(key, item);
    }

    private void Translate()
    {
        var names = new (string Key, string Ja, string En)[]
        {
            ("open","画像を開く","Open image"), ("paste","貼り付け","Paste"), ("detect","自動検出","Detect"),
            ("range","範囲OCR","OCR region"), ("cancel","中止","Cancel"), ("save","PNG保存","Save PNG"),
            ("copy","画像をコピー","Copy image"), ("settings","設定・ルール","Settings & rules"),
            ("templates","テンプレート","Templates"), ("help","ヘルプ","Help"), ("applyTemplate","配置を適用","Apply placement"), ("cancelTemplate","配置を中止","Cancel placement"), ("solid","塗りつぶし","Solid mask"),
            ("mosaic","モザイク","Mosaic"), ("select","選択・編集","Select & edit"), ("color","色","Color"),
            ("eyedropper","スポイト","Eyedropper"),
            ("padding","余白","Padding"), ("delete","削除","Delete"), ("clear","全解除","Clear all"),
            ("undo","元に戻す","Undo"), ("redo","やり直す","Redo"), ("zoomIn","＋","+"), ("zoomOut","−","−"),
            ("pan","移動","Pan"), ("fit","フィット","Fit"), ("actual","100%","100%"), ("preview","結果プレビュー","Result preview")
        };
        foreach (var item in names) toolbar[item.Key].Text = L(item.Ja, item.En);
        side["accept"].Text = L("採用", "Accept");
        side["exclude"].Text = L("除外", "Exclude");
        side["acceptAll"].Text = L("一括採用", "Accept all");
        side["confirmExtent"].Text = L("範囲を確認", "Confirm extent");
        candidateList.Columns[0].Text = L("カテゴリー", "Category");
        candidateList.Columns[1].Text = L("確認", "Review");
        canvas.EmptyText = L("画像をここへドロップ\nまたは Ctrl+O で開く、Ctrl+V で貼り付け",
            "Drop an image here\nor use Ctrl+O to open, Ctrl+V to paste");
        SetStatus(L("画像とOCR結果は端末内で処理されます。", "Images and OCR results are processed locally."));
        RefreshList();
    }

    private void RefreshList()
    {
        rebuilding = true;
        candidateList.BeginUpdate();
        int[] selection = candidateList.SelectedIndices.Cast<int>().ToArray();
        try
        {
            candidateList.Items.Clear();
            var reviewed = State.Reviewed.ToDictionary(r => r.Index);
            for (int i = 0; i < candidates.Length; i++)
            {
                var c = candidates[i];
                string label = c.Label.StartsWith('@') ? c.Label[1..] :
                    Enum.TryParse<Category>(c.Label, out var cat) ? CategoryName(cat) : c.Label;
                var item = new ListViewItem(label);
                bool confirmed = reviewed.TryGetValue(i, out var decision);
                bool extentConfirmed = decision is { ExtentConfirmed: true } && ExtentCovered(i, State.Masks, decision.ConfirmedPadding);
                item.SubItems.Add(c.Incomplete ? extentConfirmed ? L("範囲確認済み", "Extent checked") :
                    L("不完全・要確認", "Incomplete / check") :
                    confirmed ? decision!.Accepted ? L("採用済み", "Accepted") : L("除外済み", "Excluded") :
                    c.NeedsPositionCheck(settings.Padding) ? L("位置要確認", "Check position") : L("未確認", "Pending"));
                if (c.Incomplete && !extentConfirmed) item.ForeColor = Color.DarkMagenta;
                else if (confirmed) item.ForeColor = SystemColors.GrayText;
                candidateList.Items.Add(item);
            }
            foreach (int i in selection.Where(i => i < candidates.Length)) candidateList.Items[i].Selected = true;
        }
        finally
        {
            candidateList.EndUpdate();
            rebuilding = false;
        }
        ResizeCandidateColumns();
        UpdateControls();
    }

    internal string CategoryName(Category c) => c switch
    {
        Category.IPv4 => "IPv4",
        Category.IPv6 => "IPv6",
        Category.Cidr => "CIDR",
        Category.Mac => L("MACアドレス", "MAC address"),
        Category.Email => L("メールアドレス", "Email"),
        Category.Url => "URL",
        Category.Phone => L("電話番号", "Phone"),
        Category.Card => L("カード番号候補", "Card candidate"),
        Category.ProfilePath => L("ユーザープロファイル", "User profile"),
        Category.FilePath => L("ファイルパス", "File path"),
        Category.Unc => L("UNCパス", "UNC path"),
        Category.ApiKey => L("APIキー候補", "API key candidate"),
        Category.AccessToken => L("トークン候補", "Token candidate"),
        Category.Jwt => "JWT",
        Category.Password => L("パスワード値", "Password value"),
        _ => L("アカウント識別", "Account identifier")
    };

    private void UpdateControls()
    {
        bool on = image is not null && !busy;
        bool placing = templateOverlay is not null;
        bool edit = on && !preview && !placing && !canvas.IsEditing;
        if (!edit) CancelEyedropper();
        toolbar["applyTemplate"].Visible = toolbar["cancelTemplate"].Visible = placing;
        foreach (var key in new[] { "detect", "fit", "actual", "preview", "zoomIn", "zoomOut", "pan" })
            toolbar[key].Enabled = on;
        toolbar["save"].Enabled = toolbar["copy"].Enabled = CanOutput;
        if (canvas.IsEditing)
            foreach (var key in new[] { "detect", "fit", "actual", "preview", "zoomIn", "zoomOut", "pan" })
                toolbar[key].Enabled = false;
        foreach (var key in new[] { "range", "solid", "mosaic", "select" }) toolbar[key].Enabled = edit;
        toolbar["eyedropper"].Enabled = edit && !canvas.HasGesture;
        foreach (var key in new[] { "open", "paste", "color", "padding", "settings", "templates" }) toolbar[key].Enabled = !busy && !canvas.IsEditing;
        toolbar["cancel"].Enabled = cancellation is not null;
        if (placing)
            foreach (var key in new[] { "open", "paste", "detect", "settings", "templates", "save", "copy", "preview" })
                toolbar[key].Enabled = false;
        toolbar["delete"].Enabled = edit && canvas.Selected >= 0;
        toolbar["clear"].Enabled = edit && State.Masks.Length > 0;
        toolbar["undo"].Enabled = edit && history.CanUndo;
        toolbar["redo"].Enabled = edit && history.CanRedo;
        ((ToolStripButton)toolbar["preview"]).Checked = preview;
        UpdateFillColor();
        toolbar["padding"].ToolTipText = $"{settings.Padding} px";
        var checkedItems = State.Reviewed.Select(r => r.Index).ToHashSet();
        var confirmedExtents = State.Reviewed.Where(r => r.ExtentConfirmed && ExtentCovered(r.Index, State.Masks, r.ConfirmedPadding))
            .Select(r => r.Index).ToHashSet();
        int pending = candidates.Where((candidate, i) => candidate.Incomplete
            ? !confirmedExtents.Contains(i) : !checkedItems.Contains(i)).Count();
        bool reviewable = candidateList.SelectedIndices.Cast<int>().Any(i => !checkedItems.Contains(i));
        side["accept"].Enabled = side["exclude"].Enabled = edit && reviewable;
        side["acceptAll"].Enabled = edit && candidates.Where((candidate, index) => !checkedItems.Contains(index))
            .Any(candidate => !candidate.Incomplete);
        candidateHeading.Text = L($"検出候補   未確認 {pending} / {candidates.Length}", $"Candidates   {pending} / {candidates.Length} pending")
            + Environment.NewLine + AnalysisDescription();
        canvas.Editable = edit;
        int selected = candidateList.SelectedIndices.Count == 1 ? candidateList.SelectedIndices[0] : -1;
        side["confirmExtent"].Enabled = edit && selected >= 0 && !confirmedExtents.Contains(selected) &&
            ExtentCovered(selected, State.Masks);
        canvas.RefreshContent(State.Masks, candidates, checkedItems, confirmedExtents, settings.Padding, selected, preview, templateOverlay);
        UpdateDimensions();
    }

    private void UpdateDimensions()
    {
        dimensions.Text = image is null ? "" : $"{image.Width} × {image.Height}  ·  {canvas.ZoomValue:P0}  ·  {State.Masks.Length} " +
            L("矩形", "masks");
        Text = imageName is null ? ProductTitle : $"{ProductTitle}  ·  {imageName}";
    }

    private void SetTool(Tool tool)
    {
        CancelEyedropper();
        canvas.Mode = tool;
        foreach (var (name, value) in new[] { ("solid", Tool.Solid), ("mosaic", Tool.Mosaic), ("select", Tool.Select),
            ("range", Tool.OcrRange), ("pan", Tool.Pan) })
        {
            var item = (ToolStripButton)toolbar[name];
            item.Checked = tool == value;
            item.ForeColor = item.Checked ? Accent : ink;
        }
        if (tool != Tool.Select) canvas.ClearSelection();
        if (tool == Tool.OcrRange) SetStatus(L("OCR対象の範囲をドラッグで指定してください。",
            "Drag over the image to choose an OCR region."));
    }

    private void SetStatus(string message)
    {
        statusMessage = message;
        UpdateNotice();
    }
    private void Warn(string message) => MessageBox.Show(this, message, "Privacy Masker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    private bool Confirm(string message) => MessageBox.Show(this, message, "Privacy Masker",
        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private bool ConfirmDiscard() => State.Masks.SequenceEqual(saved) ||
        Confirm(L("保存していない加工結果を破棄しますか？", "Discard unsaved changes?"));

    private void SaveSettings()
    {
        try { settingsStore.Save(settings); }
        catch { Warn(L("設定を書き込めませんでした。書き込み権限、設定ファイルの状態、別ウィンドウでの変更を確認してください。",
            "Settings could not be written. Check write access, the settings file and changes from another window.")); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (HandleGuiFontShortcut(msg, keyData)) return true;
        if (keyData == Keys.Escape)
        {
            if (canvas.PickingColor) { CancelEyedropper(); return true; }
            cancellation?.Cancel();
            if (templateOverlay is not null) FinishTemplate(false);
            canvas.ClearSelection();
            candidateList.SelectedItems.Clear();
            if (canvas.Mode == Tool.OcrRange) SetTool(Tool.Solid);
            return true;
        }
        if (busy || templateOverlay is not null) return base.ProcessCmdKey(ref msg, keyData);
        if (canvas.IsEditing) return (keyData is (Keys.Control | Keys.O) or (Keys.Control | Keys.V) or
            (Keys.Control | Keys.C) or (Keys.Control | Keys.S) or (Keys.Control | Keys.Z) or
            (Keys.Control | Keys.Y) or Keys.Delete) || base.ProcessCmdKey(ref msg, keyData);
        switch (keyData)
        {
            case Keys.Control | Keys.O: _ = OpenDialog(); return true;
            case Keys.Control | Keys.V: _ = Paste(); return true;
            case Keys.Control | Keys.C: _ = Copy(); return true;
            case Keys.Control | Keys.S: _ = Save(); return true;
            case Keys.Control | Keys.Z: Undo(false); return true;
            case Keys.Control | Keys.Y: Undo(true); return true;
            case Keys.Delete: DeleteSelected(); return true;
            default: return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}

