namespace VisionPro
{
    /// <summary>以標準樣本、訓練及獨立驗證建立快速設定配方草稿。</summary>
    internal sealed partial class QuickSetupWizard : Form
    {
        private const int MaxSessionSamples = 20000;
        private static readonly string[] Steps =
        [
            "1  產品與標準樣本", "2  檢測方式與 ROI", "3  標記樣本與參數建議",
            "4  手動調整", "5  獨立驗證", "6  確認草稿",
        ];
        /// <summary>由呼叫端選擇並解析後，供標準、訓練及驗證影像共用的校正快照。</summary>
        private readonly CalibrationVersion? _calibration;

        private readonly Parameters _initial;
        private readonly Parameters _manual;

        private readonly List<Control> _pages = [];

        private readonly Guid            _recipeId       = Guid.NewGuid();
        private readonly Guid            _toolId         = Guid.NewGuid();
        private readonly HashSet<string> _usedGolden     = new(StringComparer.Ordinal);
        private readonly HashSet<string> _usedTraining   = new(StringComparer.Ordinal);
        private readonly HashSet<string> _usedValidation = new(StringComparer.Ordinal);
        private          bool            _closeRequested;

        private byte[]?                       _golden;
        private string?                       _goldenHash;
        private bool                          _manualInitialized;
        private CancellationTokenSource?      _operation;
        private Roi?                          _roi;
        private int                           _step;
        private SampleTrainer.TrainingResult? _training;
        private bool                          _updating;
        private SampleTrainer.Score?          _validation;
        private int                           _width, _height, _bitDepth;

        /// <summary>建立精靈；可選擇傳入供本次草稿及樣本處理共用的校正版本。</summary>
        internal QuickSetupWizard(CalibrationVersion? calibration = null)
        {
            _calibration = calibration;
            InitializeComponent();
            _initial = new Parameters(_initialThreshold, _initialMinArea, _initialMinCount, _initialMaxCount);
            _manual  = new Parameters(_manualThreshold,  _manualMinArea,  _manualMinCount,  _manualMaxCount);
            _pages.AddRange([_productPage, _toolPage, _trainingPage, _manualPage, _validationPage, _reviewPage]);
            _trainingLimit.Text = $"僅讀取第一層支援影像，每類 1–{SampleTrainer.MaxPerLabel} 張；建議使用多樣且具代表性的樣本。";

            foreach(var value in Enum.GetValues<AlignmentMode>())
                _alignment.Items.Add(value);
            _loadGolden.Click         += async (_, _) => await RunOperation(LoadGoldenAsync);
            _goldenFit.Click          += (_,       _) => Safe(_goldenCanvas.FitImage);
            _goldenActual.Click       += (_,       _) => Safe(_goldenCanvas.ActualSize);
            _wholeRoi.Click           += (_,       _) => Safe(() => SetRoi(new Roi(0, 0, _width, _height)));
            _roiFit.Click             += (_,       _) => Safe(_roiCanvas.FitImage);
            _roiActual.Click          += (_,       _) => Safe(_roiCanvas.ActualSize);
            _trainGoodRowBrowse.Click += (_,       _) => Safe(() => SelectFolder("訓練良品",  _trainGood, InvalidateTraining));
            _trainBadRowBrowse.Click  += (_,       _) => Safe(() => SelectFolder("訓練不良品", _trainBad,  InvalidateTraining));
            _train.Click              += async (_, _) => await RunOperation(TrainAsync);
            _restoreSuggestion.Click  += (_,       _) => Safe(ApplySuggestion);
            _validGoodRowBrowse.Click += (_,       _) => Safe(() => SelectFolder("驗證良品",  _validGood, InvalidateValidation));
            _validBadRowBrowse.Click  += (_,       _) => Safe(() => SelectFolder("驗證不良品", _validBad,  InvalidateValidation));
            _validate.Click           += async (_, _) => await RunOperation(ValidateAsync);
            _kind.Items.AddRange(ToolKind.Bright, ToolKind.Dark, ToolKind.GoldenDifference);
            _kind.SelectedItem      = ToolKind.GoldenDifference;
            _alignment.SelectedItem = AlignmentMode.Fixed;

            _kind.SelectedIndexChanged += (_, _) =>
            {
                if((ToolKind)_kind.SelectedItem! != ToolKind.GoldenDifference)
                {
                    _alignment.SelectedItem = AlignmentMode.Fixed;
                }
                _alignment.Enabled = (ToolKind)_kind.SelectedItem! == ToolKind.GoldenDifference;
                InvalidateTraining();
            };
            _alignment.SelectedIndexChanged += (_, _) => InvalidateTraining();
            _initial.Changed                += InvalidateTraining;
            _manual.Changed                 += InvalidateValidation;
            _roiCanvas.RegionDrawn          += (_, region) => SetRoi(region);
            _ack.CheckedChanged             += (_, _) => UpdateNavigation();

            _back.Click += (_, _) =>
            {
                if(_operation is null && _step > 0)
                {
                    ShowStep(_step - 1);
                }
            };
            _next.Click   += (_, _) => Safe(Next);
            _cancel.Click += (_, _) => Close();
            _stop.Click   += (_, _) => RequestStop();
            ShowStep(0);
            DialogSizing.FitToWorkingArea(this);
        }

        internal Recipe? RecipeResult { get; private set; }
        internal byte[]? GoldenResult { get; private set; }

        private int SessionSampleCount { get => _usedTraining.Count + _usedValidation.Count + _usedGolden.Count; }

        private void Next()
        {
            if(_operation is not null)
            {
                return;
            }

            switch(_step)
            {
                case 0:
                    if(string.IsNullOrWhiteSpace(_product.Text))
                    {
                        throw new InvalidOperationException("請輸入產品名稱。");
                    }

                    if(_golden is null)
                    {
                        throw new InvalidOperationException("請載入標準樣本。");
                    }
                    break;
                case 1:
                    EnsureTool(_initial);
                    break;
                case 2:
                    if(_training?.Best is null)
                    {
                        throw new InvalidOperationException("請先完成參數建議；必須至少有一個無檢測錯誤的候選值。");
                    }

                    if(!_manualInitialized)
                    {
                        ApplySuggestion();
                    }
                    break;
                case 3:
                    EnsureTool(_manual);
                    break;
                case 4:
                    if(_validation is null || _validation.Errors != 0)
                    {
                        throw new InvalidOperationException("請完成獨立驗證，並排除所有檢測錯誤。");
                    }
                    break;
                case 5:
                    if(!_ack.Checked || _training?.Best is null || _validation is null || _validation.Errors != 0)
                    {
                        throw new InvalidOperationException("請確認有效的驗證結果並勾選同意。");
                    }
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
            _step         = step;
            _heading.Text = Steps[step] + $"   ({step + 1}/{Steps.Length})";

            for(int i = 0; i < _pages.Count; i++)
                _pages[i].Visible = i == step;
            _pages[step].BringToFront();
            _status.Text = "";

            if(step == 5)
            {
                BuildReview();
            }
            UpdateNavigation();
        }

        private void UpdateNavigation()
        {
            bool idle = _operation is null;
            _body.Enabled = idle;
            _back.Enabled = idle && _step > 0;
            _next.Enabled = idle && (_step < 5 || _ack.Checked);
            _next.Text    = _step == 5 ? "建立草稿" : "下一步";
            _stop.Enabled = !idle;
        }

        private void SetRoi(Roi roi)
        {
            if(_operation is not null || !roi.Fits(_width, _height))
            {
                return;
            }
            _roi                        = roi;
            _roiCanvas.InspectionRegion = roi;
            _roiInfo.Text               = $"ROI：X={roi.X}, Y={roi.Y}, {roi.Width}×{roi.Height}";
            InvalidateTraining();
        }

        /// <summary>保留原始標準樣本 bytes，並以選定校正準備畫布預覽影像。</summary>
        private async Task LoadGoldenAsync(CancellationToken token, IProgress<string> progress)
        {
            using var dialog = new OpenFileDialog { Filter = "影像檔案|*.png;*.bmp;*.jpg;*.jpeg;*.pgm;*.ppm", CheckFileExists = true };

            if(dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            string path = dialog.FileName;

            var loaded = await Task.Run(() =>
            {
                progress.Report("正在解碼標準樣本…");
                token.ThrowIfCancellationRequested();
                var       bytes     = Runtime.ReadImageBytes(path);
                using var image     = NativeInspector.Open(bytes);
                var       reference = _calibration is null ? null : new CalibrationReference(_calibration.Id, _calibration.Version);
                using var prepared  = _calibration is null ? null : Runtime.PrepareFrame(reference, _calibration, image, DateTimeOffset.UtcNow);
                var       preview   = NativeInspector.Preview(prepared ?? image);

                try
                {
                    token.ThrowIfCancellationRequested();

                    // One bitmap per canvas, transferred to each canvas after this operation completes.
                    var roiPreview = new Bitmap(preview);
                    return (Bytes: bytes, Hash: SampleTrainer.Hash(bytes), image.Width, image.Height, image.BitDepth, Preview: preview, RoiPreview: roiPreview);
                }
                catch
                {
                    preview.Dispose();
                    throw;
                }
            }, token);

            try
            {
                token.ThrowIfCancellationRequested();

                if(_usedTraining.Contains(loaded.Hash) || _usedValidation.Contains(loaded.Hash))
                {
                    throw new InvalidDataException("此影像已用於訓練或驗證，不可再當作標準樣本。");
                }

                if(!_usedGolden.Contains(loaded.Hash) && SessionSampleCount >= MaxSessionSamples)
                {
                    throw new InvalidOperationException("本次設定的樣本總數已達上限，請重新啟動精靈並準備獨立樣本。");
                }
                _usedGolden.Add(loaded.Hash);
            }
            catch
            {
                loaded.Preview.Dispose();
                loaded.RoiPreview.Dispose();
                throw;
            }
            _golden          = loaded.Bytes;
            _goldenHash      = loaded.Hash;
            _width           = loaded.Width;
            _height          = loaded.Height;
            _bitDepth        = loaded.BitDepth;
            _goldenInfo.Text = $"{Path.GetFileName(path)} · {_width}×{_height} · {_bitDepth}-bit";
            _goldenCanvas.SetImage(loaded.Preview);
            _roiCanvas.SetImage(loaded.RoiPreview);
            _roi                        = null;
            _roiCanvas.InspectionRegion = null;
            _roiInfo.Text               = "請在影像上拖曳矩形";
            _updating                   = true;

            try
            {
                _initial.SetDepth(_bitDepth);
                _manual.SetDepth(_bitDepth);
            }
            finally
            {
                _updating = false;
            }
            InvalidateTraining();
            _status.Text = "標準樣本已載入";
        }

        private InspectionTool EnsureTool(Parameters parameters)
        {
            if(_golden is null || _roi is not { } roi || !roi.Fits(_width, _height))
            {
                throw new InvalidOperationException("請先載入標準樣本並設定有效 ROI。");
            }

            if(parameters.MaxCount != -1 && parameters.MaxCount < parameters.MinCount)
            {
                throw new InvalidOperationException("最多件數必須為 -1 或不小於最少件數。");
            }
            return new InspectionTool(_toolId, "缺陷檢測", (ToolKind)_kind.SelectedItem!, true, roi, parameters.Threshold, parameters.MinArea, parameters.MinCount, parameters.MaxCount, -1, (AlignmentMode)_alignment.SelectedItem!, Morphology.None, 3);
        }

        /// <summary>依精靈目前輸入建立帶有選擇性校正參照的草稿配方。</summary>
        private Recipe BuildRecipe(Parameters parameters) => new(_recipeId, 1, _product.Text.Trim(), _part.Text.Trim(), [EnsureTool(parameters)]) { CalibrationReference = _calibration is null ? null : new CalibrationReference(_calibration.Id, _calibration.Version) };

        /// <summary>建立供訓練與驗證共用的配方及解析校正快照。</summary>
        private PublishedRecipe? CreateTrainingSnapshot(Recipe recipe, byte[] golden) => _calibration is null ? null : RecipeRepository.CreatePreview(recipe, golden) with { Calibration = _calibration };

        private void InvalidateTraining()
        {
            if(_updating)
            {
                return;
            }
            _training          = null;
            _manualInitialized = false;
            _trainingReport.Clear();
            _manualInfo.Text = "建議尚未產生";
            InvalidateValidation();
        }

        private void InvalidateValidation()
        {
            if(_updating)
            {
                return;
            }
            _validation = null;
            _validationReport.Clear();
            _review.Clear();
            _ack.Checked = false;
        }

        /// <summary>使用同一校正快照準備訓練標準樣本與每張訓練候選影像。</summary>
        private async Task TrainAsync(CancellationToken token, IProgress<string> progress)
        {
            var recipe = BuildRecipe(_initial);
            RecipeRepository.Validate(recipe, _golden, true);
            var    tool     = recipe.Tools[0];
            string good     = RequiredFolder(_trainGood);
            string bad      = RequiredFolder(_trainBad);
            var    excluded = _usedValidation.Concat(_usedGolden).ToArray();
            var    golden   = _golden!;
            int    depth    = _bitDepth;
            InvalidateTraining();
            var dataset = await Task.Run(() => SampleTrainer.ReadDataset(good, bad, excluded, token, progress), token);
            token.ThrowIfCancellationRequested();
            ReserveSamples(_usedTraining, dataset);
            var trainingRecipe = CreateTrainingSnapshot(recipe, golden);
            var result         = await Task.Run(() => SampleTrainer.Train(dataset, golden, tool, depth, token, progress, trainingRecipe), token);
            token.ThrowIfCancellationRequested();
            _training            = result;
            _trainingReport.Text = FormatTraining(result);
            _status.Text         = result.Best is null ? "無可用建議，請排除樣本或檢測錯誤。" : "參數搜尋完成";
        }

        private void ApplySuggestion()
        {
            var best = _training?.Best ?? throw new InvalidOperationException("請先完成參數建議。");
            _updating = true;

            try
            {
                _manual.CopyFrom(_initial, best.Threshold);
            }
            finally
            {
                _updating = false;
            }
            _manualInitialized = true;
            _manualInfo.Text   = $"建議門檻 {best.Threshold}；訓練良品 {_training!.Dataset.Good} 張／不良品 {_training.Dataset.Bad} 張。";
            InvalidateValidation();
        }

        /// <summary>使用同一校正快照準備驗證標準樣本與每張獨立驗證影像。</summary>
        private async Task ValidateAsync(CancellationToken token, IProgress<string> progress)
        {
            if(_training?.Best is null || !_manualInitialized)
            {
                throw new InvalidOperationException("請先完成參數建議與手動設定。");
            }
            var recipe = BuildRecipe(_manual);
            RecipeRepository.Validate(recipe, _golden, true);
            var    tool = recipe.Tools[0];
            string good = RequiredFolder(_validGood);
            string bad  = RequiredFolder(_validBad);

            if(_validation is not null)
            {
                _status.Text = "目前參數已有驗證結果；如要再次驗證，請更換獨立資料夾。";
                return;
            }
            var excluded       = _usedTraining.Concat(_usedValidation).Concat(_usedGolden).ToArray();
            var golden         = _golden!;
            var trainingRecipe = CreateTrainingSnapshot(recipe, golden);
            var dataset        = await Task.Run(() => SampleTrainer.ReadDataset(good, bad, excluded, token, progress), token);
            token.ThrowIfCancellationRequested();

            // Reserve every inspected validation sample before starting. A canceled/partial run cannot
            // be reused as fresh holdout data and cannot leak into subsequent training.
            ReserveSamples(_usedValidation, dataset);
            var score = await Task.Run(() => SampleTrainer.Validate(dataset, golden, tool, token, progress, trainingRecipe), token);
            token.ThrowIfCancellationRequested();
            _validation            = score;
            _validationReport.Text = FormatScore(score);
            _status.Text           = score.Errors == 0 ? "獨立驗證完成，請檢查誤放行與誤剔除數。" : "驗證有錯誤，請使用新的有效樣本重新驗證。";
        }

        private void BuildReview()
        {
            var recipe   = BuildRecipe(_manual);
            var t        = recipe.Tools[0];
            var r        = t.Region!;
            var training = _training!.Best!;
            _ack.Checked = false;
            _review.Text = string.Join(Environment.NewLine, $"產品：{recipe.Product}", $"料號：{recipe.PartNumber}", $"標準影像：{_goldenInfo.Text}", $"標準影像 SHA-256：{_goldenHash}", $"檢測方式：{t.Kind} / {t.Alignment}", $"ROI：{r.X}, {r.Y}, {r.Width}×{r.Height}", $"門檻：{t.Threshold}（訓練建議 {training.Threshold}）", $"最小面積：{t.MinArea} px²；允收件數：{t.MinCount} 至 {(t.MaxCount == -1 ? "不限" : t.MaxCount.ToString())}", "", "訓練建議（使用初始面積及件數）", FormatScore(training), "", "最終參數的獨立驗證", FormatScore(_validation!), _validation!.BadAccepted > 0 ? "警示：驗證仍有不良品誤放行，應改善參數與樣本後再發布量產。" : "目前驗證未觀察到誤放行；這不保證真實量產誤放行率為零。", "此精靈只建立草稿，未發布任何版本。");
        }

        private void ReserveSamples(HashSet<string> target, SampleTrainer.Dataset dataset)
        {
            int additional = dataset.Samples.Count(sample => !target.Contains(sample.Hash));

            if(SessionSampleCount + additional > MaxSessionSamples)
            {
                throw new InvalidOperationException("本次設定的樣本總數已達上限，請重新啟動精靈並準備獨立樣本。");
            }

            foreach(var sample in dataset.Samples)
                target.Add(sample.Hash);
        }

        private static string FormatTraining(SampleTrainer.TrainingResult result)
        {
            var lines = new List<string> { $"訓練樣本：良品 {result.Dataset.Good} 張／不良品 {result.Dataset.Bad} 張", $"候選門檻：{result.Scores.Length} 個；優先最低誤放行，再最低誤剔除；有錯誤的候選值不採用。", "門檻\t誤放行\t誤剔除\t錯誤" };

            foreach(var score in result.Scores)
                lines.Add($"{score.Threshold}\t{score.BadAccepted}\t{score.GoodRejected}\t{score.Errors}");
            lines.Add("");

            if(result.Best is { } best)
            {
                lines.Add("建議結果");
                lines.Add(FormatScore(best));
            }
            else
            {
                lines.Add("無建議：所有候選門檻均有檢測錯誤。");
            }

            foreach(var score in result.Scores.Where(x => x.Errors != 0))
            {
                lines.Add($"門檻 {score.Threshold} 錯誤（最多顯示 12 筆）：");
                lines.AddRange(score.ErrorDetails);
            }
            return string.Join(Environment.NewLine, lines);
        }

        private static string FormatScore(SampleTrainer.Score score) => string.Join(Environment.NewLine, $"門檻：{score.Threshold}；良品 {score.GoodCount} 張／不良品 {score.BadCount} 張", "實際類別\t判 OK\t判 NG\t錯誤", $"良品\t{score.GoodAccepted}\t{score.GoodRejected}\t{score.GoodErrors}", $"不良品\t{score.BadAccepted}\t{score.BadRejected}\t{score.BadErrors}", $"誤放行：{score.BadAccepted}/{score.BadCount}；誤剔除：{score.GoodRejected}/{score.GoodCount}；檢測錯誤：{score.Errors}", score.Errors > 0 ? "錯誤未計為正確判定；最多顯示 12 筆：" : "", string.Join(Environment.NewLine, score.ErrorDetails));

        private async Task RunOperation(Func<CancellationToken, IProgress<string>, Task> action)
        {
            if(_operation is not null)
            {
                return;
            }
            using var cts = new CancellationTokenSource();
            _operation = cts;
            UpdateNavigation();

            var progress = new Progress<string>(message =>
            {
                if(ReferenceEquals(_operation, cts) && !cts.IsCancellationRequested)
                {
                    _status.Text = message;
                }
            });

            try
            {
                await action(cts.Token, progress);
            }
            catch(OperationCanceledException) when(cts.IsCancellationRequested)
            {
                _status.Text = "作業已停止。已使用的驗證樣本不能再用於獨立驗證。";
            }
            catch(Exception ex)
            {
                ShowError(ex);
            }
            finally
            {
                _operation = null;
                UpdateNavigation();

                if(_closeRequested && !IsDisposed)
                {
                    BeginInvoke(Close);
                }
            }
        }

        private void RequestStop()
        {
            _operation?.Cancel();
            _stop.Enabled = false;
            _status.Text  = "正在停止；目前原生檢測返回後才會結束。";
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if(_operation is not null)
            {
                e.Cancel        = true;
                _closeRequested = true;
                RequestStop();
            }

            if(DialogResult != DialogResult.OK)
            {
                RecipeResult = null;
                GoldenResult = null;
            }
            base.OnFormClosing(e);
        }

        private void Safe(Action action)
        {
            try
            {
                action();
            }
            catch(Exception ex)
            {
                ShowError(ex);
            }
        }

        private void ShowError(Exception ex)
        {
            _status.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "快速設定", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void SelectFolder(string label, TextBox target, Action changed)
        {
            using FolderBrowserDialog dialog = new() { Description = label };

            if(Directory.Exists(target.Text))
            {
                dialog.SelectedPath = target.Text;
            }

            if(dialog.ShowDialog(this) != DialogResult.OK || string.Equals(target.Text, dialog.SelectedPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            target.Text = dialog.SelectedPath;
            changed();
        }

        private static string RequiredFolder(TextBox box) => Directory.Exists(box.Text) ? box.Text : throw new InvalidOperationException("請選擇有效的良品與不良品資料夾。");

        private sealed class Parameters
        {
            private readonly NumericUpDown _maxCount;
            private readonly NumericUpDown _minArea;
            private readonly NumericUpDown _minCount;
            private readonly NumericUpDown _threshold;

            internal Parameters(NumericUpDown threshold, NumericUpDown minArea, NumericUpDown minCount, NumericUpDown maxCount)
            {
                _threshold = threshold;
                _minArea   = minArea;
                _minCount  = minCount;
                _maxCount  = maxCount;

                foreach(NumericUpDown control in new[] { _threshold, _minArea, _minCount, _maxCount })
                {
                    control.ValueChanged += (_, _) => Changed?.Invoke();
                }
            }

            internal int           Threshold { get => (int)_threshold.Value; }
            internal int           MinArea   { get => (int)_minArea.Value; }
            internal int           MinCount  { get => (int)_minCount.Value; }
            internal int           MaxCount  { get => (int)_maxCount.Value; }
            internal event Action? Changed;

            internal void SetDepth(int depth)
            {
                int maximum = depth == 16 ? 65535 : 255;

                if(_threshold.Maximum == maximum)
                {
                    return;
                }
                _threshold.Maximum = maximum;
                _threshold.Value   = maximum / 2 + 1;
            }

            internal void CopyFrom(Parameters other, int threshold)
            {
                _threshold.Maximum = other._threshold.Maximum;
                _threshold.Value   = threshold;
                _minArea.Value     = other.MinArea;
                _minCount.Value    = other.MinCount;
                _maxCount.Value    = other.MaxCount;
            }
        }
    }
}
