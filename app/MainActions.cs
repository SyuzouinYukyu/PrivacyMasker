using System.Diagnostics;
using System.Reflection;

namespace PrivacyMasker;

internal sealed partial class MainForm
{
    private async Task OpenDialog()
    {
        CancelEyedropper();
        using var dialog = new OpenFileDialog
        {
            Title = L("画像を開く", "Open image"),
            Filter = L("対応画像", "Supported images") + "|*.png;*.jpg;*.jpeg;*.bmp;*.webp|" + L("すべてのファイル", "All files") + "|*.*",
            AddToRecent = false,
            RestoreDirectory = true,
            CheckFileExists = true
        };
        if (!busy && dialog.ShowDialog(this) == DialogResult.OK) await LoadPath(dialog.FileName);
    }

    private Task LoadPath(string path) => ImportImage(async () => await Task.Run(() =>
    {
        var bitmap = Images.Open(path, out var id);
        return (bitmap, Path.GetFullPath(path), (Images.FileIdentity?)id);
    }));

    private Task Paste() => ImportImage(() => Task.FromResult((Clip.Paste(), (string?)null, (Images.FileIdentity?)null)));

    private async Task ImportImage(Func<Task<(Bitmap Bitmap, string? Path, Images.FileIdentity? Id)>> load)
    {
        if (busy || canvas.IsEditing || templateOverlay is not null || !ConfirmDiscard()) return;
        Busy(true, L("画像を読み込んでいます…", "Loading image…"));
        try
        {
            await Task.Yield();
            var imported = await load();
            var previous = image;
            image = imported.Bitmap;
            original = imported.Path;
            originalId = imported.Id;
            imageName = original is null ? L("クリップボード", "Clipboard") : Path.GetFileName(original);
            preview = false;
            region = null;
            imageGeneration++;
            saved = [];
            history.Reset(new EditState([], []));
            ResetAnalysis(AnalysisStatus.NotRun);
            canvas.UseImage(image);
            previous?.Dispose();
            SetTool(Tool.Solid);
            RefreshList();
            SetStatus(L("画像を読み込みました。自動検出または手動で範囲を指定できます。",
                "Image loaded. Run detection or draw a mask."));
        }
        catch
        {
            Warn(L("画像を読み込めませんでした。対応形式、ファイルの状態、画像サイズ、クリップボードを確認してください。",
                "Could not open the image. Check the format, file, size or clipboard."));
            SetStatus(L("読み込みに失敗しました。", "Image import failed."));
        }
        finally { Busy(false); }
    }

    private async Task Detect()
    {
        if (image is null || busy) return;
        var area = region ?? new Rectangle(Point.Empty, image.Size);
        using var source = new CancellationTokenSource();
        cancellation = source;
        preview = false;
        ResetAnalysis(AnalysisStatus.Running);
        var request = CurrentScan;
        var detectionSettings = new Preferences { Rules = [..settings.Rules], Disabled = [..settings.Disabled] };
        Busy(true, L("ローカルOCRで解析しています…", "Running local OCR…"));
        var start = Stopwatch.StartNew();
        try
        {
            using var snapshot = (Bitmap)image.Clone();
            var result = await Task.Run(() =>
            {
                var lines = engine.Read(snapshot, area, request.Mode, source.Token);
                return Detection.Find(lines, detectionSettings, source.Token);
            }, source.Token);
            source.Token.ThrowIfCancellationRequested();
            if (request != CurrentScan) return;
            candidates = result.Candidates;
            int incomplete = candidates.Count(candidate => candidate.Incomplete);
            analysisHadErrors = result.Timeouts > 0 || result.InvalidRules > 0;
            analysisStatus = analysisHadErrors || incomplete > 0 ? AnalysisStatus.Partial :
                request.Region is null ? AnalysisStatus.Full : AnalysisStatus.Range;
            RefreshList();
            string total = candidates.Length == 0
                ? L("候補は0件です。未検出の機密情報がないか画像を確認してください。",
                    "No candidates. Check the image for content that detection may have missed.")
                : L($"{candidates.Length}件の候補を検出しました。位置と内容を確認してください。",
                    $"Found {candidates.Length} candidates. Review the positions and image.");
            if (analysisStatus == AnalysisStatus.Partial)
                total = L($"検出は一部未完了です。無効ルール {result.InvalidRules}、時間切れ {result.Timeouts}、不完全候補 {incomplete}。",
                    $"Detection was incomplete. Invalid rules: {result.InvalidRules}, timeouts: {result.Timeouts}, incomplete candidates: {incomplete}.");
            SetStatus($"{total}  {start.Elapsed.TotalSeconds:F1} s");
        }
        catch (OperationCanceledException)
        {
            if (request == CurrentScan) ResetAnalysis(AnalysisStatus.Cancelled);
        }
        catch
        {
            if (request != CurrentScan) return;
            ResetAnalysis(AnalysisStatus.Failed);
            Warn(L("OCRまたは候補抽出に失敗しました。範囲を選び直すか、画像を目視で確認してください。",
                "OCR or detection failed. Choose a new region or inspect the image manually."));
        }
        finally { cancellation = null; Busy(false); }
    }

    private void ResetAnalysis(AnalysisStatus state)
    {
        scanGeneration++;
        analysisStatus = state;
        analysisHadErrors = false;
        candidates = [];
        history.ReplaceReviews();
        // Clear the list and its selection without firing selection callbacks against the new candidate array.
        rebuilding = true;
        candidateList.Items.Clear();
        rebuilding = false;
        RefreshList();
        SetStatus(AnalysisDescription());
    }

    private string AnalysisDescription() => analysisStatus switch
    {
        AnalysisStatus.Running => L("解析中", "Analysis in progress"),
        AnalysisStatus.Full => L("全画像の解析完了", "Full-image analysis complete"),
        AnalysisStatus.Range => L("選択範囲のみ解析済み", "Selected region analyzed"),
        AnalysisStatus.Stale => L("検出条件が変わりました。再解析が必要です。", "Detection settings changed. Run detection again."),
        AnalysisStatus.Failed => L("解析に失敗しました。", "Analysis failed."),
        AnalysisStatus.Cancelled => L("解析を中止しました。", "Analysis cancelled."),
        AnalysisStatus.Partial when FullAnalysisReviewed() => L("全画像の解析・範囲確認完了", "Full-image analysis and extent review complete"),
        AnalysisStatus.Partial => region is null ? L("検出が一部未完了", "Detection partially complete") :
            L("選択範囲の検出が一部未完了", "Selected-region detection partially complete"),
        _ => L("解析未実行", "Analysis not performed")
    };

    private void ApplyDetectionSettings(OcrMode mode, HashSet<Category> disabled, List<Rule> rules)
    {
        bool changed = mode != ocrMode || !settings.Disabled.SetEquals(disabled) || !settings.Rules.SequenceEqual(rules);
        ocrMode = settings.Ocr = mode;
        settings.Disabled = disabled;
        settings.Rules = rules;
        if (!changed) return;
        settingsGeneration++;
        cancellation?.Cancel();
        if (image is not null && analysisStatus != AnalysisStatus.NotRun) ResetAnalysis(AnalysisStatus.Stale);
    }

    private void Busy(bool active, string? message = null)
    {
        busy = active;
        UseWaitCursor = active;
        if (message is not null) SetStatus(message);
        UpdateControls();
    }

    private Mask NewMask(Rectangle rectangle, MaskKind kind) => new(rectangle, settings.Argb, settings.Padding, kind);
    private void AddMasks(Mask[] masks)
    {
        if (State.Masks.Length + masks.Length > 10000)
        {
            Warn(L("1枚の画像につき矩形は10,000個までです。", "The limit is 10,000 rectangles per image."));
            return;
        }
        Commit(State with { Masks = [.. State.Masks, .. masks] });
    }

    private void Commit(EditState state)
    {
        if (state.Reviewed.Any(review => review.ExtentConfirmed))
            state = state with { Reviewed = state.Reviewed.Select(review =>
                review.ExtentConfirmed && !ExtentCovered(review.Index, state.Masks, review.ConfirmedPadding)
                    ? review with { ExtentConfirmed = false, ConfirmedPadding = 0 } : review).ToArray() };
        history.Commit(state);
        RefreshList();
    }

    private void Review(bool accept, bool all) => ReviewCandidates(accept, all, candidateList.SelectedIndices.Cast<int>(), Confirm);

    private void ReviewCandidates(bool accept, bool all, IEnumerable<int> selection, Func<string, bool> confirm)
    {
        if (busy || preview || canvas.IsEditing) return;
        var originalState = State;
        long run = scanGeneration;
        var indices = (all ? Enumerable.Range(0, candidates.Length) : selection)
            .Except(State.Reviewed.Select(r => r.Index)).Where(i => !all || !candidates[i].Incomplete).ToArray();
        if (indices.Length == 0) return;
        if (!all && accept && indices.Any(i => candidates[i].Incomplete) &&
            !confirm(L("不完全な候補があります。採用で覆うのは主候補の範囲です。紫色の破線で示す追加範囲を目視確認し、必要な部分を手動で覆ってください。",
                "Acceptance masks the primary area. Inspect any additional area shown in purple and cover it manually where needed."))) return;
        if (!ReferenceEquals(State, originalState) || scanGeneration != run || canvas.IsEditing) return;
        if (accept && indices.Any(i => candidates[i].Incomplete ? candidates[i].LimitsRightPadding(settings.Padding) :
            candidates[i].NeedsPositionCheck(settings.Padding)) &&
            !confirm(L("候補と余白を確認しましたか？隣接項目に近い場合は右側の余白が小さくなります。必要なら手動で補ってください。",
                "Have you checked the candidate areas and margins? The right margin may be limited near an adjacent field. Cover any remaining pixels manually."))) return;
        if (!ReferenceEquals(State, originalState) || scanGeneration != run || canvas.IsEditing) return;
        var masks = State.Masks.ToList();
        if (accept)
        {
            var indexByArea = new Dictionary<Rectangle, int>();
            for (int i = 0; i < masks.Count; i++)
                if (masks[i].Kind == MaskKind.Solid) indexByArea.TryAdd(masks[i].Area, i);
            foreach (var mask in indices.SelectMany(i => candidates[i].Areas.Select(area =>
                candidates[i].MaskFor(area, settings.Argb, settings.Padding))))
            {
                if (indexByArea.TryGetValue(mask.Area, out int existing))
                    masks[existing] = masks[existing].IncludePadding(mask);
                else
                {
                    indexByArea.Add(mask.Area, masks.Count);
                    masks.Add(mask);
                }
            }
        }
        if (masks.Count > 10000)
        {
            Warn(L("候補を採用すると矩形の上限を超えます。", "Accepting these candidates would exceed the mask limit."));
            return;
        }
        Commit(new EditState([.. masks], [.. State.Reviewed, .. indices.Select(i => new CandidateReview(i, accept))]));
        SetStatus(accept ? L($"{indices.Length}件を採用しました。", $"Accepted {indices.Length} candidates.") :
            L($"{indices.Length}件を除外しました。", $"Excluded {indices.Length} candidates."));
    }

    private bool ExtentCovered(int index, Mask[] masks, int confirmedPadding = 0) => image is not null && index < candidates.Length &&
        candidates[index].ExtentCovered(image.Size, Math.Max(confirmedPadding, settings.Padding), masks);

    private bool FullAnalysisReviewed()
    {
        if (analysisStatus is not (AnalysisStatus.Full or AnalysisStatus.Partial) || analysisHadErrors || region is not null)
            return false;
        var incomplete = Enumerable.Range(0, candidates.Length).Where(i => candidates[i].Incomplete).ToArray();
        if (incomplete.Length == 0) return analysisStatus == AnalysisStatus.Full;
        var confirmed = State.Reviewed.Where(review => review.ExtentConfirmed).ToDictionary(review => review.Index);
        return incomplete.All(i => confirmed.TryGetValue(i, out var review) && ExtentCovered(i, State.Masks, review.ConfirmedPadding));
    }

    private void ConfirmSelectedExtent()
    {
        if (candidateList.SelectedIndices.Count == 1)
            ConfirmExtent(candidateList.SelectedIndices[0], Confirm);
    }

    private void ConfirmExtent(int index, Func<string, bool> confirm)
    {
        if (busy || preview || canvas.IsEditing || templateOverlay is not null || !ExtentCovered(index, State.Masks)) return;
        var state = State;
        long run = scanGeneration;
        if (!confirm(L("候補と追加範囲が不透明なマスクで覆われています。画像を目視で確認し、この範囲の確認を確定しますか？",
            "Solid masks cover the candidate and its additional area. Have you inspected the image and want to confirm this extent?"))) return;
        if (!ReferenceEquals(State, state) || scanGeneration != run || canvas.IsEditing || !ExtentCovered(index, State.Masks)) return;
        var review = state.Reviewed.FirstOrDefault(item => item.Index == index) ?? new CandidateReview(index, false);
        Commit(state with
        {
            Reviewed = [..state.Reviewed.Where(item => item.Index != index),
                review with { ExtentConfirmed = true, ConfirmedPadding = settings.Padding }]
        });
        SetStatus(L("追加範囲を確認しました。", "Additional extent confirmed."));
    }

    private void DeleteSelected()
    {
        int index = canvas.Selected;
        if (busy || preview || canvas.IsEditing || index < 0 || index >= State.Masks.Length) return;
        canvas.ClearSelection();
        Commit(new EditState(State.Masks.Where((_, i) => i != index).ToArray(),
            ReviewAfterChange(State.Masks[index], null)));
    }

    private void Clear()
    {
        if (busy || preview || canvas.IsEditing || State.Masks.Length == 0 ||
            !Confirm(L("すべてのマスクを解除しますか？", "Clear every mask?"))) return;
        canvas.ClearSelection();
        Commit(new EditState([], []));
    }

    private void Undo(bool redo)
    {
        if (busy || preview || canvas.IsEditing) return;
        canvas.ClearSelection();
        if (redo) history.Redo();
        else history.Undo();
        RefreshList();
    }

    private void ChooseColor()
    {
        CancelEyedropper();
        using var dialog = new ColorDialog { Color = Color.FromArgb(settings.Argb), FullOpen = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        ApplyChosenColor(dialog.Color);
    }

    private void ApplyChosenColor(Color color)
    {
        settings.Argb = Color.FromArgb(255, color).ToArgb();
        EditSelectedMask(m => m with { Argb = settings.Argb });
        SaveSettings();
    }

    private void ChoosePadding()
    {
        CancelEyedropper();
        using var form = CreateDialog(L("マスクの余白", "Mask padding"), 360);
        var amount = new NumericUpDown
        {
            Minimum = 0, Maximum = 64, Value = canvas.Selected >= 0 ? State.Masks[canvas.Selected].Padding : settings.Padding,
            Width = 130
        };
        form.AddLabel(L("余白（元画像のピクセル）", "Padding in source pixels"));
        form.Add(amount);
        form.AddButtons(L("適用", "Apply"), L("キャンセル", "Cancel"));
        if (form.ShowDialog(this) != DialogResult.OK) return;
        settings.Padding = (int)amount.Value;
        EditSelectedMask(m => m with { Padding = settings.Padding });
        SaveSettings();
    }

    private void EditSelectedMask(Func<Mask, Mask> change)
    {
        if (canvas.Selected >= 0) ChangeMask(canvas.Selected, change);
        else RefreshList();
    }

    private void ChangeMask(int index, Func<Mask, Mask> change)
    {
        var masks = State.Masks.ToArray();
        var previous = masks[index];
        masks[index] = change(previous);
        if (masks[index] == previous) return;
        Commit(new EditState(masks, ReviewAfterChange(previous, masks[index])));
    }

    private CandidateReview[] ReviewAfterChange(Mask previous, Mask? replacement)
    {
        if (image is null || previous.Kind != MaskKind.Solid) return State.Reviewed;
        var before = previous.Padded(image.Size);
        var after = replacement?.Padded(image.Size) ?? Rectangle.Empty;
        return State.Reviewed.Where(review => !review.Accepted || !candidates[review.Index].Areas.Any(area =>
        {
            var required = candidates[review.Index].MaskFor(area, 0, Math.Max(settings.Padding, previous.Padding)).Padded(image.Size);
            return before.Contains(required) && !after.Contains(required) || before.IntersectsWith(area) && !after.Contains(area);
        })).ToArray();
    }

    private sealed record OutputApproval(Bitmap Image, EditState Edit, long Scan, int Padding, string? Original, Images.FileIdentity? SourceId);

    private bool CanOutput => !busy && image is not null && !canvas.IsEditing && templateOverlay is null;

    private OutputApproval? ConfirmOutput(Func<string, bool>? confirm = null)
    {
        if (!CanOutput) return null;
        confirm ??= Confirm;
        var approval = new OutputApproval(image!, State, scanGeneration, settings.Padding, original, originalId);
        if (!FullAnalysisReviewed() &&
            !confirm(AnalysisDescription() + Environment.NewLine +
                L("現在の条件では画像全体の検出確認が完了していません。画像を目視で確認し、現在のマスクで出力しますか？",
                    "Detection review for the full image is incomplete. Have you inspected it and want to export with the current masks?"))) return null;
        if (candidates.Length > State.Reviewed.Length &&
            !confirm(L("未確認の検出候補があります。現在のマスクだけで出力しますか？",
                "Some candidates are unreviewed. Export with the current masks?"))) return null;
        if (!approval.Edit.Masks.Any(x => x.Kind == MaskKind.Solid) &&
            !confirm(L("不透明な塗りつぶしがありません。この画像を出力しますか？",
                "This image has no solid masks. Export it?"))) return null;
        return IsCurrent(approval) ? approval : null;
    }

    private bool IsCurrent(OutputApproval approval) => CanOutput && ReferenceEquals(image, approval.Image) &&
        ReferenceEquals(State, approval.Edit) && scanGeneration == approval.Scan && settings.Padding == approval.Padding;

    private async Task Save()
    {
        if (ConfirmOutput() is not { } approval) return;
        using var dialog = new SaveFileDialog
        {
            Title = L("加工画像を保存", "Save processed image"),
            Filter = "PNG (*.png)|*.png",
            DefaultExt = "png",
            FileName = (string.IsNullOrEmpty(original) ? "image" : Path.GetFileNameWithoutExtension(original)) + "_masked.png",
            OverwritePrompt = false,
            AddToRecent = false,
            RestoreDirectory = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var path = dialog.FileName;
        ImageOutput.Destination? target;
        try { target = ImageOutput.Inspect(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Warn(L("出力先の安全性を確認できませんでした。", "The output destination could not be verified."));
            return;
        }
        if (target is not null && !Confirm(L("既存のPNGと、そのファイルに付加されたデータを置き換えますか？",
            "Replace the existing PNG and discard any data attached to that file?"))) return;

        await Output(approval, L("PNGを保存しています…", "Saving PNG…"), async (snapshot, masks) =>
        {
            await Task.Run(() =>
            {
                using var result = Images.Render(snapshot, masks);
                Images.Save(result, path, target?.Identity, approval.Original, approval.SourceId, target?.Security);
            });
            saved = masks;
            SetStatus(L("加工済みPNGを保存しました。", "Saved the processed PNG."));
        });
    }

    private async Task Copy()
    {
        if (ConfirmOutput() is not { } approval) return;
        await Output(approval, L("加工済み画像を準備しています…", "Preparing the processed image…"), async (snapshot, masks) =>
        {
            var payload = await Task.Run(() =>
            {
                using var result = Images.Render(snapshot, masks);
                return (Bmp: Clip.BitmapBytes(result), Png: Images.Png(result));
            });
            Clip.Publish(Handle, payload.Bmp, payload.Png);
            SetStatus(L("加工済み画像をコピーしました。", "Copied the processed image."));
        });
    }

    private async Task Output(OutputApproval approval, string progress, Func<Bitmap, Mask[], Task> output)
    {
        if (!IsCurrent(approval)) return;
        Busy(true, progress);
        try
        {
            using var snapshot = (Bitmap)approval.Image.Clone();
            await output(snapshot, approval.Edit.Masks);
        }
        catch (ImageOutput.TransactionUnavailable)
        {
            SetStatus(L("PNGを保存できませんでした。", "Could not save the PNG."));
            Warn(L("この保存先では保護付き書き込みを利用できません。別のローカルNTFSフォルダーに保存してください。",
                "Protected writes are unavailable at this destination. Save to another local NTFS folder."));
        }
        catch
        {
            SetStatus(L("出力に失敗しました。", "Export failed."));
            Warn(L("出力できませんでした。元画像と異なるローカル保存先、書き込み権限、空き容量、クリップボードを確認してください。",
                "Export failed. Check for a different local destination, write access, free space or clipboard availability."));
        }
        finally { Busy(false); }
    }

    private void ShowHelp()
    {
        CancelEyedropper();
        using var dialog = CreateDialog(L("Privacy Masker の使い方", "Using Privacy Masker"), 670);
        dialog.AddLabel(L(
            "1. 画像を開くか、ドロップ、Ctrl+Vで貼り付けます。\n" +
            "2. 自動検出または範囲OCRを実行します。候補を選ぶと画像上で強調されます。\n" +
            "3. 採用・除外してから、必要な場所をドラッグで塗りつぶします。選択・編集で移動や四隅のリサイズができます。\n" +
            "4. 結果プレビューで全体を確認し、PNG保存または画像コピーを行います。",
            "1. Open, drop or paste an image with Ctrl+V.\n" +
            "2. Run Detect or OCR region. Select a candidate to highlight its position.\n" +
            "3. Accept or exclude candidates and drag to draw masks. Use Select & edit to move or resize their corners.\n" +
            "4. Check the entire result in Result preview, then save a PNG or copy the image."));
        dialog.AddLabel(L("ホイールでズーム、中ボタン・右ボタン・Ctrl+ドラッグで移動。\n" +
            "Ctrl+O 開く  Ctrl+V 貼り付け  Ctrl+C コピー  Ctrl+S 保存\nCtrl+Z 元に戻す  Ctrl+Y やり直す  Delete 削除  Esc 中止・選択解除",
            "Wheel zooms. Middle/right button or Ctrl+drag pans.\n" +
            "Ctrl+O Open  Ctrl+V Paste  Ctrl+C Copy  Ctrl+S Save\nCtrl+Z Undo  Ctrl+Y Redo  Delete Remove  Esc Cancel/deselect"));
        dialog.AddLabel(L("色の右隣のスポイトを選び、原画像をクリックすると、次の塗りつぶしに使う色を取得します。RGB と HEX はステータスバーに表示されます。Esc で中止できます。\n" +
            "Ctrl＋＋／Ctrl＋－で GUI 文字を 9～14 pt に調整し、Ctrl＋0 で 9 pt に戻せます。テンキーでも操作でき、画像倍率はそのままです。",
            "Select Eyedropper next to Color, then click the source image to sample the fill color for future masks. The status bar shows RGB and HEX. Esc cancels sampling.\n" +
            "Use Ctrl++, Ctrl+− and Ctrl+0 to change or reset GUI text size (9–14 pt). The numeric keypad works too. Image zoom is independent."));
        dialog.AddLabel(L("OCRには見落としがあります。モザイクは補助加工です。機密情報には完全不透明な塗りつぶしを使用してください。\n" +
            "元画像はWindowsのクリップボード履歴やクラウド同期に残ることがあります。機密画像を扱う場合は、Windows側の設定も確認してください。",
            "OCR can miss text. Mosaic is an enhancement. Use fully opaque masks for sensitive content.\n" +
            "Windows clipboard history or cloud sync may already hold the source image. Check system settings when processing sensitive images."));
        var licenses = new Button { Text = L("ライセンス情報", "License information"), AutoSize = true };
        licenses.Click += (_, _) => ShowLicenses(dialog);
        dialog.Add(licenses);
        dialog.AddButtons(L("閉じる", "Close"));
        dialog.ShowDialog(this);
    }

    private void ShowLicenses(Form owner)
    {
        var assembly = typeof(MainForm).Assembly;
        using var form = CreateDialog(L("ライセンス情報", "License information"), 780);
        var files = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 550 };
        files.Items.AddRange(assembly.GetManifestResourceNames().Where(n => n.StartsWith("licenses.", StringComparison.Ordinal))
            .Select(n => n["licenses.".Length..]).Order().Cast<object>().ToArray());
        var body = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            Width = 730, Height = 410 };
        files.SelectedIndexChanged += (_, _) =>
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream("licenses." + files.SelectedItem)!);
            body.Text = reader.ReadToEnd().ReplaceLineEndings();
        };
        files.SelectedItem = "THIRD-PARTY-NOTICES.md";
        form.Add(files);
        form.Add(body);
        form.AddButtons(L("閉じる", "Close"));
        form.ShowDialog(owner);
    }
}

