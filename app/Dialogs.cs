namespace PrivacyMasker;

internal sealed class DialogFrame : Form
{
    private readonly FlowLayoutPanel content = new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
        AutoScroll = true, Padding = new Padding(12)
    };
    private readonly int logicalWidth;

    public DialogFrame(string title, Font font, int width)
    {
        logicalWidth = width;
        Text = title;
        Font = font;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(width, 300);
        Controls.Add(content);
        Shown += (_, _) =>
        {
            int wanted = content.Controls.Cast<Control>().Sum(x => x.Height + x.Margin.Vertical) + 30;
            int max = Screen.FromControl(this).WorkingArea.Height - LogicalToDeviceUnits(85);
            ClientSize = new Size(ClientSize.Width, Math.Min(wanted, max));
        };
    }

    public void Add(Control control)
    {
        if (control.Margin == Padding.Empty) control.Margin = new Padding(3);
        content.Controls.Add(control);
    }

    public void AddLabel(string text) => Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(logicalWidth - 48, 0), Margin = new Padding(3, 5, 3, 7) });

    public void AddButtons(string okay, string? cancel = null)
    {
        var row = Row();
        var confirm = new Button { Text = okay, AutoSize = true, DialogResult = DialogResult.OK };
        row.Controls.Add(confirm);
        AcceptButton = confirm;
        if (cancel is not null)
        {
            var reject = new Button { Text = cancel, AutoSize = true, DialogResult = DialogResult.Cancel };
            row.Controls.Add(reject);
            CancelButton = reject;
        }
        Add(row);
    }

    public static FlowLayoutPanel Row() => new() { AutoSize = true, WrapContents = false };
}

internal sealed partial class MainForm
{
    private readonly record struct Choice<T>(T Value, string Text)
    {
        public override string ToString() => Text;
    }

    private static ComboBox Choices<T>(T choice, params Choice<T>[] items)
    {
        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250 };
        combo.Items.AddRange(items.Cast<object>().ToArray());
        combo.SelectedIndex = Array.FindIndex(items, item => EqualityComparer<T>.Default.Equals(item.Value, choice));
        return combo;
    }

    private static T Value<T>(ComboBox combo) => ((Choice<T>)combo.SelectedItem!).Value;

    private Button DialogButton(string ja, string en, Action click)
    {
        var button = new Button { Text = L(ja, en), AutoSize = true, MinimumSize = new Size(70, 28) };
        button.Click += (_, _) => click();
        return button;
    }

    private void ShowPreferences()
    {
        using var form = new DialogFrame(L("設定・カスタムルール", "Settings & custom rules"), Font, 640);
        form.AddLabel(L("表示言語", "Display language"));
        var language = Choices(settings.Language, new("ja", "日本語"), new("en", "English"));
        form.Add(language);
        form.AddLabel(L("OCRの前処理", "OCR preprocessing"));
        var mode = Choices(ocrMode,
            new(OcrMode.Auto, L("自動", "Automatic")),
            new(OcrMode.Normal, L("標準", "Normal")),
            new(OcrMode.Dark, L("暗い背景（反転）", "Dark background (invert)")),
            new(OcrMode.Small, L("小さい文字（2倍）", "Small text (2×)")));
        form.Add(mode);
        form.AddLabel(L("有効な検出カテゴリー", "Enabled categories"));
        var types = new CheckedListBox { Width = 540, Height = 125, CheckOnClick = true, MultiColumn = true, ColumnWidth = 175 };
        foreach (var type in Enum.GetValues<Category>())
            types.Items.Add(new Choice<Category>(type, CategoryName(type)), !settings.Disabled.Contains(type));
        form.Add(types);
        form.AddLabel(L("カスタムルールに実際のパスワード、秘密鍵、トークンを登録しないでください。ルールは設定ファイルに保存されます。",
            "Rules are saved in the settings file. Do not enter real passwords, private keys or tokens."));
        var list = new ListBox { Width = 540, Height = 103 };
        var rules = settings.Rules.ToList();
        void Refresh() => Populate(list, rules.Select(r => Detection.TryCompile(r, out _)
            ? $"{(r.Enabled ? "●" : "○")}  {r.Name}"
            : L($"無効な正規表現：{r.Name}", $"Invalid regular expression: {r.Name}")), list.SelectedIndex);
        form.Add(list);
        var buttons = DialogFrame.Row();
        buttons.Controls.Add(DialogButton("追加", "Add", () =>
        {
            if (rules.Count < 100 && EditRule(form, null) is { } added)
            {
                rules.Add(added);
                Refresh();
                list.SelectedIndex = rules.Count - 1;
            }
        }));
        buttons.Controls.Add(DialogButton("編集", "Edit", () =>
        {
            int index = list.SelectedIndex;
            if (index >= 0 && EditRule(form, rules[index]) is { } edited) { rules[index] = edited; Refresh(); }
        }));
        buttons.Controls.Add(DialogButton("有効切替", "Toggle", () =>
        {
            int index = list.SelectedIndex;
            if (index >= 0) { rules[index] = rules[index] with { Enabled = !rules[index].Enabled }; Refresh(); }
        }));
        buttons.Controls.Add(DialogButton("削除", "Remove", () =>
        {
            int index = list.SelectedIndex;
            if (index >= 0) { rules.RemoveAt(index); Refresh(); }
        }));
        form.Add(buttons);
        Refresh();
        form.AddButtons(L("適用", "Apply"), L("キャンセル", "Cancel"));
        if (form.ShowDialog(this) != DialogResult.OK) return;
        settings.Language = Value<string>(language);
        var disabled = types.Items.Cast<Choice<Category>>().Select((type, index) => (type, index))
            .Where(x => !types.GetItemChecked(x.index)).Select(x => x.type.Value).ToHashSet();
        ApplyDetectionSettings(Value<OcrMode>(mode), disabled, rules);
        Translate();
        SaveSettings();
    }

    private Rule? EditRule(Form owner, Rule? existing)
    {
        using var form = new DialogFrame(L("ルールを編集", "Edit rule"), Font, 535);
        var name = new TextBox { Text = existing?.Name ?? "", Width = 440, MaxLength = 120 };
        var pattern = new TextBox { Text = existing?.Pattern ?? "", Width = 440, MaxLength = 500 };
        var behavior = Choices(existing?.Action ?? RuleAction.Match,
            new(RuleAction.Match, L("一致した文字列", "Matched text")),
            new(RuleAction.Right, L("項目の右側の値", "Value to the right")),
            new(RuleAction.Below, L("項目の下側の値", "Value below")),
            new(RuleAction.Line, L("文字行全体", "Entire text line")));
        var kind = Choices(existing?.Match ?? MatchKind.Contains,
            new(MatchKind.Exact, L("完全一致（語の境界）", "Exact (word boundaries)")),
            new(MatchKind.Contains, L("部分一致", "Contains")),
            new(MatchKind.Regex, L("正規表現", "Regular expression")));
        var useCase = new CheckBox { Text = L("大文字・小文字を区別", "Case-sensitive"), Checked = existing?.CaseSensitive == true, AutoSize = true };
        var enabled = new CheckBox { Text = L("有効", "Enabled"), Checked = existing?.Enabled ?? true, AutoSize = true };
        form.AddLabel(L("候補一覧での表示名", "Candidate label"));
        form.Add(name);
        form.AddLabel(L("検索文字列・項目名・正規表現", "Text, field label or expression"));
        form.Add(pattern);
        form.AddLabel(L("マスキング対象", "Mask target"));
        form.Add(behavior);
        form.AddLabel(L("照合方式", "Match mode"));
        form.Add(kind);
        form.Add(useCase);
        form.Add(enabled);
        form.AddButtons(L("保存", "Save"), L("キャンセル", "Cancel"));
        Rule? result = null;
        form.FormClosing += (sender, e) =>
        {
            if (form.DialogResult != DialogResult.OK) return;
            var rule = new Rule(name.Text.Trim(), pattern.Text.Trim(), Value<RuleAction>(behavior), Value<MatchKind>(kind), useCase.Checked, enabled.Checked);
            try
            {
                if (rule.Name.Length == 0 || rule.Pattern.Length == 0 || !Detection.TryCompile(rule, out _)) throw new ArgumentException();
                result = rule;
            }
            catch (ArgumentException)
            {
                e.Cancel = true;
                MessageBox.Show(form, L("表示名、文字列、正規表現の書式を確認してください。", "Check the label, text and expression syntax."), form.Text);
            }
        };
        return form.ShowDialog(owner) == DialogResult.OK ? result : null;
    }

    private static void Populate(ListBox list, IEnumerable<string> items, int index)
    {
        list.Items.Clear();
        list.Items.AddRange(items.Cast<object>().ToArray());
        if (list.Items.Count > 0) list.SelectedIndex = Math.Clamp(index, 0, list.Items.Count - 1);
    }

    private void ShowTemplates()
    {
        using var form = new DialogFrame(L("テンプレート", "Templates"), Font, 640);
        form.AddLabel(L("加工中の矩形をテンプレートに保存できます。適用前に、現在の画像で全矩形の位置を確認してください。",
            "Save the current masks as a template. Check every rectangle on the current image before applying."));
        var list = new ListBox { Width = 535, Height = 140 };
        var entries = settings.Templates.ToList();
        Template? selected = null;
        void Refresh() => Populate(list, entries.Select(t => $"{t.Name}    {t.Reference.Width} × {t.Reference.Height}    ({t.Masks.Length})"),
            list.SelectedIndex);
        form.Add(list);
        var buttons = DialogFrame.Row();
        var add = DialogButton("現在の矩形から追加", "Add current masks", () =>
        {
            if (image is null || entries.Count >= 100 || State.Masks.Length == 0) return;
            if (EditTemplate(form, new Template("", image.Size, State.Masks)) is { } edited)
            {
                entries.Add(edited);
                Refresh();
                list.SelectedIndex = entries.Count - 1;
            }
        });
        add.Enabled = image is not null && State.Masks.Length > 0;
        buttons.Controls.Add(add);
        buttons.Controls.Add(DialogButton("編集", "Edit", () =>
        {
            int index = list.SelectedIndex;
            if (index >= 0 && EditTemplate(form, entries[index]) is { } edited) { entries[index] = edited; Refresh(); }
        }));
        buttons.Controls.Add(DialogButton("削除", "Remove", () =>
        {
            int index = list.SelectedIndex;
            if (index >= 0) { entries.RemoveAt(index); Refresh(); }
        }));
        var apply = DialogButton("適用前プレビュー", "Preview placement", () =>
        {
            if (image is null || list.SelectedIndex < 0) return;
            selected = entries[list.SelectedIndex];
            form.DialogResult = DialogResult.OK;
            form.Close();
        });
        apply.Enabled = image is not null;
        buttons.Controls.Add(apply);
        form.Add(buttons);
        Refresh();
        form.AddButtons(L("変更を保存して閉じる", "Save changes"), L("キャンセル", "Cancel"));
        if (form.ShowDialog(this) != DialogResult.OK) return;
        if (!settings.Templates.SequenceEqual(entries))
        {
            settings.Templates = entries;
            SaveSettings();
        }
        if (image is null || selected is null) return;
        templateOverlay = selected.Scale(image.Size);
        templateOtherSize = selected.Reference != image.Size;
        preview = false;
        canvas.ClearSelection();
        canvas.Fit();
        UpdateControls();
        SetStatus(templateOtherSize
            ? L("基準画像とサイズが異なります。緑の全矩形の位置を確認してください。", "Image size differs from the reference. Check every green rectangle.")
            : L("緑の全矩形の位置を確認してから適用してください。", "Check every green rectangle before applying."));
    }

    private Template? EditTemplate(Form owner, Template old)
    {
        using var form = new DialogFrame(L("テンプレートを編集", "Edit template"), Font, 675);
        form.AddLabel(L($"名前    基準サイズ {old.Reference.Width} × {old.Reference.Height}",
            $"Name    Reference size {old.Reference.Width} × {old.Reference.Height}"));
        var name = new TextBox { Text = old.Name, MaxLength = 120, Width = 520 };
        form.Add(name);
        form.AddLabel(L("X・Y・幅・高さ・余白は元画像のピクセルです。", "X, Y, width, height and padding are in source pixels."));
        var table = new DataGridView
        {
            Width = 610, Height = 235, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = true
        };
        foreach (string label in new[] { "X", "Y", L("幅", "Width"), L("高さ", "Height"), L("余白", "Padding"), L("加工", "Method"), L("色", "Color") })
            table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = label, SortMode = DataGridViewColumnSortMode.NotSortable });
        table.Columns[5].ReadOnly = true;
        table.Columns[6].ReadOnly = true;
        foreach (var mask in old.Masks) AddMask(mask);
        form.Add(table);
        var row = DialogFrame.Row();
        row.Controls.Add(DialogButton("矩形を追加", "Add rectangle", () =>
        {
            if (table.Rows.Count >= 10000) return;
            AddMask(NewMask(new Rectangle(0, 0, Math.Min(40, old.Reference.Width), Math.Min(25, old.Reference.Height)), MaskKind.Solid));
        }));
        row.Controls.Add(DialogButton("選択行を削除", "Remove rows", () =>
        {
            foreach (var item in table.SelectedRows.Cast<DataGridViewRow>().ToArray()) table.Rows.Remove(item);
        }));
        form.Add(row);
        form.AddButtons(L("保存", "Save"), L("キャンセル", "Cancel"));
        Template? result = null;
        form.FormClosing += (_, e) =>
        {
            if (form.DialogResult != DialogResult.OK) return;
            table.EndEdit();
            try
            {
                var masks = table.Rows.Cast<DataGridViewRow>().Select(r =>
                {
                    int Number(int i) => int.Parse(Convert.ToString(r.Cells[i].Value) ?? "");
                    var prior = (Mask)r.Tag!;
                    return prior.WithArea(new Rectangle(Number(0), Number(1), Number(2), Number(3))) with { Padding = Number(4) };
                }).ToArray();
                result = new Template(name.Text.Trim(), old.Reference, masks);
                new Preferences { Templates = [result] }.Validate();
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or InvalidDataException)
            {
                e.Cancel = true;
                MessageBox.Show(form, L("名前と、基準サイズ内の矩形を入力してください。余白は0～64です。",
                    "Enter a name and rectangles inside the reference image. Padding must be 0–64."), form.Text);
            }
        };
        return form.ShowDialog(owner) == DialogResult.OK ? result : null;

        void AddMask(Mask m)
        {
            int index = table.Rows.Add(m.Area.X, m.Area.Y, m.Area.Width, m.Area.Height, m.Padding,
                m.Kind == MaskKind.Solid ? L("塗りつぶし", "Solid") : L("モザイク", "Mosaic"), $"#{m.Argb & 0xffffff:X6}");
            table.Rows[index].Tag = m;
        }
    }

    private bool templateOtherSize;

    private void FinishTemplate(bool apply)
    {
        if (templateOverlay is null) return;
        if (apply && templateOtherSize &&
            !Confirm(L("基準画像とサイズが異なります。緑の位置を確認して適用しますか？",
            "The reference size differs. Have you checked the green rectangles and want to apply them?"))) return;
        var selected = templateOverlay;
        templateOverlay = null;
        if (apply) AddMasks(selected);
        UpdateControls();
        SetStatus(apply ? L("テンプレートのプレビューを終了しました。加工結果を確認してください。",
            "Template preview closed. Check the resulting masks.") :
            L("テンプレートの適用を中止しました。", "Template preview cancelled."));
    }
}

