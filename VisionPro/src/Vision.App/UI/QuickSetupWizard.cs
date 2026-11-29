namespace VisionPro;

internal sealed class QuickSetupWizard : Form
{
    private static readonly string[] Steps =
    [
        "1  產品與標準樣本", "2  檢測方式與 ROI", "3  標記樣本與參數建議",
        "4  手動調整", "5  獨立驗證", "6  確認草稿"
    ];

    private readonly Guid _recipeId = Guid.NewGuid();
    private readonly Guid _toolId = Guid.NewGuid();
    private readonly Label _heading = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Panel _body = new() { Dock = DockStyle.Fill };
    private readonly Button _back = MakeButton("上一步");
    private readonly Button _next = MakeButton("下一步");
    private readonly Button _cancel = MakeButton("取消");
    private readonly Button _stop = MakeButton("停止作業");
    private readonly List<Control> _pages = [];

    private readonly TextBox _product = new() { MaxLength = 200, Width = 300 };
    private readonly TextBox _part = new() { MaxLength = 100, Width = 240 };
    private readonly Label _goldenInfo = Info("尚未載入標準樣本");
    private readonly ImageCanvas _goldenCanvas = new() { Dock = DockStyle.Fill };
    private readonly ImageCanvas _roiCanvas = new() { Dock = DockStyle.Fill, EditRegion = true };
    private readonly Label _roiInfo = Info("請在影像上拖曳矩形");
    private readonly ComboBox _kind = Choice<ToolKind>();
    private readonly ComboBox _alignment = Choice<AlignmentMode>();
    private readonly Parameters _initial = new();
    private readonly Parameters _manual = new();
    private readonly TextBox _trainGood = FolderBox();
    private readonly TextBox _trainBad = FolderBox();
    private readonly TextBox _validGood = FolderBox();
    private readonly TextBox _validBad = FolderBox();
    private readonly TextBox _trainingReport = ReportBox();
    private readonly TextBox _validationReport = ReportBox();
    private readonly TextBox _review = ReportBox();
    private readonly Label _manualInfo = Info("建議尚未產生");
    private readonly CheckBox _ack = new() { AutoSize = true, MaximumSize = new Size(850, 0),
        Text = "我已核對配方參數、訓練及驗證結果；了解樣本結果不代表量產品質保證，並確認建立可編輯草稿。" };

    private byte[]? _golden;
    private string? _goldenHash;
    private int _width, _height, _bitDepth;
    private Roi? _roi;
    private SampleTrainer.TrainingResult? _training;
    private SampleTrainer.Score? _validation;
    private readonly HashSet<string> _usedValidation = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedTraining = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedGolden = new(StringComparer.Ordinal);
    private const int MaxSessionSamples = 20000;
    private bool _manualInitialized;
    private bool _updating;
    private bool _closeRequested;
    private int _step;
    private CancellationTokenSource? _operation;

    internal Recipe? RecipeResult { get; private set; }
    internal byte[]? GoldenResult { get; private set; }

    internal QuickSetupWizard()
    {
        Text = "VisionPro | 離線快速設定";
        Font = new Font("Microsoft JhengHei UI", 10);
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1050, 740);
        MinimumSize = new Size(850, 650);
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
        _heading.Font = new Font(Font.FontFamily, 16, FontStyle.Bold);
        _heading.ForeColor = Color.FromArgb(20, 104, 147);
        _status.ForeColor = Color.DarkSlateGray;
        var nav = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        nav.Controls.AddRange([_cancel, _next, _back, _stop]);
        layout.Controls.Add(_heading, 0, 0);
        layout.Controls.Add(_body, 0, 1);
        layout.Controls.Add(_status, 0, 2);
        layout.Controls.Add(nav, 0, 3);
        Controls.Add(layout);

        _pages.AddRange([ProductPage(), ToolPage(), TrainingPage(), ManualPage(), ValidationPage(), ReviewPage()]);
        foreach (var page in _pages)
        {
            page.Dock = DockStyle.Fill;
            _body.Controls.Add(page);
            page.Visible = false;
        }
        _kind.SelectedItem = ToolKind.GoldenDifference;
        _alignment.SelectedItem = AlignmentMode.Fixed;
        _kind.SelectedIndexChanged += (_, _) =>
        {
            if ((ToolKind)_kind.SelectedItem! != ToolKind.GoldenDifference)
                _alignment.SelectedItem = AlignmentMode.Fixed;
            _alignment.Enabled = (ToolKind)_kind.SelectedItem! == ToolKind.GoldenDifference;
            InvalidateTraining();
        };
        _alignment.SelectedIndexChanged += (_, _) => InvalidateTraining();
        _initial.Changed += InvalidateTraining;
        _manual.Changed += InvalidateValidation;
        _roiCanvas.RegionDrawn += SetRoi;
        _ack.CheckedChanged += (_, _) => UpdateNavigation();
        _back.Click += (_, _) => { if (_operation is null && _step > 0) ShowStep(_step - 1); };
        _next.Click += (_, _) => Safe(Next);
        _cancel.Click += (_, _) => Close();
        _stop.Click += (_, _) => RequestStop();

        ShowStep(0);
    }

    private Control ProductPage()
    {
        var page = Page();
        AddRow(page, Info("輸入產品資料，選擇一張已確認為良品的標準影像。此影像不得放入後續訓練或驗證樣本。"));
        AddRow(page, Flow(LabelFor("產品名稱（必填）"), _product, LabelFor("料號"), _part));
        AddRow(page, Flow(AsyncButton("選擇標準影像", LoadGoldenAsync), _goldenInfo));
        AddRow(page, Flow(Button("適合視窗", _goldenCanvas.FitImage), Button("1:1", _goldenCanvas.ActualSize),
            Info("滾輪縮放／右鍵平移")));
        AddFill(page, _goldenCanvas);
        return page;
    }

    private Control ToolPage()
    {
        var page = Page();
        AddRow(page, Info("選擇缺陷特徵；左鍵拖曳框選檢測區。亮／暗缺陷使用固定座標；標準差異可選擇平移配準。"));
        AddRow(page, Flow(LabelFor("缺陷類型"), _kind, LabelFor("定位方式"), _alignment));
        AddRow(page, _initial.View);
        AddRow(page, Flow(Button("全圖 ROI", () => SetRoi(new Roi(0, 0, _width, _height))),
            Button("適合視窗", _roiCanvas.FitImage), Button("1:1", _roiCanvas.ActualSize), _roiInfo));
        AddFill(page, _roiCanvas);
        return page;
    }

    private Control TrainingPage()
    {
        var page = Page();
        AddRow(page, Info("選擇已分好類別的資料夾。以實際 OpenCV 檢測比較候選門檻；其他設定保持固定。這是規則式參數搜尋。"));
        AddRow(page, Info($"僅讀取第一層支援影像，每類 1–{SampleTrainer.MaxPerLabel} 張；建議使用多樣且具代表性的樣本。"));
        AddRow(page, FolderRow("訓練良品", _trainGood, InvalidateTraining));
        AddRow(page, FolderRow("訓練不良品", _trainBad, InvalidateTraining));
        AddRow(page, Flow(AsyncButton("計算參數建議", TrainAsync), Info("同一影像不可以重複使用（以檔案 SHA-256 比對）")));
        AddFill(page, _trainingReport);
        return page;
    }

    private Control ManualPage()
    {
        var page = Page();
        AddRow(page, Info("保留建議門檻，或依現場缺陷尺寸與允收件數手動調整。這些設定將用於下一步獨立驗證。"));
        AddRow(page, _manualInfo);
        AddRow(page, _manual.View);
        AddRow(page, Flow(Button("恢復訓練建議", ApplySuggestion)));
        AddFill(page, Info("門檻：像素亮度／差值（原始位元深度）。\n最小面積：納入檢測的連通物件像素數。\n最少／最多件數：允收的有效物件數，最多 -1 代表不限。\n例如最多 0 件，代表找到一個有效缺陷即判 NG。"));
        return page;
    }

    private Control ValidationPage()
    {
        var page = Page();
        AddRow(page, Info("使用從未用於參數搜尋或標準樣本的獨立良品、不良品。只評估目前設定，不自動調整。"));
        AddRow(page, Info("若依已看過的驗證結果修改參數，必須更換全新驗證影像；已使用的驗證內容也不可再拿來訓練。"));
        AddRow(page, FolderRow("驗證良品", _validGood, InvalidateValidation));
        AddRow(page, FolderRow("驗證不良品", _validBad, InvalidateValidation));
        AddRow(page, Flow(AsyncButton("執行獨立驗證", ValidateAsync)));
        AddFill(page, _validationReport);
        return page;
    }

    private Control ReviewPage()
    {
        var page = Page();
        AddRow(page, Info("確認產品、ROI、參數與樣本結果後，建立可編輯草稿。這一步不發布、不啟動設備。"));
        AddRow(page, _ack);
        AddFill(page, _review);
        return page;
    }

    private void Next()
    {
        if (_operation is not null) return;
        switch (_step)
        {
            case 0:
                if (string.IsNullOrWhiteSpace(_product.Text)) throw new InvalidOperationException("請輸入產品名稱。");
                if (_golden is null) throw new InvalidOperationException("請載入標準樣本。");
                break;
            case 1:
                EnsureTool(_initial);
                break;
            case 2:
                if (_training?.Best is null)
                    throw new InvalidOperationException("請先完成參數建議；必須至少有一個無檢測錯誤的候選值。");
                if (!_manualInitialized) ApplySuggestion();
                break;
            case 3:
                EnsureTool(_manual);
                break;
            case 4:
                if (_validation is null || _validation.Errors != 0)
                    throw new InvalidOperationException("請完成獨立驗證，並排除所有檢測錯誤。");
                break;
            case 5:
                if (!_ack.Checked || _training?.Best is null || _validation is null || _validation.Errors != 0)
                    throw new InvalidOperationException("請確認有效的驗證結果並勾選同意。");
                var recipe = BuildRecipe(_manual);
                RecipeRepository.Validate(recipe, _golden, true);
                RecipeResult = recipe;
                GoldenResult = _golden!.ToArray();
                DialogResult = DialogResult.OK;
                Close();
                return;
        }
        ShowStep(_step + 1);
    }

    private void ShowStep(int step)
    {
        _step = step;
        _heading.Text = Steps[step] + $"   ({step + 1}/{Steps.Length})";
        for (int i = 0; i < _pages.Count; i++) _pages[i].Visible = i == step;
        _pages[step].BringToFront();
        _status.Text = "";
        if (step == 5) BuildReview();
        UpdateNavigation();
    }

    private void UpdateNavigation()
    {
        bool idle = _operation is null;
        _body.Enabled = idle;
        _back.Enabled = idle && _step > 0;
        _next.Enabled = idle && (_step < 5 || _ack.Checked);
        _next.Text = _step == 5 ? "建立草稿" : "下一步";
        _stop.Enabled = !idle;
    }

    private void SetRoi(Roi roi)
    {
        if (_operation is not null || !roi.Fits(_width, _height)) return;
        _roi = roi;
        _roiCanvas.InspectionRegion = roi;
        _roiInfo.Text = $"ROI：X={roi.X}, Y={roi.Y}, {roi.Width}×{roi.Height}";
        InvalidateTraining();
    }

    private async Task LoadGoldenAsync(CancellationToken token, IProgress<string> progress)
    {
        using var dialog = new OpenFileDialog
        {
            Filter = "影像檔案|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff", CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string path = dialog.FileName;
        var loaded = await Task.Run(() =>
        {
            progress.Report("正在解碼標準樣本…");
            token.ThrowIfCancellationRequested();
            var bytes = Runtime.ReadImageBytes(path);
            using var image = NativeInspector.Open(bytes);
            var preview = NativeInspector.Preview(image);
            try
            {
                token.ThrowIfCancellationRequested();
                // One bitmap per canvas, transferred to each canvas after this operation completes.
                var roiPreview = new Bitmap(preview);
                return (Bytes: bytes, Hash: SampleTrainer.Hash(bytes), image.Width, image.Height,
                    image.BitDepth, Preview: preview, RoiPreview: roiPreview);
            }
            catch { preview.Dispose(); throw; }
        }, token);

        try
        {
            token.ThrowIfCancellationRequested();
            if (_usedTraining.Contains(loaded.Hash) || _usedValidation.Contains(loaded.Hash))
                throw new InvalidDataException("此影像已用於訓練或驗證，不可再當作標準樣本。");
            if (!_usedGolden.Contains(loaded.Hash) && SessionSampleCount >= MaxSessionSamples)
                throw new InvalidOperationException("本次設定的樣本總數已達上限，請重新啟動精靈並準備獨立樣本。");
            _usedGolden.Add(loaded.Hash);
        }
        catch { loaded.Preview.Dispose(); loaded.RoiPreview.Dispose(); throw; }
        _golden = loaded.Bytes;
        _goldenHash = loaded.Hash;
        _width = loaded.Width;
        _height = loaded.Height;
        _bitDepth = loaded.BitDepth;
        _goldenInfo.Text = $"{Path.GetFileName(path)} · {_width}×{_height} · {_bitDepth}-bit";
        _goldenCanvas.SetImage(loaded.Preview);
        _roiCanvas.SetImage(loaded.RoiPreview);
        _roi = null;
        _roiCanvas.InspectionRegion = null;
        _roiInfo.Text = "請在影像上拖曳矩形";
        _updating = true;
        try
        {
            _initial.SetDepth(_bitDepth);
            _manual.SetDepth(_bitDepth);
        }
        finally { _updating = false; }
        InvalidateTraining();
        _status.Text = "標準樣本已載入";
    }

    private InspectionTool EnsureTool(Parameters parameters)
    {
        if (_golden is null || _roi is not { } roi || !roi.Fits(_width, _height))
            throw new InvalidOperationException("請先載入標準樣本並設定有效 ROI。");
        if (parameters.MaxCount != -1 && parameters.MaxCount < parameters.MinCount)
            throw new InvalidOperationException("最多件數必須為 -1 或不小於最少件數。");
        return new InspectionTool(_toolId, "缺陷檢測", (ToolKind)_kind.SelectedItem!, true, roi,
            parameters.Threshold, parameters.MinArea, parameters.MinCount, parameters.MaxCount, -1,
            (AlignmentMode)_alignment.SelectedItem!, Morphology.None, 3);
    }

    private Recipe BuildRecipe(Parameters parameters) =>
        new(_recipeId, 1, _product.Text.Trim(), _part.Text.Trim(), [EnsureTool(parameters)]);

    private void InvalidateTraining()
    {
        if (_updating) return;
        _training = null;
        _manualInitialized = false;
        _trainingReport.Clear();
        _manualInfo.Text = "建議尚未產生";
        InvalidateValidation();
    }

    private void InvalidateValidation()
    {
        if (_updating) return;
        _validation = null;
        _validationReport.Clear();
        _review.Clear();
        _ack.Checked = false;
    }

    private async Task TrainAsync(CancellationToken token, IProgress<string> progress)
    {
        var recipe = BuildRecipe(_initial);
        RecipeRepository.Validate(recipe, _golden, true);
        var tool = recipe.Tools[0];
        string good = RequiredFolder(_trainGood);
        string bad = RequiredFolder(_trainBad);
        var excluded = _usedValidation.Concat(_usedGolden).ToArray();
        var golden = _golden!;
        int depth = _bitDepth;
        InvalidateTraining();
        var dataset = await Task.Run(() => SampleTrainer.ReadDataset(good, bad, excluded, token, progress), token);
        token.ThrowIfCancellationRequested();
        ReserveSamples(_usedTraining, dataset);
        var result = await Task.Run(() => SampleTrainer.Train(dataset, golden, tool, depth, token, progress), token);
        token.ThrowIfCancellationRequested();
        _training = result;
        _trainingReport.Text = FormatTraining(result);
        _status.Text = result.Best is null ? "無可用建議，請排除樣本或檢測錯誤。" : "參數搜尋完成";
    }

    private void ApplySuggestion()
    {
        var best = _training?.Best ?? throw new InvalidOperationException("請先完成參數建議。");
        _updating = true;
        try { _manual.CopyFrom(_initial, best.Threshold); }
        finally { _updating = false; }
        _manualInitialized = true;
        _manualInfo.Text = $"建議門檻 {best.Threshold}；訓練良品 {_training!.Dataset.Good} 張／不良品 {_training.Dataset.Bad} 張。";
        InvalidateValidation();
    }

    private async Task ValidateAsync(CancellationToken token, IProgress<string> progress)
    {
        if (_training?.Best is null || !_manualInitialized)
            throw new InvalidOperationException("請先完成參數建議與手動設定。");
        var recipe = BuildRecipe(_manual);
        RecipeRepository.Validate(recipe, _golden, true);
        var tool = recipe.Tools[0];
        string good = RequiredFolder(_validGood);
        string bad = RequiredFolder(_validBad);
        if (_validation is not null)
        {
            _status.Text = "目前參數已有驗證結果；如要再次驗證，請更換獨立資料夾。";
            return;
        }
        var excluded = _usedTraining.Concat(_usedValidation).Concat(_usedGolden).ToArray();
        var golden = _golden!;
        var dataset = await Task.Run(() => SampleTrainer.ReadDataset(good, bad, excluded, token, progress), token);
        token.ThrowIfCancellationRequested();
        // Reserve every inspected validation sample before starting. A canceled/partial run cannot
        // be reused as fresh holdout data and cannot leak into subsequent training.
        ReserveSamples(_usedValidation, dataset);
        var score = await Task.Run(() => SampleTrainer.Validate(dataset, golden, tool, token, progress), token);
        token.ThrowIfCancellationRequested();
        _validation = score;
        _validationReport.Text = FormatScore(score);
        _status.Text = score.Errors == 0 ? "獨立驗證完成，請檢查誤放行與誤剔除數。" : "驗證有錯誤，請使用新的有效樣本重新驗證。";
    }

    private void BuildReview()
    {
        var recipe = BuildRecipe(_manual);
        var t = recipe.Tools[0];
        var r = t.Region!;
        var training = _training!.Best!;
        _ack.Checked = false;
        _review.Text = string.Join(Environment.NewLine,
            $"產品：{recipe.Product}", $"料號：{recipe.PartNumber}", $"標準影像：{_goldenInfo.Text}",
            $"標準影像 SHA-256：{_goldenHash}", $"檢測方式：{t.Kind} / {t.Alignment}",
            $"ROI：{r.X}, {r.Y}, {r.Width}×{r.Height}",
            $"門檻：{t.Threshold}（訓練建議 {training.Threshold}）",
            $"最小面積：{t.MinArea} px²；允收件數：{t.MinCount} 至 {(t.MaxCount == -1 ? "不限" : t.MaxCount.ToString())}",
            "", "訓練建議（使用初始面積及件數）", FormatScore(training),
            "", "最終參數的獨立驗證", FormatScore(_validation!),
            _validation!.BadAccepted > 0 ? "警示：驗證仍有不良品誤放行，應改善參數與樣本後再發布量產。" :
                "目前驗證未觀察到誤放行；這不保證真實量產誤放行率為零。",
            "此精靈只建立草稿，未發布任何版本。");
    }

    private int SessionSampleCount => _usedTraining.Count + _usedValidation.Count + _usedGolden.Count;

    private void ReserveSamples(HashSet<string> target, SampleTrainer.Dataset dataset)
    {
        int additional = dataset.Samples.Count(sample => !target.Contains(sample.Hash));
        if (SessionSampleCount + additional > MaxSessionSamples)
            throw new InvalidOperationException("本次設定的樣本總數已達上限，請重新啟動精靈並準備獨立樣本。");
        foreach (var sample in dataset.Samples) target.Add(sample.Hash);
    }

    private static string FormatTraining(SampleTrainer.TrainingResult result)
    {
        var lines = new List<string>
        {
            $"訓練樣本：良品 {result.Dataset.Good} 張／不良品 {result.Dataset.Bad} 張",
            $"候選門檻：{result.Scores.Length} 個；優先最低誤放行，再最低誤剔除；有錯誤的候選值不採用。",
            "門檻\t誤放行\t誤剔除\t錯誤"
        };
        foreach (var score in result.Scores)
            lines.Add($"{score.Threshold}\t{score.BadAccepted}\t{score.GoodRejected}\t{score.Errors}");
        lines.Add("");
        if (result.Best is { } best)
        {
            lines.Add("建議結果");
            lines.Add(FormatScore(best));
        }
        else lines.Add("無建議：所有候選門檻均有檢測錯誤。");
        foreach (var score in result.Scores.Where(x => x.Errors != 0))
        {
            lines.Add($"門檻 {score.Threshold} 錯誤（最多顯示 12 筆）：");
            lines.AddRange(score.ErrorDetails);
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatScore(SampleTrainer.Score score) => string.Join(Environment.NewLine,
        $"門檻：{score.Threshold}；良品 {score.GoodCount} 張／不良品 {score.BadCount} 張",
        "實際類別\t判 OK\t判 NG\t錯誤",
        $"良品\t{score.GoodAccepted}\t{score.GoodRejected}\t{score.GoodErrors}",
        $"不良品\t{score.BadAccepted}\t{score.BadRejected}\t{score.BadErrors}",
        $"誤放行：{score.BadAccepted}/{score.BadCount}；誤剔除：{score.GoodRejected}/{score.GoodCount}；檢測錯誤：{score.Errors}",
        score.Errors > 0 ? "錯誤未計為正確判定；最多顯示 12 筆：" : "",
        string.Join(Environment.NewLine, score.ErrorDetails));

    private async Task RunOperation(Func<CancellationToken, IProgress<string>, Task> action)
    {
        if (_operation is not null) return;
        using var cts = new CancellationTokenSource();
        _operation = cts;
        UpdateNavigation();
        var progress = new Progress<string>(message =>
        {
            if (ReferenceEquals(_operation, cts) && !cts.IsCancellationRequested) _status.Text = message;
        });
        try { await action(cts.Token, progress); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            _status.Text = "作業已停止。已使用的驗證樣本不能再用於獨立驗證。";
        }
        catch (Exception ex) { ShowError(ex); }
        finally
        {
            _operation = null;
            UpdateNavigation();
            if (_closeRequested && !IsDisposed) BeginInvoke(new Action(Close));
        }
    }

    private void RequestStop()
    {
        _operation?.Cancel();
        _stop.Enabled = false;
        _status.Text = "正在停止；目前原生檢測返回後才會結束。";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_operation is not null)
        {
            e.Cancel = true;
            _closeRequested = true;
            RequestStop();
        }
        if (DialogResult != DialogResult.OK)
        {
            RecipeResult = null;
            GoldenResult = null;
        }
        base.OnFormClosing(e);
    }

    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ShowError(Exception ex)
    {
        _status.Text = ex.Message;
        MessageBox.Show(this, ex.Message, "快速設定", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private Button AsyncButton(string label, Func<CancellationToken, IProgress<string>, Task> action)
    {
        var button = MakeButton(label);
        button.Click += async (_, _) => await RunOperation(action);
        return button;
    }

    private Button Button(string label, Action action)
    {
        var button = MakeButton(label);
        button.Click += (_, _) => Safe(action);
        return button;
    }

    private Control FolderRow(string label, TextBox target, Action changed)
        => Flow(LabelFor(label), target, Button("選擇資料夾", () =>
        {
            using var dialog = new FolderBrowserDialog { Description = label };
            if (Directory.Exists(target.Text)) dialog.SelectedPath = target.Text;
            if (dialog.ShowDialog(this) != DialogResult.OK ||
                string.Equals(target.Text, dialog.SelectedPath, StringComparison.OrdinalIgnoreCase)) return;
            target.Text = dialog.SelectedPath;
            changed();
        }));

    private static string RequiredFolder(TextBox box) => Directory.Exists(box.Text)
        ? box.Text : throw new InvalidOperationException("請選擇有效的良品與不良品資料夾。");
    private static TextBox FolderBox() => new() { Width = 520, ReadOnly = true };
    private static TextBox ReportBox() => new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = false,
        ScrollBars = ScrollBars.Both, BackColor = Color.White, Font = new Font("Microsoft JhengHei UI", 10)
    };
    private static Label Info(string text) => new() { Text = text, AutoSize = true, MaximumSize = new Size(850, 0), Padding = new Padding(2, 4, 2, 4) };
    private static Label LabelFor(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(4, 9, 4, 3) };
    private static Button MakeButton(string label) => new() { Text = label, AutoSize = true, MinimumSize = new Size(90, 32) };
    private static ComboBox Choice<T>() where T : struct, Enum
    {
        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
        foreach (var value in Enum.GetValues<T>()) combo.Items.Add(value);
        return combo;
    }

    private static TableLayoutPanel Page() => new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 0 };
    private static void AddRow(TableLayoutPanel page, Control control)
    {
        int row = page.RowCount++;
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        control.Dock = DockStyle.Top;
        page.Controls.Add(control, 0, row);
    }

    private static void AddFill(TableLayoutPanel page, Control control)
    {
        int row = page.RowCount++;
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        control.Dock = DockStyle.Fill;
        page.Controls.Add(control, 0, row);
    }

    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var flow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        flow.Controls.AddRange(controls);
        return flow;
    }

    private sealed class Parameters
    {
        private readonly NumericUpDown _threshold = Number(0, 255, 128);
        private readonly NumericUpDown _minArea = Number(1, 40000000, 5);
        private readonly NumericUpDown _minCount = Number(0, 40000000, 0);
        private readonly NumericUpDown _maxCount = Number(-1, 40000000, 0);
        internal Control View { get; }
        internal event Action? Changed;
        internal int Threshold => (int)_threshold.Value;
        internal int MinArea => (int)_minArea.Value;
        internal int MinCount => (int)_minCount.Value;
        internal int MaxCount => (int)_maxCount.Value;

        internal Parameters()
        {
            View = Flow(LabelFor("門檻"), _threshold, LabelFor("最小面積 px²"), _minArea,
                LabelFor("最少件數"), _minCount, LabelFor("最多件數 (-1 不限)"), _maxCount);
            foreach (var control in new[] { _threshold, _minArea, _minCount, _maxCount })
                control.ValueChanged += (_, _) => Changed?.Invoke();
        }

        internal void SetDepth(int depth)
        {
            int maximum = depth == 16 ? 65535 : 255;
            if (_threshold.Maximum == maximum) return;
            _threshold.Maximum = maximum;
            _threshold.Value = maximum / 2 + 1;
        }

        internal void CopyFrom(Parameters other, int threshold)
        {
            _threshold.Maximum = other._threshold.Maximum;
            _threshold.Value = threshold;
            _minArea.Value = other.MinArea;
            _minCount.Value = other.MinCount;
            _maxCount.Value = other.MaxCount;
        }

        private static NumericUpDown Number(int minimum, int maximum, int value) =>
            new() { Minimum = minimum, Maximum = maximum, Value = value, Width = 105, ThousandsSeparator = true };
    }
}
