using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;

namespace VisionPro
{
    internal sealed partial class CalibrationDialog : Form
    {
        private readonly string                   _actor;
        private readonly bool                     _allowRecipeBinding;
        private readonly Func<bool>               _authorized;
        private readonly CalibrationRepository    _repository;
        private          bool                     _closeRequested;
        private          CalibrationFit?          _fit;
        private          CancellationTokenSource? _operation;
        private          string[]                 _paths = [];
        private          bool                     _refreshing;

        internal CalibrationDialog(string dataRoot, string actor, Func<bool>? authorized = null, bool allowRecipeBinding = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(actor);
            _repository         = new CalibrationRepository(Path.Combine(dataRoot, "Calibration"));
            _actor              = actor;
            _authorized         = authorized ?? (() => true);
            _allowRecipeBinding = allowRecipeBinding;
            InitializeComponent();
            DialogSizing.FitToWorkingArea(this);
            _knownLength.AccessibleName    = _knownLengthLabel.Text;
            _measuredPixels.AccessibleName = _measuredPixelsLabel.Text;
            _scaleNote.AccessibleName      = _scaleNoteLabel.Text;
            _originX.AccessibleName        = _originXLabel.Text;
            _originY.AccessibleName        = _originYLabel.Text;
            _fixtureNote.AccessibleName    = _fixtureNoteLabel.Text;
            var resources = new ComponentResourceManager(typeof(CalibrationDialog));

            for(int i = 0; i < 4; i++)
                _boardKind.Items.Add(resources.GetString($"BoardKind{i}") ?? throw new InvalidDataException("缺少校正板資源。"));

            for(int i = 0; i < 16; i++)
                _dictionary.Items.Add(DictionaryName(i));
            _boardKind.SelectedIndex         =  0;
            _dictionary.SelectedIndex        =  0;
            _boardKind.SelectedIndexChanged  += (_, _) => InvalidateFit();
            _marker.ValueChanged             += (_, _) => InvalidateFit();
            _dictionary.SelectedIndexChanged += (_, _) => InvalidateFit();
            _apply.Visible                   =  _detach.Visible = allowRecipeBinding;

            _apply.Click += async (_, _) =>
            {
                if(SelectedVersion is not { } selected)
                {
                    return;
                }
                CalibrationVersion? chosen = null;

                await RunAsync(async (token, _) =>
                {
                    var verified = await Task.Run(() => _repository.Load(selected.Id, selected.Version), token);
                    token.ThrowIfCancellationRequested();
                    var now = DateTimeOffset.UtcNow;

                    if(now < verified.CreatedUtc || now >= verified.ExpiresUtc)
                    {
                        throw new InvalidOperationException("所選校正尚未生效或已過期。");
                    }

                    if(!_authorized())
                    {
                        throw new UnauthorizedAccessException("校正權限已失效。");
                    }
                    chosen = verified;
                });

                if(chosen is not null && !IsDisposed && !_closeRequested)
                {
                    RecipeCalibration = chosen;
                    DialogResult      = DialogResult.OK;
                }
            };

            _detach.Click += (_, _) =>
            {
                if(!_authorized())
                {
                    SetStatus("校正操作權限已失效。", true);
                    return;
                }
                RecipeCalibration = null;
                DialogResult      = DialogResult.OK;
            };
            _select.Click                  += (_,       _) => SelectFiles();
            _solve.Click                   += async (_, _) => await SolveAsync();
            _publish.Click                 += async (_, _) => await PublishAsync();
            _preview.Click                 += async (_, _) => await PreviewAsync();
            _corners.Click                 += async (_, _) => await PreviewCornersAsync();
            _stop.Click                    += (_,       _) => _operation?.Cancel();
            _close.Click                   += (_,       _) => Close();
            _columns.ValueChanged          += (_,       _) => InvalidateFit();
            _rows.ValueChanged             += (_,       _) => InvalidateFit();
            _square.ValueChanged           += (_,       _) => InvalidateFit();
            _versions.SelectedIndexChanged += (_,       _) => ShowVersion();
            _files.SelectionChanged        += (_,       _) => UpdateControls();

            Shown += async (_, _) => await RunAsync(async (token, _) =>
            {
                var versions = await Task.Run(_repository.List, token);
                FillVersions(versions, null);
            });
            UpdateControls();
        }

        internal CalibrationVersion? RecipeCalibration { get; private set; }

        private CalibrationVersion? SelectedVersion { get => (_versions.SelectedItem as Choice)?.Value; }

        private void SelectFiles()
        {
            using var dialog = new OpenFileDialog { Title = "選擇不同傾角及距離的棋盤影像（5–100 張）", Filter = "影像檔案|*.png;*.bmp;*.jpg;*.jpeg;*.pgm;*.ppm|所有檔案|*.*", Multiselect = true, CheckFileExists = true };

            if(dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            if(dialog.FileNames.Length is < 5 or > NativeCalibration.MaximumViews)
            {
                SetStatus("請選擇 5–100 張校正板影像。", true);
                return;
            }
            _paths = dialog.FileNames;
            InvalidateFit();
            SetStatus($"已選取 {_paths.Length} 張影像；尚未求解。");
        }

        private void InvalidateFit()
        {
            _fit = null;
            _files.Rows.Clear();

            foreach(string path in _paths)
                _files.Rows.Add(Path.GetFileName(path), "—", "—");
            _canvas.SetImage(null);
            _modelInfo.Clear();
            UpdateControls();
        }

        private async Task SolveAsync()
        {
            InvalidateFit();
            int      cols       = (int)_columns.Value, rows = (int)_rows.Value;
            double   square     = (double)_square.Value;
            var      kind       = (CalibrationBoardKind)_boardKind.SelectedIndex;
            double   marker     = kind == CalibrationBoardKind.Charuco ? (double)_marker.Value : 0;
            int      dictionary = kind == CalibrationBoardKind.Charuco ? _dictionary.SelectedIndex : -1;
            string[] paths      = _paths.ToArray();

            await RunAsync(async (token, progress) =>
            {
                var fit = await Task.Run(() => NativeCalibration.SolveFiles(paths, cols, rows, square, kind, marker, dictionary, token, progress), token);
                token.ThrowIfCancellationRequested();
                _fit = fit;
                _files.Rows.Clear();

                for(int i = 0; i < fit.Captures.Length; i++)
                    _files.Rows.Add(Path.GetFileName(fit.Captures[i].Path), fit.Captures[i].Corners.Length, fit.Model.ViewErrors[i].ToString("F4", CultureInfo.InvariantCulture));
                _modelInfo.Text = Describe(fit.Model);
                SetStatus("求解完成。請檢查逐張角點與 RMS，再發布；重投影誤差不代表實際量測精度。");
            });
        }

        private async Task PreviewCornersAsync()
        {
            if(_fit is not { } fit || _files.CurrentRow is not { Index: >= 0 } selected || selected.Index >= fit.Captures.Length)
            {
                return;
            }
            var capture = fit.Captures[selected.Index];

            await RunAsync(async (token, _) =>
            {
                var bitmap = await Task.Run(() =>
                {
                    byte[] bytes = NativeCalibration.ReadImage(capture.Path);

                    if(Convert.ToHexString(SHA256.HashData(bytes)) != capture.Sha256)
                    {
                        throw new InvalidDataException("來源影像已修改，請重新求解。");
                    }
                    using var image   = NativeInspector.Open(bytes);
                    using var overlay = NativeCalibration.Draw(image, fit.Model.Columns, fit.Model.Rows, capture.Corners);
                    token.ThrowIfCancellationRequested();
                    return NativeInspector.Preview(overlay);
                }, token);

                if(token.IsCancellationRequested)
                {
                    bitmap.Dispose();
                    token.ThrowIfCancellationRequested();
                }
                _canvas.SetImage(bitmap);
                SetStatus($"已顯示實際角點：{Path.GetFileName(capture.Path)}");
            });
        }

        private async Task PublishAsync()
        {
            if(_fit is not { } fit)
            {
                return;
            }
            string name = _name.Text.Trim();

            if(string.IsNullOrWhiteSpace(name))
            {
                SetStatus("請輸入校正名稱。", true);
                return;
            }
            MetricScale?  metricScale;
            FixtureFrame? fixtureFrame;

            try
            {
                metricScale  = ReadMetricScale(_knownLength.Text, _measuredPixels.Text, _scaleNote.Text);
                fixtureFrame = ReadFixtureFrame(_originX.Text, _originY.Text, _fixtureNote.Text);
            }
            catch(InvalidDataException error)
            {
                SetStatus(error.Message, true);
                return;
            }
            double limit = (double)_rmsLimit.Value;

            if(fit.Model.Rms > limit || fit.Model.ViewErrors.Any(error => error > limit))
            {
                SetStatus("整體或逐張重投影 RMS 超過您設定的像素上限，不能發布。", true);
                return;
            }
            Guid id = _newVersion.Checked && SelectedVersion is { } previous ? previous.Id : Guid.NewGuid();

            if(_newVersion.Checked && SelectedVersion is null)
            {
                SetStatus("請先選取既有校正版本。", true);
                return;
            }
            int validityDays = (int)_days.Value;

            await RunAsync(async (token, _) =>
            {
                token.ThrowIfCancellationRequested();

                if(!_authorized())
                {
                    throw new UnauthorizedAccessException("校正發布權限已失效。");
                }
                var now = DateTimeOffset.UtcNow;

                // The immutable commit is intentionally not interrupted after it starts.
                CalibrationVersion result   = await Task.Run(() => _repository.Publish(id, name, _actor, now, now.AddDays(validityDays), fit.Model, fit.Samples, metricScale, fixtureFrame), CancellationToken.None);
                var                versions = await Task.Run(_repository.List);
                FillVersions(versions, result);
                SetStatus($"已發布 {result.Name} v{result.Version}；有效至 {result.ExpiresUtc.ToLocalTime():yyyy-MM-dd HH:mm}。");
            });
        }

        private async Task PreviewAsync()
        {
            if(SelectedVersion is not { } version)
            {
                return;
            }
            using var dialog = new OpenFileDialog { Title = "選擇與校正版本同解析度的 8-bit 影像", Filter = "影像檔案|*.png;*.bmp;*.jpg;*.jpeg;*.pgm;*.ppm|所有檔案|*.*", CheckFileExists = true };

            if(dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            string path = dialog.FileName;

            await RunAsync(async (token, _) =>
            {
                Bitmap bitmap = await Task.Run(() =>
                {
                    // Reload and verify the immutable file before applying it.
                    var       saved     = _repository.Load(version.Id, version.Version);
                    using var image     = NativeInspector.Open(NativeCalibration.ReadImage(path));
                    using var corrected = saved.Undistort(image, DateTimeOffset.UtcNow);
                    token.ThrowIfCancellationRequested();
                    return NativeInspector.Preview(corrected);
                }, token);

                if(token.IsCancellationRequested)
                {
                    bitmap.Dispose();
                    token.ThrowIfCancellationRequested();
                }
                _canvas.SetImage(bitmap);
                SetStatus($"已以 {version.Name} v{version.Version} 去畸變預覽（不修改原圖）。");
            });
        }

        private void FillVersions(IReadOnlyList<CalibrationVersion> versions, CalibrationVersion? select)
        {
            _refreshing = true;

            try
            {
                _versions.Items.Clear();

                foreach(var item in versions)
                {
                    int index = _versions.Items.Add(new Choice(item));

                    if(select?.Id == item.Id && select.Version == item.Version)
                    {
                        _versions.SelectedIndex = index;
                    }
                }

                if(_versions.SelectedIndex < 0 && _versions.Items.Count > 0)
                {
                    _versions.SelectedIndex = 0;
                }
            }
            finally
            {
                _refreshing = false;
            }
            ShowVersion();
        }

        private void ShowVersion()
        {
            if(_refreshing)
            {
                return;
            }

            if(SelectedVersion is { } version)
            {
                string expiration = DateTimeOffset.UtcNow >= version.ExpiresUtc ? "已過期" : "有效期內";
                _versionInfo.Text    = $"{version.Name} / v{version.Version} / {expiration}\r\n" + $"建立：{version.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}　到期：{version.ExpiresUtc.ToLocalTime():yyyy-MM-dd HH:mm}\r\n" + $"尺度：{version.MetricScale?.MillimetersPerPixel.ToString("G17", CultureInfo.InvariantCulture) ?? "未設定"} mm/px\r\n" + $"治具原點：{version.FixtureFrame?.OriginXPixels.ToString("G17", CultureInfo.InvariantCulture) ?? "未設定"} / {version.FixtureFrame?.OriginYPixels.ToString("G17", CultureInfo.InvariantCulture) ?? "未設定"} px\r\n" + Describe(version.Model) + "\r\n" + string.Join("\r\n", version.Samples.Select(s => $"{s.FileName}：{s.ErrorPx.ToString("F4", CultureInfo.InvariantCulture)} px"));
                _knownLength.Text    = version.MetricScale?.KnownLengthMillimeters.ToString("G17", CultureInfo.InvariantCulture) ?? "";
                _measuredPixels.Text = version.MetricScale?.MeasuredLengthPixels.ToString("G17", CultureInfo.InvariantCulture)   ?? "";
                _scaleNote.Text      = version.MetricScale?.Note                                                                 ?? "";
                _originX.Text        = version.FixtureFrame?.OriginXPixels.ToString("G17", CultureInfo.InvariantCulture)         ?? "";
                _originY.Text        = version.FixtureFrame?.OriginYPixels.ToString("G17", CultureInfo.InvariantCulture)         ?? "";
                _fixtureNote.Text    = version.FixtureFrame?.Note                                                                ?? "";
            }
            else
            {
                _versionInfo.Clear();
                _knownLength.Clear();
                _measuredPixels.Clear();
                _scaleNote.Clear();
                _originX.Clear();
                _originY.Clear();
                _fixtureNote.Clear();
            }
            UpdateControls();
        }

        private static string DictionaryName(int dictionary)
        {
            int   bits   = 4 + dictionary / 4;
            int[] counts = [50, 100, 250, 1000];
            return $"DICT_{bits}X{bits}_{counts[dictionary % 4]}";
        }

        private static string Describe(CalibrationModel model) => $"{model.Width} × {model.Height} / {model.BoardKind} / 特徵點 {model.Columns} × {model.Rows} / 格距 {model.SquareMillimeters:G} mm\r\n" + (model.BoardKind == CalibrationBoardKind.Charuco ? $"ChArUco 格數 {model.Columns + 1} × {model.Rows + 1} / marker {model.MarkerMillimeters:G} mm / {DictionaryName(model.Dictionary)}\r\n" : "") + $"整體 RMS：{model.Rms:F4} px / 最大逐張 RMS：{model.ViewErrors.Max():F4} px\r\n" + $"fx={model.Matrix[0]:F3}, fy={model.Matrix[4]:F3}, cx={model.Matrix[2]:F3}, cy={model.Matrix[5]:F3}\r\n" + "畸變 k1,k2,p1,p2,k3：" + string.Join(", ", model.Distortion.Select(d => d.ToString("G6", CultureInfo.InvariantCulture)));

        private async Task RunAsync(Func<CancellationToken, IProgress<string>, Task> action)
        {
            if(_operation is not null)
            {
                return;
            }
            using var operation = new CancellationTokenSource();
            _operation = operation;
            UpdateControls();

            try
            {
                if(!_authorized())
                {
                    throw new UnauthorizedAccessException("校正操作權限已失效。");
                }

                var progress = new Progress<string>(message =>
                {
                    if(ReferenceEquals(_operation, operation))
                    {
                        SetStatus(message);
                    }
                });
                await action(operation.Token, progress);
            }
            catch(OperationCanceledException)
            {
                SetStatus("作業已取消。");
            }
            catch(Exception ex)
            {
                SetStatus(ex.Message, true);
            }
            finally
            {
                _operation = null;
                UpdateControls();

                if(_closeRequested)
                {
                    Close();
                }
            }
        }

        private void SetStatus(string message, bool error = false)
        {
            _status.Text      = message;
            _status.ForeColor = error ? Color.Firebrick : Color.DarkSlateGray;
        }

        private void UpdateControls()
        {
            bool idle                               = _operation is null;
            _select.Enabled      = _columns.Enabled = _rows.Enabled = _square.Enabled = _name.Enabled = _days.Enabled = _rmsLimit.Enabled = _versions.Enabled = _newVersion.Enabled = idle;
            _boardKind.Enabled   = idle;
            _knownLength.Enabled = _measuredPixels.Enabled = _scaleNote.Enabled = _originX.Enabled = _originY.Enabled = _fixtureNote.Enabled = idle;
            bool charuco                                   = _boardKind.SelectedIndex == (int)CalibrationBoardKind.Charuco;
            _marker.Enabled  = _dictionary.Enabled         = idle && charuco;
            _solve.Enabled   = idle                && _paths.Length >= 5;
            _publish.Enabled = idle                && _fit is not null;
            _corners.Enabled = idle                && _fit is not null && _files.CurrentRow is not null;
            _preview.Enabled = idle                && SelectedVersion is not null;
            _apply.Enabled   = _allowRecipeBinding && idle && SelectedVersion is not null;
            _detach.Enabled  = _allowRecipeBinding && idle;
            _stop.Enabled    = !idle;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if(_operation is not null)
            {
                e.Cancel        = true;
                _closeRequested = true;
                _operation.Cancel();
                SetStatus("等待目前原生呼叫或檔案交易結束，再關閉。");
            }
            base.OnFormClosing(e);
        }

        /// <summary>以純文字輸入解析標件尺度，並驗證公制長度及比例界線。</summary>
        internal static MetricScale? ReadMetricScale(string knownLengthText, string measuredPixelsText, string? noteText)
        {
            bool knownEmpty  = string.IsNullOrWhiteSpace(knownLengthText);
            bool pixelsEmpty = string.IsNullOrWhiteSpace(measuredPixelsText);

            if(knownEmpty && pixelsEmpty)
            {
                if(!string.IsNullOrWhiteSpace(noteText))
                {
                    throw new InvalidDataException("未啟用尺度時不可單獨填寫尺度備註。");
                }
                return null;
            }

            if(knownEmpty || pixelsEmpty)
            {
                throw new InvalidDataException("啟用公制尺度時，標件長度與實測像素長度都必須填寫。");
            }
            double  known  = ParseNumber(knownLengthText,    "標件長度");
            double  pixels = ParseNumber(measuredPixelsText, "實測長度");
            string? note   = string.IsNullOrWhiteSpace(noteText) ? null : noteText.Trim();
            var     metric = new MetricScale(known / pixels, known, pixels, note);

            if(CalibrationRepository.MetricScaleValidationError(metric) is { } error)
            {
                throw new InvalidDataException(error);
            }
            return metric;
        }

        /// <summary>以純文字輸入解析治具像素原點，並驗證有限值與座標界線。</summary>
        internal static FixtureFrame? ReadFixtureFrame(string originXText, string originYText, string? noteText)
        {
            bool xEmpty = string.IsNullOrWhiteSpace(originXText);
            bool yEmpty = string.IsNullOrWhiteSpace(originYText);

            if(xEmpty && yEmpty)
            {
                if(!string.IsNullOrWhiteSpace(noteText))
                {
                    throw new InvalidDataException("未啟用治具座標時不可單獨填寫治具備註。");
                }
                return null;
            }

            if(xEmpty || yEmpty)
            {
                throw new InvalidDataException("啟用治具座標時，原點 X 與 Y 都必須填寫。");
            }
            double  x       = ParseNumber(originXText, "治具原點 X");
            double  y       = ParseNumber(originYText, "治具原點 Y");
            string? note    = string.IsNullOrWhiteSpace(noteText) ? null : noteText.Trim();
            var     fixture = new FixtureFrame(x, y, note);

            if(CalibrationRepository.FixtureFrameValidationError(fixture) is { } error)
            {
                throw new InvalidDataException(error);
            }
            return fixture;
        }

        /// <summary>以不受 Windows 地區設定影響的格式解析有限數值。</summary>
        private static double ParseNumber(string text, string field)
        {
            if(!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            {
                throw new InvalidDataException($"「{field}」請輸入有效數字（使用小數點）。");
            }
            return value;
        }

        private sealed record Choice(CalibrationVersion Value)
        {
            public override string ToString() => $"{Value.Name} / v{Value.Version} / {Value.CreatedUtc.ToLocalTime():yyyy-MM-dd} " + (DateTimeOffset.UtcNow >= Value.ExpiresUtc ? "[已過期]" : "");
        }
    }
}
